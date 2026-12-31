using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TNC.ModManager;

public partial class MainWindow
{
    private sealed record PreviewSceneChoice(int? Scene, string Label)
    {
        public override string ToString() => Label;
    }

    private List<DialoguePreviewFrame> dialoguePreviewFrames = [];
    private List<DialoguePreviewFrame> currentPreviewFrames = [];
    private Dictionary<TextureEntry, string> dialoguePreviewDraftTextures = new();
    private ModTrackRequest[] dialoguePreviewTracks = [];
    private readonly Dictionary<(TextureEntry Entry, int Cell), BitmapSource> dialoguePlaybackPortraits = new();
    private readonly Dictionary<TextureEntry, BitmapSource> dialoguePlaybackSheets = new();
    private CancellationTokenSource? dialoguePlaybackLoad;
    private CancellationTokenSource? dialoguePlaybackImages;
    private DispatcherTimer? dialoguePlaybackTimer;
    private int dialoguePlaybackStage, dialoguePlaybackIndex;
    private int? dialoguePlayingSlot;
    private DialoguePresentationAssets? dialoguePresentation;
    private int lastPresentationScene = -1, lastPresentationIndex = -1;
    private bool dialoguePlaybackUpdating, dialoguePlaybackAuto;

    private void InitializeDialoguePlayback()
    {
        PreviewKeyDown += DialoguePlaybackKeyDown;
        SizeChanged += (_, _) => ResizeDialoguePlayback();
    }

    private void ResizeDialoguePlayback()
    {
        if (DialoguePlaybackPanel?.Visibility == Visibility.Visible)
            DialoguePlaybackPortraitGrid.Height = Math.Clamp(ActualHeight - 350, 250, 560);
    }

    private async void OpenDialoguePreview_Click(object sender, RoutedEventArgs e)
    {
        if (!dialogueMode || DialoguePlaybackPanel.Visibility == Visibility.Visible) return;
        GameTextGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        GameTextGrid.CommitEdit(DataGridEditingUnit.Row, true);
        StopAudioPreview();
        dialoguePreviewJob?.Cancel();
        dialoguePlaybackStage = (DialogueStageBox.SelectedItem as DialogueStage)?.Number ?? 1;
        string route = DialogueRouteBox.SelectedItem as string ?? "Reimu";
        string? language = TextLanguageBox.SelectedItem as string;
        var text = gameTextRows.Where(row => row.Language == language)
            .ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        var edits = pendingDialogueEdits.ToArray();
        dialoguePreviewDraftTextures = pendingTextures.ToDictionary(p => p.Entry, p => p.Path);
        dialoguePreviewTracks = pendingTracks.Where(p => IsCombinedDraft || IsDialogueTrack(p)).Select(p => p.Request).ToArray();
        dialoguePlaybackPortraits.Clear();
        dialoguePlaybackSheets.Clear();
        dialoguePresentation = null;
        DialoguePlaybackFrameArt.Source = null;
        lastPresentationScene = lastPresentationIndex = -1;
        dialoguePreviewFrames.Clear();
        currentPreviewFrames.Clear();
        TextEditorPanel.Visibility = Visibility.Collapsed;
        DialoguePlaybackPanel.Visibility = Visibility.Visible;
        ResizeDialoguePlayback();
        DialoguePlaybackTitle.Text = (dialoguePlaybackStage == 7 ? Loc.T("Estágio Extra") : Loc.F("Estágio {0}", dialoguePlaybackStage)) + " • " + route + " • " + language;
        DialoguePlaybackStatus.Text = Loc.T("Preparando prévia…");
        DialoguePlaybackText.Text = "";
        DialoguePlaybackSpeaker.Text = "";
        DialoguePlaybackMusic.Text = "";
        DialoguePlaybackProgress.Text = "";
        DialoguePlaybackLeft.Source = DialoguePlaybackRight.Source = null;
        DialoguePlaybackSceneBox.ItemsSource = null;
        UpdateDialoguePlaybackButtons();
        var job = new CancellationTokenSource();
        dialoguePlaybackLoad = job;
        try
        {
            string data = TextureData;
            int stage = dialoguePlaybackStage;
            var loaded = await RunTextureWork(() =>
            {
                string original = GameText.OriginalArchiveDirectory(data, AppDataFolder, "th06ST.dat");
                var frames = DialoguePreviewTimeline.Build(original, stage, route, text, edits);
                var presentation = DialoguePresentation.Load(data, stage, route, language, dialoguePreviewDraftTextures);
                return (frames, presentation);
            }, job.Token);
            if (job.IsCancellationRequested || DialoguePlaybackPanel.Visibility != Visibility.Visible) return;
            dialoguePreviewFrames = loaded.frames;
            dialoguePresentation = loaded.presentation;
            PositionDialogueFrame();
            var frames = loaded.frames;
            var scenes = new[] { new PreviewSceneChoice(null, Loc.T("Todas as cenas")) }
                .Concat(frames.Select(frame => frame.Scene).Distinct().Select(scene => new PreviewSceneChoice(scene, Loc.F("Cena {0}", scene + 1)))).ToArray();
            DialoguePlaybackSceneBox.ItemsSource = scenes;
            DialoguePlaybackSceneBox.SelectedIndex = 0;
            if (frames.Count == 0) DialoguePlaybackStatus.Text = Loc.T("Nenhuma fala disponível nesta rota.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!job.IsCancellationRequested) DialoguePlaybackStatus.Text = ex.Message; }
        finally
        {
            if (dialoguePlaybackLoad == job) dialoguePlaybackLoad = null;
            job.Dispose();
        }
    }

    private void DialoguePreviewSceneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DialoguePlaybackPanel?.Visibility != Visibility.Visible || DialoguePlaybackSceneBox.SelectedItem is not PreviewSceneChoice choice) return;
        SetDialogueAutoplay(false);
        currentPreviewFrames = dialoguePreviewFrames.Where(frame => choice.Scene == null || frame.Scene == choice.Scene).ToList();
        dialoguePlaybackUpdating = true;
        DialoguePlaybackPosition.Maximum = Math.Max(0, currentPreviewFrames.Count - 1);
        DialoguePlaybackPosition.Value = 0;
        dialoguePlaybackUpdating = false;
        dialoguePlaybackIndex = 0;
        lastPresentationScene = lastPresentationIndex = -1;
        dialoguePlayingSlot = null;
        RenderDialoguePreview(true);
    }

    private void DialoguePreviewPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!dialoguePlaybackUpdating && DialoguePlaybackPanel?.Visibility == Visibility.Visible &&
            (int)e.NewValue != dialoguePlaybackIndex)
            GoToDialogueFrame((int)e.NewValue);
    }

    private void DialoguePreviewFirst_Click(object sender, RoutedEventArgs e) => GoToDialogueFrame(0, true);
    private void DialoguePreviewPrevious_Click(object sender, RoutedEventArgs e) => GoToDialogueFrame(dialoguePlaybackIndex - 1, true);
    private void DialoguePreviewNext_Click(object sender, RoutedEventArgs e) => GoToDialogueFrame(dialoguePlaybackIndex + 1);

    private void GoToDialogueFrame(int index, bool forceMusic = false)
    {
        if (currentPreviewFrames.Count == 0) return;
        int target = Math.Clamp(index, 0, currentPreviewFrames.Count - 1);
        if (target == dialoguePlaybackIndex && !forceMusic) return;
        dialoguePlaybackIndex = target;
        dialoguePlaybackUpdating = true;
        DialoguePlaybackPosition.Value = dialoguePlaybackIndex;
        dialoguePlaybackUpdating = false;
        RenderDialoguePreview(forceMusic);
    }

    private async void RenderDialoguePreview(bool forceMusic = false)
    {
        dialoguePlaybackImages?.Cancel();
        UpdateDialoguePlaybackButtons();
        if (currentPreviewFrames.Count == 0)
        {
            DialoguePlaybackStatus.Text = Loc.T("Nenhuma fala disponível nesta rota.");
            return;
        }
        var frame = currentPreviewFrames[dialoguePlaybackIndex];
        DialoguePlaybackSpeaker.Text = string.Join(" / ", frame.Lines.Select(line => Loc.T(line.Speaker)).Distinct());
        ShowDialoguePresentationText(frame);
        DialoguePlaybackProgress.Text = Loc.F("Cena {0} • {1} de {2}", frame.Scene + 1, dialoguePlaybackIndex + 1, currentPreviewFrames.Count);
        DialoguePlaybackMusic.Text = Loc.F("Música atual: {0}", MusicCueName(dialoguePlaybackStage, frame.MusicSlot));
        DialoguePlaybackStatus.Text = frame.MusicEvents.Count > 0
            ? Loc.F("Evento de música: {0}", string.Join(" → ", frame.MusicEvents.Select(slot => MusicCueName(dialoguePlaybackStage, slot)))) : "";
        UpdateDialoguePreviewMusic(frame, forceMusic || frame.MusicEvents.Count > 0);
        if (dialoguePlaybackAuto && dialoguePlaybackTimer != null)
        {
            dialoguePlaybackTimer.Stop();
            dialoguePlaybackTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(1.8 + frame.Text.Length / 30d, 2.2, 7.5));
            dialoguePlaybackTimer.Start();
        }
        if (dialoguePlaybackIndex == currentPreviewFrames.Count - 1) SetDialogueAutoplay(false);

        (TextureEntry Entry, int Cell)? left = frame.LeftPortrait == null ? null : PortraitThumbnailKey(frame.LeftPortrait);
        (TextureEntry Entry, int Cell)? right = frame.RightPortrait == null ? null : PortraitThumbnailKey(frame.RightPortrait);
        if (left.HasValue && dialoguePlaybackPortraits.TryGetValue(left.Value, out var leftImage)) DialoguePlaybackLeft.Source = leftImage;
        else if (!left.HasValue) DialoguePlaybackLeft.Source = null;
        if (right.HasValue && dialoguePlaybackPortraits.TryGetValue(right.Value, out var rightImage)) DialoguePlaybackRight.Source = rightImage;
        else if (!right.HasValue) DialoguePlaybackRight.Source = null;
        var missing = new[] { left, right }.Where(key => key.HasValue).Select(key => key!.Value).Distinct()
            .Where(key => !dialoguePlaybackPortraits.ContainsKey(key)).ToArray();
        if (missing.Length == 0) { PlayDialogueMotions(frame); return; }
        var job = new CancellationTokenSource();
        dialoguePlaybackImages = job;
        try
        {
            string data = TextureData;
            var drafts = dialoguePreviewDraftTextures;
            var cachedSheets = new Dictionary<TextureEntry, BitmapSource>(dialoguePlaybackSheets);
            var images = await RunTextureWork(() =>
            {
                var result = new Dictionary<(TextureEntry, int), BitmapSource>();
                foreach (var key in missing)
                {
                    job.Token.ThrowIfCancellationRequested();
                    if (!cachedSheets.TryGetValue(key.Entry, out var sheet))
                    {
                        sheet = drafts.TryGetValue(key.Entry, out string? path) ? TexturePreview.Read(path, 768).Image :
                            TexturePreview.Extract(data, key.Entry, 768).Image;
                        cachedSheets.Add(key.Entry, sheet);
                    }
                    var crop = CropDialoguePortrait(data, key.Entry, sheet, null, key.Cell);
                    result.Add(key, crop);
                }
                return result;
            }, job.Token);
            if (job.IsCancellationRequested || DialoguePlaybackPanel.Visibility != Visibility.Visible) return;
            foreach (var sheet in cachedSheets) dialoguePlaybackSheets[sheet.Key] = sheet.Value;
            foreach (var image in images) dialoguePlaybackPortraits[image.Key] = image.Value;
            if (left.HasValue) DialoguePlaybackLeft.Source = dialoguePlaybackPortraits[left.Value];
            if (right.HasValue) DialoguePlaybackRight.Source = dialoguePlaybackPortraits[right.Value];
            PlayDialogueMotions(frame);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!job.IsCancellationRequested) DialoguePlaybackStatus.Text = ex.Message; }
        finally
        {
            if (dialoguePlaybackImages == job) dialoguePlaybackImages = null;
            job.Dispose();
        }
    }

    private void DialoguePreviewMusicChanged(object sender, RoutedEventArgs e)
    {
        if (DialoguePlaybackPanel?.Visibility != Visibility.Visible || currentPreviewFrames.Count == 0) return;
        UpdateDialoguePreviewMusic(currentPreviewFrames[dialoguePlaybackIndex], true);
    }

    private void UpdateDialoguePreviewMusic(DialoguePreviewFrame frame, bool force)
    {
        if (DialoguePlaybackMusicCheck.IsChecked != true || frame.MusicSlot < 0)
        {
            StopAudioPreview();
            dialoguePlayingSlot = null;
            return;
        }
        if (!force && dialoguePlayingSlot == frame.MusicSlot) return;
        dialoguePlayingSlot = frame.MusicSlot;
        try
        {
            int track = DialogueScript.TrackNumber(dialoguePlaybackStage, frame.MusicSlot);
            bool classic = DialoguePlaybackVersionBox.SelectedIndex == 0;
            var draft = dialoguePreviewTracks.LastOrDefault(t => t.TrackNumber == track &&
                (t.Target == ModMusicTarget.Both || t.Target == (classic ? ModMusicTarget.Old : ModMusicTarget.New)));
            if (draft != null) PlayAudio(draft.AudioPath, draft.TrimStartSeconds, draft.TrimEndSeconds, draft.Gain);
            else PlayAudio(Path.Combine(TextureData, classic ? "bgm2" : "bgm", $"th06_{track:00}.opus"));
        }
        catch (Exception ex) { dialoguePlayingSlot = null; DialoguePlaybackStatus.Text = ex.Message; }
    }

    private void UpdateDialoguePlaybackButtons()
    {
        bool any = currentPreviewFrames.Count > 0;
        DialoguePlaybackFirst.IsEnabled = DialoguePlaybackPrevious.IsEnabled = any && dialoguePlaybackIndex > 0;
        DialoguePlaybackNext.IsEnabled = DialoguePlaybackAuto.IsEnabled = any && dialoguePlaybackIndex < currentPreviewFrames.Count - 1;
        DialoguePlaybackPosition.IsEnabled = currentPreviewFrames.Count > 1;
    }

    private void DialoguePreviewAuto_Click(object sender, RoutedEventArgs e) => SetDialogueAutoplay(!dialoguePlaybackAuto);

    private void SetDialogueAutoplay(bool enabled)
    {
        dialoguePlaybackAuto = enabled && dialoguePlaybackIndex < currentPreviewFrames.Count - 1;
        DialoguePlaybackAuto.Content = Loc.T(dialoguePlaybackAuto ? "Pausar reprodução automática" : "Reprodução automática");
        dialoguePlaybackTimer?.Stop();
        if (!dialoguePlaybackAuto) return;
        dialoguePlaybackTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background,
            (_, _) => GoToDialogueFrame(dialoguePlaybackIndex + 1), Dispatcher);
        dialoguePlaybackTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(1.8 + currentPreviewFrames[dialoguePlaybackIndex].Text.Length / 30d, 2.2, 7.5));
        dialoguePlaybackTimer.Start();
    }

    private void DialoguePlaybackKeyDown(object sender, KeyEventArgs e)
    {
        if (HelpPanel.IsKeyboardFocusWithin || DialoguePlaybackPanel?.Visibility != Visibility.Visible || e.IsRepeat) return;
        if (e.Key == Key.Escape) { CloseDialoguePreview(); e.Handled = true; return; }
        if (e.OriginalSource is DependencyObject source && (source is ComboBox || source is Slider)) return;
        switch (e.Key)
        {
            case Key.Space:
            case Key.Right: GoToDialogueFrame(dialoguePlaybackIndex + 1); break;
            case Key.Left: GoToDialogueFrame(dialoguePlaybackIndex - 1, true); break;
            case Key.Home: GoToDialogueFrame(0, true); break;
            default: return;
        }
        e.Handled = true;
    }

    private void CloseDialoguePreview_Click(object sender, RoutedEventArgs e) => CloseDialoguePreview();

    private void CloseDialoguePreview()
    {
        if (DialoguePlaybackPanel?.Visibility != Visibility.Visible) return;
        dialoguePlaybackLoad?.Cancel();
        dialoguePlaybackImages?.Cancel();
        SetDialogueAutoplay(false);
        StopAudioPreview();
        dialoguePlayingSlot = null;
        dialoguePlaybackPortraits.Clear();
        dialoguePlaybackSheets.Clear();
        dialoguePreviewDraftTextures.Clear();
        dialoguePreviewTracks = [];
        currentPreviewFrames.Clear();
        dialoguePreviewFrames.Clear();
        DialoguePlaybackLeft.Source = DialoguePlaybackRight.Source = null;
        DialoguePlaybackFrameArt.Source = null;
        dialoguePresentation = null;
        lastPresentationScene = lastPresentationIndex = -1;
        ResetDialogueImages();
        DialoguePlaybackPanel.Visibility = Visibility.Collapsed;
        TextEditorPanel.Visibility = Visibility.Visible;
    }
}
