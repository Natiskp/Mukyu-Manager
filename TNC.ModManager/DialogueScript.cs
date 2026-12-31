using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TNC.ModManager;

public sealed record DialogueEdit(int Stage, string Route, int Scene, string AnchorKey, string Id,
    string FirstLine, string SecondLine, int? MusicSlot = null, int? PortraitExpression = null)
{
    public bool IsMusic => MusicSlot.HasValue;
    public bool IsPortrait => PortraitExpression.HasValue;
    public bool IsBox => !IsMusic && !IsPortrait;
    internal string Key(int line) => $"ST_MSG{Stage}_MX{Id}_{line}";
}

internal sealed record DialogueMusicCue(int Stage, string Route, int Scene, string? AnchorKey, int Slot);
internal sealed record DialoguePortraitCue(int Scene, string? AnchorKey, int Side, int State, int Time, bool AfterLast = false);

internal static class DialogueScript
{
    internal const string PatchName = "dialogue-patch.json";
    private sealed record Command(ushort Time, byte Opcode, byte[] Payload)
    {
        internal string? Key => Opcode is 3 or 8 && Payload.Length > 4
            ? Encoding.ASCII.GetString(Payload, 4, Payload.Length - 4).TrimEnd('\0') : null;
    }

    internal static List<DialogueEdit> ReadPatch(string path)
    {
        var edits = JsonSerializer.Deserialize<List<DialogueEdit>>(File.ReadAllText(path)) ?? throw new InvalidDataException(path);
        Validate(edits);
        return edits;
    }

    internal static void Validate(IReadOnlyCollection<DialogueEdit> edits)
    {
        if (edits.Count > 1000 || edits.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count() != edits.Count)
            throw new InvalidDataException(Loc.T("Alteração de diálogo inválida."));
        foreach (var edit in edits)
        {
            if (edit.Stage is < 1 or > 7 || edit.Route is not ("Reimu" or "Marisa") ||
                edit.Scene is < 0 or > 9 || edit.Id == null || !Regex.IsMatch(edit.Id, "^[A-F0-9]{8}$") ||
                edit.AnchorKey == null || !Regex.IsMatch(edit.AnchorKey, $@"^ST_MSG{edit.Stage}_[A-Z0-9_]+$") ||
                edit.FirstLine == null || edit.SecondLine == null ||
                edit.FirstLine.Contains('\0') || edit.SecondLine.Contains('\0') ||
                edit.FirstLine.Length > 1000 || edit.SecondLine.Length > 1000 ||
                edit.MusicSlot is int slot && (slot < -1 || slot > (edit.Stage == 7 ? 2 : 1)) ||
                edit.PortraitExpression is int expression && (expression is < 0 or > 5 || edit.IsMusic))
                throw new InvalidDataException(Loc.T("Alteração de diálogo inválida."));
        }
    }

    private static (int[] Offsets, Dictionary<int, List<Command>> Scenes) Read(byte[] bytes)
    {
        if (bytes.Length < 4) throw new InvalidDataException("MSG");
        int count = BitConverter.ToInt32(bytes, 0);
        if (count < 11 || count > 64 || bytes.Length < 4 + count * 4) throw new InvalidDataException("MSG");
        var offsets = Enumerable.Range(0, count).Select(i => BitConverter.ToInt32(bytes, 4 + i * 4)).ToArray();
        if (offsets.Any(o => o < 4 + count * 4 || o >= bytes.Length)) throw new InvalidDataException("MSG");
        var starts = offsets.Distinct().Order().ToArray();
        var scenes = new Dictionary<int, List<Command>>();
        for (int j = 0; j < starts.Length; j++)
        {
            int position = starts[j], end = j + 1 < starts.Length ? starts[j + 1] : bytes.Length;
            var commands = new List<Command>();
            while (position < end)
            {
                if (position + 4 > end) throw new InvalidDataException("MSG command");
                int length = bytes[position + 3];
                if (position + 4 + length > end) throw new InvalidDataException("MSG command");
                commands.Add(new(BitConverter.ToUInt16(bytes, position), bytes[position + 2],
                    bytes.AsSpan(position + 4, length).ToArray()));
                position += 4 + length;
            }
            scenes.Add(starts[j], commands);
        }
        return (offsets, scenes);
    }

    internal static List<DialogueMusicCue> MusicCues(byte[] data, int stage)
    {
        var (offsets, scenes) = Read(data);
        var result = new List<DialogueMusicCue>();
        for (int slot = 0; slot < offsets.Length; slot++)
        {
            int start = slot < 10 ? 0 : 10;
            if (offsets.Take(slot).Skip(start).Contains(offsets[slot])) continue;
            string? anchor = null;
            foreach (var command in scenes[offsets[slot]])
            {
                if (command.Key is { Length: > 0 } key) anchor = key;
                if (command.Opcode == 7 && command.Payload.Length == 4)
                    result.Add(new(stage, start == 0 ? "Reimu" : "Marisa", slot - start, anchor,
                        BitConverter.ToInt32(command.Payload)));
            }
        }
        return result;
    }

    internal static List<DialoguePortraitCue> PortraitCues(byte[] data, string route)
    {
        var (offsets, scenes) = Read(data);
        int start = route == "Reimu" ? 0 : 10;
        int end = Math.Min(start + 10, offsets.Length);
        var result = new List<DialoguePortraitCue>();
        for (int slot = start; slot < end; slot++)
        {
            if (offsets.Take(slot).Skip(start).Contains(offsets[slot])) continue;
            int scene = slot - start;
            string? visible = null;
            var pending = new List<(int Side, int State, int Time)>();
            foreach (var command in scenes[offsets[slot]])
            {
                if (command.Opcode == 4) visible = null;
                if (command.Key is { Length: > 0 } key)
                {
                    visible = key;
                    foreach (var item in pending) result.Add(new(scene, key, item.Side, item.State, item.Time));
                    pending.Clear();
                }
                if (command.Opcode != 5 || command.Payload.Length != 4) continue;
                int side = BitConverter.ToUInt16(command.Payload, 0);
                int state = BitConverter.ToUInt16(command.Payload, 2);
                if (side > 1 || state > 5) continue;
                if (visible == null) pending.Add((side, state, command.Time));
                else result.Add(new(scene, visible, side, state, command.Time));
            }
            foreach (var item in pending) result.Add(new(scene, null, item.Side, item.State, item.Time, true));
        }
        return result;
    }

    internal static int TrackNumber(int stage, int slot) => slot == -1 ? 0 :
        slot == 2 && stage == 7 ? 16 : stage * 2 + slot;

    internal static void Patch(string path, int stage, IReadOnlyCollection<DialogueEdit> edits) =>
        File.WriteAllBytes(path, Patch(File.ReadAllBytes(path), stage, edits));

    internal static byte[] Patch(byte[] source, int stage, IReadOnlyCollection<DialogueEdit> edits)
    {
        Validate(edits);
        var (offsets, scenes) = Read(source);
        foreach (var group in edits.Where(e => e.Stage == stage).GroupBy(e => (e.Route, e.Scene)))
        {
            int slot = (group.Key.Route == "Reimu" ? 0 : 10) + group.Key.Scene;
            if (slot >= offsets.Length) throw new InvalidDataException("MSG scene");
            var commands = scenes[offsets[slot]].ToList();
            // Break an alias when editing a distinct dialogue slot.
            int sceneId = scenes.Keys.Max() + 1;
            if (offsets.Count(o => o == offsets[slot]) > 1)
            {
                int original = offsets[slot];
                for (int i = 0; i < offsets.Length; i++)
                    if (offsets[i] == original && (i < 10) == (slot < 10)) offsets[i] = sceneId;
                scenes.Add(sceneId, commands);
            }
            else scenes[offsets[slot]] = commands;

            var pending = group.Where(edit => !edit.IsPortrait).ToList();
            while (pending.Count > 0)
            {
                var ready = pending.Where(e => commands.Any(c => c.Key == e.AnchorKey)).ToArray();
                if (ready.Length == 0) throw new InvalidDataException(Loc.T("Fala original não encontrada."));
                var anchors = ready.GroupBy(e => FindAnchor(commands, e.AnchorKey))
                    .OrderByDescending(g => g.Key).ToArray();
                foreach (var anchor in anchors)
                    Insert(commands, anchor.Key, anchor.ToArray());
                foreach (var edit in ready) pending.Remove(edit);
            }

            foreach (var portrait in group.Where(edit => edit.IsPortrait))
                ApplyPortrait(commands, portrait);
        }

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(offsets.Length);
        writer.Write(new byte[offsets.Length * 4]);
        var newOffsets = new Dictionary<int, int>();
        // Serialize in original physical order, then any new scenes.
        foreach (var scene in scenes.OrderBy(s => s.Key))
        {
            if (!offsets.Contains(scene.Key)) continue;
            newOffsets.Add(scene.Key, checked((int)output.Position));
            foreach (var command in scene.Value)
            {
                writer.Write(command.Time);
                writer.Write(command.Opcode);
                writer.Write(checked((byte)command.Payload.Length));
                writer.Write(command.Payload);
            }
        }
        output.Position = 4;
        foreach (int offset in offsets) writer.Write(newOffsets[offset]);
        return output.ToArray();
    }

    private static int FindAnchor(List<Command> commands, string key)
    {
        int index = commands.FindIndex(c => c.Key == key);
        if (index < 0) throw new InvalidDataException(Loc.T("Fala original não encontrada.") + " " + key);
        // Text line 0 and line 1 form a single box, even if their timestamps differ.
        if (index + 1 < commands.Count && key.EndsWith("_0", StringComparison.Ordinal) &&
            commands[index + 1].Key == key[..^1] + "1") index++;
        return index;
    }

    private static Command Line(ushort time, byte[] template, string key, ushort line)
    {
        byte[] encoded = Encoding.ASCII.GetBytes(key);
        int length = (4 + encoded.Length + 1 + 3) & ~3;
        var payload = new byte[length];
        Array.Copy(template, payload, 4);
        BitConverter.GetBytes(line).CopyTo(payload, 2);
        encoded.CopyTo(payload, 4);
        return new(time, 3, payload);
    }

    private static void ApplyPortrait(List<Command> commands, DialogueEdit edit)
    {
        int selected = commands.FindIndex(c => c.Key == edit.AnchorKey);
        if (selected < 0 || commands[selected].Opcode != 3)
            throw new InvalidDataException(Loc.T("Selecione uma fala de personagem."));
        int side = BitConverter.ToUInt16(commands[selected].Payload, 0);
        if (side > 1) throw new InvalidDataException(Loc.T("Selecione uma fala de personagem."));

        int start = selected;
        if (edit.AnchorKey.EndsWith("_1", StringComparison.Ordinal) && selected > 0 &&
            commands[selected - 1].Key == edit.AnchorKey[..^1] + "0" &&
            BitConverter.ToUInt16(commands[selected - 1].Payload, 0) == side)
            start--;
        int boundary = FindAnchor(commands, commands[start].Key!) + 1;
        // A wait can finish while the same dialogue box remains on screen.
        // Keep the portrait until another box begins or the scene ends.
        while (boundary < commands.Count && commands[boundary].Opcode is not (0 or 3 or 8))
            boundary++;
        bool hasNextBox = boundary < commands.Count && commands[boundary].Opcode is 3 or 8;

        bool IsSideExpression(Command command) => command.Opcode == 2 && command.Payload.Length == 4 &&
            BitConverter.ToUInt16(command.Payload, 0) == side;
        int original = 0;
        for (int i = 0; i < boundary; i++)
            if (IsSideExpression(commands[i])) original = BitConverter.ToUInt16(commands[i].Payload, 2);

        Command Expression(ushort time, int value)
        {
            byte[] payload = new byte[4];
            BitConverter.GetBytes((ushort)side).CopyTo(payload, 0);
            BitConverter.GetBytes((ushort)value).CopyTo(payload, 2);
            return new(time, 2, payload);
        }

        // Preserve the chosen expression across every command that belongs to
        // the visible box, including waits and transitions before the next text.
        for (int i = start; i < boundary; i++)
            if (IsSideExpression(commands[i]))
                commands[i] = Expression(commands[i].Time, edit.PortraitExpression!.Value);

        commands.Insert(start, Expression(commands[start].Time, edit.PortraitExpression!.Value));
        boundary++;
        // In the last box there is no later dialogue to restore. Otherwise
        // restore on the timestamp of the next text, before it appears.
        if (hasNextBox)
            commands.Insert(boundary, Expression(commands[boundary].Time, original));
    }

    private static void Insert(List<Command> commands, int anchor, DialogueEdit[] edits)
    {
        var original = commands[anchor];
        var music = edits.Where(e => e.IsMusic).ToArray();
        var boxes = edits.Where(e => e.IsBox).ToArray();
        if (boxes.Length > 0 && original.Opcode != 3) throw new InvalidDataException(Loc.T("Selecione uma fala de personagem."));
        int after = anchor + 1;
        foreach (var cue in music)
            commands.Insert(after++, new(original.Time, 7, BitConverter.GetBytes(cue.MusicSlot!.Value)));
        if (boxes.Length == 0) return;

        // A new box starts after the original wait, before the next scene command.
        int boundary = after;
        while (boundary < commands.Count && commands[boundary].Opcode is 2 or 5 or 7)
            boundary++;
        if (boundary >= commands.Count || commands[boundary].Opcode != 4)
            commands.Insert(boundary, new(original.Time, 4, BitConverter.GetBytes(300)));
        var wait = commands[boundary];
        int insertion = boundary + 1;
        ushort firstTime = checked((ushort)(wait.Time + 1));
        for (int i = insertion; i < commands.Count; i++)
        {
            var command = commands[i];
            if (command.Opcode == 0 && command.Time == 0) continue;
            commands[i] = command with { Time = checked((ushort)(command.Time + boxes.Length)) };
        }
        foreach (var (box, index) in boxes.Select((value, index) => (value, index)))
        {
            ushort time = checked((ushort)(firstTime + index));
            commands.Insert(insertion++, Line(time, original.Payload, box.Key(0), 0));
            commands.Insert(insertion++, Line(time, original.Payload, box.Key(1), 1));
            commands.Insert(insertion++, new(time, 4, BitConverter.GetBytes(300)));
        }
    }
}
