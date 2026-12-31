using System.Windows;

namespace TNC.ModManager;

internal enum AttackEventKind { CancelProjectiles, CancelLaser, FreezeBullets, ScatterBullets, RotateLaser, AimLaser, MoveLaser, ForgetLaserSlots, PauseProjectiles, ResumeProjectiles, RedirectTimeStoppedProjectiles, SeedCurseBalls, ReleaseCurseBalls, EnableLatticeRelease, DisableLatticeRelease }
internal sealed record AttackEvent(int Tick, int Order, AttackEventKind Kind, int Value = 0, int EmitterId = 0, double X = 0, double Y = 0);
internal sealed record AttackSpawnedActor(int EmitterId, int StartTick, int EndTick, AttackMotionPath Motion);
internal sealed record AttackTrace(AttackPattern[] Shots, AttackMovement[] Movements, bool Limited,
    AttackEvent[]? Events = null, string[]? Uninterpreted = null, int? EndTick = null, int? RemovalTick = null, AttackSpawnedActor[]? SpawnedActors = null)
{
    internal static AttackTrace Build(AttackEclInstruction[][] routines, int root,
        IReadOnlyCollection<AttackPattern> catalogue, int difficulty, int playerRoute, int seed, int maxFrames = 1200, bool showSpawnedActors = false)
    {
        int maxInstructions = maxFrames * 20000 / 1200, maxShots = maxFrames * 2;
        var byOffset = catalogue.GroupBy(pattern => pattern.Offset).ToDictionary(group => group.Key, group => group.First());
        var indices = routines.Select(routine => routine.Select((command, index) => (command.Offset, index))
            .ToDictionary(pair => pair.Offset, pair => pair.index)).ToArray();
        var shots = new List<AttackPattern>();
        var moves = new List<AttackMovement>();
        var spawnedActors = new List<AttackSpawnedActor>();
        var events = new List<AttackEvent>();
        var uninterpreted = new HashSet<string>();
        var random = new Random(seed);
        int executed = 0, sequence = 0, nextEmitter = 0;
        bool limited = false;
        int? rootEndTick = null, rootRemovalTick = null;

        bool WithinLimits(int time, int depth)
        {
            bool within = time <= maxFrames && depth <= 16 && executed < maxInstructions && shots.Count < maxShots;
            if (!within) limited = true;
            return within;
        }

        void AddShot(AttackPattern pattern, int time, int emitterId, bool special = false)
        {
            if (time > maxFrames || shots.Count >= maxShots) { limited = true; return; }
            if (!byOffset.ContainsKey(pattern.Offset)) return;
            int shift = time - pattern.Tick;
            shots.Add(pattern with
            {
                Tick = time,
                EmissionOrder = sequence++,
                EmitterId = emitterId,
                RepeatUntil = special ? Math.Min(maxFrames, pattern.RepeatUntil + shift) : time,
                Laser = pattern.Laser is AttackLaser laser ? laser with { Rotation = 0, RotationStart = laser.RotationStart + shift } : null
            });
        }

        // Separate active shooters for spawned helpers; ordinary ECL calls
        // keep the enemy's shooter and restore the caller's local registers.
        void RunEmitter(int startRoutine, int startTime, int spawnDepth, Point initialPosition, double initialZ = 0, int? initialLife = null, IReadOnlyDictionary<int, double>? inheritedRegisters = null)
        {
            if (!WithinLimits(startTime, spawnDepth) || startRoutine < 0 || startRoutine >= routines.Length) return;
            int emitterId = nextEmitter++;
            bool removed = false;
            bool straightHelper = spawnDepth > 0 && routines[startRoutine].Any(command => command.Opcode == 45) &&
                !routines[startRoutine].Any(command => command.Opcode is >= 43 and <= 66 && command.Opcode != 45);
            var localMoves = new List<AttackMovement>();
            AttackMotionPath? cachedMotion = null;
            var state = new AttackExecutionState(difficulty, playerRoute, random);
            if (inheritedRegisters != null)
            {
                foreach (var (register, value) in inheritedRegisters)
                    if (register is >= -10012 and <= -10001 or -10100 or -10101) state.Set(register, value);
                // These two extra registers are used by the New Classic polar patterns.
                if (state.Resolve(-10100) == null) state.Set(-10100, random.NextDouble() * Math.Tau - Math.PI);
                if (state.Resolve(-10101) == null) state.Set(-10101, 0);
            }
            Point? absoluteOrigin = null;
            int absoluteOriginTick = -1;
            void AddEmission(AttackPattern pattern, int time, bool special = false)
            {
                if (pattern.OriginX == null && absoluteOriginTick == time && absoluteOrigin is Point origin)
                    pattern = pattern with { OriginX = (float)origin.X, OriginY = (float)origin.Y, OffsetX = 0, OffsetY = 0 };
                AddShot(pattern, time, emitterId, special);
            }
            Point PositionAt(int time)
            {
                if (localMoves.Count == 0) return initialPosition;
                if (cachedMotion == null || cachedMotion.EndTick < time)
                    cachedMotion = AttackMovementPreview.Build(localMoves, Math.Min(maxFrames, time + 60), initialPosition, startTime);
                return cachedMotion.At(time);
            }
            void UpdatePosition(int time)
            {
                var position = PositionAt(time);
                state.Set(-10015, position.X);
                state.Set(-10016, position.Y);
                state.Set(-10021, Math.Atan2(384 - position.Y, 192 - position.X));
                state.Set(-10023, (new Point(192, 384) - position).Length);
            }
            state.Set(-10017, initialZ);
            if (initialLife.HasValue) state.Set(-10024, initialLife.Value);
            UpdatePosition(startTime);
            var activeLasers = new Dictionary<int, (int Expires, double Angle, Point Origin, AttackLaser Data, int Born, float Speed)>();
            AttackPattern? shooter = null;
            int nextInterval = int.MaxValue;
            int repeatedFunction = -1;
            Point starCenter = initialPosition;
            double starRotation = 0;

            var curseEmitters = new List<AttackPreviewBullet>();
            int curseShotCursor = 0;
            var curseRandom = new Random(seed);

            int CountCurseEmitters(int time)
            {
                // Reuse the projectile motion model for the ECL's test for active large shots.
                for (; curseShotCursor < shots.Count; curseShotCursor++)
                {
                    var shot = shots[curseShotCursor];
                    if (shot.EmitterId != emitterId || shot.Laser != null || shot.Sprite is < 6 or > 9) continue;
                    Point origin = shot.OriginX is float x && shot.OriginY is float y ? new Point(x, y) : PositionAt(shot.Tick);
                    if (shot.OriginX == null)
                        origin = new Point(Math.Clamp(origin.X, 32, 352), Math.Clamp(origin.Y, 32, 416));
                    origin += new Vector(shot.OffsetX, shot.OffsetY);
                    foreach (var (angle, speed) in AttackProjectileData.BulletDirections(shot, origin, curseRandom))
                        curseEmitters.Add(new(origin, new Vector(Math.Cos(angle) * speed, Math.Sin(angle) * speed),
                            shot.Tick, null, shot.Effect, launchAngle: angle));
                }
                curseEmitters.RemoveAll(bullet =>
                {
                    bullet.Advance(time);
                    return bullet.IsExpired(time);
                });
                return curseEmitters.Count;
            }

            void EmitStarSegments(AttackPattern pattern, int time, bool lasers)
            {
                // The engine's extended star attack emits each segment from two offset octagons.
                Point center = PositionAt(time);
                double rotation = random.NextDouble() * Math.Tau;
                bool normal = difficulty is 1 or 2;
                for (int side = 0; side < 2; side++)
                for (int vertex = 0; vertex < 8; vertex++)
                {
                    double baseAngle = rotation + side * Math.PI / 8 + vertex * Math.PI / 4;
                    Point origin = center + new Vector(Math.Cos(baseAngle), Math.Sin(baseAngle)) * 32;
                    for (int segment = 0; segment < 3; segment++)
                    {
                        double angle = baseAngle + segment * (side == 0 ? Math.PI / 4 : -Math.PI / 4);
                        float length = segment == 2 ? 480 : 112;
                        if (lasers && pattern.Laser is AttackLaser data)
                        {
                            float visibleLength = normal ? length : 440;
                            AddEmission(pattern with
                            {
                                OriginX = (float)origin.X, OriginY = (float)origin.Y, OffsetX = 0, OffsetY = 0,
                                Angle = (float)angle,
                                Laser = data with { StartOffset = 0, EndOffset = visibleLength, Length = visibleLength,
                                    Warmup = 60 + segment * 16, Duration = 90 - segment * 16, Rotation = 0 }
                            }, time);
                        }
                        else if (!lasers)
                            AddEmission(pattern with { OriginX = (float)origin.X, OriginY = (float)origin.Y, OffsetX = 0, OffsetY = 0 }, time);
                        origin += new Vector(Math.Cos(angle), Math.Sin(angle)) * length;
                    }
                }
            }
            void AdvanceExtended(int from, int to)
            {
                if (repeatedFunction != 2 || shooter == null) return;
                for (int frame = from; frame < to && frame <= maxFrames && shots.Count < maxShots; frame++)
                {
                    int step = (int)(state.Resolve(-10003) ?? 0);
                    int duration = (int)(state.Resolve(-10004) ?? 0);
                    double radius = state.Resolve(-10008) ?? 0;
                    if (duration <= 0 || step >= duration)
                    {
                        repeatedFunction = -1;
                        break;
                    }
                    if (step == 0)
                    {
                        starCenter = PositionAt(frame);
                        starRotation = random.NextDouble() * Math.Tau;
                    }
                    if (step % 6 == 0)
                    {
                        double progress = (double)step / duration;
                        double segment = (step % 30) / 30d;
                        var center = starCenter + (new Point(192, 384) - starCenter) * (progress * .1);
                        double turn = starRotation + (step / 30) * Math.Tau * 2 / 5;
                        for (int ray = 0; ray < 5; ray++)
                        {
                            double a = turn + ray * Math.Tau * 2 / 5, b = a + Math.Tau * 2 / 5;
                            var start = new Vector(Math.Cos(a), Math.Sin(a)) * radius;
                            var finish = new Vector(Math.Cos(b), Math.Sin(b)) * radius;
                            Point origin = center + start + (finish - start) * segment;
                            AddEmission(shooter with
                            {
                                OriginX = (float)origin.X, OriginY = (float)origin.Y,
                                OffsetX = 0, OffsetY = 0,
                                Angle = (float)((progress + .5) * Math.PI / 3 - ray * (progress + .5) * Math.PI / 6),
                                Speed = shooter.Speed + (float)random.NextDouble() * shooter.LastSpeed,
                                DynamicFields = shooter.DynamicFields | AttackFields.Angle
                            }, frame);
                        }
                    }
                    state.Set(-10003, step + 1);
                }
            }
            void Advance(int from, int to)
            {
                AdvanceExtended(from, to);
                if (state.Interval <= 0 || nextInterval == int.MaxValue) return;
                while (nextInterval < to && nextInterval <= maxFrames && shots.Count < maxShots)
                {
                    if (nextInterval >= from && shooter != null)
                        AddEmission(shooter with { OffsetX = (float)state.OffsetX, OffsetY = (float)state.OffsetY }, nextInterval);
                    nextInterval += state.Interval;
                }
            }

            int Execute(int routine, int time, int depth)
            {
                if (routine < 0 || routine >= routines.Length || !WithinLimits(time, depth + spawnDepth)) return time;
                var instructions = routines[routine];
                int index = 0, localTime = 0;
                int comparison = 0;
                while (index < instructions.Length && !removed && WithinLimits(time, depth + spawnDepth))
                {
                    var command = instructions[index++];
                    int wait = Math.Max(0, command.Tick - localTime);
                    Advance(time, Math.Min(maxFrames + 1, time + wait));
                    state.AdvanceTime(wait);
                    time += wait;
                    localTime = command.Tick;
                    if (!WithinLimits(time, depth + spawnDepth)) break;
                    if (straightHelper && localMoves.Count > 0 && AttackMotionPath.OutsidePlayfield(PositionAt(time)))
                    {
                        removed = true;
                        return time;
                    }
                    executed++;
                    if ((command.Difficulty & difficulty) == 0) continue;
                    int op = command.Opcode;
                    var args = command.Arguments;
                    if (op == 95 || op is >= 10 and <= 12 || args.Any(value => value is -10015 or -10016 or -10021 or -10023 || BitConverter.Int32BitsToSingle(value) is -10015 or -10016 or -10021 or -10023))
                        UpdatePosition(time);
                    double? I(int i) => state.Resolve(args[i]);
                    double? F(int i) => state.Resolve(command.Float(i));
                    bool Condition(int operation, int comparisonValue) => operation switch
                    {
                        0 => comparisonValue < 0, 1 => comparisonValue <= 0, 2 => comparisonValue == 0,
                        3 => comparisonValue > 0, 4 => comparisonValue >= 0, 5 => comparisonValue != 0,
                        _ => false
                    };
                    bool Jump()
                    {
                        if (args.Length < 2 || !indices[routine].TryGetValue(command.Offset + args[1], out int target)) return false;
                        localTime = args[0];
                        index = target;
                        return true;
                    }

                    if (op == 1)
                    {
                        removed = true;
                        if (emitterId == 0) rootRemovalTick = time;
                        return time;
                    }
                    if (op == 36) return time;
                    if (op == 2)
                    {
                        if (!Jump()) { limited = true; break; }
                        continue;
                    }
                    if (op == 3 && args.Length >= 3)
                    {
                        double remaining = (I(2) ?? 1) - 1;
                        state.Set(args[2], remaining);
                        if (remaining > 0 && !Jump()) { limited = true; break; }
                        continue;
                    }
                    if (op is 27 or 28 && args.Length >= 2)
                    {
                        double? lhs = op == 27 ? I(0) : F(0);
                        double? rhs = op == 27 ? I(1) : F(1);
                        if (!lhs.HasValue || !rhs.HasValue) uninterpreted.Add("dynamic comparison");
                        comparison = (lhs ?? 0).CompareTo(rhs ?? 0);
                        continue;
                    }
                    if (op is >= 29 and <= 34)
                    {
                        if (Condition(op - 29, comparison) && !Jump()) { limited = true; break; }
                        continue;
                    }
                    if ((op == 35 || op is >= 37 and <= 42) && args.Length >= 3)
                    {
                        bool call = op == 35 || args.Length >= 5 && Condition(op - 37,
                            (I(3) ?? 0).CompareTo((double)args[4]));
                        if (!call) continue;
                        var saved = state.Variables;
                        state.Variables = new(saved);
                        state.Set(-10001, I(1));
                        state.Set(-10005, F(2));
                        time = Execute(args[0], time, depth + 1);
                        state.Variables = saved;
                        continue;
                    }
                    if (op == 95 && args.Length >= 1)
                    {
                        // A separately spawned enemy runs on its own clock.
                        var origin = PositionAt(time);
                        var childPosition = args.Length >= 3 ? new Point(F(1) ?? origin.X, F(2) ?? origin.Y) : origin;
                        // The spawn instruction packs the helper's life and item parameters
                        // into a pair of 16-bit fields. Some scripts use life as a repeat count.
                        int? childLife = args.Length >= 5 ? unchecked((short)(args[4] & 0xffff)) : null;
                        bool extendedHelper = repeatedFunction is 17 or 19 || inheritedRegisters != null ||
                            args[0] >= 0 && args[0] < routines.Length && routines[args[0]].Any(instruction => instruction.Opcode == 200);
                        RunEmitter(args[0], time, spawnDepth + depth + 1, childPosition,
                            args.Length >= 4 ? F(3) ?? 0 : 0, childLife is > 0 ? childLife : null,
                            extendedHelper ? state.Variables : null);
                        continue;
                    }

                    if (AttackProjectileData.IsBullet(op) && args.Length == 8 ||
                        AttackProjectileData.IsLaser(op) && args.Length == 13)
                    {
                        byOffset.TryGetValue(command.Offset, out var source);
                        var pattern = AttackProjectileData.Resolve(routine, command, instructions, difficulty, source?.EnemyAnimation, state);
                        if (pattern.Laser is AttackLaser laser)
                        {
                            var origin = PositionAt(time) + new Vector(pattern.OffsetX, pattern.OffsetY);
                            double angle = pattern.Angle + (pattern.Opcode == 86 ? Math.Atan2(384 - origin.Y, 192 - origin.X) : 0);
                            activeLasers[laser.Slot] = (time + laser.Warmup + laser.Duration + laser.Fade, angle, origin, laser, time, pattern.Speed);
                            AddEmission(pattern, time);
                        }
                        else
                        {
                            shooter = pattern;
                            if (!state.ShootingDisabled) AddEmission(pattern, time);

                        }
                        continue;
                    }
                    if (byOffset.TryGetValue(command.Offset, out var special) && special.PreviewOnly)
                    {
                        var pattern = AttackProjectileData.ResolveSpecial(routine, command, instructions, difficulty, special.Special);
                        if (special.Special == 2 && op == 121 && args.Length >= 2 && args[0] == 7 && args[1] == 0)
                            EmitStarSegments(pattern, time, lasers: true);
                        else AddEmission(pattern, time, true);
                        continue;
                    }
                    if (op == 121 && args.Length >= 2 && args[0] == 7 && args[1] == 1 && shooter != null)
                    {
                        EmitStarSegments(shooter, time, lasers: false);
                        continue;
                    }                    if (op == 121 && args.Length == 2 && args[0] == 1 && shooter != null)
                    {
                        // The extended firing instruction uses the configured shooter at a random position nearby.
                        double width = Math.Clamp(args[1], 0, 1024);
                        double x = (random.NextDouble() - .5) * width;
                        double y = (random.NextDouble() - .5) * width * .75;
                        AddEmission(shooter with
                        {
                            OffsetX = shooter.OffsetX + (float)x,
                            OffsetY = shooter.OffsetY + (float)y
                        }, time);
                        continue;
                    }
                    if (op == 121 && args.Length >= 2 && args[0] == 13 && shooter != null)
                    {
                        int count = Math.Clamp(args[1], 0, 64);
                        int step = (int)(state.Resolve(-10004) ?? 0);
                        double radius = state.Resolve(-10008) ?? 0;
                        double rotation = state.Resolve(-10007) ?? 0;
                        double aim = state.Resolve(-10006) ?? 0;
                        if (step % 6 == 0 && count > 0)
                        {
                            for (int ray = 0; ray < count; ray++)
                            {
                                double angle = rotation + ray * Math.Tau / count;
                                AddEmission(shooter with
                                {
                                    OriginX = (float)(192 + Math.Cos(angle) * radius),
                                    OriginY = (float)(224 + Math.Sin(angle) * radius),
                                    OffsetX = 0, OffsetY = 0, Angle = (float)(angle + aim),
                                    DynamicFields = shooter.DynamicFields | AttackFields.Angle
                                }, time);
                            }
                        }
                        state.Set(-10004, step + 1);
                        continue;
                    }
                    if (op == 121 && args.Length >= 1 && args[0] is 12 or 14 && shooter != null)
                    {
                        foreach (var beam in activeLasers.Values.Where(beam => beam.Expires > time))
                        {
                            var direction = new Vector(Math.Cos(beam.Angle), Math.Sin(beam.Angle));
                            if (args[0] == 12)
                            {
                                var origin = PositionAt(time) + direction * 64;
                                AddEmission(shooter with { OriginX = (float)origin.X, OriginY = (float)origin.Y, OffsetX = 0, OffsetY = 0 }, time);
                            }
                            else
                            {
                                double end = beam.Data.EndOffset + beam.Speed * (time - beam.Born);
                                double start = Math.Max(0, Math.Max(beam.Data.StartOffset, end - beam.Data.Length));
                                for (double distance = start; distance < end && distance - start < 4096; distance += 48)
                                {
                                    var origin = beam.Origin + direction * distance;
                                    AddEmission(shooter with { OriginX = (float)origin.X, OriginY = (float)origin.Y, OffsetX = 0, OffsetY = 0 }, time);
                                }
                            }
                        }
                        continue;
                    }
                    if (op == 122 && args.Length >= 1 && args[0] is 17 or 19)
                    {
                        repeatedFunction = args[0];
                        // The remaining runtime behavior of these NC callbacks is not yet known.
                        uninterpreted.Add($"122/{args[0]}");
                        continue;
                    }
                    if (op == 122 && args.Length >= 1 && args[0] == 15)
                    {
                        repeatedFunction = 15;
                        events.Add(new(time, sequence++, AttackEventKind.EnableLatticeRelease));
                        continue;
                    }
                    if (op == 122 && args.Length >= 1 && args[0] is -1 or 2)
                    {
                        if (repeatedFunction == 15) events.Add(new(time, sequence++, AttackEventKind.DisableLatticeRelease));
                        repeatedFunction = args[0];
                        if (args[0] == 2 && shooter == null) uninterpreted.Add("122/2");
                        continue;
                    }
                    if (op == 83)
                    {
                        activeLasers.Clear();
                        curseEmitters.Clear();
                        curseShotCursor = shots.Count;
                        events.Add(new(time, sequence++, AttackEventKind.CancelProjectiles));
                    }
                    else if (op == 92 && args.Length >= 1)
                    {
                        activeLasers.Remove(args[0]);
                        events.Add(new(time, sequence++, AttackEventKind.CancelLaser, args[0], emitterId));
                    }
                    else if (op is 88 or 89 && args.Length >= 2)
                    {
                        double angle = F(1) ?? 0;
                        if (activeLasers.TryGetValue(args[0], out var beam))
                        {
                            double baseAngle = op == 88 ? beam.Angle : Math.Atan2(384 - beam.Origin.Y, 192 - beam.Origin.X);
                            activeLasers[args[0]] = beam with { Angle = baseAngle + angle };
                        }
                        events.Add(new(time, sequence++, op == 88 ? AttackEventKind.RotateLaser : AttackEventKind.AimLaser, args[0], emitterId, angle));
                    }
                    else if (op == 90 && args.Length >= 3)
                    {
                        var position = PositionAt(time);
                        events.Add(new(time, sequence++, AttackEventKind.MoveLaser, args[0], emitterId,
                            position.X + (F(1) ?? 0), position.Y + (F(2) ?? 0)));
                    }
                    else if (op == 91 && args.Length >= 1)
                        comparison = activeLasers.TryGetValue(args[0], out var testedLaser) && time < testedLaser.Expires ? 0 : 1;
                    else if (op == 134)
                    {
                        activeLasers.Clear();
                        events.Add(new(time, sequence++, AttackEventKind.ForgetLaserSlots, EmitterId: emitterId));
                    }
                    else if (op == 121 && args.Length >= 2 && args[0] == 16 && args[1] is 0 or 1)
                    {
                        // The final Extra spell uses the boss's remaining life to select
                        // the ring speed, interval and position. With no simulated damage,
                        // the scripted rage timer still switches to the faster pattern.
                        double life = state.Resolve(-10024) ?? 6000;
                        double fraction = state.Resolve(-10022) >= 7200 ? 0 : Math.Clamp(life / 6000, 0, 1);
                        if (args[1] == 0)
                        {
                            state.Set(-10008, 2 - fraction);
                            state.Set(-10010, 40 + Math.Truncate(200 * fraction));
                        }
                        else
                        {
                            state.Set(-10007, 192 + (random.NextDouble() - .5) * (320 - 160 * fraction));
                            state.Set(-10008, 96 + (random.NextDouble() - .5) * (128 - 64 * fraction));
                        }
                    }
                    else if (op == 121 && args.Length >= 2 && args[0] == 8)
                    {
                        int count = CountCurseEmitters(time);
                        state.Set(-10004, count);
                        if (count > 0) events.Add(new(time, sequence++, AttackEventKind.SeedCurseBalls));
                    }
                    else if (op == 121 && args.Length >= 2 && args[0] == 9)
                        events.Add(new(time, sequence++, AttackEventKind.ReleaseCurseBalls));
                    else if (op == 121 && args.Length >= 2 && args[0] == 4 && args[1] is 0 or 1)
                        events.Add(new(time, sequence++, args[1] == 1 ? AttackEventKind.PauseProjectiles : AttackEventKind.ResumeProjectiles));
                    else if (op == 121 && args.Length >= 2 && args[0] == 4 && args[1] == 2)
                    {
                        events.Add(new(time, sequence++, AttackEventKind.RedirectTimeStoppedProjectiles, difficulty));
                        state.Set(-10002, 0);
                    }
                    else if (op == 121 && args.Length >= 2 && args[0] == 0 && args[1] is 0 or 1)
                        events.Add(new(time, sequence++, args[1] == 0 ? AttackEventKind.FreezeBullets : AttackEventKind.ScatterBullets));
                    else if (op is 121 or 122 && args.Length > 0 && !(op == 122 && args[0] == -1))
                        uninterpreted.Add($"{op}/{args[0]}");
                    else if (op is 123 or 130 or 131)
                        uninterpreted.Add(op.ToString());
                    if (op == 80 && shooter != null)
                        AddEmission(shooter with { OffsetX = (float)state.OffsetX, OffsetY = (float)state.OffsetY }, time);
                    if (op is >= 43 and <= 66)
                    {
                        var movementArgs = (int[])args.Clone();
                        int first = op is >= 52 and <= 64 ? 1 : 0;
                        for (int i = first; i < movementArgs.Length; i++)
                        {
                            double raw = command.Float(i);
                            if (AttackProjectileData.IsVariable(raw) && state.Resolve(raw) is double value && double.IsFinite(value))
                                movementArgs[i] = BitConverter.SingleToInt32Bits((float)value);
                        }
                        var move = new AttackMovement(routine, time, sequence++, op, command.Difficulty, movementArgs);
                        localMoves.Add(move);
                        cachedMotion = null;
                        if (spawnDepth == 0) moves.Add(move);
                    }
                    state.Apply(command);
                    if (op == 81)
                    {
                        absoluteOrigin = null;
                        // A common ECL idiom converts a world position to a relative shooting offset.
                        // Preserve that destination before the preview clamps the boss's movement.
                        bool IsPositionSubtraction(AttackEclInstruction instruction, float destination, float coordinate) =>
                            instruction.Tick == command.Tick && instruction.Opcode == 21 && instruction.Arguments.Length >= 3 &&
                            instruction.Arguments[0] == destination && instruction.Float(2) == coordinate;
                        if (args.Length >= 2 && index >= 3 &&
                            IsPositionSubtraction(instructions[index - 3], command.Float(0), -10015) &&
                            IsPositionSubtraction(instructions[index - 2], command.Float(1), -10016))
                        {
                            absoluteOrigin = PositionAt(time) + new Vector(state.OffsetX, state.OffsetY);
                            absoluteOriginTick = time;
                        }
                    }
                    if (op is 76 or 77)
                        nextInterval = state.Interval > 0
                            ? time + (op == 77 ? random.Next(1, state.Interval + 1) : state.Interval) : int.MaxValue;
                }
                return time;
            }

            int end = Execute(startRoutine, startTime, 0);
            if (emitterId == 0) rootEndTick = Math.Clamp(end, 0, maxFrames);
            if (!removed && shooter != null && state.Interval > 0)
                Advance(end, Math.Min(maxFrames + 1, end + 90));
            if (emitterId != 0)
            {
                if (showSpawnedActors && spawnDepth > 0 && localMoves.Count > 0 &&
                    routines[startRoutine].Any(command => command.Opcode == 97 && command.Arguments.Length > 0 &&
                        command.Arguments[0] == 160 && (command.Difficulty & difficulty) != 0))
                {
                    int actorEnd = Math.Clamp(end, startTime, maxFrames);
                    var actorMotion = AttackMovementPreview.Build(localMoves, actorEnd, initialPosition, startTime, actorEnd);
                    spawnedActors.Add(new(emitterId, startTime, actorEnd, actorMotion));
                }
                foreach (int index in Enumerable.Range(0, shots.Count).Where(index => shots[index].EmitterId == emitterId && shots[index].OriginX == null))
                {
                    var position = PositionAt(shots[index].Tick);
                    shots[index] = shots[index] with { OriginX = (float)position.X, OriginY = (float)position.Y };
                }
            }
        }

        RunEmitter(root, 0, 0, new Point(192, 100));
        return new(shots.OrderBy(shot => shot.Tick).ThenBy(shot => shot.EmissionOrder).ToArray(),
            moves.OrderBy(move => move.Tick).ThenBy(move => move.Offset).ToArray(), limited,
            events.OrderBy(item => item.Tick).ThenBy(item => item.Order).ToArray(), uninterpreted.Order().ToArray(), rootEndTick, rootRemovalTick, spawnedActors.ToArray());
    }
}
