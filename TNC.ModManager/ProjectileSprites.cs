using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

internal static class ProjectileSprites
{
    internal static void Replace(string data, TextureEntry entry, string source, BitmapSource replacement, int index, string output)
        => ReplaceCells(data, entry, source, new Dictionary<int, BitmapSource> { [index] = replacement }, output);

    internal static void ReplaceCells(string data, TextureEntry entry, string source,
        IReadOnlyDictionary<int, BitmapSource> replacements, string output)
    {
        byte[] bytes = File.ReadAllBytes(source);
        int width = BitConverter.ToInt32(bytes, 16), height = BitConverter.ToInt32(bytes, 12);
        // Gameplay sprite atlases use tightly packed, uncompressed BGRA32.
        uint[] format = [0x41, 0, 32, 0x00ff0000, 0x0000ff00, 0x000000ff, 0xff000000];
        if (width <= 0 || height <= 0 || bytes.LongLength != 128L + 4L * width * height ||
            !format.SequenceEqual(Enumerable.Range(0, 7).Select(i => BitConverter.ToUInt32(bytes, 80 + i * 4))))
            throw new InvalidDataException(entry.ToString());
        var layout = DialoguePortraitTexture.ReadLayout(data, entry, width, height);
        foreach (var (index, replacement) in replacements)
        {
            var cell = layout.Cells[index];
            var scaled = new TransformedBitmap(replacement, new ScaleTransform(
                cell.Width / (double)replacement.PixelWidth, cell.Height / (double)replacement.PixelHeight));
            var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[cell.Width * cell.Height * 4];
            converted.CopyPixels(new Int32Rect(0, 0, cell.Width, cell.Height), pixels, cell.Width * 4, 0);
            for (int y = 0; y < cell.Height; y++)
                Buffer.BlockCopy(pixels, y * cell.Width * 4, bytes, 128 + ((cell.Y + y) * width + cell.X) * 4, cell.Width * 4);
        }
        File.WriteAllBytes(output, bytes);
        TextureCatalog.Validate(source, output);
    }

    internal static void Restore(string data, TextureEntry entry, string source, string original, int index, string output)
    {
        TextureCatalog.Validate(original, source);
        byte[] bytes = File.ReadAllBytes(source), originalBytes = File.ReadAllBytes(original);
        int width = BitConverter.ToInt32(bytes, 16), height = BitConverter.ToInt32(bytes, 12);
        if (bytes.LongLength != 128L + 4L * width * height)
            throw new InvalidDataException(entry.ToString());
        var cell = DialoguePortraitTexture.ReadLayout(data, entry, width, height).Cells[index];
        for (int y = 0; y < cell.Height; y++)
        {
            int offset = 128 + ((cell.Y + y) * width + cell.X) * 4;
            Buffer.BlockCopy(originalBytes, offset, bytes, offset, cell.Width * 4);
        }
        File.WriteAllBytes(output, bytes);
    }
}
