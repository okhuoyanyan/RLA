using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>只保存绘图所需的连续频段。预览和导出共用读数，不重复计算最小相位。</summary>
public sealed record ReportTiming
{
    internal sealed record Trace(ChannelSide Side, ExcessDelayCurve Curve)
    {
        internal List<DelaySample[]> Runs => Curve.Runs;
        internal DelaySample Peak => Curve.Peak;
        internal string Label => Side == ChannelSide.Left ? "左耳" : "右耳";
        internal double Deviation => Curve.Deviation;
        // 仅按显示精度舍入，不给近零曲线标注由浮点误差决定的峰位。
        internal string Reading => Deviation < .005
            ? $"{Label}各频点偏离均小于 0.005 ms"
            : FormattableString.Invariant($"{Label}约 {Peak.Hz:0} Hz（{Peak.Milliseconds:+0.00;-0.00;0.00} ms）") +
              (Curve.AtEdge ? "〔段端〕" : "");
    }

    internal Trace[] Traces { get; }
    public string Summary { get; }
    internal double Extent { get; }
    internal string ScaleLabel => (Extent > ExcessDelayCurve.StandardExtent ? "纵轴已扩展至 " : "纵轴 ") + $"±{Extent:0} ms";
    internal string Distribution => "有效频点  " + string.Join("  ·  ", Traces.Select(t =>
        $"{t.Label} {t.Curve.Band}   |偏离| P95 {t.Curve.AbsoluteP95:0.000} ms"));
    public string Detail => "过剩群延迟取 M1 实测与同幅频最小相位的群延迟之差，各耳以 500–2000 Hz 中位数为零。" +
        "正负值只表示相对该基准的增减，缺测或不可靠处留空，不能据此判断音质或混响。" +
        $"{ScaleLabel}，仅为显示范围。{Distribution}。P95 为有效频点绝对偏离的第 95 百分位，段端指距连续频段边界不超过一个原始频格（1 / 脉冲记录时长），该区读数易受分析窗和深谷影响。";

    private ReportTiming(Trace[] traces)
    {
        Traces = traces;
        Extent = ExcessDelayCurve.Extent(traces.Max(t => t.Deviation));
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
        var ir = CsdInput.For(m);
        var phase = CsdInput.Diagnose(m, ir);
        if (phase == null) return null;

        return ExcessDelayCurve.Create(phase.Delay, (double)CsdInput.SampleRate(m) / ir.Count) is { } curve ? new(side, curve) : null;
    }
}
