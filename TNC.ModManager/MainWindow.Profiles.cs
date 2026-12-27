using System.Windows;
using System.Windows.Controls;

namespace TNC.ModManager;

public partial class MainWindow
{
    private sealed class ModProfile
    {
        public string Name { get; set; } = "";
        public List<string> Mods { get; set; } = [];
    }

    private sealed record ProfileRow(ModProfile Profile, string Name, string Summary);

    private void RefreshProfiles()
    {
        if (ProfilesList == null) return;
        var previous = (ProfilesList.SelectedItem as ProfileRow)?.Profile;
        var applied = settings.ActiveMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = mods.Where(m => m.IsCompatible).Select(m => m.FolderName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = settings.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p =>
        {
            int missing = p.Mods.Count(m => !available.Contains(m));
            string summary = Loc.F("{0} mod(s)", p.Mods.Count);
            if (missing > 0) summary += " • " + Loc.F("{0} indisponível(is)", missing);
            else if (applied.SetEquals(p.Mods) && !settings.ModifiedActiveMods.Any(applied.Contains)) summary += " • " + Loc.T("Aplicado no jogo");
            return new ProfileRow(p, p.Name, summary);
        }).ToList();
        ProfilesList.ItemsSource = rows;
        ProfilesList.SelectedItem = rows.FirstOrDefault(p => p.Profile == previous);
        ProfilesCountText.Text = rows.Count.ToString();
        ProfileSelectionCount.Text = Loc.F("{0} mod(s) selecionado(s) em Meus Mods", SelectedMods().Count);
        UpdateProfileButtons();
    }

    private void UpdateProfileButtons()
    {
        if (ProfileApplyButton == null) return;
        bool selected = ProfilesList.SelectedItem is ProfileRow;
        ProfileApplyButton.IsEnabled = selected;
        ProfileLoadButton.IsEnabled = selected;
        ProfileUpdateButton.IsEnabled = selected;
        ProfileRenameButton.IsEnabled = selected;
        ProfileDeleteButton.IsEnabled = selected;
    }

    private void ProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        UpdateProfileButtons();
        if (ProfilesList.SelectedItem is not ProfileRow row)
        {
            ProfileContents.Text = "";
            return;
        }

        ProfileNameBox.Text = row.Name;
        ProfileContents.Text = row.Profile.Mods.Count == 0
            ? Loc.T("Sem mods (jogo original).")
            : string.Join("\n", row.Profile.Mods.Select(id =>
                mods.FirstOrDefault(m => StringComparer.OrdinalIgnoreCase.Equals(m.FolderName, id))?.DisplayName
                ?? id + " — " + Loc.T("Indisponível")));
    }

    private string ProfileName(ModProfile? except = null)
    {
        string name = ProfileNameBox.Text.Trim();
        if (name.Length == 0) throw new InvalidOperationException(Loc.T("Digite o nome do perfil."));
        if (settings.Profiles.Any(p => p != except && StringComparer.OrdinalIgnoreCase.Equals(p.Name, name)))
            throw new InvalidOperationException(Loc.T("Já existe um perfil com esse nome."));
        return name;
    }

    private void SelectProfile(ModProfile profile)
    {
        RefreshProfiles();
        ProfilesList.SelectedItem = ProfilesList.Items.OfType<ProfileRow>().FirstOrDefault(r => r.Profile == profile);
    }

    private void SaveNewProfile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var profile = new ModProfile { Name = ProfileName(), Mods = SelectedMods().Order().ToList() };
            settings.Profiles.Add(profile);
            try { SaveSettings(); }
            catch { settings.Profiles.Remove(profile); throw; }
            SelectProfile(profile);
            ProfileStatus.Text = Loc.T("Perfil criado.");
        }
        catch (Exception ex) { ProfileStatus.Text = ex.Message; }
    }

    private void UpdateProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileRow row) return;
        if (MessageBox.Show(this, Loc.F("Substituir a seleção salva no perfil \"{0}\"?", row.Name),
            Loc.T("Atualizar perfil"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var old = row.Profile.Mods;
        try
        {
            row.Profile.Mods = SelectedMods().Order().ToList();
            SaveSettings();
            SelectProfile(row.Profile);
            ProfileStatus.Text = Loc.T("Perfil atualizado.");
        }
        catch (Exception ex) { row.Profile.Mods = old; ProfileStatus.Text = ex.Message; }
    }

    private void RenameProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileRow row) return;
        string old = row.Profile.Name;
        try
        {
            row.Profile.Name = ProfileName(row.Profile);
            SaveSettings();
            SelectProfile(row.Profile);
            ProfileStatus.Text = Loc.T("Perfil renomeado.");
        }
        catch (Exception ex) { row.Profile.Name = old; ProfileStatus.Text = ex.Message; }
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileRow row) return;
        if (MessageBox.Show(this, Loc.F("Excluir o perfil \"{0}\"? Os mods continuarão na biblioteca.", row.Name),
            Loc.T("Excluir perfil"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        int index = settings.Profiles.IndexOf(row.Profile);
        settings.Profiles.RemoveAt(index);
        try { SaveSettings(); }
        catch (Exception ex) { settings.Profiles.Insert(index, row.Profile); ProfileStatus.Text = ex.Message; return; }
        RefreshProfiles();
        ProfileNameBox.Clear();
        ProfileStatus.Text = Loc.T("Perfil excluído.");
    }

    private bool LoadProfileSelection(ModProfile profile)
    {
        var ids = profile.Mods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = mods.Where(m => m.IsCompatible).Select(m => m.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = ids.Except(available).ToList();
        if (missing.Count > 0)
        {
            ProfileStatus.Text = Loc.T("Este perfil tem mods indisponíveis:") + "\n" + string.Join("\n", missing);
            return false;
        }

        var current = SelectedMods();
        if (!current.SetEquals(ids) && !current.SetEquals(settings.ActiveMods) &&
            MessageBox.Show(this, Loc.T("Você tem alterações não salvas. Deseja substituí-las pela seleção deste perfil?"),
            Loc.T("Carregar perfil"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;

        foreach (var mod in mods)
            mod.IsActive = mod.IsCompatible && ids.Contains(mod.FolderName);
        RefreshProfiles();
        return true;
    }

    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is ProfileRow row && LoadProfileSelection(row.Profile))
            ProfileStatus.Text = Loc.T("Seleção carregada. Você pode aplicar o perfil ou editar em Meus Mods.");
    }

    private async void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not ProfileRow row || !LoadProfileSelection(row.Profile)) return;
        ProfileStatus.Text = Loc.T("Aplicando perfil…");
        if (await ApplySelection(announce: true))
        {
            RefreshProfiles();
            ProfileStatus.Text = Loc.F("Perfil \"{0}\" aplicado.", row.Name) + "\n" + SaveResultDetails.Text;
        }
        else ProfileStatus.Text = Loc.T("Não foi possível aplicar o perfil.");
    }
}

