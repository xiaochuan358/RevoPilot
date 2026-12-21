using System.Text.Json;

namespace RevoPilot;

internal sealed partial class ToolsTab
{
    internal static readonly string[] ZodiacSigns = {
        "Aries","Sagittarius","Leo","Aquarius","Gemini","Libra",
        "Taurus","Virgo","Capricorn","Cancer","Scorpio","Pisces"
    };
    private static readonly string[] Elements = {"火","风","土","水"};
    internal static readonly string[] Rarities = {
        "Garbage","Common","Uncommon","Rare","Epic","Legendary","Mythic","Godly",
        "Divine","Immortal","Ethereal","Amazing","Prime","Rainbow","Galactic","Ultima"
    };
    internal static int SuggestedSlot(JsonElement[] choices)
    {
        int index = Array.FindIndex(choices,z=>z.At("element").GetString()!="Fire");
        return index >= 0 ? index : 0;
    }

    internal static int RequiredStats(int rarity) => rarity>=Array.IndexOf(Rarities,"Divine") ? 4 :
        rarity>=Array.IndexOf(Rarities,"Legendary") ? 3 : 2;

    internal static string[] StatOptions(JsonElement info, string sign)
    {
        var entries=info.At("fireOptions."+sign);
        if(entries.ValueKind!=JsonValueKind.Array) return Array.Empty<string>();
        var options=entries.EnumerateArray().Where(e=>e.ValueKind==JsonValueKind.String)
            .Select(e=>e.GetString()).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
        return options.Length==4 ? options : Array.Empty<string>();
    }

    internal static bool MatchesStats(JsonElement z, string[] expected)
    {
        var stats=z.At("stats");
        if(stats.ValueKind!=JsonValueKind.Object) return false;
        var names=stats.EnumerateObject().Select(p=>p.Name).ToArray();
        return names.Length==expected.Length && names.Distinct().Count()==expected.Length &&
            names.ToHashSet().SetEquals(expected);
    }

    internal static string FirePreview(int slot, int sign, int level, int rarity, string[] selected=null)
    {
        if (slot is <0 or >3 || sign<0 || sign>=ZodiacSigns.Length || level is <1 or >9999 || rarity<0 || rarity>=Rarities.Length)
            throw new ArgumentException("请选择候选位、星座、等级和稀有度。");
        string query=$"op=preview&slot={slot}&sign={ZodiacSigns[sign]}&level={level}&rarity={Rarities[rarity]}";
        if (selected==null) return query;
        if (selected.Length!=RequiredStats(rarity) || selected.Distinct().Count()!=selected.Length)
            throw new ArgumentException($"本档需要 {RequiredStats(rarity)} 条不同属性。");
        return query+"&stats="+string.Join(",",selected.Select(Uri.EscapeDataString));
    }

    private async Task EditFire()
    {
        var info = await Info();
        if (IsDisposed) return;
        if (!info.Bool("fireEditor"))
            throw new InvalidOperationException("请保存进度并重启游戏加载 RevoBridge 0.3.4。");
        var choices = info.At("nextZodiacs").EnumerateArray().ToArray();
        if (choices.Length != 4 || choices.Any(z=>z.ValueKind!=JsonValueKind.Object))
            throw new InvalidOperationException("请等游戏生成四个候选后再试。");
        using var form = new Form {
            Text="定制下次统一的星座候选", Font=Font, StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog, ShowInTaskbar=false, MinimizeBox=false,
            MaximizeBox=false, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, Padding=new Padding(12)
        };
        var grid = new TableLayoutPanel { AutoSize=true, ColumnCount=2, Dock=DockStyle.Fill };
        form.Controls.Add(grid);
        void Row(string title,Control field)
        {
            int row=grid.RowCount++;
            grid.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left},0,row);
            grid.Controls.Add(field,1,row);
        }
        ComboBox Pick(string[] items, int index)
        {
            var box=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=340 };
            box.Items.AddRange(items); box.SelectedIndex=index; return box;
        }
        var slot=Pick(choices.Select((z,i)=> $"#{i+1}  {Zh(z.At("sign").GetString())} · {Zh(z.At("rarity").GetString())} · {Big.Num(z.At("level")):0} 级").ToArray(),SuggestedSlot(choices));
        bool full=info.Bool("allSignsEditor");
        var sign=Pick(ZodiacSigns.Take(full?12:3).Select((s,i)=>$"{Elements[i/3]}系 · {Zh(s)}").ToArray(),0);
        var rarity=Pick(Rarities.Select(r=>$"{Zh(r)}  ({r})").ToArray(),0);
        var level=new NumericUpDown {Minimum=1,Maximum=9999,Width=135};
        Row("替换位置",slot); Row("星座",sign); Row("候选等级",level); Row("稀有度",rarity);
        var quality=new Label{AutoSize=true};
        Row("保留品质",quality);
        if(!full) Row("",new Label{AutoSize=true,ForeColor=Color.DarkRed,Text="旧插件仅支持火系，重启游戏加载 0.3.4 可选全部星座。"});
        var options=new TableLayoutPanel {ColumnCount=2,RowCount=2,AutoSize=true};
        var boxes=Enumerable.Range(0,4).Select(_=>new CheckBox{AutoSize=true,MinimumSize=new Size(145,25)}).ToArray();
        for(int i=0;i<boxes.Length;i++) options.Controls.Add(boxes[i],i%2,i/2);
        var tally=new Label {AutoSize=true,MaximumSize=new Size(340,0),Padding=new Padding(0,5,0,2)};
        var reset=new Button {Text="恢复推荐搭配",AutoSize=true};
        Row("自选词条",options);
        Row("",tally);
        Row("",reset);
        Row("说明",new Label {AutoSize=true,MaximumSize=new Size(340,0),Text="原品质保留。垃圾至史诗选 2 条，传说至神级选 3 条，神圣及以上全选 4 条。预览后确认才会替换。"});
        var buttons=new FlowLayoutPanel {AutoSize=true,WrapContents=false};
        var preview=new Button {Text="预览新候选",AutoSize=true,DialogResult=DialogResult.OK};
        var undo=new Button {Text="预览撤销",AutoSize=true,DialogResult=DialogResult.Retry,Enabled=info.Bool("canUndoFire")};
        var cancel=new Button {Text="取消",AutoSize=true,DialogResult=DialogResult.Cancel};
        buttons.Controls.AddRange(new Control[]{preview,undo,cancel});
        Row("",buttons); form.CancelButton=cancel; form.AcceptButton=preview;

        bool canChoose=info.At("fireOptions").ValueKind==JsonValueKind.Object;
        string[] Selected()=>boxes.Where(b=>b.Checked).Select(b=>(string)b.Tag).ToArray();
        void UpdateCount()
        {
            int need=RequiredStats(rarity.SelectedIndex), n=boxes.Count(b=>b.Checked);
            bool valid=boxes.All(b=>b.Tag is string);
            preview.Enabled=canChoose && valid && n==need;
            tally.ForeColor=preview.Enabled?Color.DarkGreen:Color.DarkRed;
            tally.Text=!canChoose ? "请重启游戏加载 RevoBridge 0.3.3 后再选词条。" :
                !valid ? "游戏未返回完整的可选词条，已暂停预览。" :
                $"已选 {n} / {need} 条　"+(n==need ? (need==4?"本档包含全部四条":"可以预览") :
                    n>need ? $"请取消 {n-need} 条" : $"请再勾选 {need-n} 条");
        }
        void FillOptions()
        {
            var names=StatOptions(info,ZodiacSigns[sign.SelectedIndex]);
            for (int i=0;i<boxes.Length;i++)
            {
                string name=names.ElementAtOrDefault(i);
                boxes[i].Tag=name;
                boxes[i].Text=name==null?"未读取":Zh(name);
                boxes[i].Enabled=name!=null;
                boxes[i].Checked=name!=null && i<RequiredStats(rarity.SelectedIndex);
            }
            reset.Enabled=names.Length==4;
            UpdateCount();
        }
        foreach(var box in boxes) box.CheckedChanged+=(_,_)=>UpdateCount();
        sign.SelectedIndexChanged+=(_,_)=>FillOptions();
        rarity.SelectedIndexChanged+=(_,_)=>{
            int need=RequiredStats(rarity.SelectedIndex);
            foreach(var box in boxes.Where(b=>b.Checked).Skip(need).ToArray()) box.Checked=false;
            foreach(var box in boxes.Where(b=>b.Enabled&&!b.Checked).Take(need-Selected().Length).ToArray()) box.Checked=true;
            UpdateCount();
        };
        reset.Click+=(_,_)=>FillOptions();
        void FollowSlot()
        {
            var z=choices[slot.SelectedIndex];
            level.Value=(decimal)Math.Clamp(Big.Num(z.At("level")),1,9999);
            quality.Text=Big.Num(z.At("quality")).ToString("0.####");
            int idx=Array.IndexOf(ZodiacSigns,z.At("sign").GetString());
            sign.SelectedIndex=idx>=0 && idx<sign.Items.Count?idx:0;
            rarity.SelectedIndex=Math.Max(0,Array.IndexOf(Rarities,z.At("rarity").GetString()));
            FillOptions();
            if(idx==sign.SelectedIndex && z.At("stats").ValueKind==JsonValueKind.Object)
            {
                var existing=z.At("stats").EnumerateObject().Select(p=>p.Name).ToHashSet();
                if(existing.Count==RequiredStats(rarity.SelectedIndex) && existing.All(s=>boxes.Any(b=>Equals(b.Tag,s))))
                    foreach(var b in boxes) b.Checked=existing.Contains((string)b.Tag);
            }
            UpdateCount();
        }
        slot.SelectedIndexChanged+=(_,_)=>FollowSlot();
        FollowSlot();
        var result=form.ShowDialog(this);
        if (result!=DialogResult.OK && result!=DialogResult.Retry) return;
        var selected=Selected();
        string query=result==DialogResult.Retry ? "op=undo" : FirePreview(slot.SelectedIndex,sign.SelectedIndex,(int)level.Value,rarity.SelectedIndex,selected);
        var p=await _bridge.FireEdit(query);
        if (IsDisposed) return;
        int index=p.At("slot").GetInt32();
        if (index<0 || index>=choices.Length || p.At("before").GetRawText()!=choices[index].GetRawText() ||
            (result==DialogResult.OK && index!=slot.SelectedIndex))
            throw new InvalidOperationException("候选已经改变，未替换。请刷新重试。");
        if (result==DialogResult.OK && (!MatchesStats(p.At("after"),selected) ||
            p.At("after.sign").GetString()!=ZodiacSigns[sign.SelectedIndex] ||
            Big.Num(p.At("before.quality"))!=Big.Num(p.At("after.quality")) ||
            p.At("after.rarity").GetString()!=Rarities[rarity.SelectedIndex] ||
            Big.Num(p.At("after.level"))!=(int)level.Value))
            throw new InvalidOperationException("预览与所选星座、等级或词条不一致，未写入。");
        string after=Zodiac(p.At("after"));
        string prompt=$"只替换第 {index+1} 个候选，其他候选和已装备星座保持原样。\r\n\r\n原候选　{Zodiac(p.At("before"))}\r\n\r\n新候选　{ZodiacDetails(p.At("after"))}\r\n\r\n改动可能被游戏自动保存。请先备份存档。确认写入吗？";
        if (MessageBox.Show(this,prompt,"核对星座属性",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        var reply=await _bridge.FireEdit("op=commit&token="+Uri.EscapeDataString(p.At("token").GetString()));
        if (!reply.Bool("ok") || reply.At("slot").GetInt32()!=index || reply.At("after").GetRawText()!=p.At("after").GetRawText())
            throw new InvalidOperationException("未能确认写入结果，请刷新并检查候选。");
        var actual=(await Info()).At("nextZodiacs")[index];
        if (actual.GetRawText()!=reply.At("after").GetRawText())
            throw new InvalidOperationException("回读的候选有变化，请刷新核对，不会重复提交。");
        _log($"已更新下次统一的第 {index+1} 个候选　{after}");
    }
}
