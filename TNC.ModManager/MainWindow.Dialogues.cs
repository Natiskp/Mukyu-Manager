using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace TNC.ModManager;

public partial class MainWindow
{
    private bool dialogueMode;
    private bool updatingDialogueFilters;
    private bool updatingDialogueCrop;
    private List<DialogueLine>? dialogueLines;
    private Dictionary<string, DialogueLine> visibleDialogueLines = new(StringComparer.Ordinal);
    private CancellationTokenSource? dialoguePreviewJob;
    private BitmapSource? dialogueFullPortrait;
    private BitmapSource? dialogueClosePortrait;
    private sealed record DialogueStage(int Number, string Label)
    {
        public override string ToString() => Label;
    }

    private void RefreshDialogueLanguage()
    {
        if (DialogueStageBox == null) return;
        DialogueOrderColumn.Header = Loc.T("Cena / fala");
        DialogueSpeakerColumn.Header = Loc.T("Personagem");
        DialogueExpressionColumn.Header = Loc.T("Expressão");
        DialogueChangeColumn.Header = Loc.T("Alterações");
        DialogueSavedPortraitColumn.Header = Loc.T("Retrato salvo");
        DialogueMusicColumn.Header = Loc.T("Música após a fala");
        GameTextOriginalColumn.Header = Loc.T("Original");
        GameTextValueColumn.Header = Loc.T("Novo texto");
        int stage = (DialogueStageBox.SelectedItem as DialogueStage)?.Number ?? 1;
        string route = DialogueRouteBox.SelectedItem as string ?? "Reimu";
        updatingDialogueFilters = true;
        DialogueStageBox.ItemsSource = Enumerable.Range(1, 7)
            .Select(i => new DialogueStage(i, i == 7 ? Loc.T("Estágio Extra") : Loc.F("Estágio {0}", i))).ToArray();
        DialogueStageBox.SelectedIndex = stage - 1;
        DialogueRouteBox.ItemsSource = new[] { "Reimu", "Marisa" };
        DialogueRouteBox.SelectedItem = route;
        DialogueToggleButton.Content = Loc.T(dialogueMode ? "Editor de todos os textos" : "Editor avançado de diálogos");
        CreateTextModButton.Content = Loc.T(dialogueMode ? "Criar mod de diálogo" : "Criar mod de texto");
        int cropIndex = Math.Max(0, DialogueCropBox.SelectedIndex);
        updatingDialogueCrop = true;
        DialogueCropBox.ItemsSource = new[] { Loc.T("Automático (fala)"), Loc.T("Retrato 1"), Loc.T("Retrato 2") };
        DialogueCropBox.SelectedIndex = cropIndex;
        updatingDialogueCrop = false;
        updatingDialogueFilters = false;
        if (dialogueMode) ShowGameText();
    }

    private async void ToggleDialogueEditor_Click(object sender, RoutedEventArgs e)
    {
        if (!dialogueMode && dialogueLines == null)
        {
            IsEnabled = false;
            GameTextStatus.Text = Loc.T("Carregando diálogos…");
            try
            {
                string data = TextureData;
                (dialogueLines, originalDialogueMusic) = await RunTextureWork(() =>
                {
                    string original = GameText.OriginalArchiveDirectory(data, AppDataFolder, "th06ST.dat");
                    return (DialogueCatalog.Read(original), DialogueCatalog.ReadMusic(original));
                });
            }
            catch (Exception ex)
            {
                GameTextStatus.Text = ex.Message;
                return;
            }
            finally { IsEnabled = true; }
        }

        dialogueMode = !dialogueMode;
        DialogueControls.Visibility = dialogueMode ? Visibility.Visible : Visibility.Collapsed;
        BasicTextCategoryPanel.Visibility = dialogueMode ? Visibility.Collapsed : Visibility.Visible;
        DialogueOrderColumn.Visibility = DialogueSpeakerColumn.Visibility = DialogueExpressionColumn.Visibility = DialogueMusicColumn.Visibility = DialogueChangeColumn.Visibility = DialogueSavedPortraitColumn.Visibility = DialogueEventPanel.Visibility =
            dialogueMode ? Visibility.Visible : Visibility.Collapsed;
        if (!dialogueMode)
        {
            dialoguePreviewJob?.Cancel();
            DialoguePortrait.Source = null;
            dialogueFullPortrait = dialogueClosePortrait = null;
        }
        RefreshDialogueLanguage();
        if (dialogueMode) RefreshDialoguePortraitMarks();
        else ShowGameText();
    }

    private void DialogueFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dialogueMode && !updatingDialogueFilters) ShowGameText();
    }

    private void ShowDialogueRows(string? language, string filter)
    {
        int stage = (DialogueStageBox.SelectedItem as DialogueStage)?.Number ?? 1;
        string route = DialogueRouteBox.SelectedItem as string ?? "Reimu";
        var rows = gameTextRows.Where(r => r.Language == language).ToDictionary(r => r.Key, StringComparer.Ordinal);
        var visible = new List<TextRow>();
        visibleDialogueLines = new(StringComparer.Ordinal);
        foreach (var originalLine in dialogueLines ?? [])
        {
            var line = EffectiveDialogueLine(originalLine);
            if (line.Stage != stage || line.Route != route || !rows.TryGetValue(line.Key, out var row) ||
                !visibleDialogueLines.TryAdd(line.Key, line)) continue;
            row.Speaker = Loc.T(line.Speaker);
            row.Expression = line.Expression?.ToString() ?? "—";
            row.DialogueOrder = $"{line.Scene + 1} / {line.Order}";
            row.PortraitChanged = IsDialoguePortraitChanged(line);
            row.PortraitSaved = SavedPortraitEdit(originalLine) != null;
            row.SavedPortraitImage = row.PortraitSaved && savedPortraitThumbnails.TryGetValue(PortraitThumbnailKey(line), out var thumbnail) ? thumbnail : null;
            row.DialogueMusic = string.Join(" • ", originalDialogueMusic.Where(c => c.Stage == stage && c.Route == route && c.Scene == line.Scene && c.AnchorKey == line.Key).Select(c => MusicCueName(c.Stage, c.Slot))
                .Concat(pendingDialogueEdits.Where(c => c.Stage == stage && c.Route == route && c.Scene == line.Scene && c.AnchorKey == line.Key && c.IsMusic)
                .Select(c => "+ " + MusicCueName(c.Stage, c.MusicSlot!.Value))));
            if (DialogueChangedOnly.IsChecked == true && !row.HasDialogueChanges) continue;
            if (row.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.Original.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.Value.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.Speaker.Contains(filter, StringComparison.OrdinalIgnoreCase))
                visible.Add(row);
        }
        var selectedRow = GameTextGrid.SelectedItem as TextRow;
        GameTextGrid.ItemsSource = visible;
        if (selectedRow != null && visible.Contains(selectedRow)) GameTextGrid.SelectedItem = selectedRow;
        else if (visible.Count > 0) GameTextGrid.SelectedIndex = 0;
        else ClearDialoguePortrait();
        RefreshDialogueEvents();
        RefreshSavedPortraitThumbnails();
    }

    private void ClearDialoguePortrait()
    {
        dialoguePreviewJob?.Cancel();
        DialoguePortrait.Source = null;
        dialogueFullPortrait = dialogueClosePortrait = null;
        DialoguePortraitBox.ItemsSource = null;
        DialogueSpeakerLabel.Text = Loc.T("Selecione uma fala para visualizar o retrato.");
        DialogueExpressionLabel.Text = "";
        DialogueLinePreview.DataContext = null;
        DialogueLinePreview.Text = "";
        DialogueStatus.Text = "";
        DialogueSavePortraitButton.IsEnabled = false;
        DialogueRestorePortraitButton.IsEnabled = false;
    }

    private void DialogueLineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!dialogueMode || DialoguePortraitBox == null) return;
        if (GameTextGrid.SelectedItem is not TextRow row || !visibleDialogueLines.TryGetValue(row.Key, out var line))
        {
            ClearDialoguePortrait();
            return;
        }
        DialogueSpeakerLabel.Text = Loc.T(line.Speaker);
        DialogueLinePreview.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextRow.Value)) { Source = row });
        DialogueExpressionLabel.Text = line.Expression.HasValue ? Loc.F("Expressão {0}", line.Expression) : "";
        DialogueRestorePortraitButton.IsEnabled = row.PortraitSaved;
        var sheets = DialogueCatalog.PortraitSheets(line);
        updatingDialogueCrop = true;
        DialogueCropBox.SelectedIndex = 0;
        DialoguePortraitBox.ItemsSource = sheets;
        updatingDialogueCrop = false;
        if (sheets.Length == 0)
        {
            DialoguePortrait.Source = null;
            dialogueFullPortrait = dialogueClosePortrait = null;
            DialogueStatus.Text = "";
            return;
        }
        // Two-cell portrait sheets use the even/odd expression positions.
        int index = Math.Clamp(DialogueCatalog.SheetIndex(line) * 2, 0, sheets.Length - 2);
        DialoguePortraitBox.SelectedIndex = index;
    }

    private void DialogueCropChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dialogueMode && !updatingDialogueCrop)
            DialoguePortraitChanged(sender, e);
    }

    private async void DialoguePortraitChanged(object sender, SelectionChangedEventArgs e)
    {
        dialoguePreviewJob?.Cancel();
        DialoguePortrait.Source = null;
        dialogueFullPortrait = dialogueClosePortrait = null;
        var entry = DialoguePortraitBox.SelectedItem as TextureEntry;
        if (DialogueExportButton == null || DialogueImportButton == null) return;
        DialogueExportButton.IsEnabled = DialogueImportButton.IsEnabled = entry != null;
        DialogueSavePortraitButton.IsEnabled = false;
        if (DialogueCropBox != null) DialogueCropBox.IsEnabled = entry != null && !entry.Name.StartsWith("face10", StringComparison.Ordinal) && !entry.Name.StartsWith("face12", StringComparison.Ordinal);
        if (entry == null) return;
        var job = new CancellationTokenSource();
        dialoguePreviewJob = job;
        DialogueStatus.Text = Loc.T("Carregando retrato…");
        try
        {
            string data = TextureData;
            string? draft = pendingTextures.FirstOrDefault(p => p.Entry == entry)?.Path;
            DialogueLine? line = GameTextGrid.SelectedItem is TextRow row && visibleDialogueLines.TryGetValue(row.Key, out var selected) ? selected : null;
            int cropIndex = (DialogueCropBox?.SelectedIndex ?? 0) - 1;
            if (line?.Face != null)
            {
                int sheet = Array.IndexOf(DialogueCatalog.PortraitSheets(line), entry) / 2;
                int cell = DialogueCatalog.SingleCell(line.Face) ? 0 : cropIndex >= 0 ? cropIndex : line.Expression.GetValueOrDefault() % 2;
                int candidate = sheet * 2 + cell;
                string expressionLabel = Loc.F("Expressão {0}", line.Expression.GetValueOrDefault());
                DialogueExpressionLabel.Text = candidate != line.Expression.GetValueOrDefault()
                    ? expressionLabel + " • " + Loc.F("Prévia da expressão {0} (não salva)", candidate)
                    : expressionLabel + (SavedPortraitEdit(line) != null ? " • " + Loc.T("Retrato salvo") : "");
            }
            var preview = await RunTextureWork(() =>
            {
                var sheet = draft != null ? TexturePreview.Read(draft, 768) : TexturePreview.Extract(data, entry, 768);
                BitmapSource image;
                try { image = CropDialoguePortrait(data, entry, sheet.Image, line, cropIndex); }
                catch (IOException) { image = sheet.Image; }
                var portraits = FrameDialoguePortrait(image);
                return (sheet, portraits.Full, portraits.Close);
            }, job.Token);
            if (!job.IsCancellationRequested && dialogueMode && DialoguePortraitBox.SelectedItem is TextureEntry current && current == entry)
            {
                dialogueFullPortrait = preview.Full;
                dialogueClosePortrait = preview.Close;
                DialoguePortraitZoomChanged(sender, e);
                DialogueSavePortraitButton.IsEnabled = line?.Face != null;
                DialogueStatus.Text = draft != null ? Loc.T("Textura modificada no mod") + " • " + preview.sheet.Details : preview.sheet.Details;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!job.IsCancellationRequested) DialogueStatus.Text = ex.Message; }
        finally
        {
            if (dialoguePreviewJob == job) dialoguePreviewJob = null;
            job.Dispose();
        }
    }

    private void DialoguePortraitZoomChanged(object sender, RoutedEventArgs e)
    {
        if (DialoguePortrait == null) return;
        DialoguePortrait.Source = DialogueFullPortraitCheck?.IsChecked == true ? dialogueFullPortrait : dialogueClosePortrait;
    }

    private static (BitmapSource Full, BitmapSource Close) FrameDialoguePortrait(BitmapSource image)
    {
        // ANM rectangles include transparent padding. Find the visible sprite first,
        // then frame the upper body without changing the source texture.
        var pixels = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int width = pixels.PixelWidth, height = pixels.PixelHeight, stride = width * 4;
        byte[] buffer = new byte[checked(stride * height)];
        pixels.CopyPixels(buffer, stride, 0);
        int left = width, right = -1, top = height, bottom = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (buffer[y * stride + x * 4 + 3] < 24) continue;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
        if (right < left || bottom < top) return (image, image);

        int spriteWidth = right - left + 1, spriteHeight = bottom - top + 1;
        int pad = Math.Max(2, (int)Math.Round(spriteWidth * 0.04));
        left = Math.Max(0, left - pad);
        right = Math.Min(width - 1, right + pad);
        top = Math.Max(0, top - pad);
        bottom = Math.Min(height - 1, bottom + pad);
        int cropWidth = right - left + 1, fullHeight = bottom - top + 1;
        int closeHeight = Math.Min(fullHeight, Math.Max((int)Math.Ceiling(cropWidth * 1.15),
            (int)Math.Ceiling(spriteHeight * 0.58) + pad));

        var full = new CroppedBitmap(image, new Int32Rect(left, top, cropWidth, fullHeight));
        full.Freeze();
        var close = new CroppedBitmap(image, new Int32Rect(left, top, cropWidth, closeHeight));
        close.Freeze();
        return (full, close);
    }

    private static BitmapSource CropDialoguePortrait(string data, TextureEntry entry, BitmapSource image, DialogueLine? line, int cropIndex = -1)
    {
        int index = cropIndex >= 0 ? cropIndex : line?.Expression.GetValueOrDefault() % 2 ?? 0;
        try { return DialoguePortraitTexture.Crop(data, entry, image, index); }
        catch (IOException) { return image; }
        catch (InvalidDataException) { return image; }
    }
    private int? SelectedPortraitExpression() =>
        GameTextGrid.SelectedItem is TextRow row && visibleDialogueLines.TryGetValue(row.Key, out var line) ? line.Expression : null;

    private async void ExportDialoguePortrait_Click(object sender, RoutedEventArgs e)
    {
        if (DialoguePortraitBox.SelectedItem is not TextureEntry entry) return;
        if (MessageBox.Show(this, Loc.T("Deseja exportar o retrato selecionado em PNG?"), Loc.T("Confirmar exportação"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var dialog = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(entry.Name) + "-portrait", Filter = "PNG|*.png", DefaultExt = ".png" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            int index = DialogueCropBox.SelectedIndex - 1;
            int? expression = SelectedPortraitExpression();
            string data = TextureData;
            string? draft = pendingTextures.FirstOrDefault(p => p.Entry == entry)?.Path;
            using var temp = new PortraitTemp();
            SetTextureBusy(true, Loc.T("Exportar retrato"));
            try
            {
                await RunTextureWork(() =>
                {
                    string source = draft ?? Path.Combine(temp.Path, entry.Name);
                    string original = GameText.OriginalArchiveDirectory(data, AppDataFolder, entry.Archive);
                    if (draft == null) TextureCatalog.Export(original, entry, source);
                    DialoguePortraitTexture.ExportCell(original, entry, source, index, expression, dialog.FileName);
                    return true;
                });
            }
            finally { SetTextureBusy(false); }
            DialogueStatus.Text = dialog.FileName;
        }
        catch (Exception ex) { DialogueStatus.Text = ex.Message; }
    }

    private async void ImportDialoguePortrait_Click(object sender, RoutedEventArgs e)
    {
        if (DialoguePortraitBox.SelectedItem is not TextureEntry selected) return;
        if (MessageBox.Show(this, Loc.T("Substituir este retrato nas resoluções normal e 4K? Outras falas que usam a mesma expressão também serão alteradas."),
            Loc.T("Confirmar importação"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var dialog = new OpenFileDialog { Filter = "PNG / JPG|*.png;*.jpg;*.jpeg|PNG|*.png|JPG|*.jpg;*.jpeg" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string stem = Path.GetFileNameWithoutExtension(selected.Name).Replace("_4k", "");
            var entries = new[] { new TextureEntry(selected.Archive, stem + ".dds"), new TextureEntry(selected.Archive, stem + "_4k.dds") };
            var drafts = pendingTextures.Where(p => entries.Contains(p.Entry)).ToDictionary(p => p.Entry, p => p.Path);
            int index = DialogueCropBox.SelectedIndex - 1;
            int? expression = SelectedPortraitExpression();
            string data = TextureData;
            using var temp = new PortraitTemp();
            DialogueStatus.Text = Loc.T("Convertendo retrato…");
            SetTextureBusy(true, DialogueStatus.Text);
            List<PendingTexture> replacements;
            TexturePreview before, after;
            try
            {
                (replacements, before, after) = await RunTextureWork(() =>
                {
                    var results = new List<PendingTexture>();
                    TexturePreview? oldPreview = null, newPreview = null;
                    string original = GameText.OriginalArchiveDirectory(data, AppDataFolder, selected.Archive);
                    using var input = File.OpenRead(dialog.FileName);
                    var replacement = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                    foreach (var entry in entries)
                    {
                        string source = drafts.TryGetValue(entry, out var existing) ? existing : Path.Combine(temp.Path, "original-" + entry.Name);
                        if (existing == null) TextureCatalog.Export(original, entry, source);
                        string output = Path.Combine(temp.Path, entry.Name);
                        DialoguePortraitTexture.ReplaceCell(original, entry, source, replacement, index, expression, output);
                        results.Add(new(entry, output));
                        if (entry == selected)
                        {
                            var oldSheet = TexturePreview.Read(source, 768);
                            var newSheet = TexturePreview.Read(output, 768);
                            oldPreview = oldSheet with { Image = CropDialoguePortrait(original, entry, oldSheet.Image, null, index >= 0 ? index : expression.GetValueOrDefault() % 2) };
                            newPreview = newSheet with { Image = CropDialoguePortrait(original, entry, newSheet.Image, null, index >= 0 ? index : expression.GetValueOrDefault() % 2) };
                        }
                    }
                    return (results, oldPreview!, newPreview!);
                });
            }
            finally { SetTextureBusy(false); }
            if (!ConfirmTextureComparison(before, after))
            {
                DialogueStatus.Text = "";
                return;
            }

            textureDraft ??= Directory.CreateTempSubdirectory("MukyuTextureDraft-");
            var folder = Directory.CreateDirectory(Path.Combine(textureDraft.FullName, Guid.NewGuid().ToString("N")));
            var staged = replacements.Select(p =>
            {
                string output = Path.Combine(folder.FullName, p.Entry.Name);
                FileUtil.CopyAtomic(p.Path, output);
                return new PendingTexture(p.Entry, output);
            }).ToArray();
            foreach (var item in staged)
            {
                var previous = pendingTextures.FirstOrDefault(p => p.Entry == item.Entry);
                if (previous != null) pendingTextures.Remove(previous);
                pendingTextures.Add(item);
                dialogueTextureEntries.Add(item.Entry);
            }
            RefreshCombinedDraft();
            RefreshPendingTextures();
            DialoguePortraitChanged(sender, new SelectionChangedEventArgs(ComboBox.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
            DialogueStatus.Text = Loc.T("Retrato substituído nas duas resoluções.");
        }
        catch (Exception ex) { DialogueStatus.Text = ex.Message; }
    }

    private sealed class PortraitTemp : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("MukyuPortraitEdit-");
        internal string Path => folder.FullName;
        public void Dispose() { if (folder.Exists) folder.Delete(true); }
    }
}
