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
    public double? LowHz { get; init; }
    public double? HighHz { get; init; }
    public string? SliderId { get; init; }
    public string ValueLabel => DeltaDb is double db ? $"{db:+0.0;-0.0;0.0} dB" : Reading ?? "";
}

public sealed class HeadphoneInspectionSummary
{
    public IReadOnlyList<ListeningInsight> Highlights { get; init; } = [];
    public bool HasLeft { get; init; }
    public bool HasRight { get; init; }
    public bool HasAny => HasLeft || HasRight;
    public bool HasBoth => HasLeft && HasRight;
    public string TargetName { get; init; } = "未选择";
    public string TargetGroup { get; init; } = "";
    public List<CurvePoint>? TargetCurve { get; init; }
    public List<CurvePoint>? LeftCurve { get; init; }
    public List<CurvePoint>? RightCurve { get; init; }
    public List<CurvePoint>? AvgCurve { get; init; }
    public double? ShapeRmsDb { get; init; }
    public double? ChannelDiffAllDb { get; init; }
    public double? FeatureHz { get; init; }
    public double? FeatureDeltaDb { get; init; }
    public string SignatureTitle { get; init; } = "等待实测数据";
    public string Music { get; init; } = "";
    public ReportTiming? Timing { get; init; }
    public ReportEvidence? Evidence { get; init; }
    public List<BandInspection> Bands { get; init; } = new();
    public int CandidateCount { get; init; }
    public string Model { get; init; } = "";
    public RigKind MeasuredRigKind { get; init; }
    public string RigLabel => RigProfile.TypeLabel(MeasuredRigKind);
    public string RigDetail { get; init; } = "";
    public string TargetRig { get; init; } = "";
    public string RigLine => "实测  " + RigLabel + (TargetCurve == null ? "" : "     /     目标  " + TargetRig + " · " + TargetGroup);
    public string RigMethod => "实测人工耳（用户标注）  " + RigDetail + (TargetCurve == null ? "" :
        "    /    目标平台  " + TargetRig + " · " + TargetGroup + "（AutoEq）");
    public string Conditions { get; init; } = "";
    public string Sensitivity { get; init; } = "";
    public string Coverage { get; init; } = "";
    public string Method => TargetCurve != null
        ? "100 Hz–8 kHz · 1/24 倍频程平滑 · 等对数采样，扣除平均电平差后计算均方根差"
        : "按 1 kHz 对齐 · 仅描述已覆盖的频段";
    public string RankNote => (MeasuredRigKind == RigKind.Bk5128 ? (TargetGroup == "入耳参考" ? "JM-1" : "LMG") : "Harman / oratory1990") + " 同类原版及变体 · 另查 6 kHz 截止、1 kHz 对齐" + (HasBoth ? "及各耳排序" : "排序");
    public string Limits => "100 Hz 以下受密封影响，8 kHz 以上受耦合影响，均仅展示夹具读数";
    public string Scope => TargetCurve == null ? "未作目标匹配，仅展示实测数据。" : "同类人工耳不保证夹具等效 · 乐器仅供试听定位，频响不能判定音质";
    public string ChannelLabel => HasBoth ? "双耳平均" : HasLeft ? "左耳" : HasRight ? "右耳" : "无实测";
    public string MatchLabel => CandidateCount > 0
        ? CandidateCount == 1 ? $"仅有 1 条{TargetGroup}可比" : $"{CandidateCount} 条{TargetGroup}中" + (Evidence?.CloseCount > 1 ? $"有 {Evidence.CloseCount} 条接近" : "最接近")
        : TargetGroup;
}

public static class TuningReportBuilder
{
    public static HeadphoneInspectionSummary Inspect(EarLabSession session, bool overEar = false)
    {
        string group = overEar ? "头戴参考" : "入耳参考";
        var name = session.HeadphoneName?.Trim();
        if (string.IsNullOrEmpty(name) || name == "我的耳机") name = session.ProjectName?.Trim();
        if (string.IsNullOrEmpty(name) || name == "未命名项目") name = "未命名耳机";
        name = new string(name.Where(c => !char.IsControl(c)).ToArray());
        var l = ReportMeasurement.Read(session.Left,ChannelSide.Left,session.Calibration);
        var r = ReportMeasurement.Read(session.Right,ChannelSide.Right,session.Calibration);
        HeadphoneInspectionSummary Empty(string reason) => new() { Model=name, TargetGroup=group, TargetName=reason };
        var valid = new[]{l,r}.OfType<ReportMeasurement>().ToArray();
        if (valid.Length == 0) return Empty("请检查原始频响、连续覆盖和 1 kHz 对齐点");
        var rig = valid[0].Source.MeasurementRig ?? new RigProfile();
        if (valid.Any(m => (m.Source.MeasurementRig ?? new RigProfile()) != rig))
            return Empty("左右人工耳档案不一致，请在硬件设置核对左右记录");
        if (l != null && r != null && !l.Compatible(r))
            return Empty("左右测量模式、算法、设备、采样率或校准不一致，请分开查看");
        double low = valid.Max(m=>m.Low), high = valid.Min(m=>m.High);
        if (high <= low) return Empty("左右没有共同频带");
        bool calibrated = valid.All(m=>m.Calibrated);
        bool full = low <= 100.0001 && high >= 7999.9999;
        string status = !calibrated ? "校准不完整" : valid.All(m=>m.RangeKnown)
            ? "已核对校准范围" : "校准范围未知，仅估算";
        var left = l == null ? null : ReportMeasurement.Prepare(l.Points,low,high);
        var right = r == null ? null : ReportMeasurement.Prepare(r.Points,low,high);
        var avg = (left??right!).Select((p,i)=>new CurvePoint(p.Frequency,
            left!=null && right!=null ? (left[i].ValueDb+right[i].ValueDb)/2 : p.ValueDb)).ToList();
        var candidates = full && calibrated ? ReportComparison.Rank(
            session.Targets,
            overEar,avg,left,right,rig.Kind) : [];
        var best = candidates.FirstOrDefault();
        var reason = !calibrated ? "缺少校准记录" : !full ? "实测或校准未覆盖 100 Hz–8 kHz" : rig.Kind == RigKind.Unknown ? "人工耳未标注，未作目标匹配"
            : "没有匹配此测量台的"+group;
        var bands = new List<BandInspection>();
        IReadOnlyList<ListeningInsight> highlights = [];
        string title = "原机频响";
        string music = "";
        ReportEvidence? evidence = null;
        double? featureHz = null, featureDelta = null;
        if (best != null)
        {
            foreach (var curve in new[]{left,right,avg}.OfType<List<CurvePoint>>()) ReportComparison.Center(curve);
            (title,highlights,music) = ReportVoicing.Analyze(avg,left,right,candidates);
            evidence = ReportEvidence.Build(avg,left,right,candidates,highlights);
            (featureHz,featureDelta) = FindFeatures(avg,best.Curve,left,right,highlights);
        }
        else
        {
            foreach (var (label,range,a,b) in new[] {
                ("低频","100–200 Hz",100,200),("中低频","200–500 Hz",200,500),
                ("中频","500 Hz–2 kHz",500,2000),("中高频","2–5 kHz",2000,5000),("高频","5–8 kHz",5000,8000) })
            {
                if (low>a || high<b) continue;
                var values = FrequencyCurve.CreateLogGrid(80,a,b).Select(f=>FrequencyCurve.InterpolateLog(avg,f)).ToArray();
                var bias = values.Average();
                bands.Add(new(label,range,bias,Math.Sqrt(values.Average(x=>x*x)),bias>=1 ? "高于 1 kHz" : bias<=-1 ? "低于 1 kHz" : "接近 1 kHz"));
            }
        }
        return new()
        {
            MeasuredRigKind=rig.Kind, RigDetail=rig.Description,
            TargetRig=best == null ? "" : RigCompatibility.Evaluate(rig.Kind,best.Target).TargetLabel,
            Model=name, HasLeft=l!=null, HasRight=r!=null, LeftCurve=left, RightCurve=right, AvgCurve=avg,
            CandidateCount=candidates.Count, TargetName=best?.Target.Name ?? reason, TargetCurve=best?.Curve,
            TargetGroup=group, ShapeRmsDb=best?.Error,
            Sensitivity=best==null ? reason : ReportComparison.Sensitivity(candidates),
            ChannelDiffAllDb=full && calibrated && left!=null && right!=null ? ReportComparison.Rms(left,right) : null,
            Conditions=$"{valid[0].Source.ModeCode}  /  {status}",
            Coverage=$"展示范围 {low:0.#}–{high:0.#} Hz",
            Highlights=highlights, FeatureHz=featureHz, FeatureDeltaDb=featureDelta,
            SignatureTitle=title, Bands=bands, Music=music, Evidence=evidence,
            Timing=ReportTiming.Create(l?.Source,r?.Source)
        };
    }

    // 在有持续偏差的区域选图上实测点。尖锐单点、通道冲突和 8 kHz 以上不单独作结论。
    private static (double? Hz, double? Db) FindFeatures(
        List<CurvePoint> avg, List<CurvePoint> target, List<CurvePoint>? left, List<CurvePoint>? right,
        IReadOnlyList<ListeningInsight> highlights)
    {
        double? marker = null, delta = null;
        var differences = avg.Select(p => p.ValueDb - FrequencyCurve.InterpolateLog(target,p.Frequency)).ToArray();
        var support = new double[7];
        double best = 0;
        for (int i = 3; i < avg.Count - 3; i++)
        {
            double f = avg[i].Frequency;
            double d = differences[i];
            if (avg[i-3].Frequency < 100 || avg[i+3].Frequency > 8000 || !double.IsFinite(d) || Math.Abs(d) < 2.5) continue;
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
        }
        return (marker,delta);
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
            .AppendLine(s.RigMethod).AppendLine($"{s.ChannelLabel} · {s.Conditions}").AppendLine($"{s.MatchLabel} · {s.TargetName}");
        if (s.ShapeRmsDb != null)
        {
            text.AppendLine($"形状误差 {s.ShapeRmsDb:0.00} dB · 相对图示参考");
            if (s.FeatureHz is double hz && s.FeatureDeltaDb is double delta)
                text.AppendLine(FeatureLabel(hz, delta));
            AddInsights(s.Highlights);
            if (s.Music.Length > 0) text.AppendLine($"适听建议 · {s.Music}");
            if (s.Evidence != null) text.AppendLine(s.Evidence.Explain());
        }
        else foreach (var b in s.Bands) text.AppendLine($"{b.Label} · 相对 1 kHz {b.SignedBiasDb:+0.0;-0.0;0.0} dB");
        if (s.ChannelDiffAllDb != null) text.AppendLine($"左右形状误差 {s.ChannelDiffAllDb:0.00} dB");
        if (s.Timing is { } t) text.AppendLine(t.Summary).AppendLine(t.Detail);
        if (s.HasAny)
        {
            text.AppendLine(s.Coverage).AppendLine(s.Method);
            if (s.TargetCurve != null) text.AppendLine(s.Sensitivity).AppendLine(s.RankNote);
            text.AppendLine(s.Limits).AppendLine(s.Scope);
        }
        return text.Append("本报告由 RLA 声学工作台生成").ToString();

        void AddInsights(IReadOnlyList<ListeningInsight> items)
        {
            foreach (var item in items)
                text.AppendLine($"{item.Label} · {item.Text} · {item.Evidence}" +
                    (item.ValueLabel.Length == 0 ? "" : $" · {item.ValueLabel}"));
        }
    }
}
