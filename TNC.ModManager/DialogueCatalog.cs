using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TNC.ModManager;

internal sealed record DialogueLine(int Stage, string Route, int Scene, int Order, string Key, string Speaker, int? Expression, string? Face, int Time = 0);

internal static class DialogueCatalog
{
    internal static List<DialogueLine> Read(string data)
    {
        var lines = new List<DialogueLine>();
        var temp = Directory.CreateTempSubdirectory("MukyuDialogue-");
        try
        {
            for (int stage = 1; stage <= 7; stage++)
            {
                var entry = new TextureEntry("th06ST.dat", $"msg{stage}.dat");
                string path = Path.Combine(temp.FullName, entry.Name);
                TextureCatalog.Export(data, entry, path);
                lines.AddRange(Parse(File.ReadAllBytes(path), stage));
            }
            return lines;
        }
        finally { temp.Delete(true); }
    }

    internal static List<DialogueMusicCue> ReadMusic(string data)
    {
        var cues = new List<DialogueMusicCue>();
        var temp = Directory.CreateTempSubdirectory("MukyuDialogueMusic-");
        try
        {
            for (int stage = 1; stage <= 7; stage++)
            {
                var entry = new TextureEntry("th06ST.dat", $"msg{stage}.dat");
                string path = Path.Combine(temp.FullName, entry.Name);
                TextureCatalog.Export(data, entry, path);
                cues.AddRange(DialogueScript.MusicCues(File.ReadAllBytes(path), stage));
            }
            return cues;
        }
        finally { temp.Delete(true); }
    }

    internal static List<DialogueLine> Parse(byte[] bytes, int stage)
    {
        if (bytes.Length < 4) throw new InvalidDataException($"msg{stage}.dat");
        int count = BitConverter.ToInt32(bytes, 0);
        if (count < 11 || count > 64 || bytes.Length < 4 + count * 4)
            throw new InvalidDataException($"msg{stage}.dat");
        var offsets = Enumerable.Range(0, count).Select(i => BitConverter.ToInt32(bytes, 4 + i * 4)).ToArray();
        if (offsets.Any(o => o < 4 + count * 4 || o >= bytes.Length))
            throw new InvalidDataException($"msg{stage}.dat");
        var result = new List<DialogueLine>();
        for (int slot = 0; slot < offsets.Length; slot++)
        {
            int routeStart = slot < 10 ? 0 : 10;
            if (offsets.Take(slot).Skip(routeStart).Contains(offsets[slot])) continue;
            string route = slot < 10 ? "Reimu" : "Marisa";
            int scene = slot - routeStart;
            int offset = offsets[slot];
            int end = offsets.Where(o => o > offset).DefaultIfEmpty(bytes.Length).Min();
            int?[] expressions = [null, null];
            List<int>[] activeRows = [[], []];
            int order = 0;
            while (offset + 4 <= end)
            {
                int opcode = bytes[offset + 2], size = bytes[offset + 3];
                int payload = offset + 4;
                if (payload + size > end) throw new InvalidDataException($"msg{stage}.dat");
                if (opcode == 2 && size == 4)
                {
                    int side = BitConverter.ToUInt16(bytes, payload);
                    if (side < 2)
                    {
                        expressions[side] = BitConverter.ToUInt16(bytes, payload + 2);
                        foreach (int row in activeRows[side])
                            result[row] = result[row] with { Expression = expressions[side] };
                    }
                }
                if (opcode == 4) { activeRows[0].Clear(); activeRows[1].Clear(); }
                if (opcode is 3 or 8 && size > 4)
                {
                    int side = BitConverter.ToUInt16(bytes, payload);
                    string key = Encoding.ASCII.GetString(bytes, payload + 4, size - 4).TrimEnd('\0');
                    if (Regex.IsMatch(key, $@"^ST_MSG{stage}_[A-Z0-9_]+$"))
                    {
                        var (speaker, face) = Speaker(stage, scene, route, side, opcode);
                        if (opcode == 3 && side < 2)
                        {
                            if (BitConverter.ToUInt16(bytes, payload + 2) == 0) activeRows[side].Clear();
                            activeRows[side].Add(result.Count);
                        }
                        result.Add(new(stage, route, scene, ++order, key, speaker,
                            opcode == 3 && side < 2 ? expressions[side] : null, face, BitConverter.ToUInt16(bytes, offset)));
                    }
                }
                offset = payload + size;
            }
        }
        return result;
    }

    private static (string Speaker, string? Face) Speaker(int stage, int scene, string route, int side, int opcode)
    {
        if (opcode == 8) return ("Apresentação", null);
        if (side == 0) return (route, route == "Reimu" ? "face00" : "face01");
        if (side != 1) return ("Interlocutor", null);
        return stage switch
        {
            1 => ("Rumia", "face03"),
            2 => ("Cirno", "face05"),
            3 => ("Hong Meiling", "face06"),
            4 => ("Patchouli", "face08"),
            5 => ("Sakuya", "face09"),
            6 when scene == 2 => ("Sakuya", "face09"),
            6 => ("Remilia", "face10"),
            7 when scene == 2 => ("Patchouli", "face08"),

            7 => ("Flandre", "face12"),
            _ => ("Interlocutor", null)
        };
    }

    internal static int SheetIndex(DialogueLine line) => Math.Max(0, line.Expression.GetValueOrDefault() / 2);

    internal static bool SingleCell(string? face) => face is "face10" or "face12";

    internal static TextureEntry[] PortraitSheets(DialogueLine line)
    {
        string[] faces = line.Face != null ? [line.Face] : [];
        return faces.SelectMany(face =>
        {
            int count = face is "face05" ? 1 : face is "face00" or "face01" or "face12" ? 3 : 2;
            string archive = face is "face00" or "face01" ? "th06CM.dat" : "th06ST.dat";
            return Enumerable.Range(0, count).SelectMany(i =>
            {
                string name = face + (char)('a' + i);
                return new[] { new TextureEntry(archive, name + ".dds"), new TextureEntry(archive, name + "_4k.dds") };
            });
        }).ToArray();
    }
}
