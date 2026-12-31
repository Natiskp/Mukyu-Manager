using System.IO;

namespace TNC.ModManager;

internal sealed record AttackPattern(int Routine, int Offset, int Tick, int Opcode, int Sprite, int Color,
    int Count, int Layers, float Speed, float LastSpeed, float Angle, float Spacing, int Interval, byte Difficulty, int? EnemyAnimation, AttackFields DynamicFields = AttackFields.None, bool Approximate = false, float OffsetX = 0, float OffsetY = 0, AttackLaser? Laser = null, int Special = 0, int RepeatUntil = 0, AttackBulletEffect? Effect = null, int EmissionOrder = 0, int EmitterId = 0, float? OriginX = null, float? OriginY = null)
{
    internal bool PreviewOnly => Special != 0;
    internal string DisplayName => Special switch
    {
        1 => Loc.English ? "Special knife emission (preview)" : "Emissão especial de facas (prévia)",
        2 => Loc.English ? "Special radial lasers (preview)" : "Lasers radiais especiais (prévia)",
        _ => PatternName(Opcode)
    };

    public string Label => (Loc.English ? "Attack group" : "Grupo de ataque") + $" {Routine + 1:00} • {Tick / 60d:0.00}s • " + PatternName(Opcode);

    internal static string PatternName(int opcode) => opcode switch
    {
        85 => Loc.English ? "Laser" : "Laser",
        86 => Loc.English ? "Aimed laser" : "Laser mirando no jogador",
        201 => Loc.English ? "Angular range (NC)" : "Faixa angular (NC)",
        _ => BulletPatternName(opcode)
    };
    private static string BulletPatternName(int opcode) => (opcode - 67) switch
    {
        0 => Loc.English ? "Aimed fan" : "Leque mirando no jogador",
        1 => Loc.English ? "Fan" : "Leque",
        2 => Loc.English ? "Aimed ring" : "Círculo mirando no jogador",
        3 => Loc.English ? "Ring" : "Círculo",
        4 => Loc.English ? "Offset aimed ring" : "Círculo alternado mirando",
        5 => Loc.English ? "Offset ring" : "Círculo alternado",
        6 => Loc.English ? "Random angle" : "Ângulo aleatório",
        7 => Loc.English ? "Random speed" : "Velocidade aleatória",
        _ => Loc.English ? "Random pattern" : "Padrão aleatório"
    };
}

internal sealed record AttackAnimationEvent(int Offset, byte Difficulty, int Script);
internal sealed record AttackAnimationLink(int Caller, int Target, int Offset, byte Difficulty, bool Callback);

internal sealed class AttackStage(byte[] original, AttackPattern[] patterns, IReadOnlyDictionary<int, int[]> enemyAnimations,
    StageFourAttackRoutes? routes, AttackAnimationEvent[][] animationEvents, AttackAnimationLink[] animationLinks,
    IReadOnlyDictionary<int, string> spellNames, AttackSpell[] spells, AttackMovement[] movements, AttackEclInstruction[][] projectileInstructions)
{
    internal AttackPattern[] Patterns { get; } = patterns;
    internal IReadOnlyDictionary<int, int[]> EnemyAnimations { get; } = enemyAnimations;
    internal StageFourAttackRoutes? Routes { get; } = routes;
    internal AttackSpell[] Spells { get; } = spells;
    internal AttackPattern ResolvePattern(AttackPattern pattern, int difficulty)
    {
        var instructions = projectileInstructions[pattern.Routine];
        var command = instructions.First(item => item.Offset == pattern.Offset);
        return pattern.PreviewOnly
            ? AttackProjectileData.ResolveSpecial(pattern.Routine, command, instructions, difficulty, pattern.Special)
            : AttackProjectileData.Resolve(pattern.Routine, command, instructions, difficulty, pattern.EnemyAnimation);
    }
    private readonly Dictionary<int, Dictionary<int, string>> spellsByDifficulty = [];
    private HashSet<int>? spellOnlyRoutines;

    internal bool IsSpellOnlyRoutine(int routine)
    {
        if (spellOnlyRoutines == null)
        {
            var owned = new HashSet<int>();
            foreach (var spell in Spells)
                owned.UnionWith(SpellRoutines(spell.Key, spell.Difficulty));
            var titles = Spells.Select(spell => spell.Routine).ToHashSet();
            bool Calls(AttackEclInstruction command) => command.Arguments.Length > 0 &&
                (command.Opcode == 35 || command.Opcode is >= 37 and <= 42 || command.Opcode == 95);
            // Practice wrappers call a spell title too; they are not ordinary
            // stage attacks even when their firing helpers use the FF mask.
            var practice = Enumerable.Range(0, projectileInstructions.Length).Where(index =>
                projectileInstructions[index].Any(command => Calls(command) && titles.Contains(command.Arguments[0])))
                .ToHashSet();
            var shared = new HashSet<int>();
            for (int index = 0; index < projectileInstructions.Length; index++)
            {
                if (owned.Contains(index) || practice.Contains(index)) continue;
                foreach (var command in projectileInstructions[index].Where(Calls))
                    if (owned.Contains(command.Arguments[0])) shared.Add(command.Arguments[0]);
            }
            owned.ExceptWith(shared);
            spellOnlyRoutines = owned;
        }
        return spellOnlyRoutines.Contains(routine);
    }

    internal string? SpellKey(int routine, int difficulty)
    {
        var routed = Routes?.SpellKey(routine);
        if (routed != null) return routed;
        if (!spellsByDifficulty.TryGetValue(difficulty, out var associations))
        {
            associations = Spells.Where(spell => (spell.Difficulty & difficulty) != 0)
                .GroupBy(spell => spell.Routine).Where(group => group.Select(spell => spell.Key).Distinct().Count() == 1)
                .ToDictionary(group => group.Key, group => group.First().Key);
            var proposed = new Dictionary<int, HashSet<string>>();
            foreach (var wrapper in animationLinks.Where(link => !link.Callback && (link.Difficulty & difficulty) != 0)
                .GroupBy(link => link.Caller))
            {
                string[] keys = wrapper.Select(link => associations.GetValueOrDefault(link.Target))
                    .OfType<string>().Concat(associations.TryGetValue(wrapper.Key, out var own) ? [own] : Array.Empty<string>())
                    .Distinct().ToArray();
                if (keys.Length != 1) continue;
                foreach (int target in wrapper.Select(link => link.Target).Append(wrapper.Key))
                {
                    if (!proposed.TryGetValue(target, out var candidates)) proposed[target] = candidates = [];
                    candidates.Add(keys[0]);
                }
            }
            foreach (var (target, keys) in proposed)
                if (keys.Count == 1) associations.TryAdd(target, keys.Single());
            spellsByDifficulty[difficulty] = associations;
        }
        return associations.GetValueOrDefault(routine);
    }

    internal AttackSpell[] SpellCatalog(int difficulty, int player, int shot)
    {
        var routeKeys = Routes?.SpellKeys(difficulty, player, shot).ToHashSet();
        return Spells.Where(spell => (spell.Difficulty & difficulty) != 0 &&
            (routeKeys == null || routeKeys.Contains(spell.Key)))
            .GroupBy(spell => spell.Key).Select(group => group.OrderBy(spell => spell.Id).First())
            .OrderBy(spell => spell.Id).ToArray();
    }

    internal int SpellEntryRoutine(AttackSpell title, int difficulty) =>
        Enumerable.Range(0, title.Routine).LastOrDefault(candidate =>
            projectileInstructions[candidate].Any(command => (command.Difficulty & difficulty) != 0 &&
                command.Arguments.Length > 0 && (command.Opcode == 35 || command.Opcode is >= 37 and <= 42) &&
                command.Arguments[0] == title.Routine), title.Routine);

    internal AttackTrace PreviewTrace(string? spellKey, IReadOnlyCollection<AttackPattern> commands, int difficulty,
        int playerRoute, int? routine = null, int seed = 17)
    {
        if (commands.Count == 0) return new([], [], false);
        int root = routine ?? commands.Min(command => command.Routine);
        if (routine == null && spellKey != null)
        {
            var title = Spells.FirstOrDefault(card => card.Key == spellKey && (card.Difficulty & difficulty) != 0);
            if (title != null) root = SpellEntryRoutine(title, difficulty);
        }
        int maxFrames = 1200;
        if (spellKey == "ST_ECLDATA7_EXEX3_0" && routine == null)
        {
            // The Heart spell's entrance and center position are set by its phase wrapper.
            root = Enumerable.Range(0, root).LastOrDefault(candidate =>
                projectileInstructions[candidate].Any(command => command.Opcode == 35 &&
                    (command.Difficulty & difficulty) != 0 && command.Arguments.Length > 0 && command.Arguments[0] == root) &&
                projectileInstructions[candidate].Any(command => command.Opcode == 115), root);
        }
        if (spellKey != null)
        {
            var spellRoutines = SpellRoutines(spellKey, difficulty);
            int duration = spellRoutines.Append(root).Distinct().SelectMany(index => projectileInstructions[index])
                .Where(command => command.Opcode == 115 && (command.Difficulty & difficulty) != 0 &&
                    command.Arguments.Length > 0 && command.Arguments[0] > 0 && command.Arguments[0] <= 9000)
                .Select(command => command.Arguments[0]).DefaultIfEmpty(0).Max();
            if (duration == 0)
            {
                // New Classic's added Extra spells set their timer in the preceding phase wrapper.
                duration = Enumerable.Range(0, root).Reverse()
                    .Select(index => projectileInstructions[index])
                    .Where(instructions => instructions.Any(command => command.Opcode == 35 &&
                        (command.Difficulty & difficulty) != 0 && command.Arguments.Length > 0 && command.Arguments[0] == root))
                    .Select(instructions => instructions.Where(command => command.Opcode == 115 &&
                        (command.Difficulty & difficulty) != 0 && command.Arguments.Length > 0 &&
                        command.Arguments[0] is > 0 and <= 9000).Select(command => command.Arguments[0]).LastOrDefault())
                    .FirstOrDefault(value => value > 0);
            }
            maxFrames = Math.Clamp(duration, maxFrames, 9000);
        }
        return AttackTrace.Build(projectileInstructions, root, commands, difficulty, playerRoute, seed, maxFrames,
            showSpawnedActors: spellKey == "ST_ECLDATA7_SUB39_0");
    }

    internal Dictionary<int, int> CommonAttackGroups(IEnumerable<AttackPattern> commands, int difficulty)
    {
        var ids = commands.Select(command => command.Routine).Distinct().ToHashSet();
        var parents = ids.ToDictionary(id => id, id => id);
        int Find(int id)
        {
            while (parents[id] != id) id = parents[id];
            return id;
        }
        void Merge(int left, int right)
        {
            left = Find(left); right = Find(right);
            if (left != right) parents[Math.Max(left, right)] = Math.Min(left, right);
        }
        var calls = ids.ToDictionary(id => id, id => projectileInstructions[id]
            .Where(command => (command.Difficulty & difficulty) != 0 && command.Arguments.Length > 0 &&
                (command.Opcode == 35 || command.Opcode is >= 37 and <= 42) && ids.Contains(command.Arguments[0]))
            .Select(command => command.Arguments[0]).Distinct().ToArray());
        bool Reaches(int from, int target)
        {
            var seen = new HashSet<int>();
            var pending = new Queue<int>();
            pending.Enqueue(from);
            while (pending.Count > 0)
            {
                int id = pending.Dequeue();
                if (id == target) return true;
                if (!seen.Add(id)) continue;
                foreach (int next in calls[id]) pending.Enqueue(next);
            }
            return false;
        }
        foreach (int caller in ids)
            foreach (int target in calls[caller])
                if (Reaches(target, caller)) Merge(caller, target);
        // A helper with exactly one calling attack belongs to that attack.
        // Shared helpers retain their own group.
        foreach (int target in ids)
        {
            var incoming = calls.Where(pair => pair.Value.Contains(target)).Select(pair => Find(pair.Key))
                .Where(root => root != Find(target)).Distinct().ToArray();
            if (incoming.Length == 1) Merge(incoming[0], target);
        }
        var result = new Dictionary<int, int>();
        foreach (var component in ids.GroupBy(Find))
        {
            var members = component.ToHashSet();
            int root = members.Where(member => !calls.Any(pair => members.Contains(pair.Key) && pair.Value.Contains(member)))
                .OrderBy(member => member).FirstOrDefault(component.Min());
            foreach (int member in members) result[member] = root;
        }
        return result;
    }

    internal sealed record CommonAttackContext(int Key, int Root, AttackPattern[] Commands);

    internal bool IsInactiveTransition(CommonAttackContext context, int difficulty)
    {
        if (context.Commands.Length != 1 || context.Commands[0].Routine != context.Root) return false;
        var pattern = context.Commands[0];
        var commands = projectileInstructions[context.Root].Where(command => (command.Difficulty & difficulty) != 0).ToArray();
        int index = Array.FindIndex(commands, command => command.Offset == pattern.Offset);
        if (index < 0 || commands.Take(index).LastOrDefault(command => command.Opcode is 78 or 79)?.Opcode != 78)
            return false;
        // A configured shot can be followed by a same-frame transition into a spell
        // which clears the shooting interval before that shot can ever be emitted.
        var sameFrame = commands.Skip(index + 1).TakeWhile(command => command.Tick == pattern.Tick).ToArray();
        int callIndex = Array.FindIndex(sameFrame, command => command.Opcode == 35 && command.Arguments.Length > 0);
        if (callIndex < 0 || sameFrame.Take(callIndex).Any(command => command.Opcode == 80 || AttackProjectileData.IsBullet(command.Opcode)))
            return false;
        int entry = sameFrame[callIndex].Arguments[0];
        var title = Spells.FirstOrDefault(spell => (spell.Difficulty & difficulty) != 0 && SpellEntryRoutine(spell, difficulty) == entry);
        if (title == null) return false;
        var setup = projectileInstructions[title.Routine].Where(command => command.Tick == 0 && (command.Difficulty & difficulty) != 0);
        return setup.Any(command => command.Opcode is 76 or 77 && command.Arguments.Length == 1 && command.Arguments[0] == 0);
    }

    internal CommonAttackContext[] CommonAttackContexts(AttackPattern[] common, AttackPattern[] available, int difficulty)
    {
        var groups = CommonAttackGroups(common, difficulty);
        var commonRoutines = groups.Keys.ToHashSet();
        var titleRoutines = Spells.Where(spell => (spell.Difficulty & difficulty) != 0)
            .Select(spell => spell.Routine).ToHashSet();
        bool Applies(AttackEclInstruction instruction) => (instruction.Difficulty & difficulty) != 0;
        bool Calls(AttackEclInstruction instruction) => Applies(instruction) && instruction.Arguments.Length > 0 &&
            (instruction.Opcode == 35 || instruction.Opcode is >= 37 and <= 42 || instruction.Opcode == 95);
        var spellEntries = titleRoutines.ToHashSet();
        for (int routine = 0; routine < projectileInstructions.Length; routine++)
            if (projectileInstructions[routine].Any(instruction => Calls(instruction) && instruction.Opcode != 95 && titleRoutines.Contains(instruction.Arguments[0])))
                spellEntries.Add(routine);

        // An attack may be started by a phase wrapper containing movement, calls and helper spawns,
        // without any firing instruction of its own. Keep the wrapper as the preview entry point.
        int EntryPoint(int root)
        {
            var candidates = Enumerable.Range(0, projectileInstructions.Length).Where(routine => routine != root &&
                !commonRoutines.Contains(routine) && !spellEntries.Contains(routine) && !IsSpellOnlyRoutine(routine) &&
                projectileInstructions[routine].Any(instruction => Applies(instruction) && instruction.Opcode is 97 or 115) &&
                projectileInstructions[routine].Any(instruction => Applies(instruction) && (instruction.Opcode == 35 || instruction.Opcode is >= 37 and <= 42) &&
                    instruction.Arguments.Length > 0 && instruction.Arguments[0] == root)).ToArray();
            return candidates.Length == 1 ? candidates[0] : root;
        }

        HashSet<int> Reachable(int root)
        {
            var routines = new HashSet<int> { root };
            var pending = new Queue<int>();
            pending.Enqueue(root);
            while (pending.Count > 0)
            {
                int routine = pending.Dequeue();
                foreach (var instruction in projectileInstructions[routine].Where(Calls))
                {
                    int target = instruction.Arguments[0];
                    if (target < 0 || target >= projectileInstructions.Length || spellEntries.Contains(target)) continue;
                    if (routines.Add(target)) pending.Enqueue(target);
                }
            }
            return routines;
        }

        var contexts = common.GroupBy(pattern => groups[pattern.Routine])
            .Select(group => (Key: group.Key, Root: EntryPoint(group.Key), Commands: group.ToArray()))
            .GroupBy(group => group.Root)
            .Select(group =>
            {
                var reachable = Reachable(group.Key);
                var commands = group.SelectMany(item => item.Commands)
                    .Concat(available.Where(pattern => reachable.Contains(pattern.Routine)))
                    .DistinctBy(pattern => pattern.Offset).OrderBy(pattern => pattern.Tick).ThenBy(pattern => pattern.Offset).ToArray();
                return new CommonAttackContext(group.Min(item => item.Key), group.Key, commands);
            }).OrderBy(group => group.Key).ToArray();

        // A shared firing routine may be invoked by several complete attack phases.
        // Keep the real phases, and suppress a redundant isolated entry only when
        // every direct caller is already represented by a complete context.
        var phaseEntries = TimelineEnemyRoutines();
        phaseEntries.UnionWith(animationLinks.Where(link => link.Callback && (link.Difficulty & difficulty) != 0)
            .Select(link => link.Target));
        bool Redundant(CommonAttackContext context)
        {
            if (phaseEntries.Contains(context.Root)) return false;
            var callers = Enumerable.Range(0, projectileInstructions.Length).Where(routine => routine != context.Root &&
                projectileInstructions[routine].Any(instruction => Calls(instruction) && instruction.Opcode != 95 && instruction.Arguments[0] == context.Root)).ToArray();
            bool separatelySpawned = projectileInstructions.Any(instructions => instructions.Any(instruction => Calls(instruction) &&
                instruction.Opcode == 95 && instruction.Arguments[0] == context.Root));
            if (separatelySpawned || callers.Length == 0) return false;
            var offsets = context.Commands.Select(pattern => pattern.Offset).ToHashSet();
            return callers.All(caller => contexts.Any(other => other.Root == caller && other.Root != context.Root &&
                offsets.IsSubsetOf(other.Commands.Select(pattern => pattern.Offset))));
        }
        return contexts.Where(context => !Redundant(context)).ToArray();
    }

    private HashSet<int> TimelineEnemyRoutines()
    {
        var result = new HashSet<int>();
        int offset = BitConverter.ToInt32(original, 4);
        while (offset >= 0 && offset + 8 <= original.Length)
        {
            int routine = BitConverter.ToInt16(original, offset + 2);
            int opcode = BitConverter.ToInt16(original, offset + 4);
            int size = BitConverter.ToUInt16(original, offset + 6);
            if (size < 8 || offset + size > original.Length) break;
            if (opcode is >= 0 and <= 7 && routine >= 0 && routine < projectileInstructions.Length)
                result.Add(routine);
            offset += size;
        }
        return result;
    }

    internal int[] RoutineAnimations(int routine, int difficulty) => animationEvents[routine]
        .Where(item => (item.Difficulty & difficulty) != 0).Select(item => item.Script).Distinct().ToArray();
    internal HashSet<int> SpellRoutines(string key, int difficulty, bool includeSpawned = true)
    {
        var titles = Spells.Where(spell => spell.Key == key && (spell.Difficulty & difficulty) != 0)
            .Select(spell => spell.Routine).Distinct().ToArray();
        var otherTitles = Spells.Where(spell => spell.Key != key && (spell.Difficulty & difficulty) != 0)
            .Select(spell => spell.Routine).ToHashSet();
        bool Calls(AttackEclInstruction command) => (command.Difficulty & difficulty) != 0 &&
            command.Arguments.Length > 0 && (command.Opcode == 35 || command.Opcode is >= 37 and <= 42 ||
                includeSpawned && command.Opcode == 95);
        var result = titles.ToHashSet();
        var pending = new Queue<int>(titles);
        // The wrapper immediately before the title is the stage's attack entry.
        // Later wrappers call the same title for Spell Practice.
        foreach (int title in titles)
        {
            int wrapper = Enumerable.Range(0, title).LastOrDefault(routine =>
                projectileInstructions[routine].Any(command => Calls(command) && command.Opcode != 95 && command.Arguments[0] == title), -1);
            if (wrapper >= 0 && result.Add(wrapper)) pending.Enqueue(wrapper);
        }
        while (pending.Count > 0)
        {
            int routine = pending.Dequeue();
            foreach (var command in projectileInstructions[routine].Where(Calls))
            {
                int target = command.Arguments[0];
                if (target < 0 || target >= projectileInstructions.Length || otherTitles.Contains(target)) continue;
                if (result.Add(target)) pending.Enqueue(target);
            }
        }
        return result;
    }

    internal AttackMotionPath Motion(string? spellKey, IEnumerable<AttackPattern> commands, int difficulty)
    {
        var routines = spellKey != null ? SpellRoutines(spellKey, difficulty, includeSpawned: false)
            : commands.Select(command => command.Routine).ToHashSet();
        var selected = movements.Where(move => routines.Contains(move.Routine) && (move.Difficulty & difficulty) != 0).ToArray();
        int lastShot = commands.Select(command => command.Tick).DefaultIfEmpty(0).Max();
        return AttackMovementPreview.Build(selected, lastShot);
    }
    private readonly Dictionary<int, HashSet<int>[]> inheritedByDifficulty = [];

    internal string? SpellKey(int routine) => Routes?.SpellKey(routine) ?? spellNames.GetValueOrDefault(routine);

    internal int[] EnemyCandidates(AttackPattern pattern, int difficulty)
    {
        bool Matches(byte mask) => (mask & difficulty) != 0;
        int? Before(int routine, int offset) => animationEvents[routine]
            .LastOrDefault(item => item.Offset <= offset && Matches(item.Difficulty))?.Script;
        if (Before(pattern.Routine, pattern.Offset) is int local) return [local];
        if (!inheritedByDifficulty.TryGetValue(difficulty, out var inherited))
        {
            inherited = animationEvents.Select(_ => new HashSet<int>()).ToArray();
            for (int pass = 0; pass < inherited.Length; pass++)
            {
                bool changed = false;
                foreach (var link in animationLinks)
                {
                    if (!Matches(link.Difficulty)) continue;
                    int? known = Before(link.Caller, link.Offset);
                    if (known.HasValue)
                        changed |= inherited[link.Target].Add(known.Value);
                    else
                    {
                        foreach (int script in inherited[link.Caller].ToArray())
                            changed |= inherited[link.Target].Add(script);
                        if (link.Callback)
                        {
                            foreach (var item in animationEvents[link.Caller].Where(item => Matches(item.Difficulty)))
                                changed |= inherited[link.Target].Add(item.Script);
                        }
                    }
                }
                if (!changed) break;
            }
            inheritedByDifficulty[difficulty] = inherited;
        }
        return inherited[pattern.Routine].ToArray();
    }

    internal static AttackStage Load(string data, int stage)
    {
        var directory = Directory.CreateTempSubdirectory("MukyuAttack-");
        try
        {
            string name = stage == 0 ? "ecltutorial.ecl" : $"ecldata{stage}.ecl";
            string path = Path.Combine(directory.FullName, name);
            TextureCatalog.Export(data, new TextureEntry("th06ST.dat", name), path);
            return Read(File.ReadAllBytes(path), stage);
        }
        finally { directory.Delete(true); }
    }

    internal static AttackStage Read(byte[] bytes, int stage = -1)
    {
        if (bytes.Length < 16) throw new InvalidDataException("ECL");
        int count = BitConverter.ToUInt16(bytes, 0);
        int timeline = BitConverter.ToInt32(bytes, 4);
        if (count is < 1 or > 4096 || 16 + count * 4 > bytes.Length || timeline > bytes.Length)
            throw new InvalidDataException("ECL");
        var result = new List<AttackPattern>();
        var animationIds = Enumerable.Range(0, count).Select(_ => new HashSet<int>()).ToArray();
        var calls = new List<(int Caller, int Target)>();
        var animationEvents = Enumerable.Range(0, count).Select(_ => new List<AttackAnimationEvent>()).ToArray();
        var animationLinks = new List<AttackAnimationLink>();
        var generalSpellKeys = new Dictionary<int, HashSet<string>>();
        var spells = new List<AttackSpell>();
        var movements = new List<AttackMovement>();
        var projectileInstructions = Enumerable.Range(0, count).Select(_ => new List<AttackEclInstruction>()).ToArray();
        var spellKeys = new Dictionary<int, string>();
        var callbacks = new Dictionary<int, HashSet<int>>();
        var shotComparisons = new HashSet<int>();
        var extendedSelectors = new HashSet<int>();
        for (int routine = 0; routine < count; routine++)
        {
            int start = BitConverter.ToInt32(bytes, 16 + routine * 4);
            int end = routine < count - 1 ? BitConverter.ToInt32(bytes, 20 + routine * 4) : timeline;
            if (start < 16 + count * 4 || end <= start || end > bytes.Length)
                throw new InvalidDataException("ECL routine");
            int interval = 0;
            int? enemyAnimation = null;
            for (int offset = start; offset + 12 <= end;)
            {
                int tick = BitConverter.ToInt32(bytes, offset);
                int opcode = BitConverter.ToUInt16(bytes, offset + 4);
                int size = BitConverter.ToUInt16(bytes, offset + 6);
                if (size < 12 || offset + size > end) throw new InvalidDataException("ECL instruction");
                if (opcode == 65535) break;
                int arg = offset + 12;
                if ((size - 12) % 4 == 0)
                    projectileInstructions[routine].Add(new(offset, tick, opcode, bytes[offset + 9],
                        Enumerable.Range(0, (size - 12) / 4).Select(index => BitConverter.ToInt32(bytes, arg + 4 * index)).ToArray()));
                if (opcode == 97 && size == 16 || opcode == 98 && size >= 16)
                {
                    int animation = opcode == 97 ? BitConverter.ToInt32(bytes, arg) : BitConverter.ToInt16(bytes, arg);
                    if (animation >= 0 && animation < 4096)
                    {
                        enemyAnimation = animation;
                        animationIds[routine].Add(animation);
                        animationEvents[routine].Add(new(offset, bytes[offset + 9], animation));
                    }
                }
                if (opcode == 35 && size >= 16)
                {
                    int target = BitConverter.ToInt32(bytes, arg);
                    if (target >= 0 && target < count) calls.Add((routine, target));
                }
                bool directCall = opcode == 35 || opcode is >= 37 and <= 42;
                bool callback = opcode is 108 or 109 or 114 or 116;
                if ((directCall || callback) && size >= 16)
                {
                    int target = BitConverter.ToInt32(bytes, arg);
                    if (target >= 0 && target < count)
                        animationLinks.Add(new(routine, target, offset, bytes[offset + 9], callback));
                }
                if (opcode == 93 && size >= 20)
                {
                    string key = System.Text.Encoding.ASCII.GetString(bytes, arg + 4, size - 16).Split('\0')[0];
                    if (key.StartsWith("ST_ECLDATA", StringComparison.Ordinal))
                    {
                        if (!generalSpellKeys.TryGetValue(routine, out var keys)) generalSpellKeys[routine] = keys = [];
                        keys.Add(key);
                        int id = BitConverter.ToInt16(bytes, arg + 2);
                        if (id >= 0) spells.Add(new(id, key, routine, bytes[offset + 9]));
                    }
                }
                if (stage == 4)
                {
                    if (opcode == 27 && size == 20 && BitConverter.ToInt32(bytes, arg) == -10025)
                        shotComparisons.Add(routine);
                    if (opcode is 114 or 116 && size == 16)
                    {
                        if (!callbacks.TryGetValue(routine, out var targets)) callbacks[routine] = targets = [];
                        targets.Add(BitConverter.ToInt32(bytes, arg));
                    }
                    if (opcode == 121 && size >= 20 && BitConverter.ToInt32(bytes, arg) == 3)
                        extendedSelectors.Add(routine);
                    if (opcode == 93 && size >= 20)
                    {
                        string key = System.Text.Encoding.ASCII.GetString(bytes, arg + 4, size - 16).Split('\0')[0];
                        if (key.StartsWith("ST_ECLDATA4_SUB", StringComparison.Ordinal)) spellKeys.TryAdd(routine, key);
                    }
                }
                if (opcode is >= 43 and <= 66 && (size - 12) % 4 == 0)
                    movements.Add(new(routine, tick, offset, opcode, bytes[offset + 9],
                        Enumerable.Range(0, (size - 12) / 4).Select(index => BitConverter.ToInt32(bytes, arg + 4 * index)).ToArray()));
                if (opcode is 76 or 77 && size == 16)
                    interval = Math.Clamp(BitConverter.ToInt32(bytes, arg), 0, 3600);
                if (AttackProjectileData.IsBullet(opcode) && size == 44 || AttackProjectileData.IsLaser(opcode) && size == 64)
                {
                    byte mask = bytes[offset + 9];
                    int difficulty = Enumerable.Range(0, 8).Select(bit => 1 << bit).FirstOrDefault(bit => (mask & bit) != 0);
                    result.Add(AttackProjectileData.Resolve(routine, projectileInstructions[routine][^1],
                        projectileInstructions[routine], difficulty, enemyAnimation));
                }
                if (stage == 5 && opcode == 122 && size == 16 && BitConverter.ToInt32(bytes, arg) == 5 ||
                    stage == 6 && opcode == 121 && size == 20 && BitConverter.ToInt32(bytes, arg) == 7 && BitConverter.ToInt32(bytes, arg + 4) == 0)
                {
                    byte mask = bytes[offset + 9];
                    int difficulty = Enumerable.Range(0, 8).Select(bit => 1 << bit).FirstOrDefault(bit => (mask & bit) != 0);
                    result.Add(AttackProjectileData.ResolveSpecial(routine, projectileInstructions[routine][^1],
                        projectileInstructions[routine], difficulty, stage == 5 ? 1 : 2));
                }
                offset += size;
            }
        }
        // A helper block can use the animation of its callers. Retain every
        // candidate so the preview can distinguish unambiguous and shared blocks.
        var inherited = animationIds.Select(ids => ids.ToHashSet()).ToArray();
        for (int pass = 0; pass < count; pass++)
        {
            bool changed = false;
            foreach (var (caller, target) in calls)
            {
                if (animationIds[target].Count > 0) continue;
                foreach (int id in inherited[caller].ToArray())
                    changed |= inherited[target].Add(id);
            }
            if (!changed) break;
        }
        // Associate a spell-title helper and its sibling firing helpers when
        // the wrapper has just one unambiguous spell title.
        var grouped = generalSpellKeys.Where(pair => pair.Value.Count == 1)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Single());
        var proposed = new Dictionary<int, HashSet<string>>();
        foreach (var wrapper in calls.GroupBy(link => link.Caller))
        {
            var keys = wrapper.Select(link => grouped.GetValueOrDefault(link.Target))
                .OfType<string>().Concat(grouped.TryGetValue(wrapper.Key, out var own) ? [own] : Array.Empty<string>())
                .Distinct().ToArray();
            if (keys.Length != 1) continue;
            foreach (int target in wrapper.Select(link => link.Target).Append(wrapper.Key))
            {
                if (!proposed.TryGetValue(target, out var candidates)) proposed[target] = candidates = [];
                candidates.Add(keys[0]);
            }
        }
        foreach (var (routine, keys) in proposed)
            if (keys.Count == 1) grouped.TryAdd(routine, keys.Single());

        return new(bytes, result.ToArray(), inherited.Select((ids, index) => (ids, index))
            .ToDictionary(item => item.index, item => item.ids.ToArray()),
            stage == 4 ? StageFourAttackRoutes.TryRead(count, calls, spellKeys, callbacks, shotComparisons, extendedSelectors) : null,
            animationEvents.Select(events => events.ToArray()).ToArray(), animationLinks.ToArray(), grouped, spells.ToArray(), movements.ToArray(), projectileInstructions.Select(items => items.ToArray()).ToArray());
    }

    internal static AttackPattern ApplyDraft(AttackPattern source, AttackPattern? draft)
    {
        if (draft == null || source.PreviewOnly) return source;
        bool CanEdit(AttackFields field) => (source.DynamicFields & field) == 0;
        AttackLaser? laser = source.Laser;
        if (laser != null && draft.Laser is AttackLaser saved)
            laser = laser with
            {
                Length = CanEdit(AttackFields.Length) ? saved.Length : laser.Length,
                Width = CanEdit(AttackFields.Width) ? saved.Width : laser.Width,
                Warmup = CanEdit(AttackFields.Warmup) ? saved.Warmup : laser.Warmup,
                Duration = CanEdit(AttackFields.Duration) ? saved.Duration : laser.Duration,
                Fade = CanEdit(AttackFields.Fade) ? saved.Fade : laser.Fade
            };
        return source with
        {
            Count = CanEdit(AttackFields.Count) ? draft.Count : source.Count,
            Layers = CanEdit(AttackFields.Layers) ? draft.Layers : source.Layers,
            Speed = CanEdit(AttackFields.Speed) ? draft.Speed : source.Speed,
            LastSpeed = CanEdit(AttackFields.LastSpeed) ? draft.LastSpeed : source.LastSpeed,
            Angle = CanEdit(AttackFields.Angle) ? draft.Angle : source.Angle,
            Spacing = CanEdit(AttackFields.Spacing) ? draft.Spacing : source.Spacing,
            Laser = laser
        };
    }

    internal AttackChange[] CreateChanges(int stage, IReadOnlyDictionary<int, AttackPattern> edits)
    {
        byte[] updated = CreateDraft(edits);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original));
        var changes = new List<AttackChange>();
        foreach (var pattern in Patterns.Where(pattern => edits.ContainsKey(pattern.Offset) && !pattern.PreviewOnly))
        {
            for (int field = 4; field <= 36; field += 4)
            {
                if (AttackPatch.Field(pattern.Opcode, field) == AttackFields.None) continue;
                int offset = pattern.Offset + 12 + field;
                int before = BitConverter.ToInt32(original, offset), after = BitConverter.ToInt32(updated, offset);
                if (before != after) changes.Add(new(stage, pattern.Offset, pattern.Opcode, field, before, after, hash));
            }
        }
        return changes.ToArray();
    }

    internal Dictionary<int, AttackPattern> LoadChanges(int stage, IReadOnlyCollection<AttackChange> changes)
    {
        if (changes.Count == 0) return [];
        var patched = Read(AttackPatch.Apply(original, stage, changes), stage);
        var offsets = changes.Select(change => change.CommandOffset).ToHashSet();
        return patched.Patterns.Where(pattern => offsets.Contains(pattern.Offset)).ToDictionary(pattern => pattern.Offset);
    }

    internal byte[] CreateDraft(IReadOnlyDictionary<int, AttackPattern> edits)
    {
        byte[] output = (byte[])original.Clone();
        foreach (var (offset, edit) in edits)
        {
            var source = Patterns.Single(pattern => pattern.Offset == offset);
            if (source.PreviewOnly) continue;
            var value = ApplyDraft(source, edit);
            void WriteInt(AttackFields field, int position, int before, int after, int min, int max)
            {
                if ((source.DynamicFields & field) != 0 || before == after) return;
                if (after < min || after > max) throw new InvalidDataException("ECL attack parameters");
                BitConverter.GetBytes(after).CopyTo(output, offset + 12 + position);
            }
            void WriteFloat(AttackFields field, int position, float before, float after, float min, float max)
            {
                if ((source.DynamicFields & field) != 0 || before == after) return;
                if (!float.IsFinite(after) || after < min || after > max) throw new InvalidDataException("ECL attack parameters");
                BitConverter.GetBytes(after).CopyTo(output, offset + 12 + position);
            }
            if (source.Laser is AttackLaser originalLaser && value.Laser is AttackLaser laser)
            {
                WriteFloat(AttackFields.Angle, 4, source.Angle, value.Angle, -100, 100);
                WriteFloat(AttackFields.Speed, 8, source.Speed, value.Speed, -100, 100);
                WriteFloat(AttackFields.Length, 20, originalLaser.Length, laser.Length, 1, 4096);
                WriteFloat(AttackFields.Width, 24, originalLaser.Width, laser.Width, 1, 512);
                WriteInt(AttackFields.Warmup, 28, originalLaser.Warmup, laser.Warmup, 0, 3600);
                WriteInt(AttackFields.Duration, 32, originalLaser.Duration, laser.Duration, 0, 3600);
                WriteInt(AttackFields.Fade, 36, originalLaser.Fade, laser.Fade, 0, 3600);
            }
            else
            {
                WriteInt(AttackFields.Count, 4, source.Count, value.Count, 1, 512);
                WriteInt(AttackFields.Layers, 8, source.Layers, value.Layers, 1, 128);
                WriteFloat(AttackFields.Speed, 12, source.Speed, value.Speed, 0, 100);
                WriteFloat(AttackFields.LastSpeed, 16, source.LastSpeed, value.LastSpeed, 0, 100);
                WriteFloat(AttackFields.Angle, 20, source.Angle, value.Angle, -100, 100);
                WriteFloat(AttackFields.Spacing, 24, source.Spacing, value.Spacing, -100, 100);
            }
        }
        return output;
    }
}