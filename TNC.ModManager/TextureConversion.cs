using BCnEncoder.Decoder;
using BCnEncoder.Encoder;
using BCnEncoder.Shared.ImageFiles;
using System.IO;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

internal static class TextureConversion
{
    internal static void ExportPng(string data, TextureEntry entry, string destination)
    {
        WritePng(TexturePreview.Extract(data, entry, 16384).Image, destination);
    }

    internal static void ExportPng(string path, string destination) =>
        WritePng(TexturePreview.Read(path, 16384).Image, destination);

    internal static void WritePng(BitmapSource image, string destination)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new MemoryStream();
        encoder.Save(output);
        FileUtil.WriteAtomic(destination, output.ToArray());
    }

    internal static void ImportPng(string original, string png, string destination, IProgress<BCnEncoder.Shared.ProgressElement>? progress = null)
    {
        using var input = File.OpenRead(original);
        using var reader = new BinaryReader(input);
        if (reader.ReadUInt32() != 0x20534444) throw new InvalidDataException("DDS");
        input.Position = 12;
        int height = reader.ReadInt32(), width = reader.ReadInt32();
        input.Position = 28;
        int mipMaps = Math.Max(1, reader.ReadInt32());
        input.Position = 84;
        int headerSize = reader.ReadUInt32() == 0x30315844 ? 148 : 128;
        input.Position = 0;
        byte[] header = reader.ReadBytes(headerSize);
        input.Position = 0;
        var dds = DdsFile.Load(input);
        var decoder = new BcDecoder();

        using var pngStream = File.OpenRead(png);
        var frame = new PngBitmapDecoder(pngStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        if (frame.PixelWidth != width || frame.PixelHeight != height)
            throw new InvalidDataException(Loc.English ? $"PNG must be {width} × {height} pixels." : $"O PNG deve ter {width} × {height} pixels.");

        var bitmap = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[checked(width * height * 4)];
        bitmap.CopyPixels(pixels, width * 4, 0);

        var encoder = new BcEncoder(decoder.GetFormat(dds));
        encoder.Options.Progress = progress;
        encoder.Options.IsParallel = true;
        encoder.Options.TaskCount = Math.Min(2, Environment.ProcessorCount);
        encoder.OutputOptions.Quality = CompressionQuality.Fast;
        encoder.OutputOptions.GenerateMipMaps = mipMaps > 1;
        encoder.OutputOptions.MaxMipMapLevel = mipMaps;
        var levels = encoder.EncodeToRawBytes(pixels, width, height, BCnEncoder.Encoder.PixelFormat.Bgra32);
        if (levels.Length != mipMaps || headerSize + levels.Sum(level => (long)level.Length) != input.Length)
            throw new InvalidDataException(Loc.English ? "Unsupported DDS layout." : "Estrutura DDS incompatível com a conversão automática.");

        using (var output = File.Create(destination))
        {
            output.Write(header);
            foreach (var level in levels) output.Write(level);
        }
        TextureCatalog.Validate(original, destination);
    }
}


