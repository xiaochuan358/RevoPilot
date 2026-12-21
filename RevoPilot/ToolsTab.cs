using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RevoPilot;

/// <summary>"游戏工具" tab: buttons for the plugin's own actions (Unity candidates, Time Flux, daily reward, save).</summary>
internal sealed partial class ToolsTab : TabPage
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["Aries"]="白羊座", ["Taurus"]="金牛座", ["Gemini"]="双子座", ["Cancer"]="巨蟹座", ["Leo"]="狮子座", ["Virgo"]="处女座",
        ["Libra"]="天秤座", ["Scorpio"]="天蝎座", ["Sagittarius"]="射手座", ["Capricorn"]="摩羯座", ["Aquarius"]="水瓶座", ["Pisces"]="双鱼座",
        ["Fire"]="火", ["Earth"]="土", ["Wind"]="风", ["Water"]="水",
        ["Garbage"]="垃圾", ["Common"]="普通", ["Uncommon"]="优秀", ["Rare"]="稀有", ["Epic"]="史诗", ["Legendary"]="传说",
        ["Mythic"]="神话", ["Godly"]="神级", ["Divine"]="神圣", ["Immortal"]="不朽",
        ["Ethereal"]="空灵", ["Amazing"]="惊世", ["Prime"]="至高", ["Rainbow"]="彩虹", ["Galactic"]="银河", ["Ultima"]="终极",
        ["Sun"]="太阳", ["Mercury"]="水星", ["Venus"]="金星", ["Moon"]="月亮", ["Mars"]="火星", ["Jupiter"]="木星", ["Saturn"]="土星",
        ["Uranus"]="天王星", ["Neptune"]="海王星", ["Pluto"]="冥王星", ["Chiron"]="凯龙星", ["Fortune"]="福点",
        ["CommonExponent"]="普通指数", ["MultsGain"]="倍率增益", ["PromPower"]="晋升强度", ["AscensionPower"]="飞升强度", ["LapsSpeed"]="圈速",
        ["SlowdownPower"]="减速强度", ["IPGain"]="IP 获取", ["InfinityGain"]="无限获取", ["GenExponent"]="生成器指数", ["EternityGain"]="永恒获取",
        ["EPGain"]="EP 获取", ["LabMultPower"]="实验室倍率", ["SupernovaReq"]="超新星需求降低", ["DPGain"]="DP 获取", ["LuckAdd"]="幸运",
        ["FreeLabLevels"]="免费实验室等级", ["StarBase"]="星星基础值", ["StardustExponent"]="星尘指数",
        ["MultPerBoughtGen"]="每次购买生成器的倍率", ["DTPCost"]="DTP 成本降低", ["CenterDTUEff"]="膨胀树中心升级效果",
        ["ZodiacQualityMult"]="星座品质", ["GameSpeed"]="游戏速度", ["Ach29Reward"]="成就 29 奖励",
    };
    internal static string Zh(string s) => s != null && Names.TryGetValue(s, out string v) ? v : s ?? "";

    private readonly Bridge _bridge;
    private readonly Action<string> _log;
    private readonly TextBox _info = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 9.5f) };
    private readonly NumericUpDown _hours = new() { Minimum = 1, Maximum = 1000, Value = 1, Width = 70, Margin = new Padding(3, 6, 3, 3) };
    private readonly NumericUpDown _souls = new() { Maximum = int.MaxValue, ThousandsSeparator = true, Width = 140 };
    private readonly Label _balance = new() { Text = "游戏余额未知", AutoSize = true, Padding = new Padding(4, 4, 0, 0) };
    private int? _lastBalance;
    private readonly List<Button> _buttons = new();
    private bool _busy;

    public ToolsTab(Bridge bridge, Action<string> log) : base("游戏工具")
    {
        _bridge = bridge; _log = log;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(4) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        root.Controls.Add(bar, 0, 0);
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        row.Controls.Add(new Label { Text = "灵魂（本地试算）", AutoSize = true, Padding = new Padding(0, 4, 0, 0) });
        row.Controls.Add(_souls);
        row.Controls.Add(_balance);
        row.Controls.Add(new Label { Text = "刷新后还原，不写入游戏", AutoSize = true, Padding = new Padding(8, 4, 0, 0) });
        _souls.ValueChanged += (_, _) => UpdateBalance();
        root.Controls.Add(row, 0, 1);
        root.Controls.Add(_info, 0, 2);

        Add(bar, "刷新", () => Task.CompletedTask);
        Add(bar, "重新生成星座候选", Reroll);
        Add(bar, "定制星座候选", EditFire);
        bar.Controls.Add(new Label { Text = "时间流量", AutoSize = true, Padding = new Padding(8, 9, 0, 0) });
        bar.Controls.Add(_hours);
        bar.Controls.Add(new Label { Text = "小时", AutoSize = true, Padding = new Padding(0, 9, 0, 0) });
        Add(bar, "增加", async () =>
        {
            JsonElement r = await Do("addtf", "&n=" + ((double)_hours.Value * 3600).ToString(CultureInfo.InvariantCulture));
            _log($"时间流量：{Big.Num(r.At("result.before")):N0} → {Big.Num(r.At("result.after")):N0} 秒");
        });
        Add(bar, "升级流量容量", () => Upgrade("capacity", "capacityCost", "容量"));
        Add(bar, "升级流量获取", () => Upgrade("gain", "gainCost", "获取"));
        Add(bar, "领每日奖励", async () =>
        {
            JsonElement i = await Info();
            if (!i.Bool("dailyPending")) { _log($"每日奖励还不能领，约 {Big.Num(i.At("dailyNextHours")):0.#} 小时后可领"); return; }
            await Do("dailyreward"); _log("已请求领取每日奖励");
        });
        Add(bar, "立即存档", async () => { await Do("save"); _log("已请求游戏存档"); });
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated) _ = Run(() => Task.CompletedTask);
    }

    private void Add(Control bar, string text, Func<Task> act)
    {
        var b = new Button { Text = text, AutoSize = true, Height = 32 };
        b.Click += async (_, _) => await Run(act);
        _buttons.Add(b);
        bar.Controls.Add(b);
    }

    private async Task Run(Func<Task> act)
    {
        if (_busy) return;
        _busy = true;
        foreach (Button b in _buttons) b.Enabled = false;
        try
        {
            await act();
            JsonElement info = await Info();
            if (IsDisposed) return;
            _info.Text = Render(info);
            _lastBalance = ReadSouls(info);
            if (_lastBalance.HasValue) _souls.Value = _lastBalance.Value;
            UpdateBalance();
        }
        catch (HttpRequestException ex) { _log("游戏工具失败：" + (ex.StatusCode == null ? "未连接游戏" : "游戏拒绝了这次操作")); }
        catch (Exception ex) { _log("游戏工具失败：" + ex.Message); }
        finally { _busy = false; if (!IsDisposed) foreach (Button b in _buttons) b.Enabled = true; }
    }

    internal static int? ReadSouls(JsonElement info)
    {
        var value = info.At("souls");
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n >= 0 ? n : null;
    }

    private void UpdateBalance() => _balance.Text = BalanceText(_lastBalance, (int)_souls.Value);

    internal static string BalanceText(int? balance, int target) => balance is int n
        ? $"上次读取 {n:N0}" + (target > n ? $"　还差 {target - n:N0}" : target < n ? $"　超出 {n - target:N0}" : "")
        : "游戏余额未知";

    private Task<JsonElement> Do(string name, string extra = "") => _bridge.Action(name, extra);
    private async Task<JsonElement> Info() => (await Do("info")).At("result");

    private async Task Reroll()
    {
        JsonElement i = await Info();
        if (MessageBox.Show(this, "会换掉现在这四个候选，换掉后找不回来：\r\n\r\n" + Candidates(i) + "\r\n不花灵魂，不影响本轮进度。继续吗？",
                "重新生成星座候选", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        await Do("rerollzodiacs");
        _log("星座候选已重新生成：" + string.Join("、", (await Info()).At("nextZodiacs").EnumerateArray().Select(z => Zh(z.At("rarity").GetString()) + Zh(z.At("sign").GetString()))));
    }

    private async Task Upgrade(string what, string costKey, string label)
    {
        JsonElement i = await Info();
        double cost = Big.Num(i.At(costKey)), have = Big.Num(i.At("timeFlux"));
        if (have < cost) { _log($"时间流量不够：升级{label}要 {cost:N0} 秒，现有 {have:N0} 秒"); return; }
        await Do("buytf", "&what=" + what);
        _log($"时间流量{label} +1 级，花费 {cost:N0} 秒");
    }

    private static string StatValue(JsonElement p)
    {
        double v = Big.Num(p);
        return double.IsFinite(v) && Math.Abs(v)<1e8 ? v.ToString("0.####") : Big.Show(p);
    }
    private static string ZodiacTitle(JsonElement z) =>
        $"{Zh(z.At("sign").GetString())}（{Zh(z.At("element").GetString())}，{Zh(z.At("rarity").GetString())}，{Big.Num(z.At("level")):0} 级）";
    private static string StatSymbol(string name) => name switch {
        "LuckAdd" or "SlowdownPower" or "FreeLabLevels" => "+",
        "SupernovaReq" or "DTPCost" => "^^",
        "IPGain" or "EPGain" or "DPGain" => "^",
        _ => "×"
    };
    private static IEnumerable<string> StatLines(JsonElement z) =>
        z.At("stats").EnumerateObject().Select(p => $"{Zh(p.Name)} {StatSymbol(p.Name)}{StatValue(p.Value)}");
    private static string Zodiac(JsonElement z) => ZodiacTitle(z)+"  "+string.Join("，",StatLines(z));
    internal static string ZodiacDetails(JsonElement z)
    {
        var stats=StatLines(z).ToArray();
        return ZodiacTitle(z)+$"　共 {stats.Length} 条"+string.Concat(stats.Select((s,i)=>$"\r\n  {i+1}. {s}"));
    }

    internal static string Candidates(JsonElement i)
    {
        var sb = new StringBuilder();
        foreach (JsonElement z in i.At("nextZodiacs").EnumerateArray())
            if (z.ValueKind == JsonValueKind.Object) sb.AppendLine("  " + Zodiac(z));
        return sb.ToString();
    }

    internal static string Render(JsonElement i)
    {
        var sb = new StringBuilder();
        sb.AppendLine("下次统一的星座候选").Append(Candidates(i)).AppendLine();
        sb.AppendLine("已解锁的行星位");
        foreach (JsonElement p in i.At("planets").EnumerateArray())
            if (p.Bool("unlocked")) sb.AppendLine($"  {Zh(p.At("planet").GetString())}：" + (p.At("zodiac").ValueKind == JsonValueKind.Object ? Zodiac(p.At("zodiac")) : "空"));
        sb.AppendLine();
        sb.AppendLine($"时间流量  {Big.Num(i.At("timeFlux")):N0} 秒    升级费用：容量 {Big.Num(i.At("capacityCost")):N0}，获取 {Big.Num(i.At("gainCost")):N0}");
        sb.AppendLine(i.Bool("dailyPending") ? "每日奖励  现在可领" : $"每日奖励  约 {Big.Num(i.At("dailyNextHours")):0.#} 小时后可领");
        return sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
    }
}
