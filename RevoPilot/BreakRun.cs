using System.Text.Json;

namespace RevoPilot;

// A bounded window inside the normal Eternity decision. All times are wall times,
// all prices and gains are log10 values. Never reset the window on an Infinity.
internal sealed class BreakRun
{
    internal enum Step { Finish, Wait, Collect }
    readonly double sigma, initialClock;
    double total, animals, scoreCost;
    readonly DateTime started;
    DateTime improved, sent;
    double best = double.NegativeInfinity;
    double firstCash=double.NaN;
    DateTime firstSample;
    internal bool PassiveMiss { get; private set; }
    int requests;
    bool finished;
    internal double Target { get; private set; }
    internal bool Passive => animals >= 20;
    internal string Goal => (Passive ? "被动 IP" : animals < 7 ? "优先解锁实验室" : "实验室阶段") + $" · 下个 AP 需 1e{Target:0} IP";

    // Match the installed bridge's pre-81 BuyAp prices. Its displayed cost can
    // lag until the zoo page opens, so use unit purchase counts, never APtotal.
    internal static double Price(JsonElement data, string source)
    {
        var raw = data.At("APFrom" + source);
        if (raw.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)) return double.NaN;
        if (!double.TryParse(raw.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var n) ||
            !(n >= 0 && n < 107) || n != Math.Truncate(n)) return double.NaN;
        return source == "IP" ? 300 + 8*n : 30000 + 5000*n;
    }

    internal BreakRun(JsonElement st, JsonElement data, DateTime now)
    {
        sigma = Big.Num(st.At("eternity.eters"));
        total = Big.Num(st.At("eternity.APtotal"));
        animals = Big.Num(st.At("eternity.animals"));
        initialClock = Pilot.RealTime(st);
        Target = Price(data, "IP");
        scoreCost = Price(data, "SC");
        started = improved = now;
    }

    internal bool SameRun(JsonElement st) => Big.Num(st.At("eternity.eters")) == sigma &&
        Pilot.RealTime(st) >= initialClock;

    internal Step Decide(JsonElement st, DateTime now)
    {
        Step Finish() { finished = true; return Step.Finish; }
        if (finished || !SameRun(st) || !double.IsFinite(Target) || !double.IsFinite(scoreCost) ||
            total != Big.Num(st.At("eternity.APtotal")) || animals != Big.Num(st.At("eternity.animals")) ||
            Big.Lg(st.At("revolution.score")) >= scoreCost) return Finish();
        double cash = Big.Lg(st.At("infinity.IP"));
        double gap = Target - cash;
        if (!double.IsFinite(cash) || cash < Strategy.EternityGate || gap <= 0) return Finish();
        double age = (now-started).TotalSeconds;
        if (age >= (animals < 7 ? 32 : Passive ? 12 : 22))
        {
            PassiveMiss=Passive;
            return Finish();
        }
        if (requests > 0 && (now-sent).TotalSeconds < 5) return Step.Wait;
        if (requests >= 2) return Finish();

        double projected = cash;
        if (Passive)
        {
            if (double.IsNaN(firstCash)) { firstCash=cash; firstSample=now; }
            double elapsed=(now-firstSample).TotalSeconds;
            // Compare the measured log-IP growth to what the remaining wall time requires.
            if (elapsed>=3 && (cash-firstCash)*(12-age) < gap*elapsed*0.8)
            {
                PassiveMiss=true;
                return Finish();
            }
        }
        if (!Passive)
        {
            var pending = st.At("infinity.pendingIP");
            if (pending.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return Finish();
            double gain = Big.Lg(pending);
            // A zero just after collecting is normal. Give the new run time to grow.
            if (!double.IsFinite(gain) && pending.ToString() is not ("0" or "0e0")) return Finish();
            projected = Math.Max(cash,gain) + Math.Log10(1 + Math.Pow(10,-Math.Abs(cash-gain)));
        }
        if (projected > best + 0.03) { best = projected; improved = now; }
        // One additional Infinity can bank a payable AP. Never interrupt passive IP.
        if (!Passive && projected >= Target) return Step.Collect;
        if (Target - projected > (animals < 7 ? 32 : Passive ? 8 : 20)) return Finish();
        if ((now-improved).TotalSeconds >= (animals < 7 ? 9 : 6)) { PassiveMiss=Passive;return Finish(); }
        return Step.Wait;
    }

    internal void Sent(DateTime now) { sent = now; requests++; }

    // Before 20 animals another source (EP, score) may pay an AP mid-window, and AP buys animals.
    // Take the new prices but keep the clock, the request count and a finished verdict.
    internal bool Outdated(JsonElement st) => !Passive && Big.Num(st.At("eternity.animals")) < 20 &&
        (Big.Num(st.At("eternity.APtotal")) != total || Big.Num(st.At("eternity.animals")) != animals);
    internal void Refresh(JsonElement st, JsonElement data)
    {
        total = Big.Num(st.At("eternity.APtotal"));
        animals = Big.Num(st.At("eternity.animals"));
        Target = Price(data, "IP");
        scoreCost = Price(data, "SC");
    }
    // The score swings by tens of thousands of orders between prestiges, so a funded score must be spent at once.
    internal bool ScoreFunded(JsonElement st, DateTime now) => !finished && !Passive && double.IsFinite(scoreCost) &&
        (now-started).TotalSeconds < (animals < 7 ? 32 : 22) && Big.Lg(st.At("revolution.score")) >= scoreCost;
}

public sealed partial class Pilot
{
    BreakRun _breakRun;
    double _missedTarget=double.NaN, _missedSigma;
    DateTime _passiveRetry;
    string _breakHint = "";
    bool PostBreakEnabled => Adaptive && _s.AutoChallenges && _s.EternityPeak && _s.PostBreakPush;
    void ClearBreakRun() { _breakRun = null; _breakHint = ""; }

    bool CanExtend(JsonElement s, DateTime now) =>
        PostBreakEnabled && !_manualHold && !_novaActive && now >= _zooRetry &&
        Strategy.Valid(s) && !Strategy.InChallenge(s) && !s.Bool("eternity.inDilation") &&
        s.Bool("eternity.broken") && s.Bool("infinity.broken") && s.Bool("eternity.animalsUnlocked") &&
        Big.Num(s.At("eternity.animals")) is >=0 and <81 &&
        Big.Num(s.At("eternity.eters")) >= 32 && Big.Num(s.At("eternity.eters")) != _apEters &&
        Big.Num(s.At("eternity.APtotal")) > 0 && !NearUnity(s) &&
        Big.Lg(s.At("eternity.pendingEP")) >= 0 && // no score check: it drops to 0 for moments at every prestige
        !s.Bool("automation.autoEternity") && !s.Bool("automation.autoInfinity") &&
        !s.Bool("automation.autoInfinityIP") && !s.Bool("automation.HasAutoAP") &&
        NextEc(s,now) is not {ready:true};

    async Task<bool> ExtendForAp(JsonElement st, DateTime now)
    {
        if (!CanExtend(st, now)) { _breakHint = ""; return false; }
        async Task<JsonElement> Prices()
        {
            try { return await _b.Get("raw?path=eternity&depth=1"); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
            {
                _log("读取 AP 进度失败，本轮沿用 EP 峰值结算。");
                return default;
            }
        }
        if (_breakRun == null || !_breakRun.SameRun(st)) _breakRun = new BreakRun(st, await Prices(), now);
        else if (_breakRun.Outdated(st)) _breakRun.Refresh(st, await Prices());
        var run = _breakRun;
        if (run.ScoreFunded(st,now))
        {
            var check=await _b.Get("state");
            if (!Running || _breakRun!=run || !run.SameRun(check) || !CanExtend(check,DateTime.UtcNow) ||
                run.Outdated(check) || !run.ScoreFunded(check,DateTime.UtcNow)) return true;
            try { await BuyAp("sc","分数"); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log("用分数买 AP 失败："+e.Message);
                _zooRetry=now.AddSeconds(30);
            }
            return true; // the next snapshot shows the new AP total, or the score has already dropped again
        }
        if (run.Passive && run.Target==_missedTarget && now<_passiveRetry &&
            Big.Num(st.At("eternity.eters"))!=_missedSigma &&
            Big.Lg(st.At("infinity.IP")) < run.Target-0.3)
        { _breakHint=""; return false; }
        var step = run.Decide(st,now);
        if (step == BreakRun.Step.Finish)
        {
            if (run.PassiveMiss && _breakHint.Length>0)
            {
                _missedTarget=run.Target; _missedSigma=Big.Num(st.At("eternity.eters"));
                _passiveRetry=now.AddSeconds(30);
                _log($"被动 IP 增长不足，30 秒内不重复等待 1e{run.Target:0}，接近目标时提前恢复。");
            }
            if (_breakHint.Length > 0) _log("结束冲 AP，恢复 EP 峰值判断。");
            _breakHint = "";
            return false;
        }
        if (_breakHint != run.Goal) _log("打破永恒 · " + run.Goal);
        _breakHint = run.Goal;
        if (step == BreakRun.Step.Wait) return true;
        var fresh = await _b.Get("state");
        var checkTime = DateTime.UtcNow;
        if (Big.Lg(fresh.At("revolution.score")) < 308.25) return true; // collect once the score is back
        if (run.ScoreFunded(fresh, checkTime)) return true; // a spike right now must not end the window
        if (!Running || _breakRun != run || !CanExtend(fresh, checkTime) ||
            run.Decide(fresh, checkTime) != BreakRun.Step.Collect) return true;
        run.Sent(checkTime);
        await _b.Action("infinity");
        _log($"待领 IP 足够下一点 AP，追加无限结算，等待实际余额确认（目标 1e{run.Target:0}）。");
        return true;
    }
}
