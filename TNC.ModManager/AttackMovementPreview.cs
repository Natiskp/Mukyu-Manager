using System.Windows;

namespace TNC.ModManager;

internal sealed record AttackSpell(int Id, string Key, int Routine, byte Difficulty);
internal sealed record AttackMovement(int Routine, int Tick, int Offset, int Opcode, byte Difficulty, int[] Arguments)
{
    internal int Int(int index) => Arguments[index];
    internal float Float(int index) => BitConverter.Int32BitsToSingle(Arguments[index]);
}

internal sealed class AttackMotionPath(Point[] positions, int firstTick, bool hasMovement, bool partial, bool hasCommands, bool explicitExit = false)
{
    internal int FirstTick { get; } = firstTick;
    internal int EndTick => FirstTick + positions.Length - 1;
    internal bool HasMovement { get; } = hasMovement;
    internal bool Partial { get; } = partial;
    internal bool HasCommands { get; } = hasCommands;
    internal bool ExplicitExit { get; } = explicitExit;
    internal static bool OutsidePlayfield(Point point) => point.X < -32 || point.X > 416 || point.Y < -32 || point.Y > 480;
    internal Point At(double tick)
    {
        double index = Math.Clamp(tick - FirstTick, 0, positions.Length - 1);
        int before = (int)index;
        return before == positions.Length - 1 ? positions[before] :
            positions[before] + (positions[before + 1] - positions[before]) * (index - before);
    }
}

internal static class AttackMovementPreview
{
    internal static AttackMotionPath Build(IEnumerable<AttackMovement> commands, int lastShot, Point? initialPosition = null, int? initialTick = null, int? observedEnd = null)
    {
        var motion = commands.Where(command => command.Tick is >= 0 and <= 9000)
            .OrderBy(command => command.Tick).ThenBy(command => command.Offset).ToArray();
        int first = initialTick ?? (motion.Length == 0 ? 0 : motion[0].Tick);
        int last = motion.Length == 0 ? 0 : motion.Max(command =>
            command.Tick + (command.Opcode is >= 52 and <= 64 && command.Arguments.Length > 0
                ? Math.Clamp(command.Int(0), 0, 1800) : 0));
        last = Math.Min(9000, Math.Max(Math.Clamp(lastShot, 0, 9000), Math.Max(first, last + (motion.Length == 0 ? 0 : 90))));
        int normalEnd = last;
        if (motion.Length > 0 && observedEnd.HasValue) last = Math.Min(9000, Math.Max(last, observedEnd.Value));
        var points = new Point[last - first + 1];
        Point position = initialPosition ?? new Point(192, 100), origin = position, target = position;
        double angle = 0, speed = 0, acceleration = 0, angular = 0;
        int start = 0, duration = 0, easing = 0, next = 0;
        bool axisMode = false, partial = false, moved = false, explicitExit = false;
        Vector axisVelocity = new();
        Rect? bounds = null;
        Random random = new(32);

        static bool Literal(float value, double max) => float.IsFinite(value) && Math.Abs(value) <= max;
        static double Ease(double t, int kind) => kind switch
        {
            1 => 1 - (1 - t) * (1 - t),
            2 => 1 - Math.Pow(1 - t, 4),
            3 => t * t,
            4 => Math.Pow(t, 4),
            _ => t
        };
        void Interpolate(int tick, int frames, Point end, int mode)
        {
            start = tick;
            duration = Math.Clamp(frames, 0, 1800);
            origin = position;
            target = end;
            easing = mode;
            if (duration == 0) position = target;
            axisMode = false;
            speed = 0;
        }
        void StopInterpolation()
        {
            duration = 0;
            axisMode = false;
        }

        for (int tick = first; tick <= last; tick++)
        {
            if (tick > first)
            {
                if (duration > 0)
                {
                    double progress = Math.Clamp((tick - start) / (double)duration, 0, 1);
                    position = origin + (target - origin) * Ease(progress, easing);
                    if (progress >= 1) duration = 0;
                }
                else if (axisMode) position += axisVelocity;
                else
                {
                    position += new Vector(Math.Cos(angle) * speed, Math.Sin(angle) * speed);
                    angle += angular;
                    speed = Math.Clamp(speed + acceleration, -100, 100);
                }
                if (bounds is Rect box)
                    position = new(Math.Clamp(position.X, box.Left, box.Right), Math.Clamp(position.Y, box.Top, box.Bottom));
                position = new(Math.Clamp(position.X, -80, 464), Math.Clamp(position.Y, -80, 528));
            }
            while (next < motion.Length && motion[next].Tick == tick)
            {
                var command = motion[next++];
                int op = command.Opcode;
                int n = command.Arguments.Length;
                float F(int i) => command.Float(i);
                bool Pair(int i, double max) => n > i + 1 && Literal(F(i), max) && Literal(F(i + 1), max);
                switch (op)
                {
                    case 43 when Pair(0, 1024):
                        position = new(F(0), F(1));
                        if (bounds == null && AttackMotionPath.OutsidePlayfield(position)) explicitExit = true;
                        break;
                    case 44 when Pair(0, 100):
                        StopInterpolation(); axisMode = true; axisVelocity = new(F(0), F(1));
                        break;
                    case 45 when Pair(0, 100):
                        StopInterpolation(); angle = F(0); speed = F(1);
                        break;
                    case 46 when n >= 1 && Literal(F(0), 100):
                        StopInterpolation(); angular = F(0);
                        break;
                    case 47 when n >= 1 && Literal(F(0), 100):
                        StopInterpolation(); speed = F(0);
                        break;
                    case 48 when n >= 1 && Literal(F(0), 100):
                        StopInterpolation(); acceleration = F(0);
                        break;
                    case 49 or 50 when Pair(0, 100):
                        angle = F(0) + (F(1) - F(0)) * random.NextDouble();
                        partial = true;
                        break;
                    case 51 when Pair(0, 100):
                        StopInterpolation(); angle = Math.Atan2(384 - position.Y, 192 - position.X) + F(0); speed = F(1);
                        partial = true;
                        break;
                    case >= 52 and <= 55 when n >= 3 && Pair(1, 100):
                        Interpolate(tick, command.Int(0), position + new Vector(Math.Cos(F(1)), Math.Sin(F(1))) *
                            F(2) * Math.Clamp(command.Int(0), 0, 1800) / 2, op - 51);
                        break;
                    case >= 56 and <= 60 when n >= 3 && Pair(1, 1024):
                        if (bounds == null && AttackMotionPath.OutsidePlayfield(new Point(F(1), F(2)))) explicitExit = true;
                        Interpolate(tick, command.Int(0), new Point(F(1), F(2)), op - 56);
                        break;
                    case >= 61 and <= 64 when n >= 1:
                        Interpolate(tick, command.Int(0), position + new Vector(Math.Cos(angle), Math.Sin(angle)) *
                            speed * Math.Clamp(command.Int(0), 0, 1800) / 2, op - 60);
                        break;
                    case 65 when n >= 4 && Pair(0, 1024) && Pair(2, 1024) && F(2) >= F(0) && F(3) >= F(1):
                        bounds = new Rect(new Point(F(0), F(1)), new Point(F(2), F(3)));
                        break;
                    case 66:
                        bounds = null;
                        break;
                    default:
                        partial = true;
                        break;
                }
            }
            points[tick - first] = position;
            if (tick > first && (position - points[tick - first - 1]).LengthSquared > 0.00001) moved = true;
        }
        if (observedEnd.HasValue && last > normalEnd)
        {
            // Extend only far enough to see a real departure, without adding a long empty tail.
            int end = last;
            if (AttackMotionPath.OutsidePlayfield(points[^1]))
            {
                while (end > normalEnd && AttackMotionPath.OutsidePlayfield(points[end - first - 1])) end--;
                end = Math.Max(normalEnd, end);
            }
            else end = normalEnd;
            Array.Resize(ref points, end - first + 1);
        }
        return new(points, first, moved, partial, motion.Length > 0, explicitExit);
    }
}
