using System.IO;
using System.Text.Json;

namespace TNC.ModManager;

internal static class ModEditing
{
    private const string InfoName = "mukyu-mod.json";

    internal static string? ReadName(string folder)
    {
        try
        {
            string path = Path.Combine(folder, InfoName);
            return File.Exists(path) ? JsonSerializer.Deserialize<ModInfo>(File.ReadAllText(path))?.Name : null;
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }

    private sealed record ModInfo(string Name);

    internal static void WriteName(string folder, string name) =>
        FileUtil.WriteJsonAtomic(Path.Combine(folder, InfoName), new ModInfo(name));

    internal static void CopyExtras(string original, string destination)
    {
        foreach (string file in Directory.EnumerateFiles(original, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            string parent = Path.GetFileName(Path.GetDirectoryName(file)) ?? "";
            string relative = Path.GetRelativePath(original, file);
            if (MusicModScanner.IsTrackFileName(name) || MusicModScanner.IsPosFileName(name) ||
                name.Equals(GameText.PatchName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(DialogueScript.PatchName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(AttackPatch.PatchName, StringComparison.OrdinalIgnoreCase) ||
                SoundEffectCatalog.IsEffect(new TextureEntry(parent, name)) ||
                (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) &&
                 TextureCatalog.Archives.Contains(parent, StringComparer.OrdinalIgnoreCase)) ||
                (relative == name && (name.Equals(InfoName, StringComparison.OrdinalIgnoreCase) ||
                 new[] { "icon", "cover" }.Contains(Path.GetFileNameWithoutExtension(name), StringComparer.OrdinalIgnoreCase) &&
                 new[] { ".png", ".jpg", ".jpeg", ".bmp" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))))
                continue;

            string output = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(file, output);
        }
    }

    internal static void RecoverInterruptedEdits(string root)
    {
        const string prefix = ".edit-backup-";
        foreach (string backup in Directory.EnumerateDirectories(root, prefix + "*"))
        {
            string folder = Path.GetFileName(backup)[prefix.Length..];
            if (string.IsNullOrWhiteSpace(folder) || folder.StartsWith('.')) continue;
            string original = Path.Combine(root, folder);
            if (!Directory.Exists(original)) Directory.Move(backup, original);
        }
    }

    internal static void Commit(string staging, string original)
    {
        string root = Path.GetDirectoryName(original)!;
        string backup = Path.Combine(root, ".edit-backup-" + Path.GetFileName(original));
        if (Directory.Exists(backup))
            Directory.Move(backup, Path.Combine(root, ".edit-retained-" + Guid.NewGuid().ToString("N")));
        Directory.Move(original, backup);
        try { Directory.Move(staging, original); }
        catch
        {
            Directory.Move(backup, original);
            throw;
        }

        try { Directory.Delete(backup, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}


