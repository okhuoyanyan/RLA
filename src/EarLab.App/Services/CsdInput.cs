using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>把 RLA 的 M1 存档脉冲转换为只供专业时域分析使用的输入。</summary>
internal static class CsdInput
{
    internal const string HannWindow = "hann-120ms-quarter";

    internal static int SampleRate(MeasurementResult m) =>
        m.CaptureSampleRate > 0 ? m.CaptureSampleRate : m.OutputSampleRate;

    internal static HeadphonePhase? Diagnose(MeasurementResult m, IReadOnlyList<double> ir)
    {
        // 相位列表仅作为存档完整性的检查，不能从平滑后或截幅的角度列表重建脉冲。
        if (m.ModeCode != "M1" || m.Clipping || !m.HasSignal ||
            m.PhaseDegrees is not { Count: >= 2 } ||
            m.PhaseDegrees.Any(p => p == null || !double.IsFinite(p.ValueDb) ||
                !double.IsFinite(p.Frequency) || p.Frequency <= 0)) return null;
        return HeadphonePhase.Estimate(ir, m.ImpulsePeakIndex, SampleRate(m), DiagnosticSnr(m));
    }

    // 旧版相干平均在保存前给 SNR 加过理论增益。仅为诊断撤销该项，不改写原记录。
    internal static bool LegacyGain(MeasurementResult m) => m.AnalysisMethod == null && m.RepeatCount > 1 &&
        (m.Warnings?.Any(w => w?.Contains("IR 底噪约") == true) == true ||
         m.Decay?.Method?.StartsWith("M1 相干平均", StringComparison.Ordinal) == true);

    internal static double DiagnosticSnr(MeasurementResult m) =>
        LegacyGain(m) ? Math.Max(0, m.SnrDb - 10 * Math.Log10(m.RepeatCount)) : m.SnrDb;

    // 原档群延迟的频率网格较稀。两点间即使只跨过一个不可靠频格也必须断线。
    // 只屏蔽数据，不改变保存的 1 kHz 基准或重算原始读数。
    internal static IEnumerable<DelaySample> MaskStoredDelay(IEnumerable<CurvePoint> stored, DelaySample[] mask)
    {
        if (mask.Length < 2) yield break;
        int k = 0;
        foreach (var p in stored.Where(p=>p != null && double.IsFinite(p.Frequency)).OrderBy(p=>p.Frequency))
        {
            if (p.Frequency < mask[0].Hz || p.Frequency > mask[^1].Hz) continue;
            while (k+1 < mask.Length && mask[k+1].Hz < p.Frequency)
            {
                k++;
                if (!mask[k].Milliseconds.HasValue) yield return new(mask[k].Hz,null);
            }
            bool valid = (mask[k].Milliseconds.HasValue || mask[k+1].Hz == p.Frequency) &&
                (mask[k+1].Milliseconds.HasValue || mask[k].Hz == p.Frequency) && double.IsFinite(p.ValueDb);
            yield return new(p.Frequency,valid ? p.ValueDb : null);
        }
    }

    internal static IReadOnlyList<double> For(MeasurementResult m)
    {
        var ir = m.ImpulseResponse;
        if (ir is not { Count: > 0 } || m.ModeCode != "M1") return Array.Empty<double>();
        int rate = SampleRate(m);
        if (rate is < 8000 or > 384000 || m.ImpulsePeakIndex < 0 || m.ImpulsePeakIndex >= ir.Count ||
            ir.Any(x => !double.IsFinite(x) || Math.Abs(x) > 1e6) || Math.Abs(ir[m.ImpulsePeakIndex]) < 1e-9)
            return Array.Empty<double>();

        // 老项目没有窗型字段。只识别本程序保存的 120 ms M1 结果，不处理未知来源的脉冲。
        bool legacy = string.IsNullOrEmpty(m.ImpulseWindow) &&
            (m.Decay?.Method?.StartsWith("M1 相干平均", StringComparison.Ordinal) == true ||
             (m.ModeLabel?.StartsWith("M1 ", StringComparison.Ordinal) == true && !string.IsNullOrWhiteSpace(m.WavPath)));
        int fullLength = Math.Max(1024,(int)(rate * 120d / 1000));
        bool oldLength = ir.Count == Math.Min(fullLength,16384);
        if ((!legacy && m.ImpulseWindow != HannWindow) ||
            (!oldLength && ir.Count != fullLength) ||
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
