using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace TNC.ModManager;

internal sealed record AttackSpritePose(BitmapSource[] Frames, int[] Ticks, int Duration, bool HasVisible = true)
{
    internal BitmapSource ImageAt(double tick)
    {
        int frame = Array.FindLastIndex(Ticks, time => time <= tick % Math.Max(1, Duration));
        return Frames[Math.Max(0, frame)];
    }
}

internal sealed record AttackActor(int Script, string Name, string Pose, AttackSpritePose Animation)
{
    public string Label => Name + " • " + Pose;
    internal bool IsBoss => Name is "Rumia" or "Daiyousei" or "Cirno" or "Hong Meiling" or "Koakuma" or "Patchouli" or "Sakuya" or "Remilia" or "Flandre";
}

internal sealed class AttackVisuals
{
    internal AttackActor[] Actors { get; }
    internal AttackSpritePose[] Players { get; }
    private readonly Dictionary<int, AttackSpritePose> bullets;
    private readonly Dictionary<int, AttackSpritePose> lasers;
    private readonly Dictionary<int, AttackSpritePose> laserGlows;
    private readonly int stageNumber;

    private AttackVisuals(AttackActor[] actors, AttackSpritePose[] players, Dictionary<int, AttackSpritePose> bullets, Dictionary<int, AttackSpritePose> lasers, Dictionary<int, AttackSpritePose> laserGlows, int stageNumber)
    {
        Actors = actors;
        Players = players;
        this.bullets = bullets;
        this.lasers = lasers;
        this.laserGlows = laserGlows;
        this.stageNumber = stageNumber;
    }

    private sealed class Atlas(string data, TextureEntry entry)
    {
        internal byte[] Anm { get; } = DialoguePortraitTexture.ReadAnimation(data, entry);
        private readonly BitmapSource image = TexturePreview.Extract(data, entry, 16384).Image;
        private Int32Rect[]? cells;
        private Dictionary<int, int>? ids;
        private readonly Dictionary<int, BitmapSource> crops = [];
        private readonly Dictionary<int, bool> visibleCells = [];
        private bool Visible(int index)
        {
            if (visibleCells.TryGetValue(index, out bool visible)) return visible;
            var bitmap = Cell(index);
            var row = new byte[bitmap.PixelWidth * 4];
            for (int y = 0; y < bitmap.PixelHeight; y++)
            {
                bitmap.CopyPixels(new Int32Rect(0, y, bitmap.PixelWidth, 1), row, row.Length, 0);
                for (int x = 3; x < row.Length; x += 4)
                    if (row[x] > 4) return visibleCells[index] = true;
            }
            return visibleCells[index] = false;
        }
        internal Dictionary<int, int> Ids => ids ??= Enumerable.Range(0, BitConverter.ToInt32(Anm, 0)).ToDictionary(
            index => BitConverter.ToInt32(Anm, BitConverter.ToInt32(Anm, 64 + index * 4)), index => index);
        internal BitmapSource Cell(int index)
        {
            if (crops.TryGetValue(index, out var crop)) return crop;
            cells ??= DialoguePortraitTexture.ReadLayout(Anm, entry, image.PixelWidth, image.PixelHeight).Cells;
            var bitmap = new CroppedBitmap(image, cells[index]);
            bitmap.Freeze();
            return crops[index] = bitmap;
        }
        internal List<(int Script, int Cell)> FirstCells()
        {
            int count = BitConverter.ToInt32(Anm, 0), scripts = BitConverter.ToInt32(Anm, 4);
            var result = new List<(int Script, int Cell)>();
            for (int i = 0; i < scripts; i++)
            {
                int table = 64 + count * 4 + i * 8;
                int script = BitConverter.ToInt32(Anm, table);
                int start = BitConverter.ToInt32(Anm, table + 4);
                int end = i + 1 == scripts ? Anm.Length : BitConverter.ToInt32(Anm, table + 12);
                for (int offset = start; offset + 4 <= end;)
                {
                    int opcode = Anm[offset + 2], size = Anm[offset + 3];
                    if (offset + 4 + size > end || opcode is 0 or 5 or 15) break;
                    if (opcode == 1 && size == 4 && Ids.TryGetValue(BitConverter.ToInt32(Anm, offset + 4), out int cell))
                    {
                        result.Add((script, cell));
                        break;
                    }
                    offset += 4 + size;
                }
            }
            return result;
        }

        internal AttackSpritePose Pose(int first, SpriteAnimation? animation)
        {
            if (animation == null)
                return new([Cell(first)], [0], 1, Visible(first));
            int[] indices = animation.Frames.Select(frame => frame.Cell).ToArray();
            int fallback = indices.FirstOrDefault(Visible, -1);
            return new(indices.Select(index => Cell(Visible(index) || fallback < 0 ? index : fallback)).ToArray(),
                animation.Frames.Select(frame => frame.Tick).ToArray(), animation.Duration, fallback >= 0);
        }
    }

    internal static AttackVisuals Load(string common, string stageData, int stage, string[] stageFiles, AttackVisuals? previous)
    {
        var actors = new List<AttackActor>();
        int stageNumber = stage == 0 ? 1 : stage;
        foreach (string stem in new[] { $"stg{stageNumber}enm", $"stg{stageNumber}enm2" })
        {
            if (!stageFiles.Contains(stem + ".dds", StringComparer.OrdinalIgnoreCase)) continue;
            var entry = new TextureEntry("th06ST.dat", stem + ".dds");
            var atlas = new Atlas(stageData, entry);
            var animations = SpriteAnimationCatalog.Read(atlas.Anm).ToLookup(animation => animation.Script);
            foreach (var (script, first) in atlas.FirstCells())
            {
                var animation = animations[script].FirstOrDefault(candidate => candidate.Frames[0].Cell == first) ?? animations[script].FirstOrDefault();
                string description = SpriteAnimationNames.Name(entry, animation ?? new SpriteAnimation(script, [], 1, null));
                if (description.StartsWith(Loc.English ? "Sprite sequence" : "Sequência de sprites", StringComparison.Ordinal))
                    description = (Loc.English ? "Enemy" : "Inimigo") + $" • #{script}";
                string[] parts = description.Split(" — ", 2, StringSplitOptions.None);
                actors.Add(new(script, parts[0], parts.Length > 1 ? parts[1] : (Loc.English ? "Animation" : "Animação"), atlas.Pose(first, animation)));
            }
        }

        if (previous != null)
            return new(actors.ToArray(), previous.Players, previous.bullets, previous.lasers, previous.laserGlows, stage);

        var players = new[] { "player00", "player01" }.Select(stem =>
        {
            var atlas = new Atlas(common, new TextureEntry("th06CM.dat", stem + ".dds"));
            return atlas.Pose(atlas.FirstCells().First(cell => cell.Script == 0).Cell, SpriteAnimationCatalog.Read(atlas.Anm).FirstOrDefault(animation => animation.Script == 0));
        }).ToArray();
        var projectileAtlas = new Atlas(common, new TextureEntry("th06CM.dat", "etama3.dds"));
        var baseCells = projectileAtlas.FirstCells();
        var projectileAnimations = SpriteAnimationCatalog.Read(projectileAtlas.Anm).ToDictionary(animation => animation.Script);
        var bullets = new Dictionary<int, AttackSpritePose>();
        foreach (var (type, first) in baseCells.Where(item => item.Script is >= 0 and <= 8))
        {
            int variants = type <= 5 ? 16 : type == 7 ? 1 : 8;
            for (int color = 0; color < variants; color++)
                bullets[type * 100 + color] = projectileAtlas.Pose(first + color,
                    type == 7 ? projectileAnimations.GetValueOrDefault(type) : null);
        }
        // Huge bubbles use a separate game atlas, with four color variants.
        var bubbleAtlas = new Atlas(common, new TextureEntry("th06CM.dat", "etama4.dds"));
        int bubble = bubbleAtlas.FirstCells().First(cell => cell.Script == 0).Cell;
        for (int color = 0; color < 4; color++)
            bullets[900 + color] = bubbleAtlas.Pose(bubble + color, null);
        // Fireballs use the animated four-frame sprite for both recorded color values.
        bullets[701] = bullets[700];

        var lasers = new Dictionary<int, AttackSpritePose>();
        foreach (var (type, script, variants) in new[] { (0, 9, 8), (1, 10, 16) })
        {
            int first = baseCells.First(cell => cell.Script == script).Cell;
            for (int color = 0; color < variants; color++)
                lasers[type * 100 + color] = projectileAtlas.Pose(first + color, null);
        }
        // Five color variants of the game's large projectile emission sprite.
        var laserGlows = new Dictionary<int, AttackSpritePose>();
        for (int color = 0; color < 5; color++)
            if (projectileAtlas.Ids.TryGetValue(140 + color, out int cell))
                laserGlows[color] = projectileAtlas.Pose(cell, null);
        return new(actors.ToArray(), players, bullets, lasers, laserGlows, stage);
    }

    internal AttackSpritePose? Bullet(AttackPattern? pattern)
    {
        if (pattern == null) return null;
        if (pattern.Laser != null) return lasers.GetValueOrDefault(pattern.Sprite * 100 + Math.Max(0, pattern.Color)) ??
            lasers.GetValueOrDefault(pattern.Sprite * 100);
        return bullets.GetValueOrDefault(pattern.Sprite * 100 + Math.Max(0, pattern.Color)) ??
            bullets.GetValueOrDefault(pattern.Sprite * 100);
    }

    internal AttackSpritePose? CurseBall(bool released) => bullets.GetValueOrDefault(released ? 302 : 301);

    internal AttackSpritePose? LaserGlow(AttackPattern pattern)
    {
        if (pattern.Laser == null) return null;
        int color = pattern.Color switch
        {
            >= 1 and <= 4 => 1,
            >= 5 and <= 8 => 2,
            >= 9 and <= 11 => 3,
            >= 12 and <= 14 => 4,
            _ => 0
        };
        return laserGlows.GetValueOrDefault(color);
    }

    internal AttackActor? ActorForSpell(AttackSpell spell)
    {
        string? boss = stageNumber switch
        {
            1 => "Rumia", 2 => "Cirno", 3 => "Hong Meiling", 4 => "Patchouli", 5 => "Sakuya",
            6 => spell.Key.Contains("SUB14_", StringComparison.Ordinal) ? "Sakuya" : "Remilia",
            7 => spell.Routine is 23 or 26 or 29 ? "Patchouli" : "Flandre",
            _ => null
        };
        return BossActor(boss);
    }

    private AttackActor? BossActor(string? name)
    {
        int flightScript = name switch
        {
            "Rumia" or "Cirno" or "Sakuya" => 128,
            "Hong Meiling" => 64,
            "Patchouli" => 65,
            "Remilia" or "Flandre" => 160,
            _ => -1
        };
        if (name == null) return null;
        var candidates = Actors.Where(actor => actor.Name == name && actor.Animation.HasVisible).ToArray();
        return candidates.FirstOrDefault(actor => actor.Script == flightScript) ?? candidates.FirstOrDefault();
    }
    internal AttackActor? ActorForRoutine(AttackStage stage, int routine, int difficulty)
    {
        return stage.RoutineAnimations(routine, difficulty).Select(script =>
            Actors.FirstOrDefault(actor => actor.Script == script && actor.Animation.HasVisible))
            .OfType<AttackActor>().FirstOrDefault();
    }
    internal AttackActor? Identify(AttackPattern pattern, AttackStage stage, int difficulty = 0xFF)
    {
        AttackActor? FromScripts(IEnumerable<int> scripts)
        {
            var ids = scripts.ToHashSet();
            var matching = Actors.Where(actor => ids.Contains(actor.Script) && actor.Animation.HasVisible).ToArray();
            if (matching.Length == 0 || matching.Select(actor => actor.Name).Distinct().Count() != 1) return null;
            return matching.OrderBy(actor => actor.Script).First();
        }

        if (stage.Routes?.SpellKey(pattern.Routine) != null)
            return Actors.FirstOrDefault(actor => actor.Name == "Patchouli" && actor.Script == 65 && actor.Animation.HasVisible);
        var exact = FromScripts(stage.EnemyCandidates(pattern, difficulty));
        if (exact != null) return exact;
        if (stage.EnemyAnimations.TryGetValue(pattern.Routine, out var ids) && FromScripts(ids) is AttackActor inherited)
            return inherited;
        if (stage.SpellKey(pattern.Routine, difficulty) != null)
        {
            string? boss = stageNumber switch
            {
                1 => "Rumia", 2 => "Cirno", 3 => "Hong Meiling",
                5 => "Sakuya", 6 => "Remilia", _ => null
            };
            if (boss != null) return BossActor(boss);
        }
        return null;
    }
}
