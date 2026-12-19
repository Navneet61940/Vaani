namespace VAANI.Eval;

/// <summary>Nearest-rank percentiles (same rule as EarsEvaluator's p95).</summary>
public static class Stats
{
    public static long Percentile(IReadOnlyCollection<long> values, double p)
    {
        if (values.Count == 0) return 0;
        var s = values.OrderBy(x => x).ToList();
        return s[Math.Clamp((int)Math.Ceiling(p * s.Count) - 1, 0, s.Count - 1)];
    }

    public static double Mean(IReadOnlyCollection<long> values) => values.Count == 0 ? 0 : Math.Round(values.Average(), 1);

    public static double Ratio(int a, int b) => b == 0 ? 0 : Math.Round((double)a / b, 4);
}
