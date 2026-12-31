using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace TNC.ModManager;

public sealed record TextureEntry(string Archive, string Name)
{
    public override string ToString() => $"{Archive} / {Name}";
    public bool Equals(TextureEntry? other) => other != null &&
        StringComparer.OrdinalIgnoreCase.Equals(Archive, other.Archive) &&
        StringComparer.OrdinalIgnoreCase.Equals(Name, other.Name);
    public override int GetHashCode() => HashCode.Combine(
        StringComparer.OrdinalIgnoreCase.GetHashCode(Archive),
        StringComparer.OrdinalIgnoreCase.GetHashCode(Name));
}

internal static class TextureCatalog
{
    internal static readonly string[] Archives =
        ["th06CM.dat", "th06ED.dat", "th06FN.dat", "th06IN.dat", "th06ST.dat", "th06TL.dat"];

    private static string Run(params string[] args)
    {
        string path = ArchiveTool.EnsureAsync().GetAwaiter().GetResult();

        var info = new ProcessStartInfo(path) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(path)!
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException(ArchiveTool.FileName + " — " + error.GetAwaiter().GetResult());
        return output;
    }

    internal static string[] ListFiles(string archive)
    {
        var names = Run("-l", archive).Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries)
            .Skip(1).Select(line => line.Split('\t')[0]).ToArray();
        if (names.Length == 0 || names.Any(n => !Regex.IsMatch(n, @"^[a-zA-Z0-9_][a-zA-Z0-9_.-]*$")) ||
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new InvalidDataException(archive);
        return names;
    }

    internal static TextureEntry[] Read(string data) => Archives
        .Where(a => File.Exists(Path.Combine(data, a)))
        .SelectMany(a => ListFiles(Path.Combine(data, a))
            .Where(n => n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
            .Select(n => new TextureEntry(a, n))).ToArray();

    internal static void Export(string data, TextureEntry entry, string destination)
    {
        var archive = Path.GetFullPath(Path.Combine(data, entry.Archive));
        if (!Archives.Contains(entry.Archive, StringComparer.OrdinalIgnoreCase) ||
            !Regex.IsMatch(entry.Name, @"^[a-zA-Z0-9_][a-zA-Z0-9_.-]*$"))
            throw new InvalidDataException(entry.ToString());
        var temp = Directory.CreateTempSubdirectory("Mukyu-");
        try
        {
            Run("-x", "-C", temp.FullName, archive, entry.Name);
            FileUtil.CopyAtomic(Path.Combine(temp.FullName, entry.Name), destination);
        }
        finally { temp.Delete(true); }
    }

    internal static void Validate(string original, string replacement)
    {
        using var a = File.OpenRead(original);
        using var b = File.OpenRead(replacement);
        Span<byte> x = stackalloc byte[148], y = stackalloc byte[148];
        a.ReadExactly(x[..128]);
        b.ReadExactly(y[..128]);
        if (x[84..88].SequenceEqual("DX10"u8) && y[84..88].SequenceEqual("DX10"u8))
        {
            a.ReadExactly(x[128..]);
            b.ReadExactly(y[128..]);
        }
        if (a.Length != b.Length || !x[..8].SequenceEqual("DDS |\0\0\0"u8) ||
            !x[..8].SequenceEqual(y[..8]) || !x[12..20].SequenceEqual(y[12..20]) ||
            !x[24..32].SequenceEqual(y[24..32]) || !x[76..116].SequenceEqual(y[76..116]) ||
            (x[84..88].SequenceEqual("DX10"u8) && !x[128..].SequenceEqual(y[128..])))
            throw new InvalidDataException(Loc.T("O DDS precisa manter as dimensões, o formato, os mipmaps e o tamanho do original.") + " " + replacement);
    }

    internal static void Build(string source, string output, Dictionary<TextureEntry,string> changes, IReadOnlyCollection<TextChange>? textChanges = null, IReadOnlyCollection<DialogueEdit>? dialogueEdits = null, IReadOnlyCollection<AttackChange>? attackChanges = null)
    {
        var names = ListFiles(source);
        var dir = output + ".files";
        Run("-x", "-C", dir, source);
        foreach (var (entry, file) in changes)
        {
            var actualName = names.FirstOrDefault(n => n.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));
            if (actualName == null) throw new InvalidDataException(entry.ToString());
            var target = Path.Combine(dir, actualName);
            if (SoundEffectCatalog.IsEffect(entry)) SoundEffectCatalog.Validate(target, file);
            else Validate(target, file);
            File.Copy(file, target, true);
        }
        string archiveName = Path.GetFileName(source);
        if (archiveName == GameText.Entry.Archive && (textChanges is { Count: > 0 } || dialogueEdits?.Any(e => e.IsBox) == true))
            GameText.Patch(Path.Combine(dir, GameText.Entry.Name), textChanges ?? [], dialogueEdits);
        if (archiveName == "th06ST.dat" && dialogueEdits is { Count: > 0 })
            foreach (int stage in dialogueEdits.Select(e => e.Stage).Distinct())
                DialogueScript.Patch(Path.Combine(dir, $"msg{stage}.dat"), stage, dialogueEdits);
        if (archiveName == "th06ST.dat" && attackChanges is { Count: > 0 })
            foreach (var stage in attackChanges.GroupBy(change => change.Stage))
            {
                string path = Path.Combine(dir, AttackPatch.StageFile(stage.Key));
                File.WriteAllBytes(path, AttackPatch.Apply(File.ReadAllBytes(path), stage.Key, stage.ToArray()));
            }
        Run("-c", output, dir);
        var hashes = names.ToDictionary(n => n, n => FileUtil.HashFile(Path.Combine(dir, n)));
        Directory.Delete(dir, true);
        var check = output + ".check";
        if (!names.ToHashSet().SetEquals(ListFiles(output))) throw new InvalidDataException(output);
        Run("-x", "-C", check, output);
        foreach (string name in names)
            if (hashes[name] != FileUtil.HashFile(Path.Combine(check, name)))
                throw new InvalidDataException(name);
        Directory.Delete(check, true);
    }
}







