using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private readonly List<DialogueEdit> pendingDialogueEdits = [];
    private readonly HashSet<TextureEntry> dialogueTextureEntries = [];
    private readonly HashSet<(int Track, ModMusicTarget Target)> dialogueTrackKeys = [];
    private bool dialogueMusicEditor;

    private bool IsDialogueTrack(PendingTrackItem item) =>
        dialogueTrackKeys.Contains((item.Request.TrackNumber, item.Request.Target));

    private void PrepareCombinedDialogueMetadata()
    {
        if (string.IsNullOrWhiteSpace(CombinedName.Text)) CombinedName.Text = TextModName.Text;
        if (string.IsNullOrWhiteSpace(CombinedIcon.Text)) CombinedIcon.Text = TextModIcon.Text;
    }
    private List<DialogueMusicCue> originalDialogueMusic = [];
    private sealed record DialogueMusicChoiceItem(int Slot, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record DialogueEditItem(DialogueEdit Edit, string Label);

    private string MusicCueName(int stage, int slot)
    {
        if (slot < 0) return Loc.T("Interromper música");
        int track = DialogueScript.TrackNumber(stage, slot);
        return track is >= 1 and <= 18 ? TrackLabel(track) : $"BGM {slot}";
    }

    private void RefreshDialogueEvents()
    {
        if (DialogueEventPanel == null || !dialogueMode) return;
        int stage = (DialogueStageBox.SelectedItem as DialogueStage)?.Number ?? 1;
        string route = DialogueRouteBox.SelectedItem as string ?? "Reimu";
        int selectedSlot = (DialogueMusicChoice.SelectedItem as DialogueMusicChoiceItem)?.Slot ?? 1;
        var choices = Enumerable.Range(-1, stage == 7 ? 4 : 3)
            .Select(slot => new DialogueMusicChoiceItem(slot, MusicCueName(stage, slot))).ToArray();
        DialogueMusicChoice.ItemsSource = choices;
        DialogueMusicChoice.SelectedItem = choices.FirstOrDefault(c => c.Slot == selectedSlot) ?? choices[2];

        OriginalDialogueMusicList.ItemsSource = originalDialogueMusic.Where(c => c.Stage == stage && c.Route == route)
            .Select(c => Loc.F("Cena {0}: {1} → {2}", c.Scene + 1, c.AnchorKey ?? Loc.T("Início da cena"), MusicCueName(stage, c.Slot))).ToArray();

        string? selectedId = (PendingDialogueList.SelectedItem as DialogueEditItem)?.Edit.Id;
        var items = pendingDialogueEdits.Where(c => c.Stage == stage && c.Route == route).Select(c =>
            new DialogueEditItem(c, c.IsPortrait
                ? Loc.F("Retrato salvo em {0}: expressão {1}", c.AnchorKey, c.PortraitExpression!.Value)
                : c.IsMusic
                ? Loc.F("Cena {0}: {1} → {2}", c.Scene + 1, c.AnchorKey, MusicCueName(stage, c.MusicSlot!.Value))
                : Loc.F("Caixa após {0}: {1} / {2}", c.AnchorKey, c.FirstLine, c.SecondLine))).ToArray();
        PendingDialogueList.ItemsSource = items;
        PendingDialogueList.SelectedItem = items.FirstOrDefault(i => i.Edit.Id == selectedId);
    }

    private DialogueLine SelectedDialogueLine() =>
        GameTextGrid.SelectedItem is TextRow row && visibleDialogueLines.TryGetValue(row.Key, out var line)
            ? line : throw new InvalidOperationException(Loc.T("Selecione uma fala original."));

    private void AddDialogueBox_Click(object sender, RoutedEventArgs e) => AddDialogueEvent(false);
    private void AddDialogueMusic_Click(object sender, RoutedEventArgs e) => AddDialogueEvent(true);

    private void AddDialogueEvent(bool music, DialogueEdit? anchorBox = null)
    {
        try
        {
            var line = anchorBox == null ? SelectedDialogueLine() : null;
            if (!music && line?.Face == null && anchorBox == null) throw new InvalidOperationException(Loc.T("Selecione uma fala de personagem."));
            string anchor = anchorBox?.Key(1) ?? line!.Key;
            if (line != null && anchor.EndsWith("_0", StringComparison.Ordinal) &&
                visibleDialogueLines.TryGetValue(anchor[..^1] + "1", out var next) && next.Scene == line.Scene)
                anchor = next.Key;
            string first = music ? "" : NewDialogueFirstBox.Text;
            string second = music ? "" : NewDialogueSecondBox.Text;
            if (!music && string.IsNullOrWhiteSpace(first) && string.IsNullOrWhiteSpace(second))
                throw new InvalidOperationException(Loc.T("Digite pelo menos uma linha."));
            int? slot = music ? (DialogueMusicChoice.SelectedItem as DialogueMusicChoiceItem)?.Slot : null;
            if (music && slot == null) return;
            var edit = new DialogueEdit(anchorBox?.Stage ?? line!.Stage, anchorBox?.Route ?? line!.Route,
                anchorBox?.Scene ?? line!.Scene, anchor,
                Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), first, second, slot);
            DialogueScript.Validate([edit]);
            pendingDialogueEdits.Add(edit);
            RefreshCombinedDraft();
            ShowGameText();
            PendingDialogueList.SelectedItem = PendingDialogueList.Items.Cast<DialogueEditItem>().First(row => row.Edit.Id == edit.Id);
            DialogueEventStatus.Text = Loc.T("Evento de diálogo adicionado.");
        }
        catch (Exception ex) { DialogueEventStatus.Text = ex.Message; }
    }

    private void AddMusicAfterNewDialogue_Click(object sender, RoutedEventArgs e)
    {
        if (PendingDialogueList.SelectedItem is DialogueEditItem { Edit.IsBox: true } item)
            AddDialogueEvent(true, item.Edit);
        else DialogueEventStatus.Text = Loc.T("Selecione uma caixa de diálogo adicionada.");
    }

    private void PendingDialogueChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PendingDialogueList.SelectedItem is not DialogueEditItem item) return;
        if (item.Edit.IsPortrait) return;
        if (item.Edit.IsMusic)
        {
            DialogueMusicChoice.SelectedItem = DialogueMusicChoice.Items.Cast<DialogueMusicChoiceItem>()
                .FirstOrDefault(choice => choice.Slot == item.Edit.MusicSlot);
        }
        else
        {
            NewDialogueFirstBox.Text = item.Edit.FirstLine;
            NewDialogueSecondBox.Text = item.Edit.SecondLine;
        }
    }

    private void UpdateDialogueEdit_Click(object sender, RoutedEventArgs e)
    {
        if (PendingDialogueList.SelectedItem is not DialogueEditItem item || item.Edit.IsPortrait) return;
        try
        {
            var edit = item.Edit.IsMusic
                ? item.Edit with { MusicSlot = (DialogueMusicChoice.SelectedItem as DialogueMusicChoiceItem)?.Slot ?? item.Edit.MusicSlot }
                : item.Edit with { FirstLine = NewDialogueFirstBox.Text, SecondLine = NewDialogueSecondBox.Text };
            DialogueScript.Validate([edit]);
            pendingDialogueEdits[pendingDialogueEdits.IndexOf(item.Edit)] = edit;
            ShowGameText();
            RefreshCombinedDraft();
            DialogueEventStatus.Text = Loc.T("Alteração atualizada.");
        }
        catch (Exception ex) { DialogueEventStatus.Text = ex.Message; }
    }

    private void RemoveDialogueEdit_Click(object sender, RoutedEventArgs e)
    {
        if (PendingDialogueList.SelectedItem is not DialogueEditItem item) return;
        if (item.Edit.IsBox && pendingDialogueEdits.Any(e => e.AnchorKey == item.Edit.Key(0) || e.AnchorKey == item.Edit.Key(1)))
        {
            DialogueEventStatus.Text = Loc.T("Remova primeiro os eventos vinculados a esta caixa.");
            return;
        }
        pendingDialogueEdits.Remove(item.Edit);
        ShowGameText();
        RefreshCombinedDraft();
    }

    private void OpenDialogueMusicTrack_Click(object sender, RoutedEventArgs e)
    {
        if (DialogueMusicChoice.SelectedItem is not DialogueMusicChoiceItem choice || choice.Slot < 0) return;
        int stage = (DialogueStageBox.SelectedItem as DialogueStage)?.Number ?? 1;
        int track = DialogueScript.TrackNumber(stage, choice.Slot);
        dialogueMusicEditor = !IsCombinedDraft;
        RefreshCombinedDraft();
        TextEditorPanel.Visibility = Visibility.Collapsed;
        CreateMenuPanel.Visibility = Visibility.Collapsed;
        CreateMusicPanel.Visibility = Visibility.Visible;
        CreateTrackBox.SelectedIndex = track - 1;
        CreateTargetBox.SelectedIndex = 2;
        UpdatePendingUi();
    }
}
