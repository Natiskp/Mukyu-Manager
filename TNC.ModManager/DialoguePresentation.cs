using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

internal sealed record PortraitMotion(Point? Start, Point? Target, int MoveFrames, double? Opacity, int FadeFrames);

internal sealed record DialoguePresentationAssets(BitmapSource Frame, Point FramePosition,
    Dictionary<(int Side, int State), PortraitMotion> Motions, Size FrameSize);

internal static class DialoguePresentation
{
    private sealed record AnimationInstruction(byte Opcode, byte[] Data);

    internal static DialoguePresentationAssets Load(string data, int stage, string route, string? language,
        IReadOnlyDictionary<TextureEntry, string> draftTextures)
    {
        var temp = Directory.CreateTempSubdirectory("MukyuPresentation-");
        try
        {
            string face = route == "Marisa" ? "face01a.anm" : "face00a.anm";
            string animation = Path.Combine(temp.FullName, face);
            TextureCatalog.Export(data, new TextureEntry("th06CM.dat", face), animation);
            var motions = ReadPortraitMotions(File.ReadAllBytes(animation));
            var supported = new[] { "de", "en", "es-419", "es-ES", "fr", "it", "pt-BR", "ru" };
            string frameName = supported.Contains(language) ? "msgframe_" + language : "msgframe";
            var texture = new TextureEntry("th06ST.dat", frameName + ".dds");
            var frame = draftTextures.TryGetValue(texture, out string? path) ? TexturePreview.Read(path, 1024).Image :
                TexturePreview.Extract(data, texture, 1024).Image;
            string frameAnm = Path.Combine(temp.FullName, frameName + ".anm");
            TextureCatalog.Export(data, new TextureEntry("th06ST.dat", frameName + ".anm"), frameAnm);
            var position = ReadScripts(File.ReadAllBytes(frameAnm)).Values.SelectMany(s => s)
                .FirstOrDefault(i => i.Opcode == 17 && i.Data.Length >= 12);
            var layout = DialoguePortraitTexture.ReadLayout(data, texture, frame.PixelWidth, frame.PixelHeight);
            var cell = layout.Cells[0];
            var frameImage = new CroppedBitmap(frame, cell);
            frameImage.Freeze();
            byte[] frameBytes = File.ReadAllBytes(frameAnm);
            int spriteOffset = BitConverter.ToInt32(frameBytes, 64);
            double spriteWidth = BitConverter.ToSingle(frameBytes, spriteOffset + 12);
            double spriteHeight = BitConverter.ToSingle(frameBytes, spriteOffset + 16);
            // The atlas is authored at a higher resolution than the editor viewport.
            double scale = 368 / spriteWidth;
            return new(frameImage, position != null ? ReadPoint(position.Data) : new Point(192, 392),
                motions, new Size(spriteWidth * scale, spriteHeight * scale));
        }
        finally { temp.Delete(true); }
    }
 
    internal static Dictionary<(int Side, int State), PortraitMotion> ReadPortraitMotions(byte[] bytes)
    {
        var result = new Dictionary<(int, int), PortraitMotion>();
        foreach (var (id, instructions) in ReadScripts(bytes))
        {
            if (id is not (0 or 2)) continue;
            int side = id / 2;
            int state = -1;
            Point? start = null, target = null;
            int move = 0, fade = 0;
            double? opacity = null;
            void Save()
            {
                if (state >= 0) result[(side, state)] = new(start, target, move, opacity, fade);
            }
            foreach (var instruction in instructions)
            {
                byte[] data = instruction.Data;
                if (instruction.Opcode == 22 && data.Length == 4)
                {
                    Save();
                    state = BitConverter.ToInt32(data, 0);
                    start = target = null;
                    move = fade = 0;
                    opacity = null;
                }
                else if (state >= 0)
                {
                    switch (instruction.Opcode)
                    {
                        case 17 when data.Length >= 12: start = ReadPoint(data); break;
                        case 19 when data.Length >= 16:
                            target = ReadPoint(data);
                            move = Math.Clamp(BitConverter.ToInt32(data, 12), 0, 600);
                            break;
                        case 12 when data.Length >= 8:
                            opacity = Math.Clamp(BitConverter.ToInt32(data, 0), 0, 255) / 255d;
                            fade = Math.Clamp(BitConverter.ToInt32(data, 4), 0, 600);
                            break;
                    }
                }
            }
            Save();
        }
        return result;
    }

    private static Point ReadPoint(byte[] data) => new(BitConverter.ToSingle(data, 0), BitConverter.ToSingle(data, 4));

    private static Dictionary<int, List<AnimationInstruction>> ReadScripts(byte[] bytes)
    {
        if (bytes.Length < 68) throw new InvalidDataException("ANM");
        int sprites = BitConverter.ToInt32(bytes, 0), scripts = BitConverter.ToInt32(bytes, 4);
        if (sprites is < 0 or > 64 || scripts is < 0 or > 64 || 64 + sprites * 4 + scripts * 8 > bytes.Length)
            throw new InvalidDataException("ANM");
        var result = new Dictionary<int, List<AnimationInstruction>>();
        for (int i = 0; i < scripts; i++)
        {
            int p = 64 + sprites * 4 + 8 * i;
            int id = BitConverter.ToInt32(bytes, p), offset = BitConverter.ToInt32(bytes, p + 4);
            int end = i + 1 < scripts ? BitConverter.ToInt32(bytes, p + 12) : bytes.Length;
            if (offset < 0 || end <= offset || end > bytes.Length) throw new InvalidDataException("ANM");
            var instructions = new List<AnimationInstruction>();
            while (offset + 4 <= end)
            {
                int length = bytes[offset + 3];
                if (offset + 4 + length > end) throw new InvalidDataException("ANM");
                instructions.Add(new(bytes[offset + 2], bytes.AsSpan(offset + 4, length).ToArray()));
                offset += 4 + length;
            }
            result.Add(id, instructions);
        }
        return result;
    }
}
