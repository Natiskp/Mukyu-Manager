using System.Buffers.Binary;
using System.IO;
using Concentus;
using NAudio.Wave;

namespace TNC.ModManager;

internal sealed class GameOpusPreview : IWaveProvider, IDisposable
{
    private readonly FileStream stream;
    private readonly IOpusDecoder decoder;
    private readonly long end;
    private readonly byte[] packet = new byte[1500];
    private readonly short[] pcm = new short[5760 * 2];
    private readonly byte[] frame = new byte[5760 * 4];
    private int frameOffset, frameLength;

    internal GameOpusPreview(string path)
    {
        MusicInstaller.ValidateTrackFile(path);
        stream = File.OpenRead(path);
        try
        {
            Span<byte> header = stackalloc byte[40];
            stream.ReadExactly(header);
            end = 40L + BinaryPrimitives.ReadUInt32LittleEndian(header[36..]);
            if (end > stream.Length || end <= 40) throw new InvalidDataException(path);
            decoder = OpusCodecFactory.CreateDecoder(48000, 2);
        }
        catch { stream.Dispose(); throw; }
    }

    public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
    internal double DurationSeconds => (end - 40) / 488d * 0.02;

    internal static bool IsGameFile(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[8];
        return stream.Read(header) == header.Length &&
            BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x80000001 &&
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == 0x18;
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int total = 0;
        Span<byte> prefix = stackalloc byte[8];
        while (total < count)
        {
            if (frameOffset == frameLength)
            {
                if (stream.Position == end) break;
                if (end - stream.Position < 8) throw new InvalidDataException("Opus");
                stream.ReadExactly(prefix);
                int size = BinaryPrimitives.ReadInt32BigEndian(prefix);
                if (size <= 0 || size > packet.Length || size > end - stream.Position)
                    throw new InvalidDataException("Opus packet");
                stream.ReadExactly(packet.AsSpan(0, size));
                int samples = decoder.Decode(packet.AsSpan(0, size), pcm.AsSpan(), 5760, false);
                frameLength = samples * 4;
                frameOffset = 0;
                Buffer.BlockCopy(pcm, 0, frame, 0, frameLength);
            }
            int take = Math.Min(count - total, frameLength - frameOffset);
            Buffer.BlockCopy(frame, frameOffset, buffer, offset + total, take);
            frameOffset += take;
            total += take;
        }
        return total;
    }

    public void Dispose()
    {
        stream.Dispose();
        if (decoder is IDisposable disposable) disposable.Dispose();
    }
}


