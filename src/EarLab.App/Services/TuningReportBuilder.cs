using System.Text;
using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed record BandInspection(
    string Label,
    string RangeLabel,
    double SignedBiasDb,
    double RmsDb,
    string Commentary);

/// <summary>对外展示的听感线索和对应证据。图像、离线网页与纯文本使用同一顺序。</summary>
public sealed record ListeningInsight(string Label, string Text, string Evidence, string Icon = "wave")
{
    public double? DeltaDb { get; init; }
    public string? Reading { get; init; }
    public double? MarkerHz { get; init; }
    public string? SliderId { get; init; }
    public string ValueLabel => DeltaDb is double db ? $"{db:+0.0;-0.0;0.0} dB" : Reading ?? "";
}

public sealed record HeadphoneDecayReport(string SourceLabel, DecayGrid? HighGrid, DecayGrid? BassGrid,
    string HighConclusion, string BassConclusion)
{
    public double? HighResonanceHz { get; init; }
    public double? BassResonanceHz { get; init; }
    public DecayGrid? WaterfallGrid { get; init; }
    public bool HighSettled { get; init; }
    public bool BassSettled { get; init; }

    // 只陈述测得的余振，不将耳机脉冲衰减当作房间混响时间或主观音质评分。
    public string Summary
    {
        get
        {
            static string Frequency(double hz) => hz < 1000 ? $"{hz:0} Hz" : $"{hz / 1000:0.##} kHz";
            string low = BassGrid == null ? "低频记录不足" :
                BassResonanceHz is double bass ? $"约 {Frequency(bass)} 有持续余振" :
                BassGrid.TimesMs.LastOrDefault() < 29.95 ? "低频记录较短" :
                BassSettled ? "低频未见明显拖尾" : "低频仍有残留，来源未明";
            string high = HighResonanceHz is double treble ? $"约 {Frequency(treble)} 有持续余振" :
                HighSettled ? "中高频未见明显振铃" :
                HighGrid?.TimesMs.LastOrDefault() < 4.15 ? "中高频记录较短" : "中高频仍有残留，来源未明";
            return $"{low}   ·   {high}";
        }
    }
}

public sealed class HeadphoneInspectionSummary
{
    public HeadphoneDecayReport? DecayReport { get; init; }
    public IReadOnlyList<ListeningInsight> Highlights { get; init; } = [];
    public IReadOnlyList<ListeningInsight> DecayInsights { get; init; } = [];
    public string DecayHeadline => DecayReport?.Summary ?? "";
    public bool HasLeft { get; init; }
    public bool HasRight { get; init; }
    public bool HasAny => HasLeft || HasRight;
    public bool HasBoth => HasLeft && HasRight;
    public string TargetName { get; init; } = "未选择";
    public string TargetGroup { get; init; } = "";
    public string TargetSummary { get; init; } = "";
    public List<CurvePoint>? TargetCurve { get; init; }
    public List<CurvePoint>? LeftCurve { get; init; }
    public List<CurvePoint>? RightCurve { get; init; }
    public List<CurvePoint>? AvgCurve { get; init; }
    public double? OverallWeightedRmsDb { get; init; }
    public double? ChannelDiffAllDb { get; init; }
    public double? ChannelDiffLowDb { get; init; }
    public double? ChannelDiffMidDb { get; init; }
    public double? ChannelDiffHighDb { get; init; }
    public string ChannelVerdict { get; init; } = "缺一侧实测，无法评估";
    public double? PeakDbfs { get; init; }
    public double? SnrDb { get; init; }
    public double? SubBassRollOffDb { get; init; }
    public double? TreblePeakDiffDb { get; init; }
    public double? TreblePeakHz { get; init; }
    public double? FeatureHz { get; init; }
    public double? FeatureDeltaDb { get; init; }
    public string SignatureTitle { get; init; } = "等待实测数据";
    public string SignatureHeadline { get; init; } = "";
    public string ListeningAdvice { get; init; } = "";
    public List<BandInspection> Bands { get; init; } = new();
    public double? RepeatabilitySpreadDb { get; init; }
    public int CandidateCount { get; init; }
    public string Model { get; init; } = "";
    public string Conditions { get; init; } = "";
    public string Timing { get; init; } = "";
    public string ChannelLabel => HasBoth ? "双耳平均" : HasLeft ? "左耳" : HasRight ? "右耳" : "无实测";
    public string MatchLabel => CandidateCount > 0 ? $"{CandidateCount} 条{TargetGroup}中最接近" : TargetGroup;
}

public static class TuningReportBuilder
{
    private static bool IsUsable(MeasurementResult? m) =>
        m is { HasSignal: true, Clipping: false, Quality: "Good" or "Usable", SmoothCalibrated.Count: > 1 }
        && FrequencyCurve.EnsureSorted(m.SmoothCalibrated).Count > 1;

    public static HeadphoneInspectionSummary Inspect(EarLabSession session) => Inspect(session,false);

    public static HeadphoneInspectionSummary Inspect(EarLabSession session,bool overEar) =>
        Inspect(session, overEar, null);

    // 切换参考库时复用当前报告同一组脉冲的计算结果。
    internal static HeadphoneInspectionSummary Inspect(EarLabSession session, bool overEar, HeadphoneDecayReport? sameCapture)
    {
        string group = overEar ? "头戴参考" : "入耳参考";
        var name = session.HeadphoneName?.Trim();
        if (string.IsNullOrEmpty(name) || name == "我的耳机") name = session.ProjectName?.Trim();
        if (string.IsNullOrEmpty(name) || name == "未命名项目") name = "未命名耳机";
        name = new string(name.Where(c => !char.IsControl(c)).ToArray());
        var valid = new[] { session.Left, session.Right }.OfType<MeasurementResult>().Where(IsUsable).ToList();
        if (valid.Count == 0) return new() { Model = name, TargetGroup = group, TargetName = "暂无有效频响" };

        var left = IsUsable(session.Left) ? Norm24(session.Left!.SmoothCalibrated) : null;
        var right = IsUsable(session.Right) ? Norm24(session.Right!.SmoothCalibrated) : null;
        var curves = valid.Select(m => FrequencyCurve.EnsureSorted(m.SmoothCalibrated)).ToList();
        var lo = curves.Max(c => c[0].Frequency);
        var hi = curves.Min(c => c[^1].Frequency);
        if (lo>1000 || hi<1000 || hi<=lo)
            return new() { Model=name, TargetGroup=group, TargetName="频带未覆盖 1 kHz 对齐点" };
        var avg = AverageCurves(valid, m => m.SmoothCalibrated)!;
        left?.RemoveAll(p => p.Frequency < lo - 0.001 || p.Frequency > hi + 0.001);
        right?.RemoveAll(p => p.Frequency < lo - 0.001 || p.Frequency > hi + 0.001);
        avg.RemoveAll(p => p.Frequency < lo - 0.001 || p.Frequency > hi + 0.001);
        static bool HasCalibration(MeasurementResult m) => !string.IsNullOrWhiteSpace(m.CalibrationName) && m.CalibrationName != "未校准";
        bool calibrated = valid.All(HasCalibration) && (valid.All(m => m.IsStereoCapture)
            || valid.Select(m => m.CalibrationName).Distinct().Count() == 1);
        string calibrationLabel = valid.Any(m => m.IsStereoCapture) ?
            string.Join("  /  ",valid.Select(m => (m.Side == ChannelSide.Left ? "左" : "右") + (HasCalibration(m) ? "已校准" : "未校准")))
            : calibrated ? "已校准" : "校准不完整";
        double? Pair(double a, double b) => left != null && right != null && lo <= a && hi >= b
            ? ChannelDiffRms(left, right, a, b) : null;
        var pair = Pair(100,8000);
        // 与旧版相同的 1/24 倍频程处理、1 kHz 对齐、30 Hz–10 kHz 加权口径。
        // 报告窗口独立选择耳机类型，绝不读取调音目标。
        var candidates = session.Targets
            .Where(t => t.Group == group && t.Points.Count >= 10 && lo <= 30 && hi >= 10000 && calibrated)
            .Select(t => (Target:t, Curve:FrequencyCurve.NormalizeAt(t.Points)))
            .Where(x => x.Curve.Count >= 10 && x.Curve[0].Frequency <= 30 && x.Curve[^1].Frequency >= 10000)
            .Select(x => (x.Target, x.Curve, Error:EqOptimizer.WeightedRmsDb(avg,x.Curve)))
            .Where(x => double.IsFinite(x.Error)).OrderBy(x => x.Error).ToList();
        var best = candidates.FirstOrDefault();
        var reason = !calibrated ? "缺少一致的校准记录" : lo > 30 || hi < 10000 ? "实测未覆盖 30 Hz–10 kHz" : "库中没有可比的" + group;
        var bands = new List<BandInspection>();
        IReadOnlyList<ListeningInsight> highlights = [];
        string title = "原机频响", headline = reason;
        double? peak = null, peakHz = null, featureHz = null, featureDelta = null;
        if (best.Curve != null)
        {
            (title, highlights) = TonalHighlights.Analyze(avg, best.Curve, left, right);
            (featureHz, featureDelta, peakHz, peak) = FindFeatures(avg, best.Curve, left, right, highlights);
            headline = $"相对 {best.Target.Name} 的听感倾向";
        }
        else if (lo <= 60 && hi >= 8000)
        {
            // 不能可靠匹配时只描述实测形状。耳道增益不代表听感亮度。
            foreach (var (label,range,a,b) in new[] {
                ("低频","60–200 Hz",60,200),("中低频","200–500 Hz",200,500),
                ("中高频","2–5 kHz",2000,5000),("高频","5–8 kHz",5000,8000) })
            {
                var values = FrequencyCurve.CreateLogGrid(80,a,b).Select(f=>FrequencyCurve.InterpolateLog(avg,f)).ToArray();
                var bias = values.Average();
                bands.Add(new(label,range,bias,Math.Sqrt(values.Average(x=>x*x)),bias>=1 ? "高于 1 kHz" : bias<=-1 ? "低于 1 kHz" : "接近 1 kHz"));
            }
            title = $"低频相对 1 kHz  {bands[0].SignedBiasDb:+0.0;-0.0;0.0} dB";
        }
        var delays = valid.Where(m=>m.ModeCode=="M1").SelectMany(m=>m.GroupDelayMs)
            .Where(p=>p.Frequency is >=100 and <=8000 && double.IsFinite(p.ValueDb)).ToList();
        var decay = sameCapture ?? HeadphoneDecayAnalyzer.Analyze(valid);
        // 各图只解释自己有证据的部分。频响中的高音突出只定位复核频带，不作为振铃证据。
        var decayInsights = decay == null ? [] : DecayListening.ForReport(decay, peakHz);
        string mode = string.Join(" / ",valid.Select(m=>m.ModeCode=="M2" ? "M2" : "M1").Distinct());
        return new()
        {
            Model=name, HasLeft=left!=null, HasRight=right!=null, LeftCurve=left, RightCurve=right, AvgCurve=avg,
            CandidateCount=candidates.Count, TargetName=best.Target?.Name ?? reason, TargetCurve=best.Curve,
            TargetGroup=group, TargetSummary=headline, OverallWeightedRmsDb=best.Target==null ? null : best.Error,
            ChannelDiffAllDb=pair, ChannelDiffLowDb=Pair(100,300), ChannelDiffMidDb=Pair(300,3000), ChannelDiffHighDb=Pair(3000,8000),
            ChannelVerdict=pair switch { null=>"暂无可比数据", <1=>"左右接近", <2=>"略有差异", _=>"差异明显" },
            Conditions=$"{mode}  /  {calibrationLabel}",
            DecayReport=decay,
            Highlights=highlights, DecayInsights=decayInsights,
            FeatureHz=featureHz, FeatureDeltaDb=featureDelta,
            Timing=decay?.HighConclusion ?? (delays.Count==0 ? "无时域数据" : $"相对 1 kHz 群延迟绝对峰值  {delays.Max(p=>Math.Abs(p.ValueDb)):0.00} ms"),
            SnrDb=valid.Min(m=>m.SnrDb), PeakDbfs=valid.Max(m=>m.PeakDb), RepeatabilitySpreadDb=ComputeRepeatabilitySpread(session),
            SubBassRollOffDb=lo<=25 && hi>=100 ? FrequencyCurve.InterpolateLog(avg,25)-FrequencyCurve.InterpolateLog(avg,100) : null,
            TreblePeakDiffDb=peak, TreblePeakHz=peakHz, SignatureTitle=title, SignatureHeadline=headline, Bands=bands
        };
    }

    // 在有持续偏差的区域选图上实测点。尖锐单点、通道冲突和 8 kHz 以上不单独作结论。
    private static (double? Hz, double? Db, double? HighHz, double? HighDb) FindFeatures(
        List<CurvePoint> avg, List<CurvePoint> target, List<CurvePoint>? left, List<CurvePoint>? right,
        IReadOnlyList<ListeningInsight> highlights)
    {
        double? marker = null, delta = null, high = null, highDelta = null;
        var differences = avg.Select(p => p.ValueDb - FrequencyCurve.InterpolateLog(target,p.Frequency)).ToArray();
        var support = new double[7];
        double best = 0;
        for (int i = 3; i < avg.Count - 3; i++)
        {
            double f = avg[i].Frequency;
            double d = differences[i];
            if (f is < 30 or > 8000 || !double.IsFinite(d) || Math.Abs(d) < 2.5) continue;
            double sign = Math.Sign(d);
            for (int j = 0; j < support.Length; j++)
                support[j] = differences[i+j-3] * sign;
            Array.Sort(support);
            if (support[2] < Math.Max(1.5, 0.52 * Math.Abs(d))) continue;
            if (left != null && right != null)
            {
                double refDb = avg[i].ValueDb - d;
                double weaker = Math.Min(sign * (FrequencyCurve.InterpolateLog(left,f) - refDb),
                    sign * (FrequencyCurve.InterpolateLog(right,f) - refDb));
                if (weaker < 0.45 * Math.Abs(d)) continue;
            }
            // 图上的圆点取入选峰谷附近的真实采样点。单点偏差与下方带内均值分开计算。
            // 两者同等突出时优先展示凹陷，避免每次都只标出高频峰。
            double score = (.6 * support[3] + .4 * Math.Abs(d)) * (d < 0 ? 1.1 : 1);
            if (score > best && highlights.Any(item => item.MarkerHz is double center &&
                item.DeltaDb * sign > 0 && Math.Abs(Math.Log2(f/center)) <= .14))
            {
                best=score; marker=f; delta=d;
            }
            if (f >= 5000 && d >= 4.5 && d > (highDelta ?? 0) &&
                avg[i].ValueDb > avg[i-1].ValueDb && avg[i].ValueDb >= avg[i+1].ValueDb)
            {
                high=f;
                highDelta=d;
            }
        }
        return (marker, delta, high, highDelta);
    }

    internal static string FeatureLabel(double hz,double delta)
    {
        string frequency = hz < 1000 ? $"{hz:0} Hz" : $"{hz/1000:0.##} kHz";
        return $"{frequency} 比参考{(delta>0 ? "高" : "低")} {Math.Abs(delta):0.0} dB";
    }

    public static string BuildMarkdown(EarLabSession session) => $"# 耳机检测报告\n\n{Describe(Inspect(session))}";

    internal static string Describe(HeadphoneInspectionSummary s)
    {
        var text = new StringBuilder().AppendLine(s.Model).AppendLine(s.SignatureTitle)
            .AppendLine($"{s.ChannelLabel} · {s.Conditions}").AppendLine($"{s.MatchLabel} · {s.TargetName}");
        if (s.OverallWeightedRmsDb != null)
        {
            text.AppendLine($"加权偏差 {s.OverallWeightedRmsDb:0.00} dB · 相对参考的听感推测");
            if (s.FeatureHz is double hz && s.FeatureDeltaDb is double delta)
                text.AppendLine(FeatureLabel(hz, delta));
            AddInsights(s.Highlights);
        }
        else foreach (var b in s.Bands) text.AppendLine($"{b.Label} · 相对 1 kHz {b.SignedBiasDb:+0.0;-0.0;0.0} dB");
        if (s.ChannelDiffAllDb != null) text.AppendLine($"左右曲线差 {s.ChannelDiffAllDb:0.00} dB");
        if (s.DecayReport is { } decay && (decay.WaterfallGrid ?? decay.HighGrid) is { } grid)
        {
            text.AppendLine($"3D 瀑布图 · {grid.FrequenciesHz[0]:0}–{grid.FrequenciesHz[^1]:0} Hz · 0–{grid.TimesMs[^1]:0.#} ms");
            text.AppendLine(decay.SourceLabel).AppendLine(s.DecayHeadline);
            AddInsights(s.DecayInsights);
        }
        else text.AppendLine(s.Timing);
        return text.Append("本报告由 RLA 声学工作台生成").ToString();

        void AddInsights(IReadOnlyList<ListeningInsight> items)
        {
            foreach (var item in items)
                text.AppendLine($"{item.Label} · {item.Text} · {item.Evidence}" +
                    (item.ValueLabel.Length == 0 ? "" : $" · {item.ValueLabel}"));
        }
    }
    private static double? ComputeRepeatabilitySpread(EarLabSession s)
    {
        var list = s.LeftHistory.Count >= 2 ? s.LeftHistory : (s.RightHistory.Count >= 2 ? s.RightHistory : null);
        if (list == null || list.Count < 2) return null;
        var valid = list.Where(IsUsable).ToList();
        if (valid.Count < 2) return null;
        var avg = AverageCurves(valid, m => m.SmoothCalibrated);
        if (avg == null) return null;
        double sum = 0;
        foreach (var item in valid)
        {
            double d = ChannelDiffRms(item.SmoothCalibrated, avg, 100, 8000);
            sum += d * d;
        }
        return Math.Sqrt(sum / valid.Count);
    }

    private static List<CurvePoint> Norm24(IReadOnlyList<CurvePoint> c) =>
        FrequencyCurve.NormalizeAt(FrequencyCurve.SmoothFractionalOctave(FrequencyCurve.EnsureSorted(c), 24));

    private static List<CurvePoint>? AverageCurves(IEnumerable<MeasurementResult> valid, Func<MeasurementResult, List<CurvePoint>> selector)
    {
        var list = valid.ToList();
        if (list.Count == 0) return null;
        var curves = list.Select(m => Norm24(selector(m))).ToList();
        var grid = FrequencyCurve.CreateLogGrid();
        var avg = new List<CurvePoint>(grid.Length);
        for (int i = 0; i < grid.Length; i++)
        {
            double v = 0;
            foreach (var c in curves) v += FrequencyCurve.InterpolateLog(c, grid[i]);
            avg.Add(new CurvePoint(grid[i], v / curves.Count));
        }
        return avg;
    }

    private static double ChannelDiffRms(IReadOnlyList<CurvePoint> left, IReadOnlyList<CurvePoint> right, double lo, double hi)
    {
        var l = FrequencyCurve.NormalizeAt(FrequencyCurve.EnsureSorted(left));
        var r = FrequencyCurve.NormalizeAt(FrequencyCurve.EnsureSorted(right));
        var grid = FrequencyCurve.CreateLogGrid(100, lo, hi);
        double sum = 0;
        foreach (double f in grid)
        {
            double d = FrequencyCurve.InterpolateLog(l, f) - FrequencyCurve.InterpolateLog(r, f);
            sum += d * d;
        }
        return Math.Sqrt(sum / grid.Length);
    }
}
