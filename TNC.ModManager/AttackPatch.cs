using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace TNC.ModManager;

public sealed record AttackChange(int Stage, int CommandOffset, int Opcode, int FieldOffset, int OriginalBits, int NewBits, string OriginalHash);

internal static class AttackPatch
{
    internal const string PatchName = "attack-patch.json";

    internal static string StageFile(int stage) => stage == 0 ? "ecltutorial.ecl" : $"ecldata{stage}.ecl";

    internal static AttackFields Field(int opcode, int offset) => AttackProjectileData.IsLaser(opcode) ? offset switch
    {
        4 => AttackFields.Angle, 8 => AttackFields.Speed, 20 => AttackFields.Length, 24 => AttackFields.Width,
        28 => AttackFields.Warmup, 32 => AttackFields.Duration, 36 => AttackFields.Fade, _ => AttackFields.None
    } : AttackProjectileData.IsBullet(opcode) ? offset switch
    {
        4 => AttackFields.Count, 8 => AttackFields.Layers, 12 => AttackFields.Speed, 16 => AttackFields.LastSpeed,
        20 => AttackFields.Angle, 24 => AttackFields.Spacing, _ => AttackFields.None
    } : AttackFields.None;

    internal static List<AttackChange> Read(string path)
    {
        var changes = JsonSerializer.Deserialize<List<AttackChange>>(File.ReadAllText(path)) ?? throw new InvalidDataException(path);
        Validate(changes);
        return changes;
    }

    internal static void Validate(IReadOnlyCollection<AttackChange> changes)
    {
        var keys = new HashSet<(int, int, int)>();
        foreach (var change in changes)
        {
            var field = Field(change.Opcode, change.FieldOffset);
            if (change.Stage is < 0 or > 7 || change.CommandOffset < 16 ||
                change.OriginalHash == null || change.OriginalHash.Length != 64 || !change.OriginalHash.All(Uri.IsHexDigit) ||
                field == AttackFields.None || change.OriginalBits == change.NewBits ||
                !keys.Add((change.Stage, change.CommandOffset, change.FieldOffset)))
                throw new InvalidDataException(Loc.English ? "Invalid attack patch." : "Alteração de ataque inválida.");
            float value = BitConverter.Int32BitsToSingle(change.NewBits);
            bool valid = field switch
            {
                AttackFields.Count => change.NewBits is >= 1 and <= 512,
                AttackFields.Layers => change.NewBits is >= 1 and <= 128,
                AttackFields.Warmup or AttackFields.Duration or AttackFields.Fade => change.NewBits is >= 0 and <= 3600,
                AttackFields.Angle or AttackFields.Spacing => value is >= -100 and <= 100,
                AttackFields.Speed => value >= (AttackProjectileData.IsLaser(change.Opcode) ? -100 : 0) && value <= 100,
                AttackFields.LastSpeed => value is >= 0 and <= 100,
                AttackFields.Length => value is >= 1 and <= 4096,
                AttackFields.Width => value is >= 1 and <= 512,
                _ => false
            };
            if (!valid) throw new InvalidDataException(Loc.English ? "Invalid attack parameter." : "Parâmetro de ataque inválido.");
        }
        foreach (var stage in changes.GroupBy(change => change.Stage))
            if (stage.Select(change => change.OriginalHash).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
                throw new InvalidDataException(StageFile(stage.Key));
    }

    internal static byte[] Apply(byte[] original, int stage, IReadOnlyCollection<AttackChange> changes)
    {
        Validate(changes);
        if (changes.Count == 0) return (byte[])original.Clone();
        string hash = Convert.ToHexString(SHA256.HashData(original));
        if (changes.Any(change => change.Stage != stage || !hash.Equals(change.OriginalHash, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException((Loc.English ? "Attack mod uses a different game script: " : "O mod de ataques usa uma versão diferente do script: ") + StageFile(stage));
        var script = AttackStage.Read(original, stage);
        var commands = script.Patterns.Where(pattern => !pattern.PreviewOnly).ToDictionary(pattern => pattern.Offset);
        var output = (byte[])original.Clone();
        foreach (var change in changes)
        {
            int offset = change.CommandOffset + 12 + change.FieldOffset;
            if (!commands.TryGetValue(change.CommandOffset, out var command) || command.Opcode != change.Opcode ||
                (command.DynamicFields & Field(change.Opcode, change.FieldOffset)) != 0 ||
                offset < 0 || offset > original.Length - 4 || BitConverter.ToInt32(original, offset) != change.OriginalBits)
                throw new InvalidDataException(StageFile(stage) + $" / {change.CommandOffset:X}");
            BitConverter.GetBytes(change.NewBits).CopyTo(output, offset);
        }
        return output;
    }
}
