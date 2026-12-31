using System.IO;

namespace TNC.ModManager;

internal sealed class TextureInstaller(string data, string backups, InstallState state, Action save) : IDisposable
{
    private DirectoryInfo? temp;
    private readonly List<Action> writes = [];
    internal int EffectsApplied { get; private set; }
    internal int TexturesApplied { get; private set; }
    internal int TextChangesApplied { get; private set; }
    internal int DialogueEditsApplied { get; private set; }
    internal int AttackChangesApplied { get; private set; }

    internal void Prepare(Dictionary<TextureEntry,string> desired, IReadOnlyCollection<TextChange>? textChanges = null, IReadOnlyCollection<DialogueEdit>? dialogueEdits = null, IReadOnlyCollection<AttackChange>? attackChanges = null)
    {
        foreach (var archive in TextureCatalog.Archives)
        {
            var changes = desired.Where(p => p.Key.Archive == archive).ToDictionary();
            state.Textures.TryGetValue(archive, out var record);
            var text = archive == GameText.Entry.Archive ? textChanges ?? Array.Empty<TextChange>() : Array.Empty<TextChange>();
            var dialogues = archive == "th06ST.dat" ? dialogueEdits ?? [] :
                archive == GameText.Entry.Archive ? (dialogueEdits ?? []).Where(e => e.IsBox).ToArray() : [];
            var attacks = archive == "th06ST.dat" ? attackChanges ?? [] : [];
            bool hasChanges = changes.Count > 0 || text.Count > 0 || dialogues.Count > 0 || attacks.Count > 0;
            if (!hasChanges && record == null) continue;

            var target = Path.Combine(data, archive);
            string before = FileUtil.HashFile(target);
            record ??= new TextureArchiveRecord { OriginalSha256 = before };
            if (before != record.OriginalSha256 && before != record.InstalledSha256 && before != record.PendingSha256)
                throw new IOException(Loc.T("O arquivo foi alterado fora do Mukyu Manager. ") + target);

            // Compare o conteúdo das substituições e o DAT instalado antes de reconstruir.
            // Estados antigos não têm este mapa e serão atualizados na próxima aplicação.
            var sourceHashes = changes.ToDictionary(
                p => p.Key.Name, p => FileUtil.HashFile(p.Value), StringComparer.OrdinalIgnoreCase);
            var fingerprints = changes.ToDictionary(
                p => p.Key.Name, p => SoundEffectCatalog.Fingerprint(p.Key, sourceHashes[p.Key.Name]), StringComparer.OrdinalIgnoreCase);

            if (text.Count > 0)
                fingerprints[GameText.Entry.Name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(text.OrderBy(t => t.Key, StringComparer.Ordinal).ThenBy(t => t.Language, StringComparer.Ordinal))));

            if (dialogues.Count > 0)
                fingerprints["dialogue-patch"] = (dialogues.Any(edit => edit.IsPortrait) ? "portrait-v2:" : "") +
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(dialogues)));

            if (attacks.Count > 0)
                fingerprints["attack-patch"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(attacks.OrderBy(change => change.Stage)
                        .ThenBy(change => change.CommandOffset).ThenBy(change => change.FieldOffset))));

            if (hasChanges &&
                before == record.InstalledSha256 &&
                string.IsNullOrEmpty(record.PendingSha256) &&
                record.AppliedTextures is { } applied &&
                applied.Count == fingerprints.Count &&
                fingerprints.All(p => applied.TryGetValue(p.Key, out var hash) && hash == p.Value))
            {
                continue;
            }
            // O thdat-nc precisa do nome original do DAT. Separe as versões por pasta.
            if (record.OriginalSha256.Length != 64 || !record.OriginalSha256.All(Uri.IsHexDigit))
                throw new InvalidDataException(archive);
            var folder = Directory.CreateDirectory(Path.Combine(backups, "Textures", record.OriginalSha256)).FullName;
            var backup = Path.Combine(folder, archive);
            if (!File.Exists(backup) && before == record.OriginalSha256)
                FileUtil.CopyAtomic(target, backup);
            if (FileUtil.HashFile(backup) != record.OriginalSha256)
                throw new IOException(Loc.T("Backup inválido. ") + backup);

            string source = backup;
            if (hasChanges)
            {
                temp ??= Directory.CreateTempSubdirectory("Mukyu-");
                source = Path.Combine(temp.FullName, archive);
                TextureCatalog.Build(backup, source, changes, text, dialogues, attacks);
                TextChangesApplied += text.Count;
                AttackChangesApplied += attacks.Count;
                if (archive == "th06ST.dat") DialogueEditsApplied += dialogues.Count;
                foreach (var (entry, file) in changes)
                    if (FileUtil.HashFile(file) != sourceHashes[entry.Name])
                        throw new IOException(Loc.T("O arquivo foi alterado fora do Mukyu Manager. ") + file);
                EffectsApplied += changes.Keys.Count(SoundEffectCatalog.IsEffect);
                TexturesApplied += changes.Keys.Count(entry => !SoundEffectCatalog.IsEffect(entry));
            }
            var after = FileUtil.HashFile(source);
            writes.Add(() =>
            {
                if (FileUtil.HashFile(source) != after || FileUtil.HashFile(target) != before || System.Diagnostics.Process.GetProcessesByName("th06nc").Length > 0)
                    throw new IOException(Loc.T("Feche o jogo e confira o arquivo. ") + target);
                record.InstalledSha256 = before;
                record.AppliedTextures = null;
                record.PendingSha256 = after;
                state.Textures[archive] = record;
                save();
                if (after != before) FileUtil.CopyAtomic(source, target);
                if (FileUtil.HashFile(target) != after) throw new IOException(target);
                record.InstalledSha256 = after;
                record.PendingSha256 = "";
                record.AppliedTextures = fingerprints;
                if (!hasChanges) state.Textures.Remove(archive);
                save();
            });
        }
    }


    internal void Apply()
    {

        foreach (var write in writes) write();
    }

    public void Dispose() => temp?.Delete(true);
}





