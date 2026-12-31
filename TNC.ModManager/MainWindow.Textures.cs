using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.ComponentModel;

namespace TNC.ModManager;

public partial class MainWindow
{
    private TextureEntry[] catalog = [];
    private bool browsingInterface;
    private Dictionary<string, string> imageOriginalDirectories = new(StringComparer.OrdinalIgnoreCase);
    private Func<Task>? reloadSpriteEditor;
    private readonly System.Collections.ObjectModel.ObservableCollection<PendingTexture> pendingTextures = new();
    private DirectoryInfo? textureDraft;
    private sealed record PendingTexture(TextureEntry Entry, string Path)
    {
        public string Label => Entry.ToString();
        public IReadOnlySet<int>? EditedCells { get; init; }
    }

    private void RefreshPendingTextures()
    {
        dialogueTextureEntries.RemoveWhere(entry => !pendingTextures.Any(p => p.Entry == entry));
        var visible = IsCombinedDraft ? pendingTextures.ToArray() : pendingTextures.Where(p => !dialogueTextureEntries.Contains(p.Entry)).ToArray();
        PendingTextureList.ItemsSource = visible;
        PendingTextureCount.Text = Loc.F("{0} textura(s)", visible.Length);
        FinishTextureModButton.IsEnabled = visible.Length > 0;
        FinishTextureModButton.Visibility = IsCombinedDraft ? Visibility.Collapsed : Visibility.Visible;
        RefreshCombinedDraft();
        if (dialogueMode) RefreshDialoguePortraitMarks();
    }

    private string TextureData => Path.Combine(settings.GamePath ??
        throw new IOException(Loc.T("Selecione a pasta do jogo.")), "data");

    private string ImageOriginalData(TextureEntry entry) => imageOriginalDirectories.GetValueOrDefault(entry.Archive) ?? TextureData;

    private async void OpenTexture_Click(object sender, RoutedEventArgs e) => await OpenTexturePanel();

    private async Task<bool> OpenTexturePanel()
    {
        try
        {
            var data = TextureData;
            IsEnabled = false;
            StopTextureBrowsing();
            thumbnailCache.Clear();
            var loaded = await RunTextureWork(() => (Catalog: TextureCatalog.Read(data), Originals: TextureCatalog.Archives
                .Where(archive => File.Exists(Path.Combine(data, archive)))
                .ToDictionary(archive => archive, archive => GameText.OriginalArchiveDirectory(data, AppDataFolder, archive), StringComparer.OrdinalIgnoreCase)));
            catalog = loaded.Catalog;
            imageOriginalDirectories = loaded.Originals;
            if (catalog.Length == 0) throw new IOException(Loc.T("Selecione a pasta do jogo."));
            RefreshPendingTextures();
            CreateMenuPanel.Visibility = Visibility.Collapsed;
            TexturePanel.Visibility = Visibility.Visible;
            OpenOtherImages_Click(this, new RoutedEventArgs());
            RefreshTextureCategories(reset: true);
            TextureFilter.Clear();
            ShowTextures();
            return true;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); return false; }
        finally { IsEnabled = true; }
    }

    private sealed record InterfaceLanguage(string Code, string Label);

    private void RefreshTextureCategories(bool reset = false)
    {
        var selected = reset ? "" : (TextureCategory.SelectedItem as Category)?.Archive ?? "";
        Category[] categories;
        if (browsingInterface)
        {
            string L(string pt, string en) => Loc.English ? en : pt;
            categories =
            [
                new("interface:all", L("Toda a interface", "All interface assets")),
                new("interface:hud", L("HUD — vidas, bombas e pontuação", "HUD — lives, bombs and score")),
                new("interface:stage", L("Estágios, molduras e diálogos", "Stages, frames and dialogue")),
                new("interface:title", L("Menu principal e título", "Main menu and title")),
                new("interface:selection", L("Seleção de personagens e dificuldades", "Character and difficulty selection")),
                new("interface:pause", L("Pausa e tutorial", "Pause and tutorial")),
                new("interface:records", L("Registros, replays e música", "Records, replays and music")),
                new("interface:controls", L("Ícones de controles", "Controller icons")),
                new("interface:font", L("Caracteres e números", "Characters and numbers"))
            ];
            string language = (InterfaceLanguageBox.SelectedItem as InterfaceLanguage)?.Code ?? (Loc.English ? "en" : "pt-BR");
            InterfaceLanguage[] languages =
            [
                new("pt-BR", "Português (Brasil)"), new("en", "English"),
                new("", L("Original / japonês", "Original / Japanese")),
                new("de", "Deutsch"), new("es-419", "Español (Latinoamérica)"), new("es-ES", "Español (España)"),
                new("fr", "Français"), new("it", "Italiano"), new("ko", "한국어"),
                new("ru", "Русский"), new("zh-CN", "简体中文"), new("zh-TW", "繁體中文"),
                new("*", L("Todos os idiomas", "All languages"))
            ];
            int resolution = Math.Max(0, InterfaceResolutionBox.SelectedIndex);
            InterfaceResolutionBox.ItemsSource = new[] { L("Normal", "Normal"), "4K", L("Ambas", "Both") };
            InterfaceResolutionBox.SelectedIndex = resolution;
            InterfaceLanguageBox.ItemsSource = languages;
            InterfaceLanguageBox.SelectedItem = languages.FirstOrDefault(item => item.Code == language) ?? languages[0];
        }
        else
        {
            categories =
            [
                new("", Loc.English ? "All other images" : "Todas as outras imagens"),
                new("*", Loc.English ? "All DDS sheets (advanced)" : "Todas as folhas DDS (avançado)"),
                new("th06CM.dat", "CM"),
                new("th06ED.dat", Loc.T("ED – Finais")),
                new("th06FN.dat", "FN"),
                new("th06IN.dat", "IN – Interface"),
                new("th06ST.dat", Loc.T("ST – Fases")),
                new("th06TL.dat", "TL")
            ];
        }
        TextureCategory.ItemsSource = categories;
        TextureCategory.SelectedItem = categories.FirstOrDefault(c => c.Archive == selected) ?? categories[0];
        RefreshPendingTextures();
    }

    private void InterfaceLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!browsingInterface) return;
        texturePage = 0;
        ShowTextures();
    }

    private sealed record Category(string Archive, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class Tile(TextureEntry entry, string? description = null) : INotifyPropertyChanged
    {
        public TextureEntry Entry { get; } = entry;
        public string Label => description == null ? Entry.ToString() : description + "\n" + Entry;
        public BitmapSource? Thumbnail { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetImage(BitmapSource image)
        {
            Thumbnail = image;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    private readonly SemaphoreSlim textureWorker = new(1);
    private readonly Dictionary<TextureEntry, TexturePreview> thumbnailCache = new();
    private CancellationTokenSource? previewJob;
    private bool textureBusy;

    private async Task<T> RunTextureWork<T>(Func<T> action, CancellationToken token = default)
    {
        await textureWorker.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            return await Task.Run(action, token);
        }
        finally { textureWorker.Release(); }
    }

    private void StopTextureBrowsing()
    {
        thumbnailJob?.Cancel();
        previewJob?.Cancel();
    }

    private void TextureVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            StopTextureBrowsing();
            reloadSpriteEditor = null;
            if (SpriteEditorHost != null) SpriteEditorHost.Content = null;
            if (SpriteEditorHost != null) SpriteEditorHost.Visibility = Visibility.Collapsed;
            if (TextureBrowserPanel != null) TextureBrowserPanel.Visibility = Visibility.Visible;
            SelectImageEditor(ImageEditorSection.Other);
        }
        else if (catalog.Length > 0 && !textureBusy) ShowTextures();
    }

    private void SetTextureBusy(bool busy, string message = "")
    {
        if (!busy && TextureStatus.Text == TextureProgressText.Text) TextureStatus.Text = "";
        textureBusy = busy;
        TextureProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TextureProgressText.Text = message;
        TextureProgressBar.IsIndeterminate = true;
        TexturePanel.IsEnabled = !busy;
        IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
        if (busy)
        {
            StopTextureBrowsing();
            TextureStatus.Text = message;
        }
    }

    private sealed class ThrottledTextureProgress(Action<BCnEncoder.Shared.ProgressElement> report) : IProgress<BCnEncoder.Shared.ProgressElement>
    {
        private long last;
        public void Report(BCnEncoder.Shared.ProgressElement value)
        {
            long now = Environment.TickCount64;
            long previous = Interlocked.Read(ref last);
            if (now - previous < 150 || Interlocked.CompareExchange(ref last, now, previous) != previous) return;
            report(value);
        }
    }

    private int texturePage;
    private int pageCount = 1;
    private CancellationTokenSource? thumbnailJob;
    private int previewVersion;
    private const int PageSize = 12;

    private void FilterTextures(object sender, TextChangedEventArgs e) { texturePage = 0; ShowTextures(); }
    private void CategoryTextures(object sender, SelectionChangedEventArgs e) { texturePage = 0; ShowTextures(); }
    private void PreviousTextures(object sender, RoutedEventArgs e) { if (texturePage > 0) { texturePage--; ShowTextures(); } }
    private void NextTextures(object sender, RoutedEventArgs e) { if (texturePage + 1 < pageCount) { texturePage++; ShowTextures(); } }

    private async void ShowTextures(TextureEntry? select = null)
    {
        if (textureBusy || TexturePanel?.IsVisible != true || TextureBrowserPanel?.Visibility != Visibility.Visible || TextureList == null || TextureCategory == null || TextureFilter == null) return;
        thumbnailJob?.Cancel();
        var job = new CancellationTokenSource();
        thumbnailJob = job;
        var archive = (TextureCategory.SelectedItem as Category)?.Archive;
        string search = TextureFilter.Text.Trim();
        IEnumerable<TextureEntry> matches;
        if (browsingInterface)
        {
            var available = catalog.ToHashSet();
            string group = archive?.StartsWith("interface:", StringComparison.Ordinal) == true ? archive[10..] : "all";
            string language = (InterfaceLanguageBox.SelectedItem as InterfaceLanguage)?.Code ?? (Loc.English ? "en" : "pt-BR");
            int resolution = InterfaceResolutionBox.SelectedIndex;
            matches = catalog.Where(entry => InterfaceCatalog.Matches(entry, group, language, available) &&
                (resolution == 2 || resolution < 0 || InterfaceCatalog.Parse(entry).High == (resolution == 1)));
        }
        else
        {
            matches = catalog.Where(entry => archive == "*" || (!IsOrganizedSprite(entry) && InterfaceCatalog.Group(entry) == null &&
                (string.IsNullOrEmpty(archive) || entry.Archive == archive)));
        }
        var results = matches.Where(entry => entry.ToString().Contains(search, StringComparison.OrdinalIgnoreCase) ||
            (browsingInterface && InterfaceCatalog.Label(entry).Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        pageCount = Math.Max(1, (results.Length + PageSize - 1) / PageSize);
        if (select != null)
        {
            int index = Array.FindIndex(results, entry => entry == select);
            if (index >= 0) texturePage = index / PageSize;
        }
        texturePage = Math.Clamp(texturePage, 0, pageCount - 1);
        var tiles = results.Skip(texturePage * PageSize).Take(PageSize).Select(t => new Tile(t, browsingInterface ? InterfaceCatalog.Label(t) : null)).ToArray();
        TextureList.ItemsSource = tiles;
        if (select != null)
            TextureList.SelectedItem = tiles.FirstOrDefault(tile => tile.Entry == select);
        TextureStatus.Text = Loc.F("{0} textura(s)", results.Length);
        TexturePageInfo.Text = $"{texturePage + 1} / {pageCount}";
        try
        {
            await Task.Delay(180, job.Token);
            if (tiles.Length == 0) return;
            foreach (var tile in tiles)
            {
                if (job.IsCancellationRequested) break;
                try
                {
                    if (!thumbnailCache.TryGetValue(tile.Entry, out var image))
                    {
                        string? draft = pendingTextures.FirstOrDefault(p => p.Entry == tile.Entry)?.Path;
                        string data = ImageOriginalData(tile.Entry);
                        image = await RunTextureWork(() => draft == null ? TexturePreview.Extract(data, tile.Entry, 96) : TexturePreview.Read(draft, 96), job.Token);
                        if (job.IsCancellationRequested) break;
                        if (thumbnailCache.Count >= 250) thumbnailCache.Clear();
                        thumbnailCache[tile.Entry] = image;
                    }
                    if (!job.IsCancellationRequested) tile.SetImage(image.Image);
                    await Task.Delay(60, job.Token);
                }
                catch { /* A textura continua disponível para extração. */ }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (thumbnailJob == job) thumbnailJob = null;
            job.Dispose();
        }
    }

    private async void PreviewTexture(object sender, SelectionChangedEventArgs e)
    {
        previewJob?.Cancel();
        int version = ++previewVersion;
        TextureImage.Source = null;
        TextureInfo.Text = "";
        if (RestoreImageButton != null) RestoreImageButton.IsEnabled = TextureList.SelectedItem is Tile selected && pendingTextures.Any(p => p.Entry == selected.Entry);
        if (TextureList.SelectedItem is not Tile tile) return;
        TextureInfo.Text = tile.Label;
        var job = new CancellationTokenSource();
        previewJob = job;
        try
        {
            var data = ImageOriginalData(tile.Entry);
            if (thumbnailCache.TryGetValue(tile.Entry, out var thumbnail)) TextureImage.Source = thumbnail.Image;
            await Task.Delay(120, job.Token);
            string? draft = pendingTextures.FirstOrDefault(p => p.Entry == tile.Entry)?.Path;
            var image = await RunTextureWork(() => draft == null ? TexturePreview.Extract(data, tile.Entry, 768) : TexturePreview.Read(draft, 768), job.Token);
            if (version != previewVersion) return;
            TextureImage.Source = image.Image;
            TextureInfo.Text = tile.Label + "\n" + image.Details;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (version == previewVersion) TextureInfo.Text = tile.Label + "\n" + ex.Message;
        }
        finally
        {
            if (previewJob == job) previewJob = null;
            job.Dispose();
        }
    }

    private TextureEntry SelectedTexture => (TextureList.SelectedItem as Tile)?.Entry ??
        throw new InvalidOperationException(Loc.T("Selecione uma textura."));
    private async void ExportTexture_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var entry = SelectedTexture;
            await ExportTextureAsync(entry, TextureStatus, pendingTextures.FirstOrDefault(p => p.Entry == entry)?.Path);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Exportar PNG / DDS")); }
    }

    private async Task ExportTextureAsync(TextureEntry entry, TextBlock status, string? draftPath = null)
    {
        if (MessageBox.Show(this,
            Loc.F("Deseja realmente exportar esta textura?\n\n{0}", entry),
            Loc.T("Confirmar exportação"), MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var dialog = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(entry.Name), Filter = "PNG|*.png|DDS|*.dds", DefaultExt = ".png" };
        if (dialog.ShowDialog(this) != true) return;
        var data = ImageOriginalData(entry);
        SetTextureBusy(true, Loc.English ? "Exporting texture…" : "Exportando textura…");
        try
        {
            await RunTextureWork(() =>
            {
                if (dialog.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    if (draftPath != null) TextureConversion.ExportPng(draftPath, dialog.FileName);
                    else TextureConversion.ExportPng(data, entry, dialog.FileName);
                }
                else if (dialog.FileName.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                {
                    if (draftPath != null) FileUtil.CopyAtomic(draftPath, dialog.FileName);
                    else TextureCatalog.Export(data, entry, dialog.FileName);
                }
                else throw new InvalidDataException("PNG / DDS");
                return true;
            });
        }
        finally { SetTextureBusy(false); }
        status.Text = dialog.FileName;
    }

    private async void AddTexture_Click(object sender, RoutedEventArgs e)
    {
        try { await AddTextureAsync(SelectedTexture, TextureStatus); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
    }

    private async Task<bool> AddTextureAsync(TextureEntry entry, TextBlock status)
    {

        if (MessageBox.Show(this,
            Loc.F("Deseja realmente importar uma substituição para esta textura?\n\n{0}", entry),
            Loc.T("Confirmar importação"), MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        var dialog = new OpenFileDialog { Filter = "PNG / DDS|*.png;*.dds|PNG|*.png|DDS|*.dds" };
        if (dialog.ShowDialog(this) != true) return false;
        var temp = Directory.CreateTempSubdirectory("MukyuTexture-");
        try
        {
            var originalDir = Directory.CreateDirectory(Path.Combine(temp.FullName, "original"));
            var original = Path.Combine(originalDir.FullName, entry.Name);
            var data = ImageOriginalData(entry);
            var replacement = dialog.FileName;
            status.Text = Loc.English ? "Converting texture… please wait." : "Convertendo textura… aguarde.";
            SetTextureBusy(true, status.Text);
            var progress = new ThrottledTextureProgress(value => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!textureBusy) return;
                TextureProgressBar.IsIndeterminate = false;
                TextureProgressBar.Value = value.Percentage * 100;
            })));
            TexturePreview before, after;
            try
            {
                (before, after) = await RunTextureWork(() =>
                {
                    TextureCatalog.Export(data, entry, original);
                    if (Path.GetExtension(replacement).Equals(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        var converted = Path.Combine(temp.FullName, "converted.dds");
                        TextureConversion.ImportPng(original, replacement, converted, progress);
                        replacement = converted;
                    }
                    TextureCatalog.Validate(original, replacement);
                    return (TexturePreview.Read(original, 768), TexturePreview.Read(replacement, 768));
                });
            }
            finally { SetTextureBusy(false); }
            status.Text = "";
            if (!ConfirmTextureComparison(before, after)) return false;
            textureDraft ??= Directory.CreateTempSubdirectory("MukyuTextureDraft-");
            var dir = Directory.CreateDirectory(Path.Combine(textureDraft.FullName, entry.Archive));
            string destination = Path.Combine(dir.FullName, entry.Name);
            FileUtil.CopyAtomic(replacement, destination);
            var existing = pendingTextures.FirstOrDefault(p => p.Entry == entry);
            if (existing != null) pendingTextures.Remove(existing);
            pendingTextures.Add(new PendingTexture(entry, destination));
            RefreshPendingTextures();
            await RefreshImageEditorPreview();
            status.Text = Loc.English ? "Texture added to the mod." : "Textura adicionada ao mod.";
            return true;
        }
        finally
        {
            if (Directory.Exists(temp.FullName)) temp.Delete(true);
        }
    }

    private async Task RefreshImageEditorPreview()
    {
        StopTextureBrowsing();
        thumbnailCache.Clear();
        if (reloadSpriteEditor != null && SpriteEditorHost.Visibility == Visibility.Visible)
        {
            await reloadSpriteEditor();
            return;
        }
        var entry = (TextureList.SelectedItem as Tile)?.Entry;
        ShowTextures();
        if (entry != null)
            TextureList.SelectedItem = TextureList.Items.Cast<Tile>().FirstOrDefault(tile => tile.Entry == entry);
    }

    private async Task RemoveImageDraft(PendingTexture selected)
    {
        File.Delete(selected.Path);
        pendingTextures.Remove(selected);
        RefreshPendingTextures();
        await RefreshImageEditorPreview();
    }

    private async void RestoreImage_Click(object sender, RoutedEventArgs e)
    {
        if (TextureList.SelectedItem is not Tile tile) return;
        var selected = pendingTextures.FirstOrDefault(p => p.Entry == tile.Entry);
        if (selected == null) return;
        try { await RemoveImageDraft(selected); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
    }

    private async void RemovePendingTexture_Click(object sender, RoutedEventArgs e)
    {
        if (PendingTextureList.SelectedItem is not PendingTexture selected) return;
        try { await RemoveImageDraft(selected); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
    }

    private async void FinishTextureMod_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = ModCreator.SanitizeName(TextureName.Text).TrimStart('.');
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException(Loc.T("Digite o nome do mod."));
            var files = pendingTextures.Where(p => !dialogueTextureEntries.Contains(p.Entry)).ToArray();
            if (files.Length == 0) return;
            var iconPath = TextureModImageBox.Text.Trim();
            var root = ModsFolder;
            var finalPath = Path.Combine(root, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}");
            SetTextureBusy(true, Loc.English ? "Creating mod…" : "Criando mod…");
            try
            {
                await RunTextureWork(() =>
                {
                    var staging = Directory.CreateDirectory(Path.Combine(root, ".create-" + Guid.NewGuid()));
                    try
                    {
                        foreach (var file in files)
                        {
                            var dir = Directory.CreateDirectory(Path.Combine(staging.FullName, "textures", file.Entry.Archive));
                            File.Copy(file.Path, Path.Combine(dir.FullName, file.Entry.Name));
                        }
                        if (!string.IsNullOrWhiteSpace(iconPath))
                            ModIcon.SaveToMod(iconPath, staging.FullName);
                        Directory.Move(staging.FullName, finalPath);
                    }
                    finally { if (Directory.Exists(staging.FullName)) staging.Delete(true); }
                    return true;
                });
            }
            finally { SetTextureBusy(false); }
            foreach (var file in files) pendingTextures.Remove(file);
            if (pendingTextures.Count == 0) CleanupTextureDraft();
            RefreshPendingTextures();
            await RefreshImageEditorPreview();
            LoadImportedMods();
            TextureName.Clear();
            TextureModImageBox.Clear();
            TextureStatus.Text = name + " — " + Loc.T("Vá em Meus Mods, marque o mod e clique em Salvar.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
    }

    private void CleanupTextureDraft()
    {
        if (textureDraft == null) return;
        try { textureDraft.Delete(true); } catch (IOException) { }
        textureDraft = null;
    }

    private bool ConfirmTextureComparison(TexturePreview before, TexturePreview after)
    {
        var dialog = new Window
        {
            Owner = this, Title = Loc.English ? "Compare textures" : "Comparar texturas",
            Width = 840, Height = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var confirm = new Button { Content = Loc.English ? "Add texture" : "Adicionar textura", Padding = new Thickness(16, 8, 16, 8), IsDefault = true };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        var cancel = new Button { Content = Loc.English ? "Cancel" : "Cancelar", IsCancel = true, Margin = new Thickness(8), Padding = new Thickness(16, 8, 16, 8) };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 2; i++)
        {
            var preview = i == 0 ? before : after;
            var panel = new DockPanel { Margin = new Thickness(6) };
            var label = new TextBlock { Text = (i == 0 ? (Loc.English ? "Original" : "Original") : (Loc.English ? "Replacement" : "Substituição")) + "\n" + preview.Details, Margin = new Thickness(0,0,0,8) };
            DockPanel.SetDock(label, Dock.Top);
            panel.Children.Add(label);
            panel.Children.Add(new Border { Background = System.Windows.Media.Brushes.Gray, Child = new Image { Source = preview.Image, Stretch = System.Windows.Media.Stretch.Uniform } });
            Grid.SetColumn(panel, i);
            grid.Children.Add(panel);
        }
        root.Children.Add(grid);
        dialog.Content = root;
        return dialog.ShowDialog() == true;
    }
}











