using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private sealed record PendingEffect(TextureEntry Entry, string Path)
    {
        public string Label => Entry.Name;
    }

    private sealed record EffectChoice(TextureEntry Entry, string Label);

    private static string EffectLabel(TextureEntry entry)
    {
        string? label = entry.Name.ToLowerInvariant() switch
        {
            "plst00.wav" => Loc.T("Tiro do personagem"),
            "gun00.wav" => Loc.T("Selo Fantasioso (início)"),
            "tan00.wav" or "tan01.wav" or "tan02.wav" => Loc.T("Disparo inimigo"),
            "lazer00.wav" or "lazer01.wav" => "Laser",
            "graze.wav" => "Graze",
            "powerup.wav" => "Power up",
            "pause.wav" => Loc.T("Pausa"),
            "select00.wav" => Loc.T("Seleção"),
            "cancel00.wav" => Loc.T("Cancelar"),
            "ok00.wav" => Loc.T("Confirmar"),
            _ => null
        };
        return label == null ? entry.Name : $"{entry.Name} — {label}";
    }

    private readonly ObservableCollection<PendingEffect> pendingEffects = new();
    private DirectoryInfo? effectDraft;
    private readonly Dictionary<TextureEntry, byte[]> effectAudioCache = new();
    private string? effectCacheVersion;

    private void RefreshPendingEffects()
    {
        if (PendingEffectsList == null) return;
        PendingEffectsList.ItemsSource = pendingEffects;
        EffectsCount.Text = Loc.F("{0} efeito(s) sonoro(s)", pendingEffects.Count);
        CreateEffectsButton.IsEnabled = pendingEffects.Count > 0;
        CreateEffectsButton.Visibility = IsCombinedDraft ? Visibility.Collapsed : Visibility.Visible;
        RefreshCombinedDraft();
    }

    private void RefreshEffectLabels()
    {
        if (EffectsList.ItemsSource is not IEnumerable<EffectChoice> current) return;
        var selected = (EffectsList.SelectedItem as EffectChoice)?.Entry;
        var entries = current.Select(e => new EffectChoice(e.Entry, EffectLabel(e.Entry))).ToArray();
        EffectsList.ItemsSource = entries;
        EffectsList.SelectedItem = entries.FirstOrDefault(e => e.Entry == selected);
    }

    private async void OpenEffects_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string data = TextureData;
            textureBusy = true;
            IsEnabled = false;
            var entries = await RunTextureWork(() => SoundEffectCatalog.Read(data));
            EffectsList.ItemsSource = entries
                .OrderBy(e => e.Name.Equals("plst00.wav", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => new EffectChoice(e, EffectLabel(e))).ToArray();
            CreateMenuPanel.Visibility = Visibility.Collapsed;
            EffectsPanel.Visibility = Visibility.Visible;
            RefreshPendingEffects();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Criar efeitos sonoros")); }
        finally { textureBusy = false; IsEnabled = true; }
    }

    private TextureEntry SelectedEffect => (EffectsList.SelectedItem as EffectChoice)?.Entry ??
        throw new InvalidOperationException(Loc.T("Selecione um efeito sonoro."));

    private async void ListenEffect_Click(object sender, RoutedEventArgs e)
    {
        StopAudioPreview();
        var job = new CancellationTokenSource();
        effectListenJob = job;
        try
        {
            var entry = SelectedEffect;
            var data = TextureData;
            var archive = new FileInfo(Path.Combine(data, entry.Archive));
            string version = $"{archive.FullName}|{archive.Length}|{archive.LastWriteTimeUtc.Ticks}";
            if (version != effectCacheVersion)
            {
                effectAudioCache.Clear();
                effectCacheVersion = version;
            }

            if (!effectAudioCache.TryGetValue(entry, out var bytes))
            {
                SetAudioStatus(Loc.T("Carregando áudio…"));
                bytes = await RunTextureWork(() =>
                {
                    var temp = Directory.CreateTempSubdirectory("MukyuEffectPreview-");
                    try
                    {
                        var path = Path.Combine(temp.FullName, entry.Name);
                        TextureCatalog.Export(data, entry, path);
                        return File.ReadAllBytes(path);
                    }
                    finally { temp.Delete(true); }
                }, job.Token);
                if (job.IsCancellationRequested) return;
                effectAudioCache[entry] = bytes;
            }
            if (!job.IsCancellationRequested)
            {
                effectListenJob = null;
                PlayWaveBytes(bytes, entry.Name);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!job.IsCancellationRequested) ReportAudioError(ex);
        }
        finally
        {
            if (effectListenJob == job) effectListenJob = null;
            job.Dispose();
        }
    }

    private async void ExportEffect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var entry = SelectedEffect;
            if (MessageBox.Show(this, Loc.F("Deseja realmente exportar este efeito sonoro?\n\n{0}", entry.Name),
                Loc.T("Confirmar exportação"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var dialog = new SaveFileDialog { FileName = entry.Name, Filter = "WAV|*.wav", DefaultExt = ".wav" };
            if (dialog.ShowDialog(this) != true) return;
            var data = TextureData;
            textureBusy = true;
            IsEnabled = false;
            try { await RunTextureWork(() => { TextureCatalog.Export(data, entry, dialog.FileName); return true; }); }
            finally { textureBusy = false; IsEnabled = true; }
            EffectsStatus.Text = dialog.FileName;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Criar efeitos sonoros")); }
    }

    private async void AddEffect_Click(object sender, RoutedEventArgs e) => await AddEffectAsync(false);

    private async void AddEditedEffect_Click(object sender, RoutedEventArgs e) => await AddEffectAsync(true);

    private async Task AddEffectAsync(bool edit)
    {
        DirectoryInfo? temp = null;
        try
        {
            var entry = SelectedEffect;
            if (MessageBox.Show(this, Loc.F("Deseja realmente substituir este efeito sonoro?\n\n{0}", entry.Name),
                Loc.T("Confirmar importação"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var dialog = new OpenFileDialog { Filter = Loc.T("Áudio (*.wav;*.mp3;*.flac;*.ogg)|*.wav;*.mp3;*.flac;*.ogg|Todos os arquivos (*.*)|*.*") };
            if (dialog.ShowDialog(this) != true) return;
            AudioSelection? selection = null;
            if (edit)
            {
                selection = await ShowAudioEditorAsync(dialog.FileName, EffectsPanel, false, null, SoundEffectCatalog.IsPlayerShot(entry));
                if (selection == null) return;
            }
            StopAudioPreview();
            var data = TextureData;
            temp = Directory.CreateTempSubdirectory("MukyuEffect-");
            var original = Path.Combine(temp.FullName, "original.wav");
            var converted = Path.Combine(temp.FullName, "converted.wav");
            textureBusy = true;
            IsEnabled = false;
            EffectsStatus.Text = Loc.T("Convertendo efeito sonoro…");
            try
            {
                await RunTextureWork(() =>
                {
                    TextureCatalog.Export(data, entry, original);
                    SoundEffectCatalog.Convert(original, dialog.FileName, converted,
                        selection?.TrimStart ?? 0, selection?.TrimEnd, selection?.Gain ?? 1);
                    return true;
                });
            }
            finally { textureBusy = false; IsEnabled = true; }

            effectDraft ??= Directory.CreateTempSubdirectory("MukyuEffectsDraft-");
            string destination = Path.Combine(effectDraft.FullName, entry.Name);
            FileUtil.CopyAtomic(converted, destination);
            var previous = pendingEffects.FirstOrDefault(p => p.Entry == entry);
            if (previous != null) pendingEffects.Remove(previous);
            pendingEffects.Add(new PendingEffect(entry, destination));
            RefreshPendingEffects();
            EffectsStatus.Text = Loc.T("Efeito sonoro adicionado ao mod.");
            PendingEffectsList.SelectedItem = pendingEffects.Last();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Criar efeitos sonoros")); }
        finally { temp?.Delete(true); }
    }

    private void ListenPendingEffect_Click(object sender, RoutedEventArgs e)
    {
        if (PendingEffectsList.SelectedItem is PendingEffect item)
            try { PlayAudio(item.Path); }
            catch (Exception ex) { ReportAudioError(ex); }
    }

    private void RemoveEffect_Click(object sender, RoutedEventArgs e)
    {
        if (PendingEffectsList.SelectedItem is not PendingEffect item) return;
        StopAudioPreview();
        try
        {
            File.Delete(item.Path);
            pendingEffects.Remove(item);
            RefreshPendingEffects();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Criar efeitos sonoros")); }
    }

    private void BrowseEffectIcon_Click(object sender, RoutedEventArgs e) => BrowseModImage(EffectsIcon);
    private void ClearEffectIcon_Click(object sender, RoutedEventArgs e) => EffectsIcon.Clear();

    private async void CreateEffects_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string name = ModCreator.SanitizeName(EffectsName.Text).TrimStart('.');
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException(Loc.T("Digite o nome do mod."));
            var effects = pendingEffects.Select(p => new ModSoundRequest(p.Entry, p.Path)).ToArray();
            if (effects.Length == 0) return;
            StopAudioPreview();
            var request = new ModCreateRequest(name, [], EffectsIcon.Text.Trim(), Effects: effects);
            string root = ModsFolder;
            textureBusy = true;
            IsEnabled = false;
            try { await RunTextureWork(() => ModCreator.Create(request, root)); }
            finally { textureBusy = false; IsEnabled = true; }
            pendingEffects.Clear();
            CleanupEffectDraft();
            RefreshPendingEffects();
            EffectsName.Clear();
            EffectsIcon.Clear();
            LoadImportedMods();
            EffectsStatus.Text = Loc.T("Vá em Meus Mods, marque o mod e clique em Salvar.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Criar efeitos sonoros")); }
    }

    private void CleanupEffectDraft()
    {
        StopAudioPreview();
        try { effectDraft?.Delete(true); } catch (IOException) { }
        effectDraft = null;
    }

    private void CleanupAudio()
    {
        CleanupEffectDraft();
        effectAudioCache.Clear();
    }
}









