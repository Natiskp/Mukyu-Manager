using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TNC.ModManager;

public sealed record ModSoundRequest(TextureEntry Entry, string SourcePath);

internal static class SoundEffectCatalog
{
    internal const string Archive = "th06IN.dat";
    internal static bool IsPlayerShot(TextureEntry entry) =>
        IsEffect(entry) && entry.Name.Equals("plst00.wav", StringComparison.OrdinalIgnoreCase);
    internal static bool IsEffect(TextureEntry entry) =>
        entry.Archive.Equals(Archive, StringComparison.OrdinalIgnoreCase) &&
        entry.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(entry.Name) == entry.Name;

    internal static TextureEntry[] Read(string data) => TextureCatalog.ListFiles(Path.Combine(data, Archive))
        .Where(n => n.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        .Select(n => new TextureEntry(Archive, n)).ToArray();

    internal static void Convert(string original, string replacement, string output,
        double trimStart = 0, double? trimEnd = null, double gain = 1)
    {
        using var reference = new WaveFileReader(original);
        using var source = GameOpusConverter.AudioSource.Open(replacement);
        var format = reference.WaveFormat;
        if ((trimEnd ?? source.TotalSeconds) - trimStart > 60.0001) throw new InvalidDataException(Loc.T("O efeito sonoro pode ter no máximo 60 segundos."));
        ISampleProvider provider = AudioSlice.Apply(source.Provider, trimStart, trimEnd);
        if (format.Channels == 1) provider = new StereoToMonoSampleProvider(provider);
        if (provider.WaveFormat.SampleRate != format.SampleRate)
            provider = new WdlResamplingSampleProvider(provider, format.SampleRate);
        if (gain != 1) provider = new VolumeSampleProvider(provider) { Volume = (float)gain };
        WaveFileWriter.CreateWaveFile16(output, provider.Take(TimeSpan.FromSeconds(60)));
        Validate(original, output);
    }

    internal static string Fingerprint(TextureEntry entry, string sourceHash)
    {
        if (!IsPlayerShot(entry)) return sourceHash;
        // Invalidate archives installed with the former automatic player-shot cut.
        return ConvertHash("player-shot-v2:" + sourceHash);
    }

    private static string ConvertHash(string value) => System.Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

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





