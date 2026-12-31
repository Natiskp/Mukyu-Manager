using System.IO;
using Concentus;
using Concentus.Enums;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NVorbis;

namespace TNC.ModManager
{
    public sealed record ConversionResult(int Frames, double Seconds);

    /// <summary>
    /// Converte um arquivo de áudio (wav, mp3, flac, ogg Vorbis...) para o formato de música
    /// do Touhou New Classic: cabeçalho próprio de 0x28 bytes seguido de registros de
    /// 488 bytes (tamanho do pacote em big-endian, "final range" do codificador em
    /// big-endian e um pacote Opus de 480 bytes). Os pacotes são Opus de 20 ms, estéreo,
    /// 48 kHz, 192 kbps constantes, no modo de baixa latência, como nos arquivos originais.
    /// </summary>
    public static class GameOpusConverter
    {
        private const int SampleRate = 48000;
        private const int Channels = 2;
        private const int FrameSamples = 960;   // 20 ms a 48 kHz
        private const int PacketBytes = 480;    // 192 kbps constantes em quadros de 20 ms
        private const int Bitrate = 192000;
        private const double MaxSeconds = 20 * 60;

        // Primeiros 0x24 bytes do cabeçalho dos arquivos originais; os 4 seguintes (0x24)
        // são o tamanho dos dados, preenchido no fim.
        private static readonly byte[] HeaderTemplate =
        {
            0x01, 0x00, 0x00, 0x80,
            0x18, 0x00, 0x00, 0x00,
            0x00, 0x02, 0xE8, 0x01,
            0x80, 0xBB, 0x00, 0x00,
            0x20, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x78, 0x00, 0x00, 0x00,
            0x04, 0x00, 0x00, 0x80
        };

        public static ConversionResult ConvertFile(
            string inputPath, string outputPath, IProgress<double>? progress = null,
            double trimStart = 0, double? trimEnd = null, double gain = 1)
        {
            using AudioSource source = AudioSource.Open(inputPath);
            ISampleProvider provider = AudioSlice.Apply(source.Provider, trimStart, trimEnd, gain);
            double expectedSeconds = (trimEnd ?? source.TotalSeconds) - trimStart;

            IOpusEncoder encoder = OpusCodecFactory.CreateEncoder(
                SampleRate, Channels, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);

            encoder.Bitrate = Bitrate;
            encoder.UseVBR = false;
            encoder.Complexity = 10;

            // O "final range" é só um valor de verificação; se a biblioteca não o expuser,
            // grava zero.
            var finalRangeProperty = encoder.GetType().GetProperty("FinalRange");

            string temp = outputPath + ".mukyu-tmp";
            int frames = 0;

            try
            {
                using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write))
                {
                    output.Write(HeaderTemplate, 0, HeaderTemplate.Length);
                    output.Write(new byte[4], 0, 4);

                    float[] samples = new float[FrameSamples * Channels];
                    short[] pcm = new short[FrameSamples * Channels];
                    byte[] packet = new byte[1500];
                    byte[] block = new byte[8 + PacketBytes];

                    while (true)
                    {
                        int read = ReadFully(provider, samples);

                        if (read == 0)
                            break;

                        if (read < samples.Length)
                            Array.Clear(samples, read, samples.Length - read);

                        for (int i = 0; i < samples.Length; i++)
                        {
                            float value = Math.Clamp(samples[i], -1f, 1f);
                            pcm[i] = (short)Math.Round(value * 32767f);
                        }

                        int length = encoder.Encode(
                            pcm.AsSpan(), FrameSamples, packet.AsSpan(), packet.Length);

                        if (length <= 0 || length > PacketBytes)
                            throw new InvalidDataException(
                                Loc.T("O codificador de áudio gerou um pacote inesperado."));

                        uint finalRange = 0;

                        if (finalRangeProperty != null)
                        {
                            try
                            {
                                object? value = finalRangeProperty.GetValue(encoder);

                                if (value != null)
                                    finalRange = System.Convert.ToUInt32(value);
                            }
                            catch
                            {
                                finalRange = 0;
                            }
                        }

                        // Prefixo: tamanho do pacote e final range, os dois em big-endian.
                        WriteBigEndian(block, 0, PacketBytes);
                        WriteBigEndian(block, 4, finalRange);

                        if (length == PacketBytes)
                            Array.Copy(packet, 0, block, 8, PacketBytes);
                        else
                            PadPacket(packet, length, block, 8);

                        output.Write(block, 0, block.Length);
                        frames++;

                        if (frames * 0.02 > MaxSeconds)
                            throw new InvalidDataException(
                                Loc.T("A música é longa demais (o limite é de 20 minutos)."));

                        if (progress != null && frames % 50 == 0 && expectedSeconds > 0)
                            progress.Report(Math.Min(1.0, frames * 0.02 / expectedSeconds));
                    }

                    if (frames < 50)
                        throw new InvalidDataException(
                            Loc.T("O áudio é curto demais (menos de 1 segundo) ou está vazio."));

                    output.Position = HeaderTemplate.Length;
                    output.Write(BitConverter.GetBytes((uint)(frames * block.Length)), 0, 4);
                }

                File.Move(temp, outputPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }

            progress?.Report(1.0);

            return new ConversionResult(frames, frames * FrameSamples / (double)SampleRate);
        }

        private static int ReadFully(ISampleProvider provider, float[] buffer)
        {
            int total = 0;

            while (total < buffer.Length)
            {
                int read = provider.Read(buffer, total, buffer.Length - total);

                if (read <= 0)
                    break;

                total += read;
            }

            return total;
        }

        private static void WriteBigEndian(byte[] target, int offset, uint value)
        {
            target[offset] = (byte)(value >> 24);
            target[offset + 1] = (byte)(value >> 16);
            target[offset + 2] = (byte)(value >> 8);
            target[offset + 3] = (byte)value;
        }

        /// <summary>
        /// Rede de segurança: se o codificador gerar um pacote menor que 480 bytes, completa
        /// com o mecanismo padrão de preenchimento do Opus (pacote de código 3).
        /// </summary>
        private static void PadPacket(byte[] packet, int length, byte[] target, int offset)
        {
            int dataLength = length - 1;
            int lengthBytes = 1;
            int padding;

            while (true)
            {
                padding = PacketBytes - 2 - lengthBytes - dataLength;

                if (padding < 0)
                    throw new InvalidDataException(
                        Loc.T("Não foi possível completar o pacote de áudio até 480 bytes."));

                if (padding / 254 + 1 == lengthBytes)
                    break;

                lengthBytes++;
            }

            int pos = offset;

            target[pos++] = (byte)((packet[0] & 0xFC) | 0x03);   // mesmo TOC, código 3
            target[pos++] = 0x41;                                  // 1 quadro, com preenchimento

            for (int i = 0; i < lengthBytes - 1; i++)
                target[pos++] = 255;

            target[pos++] = (byte)(padding - 254 * (lengthBytes - 1));

            Array.Copy(packet, 1, target, pos, dataLength);
            pos += dataLength;

            Array.Clear(target, pos, offset + PacketBytes - pos);
        }

        // -------------------------
        // INPUT
        // -------------------------

        private sealed class VorbisSampleProvider : ISampleProvider
        {
            private readonly VorbisReader reader;

            public VorbisSampleProvider(VorbisReader reader)
            {
                this.reader = reader;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(
                    reader.SampleRate, reader.Channels);
            }

            public WaveFormat WaveFormat { get; }

            public int Read(float[] buffer, int offset, int count) =>
                reader.ReadSamples(buffer, offset, count);
        }

        /// <summary>Abre o áudio e entrega amostras float, estéreo, a 48 kHz.</summary>
        internal sealed class AudioSource : IDisposable
        {
            private readonly IDisposable owner;

            private AudioSource(IDisposable owner, ISampleProvider provider, double totalSeconds)
            {
                this.owner = owner;
                Provider = provider;
                TotalSeconds = totalSeconds;
            }

            public ISampleProvider Provider { get; }

            public double TotalSeconds { get; }

            public static AudioSource Open(string path)
            {
                string extension = Path.GetExtension(path).ToLowerInvariant();

                IDisposable owner;
                ISampleProvider provider;
                double total;

                try
                {
                    if (extension == ".opus" && GameOpusPreview.IsGameFile(path))
                    {
                        var opus = new GameOpusPreview(path);
                        owner = opus;
                        provider = opus.ToSampleProvider();
                        total = opus.DurationSeconds;
                    }
                    else if (extension == ".ogg")
                    {
                        var vorbis = new VorbisReader(path);

                        owner = vorbis;
                        provider = new VorbisSampleProvider(vorbis);
                        total = vorbis.TotalTime.TotalSeconds;
                    }
                    else
                    {
                        var reader = new MediaFoundationReader(path);

                        owner = reader;
                        provider = reader.ToSampleProvider();
                        total = reader.TotalTime.TotalSeconds;
                    }
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException(
                        Loc.T("Não foi possível abrir o áudio. Formatos aceitos: WAV, MP3, FLAC e ") +
                        Loc.T("OGG (Vorbis). Um OGG com Opus não é aceito; converta antes para WAV ou MP3.\n\n") +
                        ex.Message);
                }

                int channels = provider.WaveFormat.Channels;

                if (channels == 1)
                {
                    provider = new MonoToStereoSampleProvider(provider);
                }
                else if (channels != 2)
                {
                    owner.Dispose();
                    throw new InvalidDataException(Loc.T("Só áudio mono ou estéreo é aceito."));
                }

                if (provider.WaveFormat.SampleRate != SampleRate)
                    provider = new WdlResamplingSampleProvider(provider, SampleRate);

                return new AudioSource(owner, provider, total);
            }

            public void Dispose() => owner.Dispose();
        }
    }
}



