using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class ReportWindow : Window
{
    private readonly EarLabSession _session;
    private readonly string _report;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public ReportWindow(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        _report = TuningReportBuilder.BuildMarkdown(session);
        ReportText.Text = _report;
        BuildDashboard();
    }

    private void BuildDashboard()
    {
        var s = _session;
        var info = TuningReportBuilder.Inspect(s);

        string pillLabel = info.HasBoth ? "双耳实测完整" : info.HasAny ? "单耳实测可用" : "尚未获得可用实测";
        StatusText.Text = "● " + pillLabel;
        StatusPill.Background = new SolidColorBrush(info.HasBoth ? Color.FromRgb(16, 55, 47) : info.HasAny ? Color.FromRgb(60, 48, 22) : Color.FromRgb(37, 40, 52));
        StatusPill.BorderBrush = new SolidColorBrush(info.HasBoth ? Color.FromRgb(37, 105, 86) : info.HasAny ? Color.FromRgb(119, 89, 32) : Color.FromRgb(75, 85, 104));
        StatusText.Foreground = new SolidColorBrush(info.HasBoth ? Color.FromRgb(111, 227, 161) : info.HasAny ? Color.FromRgb(244, 199, 90) : Color.FromRgb(174, 189, 207));

        SignatureTitleText.Text = $"耳机型号：{s.HeadphoneName}  ·  声底画像：{info.SignatureTitle}";
        HeadlineText.Text = info.SignatureHeadline;
        ActionText.Text = info.ListeningAdvice;

        // 仅绘制参考标准与耳机原机校准实测曲线，彻底排除 EQ 拟合预测
        var series = new List<ChartSeries>();
        if (info.TargetCurve != null)
            series.Add(new ChartSeries { Label = "参考基准 · " + info.TargetName, Points = info.TargetCurve, Color = Color.FromRgb(244, 199, 90), Dashed = true, Thickness = 1.8 });
        if (info.LeftCurve != null)
            series.Add(new ChartSeries { Label = "左耳实测", Points = info.LeftCurve, Color = Color.FromRgb(93, 183, 255), Thickness = 1.8 });
        if (info.RightCurve != null)
            series.Add(new ChartSeries { Label = "右耳实测", Points = info.RightCurve, Color = Color.FromRgb(255, 127, 142), Thickness = 1.8 });
        if (info.AvgCurve != null)
            series.Add(new ChartSeries { Label = "双耳平均实测", Points = info.AvgCurve, Color = Color.FromRgb(242, 246, 252), Thickness = 2.4 });
        ReportChart.YMinDb = -24; ReportChart.YMaxDb = 18;
        ReportChart.SetData(series);
        ChartNoteText.Text = "仅展示耳机未经 EQ 的原始校准实测曲线（1/24 倍频程平滑，1 kHz 归零）。滚轮缩放横轴、Shift+滚轮缩放纵轴、双击/Home 复位。";

        // 卡片 1：原机参考吻合度
        if (info.OverallWeightedRmsDb != null && info.Bands.Count >= 6)
        {
            double rms = info.OverallWeightedRmsDb.Value;
            string grade = rms <= 1.8 ? "极高贴合" : rms <= 3.2 ? "整体平顺" : rms <= 5.0 ? "风格明显" : "偏离较大";
            MatchValueText.Text = $"{rms:0.00} dB · {grade}";
            MatchDetailText.Text = $"极低 {Signed(info.Bands[0].SignedBiasDb)} · 低频 {Signed(info.Bands[1].SignedBiasDb)} · 人声 {Signed(info.Bands[4].SignedBiasDb)} · 高频 {Signed(info.Bands[5].SignedBiasDb)} dB";
        }
        else
        {
            MatchValueText.Text = "—";
            MatchDetailText.Text = "缺少有效实测或参考曲线";
        }

        // 卡片 2：左右单元一致性
        if (info.HasBoth && info.ChannelDiffAllDb != null)
        {
            double d = info.ChannelDiffAllDb.Value;
            string tier = d < 1.0 ? "优异" : d < 2.0 ? "良好" : d < 3.5 ? "注意佩戴" : "偏差明显";
            ChannelValueText.Text = $"{d:0.00} dB · {tier}";
            ChannelDetailText.Text = $"低 {info.ChannelDiffLowDb:0.00} / 中 {info.ChannelDiffMidDb:0.00} / 高 {info.ChannelDiffHighDb:0.00} dB（100–8k Hz）";
        }
        else
        {
            ChannelValueText.Text = "—";
            ChannelDetailText.Text = "仅测到单侧，无法评估左右单元配对一致性";
        }

        // 卡片 3：气密性与信噪
        if (info.SnrDb != null)
        {
            string sealShort = info.SubBassRollOffDb is < -6.5 ? "低频滚降" : "气密良好";
            LevelValueText.Text = $"SNR {info.SnrDb:0.0} dB · {sealShort}";
            LevelDetailText.Text = $"25Hz vs 100Hz {(info.SubBassRollOffDb.HasValue ? Signed(info.SubBassRollOffDb.Value) : "—")} dB · 峰值 {info.PeakDbfs:0.0} dBFS" +
                                   (info.RepeatabilitySpreadDb != null ? $" · 重戴离散 {info.RepeatabilitySpreadDb:0.00} dB" : "");
        }
        else
        {
            LevelValueText.Text = "—";
            LevelDetailText.Text = "缺少有效信号电平记录";
        }

        // 七频段客观剖析
        var find = new StringBuilder();
        if (info.Bands.Count > 0)
        {
            foreach (var b in info.Bands)
                find.AppendLine($"• {b.Label}（{b.RangeLabel}）[{Signed(b.SignedBiasDb)} dB]：{b.Commentary}");
        }
        else
        {
            find.AppendLine("• 请先在工作台完成左/右耳原机测量，即可在此生成七频段声学特征测评与品控分析。");
        }
        FindingsText.Text = find.ToString().TrimEnd();

        TargetText.Text = !string.IsNullOrEmpty(info.TargetSummary)
            ? $"参照基准：{info.TargetName}\n类别：{info.TargetGroup}\n{info.TargetSummary}"
            : $"参照基准：{info.TargetName}";

        bool hasTime = new[] { s.Left, s.Right }.Any(m => m is { GroupDelayMs.Count: > 0 } && m.Decay != null);
        EvidenceText.Text =
            $"被测耳机：{s.HeadphoneName}\n" +
            $"测量链路：{s.RenderDevices.FirstOrDefault(d => d.Id == s.OutputDeviceId)?.Name ?? "未选"} → {s.CaptureDevices.FirstOrDefault(d => d.Id == s.InputDeviceId)?.Name ?? "未选"}\n" +
            $"人工耳校准：{s.CalibrationStatus}\n" +
            $"左耳：{Quality(s.Left)} · 右耳：{Quality(s.Right)}\n" +
            $"历史次数：左 {s.LeftHistory.Count} 次 / 右 {s.RightHistory.Count} 次 · " +
            (hasTime ? "含 M1 群延迟与 CSD 瞬态" : "M2 幅频模式（无 M1 时域数据）");

        NotMeasuredText.Text =
            "• 本报告只评估耳机自身硬件素质与声底，不包含后续 EQ 拟合后的预测数据。\n" +
            "• 尚未接入声级计 (dB SPL) 绝对声压校准，因此不报灵敏度 dB/mW、最大声压或总谐波失真 (THD)。\n" +
            "• 8 kHz 以上易受人工耳耦合管路共振与耳套插入深度影响，请结合实际听感综合判断。";

        BottomStatusText.Text = "可复制或导出为《耳机客观检测报告》Markdown 文档；仅基于原机实测数据生成。";
    }

    private static string Signed(double v) => v.ToString("+0.0;-0.0;0.0", Inv);
    private static string Quality(MeasurementResult? m) => m == null ? "未测" : $"{m.Quality}（SNR {m.SnrDb:0.0} dB）";

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_report); BottomStatusText.Text = "已复制检测报告到剪贴板。"; }
        catch (Exception ex) { BottomStatusText.Text = "复制失败：" + ex.Message; }
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出耳机检测报告",
            Filter = "Markdown 报告 (*.md)|*.md|文本文件 (*.txt)|*.txt",
            FileName = ProjectFileDialogs.SafeName(_session.HeadphoneName) + "_RLA_inspection_report.md",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, _report, new UTF8Encoding(true)); BottomStatusText.Text = "已导出： " + dlg.FileName; }
        catch (Exception ex) { BottomStatusText.Text = "导出失败：" + ex.Message; }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
