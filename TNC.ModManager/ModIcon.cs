using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TNC.ModManager
{
    /// <summary>
    /// Imagem (ícone) de um mod: um quadrado de pelo menos 64x64 pixels, guardado como
    /// icon.png (256x256 no máximo) na pasta do mod. Mods importados também podem trazer
    /// um icon.png/jpg/bmp ou cover.png/jpg/bmp na raiz.
    /// </summary>
    public static class ModIcon
    {
        public const int MinSize = 64;
        public const int MaxSize = 8192;
        public const long MaxBytes = 20L * 1024 * 1024;
        public const int StoredSize = 256;

        private const string StoredName = "icon.png";

        private static readonly string[] BaseNames = { "icon", "cover" };
        private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp" };

        private static IEnumerable<string> Candidates(string modFolder)
        {
            foreach (string baseName in BaseNames)
            {
                foreach (string extension in Extensions)
                    yield return Path.Combine(modFolder, baseName + extension);
            }
        }

        public static string? FindIconFile(string modFolder)
        {
            foreach (string path in Candidates(modFolder))
            {
                if (File.Exists(path))
                    return path;
            }

            return null;
        }

        // Lê a imagem e confere se serve: quadrada, de 64x64 até 8192x8192 e com até 20 MB.
        private static BitmapFrame Decode(string path)
        {
            var info = new FileInfo(path);

            if (info.Length > MaxBytes)
                throw new InvalidDataException(
                    Loc.T("A imagem é grande demais (o limite é de 20 MB)."));

            BitmapFrame frame;

            try
            {
                using FileStream stream = File.OpenRead(path);

                BitmapDecoder decoder = BitmapDecoder.Create(
                    stream,
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);

                frame = decoder.Frames[0];
            }
            catch (Exception)
            {
                throw new InvalidDataException(
                    Loc.T("Não foi possível ler a imagem. Use um arquivo PNG, JPG ou BMP."));
            }

            int width = frame.PixelWidth;
            int height = frame.PixelHeight;

            if (width != height)
                throw new InvalidDataException(
                    Loc.F("A imagem precisa ser quadrada (largura igual à altura). A sua tem {0}×{1} pixels.", width, height));

            if (width < MinSize)
                throw new InvalidDataException(
                    Loc.F("A imagem precisa ter pelo menos {0}×{1} pixels. A sua tem {2}×{3}.", MinSize, MinSize, width, height));

            if (width > MaxSize)
                throw new InvalidDataException(
                    Loc.F("A imagem é grande demais (o limite é {0}×{1} pixels). A sua tem {2}×{3}.", MaxSize, MaxSize, width, height));

            return frame;
        }

        /// <summary>Confere se a imagem serve; lança exceção com a explicação se não servir.</summary>
        public static void Validate(string path) => Decode(path);

        /// <summary>
        /// Valida a imagem, reduz para no máximo 256x256 e a grava como icon.png na pasta
        /// do mod, substituindo qualquer imagem anterior.
        /// </summary>
        public static void SaveToMod(string sourcePath, string modFolder)
        {
            BitmapFrame frame = Decode(sourcePath);

            BitmapSource output = frame;

            if (frame.PixelWidth > StoredSize)
            {
                double scale = StoredSize / (double)frame.PixelWidth;
                output = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(output));

            string temp = Path.Combine(modFolder, StoredName + ".tmp");

            try
            {
                using (FileStream stream = File.Create(temp))
                {
                    encoder.Save(stream);
                }

                string target = Path.Combine(modFolder, StoredName);

                foreach (string candidate in Candidates(modFolder))
                {
                    if (File.Exists(candidate) &&
                        !string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(candidate);
                    }
                }

                File.Move(temp, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        /// <summary>Carrega a imagem do mod para exibir; devolve null se não houver ou não servir.</summary>
        public static ImageSource? TryLoad(string modFolder)
        {
            try
            {
                string? path = FindIconFile(modFolder);

                if (path == null)
                    return null;

                Decode(path);

                var image = new BitmapImage();

                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                image.DecodePixelWidth = 96;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();

                return image;
            }
            catch
            {
                return null;
            }
        }
    }
}
