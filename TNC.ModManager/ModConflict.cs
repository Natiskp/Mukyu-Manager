namespace TNC.ModManager;

internal static class ModConflict
{
    internal static string? Find(IEnumerable<ModItem> mods)
    {
        var owners = new Dictionary<string, ModItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            var content = mod.Content;
            IEnumerable<(string Key, string Label)> entries =
                content.Tracks.Select(t => ("audio:" + t.Folder + "/" + t.FileName, t.Folder + "/" + t.FileName))
                .Concat(content.Loops.Select(l => ("loop:" + l.PosName, l.PosName)))
                .Concat(content.Textures.Keys.Select(t => ("texture:" + t, t.ToString())))
                .Concat(content.Effects.Keys.Select(t => ("effect:" + t, t.ToString())))
                .Concat(content.TextChanges.Select(t => ("text:" + t.Key + "/" + t.Language, t.Key + " / " + t.Language)))
                .Concat(content.AttackChanges.Select(change => ($"attack:{change.Stage}/{change.CommandOffset}/{change.FieldOffset}",
                    $"Attack {change.Stage}/{change.CommandOffset:X}/{change.FieldOffset}")))
                .Concat(content.DialogueEdits.Select(e => (e.Stage, e.Route, e.Scene)).Distinct().Select(s =>
                    ($"dialogue:{s.Stage}/{s.Route}/{s.Scene}", $"Dialogue {s.Stage}/{s.Route}/{s.Scene + 1}")));
            foreach (var (key, label) in entries)
            {
                if (owners.TryGetValue(key, out var other))
                    return Loc.F("Conflito entre {0} e {1}: {2}. Desmarque um deles.", other.DisplayName, mod.DisplayName, label);
                owners.Add(key, mod);
            }
        }
        return null;
    }
}

