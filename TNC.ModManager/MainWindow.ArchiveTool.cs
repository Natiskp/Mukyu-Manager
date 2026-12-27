using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private enum ArchiveToolState { Waiting, Downloading, Ready, Failed }
    private ArchiveToolState archiveToolState;
    private string? archiveToolError;

    private async Task PrepareArchiveToolAsync()
    {
        if (archiveToolState == ArchiveToolState.Downloading) return;
        archiveToolState = ArchiveToolState.Downloading;
        archiveToolError = null;
        RefreshArchiveToolStatus();
        try
        {
            await Task.Run(ArchiveTool.EnsureAsync);
            archiveToolState = ArchiveToolState.Ready;
        }
        catch (Exception ex)
        {
            archiveToolState = ArchiveToolState.Failed;
            archiveToolError = ex.Message;
        }
        if (IsLoaded) RefreshArchiveToolStatus();
    }

    private void RefreshArchiveToolStatus()
    {
        if (ArchiveToolStatus == null) return;
        ArchiveToolStatus.Text = Loc.T(archiveToolState switch
        {
            ArchiveToolState.Ready => "Ferramenta DAT pronta.",
            ArchiveToolState.Failed => "A instalação da ferramenta DAT falhou.",
            ArchiveToolState.Downloading => "Verificando e preparando a ferramenta DAT…",
            _ => "Aguardando a ferramenta DAT."
        });
        if (archiveToolState == ArchiveToolState.Failed && !string.IsNullOrEmpty(archiveToolError))
            ArchiveToolStatus.Text += "\n" + archiveToolError;
        ArchiveToolStatus.SetResourceReference(TextBlock.ForegroundProperty, archiveToolState switch
        {
            ArchiveToolState.Ready => "StatusOk",
            ArchiveToolState.Failed => "StatusWarn",
            _ => "TextMuted"
        });
        RetryArchiveToolButton.Visibility = archiveToolState == ArchiveToolState.Failed ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RetryArchiveTool_Click(object sender, RoutedEventArgs e) => await PrepareArchiveToolAsync();
}
