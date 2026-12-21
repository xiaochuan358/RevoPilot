using System.Text.Json;

namespace RevoPilot;

// Keep stage decisions separate from the bridge. Game times and wall times differ at high speed.
internal enum Phase { Wait, Challenge, Opening, Sprint, Push, Stars, Passive, Dilation, Eternity }
internal record Strategy(Phase Phase, string Title, double Goal = double.PositiveInfinity, string Target = "")
{
    internal static readonly double EternityGate = 1024 * Math.Log10(2);
    public bool Long => Phase is Phase.Push or Phase.Stars;
    public bool Protected => Phase is Phase.Wait or Phase.Challenge;
    public bool Short => Phase is Phase.Opening or Phase.Sprint;
    public static readonly Strategy Wait = new(Phase.Wait, "等待有效进度");
    public static bool InChallenge(JsonElement s) =>
        s.At("infinity.activeChallenge").ValueKind == JsonValueKind.Number && s.At("infinity.activeChallenge").GetInt32() >= 0 ||
        s.At("eternity.activeChallenge").ValueKind == JsonValueKind.Number && s.At("eternity.activeChallenge").GetInt32() >= 0;

    // ownEc: the pilot itself runs an Eternity Challenge, so only an Infinity Challenge blocks normal play.
    public static bool Blocked(JsonElement s, bool ownEc) => ownEc
        ? s.At("infinity.activeChallenge").TryIndex() && s.At("infinity.activeChallenge").GetInt32() >= 0 : InChallenge(s);

    // RevoBridge reports zero-based upgrade IDs. Ties indicate the recommended purchase,
    // not a forced purchase: the game's own buyer chooses how to spend the IP.
    static readonly (int id, double cost, string name)[] Tree = {
        (32,1e6,"17-3"), (30,1e6,"17-1"), (31,2e6,"17-2"),
        (35,1e11,"18-3"), (34,1e11,"18-2"), (33,2e11,"18-1"),
        (38,1e12,"19-3"), (36,1e12,"19-1"), (37,3e12,"19-2"),
        (39,1e21,"20-1"), (40,1e27,"20-2"), (41,2.01e33,"21-1 和首星")
    };
    public static bool Valid(JsonElement s) => s.Bool("ok") && s.At("infinity.activeChallenge").TryIndex()
        && s.At("eternity.activeChallenge").TryIndex() && s.At("infinity.broken").ValueKind is JsonValueKind.True or JsonValueKind.False
        && s.At("eternity.animals").ValueKind == JsonValueKind.Number
        && s.At("infinity.IP").ValueKind is JsonValueKind.String or JsonValueKind.Number;
    public static Strategy Select(JsonElement s, HashSet<int> owned = null, double starCost = double.NaN, bool ownEc = false)
    {
        if (!Valid(s)) return Wait;
        if (Blocked(s,ownEc)) return new(Phase.Challenge,"挑战中 · 暂停常规重置");
        if (s.Bool("eternity.inDilation")) return new(Phase.Dilation,"膨胀 · 交给膨胀策略");
        // After Break Eternity this is only the first eligible point. BreakRun can
        // still collect further IP while the pilot evaluates the EP rate.
        if (Big.Lg(s.At("infinity.IP")) >= Strategy.EternityGate)
            return new(Phase.Eternity,s.Bool("eternity.broken") ? "已打破永恒 · 评估结算收益" : "已达永恒门槛 · 等待 EP 策略");
        if (Big.Num(s.At("eternity.animals")) >= 20)
            return new(Phase.Passive,"被动 IP · 保留长局");
        if (!s.Bool("infinity.broken")) return new(Phase.Opening,"无限前期 · 自动无限");
        if (owned == null) return Wait;
        if (!Enumerable.Range(27,3).All(owned.Contains)) return new(Phase.Sprint,"打破无限 · 补齐第 16 列");
        if (!owned.Contains(41))
            foreach (var u in Tree)
                if (!owned.Contains(u.id)) return new(Phase.Push,"长局 · 目标 " + u.name, Math.Log10(u.cost),u.name);
        double cost = double.IsFinite(starCost) ? Math.Min(starCost,Strategy.EternityGate) : double.PositiveInfinity;
        return new(Phase.Stars,"星星 · 积累至下一颗星或永恒",cost,"星星");
    }
    public static async Task<Strategy> Read(Bridge b, JsonElement s, bool ownEc = false)
    {
        var first=Select(s,ownEc:ownEc);
        if (first.Phase != Phase.Wait || !s.Bool("infinity.broken")) return first;
        var ids=await b.Get("raw?path=infinity.ownedInfUpgrades&depth=1");
        if (ids.ValueKind != JsonValueKind.Array || ids.EnumerateArray().Any(x=>!x.TryIndex())) return Wait;
        var owned=ids.EnumerateArray().Select(x=>x.GetInt32()).ToHashSet();
        double price=double.NaN;
        if (owned.Contains(41))
        {
            var inf=await b.Get("raw?path=infinity&depth=1");
            price=Big.Lg(inf.At("starCost"));
            if (!double.IsFinite(price)) return Wait;
        }
        return Select(s,owned,price,ownEc);
    }
}

internal static class StageValues
{
    public static bool TryIndex(this JsonElement v) => v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out _);
}

// Use log space for balances above double.MaxValue. No forced reset merely because a timer expired.
internal sealed class RunTracker
{
    double lastTime, best, previous, lastReal;
    DateTime improved, started, retry;
    string key;
    public void Clear() { key=null; retry=DateTime.MinValue; }
    double observed, submitted;
    DateTime sent;
    public void Sent(DateTime now) { key=null; retry=now.AddSeconds(5); submitted=observed; sent=now; }
    public string Decide(Strategy plan, JsonElement s, DateTime now, bool ownEc = false)
    {
        observed=Big.Num(s.At("infinity.infs"));
        bool confirmed = plan.Long && observed>submitted && (now-sent).TotalSeconds>=0.5
            && s.At("infinity.realTime").ValueKind==JsonValueKind.Number &&
            Big.Num(s.At("infinity.realTime")) < (now-sent).TotalSeconds + 0.05;
        if ((now < retry && !confirmed) || Strategy.Blocked(s,ownEc) || !s.Bool("ok") || s.Bool("eternity.inDilation") ||
            s.Bool("automation.autoInfinity") || s.Bool("automation.autoInfinityIP") ||
            !s.Bool("infinity.broken") || !s.At("infinity.activeChallenge").TryIndex() ||
            !s.At("eternity.activeChallenge").TryIndex()) return null;
        double gain=Big.Lg(s.At("infinity.pendingIP")), cash=Big.Lg(s.At("infinity.IP"));
        double t=Big.Num(s.At("infinity.time")), real=Big.Num(s.At("infinity.realTime"));
        if (!double.IsFinite(gain) || gain<0 || t<=0 || s.At("infinity.IP").ValueKind==JsonValueKind.Undefined ||
            cash>=Strategy.EternityGate || Big.Lg(s.At("revolution.score"))<308.25) return null;
        if (plan.Phase==Phase.Passive && Big.Num(s.At("infinity.infs"))==0 &&
            s.At("infinity.infs").ValueKind!=JsonValueKind.Undefined && Zoo.EcLevels(s)<10)
            return "被动 IP 前补一次无限";
        if (!plan.Long || !double.IsFinite(plan.Goal)) return null;
        if (key!=plan.Title || t<lastTime || real<lastReal || gain<previous-0.1)
        {
            key=plan.Title; started=improved=now; best=gain;
        }
        lastTime=t; lastReal=real; previous=gain;
        if (gain>best+0.01) { improved=now; best=gain; }
        double total=Math.Max(cash,gain)+Math.Log10(1+Math.Pow(10,-Math.Abs(cash-gain)));
        if (cash>=plan.Goal) return null;
        if (total>=plan.Goal) return "可购买 " + plan.Target;
        // A generator upgrade may be needed to break a plateau. Require actual time and meaningful IP.
        if (t>=600 && (now-started).TotalSeconds>=15 && (now-improved).TotalSeconds>=12 &&
            gain>=Math.Max(0,cash-1) && (plan.Phase!=Phase.Stars || gain>=plan.Goal-3))
            return "待领 IP 增长放缓，结算补强生成器";
        return null;
    }
}

