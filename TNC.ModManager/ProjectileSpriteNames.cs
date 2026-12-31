using System.IO;

namespace TNC.ModManager;

internal static class ProjectileSpriteNames
{
    private static string L(string pt, string en) => Loc.English ? en : pt;

    internal static bool IsCollectible(TextureEntry entry, int index) =>
        Path.GetFileNameWithoutExtension(entry.Name).Replace("_4k", "") == "etama3" && index is >= 0 and <= 13;

    internal static string? Name(TextureEntry entry, int index)
    {
        string stem = Path.GetFileNameWithoutExtension(entry.Name).Replace("_4k", "");
        if (IsCollectible(entry, index))
        {
            string item = (index % 7) switch
            {
                0 => L("P pequeno", "Small power"),
                1 => L("Pontos", "Point item"),
                2 => L("P grande", "Large power"),
                3 => L("B — Bomba", "B — Bomb"),
                4 => L("F — Poder máximo", "F — Full power"),
                5 => L("1UP — Vida extra", "1UP — Extra life"),
                _ => L("Estrela de bônus", "Bonus star")
            };
            return index < 7 ? item : L("Indicador: ", "Indicator: ") + item;
        }
        return stem switch
        {
            "etama3" => index switch
            {
                <= 29 => L("Bala redonda", "Round bullet"),
                <= 45 => L("Bala em anel", "Ring bullet"),
                <= 61 => L("Bala oval", "Oval bullet"),
                <= 77 => L("Esfera luminosa", "Glowing orb"),
                <= 93 => L("Kunai", "Kunai"),
                <= 109 => L("Cristal", "Crystal"),
                <= 117 => L("Esfera grande", "Large orb"),
                <= 121 => L("Chama vermelha", "Red flame"),
                <= 129 => L("Adaga luminosa", "Glowing dagger"),
                <= 134 => L("Efeito de impacto em anel", "Ring impact effect"),
                <= 139 => L("Brilho circular", "Circular glow"),
                <= 145 => L("Brilho irregular", "Irregular glow"),
                _ => L("Feixe de laser", "Laser beam")
            },
            "etama3_2" => index < 16 ? L("Feixe de laser adicional", "Additional laser beam") :
                L("Esfera de brilho adicional", "Additional glow orb"),
            "etama4" => index switch
            {
                <= 3 => L("Efeito circular colorido", "Colored circular effect"),
                4 => L("Halo escuro", "Dark halo"),
                5 => L("Vórtice", "Vortex"),
                6 => L("Brilho branco", "White glow"),
                <= 10 => L("Partícula branca", "White particle"),
                <= 14 => L("Partícula vermelha", "Red particle"),
                <= 18 => L("Partícula verde", "Green particle"),
                <= 22 => L("Partícula azul", "Blue particle"),
                23 => L("Explosão escura", "Dark burst"),
                _ => L("Efeito quadrado", "Square effect")
            },
            _ => null
        };
    }
}
