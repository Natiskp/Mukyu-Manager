using System.IO;
using System.Text.RegularExpressions;
using System.Windows;

namespace TNC.ModManager;

public partial class MainWindow
{
    private Dictionary<TextureEntry, int[]> dialoguePortraitMarks = new();
    private int dialogueMarksVersion;

    private bool IsDialoguePortraitChanged(DialogueLine line)
    {
        var sheets = DialogueCatalog.PortraitSheets(line);
        if (sheets.Length == 0) return false;

        int sheet = Math.Clamp(DialogueCatalog.SheetIndex(line) * 2, 0, sheets.Length - 2);
        int cell = DialogueCatalog.SingleCell(line.Face) ? 0 : line.Expression.GetValueOrDefault() % 2;
        return sheets.Skip(sheet).Take(2).Any(entry =>
            dialoguePortraitMarks.TryGetValue(entry, out var cells) && cells.Contains(cell));
    }

    private async void RefreshDialoguePortraitMarks()
    {
        int version = ++dialogueMarksVersion;
        savedPortraitThumbnails.Clear();
        savedPortraitThumbnailVersion++;
        var portraits = pendingTextures.Where(p => Regex.IsMatch(p.Entry.Name,
            @"^face\d{2}[a-c](_4k)?\.dds$", RegexOptions.IgnoreCase)).ToArray();
        var marks = new Dictionary<TextureEntry, int[]>();
        try
        {
            if (portraits.Length > 0)
            {
                string data = TextureData;
                marks = await RunTextureWork(() =>
                {
                    var result = new Dictionary<TextureEntry, int[]>();
                    var temp = Directory.CreateTempSubdirectory("MukyuPortraitMarks-");
                    try
                    {
                        foreach (var portrait in portraits)
                        {
                            try
                            {
                                string originalData = GameText.OriginalArchiveDirectory(data, AppDataFolder, portrait.Entry.Archive);
                                string original = Path.Combine(temp.FullName, portrait.Entry.Name);
                                TextureCatalog.Export(originalData, portrait.Entry, original);
                                result.Add(portrait.Entry, DialoguePortraitTexture.ChangedCells(originalData, portrait.Entry, original, portrait.Path));
                            }
                            catch (IOException) { result[portrait.Entry] = [0, 1]; }
                            catch (InvalidDataException) { result[portrait.Entry] = [0, 1]; }
                        }
                        return result;
                    }
                    finally { temp.Delete(true); }
                });
            }
        }
        catch (Exception ex)
        {
            if (version == dialogueMarksVersion) DialogueStatus.Text = ex.Message;
            return;
        }
        if (version != dialogueMarksVersion) return;
        dialoguePortraitMarks = marks;
        if (!dialogueMode) return;

        if (DialogueChangedOnly.IsChecked == true) ShowGameText();
        else
            foreach (var row in GameTextGrid.Items.OfType<TextRow>())
                if (visibleDialogueLines.TryGetValue(row.Key, out var line))
                    row.PortraitChanged = IsDialoguePortraitChanged(line);
        RefreshSavedPortraitThumbnails();
    }

    private void DialogueChangedFilter_Click(object sender, RoutedEventArgs e) => ShowGameText();
}
