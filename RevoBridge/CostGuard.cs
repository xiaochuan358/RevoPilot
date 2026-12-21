using System;
namespace RevoBridge;

internal static class CostGuard
{
    public static bool Finite(double x)=>double.IsFinite(x);
    // Accept only a quote for one unit which reproduces the first two known prices.
    public static int Offset(string currency,Func<int,int,double> quote)
    {
        var (a,b)=currency switch {
            "ep"=>(Math.Log10(2),Math.Log10(4)), "ip"=>(300d,308d), "sc"=>(30000d,35000d),
            _=>(double.NaN,double.NaN)
        };
        foreach(int k in new[]{1,0})
            if(Math.Abs(quote(0,k)-a)<1e-7 && Math.Abs(quote(1,k)-b)<1e-7)return k;
        return -1;
    }
    // Restrict the sum, not just each purchase. All values use base-10 logarithms.
    public static bool Debit(double balance,double cost,ref double spent)
    {
        if(!Finite(balance)||!Finite(cost)||cost<0)return false;
        double total=Math.Max(spent,cost)+Math.Log10(1+Math.Pow(10,-Math.Abs(spent-cost)));
        if(!Finite(total)||total>balance-2)return false;
        spent=total;
        return true;
    }
}
