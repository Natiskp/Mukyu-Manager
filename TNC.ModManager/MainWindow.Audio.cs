using System.IO;
using System.Windows;
using System.Windows.Controls;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TNC.ModManager;

public partial class MainWindow
{
    private WaveOutEvent? previewPlayer;
    private IDisposable? previewSource;
    private CancellationTokenSource? effectListenJob;

    private void SetAudioStatus(string text)
    {
        foreach (var status in new[] { MusicAudioStatus, EffectsAudioStatus, ModAudioStatus })
            if (status != null) status.Text = text;
    }

    private void ReportAudioError(Exception ex) =>
        SetAudioStatus(Loc.T("Não foi possível reproduzir o áudio.") + " " + ex.Message);

    private void StopAudioPreview()
    {
        effectListenJob?.Cancel();
        var player = previewPlayer;
        var source = previewSource;
        if (player != null || effectListenJob != null) SetAudioStatus("");
        previewPlayer = null;
        previewSource = null;
        try { player?.Stop(); }
        finally { player?.Dispose(); source?.Dispose(); }
    }

    private void StartAudio(IWaveProvider provider, IDisposable source, string label)
    {
        var player = new WaveOutEvent { Volume = 0.65f, DesiredLatency = 150 };
        try
        {
            player.Init(provider);
            previewSource = source;
            previewPlayer = player;
            player.PlaybackStopped += (_, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (previewPlayer != player) return;
                StopAudioPreview();
                if (e.Exception != null) ReportAudioError(e.Exception);
                else SetAudioStatus(Loc.T("Reprodução encerrada."));
            }));
            player.Play();
            SetAudioStatus(Loc.F("Reproduzindo {0}", label));
        }
        catch
        {
            if (previewPlayer == player) StopAudioPreview();
            else { player.Dispose(); source.Dispose(); }
            throw;
        }
    }

    private void PlayAudio(string path, double trimStart = 0, double? trimEnd = null, double gain = 1)
    {
        StopAudioPreview();
        string label = Path.GetFileName(path);
        if (trimStart > 0 || trimEnd.HasValue || gain != 1)
        {
            var audio = GameOpusConverter.AudioSource.Open(path);
            ISampleProvider selection;
            try { selection = AudioSlice.Apply(audio.Provider, trimStart, trimEnd, gain); }
            catch { audio.Dispose(); throw; }
            StartAudio(new SampleToWaveProvider(selection), audio, label);
            return;
        }
        if (Path.GetExtension(path).Equals(".opus", StringComparison.OrdinalIgnoreCase))
        {
            var opus = new GameOpusPreview(path);
            StartAudio(opus, opus, label);
        }
        else if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            var wave = new WaveFileReader(path);
            StartAudio(wave, wave, label);
        }
        else
        {
            var audio = GameOpusConverter.AudioSource.Open(path);
            StartAudio(new SampleToWaveProvider(audio.Provider), audio, label);
        }
    }

    private void PlayWaveBytes(byte[] bytes, string label)
    {
        StopAudioPreview();
        var wave = new WaveFileReader(new MemoryStream(bytes, writable: false));
        StartAudio(wave, wave, label);
    }

    private void StopAudio_Click(object sender, RoutedEventArgs e)
    {
        StopAudioPreview();
        SetAudioStatus(Loc.T("Reprodução parada."));
    }

    private void PreviewClassic_Click(object sender, RoutedEventArgs e) => PreviewGameTrack("bgm2");
    private void PreviewNewClassic_Click(object sender, RoutedEventArgs e) => PreviewGameTrack("bgm");

    private void PreviewGameTrack(string folder)
    {
        try
        {
            int track = CreateTrackBox.SelectedIndex + 1;
            if (track < 1) return;
            PlayAudio(Path.Combine(TextureData, folder, $"th06_{track:00}.opus"));
        }
        catch (Exception ex) { ReportAudioError(ex); }
    }

    private void PreviewSelectedAudio_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = CreateAudioBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException(Loc.T("Escolha um arquivo de áudio primeiro."));
            PlayAudio(path, musicTrimStart, musicTrimEnd, musicGain);
        }
        catch (Exception ex) { ReportAudioError(ex); }
    }

    private void PreviewPendingTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PendingTrackItem item })
            try { PlayAudio(item.Request.AudioPath, item.Request.TrimStartSeconds, item.Request.TrimEndSeconds, item.Request.Gain); }
            catch (Exception ex) { ReportAudioError(ex); }
    }

    private sealed record AudioItem(string Label, string Path);

    private void ListenMod_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string folder }) return;
        StopAudioPreview();
        try
        {
            if (Path.GetFileName(folder) != folder) throw new InvalidDataException(folder);
            var mod = mods.FirstOrDefault(m => m.FolderName == folder);
            var content = MusicModScanner.Scan(Path.Combine(ModsFolder, folder));
            var items = content.Tracks.Select(t => new AudioItem(t.Folder + " / " + t.FileName, t.SourcePath))
                .Concat(content.Effects.Select(p => new AudioItem(p.Key.Name, p.Value))).ToList();
            ModAudioTitle.Text = mod?.DisplayName ?? folder;
            ModAudioList.ItemsSource = items;
            ModAudioList.SelectedIndex = items.Count > 0 ? 0 : -1;
            ModAudioPanel.Visibility = Visibility.Visible;
            ModAudioPanel.BringIntoView();
            SetAudioStatus(items.Count > 0 ? Loc.T("Selecione um áudio e clique em Ouvir.") : Loc.T("Este mod não contém áudio."));
        }
        catch (Exception ex)
        {
            ModAudioPanel.Visibility = Visibility.Visible;
            ModAudioList.ItemsSource = null;
            ReportAudioError(ex);
        }
    }

    private void PlayModAudio_Click(object sender, RoutedEventArgs e)
    {
        if (ModAudioList.SelectedItem is not AudioItem item) return;
        try { PlayAudio(item.Path); }
        catch (Exception ex) { ReportAudioError(ex); }
    }

    private void CloseModAudio_Click(object sender, RoutedEventArgs e)
    {
        StopAudioPreview();
        ModAudioPanel.Visibility = Visibility.Collapsed;
        ModAudioList.ItemsSource = null;
    }
}



