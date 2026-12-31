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
        return ReadArchive(OriginalArchiveDirectory(data, appData, Entry.Archive));
    }

    internal static string OriginalArchiveDirectory(string data, string appData, string archive)
    {
        string stateFile = Path.Combine(appData, "install-state.json");
        if (!File.Exists(stateFile)) return data;
        var state = JsonSerializer.Deserialize<InstallState>(File.ReadAllText(stateFile));
        if (state?.Textures == null || !state.Textures.TryGetValue(archive, out var record))
            return data;

        string hash = record.OriginalSha256;
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException(hash);
        string backupDir = Path.Combine(appData, "Backups", "Textures", hash);
        string backup = Path.Combine(backupDir, archive);
        if (!File.Exists(backup) || FileUtil.HashFile(backup) != hash)
            throw new IOException(Loc.T("Backup inválido. ") + backup);
        return backupDir;
    }

    internal static List<TextChange> ReadPatch(string path) =>
        JsonSerializer.Deserialize<List<TextChange>>(File.ReadAllText(path)) ?? throw new InvalidDataException(path);

    internal static void Patch(string path, IReadOnlyCollection<TextChange> changes, IReadOnlyCollection<DialogueEdit>? dialogues = null)
    {
        var strings = Read(path);
        foreach (var change in changes)
        {
            if (!strings.TryGetValue(change.Key, out var languages) ||
                !languages.ContainsKey(change.Language) || change.Value == null || change.Value.Contains('\0'))
                throw new InvalidDataException(change.Key + " / " + change.Language);
            languages[change.Language] = change.Value;
        }
        var allLanguages = strings.Values.SelectMany(value => value.Keys).Distinct().ToArray();
        foreach (var box in (dialogues ?? []).Where(edit => edit.IsBox))
        {
            if (!strings.TryAdd(box.Key(0), allLanguages.ToDictionary(language => language, _ => box.FirstLine)) ||
                !strings.TryAdd(box.Key(1), allLanguages.ToDictionary(language => language, _ => box.SecondLine)))
                throw new InvalidDataException(box.Id);
        }
        File.WriteAllBytes(path, MessagePackSerializer.Serialize(strings));
    }
}

