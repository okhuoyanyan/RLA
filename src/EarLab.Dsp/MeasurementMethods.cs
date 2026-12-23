using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace EarLab.Dsp;

public static partial class ResponseAnalysis
{
    internal static void ValidateSweep(double[] captured, double[] sweep, int sampleRate, double windowMs)
    {
        if (sampleRate is < 8000 or > 768000 || !double.IsFinite(windowMs) || windowMs <= 0)
            throw new ArgumentException("采样率或分析窗长度无效。");
        if (captured.Length < 1024 || sweep.Length < 1024) throw new ArgumentException("采集或扫频信号过短。");
        if (sweep.Any(v => !double.IsFinite(v)) || captured.Any(v => !double.IsFinite(v))
            || !sweep.Any(v => Math.Abs(v) > 1e-12))
            throw new ArgumentException("扫频参考为空或输入包含无效样点。");
    }

    // Müller & Massarani, JAES 49(6), 2001，音响及耳机使用同一正则化反卷积。
    // Harris, Proc. IEEE 66(1), 1978. 以下窗宽和边缘比例为工程选择。
    // 常规窗主峰位于 1/4，保留峰和早期响应的相对增益，避免全段 Hann 抬高后续反射。
    // 过采样频谱仅减小频格量化误差，不提升真实分辨率。
    internal static List<CurvePoint> GatedMagnitude(Complex[] ir, int peak, int length, int fs,
        Complex[] referenceTransfer) =>
        GatedMagnitude(ir, peak, length, fs, referenceTransfer, 0, out _);

    internal static List<CurvePoint> GatedMagnitude(Complex[] ir, int peak, int length, int fs,
        Complex[] referenceTransfer, int bassHalf, out bool extendedBassWindow)
    {
        extendedBassWindow = false;
        // 同一激励作数字直通，其估计响应 M|X|²/(|X|²+ε) 并非平坦。两者在相同窗下
        // 用幅值比归一，只校正处理链对直通产生的幅值偏置，不能消除窗泄漏或还原截断尾音。
        Fourier.Inverse(referenceTransfer, FourierOptions.Matlab);
        (Complex[], Complex[]) Spectra(int size, int pre)
        {
            int bins = SweepSignal.NextPowerOfTwo(4 * size);
            var signal = new Complex[bins];
            var direct = new Complex[bins];
            int edge = Math.Max(1, size / 8);
            for (int i = 0; i < size; i++)
            {
                int offset = i - pre + ir.Length;
                int dist = Math.Min(i, size - 1 - i);
                double weight = dist >= edge ? 1 : .5 - .5 * Math.Cos(Math.PI * dist / edge);
                signal[i] = ir[(peak + offset) % ir.Length] * weight;
                direct[i] = referenceTransfer[offset % ir.Length] * weight;
            }
            Fourier.Forward(signal, FourierOptions.Matlab);
            Fourier.Forward(direct, FourierOptions.Matlab);
            return (signal, direct);
        }
        var (gated, reference) = Spectra(length, length / 4);
        int fft = gated.Length;
        double Read(Complex[] values, double hz)
        {
            double bin = hz * values.Length / fs;
            int k = (int)bin;
            double t = bin - k;
            return (1 - t) * values[k].Magnitude + t * values[k + 1].Magnitude;
        }
        // 扫频两端淡入淡出，特别是低音炮参考在带外很弱。在可用带宽内重建显示网格，
        // 不在不支持的端点上重复数据，内部缺口保留给覆盖检查。
        double first = 20, last = Math.Min(20000, fs * .46);
        while (first < last && Read(reference, first) < .5) first += fs / (double)fft;
        while (last > first && Read(reference, last) < .5) last -= fs / (double)fft;
        if (last <= first) return new();
        var grid = FrequencyCurve.CreateLogGrid(fMin: first, fMax: last);
        // 用实际求值的 1 kHz 替代距离最近的显示点，避免两个频点的插值整体平移曲线。
        double anchor = last >= 1000 ? 1000 : 80;
        if (first < anchor && last > anchor)
            grid[Enumerable.Range(0, grid.Length).MinBy(i => Math.Abs(grid[i] - anchor))] = anchor;
        // 保留 480 点和边界两侧最近的旧点。优先从报告区间外挪一个点，
        // 边界值与其余点一样直接读取门控频谱，不从显示曲线外推。
        void IncludeBoundary(double hz, bool lower)
        {
            if (hz < first || hz > last || Read(reference, hz) < .5) return;
            // 对数网格转换回 Hz 时端点可能有浮点舍入误差。
            if (hz == first) { grid[0] = hz; return; }
            if (hz == last) { grid[^1] = hz; return; }
            int index = Array.BinarySearch(grid, hz);
            if (index >= 0) return;
            int right = ~index;
            int slot = lower ? right - 2 : right + 1;
            if (slot <= 0 || slot >= grid.Length - 1 || grid[slot] == anchor)
                slot = lower ? right + 1 : right - 2;
            grid[slot] = hz;
            Array.Sort(grid);
        }
        IncludeBoundary(100, true);
        IncludeBoundary(8000, false);
        var mag = new List<CurvePoint>(grid.Length);
        foreach (double f in grid)
        {
            double baseline = Read(reference, f);
            if (baseline < .5) continue; // 参考损失超过约 6 dB 时不放大弱激励。
            double gain = Read(gated, f);
            mag.Add(new CurvePoint(f, 20 * Math.Log10(Math.Max(1e-12, gain / baseline))));
        }
        if (mag.Count < 2) return new();
        // 耳机 M1 沿用原网格和原窗 1 kHz 锚点。60–100 Hz 在 dB 域按升余弦过渡。
        if (bassHalf > 0 && mag[0].Frequency < 100 && mag.Any(p => p.Frequency == 1000))
        {
            var (bass, bassReference) = Spectra(2 * bassHalf, bassHalf);
            for (int i = 0; i < mag.Count && mag[i].Frequency < 100; i++)
            {
                double f = mag[i].Frequency;
                double baseline = Read(bassReference, f);
                if (baseline < .5) continue;
                double db = 20 * Math.Log10(Math.Max(1e-12, Read(bass, f) / baseline));
                double blend = f <= 60 ? 0 : .5 - .5 * Math.Cos(Math.PI * (f - 60) / 40);
                mag[i] = new CurvePoint(f, db + blend * (mag[i].ValueDb - db));
                extendedBassWindow = true;
            }
        }
        return FrequencyCurve.NormalizeAt(mag, mag[^1].Frequency >= 1000 ? 1000 : 80);
    }

    /// <summary>已知参考序列的离线带限重采样。对称核以原样点时刻为中心，无额外滤波延时。
    /// 只补偿标称采样率差异，不修复异步时钟漂移。J.O. Smith, Windowed Sinc Interpolation.</summary>
    public static double[] ResampleReference(double[] signal, int sourceRate, int targetRate)
    {
        if (sourceRate is < 8000 or > 384000 || targetRate is < 8000 or > 384000 ||
            signal.Length == 0 || signal.Any(x => !double.IsFinite(x)))
            throw new ArgumentException("重采样参考或采样率无效。");
        if (sourceRate == targetRate) return signal.ToArray();
        double ratio = (double)targetRate / sourceRate;
        double cutoff = .96 * Math.Min(1.0, ratio);
        int radius = (int)Math.Ceiling(48 / cutoff);
        var result = new double[checked((int)Math.Round(signal.Length * ratio))];
        // 整数采样率只有有限种分数延时。对常见的 44.1/48k 复用系数。
        var cache = new Dictionary<int, double[]>();
        for (int i = 0; i < result.Length; i++)
        {
            long numerator = (long)i * sourceRate;
            int center = (int)(numerator / targetRate), remainder = (int)(numerator % targetRate);
            if (!cache.TryGetValue(remainder, out var kernel))
            {
                kernel = new double[2 * radius + 1];
                double sum = 0;
                for (int j = -radius; j <= radius; j++)
                {
                    double x = j - (double)remainder / targetRate;
                    if (Math.Abs(x) >= radius) continue;
                    double a = Math.PI * x;
                    double sinc = x == 0 ? cutoff : Math.Sin(cutoff * a) / a;
                    double blackman = .42 + .5 * Math.Cos(a / radius) + .08 * Math.Cos(2 * a / radius);
                    sum += kernel[j + radius] = sinc * blackman;
                }
                for (int j = 0; j < kernel.Length; j++) kernel[j] /= sum;
                if (cache.Count < 1024) cache[remainder] = kernel;
            }
            double value = 0;
            int end = Math.Min(radius, signal.Length - 1 - center);
            for (int j = Math.Max(-radius, -center); j <= end; j++) value += signal[center + j] * kernel[j + radius];
            result[i] = value;
        }
        return result;
    }

    /// <summary>同位重复相位稳定性。移除各自主峰整数延迟，保留极性差和亚样点抖动。
    /// 圆标准差见 Mardia &amp; Jupp, Directional Statistics，亦见 scipy.stats.circstd。
    /// 取 100–8k 等对数频点的 P95，仅描述本次样本。共同有效点不足时不输出。</summary>
    public static double? RepeatPhaseSpreadP95(IReadOnlyList<(IReadOnlyList<double> Ir, int PeakIndex)> captures, int fs)
    {
        if (captures.Count < 2 || fs < 18000 || captures.Any(c => c.Ir.Count < 512 ||
            c.Ir.Count != captures[0].Ir.Count || c.PeakIndex < 0 || c.PeakIndex >= c.Ir.Count ||
            c.Ir.Any(x => !double.IsFinite(x)))) return null;
        int n = SweepSignal.NextPowerOfTwo(captures[0].Ir.Count);
        var bins = FrequencyCurve.CreateLogGrid(180, 100, 8000).Select(f => (int)Math.Round(f * n / fs)).Distinct().ToArray();
        var sums = new Complex[bins.Length];
        var counts = new int[sums.Length];
        var buffer = new Complex[n];
        foreach (var (ir, peak) in captures)
        {
            Array.Clear(buffer);
            for (int i = 0; i < ir.Count; i++) buffer[(i - peak + n) % n] = ir[i];
            Fourier.Forward(buffer, FourierOptions.Matlab);
            double max = bins.Max(i => buffer[i].Magnitude);
            if (!(max > 1e-12)) return null;
            for (int j = 0; j < bins.Length; j++)
            {
                Complex v = buffer[bins[j]];
                // 工程保护：低于本次带内峰值 40 dB 的深谷不参与。
                if (v.Magnitude < max * .01) continue;
                sums[j] += v / v.Magnitude;
                counts[j]++;
            }
        }
        var degrees = sums.Where((_, i) => counts[i] == captures.Count)
            .Select(v => Math.Sqrt(-2 * Math.Log(Math.Clamp(v.Magnitude / captures.Count, 1e-15, 1))) * 180 / Math.PI)
            .Order().ToArray();
        return degrees.Length < .8 * bins.Length ? null : degrees[(int)Math.Ceiling(.95 * degrees.Length) - 1];
    }
}
