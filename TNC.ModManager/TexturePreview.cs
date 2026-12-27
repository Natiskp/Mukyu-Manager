using BCnEncoder.Decoder;
using BCnEncoder.Shared.ImageFiles;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

internal sealed record TexturePreview(BitmapSource Image, string Details)
{
    internal static TexturePreview Read(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x20534444) throw new InvalidDataException("DDS");
        stream.Position = 12;
        int height = reader.ReadInt32(), width = reader.ReadInt32();
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
            throw new InvalidDataException("DDS dimensions");
        stream.Position = 0;
        var dds = DdsFile.Load(stream);
        var decoder = new BcDecoder();
        decoder.Options.IsParallel = false;
        var pixels = decoder.Decode(dds);
        double scale = Math.Min(1, limit / (double)Math.Max(width, height));
        int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
        byte[] bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var p = pixels[(y * height / h) * width + x * width / w];
            int i = (y * w + x) * 4;
            bgra[i] = p.b; bgra[i+1] = p.g; bgra[i+2] = p.r; bgra[i+3] = p.a;
        }
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
        bitmap.Freeze();
        return new TexturePreview(bitmap, $"{width} × {height} • {decoder.GetFormat(dds)}");
    }

    internal static TexturePreview Extract(string data, TextureEntry entry, int limit)
    {
        var dir = Directory.CreateTempSubdirectory("MukyuPreview-");
        try
        {
            var path = Path.Combine(dir.FullName, entry.Name);
            TextureCatalog.Export(data, entry, path);
            return Read(path, limit);
        }
        finally { dir.Delete(true); }
    }
}

