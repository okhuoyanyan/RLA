using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class TimeAnalysisWindow : Window
{
    private readonly EarLabSession _session;
    private readonly bool _ready;
    private sealed record SideChoice(string Label, MeasurementResult? Result) { public override string ToString() => Label; }

    public TimeAnalysisWindow(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        SideCombo.ItemsSource = new[] { new SideChoice("左耳", session.Left), new SideChoice("右耳", session.Right) };
        SideCombo.SelectedIndex = session.Left != null ? 0 : (session.Right != null ? 1 : 0);
        _ready = true;
        ShowSelected();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ShowSelected();
    }

    private void ShowSelected()
    {
        if (SideCombo.SelectedItem is not SideChoice choice) return;
        var m = choice.Result;
        bool hasIr = m != null && m.ImpulseResponse.Count >= 32;
        bool hasDecay = m != null && m.Decay != null && m.Decay.FrequenciesHz.Count > 0;
        if (m == null || (!hasIr && !hasDecay))
        {
            Heatmap.SetData(null);
            GroupDelayChart.SetData(Array.Empty<ChartSeries>());
            HeaderInfoText.Text = choice.Label + " · 无时域数据";
            MethodInfoText.Text = "";
            DetailsText.Text = m == null ? "这一侧还没有测量结果。请先测量。" : "当前测量没有相位/时域数据。M2 独立时钟粉噪只测幅频；请用 M1 同设备对数扫频重新测量。";
            OpenWavButton.IsEnabled = !string.IsNullOrWhiteSpace(m?.WavPath) && File.Exists(m?.WavPath);
            return;
        }

        double spanMs = 5.0;
        if (SpanCombo.SelectedItem is ComboBoxItem si && double.TryParse(si.Tag?.ToString(), out double sv)) spanMs = sv;
        double rangeDb = 40.0;
        if (RangeCombo.SelectedItem is ComboBoxItem ri && double.TryParse(ri.Tag?.ToString(), out double rv)) rangeDb = rv;
        bool perFreq = NormCombo.SelectedItem is ComboBoxItem ni && string.Equals(ni.Tag?.ToString(), "perfreq", StringComparison.OrdinalIgnoreCase);

        DecayGrid grid;
        if (hasIr)
        {
            grid = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(
                m!.ImpulseResponse,
                m.ImpulsePeakIndex,
                m.OutputSampleRate > 0 ? m.OutputSampleRate : 48000,
                timeSpanMs: spanMs,
                dynamicRangeDb: rangeDb,
                timeSlices: 56,
                freqPoints: 180,
                fMin: 20,
                fMax: 20000,
                normalizePerFrequency: perFreq);
        }
        else
        {
            grid = m!.Decay!;
        }

        Heatmap.Waterfall3D = View3DRadio.IsChecked == true;
        Heatmap.SubtitleText = $"{_session.HeadphoneName} · {choice.Label} · {spanMs:0} ms / -{rangeDb:0} dB";
        Heatmap.SetData(grid);
        MethodInfoText.Text = grid.Method + "。拖动 3D 图可调整透视倾角，双击复位；低频衰减受有限时间窗分辨率限制，不等于空间混响时间。";

        var gd = m.GroupDelayMs.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList();
        GroupDelayChart.YLabel = "ms re 1kHz";
        GroupDelayChart.YMinDb = -10;
        GroupDelayChart.YMaxDb = 10;
        GroupDelayChart.SetData(new[] { new ChartSeries { Label = $"{choice.Label} 群延迟（相对 1kHz）", Points = gd, Color = Color.FromRgb(150, 214, 255), Thickness = 1.9 } });

        HeaderInfoText.Text = $"{m.ModeLabel} · {m.OutputSampleRate} Hz · {m.Timestamp:HH:mm:ss}";
        string wav = string.IsNullOrWhiteSpace(m.WavPath) ? "未保存" : m.WavPath!;
        DetailsText.Text = $"质量：{m.Quality} · 峰值 {m.PeakDb:0.0} dBFS · SNR {m.SnrDb:0.0} dB{(m.RepeatCount >= 2 ? $"（已 {m.RepeatCount} 次相干平均）" : "")}；IR {m.ImpulseResponse.Count} 点（峰值位置 {m.ImpulsePeakIndex}，采样率 {m.OutputSampleRate} Hz），相位 {m.PhaseDegrees.Count} 点，群延迟 {m.GroupDelayMs.Count} 点，CSD {grid.FrequenciesHz.Count}×{grid.TimesMs.Count}。\n" +
            RepeatabilityLine(choice) + "\n" +
            $"原始采集：{wav}\n" +
            "说明：CSD 是耳机在人工耳参考点处的累积频谱衰减，能直观定位共振峰余振（拖尾越长颜色越暖）；M1 反卷积仅对同设备/同步时钟有效。";
        OpenWavButton.IsEnabled = !string.IsNullOrWhiteSpace(wav) && File.Exists(wav);
    }

    private string RepeatabilityLine(SideChoice choice)
    {
        var m = choice.Result;
        var parts = new List<string>();
        if (m != null && m.RepeatCount >= 2)
        {
            double snrGain = 10.0 * Math.Log10(m.RepeatCount);
            if (m.RepeatStdMeanDb >= 0)
                parts.Add($"同位连测平均（本次自动 {m.RepeatCount} 次 · IR 信噪比约 +{snrGain:0.0} dB）：100 Hz–8 kHz 采集波动 平均 {m.RepeatStdMeanDb:0.00} dB · P95 {m.RepeatStdP95Db:0.00} dB · 最大 {m.RepeatStdMaxDb:0.00} dB。");
            else
                parts.Add($"同位连测平均（本次自动 {m.RepeatCount} 次 · IR 信噪比约 +{snrGain:0.0} dB）。");
        }

        bool left = ReferenceEquals(m, _session.Left);
        var hist = left ? _session.LeftHistory : _session.RightHistory;
        int n = hist.Count;
        if (n < 2)
        {
            parts.Add("重戴一致性（不影响单次 CSD 瀑布图）：目前只有 1 组历史记录；如想对比不同佩戴位置的差异，可在取下重戴后再测几组。");
        }
        else
        {
            try
            {
                var grid = FrequencyCurve.CreateLogGrid(180, 100, 8000);
                var curves = hist.TakeLast(8).Select(h => FrequencyCurve.NormalizeAt(FrequencyCurve.SmoothFractionalOctave(h.SmoothCalibrated, 24))).ToList();
                var stds = new List<double>();
                foreach (double f in grid)
                {
                    double mean = curves.Average(c => FrequencyCurve.InterpolateLog(c, f));
                    double var = curves.Average(c => { double d = FrequencyCurve.InterpolateLog(c, f) - mean; return d * d; });
                    stds.Add(Math.Sqrt(var));
                }
                stds.Sort();
                double avg = stds.Average(), p95 = stds[(int)Math.Min(stds.Count - 1, Math.Floor(stds.Count * .95))], mx = stds[^1];
                parts.Add($"重戴一致性（历史 {n} 组）：100 Hz–8 kHz 逐点标准差 平均 {avg:0.00} dB · P95 {p95:0.00} dB · 最大 {mx:0.00} dB。");
            }
            catch (Exception ex) { parts.Add("重戴一致性计算失败：" + ex.Message); }
        }
        return string.Join("\n", parts);
    }

    private void OpenWavButton_Click(object sender, RoutedEventArgs e)
    {
        if (SideCombo.SelectedItem is not SideChoice choice || string.IsNullOrWhiteSpace(choice.Result?.WavPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{choice.Result.WavPath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "无法打开 WAV：" + ex.Message; }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
