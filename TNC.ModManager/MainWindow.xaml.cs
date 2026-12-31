
using Microsoft.Win32;
using SharpCompress.Archives;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TNC.ModManager
{
    public partial class MainWindow : Window
    {
        private const string SteamAppId = "4659620";

        private static readonly string AppDataFolder =
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "MukyuManager");

        private static readonly string SettingsFile =
            Path.Combine(AppDataFolder, "settings.json");

        // Pasta padrão dos mods; pode ser trocada nas Configurações.
        private static readonly string DefaultModsFolder =
            Path.Combine(AppDataFolder, "ImportedMods");

        private string ModsFolder =>
            string.IsNullOrWhiteSpace(settings.ModsFolderPath)
                ? DefaultModsFolder
                : settings.ModsFolderPath;

        private AppSettings settings = new();

        private readonly ObservableCollection<ModItem> mods = new();

        private bool applyingTheme;
        private FontFamily? defaultFontFamily;

        private DateTime lastGameCheck = DateTime.MinValue;

        private readonly ObservableCollection<PendingTrackItem> pendingTracks = new();

        public MainWindow()
        {
            InitializeComponent();
            PreviewKeyDown += HelpKeyDown;
            InitializeAudioEditor();
            InitializeDialoguePlayback();
            using (var license = typeof(MainWindow).Assembly.GetManifestResourceStream("MukyuManager.LICENSE"))
                if (license != null)
                    using (var reader = new StreamReader(license))
                        ProjectLicenseText.Text = reader.ReadToEnd();
            defaultFontFamily = FontFamily;
            Closing += (_, e) => { if (textureBusy) e.Cancel = true; };
            Closed += (_, _) => { CloseDialoguePreview(); CloseAudioEditor(); CleanupTextureDraft(); CleanupAudio(); };

            // Quando o usuário volta para o programa, confere de novo onde o jogo está
            // (a Steam pode ter movido a instalação enquanto o programa ficou aberto).
            Activated += Window_Activated;

            // Aplica o tema salvo logo na abertura, para a janela não piscar no tema errado.
            LoadSettings();

            applyingTheme = true;
            ThemeLightCheck.IsChecked = settings.LightTheme;
            ComicSansCheck.IsChecked = settings.ComicSans;
            DeveloperModeCheck.IsChecked = settings.DeveloperMode;
            applyingTheme = false;

            ApplyTheme();
            ApplyFontPreference();
            UpdateModsFolderUi();

            ModsList.ItemsSource = mods;
            HomeModsList.ItemsSource = mods;

            CreateTargetBox.SelectedIndex = 0;

            CreateTrackBox.ItemsSource = Enumerable
                .Range(1, 18)
                .Select(i => TrackLabel(i))
                .ToList();

            CreateTrackBox.SelectedIndex = 0;

            PendingTracksList.ItemsSource = pendingTracks;
            UpdatePendingUi();

            // Primeira vez: pergunta o idioma antes de mostrar o programa.
            if (string.IsNullOrWhiteSpace(settings.Language))
                LanguageOverlay.Visibility = Visibility.Visible;

            ApplyLanguage();
            InitializeContextualHelp();
            RefreshCreationAvailability();
        }

        private sealed class AppSettings
        {
            public string? GamePath { get; set; }
            public bool ManualGamePath { get; set; }

            // Mods marcados e salvos (aplicados no jogo na última vez que se clicou em Salvar).
            public List<string> ActiveMods { get; set; } = new();
            public List<string> ModifiedActiveMods { get; set; } = new();
            public List<ModProfile> Profiles { get; set; } = new();

            // Tema claro ligado nas configurações.
            public bool LightTheme { get; set; }
            public bool ComicSans { get; set; }
            public bool DeveloperMode { get; set; }

            // Idioma do programa: "en" ou "pt". Vazio = ainda não escolhido (primeira vez).
            public string? Language { get; set; } = "en";

            // Pasta dos mods escolhida pelo usuário; vazio = pasta padrão.
            public string? ModsFolderPath { get; set; }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(AppDataFolder);
            EnsureModsFolder();

            LoadSettings();
            LoadImportedMods();

            lastGameCheck = DateTime.Now;
            RefreshGameLocation(announce: true);
            await PrepareArchiveToolAsync();
        }

        // -------------------------
        // SETTINGS
        // -------------------------

        private void LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    string json = File.ReadAllText(SettingsFile);

                    settings = JsonSerializer.Deserialize<AppSettings>(json)
                               ?? new AppSettings();

                    settings.ActiveMods ??= new List<string>();
                    settings.ModifiedActiveMods ??= new List<string>();
                    settings.Profiles ??= new List<ModProfile>();
                    foreach (var profile in settings.Profiles) profile.Mods ??= new List<string>();
                }
            }
            catch
            {
                settings = new AppSettings();
            }
        }

        private void SaveSettings()
        {
            JsonFile.WriteAtomic(SettingsFile, settings);
        }

        // -------------------------
        // GAME VALIDATION
        // -------------------------

        private static bool IsLikelyGameFolder(string path)
        {
            return Directory.Exists(path) &&
                   File.Exists(Path.Combine(path, "th06nc.exe"));
        }

        private bool CanCreateMods()
        {
            if (string.IsNullOrWhiteSpace(settings.GamePath) || !IsLikelyGameFolder(settings.GamePath))
                return false;
            string data = Path.Combine(settings.GamePath, "data");
            return TextureCatalog.Archives.All(archive => File.Exists(Path.Combine(data, archive)));
        }

        private void RefreshCreationAvailability()
        {
            bool available = CanCreateMods();
            Resources["GameCreationAvailable"] = available;
            Resources["GameCreationBlocked"] = available ? Visibility.Collapsed : Visibility.Visible;
            RefreshContextualHelp();
        }

        private void ShowGameLocation(
            string path,
            bool manual,
            bool valid,
            bool exists = true)
        {
            RefreshCreationAvailability();
            if (!exists)
            {
                GameStatusText.Text = Loc.T("Pasta do jogo não encontrada");
                GameStatusText.SetResourceReference(TextBlock.ForegroundProperty, "StatusWarn");

                GamePathText.Text = path;
                return;
            }

            if (!valid)
            {
                GameStatusText.Text = Loc.T("Pasta inválida ou incorreta");
                GameStatusText.SetResourceReference(TextBlock.ForegroundProperty, "StatusWarn");

                GamePathText.Text =
                    path + Loc.T("\nNão foi encontrado o th06nc.exe nesta pasta.");

                return;
            }

            GameStatusText.Text = manual
                ? Loc.T("Jogo encontrado — caminho manual")
                : Loc.T("Jogo encontrado pela Steam");

            GameStatusText.SetResourceReference(TextBlock.ForegroundProperty, "StatusOk");

            GamePathText.Text = path;
        }

        // -------------------------
        // STEAM DETECTION
        // -------------------------

        private static IEnumerable<string> GetSteamRoots()
        {
            var roots = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

            string[] registryLocations =
            {
                @"HKEY_CURRENT_USER\Software\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam"
            };

            foreach (string location in registryLocations)
            {
                try
                {
                    string? path =
                        Registry.GetValue(location, "SteamPath", null) as string;

                    if (string.IsNullOrWhiteSpace(path))
                        path = Registry.GetValue(
                            location, "InstallPath", null) as string;

                    if (!string.IsNullOrWhiteSpace(path) &&
                        Directory.Exists(path))
                    {
                        roots.Add(Path.GetFullPath(path));
                    }
                }
                catch
                {
                }
            }

            return roots;
        }

        private static string? FindGame()
        {
            var libraries = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

            foreach (string steamRoot in GetSteamRoots())
            {
                libraries.Add(steamRoot);

                string libraryFile = Path.Combine(
                    steamRoot, "steamapps", "libraryfolders.vdf");

                if (!File.Exists(libraryFile))
                    continue;

                try
                {
                    string content = File.ReadAllText(libraryFile);

                    MatchCollection matches = Regex.Matches(
                        content,
                        @"""path""\s*""((?:\\.|[^""])*)""",
                        RegexOptions.IgnoreCase);

                    foreach (Match match in matches)
                    {
                        string path = match.Groups[1].Value
                            .Replace("\\\\", "\\");

                        if (Directory.Exists(path))
                            libraries.Add(Path.GetFullPath(path));
                    }
                }
                catch
                {
                }
            }

            foreach (string library in libraries)
            {
                string manifest = Path.Combine(
                    library,
                    "steamapps",
                    $"appmanifest_{SteamAppId}.acf");

                if (!File.Exists(manifest))
                    continue;

                try
                {
                    string content = File.ReadAllText(manifest);

                    Match match = Regex.Match(
                        content,
                        @"""installdir""\s*""([^""]+)""",
                        RegexOptions.IgnoreCase);

                    if (!match.Success)
                        continue;

                    string installDirectory = match.Groups[1].Value;

                    string gamePath = Path.Combine(
                        library,
                        "steamapps",
                        "common",
                        installDirectory);

                    if (IsLikelyGameFolder(gamePath))
                        return gamePath;
                }
                catch
                {
                }
            }

            return null;
        }

        private void DetectGame()
        {
            string? gamePath = FindGame();

            if (gamePath != null)
            {
                settings.GamePath = gamePath;
                settings.ManualGamePath = false;
                SaveSettings();

                ShowGameLocation(gamePath, false, true);
            }
            else
            {
                settings.GamePath = null;
                settings.ManualGamePath = false;
                SaveSettings();

                RefreshCreationAvailability();
                GameStatusText.Text = Loc.T("Jogo não encontrado");
                GameStatusText.SetResourceReference(TextBlock.ForegroundProperty, "StatusWarn");

                GamePathText.Text =
                    Loc.T("Não foi encontrada uma instalação nas bibliotecas da Steam.");
            }
        }

        private void Window_Activated(object? sender, EventArgs e)
        {
            if ((DateTime.Now - lastGameCheck).TotalSeconds < 3)
                return;

            lastGameCheck = DateTime.Now;
            RefreshGameLocation(announce: false);
        }

        // Confere onde o jogo está agora. A Steam é a fonte mais confiável: se o jogo foi
        // movido para outro disco, o caminho automático acompanha. Um caminho manual é
        // respeitado enquanto continuar válido.
        private void RefreshGameLocation(bool announce)
        {
            string? current = settings.GamePath;

            bool currentOk =
                !string.IsNullOrWhiteSpace(current) && IsLikelyGameFolder(current);

            if (settings.ManualGamePath && !string.IsNullOrWhiteSpace(current))
            {
                if (currentOk)
                {
                    ShowGameLocation(current!, true, true);
                    return;
                }

                string? steamPath = FindGame();

                if (steamPath == null)
                {
                    ShowGameLocation(current!, true, false, Directory.Exists(current));
                    return;
                }

                settings.GamePath = steamPath;
                settings.ManualGamePath = false;
                SaveSettings();

                ShowGameLocation(steamPath, false, true);

                if (announce)
                {
                    MessageBox.Show(
                        Loc.T("A pasta escolhida manualmente deixou de existir, então passei a usar ") +
                        Loc.T("a instalação encontrada pela Steam:\n\n") + steamPath,
                        Loc.T("Pasta do jogo"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                return;
            }

            string? found = FindGame();

            if (found == null)
            {
                if (currentOk)
                {
                    ShowGameLocation(current!, false, true);
                    return;
                }

                DetectGame();
                return;
            }

            if (!string.Equals(found, current, StringComparison.OrdinalIgnoreCase))
            {
                settings.GamePath = found;
                settings.ManualGamePath = false;
                SaveSettings();
            }

            ShowGameLocation(found, false, true);
        }

        private void RescanGame_Click(object sender, RoutedEventArgs e)
        {
            settings.ManualGamePath = false;
            settings.GamePath = null;

            SaveSettings();
            DetectGame();
        }

        private void SelectGameFolder_Click(
            object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = Loc.T("Selecione a pasta do Touhou New Classic"),
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true)
                return;

            string selectedPath = dialog.FolderName;

            bool exists = Directory.Exists(selectedPath);
            bool valid = exists &&
                         IsLikelyGameFolder(selectedPath);

            settings.GamePath = selectedPath;
            settings.ManualGamePath = true;

            SaveSettings();

            ShowGameLocation(
                selectedPath,
                true,
                valid,
                exists);
        }

        // -------------------------
        // NAVIGATION
        // -------------------------

        private void Navigation_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is not Button button ||
                button.Tag is not string page)
                return;

            if (page == "Create" && !settings.DeveloperMode) return;
            if (page == "Create") RefreshGameLocation(announce: false);

            StopAudioPreview();
            CloseAudioEditor();
            CloseDialoguePreview();
            // Atualiza a cor dos botões do menu.
            foreach (var item in NavMenuPanel.Children.OfType<Button>())
            {
                bool active = item.Tag is string tag && tag == page;

                item.SetResourceReference(
                    Control.BackgroundProperty,
                    active ? "Accent" : "ControlBg");

                item.SetResourceReference(
                    Control.ForegroundProperty,
                    active ? "AccentFg" : "ControlFg");
            }

            // O botão Créditos fica embaixo e tem cores próprias (dourado).
            bool creditsActive = page == "Credits";

            CreditsButton.SetResourceReference(
                Control.BackgroundProperty,
                creditsActive ? "CreditsActiveBg" : "CreditsBg");

            CreditsButton.SetResourceReference(
                Control.ForegroundProperty,
                creditsActive ? "CreditsActiveFg" : "CreditsFg");

            // Esconde todas as páginas.
            HomePage.Visibility = Visibility.Collapsed;
            ModsPage.Visibility = Visibility.Collapsed;
            ProfilesPage.Visibility = Visibility.Collapsed;
            CreatePage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            CreditsPage.Visibility = Visibility.Collapsed;

            // Mostra a página selecionada.
            switch (page)
            {
                case "Home":
                    HomePage.Visibility = Visibility.Visible;
                    break;

                case "Mods":
                    ModsPage.Visibility = Visibility.Visible;
                    break;

                case "Profiles":
                    ProfilesPage.Visibility = Visibility.Visible;
                    RefreshProfiles();
                    break;

                case "Create":
                    CreatePage.Visibility = Visibility.Visible;
                    break;

                case "Settings":
                    SettingsPage.Visibility = Visibility.Visible;
                    break;

                case "Credits":
                    CreditsPage.Visibility = Visibility.Visible;
                    break;
            }
            RefreshContextualHelp();
        }

        // -------------------------
        // MOD IMPORT
        // -------------------------

        private void ImportMod_Click(
            object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = Loc.T("Selecione um pacote de mod"),
                Filter =
                    Loc.T("Arquivos compactados (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar"),
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true)
                return;

            string archivePath = dialog.FileName;

            string modName =
                Path.GetFileNameWithoutExtension(archivePath);

            string safeName = string.Concat(
                modName.Split(Path.GetInvalidFileNameChars()));

            if (string.IsNullOrWhiteSpace(safeName))
                safeName = "Mod";

            string destination = Path.Combine(
                ModsFolder,
                safeName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));

            try
            {
                ExtractArchiveSafely(archivePath, destination);

                LoadImportedMods();

                MessageBox.Show(
                    Loc.T("O pacote foi importado para a biblioteca do Mukyu Manager.\n\n") +
                    Loc.T("Marque o mod na lista e clique em Salvar para instalá-lo no jogo."),
                    Loc.T("Importação concluída"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                if (Directory.Exists(destination))
                    Directory.Delete(destination, true);

                MessageBox.Show(
                    Loc.T("Não foi possível importar o arquivo:\n\n") + ex.Message,
                    Loc.T("Erro na importação"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private static void ExtractArchiveSafely(
            string archivePath, string destination)
        {
            Directory.CreateDirectory(destination);

            string root = Path.GetFullPath(destination)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            long totalBytes = 0;
            int fileCount = 0;

            using var archive = ArchiveFactory.OpenArchive(archivePath);

            foreach (var entry in archive.Entries)
            {
                string entryName = entry.Key ?? "";

                if (string.IsNullOrWhiteSpace(entryName))
                    continue;

                string relativePath = entryName
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);

                if (Path.IsPathRooted(relativePath))
                    throw new InvalidDataException(
                        Loc.T("O pacote contém um caminho absoluto."));

                string[] parts = relativePath.Split(
                    Path.DirectorySeparatorChar);

                if (parts.Any(p => p == ".." || p.Contains(':')))
                    throw new InvalidDataException(
                        Loc.T("O pacote contém um caminho inseguro."));

                string target = Path.GetFullPath(
                    Path.Combine(destination, relativePath));

                if (!target.StartsWith(
                    root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        Loc.T("O pacote tenta acessar uma pasta externa."));

                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                fileCount++;

                if (fileCount > 20000)
                    throw new InvalidDataException(
                        Loc.T("O pacote possui arquivos demais."));

                Directory.CreateDirectory(
                    Path.GetDirectoryName(target)!);

                using var input = entry.OpenEntryStream();

                using var output = new FileStream(
                    target,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);

                byte[] buffer = new byte[81920];
                int read;

                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    totalBytes += read;

                    if (totalBytes > 1024L * 1024 * 1024)
                        throw new InvalidDataException(
                            Loc.T("O pacote ultrapassa o limite de extração de 1 GB."));

                    output.Write(buffer, 0, read);
                }
            }

            if (fileCount == 0)
                throw new InvalidDataException(
                    Loc.T("Nenhum arquivo foi encontrado no pacote."));
        }

        // -------------------------
        // REMOVE MOD
        // -------------------------

        private async void RemoveMod_Click(
            object sender, RoutedEventArgs e)
        {
            if (sender is not Button button ||
                button.Tag is not string modFolderName)
                return;

            string modPath = Path.GetFullPath(
                Path.Combine(ModsFolder, modFolderName));

            string modsRoot = Path.GetFullPath(ModsFolder)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!modPath.StartsWith(
                modsRoot,
                StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    Loc.T("O caminho do mod é inválido."),
                    "Mukyu Manager",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            if (!Directory.Exists(modPath))
            {
                LoadImportedMods();
                return;
            }

            if (string.Equals(editingModFolder, modFolderName, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(Loc.T("Finalize ou cancele a edição deste mod antes de excluí-lo."));
                return;
            }

            bool applied = settings.ActiveMods.Contains(modFolderName, StringComparer.OrdinalIgnoreCase);
            string question = applied
                ? Loc.F("Este mod está aplicado no jogo. Deseja desativá-lo e excluí-lo?\n\n{0}\n\n", modFolderName)
                : Loc.F("Tem certeza de que deseja excluir este mod?\n\n{0}\n\n", modFolderName);
            MessageBoxResult result = MessageBox.Show(this,
                question + Loc.T("Os arquivos importados serão apagados permanentemente."),
                Loc.T("Excluir mod"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

            if (result != MessageBoxResult.Yes)
                return;

            if (applied)
            {
                var remaining = settings.ActiveMods
                    .Where(id => !string.Equals(id, modFolderName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (!await ApplySelection(announce: true, selectionOverride: remaining, requireRestoration: true))
                    return;

                var item = mods.FirstOrDefault(m => string.Equals(m.FolderName, modFolderName, StringComparison.OrdinalIgnoreCase));
                if (item != null) item.IsActive = false;
            }

            try
            {
                StopAudioPreview();
                Directory.Delete(modPath, true);

                LoadImportedMods();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível excluir o mod:\n\n") + ex.Message,
                    Loc.T("Erro ao excluir"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // -------------------------
        // LOAD MODS
        // -------------------------

        // Cria a pasta de mods; se a escolhida não puder ser usada, volta para a padrão.
        private void EnsureModsFolder()
        {
            try
            {
                Directory.CreateDirectory(ModsFolder);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível usar a pasta de mods:\n") + ModsFolder + "\n\n" +
                    ex.Message + Loc.T("\n\nVoltando para a pasta padrão."),
                    Loc.T("Pasta de mods"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                settings.ModsFolderPath = null;

                try { SaveSettings(); } catch { }

                Directory.CreateDirectory(ModsFolder);
                UpdateModsFolderUi();
            }
        }

        private void LoadImportedMods()
        {
            EnsureModsFolder();

            ModEditing.RecoverInterruptedEdits(ModsFolder);

            // Mantém a seleção que já está na tela (ainda não salva); no começo usa a salva.
            HashSet<string> wanted = mods.Count > 0
                ? SelectedMods()
                : new HashSet<string>(settings.ActiveMods, StringComparer.OrdinalIgnoreCase);

            foreach (ModItem old in mods)
                old.PropertyChanged -= ModItem_PropertyChanged;

            mods.Clear();

            foreach (string directory in Directory
                .GetDirectories(ModsFolder)
                .Where(d => !Path.GetFileName(d).StartsWith('.'))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string folder = Path.GetFileName(directory);

                MusicModContent content;

                try
                {
                    content = MusicModScanner.Scan(directory);
                }
                catch
                {
                    content = new MusicModContent();
                }

                var item = new ModItem(folder, content, wanted.Contains(folder), ModEditing.ReadName(directory));

                item.IsApplied =
                    !content.IsEmpty &&
                    settings.ActiveMods.Contains(folder, StringComparer.OrdinalIgnoreCase);

                item.Icon = ModIcon.TryLoad(directory);

                item.PropertyChanged += ModItem_PropertyChanged;

                mods.Add(item);
            }

            ModsCountText.Text = mods.Count.ToString();

            UpdateHomeMods();
            UpdateSelectionStatus();
        }

        // Atualiza a lista e os contadores da Página Inicial.
        private void UpdateHomeMods()
        {
            bool any = mods.Count > 0;

            HomeModsList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            HomeModsEmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

            ActiveModsCountText.Text = mods.Count(m => m.IsApplied).ToString();
            RefreshProfiles();
        }

        // -------------------------
        // SELECTION / APPLY / PLAY
        // -------------------------

        private HashSet<string> SelectedMods()
        {
            return mods
                .Where(m => m.IsActive)
                .Select(m => m.FolderName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private bool updatingModSelection;

        private void ModItem_PropertyChanged(
            object? sender, PropertyChangedEventArgs e)
        {
            if (!updatingModSelection) UpdateSelectionStatus();
        }

        private void UpdateSelectionStatus()
        {
            SelectAllModsButton.IsEnabled = mods.Any(mod => mod.IsCompatible && !mod.IsActive);
            DeselectAllModsButton.IsEnabled = mods.Any(mod => mod.IsActive);
            var saved = new HashSet<string>(
                settings.ActiveMods, StringComparer.OrdinalIgnoreCase);

            bool unsaved = !SelectedMods().SetEquals(saved) || settings.ModifiedActiveMods.Any(id => saved.Contains(id));
            if (unsaved) SaveResultPanel.Visibility = Visibility.Collapsed;

            SelectionStatusText.Text = unsaved
                ? Loc.T("Há alterações não salvas. Clique em Salvar para aplicar ao jogo.")
                : Loc.T("Seleção salva.");

            string? conflict = ModConflict.Find(mods.Where(m => m.IsActive));
            if (conflict != null)
                SelectionStatusText.Text += "\n" + conflict;
            SelectionStatusText.SetResourceReference(
                TextBlock.ForegroundProperty,
                unsaved || conflict != null ? "StatusWarn" : "TextMuted");
        }

        private async Task<bool> ApplySelection(bool announce, IReadOnlyCollection<string>? selectionOverride = null, bool requireRestoration = false)
        {
            // O jogo pode ter sido movido para outro disco desde a última conferência.
            RefreshGameLocation(announce: false);

            if (string.IsNullOrWhiteSpace(settings.GamePath) ||
                !IsLikelyGameFolder(settings.GamePath))
            {
                MessageBox.Show(
                    Loc.T("A pasta do jogo não está configurada ou é inválida.\n\n") +
                    Loc.T("Volte à Página Inicial e selecione a pasta do Touhou New Classic."),
                    "Mukyu Manager",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return false;
            }

            StopAudioPreview();
            SaveResultPanel.Visibility = Visibility.Collapsed;
            List<string> selected = selectionOverride?.ToList() ?? SelectedMods().ToList();

            try
            {
                var installer = new MusicInstaller(
                    settings.GamePath, AppDataFolder, ModsFolder);

                IsEnabled = false;
                SelectionStatusText.Text = Loc.T("Aplicando mods… A reconstrução de arquivos DAT pode levar alguns minutos.");
                Cursor = System.Windows.Input.Cursors.Wait;
                void BlockClose(object? source, CancelEventArgs args) => args.Cancel = true;
                Closing += BlockClose;
                InstallResult result;
                try { result = await Task.Run(() => installer.Apply(selected, requireRestoration)); }
                finally
                {
                    Closing -= BlockClose;
                    Cursor = null;
                    IsEnabled = true;
                    UpdateSelectionStatus();
                }

                settings.ActiveMods = selected;
                settings.ModifiedActiveMods.Clear();
                SaveSettings();

                foreach (ModItem item in mods)
                {
                    item.IsApplied = selected.Contains(
                        item.FolderName, StringComparer.OrdinalIgnoreCase);
                }

                UpdateHomeMods();

                UpdateSelectionStatus();

                if (announce || result.Messages.Count > 0)
                {
                    string text =

                        Loc.F("Faixas aplicadas: {0}\n", result.Installed) +
                        Loc.F("Faixas restauradas: {0}\n", result.Restored) +
                        Loc.F("Loops aplicados: {0}\n", result.LoopsApplied) +
                        Loc.F("Loops restaurados: {0}", result.LoopsRestored);
                    if (result.EffectsApplied > 0)
                        text += "\n" + Loc.F("Efeitos sonoros aplicados: {0}", result.EffectsApplied);
                    if (result.DialogueEditsApplied > 0)
                        text += "\n" + Loc.F("Alterações de diálogo aplicadas: {0}", result.DialogueEditsApplied);
                    if (result.AttackChangesApplied > 0)
                        text += "\n" + (Loc.English ? $"Attack changes applied: {result.AttackChangesApplied}" : $"Alterações de ataque aplicadas: {result.AttackChangesApplied}");
                    if (result.TextChangesApplied > 0)
                        text += "\n" + Loc.F("Textos aplicados: {0}", result.TextChangesApplied);
                    if (result.TextureCount + result.ArchivesRestored > 0)
                        text += "\n" + Loc.F("Texturas aplicadas: {0} • DAT restaurados: {1}", result.TextureCount, result.ArchivesRestored);

                    if (result.Messages.Count > 0)
                        text += Loc.T("\n\nAvisos:\n- ") +
                                string.Join("\n- ", result.Messages);

                    SaveResultTitle.Text = Loc.T("Seleção salva.");
                    SaveResultTitle.SetResourceReference(TextBlock.ForegroundProperty,
                        result.Messages.Count > 0 ? "StatusWarn" : "StatusOk");
                    SaveResultDetails.Text = text;
                    SaveResultPanel.Visibility = Visibility.Visible;
                }

                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível aplicar a seleção:\n\n") + ex.Message,
                    Loc.T("Erro ao salvar"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                return false;
            }
        }

        private void LaunchGame()
        {
            try
            {
                Process.Start(new ProcessStartInfo(
                    $"steam://rungameid/{SteamAppId}")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível iniciar o jogo pela Steam:\n\n") + ex.Message,
                    Loc.T("Erro ao iniciar"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void SetAllModsSelected(bool active)
        {
            updatingModSelection = true;
            try
            {
                foreach (var mod in mods)
                    mod.IsActive = active && mod.IsCompatible;
            }
            finally
            {
                updatingModSelection = false;
                UpdateSelectionStatus();
            }
        }

        private void DeselectAllMods_Click(object sender, RoutedEventArgs e) => SetAllModsSelected(false);

        private void SelectAllMods_Click(object sender, RoutedEventArgs e) => SetAllModsSelected(true);

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            await ApplySelection(announce: true);
        }

        private async void SaveAndPlay_Click(object sender, RoutedEventArgs e)
        {
            if (await ApplySelection(announce: false))
                LaunchGame();
        }

        // Inicia com o que foi salvo por último, ignorando alterações não salvas.
        private void PlayOnly_Click(object sender, RoutedEventArgs e)
        {
            LaunchGame();
        }

        // -------------------------
        // MOD IMAGES
        // -------------------------

        private static OpenFileDialog NewImageDialog() => new()
        {
            Title = Loc.T("Escolher imagem do mod"),
            Filter = Loc.T("Imagens (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|Todos os arquivos (*.*)|*.*")
        };

        private void BrowseImage_Click(object sender, RoutedEventArgs e) => BrowseModImage(CreateImageBox);

        private void BrowseTextureModImage_Click(object sender, RoutedEventArgs e) => BrowseModImage(TextureModImageBox);

        private void ClearTextureModImage_Click(object sender, RoutedEventArgs e) => TextureModImageBox.Clear();

        private void BrowseModImage(TextBox target)
        {
            OpenFileDialog dialog = NewImageDialog();

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                ModIcon.Validate(dialog.FileName);
                target.Text = dialog.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    ex.Message,
                    Loc.T("Imagem do mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void ClearImage_Click(object sender, RoutedEventArgs e)
        {
            CreateImageBox.Text = "";
        }

        private void SetModImage_Click(object sender, RoutedEventArgs e)
        {
            if (!settings.DeveloperMode || sender is not Button button || button.Tag is not string modFolderName)
                return;

            string modPath = Path.GetFullPath(Path.Combine(ModsFolder, modFolderName));

            string modsRoot = Path.GetFullPath(ModsFolder)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!modPath.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(modPath))
            {
                MessageBox.Show(
                    Loc.T("Não foi possível encontrar o mod."),
                    Loc.T("Imagem do mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            OpenFileDialog dialog = NewImageDialog();

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                ModIcon.SaveToMod(dialog.FileName, modPath);

                ModItem? item = mods.FirstOrDefault(m => m.FolderName == modFolderName);

                if (item != null)
                    item.Icon = ModIcon.TryLoad(modPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    ex.Message,
                    Loc.T("Imagem do mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        // -------------------------
        // MODS FOLDER
        // -------------------------

        private static string TrimPath(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        private static bool IsInside(string child, string parent) =>
            child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private void UpdateModsFolderUi()
        {
            ModsFolderBox.Text = ModsFolder;

            ResetModsFolderButton.IsEnabled =
                !string.Equals(
                    TrimPath(ModsFolder),
                    TrimPath(DefaultModsFolder),
                    StringComparison.OrdinalIgnoreCase);
        }

        private void OpenModsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                EnsureModsFolder();

                Process.Start(new ProcessStartInfo(ModsFolder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível abrir a pasta:\n\n") + ex.Message,
                    Loc.T("Pasta de mods"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ChangeModsFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = Loc.T("Escolher a pasta dos mods"),
                InitialDirectory = Directory.Exists(ModsFolder) ? ModsFolder : AppDataFolder
            };

            if (dialog.ShowDialog() == true)
                SetModsFolder(dialog.FolderName);
        }

        private void ResetModsFolder_Click(object sender, RoutedEventArgs e)
        {
            SetModsFolder(DefaultModsFolder);
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);

            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));

            foreach (string directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }

        // Move as pastas dos mods para a nova pasta. Devolve os nomes que foram pulados
        // porque já existia uma pasta com o mesmo nome no destino.
        private static List<string> MoveMods(IEnumerable<string> directories, string newFolder)
        {
            var skipped = new List<string>();

            foreach (string source in directories)
            {
                string name = Path.GetFileName(source);
                string destination = Path.Combine(newFolder, name);

                if (Directory.Exists(destination) || File.Exists(destination))
                {
                    skipped.Add(name);
                    continue;
                }

                bool sameDrive = string.Equals(
                    Path.GetPathRoot(Path.GetFullPath(source)),
                    Path.GetPathRoot(Path.GetFullPath(destination)),
                    StringComparison.OrdinalIgnoreCase);

                if (sameDrive)
                {
                    Directory.Move(source, destination);
                }
                else
                {
                    CopyDirectory(source, destination);
                    Directory.Delete(source, recursive: true);
                }
            }

            return skipped;
        }

        private void SetModsFolder(string newPath)
        {
            string oldFull = TrimPath(ModsFolder);
            string newFull = TrimPath(newPath);

            if (string.Equals(oldFull, newFull, StringComparison.OrdinalIgnoreCase))
                return;

            string problem = "";

            if (IsInside(newFull, oldFull) || IsInside(oldFull, newFull))
                problem = Loc.T("A nova pasta não pode ficar dentro da pasta atual de mods, nem o contrário.");
            else if (string.Equals(newFull, Path.GetPathRoot(newFull)?.TrimEnd(
                         Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                         StringComparison.OrdinalIgnoreCase))
                problem = Loc.T("Escolha uma pasta, não a raiz de um disco.");
            else if (!string.IsNullOrWhiteSpace(settings.GamePath) &&
                     (string.Equals(newFull, TrimPath(settings.GamePath), StringComparison.OrdinalIgnoreCase) ||
                      IsInside(newFull, TrimPath(settings.GamePath))))
                problem = Loc.T("Não use a pasta do jogo (nem uma pasta dentro dela) para guardar os mods.");

            if (problem.Length > 0)
            {
                MessageBox.Show(problem, Loc.T("Pasta de mods"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                Directory.CreateDirectory(newFull);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível usar essa pasta:\n\n") + ex.Message,
                    Loc.T("Pasta de mods"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                return;
            }

            string[] existing = Directory.Exists(oldFull)
                ? Directory.GetDirectories(oldFull)
                    .Where(d => !Path.GetFileName(d).StartsWith('.'))
                    .ToArray()
                : Array.Empty<string>();

            bool move = false;

            if (existing.Length > 0)
            {
                MessageBoxResult answer = MessageBox.Show(
                    Loc.F("Mover os {0} mod(s) da pasta atual para a nova?\n\n", existing.Length) +
                    Loc.T("Sim: os mods vão para a nova pasta.\n") +
                    Loc.T("Não: só troca a pasta, e os mods continuam na pasta antiga."),
                    Loc.T("Pasta de mods"),
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (answer == MessageBoxResult.Cancel)
                    return;

                move = answer == MessageBoxResult.Yes;
            }

            try
            {
                if (move)
                {
                    List<string> skipped = MoveMods(existing, newFull);

                    if (skipped.Count > 0)
                    {
                        MessageBox.Show(
                            Loc.T("Estes mods não foram movidos porque já existe uma pasta com o mesmo ") +
                            Loc.T("nome na nova pasta:\n\n- ") + string.Join("\n- ", skipped),
                            Loc.T("Pasta de mods"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível mover os mods:\n\n") + ex.Message +
                    Loc.T("\n\nA pasta de mods não foi alterada. Alguns mods podem já ter sido movidos."),
                    Loc.T("Pasta de mods"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                return;
            }

            settings.ModsFolderPath =
                string.Equals(newFull, TrimPath(DefaultModsFolder), StringComparison.OrdinalIgnoreCase)
                    ? null
                    : newFull;

            try
            {
                SaveSettings();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("A pasta foi trocada, mas não foi possível salvar a escolha:\n\n") + ex.Message,
                    Loc.T("Pasta de mods"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            LoadImportedMods();
            UpdateModsFolderUi();
        }

        // -------------------------
        // EXPORT MOD
        // -------------------------

        private void ExportMod_Click(object sender, RoutedEventArgs e)
        {
            if (!settings.DeveloperMode || sender is not Button button || button.Tag is not string modFolderName)
                return;

            string modPath = Path.GetFullPath(Path.Combine(ModsFolder, modFolderName));

            string modsRoot = Path.GetFullPath(ModsFolder)
                .TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!modPath.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(modPath))
            {
                MessageBox.Show(
                    Loc.T("Não foi possível encontrar o mod."),
                    Loc.T("Exportar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            // A pasta termina com _yyyyMMdd_HHmmss; o nome do zip não precisa disso.
            string baseName = ModCreator.SanitizeName(ModEditing.ReadName(modPath) ?? Regex.Replace(modFolderName, @"_\d{8}_\d{6}$", ""));

            var dialog = new SaveFileDialog
            {
                Title = Loc.T("Exportar mod"),
                FileName = baseName + ".zip",
                Filter = Loc.T("Arquivo ZIP (*.zip)|*.zip"),
                DefaultExt = ".zip",
                AddExtension = true
            };

            if (dialog.ShowDialog() != true)
                return;

            string destination = dialog.FileName;
            string temp = destination + ".mukyu-tmp";

            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);

                System.IO.Compression.ZipFile.CreateFromDirectory(
                    modPath,
                    temp,
                    System.IO.Compression.CompressionLevel.Optimal,
                    includeBaseDirectory: false);

                File.Move(temp, destination, overwrite: true);

                MessageBox.Show(
                    Loc.T("Mod exportado:\n\n") + destination,
                    Loc.T("Exportar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    Loc.T("Não foi possível exportar o mod:\n\n") + ex.Message,
                    Loc.T("Exportar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        // -------------------------
        // LANGUAGE
        // -------------------------

        // Aplica o idioma escolhido (o padrão, antes da escolha, é o inglês).
        private void ApplyLanguage()
        {
            Loc.English = !string.Equals(settings.Language, "pt", StringComparison.OrdinalIgnoreCase);
            RefreshTextureCategories();
            RefreshArchiveToolStatus();
            RefreshEffectLabels();
            RefreshPendingEffects();
            RefreshMusicTrim();
            RefreshGameTextCategories();
            RefreshDialogueLanguage();
            RefreshAttackLanguage();
            RefreshProfiles();
            RefreshCombinedDraft();

            foreach (var (key, text) in Loc.XamlTexts)
                Resources[key] = Loc.T(text);

            if (HelpPanel.Visibility == Visibility.Visible) RefreshHelpTopics((HelpTopicBox.SelectedItem as HelpTopic)?.Id);
            RefreshEditMode();
            ApplyDeveloperMode();
            UpdateLanguageButtons();

            // Textos montados no código precisam ser refeitos no novo idioma.
            int trackIndex = Math.Max(0, CreateTrackBox.SelectedIndex);

            CreateTrackBox.ItemsSource = Enumerable
                .Range(1, 18)
                .Select(i => TrackLabel(i))
                .ToList();

            CreateTrackBox.SelectedIndex = trackIndex;

            List<ModTrackRequest> requests = pendingTracks.Select(p => p.Request).ToList();

            pendingTracks.Clear();

            foreach (ModTrackRequest request in requests)
                pendingTracks.Add(new PendingTrackItem(request, BuildPendingDisplay(request)));

            UpdatePendingUi();
            UpdateSelectionStatus();

            if (IsLoaded)
            {
                RefreshGameLocation(announce: false);
                LoadImportedMods();
            }
        }

        private void UpdateLanguageButtons()
        {
            LanguageEnButton.Content = (Loc.English ? "✓  " : "") + "English";
            LanguagePtButton.Content = (Loc.English ? "" : "✓  ") + "Português (Brasil)";
        }

        private void Language_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button ||
                button.Tag is not string code ||
                (code != "en" && code != "pt"))
                return;

            settings.Language = code;

            ApplyLanguage();

            LanguageOverlay.Visibility = Visibility.Collapsed;

            try
            {
                SaveSettings();
            }
            catch
            {
                // O idioma continua aplicado mesmo que não seja possível salvar a escolha.
            }
        }

        // -------------------------
        // THEME
        // -------------------------

        // Cores de cada tema (escuro, claro). Os nomes são os mesmos do MainWindow.xaml.
        private static readonly Dictionary<string, (string Dark, string Light)> ThemeColors = new()
        {
            ["WindowBg"] = ("#101015", "#F5EFF1"),
            ["SidebarBg"] = ("#191820", "#FBF7F8"),
            ["PanelBg"] = ("#1B1B24", "#FFFFFF"),
            ["PanelBorder"] = ("#23232E", "#E7DCE0"),
            ["ControlBg"] = ("#292934", "#EFE6E9"),
            ["ControlFg"] = ("#FFFFFF", "#2B2129"),
            ["ItemBg"] = ("#252530", "#F8F2F4"),
            ["Divider"] = ("#393641", "#E4D9DD"),
            ["TextPrimary"] = ("#FFFFFF", "#2B2129"),
            ["TextMuted"] = ("#9999A8", "#6E636E"),
            ["TextSoft"] = ("#AAA6B5", "#7A6F7A"),
            ["TextFaint"] = ("#777481", "#7C727C"),
            ["Danger"] = ("#8F2938", "#B3293B"),
            ["StatusWarn"] = ("#E8A34D", "#8F5209"),
            ["StatusOk"] = ("#65CD91", "#17703B"),

            // Cor de destaque: roxo (o da Patchouli).
            ["Accent"] = ("#7A4FB0", "#7A4FB0"),
            ["AccentFg"] = ("#FFFFFF", "#FFFFFF"),
            ["AccentText"] = ("#B58CE6", "#6A3FA0"),
            ["AccentCardBg"] = ("#2D2140", "#EFE6F9"),
            ["AccentCardText"] = ("#CDBFE3", "#5E4A7A"),

            // Botão Créditos: dourado.
            ["CreditsBg"] = ("#3A3322", "#FBF1D6"),
            ["CreditsFg"] = ("#E9C46A", "#7A5A00"),
            ["CreditsActiveBg"] = ("#E9C46A", "#E3B341"),
            ["CreditsActiveFg"] = ("#1B1B24", "#2B2129")
        };

        private void SetBrush(string key, string hex)
        {
            Color color = (Color)ColorConverter.ConvertFromString(hex)!;

            Resources[key] = new SolidColorBrush(color);
        }

        // Aplica o tema (claro ou escuro) e a cor de destaque escolhidos nas configurações.
        private void ApplyTheme()
        {
            bool light = settings.LightTheme;

            foreach (var pair in ThemeColors)
                SetBrush(pair.Key, light ? pair.Value.Light : pair.Value.Dark);

        }

        private void ApplyFontPreference()
        {
            FontFamily = settings.ComicSans ? new FontFamily("Comic Sans MS") : defaultFontFamily ?? SystemFonts.MessageFontFamily;
        }

        private void ApplyDeveloperMode()
        {
            Resources["DeveloperVisibility"] = settings.DeveloperMode ? Visibility.Visible : Visibility.Collapsed;
            Resources["T020"] = Loc.T(settings.DeveloperMode
                ? "Você ainda não tem mods. Importe um em Meus Mods ou crie um em Criar Mods."
                : "Você ainda não tem mods. Importe um em Meus Mods.");
        }

        private void DeveloperModeChanged(object sender, RoutedEventArgs e)
        {
            if (applyingTheme) return;
            settings.DeveloperMode = DeveloperModeCheck.IsChecked == true;
            ApplyDeveloperMode();
            try { SaveSettings(); }
            catch (IOException ex) { MessageBox.Show(this, ex.Message, Loc.T("Configurações")); }
        }

        private void ComicSans_Changed(object sender, RoutedEventArgs e)
        {
            if (applyingTheme) return;
            settings.ComicSans = ComicSansCheck.IsChecked == true;
            ApplyFontPreference();
            try { SaveSettings(); }
            catch (IOException) { }
        }

        private void ThemeCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (applyingTheme)
                return;

            settings.LightTheme = ThemeLightCheck.IsChecked == true;

            ApplyTheme();

            try
            {
                SaveSettings();
            }
            catch
            {
                // O tema continua aplicado mesmo que não seja possível salvar a escolha.
            }
        }

        // -------------------------
        // CREATE MODS
        // -------------------------

        // Nomes das faixas, na ordem de th06_01 a th06_18. Deixe um nome vazio para
        // mostrar só "Faixa NN" naquela posição.
        private static readonly string[] TrackNames =
        {
            "Um Sonho Mais Escarlate que o Vermelho (título)",
            "Uma Alma Tão Vermelha Quanto uma Fisális (Fase 1)",
            "Aparições Espreitam a Noite (chefe da Fase 1 – Rumia)",
            "Elfa Lunar (Fase 2)",
            "Moleca Apaixonada (chefe da Fase 2 – Cirno)",
            "Casa de Chá Escarlate de Xangai ~ Chá Chinês (Fase 3)",
            "Alice de Xangai da Era Meiji 17 (chefe da Fase 3 – Hong Meiling)",
            "Voile, a Biblioteca Mágica (Fase 4)",
            "Garota Trancada ~ O Quarto Selado da Garota (chefe da Fase 4 – Patchouli Knowledge)",
            "A Empregada e o Relógio de Bolso de Sangue (Fase 5)",
            "Relógio Lunar ~ Mostrador da Lua (chefe da Fase 5 – Sakuya Izayoi)",
            "O Jovem Descendente de Țepeș (Fase final)",
            "Septeto para uma Princesa Morta (chefe final – Remilia Scarlet)",
            "O Festival Centenário das Garotas Mágicas",
            "Era Ela, U.N. Owen?",
            "O Demônio Escarlate Aparece por Fim",
            "Uma Eternidade Mais Passageira que o Escarlate",
            ""
        };

        private static string TrackLabel(int number)
        {
            string name = TrackNames[number - 1];

            return string.IsNullOrWhiteSpace(name)
                ? Loc.F("Faixa {0:00}", number)
                : $"{number:00} – {Loc.T(name)}";
        }

        private void OpenCreateMusic_Click(object sender, RoutedEventArgs e)
        {
            dialogueMusicEditor = false;
            UpdatePendingUi();
            CreateMenuPanel.Visibility = Visibility.Collapsed;
            CreateMusicPanel.Visibility = Visibility.Visible;
        }

        private void BackToCreateMenu_Click(object sender, RoutedEventArgs e)
        {
            StopAudioPreview();
            if (dialogueMusicEditor && CreateMusicPanel.Visibility == Visibility.Visible)
            {
                dialogueMusicEditor = false;
                CreateMusicPanel.Visibility = Visibility.Collapsed;
                TextEditorPanel.Visibility = Visibility.Visible;
                UpdatePendingUi();
                ShowGameText();
                return;
            }
            AttackEditorHost.Visibility = Visibility.Collapsed;
            EffectsPanel.Visibility = Visibility.Collapsed;
            TextEditorPanel.Visibility = Visibility.Collapsed;
            TexturePanel.Visibility = Visibility.Collapsed;
            CreateMusicPanel.Visibility = Visibility.Collapsed;
            CreateMenuPanel.Visibility = Visibility.Visible;
            RefreshCombinedDraft();
        }

        private void BrowseAudio_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = Loc.T("Escolher arquivo de áudio"),
                Filter = Loc.T("Áudio (*.wav;*.mp3;*.flac;*.ogg)|*.wav;*.mp3;*.flac;*.ogg|Todos os arquivos (*.*)|*.*")
            };

            if (dialog.ShowDialog() == true)
            {
                CreateAudioBox.Text = dialog.FileName;
                ResetMusicTrim();

                if (string.IsNullOrWhiteSpace(CreateNameBox.Text))
                    CreateNameBox.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
            }
        }

        private void CreateAudioBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ClearAudioButton != null)
                ClearAudioButton.IsEnabled = !string.IsNullOrWhiteSpace(CreateAudioBox.Text);
        }

        private void ClearAudio_Click(object sender, RoutedEventArgs e)
        {
            StopAudioPreview();
            CreateAudioBox.Clear();
            ResetMusicTrim();
            CreateLoopCheck.IsChecked = true;
            CreateLoopStartBox.Text = "0";
            CreateLoopEndBox.Clear();
            MusicAudioStatus.Text = "";
        }

        private static bool TryParseSeconds(string text, out double seconds)
        {
            return double.TryParse(
                text.Trim().Replace(',', '.'),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out seconds);
        }

        private static string TargetName(ModMusicTarget target) => target switch
        {
            ModMusicTarget.New => Loc.T("Novo Clássico"),
            ModMusicTarget.Both => Loc.T("Clássico e Novo Clássico"),
            _ => Loc.T("Clássico")
        };

        private static IEnumerable<string> TargetFolders(ModMusicTarget target)
        {
            if (target != ModMusicTarget.New)
                yield return "bgm2";

            if (target != ModMusicTarget.Old)
                yield return "bgm";
        }

        private void UpdatePendingUi()
        {
            dialogueTrackKeys.RemoveWhere(key => !pendingTracks.Any(item => (item.Request.TrackNumber, item.Request.Target) == key));
            var visibleTracks = IsCombinedDraft ? pendingTracks.ToArray() :
                pendingTracks.Where(item => IsDialogueTrack(item) == dialogueMusicEditor).ToArray();
            PendingTracksList.ItemsSource = visibleTracks;
            bool any = visibleTracks.Length > 0;

            PendingTracksList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            PendingEmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

            CreateModButton.IsEnabled = any;
            CreateModButton.Visibility = IsCombinedDraft || dialogueMusicEditor ? Visibility.Collapsed : Visibility.Visible;
            RefreshCombinedDraft();

            CreateModButton.Content = any
                ? Loc.F("Converter e criar mod ({0} faixa(s))", visibleTracks.Length)
                : Loc.T("Converter e criar mod");
        }

        // Lê os campos de loop da tela. Devolve false (já avisando o usuário) se houver erro.
        private bool TryReadLoopInputs(out bool setLoop, out double loopStart, out double? loopEnd)
        {
            setLoop = CreateLoopCheck.IsChecked == true;
            loopStart = 0;
            loopEnd = null;

            if (!setLoop)
                return true;

            string startText = CreateLoopStartBox.Text.Trim();
            string endText = CreateLoopEndBox.Text.Trim();

            if (startText.Length > 0 && !TryParseSeconds(startText, out loopStart))
            {
                MessageBox.Show(
                    Loc.T("O início do loop precisa ser um número de segundos (por exemplo, 12,5)."),
                    Loc.T("Criar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return false;
            }

            if (endText.Length > 0)
            {
                if (!TryParseSeconds(endText, out double parsedEnd))
                {
                    MessageBox.Show(
                        Loc.T("O fim do loop precisa ser um número de segundos (por exemplo, 95,2)."),
                        Loc.T("Criar mod"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return false;
                }

                loopEnd = parsedEnd;
            }

            return true;
        }

        // Texto de uma faixa na lista do mod que está sendo criado.
        private static string BuildPendingDisplay(ModTrackRequest request)
        {
            if (request.AlreadyEncoded && !request.SetLoop)
                return $"{TrackLabel(request.TrackNumber)}  ·  {TargetName(request.Target)}  ·  " +
                    Loc.T("Faixa existente") + (request.ExistingLoopPath == null ? "" : "  ·  " + Loc.T("loop personalizado"));
            string loopText = !request.SetLoop
                ? Loc.T("loop original")
                : request.LoopEndSeconds.HasValue
                    ? Loc.F("loop {0:0.##} s a {1:0.##} s", request.LoopStartSeconds, request.LoopEndSeconds.Value)
                    : Loc.F("loop a partir de {0:0.##} s", request.LoopStartSeconds);

            return
                $"{TrackLabel(request.TrackNumber)}  ·  {TargetName(request.Target)}  ·  " +
                $"{Path.GetFileName(request.AudioPath)}  ·  {loopText}" +
                (request.TrimEndSeconds.HasValue ? "  ·  " + Loc.F("Corte: {0} – {1}",
                    AudioWaveformView.FormatTime(request.TrimStartSeconds), AudioWaveformView.FormatTime(request.TrimEndSeconds.Value)) : "");
        }

        private void AddTrack_Click(object sender, RoutedEventArgs e)
        {
            string audioPath = CreateAudioBox.Text.Trim();

            if (audioPath.Length == 0)
            {
                MessageBox.Show(
                    Loc.T("Escolha um arquivo de áudio primeiro."),
                    Loc.T("Criar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            if (!TryReadLoopInputs(out bool setLoop, out double loopStart, out double? loopEnd))
                return;

            ModMusicTarget target = CreateTargetBox.SelectedIndex switch
            {
                1 => ModMusicTarget.New,
                2 => ModMusicTarget.Both,
                _ => ModMusicTarget.Old
            };

            int trackNumber = CreateTrackBox.SelectedIndex + 1;

            // A mesma faixa não pode aparecer duas vezes para a mesma versão da música.
            List<string> newFolders = TargetFolders(target).ToList();

            foreach (PendingTrackItem item in pendingTracks)
            {
                if (item.Request.TrackNumber == trackNumber &&
                    TargetFolders(item.Request.Target).Any(f => newFolders.Contains(f)))
                {
                    MessageBox.Show(
                        Loc.T("Esta faixa já está na lista para essa versão da música.\n\n") +
                        Loc.T("Remova a anterior antes de adicionar outra."),
                        Loc.T("Criar mod"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }
            }

            var trackRequest = new ModTrackRequest(
                trackNumber, target, audioPath, setLoop, loopStart, loopEnd,
                TrimStartSeconds: musicTrimStart, TrimEndSeconds: musicTrimEnd, Gain: musicGain, Bpm: musicBpm, BeatOffset: musicBeatOffset, SnapBeats: musicSnapBeats);

            pendingTracks.Add(new PendingTrackItem(trackRequest, BuildPendingDisplay(trackRequest)));
            if (dialogueMusicEditor) dialogueTrackKeys.Add((trackRequest.TrackNumber, trackRequest.Target));

            CreateAudioBox.Text = "";
            ResetMusicTrim();
            CreateStatusText.Text = "";

            UpdatePendingUi();
        }

        private void RemovePendingTrack_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is PendingTrackItem item)
            {
                pendingTracks.Remove(item);
                UpdatePendingUi();
            }
        }

        private async void CreateMod_Click(object sender, RoutedEventArgs e)
        {
            if (dialogueMusicEditor) { BackToCreateMenu_Click(sender, e); return; }
            var standalone = pendingTracks.Where(item => !IsDialogueTrack(item)).ToArray();
            if (standalone.Length == 0)
            {
                MessageBox.Show(
                    Loc.T("Adicione pelo menos uma faixa à lista primeiro."),
                    Loc.T("Criar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            if (string.IsNullOrWhiteSpace(CreateNameBox.Text))
            {
                MessageBox.Show(
                    Loc.T("Dê um nome ao mod."),
                    Loc.T("Criar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                return;
            }

            var request = new ModCreateRequest(
                CreateNameBox.Text,
                standalone.Select(p => p.Request).ToList(),
                string.IsNullOrWhiteSpace(CreateImageBox.Text) ? null : CreateImageBox.Text.Trim());

            textureBusy = true;
            IsEnabled = false;
            StopAudioPreview();
            CreateMusicPanel.IsEnabled = false;
            CreateProgress.Value = 0;
            CreateProgress.Visibility = Visibility.Visible;
            CreateStatusText.Text =
                Loc.F("Convertendo {0} faixa(s)... isso pode levar um tempo.", request.Tracks.Count);

            var progress = new Progress<double>(value => CreateProgress.Value = value * 100);

            try
            {
                ModCreateResult created = await Task.Run(
                    () => ModCreator.Create(request, ModsFolder, progress));

                LoadImportedMods();

                foreach (var item in standalone) pendingTracks.Remove(item);
                CreateNameBox.Text = "";
                CreateImageBox.Text = "";

                CreateStatusText.Text =
                    Loc.F("Mod criado com {0} faixa(s). ", created.TrackCount) +
                    Loc.T("Vá em Meus Mods, marque o mod e clique em Salvar.");

                MessageBox.Show(
                    Loc.F("Mod criado com sucesso: {0} faixa(s), ", created.TrackCount) +
                    Loc.F("{0:0.#} segundos de música no total.\n\n", created.TotalSeconds) +
                    Loc.T("Vá em Meus Mods, marque o mod e clique em Salvar para instalá-lo no jogo."),
                    Loc.T("Criar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                CreateStatusText.Text = Loc.T("Não foi possível criar o mod.");

                MessageBox.Show(
                    Loc.T("Não foi possível criar o mod:\n\n") + ex.Message,
                    Loc.T("Erro ao criar mod"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                CreateMusicPanel.IsEnabled = true;
                textureBusy = false;
                IsEnabled = true;
                CreateProgress.Visibility = Visibility.Collapsed;

                UpdatePendingUi();
            }
        }
    }
}






















