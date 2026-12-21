using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace RevoBridge
{
    /// <summary>
    /// Runs inside Revolution Idle. Reads game state straight from the game objects
    /// and calls the game's own action methods, exposed on a local-only HTTP API.
    /// The local controller can change simulation speed and request a game save.
    /// </summary>
    [BepInPlugin(Guid, "RevoBridge", Version)]
    public class Plugin : BasePlugin
    {
        public const string Guid = "revo.bridge";
        public const string Version = "0.3.5";
        internal static ManualLogSource Logger;

        public override void Load()
        {
            Logger = Log;
            ConfigEntry<int> port = Config.Bind("Server", "Port", 47800, "Local HTTP port (127.0.0.1 only).");
            ClassInjector.RegisterTypeInIl2Cpp<Pump>();
            AddComponent<Pump>();
            try { new HarmonyLib.Harmony(Guid).PatchAll(typeof(SpeedPatch)); }
            catch (Exception ex) { Log.LogWarning("UpdateGameSpeed patch failed: " + ex.Message); }
            Server.Start(port.Value);
            Log.LogInfo($"RevoBridge {Version} listening on http://127.0.0.1:{port.Value}/");
        }
    }

    /// <summary>Runs queued jobs on Unity's main thread (game objects are not thread-safe).</summary>
    public class Pump : MonoBehaviour
    {
        public Pump(IntPtr ptr) : base(ptr) { }

        /// <summary>Requested speed; 1 = leave the game's own time scale alone.</summary>
        public static volatile float Speed = 1f;
        private static bool _applied;
        public const float MaxFrame = 2f;
        public static volatile float Fps;

        /// <summary>Auto mode: raise Unity's time scale while the frame rate stays above 40, lower it below 25 (cap TsCap).</summary>
        public static volatile bool Auto;
        public static volatile float TsCap = 1f;
        private static float _tuneAt;

        private void Update()
        {
            if (Auto && Time.unscaledTime - _tuneAt > 1f)
            {
                _tuneAt = Time.unscaledTime;
                float cur = Mathf.Max(1f, Speed);
                if (Fps > 40f && cur < TsCap) Speed = Mathf.Min(TsCap, cur * 1.5f);
                else if (Fps < 25f && cur > 1f) Speed = Mathf.Max(1.01f, cur / 1.5f);
            }
            float s = Speed;
            // Unity clamps each frame's deltaTime to maximumDeltaTime (default 1/3 s) before scaling.
            // Late game the game runs at about 2 fps, so 20000x only gave about 13000x; allow 2 s frames.
            if (s != 1f) { if (Time.timeScale != s) Time.timeScale = s; if (Time.maximumDeltaTime != MaxFrame) Time.maximumDeltaTime = MaxFrame; _applied = true; }
            else if (_applied) { Time.timeScale = 1f; Time.maximumDeltaTime = 1f / 3f; _applied = false; }
            Fps = Fps * 0.9f + 0.1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f);
            GameSpeed.Keep();
            MainThread.Drain();
        }
    }

    /// <summary>
    /// Speed through the game's own multiplier (GameController.gameSpeed) instead of Unity's time scale:
    /// frames stay normal, every frame's progress is multiplied. The game may recompute gameSpeed
    /// (UpdateGameSpeed, or a plain assignment); either way the new value is taken as the base and multiplied again.
    /// </summary>
    internal static class GameSpeed
    {
        public static volatile float Mult = 1f;
        private static bool _wrote;
        private static double _lastLg = double.NaN;   // log10 of the value we wrote
        private static BigDouble _base;

        public static void Keep()
        {
            try
            {
                if (Mult == 1f && !_wrote) return;
                // DP is paid per Time.deltaTime and ignores gameSpeed: top it up so it runs at the same multiplier.
                if (Mult > 1f)
                {
                    var etr = GameController.Eternity;
                    if (etr != null && BigDouble.Log10(etr.DPIncome) > 0)
                        etr.DP = etr.DP + etr.DPIncome * new BigDouble((double)Time.deltaTime * (Mult - 1f));
                }
                BigDouble cur = GameController.gameSpeed;
                double lg = BigDouble.Log10(cur);
                float m = Mult;
                if (m != 1f)
                {
                    if (!_wrote || Math.Abs(lg - _lastLg) > 1e-9) _base = cur; // the game set a new base value
                    Write(_base * new BigDouble(m));
                }
                else if (_wrote)
                {
                    GameController.gameSpeed = _base;
                    _wrote = false;
                    _lastLg = double.NaN;
                }
            }
            catch (Exception) { }
        }

        public static void AfterUpdate()
        {
            float m = Mult;
            if (m == 1f) return;
            _base = GameController.gameSpeed;
            Write(_base * new BigDouble(m));
        }

        private static void Write(BigDouble v)
        {
            if (_wrote && Math.Abs(BigDouble.Log10(GameController.gameSpeed) - BigDouble.Log10(v)) <= 1e-9) return; // already there
            GameController.gameSpeed = v;
            _lastLg = BigDouble.Log10(GameController.gameSpeed);
            _wrote = true;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(GameController), nameof(GameController.UpdateGameSpeed))]
    internal static class SpeedPatch
    {
        [HarmonyLib.HarmonyPostfix]
        private static void Postfix() { try { GameSpeed.AfterUpdate(); } catch (Exception) { } }
    }

    internal static class MainThread
    {
        private sealed class Job
        {
            public Func<object> Work;
            public object Result;
            public Exception Error;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        private static readonly ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();

        public static object Run(Func<object> work, int timeoutMs = 5000)
        {
            var job = new Job { Work = work };
            Queue.Enqueue(job);
            if (!job.Done.Wait(timeoutMs))
                throw new TimeoutException("game main thread did not respond (loading or paused?)");
            if (job.Error != null) throw job.Error;
            return job.Result;
        }

        public static void Drain()
        {
            int budget = 32;
            while (budget-- > 0 && Queue.TryDequeue(out Job job))
            {
                try { job.Result = job.Work(); }
                catch (Exception e) { job.Error = e; }
                finally { job.Done.Set(); }
            }
        }
    }

    /// <summary>Minimal HTTP/1.1 server bound to loopback.</summary>
    internal static class Server
    {
        public static void Start(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        TcpClient client = listener.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(_ => Handle(client));
                    }
                    catch (Exception e) { Plugin.Logger.LogWarning("accept: " + e.Message); }
                }
            }) { IsBackground = true, Name = "RevoBridge.Http" };
            t.Start();
        }

        private static void Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    NetworkStream ns = client.GetStream();
                    var reader = new StreamReader(ns, Encoding.UTF8, false, 4096, true);
                    string requestLine = reader.ReadLine();
                    if (string.IsNullOrEmpty(requestLine)) return;
                    string line;
                    int contentLength = 0;
                    bool editor = false, pilot = false, host = false;
                    int port = ((IPEndPoint)client.Client.LocalEndPoint).Port;
                    while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                    {
                        int c = line.IndexOf(':');
                        if (c <= 0) return;
                        string key=line.Substring(0,c).Trim().ToLowerInvariant();
                        string val=line.Substring(c+1).Trim();
                        if(key=="origin" || key=="referer" || key.StartsWith("sec-fetch-")) return;
                        if(key=="host"){
                            if(host || val!="127.0.0.1:"+port) return;
                            host=true;
                        }
                        if(key=="x-revopilot-client" && val=="1") pilot=true;
                        if (line.Equals("X-RevoPilot-Editor: 1", StringComparison.OrdinalIgnoreCase)) editor = true;
                        if (c > 0 && line.Substring(0, c).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line.Substring(c + 1).Trim(), out contentLength);
                    }
                    if (contentLength > 0)
                    {
                        var buf = new char[Math.Min(contentLength, 65536)];
                        reader.ReadBlock(buf, 0, buf.Length);
                    }

                    string[] parts = requestLine.Split(' ');
                    string method = parts[0].ToUpperInvariant();
                    string target = parts.Length > 1 ? parts[1] : "/";
                    int status = 200;
                    string body;
                    if (!host || !pilot || (method!="GET" && method!="POST")) return;
                    else
                    {
                        try { body = Json.Write(Api.Route(target, method == "POST" && editor)); }
                        catch (Exception e)
                        {
                            status = e is ArgumentException || e is KeyNotFoundException ? 400 : 500;
                            body = Json.Write(new Dictionary<string, object> { ["ok"] = false, ["error"] = e.GetType().Name + ": " + e.Message });
                        }
                    }

                    byte[] payload = Encoding.UTF8.GetBytes(body);
                    string head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\n" +
                                  "Content-Type: application/json; charset=utf-8\r\n" +
                                  "Cache-Control: no-store\r\n" +
                                  $"Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                    byte[] h = Encoding.ASCII.GetBytes(head);
                    ns.Write(h, 0, h.Length);
                    ns.Write(payload, 0, payload.Length);
                }
                catch (Exception e) { Plugin.Logger.LogDebug("http: " + e.Message); }
            }
        }
    }

    internal static class Api
    {
        public static object Route(string target, bool editor)
        {
            string path = target;
            var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int qi = target.IndexOf('?');
            if (qi >= 0)
            {
                path = target.Substring(0, qi);
                foreach (string kv in target.Substring(qi + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int e = kv.IndexOf('=');
                    string k = Uri.UnescapeDataString(e >= 0 ? kv.Substring(0, e) : kv);
                    string v = Uri.UnescapeDataString(e >= 0 ? kv.Substring(e + 1).Replace('+', ' ') : "");
                    q[k] = v;
                }
            }
            path = path.TrimEnd('/').ToLowerInvariant();

            switch (path)
            {
                case "":
                    return Help();
                case "/ping":
                    return new Dictionary<string, object> { ["ok"] = true, ["version"] = Plugin.Version };
                case "/state":
                    return MainThread.Run(Game.Summary);
                case "/fire":
                {
                    if (!editor) throw new ArgumentException("editor POST required");
                    long deadline = Environment.TickCount64 + 4500;
                    return MainThread.Run(() => Environment.TickCount64 < deadline
                        ? Game.FireEdit(q) : throw new TimeoutException("editor request expired"));
                }
                case "/raw":
                    {
                        string p = Get(q, "path", "data");
                        if (p is not ("automation" or "data.unlockedAch" or "infinity.ownedInfUpgrades" or "infinity" or "eternity"))
                            throw new ArgumentException("Unsupported status path");
                        int depth = int.Parse(Get(q, "depth", "1"), CultureInfo.InvariantCulture);
                        return MainThread.Run(() => Dumper.Dump(Game.Resolve(p), Math.Clamp(depth, 0, 4)));
                    }
                case "/action":
                    {
                        string name = Get(q, "name", null) ?? throw new ArgumentException("missing name");
                        return MainThread.Run(() => Game.Action(name, q));
                    }
                case "/speed":
                    {
                        if (q.TryGetValue("x", out string xs))
                        {
                            float x = float.Parse(xs, CultureInfo.InvariantCulture);
                            if (float.IsNaN(x) || x < 0.1f || x > 2e8f) throw new ArgumentException("x must be 0.1-200000000");
                            Pump.Speed = x;
                            Pump.Auto = false;
                        }
                        if (q.TryGetValue("auto", out string au))
                        {
                            // auto=CAP: tune Unity's time scale for the frame rate, up to CAP (0 = off)
                            float cap = float.Parse(au, CultureInfo.InvariantCulture);
                            Pump.TsCap = Math.Max(1f, cap);
                            Pump.Auto = cap > 1f;
                            if (!Pump.Auto) Pump.Speed = 1f;
                        }
                        if (q.TryGetValue("g", out string gs))
                        {
                            float g = float.Parse(gs, CultureInfo.InvariantCulture);
                            if (float.IsNaN(g) || g < 1f || g > 1e12f) throw new ArgumentException("g must be 1-1e12");
                            GameSpeed.Mult = g;
                        }
                        return MainThread.Run(() => { GameSpeed.Keep(); return SpeedInfo(); });
                    }
                case "/tree":
                    return MainThread.Run(Game.Tree);
                case "/tree/load":
                    {
                        string b = Get(q, "build", null) ?? throw new ArgumentException("missing build");
                        return MainThread.Run(() => Game.LoadTree(b));
                    }
                case "/lab":
                    return MainThread.Run(Game.Lab);
                case "/set":
                    {
                        string p = Get(q, "path", null) ?? throw new ArgumentException("missing path");
                        string v = Get(q, "value", null) ?? throw new ArgumentException("missing value");
                        return MainThread.Run(() => Game.Set(p, v));
                    }
                default:
                    throw new KeyNotFoundException("unknown endpoint " + path);
            }
        }

        /// <summary>timeScale = Unity time scale (frames get longer), gameMult = multiplier on the game's own gameSpeed (frames unchanged).</summary>
        internal static Dictionary<string, object> SpeedInfo() => new Dictionary<string, object>
        {
            ["ok"] = true, ["requested"] = (double)Pump.Speed, ["timeScale"] = (double)Time.timeScale, ["gameMult"] = (double)GameSpeed.Mult,
            ["effective"] = (double)Time.timeScale * GameSpeed.Mult, ["gameSpeed"] = Fmt.Value(GameController.gameSpeed),
            ["maxFrame"] = (double)Time.maximumDeltaTime, ["fps"] = (double)Pump.Fps, ["auto"] = Pump.Auto, ["tsCap"] = (double)Pump.TsCap,
        };

        private static string Get(Dictionary<string, string> q, string k, string def) => q.TryGetValue(k, out string v) ? v : def;

        private static object Help() => new Dictionary<string, object>
        {
            ["name"] = "RevoBridge " + Plugin.Version,
            ["endpoints"] = new List<object>
            {
                "GET /state                         summary of the current run",
                "GET /raw?path=infinity&depth=1     status for supported controller views",
                "GET /action?name=...               buyall, ascendall, prestige, promote&id=1..4, infinity, eternity, breakinfinity&on=1, dilation&on=1, enteric&id=, exitic, enterec&id=, exitec, macroplay, macrostop, animals, buyanimals&ids=0,1, buyap&with=ep|ip|sc",
                "GET /action?name=info              read-only: souls, daily reward, time flux, planets, next Unity candidates",
                "GET /action?name=rerollzodiacs     regenerate the next Unity candidates",
                "GET /action?name=rulers            ruler signs and planet bonuses as the game computes them",
                "GET /action?name=addtf&n=3600      add Time Flux (seconds)",
                "GET /action?name=buytf&what=capacity|gain   buy a Time Flux upgrade",
                "GET /action?name=dailyreward       claim the pending daily reward",
                "GET /action?name=save              save locally now",
                "GET /set?path=automation.autoPrestige&value=true   set a bool/number field",
                "GET /tree                          dilation tree build string + DTP/DP numbers",
                "GET /tree/load?build=C1;T0,0,0,0;M1,1,5,5;B0,0,0,0   respec and load a build (resets dilation max score)",
                "GET /lab                           laboratory: EP upgrades, RP upgrades (#1-#6), free RP",
                "GET /action?name=labbuy&id=0..2    buy a laboratory EP upgrade (same as its button)",
                "GET /action?name=rpbuy&id=0..5&n=1 put RP into lab #id+1 (same as its +n button)",
                "GET /action?name=labrespec         refund all RP",
                "GET /action?name=dubuy&id=0..8&n=5 buy up to n single levels of dilation upgrade DU(id+1)",
                "GET /action?name=supernova         trigger a supernova (refused below the score requirement)",
                "GET /speed?x=1..2e8                 set Unity time scale (x=1 hands control back to the game)",
                "GET /speed?g=1..1e12                multiply the game's own gameSpeed (frame rate unchanged; g=1 restores)",
            }
        };
    }

    internal static partial class Game
    {
        private static GameController _gc;
        private static MacroController _mc;
        private static SaveController _sc;

        public static GameController GC => Live(ref _gc) ?? throw new InvalidOperationException("game not loaded yet");
        public static MacroController MC => Live(ref _mc) ?? throw new InvalidOperationException("macro controller not loaded yet");
        public static SaveController SC => Live(ref _sc);

        private static T Live<T>(ref T cache) where T : UnityEngine.Object
        {
            if (cache == null || cache.WasCollected) cache = UnityEngine.Object.FindObjectOfType<T>();
            return cache;
        }

        public static object Resolve(string path)
        {
            string[] seg = path.Split(new[] { '.', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (seg.Length == 0) throw new ArgumentException("empty path");
            object cur = Root(seg[0]);
            for (int i = 1; i < seg.Length; i++)
            {
                if (cur == null) throw new KeyNotFoundException($"'{seg[i - 1]}' is null");
                cur = Reflect.Step(cur, seg[i]);
            }
            return cur;
        }

        private static object Root(string name)
        {
            GameController gc = GC;
            switch (name.ToLowerInvariant())
            {
                case "gc": return gc;
                case "data": return GameController.data;
                case "infinity": return GameController.Infinity;
                case "eternity": return GameController.Eternity;
                case "unity": return GameController.Unity;
                case "automation": return GameController.Automation;
                case "inventory": return GameController.inventory;
                case "macro": return MC;
                case "save": return SC;
                default: throw new KeyNotFoundException("unknown root " + name);
            }
        }

        public static object Summary()
        {
            GameController gc = GC;
            GameData d = GameController.data;
            InfinityData inf = GameController.Infinity;
            EternityData etr = GameController.Eternity;
            UnityData uni = GameController.Unity;
            MacroController mc = Live(ref _mc);
            string ban = null;
            try { ban = Fmt.Value(d.banReason) as string; } catch { }

            var promos = new List<object>();
            try
            {
                var arr = d.promotions;
                for (int i = 0; i < arr.Length; i++)
                {
                    Promotion p = arr[i];
                    promos.Add(new Dictionary<string, object>
                    {
                        ["id"] = i + 1, ["level"] = Fmt.Value(p.level), ["available"] = p.Available, ["locked"] = p.Locked,
                        ["effect"] = Fmt.Value(p.effect), ["nextEffect"] = Fmt.Value(p.effect_next),
                    });
                }
            }
            catch (Exception e) { promos.Add("error: " + e.Message); }

            int icActive = -1, icDone = 0, icTotal = 0;
            try
            {
                foreach (object c in Reflect.Items(inf.challenges))
                {
                    var ch = c as InfinityChallenge;
                    if (ch == null) continue;
                    icTotal++;
                    if (ch.complete) icDone++;
                    if (ch.inChallenge) icActive = ch.num;
                }
            }
            catch { }

            var icList = new List<object>();
            try { foreach (object c in Reflect.Items(inf.challenges)) if (c is InfinityChallenge ch) icList.Add(ch.complete); } catch { }

            int ecActive = -1;
            var ecList = new List<object>();
            try
            {
                foreach (object c in Reflect.Items(etr.challenges))
                    if (c is EternityChallenge ch)
                    {
                        if (ch.inChallenge) ecActive = ch.num;
                        ecList.Add(new Dictionary<string, object>
                        {
                            ["num"] = ch.num, ["unlocked"] = ch.Unlocked, ["done"] = Fmt.Value(ch.completeDiff),
                            ["diff"] = Fmt.Value(ch.curDiff), ["goalLg"] = BigDouble.Log10(ch.goal),
                        });
                    }
            }
            catch { }

            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["realtime"] = Time.realtimeSinceStartupAsDouble,
                ["ban"] = new Dictionary<string, object> { ["flagged"] = !string.IsNullOrEmpty(ban), ["reason"] = ban },
                ["unlocked"] = new Dictionary<string, object>
                {
                    ["prestige"] = d.PrestigeUnlocked, ["promotion"] = d.PromotionUnlocked, ["automation"] = d.AutomationUnlocked,
                    ["infinity"] = d.InfinityUnlocked, ["eternity"] = d.EternityUnlocked, ["unity"] = d.UnityUnlocked,
                    ["slowdown"] = d.SlowdownUnlocked, ["macro"] = d.MacroUnlocked, ["minerals"] = d.MineralsUnlocked,
                    ["attacks"] = d.AttacksUnlocked,
                },
                ["revolution"] = new Dictionary<string, object>
                {
                    ["score"] = Fmt.Value(d.score), ["income"] = Fmt.Value(d.income), ["pMult"] = Fmt.Value(d.pMult),
                    ["pMultGain"] = gc.pMultGain_n, ["gameSpeed"] = Fmt.Value(GameController.gameSpeed),
                    ["sinceLastPrestige"] = Fmt.Value(d.lastTimePrestige), ["promotions"] = promos,
                    ["revolutions"] = Reflect.Count(d.revolutions),
                },
                ["infinity"] = new Dictionary<string, object>
                {
                    ["IP"] = Fmt.Value(inf.IP), ["infs"] = Fmt.Value(inf.infs), ["pendingIP"] = Fmt.Value(InfinityController.IPGain),
                    ["broken"] = d.infBroken, ["canBreak"] = inf.CanBreak, ["bestIPs"] = Fmt.Value(d.bestIPs),
                    ["time"] = Fmt.Value(d.timeInf), ["realTime"] = d.realTimeInf, ["fastest"] = Fmt.Value(d.fastestInf),
                    ["challengesUnlocked"] = inf.ChallengeUnlocked, ["challengesDone"] = icDone, ["challengesTotal"] = icTotal,
                    ["activeChallenge"] = icActive, ["challenges"] = icList, ["starsUnlocked"] = inf.StarUnlocked,
                    ["stars"] = Fmt.Value(inf.stars), ["stardust"] = Fmt.Value(inf.stardust),
                },
                ["eternity"] = new Dictionary<string, object>
                {
                    ["EP"] = Fmt.Value(etr.EP), ["eters"] = Fmt.Value(etr.eters), ["pendingEP"] = Fmt.Value(EternityController.EPGain),
                    ["broken"] = d.eterBroken, ["bestEPs"] = Fmt.Value(d.bestEPs), ["time"] = Fmt.Value(d.timeEtr),
                    ["milestoneRefresh"] = true, ["lateAp"] = true,
                    ["realTime"] = d.realTimeEtr, ["animals"] = Fmt.Value(etr.OwnedAnimalsCount), ["AP"] = Fmt.Value(etr.AP), ["APtotal"] = Fmt.Value(etr.APtotal),
                    ["spentRP"] = Fmt.Value(etr.spendRP),
                    ["challengesUnlocked"] = etr.ChallengesUnlocked, ["challengesCompleted"] = Fmt.Value(etr.ChallengesCompletedCount),
                    ["activeChallenge"] = ecActive, ["challenges"] = ecList, ["maxChalDiff"] = Fmt.Value(etr.maxChalDiff),
                    ["animalsUnlocked"] = etr.AnimalsUnlocked, ["labUnlocked"] = etr.LabUnlocked, ["supernova"] = Fmt.Value(etr.supernovaLv),
                    ["dilationUnlocked"] = etr.DilationUnlocked, ["inDilation"] = etr.inDilation, ["DP"] = Fmt.Value(etr.DP),
                    ["dtpBought"] = Fmt.Value(etr.dtpBought), ["dtpMax"] = Fmt.Value(etr.dtpMax), ["nextDtpCost"] = Fmt.Value(etr.nextDtpCost),
                    ["dilationMaxScore"] = Fmt.Value(etr.dilationMaxScore), ["dilationMaxScoreCurrent"] = Fmt.Value(etr.dilationMaxScoreCurrent),
                    ["DPIncome"] = Fmt.Value(etr.DPIncome), ["curRP"] = Fmt.Value(etr.curRP), ["labPtsNow"] = Fmt.Value(etr.labPtsNow),
                    ["dilationTreeUnlocked"] = etr.DilationTreeUnlocked,
                    ["supernovaUnlocked"] = etr.SupernovaUnlocked, ["supernovaReq"] = Fmt.Value(etr.supernovaReq),
                    ["dilationUpgrades"] = DuLevels(etr),
                },
                ["unity"] = new Dictionary<string, object>
                {
                    ["unities"] = Fmt.Value(uni.unities), ["realTime"] = d.realTimeUnity, ["trialsUnlocked"] = uni.TrialsUnlocked,
                    ["trialsCompleted"] = Fmt.Value(uni.TrialCountCompleted),
                    ["et3"] = EasyThree(uni),
                },
                ["timeFlux"] = Fmt.Value(d.timeFlux),
                ["speed"] = Api.SpeedInfo(),
                ["macro"] = mc == null ? null : (object)new Dictionary<string, object> { ["playing"] = mc.IsPlaying, ["paused"] = mc.IsPause },
                ["automation"] = Dumper.Dump(GameController.Automation, 0, onlyFlags: true),
            };
        }

        /// <summary>
        /// Buys AP one at a time. The game's BuyAPWith* methods never check the balance (the Zoo page disables its button instead)
        /// and buy 10 by default, so the amount is forced to 1, the price is checked first, and a purchase that overspends is undone.
        /// Prices (b = how many were bought this way, plus 1): EP 2^b, x3^(b-50) past 50, x5^(b-150) past 150; IP 10^(292+8b); score 10^(25000+5000b).
        /// </summary>
        private static object BuyAp(string with, bool late = false)
        {
            EternityData e = GameController.Eternity;
            InfinityData inf = GameController.Infinity;
            GameData d = GameController.data;
            if (!e.AnimalsUnlocked) throw new InvalidOperationException("animals are locked");
            if (with != "ep" && with != "ip" && with != "sc") throw new ArgumentException("with must be ep, ip or sc");
            BigDouble Money() => with == "ep" ? e.EP : with == "ip" ? inf.IP : d.score;
            BigDouble Bought() => with == "ep" ? e.APFromEP : with == "ip" ? e.APFromIP : e.APFromSC;
            object before = Fmt.Value(e.APtotal), money = Fmt.Value(Money());
            int n = 0;
            string stopped = "limit";
            BigDouble initial=Money();
            double spentLog=double.NegativeInfinity;
            BigDouble oldAmount=with=="ep"?e.APFromEPAmount:with=="ip"?e.APFromIPAmount:e.APFromSCAmount;
            if(late && (!NormalRun() || e.OwnedAnimalsCount<81 ||
                (e.EP>0 && BigDouble.Log10(e.EP)>=2456) ||
                (EternityController.EPGain>0 && BigDouble.Log10(EternityController.EPGain)>=2456)))
                throw new InvalidOperationException("late AP purchase not available");
            int offset=late?CostGuard.Offset(with,(i,j)=>Quote(with,new BigDouble(i),j)):-1;
            try {
            while (n < (late ? 25 : 200))
            {
                BigDouble had = Money(), count = Bought();
                double b = Math.Round(count.ToDouble()) + 1;
                double price = with == "ep" ? b * Math.Log10(2) + Math.Max(0, b - 50) * Math.Log10(3) + Math.Max(0, b - 150) * Math.Log10(5)
                    : with == "ip" ? 292 + 8 * b : 25000 + 5000 * b;
                if(late)
                {
                    price=offset<0?double.NaN:Quote(with,count,offset);
                    if(!CostGuard.Finite(price) || price<0){ stopped="unknown price"; break; }
                    if(!(initial>0) || !CostGuard.Debit(BigDouble.Log10(initial),price,ref spentLog))
                    { stopped="budget"; break; }
                }
                else if (with != "ep" && b > 107) { stopped = "price unknown past 107"; break; }
                if (!(had > 0) || BigDouble.Log10(had) < price - 1e-9) { stopped = "price 1e" + price.ToString("0.###", CultureInfo.InvariantCulture); break; }
                BigDouble cost = BigDouble.Pow(10, price); // the game charges this field, which only the Zoo page refreshes
                if (with == "ep") { e.APFromEPAmount = 1; EternityController.UpdateAnimals(); e.APFromEPAmount = 1; e.APCostEP = cost; e.BuyAPWithEP(); }
                else if (with == "ip") { e.APFromIPAmount = 1; EternityController.UpdateAnimals(); e.APFromIPAmount = 1; e.APCostIP = cost; e.BuyAPWithIP(); }
                else { e.APFromSCAmount = 1; EternityController.UpdateAnimals(); e.APFromSCAmount = 1; e.APCostSC = cost; e.BuyAPWithSC(); }
                double got = (Bought() - count).ToDouble();
                double paid = ((had - Money()) / cost).ToDouble();
                if (got != 1 || Money() < 0 || (price > BigDouble.Log10(had) - 10 && !(paid > 0.99 && paid < 1.01)))
                {
                    if (with == "ep") { e.EP = had; e.APFromEP = count; }
                    else if (with == "ip") { inf.IP = had; e.APFromIP = count; }
                    else { d.score = had; e.APFromSC = count; }
                    EternityController.UpdateAnimals();
                    stopped = got == 0 ? "refused" : "undone (bought " + got.ToString(CultureInfo.InvariantCulture) + ")";
                    break;
                }
                n++;
            }
            }
            finally
            {
                if(late)
                {
                    if(with=="ep") e.APFromEPAmount=oldAmount;
                    else if(with=="ip") e.APFromIPAmount=oldAmount;
                    else e.APFromSCAmount=oldAmount;
                }
                EternityController.UpdateAnimals();
            }
            return new Dictionary<string, object>
            {
                ["bought"] = n, ["before"] = before, ["after"] = Fmt.Value(e.APtotal), ["AP"] = Fmt.Value(e.AP),
                ["moneyBefore"] = money, ["money"] = Fmt.Value(Money()), ["stopped"] = stopped,
            };
        }

        private static object AnimalList()
        {
            EternityData e = GameController.Eternity;
            var list = new List<object>();
            var all = Const.CONFIG_ETR_ANIMAL;
            for (int i = 0; i < all.Count; i++)
            {
                EternityAnimal a = all[i];
                list.Add(new Dictionary<string, object>
                {
                    ["id"] = i, ["x"] = a.axis.x, ["y"] = a.axis.y, ["cost"] = a.cost, ["key"] = a.KeyName,
                    ["owned"] = e.AnimalOwned(i), ["unlocked"] = e.AnimalUnlocked(a.axis),
                });
            }
            return list;
        }

        // No trial is started, reset or completed here. Let the game award the result.
        private static string EasyThree(UnityData u)
        {
            try
            {
                if (!u.TrialsUnlocked) return "unavailable";
                var easy=u.EasyTrials;
                if (easy==null || easy.Count<3) return "unknown";
                var t=easy[2];
                if (t==null || t.id!=2 || t.type!=TrialType.Easy) return "unknown";
                if (t.completed) return "done";
                if (!t.locked) return "idle";
                if (!t.Unlocked || !t.canBeAchieved || UnityData.processResetUnity || u.infiniteTimes!=0) return "pending";
                foreach (var group in new[]{easy,u.MediumTrials,u.HardTrials,u.InsaneTrials,u.BonusTrials})
                    if (group!=null) for(int i=0;i<group.Count;i++)
                    {
                        var other=group[i];
                        if (other!=null && other.locked && !other.completed && other.Pointer!=t.Pointer) return "mixed";
                    }
                return "active";
            }
            catch (Exception) { return "unknown"; }
        }

        public static object Action(string name, Dictionary<string, string> q)
        {
            GameController gc = GC;
            int Id() => int.Parse(q.TryGetValue("id", out string s) ? s : throw new ArgumentException("missing id"), CultureInfo.InvariantCulture);
            bool On() => !q.TryGetValue("on", out string s) || s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
            object result = null;

            switch (name.ToLowerInvariant())
            {
                case "buyall": gc.BuyAll(); break;
                case "ascendall": gc.AscendAll(); break;
                case "prestige": result = gc.Prestige(); break;
                case "promote": result = gc.Promote(Id()); break;
                case "et3promote":
                {
                    var data=GameController.data;
                    int id=Id();
                    var mc=Live(ref _mc);
                    if (id<0 || id>=4 || id>=data.promotions.Length || EasyThree(GameController.Unity)!="active" ||
                        !NormalRun() || (mc!=null && mc.IsPlaying) || !(data.score>0) ||
                        !(BigDouble.Log10(data.score)>20 && BigDouble.Log10(data.score)<1024*Math.Log10(2)))
                        throw new InvalidOperationException("ET3 state changed");
                    var p=data.promotions[id];
                    if (p.Locked || !p.Available || !(p.effect>0) || !(p.effect_next>0) ||
                        !(BigDouble.Log10(p.effect_next)-BigDouble.Log10(p.effect)>0.15))
                        throw new InvalidOperationException("promotion no longer eligible");
                    result=gc.Promote(id);
                    break;
                }
                case "infinity": MC.ExecuteInfinite(); break;
                case "eternity": MC.ExecuteEternate(); break;
                case "refreshmilestones":
                {
                    var e=GameController.Eternity;
                    if (!GameController.data.eterBroken && e.eters>=32 && NormalRun())
                        EternityController.UpdateMilestone();
                    result=new Dictionary<string,object> { ["broken"]=GameController.data.eterBroken };
                    break;
                }
                case "lateap": result=BuyAp(q.TryGetValue("with",out string lateCurrency)?lateCurrency:"ep",true); break;
                case "breakinfinity": InfinityController.SetBreakInfinity(On()); break;
                case "dilation": EternityController.EnterDilation(On()); break;
                case "enteric": InfinityController.EnterInfinityChallenge(Id(), (StartFromEnum)0); break;
                case "exitic": InfinityController.ExitAllInfinityChallenges(); break;
                case "enterec": EternityController.EnterEternityChallenge(Id(), (StartFromEnum)0); break;
                case "exitec": EternityController.ExitAllEternityChallenges(); break;
                case "animals": result = AnimalList(); break;
                case "buyanimals":
                    {
                        // ids = animal ids in the wanted order (see action "animals"). Stops at the first one AP can't pay for,
                        // so cheap animals later in the list don't eat the AP saved for it.
                        EternityData e = GameController.Eternity;
                        int before = e.OwnedAnimalsCount;
                        string stopped = "";
                        foreach (string part in (q.TryGetValue("ids", out string idText) ? idText : "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        {
                            int id = int.Parse(part, CultureInfo.InvariantCulture);
                            EternityAnimal animal = Const.CONFIG_ETR_ANIMAL[id];
                            if (e.AnimalOwned(id) || !e.AnimalUnlocked(animal.axis)) continue;
                            if (!(e.AP >= animal.cost)) { stopped = "AP"; break; }
                            e.BuyAnimal(new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(new[] { id }));
                            if (!e.AnimalOwned(id)) { stopped = "refused " + id; break; }
                        }
                        result = new Dictionary<string, object> { ["before"] = before, ["after"] = e.OwnedAnimalsCount, ["AP"] = Fmt.Value(e.AP), ["stopped"] = stopped };
                        break;
                    }
                case "buyap": result = BuyAp(q.TryGetValue("with", out string with) ? with : "ep"); break;
                case "buydtp":
                    {
                        EternityData e = GameController.Eternity;
                        object before = Fmt.Value(e.dtpBought);
                        var ui = Resources.FindObjectsOfTypeAll<DisplayEternityDilationTree>();
                        if (ui == null || ui.Length == 0) throw new InvalidOperationException("dilation tree screen not loaded");
                        ui[0].BuyDTP();
                        result = new Dictionary<string, object> { ["before"] = before, ["after"] = Fmt.Value(e.dtpBought) };
                        break;
                    }
                case "respecdtp": EternityController.RespecDTP(); break;
                case "labbuy":
                    {
                        int id = Id();
                        var ui = Resources.FindObjectsOfTypeAll<DisplayEternityLabUpgrade>().FirstOrDefault(u => u.id == id)
                                 ?? throw new InvalidOperationException("lab upgrade " + id + " not loaded");
                        object before = Fmt.Value(GameController.Eternity.laboratoryUpgrades[id].level);
                        ui.Buy();
                        result = new Dictionary<string, object> { ["before"] = before, ["after"] = Fmt.Value(GameController.Eternity.laboratoryUpgrades[id].level) };
                        break;
                    }
                case "rpexact":
                {
                    int id=Id();
                    var e=GameController.Eternity;
                    if(!e.LabUnlocked || id<0 || id>=6 || !q.TryGetValue("amount",out var raw) ||
                        !int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out int amount) || amount<=0 ||
                        GameController.Automation.autoRP)
                        throw new InvalidOperationException("RP request no longer eligible");
                    var ui=Resources.FindObjectsOfTypeAll<DisplayEternityRpUpgrade>().FirstOrDefault(x=>x.id==id)
                        ?? throw new InvalidOperationException("RP upgrade not loaded");
                    BigDouble before=e.RsPUpgrades[id].level, spent=e.spendRP, free=e.curRP;
                    int take=(int)Math.Clamp(Math.Floor(free.ToDouble()),0,amount);
                    double previous=e.lastRPAmount;
                    try
                    {
                        if(take>0){ e.lastRPAmount=take; ui.Buy(3); }
                    }
                    finally { e.lastRPAmount=previous; }
                    result=new Dictionary<string,object>{
                        ["requested"]=amount,["attempted"]=take,
                        ["gained"]=(e.RsPUpgrades[id].level-before).ToDouble(),
                        ["spent"]=(e.spendRP-spent).ToDouble(),["free"]=Fmt.Value(e.curRP)
                    };
                    break;
                }
                case "rpbuy":
                    {
                        int id = Id();
                        int n = q.TryGetValue("n", out string ns) ? int.Parse(ns, CultureInfo.InvariantCulture) : 1;
                        var ui = Resources.FindObjectsOfTypeAll<DisplayEternityRpUpgrade>().FirstOrDefault(u => u.id == id)
                                 ?? throw new InvalidOperationException("RP upgrade " + id + " not loaded");
                        EternityData e = GameController.Eternity;
                        object before = Fmt.Value(e.RsPUpgrades[id].level), freeBefore = Fmt.Value(e.curRP);
                        ui.Buy(n);
                        result = new Dictionary<string, object>
                        {
                            ["before"] = before, ["after"] = Fmt.Value(e.RsPUpgrades[id].level),
                            ["freeBefore"] = freeBefore, ["freeAfter"] = Fmt.Value(e.curRP),
                        };
                        break;
                    }
                case "labrespec": EternityController.RespecLaboratoryUpgrades(); break;
                case "dubuy":
                    {
                        int id = Id();
                        int n = q.TryGetValue("n", out string ns) ? Math.Clamp(int.Parse(ns, CultureInfo.InvariantCulture), 1, 1000) : 1;
                        DilationUpgrade u = GameController.Eternity.dilationUpgrades[id];
                        var ui = Resources.FindObjectsOfTypeAll<DisplayEternityDilationUpgrade>().FirstOrDefault(x => x.id == id)
                                 ?? throw new InvalidOperationException("dilation upgrade " + id + " not loaded");
                        object before = Fmt.Value(u.level), dpBefore = Fmt.Value(GameController.Eternity.DP);
                        int ammo = u.buyAmmo;
                        int bought = 0;
                        try
                        {
                            u.buyAmmo = 0; // x1
                            // optional cap: stop once a single level cost more than 10^maxlg DP
                            double maxLg = q.TryGetValue("maxlg", out string ml) ? double.Parse(ml, CultureInfo.InvariantCulture) : double.PositiveInfinity;
                            for (int k = 0; k < n; k++)
                            {
                                double lv = u.level.Mantissa * Math.Pow(10, u.level.Exponent);
                                BigDouble dp0 = GameController.Eternity.DP;
                                ui.Buy();
                                if (u.level.Mantissa * Math.Pow(10, u.level.Exponent) <= lv) break;
                                bought++;
                                BigDouble dp1 = GameController.Eternity.DP;
                                double spentLg = BigDouble.Log10(dp0 - dp1);
                                if (spentLg > maxLg) break;
                            }
                        }
                        finally { u.buyAmmo = ammo; }
                        result = new Dictionary<string, object>
                        {
                            ["before"] = before, ["after"] = Fmt.Value(u.level), ["bought"] = bought,
                            ["dpBefore"] = dpBefore, ["dpAfter"] = Fmt.Value(GameController.Eternity.DP),
                        };
                        break;
                    }
                case "supernova":
                    {
                        EternityData e = GameController.Eternity;
                        BigDouble score = GameController.data.score;
                        if (!e.SupernovaUnlocked) throw new InvalidOperationException("supernova locked");
                        if (BigDouble.Log10(score) < BigDouble.Log10(e.supernovaReq))
                            throw new InvalidOperationException("score " + Fmt.Big(score) + " < requirement " + Fmt.Big(e.supernovaReq));
                        var ui = Resources.FindObjectsOfTypeAll<DisplayEternitySupernova>().FirstOrDefault()
                                 ?? throw new InvalidOperationException("supernova screen not loaded");
                        object before = Fmt.Value(e.supernovaLv);
                        ui.ProcessSupernova();
                        result = new Dictionary<string, object> { ["before"] = before, ["after"] = Fmt.Value(e.supernovaLv) };
                        break;
                    }
                case "unityopen":
                    {
                        // Guide: claim Unity as soon as EP >= 1.08e2466 (Eternity button turns into Unity).
                        double lg = BigDouble.Log10(GameController.Eternity.EP);
                        if (lg < 2466.0334) throw new InvalidOperationException("EP below 1.08e2466");
                        var c = Resources.FindObjectsOfTypeAll<Controller>().FirstOrDefault()
                                ?? throw new InvalidOperationException("controller not found");
                        c.ShowZodiacChoice();
                        result = new Dictionary<string, object> { ["opened"] = true, ["lgEP"] = lg };
                        break;
                    }
                case "rerollzodiacs":
                    {
                          // Regenerates the four pre-generated Unity candidates with the game's own function.
                        var un = GameController.Unity;
                        Func<List<object>> read = () =>
                        {
                            var l = new List<object>();
                            for (int k = 0; k < un.NextZodiacs.Count; k++)
                            {
                                var z = un.NextZodiacs[k];
                                l.Add(z == null ? null : (object)(z.sign + " " + z.rarity));
                            }
                            return l;
                        };
                        var before = read();
                        un.CalculateNextZodiac();
                        result = new Dictionary<string, object> { ["before"] = before, ["after"] = read() };
                        break;
                    }
                case "info": result = Info(); break;
                case "addtf":
                    {
                        // Adds earned-in-game Time Flux (seconds). Souls are deliberately not editable here: the game sells them for real money.
                        double n = double.Parse(q.TryGetValue("n", out string ns) ? ns : "", NumberStyles.Float, CultureInfo.InvariantCulture);
                        if (double.IsNaN(n) || n <= 0 || n > 1e9) throw new ArgumentException("n must be 0-1e9 seconds");
                        GameData gd = GameController.data;
                        double was = gd.timeFlux;
                        gd.timeFlux = was + n;
                        result = new Dictionary<string, object> { ["before"] = was, ["after"] = (double)gd.timeFlux };
                        break;
                    }
                case "buytf":
                    {
                        // Same upgrades as the Time Flux page, without its confirmation dialog; paid in Time Flux.
                        GameData gd = GameController.data;
                        string what = q.TryGetValue("what", out string w) ? w : "";
                        if (what != "capacity" && what != "gain") throw new ArgumentException("what must be capacity or gain");
                        double have = gd.timeFlux, cost = what == "gain" ? gd.TFUpGainCost : gd.TFUpCapacityCost;
                        if (!(cost > 0) || have < cost) throw new InvalidOperationException($"needs {cost} Time Flux, have {have}");
                        gd.timeFlux = have - cost;
                        if (what == "gain") gd.tfGainLevel = (int)gd.tfGainLevel + 1; else gd.tfCapacityLevel = (int)gd.tfCapacityLevel + 1;
                        result = new Dictionary<string, object> { ["bought"] = what, ["cost"] = cost, ["left"] = (double)gd.timeFlux, ["capacityLevel"] = (int)gd.tfCapacityLevel, ["gainLevel"] = (int)gd.tfGainLevel };
                        break;
                    }
                case "dailyreward":
                    if (!GameController.inventory.HasPendingDailyReward) throw new InvalidOperationException("no daily reward pending");
                    MC.ExecuteDailyReward();
                    break;
                case "save": SaveController.Save(false, false); break;
                case "rulers": result = Rulers(); break;
                case "unitychoices":
                case "unite":
                    {
                        var ch = Resources.FindObjectsOfTypeAll<DisplayZodiacChoice>().FirstOrDefault(c=>c!=null && c.gameObject.activeInHierarchy)
                                 ?? throw new InvalidOperationException("zodiac choice not loaded");
                        var items = new List<DisplayZodiacChoiceItem>();
                        for (int k = 0; k < ch.itams.Count; k++) if (ch.itams[k] != null && ch.itams[k].Zodiac != null) items.Add(ch.itams[k]);
                        var list = items.Select(it => (object)new Dictionary<string, object>
                        {
                            ["id"] = it.id, ["sign"] = it.Zodiac.sign.ToString(), ["rarity"] = it.Zodiac.rarity.ToString(),
                            ["zodiac"] = ZodiacInfo(it.Zodiac),
                        }).ToList();
                        var unity = GameController.Unity;
                        string snapshot = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                            Encoding.UTF8.GetBytes(Json.Write(Fmt.Value(unity.unities))+"|"+Json.Write(list))));
                        if (name == "unitychoices")
                        {
                            int slots=0;
                            for(int i=0;i<12;i++)
                            {
                                var planet=(AstroPlanetType)i;
                                if(unity.planets.ContainsKey(planet) && unity.planets[planet].unlocked) slots++;
                            }
                            result = new Dictionary<string, object> { ["active"] = ch.gameObject.activeInHierarchy, ["choices"] = list,
                                ["complete"]=items.Count==unity.NextZodiacs.Count && items.All(it=>!it.Zodiac.IsEmpty),
                                ["snapshot"]=snapshot, ["slots"]=slots };
                            break;
                        }
                        if (!ch.gameObject.activeInHierarchy || !(BigDouble.Log10(GameController.Eternity.EP) >= 2466.0334))
                            throw new InvalidOperationException("unity not ready");
                        if (items.Count == 0) throw new InvalidOperationException("no zodiac choices shown");
                        // Guide: first Unity Aries; then only Fire zodiacs (Aries, Leo, Sagittarius) until the Planet Shop, best rarity first.
                        string[] fire = { "Aries", "Leo", "Sagittarius" };
                        DisplayZodiacChoiceItem pick = q.TryGetValue("sign", out string sg)
                            ? items.FirstOrDefault(it => it.Zodiac.sign.ToString().Equals(sg, StringComparison.OrdinalIgnoreCase))
                            : items.Where(it => fire.Contains(it.Zodiac.sign.ToString())).OrderByDescending(it => Convert.ToInt32(it.Zodiac.rarity)).FirstOrDefault();
                        if(q.ContainsKey("choice") || q.ContainsKey("snapshot"))
                        {
                            if (items.Count!=unity.NextZodiacs.Count || !q.TryGetValue("snapshot",out var expected) || snapshot!=expected ||
                                !q.TryGetValue("choice",out var choice) || !int.TryParse(choice,out int choiceId))
                                throw new InvalidOperationException("zodiac choices changed");
                            pick=items.Single(it=>it.id==choiceId);
                        }
                        pick ??= items.OrderByDescending(it => Convert.ToInt32(it.Zodiac.rarity)).First();
                        pick.Select();
                        ch.Unite();
                        result = new Dictionary<string, object> { ["picked"] = pick.Zodiac.sign.ToString(), ["choices"] = list };
                        break;
                    }
                case "macroplay": MC.Play(); break;
                case "macrostop": MC.Stop(); break;
                default: throw new ArgumentException("unknown action " + name);
            }
            return new Dictionary<string, object> { ["ok"] = true, ["action"] = name, ["result"] = result };
        }

        public static object Tree()
        {
            EternityData e = GameController.Eternity;
            DilationTree t = e.dilationTree;
            bool ach140 = false;
            try { foreach (object a in Reflect.Items(GameController.data.unlockedAch)) if (Convert.ToInt32(Fmt.Value(a)) == 140) ach140 = true; } catch { }
            return new Dictionary<string, object>
            {
                ["ok"] = true, ["build"] = t.ToString(), ["used"] = t.TotalDTP, ["dtpBought"] = Fmt.Value(e.dtpBought),
                ["dtpFree"] = Fmt.Value(e.dtpFree), ["dtpMax"] = Fmt.Value(e.dtpMax), ["nextDtpCost"] = Fmt.Value(e.nextDtpCost),
                ["DP"] = Fmt.Value(e.DP), ["treeUnlocked"] = e.DilationTreeUnlocked, ["inDilation"] = e.inDilation, ["ach140"] = ach140,
            };
        }

        private static List<object> DuLevels(EternityData e)
        {
            var list = new List<object>();
            foreach (object o in Reflect.Items(e.dilationUpgrades))
                if (o is DilationUpgrade u) list.Add(Fmt.Value(u.level));
            return list;
        }

        public static object Lab()
        {
            EternityData e = GameController.Eternity;
            var lab = new List<object>();
            foreach (object o in Reflect.Items(e.laboratoryUpgrades))
                if (o is LabUpgrade u) lab.Add(new Dictionary<string, object> { ["id"] = u.num, ["level"] = Fmt.Value(u.level), ["cost"] = Fmt.Value(u.cost), ["value"] = Fmt.Value(u.value) });
            var rp = new List<object>();
            foreach (object o in Reflect.Items(e.RsPUpgrades))
                if (o is RPUpgrade u) rp.Add(new Dictionary<string, object> { ["id"] = u.num, ["level"] = Fmt.Value(u.level), ["effect"] = Fmt.Value(u.effect) });
            return new Dictionary<string, object>
            {
                ["ok"] = true, ["unlocked"] = e.LabUnlocked, ["EP"] = Fmt.Value(e.EP), ["freeRP"] = Fmt.Value(e.curRP),
                ["exactRP"] = true, ["gameAutoRP"]=GameController.Automation.autoRP,
                ["maxRP"] = Fmt.Value(e.maximumRP), ["spentRP"] = Fmt.Value(e.spendRP), ["rp6softcap"] = e.rp6softcap,
                ["labPts"] = Fmt.Value(e.labPtsNow), ["labPtsNext"] = Fmt.Value(e.labPtsNext), ["upgrades"] = lab, ["rp"] = rp,
            };
        }

        public static object LoadTree(string build)
        {
            if (!DilationTree.TryParse(build, out DilationTree parsed) || parsed == null) throw new ArgumentException("cannot parse build " + build);
            EternityData e = GameController.Eternity;
            string before = e.dilationTree.ToString();
            var lo = new DilationTreeLoadout { name = "RevoPilot", value = build };
            bool ok = e.LoadDT(lo);
            return new Dictionary<string, object> { ["ok"] = ok, ["before"] = before, ["after"] = e.dilationTree.ToString(), ["requestedTotal"] = parsed.TotalDTP };
        }

        private static Dictionary<string, object> ZodiacInfo(UnityZodiac z)
        {
            if (z == null || z.IsEmpty) return null;
            var stats = new Dictionary<string, object>();
            for (int k = 0; k < z.stats.Count; k++) stats[z.stats[k].type.ToString()] = Fmt.Value(z.stats[k].value);
            return new Dictionary<string, object>
            {
                ["sign"] = z.sign.ToString(), ["element"] = z.Element.ToString(), ["season"] = z.Season.ToString(), ["rarity"] = z.rarity.ToString(),
                ["level"] = Fmt.Value(z.level), ["quality"] = Fmt.Value(z.quality), ["score"] = Fmt.Value(z.score), ["stats"] = stats,
            };
        }

        /// <summary>Read-only: souls, daily reward, Time Flux, equipped zodiacs and the next Unity candidates.</summary>
        private static object Info()
        {
            GameData d = GameController.data;
            var inv = GameController.inventory;
            UnityData un = GameController.Unity;
            var slots = new List<object>();
            for (int k = 0; k < 12; k++)
            {
                var t = (AstroPlanetType)k;
                if (!un.planets.ContainsKey(t)) continue;
                var pl = un.planets[t];
                slots.Add(new Dictionary<string, object>
                {
                    ["planet"] = t.ToString(), ["unlocked"] = pl.unlocked, ["bonus"] = pl.bonusType.ToString(), ["bonusValue"] = Fmt.Value(pl.bonusValue),
                    ["zodiac"] = un.planetsInventory.ContainsKey(t) ? ZodiacInfo(un.planetsInventory[t]) : null,
                });
            }
            var next = new List<object>();
            for (int k = 0; k < un.NextZodiacs.Count; k++) next.Add(ZodiacInfo(un.NextZodiacs[k]));
            return new Dictionary<string, object>
            {
                ["fireEditor"] = true, ["allSignsEditor"] = true, ["canUndoFire"] = CanUndoFire(un), ["fireOptions"] = FireOptions(),
                ["souls"] = (int)inv.soul, ["unityRerolls"] = (int)inv.unityRerolls,
                ["dailyPending"] = inv.HasPendingDailyReward, ["dailyCount"] = inv.CountPendingDailyReward, ["dailyNextHours"] = inv.RemainingTimeDailyReward.TotalHours,
                ["timeFlux"] = (double)d.timeFlux, ["timeFluxMax"] = d.TfMax, ["timeFluxGainPerHour"] = d.TfGainPerHour,
                ["capacityCost"] = d.TFUpCapacityCost, ["gainCost"] = d.TFUpGainCost, ["offlineFlux"] = (double)d.offlineFlux, ["offlineFluxMax"] = d.OfMax,
                ["planets"] = slots, ["nextZodiacs"] = next,
            };
        }

        /// <summary>Ruler signs per planet, and what the game computes for a ruler and for another sign of the same season. Planets are restored afterwards.</summary>
        private static object Rulers()
        {
            UnityData un = GameController.Unity;
            UnityZodiac sample = un.NextZodiacs[0];
            var list = new List<object>();
            for (int k = 0; k < 12; k++)
            {
                var t = (AstroPlanetType)k;
                if (!un.planets.ContainsKey(t) || !UnityPlanet.rulers.ContainsKey(t)) continue;
                var pl = un.planets[t];
                var type0 = pl.bonusType; var value0 = pl.bonusValue;
                var signs = UnityPlanet.rulers[t];
                var names = new List<object>(); var calc = new Dictionary<string, object>();
                try
                {
                    for (int r = 0; r < signs.Length; r++) names.Add(signs[r].ToString());
                    foreach (AstroSignType sgn in Enum.GetValues(typeof(AstroSignType)))
                    {
                        if (signs.Length == 0 || sgn.ToString() == "Undefined") continue;
                        UnityZodiac z = sample.Clone();
                        z.sign = sgn;
                        pl.CalculateBonus(z);
                        calc[z.sign.ToString()] = pl.bonusType + " " + Fmt.Value(pl.bonusValue);
                    }
                }
                finally { pl.bonusType = type0; pl.bonusValue = value0; }
                list.Add(new Dictionary<string, object> { ["planet"] = t.ToString(), ["rulers"] = names, ["bonusBySign"] = calc });
            }
            return list;
        }

        public static object Set(string path, string value)
        {
            if (path != "eternity.lastRPAmount" &&
                !System.Text.RegularExpressions.Regex.IsMatch(path,
                  @"\Aautomation\.(autoAll|autoAnimals|autoBuyDTP|autoEternity|autoInfinity|autoInfinityIP|autoInfTree|autoPrestige|autoPromote|autoSlowdown|autoStar|autoSupernova|etrEpGain|etrTimeWait|prestigeMinExpGain|prestigeMinMultGain|prestigeMinTime|slowdownMult|promotions\.[0-3]\.(id|levelGain|time))\z"))
                throw new ArgumentException("Unsupported automation field");
            int dot = path.LastIndexOfAny(new[] { '.', '/' });
            if (dot <= 0) throw new ArgumentException("path must be like automation.autoPrestige");
            object owner = Resolve(path.Substring(0, dot));
            string prop = path.Substring(dot + 1);
            PropertyInfo pi = owner.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
                              ?? throw new KeyNotFoundException("no field " + prop);
            if (!pi.CanWrite) throw new ArgumentException(prop + " is read-only");
            Type t = pi.PropertyType;
            object v;
            if (t == typeof(bool)) v = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
            else if (t == typeof(int)) v = int.Parse(value, CultureInfo.InvariantCulture);
            else if (t == typeof(long)) v = long.Parse(value, CultureInfo.InvariantCulture);
            else if (t == typeof(float)) v = float.Parse(value, CultureInfo.InvariantCulture);
            else if (t == typeof(double)) v = double.Parse(value, CultureInfo.InvariantCulture);
            else if (t == typeof(BigDouble)) v = BigDouble.Parse(value);
            else throw new ArgumentException($"{prop} is {t.Name}; only bool/int/long/float/double/BigDouble can be set");
            object before = Fmt.Value(pi.GetValue(owner));
            pi.SetValue(owner, v);
            return new Dictionary<string, object> { ["ok"] = true, ["path"] = path, ["before"] = before, ["after"] = Fmt.Value(pi.GetValue(owner)) };
        }
    }

    internal static class Reflect
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;

        public static object Step(object cur, string seg)
        {
            if (int.TryParse(seg, out int idx)) return Index(cur, idx);
            PropertyInfo pi = cur.GetType().GetProperty(seg, Flags) ?? throw new KeyNotFoundException($"{cur.GetType().Name} has no '{seg}'");
            return pi.GetValue(cur);
        }

        public static int Count(object list)
        {
            if (list == null) return 0;
            Type t = list.GetType();
            PropertyInfo p = t.GetProperty("Count") ?? t.GetProperty("Length");
            return p == null ? -1 : Convert.ToInt32(p.GetValue(list));
        }

        public static bool IsList(object o)
        {
            if (o == null || o is string) return false;
            Type t = o.GetType();
            return (t.GetProperty("Count") != null || t.GetProperty("Length") != null) && t.GetMethod("get_Item", new[] { typeof(int) }) != null;
        }

        public static object Index(object list, int i) =>
            list.GetType().GetMethod("get_Item", new[] { typeof(int) })?.Invoke(list, new object[] { i })
            ?? throw new KeyNotFoundException("not indexable");

        public static IEnumerable<object> Items(object list)
        {
            if (!IsList(list)) yield break;
            int n = Count(list);
            for (int i = 0; i < n; i++) yield return Index(list, i);
        }
    }

    internal static class Dumper
    {
        private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Pointer", "ObjectClass", "WasCollected", "isWrapped", "pooledPtr", "Controller", "Data", "TarotData",
            "Infinity", "Eternity", "Unity", "Minerals", "Inventory", "Attacks", "Elements", "Tarot", "Plague",
            "Singularity", "Particles", "MacroData", "Slot", "gameObject", "transform",
        };

        public static object Dump(object o, int depth, bool onlyFlags = false)
        {
            object simple = Fmt.Value(o);
            if (!(simple is Fmt.Complex)) return simple;
            if (Reflect.IsList(o))
            {
                int n = Reflect.Count(o);
                if (depth <= 0) return $"[{n} items]";
                var list = new List<object>();
                for (int i = 0; i < Math.Min(n, 300); i++)
                {
                    try { list.Add(Dump(Reflect.Index(o, i), depth - 1)); } catch (Exception e) { list.Add("!" + e.Message); }
                }
                return list;
            }

            var dict = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (PropertyInfo pi in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (Skip.Contains(pi.Name) || pi.GetIndexParameters().Length > 0) continue;
                if (pi.DeclaringType != null && pi.DeclaringType.Namespace != null &&
                    (pi.DeclaringType.Namespace.StartsWith("UnityEngine") || pi.DeclaringType.Namespace.StartsWith("Il2CppInterop"))) continue;
                if (typeof(UnityEngine.Object).IsAssignableFrom(pi.PropertyType)) continue;
                if (onlyFlags && pi.PropertyType != typeof(bool)) continue;
                try
                {
                    object v = pi.GetValue(o);
                    object f = Fmt.Value(v);
                    if (f is Fmt.Complex) f = depth > 0 ? Dump(v, depth - 1) : (Reflect.IsList(v) ? $"[{Reflect.Count(v)} items]" : "{" + pi.PropertyType.Name + "}");
                    dict[pi.Name] = f;
                }
                catch (Exception e) { dict[pi.Name] = "!" + (e.InnerException ?? e).Message; }
            }
            return dict;
        }
    }

    internal static class Fmt
    {
        public sealed class Complex { public static readonly Complex Instance = new Complex(); }

        public static object Value(object v)
        {
            switch (v)
            {
                case null: return null;
                case bool _: case int _: case long _: case short _: case byte _: case uint _: case ulong _: case string _:
                    return v;
                case float f: return Num(f);
                case double d: return Num(d);
                case Enum e: return e.ToString();
                case BigDouble b: return Big(b);
                case DateTime dt: return dt.ToString("o", CultureInfo.InvariantCulture);
            }
            Type t = v.GetType();
            if (t.Name.StartsWith("Obscured", StringComparison.Ordinal))
            {
                MethodInfo dec = t.GetMethod("GetDecrypted", Type.EmptyTypes);
                if (dec != null) return Value(dec.Invoke(v, null));
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    if (m.Name == "op_Implicit" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == t && m.ReturnType != t)
                        return Value(m.Invoke(null, new[] { v }));
                return v.ToString();
            }
            if (t.Name.StartsWith("Il2CppSystem.String") || t.FullName == "Il2CppSystem.String") return v.ToString();
            if (t.FullName != null && t.FullName.StartsWith("Il2CppSystem.Nullable"))
            {
                PropertyInfo has = t.GetProperty("HasValue");
                if (has != null && !(bool)has.GetValue(v)) return null;
                PropertyInfo val = t.GetProperty("Value");
                if (val != null) return Value(val.GetValue(v));
            }
            return Complex.Instance;
        }

        private static object Num(double d) => double.IsNaN(d) || double.IsInfinity(d) ? d.ToString(CultureInfo.InvariantCulture) : (object)d;

        /// <summary>BigDouble as "mantissa e exponent" text, e.g. "1.234e5678". Consumers parse it.</summary>
        public static string Big(BigDouble b)
        {
            double m = b.Mantissa, e = b.Exponent;
            if (double.IsNaN(m) || double.IsInfinity(m)) return m.ToString(CultureInfo.InvariantCulture);
            if (m == 0) return "0";
            return m.ToString("0.####", CultureInfo.InvariantCulture) + "e" + e.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    internal static class Json
    {
        public static string Write(object o)
        {
            var sb = new StringBuilder();
            W(sb, o);
            return sb.ToString();
        }

        private static void W(StringBuilder sb, object o)
        {
            switch (o)
            {
                case null: sb.Append("null"); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case string s: Str(sb, s); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case int _: case long _: case short _: case byte _: case uint _: case ulong _:
                    sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture)); return;
                case System.Collections.IDictionary dict:
                    sb.Append('{');
                    bool first = true;
                    foreach (System.Collections.DictionaryEntry kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Str(sb, kv.Key.ToString());
                        sb.Append(':');
                        W(sb, kv.Value);
                    }
                    sb.Append('}');
                    return;
                case System.Collections.IEnumerable list:
                    sb.Append('[');
                    bool f1 = true;
                    foreach (object x in list)
                    {
                        if (!f1) sb.Append(',');
                        f1 = false;
                        W(sb, x);
                    }
                    sb.Append(']');
                    return;
                default: Str(sb, o.ToString()); return;
            }
        }

        private static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
