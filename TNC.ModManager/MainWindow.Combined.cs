using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private bool combinedDraftStarted;
    private bool IsCombinedDraft => combinedDraftStarted || editingModFolder != null;

    private void OpenCombined_Click(object sender, RoutedEventArgs e)
    {
        PrepareCombinedDialogueMetadata();
        combinedDraftStarted = true;
        CombinedForm.Visibility = Visibility.Visible;
        CombinedStatus.Text = "";
        UpdatePendingUi();
        RefreshPendingTextures();
        RefreshCombinedDraft();
    }

    private void HideCombined_Click(object sender, RoutedEventArgs e)
    {
        CombinedForm.Visibility = Visibility.Collapsed;
        RefreshCombinedDraft();
    }

    private void RefreshCombinedDraft()
    {
        if (CombinedDraftCount == null) return;
        bool active = IsCombinedDraft;
        AttackEditorEntry.Visibility = Visibility.Visible;
        if (!active) CombinedForm.Visibility = Visibility.Collapsed;
        CombinedEntry.Visibility = CombinedForm.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        OpenCombinedButton.Content = Loc.T(active ? "Voltar para mod combinado" : "Adicionar mod combinado");
        Resources["MX4"] = Loc.T(active ? "Voltar para mod combinado" : "Adicionar ao mod combinado");
        Resources["StandaloneModVisibility"] = active ? Visibility.Collapsed : Visibility.Visible;
        Resources["MusicStandaloneVisibility"] = active || dialogueMusicEditor ? Visibility.Collapsed : Visibility.Visible;
        DialogueMusicReturnButton.Visibility = dialogueMusicEditor ? Visibility.Visible : Visibility.Collapsed;
        CancelEditButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        CancelEditButton.Content = Loc.T(editingModFolder != null ? "Cancelar edição" : "Cancelar mod combinado");
        CreateTextModButton.Visibility = FinishTextureModButton.Visibility =
            CreateEffectsButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        CreateModButton.Visibility = active || dialogueMusicEditor ? Visibility.Collapsed : Visibility.Visible;
        int textCount = gameTextRows.Count(row => row.Value != row.Original);
        int dialogueCount = pendingDialogueEdits.Count;
        CombinedDraftCount.Text = Loc.F("{0} faixa(s) • {1} textura(s) • {2} texto(s)",
            pendingTracks.Count, pendingTextures.Count, textCount);
        if (dialogueCount > 0) CombinedDraftCount.Text += " • " + Loc.F("{0} alteração(ões) de diálogo", dialogueCount);
        if (pendingEffects.Count > 0) CombinedDraftCount.Text += " • " + Loc.F("{0} efeito(s) sonoro(s)", pendingEffects.Count);
        if (editExtraLoops.Count > 0) CombinedDraftCount.Text += " • " + Loc.F("{0} loop(s)", editExtraLoops.Count);
        if (pendingAttackChanges.Count > 0) CombinedDraftCount.Text += " • " +
            (Loc.English ? $"{pendingAttackChanges.Count} attack changes" : $"{pendingAttackChanges.Count} alterações de ataque");
        CombinedCreateButton.IsEnabled = pendingTracks.Count + pendingTextures.Count + textCount + editExtraLoops.Count + pendingEffects.Count + dialogueCount + pendingAttackChanges.Count > 0;
    }

    private void BrowseCombinedIcon_Click(object sender, RoutedEventArgs e) => BrowseModImage(CombinedIcon);
    private void ClearCombinedIcon_Click(object sender, RoutedEventArgs e) => CombinedIcon.Clear();

    private void BackToCombinedDraft_Click(object sender, RoutedEventArgs e)
    {
        GameTextGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        GameTextGrid.CommitEdit(DataGridEditingUnit.Row, true);
        string? warning = null;
        if (CreateMusicPanel.Visibility == Visibility.Visible && pendingTracks.Count == 0)
            warning = Loc.T("Adicione pelo menos uma faixa antes de voltar ao mod combinado.");
        else if (TexturePanel.Visibility == Visibility.Visible && pendingTextures.Count == 0)
            warning = Loc.T("Adicione pelo menos uma textura antes de voltar ao mod combinado.");
        else if (TextEditorPanel.Visibility == Visibility.Visible && !gameTextRows.Any(r => r.Value != r.Original) && !(dialogueMode && (dialogueTextureEntries.Count > 0 || dialogueTrackKeys.Count > 0 || pendingDialogueEdits.Count > 0)))
            warning = Loc.T("Altere pelo menos um texto antes de voltar ao mod combinado.");

        else if (EffectsPanel.Visibility == Visibility.Visible && pendingEffects.Count == 0)
            warning = Loc.T("Adicione pelo menos um efeito sonoro antes de voltar ao mod combinado.");

        else if (AttackEditorHost.Visibility == Visibility.Visible && pendingAttackChanges.Count == 0)
            warning = Loc.English ? "Change at least one attack before returning to the combined mod." : "Altere pelo menos um ataque antes de voltar ao mod combinado.";

        if (warning != null && editingModFolder == null)
        {
            MessageBox.Show(this, warning, Loc.T("Mod combinado"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (TextEditorPanel.Visibility == Visibility.Visible || dialogueMusicEditor) PrepareCombinedDialogueMetadata();
        dialogueMusicEditor = false;
        combinedDraftStarted = true;
        BackToCreateMenu_Click(sender, e);
        UpdatePendingUi();
        RefreshPendingTextures();
        CombinedForm.Visibility = Visibility.Visible;
        RefreshCombinedDraft();
    }

    private async void CreateCombined_Click(object sender, RoutedEventArgs e)
    {
        string? dirtyAdded = null;
        bool committed = false;
        try
        {
            GameTextGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            GameTextGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var name = ModCreator.SanitizeName(CombinedName.Text).TrimStart('.');
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException(Loc.T("Digite o nome do mod."));
            var tracks = pendingTracks.Select(p => p.Request).ToArray();
            var textures = pendingTextures.Select(p => new ModTextureRequest(p.Entry, p.Path)).ToArray();
            var texts = gameTextRows.Where(r => r.Value != r.Original)
                .Select(r => new TextChange(r.Key, r.Language, r.Value)).ToArray();
            var effects = pendingEffects.Select(p => new ModSoundRequest(p.Entry, p.Path)).ToArray();
            if (tracks.Length + textures.Length + texts.Length + editExtraLoops.Count + effects.Length + pendingDialogueEdits.Count + pendingAttackChanges.Count == 0) return;
            if (editingModFolder != null && !string.Equals(editingModsRoot, ModsFolder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Loc.T("A pasta de mods mudou durante a edição. Volte à pasta original."));

            var request = new ModCreateRequest(name, tracks, CombinedIcon.Text.Trim(), textures, texts, editExtraLoops.ToArray(), editingModFolder, effects, pendingDialogueEdits.ToArray(), pendingAttackChanges.ToArray());
            bool editing = editingModFolder != null;
            if (editing && settings.ActiveMods.Contains(editingModFolder!, StringComparer.OrdinalIgnoreCase) &&
                !settings.ModifiedActiveMods.Contains(editingModFolder!, StringComparer.OrdinalIgnoreCase))
            {
                settings.ModifiedActiveMods.Add(editingModFolder!);
                dirtyAdded = editingModFolder;
                SaveSettings();
            }
            StopAudioPreview();
            var root = ModsFolder;
            textureBusy = true;
            IsEnabled = false;
            Cursor = System.Windows.Input.Cursors.Wait;
            CombinedProgress.Visibility = Visibility.Visible;
            CombinedProgress.IsIndeterminate = tracks.Length == 0;
            CombinedProgress.Value = 0;
            CombinedStatus.Text = Loc.T(editing ? "Salvando alterações do mod…" : "Criando mod combinado…");
            try
            {
                var progress = new Progress<double>(value => CombinedProgress.Value = value * 100);
                await RunTextureWork(() => ModCreator.Create(request, root, progress));
                committed = true;
            }
            finally
            {
                textureBusy = false;
                IsEnabled = true;
                Cursor = null;
                CombinedProgress.Visibility = Visibility.Collapsed;
            }
            ClearEditDraft();
            CombinedStatus.Text = Loc.T(editing ? "Mod atualizado. Clique em Salvar em Meus Mods para aplicar as alterações." :
                "Vá em Meus Mods, marque o mod e clique em Salvar.");
            LoadImportedMods();
        }
        catch (Exception ex)
        {
            if (!committed && dirtyAdded != null)
            {
                settings.ModifiedActiveMods.Remove(dirtyAdded);
                try { SaveSettings(); } catch (IOException) { }
            }
            CombinedStatus.Text = ex.Message;
            MessageBox.Show(ex.Message, Loc.T("Criar mod combinado"));
        }
    }
}




