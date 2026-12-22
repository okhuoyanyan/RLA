using EarLab.App.Audio;

namespace EarLab.App.Services;

/// <summary>把 RLA 的 M1 存档脉冲转换为只供衰减图使用的副本。</summary>
internal static class CsdInput
{
    internal const string HannWindow = "hann-120ms-quarter";

    internal static int SampleRate(MeasurementResult m) =>
        m.CaptureSampleRate > 0 ? m.CaptureSampleRate : m.OutputSampleRate;

    internal static IReadOnlyList<double> For(MeasurementResult m)
    {
        var ir = m.ImpulseResponse;
        if (ir is not { Count: > 0 } || m.ModeCode != "M1") return Array.Empty<double>();
        int rate = SampleRate(m);
        if (rate is < 8000 or > 384000 || m.ImpulsePeakIndex < 0 || m.ImpulsePeakIndex >= ir.Count ||
            ir.Any(x => !double.IsFinite(x)) || Math.Abs(ir[m.ImpulsePeakIndex]) < 1e-9)
            return Array.Empty<double>();

        // 老项目没有窗型字段。只识别本程序保存的 120 ms M1 结果，不处理未知来源的脉冲。
        bool legacy = string.IsNullOrEmpty(m.ImpulseWindow) &&
            (m.Decay?.Method?.StartsWith("M1 相干平均", StringComparison.Ordinal) == true ||
             (m.ModeLabel.StartsWith("M1 ", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(m.WavPath)));
        if ((!legacy && m.ImpulseWindow != HannWindow) ||
            ir.Count != Math.Clamp((int)(rate * 0.120), 1024, 16384) ||
            Math.Abs(m.ImpulsePeakIndex - ir.Count / 4) > 48) return ir;

        // AnalyzeFromCapturedSweep 存储的是整段 Hann 加窗结果，峰值约在 1/4 窗。
        // 若直接再做滑窗，峰后约 30 ms 相对主峰会被抬高约 6 dB。移除已知包络，
        // 两端窗权低于 0.1 时保留衰减，避免放大截断误差和相干平均的边缘噪声。
        var samples = new double[ir.Count];
        double step = 2 * Math.PI / (ir.Count - 1);
        for (int i = 0; i < samples.Length; ++i)
            samples[i] = ir[i] / Math.Max(0.1, 0.5 - 0.5 * Math.Cos(i * step));
        return samples;
    }
}
