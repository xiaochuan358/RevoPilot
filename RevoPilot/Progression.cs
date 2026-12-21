using System.Text.Json;
namespace RevoPilot;

public sealed partial class Pilot
{
    DateTime _milestoneRetry, _lateRetry;
    bool? _lastBreakState;
    int _milestoneAttempts;
    bool _warnedOldBridge;

    internal static bool NearUnity(JsonElement s) =>
        Math.Max(Big.Lg(s.At("eternity.EP")), Big.Lg(s.At("eternity.pendingEP"))) >= UnityLgEP-10;
    internal static string ProgressInfo(JsonElement s)
    {
        string milestone=s.Bool("eternity.broken") ? "已打破永恒" :
            Big.Num(s.At("eternity.eters"))>=32 ? "32 Σ 已达，等待里程碑确认" :
            $"打破永恒 {Big.Num(s.At("eternity.eters")):0}/32 Σ";
        return $"{milestone}    挑战 {Zoo.EcLevels(s):0}/50    可用 AP {Big.Show(s.At("eternity.AP"))}    累计 {Big.Show(s.At("eternity.APtotal"))}";
    }
    void ResetProgression()
    {
        ClearBreakRun();
        _passiveRetry=DateTime.MinValue;
        _lastBreakState=null; _milestoneAttempts=0; _ownedEc=-1;
        _apEters=double.NaN; _ecHit=false; _animalIds=null;
        _apPoll=_zooRetry=_lateRetry=_milestoneRetry=DateTime.MinValue;
    }
    // The game awards milestone 10. Request a refresh only for an inconsistent post-32 snapshot.
    async Task<bool> CheckMilestone(JsonElement st,DateTime now)
    {
        if(st.At("eternity.broken").ValueKind is not (JsonValueKind.True or JsonValueKind.False))return false;
        bool broken=st.Bool("eternity.broken");
        double count=Big.Num(st.At("eternity.eters"));
        if (_lastBreakState!=broken)
        {
            if(broken)
            {
                _log("已确认打破永恒，切换到 EP 收益策略。");
                _peakEP=double.NegativeInfinity;epChanged=_lastAutoProfile=DateTime.MinValue;
                _plan=null;
            }
            _lastBreakState=broken;
        }
        if(broken || !(count>=32) || !_s.MilestoneRepair || _manualHold || _novaActive ||
            NearUnity(st) || Strategy.InChallenge(st) || st.Bool("eternity.inDilation") ||
            now<_milestoneRetry || _milestoneAttempts>=3)return false;
        _milestoneRetry=now.AddSeconds(30);
        _milestoneAttempts++;
        if (!st.Bool("eternity.milestoneRefresh")) {
            _milestoneAttempts=3;
            _log("已达 32 Σ，等待游戏自动解锁。新版插件可主动刷新里程碑。");
            return false;
        }
        try {
            await _b.Action("refreshmilestones");
            var after=await _b.Get("state");
            if (!after.Bool("eternity.broken"))
                _log($"刷新里程碑 {_milestoneAttempts}/3，等待游戏确认打破永恒。");
        }
        catch(Exception e) when(e is not OperationCanceledException) { _log("未确认里程碑刷新："+e.Message); }
        return true;
    }
    async Task LateAp(JsonElement st,DateTime now)
    {
        if(!_s.LateApEnabled || !_s.AutoChallenges || now<_lateRetry || _manualHold || _novaActive ||
            Strategy.InChallenge(st) || st.Bool("eternity.inDilation") || NearUnity(st) ||
            st.Bool("automation.autoAP") || Big.Num(st.At("eternity.animals"))<81) return;
        if(!st.Bool("eternity.lateAp"))
        {
            if(!_warnedOldBridge) _log("满动物后 AP 已暂停，需重启游戏加载支持限额购买的 RevoBridge。");
            _warnedOldBridge=true;
            return;
        }
        _lateRetry=now.AddSeconds(30);
        // For large balances only. The bridge rechecks each price and caps the cumulative spend.
        try
        {
            foreach(var (currency,label,path,min) in new[]{
                ("ep","EP","eternity.EP",2.31),("ip","IP","infinity.IP",310.3),("sc","分数","revolution.score",30002.0)})
            {
                if(!Running || !_s.LateApEnabled || !_s.AutoChallenges)return;
                if(!(Big.Lg(st.At(path))>=min))continue;
                var r=(await _b.Action("lateap","&with="+currency)).At("result");
                string stop=Big.Show(r.At("stopped"));
                if(Big.Num(r.At("bought"))>0)
                    _log($"满动物后用{label}买 AP +{Big.Show(r.At("bought"))}，可用 {Big.Show(r.At("AP"))}");
                if(stop=="unknown price" || stop.StartsWith("undone") || stop=="refused")
                {
                    _log($"满动物后 {label} 报价或回执未通过核对，暂停购买 5 分钟。");
                    _lateRetry=now.AddMinutes(5);
                    return;
                }
            }
        }
        catch(Exception e) when(e is not OperationCanceledException)
        {
            _lateRetry=now.AddMinutes(5);
            _log("满动物后 AP 购买暂停 5 分钟："+e.Message);
        }
    }
}
