using System.IO;
using System.Text.Json;
using MessagePack;

namespace TNC.ModManager;

public sealed record TextChange(string Key, string Language, string Value);

internal static class GameText
{
    internal static readonly TextureEntry Entry = new("th06IN.dat", "localization.msgpack");
    internal const string PatchName = "text-patch.json";

    internal static Dictionary<string, Dictionary<string, string>> Read(string path) =>
        MessagePackSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllBytes(path));

    internal static Dictionary<string, Dictionary<string, string>> ReadArchive(string data)
    {
        var temp = Directory.CreateTempSubdirectory("MukyuText-");
        try
        {
            var path = Path.Combine(temp.FullName, Entry.Name);
            TextureCatalog.Export(data, Entry, path);
            return Read(path);
        }
        finally { temp.Delete(true); }
    }

    internal static Dictionary<string, Dictionary<string, string>> ReadOriginalArchive(string data, string appData)
    {
        string stateFile = Path.Combine(appData, "install-state.json");
        if (!File.Exists(stateFile)) return ReadArchive(data);
        var state = JsonSerializer.Deserialize<InstallState>(File.ReadAllText(stateFile));
        if (state?.Textures == null || !state.Textures.TryGetValue(Entry.Archive, out var record))
            return ReadArchive(data);

        string hash = record.OriginalSha256;
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException(hash);
        string backupDir = Path.Combine(appData, "Backups", "Textures", hash);
        string backup = Path.Combine(backupDir, Entry.Archive);
        if (!File.Exists(backup) || FileUtil.HashFile(backup) != hash)
            throw new IOException(Loc.T("Backup inválido. ") + backup);
        return ReadArchive(backupDir);
    }

    internal static List<TextChange> ReadPatch(string path) =>
        JsonSerializer.Deserialize<List<TextChange>>(File.ReadAllText(path)) ?? throw new InvalidDataException(path);

    internal static void Patch(string path, IReadOnlyCollection<TextChange> changes)
    {
        var strings = Read(path);
        foreach (var change in changes)
        {
            if (!strings.TryGetValue(change.Key, out var languages) ||
                !languages.ContainsKey(change.Language) || change.Value == null || change.Value.Contains('\0'))
                throw new InvalidDataException(change.Key + " / " + change.Language);
            languages[change.Language] = change.Value;
        }
        File.WriteAllBytes(path, MessagePackSerializer.Serialize(strings));
    }
}

