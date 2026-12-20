using System.Globalization;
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

public sealed class HeadphoneInspectionSummary
{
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
    public string SignatureTitle { get; init; } = "等待实测数据";
    public string SignatureHeadline { get; init; } = "";
    public string ListeningAdvice { get; init; } = "";
    public List<BandInspection> Bands { get; init; } = new();
    public double? RepeatabilitySpreadDb { get; init; }
}

/// <summary>专注耳机客观实测与测评分析，生成统一摘要与可导出的《耳机检测报告》（Markdown）。</summary>
public static class TuningReportBuilder
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string F(double v, string fmt = "0.00") => v.ToString(fmt, Inv);
    private static string S(double v, string fmt = "+0.0;-0.0;0.0") => v.ToString(fmt, Inv);

    private static bool IsUsable(MeasurementResult? m) =>
        m != null && m.HasSignal && !m.Clipping && m.Quality != "NeedsRetake" && m.SmoothCalibrated.Count > 0;

    public static HeadphoneInspectionSummary Inspect(EarLabSession session)
    {
        var target = session.ActiveTarget;
        var valid = new List<MeasurementResult>();
        if (IsUsable(session.Left)) valid.Add(session.Left!);
        if (IsUsable(session.Right)) valid.Add(session.Right!);

        bool hasL = IsUsable(session.Left);
        bool hasR = IsUsable(session.Right);
        var leftCurve = hasL ? Norm24(session.Left!.SmoothCalibrated) : null;
        var rightCurve = hasR ? Norm24(session.Right!.SmoothCalibrated) : null;
        var avgCurve = AverageCurves(valid, m => m.SmoothCalibrated);
        var targetCurve = target != null ? FrequencyCurve.NormalizeAt(FrequencyCurve.EnsureSorted(target.Points)) : null;

        double? overallRms = avgCurve != null && targetCurve != null ? EqOptimizer.WeightedRmsDb(avgCurve, targetCurve) : null;
        double? chAll = hasL && hasR ? ChannelDiffRms(leftCurve!, rightCurve!, 100, 8000) : null;
        double? chLow = hasL && hasR ? ChannelDiffRms(leftCurve!, rightCurve!, 100, 300) : null;
        double? chMid = hasL && hasR ? ChannelDiffRms(leftCurve!, rightCurve!, 300, 3000) : null;
        double? chHigh = hasL && hasR ? ChannelDiffRms(leftCurve!, rightCurve!, 3000, 8000) : null;

        string chVerdict = chAll switch
        {
            null => "缺一侧有效实测，无法评估左右单元配对一致性",
            < 1.0 => "优异（<1.0 dB，双耳声像极稳、通常人耳难辨偏差）",
            < 2.0 => "良好（1.0–2.0 dB，主流品控正常范围）",
            < 3.5 => "存在可闻差异（建议复查左右佩戴深度或更换耳套气密性后重测）",
            _ => "差异明显（≥3.5 dB，请优先排查佩戴漏气或单元/滤网堵塞）"
        };

        double? peak = valid.Count > 0 ? valid.Max(m => m.PeakDb) : null;
        double? snr = valid.Count > 0 ? valid.Min(m => m.SnrDb) : null;

        double? rollOff = null;
        if (avgCurve != null)
            rollOff = FrequencyCurve.InterpolateLog(avgCurve, 25) - FrequencyCurve.InterpolateLog(avgCurve, 100);

        double? peakDiff = null, peakHz = null;
        if (avgCurve != null && targetCurve != null)
        {
            var tGrid = FrequencyCurve.CreateLogGrid(80, 5000, 10500);
            double bestD = double.NegativeInfinity, bestF = 0;
            foreach (double f in tGrid)
            {
                double d = FrequencyCurve.InterpolateLog(avgCurve, f) - FrequencyCurve.InterpolateLog(targetCurve, f);
                if (d > bestD) { bestD = d; bestF = f; }
            }
            peakDiff = bestD;
            peakHz = bestF;
        }

        var bandList = new List<BandInspection>();
        if (avgCurve != null && targetCurve != null)
        {
            bandList.Add(AnalyzeBand("极低频下潜", "20–60 Hz", avgCurve, targetCurve, 20, 60,
                b => b >= 2.0 ? "下潜丰沛、次低音震动感充足"
                   : b <= -3.5 ? "极低频偏瘦或有滚降（需区分开放式/动铁特性还是佩戴漏气）"
                   : "下潜深度自然适中"));
            bandList.Add(AnalyzeBand("低频量感", "60–200 Hz", avgCurve, targetCurve, 60, 200,
                b => b >= 3.0 ? "鼓点与贝斯厚实浓郁（+3 dB 以上偏暖/低频突出，部分慢歌可能略厚）"
                   : b >= 1.2 ? "温暖有弹性、氛围感讨喜"
                   : b <= -2.5 ? "低频量感偏少、声底清爽干练"
                   : "低频饱满度均衡中性"));
            bandList.Add(AnalyzeBand("中低频厚薄", "200–500 Hz", avgCurve, targetCurve, 200, 500,
                b => b >= 2.5 ? "男声与木吉箱体偏厚实，过高时易有箱音或发闷感"
                   : b <= -2.5 ? "中低频偏薄，线条干净但略缺厚度与醇度"
                   : "过渡平顺干净，不闷不薄"));
            bandList.Add(AnalyzeBand("中频人声主区", "500–2 kHz", avgCurve, targetCurve, 500, 2000,
                b => b >= 2.2 ? "中频密度靠前突出，人声和器乐存在感强"
                   : b <= -2.2 ? "中频相对内凹（V/U 型声底倾向），器乐分离显宽松但人声略远"
                   : "人声与主乐器基频自然真实"));
            bandList.Add(AnalyzeBand("耳廓聚焦 / 清晰度", "2–5 kHz", avgCurve, targetCurve, 2000, 5000,
                b => b >= 3.0 ? "耳廓增益偏强，咬字极其靠前抓耳，但大音量下女声/电吉他可能略冲"
                   : b <= -3.0 ? "人声略显暗淡/退后（缺些清晰轮廓与临场感）"
                   : "口型结像自然贴切，通透不累耳"));
            bandList.Add(AnalyzeBand("高频明亮度 / 齿音区", "5–10 kHz", avgCurve, targetCurve, 5000, 10000,
                b => (peakDiff ?? 0) >= 4.5 ? $"在 {peakHz:0} Hz 附近存在 +{peakDiff:0.0} dB 突出峰，注意嘶声/齿音与高频金属感"
                   : b >= 2.5 ? "高频亮度活跃、金属擦片细腻锋利，少数齿音偏多的录音略挑人"
                   : b <= -3.0 ? "高频整体柔和暗调、极少齿音，适合长听但解析明亮度偏保守"
                   : "亮度克制顺滑，较少刺耳毛刺"));
            bandList.Add(AnalyzeBand("极高频空气感", "10–16 kHz", avgCurve, targetCurve, 10000, 16000,
                b => b >= 2.5 ? "极高频延伸飘逸，泛音与空间感显开阔"
                   : b <= -4.0 ? "10 kHz 以上较早衰减（受耦合腔/耳套共振或单元滚降影响较明显，实测仅供参考）"
                   : "空气感自然流畅"));
        }

        var (sigTitle, sigHeadline, advice) = ClassifySignature(valid.Count, target?.Name, overallRms, bandList, chAll, rollOff, peakDiff, peakHz);

        double? spread = ComputeRepeatabilitySpread(session);

        return new HeadphoneInspectionSummary
        {
            HasLeft = hasL,
            HasRight = hasR,
            TargetName = target?.Name ?? "未选择",
            TargetGroup = target?.Group ?? "",
            TargetSummary = target?.Summary ?? "",
            TargetCurve = targetCurve,
            LeftCurve = leftCurve,
            RightCurve = rightCurve,
            AvgCurve = avgCurve,
            OverallWeightedRmsDb = overallRms,
            ChannelDiffAllDb = chAll,
            ChannelDiffLowDb = chLow,
            ChannelDiffMidDb = chMid,
            ChannelDiffHighDb = chHigh,
            ChannelVerdict = chVerdict,
            PeakDbfs = peak,
            SnrDb = snr,
            SubBassRollOffDb = rollOff,
            TreblePeakDiffDb = peakDiff,
            TreblePeakHz = peakHz,
            SignatureTitle = sigTitle,
            SignatureHeadline = sigHeadline,
            ListeningAdvice = advice,
            Bands = bandList,
            RepeatabilitySpreadDb = spread
        };
    }

    public static string BuildMarkdown(EarLabSession session)
    {
        var info = Inspect(session);
        var sb = new StringBuilder();
        sb.AppendLine("# RLA 耳机客观检测报告");
        sb.AppendLine();
        sb.AppendLine($"- 检测时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- 工程：{session.ProjectName} · 被测耳机：**{session.HeadphoneName}**");
        sb.AppendLine($"- 评估参考基准：{info.TargetName}" + (string.IsNullOrEmpty(info.TargetGroup) ? "" : $"（{info.TargetGroup}）"));
        sb.AppendLine($"- 测量链路：{ChainName(session)} · 人工耳校准：{session.CalibrationStatus}");
        sb.AppendLine($"- 实测完整度：左耳 {QualityTag(session.Left)} · 右耳 {QualityTag(session.Right)}");
        sb.AppendLine();

        sb.AppendLine("## 一、检测总评（原机硬件表现，不含调音 EQ）");
        sb.AppendLine();
        sb.AppendLine($"- **声底画像**：**{info.SignatureTitle}**");
        sb.AppendLine($"- **综合结论**：{info.SignatureHeadline}");
        if (!string.IsNullOrWhiteSpace(info.ListeningAdvice))
            sb.AppendLine($"- **试听与适用参考**：{info.ListeningAdvice}");
        sb.AppendLine();

        sb.AppendLine("## 二、分频段实测响应与听感解读（相对参考基准）");
        sb.AppendLine();
        if (info.Bands.Count > 0)
        {
            sb.AppendLine("| 听感频段 | 频率范围 | 平均偏差 (dB) | 频段 RMS 偏差 | 客观听感与特征解读 |");
            sb.AppendLine("|---|---|---:|---:|---|");
            foreach (var b in info.Bands)
                sb.AppendLine($"| {b.Label} | {b.RangeLabel} | {S(b.SignedBiasDb)} | {F(b.RmsDb)} dB | {b.Commentary} |");
            sb.AppendLine();
            sb.AppendLine($"> 总体加权吻合度（30 Hz–10 kHz RMS，1 kHz 归一）：**{F(info.OverallWeightedRmsDb ?? 0)} dB**。");
        }
        else
        {
            sb.AppendLine("- 尚无足够的有效实测数据或参考目标曲线；请先完成单耳或双耳校准测量后再查看分频段测评。");
        }
        sb.AppendLine();

        sb.AppendLine("## 三、左右单元配对一致性（L/R 通道品控检查）");
        sb.AppendLine();
        if (info.HasBoth && info.ChannelDiffAllDb != null)
        {
            sb.AppendLine($"- 100 Hz–8 kHz 综合双耳差异：**{F(info.ChannelDiffAllDb.Value)} dB RMS** — {info.ChannelVerdict}");
            sb.AppendLine($"- 分频拆解：低频 (100–300 Hz) {F(info.ChannelDiffLowDb!.Value)} dB · 中频 (300–3 kHz) {F(info.ChannelDiffMidDb!.Value)} dB · 高频 (3 k–8 kHz) {F(info.ChannelDiffHighDb!.Value)} dB");
            sb.AppendLine("- 提示：高频 4 kHz 以上极易受单次耳塞插入深度、倾角与耦合腔驻波影响；如只看到 5 kHz 以上偏大，建议重戴测量 2–3 次再判定硬件偏音。");
        }
        else
        {
            sb.AppendLine("- 仅测得单侧或有一侧质量无效，无法评估左右单元配对一致性。");
        }
        sb.AppendLine();

        sb.AppendLine("## 四、佩戴气密性、信噪与重复性检查");
        sb.AppendLine();
        if (info.SubBassRollOffDb != null)
        {
            string sealMsg = info.SubBassRollOffDb.Value < -6.5
                ? $"25 Hz 相对 100 Hz 滚降 {F(info.SubBassRollOffDb.Value, "+0.0;-0.0")} dB，**存在低频泄压/开放式滚降特征**，入耳式耳塞请检查耳套密封是否漏气。"
                : $"25 Hz 相对 100 Hz 保持 {S(info.SubBassRollOffDb.Value)} dB，低频下潜气密保持较好。";
            sb.AppendLine($"- **极低频保持与气密性**：{sealMsg}");
        }
        if (info.PeakDbfs != null && info.SnrDb != null)
        {
            string snrMsg = info.SnrDb.Value >= 60 ? "信噪比充沛，底噪对实测干扰极低" : info.SnrDb.Value >= 40 ? "信噪比可用" : "底噪偏高，高频细微波动可靠性下降";
            sb.AppendLine($"- **采集信号质量**：数字峰值 {F(info.PeakDbfs.Value, "0.0")} dBFS · 信噪比 {F(info.SnrDb.Value, "0.0")} dB（{snrMsg}）。");
        }
        sb.AppendLine($"- **重戴重复性历史**：左耳已存 {session.LeftHistory.Count} 次、右耳已存 {session.RightHistory.Count} 次有效测量" +
                      (info.RepeatabilitySpreadDb != null ? $"；历史离散度约 {F(info.RepeatabilitySpreadDb.Value)} dB RMS。" : "（同耳多次重戴测量 ≥2 次后可估算佩戴稳定性）。"));
        sb.AppendLine();

        sb.AppendLine("## 五、时域 / 群延迟 / 瞬态衰减（仅 M1 同设备扫频）");
        sb.AppendLine();
        var timeSides = new[] { ("左耳", session.Left), ("右耳", session.Right) }
            .Where(x => x.Item2 is { GroupDelayMs.Count: > 0 } && x.Item2.Decay != null).ToList();
        if (timeSides.Count == 0)
        {
            sb.AppendLine("- 当前测量使用 M2 独立时钟或无 M1 相位数据，仅记录了稳态幅频响应。如需检查单元瞬态衰减 (CSD) 与相位/群延迟，请使用「同设备 M1 扫频」重测。");
        }
        else
        {
            foreach (var (side, m) in timeSides)
            {
                double maxGd = m!.GroupDelayMs.Max(p => Math.Abs(p.ValueDb));
                sb.AppendLine($"- **{side}**：100 Hz–10 kHz 群延迟最大波动约 {F(maxGd)} ms（相对 1 kHz）；已保存 CSD 衰减热图（{m.Decay!.FrequenciesHz.Count} 频点×{m.Decay.TimesMs.Count} 时间片，可点「时域 / CSD」查看）。");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 六、科学边界与使用说明");
        sb.AppendLine();
        sb.AppendLine("- 本报告仅基于 RLA 当前人工耳校准文件扣除后测得的**原始耳机频响与通道差异**，不含后续调音 EQ 拟合或目标预测。");
        sb.AppendLine("- 未接入可溯源声级计 (dB SPL) 绝对声压校准前，不显示绝对声压级、THD 失真或最大承受功率，亦无法单凭单侧人工耳直接测量声场宽度/定位。");
        sb.AppendLine("- 8 kHz 以上受人工耳耦合管路半波长共振与插入深度影响明显，高频峰谷建议结合本人真实听感判断。");
        return sb.ToString();
    }

    private static BandInspection AnalyzeBand(
        string label, string rangeLabel, IReadOnlyList<CurvePoint> m, IReadOnlyList<CurvePoint> t,
        double lo, double hi, Func<double, string> commentBuilder)
    {
        var grid = FrequencyCurve.CreateLogGrid(80, lo, hi);
        double sum = 0, sq = 0;
        foreach (double f in grid)
        {
            double diff = FrequencyCurve.InterpolateLog(m, f) - FrequencyCurve.InterpolateLog(t, f);
            sum += diff;
            sq += diff * diff;
        }
        double bias = sum / grid.Length;
        double rms = Math.Sqrt(sq / grid.Length);
        return new BandInspection(label, rangeLabel, bias, rms, commentBuilder(bias));
    }

    private static (string Title, string Headline, string Advice) ClassifySignature(
        int usableCount, string? targetName, double? rms, List<BandInspection> bands,
        double? chAll, double? rollOff, double? treblePeakDiff, double? treblePeakHz)
    {
        if (usableCount == 0 || rms == null || bands.Count < 6)
        {
            return ("尚无可用检测结论",
                "尚未完成有效的耳机原始频响测量或未选择参考基准，请先完成人工耳测量。",
                "建议先用全自动流程完成左/右耳原机测量，再回到本页查看客观耳机测评。");
        }

        double sub = bands[0].SignedBiasDb;
        double bass = bands[1].SignedBiasDb;
        double lowMid = bands[2].SignedBiasDb;
        double mid = bands[3].SignedBiasDb;
        double earGain = bands[4].SignedBiasDb;
        double treble = bands[5].SignedBiasDb;

        string title;
        if (rms.Value <= 1.8 && Math.Abs(bass) < 2.2 && Math.Abs(earGain) < 2.2 && Math.Abs(treble) < 2.5)
            title = "高还原均衡直白型";
        else if (bass >= 2.2 && treble <= -2.0)
            title = "温暖厚实耐听型";
        else if (bass >= 2.2 && treble >= 1.8 && mid <= -1.2)
            title = "V/U 型氛围解析两头翘";
        else if (earGain >= 2.0 && bass <= 1.0)
            title = "人声贴耳清亮型";
        else if (bass >= 2.5)
            title = "低频丰沛流行氛围型";
        else if (treble >= 2.5)
            title = "明亮通透解析型";
        else if (earGain <= -2.5 && treble <= -2.0)
            title = "柔和暗调久听不累型";
        else
            title = "个性调音风格耳机";

        var highlights = new List<string>();
        if (bass >= 2.5) highlights.Add($"低频比参考多 {S(bass)} dB（厚实饱满）");
        else if (bass <= -2.5) highlights.Add($"低频偏克制 ({S(bass)} dB)");
        if (earGain >= 2.5) highlights.Add($"2–5 kHz 人声清晰区偏凸 (+{earGain:0.0} dB)");
        else if (earGain <= -2.5) highlights.Add($"2–5 kHz 耳廓区略收 ({S(earGain)} dB)");
        if ((treblePeakDiff ?? 0) >= 4.5) highlights.Add($"{treblePeakHz:0} Hz 存在 +{treblePeakDiff:0.0} dB 高频亮峰");
        else if (treble <= -2.8) highlights.Add($"5–10 kHz 偏柔和 ({S(treble)} dB)");
        if (rollOff is < -6.5) highlights.Add($"极低频下潜滚降明显 ({rollOff.Value:+0.0;-0.0} dB)");

        string fitGrade = rms.Value <= 1.8 ? "极高（素颜即非常贴合参考标准）"
                        : rms.Value <= 3.2 ? "良好（主体平顺，具轻度风格化）"
                        : rms.Value <= 5.0 ? "中等偏风格化（自带明显调音性格）"
                        : "偏离参考较大（极具个性调音或待排查佩戴）";

        string chNote = chAll == null ? "仅单耳实测" : chAll < 1.0 ? $"双耳配对极稳 ({chAll:0.00} dB)" : chAll < 2.0 ? $"双耳配对良好 ({chAll:0.00} dB)" : $"双耳差异偏大 ({chAll:0.00} dB)";
        string hlText = highlights.Count > 0 ? "；主要特征：" + string.Join("、", highlights) : "";
        string headline = $"相对「{targetName}」总体吻合度{fitGrade}（加权 RMS {rms.Value:0.00} dB），{chNote}{hlText}。";

        var adv = new List<string>();
        if (rms.Value <= 2.2) adv.Add("原机频响已经相当均衡，日常不开 EQ 即可应付绝大多数曲风，按个人喜好微调少量听感拉条即可。");
        else
        {
            if (bass >= 3.0) adv.Add("原机低频偏重，适合电音/摇滚/Hip-Hop，若听男声清唱觉得略闷可在工作台略降「肥厚感」；");
            else if (bass <= -2.5 || sub <= -3.5) adv.Add("原机极低频偏瘦或开放滚降，首先确认耳塞是否戴严实；若佩戴良好则偏重器乐清亮，需要氛围可补低频量感；");
            if ((treblePeakDiff ?? 0) >= 4.5) adv.Add($"在 {treblePeakHz:0} Hz 有较尖峰，久听高频女声齿音多时可小幅收敛「齿音」；");
            else if (treble <= -3.0) adv.Add("高频温和耐听、极少刺激感，适合长时佩戴；追求拔高空气感可轻微提亮极高频；");
            if (chAll is >= 2.5) adv.Add("左右实测偏差较高，强烈建议重新插拔左右耳、换同尺寸硅胶套复测，确认是否为单次佩戴耦合所致。");
        }
        return (title, headline, adv.Count > 0 ? string.Join("", adv) : "建议用自己最熟悉的 2–3 首参考曲目配合工作台做快速对照试听。");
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

    private static string QualityTag(MeasurementResult? m) =>
        m == null ? "未测" : $"{m.Quality} (SNR {m.SnrDb:0.0} dB)";

    private static string ChainName(EarLabSession s)
    {
        string o = s.RenderDevices.FirstOrDefault(d => d.Id == s.OutputDeviceId)?.Name ?? s.OutputDeviceId;
        string i = s.CaptureDevices.FirstOrDefault(d => d.Id == s.InputDeviceId)?.Name ?? s.InputDeviceId;
        return $"{o} → {i}";
    }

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
