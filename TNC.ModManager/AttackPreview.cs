using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace TNC.ModManager;

internal sealed record AttackPreviewShot(AttackPattern Pattern, AttackSpritePose? Sprite, double SpeedScale = 1, AttackSpritePose? FrozenSprite = null, AttackSpritePose? RedirectedSprite = null, int SpecialPhase = 0, AttackSpritePose? LaserGlow = null, AttackSpritePose? NextColorSprite = null);

internal sealed class AttackPreview : FrameworkElement
{
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000d / 30) };
    private readonly Stopwatch clock = new();
    private AttackPreviewShot[] shots = [];
    private AttackEvent[] events = [];
    private int nextEventIndex;
    private AttackSpritePose? enemy;
    private AttackSpritePose? player;
    private AttackSpritePose? curseSeedSprite;
    private AttackSpritePose? curseReleasedSprite;
    private AttackMotionPath? movement;
    private AttackSpawnedActor[] spawnedActors = [];
    private bool previewWithoutShots;
    private bool allowEmitterExit;
    private int? emitterRemovalTick;
    private Point EmitterAt(double time)
    {
        Point position = movement?.At(firstTick + time % Math.Max(1, cycleLength)) ?? new Point(192, 100);
        if (allowEmitterExit) return position;
        // Preserve the visible area for bosses whose reconstructed movement is approximate.
        return new Point(Math.Clamp(position.X, 32, 352), Math.Clamp(position.Y, 32, 416));
    }


    internal void SetSprites(AttackSpritePose? emitter, AttackSpritePose? target)
    {
        enemy = emitter;
        player = target;

        InvalidateVisual();
    }
    private double tick;
    private double projectileClock;
    private bool projectilesPaused;
    private bool latticeRelease;
    private int nextShot;
    private int nextShotIndex;
    private int firstTick;
    private int cycleLength;
    private int previewInterval = 30;
    private readonly List<AttackPreviewBullet> bullets = [];
    private sealed record ActiveLaser(AttackPattern Pattern, AttackSpritePose? Sprite, Point Origin, double Angle, double Born, double SpeedScale, bool Registered = true, AttackSpritePose? Glow = null);
    private readonly List<ActiveLaser> beams = [];
    private Random random = new(17);
    internal bool Playing => timer.IsEnabled;
    internal double PlaybackRate { get; set; } = 1;
    internal double ProjectileSpeedMultiplier { get; set; } = 1;
    internal event Action<double, double>? ProgressChanged;
    private void ReportProgress() => ProgressChanged?.Invoke(tick % Math.Max(1, cycleLength) / 60d, cycleLength / 60d);

    internal AttackPreview()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        timer.Tick += (_, _) => Advance();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Pause(); };
        Unloaded += (_, _) => Pause();
    }

    internal void Configure(IEnumerable<AttackPreviewShot> values, int interval, AttackMotionPath? motion = null, bool allowWithoutShots = false, IEnumerable<AttackEvent>? attackEvents = null, bool observeShortAttacks = true, bool allowEmitterExit = false, int? emitterRemovalTick = null, AttackSpritePose? curseSeedSprite = null, AttackSpritePose? curseReleasedSprite = null, IEnumerable<AttackSpawnedActor>? spawnedActors = null)
    {
        shots = values.SelectMany(shot =>
        {
            int repetitions = shot.Pattern.Interval > 0 && shot.Pattern.RepeatUntil > shot.Pattern.Tick
                ? Math.Clamp(1 + (shot.Pattern.RepeatUntil - shot.Pattern.Tick) / shot.Pattern.Interval, 1, 200) : 1;
            return Enumerable.Range(0, repetitions).Select(index => shot with
            {
                Pattern = shot.Pattern with { Tick = shot.Pattern.Tick + index * shot.Pattern.Interval },
                SpecialPhase = index
            });
        }).OrderBy(shot => shot.Pattern.Tick).ThenBy(shot => shot.Pattern.EmissionOrder).ThenBy(shot => shot.Pattern.Offset).ToArray();
        events = (attackEvents ?? []).OrderBy(item => item.Tick).ThenBy(item => item.Order).ToArray();
        previewInterval = Math.Max(1, interval);
        movement = motion?.HasCommands == true ? motion : null;
        this.spawnedActors = (spawnedActors ?? []).ToArray();
        previewWithoutShots = allowWithoutShots;
        this.allowEmitterExit = allowEmitterExit;
        this.curseSeedSprite = curseSeedSprite;
        this.curseReleasedSprite = curseReleasedSprite;
        this.emitterRemovalTick = allowEmitterExit ? emitterRemovalTick : null;
        firstTick = shots.Length == 0 ? movement?.FirstTick ?? 0 : Math.Min(shots[0].Pattern.Tick, movement?.FirstTick ?? shots[0].Pattern.Tick);
        if (events.Length > 0) firstTick = Math.Min(firstTick, events[0].Tick);
        int endTick = Math.Max(shots.LastOrDefault()?.Pattern.Tick ?? firstTick, movement?.EndTick ?? firstTick);
        if (events.Length > 0) endTick = Math.Max(endTick, events[^1].Tick);
        if (this.spawnedActors.Length > 0) endTick = Math.Max(endTick, this.spawnedActors.Max(actor => actor.EndTick));
        int laserEnd = shots.Where(shot => shot.Pattern.Laser != null).Select(shot =>
            shot.Pattern.Tick + shot.Pattern.Laser!.Warmup + shot.Pattern.Laser.Duration + shot.Pattern.Laser.Fade)
            .DefaultIfEmpty(firstTick).Max();
        int cycleEnd = Math.Max(endTick, laserEnd) + previewInterval;
        if (observeShortAttacks && shots.Length > 0)
        {
            var bulletShots = shots.Where(shot => shot.Pattern.Laser == null).ToArray();
            if (bulletShots.Length > 0 && bulletShots[^1].Pattern.Tick - bulletShots[0].Pattern.Tick <= 120)
            {
                int lastShot = bulletShots[^1].Pattern.Tick;
                bool cancelled = events.Any(item => item.Kind == AttackEventKind.CancelProjectiles && item.Tick > lastShot);
                if (!cancelled)
                {
                    // Leave enough time to see a short burst expand across the playfield.
                    double slowestSpeed = bulletShots.SelectMany(shot =>
                    {
                        double scale = shot.SpeedScale * ProjectileSpeedMultiplier;
                        bool varies = shot.Pattern.Layers > 1 || shot.Pattern.Opcode is 74 or 75 or 201;
                        return varies ? new[] { shot.Pattern.Speed * scale, shot.Pattern.LastSpeed * scale }
                            : new[] { shot.Pattern.Speed * scale };
                    }).Where(speed => double.IsFinite(speed) && speed > 0).DefaultIfEmpty(0).Min();
                    int observationFrames = slowestSpeed > 0
                        ? (int)Math.Clamp(Math.Ceiling(320 / slowestSpeed), 180, 480) : 180;
                    cycleEnd = Math.Max(cycleEnd, lastShot + observationFrames);
                }
            }
        }
        cycleLength = Math.Max(1, cycleEnd - firstTick);
        Reset();
        if (shots.Length == 0 && !previewWithoutShots) Pause();
    }

    internal void Play()
    {
        if ((shots.Length == 0 && !previewWithoutShots) || Playing || !IsVisible) return;
        clock.Restart();
        timer.Start();
    }

    internal void Pause()
    {
        timer.Stop();
        clock.Reset();
    }

    internal void Reset()
    {
        random = new Random(17);
        tick = projectileClock = 0;
        projectilesPaused = false;
        latticeRelease = false;
        nextShotIndex = nextEventIndex = 0;
        nextShot = shots.Length == 0 ? int.MaxValue : shots[0].Pattern.Tick - firstTick;
        bullets.Clear();
        beams.Clear();
        SimulateTo(0);
        clock.Restart();
        ReportProgress();
        InvalidateVisual();
    }

    private void Advance()
    {
        double target = tick + Math.Min(clock.Elapsed.TotalSeconds * 60, 6) * PlaybackRate;
        clock.Restart();
        AdvanceTo(target);
    }

    private void AdvanceTo(double target)
    {
        if (target >= cycleLength)
        {
            target %= Math.Max(1, cycleLength);
            Reset();
        }
        SimulateTo(target);
        ReportProgress();
        InvalidateVisual();
    }

    private void AdvanceEntities(double target)
    {
        if (target <= tick) return;
        double elapsed = target - tick;
        tick = target;
        if (projectilesPaused) return;
        projectileClock += elapsed;
        beams.RemoveAll(beam => projectileClock - beam.Born >= beam.Pattern.Laser!.Warmup + beam.Pattern.Laser.Duration + beam.Pattern.Laser.Fade);
        bullets.RemoveAll(bullet =>
        {
            bullet.Advance(projectileClock, ProjectileSpeedMultiplier);
            return bullet.IsExpired(projectileClock);
        });
        if (latticeRelease) ReleaseLatticeProjectiles();
    }

    private void ReleaseLatticeProjectiles()
    {
        var large = bullets.Where(bullet => bullet.LargeProjectile).ToArray();
        if (large.Length == 0) return;
        Point center = EmitterAt(tick);
        foreach (var bullet in bullets.Where(bullet => bullet.StationarySmallProjectile))
        {
            foreach (var trigger in large)
            {
                if ((bullet.Position - trigger.Position).LengthSquared >= 64 * 64) continue;
                double triggerAngle = Math.Atan2(trigger.Position.Y - center.Y, trigger.Position.X - center.X);
                double bulletAngle = Math.Atan2(bullet.Position.Y - center.Y, bullet.Position.X - center.X);
                bullet.ReleaseLattice(triggerAngle + 2.2 * (bulletAngle - triggerAngle));
                break;
            }
        }
    }

    private void SimulateTo(double target)
    {
        while (true)
        {
            int eventTick = nextEventIndex < events.Length ? events[nextEventIndex].Tick - firstTick : int.MaxValue;
            int next = Math.Min(nextShot, eventTick);
            if (next > target) break;
            AdvanceEntities(next);
            if (eventTick < nextShot || eventTick == nextShot && events[nextEventIndex].Order < shots[nextShotIndex].Pattern.EmissionOrder)
            {
                ApplyEvent(events[nextEventIndex++]);
                continue;
            }
            var shot = shots[nextShotIndex];
            Spawn(shot.Pattern, nextShot, shot.Sprite, shot.SpeedScale, shot.FrozenSprite, shot.RedirectedSprite, shot.SpecialPhase, shot.LaserGlow, shot.NextColorSprite);
            nextShot = ++nextShotIndex == shots.Length ? int.MaxValue : shots[nextShotIndex].Pattern.Tick - firstTick;
        }
        AdvanceEntities(target);
    }

    private void ApplyEvent(AttackEvent item)
    {
        int laserIndex = beams.FindLastIndex(beam => beam.Registered && beam.Pattern.EmitterId == item.EmitterId && beam.Pattern.Laser?.Slot == item.Value);
        switch (item.Kind)
        {
            case AttackEventKind.PauseProjectiles:
                projectilesPaused = true;
                break;
            case AttackEventKind.ResumeProjectiles:
                projectilesPaused = false;
                break;
            case AttackEventKind.RedirectTimeStoppedProjectiles:
                bool easyOrNormal = item.Value is 1 or 2;
                int remaining = easyOrNormal ? 14 : 52;
                Point target = new(192, 384);
                foreach (var bullet in bullets)
                {
                    if (!bullet.CanRedirect || random.Next(4) != 0) continue;
                    double direction = easyOrNormal && (bullet.Position - target).Length > 128
                        ? Math.PI / 4 + random.NextDouble() * 3 * Math.PI / 4
                        : random.NextDouble() * Math.Tau;
                    bullet.Redirect(direction);
                    if (--remaining == 0) break;
                }
                break;
            case AttackEventKind.EnableLatticeRelease:
                latticeRelease = true;
                break;
            case AttackEventKind.DisableLatticeRelease:
                latticeRelease = false;
                break;
            case AttackEventKind.SeedCurseBalls:
                foreach (var source in bullets.Where(bullet => bullet.LargeProjectile).ToArray())
                {
                    if (bullets.Count >= 1800) break;
                    bullets.Add(new(source.Position, new Vector(), projectileClock, curseSeedSprite,
                        spriteType: 3, curseSeed: true));
                }
                break;
            case AttackEventKind.ReleaseCurseBalls:
                Point center = EmitterAt(tick);
                double rotation = random.NextDouble() * Math.Tau;
                foreach (var bullet in bullets.Where(bullet => bullet.IsCurseSeed))
                    bullet.ReleaseCurse(rotation + (bullet.Position - center).Length * Math.PI / 256, curseReleasedSprite);
                break;
            case AttackEventKind.CancelProjectiles:
                bullets.Clear();
                beams.Clear();
                break;
            case AttackEventKind.CancelLaser:
                if (laserIndex >= 0) beams.RemoveAt(laserIndex);
                break;
            case AttackEventKind.RotateLaser:
                if (laserIndex >= 0) beams[laserIndex] = beams[laserIndex] with { Angle = beams[laserIndex].Angle + item.X };
                break;
            case AttackEventKind.AimLaser:
                if (laserIndex >= 0)
                {
                    var beam = beams[laserIndex];
                    beams[laserIndex] = beam with { Angle = Math.Atan2(384 - beam.Origin.Y, 192 - beam.Origin.X) + item.X };
                }
                break;
            case AttackEventKind.MoveLaser:
                if (laserIndex >= 0) beams[laserIndex] = beams[laserIndex] with { Origin = new Point(item.X, item.Y) };
                break;
            case AttackEventKind.ForgetLaserSlots:
                for (int index = 0; index < beams.Count; index++)
                    if (beams[index].Pattern.EmitterId == item.EmitterId) beams[index] = beams[index] with { Registered = false };
                break;
            case AttackEventKind.FreezeBullets:
                foreach (var bullet in bullets) bullet.Freeze();
                break;
            case AttackEventKind.ScatterBullets:
                foreach (var bullet in bullets) bullet.Scatter(random.NextDouble() * Math.PI * 2);
                break;
        }
    }
    private void Spawn(AttackPattern shot, double born, AttackSpritePose? sprite, double speedScale, AttackSpritePose? frozenSprite, AttackSpritePose? redirectedSprite = null, int specialPhase = 0, AttackSpritePose? laserGlow = null, AttackSpritePose? nextColorSprite = null)
    {
        Point position = shot.OriginX is float x && shot.OriginY is float y ? new Point(x, y) : EmitterAt(born);
        Point emitter = position + new Vector(shot.OffsetX, shot.OffsetY);
        double projectileBorn = projectileClock;
        if (shot.Special == 1)
        {
            // The extended knife command alternates arc placement during the time stop.
            // Its phase advances once per scheduled emission, even while the bullets are frozen.
            Point target = new(192, 384);
            Vector towardTarget = target - emitter;
            Vector direction = towardTarget.Length > 0.001 ? towardTarget / towardTarget.Length : new Vector(0, 1);
            double side = specialPhase % 2 == 0 ? 1 : -1;
            int phase = Math.Clamp(specialPhase, 0, 9);
            Point center = emitter + towardTarget * ((9 - phase) / 18d) + direction * (256 * side);
            double arcAngle = Math.Atan2(-side * direction.Y, -side * direction.X);
            for (int way = 0; way < 9 && bullets.Count < 1800; way++)
            {
                double rotation = arcAngle + (way - 3.5) * Math.PI / 18;
                Point origin = center + new Vector(Math.Cos(rotation), Math.Sin(rotation)) * 256;
                double aimed = Math.Atan2(target.Y - origin.Y, target.X - origin.X);
                if (side < 0 && shot.Count == 1) aimed += (way - 4.5) * Math.PI / 18;
                for (int spread = 0; spread < shot.Count && bullets.Count < 1800; spread++)
                {
                    double angle = aimed + (spread - (shot.Count - 1) / 2d) * shot.Spacing;
                    bullets.Add(new(origin, new Vector(Math.Cos(angle) * shot.Speed, Math.Sin(angle) * shot.Speed), projectileBorn,
                        sprite, speedScale: speedScale, frozenSprite: frozenSprite, directional: true, launchAngle: angle,
                        redirectedSprite: redirectedSprite, canRedirect: shot.Color != 5, spriteType: shot.Sprite, nextColorSprite: nextColorSprite));
                }
            }
            return;
        }
        if (shot.Special == 2 && shot.Laser != null && shot.OriginX == null)
        {
            for (int ray = 0; ray < 16 && beams.Count < 128; ray++)
            {
                double angle = ray * Math.PI / 8;
                Point origin = emitter + new Vector(Math.Cos(angle), Math.Sin(angle)) * 32;
                beams.Add(new(shot, sprite, origin, angle, projectileBorn, speedScale, Glow: laserGlow));
            }
            return;
        }
        if (shot.Laser != null)
        {
            if (beams.Count >= 128) return;
            double beamAngle = shot.Angle;
            if (shot.Opcode == 86) beamAngle += Math.Atan2(384 - emitter.Y, 192 - emitter.X);
            int previous = beams.FindLastIndex(beam => beam.Registered && beam.Pattern.EmitterId == shot.EmitterId && beam.Pattern.Laser?.Slot == shot.Laser.Slot);
            if (previous >= 0) beams[previous] = beams[previous] with { Registered = false };
            beams.Add(new(shot, sprite, emitter, beamAngle, projectileBorn, speedScale, Glow: laserGlow));
            return;
        }
        foreach (var (angle, speed) in AttackProjectileData.BulletDirections(shot, emitter, random))
        {
            if (bullets.Count >= 1800) break;
            bullets.Add(new(emitter, new Vector(Math.Cos(angle) * speed, Math.Sin(angle) * speed), projectileBorn,
                sprite, shot.Effect, speedScale, frozenSprite, shot.Sprite is 2 or 4 or 5 or 8,
                launchAngle: angle, redirectedSprite: redirectedSprite, canRedirect: shot.Sprite is 6 or 7 or 8 or 9 && shot.Color != 5,
                spriteType: shot.Sprite, nextColorSprite: nextColorSprite));
        }
    }
    private void DrawSprite(DrawingContext dc, AttackSpritePose pose, Point position, double maximum)
    {
        var bitmap = pose.ImageAt(tick);
        double scale = Math.Min(1d / 3, maximum / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
        double width = bitmap.PixelWidth * scale, height = bitmap.PixelHeight * scale;
        dc.DrawImage(bitmap, new Rect(position.X - width / 2, position.Y - height / 2, width, height));
    }

    internal static double LaserGlowSize(AttackLaser data, double start, double elapsed)
    {
        // The origin remains illuminated only while the beam is attached to it.
        if (start >= 16 || elapsed >= data.Warmup + data.Duration + data.Fade) return 0;
        double charge = data.Warmup > 0 ? Math.Clamp(elapsed / data.Warmup, .25, 1) : 1;
        double fade = data.Fade > 0 ? Math.Clamp((data.Warmup + data.Duration + data.Fade - elapsed) / data.Fade, 0, 1) : 1;
        return Math.Clamp(data.Width * 1.15, 6, 64) * charge * fade * (1 - Math.Max(0, start) / 16);
    }

    private void DrawLaser(DrawingContext dc, ActiveLaser beam)
    {
        var data = beam.Pattern.Laser!;
        double elapsed = Math.Max(0, projectileClock - beam.Born);
        double angle = beam.Angle + data.Rotation * Math.Max(0, elapsed - (data.RotationStart - beam.Pattern.Tick));
        double width = data.Width;
        if (data.Warmup > 0 && elapsed < data.Warmup)
            width *= Math.Max(.04, elapsed / data.Warmup);
        if (data.Fade > 0 && elapsed > data.Warmup + data.Duration)
            width *= Math.Max(0, 1 - (elapsed - data.Warmup - data.Duration) / data.Fade);
        if (width <= 0) return;
        double end = data.EndOffset + beam.Pattern.Speed * beam.SpeedScale * ProjectileSpeedMultiplier * elapsed;
        double start = Math.Max(0, Math.Max(data.StartOffset, end - data.Length));
        double length = Math.Max(0, end - start);
        double glowSize = LaserGlowSize(data, start, elapsed);
        if (length <= 0 && glowSize <= 0) return;
        dc.PushTransform(new TranslateTransform(beam.Origin.X, beam.Origin.Y));
        dc.PushTransform(new RotateTransform(angle * 180 / Math.PI - 90));
        var rect = new Rect(-width / 2, start, width, length);
        if (beam.Sprite?.HasVisible == true)
            dc.DrawImage(beam.Sprite.ImageAt(tick), rect);
        else
        {
            dc.DrawRectangle(Brushes.MediumAquamarine, null, rect);
            dc.DrawRectangle(Brushes.White, null, new Rect(-width / 6, start, width / 3, length));
        }
        if (glowSize > 0 && beam.Glow?.HasVisible == true)
            dc.DrawImage(beam.Glow.ImageAt(tick), new Rect(-glowSize / 2, -glowSize / 2, glowSize, glowSize));
        dc.Pop(); dc.Pop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double scale = Math.Min(ActualWidth / 384, ActualHeight / 448);
        if (scale <= 0) return;
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(19, 20, 29)), null, new Rect(RenderSize));
        dc.PushTransform(new TranslateTransform((ActualWidth - 384 * scale) / 2, (ActualHeight - 448 * scale) / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        var area = new Rect(0, 0, 384, 448);
        dc.PushClip(new RectangleGeometry(area));
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(31, 33, 48)), new Pen(Brushes.SlateGray, 1), area);
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(48, 50, 66)), .5);
        for (int x = 32; x < 384; x += 32) dc.DrawLine(gridPen, new Point(x, 0), new Point(x, 448));
        for (int y = 32; y < 448; y += 32) dc.DrawLine(gridPen, new Point(0, y), new Point(384, y));
        if (emitterRemovalTick == null || firstTick + tick < emitterRemovalTick.Value)
        {
            if (enemy != null) DrawSprite(dc, enemy, EmitterAt(tick), 64);
            else dc.DrawEllipse(Brushes.MediumPurple, new Pen(Brushes.GhostWhite, 1), EmitterAt(tick), 9, 9);
        }
        if (enemy != null)
        {
            double scriptTick = firstTick + tick;
            foreach (var actor in spawnedActors)
                if (scriptTick >= actor.StartTick && scriptTick < actor.EndTick)
                    DrawSprite(dc, enemy, actor.Motion.At(scriptTick), 64);
        }
        if (player != null) DrawSprite(dc, player, new Point(192, 384), 42);
        else dc.DrawEllipse(Brushes.LightGray, null, new Point(192, 384), 4, 4);
        foreach (var beam in beams) DrawLaser(dc, beam);
        foreach (var bullet in bullets)
        {

            Point p = bullet.Position;
            if (bullet.Sprite != null && bullet.Sprite.HasVisible)
            {
                if (bullet.Directional) dc.PushTransform(new RotateTransform(bullet.RotationDegrees, p.X, p.Y));
                DrawSprite(dc, bullet.Sprite, p, 48);
                if (bullet.Directional) dc.Pop();
                continue;
            }
            dc.DrawEllipse(Brushes.MediumAquamarine, null, p, 3.3, 3.3);
            dc.DrawEllipse(Brushes.White, null, p, 1.2, 1.2);
        }
        dc.Pop(); dc.Pop(); dc.Pop();
    }
}
