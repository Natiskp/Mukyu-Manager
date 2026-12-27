using System.IO;
using System.Net.Http;

namespace TNC.ModManager;

internal static class ArchiveTool
{
    internal const string FileName = "thdat-nc.exe";
    internal const string ExpectedSha256 = "EE83919135BA4EF5C571582B4BB473AD62FA7ABDD2BF07847829EA9EF26242A4";
    private const int ExpectedLength = 739840;
    private const string DownloadUrl = "https://raw.githubusercontent.com/Renko6626/thdat-nc/3c0fe9142b106c4098c257db811bca2cf90adce3/bin/windows-x86_64/thdat-nc.exe";
    private static readonly SemaphoreSlim InstallGate = new(1);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static string InstalledPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MukyuManager", "Tools", FileName);

    private static bool IsVerified(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length == ExpectedLength &&
                FileUtil.HashFile(path) == ExpectedSha256;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static async Task<string> EnsureAsync()
    {
        await InstallGate.WaitAsync().ConfigureAwait(false);
        try
        {
            string installed = InstalledPath;
            foreach (string candidate in new[]
            {
                Path.Combine(AppContext.BaseDirectory, FileName),
                installed,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", FileName)
            })
                if (IsVerified(candidate)) return candidate;

            try
            {
                await DownloadVerifiedAsync(installed).ConfigureAwait(false);
                return installed;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                throw new IOException(Loc.T("Não foi possível instalar o thdat-nc. Verifique a conexão e tente novamente.") + " " + ex.Message, ex);
            }
        }
        finally { InstallGate.Release(); }
    }

    internal static async Task DownloadVerifiedAsync(string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var response = await Client.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != ExpectedLength)
                throw new InvalidDataException(Loc.T("Tamanho inesperado do thdat-nc."));
            await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buffer = new byte[65536];
                int total = 0, read;
                while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
                {
                    total += read;
                    if (total > ExpectedLength) throw new InvalidDataException(Loc.T("Tamanho inesperado do thdat-nc."));
                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
            }

            if (!IsVerified(temp)) throw new InvalidDataException(Loc.T("A verificação de integridade do thdat-nc falhou."));
            if (!IsVerified(destination)) File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
