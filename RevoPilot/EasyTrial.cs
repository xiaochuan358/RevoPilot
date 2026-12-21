using System.Text.Json;

namespace RevoPilot;

// Port of the user's ET3 script. Promotion IDs in /state start at 1, actions at 0.
internal sealed class EasyTrial
{
    double best=double.NegativeInfinity;
    DateTime lastGrowth, lastRequest;
    public void Clear() { best=double.NegativeInfinity; lastGrowth=lastRequest=DateTime.MinValue; }
    internal static string State(JsonElement s) => s.At("unity.et3").ValueKind==JsonValueKind.String
        ? s.At("unity.et3").GetString() : "legacy";
    internal static string Label(JsonElement s) => State(s) switch {
        "done"=>"ET3 已通过", "idle"=>"ET3 未选择", "active"=>"ET3 进行中", "mixed"=>"ET3 与其他试炼同时选中",
        "pending"=>"ET3 等待生效", "unavailable"=>"试炼未解锁", "legacy"=>"ET3 需插件 0.3.2", _=>"ET3 状态未知"
    };

    internal static bool Eligible(JsonElement s)
    {
        double score=Big.Lg(s.At("revolution.score"));
        return State(s)=="active" && s.Bool("unity.trialsUnlocked") && Strategy.Valid(s) &&
            !Strategy.InChallenge(s) && !s.Bool("eternity.inDilation") && !s.Bool("macro.playing") &&
            score>20 && score<Strategy.EternityGate;
    }

    internal int Choose(JsonElement s, DateTime now)
    {
        if (!Eligible(s)) { Clear(); return -1; }
        double score=Big.Lg(s.At("revolution.score"));
        if(score>best+0.3) { best=score; lastGrowth=now; }
        if((now-lastGrowth).TotalSeconds<6 || (now-lastRequest).TotalSeconds<6) return -1;
        var items=s.At("revolution.promotions");
        if(items.ValueKind!=JsonValueKind.Array || items.GetArrayLength()!=4) return -1;
        int winner=-1;
        double threshold=0.15;
        for(int i=0;i<4;i++)
        {
            var p=items[i];
            if(!p.At("id").TryIndex() || p.At("id").GetInt32()!=i+1) return -1;
            if(!p.Bool("available") || p.At("locked").ValueKind!=JsonValueKind.False) continue;
            double ratio=Big.Lg(p.At("nextEffect"))-Big.Lg(p.At("effect"));
            if(double.IsFinite(ratio) && ratio>threshold) { winner=i; threshold=ratio; }
        }
        return winner;
    }
    internal void Requested(DateTime now) { Clear(); lastRequest=now; }
}

public sealed partial class Pilot
{
    readonly EasyTrial _easy=new();
    string _trialHint="";
    async Task<bool> AssistEt3(JsonElement s,DateTime now)
    {
        var state=EasyTrial.State(s);
        _trialHint="";
        if (!_s.AssistEt3 || state is not ("active" or "pending" or "mixed"))
        {
            _easy.Clear();
            return false;
        }
        int id=_easy.Choose(s,now);
        _trialHint=EasyTrial.Label(s)+(state=="active"?" · 观察晋升收益":" · 暂停普通重置");
        // Keep normal reset, challenge, and automation policies out of the trial.
        if (id<0) return true;
        var fresh=await _b.Get("state");
        if (!Running || !_s.AssistEt3 || _easy.Choose(fresh,DateTime.UtcNow)!=id ||
            Big.Num(s.At("unity.unities"))!=Big.Num(fresh.At("unity.unities"))) return true;
        _easy.Requested(DateTime.UtcNow);
        var result=await _b.Action("et3promote","&id="+id);
        _log(result.Bool("result") ? $"ET3 增长停滞，已晋升第 {id+1} 项。" : "ET3 晋升未确认，等待下一次采样。");
        return true;
    }
}
