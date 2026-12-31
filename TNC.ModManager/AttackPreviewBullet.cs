using System.Windows;

namespace TNC.ModManager;

internal sealed class AttackPreviewBullet(Point origin, Vector velocity, double born, AttackSpritePose? sprite,
    AttackBulletEffect? effect = null, double speedScale = 1, AttackSpritePose? frozenSprite = null, bool directional = false, double? launchAngle = null, AttackSpritePose? redirectedSprite = null, bool canRedirect = false, int spriteType = -1, bool curseSeed = false, AttackSpritePose? nextColorSprite = null)
{
    internal Point Position { get; private set; } = origin;
    internal double Born { get; } = born;
    internal bool Directional { get; } = directional;
    internal bool LargeProjectile => spriteType is >= 6 and <= 9;
    internal bool StationarySmallProjectile => spriteType is >= 0 and <= 5 && speed == 0;
    internal bool IsCurseSeed { get; private set; } = curseSeed;
    internal double FacingAngle => angle;
    // Dagger and kunai textures point downward in the original atlas.
    internal double RotationDegrees => angle * 180 / Math.PI - 90;
    internal AttackSpritePose? Sprite { get; private set; } = sprite;
    private Vector velocity = velocity;
    private double angle = launchAngle ?? Math.Atan2(velocity.Y, velocity.X);
    private double speed = velocity.Length;
    private readonly double initialAngle = launchAngle ?? Math.Atan2(velocity.Y, velocity.X);
    internal bool CanRedirect { get; private set; } = canRedirect;
    private double age;
    private double? outsideSince;
    private int turns, bounces;
    private bool frozen;
    private double scatterEnd;
    private Vector scatterAcceleration;

    internal void Redirect(double direction)
    {
        angle = direction;
        velocity = Direction(angle) * speed;
        CanRedirect = false;
        if (redirectedSprite != null) Sprite = redirectedSprite;
    }

    internal void ReleaseLattice(double direction) => LaunchStationary(direction, nextColorSprite);

    internal void ReleaseCurse(double direction, AttackSpritePose? releasedSprite)
    {
        IsCurseSeed = false;
        LaunchStationary(direction, releasedSprite);
    }

    private void LaunchStationary(double direction, AttackSpritePose? releasedSprite)
    {
        if (releasedSprite != null) Sprite = releasedSprite;
        angle = direction;
        speed = .01;
        velocity = Direction(direction) * speed;
        scatterAcceleration = Direction(direction) * .01;
        scatterEnd = age + 120;
    }

    internal void Freeze()
    {
        frozen = true;
        velocity = new Vector();
        speed = 0;
        if (frozenSprite != null) Sprite = frozenSprite;
    }

    internal void Scatter(double direction)
    {
        frozen = false;
        scatterEnd = age + 220;
        scatterAcceleration = Direction(direction) * .01;
        if (frozenSprite != null) Sprite = frozenSprite;
    }

    internal bool IsExpired(double time)
    {
        bool outside = Position.X < -20 || Position.Y < -20 || Position.X > 404 || Position.Y > 468;
        if (!outside)
        {
            outsideSince = null;
            return false;
        }
        if ((effect?.Flags & 0x1c0) == 0 && (effect?.Flags & 0xc00) == 0) return true;
        if (effect == null) return true;
        outsideSince ??= time;
        return time - outsideSince.Value >= 256;
    }

    internal void Advance(double time, double speedMultiplier = 1)
    {
        speedMultiplier *= speedScale;
        double targetAge = Math.Max(0, time - Born);
        if (frozen)
        {
            age = targetAge;
            return;
        }
        if (scatterEnd > age)
        {
            double step = Math.Min(targetAge, scatterEnd) - age;
            velocity += scatterAcceleration * step;
            Position += velocity * (step * speedMultiplier);
            age += step;
            speed = velocity.Length;
            angle = Math.Atan2(velocity.Y, velocity.X);
            if (age >= scatterEnd) effect = null;
        }
        if (effect == null)
        {
            Position += velocity * ((targetAge - age) * speedMultiplier);
            age = targetAge;
            return;
        }
        while (age < targetAge)
        {
            double step = Math.Min(1, targetAge - age);
            double nextAge = age + step;
            int flags = effect.Flags;
            if ((flags & 1) != 0 && age < 16)
            {
                velocity = Direction(angle) * (speed + 5 * (1 - age / 16));
            }
            else if ((flags & 0x10) != 0 && (effect.Duration <= 0 || age < effect.Duration))
            {
                double direction = effect.Second <= -999 ? initialAngle : effect.Second;
                if (Math.Abs(effect.First) <= 100 && double.IsFinite(direction))
                    velocity += Direction(direction) * effect.First * step;
                angle = Math.Atan2(velocity.Y, velocity.X);
                speed = velocity.Length;
            }
            else if ((flags & 0x20) != 0 && age < effect.Duration)
            {
                if (Math.Abs(effect.First) <= 100) speed = Math.Clamp(speed + effect.First * step, 0, 100);
                if (Math.Abs(effect.Second) <= 100) angle += effect.Second * step;
                velocity = Direction(angle) * speed;
            }
            else if ((flags & 1) != 0 && age < 17)
                velocity = Direction(angle) * speed;

            if ((flags & 0x1c0) != 0 && effect.Duration > 0 && turns < Math.Max(1, effect.Count))
            {
                double turnTime = effect.Duration * (turns + 1d);
                if (nextAge >= turnTime)
                {
                    if ((flags & 0x40) != 0) angle += effect.First;
                    else if ((flags & 0x80) != 0) angle = Math.Atan2(384 - Position.Y, 192 - Position.X) + effect.First;
                    else angle = effect.First;
                    if (effect.Second >= 0 && effect.Second <= 100) speed = effect.Second;
                    turns++;
                    velocity = Direction(angle) * speed;
                }
                else velocity = Direction(angle) * (speed * Math.Clamp((turnTime - age) / effect.Duration, 0, 1));
            }
            Position += velocity * (step * speedMultiplier);
            if ((flags & 0xc00) != 0 && bounces < Math.Max(1, effect.Count))
            {
                bool hitX = Position.X < 0 || Position.X > 384;
                bool hitY = Position.Y < 0 || (flags & 0x400) != 0 && Position.Y > 448;
                if (hitX || hitY)
                {
                    Position = new Point(Math.Clamp(Position.X, 0, 384), hitY ? Math.Clamp(Position.Y, 0, 448) : Position.Y);
                    velocity = new Vector(hitX ? -velocity.X : velocity.X, hitY ? -velocity.Y : velocity.Y);
                    angle = Math.Atan2(velocity.Y, velocity.X);
                    bounces++;
                }
            }
            age = nextAge;
        }
    }

    private static Vector Direction(double angle) => new(Math.Cos(angle), Math.Sin(angle));
}
