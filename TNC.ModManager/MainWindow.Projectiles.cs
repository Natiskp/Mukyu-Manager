using Microsoft.Win32;
using System.IO;
using System.Diagnostics;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

public partial class MainWindow
{
    private enum ImageEditorSection { Other, Projectiles, Characters, Interface, InterfaceElements }
    private ImageEditorSection imageEditorSection;
    private sealed record SpriteSheet(TextureEntry Entry, string Label, Func<int, bool>? Filter = null, bool Portrait = false,
        TextureEntry? HighEntry = null, bool Interface = false)
    {
        public override string ToString() => Label;
    }
    private sealed record ProjectileCell(int Index, BitmapSource Image, bool IsEmpty = false);
    private sealed record SpriteAnimationChoice(SpriteAnimation Animation, string Label);

    private static bool IsEmptyInterfaceCell(BitmapSource image)
    {
        // Ignore the nearly transparent pixel artifacts present in the original DDS.
        var row = new byte[checked(image.PixelWidth * 4)];
        for (int y = 0; y < image.PixelHeight; y++)
        {
            image.CopyPixels(new Int32Rect(0, y, image.PixelWidth, 1), row, row.Length, 0);
            for (int x = 3; x < row.Length; x += 4)
                if (row[x] > 4) return false;
        }
        return true;
    }

    private bool HasSpritePair(TextureEntry entry) =>
        catalog.Contains(entry) && catalog.Contains(new TextureEntry(entry.Archive, Path.GetFileNameWithoutExtension(entry.Name) + "_4k.dds"));

    private bool IsOrganizedSprite(TextureEntry entry)
    {
        string stem = Path.GetFileNameWithoutExtension(entry.Name).Replace("_4k", "");
        bool supported = entry.Archive == "th06CM.dat" &&
            (stem is "etama3" or "etama3_2" or "etama4" or "player00" or "player01" || stem.StartsWith("face", StringComparison.Ordinal)) ||
            entry.Archive == "th06ST.dat" &&
            (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^stg[1-7]enm2?$") || stem.StartsWith("face", StringComparison.Ordinal));
        return supported && HasSpritePair(new TextureEntry(entry.Archive, stem + ".dds"));
    }

    private void SelectImageEditor(ImageEditorSection section)
    {
        imageEditorSection = section; RefreshContextualHelp();
        if (OtherImagesButton != null) OtherImagesButton.IsEnabled = section != ImageEditorSection.Other;
        if (ProjectileEditorButton != null) ProjectileEditorButton.IsEnabled = section != ImageEditorSection.Projectiles;
        if (CharacterEditorButton != null) CharacterEditorButton.IsEnabled = section != ImageEditorSection.Characters;
        if (InterfaceEditorButton != null) InterfaceEditorButton.IsEnabled = section != ImageEditorSection.Interface;
    }

    private void OpenOtherImages_Click(object sender, RoutedEventArgs e) => OpenImageBrowser(false);
    private void OpenInterfacePicker_Click(object sender, RoutedEventArgs e)
    {
        if (imageEditorSection == ImageEditorSection.InterfaceElements) ReturnToInterface();
        else OpenImageBrowser(true);
    }

    private void ReturnToInterface(TextureEntry? selected = null)
    {
        OpenImageBrowser(true);
        TextureFilter.Clear();
        TextureCategory.SelectedItem = TextureCategory.Items.Cast<Category>().First(category => category.Archive == "interface:all");
        if (selected != null && InterfaceResolutionBox.SelectedIndex != 2)
            InterfaceResolutionBox.SelectedIndex = InterfaceCatalog.Parse(selected).High ? 1 : 0;
        ShowTextures(selected);
    }

    private void OpenImageBrowser(bool isInterface)
    {
        if (SpriteEditorHost == null || TextureBrowserPanel == null) return;
        reloadSpriteEditor = null;
        SpriteEditorHost.Visibility = Visibility.Collapsed;
        SpriteEditorHost.Content = null;
        bool modeChanged = browsingInterface != isInterface;
        browsingInterface = isInterface;
        TextureBrowserPanel.Visibility = Visibility.Visible;
        InterfaceLanguagePanel.Visibility = isInterface ? Visibility.Visible : Visibility.Collapsed;
        EditInterfaceElementsButton.Visibility = isInterface ? Visibility.Visible : Visibility.Collapsed;
        EditInterfaceElementsButton.IsEnabled = isInterface;
        SelectImageEditor(isInterface ? ImageEditorSection.Interface : ImageEditorSection.Other);
        if (modeChanged || TextureCategory.Items.Count == 0)
        {
            TextureFilter.Clear();
            RefreshTextureCategories(reset: true);
        }
        ShowTextures();
    }

    private SpriteSheet? InterfaceSpriteSheet(TextureEntry entry)
    {
        if (InterfaceCatalog.AnimationFileName(entry) == null) return null;
        var normal = catalog.FirstOrDefault(item => item == InterfaceCatalog.VariantEntry(entry, false));
        var high = catalog.FirstOrDefault(item => item == InterfaceCatalog.VariantEntry(entry, true));
        if (normal == null || high == null) return null;
        return new(normal, InterfaceCatalog.Label(normal), Portrait: true, HighEntry: high, Interface: true);
    }

    private void EditInterfaceElements_Click(object sender, RoutedEventArgs e)
    {
        string language = (InterfaceLanguageBox.SelectedItem as InterfaceLanguage)?.Code ?? (Loc.English ? "en" : "pt-BR");
        var available = catalog.ToHashSet();
        var sheets = catalog
            .Where(entry => !InterfaceCatalog.Parse(entry).High && InterfaceCatalog.Matches(entry, "all", language, available))
            .Select(InterfaceSpriteSheet)
            .OfType<SpriteSheet>()
            .OrderBy(sheet => sheet.Label)
            .ToList();
        if (sheets.Count == 0)
        {
            MessageBox.Show(Loc.English ? "No editable interface elements were found." : "Nenhum elemento editável da interface foi encontrado.");
            return;
        }
        var selected = (TextureList.SelectedItem as Tile)?.Entry;
        var initialSheet = selected == null ? null : sheets.FirstOrDefault(sheet => sheet.Entry == InterfaceCatalog.VariantEntry(selected, false));
        bool startHigh = initialSheet != null && selected != null ? InterfaceCatalog.Parse(selected).High : InterfaceResolutionBox.SelectedIndex == 1;
        OpenSpriteEditor(false, sheets, initialSheet, startHigh);
    }

    private void OpenProjectilePicker_Click(object sender, RoutedEventArgs e) => OpenSpriteEditor(false);
    private void OpenCharacterPicker_Click(object sender, RoutedEventArgs e) => OpenSpriteEditor(true);

    private void OpenSpriteEditor(bool characters, IReadOnlyList<SpriteSheet>? interfaceSheets = null, SpriteSheet? initialSheet = null, bool startHigh = false)
    {
        string L(string pt, string en) => Loc.English ? en : pt;
        SpriteSheet Common(string name, string label, Func<int, bool>? filter = null) =>
            new(new TextureEntry("th06CM.dat", name + ".dds"), label, filter);
        bool ReimuBody(int i) => i <= 17 || i >= 28;
        bool MarisaBody(int i) => i <= 17 || i >= 27;
        var sheets = new List<SpriteSheet>();
        bool isInterface = interfaceSheets != null;
        if (interfaceSheets != null) sheets.AddRange(interfaceSheets);
        else if (characters)
        {
            sheets.Add(Common("player00", L("Reimu — sprites de movimento", "Reimu — movement sprites"), ReimuBody));
            sheets.Add(Common("player01", L("Marisa — sprites de movimento", "Marisa — movement sprites"), MarisaBody));
            foreach (var entry in catalog.Where(e => e.Archive == "th06ST.dat" &&
                System.Text.RegularExpressions.Regex.IsMatch(e.Name, @"^stg[1-7]enm2?\.dds$")).OrderBy(e => e.Name))
            {
                string stage = entry.Name[3] == '7' ? L("Extra", "Extra") : L("Estágio ", "Stage ") + entry.Name[3];
                string part = entry.Name.Contains("enm2") ? "2" : "1";
                sheets.Add(new(entry, stage + L(" — inimigos e chefes • ", " — enemies and bosses • ") + part));
            }
            foreach (var entry in catalog.Where(e => e.Name.StartsWith("face", StringComparison.Ordinal) &&
                !e.Name.Contains("_4k", StringComparison.Ordinal)).OrderBy(e => e.Name))
            {
                string character = entry.Name[..6] switch
                {
                    "face00" => "Reimu", "face01" => "Marisa", "face03" => "Rumia", "face05" => "Cirno",
                    "face06" => "Hong Meiling", "face08" => "Patchouli", "face09" => "Sakuya",
                    "face10" => "Remilia", "face12" => "Flandre", _ => entry.Name[..6]
                };
                sheets.Add(new(entry, character + L(" — retratos ", " — portraits ") + entry.Name[6], Portrait: true));
            }
        }
        else
        {
            sheets.Add(Common("etama3", L("Projéteis inimigos — balas e chamas", "Enemy projectiles — bullets and flames"), i => i is >= 14 and <= 129));
            sheets.Add(Common("etama3", L("Coletáveis e indicadores", "Collectibles and indicators"), i => i is >= 0 and <= 13));
            sheets.Add(Common("etama3", L("Lasers — feixes principais", "Lasers — main beams"), i => i >= 146));
            sheets.Add(Common("etama3_2", L("Lasers — feixes adicionais", "Lasers — additional beams"), i => i < 16));
            sheets.Add(Common("etama3", L("Efeitos de impacto e brilho", "Impact and glow effects"), i => i is >= 130 and <= 145));
            sheets.Add(Common("etama3_2", L("Efeitos de brilho adicionais", "Additional glow effects"), i => i >= 16));
            sheets.Add(Common("etama4", L("Efeitos visuais — círculos e partículas", "Visual effects — circles and particles")));
            sheets.Add(Common("player00", L("Reimu — tiros e efeitos", "Reimu — shots and effects"), i => !ReimuBody(i)));
            sheets.Add(Common("player01", L("Marisa — tiros e efeitos", "Marisa — shots and effects"), i => !MarisaBody(i)));
        }
        sheets.RemoveAll(sheet => sheet.HighEntry == null && !HasSpritePair(sheet.Entry));
        StopTextureBrowsing();
        TextureBrowserPanel.Visibility = Visibility.Collapsed;
        SelectImageEditor(isInterface ? ImageEditorSection.InterfaceElements : characters ? ImageEditorSection.Characters : ImageEditorSection.Projectiles);
        var root = new DockPanel { Margin = new Thickness(0,4,0,8) };
        SpriteEditorHost.Content = root;
        SpriteEditorHost.Visibility = Visibility.Visible;

        var header = new StackPanel { Margin = new Thickness(0,0,0,12) };
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = isInterface ? L("Escolha a folha e o elemento da interface. Importe PNG para atualizar os dois tamanhos.", "Choose the interface sheet and element. Import PNG to update both resolutions.") : L("Escolha a folha e o sprite. Importe PNG para atualizar os dois tamanhos.", "Choose the sheet and sprite. Import PNG to update both resolutions."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,8) });
        var sheetBox = new ComboBox { ItemsSource = sheets };
        header.Children.Add(sheetBox);
        var highResolution = new CheckBox
        {
            Content = L("Prévia e exportação em alta resolução (4K)", "High-resolution preview and export (4K)"),
            Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0,8,0,0),
            IsChecked = startHigh
        };
        header.Children.Add(highResolution);
        var elementCategory = new ComboBox
        {
            Margin = new Thickness(0,8,0,0),
            Visibility = Visibility.Collapsed,
            ItemsSource = new[] {
                L("Elementos visíveis", "Visible elements"),
                L("Mostrar elementos vazios", "Show empty elements"),
                L("Todos os elementos", "All elements")
            },
            SelectedIndex = 0
        };
        header.Children.Add(elementCategory);
        var footer = new StackPanel { Margin = new Thickness(0,12,0,0) };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        footer.Children.Add(status);
        var actions = new WrapPanel { Margin = new Thickness(0,8,0,0) };
        footer.Children.Add(actions);
        Button AddButton(string label)
        {
            var button = new Button { Content = label, Padding = new Thickness(12,7,12,7), Margin = new Thickness(0,0,8,0) };
            actions.Children.Add(button);
            return button;
        }
        var export = AddButton(L("Exportar PNG", "Export PNG"));
        var exportSet = AddButton(L("Exportar conjunto de sprites", "Export sprite set"));
        var restore = AddButton(isInterface ? L("Restaurar elemento original", "Restore original element") : L("Restaurar sprite original", "Restore original sprite"));
        var whole = AddButton(L("Abrir imagem inteira", "Open full image"));
        whole.Click += (_, _) =>
        {
            if (sheetBox.SelectedItem is not SpriteSheet sheet) return;
            if (sheet.Interface)
            {
                ReturnToInterface(Entry(sheet, highResolution.IsChecked == true));
                return;
            }
            OpenImageBrowser(false);
            TextureCategory.SelectedItem = TextureCategory.Items.Cast<Category>().First(category => category.Archive == "*");
            TextureFilter.Text = Path.GetFileNameWithoutExtension(sheet.Entry.Name);
            TextureList.SelectedItem = TextureList.Items.Cast<Tile>().FirstOrDefault(tile => tile.Entry == Entry(sheet, highResolution.IsChecked == true));
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        root.Children.Add(grid);
        var list = new ListBox { Background = (Brush)FindResource("ControlBg"), Foreground = (Brush)FindResource("TextPrimary") };
        var factory = new FrameworkElementFactory(typeof(WrapPanel));
        list.ItemsPanel = new ItemsPanelTemplate(factory);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        grid.Children.Add(list);
        var preview = new StackPanel { Margin = new Thickness(14,0,0,0) };
        Grid.SetColumn(preview, 1); grid.Children.Add(preview);
        var image = new Image { Stretch = Stretch.Uniform, RenderTransformOrigin = new Point(0.5, 0.5) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var frameBox = new Grid { Width = 1, Height = 1 };
        image.HorizontalAlignment = HorizontalAlignment.Center;
        image.VerticalAlignment = VerticalAlignment.Center;
        frameBox.Children.Add(image);
        var viewbox = new Viewbox { Height = 250, Stretch = Stretch.Uniform, Child = frameBox };
        preview.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(60,60,66)), Child = viewbox });
        var details = new TextBlock { Margin = new Thickness(0,10,0,0), TextWrapping = TextWrapping.Wrap };
        preview.Children.Add(details);
        var animationLabel = new TextBlock { Text = L("Animação de sprites", "Sprite animation"), Margin = new Thickness(0,8,0,4) };
        var animationBox = new ComboBox { DisplayMemberPath = "Label", IsEnabled = false };
        var play = new Button { Content = L("Reproduzir animação", "Play animation"), IsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10,5,10,5), Margin = new Thickness(0,0,8,6) };
        preview.Children.Add(animationLabel);
        preview.Children.Add(animationBox);
        var import = new Button { Content = isInterface ? L("Substituir elemento", "Replace element") : L("Substituir sprite", "Replace sprite"),
            Padding = new Thickness(10,5,10,5), Margin = new Thickness(0,0,8,6) };
        var importSet = new Button { Content = L("Substituir conjunto de sprites", "Replace sprite set"),
            Padding = new Thickness(10,5,10,5), Margin = new Thickness(0,0,8,6) };
        var previewActions = new WrapPanel { Margin = new Thickness(0,6,0,0) };
        previewActions.Children.Add(play);
        previewActions.Children.Add(import);
        previewActions.Children.Add(importSet);
        preview.Children.Add(previewActions);
        if (isInterface)
        {
            animationLabel.Visibility = animationBox.Visibility = play.Visibility = exportSet.Visibility = importSet.Visibility = Visibility.Collapsed;
        }

        SpriteAnimation[] animations = [];
        ProjectileCell[] allCells = [];
        Int32Rect[] logicalCells = [];
        var clock = new Stopwatch();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1000d / 60) };
        SpriteAnimationFrame? displayed = null;

        void ShowCell(ProjectileCell? cell, bool mirror = false)
        {
            image.Source = cell?.Image;
            image.Width = cell?.Image.PixelWidth ?? 1;
            image.Height = cell?.Image.PixelHeight ?? 1;
            image.RenderTransform = mirror ? new ScaleTransform(-1, 1) : Transform.Identity;
        }

        void StopAnimation()
        {
            timer.Stop();
            clock.Reset();
            displayed = null;
            play.Content = L("Reproduzir animação", "Play animation");
            var selected = Selected();
            frameBox.Width = selected?.Image.PixelWidth ?? 1;
            frameBox.Height = selected?.Image.PixelHeight ?? 1;
            ShowCell(selected);
        }

        string AnimationName(SpriteAnimation animation, SpriteSheet sheet) =>
            SpriteAnimationNames.Name(sheet.Entry, animation) +
            L($" • {animation.Frames.Length} quadros", $" • {animation.Frames.Length} frames");

        bool AnimationMatchesSelection() =>
            Selected() is ProjectileCell cell && animationBox.SelectedItem is SpriteAnimationChoice choice &&
            choice.Animation.Frames.Any(frame => frame.Cell == cell.Index);

        void UpdateAnimations()
        {
            StopAnimation();
            if (!AnimationMatchesSelection())
            {
                var selected = Selected();
                animationBox.SelectedItem = selected == null ? null :
                    animationBox.Items.Cast<SpriteAnimationChoice>().FirstOrDefault(item =>
                        item.Animation.Frames.Any(frame => frame.Cell == selected.Index));
            }
            play.IsEnabled = exportSet.IsEnabled = importSet.IsEnabled = AnimationMatchesSelection();
        }

        void RenderAnimation()
        {
            if (animationBox.SelectedItem is not SpriteAnimationChoice choice) { StopAnimation(); return; }
            var frame = choice.Animation.FrameAt((int)Math.Min(int.MaxValue, clock.Elapsed.TotalSeconds * 60));
            if (frame == null) { StopAnimation(); return; }
            if (frame == displayed) return;
            displayed = frame;
            ShowCell(allCells[frame.Cell], frame.MirrorX);
        }

        timer.Tick += (_, _) => RenderAnimation();
        animationBox.SelectionChanged += (_, _) =>
        {
            StopAnimation();
            // Choosing a catalogued animation explicitly selects one of its visible frames.
            // A static sprite never inherits playback from an unrelated animation.
            if (animationBox.SelectedItem is SpriteAnimationChoice choice && !AnimationMatchesSelection())
            {
                var item = list.Items.Cast<ListBoxItem>().FirstOrDefault(row =>
                    row.Tag is ProjectileCell cell && choice.Animation.Frames.Any(frame => frame.Cell == cell.Index));
                if (item != null)
                {
                    list.SelectedItem = item;
                    list.ScrollIntoView(item);
                }
            }
            play.IsEnabled = exportSet.IsEnabled = importSet.IsEnabled = AnimationMatchesSelection();
        };
        play.Click += (_, _) =>
        {
            if (timer.IsEnabled) { StopAnimation(); return; }
            if (!AnimationMatchesSelection() || animationBox.SelectedItem is not SpriteAnimationChoice choice) return;
            frameBox.Width = choice.Animation.Frames.Max(frame => allCells[frame.Cell].Image.PixelWidth);
            frameBox.Height = choice.Animation.Frames.Max(frame => allCells[frame.Cell].Image.PixelHeight);
            clock.Restart();
            RenderAnimation();
            timer.Start();
            play.Content = L("Parar animação", "Stop animation");
        };
        root.Unloaded += (_, _) => StopAnimation();
        root.IsVisibleChanged += (_, args) => { if (args.NewValue is false) StopAnimation(); };

        ProjectileCell? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as ProjectileCell;
        bool busy = false;
        void EnableActions()
        {
            sheetBox.IsEnabled = list.IsEnabled = highResolution.IsEnabled = elementCategory.IsEnabled = !busy;
            export.IsEnabled = import.IsEnabled = !busy && Selected() != null;
            exportSet.IsEnabled = importSet.IsEnabled = !busy && AnimationMatchesSelection();
            whole.IsEnabled = !busy && sheetBox.SelectedItem is SpriteSheet;
            restore.IsEnabled = !busy && Selected() is ProjectileCell selectedCell && sheetBox.SelectedItem is SpriteSheet sheet &&
                pendingTextures.Any(p => (p.Entry == Entry(sheet) || p.Entry == Entry(sheet, true)) && (p.EditedCells == null || p.EditedCells.Contains(selectedCell.Index)));
        }
        list.SelectionChanged += (_, _) =>
        {
            var cell = Selected();
            UpdateAnimations();
            string? name = cell != null && sheetBox.SelectedItem is SpriteSheet selectedSheet ?
                selectedSheet.Interface ? InterfaceCatalog.ElementName(selectedSheet.Entry, cell.Index) : ProjectileSpriteNames.Name(selectedSheet.Entry, cell.Index) : null;
            details.Text = cell == null ? "" : $"#{cell.Index}" + (name == null ? "" : $" • {name}") + $" • PNG: {cell.Image.PixelWidth} × {cell.Image.PixelHeight}" +
                (cell.Index < logicalCells.Length ? L($" • Recorte ANM: {logicalCells[cell.Index].Width} × {logicalCells[cell.Index].Height}", $" • ANM cell: {logicalCells[cell.Index].Width} × {logicalCells[cell.Index].Height}") : "");
            EnableActions();
        };

        TextureEntry Entry(SpriteSheet sheet, bool high = false) => high ? sheet.HighEntry ?? new(sheet.Entry.Archive, Path.GetFileNameWithoutExtension(sheet.Entry.Name) + "_4k.dds") : sheet.Entry;
        void RenderCells(SpriteSheet sheet, int selected)
        {
            list.Items.Clear();
            var cells = allCells.Where(cell => (sheet.Filter == null || sheet.Filter(cell.Index)) &&
                (!sheet.Interface || elementCategory.Visibility != Visibility.Visible || elementCategory.SelectedIndex == 2 || cell.IsEmpty == (elementCategory.SelectedIndex == 1))).ToArray();
            foreach (var cell in cells)
            {
                var thumbnail = new Image { Source = cell.Image, Width = 58, Height = 48, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(thumbnail, BitmapScalingMode.NearestNeighbor);
                string? name = sheet.Interface ? InterfaceCatalog.ElementName(sheet.Entry, cell.Index) : ProjectileSpriteNames.Name(sheet.Entry, cell.Index);
                bool namedCard = sheet.Interface || ProjectileSpriteNames.IsCollectible(sheet.Entry, cell.Index);
                var card = new StackPanel { Width = namedCard ? 118 : 72 };
                card.Children.Add(thumbnail);
                card.Children.Add(new TextBlock
                {
                    Text = namedCard ? name : $"#{cell.Index}",
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                list.Items.Add(new ListBoxItem { Content = card, Tag = cell, ToolTip = name == null ? $"#{cell.Index}" : $"#{cell.Index} • {name}" });
            }
            list.SelectedIndex = Math.Max(0, Array.FindIndex(cells, cell => cell.Index == selected));
            var entry = Entry(sheet, highResolution.IsChecked == true);
            status.Text = sheet.Interface
                ? L($"{cells.Length} elementos • {entry.Name}", $"{cells.Length} elements • {entry.Name}")
                : L($"{cells.Length} sprites • {entry.Name}", $"{cells.Length} sprites • {entry.Name}");
        }

        void ElementCategoryChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!busy && sheetBox.SelectedItem is SpriteSheet sheet)
                RenderCells(sheet, Selected()?.Index ?? 0);
        }
        async Task LoadSheet(int selected = 0)
        {
            if (sheetBox.SelectedItem is not SpriteSheet sheet) return;
            busy = true; EnableActions();
            SetTextureBusy(true, L("Processando imagens…", "Processing images…"));
            StopAnimation();
            list.Items.Clear();
            animations = [];
            allCells = [];
            logicalCells = [];
            animationBox.ItemsSource = null;
            animationBox.IsEnabled = false;
            status.Text = L("Carregando sprites…", "Loading sprites…");
            try
            {
                var entry = Entry(sheet, highResolution.IsChecked == true);
                string data = ImageOriginalData(entry);
                string? draft = pendingTextures.FirstOrDefault(p => p.Entry == entry)?.Path;
                var loaded = await RunTextureWork(() =>
                {
                    var bitmap = draft == null ? TexturePreview.Extract(data, entry, 16384).Image : TexturePreview.Read(draft, 16384).Image;
                    byte[] anm = DialoguePortraitTexture.ReadAnimation(data, entry);
                    var layout = DialoguePortraitTexture.ReadLayout(anm, entry, bitmap.PixelWidth, bitmap.PixelHeight);
                    var cells = layout.Cells.Select((rect, index) =>
                    {
                        var crop = new CroppedBitmap(bitmap, rect); crop.Freeze();
                        return new ProjectileCell(index, crop, sheet.Interface && IsEmptyInterfaceCell(crop));
                    }).ToArray();
                    var logical = DialoguePortraitTexture.ReadLayout(anm, entry, BitConverter.ToInt32(anm, 12), BitConverter.ToInt32(anm, 16)).Cells;
                    return (Cells: cells, Logical: logical, Animations: sheet.Interface ? Array.Empty<SpriteAnimation>() : SpriteAnimationCatalog.Read(anm));
                });
                animations = loaded.Animations;
                allCells = loaded.Cells;
                bool hasEmptyElements = sheet.Interface && allCells.Any(cell => cell.IsEmpty);
                elementCategory.Visibility = hasEmptyElements ? Visibility.Visible : Visibility.Collapsed;
                if (!hasEmptyElements) elementCategory.SelectedIndex = 0;
                logicalCells = loaded.Logical;
                animationBox.ItemsSource = animations.Where(animation => sheet.Filter == null || animation.Frames.Any(frame => sheet.Filter(frame.Cell)))
                    .Select(animation => new SpriteAnimationChoice(animation, AnimationName(animation, sheet))).ToArray();
                animationBox.IsEnabled = animationBox.Items.Count > 0;
                animationBox.SelectedIndex = -1;
                RenderCells(sheet, selected);
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { busy = false; EnableActions(); SetTextureBusy(false); }
        }
        elementCategory.SelectionChanged += ElementCategoryChanged;
        sheetBox.SelectionChanged += async (_, _) => await LoadSheet();
        async void ResolutionChanged(object sender, RoutedEventArgs e)
        {
            var previous = (animationBox.SelectedItem as SpriteAnimationChoice)?.Animation;
            await LoadSheet(Selected()?.Index ?? 0);
            if (previous != null && animationBox.Items.Cast<SpriteAnimationChoice>().FirstOrDefault(item =>
                item.Animation.Script == previous.Script && item.Animation.Frames.SequenceEqual(previous.Frames)) is SpriteAnimationChoice matching)
                animationBox.SelectedItem = matching;
        }
        highResolution.Checked += ResolutionChanged;
        highResolution.Unchecked += ResolutionChanged;
        export.Click += (_, _) =>
        {
            if (Selected() is not ProjectileCell cell || sheetBox.SelectedItem is not SpriteSheet sheet) return;
            StopAnimation();
            if (MessageBox.Show(this, L("Exportar este sprite?", "Export this sprite?"), Loc.T("Confirmar exportação"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            var save = new SaveFileDialog { FileName = $"{Path.GetFileNameWithoutExtension(Entry(sheet, highResolution.IsChecked == true).Name)}-{cell.Index}", Filter = "PNG|*.png", DefaultExt = ".png" };
            if (save.ShowDialog(this) != true) return;
            try { TextureConversion.WritePng(cell.Image, save.FileName); status.Text = save.FileName; }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        exportSet.Click += async (_, _) =>
        {
            if (!AnimationMatchesSelection() || animationBox.SelectedItem is not SpriteAnimationChoice choice ||
                sheetBox.SelectedItem is not SpriteSheet sheet) return;
            StopAnimation();
            int count = choice.Animation.Frames.Select(frame => frame.Cell).Distinct().Count();
            if (MessageBox.Show(this,
                L($"Exportar os {count} sprites de {choice.Label} em PNGs separados?", $"Export the {count} sprites of {choice.Label} as separate PNGs?"),
                Loc.T("Confirmar exportação"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var dialog = new OpenFolderDialog { Title = L("Escolher pasta para o conjunto de sprites", "Choose a folder for the sprite set") };
            if (dialog.ShowDialog(this) != true) return;
            busy = true; EnableActions();
            SetTextureBusy(true, L("Exportando sprites…", "Exporting sprites…"));
            try
            {
                var images = allCells.Select(cell => cell.Image).ToArray();
                string folder = await RunTextureWork(() => SpriteSetExport.Export(dialog.FolderName, sheet.Entry, choice.Animation, images));
                status.Text = L($"{count} sprites exportados para {folder}", $"{count} sprites exported to {folder}");
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { busy = false; EnableActions(); SetTextureBusy(false); }
        };
        async Task ReplaceSprites(SpriteSheet sheet, int selectedIndex,
            Func<Dictionary<int, BitmapSource>> readImages, bool skipUnchanged)
        {
            var selectedAnimation = (animationBox.SelectedItem as SpriteAnimationChoice)?.Animation;
            var entries = new[] { Entry(sheet), Entry(sheet, true) };
            string data = ImageOriginalData(sheet.Entry);
            var drafts = pendingTextures.Where(p => entries.Contains(p.Entry)).ToDictionary(p => p.Entry);
            busy = true; EnableActions();
            SetTextureBusy(true, L("Processando imagens…", "Processing images…"));
            status.Text = L("Preparando substituição…", "Preparing replacement…");
            try
            {
                using var temp = new PortraitTemp();
                var currentImages = allCells.Select(cell => cell.Image).ToArray();
                bool shownHighResolution = highResolution.IsChecked == true;
                var result = await RunTextureWork(() =>
                {
                    string Source(TextureEntry entry)
                    {
                        if (drafts.TryGetValue(entry, out var draft)) return draft.Path;
                        string path = Path.Combine(temp.Path, "original-" + entry.Name);
                        if (!File.Exists(path)) TextureCatalog.Export(data, entry, path);
                        return path;
                    }

                    var images = readImages();
                    if (skipUnchanged)
                    {
                        images = images.Where(item => !SpriteSetExport.SamePixels(item.Value, currentImages[item.Key]))
                            .ToDictionary(item => item.Key, item => item.Value);
                        // A folder exported in the other resolution is also valid.
                        // Compare at its native resolution so untouched 4K sprites retain their detail.
                        if (images.Any(item => item.Value.PixelWidth != currentImages[item.Key].PixelWidth ||
                            item.Value.PixelHeight != currentImages[item.Key].PixelHeight))
                        {
                            var alternateEntry = Entry(sheet, !shownHighResolution);
                            var alternate = TexturePreview.Read(Source(alternateEntry), 16384).Image;
                            var layout = DialoguePortraitTexture.ReadLayout(data, alternateEntry, alternate.PixelWidth, alternate.PixelHeight);
                            images = images.Where(item => !SpriteSetExport.SamePixels(item.Value,
                                new CroppedBitmap(alternate, layout.Cells[item.Key]))).ToDictionary(item => item.Key, item => item.Value);
                        }
                    }
                    if (images.Count == 0) return (Count: 0, Limited: false, Replacements: Array.Empty<PendingTexture>());

                    var highEntry = Entry(sheet, true);
                    int highWidth, highHeight;
                    using (var reader = new BinaryReader(File.OpenRead(Source(highEntry))))
                    {
                        reader.BaseStream.Position = 12;
                        highHeight = reader.ReadInt32();
                        highWidth = reader.ReadInt32();
                    }
                    var highLayout = DialoguePortraitTexture.ReadLayout(data, highEntry, highWidth, highHeight);
                    bool limited = images.Any(item => item.Value.PixelWidth > highLayout.Cells[item.Key].Width ||
                        item.Value.PixelHeight > highLayout.Cells[item.Key].Height);

                    var replacements = entries.Select(entry =>
                    {
                        string source = Source(entry);
                        string output = Path.Combine(temp.Path, entry.Name);
                        if (sheet.Portrait)
                        {
                            int index = 0;
                            foreach (var (cell, image) in images)
                            {
                                string target = ++index == images.Count ? output : Path.Combine(temp.Path, $"{index}-{entry.Name}");
                                DialoguePortraitTexture.ReplaceCell(data, entry, source, image, cell, null, target);
                                source = target;
                            }
                        }
                        else ProjectileSprites.ReplaceCells(data, entry, source, images, output);
                        return new PendingTexture(entry, output)
                        {
                            EditedCells = drafts.TryGetValue(entry, out var previous) ? previous.EditedCells?.Concat(images.Keys).ToHashSet() : images.Keys.ToHashSet()
                        };
                    }).ToArray();
                    return (Count: images.Count, Limited: limited, Replacements: replacements);
                });
                if (result.Count == 0)
                {
                    status.Text = L("Os sprites da pasta já são iguais aos do rascunho.", "The folder sprites already match the draft.");
                    return;
                }

                // Both DDS files are prepared before replacing any existing draft.
                textureDraft ??= Directory.CreateTempSubdirectory("MukyuTextureDraft-");
                var folder = Directory.CreateDirectory(Path.Combine(textureDraft.FullName, Guid.NewGuid().ToString("N")));
                var staged = result.Replacements.Select(item =>
                {
                    string target = Path.Combine(folder.FullName, item.Entry.Name);
                    FileUtil.CopyAtomic(item.Path, target);
                    return item with { Path = target };
                }).ToArray();
                foreach (var item in staged)
                {
                    var previous = pendingTextures.FirstOrDefault(p => p.Entry == item.Entry);
                    if (previous != null) pendingTextures.Remove(previous);
                    pendingTextures.Add(item);
                    thumbnailCache.Remove(item.Entry);
                }
                RefreshPendingTextures();
                await LoadSheet(selectedIndex);
                if (selectedAnimation != null && animationBox.Items.Cast<SpriteAnimationChoice>().FirstOrDefault(item =>
                    item.Animation.Script == selectedAnimation.Script && item.Animation.Frames.SequenceEqual(selectedAnimation.Frames)) is SpriteAnimationChoice matching)
                    animationBox.SelectedItem = matching;
                status.Text = L($"{result.Count} sprite(s) adicionados ao rascunho do mod.", $"{result.Count} sprite(s) added to the mod draft.");
                if (result.Limited) status.Text += " " + L("Imagens maiores foram reduzidas ao limite da textura 4K original.", "Larger images were reduced to the original 4K texture limit.");
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { busy = false; EnableActions(); SetTextureBusy(false); }
        }

        import.Click += async (_, _) =>
        {
            if (Selected() is not ProjectileCell cell || sheetBox.SelectedItem is not SpriteSheet sheet) return;
            StopAnimation();
            if (MessageBox.Show(this, L("Substituir este sprite nas versões normal e 4K?", "Replace this sprite in both normal and 4K textures?"), Loc.T("Confirmar importação"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            var open = new OpenFileDialog { Filter = "PNG|*.png" };
            if (open.ShowDialog(this) != true) return;
            await ReplaceSprites(sheet, cell.Index, () =>
            {
                using var stream = File.OpenRead(open.FileName);
                var replacement = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                return new Dictionary<int, BitmapSource> { [cell.Index] = replacement };
            }, false);
        };

        importSet.Click += async (_, _) =>
        {
            if (!AnimationMatchesSelection() || animationBox.SelectedItem is not SpriteAnimationChoice choice ||
                Selected() is not ProjectileCell cell || sheetBox.SelectedItem is not SpriteSheet sheet) return;
            StopAnimation();
            var dialog = new OpenFolderDialog { Title = L("Escolher pasta do conjunto de sprites editado", "Choose the edited sprite set folder") };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var plan = SpriteSetExport.Inspect(dialog.FolderName, sheet.Entry, choice.Animation);
                int expected = choice.Animation.Frames.Select(frame => frame.Cell).Distinct().Count();
                string Summarize(IEnumerable<string> values)
                {
                    var items = values.ToArray();
                    return string.Join(", ", items.Take(15)) + (items.Length > 15 ? L($" e mais {items.Length - 15}", $" and {items.Length - 15} more") : "");
                }

                string message = L($"Importar {plan.Files.Count} de {expected} sprites para {choice.Label}, nas versões normal e 4K?",
                    $"Import {plan.Files.Count} of {expected} sprites into {choice.Label}, in both normal and 4K textures?");
                if (plan.Missing.Length > 0)
                    message += "\n\n" + L($"Faltam {plan.Missing.Length} PNGs. Estes sprites permanecerão como estão: ", $"{plan.Missing.Length} PNGs are missing. These sprites will remain unchanged: ") +
                        Summarize(plan.Missing.Select(number => $"{number}.png"));
                if (plan.Ignored.Length > 0)
                    message += "\n\n" + L($"{plan.Ignored.Length} arquivo(s) fora da sequência ou duplicados serão ignorados: ", $"{plan.Ignored.Length} extra or duplicate file(s) will be ignored: ") +
                        Summarize(plan.Ignored);
                if (plan.Files.Count == 0)
                {
                    MessageBox.Show(this, L("Nenhum PNG válido para importar.", "No valid PNGs to import.") + "\n\n" + message,
                        Loc.T("Confirmar importação"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                bool partial = plan.Missing.Length > 0 || plan.Ignored.Length > 0;
                if (MessageBox.Show(this, message, Loc.T("Confirmar importação"), MessageBoxButton.YesNo,
                    partial ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                await ReplaceSprites(sheet, cell.Index, () => SpriteSetExport.Read(plan), true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Loc.T("Confirmar importação"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        restore.Click += async (_, _) =>
        {
            if (Selected() is not ProjectileCell cell || sheetBox.SelectedItem is not SpriteSheet sheet) return;
            StopAnimation();
            var entries = new[] { Entry(sheet), Entry(sheet, true) };
            var drafts = pendingTextures.Where(p => entries.Contains(p.Entry) && (p.EditedCells == null || p.EditedCells.Contains(cell.Index))).ToArray();
            if (drafts.Length == 0) return;
            string data = ImageOriginalData(sheet.Entry);
            busy = true; EnableActions();
            SetTextureBusy(true, L("Restaurando sprite…", "Restoring sprite…"));
            try
            {
                using var temp = new PortraitTemp();
                var restored = await RunTextureWork(() =>
                {
                    return drafts.Select(item =>
                    {
                        var remainingCells = item.EditedCells?.Where(index => index != cell.Index).ToHashSet();
                        if (remainingCells is { Count: 0 }) return (item.Entry, Path: (string?)null, EditedCells: (IReadOnlySet<int>?)remainingCells);
                        string original = Path.Combine(temp.Path, "original-" + item.Entry.Name);
                        TextureCatalog.Export(data, item.Entry, original);
                        string output = Path.Combine(temp.Path, item.Entry.Name);
                        if (sheet.Portrait) DialoguePortraitTexture.RestoreCell(data, item.Entry, item.Path, original, cell.Index, output);
                        else ProjectileSprites.Restore(data, item.Entry, item.Path, original, cell.Index, output);
                        return (item.Entry, Path: FileUtil.HashFile(output) == FileUtil.HashFile(original) ? null : output, EditedCells: (IReadOnlySet<int>?)remainingCells);
                    }).ToArray();
                });
                textureDraft ??= Directory.CreateTempSubdirectory("MukyuTextureDraft-");
                var folder = Directory.CreateDirectory(Path.Combine(textureDraft.FullName, Guid.NewGuid().ToString("N")));
                // Stage both resolutions before changing the draft collection.
                var staged = restored.Select(item =>
                {
                    if (item.Path == null) return (item.Entry, Replacement: (PendingTexture?)null);
                    string target = Path.Combine(folder.FullName, item.Entry.Name);
                    FileUtil.CopyAtomic(item.Path, target);
                    return (item.Entry, Replacement: (PendingTexture?)new PendingTexture(item.Entry, target) { EditedCells = item.EditedCells });
                }).ToArray();
                foreach (var item in staged)
                {
                    var previous = pendingTextures.FirstOrDefault(p => p.Entry == item.Entry);
                    if (previous != null) pendingTextures.Remove(previous);
                    if (item.Replacement != null) pendingTextures.Add(item.Replacement);
                    thumbnailCache.Remove(item.Entry);
                }
                if (pendingTextures.Count == 0) CleanupTextureDraft();
                RefreshPendingTextures();
                await LoadSheet(cell.Index);
                status.Text = L("Sprite original restaurado.", "Original sprite restored.");
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { busy = false; EnableActions(); SetTextureBusy(false); }
        };
        reloadSpriteEditor = () => LoadSheet(Selected()?.Index ?? 0);
        EnableActions();
        if (sheets.Count > 0) sheetBox.SelectedItem = initialSheet ?? sheets[0];
    }
}
