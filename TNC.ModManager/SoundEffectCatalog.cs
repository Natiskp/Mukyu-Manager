using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TNC.ModManager;

public sealed record ModSoundRequest(TextureEntry Entry, string SourcePath);

internal static class SoundEffectCatalog
{
    internal const string Archive = "th06IN.dat";
    internal static bool IsEffect(TextureEntry entry) =>
        entry.Archive.Equals(Archive, StringComparison.OrdinalIgnoreCase) &&
        entry.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(entry.Name) == entry.Name;

    internal static TextureEntry[] Read(string data) => TextureCatalog.ListFiles(Path.Combine(data, Archive))
        .Where(n => n.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        .Select(n => new TextureEntry(Archive, n)).ToArray();

    internal static void Convert(string original, string replacement, string output)
    {
        using var reference = new WaveFileReader(original);
        using var source = GameOpusConverter.AudioSource.Open(replacement);
        var format = reference.WaveFormat;
        if (source.TotalSeconds > 60) throw new InvalidDataException(Loc.T("O efeito sonoro pode ter no máximo 60 segundos."));
        ISampleProvider provider = source.Provider;
        if (format.Channels == 1) provider = new StereoToMonoSampleProvider(provider);
        if (provider.WaveFormat.SampleRate != format.SampleRate)
            provider = new WdlResamplingSampleProvider(provider, format.SampleRate);
        WaveFileWriter.CreateWaveFile16(output, provider.Take(TimeSpan.FromSeconds(60)));
        Validate(original, output);
    }

    internal static void Validate(string original, string replacement)
    {
        using var a = new WaveFileReader(original);
        using var b = new WaveFileReader(replacement);
        if (b.WaveFormat.Encoding != WaveFormatEncoding.Pcm ||
            a.WaveFormat.SampleRate != b.WaveFormat.SampleRate ||
            a.WaveFormat.Channels != b.WaveFormat.Channels ||
            b.WaveFormat.BitsPerSample != 16 || b.Length == 0 || b.TotalTime.TotalSeconds > 60)
            throw new InvalidDataException(Loc.T("O WAV do efeito precisa manter a taxa de amostragem, canais e PCM de 16 bits do original."));
    }
}
