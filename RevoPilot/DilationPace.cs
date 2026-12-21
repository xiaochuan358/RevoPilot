namespace RevoPilot;

/// <summary>Growth of the score exponent inside one dilation run, in percent per check, on the game's real-time clock.</summary>
internal sealed class DilationPace
{
    const double Settle = 10;   // the first seconds of a run jump around between prestiges
    const double MinSpeed = 1000; // while the speed is still ramping up, slow growth says nothing
    readonly Queue<(double t, double best)> _seen = new();
    double _last = double.NaN, _best, _since;

    double _slowSince=double.NaN;
    internal void Clear() { _seen.Clear(); _last = _slowSince = double.NaN; }

    // Percent per observation window. Give an almost affordable DTP more time,
    // and favour EP farming once the configured DTP target has been met.
    internal static double Threshold(double baseline, int dtp, int target, double gap)
    {
        if (dtp>=target) return baseline*1.25;
        if (double.IsFinite(gap) && gap<=Math.Log10(1.25)) return baseline*0.5;
        return dtp<16 ? baseline*0.75 : baseline;
    }

    internal bool Confirm(double t, double? pace, double threshold, double window)
    {
        if (!(pace < threshold)) { _slowSince=double.NaN; return false; }
        if (double.IsNaN(_slowSince)) _slowSince=t;
        return t-_slowSince>=Math.Min(1,window);
    }

    /// <summary>Null until a full check window is available. Compares the best score, so a prestige dip is not a stall.</summary>
    internal double? Add(double t, double lg, double speed, double window)
    {
        if (!double.IsFinite(t) || !double.IsFinite(lg) || !(lg > 0) || !(speed >= MinSpeed) || !(window>0)) { Clear(); return null; }
        if (double.IsNaN(_last) || t < _last || t-_last>Math.Max(10,2*window)) { Clear(); _best = lg; _since = t; }
        if(t==_last)return null;
        _last = t;
        _best = Math.Max(_best, lg);
        _seen.Enqueue((t, _best));
        // Keep the newest sample that is at least one window old.
        while (_seen.Count > 1 && t - _seen.ElementAt(1).t >= window) _seen.Dequeue();
        var old = _seen.Peek();
        double age = t - old.t;
        if (t - _since < Settle || age < window) return null;
        return (_best - old.best) / old.best * 100 * window / age;
    }
}
