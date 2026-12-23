using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>只保存绘图所需的连续频段。预览和导出共用读数，不重复计算最小相位。</summary>
public sealed record ReportTiming
{
    internal sealed record Trace(ChannelSide Side, List<DelaySample[]> Runs, DelaySample Peak)
    {
        internal string Label => Side == ChannelSide.Left ? "左耳" : "右耳";
        internal double Deviation => Math.Abs(Peak.Milliseconds!.Value);
        // 仅按显示精度舍入，不给近零曲线标注由浮点误差决定的峰位。
        internal string Reading => Deviation < .005
            ? $"{Label}各频点偏离均小于 0.005 ms"
            : FormattableString.Invariant($"{Label}约 {Peak.Hz:0} Hz（{Peak.Milliseconds:+0.00;-0.00;0.00} ms）");
    }

    internal Trace[] Traces { get; }
    public string Summary { get; }
    public string Detail => "过剩群延迟取 M1 实测与同幅频最小相位的群延迟之差，各耳以 500–2000 Hz 中位数为零。" +
        "正负值只表示相对该基准的增减，缺测或不可靠处留空，不能据此判断音质或混响。";

    private ReportTiming(Trace[] traces)
    {
        Traces = traces;
        Summary = (traces.Any(t => t.Deviation >= .005) ? "最大偏离  " : "") +
            string.Join("  ·  ", traces.Select(t => t.Reading));
    }

    internal static ReportTiming? Create(MeasurementResult? left, MeasurementResult? right)
    {
        var traces = new[] { Read(left, ChannelSide.Left), Read(right, ChannelSide.Right) }
            .OfType<Trace>().ToArray();
        return traces.Length == 0 ? null : new(traces);
    }

    private static Trace? Read(MeasurementResult? m, ChannelSide side)
    {
        if (m is not { ModeCode: "M1", HasSignal: true, Clipping: false, Quality: "Good" or "Usable",
                ImpulseResponse.Count: >= 256 and <= 46080, PhaseDegrees.Count: >= 2 } || m.Side != side)
            return null;
        var phase = CsdInput.Diagnose(m, CsdInput.For(m));
        if (phase == null) return null;

        // 先断开无效点，再取极值。孤立点不能形成曲线，也不参与图下的结论。
        var samples = phase.Delay;
        var runs = new List<DelaySample[]>();
        int start = 0;
        for (int i = 0; i <= samples.Length; i++)
        {
            if (i < samples.Length && samples[i].Milliseconds is double ms && double.IsFinite(ms)) continue;
            if (i - start >= 2) runs.Add(samples[start..i]);
            start = i + 1;
        }
        if (runs.Count == 0) return null;
        var peak = runs.SelectMany(run => run).MaxBy(p => Math.Abs(p.Milliseconds!.Value));
        return new(side, runs, peak);
    }
}
