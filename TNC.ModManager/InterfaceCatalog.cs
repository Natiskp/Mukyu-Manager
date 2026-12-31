using System.IO;
using System.Text.RegularExpressions;

namespace TNC.ModManager;

internal static class InterfaceCatalog
{
    internal sealed record ResourceName(string Stem, string Language, bool High);
    private static string L(string pt, string en) => Loc.English ? en : pt;
    private static readonly Regex Variant = new(@"^(?<stem>.+?)(?<high>_4k)?(?:_(?<lang>de|en|es-419|es-ES|fr|it|ja|ko|pt-BR|ru|zh-CN|zh-TW))?$", RegexOptions.IgnoreCase);

    internal static ResourceName Parse(TextureEntry entry)
    {
        var match = Variant.Match(Path.GetFileNameWithoutExtension(entry.Name));
        return new(match.Groups["stem"].Value.ToLowerInvariant(), match.Groups["lang"].Value, match.Groups["high"].Success);
    }

    internal static TextureEntry VariantEntry(TextureEntry entry, bool high, string? language = null)
    {
        var variant = Parse(entry);
        string lang = language ?? variant.Language;
        return new(entry.Archive, variant.Stem + (high ? "_4k" : "") + (lang.Length == 0 ? "" : "_" + lang) + ".dds");
    }

    internal static string? Group(TextureEntry entry)
    {
        string stem = Parse(entry).Stem;
        return entry.Archive switch
        {
            "th06CM.dat" when stem == "front" => "hud",
            "th06CM.dat" when stem.StartsWith("frame", StringComparison.Ordinal) || stem == "loading" => "stage",
            "th06IN.dat" when stem == "intext" => "pause",
            "th06IN.dat" when stem == "th06logo" => "title",
            "th06IN.dat" when stem is "ascii" or "asciis" => "font",
            "th06ST.dat" when stem == "msgframe" => "stage",
            "th06TL.dat" when stem.StartsWith("title", StringComparison.Ordinal) => "title",
            "th06TL.dat" when stem.StartsWith("select", StringComparison.Ordinal) || stem.StartsWith("slpl", StringComparison.Ordinal) ||
                stem is "difficulty" or "spellselect00" or "story" or "storyex" => "selection",
            "th06TL.dat" when stem.StartsWith("music", StringComparison.Ordinal) ||
                stem.StartsWith("replay", StringComparison.Ordinal) || stem.StartsWith("result", StringComparison.Ordinal) || stem == "credit" => "records",
            "th06TL.dat" when stem.StartsWith("buttom_", StringComparison.Ordinal) => "controls",
            _ => null
        };
    }

    internal static bool Matches(TextureEntry entry, string? group, string language, HashSet<TextureEntry> available)
    {
        string? actual = Group(entry);
        if (actual == null || (group != "all" && group != actual)) return false;
        if (language == "*") return true;
        var name = Parse(entry);
        if (name.Language.Equals(language, StringComparison.OrdinalIgnoreCase)) return true;
        return name.Language.Length == 0 && !available.Contains(VariantEntry(entry, name.High, language));
    }

    internal static string Label(TextureEntry entry)
    {
        var name = Parse(entry);
        string label = name.Stem switch
        {
            "front" => L("HUD — vidas, bombas, poder e dificuldades", "HUD — lives, bombs, power and difficulty"),
            "frame" => L("Moldura do estágio e fundo lateral", "Stage frame and side panel"),
            "frame_stage" => L("Elementos da moldura dos estágios", "Stage frame elements"),
            "frame_stage7_1" => L("Título do Extra Fantom", "Extra Fantom stage title"),
            "frame_tutorial" => L("Título do tutorial", "Tutorial title"),
            "loading" => L("Tela de carregamento", "Loading screen"),
            "intext" => L("Pausa, confirmação e tutorial", "Pause, confirmation and tutorial"),
            "msgframe" => L("Caixa de diálogo", "Dialogue frame"),
            "th06logo" => L("Logotipo do jogo", "Game logo"),
            "ascii" => L("Caracteres e números", "Characters and numbers"),
            "asciis" => L("Caracteres pequenos", "Small characters"),
            "title00" => L("Fundo e moldura do menu principal", "Main menu background and frame"),
            "title01" => L("Botões do menu principal", "Main menu buttons"),
            "title01s" => L("Botões selecionados do menu principal", "Selected main menu buttons"),
            "title02" => L("Logotipo, lua e ornamentos", "Logo, moon and ornaments"),
            "title03" => L("Subtítulo New Classic", "New Classic subtitle"),
            "title04" => L("Menu de configurações e controles", "Settings and controls menu"),
            "title04s" => L("Configurações selecionadas", "Selected settings"),
            "title05" => L("Ilustração do menu principal", "Main menu illustration"),
            "title06" => L("Nuvens e personagem do menu", "Menu clouds and character"),
            "difficulty" => L("Nomes das dificuldades", "Difficulty names"),
            "select00" => L("Fundo da seleção", "Selection background"),
            "select00b" => L("Fundo de seleção B", "Selection background B"),
            "select00c" => L("Fundo de seleção C", "Selection background C"),
            "select00d" => L("Molduras e ornamentos da seleção", "Selection frames and ornaments"),
            "select00e" => L("Fundo de seleção E", "Selection background E"),
            "select01" => L("Seleção Fácil, Normal e tutorial", "Easy, Normal and tutorial selection"),
            "select02" => L("Seleção Difícil e Lunático", "Hard and Lunatic selection"),
            "select03" => L("Escolha de personagem e amuleto", "Character and shot type selection"),
            "select04" => L("Tipos de amuleto", "Shot types"),
            "select05" => L("Seleção Extra", "Extra selection"),
            "select06" => L("Modos de jogo", "Game modes"),
            "select07" => L("Confirmação de início de jogo", "Start game confirmation"),
            "slpl00a" or "slpl00b" => L("Seleção de Reimu", "Reimu selection") + " " + name.Stem[^1],
            "slpl01a" or "slpl01b" => L("Seleção de Marisa", "Marisa selection") + " " + name.Stem[^1],
            "spellselect00" => L("Seleção de Spell Cards", "Spell Card selection"),
            "story" => L("Tela de história", "Story screen"),
            "storyex" => L("Tela de história Extra", "Extra story screen"),
            "music" => L("Fundo da sala de música", "Music room background"),
            "music00" => L("Elementos da sala de música", "Music room elements"),
            "replay00" => L("Menu de replays", "Replay menu"),
            "result" => L("Fundo dos registros", "Records background"),
            "result00" => L("Menu de registros e dificuldades", "Records and difficulty menu"),
            "result01" => L("Cabeçalhos dos registros", "Records headers"),
            "result02" => L("Confirmação de replay", "Replay confirmation"),
            "result03" => L("Resumo do desempenho", "Performance summary"),
            "credit" => L("Tela de créditos", "Credits screen"),
            "buttom_ns" => L("Ícones de controle Nintendo Switch", "Nintendo Switch controller icons"),
            "buttom_ps" => L("Ícones de controle PlayStation", "PlayStation controller icons"),
            "buttom_xbox" => L("Ícones de controle Xbox", "Xbox controller icons"),
            _ when name.Stem.StartsWith("frame_stage", StringComparison.Ordinal) =>
                L("Título lateral do estágio ", "Stage side title ") + name.Stem["frame_stage".Length..],
            _ => name.Stem
        };
        return label + " • " + (name.High ? "4K" : L("Normal", "Normal")) +
            (name.Language.Length == 0 ? "" : $" • {name.Language}");
    }

    // These atlases contain individually editable cells in block-compressed DDS sheets.
    // Whole image resources remain available through the interface browser.
    internal static string? AnimationFileName(TextureEntry entry)
    {
        string stem = Parse(entry).Stem;
        return stem switch
        {
            "front" or "frame" or "intext" or "difficulty" or "ascii" or "asciis" or
            "title00" or "title01" or "title01s" or "title02" or "title03" or "title04" or "title04s" or "title06" or
            "select00d" or "select01" or "select02" or "select03" or "select04" or "select06" or "select07" or
            "spellselect00" or "music" or "replay00" or "result" or "result00" or "result01" or "result02"
                when Group(entry) != null => stem + ".anm",
            "buttom_ns" or "buttom_ps" or "buttom_xbox" => "button" + stem[6..] + ".anm",
            _ => null
        };
    }

    internal static string ElementName(TextureEntry entry, int index)
    {
        string stem = Parse(entry).Stem;
        string[] labels = stem switch
        {
            "front" => [
                "", "", "", "", "", L("Textura de fundo", "Background texture"), L("Faixa de fundo 1", "Background strip 1"), L("Faixa de fundo 2", "Background strip 2"), "",
                L("Indicadores de pontuação, vidas, bombas e poder", "Score, lives, bombs and power labels"), "", "", L("Indicador de inimigo", "Enemy indicator"), L("Marcador branco e vermelho", "White and red marker"), "", "", "",
                L("Vida cheia", "Full life"), L("Bomba cheia", "Full bomb"), L("Poder máximo", "Maximum power"), "", L("Marca vermelha", "Red marker"), L("Marca azul", "Blue marker"), L("Faixa de fundo horizontal", "Horizontal background strip"),
                L("Marca circular", "Circular marker"), L("Barra vermelha", "Red bar"), L("Fácil", "Easy"), L("Normal", "Normal"), L("Difícil", "Hard"), L("Lunático", "Lunatic"), "Extra", "",
                L("Barra de poder", "Power bar"), L("Barra de poder máximo", "Maximum power bar"), L("Marcador da barra", "Bar marker"), L("Vida vazia", "Empty life"), L("Bomba vazia", "Empty bomb"),
                L("Modo desafio", "Challenge mode"), L("Modo infinito", "Infinite mode"), "Extra Fantom", L("Modo mouse", "Mouse mode")
            ],
            "intext" => [L("Pausa", "Pause"), L("Tem certeza?", "Are you sure?"), L("Sim", "Yes"), L("Não", "No"), L("Continuar?", "Continue?"), L("Chances", "Chances"), L("Fundo vermelho", "Red background"), L("Fundo azul", "Blue background"), L("Sucesso", "Success"), L("Falha", "Failed"), L("Fundo escuro", "Dark background"), L("Caixa vermelha", "Red panel"), L("Faixa vermelha", "Red strip"), L("Como jogar", "How to play"), L("Seta", "Arrow"), L("Barra 1", "Bar 1"), L("Barra 2", "Bar 2")],
            "frame" => [L("Fundo lateral do estágio", "Stage side background"), L("Moldura da área de jogo", "Playfield frame")],
            "difficulty" => [L("Fácil", "Easy"), L("Normal", "Normal"), L("Difícil", "Hard"), L("Lunático", "Lunatic"), "Extra", "Extra Fantom"],
            "title00" => [L("Fundo", "Background"), L("Moldura", "Frame")],
            "title01" or "title01s" => ["0","1","2","3","4","5","6","7","8","9",L("Iniciar jogo", "Start game"),L("Iniciar Extra", "Start Extra"),"Replay",L("Registros", "Records"),L("Sair", "Quit"),L("Opções", "Options"),L("Vidas", "Lives"),L("Treinar Spell", "Spell practice"),L("Bombas", "Bombs"),L("Sala de música", "Music room"),L("Treinar", "Practice"),"BGM Vol","SE Vol",L("Opção de música", "Music option"),L("Novo Clássico", "New Classic"),L("Clássico", "Classic"),L("Créditos", "Credits"),L("Configurações de tela", "Display settings"),L("Sair", "Quit"),"",L("Manual", "Manual")],
            "title02" => [L("Círculo ornamental 1", "Decorative circle 1"),L("Círculo ornamental 2", "Decorative circle 2"),L("Lua vermelha", "Red moon"),L("Nuvens vermelhas", "Red clouds"),L("Caractere do logotipo 1", "Logo character 1"),L("Caractere do logotipo 2", "Logo character 2"),L("Caractere do logotipo 3", "Logo character 3"),L("Caractere do logotipo 4", "Logo character 4"),"Touhou Koumakyou"],
            "title03" => [L("Subtítulo", "Subtitle"),"N","e","w","C","la","s","s","i","c"],
            "title04" or "title04s" => [L("Confirmar / tiro", "Confirm / shot"),L("Cancelar / bomba", "Cancel / bomb"),L("Foco", "Focus"),L("Seta para cima", "Up arrow"),L("Seta para baixo", "Down arrow"),L("Seta esquerda", "Left arrow"),L("Seta direita", "Right arrow"),L("Botão", "Button"),L("Sair", "Quit"),L("Pausa", "Pause"),L("Restaurar configurações", "Restore settings"),L("Configurações de controle", "Control settings"),"Skip",L("Modo de tela", "Display mode"),L("Resolução", "Resolution"),"V-Sync",L("Aplicar alterações", "Apply changes"),"Window","Borderless","Full Screen",L("Máximo", "Maximum"),"3840 × 2160","2560 × 1440","1920 × 1080","1280 × 720","ON","OFF",L("Confirmar / cancelar", "Confirm / cancel"),"",L("Pré-visualização", "Preview"),L("Pausa", "Pause"),"1600 × 900"],
            "title06" => [L("Nuvens", "Clouds"),"Reimu",L("Plataforma vermelha", "Red platform")],
            "select01" => [L("Fácil", "Easy"),L("Normal", "Normal"),L("Escolha uma dificuldade", "Choose a difficulty"),L("Como jogar", "How to play"),L("História", "Story")],
            "select02" => [L("Difícil", "Hard"),L("Lunático", "Lunatic")],
            "select03" => [L("Escolha uma protagonista", "Choose a character"),L("Escolha um amuleto", "Choose a shot type")],
            "select04" => [L("Amuleto do Espírito", "Spirit amulet"),L("Amuleto do Sonho", "Dream amulet"),L("Amuleto de Magia", "Magic amulet"),L("Amuleto do Amor", "Love amulet")],
            "select06" => [L("Escolha um modo", "Choose a mode"),L("Modo padrão", "Standard mode"),L("Modo desafio", "Challenge mode"),L("Modo mouse", "Mouse mode")],
            "select07" => [L("Preparado?", "Ready?"),L("Iniciar jogo", "Start game")],
            "music" or "select00d" or "result" => [L("Fundo", "Background"),L("Moldura", "Frame"),L("Círculo ornamental", "Decorative circle"),L("Ilustração de personagem", "Character illustration"),L("Círculo secundário", "Secondary circle")],
            "result00" => [L("Registros", "Records"),L("Registros Fácil", "Easy records"),L("Registros Normal", "Normal records"),L("Registros Difícil", "Hard records"),L("Registros Lunático", "Lunatic records"),L("Registros Extra", "Extra records"),L("Registros de Spell Cards", "Spell Card records"),L("Sair", "Quit")],
            "result01" => [L("Fácil", "Easy"),L("Normal", "Normal"),L("Difícil", "Hard"),L("Lunático", "Lunatic"),"Extra",L("Registros de Spell Cards", "Spell Card records")],
            "result02" => [L("Salvar replay?", "Save replay?"),L("Sim", "Yes"),L("Não", "No"),L("Aviso de replay", "Replay warning"),L("Aviso adicional", "Additional warning"),L("Sobrescrever?", "Overwrite?")],
            _ => []
        };
        return index < labels.Length && !string.IsNullOrWhiteSpace(labels[index]) ? labels[index] : L("Elemento", "Element") + $" #{index}";
    }
}
