using System.Diagnostics;
using System.Buffers.Binary;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TNC.ModManager;

internal sealed record AudioSelection(double TrimStart, double TrimEnd, bool LoopEnabled, double LoopStart, double LoopEnd, double SourceDuration = 0, double Gain = 1, double Bpm = 0, double BeatOffset = 0, bool SnapBeats = false)
{
    internal double Duration => TrimEnd - TrimStart;

    internal bool IsValid(double total, double minDuration, double maxDuration) =>
        double.IsFinite(TrimStart) && double.IsFinite(TrimEnd) &&
        TrimStart >= 0 && TrimEnd <= total + 0.0001 &&
        Duration + 0.000001 >= minDuration && Duration <= maxDuration + 0.0001 &&
        (!LoopEnabled || (double.IsFinite(LoopStart) && double.IsFinite(LoopEnd) &&
          LoopStart >= TrimStart && LoopEnd <= TrimEnd && LoopEnd - LoopStart >= 0.01));
}

internal static class AudioSlice
{
    internal static ISampleProvider Apply(ISampleProvider provider, double start, double? end, double gain = 1)
    {
        if (!double.IsFinite(start) || start < 0 ||
            end.HasValue && (!double.IsFinite(end.Value) || end.Value <= start))
            throw new InvalidDataException(Loc.T("Intervalo de áudio inválido."));
        if (gain != 1) provider = new VolumeSampleProvider(provider) { Volume = (float)gain };
        if (start == 0 && end == null) return provider;
        var offset = new OffsetSampleProvider(provider) { SkipOver = TimeSpan.FromSeconds(start) };
        if (end.HasValue) offset.Take = TimeSpan.FromSeconds(end.Value - start);
        return offset;
    }
}

internal readonly record struct WaveformRange(float Min, float Max, float Rms = 0);

internal sealed class AudioEditorDocument : IDisposable
{
    private readonly DirectoryInfo folder;
    internal string WavePath { get; }
    private WaveformRange[] Peaks { get; }
    internal double Duration { get; }
    private const double BucketSeconds = 0.001;

    private AudioEditorDocument(DirectoryInfo folder, string wavePath, WaveformRange[] peaks, double duration)
    {
        this.folder = folder;
        WavePath = wavePath;
        Peaks = peaks;
        Duration = duration;
    }

    internal static AudioEditorDocument Load(string path, IProgress<double>? progress, CancellationToken token)
    {
        var temp = Directory.CreateTempSubdirectory("MukyuAudioEditor-");
        string wavePath = Path.Combine(temp.FullName, "preview.wav");
        try
        {
            using var source = GameOpusConverter.AudioSource.Open(path);
            var format = source.Provider.WaveFormat;
            var peaks = new List<WaveformRange>();
            int bucketSamples = Math.Max(1, (int)(format.SampleRate * BucketSeconds)) * format.Channels;
            float[] buffer = new float[bucketSamples * 200];
            int bucketCount = 0;
            float min = 1, max = -1;
            double energy = 0;
            long samples = 0;
            var clock = Stopwatch.StartNew();
            using (var writer = new WaveFileWriter(wavePath, new WaveFormat(format.SampleRate, 16, format.Channels)))
            {
                int read;
                while ((read = source.Provider.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteSamples(buffer, 0, read);
                    for (int i = 0; i < read; i++)
                    {
                        float sample = Math.Clamp(buffer[i], -1, 1);
                        min = Math.Min(min, sample);
                        max = Math.Max(max, sample);
                        energy += sample * sample;
                        if (++bucketCount == bucketSamples)
                        {
                            peaks.Add(new WaveformRange(min, max, (float)Math.Sqrt(energy / bucketCount)));
                            energy = 0;
                            bucketCount = 0;
                            min = 1;
                            max = -1;
                        }
                    }
                    samples += read;
                    if (samples / (double)(format.SampleRate * format.Channels) > 20 * 60)
                        throw new InvalidDataException(Loc.T("A música é longa demais (o limite é de 20 minutos)."));
                    if (clock.ElapsedMilliseconds >= 150)
                    {
                        progress?.Report(Math.Clamp(samples / (double)(format.SampleRate * format.Channels) /
                            Math.Max(0.01, source.TotalSeconds), 0, 1));
                        clock.Restart();
                    }
                }
            }
            if (bucketCount > 0) peaks.Add(new WaveformRange(min, max, (float)Math.Sqrt(energy / bucketCount)));
            if (samples == 0) throw new InvalidDataException(Loc.T("Áudio vazio."));
            progress?.Report(1);
            return new AudioEditorDocument(temp, wavePath, peaks.ToArray(),
                samples / (double)(format.SampleRate * format.Channels));
        }
        catch { temp.Delete(true); throw; }
    }

    internal WaveformRange[] ReadEnvelope(double start, double end, int columns)
    {
        var result = new WaveformRange[columns];
        double span = end - start;
        if (span / columns < BucketSeconds)
            return ReadSampleEnvelope(start, end, columns);

        for (int x = 0; x < columns; x++)
        {
            double a = start + x / (double)columns * span;
            double b = start + (x + 1) / (double)columns * span;
            int begin = Math.Clamp((int)(a / BucketSeconds), 0, Peaks.Length - 1);
            int finish = Math.Clamp((int)Math.Ceiling(b / BucketSeconds), begin + 1, Peaks.Length);
            float min = 1, max = -1;
            double energy = 0;
            for (int i = begin; i < finish; i++)
            {
                min = Math.Min(min, Peaks[i].Min);
                max = Math.Max(max, Peaks[i].Max);
                energy += Peaks[i].Rms * Peaks[i].Rms;
            }
            result[x] = new WaveformRange(min, max, (float)Math.Sqrt(energy / (finish - begin)));
        }
        return result;
    }

    // At high zoom, read the exact PCM samples in the visible interval from the preview WAV.
    // This avoids interpolating or repeating the coarse envelope buckets.
    private WaveformRange[] ReadSampleEnvelope(double start, double end, int columns)
    {
        using var reader = new WaveFileReader(WavePath);
        int rate = reader.WaveFormat.SampleRate;
        int channels = reader.WaveFormat.Channels;
        int block = reader.WaveFormat.BlockAlign;
        long totalFrames = reader.Length / block;
        long first = Math.Clamp((long)Math.Floor(start * rate), 0, totalFrames - 1);
        long last = Math.Clamp((long)Math.Ceiling(end * rate) + 1, first + 1, totalFrames);
        byte[] pcm = new byte[checked((int)((last - first) * block))];
        reader.Position = first * block;
        reader.ReadExactly(pcm);

        float Sample(long frame, int channel)
        {
            int offset = checked((int)((Math.Clamp(frame, first, last - 1) - first) * block + channel * 2));
            return BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(offset, 2)) / 32768f;
        }

        var ranges = new WaveformRange[columns];
        double framesPerColumn = (end - start) * rate / columns;
        for (int x = 0; x < columns; x++)
        {
            double a = start * rate + x * framesPerColumn;
            double b = a + framesPerColumn;
            float min = 1, max = -1;
            if (framesPerColumn < 1)
            {
                // Linear interpolation between actual neighboring samples preserves the
                // waveform at zoom levels where one sample spans several pixels.
                double center = (a + b) / 2;
                long frame = (long)Math.Floor(center);
                float fraction = (float)(center - frame);
                for (int channel = 0; channel < channels; channel++)
                {
                    float value = Sample(frame, channel) * (1 - fraction) + Sample(frame + 1, channel) * fraction;
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                }
            }
            else
            {
                long begin = Math.Clamp((long)Math.Floor(a), first, last - 1);
                long finish = Math.Clamp((long)Math.Ceiling(b), begin + 1, last);
                for (long frame = begin; frame < finish; frame++)
                for (int channel = 0; channel < channels; channel++)
                {
                    float value = Sample(frame, channel);
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                }
            }
            ranges[x] = new WaveformRange(min, max);
        }
        return ranges;
    }
    public void Dispose() { if (folder.Exists) folder.Delete(true); }
}

internal sealed class AudioSegmentPlayer : IWaveProvider, IDisposable
{
    private readonly WaveFileReader wave;
    private readonly long initial, end, repeatStart, gapBytes;
    private long paddingRemaining;
    private bool paddingActive;
    private readonly bool repeat;
    internal volatile float Gain = 1;

    internal AudioSegmentPlayer(string wavePath, double start, double endTime, double? repeatTime = null, double? repeatPeriod = null)
    {
        wave = new WaveFileReader(wavePath);
        try
        {
            initial = PositionAt(start);
            end = PositionAt(endTime);
            repeat = repeatTime.HasValue;
            repeatStart = repeat ? PositionAt(repeatTime!.Value) : initial;
            if (end <= initial || repeat && end <= repeatStart) throw new InvalidDataException(Loc.T("Intervalo de áudio inválido."));
            gapBytes = repeat && repeatPeriod.HasValue
                ? Math.Max(0, (long)Math.Round(repeatPeriod.Value * WaveFormat.SampleRate) * WaveFormat.BlockAlign - (end - repeatStart)) : 0;
            wave.Position = initial;
        }
        catch { wave.Dispose(); throw; }
    }

    public WaveFormat WaveFormat => wave.WaveFormat;

    private long PositionAt(double seconds) =>
        Math.Clamp((long)Math.Round(seconds * WaveFormat.SampleRate) * WaveFormat.BlockAlign, 0, wave.Length);

    public int Read(byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            if (wave.Position >= end)
            {
                if (!repeat) break;
                if (gapBytes > 0 && !paddingActive)
                {
                    paddingRemaining = gapBytes;
                    paddingActive = true;
                }
                if (paddingRemaining > 0)
                {
                    int silence = (int)Math.Min(count - total, paddingRemaining);
                    Array.Clear(buffer, offset + total, silence);
                    total += silence;
                    paddingRemaining -= silence;
                    continue;
                }
                paddingActive = false;
                wave.Position = repeatStart;
            }
            int requested = (int)Math.Min(count - total, end - wave.Position);
            int read = wave.Read(buffer, offset + total, requested);
            if (read == 0) break;
            total += read;
        }
        float gain = Gain;
        if (gain != 1)
            for (int i = offset; i + 1 < offset + total; i += 2)
            {
                short sample = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i, 2));
                BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i, 2),
                    (short)Math.Clamp(Math.Round(sample * gain), short.MinValue, short.MaxValue));
            }
        return total;
    }

    internal double PlaybackTime(long playedBytes)
    {
        long position = initial + Math.Max(0, playedBytes);
        if (position >= end)
        {
            if (!repeat) position = end;
            else
            {
                long cycle = (position - end) % (end - repeatStart + gapBytes);
                position = cycle < gapBytes ? end : repeatStart + cycle - gapBytes;
            }
        }
        return position / (double)WaveFormat.AverageBytesPerSecond;
    }

    public void Dispose() => wave.Dispose();
}





