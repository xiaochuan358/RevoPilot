namespace RevoPilot;

/// <summary>
/// Dilation Tree allocation rules. Nodes in game order: C, T1-T4, M1-M4, B1-B4, each 0-5.
/// Builds use the game's import format: "C1;T1,1,0,0;M0,0,0,0;B0,0,0,0".
/// Templates come from the JP wiki DTP guide and revolution-idle-guide.vercel.app (Dec 2026);
/// points beyond a template are filled by a per-mode priority list (Lv1 on a new node first, wiki rule).
/// </summary>
public static class DtpPlanner
{
    public const int Nodes = 13, MaxLevel = 5;
    public static readonly string[] Names = { "C", "T1", "T2", "T3", "T4", "M1", "M2", "M3", "M4", "B1", "B2", "B3", "B4" };

    public enum Mode { DP, AP, Nova, Sigma }

    public static readonly Dictionary<Mode, string> ModeNames = new()
    {
        [Mode.DP] = "DP（膨胀点，冲 DTP）",
        [Mode.AP] = "AP（动物点）",
        [Mode.Nova] = "超新星",
        [Mode.Sigma] = "Σ（Eternity 次数）",
    };

    /// <summary>One-time build for achievement 140 (all nodes Lv1 at 13 DTP).</summary>
    public const string Achievement140 = "C1;T1,1,1,1;M1,1,1,1;B1,1,1,1";

    private static readonly Dictionary<Mode, (int dtp, string build)[]> Templates = new()
    {
        [Mode.DP] = new[]
        {
            (2, "C1;T0,0,0,0;M1,0,0,0;B0,0,0,0"),
            (16, "C4;T0,0,0,0;M1,1,5,5;B0,0,0,0"),
            (17, "C5;T0,0,0,0;M1,1,5,5;B0,0,0,0"), // wiki DilationTree: DTP17
            (21, "C5;T0,0,0,0;M5,1,5,5;B0,0,0,0"),
            // At SN 150, B3 (DP from SN count) is far stronger than T2 (DP from Σ):
            // 27 DTP C5;M5,1,5,5;B1,1,4,0 gave DP income e500 vs e436.9 with C5;T1,3;M5,1,5,5 at 25 DTP.
            (39, "C5;T1,1,1,5;M5,1,5,5;B1,1,5,3"),
        },
        [Mode.AP] = new[]
        {
            (9, "C1;T1,1,0,0;M0,0,0,0;B1,1,4,0"),
            (18, "C1;T1,1,1,5;M0,0,0,0;B4,5,0,0"),
            (30, "C1;T1,1,1,5;M1,1,5,5;B1,2,1,5"),
            (35, "C1;T1,1,1,5;M1,1,5,5;B3,5,1,5"),
            (40, "C1;T1,1,1,5;M1,4,5,5;B5,5,1,5"),
            (45, "C1;T1,1,5,5;M1,5,5,5;B5,5,1,5"),
        },
        [Mode.Nova] = new[]
        {
            (5, "C1;T1,1,2,0;M0,0,0,0;B0,0,0,0"),
            (16, "C1;T1,1,5,0;M0,0,0,0;B1,1,1,5"),
            // Measured at SN 123 / 20 DTP: T4 Lv5 (boosted by B4) cut the SN requirement from e324M to e12M score.
            (20, "C1;T1,1,5,5;M0,0,0,0;B1,1,1,4"),
            (21, "C1;T1,1,5,5;M0,0,0,0;B1,1,1,5"),
            (35, "C1;T1,1,5,5;M1,1,5,3;B1,5,1,5"),
        },
        [Mode.Sigma] = new[]
        {
            (13, "C1;T0,0,0,0;M1,5,1,5;B0,0,0,0"),
        },
    };

    // (node, target level) in the order points should go once the template is used up.
    private static readonly Dictionary<Mode, (string node, int lv)[]> Priorities = new()
    {
        [Mode.DP] = P("C1 M1:1 M2:1 M3:5 M4:5 C:4 M1:5 C:5 B1:1 B2:1 B3:5 T1:1 T2:5 T3:1 T4:5 B1:1 B2:1 B3:5 B4:3 B4:5 M2:5 T2:5 T1:5 T3:5 B1:5 B2:5"),
        [Mode.AP] = P("C1 T1:1 T2:1 B1:1 B2:1 B3:4 T3:1 T4:5 B1:4 B2:5 M1:1 M2:1 M3:5 M4:5 B3:1 B4:5 B1:5 M2:4 T3:5 M2:5 B3:5 C:5 M1:5 T1:5 T2:5"),
        [Mode.Nova] = P("C1 T1:1 T2:1 T3:5 B1:1 B2:1 B3:1 B4:4 T4:5 B4:5 M1:1 M2:1 M3:5 M4:3 B2:5 M4:5 B1:5 B3:5 C:5 M1:5 M2:5 T1:5 T2:5"),
        [Mode.Sigma] = P("C1 M1:1 M2:5 M3:1 M4:5 M3:5 C:5 M1:5 T1:1 T2:1 T3:1 T4:5 B1:1 B2:1 B3:1 B4:5 T2:5 B3:5 T1:5 T3:5 B1:5 B2:5"),
    };

    private static (string, int)[] P(string spec) => spec.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(t => t.Contains(':') ? (t.Split(':')[0], int.Parse(t.Split(':')[1])) : (t == "C1" ? ("C", 1) : (t, 1)))
        .ToArray();

    public static int[] Parse(string build)
    {
        var lv = new int[Nodes];
        foreach (string part in build.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            char axis = char.ToUpperInvariant(part[0]);
            int[] nums = part.Substring(1).Split(',').Select(x => int.Parse(x.Trim())).ToArray();
            int start = axis switch { 'C' => 0, 'T' => 1, 'M' => 5, 'B' => 9, _ => throw new FormatException(build) };
            for (int i = 0; i < nums.Length && start + i < Nodes; i++) lv[start + i] = nums[i];
        }
        return lv;
    }

    public static string Format(int[] lv) =>
        $"C{lv[0]};T{lv[1]},{lv[2]},{lv[3]},{lv[4]};M{lv[5]},{lv[6]},{lv[7]},{lv[8]};B{lv[9]},{lv[10]},{lv[11]},{lv[12]}";

    public static int Total(int[] lv) => lv.Sum();

    private static int Index(string node) => Array.IndexOf(Names, node);

    /// <summary>A node can be raised if its predecessor (center for T1/M1/B1, previous node otherwise) has Lv1+.</summary>
    private static bool Reachable(int[] lv, int i)
    {
        if (i == 0) return true;
        int posInAxis = (i - 1) % 4;
        int prev = posInAxis == 0 ? 0 : i - 1;
        return lv[prev] >= 1;
    }

    public static int[] Plan(Mode mode, int dtp)
    {
        int budget = Math.Clamp(dtp, 0, Nodes * MaxLevel);
        int[] lv = new int[Nodes];
        foreach (var (n, b) in Templates[mode].OrderByDescending(t => t.dtp))
        {
            int[] t = Parse(b);
            if (n <= budget && Total(t) <= budget) { lv = t; break; }
        }

        int left = budget - Total(lv);
        bool progress = true;
        while (left > 0 && progress)
        {
            progress = false;
            foreach (var (node, target) in Priorities[mode])
            {
                int i = Index(node);
                while (left > 0 && lv[i] < target && Reachable(lv, i)) { lv[i]++; left--; progress = true; }
                if (left == 0) break;
            }
        }
        // Anything still unspent: raise whatever is reachable, centre first.
        for (int pass = 0; left > 0 && pass < MaxLevel; pass++)
            for (int i = 0; i < Nodes && left > 0; i++)
                if (lv[i] < MaxLevel && Reachable(lv, i)) { lv[i]++; left--; }
        return lv;
    }

    public static string Describe(int[] lv) =>
        string.Join(" ", Names.Select((n, i) => lv[i] > 0 ? $"{n}:{lv[i]}" : null).Where(x => x != null));
}
