using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.Dsp;

public sealed class DetectedReflection
{
    public double TimeMs { get; set; }
    public double PathDiffM { get; set; }
    public double LevelDb { get; set; } // relative to direct sound (0 dB)
    public string Severity { get; set; } = "Info"; // Critical / Warning / Info
    public string LikelySource { get; set; } = "";
    public string ChannelId { get; set; } = "";
}

public sealed class BandDecayMetric
{
    public double CenterHz { get; set; }
    public double EdtSec { get; set; }
    public double T20Sec { get; set; }
    public double T30Sec { get; set; }
    public double Rt60BestSec { get; set; }
    public bool Reliable { get; set; }
    public string Note { get; set; } = "";
}

public sealed class LowFreqDecaySlice
{
    public double FreqHz { get; set; }
    public double DecayMs { get; set; } // -5 to -25 dB scaled to -30 dB decay estimate (practical ringing time)
}

public sealed class RoomTimeDomainReport
{
    public double EtcStepMs { get; set; } = 0.25;
    public List<double> EtcEnvelopeDb { get; set; } = new(); // 0..80 ms relative to direct peak
    public List<DetectedReflection> EarlyReflections { get; set; } = new();
    public List<BandDecayMetric> BandDecays { get; set; } = new();
    public List<LowFreqDecaySlice> LowFreqSlices { get; set; } = new();
    public double LowFreqDecaySec { get; set; }
    public double MidHighDecaySec { get; set; }
    public bool HasClarityC50 { get; set; }
    public bool HasClarityC80 { get; set; }
    public double ClarityC80Db { get; set; }
    public double ClarityC50Db { get; set; }
    public double NoiseTailDb { get; set; } = -55;
    public bool IsOverDamped { get; set; }
    public string SummaryVerdict { get; set; } = "";
}

public sealed class TreatmentComparisonReport
{
    public string ChannelId { get; set; } = "";
    public string BeforeLabel { get; set; } = "改造前";
    public string AfterLabel { get; set; } = "改造后";
    public double EarlyReflectionDeltaDb { get; set; } // negative = better (stronger attenuation)
    public double BassDecayReductionPct { get; set; }  // positive = tighter bass ringing
    public double ClarityC50DeltaDb { get; set; }      // positive = clearer
    public double FrSmoothnessDeltaDb { get; set; }    // negative = smoother 20-300 Hz
    public double MidHighRt60BeforeSec { get; set; }
    public double MidHighRt60AfterSec { get; set; }
    public double LowFreqRt60BeforeSec { get; set; }
    public double LowFreqRt60AfterSec { get; set; }
    public bool OverDampingAlert { get; set; }
    public string VerdictKind { get; set; } = "Neutral"; // Good / Partial / Neutral / Warning / Bad
    public string VerdictHeadline { get; set; } = "";
    public List<string> Details { get; set; } = new();
}

public sealed class DailyRoomDeltaReport
{
    public DateTime ScannedAt { get; set; } = DateTime.Now;
    public double HighFreqDeltaDb { get; set; }   // 2–10 kHz avg change
    public double MidBassDeltaDb { get; set; }    // 60–180 Hz avg change
    public double OverallAbsDeltaDb { get; set; }
    public double EdtDeltaSec { get; set; }
    public List<CurvePoint> ResidualCurve { get; set; } = new(); // today - baseline
    public List<string> PossibleCauses { get; set; } = new();
    public List<DetectedReflection> NewReflectionSpikes { get; set; } = new();
    public bool NeedsRefresh { get; set; }
    public string Headline { get; set; } = "";
}

/// <summary>
/// 真实脉冲响应时域声学体检引擎：
/// - Hilbert 包络 ETC 能量时间曲线与早期反射尖峰检出（用于回声 X 光定位）
/// - Schroeder 反推积分计算分频带 EDT / T20 / T30 / RT60 与清晰度 C50
/// - 低频驻波拖尾切片（检验低频陷阱是否真管用）与过吸音红灯检测
/// - 物理改造 A/B 仲裁与日常 5 秒快扫差分补偿
/// </summary>
public static class RoomImpulseAnalysis
{
    private static readonly double[] OctaveBands = { 63, 125, 250, 500, 1000, 2000, 4000, 8000 };
    private static readonly double[] LowModalBands = { 35, 45, 56, 71, 90, 112, 140, 180, 224, 280 };

    public static RoomTimeDomainReport Analyze(SweepImpulseResult irRes, string channelId = "", bool isSubwoofer = false,
        double upperHz = 20000, int? validTailSamples = null)
    {
        var ir = irRes.ImpulseResponse;
        int fs = irRes.SampleRate;
        int peak = Math.Clamp(irRes.PeakIndex, 0, Math.Max(0, ir.Length - 1));
        int available = irRes.ValidTailSamples >= 0 ? irRes.ValidTailSamples : ir.Length - peak;
        int postLen = Math.Min(Math.Min(ir.Length - peak, available), validTailSamples ?? available);
        var report = new RoomTimeDomainReport();
        if (fs <= 0 || postLen < Math.Max(256, fs / 8) || peak != irRes.PeakIndex ||
            !double.IsFinite(ir[peak]) || Math.Abs(ir[peak]) < 1e-12)
        {
            report.SummaryVerdict = "主峰或有效尾音不足，无法估算衰减和清晰度。";
            return report;
        }
        upperHz = Math.Min(upperHz, isSubwoofer ? 220 : fs * 0.48);

        // 1. Hilbert analytic envelope from [peak .. peak + 80ms] -> ETC
        int etcSamples = Math.Min(postLen, (int)(fs * 0.085));
        double[] env = ComputeHilbertEnvelope(ir, peak, etcSamples);
        double maxEnv = env.Length > 0 ? env.Max() : 1e-12;
        if (maxEnv < 1e-12) maxEnv = 1e-12;

        double stepMs = 0.25;
        int binCount = Math.Min(320, (int)(etcSamples * 1000.0 / fs / stepMs));
        report.EtcStepMs = stepMs;
        double noiseFloorDb = EstimateTailNoiseDb(ir, peak, postLen, maxEnv);
        report.NoiseTailDb = Math.Round(noiseFloorDb, 1);

        for (int b = 0; !isSubwoofer && b < binCount; b++)
        {
            int s0 = Math.Clamp((int)(b * stepMs * fs / 1000.0), 0, env.Length - 1);
            int s1 = Math.Clamp((int)((b + 1) * stepMs * fs / 1000.0), s0 + 1, env.Length);
            double localMax = 0;
            for (int i = s0; i < s1; i++) if (env[i] > localMax) localMax = env[i];
            double db = 20.0 * Math.Log10(Math.Max(1e-6, localMax / maxEnv));
            report.EtcEnvelopeDb.Add(Math.Round(Math.Clamp(db, -65, 0), 2));
        }

        // 2. Early reflection peak detection (1.5 ms .. 42 ms, skip subwoofer)
        if (!isSubwoofer)
        {
            int iStart = Math.Max(1, (int)(1.5 / stepMs));
            int iEnd = Math.Min(report.EtcEnvelopeDb.Count - 2, (int)(42.0 / stepMs));
            int minGapBins = Math.Max(4, (int)(1.4 / stepMs));
            double pickThresh = Math.Max(-26.0, noiseFloorDb + 10.0);
            var candidates = new List<DetectedReflection>();

            for (int i = iStart; i < iEnd; i++)
            {
                double v = report.EtcEnvelopeDb[i];
                if (v < pickThresh) continue;
                if (v >= report.EtcEnvelopeDb[i - 1] && v >= report.EtcEnvelopeDb[i + 1] &&
                    v > report.EtcEnvelopeDb[i - 2] - 0.1 && v > report.EtcEnvelopeDb[i + 2] - 0.1)
                {
                    double tMs = Math.Round(i * stepMs, 2);
                    double pathDiff = Math.Round(tMs * 0.343, 2);
                    string sev = v >= -10.0 ? "Critical" : v >= -16.0 ? "Warning" : "Info";
                    candidates.Add(new DetectedReflection
                    {
                        TimeMs = tMs,
                        PathDiffM = pathDiff,
                        LevelDb = Math.Round(v, 1),
                        Severity = sev,
                        ChannelId = channelId
                    });
                }
            }

            // Non-maximum suppression keeping strongest spikes within minGapBins
            var picked = new List<DetectedReflection>();
            foreach (var c in candidates.OrderByDescending(x => x.LevelDb))
            {
                if (picked.Any(p => Math.Abs(p.TimeMs - c.TimeMs) < minGapBins * stepMs)) continue;
                picked.Add(c);
                if (picked.Count >= 6) break;
            }
            report.EarlyReflections = picked.OrderBy(x => x.TimeMs).ToList();
        }

        // 宽带近似，以主峰为零点。扣除末段平均噪声，晚期总能量须高于预计噪声 10 dB。
        double? Clarity(double seconds)
        {
            if (isSubwoofer || postLen < fs * 0.25) return null;
            int split = (int)Math.Round(fs * seconds);
            double early = 0, late = 0, noise = 0;
            int tailCount = postLen / 6;
            for (int i = 0; i < postLen; i++)
            {
                double sq = ir[peak + i] * ir[peak + i];
                if (i < split) early += sq;
                else late += sq;
                if (i >= postLen - tailCount) noise += sq;
            }
            noise /= tailCount;
            if (late <= 10 * noise * (postLen - split) || early <= 10 * noise * split) return null;
            return Math.Round(10 * Math.Log10((early - noise * split) / (late - noise * (postLen - split))), 1);
        }
        if (Clarity(.050) is double c50) { report.HasClarityC50 = true; report.ClarityC50Db = c50; }
        if (Clarity(.080) is double c80) { report.HasClarityC80 = true; report.ClarityC80Db = c80; }

        // 4. Band-limited Schroeder backward integration for EDT / T20 / T30 / RT60
        var tail = new double[postLen];
        Array.Copy(ir, peak, tail, 0, postLen);
        int nfft = SweepSignal.NextPowerOfTwo(Math.Max(4096, 2 * postLen));
        var tailSpec = new Complex[nfft];
        for (int i = 0; i < postLen; i++) tailSpec[i] = new Complex(tail[i], 0);
        Fourier.Forward(tailSpec, FourierOptions.Matlab);

        foreach (double fc in OctaveBands)
        {
            if (fc * Math.Sqrt(2) > upperHz) continue;
            double[] bandIr = FilterBandFromSpectrum(tailSpec, nfft, postLen, fs, fc, halfWidthOct: 0.5);
            var metric = ComputeSchroederDecay(bandIr, fs, fc);
            report.BandDecays.Add(metric);
        }

        // 5. Low-frequency modal decay slices (waterfall summary 35..280 Hz)
        foreach (double fc in LowModalBands)
        {
            if (fc * Math.Pow(2, .22) > upperHz) continue;
            double[] bandIr = FilterBandFromSpectrum(tailSpec, nfft, postLen, fs, fc, halfWidthOct: 0.22);
            var m = ComputeSchroederDecay(bandIr, fs, fc, 0.22);
            if (!m.Reliable) continue;
            double decayMs = Math.Round(m.Rt60BestSec * 500.0, 0); // practical -30dB ringing time
            report.LowFreqSlices.Add(new LowFreqDecaySlice { FreqHz = fc, DecayMs = decayMs });
        }

        var lowBands = report.BandDecays.Where(b => b.CenterHz <= 150 && b.Reliable).ToList();
        var midHighBands = report.BandDecays.Where(b => b.CenterHz >= 1000 && b.CenterHz <= 4500 && b.Reliable).ToList();
        report.LowFreqDecaySec = lowBands.Count > 0 ? Math.Round(lowBands.Average(b => b.Rt60BestSec), 2) : 0;
        report.MidHighDecaySec = midHighBands.Count > 0 ? Math.Round(midHighBands.Average(b => b.Rt60BestSec), 2) : 0;

        if (!isSubwoofer && report.MidHighDecaySec > 0.04 && report.LowFreqDecaySec > 0.04)
        {
            report.IsOverDamped = (report.MidHighDecaySec < 0.18 && report.LowFreqDecaySec > 0.38) ||
                                  (report.LowFreqDecaySec > 0.34 && report.MidHighDecaySec / report.LowFreqDecaySec < 0.42);
        }

        int valid = report.BandDecays.Count(b => b.Reliable);
        string c50Text = report.HasClarityC50 ? $"{report.ClarityC50Db:0.0} dB" : "—";
        string c80Text = report.HasClarityC80 ? $"{report.ClarityC80Db:0.0} dB" : "—";
        report.SummaryVerdict = $"有效衰减频带 {valid}/{report.BandDecays.Count}" +
            (isSubwoofer ? " · 低音扫频不评估宽带清晰度" : $" · 宽带估计 C50 {c50Text} / C80 {c80Text}") +
            (report.IsOverDamped ? " · 中高频比低频衰减快" : "") +
            (valid < report.BandDecays.Count || !isSubwoofer && !(report.HasClarityC50 && report.HasClarityC80)
                ? " · 缺项因余量、尾长或拟合不足" : "");

        return report;
    }

    private static double[] ComputeHilbertEnvelope(double[] ir, int start, int length)
    {
        int nfft = SweepSignal.NextPowerOfTwo(Math.Max(512, 2 * length));
        var spec = new Complex[nfft];
        for (int i = 0; i < length; i++) spec[i] = new Complex(ir[start + i], 0);
        Fourier.Forward(spec, FourierOptions.Matlab);
        int half = nfft / 2;
        for (int k = 1; k < half; k++) spec[k] *= 2.0;
        for (int k = half + 1; k < nfft; k++) spec[k] = Complex.Zero;
        Fourier.Inverse(spec, FourierOptions.Matlab);
        var env = new double[length];
        for (int i = 0; i < length; i++) env[i] = spec[i].Magnitude;
        return env;
    }

    private static double EstimateTailNoiseDb(double[] ir, int peak, int postLen, double maxEnv)
    {
        int tailStart = Math.Max(1, (int)(postLen * 0.78));
        int count = Math.Max(1, postLen - tailStart);
        double sq = 0;
        for (int i = tailStart; i < postLen; i++)
        {
            double s = ir[peak + i];
            sq += s * s;
        }
        double rms = Math.Sqrt(sq / count);
        return Math.Clamp(20.0 * Math.Log10(Math.Max(1e-6, rms / Math.Max(1e-12, maxEnv))), -68, -12);
    }

    private static double[] FilterBandFromSpectrum(Complex[] fullSpec, int nfft, int length, int fs, double fc, double halfWidthOct)
    {
        double fLow = fc * Math.Pow(2, -halfWidthOct);
        double fHigh = fc * Math.Pow(2, halfWidthOct);
        double fLowEdge = fLow * 0.80;
        double fHighEdge = Math.Min(fs * 0.48, fHigh * 1.22);

        var buf = new Complex[nfft];
        for (int k = 0; k < nfft; k++)
        {
            int bin = k <= nfft / 2 ? k : nfft - k;
            double f = bin * (double)fs / nfft;
            double w;
            if (f <= fLowEdge || f >= fHighEdge) w = 0;
            else if (f < fLow) w = 0.5 - 0.5 * Math.Cos(Math.PI * (f - fLowEdge) / Math.Max(1e-6, fLow - fLowEdge));
            else if (f > fHigh) w = 0.5 + 0.5 * Math.Cos(Math.PI * (f - fHigh) / Math.Max(1e-6, fHighEdge - fHigh));
            else w = 1.0;
            buf[k] = fullSpec[k] * w;
        }
        Fourier.Inverse(buf, FourierOptions.Matlab);
        var outArr = new double[length];
        for (int i = 0; i < length; i++) outArr[i] = buf[i].Real;
        return outArr;
    }

    // Schroeder (1965), doi:10.1121/1.1909341；拟合区间及小房间限制参见
    // https://www.roomeqwizard.com/help/help_en-GB/html/graph_rt60.html
    // 工程筛选：末 1/6 估噪，预留 10 dB，拟合 R² ≥ 0.95，带宽×衰减时间 ≥ 8。
    // 采用余弦过渡频带和有限尾长，未按标准仪器认证，低频只解释为局部衰减。
    private static BandDecayMetric ComputeSchroederDecay(double[] bandIr, int fs, double fc, double halfWidth = .5)
    {
        var metric = new BandDecayMetric { CenterHz = fc, Note = "信号或尾音不足" };
        int n = bandIr.Length, end = n - n / 6;
        int block = Math.Max(1, fs / 100);
        double noise = 0, maxBlock = 0;
        for (int i = end; i < n; i++) noise += bandIr[i] * bandIr[i];
        noise /= n - end;
        for (int i = 0; i + block <= end; i += block)
        {
            double energy = 0;
            for (int j = i; j < i + block; j++) energy += bandIr[j] * bandIr[j];
            maxBlock = Math.Max(maxBlock, energy / block);
        }
        if (!(maxBlock > noise * 100)) return metric;
        double range = 10 * Math.Log10(maxBlock / Math.Max(1e-30, noise));
        var edc = new double[end];
        double sum = 0;
        for (int i = end - 1; i >= 0; i--)
        {
            sum += bandIr[i] * bandIr[i] - noise;
            edc[i] = sum;
        }
        if (!(sum > 1e-24)) return metric;
        for (int i = 0; i < end; i++) edc[i] = 10 * Math.Log10(Math.Max(1e-18, edc[i] / sum));

        double Fit(double upper, double lower)
        {
            if (range < 10 - lower) return 0;
            int first = Array.FindIndex(edc, x => x <= upper);
            int last = Array.FindIndex(edc, x => x <= lower);
            if (first < 0 || last <= first + 8 || last >= end - block || edc[first] < upper - 1) return 0;
            double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            int count = last - first + 1;
            for (int i = first; i <= last; i++)
            {
                double x = (i - first) / (double)fs, y = edc[i];
                sx += x; sy += y; sxx += x * x; sxy += x * y; syy += y * y;
            }
            double xx = count * sxx - sx * sx, xy = count * sxy - sx * sy, yy = count * syy - sy * sy;
            if (!(xy < 0 && xy * xy >= .95 * xx * yy)) return 0;
            double rt = -60 * xx / xy;
            double bandwidth = fc * (Math.Pow(2, halfWidth) - Math.Pow(2, -halfWidth));
            // 下限处的剩余能量应明显高于一个指数时间常数内的噪声，防止直达峰掩盖噪声。
            double tauSamples = fs * rt / Math.Log(1e6);
            if (rt * bandwidth < 8 || sum * Math.Pow(10, lower / 10) <= 10 * noise * tauSamples) return 0;
            return Math.Round(rt, 3);
        }
        metric.EdtSec = Fit(0, -10);
        metric.T20Sec = Fit(-5, -25);
        metric.T30Sec = Fit(-5, -35);
        metric.Rt60BestSec = metric.T30Sec > 0 ? metric.T30Sec : metric.T20Sec;
        metric.Reliable = metric.Rt60BestSec > 0;
        metric.Note = metric.T30Sec > 0 ? "T30" : metric.T20Sec > 0 ? "T20" :
            range < 35 ? "动态范围不足 35 dB" : "尾音、噪声余量或线性拟合不足";
        return metric;
    }

    /// <summary>物理改造 A/B 仲裁：比较改造前（贴棉/放低频陷阱前）与改造后，直接判断“加对了没有”。</summary>
    public static TreatmentComparisonReport CompareTreatment(
        SpeakerChannelMeasurement before,
        SpeakerChannelMeasurement after,
        string beforeLabel = "改造前",
        string afterLabel = "改造后")
    {
        var res = new TreatmentComparisonReport
        {
            ChannelId = after.ChannelId,
            BeforeLabel = beforeLabel,
            AfterLabel = afterLabel
        };

        if (before.ChannelId != after.ChannelId || before.CaptureSetup != after.CaptureSetup)
        {
            res.VerdictHeadline = "声道或采集设置不一致，请重新建立同条件基准。";
            return res;
        }
        double frBefore = BandStdDev(before.SmoothCalibrated, 25, 300);
        double frAfter = BandStdDev(after.SmoothCalibrated, 25, 300);
        res.FrSmoothnessDeltaDb = Math.Round(frAfter - frBefore, 2);

        var tb = before.TimeDomain;
        var ta = after.TimeDomain;
        if (tb != null && ta != null)
        {
            res.MidHighRt60BeforeSec = tb.MidHighDecaySec;
            res.MidHighRt60AfterSec = ta.MidHighDecaySec;
            res.LowFreqRt60BeforeSec = tb.LowFreqDecaySec;
            res.LowFreqRt60AfterSec = ta.LowFreqDecaySec;
            res.Details.Add($"{after.ChannelId} 主听位相对基准的变化。请保持音量、测点和麦克风朝向一致。");
            if (tb.EtcEnvelopeDb.Count * tb.EtcStepMs >= 35 && ta.EtcEnvelopeDb.Count * ta.EtcStepMs >= 35)
            {
                res.EarlyReflectionDeltaDb = Math.Round(TopReflectionEnergyDb(ta, 1.5, 35) - TopReflectionEnergyDb(tb, 1.5, 35), 1);
                res.Details.Add($"早期包络最高五格均值变化 {res.EarlyReflectionDeltaDb:+0.0;-0.0;0.0} dB。");
            }
            var pairs = tb.LowFreqSlices.Join(ta.LowFreqSlices, b => b.FreqHz, a => a.FreqHz,
                (b, a) => (Before: b.DecayMs, After: a.DecayMs)).Where(p => p.Before > 0 && p.After > 0).ToList();
            if (pairs.Count > 0)
            {
                res.BassDecayReductionPct = Math.Round(100 * (1 - pairs.Sum(p => p.After) / pairs.Sum(p => p.Before)), 1);
                res.Details.Add($"低频拖尾变化 {-res.BassDecayReductionPct:+0;-0;0}%（共同有效的 {pairs.Count} 个频带）。");
            }
            else res.Details.Add("无共同有效低频带，无法比较拖尾。");
            if (tb.HasClarityC50 && ta.HasClarityC50)
            {
                res.ClarityC50DeltaDb = Math.Round(ta.ClarityC50Db - tb.ClarityC50Db, 1);
                res.Details.Add($"宽带 C50 变化 {res.ClarityC50DeltaDb:+0.0;-0.0;0.0} dB。");
            }
            res.OverDampingAlert = ta.IsOverDamped && (!tb.IsOverDamped || ta.MidHighDecaySec < tb.MidHighDecaySec - 0.04);
            if (res.OverDampingAlert)
            {
                res.VerdictKind = "Warning";
                res.VerdictHeadline = "中高频衰减明显快于低频，建议复核多个测点。";
            }
            else res.VerdictHeadline = $"主听位 {after.ChannelId} · 低中频波动变化 {res.FrSmoothnessDeltaDb:+0.00;-0.00;0.00} dB";
        }
        else
        {
            res.VerdictKind = res.FrSmoothnessDeltaDb <= -0.5 ? "Partial" : "Neutral";
            res.VerdictHeadline = $"频响平坦度变化：{res.FrSmoothnessDeltaDb:+0.00;-0.00;0.00} dB";
            res.Details.Add("需要相同条件下的完整扫频，才能对比早期反射与衰减估计。");
        }

        if (Math.Abs(res.FrSmoothnessDeltaDb) >= 0.3)
            res.Details.Add($"· 低中频 (25–300 Hz) 波动 {(res.FrSmoothnessDeltaDb < 0 ? "变平" : "变陡")} {Math.Abs(res.FrSmoothnessDeltaDb):0.00} dB。");
        return res;
    }

    private static double TopReflectionEnergyDb(RoomTimeDomainReport td, double minMs, double maxMs)
    {
        if (td.EtcEnvelopeDb.Count == 0) return -40;
        int i0 = Math.Clamp((int)(minMs / td.EtcStepMs), 0, td.EtcEnvelopeDb.Count - 1);
        int i1 = Math.Clamp((int)(maxMs / td.EtcStepMs), i0 + 1, td.EtcEnvelopeDb.Count);
        var vals = new List<double>();
        for (int i = i0; i < i1; i++) vals.Add(td.EtcEnvelopeDb[i]);
        return vals.OrderByDescending(v => v).Take(5).DefaultIfEmpty(-40).Average();
    }

    private static double BandStdDev(List<CurvePoint> pts, double f0, double f1)
    {
        var arr = pts.Where(p => p.Frequency >= f0 && p.Frequency <= f1).Select(p => p.ValueDb).ToList();
        if (arr.Count < 4) return 0;
        double avg = arr.Average();
        return Math.Sqrt(arr.Average(x => (x - avg) * (x - avg)));
    }

    /// <summary>日常 5 秒快扫：对比黄金基准指纹，识别窗帘/房门/桌面变化并给出增量刷新建议。</summary>
    public static DailyRoomDeltaReport CompareDailySnapshot(SpeakerChannelMeasurement baseline, SpeakerChannelMeasurement today)
    {
        var delta = new DailyRoomDeltaReport { ScannedAt = DateTime.Now };
        if (baseline.ChannelId != today.ChannelId || baseline.CaptureSetup != today.CaptureSetup ||
            baseline.SmoothCalibrated.Count < 2 || today.SmoothCalibrated.Count < 2)
        {
            delta.Headline = "声道或采集设置不一致，请重新建立同条件基准。";
            return delta;
        }
        var grid = FrequencyCurve.CreateLogGrid(120, 25, Math.Min(16000,
            Math.Min(baseline.SmoothCalibrated[^1].Frequency, today.SmoothCalibrated[^1].Frequency)));
        var residual = new List<CurvePoint>(grid.Length);
        foreach (double f in grid)
        {
            double b = FrequencyCurve.InterpolateLog(baseline.SmoothCalibrated, f);
            double t = FrequencyCurve.InterpolateLog(today.SmoothCalibrated, f);
            residual.Add(new CurvePoint(f, Math.Round(t - b, 2)));
        }
        delta.ResidualCurve = FrequencyCurve.SmoothFractionalOctaveOnGrid(residual, 6);
        delta.HighFreqDeltaDb = Math.Round(delta.ResidualCurve.Where(p => p.Frequency >= 2000 && p.Frequency <= 10000).Select(p => p.ValueDb).DefaultIfEmpty(0).Average(), 2);
        delta.MidBassDeltaDb = Math.Round(delta.ResidualCurve.Where(p => p.Frequency >= 60 && p.Frequency <= 180).Select(p => p.ValueDb).DefaultIfEmpty(0).Average(), 2);
        delta.OverallAbsDeltaDb = Math.Round(delta.ResidualCurve.Average(p => Math.Abs(p.ValueDb)), 2);

        if (baseline.TimeDomain != null && today.TimeDomain != null)
        {
            var changes = baseline.TimeDomain.BandDecays.Where(b => b.CenterHz is >= 1000 and <= 4000 && b.EdtSec > 0)
                .Join(today.TimeDomain.BandDecays.Where(b => b.EdtSec > 0), b => b.CenterHz, t => t.CenterHz,
                    (b, t) => t.EdtSec - b.EdtSec).ToArray();
            if (changes.Length > 0)
            {
                delta.EdtDeltaSec = Math.Round(changes.Average(), 2);
                delta.PossibleCauses.Add($"共同中高频带早期衰减 EDT 变化 {delta.EdtDeltaSec:+0.00;-0.00;0.00} s。");
            }
            foreach (var r in today.TimeDomain.EarlyReflections)
            {
                bool existed = baseline.TimeDomain.EarlyReflections.Any(br => Math.Abs(br.TimeMs - r.TimeMs) < 1.2 && br.LevelDb >= r.LevelDb - 3.5);
                if (!existed && r.LevelDb >= -16) delta.NewReflectionSpikes.Add(r);
            }
        }

        if (Math.Abs(delta.HighFreqDeltaDb) >= 1.0)
            delta.PossibleCauses.Add($"高频变化 {delta.HighFreqDeltaDb:+0.0;-0.0;0.0} dB，请核对麦克风位置与朝向。");

        if (Math.Abs(delta.MidBassDeltaDb) >= 1.4)
            delta.PossibleCauses.Add($"低频段偏移 {delta.MidBassDeltaDb:+0.0;-0.0;0.0} dB → 房门开关状态、柜门或沙发位置可能发生了变化。");

        if (delta.NewReflectionSpikes.Count > 0)
        {
            var top = delta.NewReflectionSpikes[0];
            delta.PossibleCauses.Add($"疑似新增反射峰：+{top.TimeMs:0.0} ms（声程差 {top.PathDiffM:0.00} m）→ 可能是桌上/附近放了显示器、书本或硬物。");
        }

        delta.NeedsRefresh = delta.OverallAbsDeltaDb >= 0.9 || Math.Abs(delta.HighFreqDeltaDb) >= 1.0 || Math.Abs(delta.MidBassDeltaDb) >= 1.3;
        if (!delta.NeedsRefresh)
        {
            delta.Headline = "左前主箱频响变化未超过快扫提示阈值。";
            if (delta.PossibleCauses.Count == 0) delta.PossibleCauses.Add("声场稳定（全频平均差异 < 0.9 dB）。");
        }
        else
        {
            delta.Headline = $"左前主箱频响平均绝对差 {delta.OverallAbsDeltaDb:0.0} dB，请核对测点。";
        }
        return delta;
    }

    /// <summary>生成回声 X 光椭圆轨迹点：以音箱和麦克风为两焦点，声程差 Δd = Δt * 0.343m。</summary>
    public static List<RoomVertex> ComputeEchoEllipsePoints(RoomVertex speaker, RoomVertex listener, double pathDiffM, int count = 96)
    {
        var pts = new List<RoomVertex>(count);
        double dx = listener.X - speaker.X;
        double dy = listener.Y - speaker.Y;
        double d0 = Math.Sqrt(dx * dx + dy * dy);
        if (d0 < 0.05 || pathDiffM <= 0.02) return pts;

        double c = d0 * 0.5;
        double a = (d0 + pathDiffM) * 0.5;
        double bSq = a * a - c * c;
        if (bSq <= 1e-4) return pts;
        double b = Math.Sqrt(bSq);

        double mx = (speaker.X + listener.X) * 0.5;
        double my = (speaker.Y + listener.Y) * 0.5;
        double ux = dx / d0, uy = dy / d0;
        double vx = -uy, vy = ux;

        for (int i = 0; i < count; i++)
        {
            double ang = 2.0 * Math.PI * i / count;
            double lx = a * Math.Cos(ang);
            double ly = b * Math.Sin(ang);
            pts.Add(new RoomVertex(mx + ux * lx + vx * ly, my + uy * lx + vy * ly));
        }
        return pts;
    }

    /// <summary>根据反射椭圆与房间四面墙的相切/最近接近程度，猜测最可能的反射边界。</summary>
    public static string GuessLikelyReflector(RoomVertex speaker, RoomVertex listener, double pathDiffM, RoomConfig room)
    {
        if (pathDiffM < 0.15) return "极近场物体（桌面/音箱边缘）";
        double bestGap = double.MaxValue;
        string bestWall = "房间硬反射面";
        var poly = room.Polygon;
        if (poly != null && poly.Count >= 3)
        {
            double d0 = Math.Sqrt((listener.X - speaker.X) * (listener.X - speaker.X) + (listener.Y - speaker.Y) * (listener.Y - speaker.Y));
            double targetLen = d0 + pathDiffM;

            for (int i = 0; i < poly.Count; i++)
            {
                var p1 = poly[i];
                var p2 = poly[(i + 1) % poly.Count];
                // Sample along wall to find shortest path S -> W -> L (specular reflection point by Fermat principle)
                double minWallPath = double.MaxValue;
                for (int s = 0; s <= 24; s++)
                {
                    double t = s / 24.0;
                    double wx = p1.X + (p2.X - p1.X) * t;
                    double wy = p1.Y + (p2.Y - p1.Y) * t;
                    double pLen = Math.Sqrt((wx - speaker.X) * (wx - speaker.X) + (wy - speaker.Y) * (wy - speaker.Y)) +
                                  Math.Sqrt((wx - listener.X) * (wx - listener.X) + (wy - listener.Y) * (wy - listener.Y));
                    if (pLen < minWallPath) minWallPath = pLen;
                }
                double gap = Math.Abs(minWallPath - targetLen);
                if (gap < bestGap)
                {
                    bestGap = gap;
                    bool horiz = Math.Abs(p2.X - p1.X) >= Math.Abs(p2.Y - p1.Y);
                    if (horiz) bestWall = (p1.Y + p2.Y) * 0.5 < room.RoomLengthM * 0.45 ? "前墙/电视墙" : "后墙";
                    else bestWall = (p1.X + p2.X) * 0.5 < room.RoomWidthM * 0.5 ? "左侧墙" : "右侧墙";
                }
            }
        }
        // Check floor / desktop bounce path
        double hSpk = room.EffectiveTweeterHeightM();
        double hEar = room.ListenerEarHeightM;
        double dFlat = Math.Sqrt((listener.X - speaker.X) * (listener.X - speaker.X) + (listener.Y - speaker.Y) * (listener.Y - speaker.Y));
        double dFloor = Math.Sqrt(dFlat * dFlat + (hSpk + hEar) * (hSpk + hEar));
        double dCeil = Math.Sqrt(dFlat * dFlat + (2 * room.RoomHeightM - hSpk - hEar) * (2 * room.RoomHeightM - hSpk - hEar));
        if (Math.Abs((dFloor - dFlat) - pathDiffM) < bestGap && Math.Abs((dFloor - dFlat) - pathDiffM) < 0.25)
            return room.FormFactor == SpeakerFormFactor.Desktop ? "桌面反光面" : "地面/茶几";
        if (Math.Abs((dCeil - dFlat) - pathDiffM) < bestGap && Math.Abs((dCeil - dFlat) - pathDiffM) < 0.25)
            return "天花板";
        return bestGap < 0.35 ? bestWall : $"{bestWall}或附近家具";
    }
}
