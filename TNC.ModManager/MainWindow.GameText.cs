using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private sealed class TextRow(string key, string language, string original) : INotifyPropertyChanged
    {
        public string Key { get; } = key;
        public string Language { get; } = language;
        public string Original { get; } = original;
        public string Category { get; } = GetTextCategory(key);
        public string Speaker { get; set; } = "";
        public string Expression { get; set; } = "";
        public string DialogueOrder { get; set; } = "";
        public string DialogueMusic { get; set; } = "";
        private bool portraitChanged;
        public bool PortraitChanged
        {
            get => portraitChanged;
            set
            {
                if (portraitChanged == value) return;
                portraitChanged = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DialogueChangeLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasDialogueChanges)));
            }
        }
        private bool portraitSaved;
        public bool PortraitSaved
        {
            get => portraitSaved;
            set
            {
                if (portraitSaved == value) return;
                portraitSaved = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DialogueChangeLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasDialogueChanges)));
            }
        }
        private System.Windows.Media.Imaging.BitmapSource? savedPortraitImage;
        public System.Windows.Media.Imaging.BitmapSource? SavedPortraitImage
        {
            get => savedPortraitImage;
            set
            {
                if (savedPortraitImage == value) return;
                savedPortraitImage = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SavedPortraitImage)));
            }
        }
        public bool HasDialogueChanges => Value != Original || PortraitChanged || PortraitSaved;
        public string DialogueChangeLabel => PortraitSaved
            ? Loc.T(Value != Original ? "Texto e retrato salvo" : "Retrato salvo")
            : Value != Original ? Loc.T(PortraitChanged ? "Texto e retrato" : "Texto alterado")
            : PortraitChanged ? Loc.T("Retrato alterado") : "";
        private string value = original;
        public string Value
        {
            get => value;
            set
            {
                if (this.value == value) return;
                this.value = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DialogueChangeLabel)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasDialogueChanges)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private List<TextRow> gameTextRows = [];

    private sealed record GameTextCategory(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private static string GetTextCategory(string key)
    {
        var stage = System.Text.RegularExpressions.Regex.Match(key, @"^ST_(?:MSG|ECLDATA|STAGE)([1-7])_");
        if (stage.Success) return "stage" + stage.Groups[1].Value;
        if (key.StartsWith("ED_END", StringComparison.Ordinal)) return "endings";
        if (key.StartsWith("MD_", StringComparison.Ordinal)) return "music";
        if (key.StartsWith("EXE_STORY_", StringComparison.Ordinal)) return "story";
        if (key.StartsWith("EXE_TUTORIAL_", StringComparison.Ordinal)) return "tutorial";
        if (key.StartsWith("EXE_SPELL_", StringComparison.Ordinal) || key.StartsWith("EXE_UNKNOWN_", StringComparison.Ordinal)) return "spells";
        if (key.StartsWith("EXE_BOSS_", StringComparison.Ordinal) || key.StartsWith("EXE_REIMU_", StringComparison.Ordinal) || key.StartsWith("EXE_MARISA_", StringComparison.Ordinal)) return "characters";
        if (key.StartsWith("EXE_", StringComparison.Ordinal)) return "menu";
        return "other";
    }

    private void RefreshGameTextCategories()
    {
        string selected = (GameTextCategoryBox.SelectedItem as GameTextCategory)?.Id ?? "all";
        var categories = new List<GameTextCategory>
        {
            new("all", Loc.T("Todos os textos")),
            new("menu", Loc.T("Menu e interface")),
            new("story", Loc.T("História")),
            new("tutorial", Loc.T("Tutorial"))
        };
        for (int stage = 1; stage <= 6; stage++)
            categories.Add(new("stage" + stage, Loc.F("Estágio {0}", stage)));
        categories.AddRange([
            new("stage7", Loc.T("Estágio Extra")),
            new("endings", Loc.T("Finais")),
            new("spells", Loc.T("Treino e cartas de feitiço")),
            new("characters", Loc.T("Personagens e bombas")),
            new("music", Loc.T("Sala de música")),
            new("other", Loc.T("Outros textos"))
        ]);
        GameTextCategoryBox.ItemsSource = categories;
        GameTextCategoryBox.SelectedItem = categories.First(c => c.Id == selected);
    }

    private async void OpenTextEditor_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (gameTextRows.Count == 0)
            {
                IsEnabled = false;
                await LoadGameTextRowsAsync();
            }
            CreateMenuPanel.Visibility = Visibility.Collapsed;
            TextEditorPanel.Visibility = Visibility.Visible;
            ShowGameText();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar texto")); }
        finally { IsEnabled = true; }
    }

    private async Task LoadGameTextRowsAsync()
    {
        var data = TextureData;
        var strings = await RunTextureWork(() => GameText.ReadOriginalArchive(data, AppDataFolder));
        gameTextRows = strings.SelectMany(p => p.Value.Select(l => new TextRow(p.Key, l.Key, l.Value))).ToList();
        foreach (var row in gameTextRows)
            row.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(TextRow.Value)) UpdateGameTextCount(); };
        TextLanguageBox.ItemsSource = gameTextRows.Select(r => r.Language).Distinct().Order().ToArray();
        TextLanguageBox.SelectedItem = Loc.English ? "en" : "pt-BR";
        if (TextLanguageBox.SelectedIndex < 0) TextLanguageBox.SelectedIndex = 0;
    }

    private void FilterGameText(object sender, TextChangedEventArgs e) => ShowGameText();
    private void FilterGameTextCategory(object sender, SelectionChangedEventArgs e) => ShowGameText();
    private void FilterGameTextLanguage(object sender, SelectionChangedEventArgs e) => ShowGameText();

    private void ShowGameText()
    {
        if (GameTextGrid == null || TextLanguageBox == null || GameTextFilter == null || GameTextCategoryBox == null) return;
        GameTextGrid.CommitEdit(DataGridEditingUnit.Row, true);
        string filter = GameTextFilter.Text.Trim();
        string? language = TextLanguageBox.SelectedItem as string;
        string category = (GameTextCategoryBox.SelectedItem as GameTextCategory)?.Id ?? "all";
        if (dialogueMode)
        {
            ShowDialogueRows(language, filter);
            UpdateGameTextCount();
            return;
        }
        GameTextGrid.ItemsSource = gameTextRows.Where(r => r.Language == language &&
            (category == "all" || r.Category == category) &&
            (r.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
             r.Original.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
             r.Value.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
        UpdateGameTextCount();
    }

    private void UpdateGameTextCount()
    {
        GameTextStatus.Text = Loc.F("{0} texto(s) alterado(s)", gameTextRows.Count(r => r.Value != r.Original));
        RefreshCombinedDraft();
    }

    private void RestoreGameText_Click(object sender, RoutedEventArgs e)
    {
        GameTextGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        GameTextGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (GameTextGrid.SelectedItem is TextRow row)
            row.Value = row.Original;
        else
            GameTextStatus.Text = Loc.T("Selecione o texto que deseja restaurar.");
    }

    private void BrowseTextIcon_Click(object sender, RoutedEventArgs e) => BrowseModImage(TextModIcon);
    private void ClearTextIcon_Click(object sender, RoutedEventArgs e) => TextModIcon.Clear();

    private async void CreateTextMod_Click(object sender, RoutedEventArgs e)
    {
        if (IsCombinedDraft) { BackToCombinedDraft_Click(sender, e); return; }
        try
        {
            GameTextGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            GameTextGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var changes = gameTextRows.Where(r => r.Original != r.Value)
                .Select(r => new TextChange(r.Key, r.Language, r.Value)).ToArray();
            var portraits = pendingTextures.Where(p => dialogueTextureEntries.Contains(p.Entry)).ToArray();
            var tracks = pendingTracks.Where(IsDialogueTrack).ToArray();
            var dialogues = pendingDialogueEdits.ToArray();
            var name = ModCreator.SanitizeName(TextModName.Text).TrimStart('.');
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException(Loc.T("Digite o nome do mod."));
            if (changes.Length + portraits.Length + tracks.Length + dialogues.Length == 0)
                throw new InvalidOperationException(Loc.T("Adicione conteúdo ao mod."));

            var request = new ModCreateRequest(name, tracks.Select(p => p.Request).ToArray(), TextModIcon.Text.Trim(),
                portraits.Select(p => new ModTextureRequest(p.Entry, p.Path)).ToArray(), changes, DialogueEdits: dialogues);
            string root = ModsFolder;
            textureBusy = true;
            IsEnabled = false;
            StopAudioPreview();
            GameTextStatus.Text = Loc.T("Criando mod…");
            try { await RunTextureWork(() => ModCreator.Create(request, root)); }
            finally { textureBusy = false; IsEnabled = true; }

            foreach (var row in gameTextRows) row.Value = row.Original;
            foreach (var portrait in portraits) pendingTextures.Remove(portrait);
            foreach (var track in tracks) pendingTracks.Remove(track);
            dialogueTextureEntries.Clear();
            dialogueTrackKeys.Clear();
            pendingDialogueEdits.Clear();
            if (pendingTextures.Count == 0) CleanupTextureDraft();
            TextModName.Clear();
            TextModIcon.Clear();
            UpdatePendingUi();
            RefreshPendingTextures();
            ShowGameText();
            LoadImportedMods();
            GameTextStatus.Text = Loc.T("Vá em Meus Mods, marque o mod e clique em Salvar.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, Loc.T("Criar texto")); }
    }
}