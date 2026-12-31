using System.Windows;

namespace TNC.ModManager;

[Flags]
internal enum AttackFields
{
    None = 0, Count = 1, Layers = 2, Speed = 4, LastSpeed = 8, Angle = 16, Spacing = 32,
    Color = 64, Length = 128, Width = 256, Warmup = 512, Duration = 1024, Fade = 2048,
    Offset = 4096
}

internal sealed record AttackBulletEffect(int Flags, int Duration, int Count, float First, float Second);

internal sealed record AttackLaser(float StartOffset, float EndOffset, float Length, float Width,
    int Warmup, int Duration, int Fade, int Slot, float Rotation, int RotationStart);

internal sealed record AttackEclInstruction(int Offset, int Tick, int Opcode, byte Difficulty, int[] Arguments)
{
    internal float Float(int index) => BitConverter.Int32BitsToSingle(Arguments[index]);
}

internal static class AttackProjectileData
{
    internal static bool IsBullet(int opcode) => opcode is >= 67 and <= 75 or 201;
    internal static int BulletMode(int opcode) => opcode == 201 ? 8 : opcode - 67;
    internal static bool IsLaser(int opcode) => opcode is 85 or 86;

    internal static IEnumerable<(double Angle, double Speed)> BulletDirections(AttackPattern shot, Point emitter, Random random)
    {
        int ways = Math.Min(shot.Count, 128);
        int layers = Math.Min(shot.Layers, 32);
        int mode = BulletMode(shot.Opcode);
        for (int layer = 0; layer < layers; layer++)
        for (int way = 0; way < ways; way++)
        {
            double angle = shot.Angle;
            if (mode is 0 or 2 or 4) angle += Math.Atan2(384 - emitter.Y, 192 - emitter.X);
            angle += mode switch
            {
                0 or 1 => (way - (ways - 1) / 2d) * shot.Spacing,
                2 or 3 => Math.Tau * way / ways + layer * shot.Spacing,
                4 or 5 => Math.Tau * (way + .5) / ways,
                6 or 8 => (shot.Spacing - shot.Angle) * random.NextDouble(),
                _ => Math.Tau * way / ways + layer * shot.Spacing
            };
            double speed = layers <= 1 ? shot.Speed : shot.Speed + (shot.LastSpeed - shot.Speed) * layer / layers;
            if (mode is 7 or 8) speed = shot.Speed + (shot.LastSpeed - shot.Speed) * random.NextDouble();
            yield return (angle, speed);
        }
    }
    internal static bool IsVariable(double value) => (value is >= -10025 and <= -10001 or -10100 or -10101) && value == Math.Truncate(value);

    internal static AttackPattern Resolve(int routine, AttackEclInstruction firing, IReadOnlyList<AttackEclInstruction> instructions,
        int difficulty, int? enemyAnimation, AttackExecutionState? execution = null)
    {
        var state = execution ?? new AttackExecutionState(difficulty);
        if (execution == null)
        {
            int previousTick = 0;
            foreach (var command in instructions)
            {
                if (command.Offset >= firing.Offset) break;
                state.AdvanceTime(command.Tick - previousTick);
                previousTick = command.Tick;
                if ((command.Difficulty & difficulty) != 0) state.Apply(command);
            }
            state.AdvanceTime(firing.Tick - previousTick);
        }

        int slot = state.Slot, interval = state.Interval;
        double offsetX = state.OffsetX, offsetY = state.OffsetY;
        bool unresolved = state.Approximate || firing.Opcode == 201;
        bool shootingDisabled = state.ShootingDisabled;

        AttackFields fields = AttackFields.None;
        double Read(double raw, AttackFields field, double fallback, double min, double max)
        {
            if (IsVariable(raw)) fields |= field;
            double? value = state.Resolve(raw);
            if (!value.HasValue || !double.IsFinite(value.Value) || value.Value < min || value.Value > max)
            {
                unresolved = true;
                fields |= field;
                return fallback;
            }
            return value.Value;
        }
        int ReadInt(int index, AttackFields field, int fallback, int min, int max) =>
            (int)Read(firing.Arguments[index], field, fallback, min, max);
        float ReadFloat(int index, AttackFields field, float fallback, float min, float max) =>
            (float)Read(firing.Float(index), field, fallback, min, max);

        int sprite = unchecked((short)(firing.Arguments[0] & 0xffff));
        int color = unchecked((short)(firing.Arguments[0] >> 16));
        color = (int)Read(color, AttackFields.Color, 0, 0, 255);
        int count = 1, layers = 1;
        float speed, lastSpeed = 0, angle, spacing = 0;
        AttackLaser? laser = null;
        if (IsLaser(firing.Opcode))
        {
            angle = ReadFloat(1, AttackFields.Angle, 0, -100, 100);
            speed = ReadFloat(2, AttackFields.Speed, 0, -100, 100);
            float start = ReadFloat(3, AttackFields.Offset, 0, -2048, 2048);
            float end = ReadFloat(4, AttackFields.Offset, 0, -2048, 2048);
            float length = ReadFloat(5, AttackFields.Length, 400, 0, 4096);
            float width = ReadFloat(6, AttackFields.Width, 12, 0, 512);
            int warmup = ReadInt(7, AttackFields.Warmup, 30, 0, 3600);
            int duration = ReadInt(8, AttackFields.Duration, 120, 0, 3600);
            int fade = ReadInt(9, AttackFields.Fade, 15, 0, 3600);
            var rotation = instructions.FirstOrDefault(command => command.Offset > firing.Offset &&
                command.Opcode == 88 && command.Arguments.Length == 2 &&
                (command.Difficulty & difficulty) != 0 && command.Arguments[0] == slot);
            float rotationRate = rotation == null || IsVariable(rotation.Float(1)) || !float.IsFinite(rotation.Float(1))
                ? 0 : rotation.Float(1);
            laser = new(start, end, Math.Max(length, 1), Math.Max(width, 1), warmup, duration, fade, slot,
                rotationRate, rotation?.Tick ?? firing.Tick);
        }
        else
        {
            count = Math.Max(1, ReadInt(1, AttackFields.Count, 8, 0, 512));
            layers = Math.Max(1, ReadInt(2, AttackFields.Layers, 1, 0, 128));
            speed = ReadFloat(3, AttackFields.Speed, 2, 0, 100);
            lastSpeed = ReadFloat(4, AttackFields.LastSpeed, speed, 0, 100);
            angle = ReadFloat(5, AttackFields.Angle, 0, -100, 100);
            spacing = ReadFloat(6, AttackFields.Spacing, 0.2f, -100, 100);
        }
        int repeatUntil = firing.Tick;
        if (laser == null && execution == null)
        {
            var later = instructions.Where(command => command.Offset > firing.Offset && (command.Difficulty & difficulty) != 0).ToArray();
            var following = later.TakeWhile(command => !IsBullet(command.Opcode) && command.Opcode != 78).ToArray();
            var intervalChange = following.FirstOrDefault(command => command.Opcode is 76 or 77 && command.Arguments.Length == 1);
            if (intervalChange != null && intervalChange.Tick == firing.Tick && !IsVariable(intervalChange.Arguments[0]))
                interval = Math.Clamp(intervalChange.Arguments[0], 0, 3600);
            if (!shootingDisabled && interval > 0)
            {
                int stop = later.FirstOrDefault(command => IsBullet(command.Opcode) || command.Opcode == 78 ||
                    command.Opcode is 76 or 77 && command.Arguments.Length == 1 && command.Arguments[0] == 0)?.Tick
                    ?? later.LastOrDefault()?.Tick ?? firing.Tick + 120;
                repeatUntil = Math.Clamp(stop - 1, firing.Tick, firing.Tick + 600);
            }
        }
        AttackBulletEffect? effect = null;
        if (laser == null && firing.Arguments.Length >= 8)
        {
            int flags = firing.Arguments[7];
            if ((flags & 0xff1) != 0)
                effect = new(flags, state.EffectInts?[0] ?? -1, state.EffectInts?[1] ?? -1,
                    state.EffectFloats?[0] ?? 0, state.EffectFloats?[1] ?? -999);
        }
        return new(routine, firing.Offset, firing.Tick, firing.Opcode, sprite, color, count, layers, speed, lastSpeed,
            angle, spacing, interval, firing.Difficulty, enemyAnimation, fields, unresolved,
            (float)Math.Clamp(offsetX, -400, 400), (float)Math.Clamp(offsetY, -400, 400), laser, RepeatUntil: repeatUntil, Effect: effect);
    }

    internal static AttackPattern ResolveSpecial(int routine, AttackEclInstruction command,
        IReadOnlyList<AttackEclInstruction> instructions, int difficulty, int kind)
    {
        // These engine-specific functions have no ordinary firing parameters in the ECL.
        // Their previews are illustrative and are not serialized into mod drafts.
        var all = (AttackFields)int.MaxValue;
        if (kind == 1)
        {
            int stop = instructions.FirstOrDefault(item => item.Offset > command.Offset && item.Opcode == 122 &&
                item.Arguments.Length == 1 && item.Arguments[0] == -1 && (item.Difficulty & difficulty) != 0)?.Tick ?? command.Tick + 60;
            return new(routine, command.Offset, command.Tick, command.Opcode, 8, 3, difficulty is 1 or 2 ? 1 : 3,
                1, 2, 2, 0, MathF.PI / 6, 9, command.Difficulty, null, all, true, Special: 1,
                RepeatUntil: Math.Max(command.Tick, stop - 1));
        }
        float length = difficulty is 1 or 2 ? 112 : 440;
        var laser = new AttackLaser(0, length, length, difficulty is 1 or 2 ? 28 : 20, 60, 90, 16, -1, 0, command.Tick);
        return new(routine, command.Offset, command.Tick, command.Opcode, 1, difficulty is 1 or 2 ? 2 : 8, 8, 1,
            0, 0, 0, 0, 0, command.Difficulty, null, all, true, Laser: laser, Special: 2);
    }
}
