using System.Text.Json;

namespace RevoPilot;

/// <summary>AP, animals and Eternity Challenge order (official wiki: Guide:Eternity, Guide:Break Eternity, Eternity).</summary>
internal static class Zoo
{
    // Wiki coordinates [column;row]. First 4 = EC1-1 set (8 AP), then the Lab set, the 12 for EC1-3 onwards,
    // 20 cheap ones (passive IP), then the IP/EP and score builds. Everything else follows by cost.
    internal static readonly (int col,int row)[] Order = {
        (1,1),(1,2),(1,3),(2,3), (2,1),(2,4),(1,5),(2,5), (1,4),(2,2),(3,3),(4,3),
        (4,2),(3,4),(4,1),(3,2),(4,4),(3,1),(3,5),(4,5),
        (5,1),(6,2),(5,4),(6,3),(5,2),(5,3),(6,4),(5,5),(6,6),(6,7),(6,8),(6,9)
    };

    /// <summary>Game ids in buying order, from the bridge's "animals" list. Empty if the list does not match the wiki.</summary>
    internal static List<int> Ids(JsonElement list)
    {
        var all = new List<(int id,int x,int y,double cost)>();
        if (list.ValueKind != JsonValueKind.Array) return new();
        foreach (var a in list.EnumerateArray())
            all.Add(((int)Big.Num(a.At("id")),(int)Big.Num(a.At("x")),(int)Big.Num(a.At("y")),Big.Num(a.At("cost"))));
        if (all.Count == 0) return new();
        int ox=all.Min(a=>a.x), oy=all.Min(a=>a.y);
        double Cost(int col,int row,bool swap)
        {
            foreach (var a in all)
                if ((swap ? a.y-oy : a.x-ox)==col-1 && (swap ? a.x-ox : a.y-oy)==row-1) return a.cost;
            return double.NaN;
        }
        // Snake [5;1] costs 10 AP, Ferret [1;5] costs 2: this tells columns from rows.
        bool Fits(bool swap)=>Cost(5,1,swap)==10 && Cost(1,5,swap)==2 && Cost(6,2,swap)==16;
        bool turned;
        if (Fits(false)) turned=false; else if (Fits(true)) turned=true; else return new();
        if(all.Select(a=>a.id).Distinct().Count()!=all.Count || all.Select(a=>(a.x,a.y)).Distinct().Count()!=all.Count) return new();
        var first=new List<int>();
        foreach(var o in Order)
        {
            int i=all.FindIndex(a=>(turned ? a.y-oy : a.x-ox)==o.col-1 && (turned ? a.x-ox : a.y-oy)==o.row-1);
            if(i<0)return new();
            first.Add(all[i].id);
        }
        return first.Concat(all.Where(a=>!first.Contains(a.id)).OrderBy(a=>a.cost).ThenBy(a=>a.id).Select(a=>a.id)).ToList();
    }

    // The front of Ids is always in Order coordinates, including transposed boards.
    // Rank available upgrades only. Weights express priorities, not predicted speedups.
    internal static List<int> Purchases(JsonElement list, List<int> ids, double available, bool ipLimited)
    {
        if (ids.Count!=81 || !double.IsFinite(available) || available<0) return ids;
        var byId=list.EnumerateArray().ToDictionary(a=>(int)Big.Num(a.At("id")));
        var open=new List<(int id,int rank,double cost,double priority)>();
        for(int i=0;i<ids.Count;i++)
        {
            var a=byId[ids[i]];
            if (a.At("owned").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                a.At("unlocked").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return ids;
            if (a.Bool("owned") || !a.Bool("unlocked")) continue;
            double cost=Big.Num(a.At("cost"));
            if (!(cost>0 && double.IsFinite(cost))) return ids;
            var pos=i<Order.Length ? Order[i] : (0,0);
            double weight=pos switch
            {
                (6,2) => ipLimited?36:26, // Giraffe, IP x1e10
                (6,3) => ipLimited?25:17, // Lion, IP x1e7
                (6,6) or (6,7) or (6,8) or (6,9) => ipLimited?22:14,
                (5,1) => 19, // Snake, EP x2
                (5,2) => 14, // Frog, generator exponent
                _ when i<20 => 20,
                _ when i<Order.Length => 10,
                _ => 6
            };
            open.Add((ids[i],i,cost,weight/cost));
        }
        var ranked=open.OrderByDescending(a=>a.priority).ThenBy(a=>a.rank).ToList();
        var result=new List<int>();
        foreach(var a in ranked)
        {
            if (a.cost>available)
            {
                // Save for a nearly affordable high-value animal instead of draining AP.
                if (a.rank<Order.Length && a.cost-available<=Math.Max(2,a.cost*0.25)) break;
                continue;
            }
            result.Add(a.id);
            available-=a.cost;
        }
        return result;
    }

    // "Expected Completion" column of the wiki's Eternity Challenges table: (EC, difficulty, eternities, total AP, supernova).
    static readonly (int ec,int diff,double eters,double ap,double sn)[] Plan = {
        (1,1,14,8,0),(1,2,33,13,0),(2,1,34,14,0),(1,3,0,18,0),(2,2,0,19,0),(3,1,0,21,0),(1,4,0,30,0),(2,3,0,24,0),
        (1,5,0,52,2),(3,2,0,52,2),(3,3,0,52,2),(4,1,0,56,2),(3,4,0,56,2),(4,2,0,92,4),(3,5,0,92,4),(5,1,0,116,5),
        (2,4,0,126,6),(5,2,0,140,7),(4,3,0,140,7),(2,5,0,144,8),(5,3,0,144,8),(6,1,0,158,9),(4,4,0,158,9),(4,5,0,186,13),
        (6,2,0,216,16),(5,4,0,216,16),(7,1,0,236,19),(5,5,0,256,21),(6,3,0,256,21),(6,4,0,550,24),(7,2,0,650,26),
        (8,1,0,650,26),(8,2,0,650,26),(6,5,0,650,27),(9,1,0,716,27),(9,2,0,716,27),(7,3,0,716,27),(8,3,0,716,27),
        (8,4,0,1072,33),(8,5,0,1072,33),(9,3,0,1424,33),(7,4,0,1424,33)
    };

    // Guide:Dilation. Keep evolving goals from the bridge, only use DU levels for preparation.
    internal static readonly (int ec,int diff,int[] du)[] Late = {
        (10,1,new[]{160}), (7,5,new[]{187,88,39,22,9,3}), (9,4,new[]{187,88,39,22,9,3}),
        (10,2,new[]{220}), (9,5,new[]{304,142,79,52,34,24,13,8}),
        (10,3,new[]{330}), (10,4,new[]{380}), (10,5,new[]{457})
    };
    internal static bool LateReady(JsonElement st,int index)
    {
        if(index<0 || index>=Late.Length || !st.Bool("eternity.dilationUnlocked") ||
            Big.Num(st.At("eternity.animals"))<81)return false;
        var levels=st.At("eternity.dilationUpgrades");
        var required=Late[index].du;
        if(levels.ValueKind!=JsonValueKind.Array || levels.GetArrayLength()<required.Length)return false;
        for(int k=0;k<required.Length;k++)if(!(Big.Num(levels[k])>=required[k])) return false;
        return true;
    }
    internal static int StageCount => Plan.Length+Late.Length;

    /// <summary>Completed difficulties over all Eternity Challenges. The milestones count these; challengesCompleted only counts finished challenges.</summary>
    internal static double EcLevels(JsonElement st)
    {
        if (st.At("eternity.challenges").ValueKind!=JsonValueKind.Array) return Big.Num(st.At("eternity.challengesCompleted"));
        double n=0;
        foreach (var c in st.At("eternity.challenges").EnumerateArray()) { double d=Big.Num(c.At("done")); if (d>0) n+=d; }
        return n;
    }

    /// <summary>Next challenge in the wiki's order that is unlocked. Ready = its recommended stats are reached.</summary>
    internal static (int num,int diff,double goal,bool ready)? NextChallenge(JsonElement st,Func<string,bool> allowed, bool flexible=false)
    {
        if (st.At("eternity.challenges").ValueKind!=JsonValueKind.Array) return null;
        int max=5;
        double eters=Big.Num(st.At("eternity.eters")), ap=Big.Num(st.At("eternity.APtotal")), sn=Big.Num(st.At("eternity.supernova"));
        if (double.IsNaN(ap)) ap=0;
        var open=new List<(int rank,int num,int diff,double goal,bool ready)>();
        foreach (var c in st.At("eternity.challenges").EnumerateArray())
        {
            int num=(int)Big.Num(c.At("num")), diff=(int)Big.Num(c.At("done"))+1;
            if (!c.Bool("unlocked") || diff>max || !allowed($"EC{num+1}") || c.At("goalLg").ValueKind!=JsonValueKind.Number) continue;
            if(!c.At("num").TryIndex() || diff<1 || !(c.At("goalLg").GetDouble()>0))continue;
            int rank=Array.FindIndex(Plan,p=>p.ec==num+1 && p.diff==diff);
            int late=Array.FindIndex(Late,p=>p.ec==num+1 && p.diff==diff);
            if(rank<0 && late<0)continue;
            bool ready=rank>=0 ? eters>=Plan[rank].eters && ap>=Plan[rank].ap && sn>=Plan[rank].sn : LateReady(st,late);
            // Early trials never displace a normally ready challenge. Late EC gates stay strict.
            if (!ready && flexible && rank>=15 && st.Bool("eternity.broken") && st.Bool("eternity.labUnlocked") &&
                Big.Num(st.At("eternity.animals"))>=20 && sn>=Plan[rank].sn && eters>=Plan[rank].eters &&
                Big.Num(st.At("eternity.spentRP"))>=127 && EcLevels(st)>=13)
            {
                bool firstFive=num==4 && diff==1 && ap>=94;
                bool close=ap>=Math.Ceiling(Plan[rank].ap*0.9) && sn>Plan[rank].sn &&
                    Big.Lg(st.At("revolution.score"))>=c.At("goalLg").GetDouble();
                if (firstFive || close)
                {
                    open.Add((StageCount+rank,num,diff,c.At("goalLg").GetDouble(),true));
                    continue;
                }
            }
            open.Add((rank>=0?rank:Plan.Length+late,num,diff,c.At("goalLg").GetDouble(),ready));
        }
        if (open.Count==0) return null;
        var best=open.OrderBy(o=>o.ready ? 0 : 1).ThenBy(o=>o.rank).First();
        return (best.num,best.diff,best.goal,best.ready);
    }
}

public sealed partial class Pilot
{
    int _ownedEc=-1, _ecDone;
    DateTime _ecSince, _apPoll, _zooRetry;
    bool _ecHit;
    bool _earlyEc;
    (int num,int diff,double goal,bool ready)? NextEc(JsonElement st,DateTime now) =>
        Zoo.NextChallenge(st,k=>!_chalCooldown.TryGetValue(k,out var until)||now>=until,Adaptive && _s.FlexibleChallenges);
    double _apEters=double.NaN;
    List<int> _animalIds;

    /// <summary>An Eternity Challenge this pilot started: the normal run continues inside it.</summary>
    bool OwnEc(JsonElement st) => _ownedEc>=0 && (int)Big.Num(st.At("eternity.activeChallenge"))==_ownedEc;

    async Task<bool> BuyAp(string with,string name)
    {
        JsonElement r=(await _b.Action("buyap","&with="+with)).At("result");
        if (!(Big.Num(r.At("after"))>Big.Num(r.At("before")))) return false;
        _log($"买 AP（{name}）：总数 {Big.Show(r.At("before"))} → {Big.Show(r.At("after"))}，可用 {Big.Show(r.At("AP"))}");
        return true;
    }

    /// <summary>EP buys AP as soon as it can, then AP buys animals in the guide's order.</summary>
    async Task ZooRules(JsonElement st,DateTime now)
    {
        if (!st.Bool("eternity.animalsUnlocked") || now<_zooRetry || now<_apPoll) return;
        if (Big.Num(st.At("eternity.animals"))>=81) { await LateAp(st,now); return; }
        _apPoll=now.AddSeconds(5);
        try
        {
            // Unity counts EP only, so stop spending it near the goal.
            if (Big.Lg(st.At("eternity.EP"))>=Math.Log10(2)-1e-9 && Big.Lg(st.At("eternity.EP"))<UnityLgEP-10) await BuyAp("ep","EP");
            bool dynamicOrder=Adaptive && _s.ValueAnimals && Big.Num(st.At("eternity.animals"))>=20;
            if (dynamicOrder && st.Bool("automation.autoAnimals")) return;
            JsonElement list=default;
            if (dynamicOrder || _animalIds==null || _animalIds.Count==0)
            {
                list=(await _b.Action("animals")).At("result");
                _animalIds=Zoo.Ids(list);
                if (_animalIds.Count==0) { _log("动物列表和攻略对不上，先不自动买动物。"); _zooRetry=now.AddMinutes(10); return; }
            }
            var buy=_animalIds;
            if (dynamicOrder)
            {
                var fresh=await _b.Get("state");
                if (!Running || !Adaptive || !_s.ValueAnimals || !_s.AutoChallenges || !Strategy.Valid(fresh) ||
                    Strategy.InChallenge(fresh) || fresh.Bool("eternity.inDilation") || fresh.Bool("automation.autoAnimals") ||
                    !fresh.Bool("eternity.animalsUnlocked") || NearUnity(fresh) ||
                    Big.Num(fresh.At("unity.unities"))!=Big.Num(st.At("unity.unities")) ||
                    Big.Num(fresh.At("eternity.animals"))!=Big.Num(st.At("eternity.animals"))) return;
                buy=Zoo.Purchases(list,_animalIds,Big.Num(fresh.At("eternity.AP")), now<_passiveRetry);
                if (buy.Count==0) return;
            }
            JsonElement r=(await _b.Action("buyanimals","&ids="+string.Join(",",buy))).At("result");
            int before=(int)Big.Num(r.At("before")), after=(int)Big.Num(r.At("after"));
            if (after>before) _log($"买动物：{before} → {after} 只，剩余 AP {Big.Show(r.At("AP"))}（7 只解锁实验室，81 只解锁膨胀）");
            string stopped=r.At("stopped").ValueKind==JsonValueKind.String ? r.At("stopped").GetString() : "";
            if (stopped.StartsWith("refused")) { _log("游戏拒绝购买动物（"+stopped+"），1 分钟后再试。"); _zooRetry=now.AddMinutes(1); }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log("买 AP / 动物失败："+e.Message+"。需要新版 RevoBridge 插件，5 分钟后再试。");
            _zooRetry=now.AddMinutes(5);
        }
    }

    /// <summary>Right before an Eternity resets IP and score, turn them into AP (once per Eternity).</summary>
    async Task<bool> SpendRunOnAp(JsonElement st)
    {
        double eters=Big.Num(st.At("eternity.eters"));
        if (!st.Bool("eternity.animalsUnlocked") || Big.Num(st.At("eternity.animals"))>=81 || _apEters==eters || DateTime.UtcNow<_zooRetry) return false;
        _apEters=eters;
        bool any=false;
        try
        {
            if (Big.Lg(st.At("infinity.IP"))>=300) any|=await BuyAp("ip","IP");
            if (Big.Lg(st.At("revolution.score"))>=30000) any|=await BuyAp("sc","分数");
        }
        catch (Exception e) when (e is not OperationCanceledException) { _log("用 IP / 分数买 AP 失败："+e.Message); }
        return any;
    }

    /// <summary>Inside our own Eternity Challenge: done when the score reaches the goal. Returns true if it ended here.</summary>
    async Task<bool> EcProgress(JsonElement st,DateTime now)
    {
        JsonElement c=st.At("eternity.challenges").EnumerateArray().FirstOrDefault(x=>(int)Big.Num(x.At("num"))==_ownedEc);
        double goal=c.ValueKind==JsonValueKind.Object && c.At("goalLg").ValueKind==JsonValueKind.Number ? c.At("goalLg").GetDouble() : double.PositiveInfinity;
        double score=Big.Lg(st.At("revolution.score"));
        if (score>=goal && now>=_retryEternity)
        {
            _retryEternity=now.AddSeconds(3);
            await _b.Action("eternity");
            if (!_ecHit) _log($"EC{_ownedEc+1}：分数到了目标 1e{goal:0}，结算这一难度。");
            _ecHit=true;
            return true;
        }
        int maxMinutes=_earlyEc ? 5 : _ownedEc==9 && _ecDone==0 ? 60 : 20;
        if ((now-_ecSince).TotalMinutes>=maxMinutes)
        {
            _chalCooldown[$"EC{_ownedEc+1}"]=now.AddMinutes(30);
            _log($"EC{_ownedEc+1} 打了 {maxMinutes} 分钟没到目标，先退出，30 分钟后再试。");
            _ownedEc=-1;
            await _b.Action("exitec");
            return true;
        }
        return false;
    }

    /// <summary>Start the next Eternity Challenge of the guide. Only at the start of a run, because entering resets it.</summary>
    async Task<bool> StartEc(JsonElement st,DateTime now)
    {
        bool untouched=!st.Bool("infinity.broken") && Big.Num(st.At("infinity.challengesDone"))==0;
        if (!st.Bool("eternity.challengesUnlocked") || _manualHold || st.Bool("eternity.inDilation") ||
            Strategy.InChallenge(st) || NearUnity(st)) return false;
        var next=NextEc(st,now);
        if (next is not { ready: true } ec) return false;
        bool late=Zoo.Late.Any(x=>x.ec==ec.num+1 && x.diff==ec.diff);
        if (!(RealTime(st)<20 || untouched || (late && Big.Lg(st.At("infinity.IP"))<Strategy.EternityGate))) return false;
        bool early=Zoo.NextChallenge(st,k=>k==$"EC{ec.num+1}") is not {ready:true};
        if(late || early)
        {
            var fresh=await _b.Get("state");
            if(!Running || !_s.AutoChallenges || _manualHold || !Strategy.Valid(fresh) || Strategy.InChallenge(fresh) ||
                !fresh.Bool("eternity.challengesUnlocked") ||
                (early && (Big.Num(fresh.At("eternity.eters"))!=Big.Num(st.At("eternity.eters")) ||
                    (RealTime(fresh)>=20 && (fresh.Bool("infinity.broken") || Big.Num(fresh.At("infinity.challengesDone"))!=0)))) ||
                fresh.Bool("eternity.inDilation") || NearUnity(fresh) ||
                NextEc(fresh,now)!=next)return false;
        }
        await _b.Action("enterec",$"&id={ec.num}");
        JsonElement after=await _b.Get("state");
        if ((int)Big.Num(after.At("eternity.activeChallenge"))!=ec.num) { _chalCooldown[$"EC{ec.num+1}"]=now.AddMinutes(2); return false; }
        _ownedEc=ec.num; _ecSince=now; _ecHit=false; _ecDone=ec.diff-1; _earlyEc=early;
        if(early) _log($"提前尝试 EC{ec.num+1}-{ec.diff}，已投 {Big.Show(st.At("eternity.spentRP"))} RP，限时 5 分钟。");
        _log($"进入永恒挑战 EC{ec.num+1}-{ec.diff}（目标分数 1e{ec.goal:0}）。");
        return true;
    }

    void ObserveEc(JsonElement st)
    {
        if (_ownedEc<0 || OwnEc(st)) return;
        JsonElement c=st.At("eternity.challenges").ValueKind!=JsonValueKind.Array ? default :
            st.At("eternity.challenges").EnumerateArray().FirstOrDefault(x=>(int)Big.Num(x.At("num"))==_ownedEc);
        bool won=c.ValueKind==JsonValueKind.Object && Big.Num(c.At("done"))>_ecDone;
        _log(won ? $"EC{_ownedEc+1}-{_ecDone+1} 完成。" : $"已离开 EC{_ownedEc+1}，没有完成。");
        if (!won) _chalCooldown[$"EC{_ownedEc+1}"]=DateTime.UtcNow.AddMinutes(10);
        _ownedEc=-1;
    }
}
