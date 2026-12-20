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
    private sealed record SideChoice(string Label, MeasurementResult? Result) { public override string ToString() => Label; }

    public TimeAnalysisWindow(EarLabSession session)
    {
        _session = session; InitializeComponent();
        SideCombo.ItemsSource = new[] { new SideChoice("左耳", session.Left), new SideChoice("右耳", session.Right) };
        SideCombo.SelectedIndex = 0;
    }

    private void SideCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelected();

    private void ShowSelected()
    {
        if (SideCombo.SelectedItem is not SideChoice choice) return;
        var m = choice.Result;
        if (m == null || m.GroupDelayMs.Count == 0 || m.Decay == null || m.Decay.FrequenciesHz.Count == 0)
        {
            Heatmap.SetData(null); GroupDelayChart.SetData(Array.Empty<ChartSeries>());
            HeaderInfoText.Text = choice.Label + " · 无时域数据";
            DetailsText.Text = m == null ? "这一侧还没有测量结果。请先测量。" : "当前测量没有相位/时域数据。M2 独立时钟粉噪只测幅频；请用 M1 同设备对数扫频重新测量（在手动测量专家抽屉选择 M1，或使用同硬件输入/输出）。这是方法边界，不是测量失败。";
            OpenWavButton.IsEnabled = !string.IsNullOrWhiteSpace(m?.WavPath) && File.Exists(m?.WavPath);
            return;
        }
        Heatmap.SetData(m.Decay);
        var gd = m.GroupDelayMs.Select(p => new CurvePoint(p.Frequency, p.ValueDb)).ToList();
        GroupDelayChart.YLabel = "ms re 1kHz"; GroupDelayChart.YMinDb = -10; GroupDelayChart.YMaxDb = 10;
        GroupDelayChart.SetData(new[] { new ChartSeries { Label = $"{choice.Label} 群延迟（相对 1kHz）", Points = gd, Color = Color.FromRgb(150, 214, 255), Thickness = 1.9 } });
        HeaderInfoText.Text = $"{choice.Label} · {m.ModeLabel} · {m.OutputSampleRate} Hz · 采集 {m.CaptureSampleRate} Hz · {m.Timestamp:HH:mm:ss}";
        string wav = string.IsNullOrWhiteSpace(m.WavPath) ? "未保存" : m.WavPath!;
        DetailsText.Text = $"质量：{m.Quality} · 峰值 {m.PeakDb:0.0} dBFS · SNR {m.SnrDb:0.0} dB；IR {m.ImpulseResponse.Count} 点（峰值位置 {m.ImpulsePeakIndex}，采样率 {m.OutputSampleRate} Hz，门控窗 120 ms，峰值归一），相位数据 {m.PhaseDegrees.Count} 点，群延迟 {m.GroupDelayMs.Count} 点，CSD {m.Decay.FrequenciesHz.Count}×{m.Decay.TimesMs.Count}。\n" +
            RepeatabilityLine(choice) + "\n" +
            $"原始采集：{wav}\n" +
            $"窗口/参考：gated IR 120 ms；STFT 1024 Hann / hop 512；CSD 每频峰值归一、-60 dB 截断；群延迟相对 1 kHz，含参考面、DAC/DSP 延迟与平滑，不等于单元品质。\n" +
            "M1 反卷积仅对同设备/同步时钟有意义；若用独立时钟或 M2 粉尘，不要据此下相位结论。低频衰减受 120ms 窗口与 1/T 分辨率限制；不能外推为“混响时间”。";
        OpenWavButton.IsEnabled = !string.IsNullOrWhiteSpace(wav) && File.Exists(wav);
    }

    private string RepeatabilityLine(SideChoice choice)
    {
        bool left = ReferenceEquals(choice.Result, _session.Left);
        var hist = left ? _session.LeftHistory : _session.RightHistory;
        int n = hist.Count;
        if (n < 2) return "重复性：当前只有 1 次有效测量。请重新佩戴耳塞后至少再测 2 次（建议 3–5 次），这里会显示逐点离散度；不要把单次数据当成 0.1 dB 级结论。";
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
            stds.Sort(); double avg = stds.Average(), p95 = stds[(int)Math.Min(stds.Count - 1, Math.Floor(stds.Count * .95))], mx = stds[^1];
            return $"重复性（最近 {n} 次，含重新佩戴）：100 Hz–8 kHz 逐点标准差 平均 {avg:0.00} dB · P95 {p95:0.00} dB · 最大 {mx:0.00} dB。建议以 3–5 次中位数/离散为准并记录插入深度、耳塞套与泄漏；这只是同次会话的离散度，不是不确定度证书。";
        }
        catch (Exception ex) { return "重复性计算失败：" + ex.Message; }
    }

    private void OpenWavButton_Click(object sender, RoutedEventArgs e)
    {
        if (SideCombo.SelectedItem is not SideChoice choice || string.IsNullOrWhiteSpace(choice.Result?.WavPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{choice.Result.WavPath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "无法打开 WAV：" + ex.Message; }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}