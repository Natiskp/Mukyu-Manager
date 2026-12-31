using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private string? editingModFolder;
    private string? editingModsRoot;
    private readonly ObservableCollection<LoopOverride> editExtraLoops = new();

    private bool HasDraft => pendingTracks.Count > 0 || pendingTextures.Count > 0 ||
        gameTextRows.Any(r => r.Value != r.Original) || editExtraLoops.Count > 0 || pendingEffects.Count > 0 || pendingDialogueEdits.Count > 0 || pendingAttackChanges.Count > 0;

    private void RefreshEditMode()
    {
        bool editing = editingModFolder != null;
        var editLabels = new (string Key, string Text)[]
        {
            ("T004", "⚒   Editar mod"),
            ("T036", "Editar mod"),
            ("T037", "Adicione ou altere músicas, efeitos sonoros, imagens, textos e ataques do mod."),
            ("T038", "Adicionar música"),
            ("TX1", "Adicionar imagem"),
            ("TX2", "Adicione ou altere projéteis, personagens, retratos e outras imagens do mod."),
            ("GT1", "Adicionar texto"),
            ("SE1", "Adicionar efeitos sonoros"),
            ("AT1", "Adicionar ataques"),
            ("MX2", "Adicione ou altere o conteúdo nos editores abaixo. Volte aqui para salvar as alterações do mod."),
            ("MX4", "Voltar para mod combinado")
        };
        foreach (var (key, text) in editLabels)
            Resources[key] = Loc.T(editing ? text : Loc.XamlTexts.First(item => item.Key == key).Text);
        CombinedTitle.Text = Loc.T(editing ? "Editar mod existente" : "Mod combinado");
        CombinedCreateButton.Content = Loc.T(editing ? "Salvar alterações do mod" : "Criar mod combinado");
        CancelEditButton.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        CreateTextModButton.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditExtraLoops.ItemsSource = editExtraLoops;
        EditExtraLoops.Visibility = editExtraLoops.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveExtraLoopButton.Visibility = EditExtraLoops.Visibility;
        FinishTextureModButton.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        CreateModButton.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        RefreshPendingEffects();
        RefreshCombinedDraft();
    }

    private async void EditMod_Click(object sender, RoutedEventArgs e)
    {
        if (!settings.DeveloperMode || sender is not Button { Tag: string folder }) return;
        if (!CanCreateMods())
        {
            RefreshCreationAvailability();
            MessageBox.Show(this, Loc.T("O Mukyu precisa reconhecer uma instalação válida do Touhou New Classic com seus arquivos originais para liberar os editores."),
                Loc.T("Localize o jogo para criar mods"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if ((HasDraft || IsCombinedDraft) &&
            MessageBox.Show(this, Loc.T("Descartar o rascunho atual para editar outro mod?"),
                Loc.T("Editar mod existente"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

        DirectoryInfo? newDraft = null;
        DirectoryInfo? newEffectDraft = null;
        try
        {
            if (Path.GetFileName(folder) != folder || folder.StartsWith('.')) throw new InvalidDataException(folder);
            string root = ModsFolder;
            string path = Path.Combine(root, folder);
            textureBusy = true;
            Cursor = System.Windows.Input.Cursors.Wait;
            IsEnabled = false;
            StopAudioPreview();
            StopTextureBrowsing();
            var content = await RunTextureWork(() => MusicModScanner.Scan(path));
            if (content.IsEmpty) throw new InvalidDataException(Loc.T("Sem conteúdo de mod compatível."));
            if (content.TextChanges.Count > 0 && gameTextRows.Count == 0) await LoadGameTextRowsAsync();
            var textRows = gameTextRows.ToDictionary(r => (r.Key, r.Language));
            foreach (var change in content.TextChanges)
                if (!textRows.ContainsKey((change.Key, change.Language))) throw new InvalidDataException(change.Key);

            var loops = content.Loops.ToDictionary(l => l.PosName, StringComparer.OrdinalIgnoreCase);
            var tracks = new List<PendingTrackItem>();
            foreach (var track in content.Tracks)
            {
                string number = Path.GetFileNameWithoutExtension(track.FileName)[5..];
                int trackNumber = int.Parse(number, System.Globalization.CultureInfo.InvariantCulture);
                var target = track.Folder == MusicModScanner.OldMusicFolder ? ModMusicTarget.Old : ModMusicTarget.New;
                string posName = $"th06_{trackNumber:00}" + (target == ModMusicTarget.Old ? "o.pos" : ".pos");
                loops.Remove(posName, out var loop);
                var request = new ModTrackRequest(trackNumber, target, track.SourcePath, false, 0, null, true, loop?.SourcePath);
                tracks.Add(new PendingTrackItem(request, BuildPendingDisplay(request)));
            }

            newDraft = Directory.CreateTempSubdirectory("MukyuEdit-");
            var draftPath = newDraft.FullName;
            var textures = await RunTextureWork(() =>
            {
                var files = new List<PendingTexture>();
                foreach (var (entry, source) in content.Textures)
                {
                    var dir = Directory.CreateDirectory(Path.Combine(draftPath, entry.Archive));
                    var dest = Path.Combine(dir.FullName, entry.Name);
                    File.Copy(source, dest);
                    files.Add(new PendingTexture(entry, dest));
                }
                return files;
            });

            newEffectDraft = Directory.CreateTempSubdirectory("MukyuEditEffects-");
            var effectPath = newEffectDraft.FullName;
            var effects = await RunTextureWork(() =>
            {
                var files = new List<PendingEffect>();
                foreach (var (entry, source) in content.Effects)
                {
                    string destination = Path.Combine(effectPath, entry.Name);
                    File.Copy(source, destination);
                    files.Add(new PendingEffect(entry, destination));
                }
                return files;
            });

            ClearEditDraft();
            editingModFolder = folder;
            CombinedForm.Visibility = Visibility.Visible;
            editingModsRoot = root;
            textureDraft = newDraft;
            newDraft = null;
            effectDraft = newEffectDraft;
            newEffectDraft = null;
            foreach (var effect in effects) pendingEffects.Add(effect);
            foreach (var track in tracks) pendingTracks.Add(track);
            foreach (var texture in textures) pendingTextures.Add(texture);
            foreach (var loop in loops.Values) editExtraLoops.Add(loop);
            foreach (var change in content.TextChanges) textRows[(change.Key, change.Language)].Value = change.Value;
            pendingDialogueEdits.AddRange(content.DialogueEdits);
            pendingAttackChanges.AddRange(content.AttackChanges);

            CombinedName.Text = mods.FirstOrDefault(m => m.FolderName == folder)?.DisplayName ?? folder;
            CombinedIcon.Text = ModIcon.FindIconFile(path) ?? "";
            CombinedStatus.Text = Loc.T("Edite o conteúdo nos editores e salve as alterações aqui.");
            BackToCreateMenu_Click(sender, e);
            var createNav = NavMenuPanel.Children.OfType<Button>().First(b => Equals(b.Tag, "Create"));
            Navigation_Click(createNav, e);
            UpdatePendingUi();
            RefreshPendingTextures();
            ShowGameText();
            RefreshEditMode();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Loc.T("Editar mod existente")); }
        finally
        {
            if (newDraft != null) newDraft.Delete(true);
            if (newEffectDraft != null) newEffectDraft.Delete(true);
            textureBusy = false;
            Cursor = null;
            IsEnabled = true;
        }
    }

    private void RemoveExtraLoop_Click(object sender, RoutedEventArgs e)
    {
        if (EditExtraLoops.SelectedItem is LoopOverride loop) editExtraLoops.Remove(loop);
        RefreshEditMode();
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, Loc.T("Descartar as alterações deste mod?"), Loc.T(editingModFolder != null ? "Editar mod existente" : "Mod combinado"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        ClearEditDraft();
        RefreshEditMode();
        CombinedStatus.Text = "";
    }

    private void ClearEditDraft()
    {
        combinedDraftStarted = false;
        CombinedForm.Visibility = Visibility.Collapsed;
        editingModFolder = null;
        editingModsRoot = null;
        pendingTracks.Clear();
        pendingTextures.Clear();
        pendingEffects.Clear();
        CleanupEffectDraft();
        editExtraLoops.Clear();
        pendingDialogueEdits.Clear();
        pendingAttackChanges.Clear();
        AttackEditorHost.Visibility = Visibility.Collapsed;
        AttackEditorHost.Content = null;
        dialogueTextureEntries.Clear();
        dialogueTrackKeys.Clear();
        dialogueMusicEditor = false;
        RefreshDialogueEvents();
        CleanupTextureDraft();
        foreach (var row in gameTextRows) row.Value = row.Original;
        CombinedName.Clear();
        CombinedIcon.Clear();
        UpdatePendingUi();
        RefreshPendingTextures();
        ShowGameText();
        RefreshEditMode();
    }
}



