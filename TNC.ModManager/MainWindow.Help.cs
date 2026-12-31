using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TNC.ModManager;

public partial class MainWindow
{
    private bool helpOpen;
    private int helpAnimationVersion;
    private string? helpContextTopic;

    private void InitializeContextualHelp()
    {
        FrameworkElement[] editors = [CreateMenuPanel, AttackEditorHost, AudioEditorPanel,
            CreateMusicPanel, EffectsPanel, TexturePanel, SpriteEditorHost, TextureBrowserPanel,
            TextEditorPanel, DialogueControls, DialoguePlaybackPanel];
        foreach (var editor in editors)
            editor.IsVisibleChanged += (_, _) =>
            {
                if (helpOpen)
                    Dispatcher.BeginInvoke(new Action(RefreshContextualHelp));
            };
    }

    private void RefreshContextualHelp()
    {
        if (!helpOpen) return;
        var topic = CurrentHelpTopic();
        if (topic == helpContextTopic) return;
        helpContextTopic = topic;
        RefreshHelpTopics(topic);
    }

    private sealed record HelpSection(string Title, string Description);
    private sealed record HelpTopic(string Id, string Title, HelpSection[] Sections);

    private string CurrentHelpTopic()
    {
        if (CreatePage.Visibility == Visibility.Visible)
        {
            if (!CanCreateMods()) return "create";
            if (AttackEditorHost.Visibility == Visibility.Visible) return "attacks";
            if (AudioEditorPanel.Visibility == Visibility.Visible) return "audio";
            if (CreateMusicPanel.Visibility == Visibility.Visible) return "music";
            if (EffectsPanel.Visibility == Visibility.Visible) return "effects";
            if (TexturePanel.Visibility == Visibility.Visible)
                return imageEditorSection is ImageEditorSection.Interface or ImageEditorSection.InterfaceElements ? "interface" : SpriteEditorHost.Visibility == Visibility.Visible ? "sprites" : "images";
            if (DialoguePlaybackPanel.Visibility == Visibility.Visible) return "dialogue";
            if (TextEditorPanel.Visibility == Visibility.Visible) return dialogueMode ? "dialogue" : "text";
            return "create";
        }
        if (ModsPage.Visibility == Visibility.Visible) return "mods";
        if (ProfilesPage.Visibility == Visibility.Visible) return "profiles";
        if (SettingsPage.Visibility == Visibility.Visible) return "settings";
        if (CreditsPage.Visibility == Visibility.Visible) return "settings";
        return "home";
    }

    private void HelpKeyDown(object sender, KeyEventArgs e)
    {
        if (LanguageOverlay.Visibility == Visibility.Visible || e.IsRepeat) return;
        if (e.Key == Key.F1)
        {
            ToggleHelp_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && HelpPanel.Visibility == Visibility.Visible)
        {
            CloseHelp_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void ToggleHelp_Click(object sender, RoutedEventArgs e)
    {
        if (helpOpen)
        {
            CloseHelp_Click(sender, e);
            return;
        }
        helpOpen = true;
        if (HelpPanel.Visibility == Visibility.Collapsed)
        {
            HelpSlideTransform.X = HelpPanel.Width;
            HelpPanel.Visibility = Visibility.Visible;
        }
        HelpPanel.IsHitTestVisible = true;
        helpContextTopic = CurrentHelpTopic(); RefreshHelpTopics(helpContextTopic);
        HelpButton.SetResourceReference(Control.BackgroundProperty, "Accent");
        HelpButton.SetResourceReference(Control.ForegroundProperty, "AccentFg");
        AnimateHelpPanel(true);
        HelpTopicBox.Focus();
    }

    private void CloseHelp_Click(object sender, RoutedEventArgs e)
    {
        if (!helpOpen) return;
        helpOpen = false;
        HelpPanel.IsHitTestVisible = false;
        HelpButton.SetResourceReference(Control.BackgroundProperty, "AccentCardBg");
        HelpButton.SetResourceReference(Control.ForegroundProperty, "AccentText");
        HelpButton.Focus();
        AnimateHelpPanel(false);
    }

    private void AnimateHelpPanel(bool opening)
    {
        int version = ++helpAnimationVersion;
        double from = HelpSlideTransform.X;
        double target = opening ? 0 : HelpPanel.Width;
        HelpSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        HelpSlideTransform.X = target;
        if (!SystemParameters.ClientAreaAnimation || Math.Abs(from - target) < 0.01)
        {
            if (!opening) HelpPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var movement = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(opening ? 240 : 200))
        {
            EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        movement.Completed += (_, _) =>
        {
            if (version != helpAnimationVersion) return;
            HelpSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            if (!helpOpen) HelpPanel.Visibility = Visibility.Collapsed;
        };
        HelpSlideTransform.BeginAnimation(TranslateTransform.XProperty, movement);
    }

    private void RefreshHelpTopics(string? selectedId)
    {
        var topics = GetHelpTopics();
        HelpTopicBox.ItemsSource = topics;
        HelpTopicBox.SelectedItem = topics.FirstOrDefault(topic => topic.Id == selectedId) ?? topics[0];
    }

    private void HelpTopicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HelpSectionsPanel == null || HelpTopicBox.SelectedItem is not HelpTopic topic) return;
        HelpSectionsPanel.Children.Clear();
        foreach (var section in topic.Sections)
        {
            var title = new TextBlock { Text = section.Title, FontWeight = FontWeights.SemiBold,
                FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,5) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
            var description = new TextBlock { Text = section.Description, FontSize = 13,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,0,0,16) };
            description.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            HelpSectionsPanel.Children.Add(title);
            HelpSectionsPanel.Children.Add(description);
        }
        HelpScroll.ScrollToTop();
    }

    private static HelpTopic[] GetHelpTopics()
    {
        string L(string pt, string en) => Loc.English ? en : pt;
        HelpSection S(string ptTitle, string enTitle, string pt, string en) => new(L(ptTitle, enTitle), L(pt, en));
        return
        [
            new("home", L("Primeiros passos", "Getting started"),
            [
                S("Localizar o jogo", "Locate the game",
                    "Selecione a pasta de instalação do Touhou New Classic se a busca automática não encontrar o jogo. Procurar novamente atualiza a localização.",
                    "Select the Touhou New Classic installation folder if automatic detection fails. Scan again refreshes its location."),
                S("Instalar seu primeiro mod", "Install your first mod",
                    "Em Meus Mods, importe um arquivo ZIP, 7Z ou RAR do Mukyu. Marque os mods desejados, clique em Salvar e então inicie o jogo.",
                    "In My Mods, import a Mukyu ZIP, 7Z or RAR package. Select the mods you want, click Save, then launch the game."),
                S("Criar suas próprias alterações", "Create your own changes",
                    "Ative o modo desenvolvedor nas Configurações para mostrar Criar Mods. Os editores são liberados quando o Mukyu encontra a instalação e os arquivos do jogo.",
                    "Enable developer mode in Settings to reveal Create Mods. The editors become available when Mukyu finds the game installation and its files."),
                S("Indicadores da página inicial", "Home page indicators",
                    "Os contadores mostram os mods importados, os ativados e os perfis salvos.",
                    "The counters show imported mods, active mods and saved profiles.")
            ]),
            new("mods", L("Meus Mods", "My Mods"),
            [
                S("Importar / biblioteca", "Import / library",
                    "Importar adiciona pacotes compatíveis à biblioteca. Use a caixa de seleção de cada mod para escolher quais serão aplicados.",
                    "Import adds compatible packages to your library. Use each mod's checkbox to choose which mods will be applied."),
                S("Salvar, Salvar e Jogar, Só Jogar", "Save, Save and Play, Just Play",
                    "Salvar aplica a seleção atual. Salvar e Jogar também inicia o jogo. Só Jogar inicia o jogo com a seleção já aplicada.",
                    "Save applies the current selection. Save and Play also launches the game. Just Play launches it with the already-applied selection."),
                S("Desativar todos / Ativar todos os mods", "Disable all / Enable all mods",
                    "Desativar todos desmarca a seleção da biblioteca. Ativar todos marca os mods compatíveis. Clique em Salvar para aplicar a seleção. Salvar com todos desmarcados restaura o jogo original.",
                    "Disable all deselects the library selection. Enable all selects compatible mods. Click Save to apply the selection. Saving with all mods deselected restores the original game."),
                S("Ouvir áudio", "Listen to audio",
                    "Abra o player do mod para escutar as faixas e efeitos disponíveis. Use Parar ou feche o player para encerrar a reprodução.",
                    "Open a mod's player to listen to its available tracks and effects. Use Stop or close the player to end playback."),
                S("Editar, imagem e exportar", "Edit, image and export",
                    "Com o modo desenvolvedor ativo, Edite um mod existente, altere sua imagem de capa ou exporte um ZIP para compartilhá-lo.",
                    "With developer mode enabled, edit an existing mod, change its cover image or export a ZIP to share it."),
                S("Excluir e conflitos", "Delete and conflicts",
                    "Excluir remove o mod da biblioteca, solicitando confirmação se ele estiver aplicado. Quando dois mods alteram o mesmo recurso, confira o aviso de conflito antes de salvar.",
                    "Delete removes a mod from the library and asks for confirmation if it is applied. When two mods modify the same resource, review the conflict warning before saving.")
            ]),
            new("profiles", L("Perfis", "Profiles"),
            [
                S("Criar perfil", "Create profile",
                    "Marque os mods desejados em Meus Mods. Na página Perfis, informe um nome e clique em Criar perfil com seleção atual.",
                    "Select the desired mods in My Mods. On the Profiles page, enter a name and click Create profile from current selection."),
                S("Carregar seleção", "Load selection",
                    "Marca os mods salvos no perfil para você conferir ou alterar antes de aplicar.",
                    "Selects the mods saved in the profile so you can review or change them before applying."),
                S("Aplicar perfil", "Apply profile",
                    "Carrega e aplica a seleção do perfil ao jogo. Atualizar perfil substitui a seleção salva pela seleção atual.",
                    "Loads and applies the profile's selection to the game. Update profile replaces its saved selection with the current one."),
                S("Renomear e excluir", "Rename and delete",
                    "Altera o nome ou remove o perfil selecionado. Os mods da biblioteca continuam disponíveis.",
                    "Renames or removes the selected profile. Its mods remain in the library.")
            ]),
            new("create", L("Criar e editar mods", "Create and edit mods"),
            [
                S("Nome e imagem", "Name and image",
                    "Dê um nome ao mod e, se desejar, escolha uma imagem quadrada de capa. Você pode adicionar várias substituições antes de criar.",
                    "Name your mod and optionally choose a square cover image. You can add multiple replacements before creating it."),
                S("Escolher um editor", "Choose an editor",
                    "Criar música substitui faixas. Criar imagem edita texturas e sprites. Criar texto edita textos e diálogos. Criar efeitos sonoros substitui sons. Editor de ataques altera padrões de disparo.",
                    "Create music replaces tracks. Create image edits textures and sprites. Create text edits text and dialogue. Create sound effects replaces sounds. Attack editor changes firing patterns."),
                S("Mod combinado", "Combined mod",
                    "Use Adicionar mod combinado para juntar músicas, imagens, textos, efeitos sonoros e ataques no mesmo pacote. Volte ao formulário combinado para criar o mod quando terminar.",
                    "Use Add combined mod to combine music, images, text, sound effects and attacks in one package. Return to the combined form to create it when finished."),
                S("Editar um mod existente", "Edit an existing mod",
                    "Abra Editar em Meus Mods. Os editores permitem adicionar ou mudar o conteúdo. Use Salvar alterações do mod quando concluir ou Cancelar edição para descartar o rascunho.",
                    "Open Edit in My Mods. The editors allow you to add or change content. Use Save mod changes when finished or Cancel editing to discard the draft."),
                S("Testar o resultado", "Test the result",
                    "Depois de criar, vá a Meus Mods, marque o mod e clique em Salvar ou Salvar e Jogar.",
                    "After creating the mod, go to My Mods, select it and click Save or Save and Play.")
            ]),
            new("music", L("Editor de música", "Music editor"),
            [
                S("Versão e faixa", "Version and track",
                    "Escolha Clássico, Novo Clássico ou ambos, depois a faixa que deseja substituir.",
                    "Choose Classic, New Classic or both, then choose the track to replace."),
                S("Escolher / Remover", "Choose / Remove",
                    "Selecione seu áudio em WAV, MP3, FLAC ou OGG. Remover limpa a seleção e seus ajustes de corte e loop.",
                    "Select your WAV, MP3, FLAC or OGG audio. Remove clears the selection and its trim and loop settings."),
                S("Ouvir e editar o áudio", "Listen and edit audio",
                    "Compare as versões originais e a substituição com os botões Ouvir. Abra o editor de corte e loop para ajustar a faixa.",
                    "Compare the original versions and your replacement using the Listen buttons. Open the trim and loop editor to adjust the track."),
                S("Loop personalizado", "Custom loop",
                    "Defina início e fim em segundos. O trecho volta ao início do loop quando chega ao fim. Sem loop personalizado, o jogo usa o loop original da faixa.",
                    "Set start and end in seconds. Playback returns to the loop start at its end. Without a custom loop, the game uses the original track's loop."),
                S("Adicionar à lista", "Add to list",
                    "Adicione cada substituição à lista. Você pode ouvir, editar ou remover as faixas adicionadas e criar um mod com várias músicas.",
                    "Add each replacement to the list. Listen to, edit or remove added tracks and create a mod containing multiple tracks.")
            ]),
            new("audio", L("Editor de corte, loop e áudio", "Trim, loop and audio editor"),
            [
                S("Linha do tempo", "Timeline",
                    "Clique na onda para mover o cursor. As alças verdes recortam o áudio e as roxas definem o loop. Zoom amplia a visualização, e a barra abaixo permite navegar pela faixa.",
                    "Click the waveform to move the cursor. Green handles trim audio and purple handles set the loop. Zoom magnifies the view, and the bar below navigates the track."),
                S("Volume do mod", "Mod volume",
                    "Ajuste o volume que será gravado no mod. Ouvir seleção permite conferir como o áudio ficará com o corte e o ganho.",
                    "Adjust the volume that will be saved in the mod. Listen to selection previews the trimmed audio with its gain."),
                S("BPM e batidas", "BPM and beats",
                    "Informe o BPM e a posição da primeira batida. Usar cursor preenche essa posição. Encaixar nas batidas aproxima os marcadores da grade; Alinhar loop ajusta o loop às batidas.",
                    "Enter BPM and the first beat position. Use cursor sets that position. Snap to beats aligns markers with the beat grid; Align loop adjusts the loop to beats."),
                S("Reprodução", "Playback",
                    "Use Espaço para pausar ou continuar. Testar loop repete o trecho escolhido. Seguir cursor acompanha a reprodução. Início do corte e início do loop movem o cursor para esses pontos.",
                    "Use Space to pause or resume. Test loop repeats the selected region. Follow cursor tracks playback. Trim start and loop start move the cursor to those positions."),
                S("Sons de tiro", "Shot sounds",
                    "Quando disponível, Simular tiros rápidos permite ouvir o efeito em sucessão, como durante disparos contínuos.",
                    "When available, Simulate rapid shots plays the effect in succession, as during continuous firing."),
                S("Usar seleção ou cancelar", "Use selection or cancel",
                    "Usar seleção ou Recortar e adicionar confirma os ajustes. Redefinir restaura os parâmetros do editor e Cancelar edição volta sem confirmar.",
                    "Use selection or Trim and add confirms changes. Reset restores editor parameters and Cancel editing returns without confirming.")
            ]),
            new("effects", L("Editor de efeitos sonoros", "Sound effect editor"),
            [
                S("Efeitos do jogo", "Game effects",
                    "Escolha o efeito por nome. Ouvir efeito reproduz o som original e Exportar WAV salva uma cópia para edição.",
                    "Choose an effect by name. Listen to effect plays the original sound and Export WAV saves a copy for editing."),
                S("Adicionar áudio", "Add audio",
                    "Escolha seu arquivo e ajuste corte e volume quando o editor abrir. Confira a reprodução antes de adicionar a substituição.",
                    "Choose your file and adjust its trim and volume when the editor opens. Preview playback before adding the replacement."),
                S("Várias substituições", "Multiple replacements",
                    "Os efeitos adicionados ficam na lista do mod. Você pode ouvir e remover cada um e criar um único mod de efeitos.",
                    "Added effects appear in the mod's list. You can listen to and remove each one and create a single sound effect mod.")
            ]),
            new("images", L("Editor de imagens e texturas", "Image and texture editor"),
            [
                S("Outras imagens", "Other images",
                    "Pesquise por nome ou arquivo DAT. As miniaturas ajudam a reconhecer cenários, interface e outras texturas.",
                    "Search by name or DAT archive. Thumbnails help identify backgrounds, interface and other textures."),
                S("Exportar PNG / DDS", "Export PNG / DDS",
                    "Escolha uma textura e exporte uma imagem para editar em outro programa. O PNG contém os pixels; o DDS é o formato usado pelo jogo.",
                    "Select a texture and export an image for editing in another program. PNG contains the pixels; DDS is the format used by the game."),
                S("Adicionar PNG / DDS", "Add PNG / DDS",
                    "Importe uma substituição mantendo as dimensões da folha. O Mukyu converte o PNG para DDS e adiciona a textura ao rascunho.",
                    "Import a replacement with the sheet's original dimensions. Mukyu converts PNG to DDS and adds the texture to the draft."),
                S("Restaurar imagem original", "Restore original image",
                    "Remove a substituição da textura selecionada do rascunho e mostra a imagem original novamente.",
                    "Removes the selected texture replacement from the draft and displays the original image again."),
                S("Projéteis e personagens", "Projectiles and characters",
                    "Use os editores específicos para escolher e modificar um sprite recortado diretamente, em vez da folha inteira. Veja o tópico Sprites e animações.",
                    "Use the dedicated editors to select and modify an individual sprite directly instead of the entire sheet. See the Sprites and animations topic.")
            ]),
            new("interface", L("Editor de interface", "Interface editor"),
            [
                S("Categorias da interface", "Interface categories",
                    "Escolha HUD, molduras, título, configurações, seleção de personagens, pausa, registros ou ícones de controle. As imagens são lidas dos arquivos do jogo instalado.",
                    "Choose HUD, frames, title, settings, character selection, pause, records or controller icons. Images are read from the installed game files."),
                S("Idioma e resolução", "Language and resolution",
                    "Selecione o idioma do jogo e a resolução normal ou 4K. Algumas imagens são compartilhadas entre idiomas. Escolha Ambas para visualizar todas as resoluções.",
                    "Select the game language and normal or 4K resolution. Some assets are shared between languages. Choose Both to see all resolutions."),
                S("Editar elementos individualmente", "Edit individual elements",
                    "Abra o editor a qualquer momento e escolha uma folha compatível na lista para editar seus ícones e botões. Em folhas com recortes transparentes, use Mostrar elementos vazios para acessar esses espaços, ou Todos os elementos para ver todos os recortes. Importe um PNG para substituir o recorte nas duas resoluções ou restaure o elemento original.",
                    "Open the editor at any time and choose a compatible sheet from the list to edit its icons and buttons. On sheets with transparent cells, use Show empty elements to access them, or All elements to see every cell. Import a PNG to replace the cell in both resolutions or restore the original element."),
                S("Imagem inteira", "Full image",
                    "Use a prévia para identificar a textura. Abrir imagem inteira volta à lista completa da interface e seleciona a folha. Exporte ou substitua toda a folha PNG/DDS para editar vários elementos juntos.",
                    "Use the preview to identify the texture. Open full image returns to the complete interface list and selects the sheet. Export or replace the full PNG/DDS sheet to edit multiple elements together.")
            ]),
            new("sprites", L("Sprites e animações", "Sprites and animations"),
            [
                S("Escolher folha e sprite", "Choose sheet and sprite",
                    "Selecione um grupo de projéteis, coletáveis, lasers, efeitos, personagem, chefe ou estágio. Clique no sprite para ver seu recorte. Abrir imagem inteira leva à folha DDS correspondente.",
                    "Select a projectile, collectible, laser, effect, character, boss or stage group. Click a sprite to see its cell. Open full image takes you to its DDS sheet."),
                S("Alta resolução (4K)", "High resolution (4K)",
                    "Ative a opção de prévia e exportação 4K para trabalhar com os recortes de maior resolução do jogo. A importação mantém o tamanho visual e as dimensões ANM originais.",
                    "Enable 4K preview and export to work with the game's higher-resolution cells. Import keeps the original visual size and ANM dimensions."),
                S("Animação de sprites", "Sprite animation",
                    "Escolha uma sequência catalogada e clique em Reproduzir animação. Parar volta ao sprite selecionado. Sprites sem sequência ficam com a reprodução desativada.",
                    "Choose a catalogued sequence and click Play animation. Stop returns to the selected sprite. Playback is disabled on sprites with no sequence."),
                S("Exportar PNG / Substituir sprite", "Export PNG / Replace sprite",
                    "Exporte um único sprite, edite-o e importe o PNG. O editor atualiza as versões normal e 4K e mantém os demais sprites da folha.",
                    "Export a single sprite, edit it and import its PNG. The editor updates the normal and 4K versions while retaining the other sprites in the sheet."),
                S("Exportar / Substituir conjunto", "Export / replace sprite set",
                    "Exporte os sprites da animação para uma pasta de PNGs numerados. Edite os arquivos e escolha a pasta ao substituir o conjunto. Mantenha os nomes exportados ou numere os PNGs a partir de 1. Arquivos ausentes permanecem iguais e excedentes são ignorados após aviso.",
                    "Export an animation's sprites into a folder of numbered PNGs. Edit the files and select the folder when replacing the set. Keep the exported filenames or number the PNGs starting at 1. Missing files remain unchanged and extra files are ignored after a warning."),
                S("Restaurar sprite original", "Restore original sprite",
                    "Restaura apenas o recorte selecionado do rascunho, preservando as outras edições. Crie o mod de imagem quando terminar.",
                    "Restores just the selected cell in the draft while preserving other edits. Create the image mod when finished.")
            ]),
            new("text", L("Editor de textos", "Text editor"),
            [
                S("Idioma e categoria", "Language and category",
                    "Escolha o idioma do texto do jogo. Filtre por categoria para localizar menus, nomes, diálogos e outras mensagens.",
                    "Choose the game's text language. Filter by category to find menus, names, dialogue and other messages."),
                S("Editar texto", "Edit text",
                    "Pesquise por texto ou ID. Clique duas vezes na coluna Novo texto para editar. Preserve marcadores e quebras de linha usados pelo jogo.",
                    "Search by text or ID. Double-click the New text column to edit. Preserve markers and line breaks used by the game."),
                S("Restaurar texto original", "Restore original text",
                    "Selecione a linha e use o botão de restauração para recuperar seu conteúdo original. Crie o mod ao terminar.",
                    "Select a row and use the restore button to recover its original content. Create the mod when finished."),
                S("Editor avançado de diálogos", "Advanced dialogue editor",
                    "Abra o editor avançado para escolher estágio e rota, editar falas, retratos e eventos de música.",
                    "Open the advanced editor to choose a stage and route and edit lines, portraits and music events.")
            ]),
            new("dialogue", L("Editor avançado de diálogos", "Advanced dialogue editor"),
            [
                S("Estágio, rota e fala", "Stage, route and line",
                    "Escolha o estágio e a rota de Reimu ou Marisa. A tabela mostra personagem, expressão, texto original e texto editável. Somente alterados filtra suas modificações.",
                    "Choose a stage and Reimu or Marisa's route. The table shows character, expression, original text and editable text. Modified only filters your changes."),
                S("Retratos e expressões", "Portraits and expressions",
                    "Selecione um retrato e recorte. Salvar retrato nesta fala altera a expressão daquela caixa. Substituir retrato importa uma imagem e afeta as falas que usam o mesmo recorte. Use Restaurar retrato da fala para desfazer a escolha da expressão.",
                    "Select a portrait and cell. Save portrait on this line changes that dialogue box's expression. Replace portrait imports an image and affects lines that use the same cell. Restore line portrait undoes the expression choice."),
                S("Novas caixas de diálogo", "New dialogue boxes",
                    "Expanda Novas caixas e eventos de música. Selecione uma fala original, preencha até duas linhas e adicione uma caixa depois dela. A nova caixa usa o personagem selecionado.",
                    "Expand New boxes and music events. Select an original line, enter up to two lines and add a box after it. The new box uses the selected character."),
                S("Eventos de música", "Music events",
                    "Confira onde a música original começa. Escolha uma faixa do estágio, adicione um evento após uma fala e, se quiser, substitua a faixa por seu áudio.",
                    "Review where the original music starts. Choose a stage track, add an event after a line and optionally replace the track with your own audio."),
                S("Prévia da conversa", "Conversation preview",
                    "Confira o rascunho com os retratos e as falas. Escolha a cena, avance e volte com as setas ou use reprodução automática. Você também pode ouvir a música durante a prévia.",
                    "Preview the draft with portraits and dialogue. Choose a scene, move backward or forward with the arrow keys or use autoplay. You can also listen to music during the preview.")
            ]),
            new("attacks", L("Editor de ataques", "Attack editor"),
            [
                S("Estágio, dificuldade e personagem", "Stage, difficulty and character",
                    "Escolha o estágio, a dificuldade e Reimu ou Marisa. No estágio 4 também é possível filtrar pelo tipo de tiro. O estágio 6 não possui Fácil e o Extra tem dificuldade própria.",
                    "Choose the stage, difficulty and Reimu or Marisa. Stage 4 also supports filtering by shot type. Stage 6 has no Easy difficulty, and Extra has its own difficulty."),
                S("Ataques e Spell Cards", "Attacks and Spell Cards",
                    "Filtre por inimigo e tipo de ataque. Selecione um ataque para ver o padrão de disparo. Quando houver vários comandos, selecione o disparo que deseja editar ou marque Prévia apenas do disparo selecionado. Comandos adicionais do script permite acessar disparos registrados no jogo cuja associação a um ataque ativo nesta rota não foi confirmada.",
                    "Filter by enemy and attack type. Select an attack to see its firing pattern. When it contains multiple commands, select the shot to edit or check Preview selected shot only. Additional script commands provides access to recorded shots whose association with an active attack on this route has not been confirmed."),
                S("Velocidade geral", "Overall speed",
                    "Ajuste o multiplicador para acelerar ou desacelerar os projéteis na prévia. Clique em Aplicar velocidade ao ataque para salvar os valores editáveis. O controle mantém o multiplicador escolhido. Alterar de 2× para 3× ajusta o total para 3×.",
                    "Adjust the multiplier to speed up or slow down projectiles in the preview. Click Apply speed to attack to save editable values. The slider retains the selected multiplier. Changing from 2× to 3× sets the total to 3×."),
                S("Parâmetros e restauração", "Parameters and restoration",
                    "Edite quantidade de projéteis, camadas, velocidades, ângulos e outros parâmetros disponíveis. Restaurar comando recupera os valores originais do comando selecionado e redefine a velocidade geral do ataque para 1×.",
                    "Edit projectile count, layers, speeds, angles and other available parameters. Restore command recovers the original values of the selected command and resets the attack's overall speed to 1×."),
                S("Prévia e cronômetro", "Preview and timer",
                    "Reproduza, pause ou reinicie a simulação. Ajuste o tamanho da prévia e a velocidade da reprodução. O cronômetro mostra o tempo atual e a duração estimada do ciclo simulado. Aguardar projéteis nos ataques curtos prolonga a observação dos disparos lentos antes de repetir. Ao reiniciar o ciclo, a prévia limpa os projéteis e lasers anteriores. Inimigos comuns podem sair da área de jogo conforme o script. Chefes permanecem visíveis durante movimentos aproximados; saídas explícitas também são exibidas.",
                    "Play, pause or restart the simulation. Adjust preview size and playback speed. The timer shows the current time and estimated duration of the simulated cycle. Wait for projectiles in short attacks extends the observation of slow shots before repeating. When a cycle restarts, the preview clears its previous projectiles and lasers. Regular enemies can leave the playfield according to their scripts. Bosses remain visible during approximate movement; explicit exits are also shown."),
                S("Limitações experimentais", "Experimental limitations",
                    "Certos disparos, movimentos e velocidades dependem de valores calculados durante o jogo. Esses parâmetros ficam protegidos. A prévia sinaliza funções especiais ainda parciais, como efeitos de tempo, clones e mudanças de trajetória. Confira esses padrões dentro do jogo antes de distribuir o mod. Quando não consegue reconstruir uma emissão, a visualização do disparo isolado fica disponível para conferir o comando. A opção Simular o multiplicador completo na prévia inclui efeitos e velocidades que podem diferir do mod: desmarque-a para conferir os parâmetros efetivamente salvos.",
                    "Certain shots, movements and speeds depend on values calculated during gameplay. These parameters are protected. The preview identifies special functions that are still partially interpreted, such as time effects, clones and trajectory changes. Check these patterns in the game before distributing your mod. When it cannot reconstruct an emission, the isolated-shot view can be used to inspect its command. Simulate the full multiplier in the preview includes effects and speeds that may differ from the mod: uncheck it to review the parameters actually saved."),
                S("Criar e testar o mod", "Create and test the mod",
                    "Informe um nome, escolha uma imagem se quiser e clique em Criar mod de ataques. Você também pode adicionar ataques a um mod combinado. Para testar, marque o mod em Meus Mods e clique em Salvar ou Salvar e Jogar.",
                    "Enter a name, optionally choose an image and click Create attack mod. You can also add attacks to a combined mod. To test, select the mod in My Mods and click Save or Save and Play.")
            ]),
            new("settings", L("Configurações e informações", "Settings and information"),
            [
                S("Aparência", "Appearance",
                    "Alterne entre o tema claro e escuro e, se quiser, use Comic Sans MS. Essas opções são salvas automaticamente.",
                    "Switch between light and dark themes and optionally use Comic Sans MS. These options are saved automatically."),
                S("Modo desenvolvedor", "Developer mode",
                    "Mostra Criar Mods, edição de mods existentes e opções de imagem e exportação ZIP em Meus Mods.",
                    "Shows Create Mods, existing mod editing, and cover image and ZIP export options in My Mods."),
                S("Idioma", "Language",
                    "Altera o idioma da interface do Mukyu e da Ajuda entre português e inglês. O idioma dos textos e das imagens do jogo é escolhido nos respectivos editores.",
                    "Changes Mukyu's interface and Help language between Portuguese and English. Game text and interface image languages are chosen in their respective editors."),
                S("Pasta de mods", "Mods folder",
                    "Escolha onde a biblioteca será armazenada, abra a pasta atual ou restaure o caminho padrão.",
                    "Choose where the library will be stored, open its current folder or restore the default location."),
                S("Créditos", "Credits",
                    "Consulte os créditos, versão, agradecimentos especiais e licença do projeto.",
                    "View the credits, version, special thanks and project license.")
            ])
        ];
    }
}
