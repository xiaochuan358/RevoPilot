using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace RevoBridge
{
    internal static partial class Game
    {
        // Accessed only on the Unity main thread. Never mutate an equipped object in place.
        private sealed class FireChange
        {
            internal readonly int Slot;
            internal readonly UnityZodiac From, To;
            internal readonly string Token = Guid.NewGuid().ToString("N");
            internal readonly long Expires = Environment.TickCount64 + 120000;
            private readonly UnityData owner;
            private readonly string before, after;
            private readonly BigDouble unities;

            internal FireChange(UnityData un, int slot, UnityZodiac from, UnityZodiac to)
            {
                owner = un; Slot = slot; From = from; To = to; unities = un.unities;
                before = Json.Write(ZodiacInfo(from));
                after = Json.Write(ZodiacInfo(to));
            }

            internal bool Matches(UnityData un)
            {
                if (un.Pointer != owner.Pointer || un.unities != unities ||
                    un.NextZodiacs == null || un.NextZodiacs.Count != 4) return false;
                var current = un.NextZodiacs[Slot];
                return current != null && current.Pointer == From.Pointer && !current.hasPlanet && !To.hasPlanet &&
                    Json.Write(ZodiacInfo(current)) == before && Json.Write(ZodiacInfo(To)) == after;
            }
        }

        private static FireChange previewFire, undoFire;
        private static bool CanUndoFire(UnityData un) => undoFire != null && undoFire.Matches(un);

        private static readonly AstroSignType[] EditableSigns = {
            AstroSignType.Aries, AstroSignType.Sagittarius, AstroSignType.Leo,
            AstroSignType.Aquarius, AstroSignType.Gemini, AstroSignType.Libra,
            AstroSignType.Taurus, AstroSignType.Virgo, AstroSignType.Capricorn,
            AstroSignType.Cancer, AstroSignType.Scorpio, AstroSignType.Pisces
        };

        private static ZodiacStats[] Options(AstroSignType sign)
        {
            ZodiacStats[] order = sign switch
            {
                AstroSignType.Aries => new[] { ZodiacStats.MultsGain, ZodiacStats.CommonExponent, ZodiacStats.PromPower, ZodiacStats.AscensionPower },
                AstroSignType.Sagittarius => new[] { ZodiacStats.SlowdownPower, ZodiacStats.CommonExponent, ZodiacStats.LapsSpeed, ZodiacStats.AscensionPower },
                AstroSignType.Leo => new[] { ZodiacStats.PromPower, ZodiacStats.CommonExponent, ZodiacStats.LapsSpeed, ZodiacStats.AscensionPower },
                AstroSignType.Aquarius => new[] { ZodiacStats.FreeLabLevels, ZodiacStats.SupernovaReq, ZodiacStats.DPGain, ZodiacStats.LabMultPower },
                AstroSignType.Gemini => new[] { ZodiacStats.SupernovaReq, ZodiacStats.EPGain, ZodiacStats.EternityGain, ZodiacStats.LabMultPower },
                AstroSignType.Libra => new[] { ZodiacStats.DPGain, ZodiacStats.SupernovaReq, ZodiacStats.EPGain, ZodiacStats.LabMultPower },
                AstroSignType.Taurus => new[] { ZodiacStats.IPGain, ZodiacStats.GenExponent, ZodiacStats.InfinityGain, ZodiacStats.MultPerBoughtGen },
                AstroSignType.Virgo => new[] { ZodiacStats.StarBase, ZodiacStats.GenExponent, ZodiacStats.InfinityGain, ZodiacStats.MultPerBoughtGen },
                AstroSignType.Capricorn => new[] { ZodiacStats.StarBase, ZodiacStats.StardustExponent, ZodiacStats.GenExponent, ZodiacStats.MultPerBoughtGen },
                AstroSignType.Cancer => new[] { ZodiacStats.GameSpeed, ZodiacStats.DTPCost, ZodiacStats.CenterDTUEff, ZodiacStats.Ach29Reward },
                AstroSignType.Scorpio => new[] { ZodiacStats.LuckAdd, ZodiacStats.GameSpeed, ZodiacStats.CenterDTUEff, ZodiacStats.Ach29Reward },
                AstroSignType.Pisces => new[] { ZodiacStats.ZodiacQualityMult, ZodiacStats.LuckAdd, ZodiacStats.GameSpeed, ZodiacStats.Ach29Reward },
                _ => throw new ArgumentException("unsupported zodiac")
            };
            var allowed = UnityZodiac.GetAvailableStats(sign);
            // The game controls the actual pool. The preset only sets its display order.
            var pool=order.Concat(Enum.GetValues<ZodiacStats>()).Distinct()
                .Where(s=>s!=ZodiacStats.Undefined && allowed.Contains(s)).ToArray();
            return pool.Length==4 ? pool : Array.Empty<ZodiacStats>();
        }

        private static Dictionary<string,object> FireOptions()
        {
            var options=new Dictionary<string,object>();
            foreach(var sign in EditableSigns)
            {
                try { options[sign.ToString()]=Options(sign).Select(s=>(object)s.ToString()).ToList(); }
                catch(Exception) { options[sign.ToString()]=new List<object>(); }
            }
            return options;
        }

        private static UnityZodiac MakeFire(UnityZodiac old, AstroSignType sign, int level, ZodiacRarityType rarity, string selected)
        {
            var allowed=Options(sign);
            int count = rarity >= ZodiacRarityType.Divine ? 4 : rarity >= ZodiacRarityType.Legendary ? 3 : 2;
            // Older versions send no selection. Keep their original default ordering.
            var order=allowed.Take(count).ToArray();
            if (selected!=null)
            {
                var names=selected.Split(',');
                if (names.Length!=count || names.Distinct().Count()!=count || allowed.Length<count)
                    throw new ArgumentException("invalid stat count");
                for(int i=0;i<count;i++)
                {
                    if(!Enum.TryParse(names[i],out ZodiacStats stat) || stat.ToString()!=names[i] || !allowed.Contains(stat))
                        throw new ArgumentException("stat not available for this sign");
                    order[i]=stat;
                }
            }
            if(order.Length!=count) throw new InvalidOperationException("incomplete stat pool");
            var z = new UnityZodiac
            {
                sign = sign, rarity = rarity, level = new BigDouble(level), quality = old.quality,
                rarityPlus = new BigDouble(0), locked = old.locked,
                stats = new Il2CppSystem.Collections.Generic.List<ZodiacStat>()
            };
            z.score = z.GetZodiacScore(z.level, z.quality, z.rarity, z.rarityPlus);
            if (!(z.score > 0) || !double.IsFinite(BigDouble.Log10(z.score)))
                throw new InvalidOperationException("invalid zodiac score");
            for (int i = 0; i < count; i++)
            {
                var pool = new Il2CppSystem.Collections.Generic.List<int>();
                pool.Add((int)order[i]);
                var stat = new ZodiacStat(z.score, pool);
                if (stat.type != order[i] || !(stat.value > 0) || !double.IsFinite(BigDouble.Log10(stat.value)))
                    throw new InvalidOperationException("unexpected zodiac stat");
                z.stats.Add(stat);
            }
            if (z.IsEmpty || z.stats.Count != count || z.sign != sign || z.rarity != rarity || z.level.ToDouble() != level)
                throw new InvalidOperationException("unexpected candidate");
            for(int i=0;i<count;i++)
                if (z.stats[i]==null || z.stats[i].type!=order[i])
                    throw new InvalidOperationException("stat list changed");
            return z;
        }

        public static object FireEdit(Dictionary<string,string> q)
        {
            string Get(string key) => q.TryGetValue(key,out string v) ? v : "";
            var un = GameController.Unity;
            if (un == null || un.NextZodiacs == null || un.NextZodiacs.Count != 4 || !(un.unities >= 1) ||
                Resources.FindObjectsOfTypeAll<DisplayZodiacChoice>().Any(c => c != null && c.gameObject.activeInHierarchy))
                throw new InvalidOperationException("close the choice panel first");
            string op = Get("op");
            if (op == "preview" || op == "undo")
            {
                previewFire = null;
                if (op == "undo")
                {
                    if (!CanUndoFire(un)) throw new InvalidOperationException("undo unavailable");
                    previewFire = new FireChange(un,undoFire.Slot,undoFire.From,undoFire.To);
                }
                else
                {
                    if (!int.TryParse(Get("slot"),NumberStyles.None,CultureInfo.InvariantCulture,out int slot) || slot < 0 || slot >= 4 ||
                        !int.TryParse(Get("level"),NumberStyles.None,CultureInfo.InvariantCulture,out int level) || level < 1 || level > 9999 ||
                        !Enum.TryParse(Get("sign"),out AstroSignType sign) || sign.ToString() != Get("sign") ||
                        !Enum.TryParse(Get("rarity"),out ZodiacRarityType rarity) || rarity.ToString() != Get("rarity") ||
                        rarity < ZodiacRarityType.Garbage || rarity > ZodiacRarityType.Ultima)
                        throw new ArgumentException("invalid zodiac preview");
                    var old = un.NextZodiacs[slot];
                    if (old == null || old.IsEmpty || old.hasPlanet || !(old.quality > 0))
                        throw new InvalidOperationException("candidate unavailable");
                    previewFire = new FireChange(un,slot,old,MakeFire(old,sign,level,rarity,
                        q.TryGetValue("stats",out string requested) ? requested : null));
                }
                var p = previewFire;
                return new Dictionary<string,object> { ["token"]=p.Token, ["slot"]=p.Slot,
                    ["before"]=ZodiacInfo(p.From), ["after"]=ZodiacInfo(p.To) };
            }
            var change = previewFire;
            if (op != "commit" || change == null || Get("token") != change.Token ||
                Environment.TickCount64 >= change.Expires || !change.Matches(un))
                throw new InvalidOperationException("stale preview");
            previewFire = null;
            var reverse = new FireChange(un,change.Slot,change.To,change.From);
            try
            {
                un.NextZodiacs[change.Slot] = change.To;
                if (!reverse.Matches(un)) throw new InvalidOperationException("candidate verification failed");
            }
            catch
            {
                un.NextZodiacs[change.Slot] = change.From;
                throw;
            }
            undoFire = reverse;
            return new Dictionary<string,object> { ["ok"]=true, ["slot"]=change.Slot, ["after"]=ZodiacInfo(change.To) };
        }
    }
}
