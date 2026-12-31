using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TNC.ModManager;

internal sealed record SpriteSetImportPlan(Dictionary<int, string> Files, int[] Missing, string[] Ignored);

internal static class SpriteSetExport
{
    internal static string Export(string parent, TextureEntry entry, SpriteAnimation animation, IReadOnlyList<BitmapSource> images)
    {
        string stem = Path.GetFileNameWithoutExtension(entry.Name);
        string folderName = $"{stem}-anim-{animation.Script:000}";
        string folder = Path.Combine(parent, folderName);
        for (int suffix = 2; Directory.Exists(folder) || File.Exists(folder); suffix++)
            folder = Path.Combine(parent, $"{folderName}-{suffix}");
        Directory.CreateDirectory(folder);

        // Export the editable source cells once, in their first playback order.
        // Repeated or mirrored animation frames refer to the same source image.
        var cells = animation.Frames.Select(frame => frame.Cell).Distinct().ToArray();
        var written = new List<string>();
        try
        {
            for (int i = 0; i < cells.Length; i++)
            {
                int cell = cells[i];
                string path = Path.Combine(folder, FileName(i));
                TextureConversion.WritePng(images[cell], path);
                written.Add(path);
            }
            return folder;
        }
        catch
        {
            foreach (string path in written) File.Delete(path);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            throw;
        }
    }

    internal static SpriteSetImportPlan Inspect(string folder, TextureEntry entry, SpriteAnimation animation)
    {
        string folderName = new DirectoryInfo(folder).Name;
        var match = Regex.Match(folderName, @"^(.+)-anim-(\d+)(?:-\d+)?$", RegexOptions.IgnoreCase);
        if (match.Success && (!match.Groups[1].Value.Equals(Path.GetFileNameWithoutExtension(entry.Name), StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(match.Groups[2].Value, out int script) || script != animation.Script))
            throw new InvalidDataException(Loc.English ? "This folder belongs to a different sprite animation." : "Esta pasta pertence a outra animação de sprites.");

        var cells = animation.Frames.Select(frame => frame.Cell).Distinct().ToArray();
        var byNumber = new Dictionary<int, List<string>>();
        var ignored = new List<string>();
        foreach (string path in Directory.EnumerateFiles(folder, "*.png"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            bool valid = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int number);
            if (!valid)
            {
                // Also read folders exported by older Mukyu builds.
                var legacy = Regex.Match(name, @"^(\d+)-sprite-(\d+)$", RegexOptions.IgnoreCase);
                valid = legacy.Success && int.TryParse(legacy.Groups[1].Value, out number) &&
                    number >= 1 && number <= cells.Length && int.TryParse(legacy.Groups[2].Value, out int cell) &&
                    cells[number - 1] == cell;
            }

            if (!valid || number < 1 || number > cells.Length)
            {
                ignored.Add(Path.GetFileName(path));
                continue;
            }
            if (!byNumber.TryGetValue(number, out var paths))
                byNumber.Add(number, paths = []);
            paths.Add(path);
        }

        var files = new Dictionary<int, string>();
        var missing = new List<int>();
        for (int number = 1; number <= cells.Length; number++)
        {
            if (!byNumber.TryGetValue(number, out var paths) || paths.Count != 1)
            {
                missing.Add(number);
                if (paths != null) ignored.AddRange(paths.Select(path => Path.GetFileName(path)));
                continue;
            }
            files.Add(cells[number - 1], paths[0]);
        }
        return new(files, missing.ToArray(), ignored.Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    internal static Dictionary<int, BitmapSource> Read(SpriteSetImportPlan plan)
    {
        var result = new Dictionary<int, BitmapSource>();
        foreach (var (cell, path) in plan.Files)
        {
            using var input = File.OpenRead(path);
            var frame = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            frame.Freeze();
            result.Add(cell, frame);
        }
        return result;
    }

    internal static bool SamePixels(BitmapSource a, BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight) return false;
        int stride = a.PixelWidth * 4;
        byte[] first = new byte[checked(stride * a.PixelHeight)], second = new byte[first.Length];
        new FormatConvertedBitmap(a, PixelFormats.Bgra32, null, 0).CopyPixels(first, stride, 0);
        new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0).CopyPixels(second, stride, 0);
        return first.AsSpan().SequenceEqual(second);
    }

    private static string FileName(int index) => (index + 1).ToString(CultureInfo.InvariantCulture) + ".png";
}
