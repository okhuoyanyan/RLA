using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>工作台和报告只统计能连成线的有效频点。刻度不参与信号处理。</summary>
internal sealed class ExcessDelayCurve
{
    internal const double StandardExtent = 3;
    internal List<DelaySample[]> Runs { get; }
    internal DelaySample Peak { get; }
    internal bool AtEdge { get; }
    internal double Deviation => Math.Abs(Peak.Milliseconds!.Value);
    internal double AbsoluteP95 { get; }
    internal string Band => $"{Runs[0][0].Hz:0}–{Runs[^1][^1].Hz:0} Hz" +
        (Runs.Count > 1 ? $"（{Runs.Count} 段）" : "");

    private ExcessDelayCurve(List<DelaySample[]> runs, double binHz)
    {
        Runs = runs;
        var points = runs.SelectMany(run => run).OrderBy(p => Math.Abs(p.Milliseconds!.Value)).ToArray();
        Peak = points[^1];
        // 按实际记录长度 1/T 标注带边。补零后绘图点更密，相邻点不一定能独立分辨。
        AtEdge = runs.Any(run => Peak.Hz >= run[0].Hz && Peak.Hz <= run[^1].Hz &&
            Math.Min(Peak.Hz-run[0].Hz, run[^1].Hz-Peak.Hz) <= binHz);
        AbsoluteP95 = Math.Abs(points[(int)Math.Ceiling(points.Length * .95) - 1].Milliseconds!.Value);
    }

    internal static ExcessDelayCurve? Create(DelaySample[] samples, double binHz = 0)
    {
        var runs = new List<DelaySample[]>();
        int start = 0;
        for (int i = 0; i <= samples.Length; i++)
        {
            if (i < samples.Length && samples[i].Hz is >= 100 and <= 10000 &&
                samples[i].Milliseconds is double ms && double.IsFinite(ms)) continue;
            if (i - start >= 2) runs.Add(samples[start..i]);
            start = i + 1;
        }
        return runs.Count == 0 ? null : new(runs, binHz);
    }

    // 默认两耳共用 ±3 ms。自动模式从 ±0.02 ms 起，向上取整到一位有效数字。
    internal static double Extent(double peak, bool automatic = false)
    {
        if (!automatic && peak <= StandardExtent) return StandardExtent;
        if (peak <= .02) return .02;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        return Math.Ceiling(peak / unit) * unit;
    }
}
