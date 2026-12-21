using System.Text.Json;

namespace RevoPilot;

internal static class ZodiacStrategy
{
    // Weights compare utility within a stage, not seconds saved. Keep large multipliers in log space.
    static double Rank(JsonElement z, double unities, int slots)
    {
        var sign=z.At("sign").GetString();
        var element=z.At("element").GetString();
        int rarity=Array.IndexOf(ToolsTab.Rarities,z.At("rarity").GetString());
        double level=Big.Lg(z.At("level")), quality=Big.Lg(z.At("quality"));
        if (rarity<0 || !double.IsFinite(level+quality) || z.At("stats").ValueKind!=JsonValueKind.Object)
            return double.NaN;
        bool early=unities<3;
        double score=level*7+quality*5+rarity*0.6;
        if (element=="Fire") score+=early?22:4;
        if (unities==0 && sign=="Aries") score+=100;
        if (!early && element=="Wind") score+=8;
        int count=0;
        foreach(var stat in z.At("stats").EnumerateObject())
        {
            count++;
            double log=Big.Lg(stat.Value);
            if(!double.IsFinite(log)) return double.NaN;
            double magnitude=Math.Clamp(log,0,8);
            score+=stat.Name switch
            {
                "MultsGain" => (early?12:5)+magnitude,
                "CommonExponent" => 9+Math.Min(9,200*magnitude),
                "SlowdownPower" => (early?9:6)+4*magnitude,
                "PromPower" or "AscensionPower" or "LapsSpeed" => 3+magnitude,
                "DPGain" or "EPGain" or "FreeLabLevels" => (early?3:10)+Math.Min(6,20*magnitude),
                "SupernovaReq" => (early?3:11)+Math.Clamp(-100*log,0,6),
                "LabMultPower" or "EternityGain" => (early?2:5)+magnitude,
                "ZodiacQualityMult" or "LuckAdd" => (slots>=8?14:1)+magnitude,
                "GameSpeed" => (slots>=8?10:4)+magnitude,
                _ => 1+magnitude
            };
        }
        return count is >=2 and <=4 ? score : double.NaN;
    }

    internal static (int id,string sign,string query)? Choose(JsonElement panel,double unities)
    {
        var choices=panel.At("choices");
        var token=panel.At("snapshot");
        if (!panel.Bool("active") || choices.ValueKind!=JsonValueKind.Array || choices.GetArrayLength()==0 ||
            !double.IsFinite(unities) || unities<0 ||
            token.ValueKind!=JsonValueKind.String || token.GetString().Length!=64 || !token.GetString().All(Uri.IsHexDigit)) return null;
        var ids=new HashSet<int>();
        double best=double.NegativeInfinity;
        (int,string,string)? winner=null;
        foreach (var item in choices.EnumerateArray())
        {
            var z=item.At("zodiac");
            if (!item.At("id").TryIndex() || !ids.Add(item.At("id").GetInt32()) ||
                z.At("sign").ValueKind!=JsonValueKind.String || z.At("element").ValueKind!=JsonValueKind.String ||
                z.At("rarity").ValueKind!=JsonValueKind.String) return null;
            double score=Rank(z,unities,(int)Big.Num(panel.At("slots")));
            if (!double.IsFinite(score)) return null;
            if(score<=best)continue;
            int id=item.At("id").GetInt32();
            winner=(id,z.At("sign").GetString(),$"&choice={id}&snapshot={token.GetString()}");
            best=score;
        }
        return winner;
    }
}
