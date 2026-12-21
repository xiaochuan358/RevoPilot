using System.Globalization;
using System.Text.Json;

namespace RevoPilot;

/// <summary>
/// Keeps the game's own Automation tab set the way the guides recommend for the current stage.
/// Only fields that differ are written, and every write is logged.
/// Sources: revolution-idle-guide.vercel.app (getting-started, post-first-infinity, breaking-infinity,
/// first-eternity) and wikiwiki.jp/revoidle (Unity automation table), read Dec 2026.
/// </summary>
public static class AutoProfile
{
    private sealed record Want(string Path, object Value, string Why);

    public static async Task Apply(Bridge b, JsonElement st, PilotSettings s, Action<string> log) =>
        await Apply(b,st,s,log,s.Adaptive ? await Strategy.Read(b,st) : null,()=>true);

    internal static async Task Apply(Bridge b, JsonElement st, PilotSettings s, Action<string> log,
        Strategy plan, Func<bool> enabled)
    {
        if (plan?.Protected == true) return;
        JsonElement a = await b.Get("raw?path=automation&depth=2");
        if (a.ValueKind != JsonValueKind.Object) throw new InvalidDataException("自动化信息不完整");
        bool Has(string n) => a.Bool(n);
        bool broken = st.Bool("infinity.broken");
        // "Reached Eternity in this run" (the unlocked.* flags stay true after Unity, so they can't tell).
        bool eternity = Big.Num(st.At("eternity.eters")) > 0 || st.Bool("eternity.labUnlocked");
        bool unity = st.Bool("unlocked.unity");
        bool inDil = st.Bool("eternity.inDilation");
        var want = new List<Want>();

        // Master switch and the always-useful autobuyers, once the game has unlocked them.
        want.Add(new("automation.autoAll", true, "总开关"));
        if (Has("HasAutoPrestige")) want.Add(new("automation.autoPrestige", true, "自动 Prestige"));
        if (Has("HasAutoPromote")) want.Add(new("automation.autoPromote", true, "自动晋升"));
        if (Has("HasAutoInfTree")) want.Add(new("automation.autoInfTree", true, "自动买 Infinity 升级"));
        if (Has("HasAutoStar")) want.Add(new("automation.autoStar", true, "自动买星星（攻略：Star Base→Exponent→Stars 交给游戏）"));
        if (Has("HasAutoSlowdown")) want.Add(new("automation.autoSlowdown", true, "自动减速"));
        if (Has("HasAutoInfinityIP")) want.Add(new("automation.autoInfinityIP", plan?.Short ?? true, "自动 IP 调整"));

        // Prestige: P.Exp 0, P.Mult x1000, time 0 (post-first-infinity); 0.5 s after Unity (wiki).
        if (Has("HasAutoPrestige"))
        {
            want.Add(new("automation.prestigeMinExpGain", 0.0, "Prestige 最低指数增益 0"));
            bool freePrestige = Zoo.EcLevels(st) >= 5; // milestone: Prestige resets nothing
            want.Add(new("automation.prestigeMinMultGain", freePrestige ? "1.01e0" : "1e3", freePrestige ? "Prestige 倍率增益 ≥ ×1.01（已不再重置）" : "Prestige 倍率增益 ≥ ×1000"));
            double wait = freePrestige ? 0 : plan != null ? (broken || unity || eternity ? 0.2 : 0) : (unity ? 0.5 : 0);
            want.Add(new("automation.prestigeMinTime", wait, $"转生间隔 {wait} 秒"));
        }

        // Promotions before Break Infinity: #1 +6, #2 +22, #3 +35, #4 +500, all 0 s (post-first-infinity).
        // After that the guide leaves them on fast cycling, which is what the game has (1 level / 1 s).
        // Unbroken runs give a fixed IP, so only rounds per real second matter (also after a Unity). Measured 2026-12-19:
        // 25 levels each = 1.23 s per round, 6/22/35/500 = 0.58 s.
        bool opening = plan?.Phase == Phase.Opening;
        if (Has("HasAutoPromote") && Big.Num(st.At("eternity.animals")) >= 10) // milestone: promoting resets nothing
        {
            for (int i = 0; i < 4; i++)
            {
                want.Add(new($"automation.promotions.{i}.id", i, $"晋升规则 {i + 1} = 晋升 #{i + 1}"));
                want.Add(new($"automation.promotions.{i}.levelGain", 1, $"晋升 #{i + 1} 每次 +1 级（晋升已不再重置）"));
                want.Add(new($"automation.promotions.{i}.time", 0, $"晋升 #{i + 1} 间隔 0"));
            }
        }
        else if (Has("HasAutoPromote") && plan != null && !opening && (broken || unity || eternity))
        {
            int[] order = { 1, 0, 2, 3 };
            for (int i=0; i<4; i++)
            {
                string path=$"automation.promotions.{i}";
                want.Add(new(path+".id",order[i],$"第 {i+1} 位使用晋升 #{order[i]+1}"));
                want.Add(new(path+".levelGain",25,$"第 {i+1} 位每次 +25 级"));
                want.Add(new(path+".time",1,$"第 {i+1} 位间隔 1 秒"));
            }
        }
        else if (Has("HasAutoPromote") && !broken && (opening || !eternity))
        {
            int[] gain = { 6, 22, 35, 500 };
            for (int i = 0; i < 4; i++)
            {
                want.Add(new($"automation.promotions.{i}.id", i, $"晋升规则 {i + 1} = 晋升 #{i + 1}"));
                want.Add(new($"automation.promotions.{i}.levelGain", gain[i], $"晋升 #{i + 1} 每次 +{gain[i]} 级"));
                want.Add(new($"automation.promotions.{i}.time", 0, $"晋升 #{i + 1} 间隔 0"));
            }
        }

        // Auto Infinity: before Eternity makes infinities passive (also the first ones at e308 after a Unity).
        if (Has("HasAutoInfinity") && (!eternity || plan != null))
            want.Insert(0,new("automation.autoInfinity", plan?.Short ?? true, "自动无限"));

        // Auto Eternity: the pilot harvests at the EP/s peak itself; otherwise use the guide's Min EP 1 / 0 s.
        if (Has("HasAutoEternity"))
        {
            bool pilotOwnsEternity = s.EternityPeak || (s.DilationLoop && st.Bool("eternity.dilationUnlocked"));
            if (inDil && s.AutoEternityOffInDilation) want.Add(new("automation.autoEternity", false, "膨胀里关掉自动 Eternity（攻略）"));
            else if (plan != null && pilotOwnsEternity && !inDil)
                want.Add(new("automation.autoEternity", false, "由巡航管理永恒结算"));
            else if (!pilotOwnsEternity)
            {
                want.Add(new("automation.autoEternity", true, "自动 Eternity"));
                want.Add(new("automation.etrEpGain", "1e0", "Eternity 最低 EP 1（攻略）"));
                want.Add(new("automation.etrTimeWait", 0.0, "Eternity 等待 0 秒（攻略）"));
            }
        }

        // Hand features to the game as soon as its own automation unlocks.
        if (Has("HasAutoAnimals")) want.Add(new("automation.autoAnimals", true, "自动买动物（5℧ 解锁）"));
        if (Has("HasAutoSupernova")) want.Add(new("automation.autoSupernova", true, "自动超新星"));
        if (Has("HasAutoBuyDTP")) want.Add(new("automation.autoBuyDTP", true, "自动买 DTP"));

        // After Unity: Slowdown 1000 (wiki post-Unity settings).
        if (unity && Has("HasAutoSlowdown"))
        {
            double slow = plan == null ? 1000 : Big.Num(st.At("eternity.animals")) >= 10 &&
                Zoo.EcLevels(st) >= 5 ? 10 : 100;
            want.Add(new("automation.slowdownMult", slow, $"减速倍率 {slow}"));
        }

        foreach (Want w in want)
        {
            if (!enabled()) return;
            JsonElement cur = Lookup(a, w.Path.Substring("automation.".Length));
            if (cur.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) continue;
            if (Same(cur, w.Value)) continue;
            try
            {
                string v = w.Value is bool bv ? (bv ? "true" : "false") : Convert.ToString(w.Value, CultureInfo.InvariantCulture);
                JsonElement r = await b.Set(w.Path, v);
                if (!r.Bool("ok") || !Same(r.At("after"),w.Value))
                    throw new InvalidOperationException("桥接未确认写入 " + w.Path);
                log($"游戏自动化：{w.Why}（{Show(r.At("before"))} → {Show(r.At("after"))}）");
            }
            catch (Exception e) { log($"游戏自动化：{w.Why} 设置失败：{e.Message}"); }
        }
    }

    private static JsonElement Lookup(JsonElement root, string path)
    {
        JsonElement e = root;
        foreach (string p in path.Split('.'))
        {
            if (e.ValueKind == JsonValueKind.Array && int.TryParse(p, out int i)) { if (i >= e.GetArrayLength()) return default; e = e[i]; }
            else if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out JsonElement x)) e = x;
            else return default;
        }
        return e;
    }

    private static bool Same(JsonElement cur, object want) => want switch
    {
        bool b => cur.ValueKind == (b ? JsonValueKind.True : JsonValueKind.False),
        string big => cur.ValueKind != JsonValueKind.Undefined && Math.Abs(Big.Lg(cur) - Big.LgText(big)) < 1e-9,
        _ => cur.ValueKind is JsonValueKind.Number or JsonValueKind.String &&
             Math.Abs(Big.Num(cur) - Convert.ToDouble(want, CultureInfo.InvariantCulture)) < 1e-6,
    };

    private static string Show(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => "开", JsonValueKind.False => "关", JsonValueKind.String => e.GetString(), _ => e.ToString(),
    };
}

