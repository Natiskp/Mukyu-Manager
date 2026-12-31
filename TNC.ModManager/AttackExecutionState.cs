namespace TNC.ModManager;

// A bounded data preview state. Local registers and the projectile
// configuration are kept separately so calls can restore their caller.
internal sealed class AttackExecutionState
{
    internal Dictionary<int, double> Variables { get; set; }
    internal int Slot { get; private set; }
    internal int Interval { get; private set; }
    internal double OffsetX { get; private set; }
    internal double OffsetY { get; private set; }
    internal bool ShootingDisabled { get; private set; }
    internal bool Approximate { get; private set; }
    internal int[]? EffectInts { get; private set; }
    internal float[]? EffectFloats { get; private set; }
    private readonly Random? random;
    private double phaseTimer;

    internal AttackExecutionState(int difficulty, int playerRoute = 0, Random? random = null)
    {
        this.random = random;
        Variables = new()
        {
            [-10013] = difficulty switch { 1 => 0, 2 => 1, 4 => 2, 8 => 3, _ => 4 },
            [-10014] = 16, [-10015] = 192, [-10016] = 100, [-10017] = 0, [-10018] = 192, [-10019] = 384,
            [-10020] = 0, [-10021] = Math.PI / 2, [-10023] = 284,
            [-10025] = playerRoute
        };
        for (int register = -10012; register <= -10001; register++) Variables[register] = 0;
    }

    internal void AdvanceTime(int frames) => phaseTimer += Math.Max(0, frames);

    internal double? Resolve(double encoded) => encoded == -10022 ? phaseTimer : AttackProjectileData.IsVariable(encoded)
        ? Variables.TryGetValue((int)encoded, out double value) ? value : null : encoded;

    internal void Set(int variable, double? value)
    {
        if (!AttackProjectileData.IsVariable(variable)) return;
        if (variable == -10022)
        {
            if (value.HasValue && double.IsFinite(value.Value)) phaseTimer = value.Value;
            return;
        }
        if (value.HasValue && double.IsFinite(value.Value)) Variables[variable] = value.Value;
        else Variables.Remove(variable);
    }

    internal void Apply(AttackEclInstruction command)
    {
        var args = command.Arguments;
        double? I(int index) => Resolve(args[index]);
        double? F(int index) => Resolve(command.Float(index));
        double Sample() => random?.NextDouble() ?? .5;
        if (args.Length >= 2 && command.Opcode is >= 4 and <= 9)
        {
            double? result = command.Opcode switch
            {
                4 => I(1), 5 => F(1),
                6 => I(1) is double range ? Math.Truncate(range * Sample()) : null,
                7 when args.Length >= 3 => I(1) is double span ? Math.Truncate(span * Sample()) + I(2) : null,
                8 => F(1) * Sample(),
                9 when args.Length >= 3 => F(1) * Sample() + F(2),
                _ => null
            };
            if (command.Opcode >= 6) Approximate = true;
            Set(args[0], result);
        }
        else if (args.Length >= 1 && command.Opcode is >= 10 and <= 12)
            Set(args[0], Resolve(-10015 - (command.Opcode - 10)));
        else if (args.Length >= 5 && command.Opcode == 25)
        {
            double? dx = F(3) - F(1), dy = F(4) - F(2);
            Set(args[0], dx.HasValue && dy.HasValue ? Math.Atan2(dy.Value, dx.Value) : null);
        }
        else if (args.Length >= 3 && command.Opcode is >= 13 and <= 17 or >= 20 and <= 24)
        {
            bool floating = command.Opcode >= 20;
            double? lhs = floating ? F(1) : I(1), rhs = floating ? F(2) : I(2);
            int operation = floating ? command.Opcode - 20 : command.Opcode - 13;
            double? result = operation switch
            {
                0 => lhs + rhs, 1 => lhs - rhs, 2 => lhs * rhs,
                3 when rhs.HasValue && rhs.Value != 0 => lhs / rhs,
                4 when rhs.HasValue && rhs.Value != 0 => lhs % rhs, _ => null
            };
            Set(args[0], floating || !result.HasValue ? result : Math.Truncate(result.Value));
        }
        else if (args.Length >= 1 && command.Opcode is 18 or 19)
            Set(args[0], I(0) + (command.Opcode == 18 ? 1 : -1));
        else if (args.Length >= 1 && command.Opcode == 26)
            Set(args[0], Resolve(args[0]) is double previousAngle ? Math.IEEERemainder(previousAngle, Math.PI * 2) : null);
        else if (command.Opcode == 111 && args.Length >= 1)
            Set(-10024, I(0));
        else if (command.Opcode == 112 && args.Length >= 1)
            Set(-10022, I(0));
        else if (command.Opcode is 76 or 77 && args.Length == 1)
            Interval = Math.Clamp((int)(I(0) ?? 30), 0, 3600);
        else if (command.Opcode == 78) ShootingDisabled = true;
        else if (command.Opcode == 79) ShootingDisabled = false;
        else if (command.Opcode == 200 && args.Length >= 2)
        {
            // New Classic's extended scripts use a polar offset for nearby emissions.
            double angle = F(0) ?? 0, radius = F(1) ?? 0;
            OffsetX = Math.Cos(angle) * radius;
            OffsetY = Math.Sin(angle) * radius;
            Approximate = true;
        }
        else if (command.Opcode == 81 && args.Length >= 2)
        {
            OffsetX = F(0) ?? 0;
            OffsetY = F(1) ?? 0;
            Approximate |= !F(0).HasValue || !F(1).HasValue;
        }
        else if (command.Opcode == 82 && args.Length >= 8)
        {
            EffectInts = Enumerable.Range(0, 4).Select(index => (int)(I(index) ?? -1)).ToArray();
            EffectFloats = Enumerable.Range(4, 4).Select(index => (float)(F(index) ?? 0)).ToArray();
            Approximate |= Enumerable.Range(0, 4).Any(index => I(index) == null) ||
                Enumerable.Range(4, 4).Any(index => F(index) == null);
        }
        else if (command.Opcode == 87 && args.Length == 1)
            Slot = (int)(I(0) ?? 0);
    }
}
