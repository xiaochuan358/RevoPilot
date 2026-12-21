using System.Text.Json;

namespace RevoPilot;

/// <summary>Live strategy uses measured balances and game acknowledgments only.</summary>
internal sealed class Sprint
{
    internal static readonly (int points,int target)[] Milestones =
        { (1,44), (5,80), (8,105), (16,120), (18,128), (22,149), (35,152), (40,154), (45,156) };
    internal static (int points,int target) Nova(int bought) => Milestones.LastOrDefault(x=>x.points<=bought);
    internal static int Next(int used,int rush,int maxGroup)
    {
        if (used>=rush) return Math.Min(65,used+1);
        int cap=Math.Min(rush,used+Math.Clamp(maxGroup,1,8));
        foreach(var item in Milestones)
            if(item.points>used) return Math.Min(cap,item.points);
        return cap;
    }
    public int LastNova=-1;
    int prevBought=-1,prevUsed=-1;
    DateTime lastGrowth;
    double best;
    public string Hint {get;private set;}="";
    public void Clear()
    {
        prevBought=prevUsed=LastNova=-1;
        Hint="";
    }
    // Respec has a real cost. Pool points unless a checkpoint, slow growth, or a manual mode change requires a build.
    public bool Hold(int bought,int used,int rush,int group,double logDp,DateTime now)
    {
        int next=Next(used,rush,group);
        Hint="";
        if (bought<=used || bought>=next || bought>=65) return false;
        if (prevBought!=bought || prevUsed!=used)
        {
            prevBought=bought; prevUsed=used; best=logDp; started=lastGrowth=now;
        }
        if (logDp>best+0.01) { best=logDp;lastGrowth=now; }
        if ((now-lastGrowth).TotalSeconds>=15 || (now-started).TotalSeconds>=60)
        {
            Hint="攒点放缓，先加现有点数";
            return false;
        }
        Hint=$"攒点 {bought}/{next} DTP";
        return true;
    }
    DateTime started;
    internal static double Price(int id,int level)
        => Math.Log10(Bases[id])+level*Math.Log10(Ratios[id]);
    static readonly double[] Bases={500,1e4,1e6,2e7,1e9,1e10,1e12,1e13,1e16};
    static readonly double[] Ratios={1.1,1.2,1.3,1.4,1.5,1.6,1.7,1.8,2};
    // RevoBridge's maxlg check is post-purchase. Bound each order before sending.
    internal static int Batch(int id,double level,double cap,int requested)
    {
        if(id<0 || id>=9 || !double.IsFinite(level) || level<0 || level>1e8 || double.IsNaN(cap)) return 0;
        int n=0;
        while(n<requested && Price(id,(int)Math.Ceiling(level)+n)<=cap) n++;
        return n;
    }
}

public sealed partial class Pilot
{
    readonly Sprint _sprint=new();
    bool Fast => Adaptive && _s.FastUnity;
    double _lastUnity=double.NaN;
    int _lastDtpSeen=-1;
    DateTime _retryTree, _retryEternity;
    string _ownedChallenge="";
    bool _forcePlan;
    bool _changedTree;
    int _novaPoint;
    bool _milestoneRun;
    internal Func<int,Task> Pause=ms=>Task.Delay(ms);
    internal Func<Task<bool>> RestoreSpeed;
    internal static double RealTime(JsonElement st) =>
        st.At("eternity.realTime").ValueKind==JsonValueKind.Number ?
        Big.Num(st.At("eternity.realTime")) : Big.Num(st.At("eternity.time"));
    void ObserveRun(JsonElement st)
    {
        double unity=Big.Num(st.At("unity.unities"));
        int dtp=(int)Math.Round(Big.Num(st.At("eternity.dtpBought")));
        if ((!double.IsNaN(_lastUnity) && unity!=_lastUnity) || dtp<_lastDtpSeen)
        {
            _sprint.Clear(); _novaActive=_novaRequested=_forcePlan=false;
            ResetProgression();
            _easy.Clear(); ResetPace(); _rpRetry=_treeResumeAt=DateTime.MinValue;
            _novaSamples.Clear();_dilSamples.Clear();_chalCooldown.Clear();_chalKey=_ownedChallenge="";
            _retryTree=_retryEternity=_lastTreeApply=_lastDilSwitch=DateTime.MinValue;
            _lastPlannedDtp=-1;_lastPlannedMode=null;_expectDil=null;_manualHold=false;
            _tracker.Clear();_peakEP=double.NegativeInfinity;epChanged=DateTime.MinValue;
            _log("检测到新一轮进度，已清空上一轮的等待和超新星记录。");
        }
        _lastUnity=unity;_lastDtpSeen=dtp;
    }
    async Task FinishUnity(JsonElement st,Func<bool> current)
    {
        // Never retry an uncertain commit. Re-read the stage and the user's stop switch after opening.
        try
        {
            if(RestoreSpeed==null) await _b.Speed(1);
            else if(!await RestoreSpeed()) { _log("未确认 1×，本次统一已暂停。"); return; }
            if(!current() || !_s.AutoUnite) return;
            var opened=await _b.Action("unityopen");
            if(!opened.Bool("result.opened")) { _log("统一界面未打开，已暂停。"); return; }
            bool ready=false;
            JsonElement panel=default;
            for(int i=0;i<40 && current();i++)
            {
                await Pause(100);
                if(!current() || !_s.AutoUnite) return;
                try {
                    var choices=await _b.Action("unitychoices");
                    if (choices.Bool("result.active") && choices.At("result.complete").ValueKind!=JsonValueKind.False &&
                        choices.At("result.choices").ValueKind==JsonValueKind.Array &&
                        choices.At("result.choices").GetArrayLength()>0){panel=choices.At("result");ready=true;break;}
                }
                catch(HttpRequestException e) when (e.StatusCode!=null && i<39) { }
            }
            if(!ready || !current()){_log("未能确认星座选项，未提交统一。"); return;}
            var fresh=await _b.Get("state");
            double count=Big.Num(st.At("unity.unities"));
            if (!current() || !_s.AutoUnite || !Strategy.Valid(fresh) || Strategy.InChallenge(fresh) ||
                Big.Lg(fresh.At("eternity.EP"))<UnityLgEP || Big.Num(fresh.At("unity.unities"))!=count ||
                fresh.At("unity.unities").ValueKind==JsonValueKind.Undefined) { _log("统一条件变化，已取消。");return; }
            string extra="";
            if (_s.SmartZodiac && panel.At("snapshot").ValueKind!=JsonValueKind.Undefined)
            {
                var choice=ZodiacStrategy.Choose(panel,count);
                if (choice==null) { _log("星座属性不完整，已暂停自动统一。");return; }
                extra=choice.Value.query;
                _log($"综合星座属性选择 {ToolsTab.Zh(choice.Value.sign)}，候选 ID {choice.Value.id}。");
            }
            else if (_s.SmartZodiac) _log("旧插件未提供星座属性，沿用火系稀有度优先规则。");
            var result=await _b.Action("unite",extra);
            for(int j=0;j<60 && current();j++)
            {
                await Pause(250);
                if(!current())return;
                var after=await _b.Get("state");
                if(Big.Num(after.At("unity.unities"))>count)
                {
                    _log($"统一完成，星座 {result.At("result.picked")}。倍率已恢复 1×，巡航停止。");
                    return;
                }
            }
            _log("未确认统一次数增加，停止巡航，请检查游戏。");
        }
        finally
        {
            if(current()){ Running=false; Stopped?.Invoke(); }
        }
    }
}
