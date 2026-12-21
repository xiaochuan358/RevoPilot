using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace RevoPilot;

/// <summary>HTTP client for the RevoBridge plugin.</summary>
public sealed class Bridge
{
    private readonly HttpClient _http;
    internal readonly AsyncLocal<Func<bool>> Gate = new();
    public Bridge() : this(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false }) {}
    internal Bridge(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:47800/"), Timeout = TimeSpan.FromSeconds(8) };
        _http.DefaultRequestHeaders.Add("X-RevoPilot-Client", "1");
    }

    public async Task<JsonElement> Get(string pathAndQuery, CancellationToken token=default)
    {
        if (Gate.Value?.Invoke()==false)
            throw new OperationCanceledException("巡航已停止");
        string text = await _http.GetStringAsync(pathAndQuery,token);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    public Task<JsonElement> Action(string name, string extra = "") => Get($"action?name={name}{extra}");
    internal async Task<JsonElement> FireEdit(string query)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "fire?" + query);
        req.Headers.Add("X-RevoPilot-Editor", "1");
        using var response = await _http.SendAsync(req);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("星座操作被拒绝。请关闭游戏中的星座选择窗口，刷新候选后重新预览。");
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
    }
    /// <summary>
    /// Unity time scale only (the original 20000x method); the game's own gameSpeed stays 1.
    /// </summary>
    public Task<JsonElement> Speed(double x) => Get("speed?x=" + Math.Clamp(x, 1, 20000).ToString(CultureInfo.InvariantCulture) + "&g=1");
    public Task<JsonElement> Set(string path, object value) =>
        Get($"set?path={Uri.EscapeDataString(path)}&value={Uri.EscapeDataString(Convert.ToString(value, CultureInfo.InvariantCulture))}");
    public Task<JsonElement> LoadTree(string build) => Get("tree/load?build=" + Uri.EscapeDataString(build));
}

/// <summary>Helpers for the plugin's number format (plain numbers or "m e x" strings).</summary>
public static class Big
{
    /// <summary>log10 of a value; -inf for 0 or missing.</summary>
    public static double Lg(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Number:
                double d = e.GetDouble();
                return d > 0 ? Math.Log10(d) : double.NegativeInfinity;
            case JsonValueKind.String:
                string s = e.GetString() ?? "0";
                int i = s.IndexOf('e', StringComparison.OrdinalIgnoreCase);
                if (i < 0) return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 ? Math.Log10(v) : double.NegativeInfinity;
                return double.TryParse(s.AsSpan(0,i), NumberStyles.Float, CultureInfo.InvariantCulture, out double m) &&
                       double.TryParse(s.AsSpan(i+1), NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
                       m>0 && double.IsFinite(m) && double.IsFinite(x) ? Math.Log10(m)+x : double.NegativeInfinity;
            default:
                return double.NegativeInfinity;
        }
    }

    public static double LgText(string s)
    {
        using var d = JsonDocument.Parse(JsonSerializer.Serialize(s));
        return Lg(d.RootElement);
    }

    public static double Num(JsonElement e)
    {
        if(e.ValueKind==JsonValueKind.Number) return e.GetDouble();
        if(e.ValueKind==JsonValueKind.String && double.TryParse(e.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var v))
            return v;
        return Math.Pow(10,Lg(e));
    }
    public static string Show(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString();
    public static JsonElement At(this JsonElement e, string path)
    {
        foreach (string p in path.Split('.'))
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return default;
        return e;
    }
    public static bool Bool(this JsonElement e, string path) { var v = e.At(path); return v.ValueKind == JsonValueKind.True; }
}

public sealed class PilotSettings
{
    public double Speed { get; set; } = 1;
    public bool SmartOnCruise { get; set; } = true;
    public int SmartCeiling { get; set; } = 20000;
    public bool BuyWhenNoAuto { get; set; } = true;
    public bool InfinityPeak { get; set; }
    public bool EternityPeak { get; set; }
    public double PeakDropPercent { get; set; } = 10;
    public double PeakMinSeconds { get; set; } = 5;
    public bool DilationLoop { get; set; } = true;
    public bool AssistEt3 { get; set; } = true;
    public bool DynamicDilation { get; set; } = true;
    public int ResumeTreeDelay { get; set; } = 30;
    public double StallSeconds { get; set; } = 2000000;
    public double StallPercent { get; set; } = 0.5;
    /// <summary>Real seconds between progress checks inside dilation; 0 keeps only the game-second rule above.</summary>
    public double DilationCheckSeconds { get; set; } = 3;
    /// <summary>Leave dilation once the score exponent grows less than this per check.</summary>
    public double DilationCheckPercent { get; set; } = 0.4;
    public double OutsideSeconds { get; set; } = 300;
    public bool AutoEternityOffInDilation { get; set; } = true;
    public bool BuyDtp { get; set; } = true;
    public bool ScienceTree { get; set; } = true;
    public DtpPlanner.Mode TreeMode { get; set; } = DtpPlanner.Mode.DP;
    public bool DoAchievement140 { get; set; } = true;
    public bool Achievement140Done { get; set; }
    public bool StopAtUnity { get; set; } = true;
    /// <summary>After a Unity: buy animals with AP, run Infinity Challenges and Eternity Challenges automatically.</summary>
    public bool AutoChallenges { get; set; } = true;
    public bool PostBreakPush { get; set; } = true;
    public bool FlexibleChallenges { get; set; } = true;
    public bool ValueAnimals { get; set; } = true;
    public bool SmartZodiac { get; set; } = true;
    public bool AutoTreeMode { get; set; } = true;
    /// <summary>Seconds without a manual dilation toggle before the cruise takes over again. 0 = wait for the button.</summary>
    public int ManualResumeSeconds { get; set; } = 20;
    public bool MilestoneRepair { get; set; } = true;
    public bool LateApEnabled { get; set; } = true;
    /// <summary>Give up on a challenge attempt after this many real seconds without finishing (it goes on a cooldown).</summary>
    public double ChallengeGiveUpSeconds { get; set; } = 90;
    public bool AutoUnite { get; set; } = true;
    public bool UnityRushDu7 { get; set; } = true;
    /// <summary>Until this many DTP are bought, DP goes to DTP and DU2 (DP x1.07/level), not the DU7 (EP) rush.</summary>
    public int DtpTarget { get; set; } = 33;
    public bool LabAllocateRP { get; set; } = true;
    public bool LabBuyWithEP { get; set; } = true;
    public bool AutoDilationUpgrades { get; set; } = true;
    public bool AutoSupernova { get; set; } = true;
    public bool ManageGameAutomation { get; set; } = true;
    public bool Adaptive { get; set; } = true;
    public bool FastUnity { get; set; } = true;
    public int DtpGroup { get; set; } = 8;
    public bool NovaPush { get; set; } = true;
    public double NovaStallSeconds { get; set; } = 300000;
    public double NovaStallPercent { get; set; } = 0.5;
    public int NovaLastDtp { get; set; } = -1;
    /// <summary>Stop the Nova run when the next SN is estimated further away than this (game seconds).</summary>
    public double NovaMaxEtaSeconds { get; set; } = 3000000;
    /// <summary>Lowest SN a Nova run aims for; the achievement-order target is used when higher.</summary>
    public int NovaTargetSn { get; set; } = 150;

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "pilot.json");
    public static PilotSettings Load()
    {
        try { return JsonSerializer.Deserialize<PilotSettings>(File.ReadAllText(FilePath)) ?? new PilotSettings(); }
        catch { return new PilotSettings(); }
    }
    public void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

/// <summary>Guide-based decision engine. One Tick per second; every decision is logged.</summary>
public sealed partial class Pilot
{
    /// <summary>log10(1.08e2466): EP needed for the first Unity (guide).</summary>
    public const double UnityLgEP = 2466.0334;

    private readonly Bridge _b;
    private readonly PilotSettings _s;
    private readonly Action<string> _log;

    private readonly Queue<(double t, double lg)> _dilSamples = new();
    private DateTime _lastTick = DateTime.UtcNow;
    private double _peakEP = double.NegativeInfinity, _peakIP = double.NegativeInfinity, _lastEtrTime, _lastInfTime;
    private DateTime _lastTreeApply = DateTime.MinValue, _lastDilSwitch = DateTime.MinValue;
    private int _lastPlannedDtp = -1;
    private DtpPlanner.Mode? _lastPlannedMode;
    private DateTime _lastBreak;
    internal static bool CanBreakInfinity(JsonElement st, bool ownEc = false)
    {
        double total = Big.Num(st.At("infinity.challengesTotal"));
        return !st.Bool("infinity.broken") && !Strategy.Blocked(st,ownEc) &&
            total > 0 && Big.Num(st.At("infinity.challengesDone")) >= total;
    }
    private double _wdEtr = double.NaN; private DateTime _wdSince = DateTime.UtcNow; private int _wdKicks;


    private bool _achPending;
    private DateTime _lastAutoProfile = DateTime.MinValue;
    private readonly RunTracker _tracker = new();
    private Strategy _plan;
    private int _session;
    private bool Adaptive => _s.ManageGameAutomation && _s.Adaptive;
    private DateTime _previewDue;
    private Strategy _preview;
    public string Status {
        get {
            if (Running && _trialHint.Length>0) return _trialHint;
            if (!Adaptive) return "阶段策略已关";
            var plan = Running ? _plan : _preview;
            string prefix = (Fast ? "极速 · " : "") + (Running ? "巡航中 · " : "待命预览 · ");
            if(Running && _novaActive) return prefix + $"超新星目标 {_novaTarget}";
            if(Running && plan?.Phase==Phase.Eternity && _breakHint.Length>0) return prefix+_breakHint;
            if(Running && Fast && _sprint.Hint.Length>0 && plan?.Protected==false) return prefix+_sprint.Hint;
            if (plan == null) return prefix + "识别进度中";
            if (!double.IsFinite(plan.Goal)) return prefix + plan.Title;
            double exponent = Math.Floor(plan.Goal);
            return $"{prefix}{plan.Title} · 约 {Math.Pow(10,plan.Goal-exponent):0.###}e{exponent} IP";
        }
    }
    public void RefreshStrategy()
    {
        _session++;
        _plan=null;
        _tracker.Clear();
        ClearBreakRun();
        _peakIP=double.NegativeInfinity;
        _lastAutoProfile=DateTime.MinValue;
        _sprint.Clear();
        _lastPlannedDtp=-1;
        _lastPlannedMode=null;
        _novaActive=false;
        _forcePlan=false;
    }

    // Supernova push ("Nova run"): Nova tree + Break Infinity, outside dilation, until score stalls.
    private bool _novaActive, _novaRequested;
    private readonly Queue<(double t, double lg)> _novaSamples = new();
    private double _novaClock;
    private int _novaStartSn, _novaLastSn;
    public bool NovaActive => _novaActive;
    public void RequestNova() => _novaRequested = true;

    // Manual dilation: if the player enters or leaves dilation by hand, the pilot keeps its hands off
    // (no exit / re-entry, no tree respec or Nova run that would end the run) until released.
    private bool? _expectDil;
    /// <summary>Game-second windows were tuned at 20000x; above that they stretch so they cover the same real time.</summary>
    private double _over = 1;
    private bool _manualHold, _manualDil, _manualSkipLogged;
    private DateTime _manualSince = DateTime.MinValue; // last manual toggle
    private DateTime _treeResumeAt;
    public int TreeDelayLeft => Math.Max(0,(int)Math.Ceiling((_treeResumeAt-DateTime.UtcNow).TotalSeconds));
    private void ResetPace() { _pace.Clear(); _dilSamples.Clear(); dilClock=0; }
    private void ResumeDilation(DateTime now)
    {
        _manualHold=false;
        ResetPace();
        _lastDilSwitch=now;
        _treeResumeAt=now.AddSeconds(Math.Clamp(_s.ResumeTreeDelay,0,300));
    }
    private DateTime _lastDilCall = DateTime.MinValue; // the game applies a dilation toggle / tree load a moment later
    public bool ManualHold => _manualHold;
    public void ReleaseManual() { ResumeDilation(DateTime.UtcNow); _expectDil = null; _log("膨胀已交回巡航，暂缓自动换树和冲超新星。"); }

    private async Task Dil(bool on)
    {
        if (_manualHold && on != _manualDil)
        {
            if (!_manualSkipLogged) _log($"手动锁定中（你手动{(_manualDil ? "进入" : "退出")}了膨胀），巡航不会{(on ? "进入" : "退出")}膨胀。");
            _manualSkipLogged = true;
            return;
        }
        _expectDil = on;
        ResetPace();
        _lastDilCall = DateTime.UtcNow;
        await _b.Action("dilation", on ? "&on=1" : "&on=0");
    }
    private int _novaTarget;

    /// <summary>
    /// SN achievements as (wiki achievement number, SN). The JP wiki Supernova page: the in-game achievement
    /// order is the right time for each SN. In-game achievement ids are the wiki number minus 1.
    /// </summary>
    private static readonly (int ach, int sn)[] SnAchievements =
    {
        (91, 1), (92, 2), (95, 3), (97, 5), (101, 6), (102, 8), (103, 10), (106, 20), (109, 25), (124, 50),
        (135, 80), (139, 100), (144, 120), (148, 150), (152, 152), (156, 156), (175, 160), (208, 200),
    };

    /// <summary>Highest SN whose achievement is due: already unlocked, or the achievement right before it is.</summary>
    private async Task<(int sn, string why)> AchievementTarget()
    {
        JsonElement a = await _b.Get("raw?path=data.unlockedAch&depth=1");
        var have = new HashSet<int>(a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32() + 1) : Enumerable.Empty<int>());
        int best = 0; string why = "";
        for (int i = 0; i < SnAchievements.Length; i++)
        {
            var (ach, sn) = SnAchievements[i];
            // Due when this achievement or anything after it (up to the next SN achievement) is done:
            // achievements are often taken a little out of order (e.g. #153 EP before #152 SN 152).
            int upper = Math.Min(ach + 4, i + 1 < SnAchievements.Length ? SnAchievements[i + 1].ach - 1 : ach);
            int done = Enumerable.Range(ach - 1, upper - ach + 2).Where(have.Contains).DefaultIfEmpty(0).Max();
            if (done == 0) continue;
            best = sn;
            why = have.Contains(ach) ? $"成就 #{ach} 已拿到" : $"成就 #{done} 已拿到，#{ach}（SN {sn}）该做了";
        }
        return (best, why);
    }

    internal DtpPlanner.Mode TreeModeAt(int bought) =>
        _novaActive ? DtpPlanner.Mode.Nova :
        Fast && _s.ScienceTree && _s.AutoTreeMode && _s.BuyDtp && bought <= _s.DtpTarget
            ? DtpPlanner.Mode.DP : _s.TreeMode;

    /// <summary>SN targets by DTP from the JP wiki DTP guide (EN guide for DTP 40).</summary>
    private static int NovaTarget(int dtp) =>
        new (int dtp, int sn)[] { (5, 80), (8, 105), (16, 120), (18, 128), (22, 149), (35, 152), (40, 154), (45, 156) }
            .Where(x => x.dtp <= dtp).Select(x => x.sn).DefaultIfEmpty(0).Max();

    private double dilClock,epBest,_dilReal;
    private DateTime epChanged;
    bool _running;
    public bool Running { get=>_running; set { if(!value && _running) _session++; _running=value; } }
    public event Action Stopped;

    public Pilot(Bridge b, PilotSettings s, Action<string> log) { _b = b; _s = s; _log = log; }

    public void Reset()
    {
        RefreshStrategy();
        _easy.Clear();
        _dilSamples.Clear();
        _pace.Clear();
        _peakEP = _peakIP = double.NegativeInfinity;
        _lastPlannedDtp = -1;
        _lastPlannedMode = null;
        _wdEtr=double.NaN;
        epChanged=DateTime.MinValue;
        dilClock=0;
        _lastTick = DateTime.UtcNow;
    }

    public async Task Tick(JsonElement st)
    {
        int token=_session;
        bool started=Running;
        try
        {
            if(started)_b.Gate.Value=()=>Running && token==_session;
            await TickCore(st);
        }
        catch(OperationCanceledException) when (!Running || token!=_session) { }
        finally { _b.Gate.Value=null; }
    }

    private async Task TickCore(JsonElement st)
    {
        DateTime now = DateTime.UtcNow;
        double wallDt = Math.Min(5, (now - _lastTick).TotalSeconds);
        _lastTick = now;
        if (!Running)
        {
            if (Adaptive && now >= _previewDue)
            {
                _previewDue = now.AddSeconds(4);
                _preview = await Strategy.Read(_b,st);
            }
            return;
        }
        int session = _session;
        bool Current() => Running && session == _session;
        if (st.At("realtime").ValueKind == JsonValueKind.Number && st.At("realtime").GetDouble() < 25) return; // save still loading

        double timeScale = st.At("speed.effective").ValueKind == JsonValueKind.Number ? st.At("speed.effective").GetDouble()
                         : st.At("speed.timeScale").ValueKind == JsonValueKind.Number ? st.At("speed.timeScale").GetDouble() : 1;
        _over = Math.Max(1, timeScale / 20000);
        // The rounded game clock can stay constant for long periods at high magnitudes.
        if (Adaptive && !Strategy.Valid(st)) return;
        ObserveRun(st);
        if (await AssistEt3(st,now) || !Current()) return;
        double etrT = RealTime(st);
        if (etrT != _wdEtr) { _wdEtr = etrT; _wdSince = DateTime.UtcNow; _wdKicks = 0; }
        else if ((DateTime.UtcNow - _wdSince).TotalSeconds > 15)
        {
            _wdSince = DateTime.UtcNow;
            if (++_wdKicks <= 3)
            {
                _log("游戏时钟 15 秒没有更新，等待游戏恢复。");
                
            }
            return;
        }

        bool inDil = st.Bool("eternity.inDilation");
        bool settling = (now - _lastDilCall).TotalSeconds < 5;
        if (settling && _expectDil==inDil) { _lastDilCall=DateTime.MinValue; settling=false; }
        if (_expectDil.HasValue && inDil != _expectDil.Value && !settling)
        {
            _manualHold = true;
            _manualDil = inDil;
            _manualSkipLogged = false;
            _manualSince = now;
            ResetPace();
            _novaActive=_novaRequested=_forcePlan=false;
            _novaSamples.Clear();
            _log($"检测到你手动{(inDil ? "进入" : "退出")}了膨胀：巡航先停手，不切换膨胀、不洗点、不冲超新星。" +
                (_s.ManualResumeSeconds > 0 ? $"停手 {_s.ManualResumeSeconds} 秒后自动接管，也可点「恢复自动膨胀」立即交还。" : "点「恢复自动膨胀」交还。"));
        }
        if (!settling) _expectDil = inDil;
        if (_manualHold && _s.ManualResumeSeconds > 0 && (now - _manualSince).TotalSeconds >= _s.ManualResumeSeconds)
        {
            ResumeDilation(now);
            _log($"已 {_s.ManualResumeSeconds} 秒没有手动切换膨胀，巡航自动接管。暂缓换树和冲超新星 {TreeDelayLeft} 秒。");
        }
        bool holdIn = _manualHold && _manualDil;
        if (_manualHold && Fast) return;
        if (holdIn && !st.Bool("infinity.broken"))
            try { await _b.Action("breakinfinity", "&on=1"); } catch (Exception) { } // keeps the IP adjuster from resetting your run
        ObserveEc(st);
        if (await CheckMilestone(st,now) || !Current()) return;
        bool ownEc = OwnEc(st);
        double lgEP = Big.Lg(st.At("eternity.EP"));

        if (lgEP>=UnityLgEP && !Strategy.InChallenge(st) && _s.AutoUnite)
        {
            await FinishUnity(st,Current);
            return;
        }
        // After Unity the run starts unbroken. canBreak is not the unlock: it stayed false with 9/9 challenges done
        // and the in-game button available, so use the challenge count. Retry at most every 10 s.
        if (CanBreakInfinity(st,ownEc) && !holdIn && (now - _lastBreak).TotalSeconds >= 10)
        {
            _lastBreak = now;
            await _b.Action("breakinfinity", "&on=1");
            _log("挑战已全部完成，请求打破无限。");
            return;
        }

        // Manual Unity gate
        if (_s.StopAtUnity && lgEP >= UnityLgEP && !Strategy.InChallenge(st))
        {
            _log($"EP 已达到 1.08e2466，可以 Unity 了。巡航停止：请手动 Unite（攻略：第一个星座选白羊座 ♈）。");
            Running = false;
            Stopped?.Invoke();
            return;
        }

        // R1: buy / ascend until the game's own autobuyers exist
        if (_s.BuyWhenNoAuto)
        {
            if (!st.Bool("automation.HasAutoBuy")) await _b.Action("buyall");
            if (!st.Bool("automation.HasAutoAscend")) await _b.Action("ascendall");
        }

        // R1b: keep the game's own Automation tab on the guide settings for this stage
        if (!Current()) return;
        Strategy next = Adaptive ? await Strategy.Read(_b,st,ownEc) : null;
        if (!Current()) return;
        bool changed = next != _plan;
        if (changed)
        {
            ClearBreakRun();
            epChanged=DateTime.MinValue;
            _peakEP=double.NegativeInfinity;
            _plan=next;
            _tracker.Clear();
            _peakIP=double.NegativeInfinity;
            if (next!=null) _log("阶段切换 · " + Status);
        }
        if (next?.Phase == Phase.Wait) return;
        if (_s.ManageGameAutomation && (changed || (now - _lastAutoProfile).TotalSeconds >= 20)
            && next?.Protected != true && !holdIn && !_novaActive)
        {
            await AutoProfile.Apply(_b, st, _s, _log, next, Current);
            if (!Current()) return;
            _lastAutoProfile = now;
            if (changed) return; // observe the applied switches before making any reset decision
        }

        // R1b2: after a Unity: animals, Infinity Challenges, Eternity Challenges
        bool inChal = Strategy.Blocked(st,ownEc);
        if (!inChal) _ownedChallenge="";
        if (inChal && Fast)
        {
            int ic=st.At("infinity.activeChallenge").GetInt32();
            string id=ic>=0 ? $"IC{ic+1}" : $"EC{st.At("eternity.activeChallenge").GetInt32()+1}";
            if (id!=_ownedChallenge) return;
        }
        // Give the lab its normal capped purchase before spending the remaining EP on AP.
        bool labFirst = PostBreakEnabled && !inChal && !ownEc && !inDil && !_manualHold && !_novaActive &&
            st.Bool("eternity.broken") && st.Bool("eternity.labUnlocked") && !NearUnity(st) &&
            Big.Num(st.At("eternity.animals")) is >=7 and <20 && (_s.LabAllocateRP || _s.LabBuyWithEP);
        if (labFirst) await LabRules(st);
        if (!Current()) return;
        if (_s.AutoChallenges && !holdIn && !_novaActive) inChal = await ChallengeRules(st, inDil, now);
        if (!Current() || inChal || Strategy.Blocked(st,ownEc)) return;

        if (next != null && (next.Long || next.Phase==Phase.Passive) && !_novaActive && !inDil && !holdIn)
        {
            string reason=_tracker.Decide(next,st,now,ownEc);
            if (reason!=null)
            {
                // Confirm on a fresh snapshot: automation, a manual action or a challenge may have intervened.
                JsonElement fresh=await _b.Get("state");
                if (!Current() || !Adaptive || fresh.Bool("eternity.inDilation") ||
                    OwnEc(fresh)!=ownEc || await Strategy.Read(_b,fresh,ownEc)!=next || !Current() ||
                    _tracker.Decide(next,fresh,DateTime.UtcNow,ownEc)!=reason) return;
                _tracker.Sent(DateTime.UtcNow);
                await _b.Action("infinity");
                _log($"请求无限结算 · {reason}，待领 {Big.Show(fresh.At("infinity.pendingIP"))} IP");
                return;
            }
        }

        if (ownEc) return; // no Eternity, supernova or respec inside the challenge

        // R1c: supernova push (decides the tree mode, so it runs before the tree rules)
        bool readyForUnity=ReadyToUnite(st);
        if (readyForUnity && _novaActive) { _novaActive=_forcePlan=false; _novaSamples.Clear(); }
        bool beforeNova=_novaActive;
        if (!_manualHold && !inChal && now>=_treeResumeAt && !readyForUnity)
            await NovaRules(st, inDil, wallDt * timeScale);
        if (!Current() || beforeNova!=_novaActive) return;
        if (_novaActive) inDil = false;

        // R2: dilation tree (a respec would end a manual dilation run)
        _changedTree=false;
        if (st.Bool("eternity.dilationTreeUnlocked") && !holdIn) await TreeRules(st);
        if (_changedTree || !Current()) return;

        // R2b: laboratory
        if (!labFirst && st.Bool("eternity.labUnlocked") && (_s.LabAllocateRP || _s.LabBuyWithEP)) await LabRules(st);

        // R2c: dilation upgrades (DP) and supernova
        if (_s.AutoDilationUpgrades && st.Bool("eternity.dilationUnlocked")) await DuRules(st);
        if (!readyForUnity && now>=_treeResumeAt && !_manualHold && (_s.AutoSupernova || _novaActive) && st.Bool("eternity.supernovaUnlocked") && !inDil && !st.Bool("automation.autoSupernova")
            && Big.Lg(st.At("revolution.score")) >= Big.Lg(st.At("eternity.supernovaReq")))
        {
            JsonElement r = await _b.Action("supernova");
            _log($"超新星：{Big.Show(r.At("result.before"))} → {Big.Show(r.At("result.after"))} 级");
        }

        // R3: dilation loop
        if (_s.DilationLoop && !_novaActive && !_manualHold && !inChal && st.Bool("eternity.dilationUnlocked") && (now - _lastDilSwitch).TotalSeconds > 5)
            await DilationRules(st, inDil, wallDt * timeScale);

        // R4: Eternity at peak EP/second (outside dilation, when the game's auto eternity is off)
        if (_s.EternityPeak && now>=_retryEternity && !_novaActive && !inDil && !inChal && !st.Bool("automation.autoEternity")
            && Big.Lg(st.At("infinity.IP")) >= Strategy.EternityGate) // pendingEP appears before it can be claimed
        {
            double t = RealTime(st);
            if (t < _lastEtrTime) _peakEP = double.NegativeInfinity;
            _lastEtrTime = t;
            double lgGain = Big.Lg(st.At("eternity.pendingEP"));
            if (t>0 && t*timeScale > _s.PeakMinSeconds && double.IsFinite(lgGain))
            {
                if (epChanged==DateTime.MinValue || lgGain>epBest+0.001 || lgGain<epBest-0.01)
                { epBest=lgGain; epChanged=now; }
                bool firstStall = Big.Num(st.At("eternity.eters"))==0 && lgGain>=0 &&
                    (now-epChanged).TotalSeconds>=3;
                // Until Eternity is broken the pending EP is fixed at the IP cap, so waiting gains nothing.
                bool fixedGain = st.At("eternity.broken").ValueKind==JsonValueKind.False && lgGain>=0;
                // Goal is EP orders of magnitude (Unity at e2466), so maximise log10 growth per game second:
                // rate = (lg(EP + pending) - lg EP) / t, harvest once it falls off its peak.
                double hi = Math.Max(lgEP, lgGain), lo = Math.Min(lgEP, lgGain);
                double lgSum = hi + Math.Log10(1 + Math.Pow(10, lo - hi));
                double rate = double.IsInfinity(lgEP) ? lgGain - Math.Log10(t) : Math.Log10(Math.Max(1e-300, (lgSum - lgEP) / t));
                _peakEP = Math.Max(_peakEP, rate);
                bool reachUnity=lgSum>=UnityLgEP;
                if (!reachUnity && await ExtendForAp(st, now)) return;
                if (!Current()) return;
                if (reachUnity || firstStall || fixedGain || rate < _peakEP + Math.Log10(1 - _s.PeakDropPercent / 100))
                {
                    var check=await _b.Get("state");
                    if (!Current() || !check.Bool("ok") || Strategy.InChallenge(check) ||
                        check.Bool("eternity.inDilation") || check.Bool("automation.autoEternity") ||
                        Big.Lg(check.At("infinity.IP")) < Strategy.EternityGate ||
                        Big.Lg(check.At("eternity.pendingEP"))<0 ||
                        Big.Num(check.At("eternity.eters"))!=Big.Num(st.At("eternity.eters"))) return;
                    if (!reachUnity && _s.AutoChallenges && await SpendRunOnAp(check))
                    {
                        // IP fell below the gate: one more Infinity refills it, then this Eternity goes ahead.
                        JsonElement left=await _b.Get("state");
                        if (!Current() || !Strategy.Valid(left) || Strategy.InChallenge(left) ||
                            left.Bool("eternity.inDilation") || left.Bool("automation.autoEternity") ||
                            Big.Num(left.At("eternity.eters"))!=Big.Num(check.At("eternity.eters")) ||
                            Big.Lg(left.At("infinity.IP"))<Strategy.EternityGate) return;
                    }
                    if (!Current()) return;
                    epChanged=DateTime.MinValue;
                    _retryEternity=now.AddSeconds(3);
                    _log(reachUnity ? "待领 EP 足够统一，立即结算。" : fixedGain ? $"已达永恒门槛，未打破永恒前 EP 固定，立即永恒（待领 {Big.Show(st.At("eternity.pendingEP"))}）。" : firstStall ? "首轮永恒待领收益持平，立即结算。" : $"Eternity：EP 每游戏秒涨的数量级已从峰值回落 {_s.PeakDropPercent}%（待领 {Big.Show(st.At("eternity.pendingEP"))}，现有 {Big.Show(st.At("eternity.EP"))}）");
                    await _b.Action("eternity");
                    _expectDil = false;
                    _peakEP = double.NegativeInfinity;
                    bool challengeReady=_s.AutoChallenges && NextEc(check,now) is {ready:true};
                    if (!reachUnity && !challengeReady && _s.DilationLoop && st.Bool("eternity.dilationUnlocked"))
                    {
                        await Dil(true);
                        _log("Eternity 完成，进膨胀跑一轮涨 DP（买 DU7 / DTP），停滞后再出来刷 EP。");
                        _lastDilSwitch = DateTime.UtcNow;
                    }
                }
            }
        }

        // R5: Infinity at peak IP/second (when the game's auto infinity is off)
        if (Current() && !Adaptive && _s.InfinityPeak && !st.Bool("automation.autoInfinity") &&
            !inChal && !inDil && !holdIn && !_novaActive)
        {
            double t = Big.Num(st.At("infinity.time"));
            if (t < _lastInfTime) _peakIP = double.NegativeInfinity;
            _lastInfTime = t;
            double lgGain = Big.Lg(st.At("infinity.pendingIP"));
            if (t > _s.PeakMinSeconds && !double.IsInfinity(lgGain))
            {
                double rate = lgGain - Math.Log10(t);
                _peakIP = Math.Max(_peakIP, rate);
                if (rate < _peakIP + Math.Log10(1 - _s.PeakDropPercent / 100))
                {
                    _log($"Infinity：IP/秒 已从峰值回落（待领 {Big.Show(st.At("infinity.pendingIP"))}）");
                    await _b.Action("infinity");
                    _peakIP = double.NegativeInfinity;
                }
            }
        }
    }

    private async Task TreeRules(JsonElement st)
    {
        JsonElement tree = await _b.Get("tree");
        if (!tree.Bool("ok") || tree.At("build").ValueKind!=JsonValueKind.String) return;
        int bought = (int)Math.Round(Big.Num(tree.At("dtpBought")));
        string current = tree.At("build").GetString() ?? "";

        if (_s.BuyDtp && !_novaActive && !st.Bool("automation.autoBuyDTP") && double.IsFinite(Big.Lg(tree.At("nextDtpCost"))) && Big.Lg(tree.At("DP")) >= Big.Lg(tree.At("nextDtpCost")) && bought < 65)
        {
            JsonElement r = await _b.Action("buydtp");
            int after = (int)Big.Num(r.At("result.after"));
            if (after > bought) { _log($"买入 DTP：{bought} → {after}"); _changedTree=true;return; }
        }

        if (!_s.ScienceTree || _manualHold || DateTime.UtcNow < _retryTree || DateTime.UtcNow<_treeResumeAt || ReadyToUnite(st)) return;
        int used=DtpPlanner.Total(DtpPlanner.Parse(current));
        if (used>bought || bought==0) return;
        var mode=TreeModeAt(bought);
        bool achievement=_s.DoAchievement140 && !_s.Achievement140Done && bought>=13;
        // Never wipe a fully invested tree just to migrate a saved manual preset.
        // A leftover supernova build (cruise restarted mid-push) is not a manual preset: let it switch back.
        bool leftoverNova=_s.TreeMode!=DtpPlanner.Mode.Nova && current==DtpPlanner.Format(DtpPlanner.Plan(DtpPlanner.Mode.Nova,bought));
        if (used==bought && mode!=_s.TreeMode && !leftoverNova && !_forcePlan && !_novaActive && !achievement) return;
        if (Fast && !_forcePlan && !_novaActive && _s.BuyDtp &&
            mode==DtpPlanner.Mode.DP && !achievement &&
            _sprint.Hold(bought,used,_s.DtpTarget,_s.DtpGroup,Big.Lg(tree.At("DP")),DateTime.UtcNow)) return;
        if ((DateTime.UtcNow - _lastTreeApply).TotalSeconds < 60) return;

        // One-time achievement 140 build (needs 13 DTP), then back to the normal plan.
        if (_s.DoAchievement140 && !_s.Achievement140Done && bought >= 13)
        {
            JsonElement ach = await _b.Get("raw?path=data.unlockedAch&depth=1");
            bool has = ach.ValueKind == JsonValueKind.Array && ach.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.Number && (a.GetInt32() == 139 /* ids start at 0: in-game #140 */));
            if (has)
            {
                _s.Achievement140Done = true;
                _s.Save();
                _log("成就 140 已拿到，恢复正常加点。");
                _lastPlannedDtp = -1;
            }
            else if (!_achPending || DtpPlanner.Total(DtpPlanner.Parse(current)) != 13)
            {
                _achPending=await Apply(DtpPlanner.Achievement140, "成就 140（每个节点 1 级，一次性）", st);
                return;
            }
            else return; // waiting for the achievement to register
        }

        string planned = DtpPlanner.Format(DtpPlanner.Plan(mode, bought));
        if (planned==current) {
            if (_forcePlan && !_novaActive && _s.DilationLoop && !st.Bool("eternity.inDilation"))
            {
                await Dil(true);
                _changedTree=true;
                _lastDilSwitch=DateTime.UtcNow;
            }
            _forcePlan=false;return;
        }
        if (bought == _lastPlannedDtp && mode == _lastPlannedMode && !_forcePlan) return;
        if(await Apply(planned, $"{DtpPlanner.ModeNames[mode]} · {bought} DTP", st,mode))
        {
            _lastPlannedDtp=bought;
            _lastPlannedMode=mode;
            _forcePlan=false;
        }
    }

    /// <summary>
    /// Lab RP rule (revolution-idle-guide dilation upgrades page + JP wiki):
    /// DTP 16+: everything into #6 (Common Exponent); DTP 2-15: #5 up to 1000 RP, rest #6; before DTP by DU1 level.
    /// Returns (lab id 0-based, amount) for the free RP.
    /// </summary>
    public static List<(int id, int amount)> LabSplit(int dtp, int free, double lv5, double du1 = 0, double lv1 = double.NaN, double lv4 = 0, double lv6 = 0)
    {
        var plan = new List<(int, int)>();
        if (free <= 0) return plan;
        if (!double.IsNaN(lv1)) // before Dilation (Guide:Break Eternity): 2 RP in #4, IP gain #1, then #5:#6 = 1:2 for score
        {
            void Put(int id, double n) { int k=(int)Math.Clamp(n,0,free); if (k>0) { plan.Add((id,k)); free-=k; } }
            Put(3, 2 - lv4);
            Put(0, 12 - lv1);
            // Carry the fraction across ticks using actual invested levels. No respec.
            Put(4, Math.Round((lv5 + lv6 + free) / 3.0) - lv5);
            Put(5, free);
            return plan;
        }
        if (dtp >= 16) { plan.Add((5, free)); return plan; }
        if (dtp >= 2)
        {
            int to5 = (int)Math.Clamp(1000 - lv5, 0, free);
            if (to5 > 0) plan.Add((4, to5));
            if (free - to5 > 0) plan.Add((5, free - to5));
            return plan;
        }
        // Before DTP: DU1 < 660 all #6; DU1 660-695: 250-600 RP in #5 (we use 400), rest #6.
        if (du1 >= 660)
        {
            int to5 = (int)Math.Clamp(400 - lv5, 0, free);
            if (to5 > 0) plan.Add((4, to5));
            if (free - to5 > 0) plan.Add((5, free - to5));
        }
        else plan.Add((5, free));
        return plan;
    }

    private DateTime _rpRetry;
    private async Task<int> SpendRp(int id,int amount,bool exact)
    {
        if (!exact) return await AddRp(id,amount);
        var reply=(await _b.Action("rpexact",$"&id={id}&amount={amount}")).At("result");
        double gained=Big.Num(reply.At("gained")), spent=Big.Num(reply.At("spent"));
        double rounded=Math.Round(gained);
        if (Big.Num(reply.At("requested"))!=amount || !double.IsFinite(spent) || !double.IsFinite(gained) ||
            rounded<0 || rounded>amount || Math.Abs(gained-rounded)>1e-5 || Math.Abs(spent-rounded)>1e-5 ||
            !reply.At("attempted").TryIndex() || rounded>Big.Num(reply.At("attempted")))
            return -1;
        return (int)rounded;
    }

    /// <summary>Compatibility path for older plugins. Always restore the player's custom amount.</summary>
    public async Task<int> AddRp(int id, int amount)
    {
        JsonElement set = await _b.Set("eternity.lastRPAmount", amount);
        int previous = set.At("before").ValueKind == JsonValueKind.Number ? set.At("before").GetInt32() : 100;
        try
        {
            JsonElement r = await _b.Action("rpbuy", $"&id={id}&n=3");
            double delta=Big.Num(r.At("result.after"))-Big.Num(r.At("result.before"));
            if (delta>0 && delta<=amount && Math.Round(delta)==delta) return (int)delta;
            return (int)Math.Round(Big.Num(r.At("result.freeBefore")) - Big.Num(r.At("result.freeAfter")));
        }
        finally
        {
            // Restore the temporary manual purchase amount even when a stop interrupted the purchase.
            var gate=_b.Gate.Value;
            try { _b.Gate.Value=null;await _b.Set("eternity.lastRPAmount",previous); }
            finally { _b.Gate.Value=gate; }
        }
    }

    private async Task LabRules(JsonElement st)
    {
        JsonElement lab = await _b.Get("lab");
        int dtp = (int)Big.Num(st.At("eternity.dtpBought"));

        if (_s.LabAllocateRP && DateTime.UtcNow>=_rpRetry && !lab.Bool("gameAutoRP") && !st.Bool("automation.autoRP") &&
            lab.At("rp").ValueKind==JsonValueKind.Array && lab.At("rp").GetArrayLength()>=6)
        {
            int free = (int)Math.Floor(Big.Num(lab.At("freeRP")));
            double lv5 = Big.Num(lab.At("rp").EnumerateArray().ElementAt(4).At("level"));
            double Lab(int i) => Big.Num(lab.At("rp").EnumerateArray().ElementAt(i).At("level"));
            double du1 = st.At("eternity.dilationUpgrades").ValueKind == JsonValueKind.Array ? Big.Num(st.At("eternity.dilationUpgrades").EnumerateArray().FirstOrDefault()) : 0;
            foreach (var (id, amount) in LabSplit(dtp, free, lv5, du1, st.Bool("eternity.dilationUnlocked") ? double.NaN : Lab(0), Lab(3), Lab(5)))
            {
                if (!Running || !_s.LabAllocateRP) break;
                _rpRetry=DateTime.UtcNow.AddSeconds(5);
                int added = await SpendRp(id, amount,lab.Bool("exactRP"));
                if (added!=amount)
                {
                    _rpRetry=DateTime.UtcNow.AddSeconds(5);
                    _log($"实验室 #{id+1} 计划 {amount} RP，{(added<0?"回执不一致":$"确认 {added} RP")}。5 秒后按最新余额重新计算。");
                    break;
                }
                _rpRetry=DateTime.MinValue;
                _log($"实验室：{amount} 点 RP 放进 #{id + 1}（{dtp} DTP 规则）");
            }
        }

        // Unity guide: hold EP >= 1.08e2466, do not spend EP on lab near it.
        if (_s.LabBuyWithEP && Big.Lg(st.At("eternity.EP")) < UnityLgEP - 10)
        {
            double lgEP = Big.Lg(lab.At("EP"));
            // JP wiki: Base first while it is 0 (LP = (Base x Mult)^Power), then cheapest; ties Power > Base > Mult.
            int[] tie = { 1, 2, 0 };
            foreach (JsonElement u in lab.At("upgrades").EnumerateArray()
                         .OrderBy(u => u.At("id").GetInt32() == 0 && Big.Num(u.At("level")) < 1 ? 0 : 1)
                         .ThenBy(u => Math.Round(Big.Lg(u.At("cost")), 3))
                         .ThenBy(u => tie[u.At("id").GetInt32()]))
            {
                if (Big.Lg(u.At("cost")) > lgEP - 2) break; // spend at most 1% of EP: EP orders are the Unity goal
                int id = u.At("id").GetInt32();
                JsonElement r = await _b.Action("labbuy", $"&id={id}");
                _log($"实验室升级 {id + 1}：{Big.Show(r.At("result.before"))} → {Big.Show(r.At("result.after"))} 级（花费 EP）");
                break; // one purchase per tick; EP changed
            }
        }
    }

    /// <summary>Manual: refund all RP, put #1-#4 back where they were, then split the rest by the guide rule.</summary>
    public async Task LabReallocate(int dtp)
    {
        JsonElement lab = await _b.Get("lab");
        if (lab.Bool("gameAutoRP")) throw new InvalidOperationException("游戏正在自动分配 RP，未洗点。");
        async Task Allocate(int id,int amount)
        {
            int added=await SpendRp(id,amount,lab.Bool("exactRP"));
            if(added!=amount)throw new InvalidOperationException("RP 回执不完整，已停止后续分配，请核对实验室。");
        }
        int[] keep = lab.At("rp").EnumerateArray().Take(4).Select(r => (int)Big.Num(r.At("level"))).ToArray();
        await _b.Action("labrespec");
        JsonElement after = await _b.Get("lab");
        int free = (int)Math.Floor(Big.Num(after.At("freeRP")));
        _log($"实验室已洗点，可分配 RP {free}");
        for (int i = 0; i < 4 && free > 0; i++)
        {
            int k = Math.Min(keep[i], free);
            if (k > 0) { await Allocate(i, k); free -= k; }
        }
        foreach (var (id, amount) in LabSplit(dtp, free, 0))
            await Allocate(id, amount);
        JsonElement fin = await _b.Get("lab");
        _log("实验室重分配完成：" + string.Join(" ", fin.At("rp").EnumerateArray().Select((r, i) => $"#{i + 1}={Big.Show(r.At("level"))}")));
    }

    /// <summary>
    /// Dilation upgrades, per revolution-idle-guide "Dilation Upgrades" page: DU1 first, DU2 about half of DU1,
    /// then DU3, DU4-6, DU7-9 last. Target proportions = the guide's benchmark at the first DTP
    /// (580/276/170/124/93/75/58/48/31). Each step buys one level of the DU furthest below its proportion;
    /// if that one is not affordable we wait for it (priority), we do not spend on a lower one.
    /// Spending cap (JP wiki rule of thumb): a level may cost at most 6.542% of the next DTP.
    /// </summary>
    public static readonly double[] DuBenchmark = { 580, 276, 170, 124, 93, 75, 58, 48, 31 };
    public const double DuShareOfTarget = 0.06542;

    public static int NextDu(double[] levels)
    {
        int best = 0;
        for (int i = 1; i < levels.Length && i < DuBenchmark.Length; i++)
            if (levels[i] / DuBenchmark[i] < levels[best] / DuBenchmark[best]) best = i;
        return best;
    }

    private async Task DuRules(JsonElement st)
    {
        JsonElement arr = st.At("eternity.dilationUpgrades");
        if (arr.ValueKind != JsonValueKind.Array) return;
        double[] lv = arr.EnumerateArray().Select(Big.Num).ToArray();
        int dtp = (int)Big.Num(st.At("eternity.dtpBought"));
        string cap = "";
        if (st.Bool("eternity.dilationTreeUnlocked") && dtp < 65)
            cap = "&maxlg=" + (Big.Lg(st.At("eternity.nextDtpCost")) + Math.Log10(DuShareOfTarget)).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var bought = new int[lv.Length];
        // Use observed pending EP, since the multiplier can depend on achievements.
        // The guide's ratios aim at DP and never pick DU7 once it is past 58/580 of DU1, so for the EP goal it goes first,
        // still under the same 6.542%-of-next-DTP cap.
        double bound=dtp<65 && st.Bool("eternity.dilationTreeUnlocked")
            ? Big.Lg(st.At("eternity.nextDtpCost")) + Math.Log10(DuShareOfTarget) : double.PositiveInfinity;
        if (_s.UnityRushDu7 && dtp >= _s.DtpTarget && lv.Length > 6 && Big.Lg(st.At("eternity.EP")) < UnityLgEP)
            for (int step = 0; step < (Fast ? 5 : 50) && Running; step++)
            {
                int count=Sprint.Batch(6,lv[6],bound,Fast ? 10 : 1);
                if(count==0) break;
                JsonElement r = await _b.Action("dubuy", $"&id=6&n={count}{cap}");
                if (r.At("result.bought").ValueKind != JsonValueKind.Number || r.At("result.bought").GetInt32() == 0) break;
                int amount=r.At("result.bought").GetInt32();
                double updated=Big.Num(r.At("result.after"));
                if (amount<0 || amount>count || updated<=lv[6]) return;
                lv[6]=updated;
                bought[6]+=amount;
                if (amount<count) break;
            }
        for (int step = 0; step < 30; step++)
        {
            if(lv.Length==0) break;
            int id = NextDu(lv);
            if (Sprint.Batch(id,lv[id],bound,1)==0 || (id==6 && bought[6]>0)) break;
            JsonElement r = await _b.Action("dubuy", $"&id={id}&n=1{cap}");
            if (r.At("result.bought").ValueKind != JsonValueKind.Number || r.At("result.bought").GetInt32() == 0) break; // wait for it
            lv[id] = Big.Num(r.At("result.after"));
            bought[id]++;
        }
        var parts = bought.Select((n, i) => n > 0 ? $"DU{i + 1}+{n}" : null).Where(x => x != null).ToList();
        if (parts.Count > 0) _log((dtp < _s.DtpTarget ? $"膨胀升级（冲 {_s.DtpTarget} DTP，按攻略比例）：" : "膨胀升级（DU7 优先冲 Unity，其余按攻略比例）：") + string.Join(" ", parts));
    }

    private DateTime _chalSince = DateTime.MinValue;
    private string _chalKey = "";
    private readonly Dictionary<string, DateTime> _chalCooldown = new();

    /// <summary>
    /// Post-Unity rebuild (guide "entering-unity"): spend AP on animals (7 = Lab, 81 = Dilation), clear the 9 Infinity
    /// Challenges (needed to break Infinity), then the Eternity Challenges difficulty by difficulty (needed for Dilation).
    /// Returns true while a challenge is running, so the dilation / supernova / Eternity-peak rules stay out of the way.
    /// </summary>
    private async Task<bool> ChallengeRules(JsonElement st, bool inDil, DateTime now)
    {
        bool ownEc = OwnEc(st);
        if (inDil && !ownEc) return false;
        if (!ownEc && !Strategy.InChallenge(st)) await ZooRules(st, now);

        int ic = (int)Big.Num(st.At("infinity.activeChallenge"));
        int ec = (int)Big.Num(st.At("eternity.activeChallenge"));


        // Running a challenge: finish it, or give up after a while.
        if (ownEc && ic < 0 && await EcProgress(st, now)) return true;
        if (ic >= 0 || (ec >= 0 && !ownEc))
        {
            string key = ic >= 0 ? $"IC{ic + 1}" : $"EC{ec + 1}";
            if (key != _chalKey) { _chalKey = key; _chalSince = now; }
            if ((now - _chalSince).TotalSeconds > _s.ChallengeGiveUpSeconds)
            {
                await _b.Action(ic >= 0 ? "exitic" : "exitec");
                _chalCooldown[key] = now.AddMinutes(10);
                _log($"{key} 打了 {_s.ChallengeGiveUpSeconds:0} 秒没完成，先退出，10 分钟后再试。");
                _chalKey = "";
                return false;
            }
            return true;
        }
        _chalKey = "";
        bool Ready(string k) => !_chalCooldown.TryGetValue(k, out DateTime t) || now >= t;

        // Before the Infinity Challenges: entering an Eternity Challenge resets them anyway.
        if (!ownEc && await StartEc(st, now)) return true;

        // Infinity Challenges: first unfinished one (the game refuses locked ones).
        if (st.Bool("infinity.challengesUnlocked") && st.At("infinity.challenges").ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (JsonElement done in st.At("infinity.challenges").EnumerateArray())
            {
                if (done.ValueKind == JsonValueKind.False && Ready($"IC{i + 1}"))
                {
                    await _b.Action("enteric", $"&id={i}");
                    JsonElement after = await _b.Get("state");
                    if ((int)Big.Num(after.At("infinity.activeChallenge")) == i)
                    {
                        _ownedChallenge=$"IC{i+1}";
                        _log($"进入 Infinity 挑战 IC{i + 1}（打完 9 个才能破除 Infinity）。");
                        return true;
                    }
                    _chalCooldown[$"IC{i + 1}"] = now.AddMinutes(2); // locked for now
                }
                i++;
            }
        }

        return false;
    }

    internal static bool ReadyToUnite(JsonElement st)
    {
        double a=Big.Lg(st.At("eternity.EP")),b=Big.Lg(st.At("eternity.pendingEP"));
        if (a>=UnityLgEP) return true;
        if (Big.Lg(st.At("infinity.IP"))<Strategy.EternityGate || !double.IsFinite(b))return false;
        return Math.Max(a,b)+Math.Log10(1+Math.Pow(10,-Math.Abs(a-b)))>=UnityLgEP;
    }
    private async Task<bool> Apply(string build, string why, JsonElement st, DtpPlanner.Mode? mode=null)
    {
        var check=await _b.Get("state");
        if (!Running || !_s.ScienceTree || !Strategy.Valid(check) || Strategy.InChallenge(check) ||
            (mode.HasValue && mode.Value!=TreeModeAt((int)Big.Num(check.At("eternity.dtpBought")))) ||
            _manualHold || !check.Bool("eternity.dilationTreeUnlocked") ||
            Big.Num(check.At("eternity.dtpBought"))!=Big.Num(st.At("eternity.dtpBought")) ||
            check.Bool("eternity.inDilation")!=st.Bool("eternity.inDilation") ||
            DateTime.UtcNow<_treeResumeAt || ReadyToUnite(check)) return false;
        _retryTree=DateTime.UtcNow.AddSeconds(10);
        _changedTree=true;
        JsonElement r = await _b.LoadTree(build);
        if(!r.Bool("ok") || r.At("after").ValueKind!=JsonValueKind.String || r.At("after").GetString()!=build)
        {
            _log("换树未确认，10 秒后重新读取实际分配。");
            return false;
        }
        _expectDil = false;
        _lastDilCall = DateTime.UtcNow;
        _lastTreeApply = DateTime.UtcNow;
        bool ok = r.At("ok").ValueKind == JsonValueKind.True;
        _log($"膨胀树加点（{why}）：{r.At("before").GetString()} → {r.At("after").GetString()}{(ok ? "" : "  [游戏拒绝]")}");
        // Observed in game (v1.095): loading a build exits dilation, forces an Eternity and
        // wipes DP, the banked max score and the current dilation run. Go straight back in.
        if (ok && _s.DilationLoop && !_novaActive) // a Supernova push runs outside dilation
        {
            if (_s.AutoEternityOffInDilation && st.Bool("automation.HasAutoEternity")) await _b.Set("automation.autoEternity", false);
            await Dil(true);
            _dilSamples.Clear();
            _lastDilSwitch = DateTime.UtcNow;
            _log("加点会清空 DP 和膨胀最高分，已重新进入膨胀。");
        }
        return true;
    }

    private async Task NovaRules(JsonElement st, bool inDil, double gameDt)
    {
        if (!_s.NovaPush && !_novaRequested && !_novaActive) return;
        if (!st.Bool("eternity.supernovaUnlocked") || !st.Bool("eternity.dilationTreeUnlocked")) return;
        int dtp = (int)Big.Num(st.At("eternity.dtpBought"));
        int sn = (int)Big.Num(st.At("eternity.supernova"));

        if (!_novaActive)
        {
            var mark=Sprint.Nova(dtp);
            _milestoneRun=Fast && !_novaRequested;
            if (_milestoneRun)
            {
                if(mark.points==0 || mark.points<=_sprint.LastNova) return;
                if(sn>=mark.target) { _sprint.LastNova=mark.points;return; }
                _novaPoint=mark.points;
                _novaTarget=mark.target;
            }
            else
            {
                if (!_novaRequested && dtp <= _s.NovaLastDtp) return;
                var (achSn, why) = await AchievementTarget();
                _novaTarget=Math.Max(_s.NovaTargetSn,achSn);
                _log($"成就目标 {achSn}，下限 {_s.NovaTargetSn}。{why}");
            }
            _novaActive=true; _novaRequested=false;_forcePlan=true;
            _novaSamples.Clear(); _novaClock=0; _novaStartSn=_novaLastSn=sn;
            _lastTreeApply = DateTime.MinValue;
            _lastPlannedDtp = -1;
            _log($"冲超新星开始：{dtp} DTP，SN {sn} → {_novaTarget}。换超新星加点、离开膨胀、开 Break Infinity、关自动 Eternity。");
        }

        if (inDil) { await Dil(false); _lastDilSwitch = DateTime.UtcNow; }
        if (st.Bool("automation.autoEternity")) await _b.Set("automation.autoEternity", false);
        if (!st.Bool("infinity.broken")) await _b.Action("breakinfinity", "&on=1");

        _novaClock += gameDt;
        if (sn > _novaLastSn) { _novaLastSn = sn; _novaSamples.Clear(); }
        if (!_milestoneRun && sn >= _novaTarget && sn > _novaStartSn)
        {
            // Reaching an SN achievement may make the next one due (e.g. #148 -> #152 needs 33 DTP first).
            var (achSn, _) = await AchievementTarget();
            if (achSn > _novaTarget) { _novaTarget = achSn; _log($"成就顺序更新：超新星目标提高到 {achSn}。"); }
        }
        bool reached = sn >= _novaTarget;
        double lg = Big.Lg(st.At("revolution.score"));
        double growth = 0;
        if (!reached)
        {
            // Below target: keep going unless score has practically stopped (threshold / 5).
            if (double.IsInfinity(lg) || inDil) return;
            // A reset (tree respec, Eternity, supernova) drops the score: start measuring again.
            if (_novaSamples.Count > 0 && lg < _novaSamples.Last().lg) _novaSamples.Clear();
            _novaSamples.Enqueue((_novaClock, lg));
            while (_novaSamples.Count > 2 && _novaClock - _novaSamples.Peek().t > _s.NovaStallSeconds * _over * 1.5) _novaSamples.Dequeue();
            var oldest = _novaSamples.Peek();
            if (_novaClock - oldest.t < _s.NovaStallSeconds * _over) return;
            growth = (lg - oldest.lg) / Math.Max(1, Math.Abs(oldest.lg)) * 100;
            // Score exponent grows ever slower; estimate the time to the next SN from the recent rate.
            double rate = (lg - oldest.lg) / Math.Max(1, _novaClock - oldest.t);
            double eta = rate > 0 ? (Big.Lg(st.At("eternity.supernovaReq")) - lg) / rate : double.PositiveInfinity;
            if (growth >= _s.NovaStallPercent / 5 && eta <= _s.NovaMaxEtaSeconds * _over) return;
            _log($"超新星：按最近速度，下一级还要约 {eta:0.##e0} 游戏秒（上限 {_s.NovaMaxEtaSeconds:0.#e0}），这轮先停。");
        }

        _novaActive = false;
        if (_milestoneRun) _sprint.LastNova=_novaPoint;
        else { _s.NovaLastDtp = dtp;_s.Save(); }
        _forcePlan=true;
        _lastTreeApply = DateTime.MinValue;
        _lastPlannedDtp = -1;
        _novaSamples.Clear();
        _log($"冲超新星结束：SN {_novaStartSn} → {sn}（目标 {_novaTarget}）" + (reached ? "，已达标。" : $"，分数 {_s.NovaStallSeconds:0} 游戏秒只涨 {growth:0.###}%，先停。") + $"切回 {DtpPlanner.ModeNames[TreeModeAt(dtp)]} 加点，进膨胀跑 DP。");
        if ((!_s.ScienceTree || !Fast) && _s.DilationLoop && st.Bool("eternity.dilationUnlocked"))
        {
            await Dil(true);
            _lastDilSwitch = DateTime.UtcNow;
        }
    }

    private readonly DilationPace _pace = new();

    private async Task DilationRules(JsonElement st, bool inDil, double gameDt)
    {
        if (inDil)
        {
            // Inside dilation the IP adjuster keeps resetting score unless Infinity is broken.
            if (!st.Bool("infinity.broken"))
                try { await _b.Action("breakinfinity", "&on=1"); } catch (Exception) { }
            if (_dilSamples.Count==0) dilClock=0;
            else if (RealTime(st)!=_dilReal) dilClock+=gameDt;
            _dilReal=RealTime(st);
            double t=dilClock;
            // Watch the current score, not the run's max: right after (re)entering, the max sits at the old best
            // until the new run passes it, which looked like "0% growth" and ended runs within seconds.
            double lg = Big.Lg(st.At("revolution.score"));
            if (double.IsInfinity(lg)) return;
            async Task Leave(string why)
            {
                var fresh=await _b.Get("state");
                if (!Running || !_s.DilationLoop || _manualHold || _novaActive || !Strategy.Valid(fresh) ||
                    Strategy.InChallenge(fresh) || !fresh.Bool("eternity.inDilation") ||
                    RealTime(fresh)<RealTime(st) || Big.Num(fresh.At("eternity.eters"))!=Big.Num(st.At("eternity.eters")) ||
                    Big.Num(fresh.At("eternity.dtpBought"))!=Big.Num(st.At("eternity.dtpBought")))
                { ResetPace(); return; }
                _log($"膨胀：分数 {why}（指数），退出膨胀。本轮最高 {Big.Show(st.At("eternity.dilationMaxScoreCurrent"))}");
                await Dil(false);
                // Outside dilation the pilot itself eternities at peak EP/s (R4); the game's own auto eternity never fired here.
                if (st.Bool("automation.HasAutoEternity")) await _b.Set("automation.autoEternity", false);
                _dilSamples.Clear();
                _pace.Clear();
                _lastDilSwitch = DateTime.UtcNow;
            }
            // At thousands of times speed the game-second window below lasts minutes, so look at real seconds too.
            if (Fast && _s.DilationCheckSeconds > 0)
            {
                var pace=_pace.Add(RealTime(st),lg,Big.Num(st.At("speed.effective")),_s.DilationCheckSeconds);
                double gap=Big.Lg(st.At("eternity.nextDtpCost"))-Big.Lg(st.At("eternity.DP"));
                double threshold=_s.DynamicDilation ? DilationPace.Threshold(_s.DilationCheckPercent,
                    (int)Big.Num(st.At("eternity.dtpBought")),_s.DtpTarget,gap) : _s.DilationCheckPercent;
                if (_s.DynamicDilation ? _pace.Confirm(RealTime(st),pace,threshold,_s.DilationCheckSeconds) : pace<threshold)
                {
                    await Leave($"每 {_s.DilationCheckSeconds:0.#} 秒只涨 {pace:0.###}%（阈值 {threshold:0.###}%）");
                    return;
                }
            }
            else _pace.Clear();
            if (_dilSamples.Count > 0 && (t < _dilSamples.Last().t || lg < _dilSamples.Last().lg)) _dilSamples.Clear();
            _dilSamples.Enqueue((t, lg));
            while (_dilSamples.Count > 2 && t - _dilSamples.Peek().t > _s.StallSeconds * _over * 1.5) _dilSamples.Dequeue();
            var oldest = _dilSamples.Peek();
            if (t - oldest.t >= _s.StallSeconds * _over)
            {
                double growth = (lg - oldest.lg) / Math.Max(1, Math.Abs(oldest.lg)) * 100;
                if (growth < _s.StallPercent)
                    await Leave($"{_s.StallSeconds:0} 游戏秒内只涨了 {growth:0.###}%");
            }
        }
        else
        {
            _pace.Clear();
            _dilSamples.Clear(); // outside: R4 farms EP; it re-enters dilation once an Eternity gives < 10x EP
        }
    }
}




