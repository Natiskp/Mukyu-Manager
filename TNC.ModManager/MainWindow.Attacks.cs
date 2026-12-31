using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TNC.ModManager;

public partial class MainWindow
{
    private sealed record AttackGroupItem(string Key, AttackPattern[] Commands, string Label, AttackActor? Actor, AttackSpell? Spell, string[] EnemyNames, int? RootRoutine = null, bool Supplemental = false, string? SupplementalAvailability = null);
    private sealed record AttackCommandItem(AttackPattern Pattern, string Label);
    private sealed record AttackDifficulty(int Mask, string Label);
    private readonly List<AttackChange> pendingAttackChanges = [];
    private Action? refreshAttackLanguage;
    private sealed record AttackEditorState(int Stage, int Difficulty, int Player, int Shot, int Type,
        string? GroupKey, int? Offset, string? EnemyName, int? EnemyScript, string Name, string Icon, double PreviewSize, double PlaybackSpeed,
        bool ObserveShort, bool OnlySelected, bool FullSpeed,
        Dictionary<(int Stage, int Offset), (AttackPattern Baseline, double Factor)> SpeedPreviews,
        Dictionary<(int Stage, string Key), (double Factor, HashSet<int> Offsets)> AppliedGroupSpeeds);
    private AttackEditorState? restoredAttackEditorState;

    private void RefreshAttackLanguage() => refreshAttackLanguage?.Invoke();

    private void OpenAttacks_Click(object sender, RoutedEventArgs e)
    {
        string L(string pt, string en) => Loc.English ? en : pt;
        if (settings.GamePath == null)
        {
            MessageBox.Show(Loc.T("Selecione a pasta do jogo."));
            return;
        }
        if (AttackEditorHost.Content != null)
        {
            CreateMenuPanel.Visibility = Visibility.Collapsed;
            AttackEditorHost.Visibility = Visibility.Visible;
            return;
        }

        var restored = restoredAttackEditorState;
        restoredAttackEditorState = null;
        bool editorEnglish = Loc.English;
        var layout = new StackPanel();
        AttackEditorHost.Content = layout;
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var back = new Button { Content = L("Voltar", "Back"), Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(back, Dock.Right);
        back.Click += BackToCreateMenu_Click;
        heading.Children.Add(back);
        var finish = new Button { Background = (Brush)FindResource("Accent"), Foreground = (Brush)FindResource("AccentFg"), Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(finish, Dock.Right);
        heading.Children.Add(finish);
        heading.Children.Add(new TextBlock { Text = L("Editor de ataques • experimental", "Attack editor • experimental"), FontSize = 24, FontWeight = FontWeights.Bold });
        layout.Children.Add(heading);
        layout.Children.Add(new TextBlock
        {
            Text = L("Visualize os comandos de disparo com parâmetros fixos dos arquivos ECL do jogo. A prévia usa sprites e deslocamentos registrados no jogo. Os comandos que dependem de variáveis, decisões e efeitos durante a partida estão em investigação.",
                "Preview firing commands with fixed parameters from the game's ECL files. The preview uses game sprites and recorded movement commands. Runtime variables, branching and effects are still being investigated."),
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 14)
        });

        var modMetadata = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        modMetadata.Children.Add(new TextBlock { Text = L("Nome do mod", "Mod name"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var attackModName = new TextBox { Text = restored?.Name ?? "", MaxLength = 60, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6) };
        modMetadata.Children.Add(attackModName);
        var iconRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var iconBox = new TextBox { Text = restored?.Icon ?? "", IsReadOnly = true, Padding = new Thickness(8) };
        var browseIcon = new Button { Content = L("Escolher imagem do mod", "Choose mod image"), Margin = new Thickness(8, 0, 0, 0) };
        var clearIcon = new Button { Content = L("Limpar", "Clear"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(clearIcon, Dock.Right); DockPanel.SetDock(browseIcon, Dock.Right);
        iconRow.Children.Add(clearIcon); iconRow.Children.Add(browseIcon); iconRow.Children.Add(iconBox);
        browseIcon.Click += (_, _) => BrowseModImage(iconBox);
        clearIcon.Click += (_, _) => iconBox.Clear();
        modMetadata.Children.Add(iconRow);
        layout.Children.Add(modMetadata);
        var attackDraftCount = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 8) };
        layout.Children.Add(attackDraftCount);
        void RefreshAttackActions()
        {
            finish.Content = IsCombinedDraft ? L("Voltar para mod combinado", "Return to combined mod") : L("Criar mod de ataques", "Create attack mod");
            finish.IsEnabled = IsCombinedDraft || pendingAttackChanges.Count > 0;
            modMetadata.Visibility = IsCombinedDraft ? Visibility.Collapsed : Visibility.Visible;
            int count = pendingAttackChanges.Select(change => (change.Stage, change.CommandOffset)).Distinct().Count();
            attackDraftCount.Text = count + L(" comando(s) alterado(s) no mod", " modified command(s) in mod");
        }

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star), MinWidth = 220 });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 185 });
        layout.Children.Add(columns);
        StackPanel Column(int index)
        {
            var stack = new StackPanel { Margin = new Thickness(index == 0 ? 0 : 12, 0, 0, 0) };
            Grid.SetColumn(stack, index);
            columns.Children.Add(stack);
            return stack;
        }
        var left = Column(0);
        var center = Column(1);
        var right = Column(2);
        void Label(Panel parent, string text)
        {
            parent.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 5), TextWrapping = TextWrapping.Wrap });
        }
        Label(left, L("Estágio", "Stage"));
        var stages = new ComboBox { ItemsSource = Enumerable.Range(1, 7).Select(number => number == 7 ? "Extra" : L("Estágio ", "Stage ") + number).Append(L("Tutorial", "Tutorial")).ToArray() };
        left.Children.Add(stages);
        Label(left, L("Dificuldade", "Difficulty"));
        var difficulties = new ComboBox { DisplayMemberPath = "Label" };
        left.Children.Add(difficulties);
        Label(left, L("Personagem jogável", "Player character"));
        var playerChoice = new ComboBox { ItemsSource = new[] { "Reimu", "Marisa" }, SelectedIndex = restored?.Player ?? 0 };
        left.Children.Add(playerChoice);
        var shotLabel = new TextBlock { Text = L("Tipo de tiro", "Shot type"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 5), Visibility = Visibility.Collapsed };
        var shotChoice = new ComboBox { ItemsSource = new[] { L("Tiro A", "Shot A"), L("Tiro B", "Shot B") }, SelectedIndex = restored?.Shot ?? 0, Visibility = Visibility.Collapsed };
        left.Children.Add(shotLabel);
        left.Children.Add(shotChoice);
        var routeSummary = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
        left.Children.Add(routeSummary);
        Label(left, L("Tipo de ataque", "Attack type"));
        var attackType = new ComboBox { ItemsSource = new[] { L("Todos os ataques", "All attacks"), "Spell Cards", L("Ataques comuns", "Normal attacks"), L("Comandos adicionais do script", "Additional script commands") }, SelectedIndex = restored?.Type ?? 0 };
        left.Children.Add(attackType);
        Label(left, L("Inimigo", "Enemy"));
        string allEnemies = L("Todos os inimigos", "All enemies");
        var enemyFilter = new ComboBox { ItemsSource = new[] { allEnemies }, SelectedIndex = 0 };
        left.Children.Add(enemyFilter);
        Label(left, L("Ataques", "Attacks"));
        left.Children.Add(new TextBlock
        {
            Text = L("Os comandos de um mesmo ataque aparecem agrupados. Selecione um ataque para editar cada disparo.",
                "Commands from the same attack appear together. Select an attack to edit each shot."),
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 6)
        });
        var patterns = new ListBox
        {
            Height = 415, DisplayMemberPath = "Label", Background = (Brush)FindResource("ControlBg"),
            Foreground = (Brush)FindResource("TextPrimary")
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(patterns, ScrollBarVisibility.Disabled);
        left.Children.Add(patterns);

        Label(center, L("Prévia do padrão", "Pattern preview"));
        var preview = new AttackPreview { Height = 560 };
        var sizeLabel = new TextBlock { Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 4) };
        center.Children.Add(sizeLabel);
        var previewSize = new Slider { Minimum = 360, Maximum = 860, Value = restored?.PreviewSize ?? 560, TickFrequency = 20, SmallChange = 20, LargeChange = 100, IsSnapToTickEnabled = true, Margin = new Thickness(0, 0, 0, 8) };
        center.Children.Add(previewSize);
        void ResizePreview()
        {
            preview.Height = previewSize.Value;
            sizeLabel.Text = L("Tamanho da prévia", "Preview size") + $" • {previewSize.Value / 560:0.00}×";
            columns.ColumnDefinitions[1].Width = new GridLength(Math.Clamp(previewSize.Value / 300, 1.3, 3), GridUnitType.Star);
            patterns.Height = Math.Max(415, previewSize.Value);
        }
        previewSize.ValueChanged += (_, _) => ResizePreview();
        ResizePreview();
        var actors = new ComboBox { Margin = new Thickness(0, 3, 0, 6), DisplayMemberPath = "Label" };

        center.Children.Add(preview);
        var actorName = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 5, 0, 0) };
        center.Children.Add(actorName);
        var motionStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 5, 0, 0) };
        center.Children.Add(motionStatus);
        var spritePanel = new StackPanel { Visibility = Visibility.Collapsed };
        Label(spritePanel, L("Sprite de referência", "Reference sprite"));
        spritePanel.Children.Add(new TextBlock
        {
            Text = L("Este ataque não tem um inimigo identificado. Escolha apenas a imagem usada na prévia.",
                "This attack has no identified enemy. Choose only the image used in the preview."),
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 4)
        });
        spritePanel.Children.Add(actors);
        center.Children.Add(spritePanel);


        var transport = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        center.Children.Add(transport);
        Button AddButton(Panel parent, string caption)
        {
            var button = new Button { Content = caption, Margin = new Thickness(0, 0, 7, 7), Padding = new Thickness(10, 5, 10, 5) };
            parent.Children.Add(button);
            return button;
        }
        var play = AddButton(transport, L("Reproduzir / pausar", "Play / pause"));
        play.Click += (_, _) => { if (preview.Playing) preview.Pause(); else preview.Play(); };
        AddButton(transport, L("Reiniciar", "Restart")).Click += (_, _) => preview.Reset();
        var timerText = new TextBlock { Margin = new Thickness(0, 8, 0, 4), FontWeight = FontWeights.SemiBold };
        center.Children.Add(timerText);
        var timelineProgress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 9, Margin = new Thickness(0, 0, 0, 7) };
        center.Children.Add(timelineProgress);
        var observeShortAttacks = new CheckBox
        {
            Content = L("Aguardar projéteis nos ataques curtos", "Wait for projectiles in short attacks"),
            IsChecked = restored?.ObserveShort ?? true, Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 0, 0, 5)
        };
        center.Children.Add(observeShortAttacks);
        void ShowTime(double current, double total)
        {
            timerText.Text = L("Ciclo da prévia", "Preview cycle") + " • " +
                TimeSpan.FromSeconds(current).ToString(@"mm\:ss\.fff") + " / " + TimeSpan.FromSeconds(total).ToString(@"mm\:ss\.fff");
            timelineProgress.Maximum = Math.Max(.001, total);
            timelineProgress.Value = Math.Min(timelineProgress.Maximum, current);
        }
        preview.ProgressChanged += ShowTime;
        ShowTime(0, 0);
        var playbackLabel = new TextBlock { Margin = new Thickness(0, 5, 0, 4) };
        center.Children.Add(playbackLabel);
        var playbackSpeed = new Slider { Minimum = .25, Maximum = 2, Value = restored?.PlaybackSpeed ?? 1, TickFrequency = .25, IsSnapToTickEnabled = true, SmallChange = .25 };
        center.Children.Add(playbackSpeed);
        void SetPlaybackSpeed()
        {
            preview.PlaybackRate = playbackSpeed.Value;
            playbackLabel.Text = L("Velocidade da reprodução", "Playback speed") + $" • {playbackSpeed.Value:0.00}×";
        }
        playbackSpeed.ValueChanged += (_, _) => SetPlaybackSpeed();
        SetPlaybackSpeed();

        Label(right, L("Parâmetros do ataque", "Attack parameters"));
        var commandLabel = new TextBlock { Text = L("Disparo a editar", "Shot to edit"), Margin = new Thickness(0, 5, 0, 4), FontWeight = FontWeights.SemiBold };
        var commandChoice = new ComboBox { DisplayMemberPath = "Label" };
        right.Children.Add(commandLabel);
        right.Children.Add(commandChoice);
        var onlySelected = new CheckBox
        {
            Content = L("Prévia apenas do disparo selecionado", "Preview selected shot only"), IsChecked = restored?.OnlySelected ?? false,
            Foreground = (Brush)FindResource("TextPrimary"), Margin = new Thickness(0, 8, 0, 6)
        };
        right.Children.Add(onlySelected);
        var meta = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 6) };
        right.Children.Add(meta);
        var groupSpeedLabel = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 5), TextWrapping = TextWrapping.Wrap };
        right.Children.Add(groupSpeedLabel);
        var groupSpeed = new Slider { Minimum = .25, Maximum = 3, Value = 1, TickFrequency = .1, SmallChange = .1, LargeChange = .25 };
        right.Children.Add(groupSpeed);
        var applyGroupSpeed = AddButton(right, L("Aplicar velocidade ao ataque", "Apply speed to attack"));
        var groupSpeedInfo = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 0, 0, 10)
        };
        right.Children.Add(groupSpeedInfo);
        var fullSpeedPreview = new CheckBox
        {
            Content = L("Simular o multiplicador completo na prévia", "Simulate the full multiplier in the preview"),
            IsChecked = restored?.FullSpeed ?? true, Visibility = Visibility.Collapsed, Foreground = (Brush)FindResource("TextPrimary"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        right.Children.Add(fullSpeedPreview);
        bool setting = false;
        AttackPattern? selected = null;
        AttackStage? activeStage = null;
        AttackVisuals? visuals = null;
        var stagesCache = new Dictionary<int, AttackStage>();
        var drafts = new Dictionary<int, Dictionary<int, AttackPattern>>();
        var speedPreviews = restored?.SpeedPreviews ?? new Dictionary<(int Stage, int Offset), (AttackPattern Baseline, double Factor)>();
        var appliedGroupSpeeds = restored?.AppliedGroupSpeeds ?? new Dictionary<(int Stage, string Key), (double Factor, HashSet<int> Offsets)>();
        int currentStage = 1;
        bool loadingStage = false;
        bool updatingEnemyFilter = false;
        AttackPattern[] allPatterns = [];
        AttackGroupItem? selectedGroup = null;
        AttackMotionPath? selectedMotion = null;
        AttackTrace? selectedTrace = null;
        var soloTraces = new Dictionary<int, AttackTrace>();
        bool selectingGroup = false;
        Dictionary<string, Dictionary<string, string>>? spellNames = null;
        var standardDifficulties = new[]
        {
            new AttackDifficulty(1, L("Fácil", "Easy")), new AttackDifficulty(2, "Normal"),
            new AttackDifficulty(4, L("Difícil", "Hard")), new AttackDifficulty(8, L("Lunático", "Lunatic"))
        };
        void UpdateDifficultyChoices()
        {
            int previousMask = (difficulties.SelectedItem as AttackDifficulty)?.Mask ?? restored?.Difficulty ?? 2;
            AttackDifficulty[] options = currentStage switch
            {
                0 => [new(0xFF, L("Tutorial", "Tutorial"))],
                7 => [new(0x10, "Extra")],
                6 => standardDifficulties.Where(option => option.Mask != 1).ToArray(),
                _ => standardDifficulties
            };
            difficulties.ItemsSource = options;
            difficulties.SelectedItem = options.FirstOrDefault(option => option.Mask == previousMask) ??
                options.FirstOrDefault(option => option.Mask == 2) ?? options[0];
        }

        string ApplicableDifficulties(AttackPattern pattern)
        {
            if (currentStage is 0 or 7) return (difficulties.SelectedItem as AttackDifficulty)?.Label ?? "";
            return string.Join(", ", standardDifficulties.Where(option =>
                (currentStage != 6 || option.Mask != 1) && (pattern.Difficulty & option.Mask) != 0).Select(option => option.Label));
        }
        var values = new List<(Slider Slider, TextBlock Readout, string Caption, bool Integer, AttackFields Field, bool LaserOnly, bool BulletOnly)>();
        Slider AddSlider(string caption, double min, double max, double increment, AttackFields field = AttackFields.None, bool laserOnly = false, bool bulletOnly = false)
        {
            var readout = new TextBlock { Margin = new Thickness(0, 7, 0, 2), TextWrapping = TextWrapping.Wrap };
            right.Children.Add(readout);
            var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = increment, SmallChange = increment, LargeChange = increment * 10, IsSnapToTickEnabled = increment == 1 };
            right.Children.Add(slider);
            values.Add((slider, readout, caption, increment == 1, field, laserOnly, bulletOnly));
            return slider;
        }
        var count = AddSlider(L("Projéteis por camada", "Bullets per layer"), 1, 512, 1, AttackFields.Count, bulletOnly: true);
        var layers = AddSlider(L("Camadas", "Layers"), 1, 128, 1, AttackFields.Layers, bulletOnly: true);
        var speed = AddSlider(L("Velocidade inicial (unidades/quadro)", "Initial speed (units/frame)"), 0, 100, .1, AttackFields.Speed);
        var finalSpeed = AddSlider(L("Velocidade da última camada", "Last layer speed"), 0, 100, .1, AttackFields.LastSpeed, bulletOnly: true);
        var angle = AddSlider(L("Ângulo em graus", "Angle in degrees"), -6000, 6000, .1, AttackFields.Angle);
        var spacing = AddSlider(L("Espaçamento angular em graus", "Angular spacing in degrees"), -6000, 6000, .1, AttackFields.Spacing, bulletOnly: true);
        var laserLength = AddSlider(L("Comprimento do laser", "Laser length"), 1, 4096, .5, AttackFields.Length, laserOnly: true);
        var laserWidth = AddSlider(L("Largura do laser", "Laser width"), 1, 512, .5, AttackFields.Width, laserOnly: true);
        var laserWarmup = AddSlider(L("Preparação (quadros)", "Warm-up (frames)"), 0, 3600, 1, AttackFields.Warmup, laserOnly: true);
        var laserDuration = AddSlider(L("Duração do laser (quadros)", "Laser duration (frames)"), 0, 3600, 1, AttackFields.Duration, laserOnly: true);
        var laserFade = AddSlider(L("Desaparecimento (quadros)", "Fade-out (frames)"), 0, 3600, 1, AttackFields.Fade, laserOnly: true);
        var interval = AddSlider(L("Intervalo entre repetições (quadros)", "Repeat interval (frames)"), 1, 3600, 1);

        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        right.Children.Add(actions);
        var restore = AddButton(actions, L("Restaurar comando", "Restore command"));
        var export = AddButton(actions, L("Exportar ECL de teste", "Export test ECL"));
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Foreground = (Brush)FindResource("TextMuted") };
        layout.Children.Add(status);

        void RefreshValues()
        {
            foreach (var value in values)
                value.Readout.Text = value.Caption + " • " + value.Slider.Value.ToString(value.Integer ? "0" : "0.###") +
                    (selected != null && (selected.DynamicFields & value.Field) != 0 ? L(" (calculado pelo jogo)", " (calculated by game)") : "");
        }
        AttackPattern Current()
        {
            var original = selected!;
            AttackLaser? laser = original.Laser;
            if (laser != null)
                laser = laser with { Length = (float)laserLength.Value, Width = (float)laserWidth.Value,
                    Warmup = (int)laserWarmup.Value, Duration = (int)laserDuration.Value, Fade = (int)laserFade.Value };
            return AttackStage.ApplyDraft(original, original with
            {
                Count = (int)count.Value, Layers = (int)layers.Value,
                Speed = (float)speed.Value, LastSpeed = (float)finalSpeed.Value,
                Angle = (float)(angle.Value * Math.PI / 180), Spacing = (float)(spacing.Value * Math.PI / 180),
                Laser = laser
            });
        }
        AttackPattern ScaleSpeeds(AttackPattern original, double multiplier)
        {
            if (original.PreviewOnly || multiplier == 1) return original;
            float Scale(float value, float minimum) => (float)Math.Clamp(value * multiplier, minimum, 100);
            return AttackStage.ApplyDraft(original, original with {
                Speed = Scale(original.Speed, original.Laser != null ? -100 : 0),
                LastSpeed = original.Laser == null ? Scale(original.LastSpeed, 0) : original.LastSpeed
            });
        }

        void UpdateAttackChanges()
        {
            if (activeStage == null) return;
            var changes = activeStage.CreateChanges(currentStage, drafts[currentStage]);
            pendingAttackChanges.RemoveAll(change => change.Stage == currentStage);
            pendingAttackChanges.AddRange(changes);
            RefreshCombinedDraft();
            RefreshAttackActions();
        }

        bool IsRegularEnemy(AttackGroupItem? group) => group?.Spell == null && group?.Actor is { IsBoss: false };

        AttackMotionPath TraceMotion(AttackTrace trace, AttackGroupItem? group) => AttackMovementPreview.Build(
            trace.Movements, trace.Shots.Select(shot => shot.Tick).DefaultIfEmpty(0).Max(),
            observedEnd: IsRegularEnemy(group) ? trace.EndTick : null);

        bool CanLeavePreview(AttackGroupItem? group, AttackTrace? trace, AttackMotionPath? motion) =>
            trace is { Movements.Length: > 0 } && motion is { HasMovement: true } &&
            (IsRegularEnemy(group) || motion.ExplicitExit);
        void ConfigureGroupPreview()
        {
            if (selectedGroup == null || activeStage == null)
            {
                preview.Configure([], 30);
                return;
            }
            var edited = drafts[currentStage];
            var trace = selectedTrace;
            var motion = selectedMotion;
            bool solo = onlySelected.IsChecked == true && selected != null;
            if (solo && selected != null && (trace == null || !trace.Shots.Any(shot => shot.Offset == selected.Offset)))
            {
                if (!soloTraces.TryGetValue(selected.Offset, out trace))
                {
                    int mask = (difficulties.SelectedItem as AttackDifficulty)?.Mask ?? 0xFF;
                    int route = playerChoice.SelectedIndex * 2 + shotChoice.SelectedIndex;
                    for (int seed = 17; seed < 25; seed++)
                    {
                        trace = activeStage.PreviewTrace(selectedGroup.Spell?.Key, selectedGroup.Commands, mask, route,
                            selected.Routine, seed);
                        if (trace.Shots.Any(shot => shot.Offset == selected.Offset)) break;
                    }
                    if (trace != null) soloTraces[selected.Offset] = trace;
                }
                if (trace?.Movements.Length > 0)
                    motion = TraceMotion(trace, selectedGroup);
            }
            var commands = trace?.Shots ?? [];
            if (solo && selected != null)
                commands = commands.Where(shot => shot.Offset == selected.Offset).ToArray();
            if (commands.Length == 0 && solo && selected != null) commands = [selected];

            preview.Configure(commands.Select(command =>
            {
                var value = AttackStage.ApplyDraft(command, edited.GetValueOrDefault(command.Offset));
                double factor = 1;
                if (fullSpeedPreview.IsChecked == true && speedPreviews.TryGetValue((currentStage, command.Offset), out var simulation))
                {
                    var baseline = AttackStage.ApplyDraft(command, simulation.Baseline);
                    value = value with { Speed = baseline.Speed, LastSpeed = baseline.LastSpeed };
                    factor = simulation.Factor;
                }
                return new AttackPreviewShot(value, visuals?.Bullet(value), factor, visuals?.Bullet(value with { Color = value.Sprite <= 5 ? 15 : 7 }),
                    value.Sprite is 6 or 8 ? visuals?.Bullet(value with { Color = 5 }) : null, LaserGlow: visuals?.LaserGlow(value), NextColorSprite: value.Sprite <= 5 && value.Laser == null ? visuals?.Bullet(value with { Color = Math.Min(15, value.Color + 1) }) : null);
            }), selected == null ? 60 : (int)interval.Value, motion, allowWithoutShots: selectedGroup.Commands.Length > 0 || selectedGroup.Spell != null, attackEvents: trace?.Events, observeShortAttacks: observeShortAttacks.IsChecked == true,
                allowEmitterExit: CanLeavePreview(selectedGroup, trace, motion), emitterRemovalTick: trace?.RemovalTick,
                curseSeedSprite: visuals?.CurseBall(false), curseReleasedSprite: visuals?.CurseBall(true), spawnedActors: trace?.SpawnedActors);
            preview.Play();
        }

        void RefreshObservationTime()
        {
            bool playing = preview.Playing;
            ConfigureGroupPreview();
            if (!playing) preview.Pause();
        }
        observeShortAttacks.Checked += (_, _) => RefreshObservationTime();
        observeShortAttacks.Unchecked += (_, _) => RefreshObservationTime();

        void UpdatePreview()
        {
            RefreshValues();
            if (setting || selected == null) return;
            if (selected.PreviewOnly)
            {
                ConfigureGroupPreview();
                return;
            }
            var edit = Current();
            var edits = drafts[currentStage];
            var previous = AttackStage.ApplyDraft(selected, edits.GetValueOrDefault(selected.Offset));
            if (edit.Speed != previous.Speed || edit.LastSpeed != previous.LastSpeed)
                speedPreviews.Remove((currentStage, edit.Offset));
            if (edit == selected) edits.Remove(edit.Offset);
            else edits[edit.Offset] = edit;
            UpdateAttackChanges();
            RefreshGroupSpeed();
            ConfigureGroupPreview();
            export.IsEnabled = edits.Count > 0;
        }
        foreach (var value in values) value.Slider.ValueChanged += (_, _) => UpdatePreview();

        string GroupSpeedKey(AttackGroupItem group) => group.Key + ":" + string.Join(",", group.Commands.Select(command => command.Offset).Distinct().Order());
        double AppliedGroupSpeed() => selectedGroup != null && appliedGroupSpeeds.TryGetValue((currentStage, GroupSpeedKey(selectedGroup)), out var applied) ? applied.Factor : 1;
        double PendingGroupRatio() => groupSpeed.Value / AppliedGroupSpeed();

        AttackPattern GroupSpeedEdit(AttackPattern current, double ratio)
        {
            if (speedPreviews.TryGetValue((currentStage, current.Offset), out var saved))
            {
                var baseline = current with { Speed = saved.Baseline.Speed, LastSpeed = saved.Baseline.LastSpeed };
                return ScaleSpeeds(baseline, saved.Factor * ratio);
            }
            return ScaleSpeeds(current, ratio);
        }

        void RefreshGroupSpeed()
        {
            groupSpeedLabel.Text = L("Velocidade geral dos projéteis", "Overall projectile speed") + $" • {groupSpeed.Value:0.00}×";
            double ratio = PendingGroupRatio();
            preview.ProjectileSpeedMultiplier = ratio;
            var commands = selectedGroup?.Commands.DistinctBy(command => command.Offset).ToArray() ?? [];
            int editable = commands.Count(command =>
            {
                var current = AttackStage.ApplyDraft(command, drafts[currentStage].GetValueOrDefault(command.Offset));
                return GroupSpeedEdit(current, ratio) != current;
            });
            int protectedCount = commands.Count(command => command.PreviewOnly || (command.DynamicFields & AttackFields.Speed) != 0 ||
                command.Laser == null && command.Layers > 1 && (command.DynamicFields & AttackFields.LastSpeed) != 0);
            applyGroupSpeed.IsEnabled = ratio != 1 && editable > 0;
            var appliedFactors = commands.Where(command => speedPreviews.ContainsKey((currentStage, command.Offset)))
                .Select(command => speedPreviews[(currentStage, command.Offset)].Factor).Distinct().ToArray();
            fullSpeedPreview.Visibility = appliedFactors.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            groupSpeedInfo.Text = L("Ajuste em tempo real na prévia. Clique em Aplicar velocidade para salvar os parâmetros editáveis no mod.",
                "Live preview adjustment. Click Apply speed to save editable parameters to the mod.");
            if (protectedCount > 0)
                groupSpeedInfo.Text += Environment.NewLine + protectedCount + L(" comando(s) com velocidades protegidas ou especiais: o ajuste desses valores é somente visual.",
                    " command(s) with protected or special speeds: adjustment of those values is preview-only.");
            if (appliedFactors.Length > 0)
            {
                string factors = string.Join(", ", appliedFactors.Select(value => $"{value:0.00}×"));
                groupSpeedInfo.Text += Environment.NewLine + (fullSpeedPreview.IsChecked == true
                    ? L("Simulação mantida: ", "Retained simulation: ") + factors + L(". Inclui efeitos e velocidades que podem diferir do mod salvo.", ". Includes effects and speeds that may differ from the saved mod.")
                    : L("Prévia dos parâmetros salvos no mod.", "Preview of the parameters saved to the mod."));
            }
            if (ratio != 1)
                groupSpeedInfo.Text += Environment.NewLine + editable + L(" comando(s) podem ser alterados com este multiplicador.",
                    " command(s) can be changed with this multiplier.");
        }
        groupSpeed.ValueChanged += (_, _) => RefreshGroupSpeed();
        void RefreshSpeedPreviewMode()
        {
            RefreshGroupSpeed();
            if (!setting) ConfigureGroupPreview();
        }
        fullSpeedPreview.Checked += (_, _) => RefreshSpeedPreviewMode();
        fullSpeedPreview.Unchecked += (_, _) => RefreshSpeedPreviewMode();
        RefreshGroupSpeed();
        applyGroupSpeed.Click += (_, _) =>
        {
            if (selectedGroup == null || activeStage == null) return;
            var edits = drafts[currentStage];
            int changed = 0;
            double multiplier = PendingGroupRatio();
            foreach (var original in selectedGroup.Commands.DistinctBy(command => command.Offset))
            {
                var previous = AttackStage.ApplyDraft(original, edits.GetValueOrDefault(original.Offset));
                var key = (currentStage, original.Offset);
                var updated = GroupSpeedEdit(previous, multiplier);
                var simulation = speedPreviews.TryGetValue(key, out var saved)
                    ? saved : (Baseline: previous, Factor: 1d);
                speedPreviews[key] = (simulation.Baseline, simulation.Factor * multiplier);
                if (updated == previous) continue;
                if (updated == original) edits.Remove(original.Offset);
                else edits[original.Offset] = updated;
                changed++;
            }
            setting = true;
            appliedGroupSpeeds[(currentStage, GroupSpeedKey(selectedGroup))] = (groupSpeed.Value, selectedGroup.Commands.Select(command => command.Offset).ToHashSet());
            RefreshGroupSpeed();
            fullSpeedPreview.IsChecked = true;
            setting = false;
            UpdateAttackChanges();
            SelectPattern(selected);
            status.Text = changed + L(" comandos de disparo tiveram a velocidade alterada.", " firing commands had their speed changed.");
        };

        void RefreshSprites()
        {
            var actor = actors.SelectedItem as AttackActor;
            preview.SetSprites(actor?.Animation, visuals?.Players.ElementAtOrDefault(playerChoice.SelectedIndex));
        }
        actors.SelectionChanged += (_, _) => RefreshSprites();


        void SelectPattern(AttackPattern? original)
        {
            selected = original;
            setting = true;
            right.IsEnabled = original != null;
            play.IsEnabled = selectedGroup != null;
            if (original == null)
            {
                spritePanel.Visibility = selectedGroup != null && selectedGroup.Actor == null ? Visibility.Visible : Visibility.Collapsed;
                actors.SelectedItem = selectedGroup?.Actor ?? (selectedGroup != null ? visuals?.Actors.FirstOrDefault(actor => actor.Animation.HasVisible) : null);
                actorName.Text = selectedGroup?.Spell != null
                    ? L("Spell Card catalogada. Os disparos deste ataque ainda precisam de interpretação para serem editáveis.",
                        "Spell Card catalogued. Its firing commands still need interpretation before editing is available.")
                    : "";
                meta.Text = "";
                RefreshSprites();
                setting = false;
                ConfigureGroupPreview();
                return;
            }
            var edit = AttackStage.ApplyDraft(original, drafts[currentStage].GetValueOrDefault(original.Offset));
            int mask = (difficulties.SelectedItem as AttackDifficulty)?.Mask ?? 0xFF;
            var identified = visuals != null && activeStage != null ? visuals.Identify(original, activeStage, mask) : null;
            identified = selectedGroup?.Actor ?? identified;
            spritePanel.Visibility = identified == null ? Visibility.Visible : Visibility.Collapsed;
            actors.SelectedItem = identified ?? visuals?.Actors.FirstOrDefault(actor => actor.Animation.HasVisible);
            actorName.Text = identified == null
                ? L("Inimigo não identificado automaticamente. A prévia usa uma imagem de referência.", "Enemy not identified automatically. Preview uses a reference image.")
                : L("Inimigo do ataque: ", "Attack enemy: ") + identified.Name;
            RefreshSprites();
            meta.Text = original.DisplayName + $" • ECL {original.Offset:X}" +
                Environment.NewLine + L("Dificuldades deste comando: ", "Command difficulties: ") + ApplicableDifficulties(original);
            int occurrences = selectedTrace?.Shots.Count(shot => shot.Offset == original.Offset) ?? 0;
            if (occurrences > 1)
                meta.Text += Environment.NewLine + L("Repetições na amostra do script: ", "Occurrences in script sample: ") + occurrences;
            if (original.DynamicFields != AttackFields.None)
                meta.Text += Environment.NewLine + L("Prévia de valores calculados pelo script; os campos variáveis ficam protegidos.", "Preview of script-calculated values; variable fields are protected.");
            if (original.Approximate)
                meta.Text += Environment.NewLine + L("Alguns valores exibidos são estimativas.", "Some displayed values are estimates.");
            if (original.PreviewOnly)
                meta.Text += Environment.NewLine + L("Emissão especial do motor: visualização ilustrativa, sem edição ou exportação do comando.", "Special engine emission: illustrative preview, without command editing or export.");
            restore.IsEnabled = !original.PreviewOnly;
            bool isLaser = edit.Laser != null;
            speed.Minimum = isLaser ? -100 : 0;
            foreach (var value in values)
            {
                bool visible = (!value.LaserOnly || isLaser) && (!value.BulletOnly || !isLaser);
                value.Slider.Visibility = value.Readout.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                value.Slider.IsEnabled = value.Field == AttackFields.None || !original.PreviewOnly && (original.DynamicFields & value.Field) == 0;
            }
            count.Value = edit.Count;
            layers.Value = edit.Layers;
            speed.Value = edit.Speed;
            finalSpeed.Value = edit.LastSpeed;
            angle.Value = edit.Angle * 180 / Math.PI;
            spacing.Value = edit.Spacing * 180 / Math.PI;
            if (edit.Laser is AttackLaser laser)
            {
                laserLength.Value = laser.Length;
                laserWidth.Value = laser.Width;
                laserWarmup.Value = laser.Warmup;
                laserDuration.Value = laser.Duration;
                laserFade.Value = laser.Fade;
            }
            interval.Value = edit.Interval > 0 ? edit.Interval : 30;
            RefreshValues();
            setting = false;
            RefreshGroupSpeed();
            ConfigureGroupPreview();
            export.IsEnabled = drafts[currentStage].Count > 0;
        }
        void SelectGroup(AttackGroupItem? group, int? preferredOffset = null)
        {
            selectedGroup = group;
            setting = true;
            groupSpeed.Value = AppliedGroupSpeed();
            setting = false;
            RefreshGroupSpeed();
            int mask = (difficulties.SelectedItem as AttackDifficulty)?.Mask ?? 0xFF;
            soloTraces.Clear();
            selectedTrace = group == null || activeStage == null ? null : activeStage.PreviewTrace(group.Spell?.Key,
                group.Commands, mask, playerChoice.SelectedIndex * 2 + shotChoice.SelectedIndex, group.RootRoutine);
            if (selectedTrace is { Shots.Length: 0 } && group?.Commands.Length > 0 && activeStage != null)
            {
                int playerRoute = playerChoice.SelectedIndex * 2 + shotChoice.SelectedIndex;
                for (int seed = 18; seed <= 20 && selectedTrace.Shots.Length == 0; seed++)
                {
                    var attempt = activeStage.PreviewTrace(group.Spell?.Key, group.Commands, mask, playerRoute, group.RootRoutine, seed);
                    if (attempt.Shots.Length > 0) selectedTrace = attempt;
                }
            }
            selectedMotion = selectedTrace?.Movements.Length > 0
                ? TraceMotion(selectedTrace, group)
                : group == null || activeStage == null ? null : activeStage.Motion(group.Spell?.Key, group.Commands, mask);
            motionStatus.Text = selectedMotion?.HasMovement == true
                ? (CanLeavePreview(group, selectedTrace, selectedMotion)
                    ? L("Movimento baseado no script, incluindo saídas da área de jogo.", "Script-based movement, including exits from the playfield.")
                    : L("Movimento baseado nos comandos do jogo, limitado à área visível da prévia.", "Movement based on game commands, limited to the visible preview area.")) +
                    (selectedMotion.Partial ? L(" Parte do movimento depende de valores em tempo real.", " Part of the movement depends on runtime values.") : "")
                : selectedMotion?.HasCommands == true
                    ? L("Posição registrada no script; deslocamentos ainda não interpretados.", "Scripted position; movement not yet interpreted.")
                    : L("Nenhum deslocamento identificado neste conjunto.", "No movement identified in this group.");
            if (selectedTrace?.Shots.Length > 0)
                motionStatus.Text += Environment.NewLine + L("Sequência simulada do ECL: ", "Simulated ECL sequence: ") +
                    selectedTrace.Shots.Length + L(" emissões.", " emissions.");
            if (selectedTrace is { Shots.Length: 0 } && group?.Commands.Length > 0)
                motionStatus.Text += Environment.NewLine + L("Nenhuma emissão foi reconstruída nesta amostra. Use a prévia do disparo selecionado para conferir o comando isolado.", "No emissions were reconstructed in this sample. Use the selected shot preview to inspect the isolated command.");
            if (selectedTrace?.Limited == true)
                motionStatus.Text += L(" Prévia limitada a uma amostra do ataque.", " Preview limited to an attack sample.");
            if (selectedTrace?.Uninterpreted is { Length: > 0 } limitations)
                motionStatus.Text += Environment.NewLine + L("Comandos ainda parcialmente interpretados: ", "Commands still partially interpreted: ") + string.Join(", ", limitations.Select(code => code switch
                {
                    "dynamic comparison" => L("decisão em tempo real", "runtime decision"),
                    "131" => L("ajuste pelo desempenho (rank)", "performance-based rank adjustment"),
                    "123" => L("adiantamento do script", "script time adjustment"),
                    "130" => L("fluxo especial do script", "special script control flow"),
                    _ => L("função especial ", "special function ") + code
                }).Distinct());
            if (group?.Supplemental == true)
                motionStatus.Text += Environment.NewLine + L("Comando registrado no arquivo do jogo, sem vínculo confirmado com um ataque ativo nesta dificuldade ou rota.", "Command recorded in the game file, without a confirmed link to an active attack on this difficulty or route.");
            if (group?.SupplementalAvailability is string availability)
                motionStatus.Text += Environment.NewLine + availability;
            if (group == null) motionStatus.Text = "";
            selectingGroup = true;
            var emittedOffsets = selectedTrace?.Shots.Select(shot => shot.Offset).ToHashSet() ?? [];
            commandChoice.ItemsSource = group?.Commands.Select((command, index) =>
                new AttackCommandItem(command, L("Disparo", "Shot") + $" {index + 1:00} • {command.Tick / 60d:0.00}s • " + command.DisplayName +
                    (emittedOffsets.Contains(command.Offset) ? "" : L(" • fora desta amostra", " • outside this sample")))).ToArray();
            var choices = commandChoice.Items.Cast<AttackCommandItem>();
            string enemy = enemyFilter.SelectedItem as string ?? allEnemies;
            bool MatchEnemy(AttackCommandItem choice) =>
                enemy == allEnemies || group?.Spell != null || activeStage == null || visuals == null ||
                visuals.Identify(choice.Pattern, activeStage, mask)?.Name == enemy;
            commandChoice.SelectedItem = choices.FirstOrDefault(choice => choice.Pattern.Offset == preferredOffset && MatchEnemy(choice)) ??
                choices.FirstOrDefault(choice => emittedOffsets.Contains(choice.Pattern.Offset) && MatchEnemy(choice)) ??
                choices.FirstOrDefault(MatchEnemy) ?? choices.FirstOrDefault();
            bool multiple = group?.Commands.Length > 1;
            commandLabel.Visibility = commandChoice.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
            onlySelected.Visibility = multiple || group?.Commands.Length > 0 && selectedTrace?.Shots.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!multiple) onlySelected.IsChecked = false;
            selectingGroup = false;
            SelectPattern((commandChoice.SelectedItem as AttackCommandItem)?.Pattern);
        }
        patterns.SelectionChanged += (_, _) =>
        {
            if (!selectingGroup) SelectGroup(patterns.SelectedItem as AttackGroupItem);
        };
        commandChoice.SelectionChanged += (_, _) =>
        {
            if (!selectingGroup) SelectPattern((commandChoice.SelectedItem as AttackCommandItem)?.Pattern);
        };
        onlySelected.Checked += (_, _) => { if (!selectingGroup) ConfigureGroupPreview(); };
        onlySelected.Unchecked += (_, _) => { if (!selectingGroup) ConfigureGroupPreview(); };
        restore.Click += (_, _) =>
        {
            if (selected == null || selectedGroup == null) return;
            var edits = drafts[currentStage];
            var restoredOffsets = new HashSet<int>();
            foreach (var original in selectedGroup.Commands.DistinctBy(command => command.Offset))
            {
                if (!speedPreviews.Remove((currentStage, original.Offset), out var simulation)) continue;
                var current = AttackStage.ApplyDraft(original, edits.GetValueOrDefault(original.Offset));
                var restored = AttackStage.ApplyDraft(original, current with
                {
                    Speed = simulation.Baseline.Speed,
                    LastSpeed = simulation.Baseline.LastSpeed
                });
                if (restored == original) edits.Remove(original.Offset);
                else edits[original.Offset] = restored;
                restoredOffsets.Add(original.Offset);
            }
            edits.Remove(selected.Offset);
            speedPreviews.Remove((currentStage, selected.Offset));
            restoredOffsets.Add(selected.Offset);
            foreach (var entry in appliedGroupSpeeds.Where(entry => entry.Key.Stage == currentStage &&
                (entry.Key.Key == GroupSpeedKey(selectedGroup) || entry.Value.Offsets.Overlaps(restoredOffsets))).ToArray())
                appliedGroupSpeeds.Remove(entry.Key);
            setting = true;
            groupSpeed.Value = 1;
            setting = false;
            RefreshGroupSpeed();
            UpdateAttackChanges();
            SelectPattern(selected);
            status.Text = L("Comando restaurado e velocidade geral do ataque redefinida para 1×.",
                "Command restored and overall attack speed reset to 1×.");
        };
        export.Click += (_, _) =>
        {
            if (activeStage == null || drafts[currentStage].Count == 0) return;
            if (MessageBox.Show(this, L("Exportar um arquivo ECL de teste com as alterações deste estágio?", "Export a test ECL with this stage's changes?"),
                Loc.T("Confirmar exportação"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            string fileName = currentStage == 0 ? "ecltutorial.ecl" : $"ecldata{currentStage}.ecl";
            var dialog = new SaveFileDialog { FileName = fileName, Filter = "ECL (*.ecl)|*.ecl", DefaultExt = ".ecl" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllBytes(dialog.FileName, activeStage.CreateDraft(drafts[currentStage]));
                status.Text = L("ECL de teste exportado.", "Test ECL exported.");
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };

        string SpellName(string key) => spellNames != null && spellNames.TryGetValue(key, out var translations)
            ? translations.GetValueOrDefault(Loc.English ? "en" : "pt-BR") ?? key : key;

        void FilterDifficulty()
        {
            if (loadingStage || activeStage == null || difficulties.SelectedItem is not AttackDifficulty difficulty) return;
            int? offset = selected?.Offset ?? restored?.Offset;
            string? groupKey = selectedGroup?.Key ?? restored?.GroupKey;
            var matches = allPatterns.Where(pattern =>
                (currentStage == 0 || (pattern.Difficulty & difficulty.Mask) != 0) &&
                (activeStage.Routes == null || activeStage.Routes.Matches(pattern.Routine, difficulty.Mask, playerChoice.SelectedIndex, shotChoice.SelectedIndex)))
                .Select(pattern => activeStage.ResolvePattern(pattern, difficulty.Mask)).ToArray();
            var catalogue = activeStage.SpellCatalog(difficulty.Mask, playerChoice.SelectedIndex, shotChoice.SelectedIndex);
            var claimed = new HashSet<int>();
            var groups = new List<AttackGroupItem>();
            foreach (var spell in catalogue)
            {
                var routines = activeStage.SpellRoutines(spell.Key, difficulty.Mask);
                var commands = matches.Where(pattern => routines.Contains(pattern.Routine) ||
                    activeStage.SpellKey(pattern.Routine, difficulty.Mask) == spell.Key)
                    .OrderBy(pattern => pattern.Tick).ThenBy(pattern => pattern.Offset).ToArray();
                foreach (var pattern in commands) claimed.Add(pattern.Offset);
                var actor = visuals?.ActorForSpell(spell) ?? commands.Select(pattern => visuals?.Identify(pattern, activeStage, difficulty.Mask))
                    .OfType<AttackActor>().FirstOrDefault();
                string name = actor?.Name ?? L("Spell Card", "Spell Card");
                string details = commands.Length > 0 ? commands.Length + L(" comando(s)", " command(s)") :
                    L(" • disparos especiais ainda não interpretados", " • special firing commands not interpreted yet");
                groups.Add(new AttackGroupItem("spell:" + spell.Key, commands,
                    name + " • " + SpellName(spell.Key) + " • " + details.TrimStart(' ', '•'), actor, spell, [actor?.Name ?? L("Inimigo a identificar", "Enemy to identify")]));
            }
            var common = matches.Where(pattern => !claimed.Contains(pattern.Offset) && !activeStage.IsSpellOnlyRoutine(pattern.Routine)).ToArray();
            foreach (var group in activeStage.CommonAttackContexts(common, matches, difficulty.Mask))
            {
                var commands = group.Commands;
                var candidates = commands.Select(pattern => visuals?.Identify(pattern, activeStage, difficulty.Mask)).OfType<AttackActor>().ToArray();
                var rootActor = visuals?.ActorForRoutine(activeStage, group.Root, difficulty.Mask);
                var actor = rootActor ?? candidates.FirstOrDefault();
                string[] enemyNames = rootActor != null ? [rootActor.Name] : candidates.Select(item => item.Name).Distinct().ToArray();
                if (enemyNames.Length == 0) enemyNames = [L("Inimigo a identificar", "Enemy to identify")];
                string name = rootActor == null && candidates.Select(item => item.Name).Distinct().Count() > 1
                    ? L("Inimigos variados", "Multiple enemies") : actor?.Name ?? L("Inimigo a identificar", "Enemy to identify");
                if (activeStage.IsInactiveTransition(group, difficulty.Mask))
                {
                    groups.Add(new AttackGroupItem("attack:" + group.Key, commands,
                        name + " • " + L("Transição sem disparo", "Transition without firing") + $" {group.Key + 1:00}",
                        actor, null, enemyNames, group.Root, Supplemental: true,
                        SupplementalAvailability: L("O script configura o disparo, mas inicia a próxima Spell Card no mesmo quadro, antes de disparar.",
                            "The script configures the shot but starts the next Spell Card on the same frame, before it is fired.")));
                    continue;
                }
                groups.Add(new AttackGroupItem("attack:" + group.Key, commands, name + " • " + L("Ataque", "Attack") +
                    $" {group.Key + 1:00} • " + commands.Length + L(" comando(s)", " command(s)"), actor, null, enemyNames, group.Root));
            }
            // Some commands carry a difficulty mask even when their owning spell is unavailable
            // on that route. Expose those records separately so every applicable command is editable.
            var represented = groups.SelectMany(group => group.Commands).Select(pattern => pattern.Offset).ToHashSet();
            foreach (var extra in matches.Where(pattern => !represented.Contains(pattern.Offset)).GroupBy(pattern => pattern.Routine))
            {
                var commands = extra.OrderBy(pattern => pattern.Tick).ThenBy(pattern => pattern.Offset).ToArray();
                var owners = activeStage.Spells.Where(spell => activeStage.SpellRoutines(spell.Key, spell.Difficulty).Contains(extra.Key))
                    .DistinctBy(spell => spell.Key).ToArray();
                var owner = owners.Length == 1 ? owners[0] : null;
                var actor = owner != null ? visuals?.ActorForSpell(owner) : visuals?.ActorForRoutine(activeStage, extra.Key, difficulty.Mask);
                actor ??= commands.Select(pattern => visuals?.Identify(pattern, activeStage, difficulty.Mask)).OfType<AttackActor>().FirstOrDefault();
                string name = actor?.Name ?? L("Inimigo a identificar", "Enemy to identify");
                string title = owner != null ? SpellName(owner.Key) : L("Rotina", "Routine") + $" {extra.Key + 1:00}";
                string? availability = owner != null && !catalogue.Any(spell => spell.Key == owner.Key)
                    ? L("Spell Card indisponível nesta dificuldade ou rota. Dificuldades registradas: ",
                        "Spell Card unavailable on this difficulty or route. Registered difficulties: ") +
                        string.Join(", ", standardDifficulties.Where(option => activeStage.Spells.Any(spell =>
                            spell.Key == owner.Key && (spell.Difficulty & option.Mask) != 0)).Select(option => option.Label))
                    : null;
                int root = owner == null ? extra.Key : activeStage.SpellEntryRoutine(owner, difficulty.Mask);
                groups.Add(new AttackGroupItem("extra:" + extra.Key, commands,
                    name + " • " + title + " • " + L("Comandos adicionais", "Additional commands"),
                    actor, null, [name], root, Supplemental: true, SupplementalAvailability: availability));
            }
            var typeGroups = groups.Where(group => attackType.SelectedIndex switch
            {
                1 => group.Spell != null,
                2 => group.Spell == null && !group.Supplemental,
                3 => group.Supplemental,
                _ => group.SupplementalAvailability == null
            }).OrderBy(group => group.Supplemental ? 2 : group.Spell == null ? 0 : 1).ThenBy(group => group.Spell?.Id ?? group.Commands[0].Routine).ToArray();
            string preferredEnemy = enemyFilter.SelectedItem as string ?? allEnemies;
            if (restored?.EnemyName is string savedEnemy)
            {
                preferredEnemy = restored.EnemyScript is int script
                    ? visuals?.Actors.FirstOrDefault(actor => actor.Script == script)?.Name ?? savedEnemy
                    : savedEnemy;
                if (preferredEnemy == "Inimigo a identificar" || preferredEnemy == "Enemy to identify")
                    preferredEnemy = L("Inimigo a identificar", "Enemy to identify");
            }
            string[] availableEnemies = typeGroups.SelectMany(group => group.EnemyNames).Distinct().OrderBy(name => name)
                .Prepend(allEnemies).ToArray();
            updatingEnemyFilter = true;
            enemyFilter.ItemsSource = availableEnemies;
            enemyFilter.SelectedItem = availableEnemies.Contains(preferredEnemy) ? preferredEnemy : allEnemies;
            updatingEnemyFilter = false;
            string chosenEnemy = (string)enemyFilter.SelectedItem;
            var visibleGroups = typeGroups.Where(group => chosenEnemy == allEnemies || group.EnemyNames.Contains(chosenEnemy)).ToArray();
            selectingGroup = true;
            patterns.ItemsSource = visibleGroups;
            patterns.SelectedItem = visibleGroups.FirstOrDefault(group => group.Key == groupKey || group.Commands.Any(pattern => pattern.Offset == offset)) ?? visibleGroups.FirstOrDefault();
            selectingGroup = false;
            SelectGroup(patterns.SelectedItem as AttackGroupItem, offset);
            restored = null;
            int unavailable = groups.Count(group => group.Spell != null && group.Commands.Length == 0);
            routeSummary.Visibility = catalogue.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            routeSummary.Text = catalogue.Length + L(" Spell Cards nesta rota • ", " Spell Cards in this route • ") +
                unavailable + L(" sem edição de disparos", " without firing edits");
            status.Text = visibleGroups.Length + L(" ataque(s) • ", " attack(s) • ") +
                L("Prévia experimental: deslocamentos e disparos interpretados do ECL; as variáveis e ramificações em tempo real podem produzir diferenças.",
                    "Experimental preview: movement and firing commands interpreted from ECL; runtime variables and branches may produce differences.");
        }
        attackType.SelectionChanged += (_, _) => FilterDifficulty();
        enemyFilter.SelectionChanged += (_, _) => { if (!updatingEnemyFilter) FilterDifficulty(); };
        difficulties.SelectionChanged += (_, _) => FilterDifficulty();
        playerChoice.SelectionChanged += (_, _) =>
        {
            RefreshSprites();
            if (activeStage != null) FilterDifficulty();
        };
        shotChoice.SelectionChanged += (_, _) => FilterDifficulty();

        async Task LoadStage()
        {
            if (stages.SelectedIndex < 0) return;
            currentStage = stages.SelectedIndex == 7 ? 0 : stages.SelectedIndex + 1;
            loadingStage = true;
            stages.IsEnabled = patterns.IsEnabled = difficulties.IsEnabled = enemyFilter.IsEnabled = false;
            allPatterns = [];
            enemyFilter.ItemsSource = new[] { allEnemies };
            enemyFilter.SelectedIndex = 0;
            shotLabel.Visibility = shotChoice.Visibility = routeSummary.Visibility = Visibility.Collapsed;
            UpdateDifficultyChoices();
            patterns.ItemsSource = null;
            SelectGroup(null);
            status.Text = L("Lendo os comandos de disparo…", "Reading firing commands…");
            try
            {
                if (!stagesCache.TryGetValue(currentStage, out var loaded))
                {
                    int number = currentStage;
                    string data = TextureData;
                    loaded = await RunTextureWork(() => AttackStage.Load(GameText.OriginalArchiveDirectory(data, AppDataFolder, "th06ST.dat"), number));
                    if (!ReferenceEquals(AttackEditorHost.Content, layout)) return;
                    stagesCache[number] = loaded;
                    drafts[number] = loaded.LoadChanges(number, pendingAttackChanges.Where(change => change.Stage == number).ToArray());
                }
                activeStage = loaded;
                if (loaded.Routes != null)
                    shotLabel.Visibility = shotChoice.Visibility = Visibility.Visible;
                if (spellNames == null)
                {
                    try
                    {
                        string data = TextureData;
                        spellNames = await RunTextureWork(() => GameText.ReadOriginalArchive(data, AppDataFolder));
                    }
                    catch (IOException) { }
                }
                string textureData = TextureData;
                int visualStage = currentStage;
                var oldVisuals = visuals;
                visuals = await RunTextureWork(() =>
                {
                    string stageData = GameText.OriginalArchiveDirectory(textureData, AppDataFolder, "th06ST.dat");
                    string commonData = GameText.OriginalArchiveDirectory(textureData, AppDataFolder, "th06CM.dat");
                    string[] files = TextureCatalog.ListFiles(Path.Combine(stageData, "th06ST.dat"));
                    return AttackVisuals.Load(commonData, stageData, visualStage, files, oldVisuals);
                });
                if (!ReferenceEquals(AttackEditorHost.Content, layout)) return;
                actors.ItemsSource = visuals.Actors.Where(actor => actor.Animation.HasVisible).ToArray();
                allPatterns = activeStage.Patterns;
                loadingStage = false;
                FilterDifficulty();
            }
            catch (Exception ex)
            {
                activeStage = null;
                status.Text = ex.Message;
            }
            finally
            {
                loadingStage = false;
                stages.IsEnabled = patterns.IsEnabled = enemyFilter.IsEnabled = true;
                difficulties.IsEnabled = currentStage is >= 1 and <= 6;
            }
        }
        finish.Click += async (_, args) =>
        {
            if (IsCombinedDraft)
            {
                BackToCombinedDraft_Click(finish, args);
                return;
            }
            if (pendingAttackChanges.Count == 0) return;
            try
            {
                string name = ModCreator.SanitizeName(attackModName.Text).TrimStart('.');
                if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException(Loc.T("Digite o nome do mod."));
                string root = ModsFolder;
                var request = new ModCreateRequest(name, [], iconBox.Text.Trim(), AttackChanges: pendingAttackChanges.ToArray());
                preview.Pause();
                IsEnabled = false;
                status.Text = L("Criando mod de ataques…", "Creating attack mod…");
                await RunTextureWork(() => ModCreator.Create(request, root));
                pendingAttackChanges.Clear();
                foreach (var draft in drafts.Values) draft.Clear();
                speedPreviews.Clear();
                appliedGroupSpeeds.Clear();
                groupSpeed.Value = 1;
                RefreshCombinedDraft();
                RefreshAttackActions();
                attackModName.Clear();
                iconBox.Clear();
                SelectPattern(selected);
                LoadImportedMods();
                status.Text = name + " — " + Loc.T("Vá em Meus Mods, marque o mod e clique em Salvar.");
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
                MessageBox.Show(this, ex.Message, L("Criar mod de ataques", "Create attack mod"));
            }
            finally { IsEnabled = true; }
        };
        stages.SelectionChanged += async (_, _) => await LoadStage();
        void EditorVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (args.NewValue is false) preview.Pause();
            else RefreshAttackActions();
        }
        AttackEditorHost.IsVisibleChanged += EditorVisibilityChanged;
        refreshAttackLanguage = () =>
        {
            if (editorEnglish == Loc.English) return;
            int stageIndex = Math.Max(0, stages.SelectedIndex);
            restoredAttackEditorState = new AttackEditorState(stageIndex,
                (difficulties.SelectedItem as AttackDifficulty)?.Mask ?? 2, playerChoice.SelectedIndex, shotChoice.SelectedIndex,
                attackType.SelectedIndex, selectedGroup?.Key, selected?.Offset,
                enemyFilter.SelectedItem is string enemy && enemy != allEnemies ? enemy : null,
                visuals?.Actors.FirstOrDefault(actor => actor.Name == enemyFilter.SelectedItem as string)?.Script,
                attackModName.Text, iconBox.Text,
                previewSize.Value, playbackSpeed.Value, observeShortAttacks.IsChecked == true, onlySelected.IsChecked == true,
                fullSpeedPreview.IsChecked == true, speedPreviews, appliedGroupSpeeds);
            var hostVisibility = AttackEditorHost.Visibility;
            var menuVisibility = CreateMenuPanel.Visibility;
            preview.Pause();
            AttackEditorHost.IsVisibleChanged -= EditorVisibilityChanged;
            AttackEditorHost.Content = null;
            OpenAttacks_Click(this, new RoutedEventArgs());
            AttackEditorHost.Visibility = hostVisibility;
            CreateMenuPanel.Visibility = menuVisibility;
        };
        RefreshAttackActions();
        CreateMenuPanel.Visibility = Visibility.Collapsed;
        AttackEditorHost.Visibility = Visibility.Visible;
        stages.SelectedIndex = restored?.Stage ?? 0;
    }
}
