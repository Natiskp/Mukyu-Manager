using BCnEncoder.Decoder;
using BCnEncoder.Encoder;
using BCnEncoder.Shared.ImageFiles;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

internal static class DialoguePortraitTexture
{
    internal sealed record Layout(int Width, int Height, Int32Rect[] Cells);

    internal static Layout ReadLayout(string data, TextureEntry entry, int width, int height)
    {
        return ReadLayout(ReadAnimation(data, entry), entry, width, height);
    }

    internal static byte[] ReadAnimation(string data, TextureEntry entry)
    {
        string name = InterfaceCatalog.AnimationFileName(entry) ?? Path.GetFileNameWithoutExtension(entry.Name).Replace("_4k", "") + ".anm";
        var temp = Directory.CreateTempSubdirectory("MukyuPortraitLayout-");
        try
        {
            string path = Path.Combine(temp.FullName, name);
            TextureCatalog.Export(data, new TextureEntry(entry.Archive, name), path);
            return File.ReadAllBytes(path);
        }
        finally { temp.Delete(true); }
    }

    internal static Layout ReadLayout(byte[] bytes, TextureEntry entry, int width, int height)
    {
        if (bytes.Length < 72) throw new InvalidDataException(entry.Name);
        int count = BitConverter.ToInt32(bytes, 0);
        int nativeWidth = BitConverter.ToInt32(bytes, 12), nativeHeight = BitConverter.ToInt32(bytes, 16);
        if (count is < 1 or > 4096 || 64 + count * 4 > bytes.Length || nativeWidth <= 0 || nativeHeight <= 0) throw new InvalidDataException(entry.Name);
        var cells = new Int32Rect[count];
        for (int i = 0; i < count; i++)
        {
            int offset = BitConverter.ToInt32(bytes, 64 + 4 * i);
            if (offset < 0 || offset > bytes.Length - 20) throw new InvalidDataException(entry.Name);
            double sx = width / (double)nativeWidth, sy = height / (double)nativeHeight;
            int x = (int)Math.Round(BitConverter.ToSingle(bytes, offset + 4) * sx);
            int y = (int)Math.Round(BitConverter.ToSingle(bytes, offset + 8) * sy);
            int w = (int)Math.Round(BitConverter.ToSingle(bytes, offset + 12) * sx);
            int h = (int)Math.Round(BitConverter.ToSingle(bytes, offset + 16) * sy);
            if (x < 0 || y < 0 || w <= 0 || h <= 0 || x + w > width || y + h > height)
                throw new InvalidDataException(entry.Name);
            cells[i] = new Int32Rect(x, y, w, h);
        }
        return new(width, height, cells);
    }

    private static (int width, int height, int header, int blockBytes) ReadDds(byte[] bytes)
    {
        if (bytes.Length < 128 || BitConverter.ToUInt32(bytes, 0) != 0x20534444) throw new InvalidDataException("DDS");
        int width = BitConverter.ToInt32(bytes, 16), height = BitConverter.ToInt32(bytes, 12);
        int header = BitConverter.ToUInt32(bytes, 84) == 0x30315844 ? 148 : 128;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 ||
            width % 4 != 0 || height % 4 != 0 || BitConverter.ToInt32(bytes, 28) > 1)
            throw new InvalidDataException(Loc.T("Formato de retrato DDS incompatível."));
        int blocks = width / 4 * (height / 4);
        int blockBytes = (bytes.Length - header) / blocks;
        if (blockBytes is not (8 or 16) || bytes.Length != header + blocks * blockBytes)
            throw new InvalidDataException(Loc.T("Formato de retrato DDS incompatível."));
        return (width, height, header, blockBytes);
    }

    internal static int CellIndex(int selected, int? expression, int count) =>
        Math.Clamp(selected >= 0 ? selected : expression.GetValueOrDefault() % 2, 0, count - 1);

    internal static BitmapSource Crop(string data, TextureEntry entry, BitmapSource image, int index)
    {
        var layout = ReadLayout(data, entry, image.PixelWidth, image.PixelHeight);
        var result = new CroppedBitmap(image, layout.Cells[Math.Clamp(index, 0, layout.Cells.Length - 1)]);
        result.Freeze();
        return result;
    }

    internal static void ExportCell(string data, TextureEntry entry, string dds, int selected, int? expression, string output)
    {
        var image = TexturePreview.Read(dds, 16384).Image;
        var layout = ReadLayout(data, entry, image.PixelWidth, image.PixelHeight);
        var cell = new CroppedBitmap(image, layout.Cells[CellIndex(selected, expression, layout.Cells.Length)]);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(cell));
        using var stream = File.Create(output);
        encoder.Save(stream);
    }

    internal static void ReplaceCell(string data, TextureEntry entry, string dds, BitmapSource replacement,
        int selected, int? expression, string output)
    {
        byte[] bytes = File.ReadAllBytes(dds);
        var (width, height, header, blockBytes) = ReadDds(bytes);
        var layout = ReadLayout(data, entry, width, height);
        var cell = layout.Cells[CellIndex(selected, expression, layout.Cells.Length)];
        int x = cell.X / 4 * 4, y = cell.Y / 4 * 4;
        int right = (cell.X + cell.Width + 3) / 4 * 4, bottom = (cell.Y + cell.Height + 3) / 4 * 4;
        int regionWidth = right - x, regionHeight = bottom - y;
        var atlas = TexturePreview.Read(dds, 16384).Image;
        var originalCell = new CroppedBitmap(atlas, cell);
        var region = new CroppedBitmap(atlas, new Int32Rect(x, y, regionWidth, regionHeight));
        int stride = regionWidth * 4;
        var pixels = new byte[checked(stride * regionHeight)];
        region.CopyPixels(pixels, stride, 0);

        // PNGs exported by the manager match the cell ratio; other images are
        // fitted to the original visible character area, retaining transparency.
        var fit = new Int32Rect(0, 0, cell.Width, cell.Height);
        if (Math.Abs(replacement.PixelWidth / (double)replacement.PixelHeight - cell.Width / (double)cell.Height) > 0.01)
            fit = VisibleBounds(originalCell);
        double scale = Math.Min(fit.Width / (double)replacement.PixelWidth, fit.Height / (double)replacement.PixelHeight);
        var resized = new TransformedBitmap(replacement, new ScaleTransform(scale, scale));
        var converted = new FormatConvertedBitmap(resized, PixelFormats.Bgra32, null, 0);
        int imageWidth = Math.Min(fit.Width, converted.PixelWidth), imageHeight = Math.Min(fit.Height, converted.PixelHeight);
        var sourcePixels = new byte[checked(imageWidth * imageHeight * 4)];
        converted.CopyPixels(new Int32Rect(0, 0, imageWidth, imageHeight), sourcePixels, imageWidth * 4, 0);
        int cellX = cell.X - x, cellY = cell.Y - y;
        for (int row = 0; row < cell.Height; row++)
            Array.Clear(pixels, (cellY + row) * stride + cellX * 4, cell.Width * 4);
        int destX = cellX + fit.X + (fit.Width - imageWidth) / 2;
        int destY = cellY + fit.Y + (fit.Height - imageHeight) / 2;
        for (int row = 0; row < imageHeight; row++)
            Buffer.BlockCopy(sourcePixels, row * imageWidth * 4, pixels, (destY + row) * stride + destX * 4, imageWidth * 4);

        using var input = File.OpenRead(dds);
        var ddsFile = DdsFile.Load(input);
        var encoder = new BcEncoder(new BcDecoder().GetFormat(ddsFile));
        encoder.Options.IsParallel = true;
        encoder.Options.TaskCount = Math.Min(2, Environment.ProcessorCount);
        encoder.OutputOptions.Quality = CompressionQuality.Fast;
        encoder.OutputOptions.GenerateMipMaps = false;
        var compressed = encoder.EncodeToRawBytes(pixels, regionWidth, regionHeight, BCnEncoder.Encoder.PixelFormat.Bgra32);
        int sourceStride = regionWidth / 4 * blockBytes, destStride = width / 4 * blockBytes;
        if (compressed.Length != 1 || compressed[0].Length != sourceStride * (regionHeight / 4))
            throw new InvalidDataException(Loc.T("Formato de retrato DDS incompatível."));
        for (int row = 0; row < regionHeight / 4; row++)
            Buffer.BlockCopy(compressed[0], row * sourceStride, bytes, header + (y / 4 + row) * destStride + x / 4 * blockBytes, sourceStride);
        File.WriteAllBytes(output, bytes);
        TextureCatalog.Validate(dds, output);
    }

    internal static void RestoreCell(string data, TextureEntry entry, string source, string original, int index, string output)
    {
        TextureCatalog.Validate(original, source);
        byte[] bytes = File.ReadAllBytes(source), originalBytes = File.ReadAllBytes(original);
        var (width, height, header, blockBytes) = ReadDds(bytes);
        var layout = ReadLayout(data, entry, width, height);
        var cell = layout.Cells[index];
        var otherCells = layout.Cells.Where((_, i) => i != index).ToArray();
        var originalBlocks = new List<int>();
        bool sharedChanges = false;
        BitmapSource? originalImage = null, currentImage = null;

        for (int y = cell.Y / 4; y < (cell.Y + cell.Height + 3) / 4; y++)
        for (int x = cell.X / 4; x < (cell.X + cell.Width + 3) / 4; x++)
        {
            int offset = header + (y * (width / 4) + x) * blockBytes;
            if (bytes.AsSpan(offset, blockBytes).SequenceEqual(originalBytes.AsSpan(offset, blockBytes))) { originalBlocks.Add(offset); continue; }
            var block = new Int32Rect(x * 4, y * 4, 4, 4);
            bool preserve = false;
            foreach (var other in otherCells)
            {
                int left = Math.Max(other.X, block.X), top = Math.Max(other.Y, block.Y);
                int right = Math.Min(other.X + other.Width, block.X + 4);
                int bottom = Math.Min(other.Y + other.Height, block.Y + 4);
                if (right <= left || bottom <= top) continue;
                var intersection = new Int32Rect(left, top, right - left, bottom - top);
                originalImage ??= TexturePreview.Read(original, 16384).Image;
                currentImage ??= TexturePreview.Read(source, 16384).Image;
                int stride = intersection.Width * 4;
                byte[] a = new byte[stride * intersection.Height], b = new byte[a.Length];
                originalImage.CopyPixels(intersection, a, stride, 0);
                currentImage.CopyPixels(intersection, b, stride, 0);
                if (!VisiblePixelsEqual(a, b)) { preserve = true; break; }
            }
            if (preserve) sharedChanges = true;
            else originalBlocks.Add(offset);
        }

        if (sharedChanges)
        {
            originalImage ??= TexturePreview.Read(original, 16384).Image;
            ReplaceCell(data, entry, source, new CroppedBitmap(originalImage, cell), index, null, output);
            bytes = File.ReadAllBytes(output);
        }
        foreach (int offset in originalBlocks)
            Buffer.BlockCopy(originalBytes, offset, bytes, offset, blockBytes);
        File.WriteAllBytes(output, bytes);
    }

    private static bool VisiblePixelsEqual(byte[] a, byte[] b)
    {
        for (int i = 0; i < a.Length; i += 4)
        {
            if (a[i + 3] == 0 && b[i + 3] == 0) continue;
            if (!a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4))) return false;
        }
        return true;
    }

    private static Int32Rect VisibleBounds(BitmapSource bitmap)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        var pixels = new byte[checked(width * height * 4)];
        converted.CopyPixels(pixels, width * 4, 0);
        int left = width, right = -1, top = height, bottom = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (pixels[(y * width + x) * 4 + 3] < 24) continue;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        return right < left ? new Int32Rect(0, 0, width, height) : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    internal static int[] ChangedCells(string data, TextureEntry entry, string original, string modified)
    {
        byte[] before = File.ReadAllBytes(original), after = File.ReadAllBytes(modified);
        var (width, height, header, blockBytes) = ReadDds(before);
        if (before.Length != after.Length) throw new InvalidDataException(entry.Name);
        var layout = ReadLayout(data, entry, width, height);
        var changed = new List<int>();
        for (int i = 0; i < layout.Cells.Length; i++)
        {
            var cell = layout.Cells[i];
            int left = (cell.X + 3) / 4, right = (cell.X + cell.Width) / 4;
            int top = (cell.Y + 3) / 4, bottom = (cell.Y + cell.Height) / 4;
            int rowBytes = (right - left) * blockBytes;
            for (int y = top; y < bottom; y++)
            {
                int offset = header + (y * (width / 4) + left) * blockBytes;
                if (before.AsSpan(offset, rowBytes).SequenceEqual(after.AsSpan(offset, rowBytes))) continue;
                changed.Add(i);
                break;
            }
        }
        return changed.ToArray();
    }
}
