using System.IO;

namespace TNC.ModManager;

internal static class SpriteAnimationNames
{
    private static string L(string pt, string en) => Loc.English ? en : pt;

    internal static string Name(TextureEntry entry, SpriteAnimation animation)
    {
        string sheet = Path.GetFileNameWithoutExtension(entry.Name);
        int script = animation.Script;
        if (sheet is "player00" or "player01")
            return script switch
            {
                0 => L("Voo normal", "Normal flight"),
                1 => L("Movimento lateral 1", "Side movement 1"),
                2 => L("Retorno ao voo normal 1", "Return to normal flight 1"),
                3 => L("Movimento lateral 2", "Side movement 2"),
                4 => L("Retorno ao voo normal 2", "Return to normal flight 2"),
                _ => Unknown(script)
            };
        if (sheet == "etama3" && script == 7)
            return L("Chama vermelha — movimento do fogo", "Red flame — fire animation");
        if (sheet.StartsWith("stg", StringComparison.Ordinal) && sheet.EndsWith("enm", StringComparison.Ordinal) && script is >= 0 and <= 7)
            return Fairy(sheet[3] - '0', script);

        if (sheet is "stg2enm" or "stg3enm")
        {
            string? effect = script switch
            {
                8 => L("Cristal de gelo grande", "Large ice crystal"),
                9 => L("Cristal de gelo pequeno", "Small ice crystal"),
                10 => L("Cristal de gelo em losango", "Diamond ice crystal"),
                11 => L("Estilhaço de gelo", "Ice shard"),
                13 or 14 => L("Efeito luminoso multicolorido", "Multicolor light effect"),
                _ => null
            };
            if (effect != null) return effect + L(" — animação", " — animation");
            if (sheet == "stg3enm" && script == 66)
                return L("Anel de energia colorido — animação", "Colorful energy ring — animation");
        }
        if (sheet is "stg5enm" or "stg6enm")
        {
            string? effect = script switch
            {
                8 or 9 => L("Efeito luminoso multicolorido", "Multicolor light effect"),
                13 => L("Livro mágico amarelo", "Yellow magic book"),
                14 => L("Livro mágico vermelho", "Red magic book"),
                15 => L("Livro mágico magenta", "Magenta magic book"),
                16 or 17 or 18 => L("Círculo mágico", "Magic circle"),
                _ => null
            };
            if (effect != null) return effect + L(" — animação", " — animation");
        }

        return sheet switch
        {
            "stg1enm2" => Rumia(script),
            "stg2enm" => StageTwo(script),
            "stg2enm2" => Cirno(script),
            "stg3enm" => StageThree(script),
            "stg4enm" => Library(script, animation, false),
            "stg5enm" => LargeFairy(script, false),
            "stg5enm2" => Sakuya(script, false),
            "stg6enm" => script >= 128 ? Sakuya(script, true) : LargeFairy(script, false),
            "stg6enm2" => Vampire(script, false),
            "stg7enm" => Library(script, animation, true),
            "stg7enm2" => Vampire(script, true),
            _ => Unknown(script)
        };
    }

    private static string Unknown(int script) => L("Sequência de sprites", "Sprite sequence") + $" #{script}";

    private static string Fairy(int stage, int script)
    {
        bool mansion = stage is 4 or 5 or 6;
        string color = script switch
        {
            0 or 1 => mansion ? L("roxa", "purple") : L("azul", "blue"),
            2 or 3 => mansion ? L("vermelha", "red") : L("rosa", "pink"),
            _ => stage switch
            {
                1 or 2 => L("rosa (variante)", "pink (variant)"),
                3 => L("vermelha", "red"),
                7 => L("magenta", "magenta"),
                _ => L("laranja", "orange")
            }
        };
        string movement = script switch
        {
            0 or 2 or 4 => L("voo 1", "flight 1"),
            1 or 3 or 5 => L("voo 2", "flight 2"),
            6 => L("voo 1 espelhado", "mirrored flight 1"),
            _ => L("voo 2 espelhado", "mirrored flight 2")
        };
        return (Loc.English ? color + " fairy" : "Fada " + color) + " — " + movement;
    }

    private static string Rumia(int script) => "Rumia — " + (script switch
    {
        128 => L("voo normal", "normal flight"),
        129 => L("movimento lateral 1", "side movement 1"),
        130 => L("movimento lateral 2", "side movement 2"),
        131 => L("retorno ao voo 1", "return to flight 1"),
        132 => L("retorno ao voo 2", "return to flight 2"),
        133 => L("abrir os braços", "spread arms"),
        134 => L("retorno à postura de voo", "return to flight pose"),
        135 => L("movimento com braço estendido", "extended arm movement"),
        136 => L("recolher o braço", "retract arm"),
        137 => L("voo com os braços abertos", "flight with arms spread"),
        _ => Unknown(script)
    });

    private static string StageTwo(int script) => script switch
    {
        12 => L("Fragmento de gelo — efeito em arco", "Ice fragment — arc effect"),
        64 => L("Daiyousei — voo normal", "Daiyousei — normal flight"),
        65 => L("Daiyousei — voo espelhado", "Daiyousei — mirrored flight"),
        66 => L("Daiyousei — desaparecimento", "Daiyousei — disappearance"),
        67 => L("Daiyousei — desaparecimento espelhado", "Daiyousei — mirrored disappearance"),
        68 => L("Daiyousei — aparição e voo", "Daiyousei — appearance and flight"),
        69 => L("Daiyousei — aparição e voo espelhado", "Daiyousei — mirrored appearance and flight"),
        _ => Unknown(script)
    };

    private static string Cirno(int script) => "Cirno — " + (script switch
    {
        128 => L("voo normal", "normal flight"),
        129 => L("movimento lateral 1", "side movement 1"),
        130 => L("movimento lateral 2", "side movement 2"),
        131 => L("pose de ataque", "attack pose"),
        132 => L("aparição e voo", "appearance and flight"),
        133 => L("pose lateral 1", "side pose 1"),
        134 => L("pose lateral 2", "side pose 2"),
        135 => L("entrada na pose de ataque", "attack pose transition"),
        _ => Unknown(script)
    });

    private static string StageThree(int script) => script switch
    {
        12 => L("Fragmento de gelo — efeito em arco", "Ice fragment — arc effect"),
        15 => L("Fada grande vermelha — voo", "Large red fairy — flight"),
        16 => L("Fada grande marrom — voo", "Large brown fairy — flight"),
        64 => L("Hong Meiling — voo normal", "Hong Meiling — normal flight"),
        65 => L("Hong Meiling — inclinação", "Hong Meiling — lean"),
        67 => L("Hong Meiling — movimento lateral 1", "Hong Meiling — side movement 1"),
        68 => L("Hong Meiling — movimento lateral 2", "Hong Meiling — side movement 2"),
        69 => L("Hong Meiling — retorno ao voo 1", "Hong Meiling — return to flight 1"),
        70 => L("Hong Meiling — retorno ao voo 2", "Hong Meiling — return to flight 2"),
        71 => L("Hong Meiling — giro", "Hong Meiling — spin"),
        _ => Unknown(script)
    };

    private static string LargeFairy(int script, bool extra)
    {
        return script switch
        {
            10 => extra ? L("Fada grande magenta — voo", "Large magenta fairy — flight") :
                L("Fada grande vermelha — voo", "Large red fairy — flight"),
            11 => extra ? L("Fada grande rosa — voo 1", "Large pink fairy — flight 1") :
                L("Fada grande marrom — voo 1", "Large brown fairy — flight 1"),
            12 => extra ? L("Fada grande rosa — voo 2", "Large pink fairy — flight 2") :
                L("Fada grande marrom — voo 2", "Large brown fairy — flight 2"),
            _ => Unknown(script)
        };
    }

    private static string Library(int script, SpriteAnimation animation, bool extra)
    {
        if (script is 10 or 11 or 12) return LargeFairy(script, extra);
        if (script == 64) return L("Koakuma — aparição e voo", "Koakuma — appearance and flight");
        string? effect = script switch
        {
            8 or 9 => L("Efeito luminoso multicolorido", "Multicolor light effect"),
            13 => L("Livro mágico amarelo", "Yellow magic book"),
            14 => L("Livro mágico vermelho", "Red magic book"),
            15 => L("Livro mágico magenta", "Magenta magic book"),
            16 or 17 or 18 => L("Círculo mágico", "Magic circle"),
            _ => null
        };
        if (effect != null) return effect + L(" — animação", " — animation");
        if (script is < 65 or > 71) return Unknown(script);
        return "Patchouli — " + (script switch
        {
            65 => L("voo normal", "normal flight"),
            66 => L("gesto de conjuração", "casting gesture"),
            67 => L("movimento lateral 1", "side movement 1"),
            68 => L("movimento lateral 2", "side movement 2"),
            69 => L("retorno ao voo 1", "return to flight 1"),
            70 => L("retorno ao voo 2", "return to flight 2"),
            71 when animation.Frames.Any(frame => frame.Cell == 87) => L("pose com vestido aberto — variante", "spread dress pose — variant"),
            71 => L("pose com vestido aberto", "spread dress pose"),
            _ => Unknown(script)
        });
    }

    private static string Sakuya(int script, bool stageSix) => "Sakuya — " + (script switch
    {
        128 => L("voo normal", "normal flight"),
        129 => L("movimento lateral 1", "side movement 1"),
        130 => L("movimento lateral 2", "side movement 2"),
        131 => L("retorno ao voo 1", "return to flight 1"),
        132 => L("retorno ao voo 2", "return to flight 2"),
        133 => L("desaparecimento", "disappearance"),
        134 => L("reaparição", "reappearance"),
        139 when stageSix => L("pose com braços levantados", "raised arms pose"),
        139 => L("pose de ataque 1", "attack pose 1"),
        140 => L("pose de ataque 2", "attack pose 2"),
        141 => L("alternar poses de ataque", "alternate attack poses"),
        142 => L("retorno da pose de ataque 1", "return from attack pose 1"),
        143 => L("retorno da pose de ataque 2", "return from attack pose 2"),
        144 => L("entrada na pose de ataque 1", "enter attack pose 1"),
        145 => L("entrada na pose de ataque 2", "enter attack pose 2"),
        146 => L("entrada rápida na pose de ataque 1", "quick enter attack pose 1"),
        147 => L("entrada rápida na pose de ataque 2", "quick enter attack pose 2"),
        148 => L("pose com braços levantados", "raised arms pose"),
        149 => L("levantar os braços 1", "raise arms 1"),
        150 => L("levantar os braços 2", "raise arms 2"),
        _ => Unknown(script)
    });

    private static string Vampire(int script, bool flandre)
    {
        string character = flandre ? "Flandre" : "Remilia";
        return character + " — " + (script switch
        {
            160 => L("voo normal", "normal flight"),
            161 => L("movimento lateral 1", "side movement 1"),
            162 => L("movimento lateral 2", "side movement 2"),
            163 => L("retorno ao voo 1", "return to flight 1"),
            164 => L("retorno ao voo 2", "return to flight 2"),
            165 => L("forma de morcego", "bat form"),
            166 => L("pose de ataque", "attack pose"),
            170 => L("ataque com arco de energia 1", "energy arc attack 1"),
            171 => L("ataque com arco de energia 2", "energy arc attack 2"),
            172 => L("início do ataque com arco", "arc attack opening"),
            173 => L("sequência do ataque com arco", "arc attack sequence"),
            174 => L("transição para ataque com arco", "transition to arc attack"),
            175 => L("final do ataque com arco", "arc attack ending"),
            176 => L("pose de ataque prolongada", "extended attack pose"),
            _ => Unknown(script)
        });
    }
}
