using System;
namespace RevoBridge;

internal static partial class Game
{
    // Price is obtained from this game build. No extrapolation beyond the old 107 cap.
    static double Quote(string currency,BigDouble current,int offset)
    {
        var amount=new BigDouble(offset);
        BigDouble v=currency=="ep" ? EternityData.CalculateAPCostEPFormula(current,amount)
            :currency=="ip" ? EternityData.CalculateAPCostIPFormula(current,amount)
            :EternityData.CalculateAPCostScoreFormula(current,amount);
        return v>0?BigDouble.Log10(v):double.NaN;
    }
    static bool NormalRun()
    {
        if(GameController.Eternity.inDilation) return false;
        foreach(object item in Reflect.Items(GameController.Eternity.challenges))
            if(item is EternityChallenge ec && ec.inChallenge) return false;
        foreach(object item in Reflect.Items(GameController.Infinity.challenges))
            if(item is InfinityChallenge ic && ic.inChallenge) return false;
        return true;
    }
}
