using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RevoPilot;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--apply-automation")
        {
            // Apply the game-automation profile once and write what changed (for checking).
            var lines = new List<string>();
            var bridge = new Bridge();
            JsonElement st = bridge.Get("state").GetAwaiter().GetResult();
            AutoProfile.Apply(bridge, st, PilotSettings.Load(), lines.Add).GetAwaiter().GetResult();
            if (lines.Count == 0) lines.Add("（全部已符合，没有改动）");
            File.WriteAllLines(args.Length > 1 ? args[1] : "automation.txt", lines);
            return;
        }
        if (args.Length > 0 && args[0] == "--plan")
        {
            // Print the planned build for every mode and DTP count (for checking the rules).
            var sb = new StringBuilder();
            foreach (DtpPlanner.Mode m in Enum.GetValues<DtpPlanner.Mode>())
                foreach (int n in new[] { 1, 2, 3, 5, 9, 13, 15, 16, 17, 20, 21, 25, 30, 35, 39, 40, 45, 50, 65 })
                {
                    int[] lv = DtpPlanner.Plan(m, n);
                    sb.AppendLine($"{m,-6}{n,3}  {DtpPlanner.Format(lv)}  total={DtpPlanner.Total(lv)}");
                }
            File.WriteAllText(args.Length > 1 ? args[1] : "plan.txt", sb.ToString());
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(args.Contains("--start")));
    }
}

public sealed class MainForm : Form
{
    private const int HkToggle = 1, HkStopAll = 2;
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Bridge _bridge = new();
    private readonly PilotSettings _s = PilotSettings.Load();
    private readonly Pilot _pilot;
    private readonly SmartSpeed _smart;
    private readonly System.Windows.Forms.Timer _speedTimer = new() { Interval = 400 };
    private readonly Label _speedStatus = new() { AutoSize=true, ForeColor=Color.Teal, Margin=new Padding(3,2,3,5) };
    private bool _closing, _readyToClose, _unityBusy;
    private readonly Button _smartButton=new(){ Text="启动智能变速",AutoSize=true,Height=32 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private bool _busy;

    private readonly Label _lblConn = new() { AutoSize = true, Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold) };
    private readonly TextBox _txtInfo = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f), Dock = DockStyle.Fill };
    private readonly NumericUpDown _numSpeed = new() { Minimum = 1, Maximum = SpeedGovernor.Max, DecimalPlaces = 0, ThousandsSeparator=true, Increment=100, Width = 88 };
    private readonly Button _btnPilot = new() { Text = "开始巡航", Width = 110, Height = 32 };
    private readonly ListBox _log = new() { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 9), HorizontalScrollbar = true };
    private readonly ComboBox _cmbMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };

    public MainForm(bool autoStart = false)
    {
        Text = "RevoPilot · 智能变速与永恒巡航";
        Font = new Font("Microsoft YaHei UI", 9);
        Width = 820; Height = 820; MinimumSize = new Size(640, 480);
        StartPosition = FormStartPosition.CenterScreen;
        _pilot = new Pilot(_bridge, _s, Log);
        _smart=new SmartSpeed(new Bridge(),Log);
        _pilot.RestoreSpeed = async () => {
            _unityBusy=true;
            return await _smart.Stop();
        };
        _pilot.Stopped += () => {
            _unityBusy=false;
            UpdatePilotButton();
            if(_smart.Active || _smart.ResetPending) _=RestoreOne();
        };

        // Fixed header: connection, pilot toggle, speed. Everything else lives in tabs so nothing is cut off.
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8, 6, 8, 8) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        root.Controls.Add(_lblConn, 0, 0);

        var head = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 4, 0, 4) };
        _btnPilot.Click += (_, _) => TogglePilot();
        head.Controls.Add(_btnPilot);
        _numSpeed.Value = Math.Clamp(_s.SmartCeiling,1,SpeedGovernor.Max);
        var btnOne = new Button { Text = "恢复 1×", AutoSize = true, Height = 32 };
        _smartButton.Click += async (_,_)=>await StartSmart();
        btnOne.Click += async (_, _) => await RestoreOne();
        head.Controls.Add(new Label { Text = "倍率上限", AutoSize = true, Padding = new Padding(10, 9, 2, 0) });
        _numSpeed.Margin = new Padding(3, 6, 3, 3);
        head.Controls.Add(_numSpeed);
        head.Controls.Add(new Label { Text = "倍", AutoSize = true, Padding = new Padding(0, 9, 4, 0) });
        head.Controls.Add(_smartButton);
        head.Controls.Add(btnOne);
        head.Controls.Add(Check("随巡航启停",()=>_s.SmartOnCruise,v=>_s.SmartOnCruise=v));
        root.Controls.Add(head, 0, 1);
        root.Controls.Add(_speedStatus,0,2);
        UpdateSpeedLabel();

        var tabs = new TabControl { Dock = DockStyle.Fill };
        root.Controls.Add(tabs, 0, 3);

        // Tab 1: overview (info on top, log below, draggable splitter)
        var tabInfo = new TabPage("概况");
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6 };
        _txtInfo.Dock = DockStyle.Fill;
        split.Panel1.Controls.Add(_txtInfo);
        split.Panel2.Controls.Add(_log);
        tabInfo.Controls.Add(split);
        tabs.TabPages.Add(tabInfo);
        tabInfo.Layout += (_, _) => { if (split.Height > 300 && split.SplitterDistance != 210) try { split.SplitterDistance = 210; } catch { } };

        // Tab 2: strategy (scrollable)
        var tabStrat = new TabPage("巡航策略") { AutoScroll = true };
        var strat = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(6, 6) };
        tabStrat.Controls.Add(strat);
        tabs.TabPages.Add(tabStrat);
        Label Head(string t) => new() { Text = t, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 10, 0, 2) };

        strat.Controls.Add(Head("智能变速"));
        strat.Controls.Add(new Label {AutoSize=true,Text="从 1× 试速，连续达到 50 FPS 后提速。低于 30 FPS 降速，低于 15 FPS 紧急降速。"});
        strat.Controls.Add(new Label {AutoSize=true,Text="Ctrl+Alt+F8 切换巡航，Ctrl+Alt+F9 全停并恢复 1×。高倍率可能触发存档标记。",ForeColor=Color.DimGray});
        strat.Controls.Add(Head("极速统一"));
        strat.Controls.Add(Check("启用极速策略（需开启自动化托管和阶段切换）", () => _s.FastUnity, v => { _s.FastUnity=v; _pilot.RefreshStrategy(); }));
        strat.Controls.Add(Num("DP 模式每批最多分配的树点（1–8）",1,8,()=>_s.DtpGroup,v=>_s.DtpGroup=(int)v));
        strat.Controls.Add(new Label {AutoSize=true, ForeColor=Color.DimGray, Text="遇到超新星节点、冲刺门槛或攒点停滞时提前分配。换树会重置本轮 DP 和膨胀最高分。"});
        strat.Controls.Add(Head("基础"));
        strat.Controls.Add(Check("游戏没有自动购买时帮忙购买/升阶", () => _s.BuyWhenNoAuto, v => _s.BuyWhenNoAuto = v));
        strat.Controls.Add(Check("托管游戏自带的自动化", () => _s.ManageGameAutomation, v => { _s.ManageGameAutomation = v; _pilot.RefreshStrategy(); }));
        strat.Controls.Add(Check("按阶段切换攻略（需托管自动化） · 自动判断短局、长局、星星和被动 IP", () => _s.Adaptive, v => { _s.Adaptive=v; _pilot.RefreshStrategy(); }));
        strat.Controls.Add(new Label { AutoSize=true, ForeColor=Color.DimGray, Text="长局按升级目标结算，挑战中暂停常规结算。停止巡航后，游戏内设置会保留。" });
        strat.Controls.Add(Num("冲 DTP 目标（达到前不把 DP 花在 DU7 上）", 0, 65, () => _s.DtpTarget, v => _s.DtpTarget = (int)v));
        strat.Controls.Add(Check("自动冲超新星（极速按里程碑触发，常规按新点数触发）", () => _s.NovaPush, v => _s.NovaPush = v));
        strat.Controls.Add(Num("  常规或手动超新星目标下限", 1, 1000, () => _s.NovaTargetSn, v => _s.NovaTargetSn = (int)v));
        strat.Controls.Add(Num("  下一级预计超过（游戏秒）就停", 10000, 1000000000, () => _s.NovaMaxEtaSeconds, v => _s.NovaMaxEtaSeconds = v));
        strat.Controls.Add(Num("  超新星停滞判定（游戏秒）", 10000, 100000000, () => _s.NovaStallSeconds, v => _s.NovaStallSeconds = v));
        strat.Controls.Add(Num("  超新星停滞阈值（分数指数涨幅 %）", 0.01m, 50, () => _s.NovaStallPercent, v => _s.NovaStallPercent = v, 2));
        var btnNova = new Button { Text = "立即冲一轮超新星", AutoSize = true };
        btnNova.Click += (_, _) => { _pilot.RequestNova(); Log("已请求冲超新星：巡航运行时下一秒开始。"); };
        strat.Controls.Add(btnNova);
        var btnRelease = new Button { Text = "恢复自动膨胀（取消手动锁定）", AutoSize = true };
        btnRelease.Click += (_, _) => _pilot.ReleaseManual();
        strat.Controls.Add(btnRelease);
        strat.Controls.Add(Num("  手动进出膨胀后，停手多少秒自动接管（0 = 只能点按钮）", 0, 3600, () => _s.ManualResumeSeconds, v => _s.ManualResumeSeconds = (int)v));
        strat.Controls.Add(Check("Eternity 峰值收割（膨胀外由巡航自己做 Eternity）", () => _s.EternityPeak, v => _s.EternityPeak = v));
        strat.Controls.Add(Check("Infinity 峰值收割（仅关闭阶段策略和游戏自动无限时）", () => _s.InfinityPeak, v => _s.InfinityPeak = v));

        strat.Controls.Add(Head("膨胀"));
        strat.Controls.Add(Check("按 DTP 进度动态调整退出膨胀的阈值（关闭时使用固定值）",()=>_s.DynamicDilation,v=>_s.DynamicDilation=v));
        strat.Controls.Add(Num("  自动接管后暂缓换树和冲超新星（现实秒）",0,300,()=>_s.ResumeTreeDelay,v=>_s.ResumeTreeDelay=(int)v));
        strat.Controls.Add(Check("膨胀循环：分数停滞就退出，膨胀外刷 EP，EP 涨不动再回膨胀", () => _s.DilationLoop, v => _s.DilationLoop = v));
        strat.Controls.Add(Num("  每隔几秒看一次进步（现实秒，极速策略用，0 = 关闭）", 0, 60, () => _s.DilationCheckSeconds, v => _s.DilationCheckSeconds = v, 1));
        strat.Controls.Add(Num("  每次进步低于多少就退出膨胀（指数涨幅 %）", 0.01m, 10, () => _s.DilationCheckPercent, v => _s.DilationCheckPercent = v, 2));
        strat.Controls.Add(Num("  停滞判定（游戏秒）", 30, 1000000000, () => _s.StallSeconds, v => _s.StallSeconds = v));
        strat.Controls.Add(Num("  停滞阈值（指数涨幅 %）", 0.001m, 10, () => _s.StallPercent, v => _s.StallPercent = v, 3));
        strat.Controls.Add(Check("  在膨胀里关掉自动 Eternity（攻略建议）", () => _s.AutoEternityOffInDilation, v => _s.AutoEternityOffInDilation = v));
        strat.Controls.Add(Check("膨胀升级：按攻略比例自动买（单级花费不超过下个 DTP 的 6.5%）", () => _s.AutoDilationUpgrades, v => _s.AutoDilationUpgrades = v));

        strat.Controls.Add(Head("膨胀树"));
        strat.Controls.Add(Check("DP 够了自动买 DTP", () => _s.BuyDtp, v => _s.BuyDtp = v));
        strat.Controls.Add(Check("膨胀树科学加点（DTP 变化时按攻略模板重配）", () => _s.ScienceTree, v => _s.ScienceTree = v));
        var autoTree=Check("极速自动切树（冲 DTP 时用 DP，超新星结束后恢复，超过目标用下方模式）",()=>_s.AutoTreeMode,v=>_s.AutoTreeMode=v);
        strat.Controls.Add(autoTree);
        foreach (var kv in DtpPlanner.ModeNames) _cmbMode.Items.Add(kv.Value);
        _cmbMode.SelectedIndex = (int)_s.TreeMode;
        _cmbMode.SelectedIndexChanged += (_, _) => { _s.TreeMode = (DtpPlanner.Mode)_cmbMode.SelectedIndex; autoTree.Checked=false; _s.Save(); ShowPlan(); };
        var modeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        modeRow.Controls.Add(new Label { Text = "  加点模式", AutoSize = true, Padding = new Padding(0, 6, 4, 0) });
        modeRow.Controls.Add(_cmbMode);
        var btnPlan = new Button { Text = "立即应用加点", AutoSize = true };
        btnPlan.Click += async (_, _) => await ApplyPlanNow();
        modeRow.Controls.Add(btnPlan);
        strat.Controls.Add(modeRow);
        strat.Controls.Add(Check("  先做一次成就 140 加点（全节点 1 级）", () => _s.DoAchievement140 && !_s.Achievement140Done, v => _s.DoAchievement140 = v));

        strat.Controls.Add(Head("实验室 / 超新星"));
        strat.Controls.Add(Check("实验室：新 RP 按攻略分配（16 DTP 起全进 #6）", () => _s.LabAllocateRP, v => _s.LabAllocateRP = v));
        strat.Controls.Add(Check("实验室：EP 够了就买实验室升级（离 Unity 近时停）", () => _s.LabBuyWithEP, v => _s.LabBuyWithEP = v));
        strat.Controls.Add(Check("超新星：达到要求立刻触发（攻略：越早越好；只在膨胀外）", () => _s.AutoSupernova, v => _s.AutoSupernova = v));

        strat.Controls.Add(Head("Unity"));
        strat.Controls.Add(Check("ET3 辅助晋升（仅手动开启且未完成的简单试炼 3）",()=>_s.AssistEt3,v=>_s.AssistEt3=v));
        strat.Controls.Add(Check("冲统一时优先买 DU7，极速模式每批最多 10 级", () => _s.UnityRushDu7, v => _s.UnityRushDu7 = v));
        strat.Controls.Add(Check("自动统一并选星座（优先于下方的手动停止选项）", () => _s.AutoUnite, v => _s.AutoUnite = v));
        strat.Controls.Add(Check("自动统一时按阶段、词条和强度选星座（需 RevoBridge 0.3.1）", () => _s.SmartZodiac, v => _s.SmartZodiac=v));
        strat.Controls.Add(Check("Unity 后自动买动物、打 Infinity 挑战和 Eternity 挑战", () => _s.AutoChallenges, v => _s.AutoChallenges = v));
        strat.Controls.Add(Check("结合 RP 和实战进度提前尝试永恒挑战（保留失败冷却）",()=>_s.FlexibleChallenges,v=>_s.FlexibleChallenges=v));
        strat.Controls.Add(Check("20 只后按 AP 成本、收益和解锁情况调整购买顺序",()=>_s.ValueAnimals,v=>_s.ValueAnimals=v));
        strat.Controls.Add(Check("打破永恒后优先冲 AP 和实验室（需阶段切换、自动挑战和永恒峰值结算）", () => _s.PostBreakPush, v => { _s.PostBreakPush=v; _pilot.RefreshStrategy(); }));
        strat.Controls.Add(Check("满 81 只后继续买 AP（需开启自动挑战，每种资源每 30 秒最多 1%）", () => _s.LateApEnabled, v => _s.LateApEnabled = v));
        strat.Controls.Add(Check("达到 32 Σ 后若仍未打破永恒，自动刷新里程碑（最多 3 次）", () => _s.MilestoneRepair, v => _s.MilestoneRepair = v));
        strat.Controls.Add(Check("EP 到 1.08e2466 时停下（不自动时手动 Unity）", () => _s.StopAtUnity, v => _s.StopAtUnity = v));

        // Tab 3: manual actions
        var tabManual = new TabPage("手动操作") { AutoScroll = true };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        foreach (var (text, act, extra) in new[] { ("Infinity", "infinity", ""), ("Eternity", "eternity", ""), ("进入膨胀", "dilation", "&on=1"), ("退出膨胀", "dilation", "&on=0"), ("买 DTP", "buydtp", "") })
        {
            var b = new Button { Text = text, AutoSize = true, Height = 34 };
            b.Click += async (_, _) => { try { await _bridge.Action(act, extra); Log("手动：" + text); } catch (Exception ex) { Log("失败：" + ex.Message); } };
            bar.Controls.Add(b);
        }
        var btnLab = new Button { Text = "实验室按攻略重分配", AutoSize = true, Height = 34 };
        btnLab.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "会把实验室 RP 全部洗掉：#1–#4 放回原等级，其余按攻略分配（16 DTP 起全部进 #6）。确定？", "实验室重分配",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try { await _pilot.LabReallocate(_lastDtp); } catch (Exception ex) { Log("重分配失败：" + ex.Message); }
        };
        bar.Controls.Add(btnLab);
        tabManual.Controls.Add(bar);
        tabs.TabPages.Add(tabManual);
        tabs.TabPages.Add(new ToolsTab(_bridge, Log));

        _timer.Tick += async (_, _) => await Poll();
        _speedTimer.Tick += async (_,_) => {
            await _smart.Sample();
            if(!_closing) UpdateSpeedLabel();
        };
        Shown += (_, _) =>
        {
            RegisterHotKey(Handle, HkToggle, 0x0001 | 0x0002, (uint)Keys.F8);
            RegisterHotKey(Handle, HkStopAll, 0x0001 | 0x0002, (uint)Keys.F9);
            _timer.Start();
            _speedTimer.Start();
            Log("智能调速待命，倍率输入框仅设置上限。Ctrl+Alt+F9 全停并恢复 1×。");
            if (autoStart)
            {
                if (!_pilot.Running) TogglePilot();
            }
        };
        FormClosing += async (_, e) =>
        {
            if(_readyToClose)return;
            e.Cancel=true;
            if(_closing)return;
            _closing=true;
            Enabled=false;
            _pilot.Running=false;
            _timer.Stop();
            _speedTimer.Stop();
            _s.SmartCeiling=(int)_numSpeed.Value;
            try {_s.Save();} catch(Exception ex){Log(ex.Message);}
            UnregisterHotKey(Handle, HkToggle); UnregisterHotKey(Handle, HkStopAll);
            await _smart.Stop();
            _readyToClose=true;
            BeginInvoke(Close);
        };
        UpdatePilotButton();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312)
        {
            if (m.WParam.ToInt32() == HkToggle) TogglePilot();
            else if (m.WParam.ToInt32() == HkStopAll) { _pilot.Running = false; _unityBusy=false; UpdatePilotButton(); _ = RestoreOne(); Log("快捷键：全部停止，已请求 1×"); }
        }
        base.WndProc(ref m);
    }

    private CheckBox Check(string text, Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox { Text = text, AutoSize = true, Checked = get() };
        c.CheckedChanged += (_, _) => { set(c.Checked); _s.Save(); };
        return c;
    }

    private Control Num(string text, decimal min, decimal max, Func<double> get, Action<double> set, int decimals = 0)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var n = new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Width = 90, Value = Math.Clamp((decimal)get(), min, max), Increment = decimals > 0 ? 0.01m : max<=100 ? 1 : 10 };
        n.ValueChanged += (_, _) => { set((double)n.Value); _s.Save(); };
        row.Controls.Add(new Label { Text = text, AutoSize = true, Padding = new Padding(0, 6, 4, 0), Width = 190 });
        row.Controls.Add(n);
        return row;
    }

    private void TogglePilot()
    {
        if(_closing)return;
        _pilot.Running = !_pilot.Running;
        if (_pilot.Running) {
            _pilot.Reset();
            if (_s.FastUnity && _s.Adaptive && _s.ManageGameAutomation)
                Log($"极速统一 · 最多 {_s.DtpGroup} 点一组 · {_s.DtpTarget} DTP 后优先 DU7");
            if(_s.SmartOnCruise && (!_smart.Active || _smart.Cap!=(int)_numSpeed.Value)) _=StartSmart();
        }
        else {
            _unityBusy=false;
            if(_s.SmartOnCruise && (_smart.Active || _smart.ResetPending)) _=RestoreOne();
        }
        Log(_pilot.Running ? "巡航开始" : "巡航停止");
        UpdatePilotButton();
    }

    private void UpdatePilotButton()
    {
        _btnPilot.Text = _pilot.Running ? "停止巡航" : "开始巡航";
        _btnPilot.BackColor = _pilot.Running ? Color.FromArgb(255, 220, 200) : SystemColors.Control;
    }

    private void UpdateSpeedLabel()
    {
        _smartButton.Text=_smart.Active?"更新上限":"启动智能变速";
        _smartButton.Enabled=!_smart.ResetPending && !_unityBusy;
        _speedStatus.Text=_smart.Summary + (_smart.Active ? $"    稳定参考 {_smart.Stable:N0}×" : "    从 1× 试速，Ctrl+Alt+F9 全停");
    }
    private async Task StartSmart()
    {
        if(_closing || _unityBusy)return;
        _s.SmartCeiling=(int)_numSpeed.Value;
        try {_s.Save();} catch(Exception ex){Log("无法保存倍率上限："+ex.Message);}
        await _smart.Start(_s.SmartCeiling);
        if(!_closing) UpdateSpeedLabel();
    }
    private async Task RestoreOne()
    {
        await _smart.Stop();
        if(!_closing) UpdateSpeedLabel();
    }

    private async Task ApplyPlanNow()
    {
        try
        {
            JsonElement tree = await _bridge.Get("tree");
            int dtp = (int)Big.Num(tree.At("dtpBought"));
            string build = DtpPlanner.Format(DtpPlanner.Plan(_s.TreeMode, dtp));
            JsonElement r = await _bridge.LoadTree(build);
            Log($"手动加点：{r.At("before").GetString()} → {r.At("after").GetString()}");
        }
        catch (Exception ex) { Log("加点失败：" + ex.Message); }
    }

    private string _lastTree = "";
    private int _lastDtp;
    private void ShowPlan()
    {
        if (_lastTree.Length == 0) return;
        Log($"[{DtpPlanner.ModeNames[_s.TreeMode]}] {_lastDtp} DTP 推荐：{DtpPlanner.Format(DtpPlanner.Plan(_s.TreeMode, _lastDtp))}");
    }

    private async Task Poll()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            JsonElement st = await _bridge.Get("state");
            JsonElement tree = st.Bool("eternity.dilationTreeUnlocked") ? await _bridge.Get("tree") : default;
            _lblConn.Text = "● 已连接游戏" + (st.Bool("ban.flagged") ? $"     存档标记：{st.At("ban.reason").GetString()}" : "") + Environment.NewLine + _pilot.Status;
            _lblConn.ForeColor = Color.ForestGreen;
            RenderInfo(st, tree);
            await _pilot.Tick(st);
        }
        catch (HttpRequestException)
        {
            _lblConn.Text = "○ 未连接：请启动游戏（需装 BepInEx + RevoBridge）";
            _lblConn.ForeColor = Color.Firebrick;
        }
        catch (Exception ex) { Log("出错：" + ex.Message); }
        finally { _busy = false; }
    }

    private void RenderInfo(JsonElement st, JsonElement tree)
    {
        var sb = new StringBuilder();
        double lgEP = Big.Lg(st.At("eternity.EP"));
        sb.AppendLine($"分数 {Big.Show(st.At("revolution.score"))}    速度 {st.At("speed.effective")}×");
        sb.AppendLine($"IP {Big.Show(st.At("infinity.IP"))}   待领 {Big.Show(st.At("infinity.pendingIP"))}   Infinity 次数 {Big.Show(st.At("infinity.infs"))}");
        sb.AppendLine($"EP {Big.Show(st.At("eternity.EP"))}   待领 {Big.Show(st.At("eternity.pendingEP"))}   Σ {Big.Show(st.At("eternity.eters"))}");
        sb.AppendLine(Pilot.ProgressInfo(st));
        sb.AppendLine($"简单试炼　{EasyTrial.Label(st)}　{(_s.AssistEt3 ? "辅助已开" : "辅助已关")}");
        if (_pilot.TreeDelayLeft>0) sb.AppendLine($"接管保护中，{_pilot.TreeDelayLeft} 秒后允许自动换树和冲超新星。");
        sb.AppendLine($"膨胀 {(st.Bool("eternity.inDilation") ? "进行中" : "未进入")}   本轮最高 {Big.Show(st.At("eternity.dilationMaxScoreCurrent"))}   历史最高 {Big.Show(st.At("eternity.dilationMaxScore"))}");
        var du = st.At("eternity.dilationUpgrades");
        if (du.ValueKind == JsonValueKind.Array) sb.AppendLine("膨胀升级 " + string.Join(" ", du.EnumerateArray().Select((x, i) => $"{i + 1}:{Big.Num(x):0}")) + $"   超新星要求 {Big.Show(st.At("eternity.supernovaReq"))}");
        sb.AppendLine($"DP {Big.Show(st.At("eternity.DP"))}   DP/秒 {Big.Show(st.At("eternity.DPIncome"))}   动物 {st.At("eternity.animals")}   超新星 {st.At("eternity.supernova")}");
        if (tree.ValueKind == JsonValueKind.Object)
        {
            _lastTree = tree.At("build").GetString() ?? "";
            _lastDtp = (int)Big.Num(tree.At("dtpBought"));
            var mode=_pilot.TreeModeAt(_lastDtp);
            if(_s.Adaptive && _s.FastUnity && _s.ManageGameAutomation && mode==DtpPlanner.Mode.DP)
            {
                int used=(int)Big.Num(tree.At("used"));
                sb.AppendLine($"膨胀树已用 {used}/{_lastDtp} 点    分组目标 {Sprint.Next(used,_s.DtpTarget,_s.DtpGroup)}    DU7 门槛 {_s.DtpTarget}");
            }
            double need = Big.Lg(tree.At("nextDtpCost")) - Big.Lg(tree.At("DP"));
            sb.AppendLine($"DTP {_lastDtp}   下一个要 {Big.Show(tree.At("nextDtpCost"))} DP（还差 {Math.Max(0, need):0.#} 个数量级）");
            sb.AppendLine($"当前树 {_lastTree}");
            sb.AppendLine($"巡航推荐树 {DtpPlanner.Format(DtpPlanner.Plan(mode, _lastDtp))}  [{DtpPlanner.ModeNames[mode]}]");
        }
        sb.Append($"Unity 进度：EP 指数 {lgEP:0.0} / {Pilot.UnityLgEP:0.0}");
        string text = sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
        if (_txtInfo.Text != text) _txtInfo.Text = text;
    }

    private void Log(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(msg)); return; }
        _log.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {msg}");
        while (_log.Items.Count > 500) _log.Items.RemoveAt(_log.Items.Count - 1);
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "pilot.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}"); } catch { }
    }
}
