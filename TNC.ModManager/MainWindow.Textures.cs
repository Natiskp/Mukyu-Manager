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
    private readonly System.Collections.ObjectModel.ObservableCollection<PendingTexture> pendingTextures = new();
    private DirectoryInfo? textureDraft;
    private sealed record PendingTexture(TextureEntry Entry, string Path)
    {
        public string Label => Entry.ToString();
    }

    private void RefreshPendingTextures()
    {
        PendingTextureList.ItemsSource = pendingTextures;
        PendingTextureCount.Text = Loc.F("{0} textura(s)", pendingTextures.Count);
        FinishTextureModButton.IsEnabled = pendingTextures.Count > 0;
        FinishTextureModButton.Visibility = editingModFolder == null ? Visibility.Visible : Visibility.Collapsed;
        RefreshCombinedDraft();
    }

    private string TextureData => Path.Combine(settings.GamePath ??
        throw new IOException(Loc.T("Selecione a pasta do jogo.")), "data");

    private async void OpenTexture_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = TextureData;
            IsEnabled = false;
            StopTextureBrowsing();
            thumbnailCache.Clear();
            catalog = await RunTextureWork(() => TextureCatalog.Read(data));
            if (catalog.Length == 0) throw new IOException(Loc.T("Selecione a pasta do jogo."));
            RefreshPendingTextures();
            CreateMenuPanel.Visibility = Visibility.Collapsed;
            TexturePanel.Visibility = Visibility.Visible;
            RefreshTextureCategories(reset: true);
            TextureFilter.Clear();
            ShowTextures();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
        finally { IsEnabled = true; }
    }

    private void RefreshTextureCategories(bool reset = false)
    {
        var selected = reset ? "" : (TextureCategory.SelectedItem as Category)?.Archive ?? "";
        Category[] categories =
        [
            new("", Loc.T("Todos os arquivos")),
            new("th06CM.dat", "CM"),
            new("th06ED.dat", Loc.T("ED – Finais")),
            new("th06FN.dat", "FN"),
            new("th06IN.dat", "IN – Interface"),
            new("th06ST.dat", Loc.T("ST – Fases")),
            new("th06TL.dat", "TL")
        ];
        TextureCategory.ItemsSource = categories;
        TextureCategory.SelectedItem = categories.First(c => c.Archive == selected);
        RefreshPendingTextures();
    }
    private sealed record Category(string Archive, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class Tile(TextureEntry entry) : INotifyPropertyChanged
    {
        public TextureEntry Entry { get; } = entry;
        public string Label => Entry.ToString();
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
        if (e.NewValue is false) StopTextureBrowsing();
        else if (catalog.Length > 0 && !textureBusy) ShowTextures();
    }

    private void SetTextureBusy(bool busy, string message = "")
    {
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

    private async void ShowTextures()
    {
        if (textureBusy || TexturePanel?.IsVisible != true || TextureList == null || TextureCategory == null || TextureFilter == null) return;
        thumbnailJob?.Cancel();
        var job = new CancellationTokenSource();
        thumbnailJob = job;
        var archive = (TextureCategory.SelectedItem as Category)?.Archive;
        var results = catalog.Where(t => (string.IsNullOrEmpty(archive) || t.Archive == archive) &&
            t.ToString().Contains(TextureFilter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        pageCount = Math.Max(1, (results.Length + PageSize - 1) / PageSize);
        texturePage = Math.Clamp(texturePage, 0, pageCount - 1);
        var tiles = results.Skip(texturePage * PageSize).Take(PageSize).Select(t => new Tile(t)).ToArray();
        TextureList.ItemsSource = tiles;
        TextureStatus.Text = Loc.F("{0} textura(s)", results.Length);
        TexturePageInfo.Text = $"{texturePage + 1} / {pageCount}";
        try
        {
            await Task.Delay(180, job.Token);
            if (tiles.Length == 0) return;
            var data = TextureData;
            foreach (var tile in tiles)
            {
                if (job.IsCancellationRequested) break;
                try
                {
                    if (!thumbnailCache.TryGetValue(tile.Entry, out var image))
                    {
                        image = await RunTextureWork(() => TexturePreview.Extract(data, tile.Entry, 96), job.Token);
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
        if (TextureList.SelectedItem is not Tile tile) return;
        TextureInfo.Text = tile.Label;
        var job = new CancellationTokenSource();
        previewJob = job;
        try
        {
            var data = TextureData;
            if (thumbnailCache.TryGetValue(tile.Entry, out var thumbnail)) TextureImage.Source = thumbnail.Image;
            await Task.Delay(120, job.Token);
            var image = await RunTextureWork(() => TexturePreview.Extract(data, tile.Entry, 768), job.Token);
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
            if (MessageBox.Show(this,
                Loc.F("Deseja realmente exportar esta textura?\n\n{0}", entry),
                Loc.T("Confirmar exportação"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var dialog = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(entry.Name), Filter = "PNG|*.png|DDS|*.dds", DefaultExt = ".png" };
            if (dialog.ShowDialog(this) != true) return;
            var data = TextureData;
            SetTextureBusy(true, Loc.English ? "Exporting texture…" : "Exportando textura…");
            try
            {
                await RunTextureWork(() =>
                {
                    if (dialog.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        TextureConversion.ExportPng(data, entry, dialog.FileName);
                    else if (dialog.FileName.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                        TextureCatalog.Export(data, entry, dialog.FileName);
                    else throw new InvalidDataException("PNG / DDS");
                    return true;
                });
            }
            finally { SetTextureBusy(false); }
            TextureStatus.Text = dialog.FileName;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Exportar PNG / DDS")); }
    }

    private async void AddTexture_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var entry = SelectedTexture;

            if (MessageBox.Show(this,
                Loc.F("Deseja realmente importar uma substituição para esta textura?\n\n{0}", entry),
                Loc.T("Confirmar importação"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var dialog = new OpenFileDialog { Filter = "PNG / DDS|*.png;*.dds|PNG|*.png|DDS|*.dds" };
            if (dialog.ShowDialog(this) != true) return;
            var temp = Directory.CreateTempSubdirectory("MukyuTexture-");
            try
            {
                var originalDir = Directory.CreateDirectory(Path.Combine(temp.FullName, "original"));
                var original = Path.Combine(originalDir.FullName, entry.Name);
                var data = TextureData;
                var replacement = dialog.FileName;
                SetTextureBusy(true, Loc.English ? "Converting texture… please wait." : "Convertendo textura… aguarde.");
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
                TextureStatus.Text = "";
                if (!ConfirmTextureComparison(before, after)) return;
                textureDraft ??= Directory.CreateTempSubdirectory("MukyuTextureDraft-");
                var dir = Directory.CreateDirectory(Path.Combine(textureDraft.FullName, entry.Archive));
                string destination = Path.Combine(dir.FullName, entry.Name);
                FileUtil.CopyAtomic(replacement, destination);
                var existing = pendingTextures.FirstOrDefault(p => p.Entry == entry);
                if (existing != null) pendingTextures.Remove(existing);
                pendingTextures.Add(new PendingTexture(entry, destination));
                RefreshPendingTextures();
                TextureStatus.Text = Loc.English ? "Texture added to the mod." : "Textura adicionada ao mod.";
            }
            finally
            {
                if (Directory.Exists(temp.FullName)) temp.Delete(true);
            }

        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
    }

    private void RemovePendingTexture_Click(object sender, RoutedEventArgs e)
    {
        if (PendingTextureList.SelectedItem is not PendingTexture selected) return;
        try
        {
            File.Delete(selected.Path);
            pendingTextures.Remove(selected);
            RefreshPendingTextures();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar textura")); }
    }

    private async void FinishTextureMod_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = ModCreator.SanitizeName(TextureName.Text).TrimStart('.');
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException(Loc.T("Digite o nome do mod."));
            if (pendingTextures.Count == 0) return;
            var files = pendingTextures.ToArray();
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
            pendingTextures.Clear();
            CleanupTextureDraft();
            RefreshPendingTextures();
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











