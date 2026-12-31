using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

public partial class MainWindow
{
    private readonly Dictionary<(TextureEntry Entry, int Cell), BitmapSource> savedPortraitThumbnails = new();
    private int savedPortraitThumbnailVersion;

    private DialogueEdit? SavedPortraitEdit(DialogueLine line)
    {
        var direct = pendingDialogueEdits.LastOrDefault(e => e.IsPortrait && e.Stage == line.Stage &&
            e.Route == line.Route && e.Scene == line.Scene && e.AnchorKey == line.Key);
        if (direct != null) return direct;
        if (!line.Key.EndsWith("_0", StringComparison.Ordinal) && !line.Key.EndsWith("_1", StringComparison.Ordinal)) return null;
        string otherKey = line.Key[..^1] + (line.Key.EndsWith("_0", StringComparison.Ordinal) ? "1" : "0");
        var other = dialogueLines?.FirstOrDefault(l => l.Stage == line.Stage && l.Route == line.Route &&
            l.Scene == line.Scene && l.Key == otherKey && l.Speaker == line.Speaker);
        return other == null ? null : pendingDialogueEdits.LastOrDefault(e => e.IsPortrait && e.Stage == other.Stage &&
            e.Route == other.Route && e.Scene == other.Scene && e.AnchorKey == other.Key);
    }

    private DialogueLine EffectiveDialogueLine(DialogueLine line) =>
        SavedPortraitEdit(line)?.PortraitExpression is int expression ? line with { Expression = expression } : line;

    private static (TextureEntry Entry, int Cell) PortraitThumbnailKey(DialogueLine line)
    {
        var sheets = DialogueCatalog.PortraitSheets(line);
        if (sheets.Length == 0) throw new InvalidOperationException("No portrait");
        int sheet = Math.Clamp(DialogueCatalog.SheetIndex(line) * 2, 0, sheets.Length - 2);
        int cell = DialogueCatalog.SingleCell(line.Face) ? 0 : line.Expression.GetValueOrDefault() % 2;
        return (sheets[sheet], cell);
    }

    private void SaveDialoguePortrait_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var line = SelectedDialogueLine();
            if (line.Face == null || DialoguePortraitBox.SelectedItem is not TextureEntry selected || dialogueClosePortrait == null)
                throw new InvalidOperationException(Loc.T("Selecione uma fala de personagem."));
            var sheets = DialogueCatalog.PortraitSheets(line);
            int sheet = Array.IndexOf(sheets, selected) / 2;
            int cell = DialogueCatalog.SingleCell(line.Face) ? 0 :
                DialogueCropBox.SelectedIndex > 0 ? DialogueCropBox.SelectedIndex - 1 : line.Expression.GetValueOrDefault() % 2;
            int expression = sheet * 2 + cell;
            var previous = SavedPortraitEdit(line);
            var edit = new DialogueEdit(line.Stage, line.Route, line.Scene, previous?.AnchorKey ?? line.Key,
                previous?.Id ?? Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), "", "", PortraitExpression: expression);
            DialogueScript.Validate([edit]);
            if (previous != null) pendingDialogueEdits.Remove(previous);
            pendingDialogueEdits.Add(edit);
            savedPortraitThumbnails[PortraitThumbnailKey(line with { Expression = expression })] = dialogueClosePortrait;
            RefreshCombinedDraft();
            ShowGameText();
            DialogueStatus.Text = Loc.T("Retrato salvo nesta caixa de diálogo.");
        }
        catch (Exception ex) { DialogueStatus.Text = ex.Message; }
    }

    private void RestoreDialoguePortrait_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var line = SelectedDialogueLine();
            var edit = SavedPortraitEdit(line);
            if (edit == null) return;
            pendingDialogueEdits.Remove(edit);
            RefreshCombinedDraft();
            ShowGameText();
            DialogueStatus.Text = Loc.T("Retrato original da fala restaurado.");
        }
        catch (Exception ex) { DialogueStatus.Text = ex.Message; }
    }

    private async void RefreshSavedPortraitThumbnails()
    {
        int version = ++savedPortraitThumbnailVersion;
        if (!dialogueMode || GameTextGrid == null) return;
        var rows = GameTextGrid.Items.OfType<TextRow>().Where(row => row.PortraitSaved &&
            visibleDialogueLines.ContainsKey(row.Key)).Select(row => (Row: row, Key: PortraitThumbnailKey(visibleDialogueLines[row.Key]))).ToArray();
        if (rows.Length == 0) return;
        var missing = rows.Select(row => row.Key).Distinct().Where(key => !savedPortraitThumbnails.ContainsKey(key)).ToArray();
        try
        {
            if (missing.Length > 0)
            {
                string data = TextureData;
                var drafts = pendingTextures.ToDictionary(p => p.Entry, p => p.Path);
                var previews = await RunTextureWork(() =>
                {
                    var images = new Dictionary<(TextureEntry, int), BitmapSource>();
                    foreach (var key in missing)
                    {
                        try
                        {
                            var sheet = drafts.TryGetValue(key.Entry, out string? path) ? TexturePreview.Read(path, 768) :
                                TexturePreview.Extract(data, key.Entry, 768);
                            var crop = CropDialoguePortrait(data, key.Entry, sheet.Image, null, key.Cell);
                            images[key] = FrameDialoguePortrait(crop).Close;
                        }
                        catch (Exception ex) when (ex is System.IO.IOException or InvalidDataException) { }
                    }
                    return images;
                });
                if (version != savedPortraitThumbnailVersion) return;
                foreach (var preview in previews) savedPortraitThumbnails[preview.Key] = preview.Value;
            }

            if (version != savedPortraitThumbnailVersion) return;
            foreach (var row in rows)
                row.Row.SavedPortraitImage = savedPortraitThumbnails.TryGetValue(row.Key, out var image) ? image : null;
        }
        catch (Exception ex) { if (version == savedPortraitThumbnailVersion) DialogueStatus.Text = ex.Message; }
    }
}
