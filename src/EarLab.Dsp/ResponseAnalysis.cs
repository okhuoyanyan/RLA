using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.Dsp;

public static class SweepSignal
{
    public static double[] GenerateLogSweep(int sampleRate, double seconds, double amplitude = 0.22, double f1 = 20, double f2 = 20000, double fadeMs = 20)
    {
        if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (!(seconds > 0.1)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!(f2 > f1) || f1 <= 0 || f2 >= sampleRate * 0.49) throw new ArgumentOutOfRangeException(nameof(f2));
        int n = (int)Math.Round(sampleRate * seconds);
        var x = new double[n];
        double L = seconds / Math.Log(f2 / f1);
        int fade = Math.Max(1, (int)(sampleRate * fadeMs / 1000.0));
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)sampleRate;
            double phase = 2.0 * Math.PI * f1 * L * (Math.Exp(t / L) - 1.0);
            double w = 1.0;
            if (i < fade) w = 0.5 - 0.5 * Math.Cos(Math.PI * i / fade);
            else if (i >= n - fade) w = 0.5 - 0.5 * Math.Cos(Math.PI * (n - 1 - i) / fade);
            x[i] = amplitude * w * Math.Sin(phase);
        }
        return x;
    }

    public static double[] GeneratePinkNoise(int sampleRate, double seconds, int seed = 20261216, double rms = 0.07, double fadeMs = 10)
    {
        int n = (int)Math.Round(sampleRate * seconds);
        int nfft = NextPowerOfTwo(n);
        var rng = new Random(seed);
        var buf = new Complex[nfft];
        for (int i = 0; i < n; i++) buf[i] = new Complex((rng.NextDouble() * 2.0 - 1.0), 0);
        Fourier.Forward(buf, FourierOptions.Matlab);
        for (int k = 0; k < nfft; k++)
        {
            int bin = k <= nfft / 2 ? k : nfft - k;
            double f = Math.Max(20.0, bin * (double)sampleRate / nfft);
            buf[k] *= 1.0 / Math.Sqrt(f);
        }
        Fourier.Inverse(buf, FourierOptions.Matlab);
        var result = new double[n];
        double sum = 0;
        for (int i = 0; i < n; i++) { result[i] = buf[i].Real; sum += result[i] * result[i]; }
        double r = Math.Sqrt(sum / n);
        double scale = r > 0 ? rms / r : 0;
        int fade = Math.Max(1, (int)(sampleRate * fadeMs / 1000.0));
        for (int i = 0; i < n; i++)
        {
            double w = 1.0;
            if (i < fade) w = 0.5 - 0.5 * Math.Cos(Math.PI * i / fade);
            else if (i >= n - fade) w = 0.5 - 0.5 * Math.Cos(Math.PI * (n - 1 - i) / fade);
            result[i] *= scale * w;
        }
        return result;
    }

    public static float[] ToFloat(double[] samples, double stereoChannel = -1, int channels = 2)
    {
        if (stereoChannel < 0) return samples.Select(s => (float)s).ToArray();
        var result = new float[samples.Length * channels];
        int ch = Math.Clamp((int)stereoChannel, 0, channels - 1);
        for (int i = 0; i < samples.Length; i++) result[i * channels + ch] = (float)samples[i];
        return result;
    }

    public static double[] GenerateSine(int sampleRate, double seconds, double frequency = 1000, double amplitude = 0.18, double fadeMs = 15)
    {
        int n = (int)Math.Round(sampleRate * seconds);
        var x = new double[n];
        int fade = Math.Max(1, (int)(sampleRate * fadeMs / 1000.0));
        for (int i = 0; i < n; i++)
        {
            double w = 1.0;
            if (i < fade) w = 0.5 - 0.5 * Math.Cos(Math.PI * i / fade);
            else if (i >= n - fade) w = 0.5 - 0.5 * Math.Cos(Math.PI * (n - 1 - i) / fade);
            x[i] = amplitude * w * Math.Sin(2.0 * Math.PI * frequency * i / sampleRate);
        }
        return x;
    }

    public static int NextPowerOfTwo(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }
}

public sealed record SweepImpulseResult(
    List<CurvePoint> MagnitudeCurve,
    double[] ImpulseResponse,
    int SampleRate,
    int PeakIndex,
    double WindowMs);

public static class ResponseAnalysis
{
    /// <summary>Magnitude response in dB re 1 kHz from a log sweep capture and the known played sweep.</summary>
    public static List<CurvePoint> AnalyzeSweep(double[] captured, double[] sweep, int sampleRate, double windowMs = 120) =>
        AnalyzeSweepWithImpulse(captured, sweep, sampleRate, windowMs).MagnitudeCurve;

    /// <summary>Full regularized sweep deconvolution returning both magnitude spectrum and aligned time-domain impulse response h[t].</summary>
    public static SweepImpulseResult AnalyzeSweepWithImpulse(double[] captured, double[] sweep, int sampleRate, double windowMs = 120, double irTailMs = 550)
    {
        if (captured.Length < 1024 || sweep.Length < 1024) throw new ArgumentException("采集或扫频信号过短。");
        int nfft = SweepSignal.NextPowerOfTwo(captured.Length + sweep.Length);
        double mean = captured.Average();
        var y = new Complex[nfft];
        var x = new Complex[nfft];
        for (int i = 0; i < captured.Length; i++) y[i] = new Complex(captured[i] - mean, 0);
        for (int i = 0; i < sweep.Length; i++) x[i] = new Complex(sweep[i], 0);
        Fourier.Forward(y, FourierOptions.Matlab);
        Fourier.Forward(x, FourierOptions.Matlab);
        double maxPower = 0;
        for (int i = 0; i < nfft; i++) maxPower = Math.Max(maxPower, Sq(x[i]));
        double reg = maxPower * 1e-6 + 1e-30;
        var cross = new Complex[nfft];
        var h = new Complex[nfft];
        double highCut = Math.Min(23000, sampleRate * 0.49);
        double highFadeStart = Math.Min(sampleRate * 0.46, highCut - 1);
        for (int i = 0; i < nfft; i++)
        {
            cross[i] = y[i] * Complex.Conjugate(x[i]);
            int bin = i <= nfft / 2 ? i : nfft - i;
            double f = bin * (double)sampleRate / nfft;
            double mask = 1.0;
            if (f < 12) mask = 0;
            else if (f < 25) mask = 0.5 - 0.5 * Math.Cos(Math.PI * (f - 12) / 13.0);
            if (f > highFadeStart) { double t = Math.Clamp((f - highFadeStart) / (highCut - highFadeStart), 0, 1); mask *= 0.5 + 0.5 * Math.Cos(Math.PI * t); }
            h[i] = cross[i] / (Sq(x[i]) + reg) * mask;
        }
        Fourier.Inverse(cross, FourierOptions.Matlab);
        Fourier.Inverse(h, FourierOptions.Matlab);
        int corrPeak = 0; double corrMag = -1;
        for (int i = 0; i < nfft; i++)
        {
            double m = Sq(cross[i]);
            if (m > corrMag) { corrMag = m; corrPeak = i; }
        }
        int winLen = Math.Clamp((int)(sampleRate * windowMs / 1000.0), 1024, Math.Min(16384, nfft / 4));
        int searchRadius = Math.Min(nfft / 3, winLen + (int)(sampleRate * 0.012));
        int peak = corrPeak; double peakMag = -1;
        for (int off = -searchRadius; off <= searchRadius; off++)
        {
            int idx = (corrPeak + off + nfft) % nfft;
            double m = Sq(h[idx]);
            if (m > peakMag) { peakMag = m; peak = idx; }
        }
        // Extract real aligned impulse response [peak - 5ms .. peak + irTailMs]
        int irPre = Math.Clamp((int)(sampleRate * 0.005), 32, nfft / 16);
        int irPost = Math.Clamp((int)(sampleRate * irTailMs / 1000.0), 4096, nfft / 2);
        var ir = new double[irPre + irPost];
        for (int i = 0; i < ir.Length; i++)
        {
            int src = (peak - irPre + i + nfft) % nfft;
            ir[i] = h[src].Real;
        }

        int pre = winLen / 4;
        var seg = new Complex[nfft];
        for (int i = 0; i < winLen; i++)
        {
            int src = (peak - pre + i + nfft) % nfft;
            double w = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (winLen - 1));
            seg[i] = h[src] * w;
        }
        Fourier.Forward(seg, FourierOptions.Matlab);
        int half = nfft / 2;
        var grid = FrequencyCurve.CreateLogGrid();
        var mags = new double[half];
        for (int k = 0; k < half; k++) mags[k] = seg[k].Magnitude;
        var result = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++)
        {
            double f = grid[i];
            double bin = f * nfft / sampleRate;
            if (bin >= half - 1) bin = half - 1.0001;
            int b = (int)Math.Floor(bin);
            double frac = bin - b;
            double mag = b < 0 ? mags[0] : mags[b] * (1 - frac) + mags[b + 1] * frac;
            result.Add(new CurvePoint(f, 20.0 * Math.Log10(Math.Max(1e-12, mag))));
        }
        return new SweepImpulseResult(FrequencyCurve.NormalizeAt(result), ir, sampleRate, irPre, windowMs);
    }

    /// <summary>Magnitude response in dB re 1 kHz from a cross-clock capture of known pink noise.</summary>
    public static List<CurvePoint> AnalyzeWelchNoise(double[] captured, int captureRate, double[] knownNoise, int noiseRate)
    {
        if (captured.Length < 2048 || knownNoise.Length < 2048) throw new ArgumentException("采集或噪声信号过短。");
        int ySeg = Math.Min(32768, SweepSignal.NextPowerOfTwo(Math.Max(2048, captured.Length / 4)));
        int xSeg = Math.Min(32768, SweepSignal.NextPowerOfTwo(Math.Max(2048, knownNoise.Length / 4)));
        var py = WelchPsd(captured, captureRate, ySeg);
        var px = WelchPsd(knownNoise, noiseRate, xSeg);
        double fxRes = (double)noiseRate / xSeg;
        var estimate = new List<(double F, double Mag)>();
        for (int k = 1; k < py.Length - 1; k++)
        {
            double f = k * (double)captureRate / ySeg;
            if (f < 10 || f > Math.Min(21000, captureRate * 0.49)) continue;
            double pxn = LogLogInterpolate(px, fxRes, f);
            if (!(pxn > 0) || !(py[k] > 0)) continue;
            estimate.Add((f, Math.Sqrt(py[k] / pxn)));
        }
        var grid = FrequencyCurve.CreateLogGrid();
        var result = new List<CurvePoint>(grid.Length);
        int idx = 0;
        for (int i = 0; i < grid.Length; i++)
        {
            double f = grid[i];
            while (idx + 1 < estimate.Count && estimate[idx + 1].F < f) idx++;
            double mag;
            if (f <= estimate[0].F) mag = estimate[0].Mag;
            else if (f >= estimate[^1].F) mag = estimate[^1].Mag;
            else
            {
                var a = estimate[idx]; var b = estimate[idx + 1];
                double t = Math.Log(f / a.F) / Math.Log(b.F / a.F);
                mag = a.Mag + (b.Mag - a.Mag) * t;
            }
            result.Add(new CurvePoint(f, 20.0 * Math.Log10(Math.Max(1e-12, mag))));
        }
        return FrequencyCurve.NormalizeAt(result);
    }

    private static double LogLogInterpolate(double[] psd, double df, double frequency)
    {
        int max = psd.Length - 1;
        double bin = frequency / df;
        if (bin < 1) bin = 1;
        if (bin >= max) bin = max - 0.001;
        int k = (int)Math.Floor(bin);
        double a = Math.Max(psd[k], 1e-300), b = Math.Max(psd[k + 1], 1e-300);
        double t = bin - k;
        return Math.Exp(Math.Log(a) * (1 - t) + Math.Log(b) * t);
    }

    private static double[] WelchPsd(double[] data, int sampleRate, int segLen)
    {
        if (segLen > data.Length) segLen = SweepSignal.NextPowerOfTwo(data.Length);
        segLen = Math.Max(256, segLen);
        int half = segLen / 2 + 1;
        var win = new double[segLen];
        double winPower = 0;
        for (int i = 0; i < segLen; i++)
        {
            win[i] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (segLen - 1));
            winPower += win[i] * win[i];
        }
        var psd = new double[half];
        int step = Math.Max(1, segLen / 2);
        int count = 0;
        double mean = data.Length > 0 ? data.Average() : 0;
        for (int start = 0; start + segLen <= data.Length; start += step)
        {
            var buf = new Complex[segLen];
            for (int i = 0; i < segLen; i++) buf[i] = new Complex((data[start + i] - mean) * win[i], 0);
            Fourier.Forward(buf, FourierOptions.Matlab);
            for (int k = 0; k < half; k++)
            {
                double scale = (k == 0 || k == segLen / 2) ? 1.0 : 2.0;
                psd[k] += scale * Sq(buf[k]) / (sampleRate * winPower);
            }
            count++;
        }
        if (count == 0)
        {
            var buf = new Complex[segLen];
            for (int i = 0; i < Math.Min(segLen, data.Length); i++) buf[i] = new Complex((data[i] - mean) * win[i], 0);
            Fourier.Forward(buf, FourierOptions.Matlab);
            for (int k = 0; k < half; k++) psd[k] = ((k == 0 || k == segLen / 2) ? 1.0 : 2.0) * Sq(buf[k]) / (sampleRate * winPower);
            return psd;
        }
        for (int k = 0; k < half; k++) psd[k] /= count;
        return psd;
    }

    private static double Sq(Complex c) => c.Real * c.Real + c.Imaginary * c.Imaginary;
    public static double PeakDb(double[] samples) => samples.Length == 0 ? -120 : 20.0 * Math.Log10(Math.Max(1e-12, samples.Max(s => Math.Abs(s))));
    public static double RmsDb(double[] samples)
    {
        if (samples.Length == 0) return -120;
        double sum = samples.Sum(s => s * s);
        return 10.0 * Math.Log10(Math.Max(1e-24, sum / samples.Length));
    }
}

/// <summary>时频衰减分析网格：频率×时间×相对电平（dB，按每个频率峰值归一；不是空间三维）。</summary>
public sealed class DecayGrid
{
    public List<double> FrequenciesHz { get; set; } = new();
    public List<double> TimesMs { get; set; } = new();
    public List<List<double>> LevelsDb { get; set; } = new(); // [freq][time], 0..-60
    public double DynamicRangeDb { get; set; } = 60;
    public string Method { get; set; } = "M1 gated sweep impulse, STFT 1024 Hann / hop 512; per-frequency peak normalized";
}

/// <summary>M1 复传递/时域分析结果。</summary>
public sealed class SweepTimeAnalysis
{
    public List<CurvePoint> MagnitudeDb { get; set; } = new();
    public List<CurvePoint> PhaseDegrees { get; set; } = new();
    public List<CurvePoint> GroupDelayMs { get; set; } = new();
    public DecayGrid Decay { get; set; } = new();
    public List<double> ImpulseResponse { get; set; } = new();
    public int ImpulsePeakIndex { get; set; }
}

/// <summary>多次同位 M1 扫频相干平均后的时域分析结果。</summary>
public sealed class AveragedTimeAnalysis
{
    public List<double> ImpulseResponse { get; set; } = new();
    public int ImpulsePeakIndex { get; set; }
    public List<CurvePoint> PhaseDegrees { get; set; } = new();
    public List<CurvePoint> GroupDelayMs { get; set; } = new();
    public DecayGrid Decay { get; set; } = new();
    public int Count { get; set; }
}

public static class ResponseTimeAnalysis
{
    /// <summary>
    /// 将多次同位 M1 脉冲响应对齐主峰并做相干平均（N 次可降低不相关底噪约 10·log10(N) dB），
    /// 同时重算相位、群延迟与基础 CSD 网格。
    /// </summary>
    public static AveragedTimeAnalysis AverageAlignedImpulseResponses(
        IReadOnlyList<(IReadOnlyList<double> Ir, int PeakIndex)> captures,
        int sampleRate)
    {
        var valid = captures.Where(c => c.Ir != null && c.Ir.Count >= 64).ToList();
        if (valid.Count == 0) return new AveragedTimeAnalysis();
        if (sampleRate < 8000) sampleRate = 48000;

        var refIr = valid[0].Ir;
        int len = refIr.Count;
        int refPeak = Math.Clamp(valid[0].PeakIndex, 0, len - 1);
        var acc = new double[len];
        int used = 0;

        // 用于微调对齐的主峰窗口（峰前 64 点至峰后 192 点）
        int wStart = Math.Max(0, refPeak - 64);
        int wEnd = Math.Min(len - 1, refPeak + 192);
        int maxFineShift = Math.Min(48, len / 8);

        for (int idx = 0; idx < valid.Count; idx++)
        {
            var cur = valid[idx].Ir;
            int curPeak = Math.Clamp(valid[idx].PeakIndex, 0, cur.Count - 1);
            int baseShift = curPeak - refPeak; // cur[i + baseShift] aligns to ref[i]
            int bestShift = baseShift;
            bool invert = false;

            if (idx > 0)
            {
                double bestAbsDot = -1.0;
                for (int off = -maxFineShift; off <= maxFineShift; off++)
                {
                    int sh = baseShift + off;
                    double dot = 0.0;
                    for (int i = wStart; i <= wEnd; i++)
                    {
                        int j = i + sh;
                        if (j < 0 || j >= cur.Count) continue;
                        dot += refIr[i] * cur[j];
                    }
                    double absDot = Math.Abs(dot);
                    if (absDot > bestAbsDot)
                    {
                        bestAbsDot = absDot;
                        bestShift = sh;
                        invert = dot < 0;
                    }
                }
            }

            double sign = invert ? -1.0 : 1.0;
            for (int i = 0; i < len; i++)
            {
                int j = i + bestShift;
                if (j >= 0 && j < cur.Count)
                    acc[i] += cur[j] * sign;
            }
            used++;
        }

        double maxAbs = 0.0;
        int peakIdx = refPeak;
        for (int i = 0; i < len; i++)
        {
            acc[i] /= Math.Max(1, used);
            double a = Math.Abs(acc[i]);
            if (a > maxAbs) { maxAbs = a; peakIdx = i; }
        }
        if (maxAbs < 1e-15) maxAbs = 1.0;
        var normIr = new List<double>(len);
        for (int i = 0; i < len; i++) normIr.Add(acc[i] / maxAbs);

        // 基于相干平均后的脉冲响应重算相位、群延迟与默认 STFT 网格
        var spec = new Complex[len];
        for (int i = 0; i < len; i++) spec[i] = new Complex(normIr[i], 0);
        Fourier.Forward(spec, FourierOptions.Matlab);
        int specHalf = len / 2;
        double binHz = (double)sampleRate / len;
        var grid = FrequencyCurve.CreateLogGrid();
        int kLo = Math.Max(1, (int)Math.Ceiling(40 / binHz));
        int kHi = Math.Min(specHalf - 2, (int)Math.Floor(Math.Min(16000, sampleRate * 0.42) / binHz));
        var phPts = new List<CurvePoint>();
        var gdPts = new List<CurvePoint>();
        if (kHi > kLo + 8)
        {
            var phi = new double[kHi + 1];
            double prev = 0;
            for (int k = kLo; k <= kHi; k++)
            {
                double p = Math.Atan2(spec[k].Imaginary, spec[k].Real);
                if (k > kLo) { while (p - prev > Math.PI) p -= 2 * Math.PI; while (p - prev < -Math.PI) p += 2 * Math.PI; }
                else { prev = p; }
                phi[k] = p; prev = p;
            }
            int oneK = Math.Clamp((int)Math.Round(1000 / binHz), kLo + 2, kHi - 2);
            double phi1k = phi[oneK];
            double dw = 2 * Math.PI * binHz;
            var gd = new double[kHi + 1];
            int gLo = kLo + 3, gHi = kHi - 3;
            for (int k = gLo; k <= gHi; k++)
            {
                double sum = 0;
                for (int j = -2; j <= 2; j++) sum += -(phi[k + j + 1] - phi[k + j - 1]) / (2 * dw);
                gd[k] = sum / 5 * 1000;
            }
            double gd1k = gd[oneK];
            foreach (double f in grid)
            {
                if (f < 100 || f > 10000) continue;
                int k = Math.Clamp((int)Math.Round(f / binHz), gLo, gHi);
                gdPts.Add(new CurvePoint(f, Math.Clamp(gd[k] - gd1k, -50, 50)));
                phPts.Add(new CurvePoint(f, Math.Clamp((phi[k] - phi1k) * 180 / Math.PI, -3600, 3600)));
            }
        }

        int frameLen = Math.Min(1024, len);
        int hop = Math.Max(256, frameLen / 2);
        int frames = Math.Max(1, Math.Min(32, (len - frameLen) / hop + 1));
        var freqs = new List<double>();
        for (int i = 0; i < 40; i++) freqs.Add(50 * Math.Pow(Math.Min(16000, sampleRate * 0.42) / 50.0, i / 39.0));
        var times = new List<double>();
        for (int fr = 0; fr < frames; fr++) times.Add((fr * hop + frameLen / 2 - peakIdx) * 1000.0 / sampleRate);
        var frameMag = new List<double[]>();
        for (int fr = 0; fr < frames; fr++)
        {
            var buf = new Complex[frameLen];
            int start = fr * hop;
            for (int i = 0; i < frameLen && start + i < len; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / Math.Max(1, frameLen - 1));
                buf[i] = new Complex(normIr[start + i] * w, 0);
            }
            Fourier.Forward(buf, FourierOptions.Matlab);
            var row = new double[freqs.Count];
            double fbin = (double)sampleRate / frameLen;
            for (int j = 0; j < freqs.Count; j++)
            {
                int k = Math.Clamp((int)Math.Round(freqs[j] / fbin), 1, frameLen / 2 - 1);
                row[j] = 20 * Math.Log10(Math.Max(1e-12, Complex.Abs(buf[k])));
            }
            frameMag.Add(row);
        }
        var levels = new List<List<double>>();
        for (int j = 0; j < freqs.Count; j++)
        {
            double mx = double.NegativeInfinity;
            for (int fr = 0; fr < frames; fr++) mx = Math.Max(mx, frameMag[fr][j]);
            var row = new List<double>();
            for (int fr = 0; fr < frames; fr++) row.Add(Math.Max(-60, frameMag[fr][j] - mx));
            levels.Add(row);
        }
        var decay = new DecayGrid
        {
            FrequenciesHz = freqs, TimesMs = times, LevelsDb = levels, DynamicRangeDb = 60,
            Method = $"M1 相干平均（{used} 次）"
        };

        return new AveragedTimeAnalysis
        {
            ImpulseResponse = normIr,
            ImpulsePeakIndex = peakIdx,
            PhaseDegrees = phPts,
            GroupDelayMs = gdPts,
            Decay = decay,
            Count = used
        };
    }

    /// <summary>基于已反卷积的 gated IR 计算相位、群延迟、CSD 热图。仅对同设备 M1/同步扫频有相位意义。</summary>
    public static SweepTimeAnalysis AnalyzeFromCapturedSweep(double[] captured, double[] sweep, int sampleRate, double windowMs = 120)
    {
        if (captured.Length < 1024 || sweep.Length < 1024) throw new ArgumentException("采集或扫频信号过短。");
        int nfft = SweepSignal.NextPowerOfTwo(captured.Length + sweep.Length);
        double mean = captured.Average();
        var y = new Complex[nfft]; var x = new Complex[nfft];
        for (int i = 0; i < captured.Length; i++) y[i] = new Complex(captured[i] - mean, 0);
        for (int i = 0; i < sweep.Length; i++) x[i] = new Complex(sweep[i], 0);
        Fourier.Forward(y, FourierOptions.Matlab); Fourier.Forward(x, FourierOptions.Matlab);
        double maxPower = 0; for (int i = 0; i < nfft; i++) maxPower = Math.Max(maxPower, x[i].Real * x[i].Real + x[i].Imaginary * x[i].Imaginary);
        double reg = maxPower * 1e-6 + 1e-30;
        var cross = new Complex[nfft]; var h = new Complex[nfft];
        double highCut = Math.Min(23000, sampleRate * 0.49), highFadeStart = Math.Min(sampleRate * 0.46, highCut - 1);
        for (int i = 0; i < nfft; i++)
        {
            cross[i] = y[i] * Complex.Conjugate(x[i]);
            int bin = i <= nfft / 2 ? i : nfft - i; double f = bin * (double)sampleRate / nfft;
            double mask = f < 12 ? 0 : f < 25 ? 0.5 - 0.5 * Math.Cos(Math.PI * (f - 12) / 13.0) : 1;
            if (f > highFadeStart) { double t = Math.Clamp((f - highFadeStart) / (highCut - highFadeStart), 0, 1); mask *= 0.5 + 0.5 * Math.Cos(Math.PI * t); }
            double mag2 = x[i].Real * x[i].Real + x[i].Imaginary * x[i].Imaginary;
            h[i] = cross[i] / (mag2 + reg) * mask;
        }
        Fourier.Inverse(cross, FourierOptions.Matlab); Fourier.Inverse(h, FourierOptions.Matlab);
        int corrPeak = 0; double corrMag = -1;
        for (int i = 0; i < nfft; i++) { double m = cross[i].Real * cross[i].Real + cross[i].Imaginary * cross[i].Imaginary; if (m > corrMag) { corrMag = m; corrPeak = i; } }
        int winLen = Math.Clamp((int)(sampleRate * windowMs / 1000.0), 1024, Math.Min(16384, nfft / 4));
        int searchRadius = Math.Min(nfft / 3, winLen + (int)(sampleRate * 0.012));
        int peak = corrPeak; double peakMag = -1;
        for (int off = -searchRadius; off <= searchRadius; off++)
        { int idx = (corrPeak + off + nfft) % nfft; double m = h[idx].Real * h[idx].Real + h[idx].Imaginary * h[idx].Imaginary; if (m > peakMag) { peakMag = m; peak = idx; } }
        int pre = winLen / 4;
        var seg = new Complex[winLen];
        for (int i = 0; i < winLen; i++) { int src = (peak - pre + i + nfft) % nfft; double w = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (winLen - 1)); seg[i] = h[src] * w; }
        var spectrum = (Complex[])seg.Clone(); Fourier.Forward(spectrum, FourierOptions.Matlab);
        int specHalf = winLen / 2; double binHz = (double)sampleRate / winLen;
        var grid = FrequencyCurve.CreateLogGrid();
        // magnitude dB re 1k (normalized)
        var mags = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++) { double f = grid[i]; int k = (int)Math.Round(f / binHz); k = Math.Clamp(k, 1, specHalf - 2); double m = Complex.Abs(spectrum[k]); mags.Add(new CurvePoint(f, 20 * Math.Log10(Math.Max(1e-12, m)))); }
        var magNorm = FrequencyCurve.NormalizeAt(mags);
        // unwrap phase from bin 1 upward; sample 40..16k
        int kLo = Math.Max(1, (int)Math.Ceiling(40 / binHz)), kHi = Math.Min(specHalf - 2, (int)Math.Floor(Math.Min(16000, sampleRate * 0.42) / binHz));
        var phi = new double[kHi + 1]; phi[0] = 0; double prev = 0;
        for (int k = kLo; k <= kHi; k++) { double p = Math.Atan2(spectrum[k].Imaginary, spectrum[k].Real); if (k > kLo) { while (p - prev > Math.PI) p -= 2 * Math.PI; while (p - prev < -Math.PI) p += 2 * Math.PI; } else { prev = p; } phi[k] = p; prev = p; }
        int oneK = Math.Clamp((int)Math.Round(1000 / binHz), kLo + 2, kHi - 2);
        double phi1k = phi[oneK]; double dw = 2 * Math.PI * binHz;
        // group delay with 5-bin smoothing, relative to 1 kHz
        var gd = new double[kHi + 1];
        int gLo = kLo + 3, gHi = kHi - 3;
        for (int k = gLo; k <= gHi; k++) { double sum = 0; for (int j = -2; j <= 2; j++) sum += -(phi[k + j + 1] - phi[k + j - 1]) / (2 * dw); gd[k] = sum / 5 * 1000; }
        double gd1k = gd[oneK]; var gdPts = new List<CurvePoint>();
        foreach (double f in grid) { if (f < 100 || f > 10000) continue; int k = Math.Clamp((int)Math.Round(f / binHz), gLo, gHi); gdPts.Add(new CurvePoint(f, Math.Clamp(gd[k] - gd1k, -50, 50))); }
        var phPts = new List<CurvePoint>(); foreach (double f in grid) { if (f < 100 || f > 10000) continue; int k = Math.Clamp((int)Math.Round(f / binHz), gLo, gHi); phPts.Add(new CurvePoint(f, Math.Clamp((phi[k] - phi1k) * 180 / Math.PI, -3600, 3600))); }
        // CSD: short-time FFT of gated IR, log frequencies 50..16k
        int frameLen = Math.Min(1024, winLen); int hop = Math.Max(256, frameLen / 2);
        int frames = Math.Max(1, Math.Min(32, (winLen - frameLen) / hop + 1));
        var freqs = new List<double>(); for (int i = 0; i < 40; i++) freqs.Add(50 * Math.Pow(Math.Min(16000, sampleRate * 0.42) / 50.0, i / 39.0));
        var times = new List<double>(); for (int fr = 0; fr < frames; fr++) times.Add((fr * hop + frameLen / 2 - pre) * 1000.0 / sampleRate);
        var levels = new List<List<double>>();
        var frameMag = new List<double[]>();
        for (int fr = 0; fr < frames; fr++)
        {
            var buf = new Complex[frameLen]; int start = fr * hop;
            for (int i = 0; i < frameLen && start + i < winLen; i++) { double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (frameLen - 1)); buf[i] = seg[start + i] * w; }
            Fourier.Forward(buf, FourierOptions.Matlab);
            var row = new double[freqs.Count]; double fbin = (double)sampleRate / frameLen;
            for (int j = 0; j < freqs.Count; j++) { int k = Math.Clamp((int)Math.Round(freqs[j] / fbin), 1, frameLen / 2 - 1); row[j] = 20 * Math.Log10(Math.Max(1e-12, Complex.Abs(buf[k]))); }
            frameMag.Add(row);
        }
        for (int j = 0; j < freqs.Count; j++)
        {
            double mx = double.NegativeInfinity; for (int fr = 0; fr < frames; fr++) mx = Math.Max(mx, frameMag[fr][j]);
            var row = new List<double>(); for (int fr = 0; fr < frames; fr++) row.Add(Math.Max(-60, frameMag[fr][j] - mx));
            levels.Add(row);
        }
        var decay = new DecayGrid { FrequenciesHz = freqs, TimesMs = times, LevelsDb = levels, DynamicRangeDb = 60 };
        double irPeak = seg.Max(c => Math.Abs(c.Real)); if (irPeak < 1e-15) irPeak = 1;
        var ir = seg.Select(c => c.Real / irPeak).ToList();
        int irPeakIndex = 0; double irPeakVal = 0; for (int i = 0; i < ir.Count; i++) if (Math.Abs(ir[i]) > irPeakVal) { irPeakVal = Math.Abs(ir[i]); irPeakIndex = i; }
        return new SweepTimeAnalysis { MagnitudeDb = magNorm, PhaseDegrees = phPts, GroupDelayMs = gdPts, Decay = decay, ImpulseResponse = ir, ImpulsePeakIndex = irPeakIndex };
    }

    /// <summary>
    /// 从 IR 主峰起向后滑动等长的单边分析窗。最后一帧必须有完整实测样本，
    /// 不把补零当作实测时长。频率下限按有效长度至少两个周期约束。
    /// </summary>
    public static DecayGrid ComputeCumulativeSpectralDecay(
        IReadOnlyList<double> impulseResponse,
        int peakIndex,
        int sampleRate,
        double timeSpanMs = 5.0,
        double dynamicRangeDb = 40.0,
        int timeSlices = 56,
        int freqPoints = 180,
        double fMin = 20.0,
        double fMax = 20000.0,
        bool normalizePerFrequency = false,
        double? windowMs = null,
        bool denseOnset = false)
    {
        static DecayGrid Empty() => new() { Method = "脉冲长度、采样率或频率范围不足，无法计算衰减" };
        if (impulseResponse == null || sampleRate is < 8000 or > 384000 ||
            peakIndex < 0 || peakIndex >= impulseResponse.Count ||
            !double.IsFinite(timeSpanMs) || timeSpanMs <= 0 || !double.IsFinite(dynamicRangeDb) ||
            !double.IsFinite(fMin) || !double.IsFinite(fMax) ||
            windowMs.HasValue && (!double.IsFinite(windowMs.Value) || windowMs.Value <= 0)) return Empty();

        dynamicRangeDb = Math.Clamp(dynamicRangeDb, 20, 80);
        fMin = Math.Max(15, fMin);
        fMax = Math.Min(sampleRate * .46, fMax);
        if (fMin >= fMax) return Empty();
        int available = impulseResponse.Count - peakIndex;
        int span = Math.Min((int)Math.Round(Math.Min(timeSpanMs, 100) * sampleRate / 1000), available * 2 / 3);
        if (span < 4) return Empty();
        // 末尾的半余弦窗占 1/8，按其等效时长（半权）保守选取最低频率。
        double desired = windowMs ?? Math.Max(15, 2000 / fMin * 16 / 15);
        int length = Math.Min(available - span, (int)Math.Ceiling(Math.Min(desired, 160) * sampleRate / 1000));
        if (length < 16) return Empty();
        int fade = Math.Max(2, length / 8);
        fMin = Math.Max(fMin, 2.0 * sampleRate / (length - fade * .5));
        if (fMin >= fMax) return Empty();

        timeSlices = Math.Min(span + 1, Math.Clamp(timeSlices, 2, 100));
        freqPoints = Math.Clamp(freqPoints, 16, 240);
        // 时间标签是前沿升到满幅的时刻，t=0 不会削掉主峰。
        int rise = Math.Max(2, (int)Math.Round(sampleRate * .00025));
        int windowLength = rise + length;
        int nfft = SweepSignal.NextPowerOfTwo(Math.Max(1024, 2 * windowLength));
        double scale = 0;
        for (int i = Math.Max(0, peakIndex - rise); i < peakIndex + span + length; i++)
        {
            double sample = impulseResponse[i];
            if (!double.IsFinite(sample)) return Empty();
            scale = Math.Max(scale, Math.Abs(sample));
        }
        if (scale == 0) return Empty();
        var weights = new double[windowLength];
        Array.Fill(weights, 1.0);
        for (int i = 0; i < rise; i++)
            weights[i] = .5 - .5 * Math.Cos(Math.PI * i / rise);
        for (int i = 0; i < fade; i++)
            weights[windowLength - 1 - i] = .5 - .5 * Math.Cos(Math.PI * i / (fade - 1));

        var freqs = new List<double>(freqPoints);
        for (int i = 0; i < freqPoints; i++)
            freqs.Add(fMin * Math.Pow(fMax / fMin, (double)i / (freqPoints - 1)));

        // 仅报告主图采用两段时间轴。40 ms、81 片时，0–4 ms 每毫秒 11 个间隔，
        // 后段每毫秒 1 个间隔。短记录最多把前半段用作密集区。
        int intervals = timeSlices - 1;
        double onset = Math.Min(sampleRate * .004, span * .5);
        int split = denseOnset && intervals > 1
            ? Math.Clamp((int)Math.Round(intervals * .55), 1, intervals - 1)
            : 0;
        int previousShift = -1;
        var times = new List<double>(timeSlices);
        var rawSlices = new double[timeSlices][];
        double fbin = (double)sampleRate / nfft;
        double bw = Math.Pow(2, 1.0 / 48);
        var buf = new Complex[nfft];
        for (int k = 0; k < timeSlices; k++)
        {
            double offset = split == 0 ? span * (double)k / intervals
                : k <= split ? onset * k / split
                : onset + (span - onset) * (k - split) / (intervals - split);
            // 不插值频谱。选取最近的实测样点，并给后续每个切片至少留一个样点。
            int shift = Math.Clamp((int)Math.Round(offset), previousShift + 1, span - (intervals - k));
            previousShift = shift;
            times.Add(shift * 1000.0 / sampleRate);
            int start = peakIndex + shift - rise;
            Array.Clear(buf);
            for (int i = Math.Max(0, -start); i < windowLength; i++)
                buf[i] = new Complex(impulseResponse[start + i] / scale * weights[i], 0);
            Fourier.Forward(buf, FourierOptions.Matlab);

            // 按对数频带和 FFT 频格实际交集积分，避免低频整排重复取相同的三个格子。
            var slice = new double[freqPoints];
            for (int j = 0; j < freqPoints; j++)
            {
                double center = freqs[j] / fbin;
                double halfWidth = Math.Max(.5, center * (bw - 1 / bw) * .5);
                double lo = center - halfWidth, hi = center + halfWidth;
                double power = 0;
                for (int b = (int)Math.Floor(lo + .5); b < hi + .5; b++)
                {
                    double width = Math.Min(b + .5, hi) - Math.Max(b - .5, lo);
                    power += width * (buf[b].Real * buf[b].Real + buf[b].Imaginary * buf[b].Imaginary);
                }
                slice[j] = 10 * Math.Log10(Math.Max(1e-24, power / (hi - lo)));
            }
            rawSlices[k] = slice;
        }

        double globalPeak = double.NegativeInfinity;
        if (!normalizePerFrequency)
        {
            for (int j = 0; j < freqPoints; j++)
                for (int k = 0; k < timeSlices; k++) globalPeak = Math.Max(globalPeak, rawSlices[k][j]);
            if (!double.IsFinite(globalPeak)) globalPeak = 0;
        }

        var levels = new List<List<double>>(freqPoints);
        for (int j = 0; j < freqPoints; j++)
        {
            double refDb = globalPeak;
            if (normalizePerFrequency)
            {
                refDb = double.NegativeInfinity;
                for (int k = 0; k < timeSlices; k++) refDb = Math.Max(refDb, rawSlices[k][j]);
                if (!double.IsFinite(refDb)) refDb = 0;
            }
            var row = new List<double>(timeSlices);
            for (int k = 0; k < timeSlices; k++)
                row.Add(refDb <= -239.99 ? -dynamicRangeDb : Math.Clamp(rawSlices[k][j] - refDb, -dynamicRangeDb, 0.0));
            levels.Add(row);
        }

        return new DecayGrid
        {
            FrequenciesHz = freqs,
            TimesMs = times,
            LevelsDb = levels,
            DynamicRangeDb = dynamicRangeDb,
            Method = $"CSD 等长滑窗 {length * 1000.0 / sampleRate:0.##} ms · FFT {nfft} · {times[^1]:0.##} ms / {timeSlices} 切片 · {fMin:0.#}–{fMax:0.#} Hz · {(normalizePerFrequency ? "各频点峰值归一" : "全局峰值归一")}"
        };
    }
}
