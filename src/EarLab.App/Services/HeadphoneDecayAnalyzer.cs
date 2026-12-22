using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>仅分析可用 M1 脉冲的相对频谱残留，不从频响曲线或已有低分辨率图反推时域。</summary>
public static class HeadphoneDecayAnalyzer
{
    // 窗长与边沿会改变可见的山脊。下方数值用于筛选可复核的残留，并非听觉阈值。
    // REW, Waterfall Graph — https://www.roomeqwizard.com/help/help/html/graph_waterfall.html
    // RTINGS, The Waterfall Illusion — https://www.rtings.com/headphones/learn/research/csd-testing
    // Toole & Olive, AES 2487 — https://aes.org/publications/elibrary/elibrary-page/?id=4915
    private sealed record Ear(ChannelSide Side, IReadOnlyList<double> Ir, int Peak, int Rate)
    {
        public double TailMs => (Ir.Count - Peak) * 1000.0 / Rate;
        public string Label => Side == ChannelSide.Left ? "左耳" : "右耳";
    }

    public static HeadphoneDecayReport? Analyze(IReadOnlyList<MeasurementResult> valid)
    {
        var ears = new List<Ear>(2);
        foreach (var m in valid.OfType<MeasurementResult>().OrderByDescending(m => m.Timestamp))
        {
            if (m.Side is not (ChannelSide.Left or ChannelSide.Right) || m.ModeCode != "M1" ||
                m.Clipping || ears.Any(e => e.Side == m.Side)) continue;
            var ir = CsdInput.For(m);
            if (ir.Count == 0) continue;
            var ear = new Ear(m.Side, ir, m.ImpulsePeakIndex, CsdInput.SampleRate(m));
            if (ear.TailMs >= 3) ears.Add(ear);
        }
        if (ears.Count == 0) return null;
        var (high, highSummary, highHz, highSettled) = AnalyzeBand(ears, false);
        if (high == null) return null;
        var (bass, bassSummary, bassHz, bassSettled) = AnalyzeBand(ears, true);
        // 整幅图共用长窗和一条时间轴。不能把短窗的 5 ms 横向拉伸或拼在长窗上。
        var waterfall = bass == null ? high : BuildGrid(ears, bass.TimesMs[^1], 81, 240,
            bass.FrequenciesHz[0], high.FrequenciesHz[^1], Math.Min(38, ears.Min(e => e.TailMs)-bass.TimesMs[^1]-.15),
            denseOnset: true);
        string source = (ears.Count == 1 ? $"仅{ears[0].Label}" : "左右取较大残留") + " · 各频点峰值归一";
        return new(source, high, bass, highSummary, bassSummary)
        {
            HighSettled = highSettled, BassSettled = bassSettled,
            WaterfallGrid = waterfall ?? high, HighResonanceHz = highHz, BassResonanceHz = bassHz
        };
    }

    private static (DecayGrid? Grid, string Text, double? ResonantHz, bool Settled) AnalyzeBand(List<Ear> ears, bool bass)
    {
        // 双耳只比较共同支持的时间与频率范围，缺失的尾部不补零。
        double available = ears.Min(e => e.TailMs);
        double span = bass ? Math.Min(40, Math.Floor(available * .48)) : Math.Min(5, Math.Floor(available * .5));
        double window = Math.Min(bass ? 38 : 15, available - span - .15);
        // 两周期加上尾部半余弦窗的余量。过窄的低频范围不足以区分局部峰与背景。
        double minHz = Math.Max(bass ? 60 : 200, Math.Ceiling(2150 / window));
        double maxHz = Math.Min(bass ? 300 : 10000, Math.Floor(ears.Min(e => e.Rate) * .46));
        if (bass && (span < 15 || minHz > 150)) return (null, "峰后记录太短，低频拖尾无法判断", null, false);
        if (maxHz < minHz * 2) return (null, "有效频带过窄，无法判断拖尾", null, false);

        var combined = BuildGrid(ears,span,41,bass ? 81 : 161,minHz,maxHz,window);
        if (combined == null) return (null, "有效脉冲不足，无法判断拖尾", null, false);
        var text = Describe(combined, ears, bass, out double? resonance, out bool settled);
        return (combined, text, resonance, settled);
    }

    private static DecayGrid? BuildGrid(List<Ear> ears, double span, int slices, int bins,
        double minHz, double maxHz, double window, bool denseOnset = false)
    {
        DecayGrid? combined = null;
        foreach (var ear in ears)
        {
            var grid = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ear.Ir, ear.Peak, ear.Rate,
                span, 40, slices, bins, minHz, maxHz, normalizePerFrequency: true, windowMs: window,
                denseOnset: denseOnset);
            if (grid.LevelsDb.Count == 0) return null;
            if (combined == null) { combined = grid; continue; }
            for (int j = 0; j < grid.LevelsDb.Count; j++)
            {
                var row = combined.LevelsDb[j];
                // 不同采样率下实际时刻会相差不足一个采样点，插值到第一耳的时轴。
                int k = 1;
                for (int i = 0; i < row.Count; i++)
                {
                    double t = combined.TimesMs[i];
                    while (k + 1 < grid.TimesMs.Count && grid.TimesMs[k] < t) k++;
                    double fraction = Math.Clamp((t - grid.TimesMs[k - 1]) / (grid.TimesMs[k] - grid.TimesMs[k - 1]), 0, 1);
                    var other = grid.LevelsDb[j];
                    row[i] = Math.Max(row[i], other[k - 1] + fraction * (other[k] - other[k - 1]));
                }
            }
        }
        if (combined != null && ears.Count == 2) combined.Method += " · 左右逐点取较大残留";
        return combined;
    }

    private static string Describe(DecayGrid grid, List<Ear> ears, bool bass, out double? resonance, out bool settled)
    {
        settled = false;
        var rows = grid.LevelsDb;
        int last = grid.TimesMs.Count - 1;
        int at = (int)Math.Round(last * .6);
        double time = grid.TimesMs[at];
        int ridge = -1;
        double strongest = .35;
        for (int j = 1; j < rows.Count - 1; j++)
        {
            // 要求相邻频带及连续多个时间切片同时存在。不能把单点或相对归一后的底噪当成振铃。
            if (rows[j][at] < -24) continue;
            int hits = 0;
            for (int i = at / 2; i <= at; i++)
                if (rows[j - 1][i] > -27 && rows[j][i] > -24 && rows[j + 1][i] > -27) hits++;
            if (hits < .85 * (at - at / 2 + 1)) continue;
            foreach (var ear in ears)
            {
                double score = SustainedTone(ear, grid.FrequenciesHz[j], bass, time);
                if (score > strongest) { strongest = score; ridge = j; }
            }
        }
        // 听感解读复用同一次判读的频率，不通过解析文案或亮度最高的像素重新猜测。
        resonance = ridge < 0 ? null : grid.FrequenciesHz[ridge];
        string Drop(double value) => value <= -39.95 ? "≥40" : $"{-value:0}";
        if (ridge >= 0)
        {
            double f = grid.FrequenciesHz[ridge];
            string label = f >= 1000 ? $"{f / 1000:0.0}kHz" : $"{f:0}Hz";
            string level = rows[ridge][at] > -.5 ? "仍接近峰值" : $"低于峰值{Drop(rows[ridge][at])}dB";
            return $"约{label} 有持续余振，{time:0.#}ms {level}";
        }

        var late = rows.Select(r => r[at]).Order().ToArray();
        double median = late[late.Length / 2];
        settled = median <= -20 && late[(int)(late.Length * .9)] <= -20 && time >= (bass ? 18 : 2.5);
        string trend = median > -20 ? "残留偏多，来源未明" :
            late[(int)(late.Length * .9)] > -20 ? "局部仍有残留" :
            time < (bass ? 18 : 2.5) ? "短窗内多数频段已减弱" :
            bass ? "未见明显持续拖尾" : "未见明显持续振铃";
        return $"{trend}  ·  {time:0.#} ms 后中位降幅 {Drop(median)} dB";
    }

    // 分两段独立检查同一频率的正弦投影占总能量的比例。每段至少两个周期，
    // 一段有脉冲、另一段安静，或只剩宽带噪声时，不给出确定的振铃频率。
    private static double SustainedTone(Ear ear, double hz, bool bass, double time)
    {
        int length = (int)Math.Ceiling(ear.Rate * Math.Max(2 / hz, bass ? .018 : .0018));
        // 从判读时刻的 1/4 处起算，避开起始的直接脉冲。
        int start = ear.Peak + (int)Math.Round(ear.Rate * time / 4000);
        double reference = Math.Abs(ear.Ir[ear.Peak]);
        if (start + 2 * length > ear.Ir.Count) return 0;
        // 第二组窗口采用不同长度、稍后起算，且至少两周期。两组必须各自通过同频检查。
        int extra = Math.Max(1,length/8);
        if (start + 2*length + 3*extra > ear.Ir.Count) return 0;
        double first = ProjectionScore(ear,hz,start,length,reference);
        return first <= .35 ? 0 : Math.Min(first,ProjectionScore(ear,hz,start+extra,length+extra,reference));
    }

    private static double ProjectionScore(Ear ear,double hz,int start,int length,double reference)
    {
        var (sin, cos) = Math.SinCos(2 * Math.PI * hz / ear.Rate);
        double firstPower = 0;
        double score = 1;
        for (int part = 0; part < 2; part++)
        {
            double re = 0, im = 0, energy = 0, c = 1, s = 0;
            for (int i = 0; i < length; i++)
            {
                double x = ear.Ir[start++] / reference;
                re += c * x; im += s * x; energy += x * x;
                (c, s) = (c * cos - s * sin, s * cos + c * sin);
            }
            if (energy < length * 1e-10) return 0;
            double power = re*re + im*im;
            // 稳态工频、风扇声等窄带背景也能有很高的正弦相关性。
            // 后半段须有明确衰减，同时两段都须显著高于数值噪声。
            if (part == 0) firstPower = power;
            else if (power >= firstPower * .80) return 0;
            score = Math.Min(score, 2 * power / (length * energy));
        }
        return score;
    }
}
