using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace RevoPilot;

// Independent from the game clock. RevoBridge reports an exponentially smoothed FPS.
internal sealed class SpeedGovernor
{
    public const int Max = 20000;
    public int Cap { get; private set; }
    public int Stable { get; private set; } = 1;
    public string Reason { get; private set; } = "测量基准";
    private int samples,slowSamples,previous,ceiling;
    private double clearSince,holdUntil,recheck,last;
    public SpeedGovernor(int cap)
    {
        Cap=Math.Clamp(cap,1,Max);
        ceiling=Cap;
    }
    public int Observe(double now,int speed,double fps,double latency)
    {
        if (speed<1 || !double.IsFinite(fps) || fps<=0 || !double.IsFinite(latency) || latency<0)
        {
            Reason="采样异常";
            samples=slowSamples=0;
            holdUntil=now+8;
            Stable=1;
            return 1;
        }
        if (previous!=speed || now-last>1.5) { samples=slowSamples=0; }
        previous=speed; last=now;
        if (speed>Cap) {Reason="限制上限";return Cap;}
        bool emergency=fps<15 || latency>=450;
        slowSamples=latency>=120 ? slowSamples+1 : 0;
        if(emergency || fps<30 || slowSamples>=2)
        {
            samples=slowSamples=0;
            // Remember a margin below the overload point. Re-probe slowly after the load changes.
            if (speed>1)
            {
                ceiling=Math.Max(2,Math.Min(ceiling,(int)(speed*(emergency ? .72 : .91))));
                ceiling=Math.Min(Cap,ceiling);
                recheck=now+(emergency ? 60 : 35);
            }
            holdUntil=now+(emergency ? 9 : 4);
            int down=Math.Max(1,(int)Math.Floor(speed*(emergency ? .25 : .68)));
            Stable=Math.Min(Stable,down);
            Reason=emergency?"紧急降速":fps<30?"帧率下降":"响应变慢";
            return down;
        }
        if (now<holdUntil || fps<50 || latency>75)
        {
            Reason=now<holdUntil ? "降速后观察" : latency>75 ? "等待响应稳定" : "保持流畅";
            samples=0;
            return speed;
        }
        if(samples++==0) clearSince=now;
        if (samples<4 || now-clearSince<1.5) { Reason="采样中";return speed; }
        Stable=speed;
        if (speed>=Cap) { Reason="已达上限";return speed; }
        if(now>=recheck && ceiling<Cap)
        {
            ceiling=Math.Min(Cap,Math.Max(ceiling+1,(int)Math.Ceiling(ceiling*1.05)));
            recheck=now+30;
        }
        if(speed>=ceiling) { Reason="稳定运行";return speed; }
        double factor=speed<64 ? 3 : speed<512 ? 2 : speed<2000 ? 1.45 : speed<6000 ? 1.20 : 1.10;
        if ((ceiling<Cap && speed>=ceiling*.5) || fps<55 || latency>50) factor=Math.Min(factor,1.12);
        samples=0;
        Reason="逐步提速";
        return Math.Min(ceiling,Math.Max(speed+1,(int)Math.Floor(speed*factor)));
    }
}

// UI thread owns this controller. Probe separately so a long automation tick cannot delay feedback.
internal sealed class SmartSpeed
{
    readonly Bridge bridge;
    readonly Action<string> log;
    readonly SemaphoreSlim writer=new(1,1);
    internal Func<double> Seconds=()=>Stopwatch.GetTimestamp()/(double)Stopwatch.Frequency;
    SpeedGovernor governor;
    int epoch,desired=1,unconfirmed;
    bool sampling;
    public bool Active {get;private set;}
    public bool ResetPending {get;private set;}
    public int Cap => governor?.Cap??1;
    public int Stable => governor?.Stable??1;
    public double Fps {get;private set;}
    public double Ms {get;private set;}
    public int Current {get;private set;}=1;
    public string Status {get;private set;}="待命";
    public SmartSpeed(Bridge bridge,Action<string> log){this.bridge=bridge;this.log=log;}
    public static string Format(int n)=>n.ToString("N0",CultureInfo.InvariantCulture);
    public string Summary => Active ? $"智能变速 · {Status}    {Format(Current)}× / {Format(Cap)}×    {Fps:0} FPS    {Ms:0} ms" : Status;

    async Task<JsonElement> Command(string path,int ms)
    {
        using var token=new CancellationTokenSource(ms);
        JsonElement data=await bridge.Get(path,token.Token);
        if(!data.Bool("ok"))throw new InvalidDataException("插件未确认");
        return data;
    }
    async Task<bool> Write(int speed,int version)
    {
        await writer.WaitAsync();
        try
        {
            if(version!=epoch) return false;
            var result=await Command($"speed?x={speed}&g=1",1100);
            if(version!=epoch) return false;
            // The engine may apply timeScale one frame after accepting requested.
            if(!Matches(result,speed))
                throw new InvalidDataException("倍率回读不匹配");
            desired=speed;
            unconfirmed=0;
            return true;
        }
        finally {writer.Release();}
    }

    static bool Matches(JsonElement r,int n)=>!r.Bool("auto") &&
        Math.Abs(Big.Num(r.At("requested"))-n)<.01 && Math.Abs(Big.Num(r.At("gameMult"))-1)<.001;
    public async Task Start(int cap)
    {
        if(cap<=1){await Stop();return;}
        int version=++epoch;
        Active=false;ResetPending=true;
        governor=new SpeedGovernor(cap);
        Status="正在从 1× 开始";
        try
        {
            if(!await Write(1,version))return;
            Active=true;ResetPending=false;Current=1;Fps=0;Ms=0;
            Status="测量基准";
            log($"智能变速启动，上限 {Format(Cap)}×。连续流畅后才提速。");
        }
        catch(Exception ex){if(version==epoch)await Fail(ex);}
    }

    public async Task<bool> Stop()
    {
        int version=++epoch;
        Active=false;ResetPending=true;
        Status="正在恢复 1×";
        for(int i=0;i<2 && version==epoch;i++)
        {
            try
            {
                if(!await Write(1,version))return false;
                if(version!=epoch)return false;
                var confirm=await Command("speed",850);
                if(version!=epoch)return false;
                if(!Matches(confirm,1) || !(Math.Abs(Big.Num(confirm.At("timeScale"))-1)<.001))continue;
                ResetPending=false;Current=1; Status="智能变速已停 · 已恢复 1×";
                log("智能变速已停，已确认恢复 1×。");
                return true;
            }
            catch(Exception) { }
        }
        if(version==epoch)
        {
            ResetPending=false;
            Status="调速已暂停 · 无法确认 1×";
            log("无法确认恢复 1×，请检查游戏连接，恢复后按 Ctrl+Alt+F9。");
        }
        return false;
    }

    async Task Fail(Exception ex)
    {
        log("调速采样或指令异常，暂停并请求 1×。"+(ex is OperationCanceledException?"响应超时":ex.Message));
        await Stop();
    }

    public async Task Sample()
    {
        if(!Active || sampling)return;
        sampling=true;
        int version=epoch;
        try
        {
            double before=Seconds();
            var r=await Command("speed",850);
            if(!Active || epoch!=version)return;
            Ms=(Seconds()-before)*1000;
            Fps=Big.Num(r.At("fps"));
            double actual=Big.Num(r.At("timeScale"));
            if(!double.IsFinite(actual) || actual<1 || !double.IsFinite(Fps) || Fps<=0)
                throw new InvalidDataException("缺少有效的帧率或倍率");
            if (!Matches(r,desired))
            {
                Active=false;epoch++; Status="检测到外部调速，已让出控制";
                log(Status);return;
            }
            Current=(int)Math.Round(actual);
            if(Current!=desired)
            {
                if(++unconfirmed>=3 || Ms>=450)throw new InvalidDataException("游戏未应用目标倍率");
                Status="等待倍率生效";return;
            }
            unconfirmed=0;
            int next=governor.Observe(Seconds(),Current,Fps,Ms);
            Status=governor.Reason;
            if(next==Current)return;
            if(await Write(next,version))
                log($"智能变速 · {Status} · {Current}× → {next}×（{Fps:0} FPS，{Ms:0} ms）");
        }
        catch(Exception ex){if(Active && version==epoch)await Fail(ex);}
        finally {sampling=false;}
    }
}
