namespace TNC.ModManager;

// This is specific to the New Classic stage-four script layout. The original
// game's extended command 3 selects the three combined-element spell families.
internal sealed class StageFourAttackRoutes
{
    private readonly Dictionary<int, int> spellRootByRoutine;
    private readonly Dictionary<int, string> spellKeyByRoot;
    private readonly int[][] mixedRoots = [
        [81, 90, 84], // Reimu A
        [87, 90, 93], // Reimu B
        [84, 93, 81], // Marisa A
        [93, 87, 90]  // Marisa B
    ];
    private readonly int[] firstRoots = [42, 51, 57, 66];
    private readonly int[] normalSecondRoots = [69, 60, 45, 75];
    private readonly int[] hardFirstRoots = [45, 54, 60, 69];
    private readonly int[] hardSecondRoots = [72, 63, 48, 78];

    internal StageFourAttackRoutes(Dictionary<int, int> roots, Dictionary<int, string> keys)
    {
        spellRootByRoutine = roots;
        spellKeyByRoot = keys;
    }

    internal static StageFourAttackRoutes? TryRead(int routineCount, IReadOnlyList<(int Caller, int Target)> calls,
        IReadOnlyDictionary<int, string> spellKeys, IReadOnlyDictionary<int, HashSet<int>> callbacks,
        HashSet<int> shotComparisons, HashSet<int> extendedSelectors)
    {
        if (routineCount != 119 || !shotComparisons.Contains(27) || !shotComparisons.Contains(37) ||
            !extendedSelectors.Contains(39) || !callbacks.TryGetValue(27, out var firstCallbacks) ||
            !callbacks.TryGetValue(37, out var secondCallbacks) ||
            !new[] {42, 51, 57, 66, 45, 54, 60, 69}.All(firstCallbacks.Contains) ||
            !new[] {42, 51, 57, 66, 45, 60, 69, 72, 63, 48, 75, 78}.All(secondCallbacks.Contains))
            return null;

        var roots = new Dictionary<int, int>();
        var keys = new Dictionary<int, string>();
        // Every spell has a wrapper that calls a spell-title routine and a
        // firing routine. Resolve those associations from the loaded script.
        for (int root = 42; root <= 93; root += 3)
        {
            int[] children = calls.Where(call => call.Caller == root).Select(call => call.Target).Distinct().ToArray();
            int[] title = children.Where(spellKeys.ContainsKey).ToArray();
            if (title.Length != 1 || children.Length != 2) return null;
            keys[root] = spellKeys[title[0]];
            roots[root] = root;
            foreach (int child in children) roots[child] = root;
        }
        return new(roots, keys);
    }

    private HashSet<int> SelectedRoots(int difficulty, int player, int shot)
    {
        int route = player * 2 + shot;
        if (route is < 0 or > 3) return [];
        var selected = new HashSet<int>();
        if (difficulty is 1 or 2)
        {
            selected.Add(firstRoots[route]);
            if (difficulty == 2) selected.Add(normalSecondRoots[route]);
        }
        else
        {
            selected.Add(hardFirstRoots[route]);
            selected.Add(hardSecondRoots[route]);
        }
        selected.UnionWith(mixedRoots[route].Take(difficulty == 1 ? 1 : difficulty == 2 ? 2 : 3));
        return selected;
    }

    internal bool Matches(int routine, int difficulty, int player, int shot)
        => !spellRootByRoutine.TryGetValue(routine, out int root) || SelectedRoots(difficulty, player, shot).Contains(root);

    internal string[] SpellKeys(int difficulty, int player, int shot) =>
        SelectedRoots(difficulty, player, shot).Select(root => spellKeyByRoot[root]).ToArray();

    internal string? SpellKey(int routine)
        => spellRootByRoutine.TryGetValue(routine, out int root) ? spellKeyByRoot.GetValueOrDefault(root) : null;
}
