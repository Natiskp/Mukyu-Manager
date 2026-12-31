using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NAudio.Wave;

namespace TNC.ModManager;

public partial class MainWindow
{
    private AudioEditorDocument? audioEditorDocument;
    private AudioSelection? audioEditorSelection;
    private TaskCompletionSource<AudioSelection?>? audioEditorCompletion;
    private CancellationTokenSource? audioEditorLoad;
    private FrameworkElement? audioEditorOrigin;
    private bool audioEditorAllowLoop, audioEditorRapidFire, updatingAudioEditor;
    private string editorPlaybackStatus = "";
    private double audioEditorPlayhead;
    private WaveOutEvent? editorOutput;
    private AudioSegmentPlayer? editorProvider;
    private DispatcherTimer? editorTimer;
    private double musicTrimStart;
    private double? musicTrimEnd;
    private double musicGain = 1, musicBpm, musicBeatOffset;
    private bool musicSnapBeats;

    private void InitializeAudioEditor()
    {
        SizeChanged += (_, _) => ResizeAudioWaveform();
        PreviewKeyDown += AudioEditorKeyDown;
        AudioWaveform.SelectionChanged += selection =>
        {
            StopEditorPlayback();
            audioEditorSelection = selection;
            UpdateAudioEditorFields();
        };
        AudioWaveform.SeekRequested += position =>
        {
            StopEditorPlayback();
            audioEditorPlayhead = position;
            UpdateEditorPlayhead();
        };
    }

    private async Task<AudioSelection?> ShowAudioEditorAsync(string path, FrameworkElement origin,
        bool allowLoop, AudioSelection? initial, bool rapidFire = false)
    {
        if (audioEditorCompletion != null) return null;
        StopAudioPreview();
        var completion = new TaskCompletionSource<AudioSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = new CancellationTokenSource();
        audioEditorCompletion = completion;
        audioEditorLoad = cancellation;
        audioEditorOrigin = origin;
        audioEditorAllowLoop = allowLoop;
        audioEditorRapidFire = rapidFire;
        audioEditorSelection = null;
        audioEditorPlayhead = 0;
        AudioEditorFile.Text = Path.GetFileName(path);
        AudioEditorStatus.Text = Loc.T("Carregando forma de onda…");
        AudioEditorProgress.Visibility = Visibility.Visible;
        AudioEditorProgress.Value = 0;
        AudioEditorControls.Visibility = Visibility.Collapsed;
        AudioEditorApplyButton.IsEnabled = false;
        CreatePageTitle.Visibility = Visibility.Collapsed;
        CreatePageDescription.Visibility = Visibility.Collapsed;
        origin.Visibility = Visibility.Collapsed;
        AudioEditorPanel.Visibility = Visibility.Visible;
        ResizeAudioWaveform();
        AudioEditorPanel.BringIntoView();

        try
        {
            var progress = new Progress<double>(p =>
            {
                if (audioEditorCompletion == completion) AudioEditorProgress.Value = p * 100;
            });
            var document = await Task.Run(() => AudioEditorDocument.Load(path, progress, cancellation.Token));
            if (audioEditorCompletion != completion || cancellation.IsCancellationRequested)
            {
                document.Dispose();
                return await completion.Task;
            }
            audioEditorDocument = document;
            double duration = document.Duration;
            double maxEnd = Math.Min(duration, allowLoop ? 1200 : 60);
            double start = Math.Clamp(initial?.TrimStart ?? 0, 0, Math.Max(0, duration - 0.01));
            double end = Math.Clamp(initial?.TrimEnd ?? maxEnd, Math.Min(duration, start + 0.01), duration);
            end = Math.Min(end, start + (allowLoop ? 1200 : 60));
            double loopStart = Math.Clamp(initial?.LoopStart ?? start, start, Math.Max(start, end - 0.01));
            double loopEnd = Math.Clamp(initial?.LoopEnd ?? end, Math.Min(end, loopStart + 0.01), end);
            audioEditorSelection = new AudioSelection(start, end, allowLoop && (initial?.LoopEnabled ?? true), loopStart, loopEnd, duration, initial?.Gain ?? 1, initial?.Bpm ?? 0, initial?.BeatOffset ?? 0, initial?.SnapBeats ?? false);
            audioEditorPlayhead = start;
            AudioWaveform.SetDocument(document);
            updatingAudioEditor = true;
            AudioZoomSlider.Value = 0;
            AudioPanSlider.Value = 0;
            updatingAudioEditor = false;
            AudioEditorHint.Text = Loc.T(allowLoop
                ? "Arraste as alças verdes para recortar, as roxas para ajustar o loop. Clique na onda para posicionar a reprodução."
                : "Arraste as alças verdes para recortar. Clique na onda para posicionar a reprodução.");
            AudioBeatControls.Visibility = allowLoop ? Visibility.Visible : Visibility.Collapsed;
            AudioLoopControls.Visibility = allowLoop ? Visibility.Visible : Visibility.Collapsed;
            AudioPreviewLoopButton.Visibility = allowLoop ? Visibility.Visible : Visibility.Collapsed;
            AudioGoLoopButton.Visibility = allowLoop ? Visibility.Visible : Visibility.Collapsed;
            AudioRapidFireButton.Visibility = rapidFire ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumnSpan(AudioTrimControls, allowLoop ? 1 : 3);
            AudioEditorProgress.Visibility = Visibility.Collapsed;
            AudioEditorControls.Visibility = Visibility.Visible;
            AudioEditorApplyButton.IsEnabled = true;
            UpdateAudioEditorFields();
            UpdateAudioViewport();
            AudioEditorStatus.Text = Loc.T(rapidFire
                ? "O jogo pode reiniciar este efeito a cada disparo. Teste o trecho com a simulação de tiros rápidos."
                : "Arraste os marcadores ou digite os tempos.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (audioEditorCompletion == completion)
            {
                AudioEditorStatus.Text = ex.Message;
                AudioEditorProgress.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            if (audioEditorLoad == cancellation) audioEditorLoad = null;
            cancellation.Dispose();
        }
        return await completion.Task;
    }

    private void CloseAudioEditor(AudioSelection? result = null)
    {
        var completion = audioEditorCompletion;
        if (completion == null) return;
        audioEditorCompletion = null;
        audioEditorLoad?.Cancel();
        StopEditorPlayback();
        AudioWaveform.SetDocument(null);
        audioEditorDocument?.Dispose();
        audioEditorDocument = null;
        audioEditorSelection = null;
        AudioEditorPanel.Visibility = Visibility.Collapsed;
        CreatePageTitle.Visibility = Visibility.Visible;
        CreatePageDescription.Visibility = Visibility.Visible;
        if (audioEditorOrigin != null) audioEditorOrigin.Visibility = Visibility.Visible;
        audioEditorOrigin = null;
        completion.TrySetResult(result);
    }

    private async void OpenMusicAudioEditor_Click(object sender, RoutedEventArgs e)
    {
        string path = CreateAudioBox.Text.Trim();
        if (!File.Exists(path))
        {
            MusicAudioStatus.Text = Loc.T("Escolha um arquivo de áudio primeiro.");
            return;
        }

        double start = TryParseSeconds(CreateLoopStartBox.Text, out double parsedStart) && double.IsFinite(parsedStart) && parsedStart >= 0 ? parsedStart : 0;
        double end = TryParseSeconds(CreateLoopEndBox.Text, out double parsed) && double.IsFinite(parsed) ? parsed : double.PositiveInfinity;
        var initial = new AudioSelection(musicTrimStart, musicTrimEnd ?? double.PositiveInfinity,
            CreateLoopCheck.IsChecked == true, musicTrimStart + start, musicTrimStart + end, Gain: musicGain, Bpm: musicBpm, BeatOffset: musicBeatOffset, SnapBeats: musicSnapBeats);
        var edited = await ShowAudioEditorAsync(path, CreateMusicPanel, true, initial);
        if (edited == null) return;
        musicTrimStart = edited.TrimStart;
        musicTrimEnd = edited.TrimEnd;
        musicGain = edited.Gain;
        musicBpm = edited.Bpm;
        musicBeatOffset = edited.BeatOffset;
        musicSnapBeats = edited.SnapBeats;
        CreateLoopCheck.IsChecked = edited.LoopEnabled;
        CreateLoopStartBox.Text = Number(edited.LoopStart - edited.TrimStart);
        CreateLoopEndBox.Text = Number(edited.LoopEnd - edited.TrimStart);
        RefreshMusicTrim();
    }

    private async void EditPendingTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PendingTrackItem item }) return;
        var request = item.Request;
        bool setLoop = request.SetLoop;
        double loopStart = request.LoopStartSeconds;
        double? loopEnd = request.LoopEndSeconds;
        if (request.AlreadyEncoded && request.ExistingLoopPath != null)
        {
            try
            {
                var existing = LoopPatcher.ReadLoopFile(request.ExistingLoopPath);
                loopStart = existing.Start / 44100d;
                loopEnd = existing.End / 44100d;
                setLoop = true;
            }
            catch (Exception ex) { MusicAudioStatus.Text = ex.Message; return; }
        }
        var initial = new AudioSelection(request.TrimStartSeconds, request.TrimEndSeconds ?? double.PositiveInfinity,
            setLoop, request.TrimStartSeconds + loopStart,
            request.TrimStartSeconds + (loopEnd ?? double.PositiveInfinity), Gain: request.Gain, Bpm: request.Bpm, BeatOffset: request.BeatOffset, SnapBeats: request.SnapBeats);
        var edited = await ShowAudioEditorAsync(request.AudioPath, CreateMusicPanel, true, initial);
        if (edited == null) return;
        int index = pendingTracks.IndexOf(item);
        if (index < 0) return;
        bool keepEncoded = request.AlreadyEncoded && edited.Gain == 1 && edited.TrimStart < 0.0001 &&
            Math.Abs(edited.TrimEnd - edited.SourceDuration) < 0.001;
        request = request with
        {
            AlreadyEncoded = keepEncoded,
            ExistingLoopPath = null,
            TrimStartSeconds = keepEncoded ? 0 : edited.TrimStart,
            TrimEndSeconds = keepEncoded ? null : edited.TrimEnd,
            SetLoop = edited.LoopEnabled,
            LoopStartSeconds = edited.LoopStart - edited.TrimStart,
            LoopEndSeconds = edited.LoopEnd - edited.TrimStart,
            Gain = edited.Gain, Bpm = edited.Bpm, BeatOffset = edited.BeatOffset, SnapBeats = edited.SnapBeats
        };
        pendingTracks[index] = new PendingTrackItem(request, BuildPendingDisplay(request));
        UpdatePendingUi();
    }

    private void ResetMusicTrim()
    {
        musicTrimStart = 0;
        musicTrimEnd = null;
        musicGain = 1; musicBpm = 0; musicBeatOffset = 0; musicSnapBeats = false;
        RefreshMusicTrim();
    }

    private void RefreshMusicTrim()
    {
        if (MusicTrimStatus == null) return;
        MusicTrimStatus.Text = musicTrimEnd.HasValue
            ? Loc.F("Corte: {0} – {1}", AudioWaveformView.FormatTime(musicTrimStart), AudioWaveformView.FormatTime(musicTrimEnd.Value))
            : Loc.T("Áudio completo");
    }

    private static string Number(double value) => value.ToString("0.000000", CultureInfo.InvariantCulture);

    private void UpdateAudioEditorFields()
    {
        if (audioEditorSelection is not { } s) return;
        updatingAudioEditor = true;
        AudioGainSlider.Value = s.Gain * 100;
        AudioGainLabel.Text = $"{s.Gain * 100:0}%";
        AudioBpmBox.Text = s.Bpm > 0 ? s.Bpm.ToString("0.###", CultureInfo.InvariantCulture) : "";
        AudioBeatOffsetBox.Text = Number(s.BeatOffset);
        AudioSnapCheck.IsChecked = s.SnapBeats;
        AudioTrimStartBox.Text = Number(s.TrimStart);
        AudioTrimEndBox.Text = Number(s.TrimEnd);
        AudioLoopStartBox.Text = Number(s.LoopStart);
        AudioLoopEndBox.Text = Number(s.LoopEnd);
        AudioEditorLoopCheck.IsChecked = s.LoopEnabled;
        AudioLoopStartBox.IsEnabled = s.LoopEnabled;
        AudioLoopEndBox.IsEnabled = s.LoopEnabled;
        AudioPreviewLoopButton.IsEnabled = s.LoopEnabled;
        AudioGoLoopButton.IsEnabled = s.LoopEnabled;
        updatingAudioEditor = false;
        AudioWaveform.SetSelection(s);
        AudioSelectionDuration.Text = Loc.F("Duração selecionada: {0}", AudioWaveformView.FormatTime(s.Duration));
        UpdateEditorPlayhead();
    }

    private bool ReadAudioEditorFields()
    {
        if (audioEditorDocument == null || audioEditorSelection == null) return false;
        bool loop = audioEditorAllowLoop && AudioEditorLoopCheck.IsChecked == true;
        if (!TryParseSeconds(AudioTrimStartBox.Text, out double start) ||
            !TryParseSeconds(AudioTrimEndBox.Text, out double end))
        {
            AudioEditorStatus.Text = Loc.T("Digite tempos válidos em segundos.");
            return false;
        }
        double total = audioEditorDocument.Duration;
        if (Math.Abs(end - total) < 0.000001) end = total;
        double ls = start, le = end;
        if (loop && (!TryParseSeconds(AudioLoopStartBox.Text, out ls) || !TryParseSeconds(AudioLoopEndBox.Text, out le)))
        {
            AudioEditorStatus.Text = Loc.T("Digite tempos válidos em segundos.");
            return false;
        }
        if (Math.Abs(le - end) < 0.000001) le = end;
        if (Math.Abs(ls - start) < 0.000001) ls = start;
        var s = audioEditorSelection with { TrimStart = start, TrimEnd = end, LoopEnabled = loop, LoopStart = ls, LoopEnd = le };
        if (!s.IsValid(total, audioEditorAllowLoop ? 1 : 0.01, audioEditorAllowLoop ? 1200 : 60))
        {
            AudioEditorStatus.Text = Loc.T(audioEditorAllowLoop
                ? "O corte precisa durar pelo menos 1 segundo. O loop deve ficar dentro do corte."
                : "O efeito selecionado deve durar entre 0,01 e 60 segundos.");
            return false;
        }
        audioEditorSelection = s;
        UpdateAudioEditorFields();
        return true;
    }

    private void AudioGainChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingAudioEditor || audioEditorSelection == null) return;
        double gain = e.NewValue / 100;
        audioEditorSelection = audioEditorSelection with { Gain = gain };
        AudioGainLabel.Text = $"{e.NewValue:0}%";
        if (editorProvider != null) editorProvider.Gain = (float)gain;
        AudioWaveform.SetSelection(audioEditorSelection);
    }

    private void AudioBeatChanged(object sender, RoutedEventArgs e)
    {
        if (updatingAudioEditor || audioEditorSelection == null || !audioEditorAllowLoop) return;
        double bpm = 0;
        if ((!string.IsNullOrWhiteSpace(AudioBpmBox.Text) &&
            (!TryParseSeconds(AudioBpmBox.Text, out bpm) || !double.IsFinite(bpm) || bpm < 20 || bpm > 400)) ||
            !TryParseSeconds(AudioBeatOffsetBox.Text, out double beatOffset) || !double.IsFinite(beatOffset) || Math.Abs(beatOffset) > 1200)
        {
            AudioEditorStatus.Text = Loc.T("Digite um BPM entre 20 e 400 e um tempo válido para a primeira batida.");
            return;
        }
        audioEditorSelection = audioEditorSelection with { Bpm = bpm, BeatOffset = beatOffset, SnapBeats = AudioSnapCheck.IsChecked == true };
        AudioWaveform.SetSelection(audioEditorSelection);
    }

    private void AudioBeatCursor_Click(object sender, RoutedEventArgs e)
    {
        AudioBeatOffsetBox.Text = Number(audioEditorPlayhead);
        AudioBeatChanged(sender, e);
    }

    private void AudioAlignLoop_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadAudioEditorFields() || audioEditorSelection is not { Bpm: > 0, LoopEnabled: true } s) return;
        double beat = 60 / s.Bpm;
        double first = Math.Ceiling((s.TrimStart - s.BeatOffset) / beat);
        double last = Math.Floor((s.TrimEnd - s.BeatOffset) / beat);
        if (last - first < 1) return;
        double start = Math.Clamp(Math.Round((s.LoopStart - s.BeatOffset) / beat), first, last - 1);
        double end = Math.Clamp(Math.Round((s.LoopEnd - s.BeatOffset) / beat), start + 1, last);
        StopEditorPlayback();
        audioEditorSelection = s with { LoopStart = Math.Max(s.TrimStart, s.BeatOffset + start * beat),
            LoopEnd = Math.Min(s.TrimEnd, s.BeatOffset + end * beat) };
        UpdateAudioEditorFields();
    }

    private void AudioEditorFieldsChanged(object sender, RoutedEventArgs e)
    {
        if (updatingAudioEditor || audioEditorDocument == null) return;
        StopEditorPlayback();
        if (ReadAudioEditorFields()) AudioEditorStatus.Text = Loc.T("Seleção atualizada.");
    }

    private void AudioEditorLoopChanged(object sender, RoutedEventArgs e)
    {
        if (updatingAudioEditor || audioEditorSelection == null) return;
        StopEditorPlayback();
        audioEditorSelection = audioEditorSelection with { LoopEnabled = AudioEditorLoopCheck.IsChecked == true };
        UpdateAudioEditorFields();
    }

    private void ResizeAudioWaveform()
    {
        if (AudioEditorPanel?.Visibility != Visibility.Visible) return;
        double height = ActualHeight > 0 ? ActualHeight : Height;
        AudioWaveform.Height = Math.Clamp(height - (audioEditorAllowLoop ? 565 : 530), 150, 320);
    }

    private void AudioViewportChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updatingAudioEditor) UpdateAudioViewport();
    }

    private void UpdateAudioViewport()
    {
        if (audioEditorDocument == null || AudioPanSlider == null || AudioZoomSlider == null) return;
        double total = audioEditorDocument.Duration;
        double zoom = Math.Min(Math.Pow(2, AudioZoomSlider.Value), Math.Max(1, total / 0.005));
        double width = total / zoom;
        double start = (total - width) * AudioPanSlider.Value;
        AudioWaveform.SetViewport(start, start + width);
        AudioZoomLabel.Text = $"{zoom:0.#}×";
    }

    private void ResetAudioEditor_Click(object sender, RoutedEventArgs e)
    {
        if (audioEditorDocument == null) return;
        StopEditorPlayback();
        double end = Math.Min(audioEditorDocument.Duration, audioEditorAllowLoop ? 1200 : 60);
        audioEditorSelection = new AudioSelection(0, end, audioEditorAllowLoop, 0, end, audioEditorDocument.Duration);
        audioEditorPlayhead = 0;
        AudioZoomSlider.Value = 0;
        AudioPanSlider.Value = 0;
        UpdateAudioEditorFields();
    }

    private void UpdateEditorPlayhead()
    {
        if (audioEditorDocument == null) return;
        if (AudioFollowCheck.IsChecked == true) FollowEditorPlayhead();
        AudioWaveform.SetPlayhead(audioEditorPlayhead);
        AudioEditorTime.Text = $"{AudioWaveformView.FormatTime(audioEditorPlayhead)} / {AudioWaveformView.FormatTime(audioEditorDocument.Duration)}";
    }

    private void FollowEditorPlayhead()
    {
        if (audioEditorDocument == null) return;
        double total = audioEditorDocument.Duration;
        double zoom = Math.Min(Math.Pow(2, AudioZoomSlider.Value), Math.Max(1, total / 0.005));
        double width = total / zoom;
        double remaining = total - width;
        if (remaining <= 0) return;
        double start = remaining * AudioPanSlider.Value;
        if (audioEditorPlayhead < start || audioEditorPlayhead > start + width)
            AudioPanSlider.Value = Math.Clamp((audioEditorPlayhead - width / 4) / remaining, 0, 1);
    }

    private void GoToEditorPosition(double position)
    {
        StopEditorPlayback();
        audioEditorPlayhead = position;
        FollowEditorPlayhead();
        UpdateEditorPlayhead();
    }

    private void GoTrimStart_Click(object sender, RoutedEventArgs e)
    {
        if (audioEditorSelection != null && ReadAudioEditorFields())
            GoToEditorPosition(audioEditorSelection.TrimStart);
    }

    private void GoLoopStart_Click(object sender, RoutedEventArgs e)
    {
        if (audioEditorSelection != null && ReadAudioEditorFields() && audioEditorSelection.LoopEnabled)
            GoToEditorPosition(audioEditorSelection.LoopStart);
    }

    private void AudioEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (HelpPanel.IsKeyboardFocusWithin || AudioEditorPanel.Visibility != Visibility.Visible || e.Key != Key.Space) return;
        e.Handled = true;
        if (!e.IsRepeat) ToggleEditorPlayback();
    }

    private void PauseEditor_Click(object sender, RoutedEventArgs e) => ToggleEditorPlayback();

    private void ToggleEditorPlayback()
    {
        if (audioEditorDocument == null) return;
        try
        {
            if (editorOutput?.PlaybackState == PlaybackState.Playing)
            {
                editorOutput.Pause();
                editorTimer?.Stop();
                if (editorProvider != null)
                    audioEditorPlayhead = editorProvider.PlaybackTime(editorOutput.GetPosition());
                UpdateEditorPlayhead();
                AudioEditorStatus.Text = Loc.T("Reprodução pausada.");
            }
            else if (editorOutput?.PlaybackState == PlaybackState.Paused)
            {
                editorOutput.Play();
                editorTimer?.Start();
                AudioEditorStatus.Text = editorPlaybackStatus;
            }
            else StartEditorPlayback(false);
        }
        catch (Exception ex)
        {
            StopEditorPlayback();
            AudioEditorStatus.Text = ex.Message;
        }
    }
    private void PlayEditorSelection_Click(object sender, RoutedEventArgs e) => StartEditorPlayback(false);
    private void PlayEditorLoop_Click(object sender, RoutedEventArgs e) => StartEditorPlayback(true);

    private void PlayRapidFire_Click(object sender, RoutedEventArgs e) => StartEditorPlayback(false, true);

    private void StartEditorPlayback(bool loop, bool rapidFire = false)
    {
        if (!ReadAudioEditorFields() || audioEditorSelection is not { } s || audioEditorDocument == null) return;
        StopEditorPlayback();
        if (loop && !s.LoopEnabled || rapidFire && !audioEditorRapidFire) return;
        double start = rapidFire ? s.TrimStart : loop ? Math.Max(s.LoopStart, s.LoopEnd - 2) :
            audioEditorPlayhead >= s.TrimStart && audioEditorPlayhead < s.TrimEnd ? audioEditorPlayhead : s.TrimStart;
        double end = rapidFire ? Math.Min(s.TrimEnd, s.TrimStart + 5d / 60) : loop ? s.LoopEnd : s.TrimEnd;
        double? repeatStart = rapidFire ? s.TrimStart : loop ? s.LoopStart : null;
        try
        {
            var provider = new AudioSegmentPlayer(audioEditorDocument.WavePath, start, end, repeatStart, rapidFire ? 5d / 60 : null) { Gain = (float)s.Gain };
            var output = new WaveOutEvent { Volume = 0.65f, DesiredLatency = 100 };
            editorProvider = provider;
            editorOutput = output;
            output.Init(provider);
            output.PlaybackStopped += (_, e) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (editorOutput != output) return;
                audioEditorPlayhead = provider.PlaybackTime(output.GetPosition());
                StopEditorPlayback();
                UpdateEditorPlayhead();
                AudioEditorStatus.Text = e.Exception?.Message ?? Loc.T("Reprodução encerrada.");
            }));
            output.Play();
            audioEditorPlayhead = start;
            UpdateEditorPlayhead();
            editorTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background,
                (_, _) =>
                {
                    if (editorOutput == null || editorProvider == null) return;
                    audioEditorPlayhead = editorProvider.PlaybackTime(editorOutput.GetPosition());
                    UpdateEditorPlayhead();
                }, Dispatcher);
            editorTimer.Start();
            editorPlaybackStatus = Loc.T(rapidFire ? "Simulando disparos a cada 83 ms…" :
                loop ? "Testando a transição do loop…" : "Reproduzindo a seleção…");
            AudioEditorStatus.Text = editorPlaybackStatus;
        }
        catch (Exception ex)
        {
            StopEditorPlayback();
            AudioEditorStatus.Text = ex.Message;
        }
    }

    private void StopEditorPlayback()
    {
        editorTimer?.Stop();
        var output = editorOutput;
        var provider = editorProvider;
        editorOutput = null;
        editorProvider = null;
        try { output?.Stop(); }
        finally { output?.Dispose(); provider?.Dispose(); }
    }

    private void StopEditorAudio_Click(object sender, RoutedEventArgs e)
    {
        StopEditorPlayback();
        AudioEditorStatus.Text = Loc.T("Reprodução parada.");
    }

    private void ApplyAudioEditor_Click(object sender, RoutedEventArgs e)
    {
        if (ReadAudioEditorFields()) CloseAudioEditor(audioEditorSelection);
    }

    private void CancelAudioEditor_Click(object sender, RoutedEventArgs e) => CloseAudioEditor();
}







