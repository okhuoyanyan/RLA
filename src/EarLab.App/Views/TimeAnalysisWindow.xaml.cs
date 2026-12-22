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
        MaxHeight = SystemParameters.WorkArea.Height;
        SideCombo.ItemsSource = new[] { new SideChoice("左耳", session.Left), new SideChoice("右耳", session.Right) };
        SideCombo.SelectedIndex = session.Left != null ? 0 : (session.Right != null ? 1 : 0);
        _ready = true;
        ShowSelected();
    }

    private bool _updating;
    private bool _bass;
    private MeasurementResult? _cachedMeasurement;
    private HeadphoneDecayReport? _cachedDecay;

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready && !_updating) ShowSelected();
    }

    private void View_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _updating) return;
        Heatmap.Waterfall3D = ReferenceEquals(sender,View3DRadio);
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        _bass = ReferenceEquals(sender,BassPreset);
        ApplyPreset();
    }

    private void ApplyPreset()
    {
        _updating = true;
        try
        {
            HighPreset.IsChecked = !_bass;
            BassPreset.IsChecked = _bass;
            SpanCombo.SelectedIndex = RangeCombo.SelectedIndex = NormCombo.SelectedIndex = 0;
            View2DRadio.IsChecked = _bass;
            View3DRadio.IsChecked = !_bass;
            Heatmap.ResetView();
        }
        finally { _updating = false; }
        ShowSelected();
    }

    private void Span_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _updating) return;
        if (SpanCombo.SelectedIndex == 0) { ApplyPreset(); return; }
        HighPreset.IsChecked = BassPreset.IsChecked = false;
        ShowSelected();
    }

    private static double Number(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString(),out double v) ? v : 0;

    private void ShowSelected()
    {
        if (SideCombo.SelectedItem is not SideChoice choice) return;
        var m = choice.Result;
        OpenWavButton.IsEnabled = File.Exists(m?.WavPath);
        Heatmap.Waterfall3D = View3DRadio.IsChecked == true;
        GroupDelayChart.SetData(Array.Empty<ChartSeries>());
        MethodInfoText.Text = DetailsText.Text = StatusText.Text = "";
        void Empty(string message)
        {
            HeaderInfoText.Text = choice.Label + " · 无可用衰减图";
            Heatmap.EmptyText = message;
            Heatmap.SetData(null);
            MethodInfoText.Text = "只有 M1 同设备扫频的有效脉冲可以计算累积频谱衰减。";
        }
        if (m == null || m.ModeCode != "M1")
        {
            Empty(m == null ? "这一侧还没有测量记录。" : "M2 只记录幅频响应，无法分析时域衰减。");
            DetailsText.Text = m == null ? "暂无采集记录。" : "该记录不含有效相位或脉冲响应。";
            return;
        }

        if (m.GroupDelayMs.Count > 0)
        {
            GroupDelayChart.YLabel = "ms re 1kHz";
            GroupDelayChart.YMinDb = -10;
            GroupDelayChart.YMaxDb = 10;
            GroupDelayChart.SetData(new[] { new ChartSeries { Label = $"{choice.Label} 群延迟（相对 1 kHz）",
                Points = FrequencyCurve.EnsureSorted(m.GroupDelayMs),Color = Color.FromRgb(150,214,255),Thickness = 1.9 } });
        }
        var ir = CsdInput.For(m);
        int rate = CsdInput.SampleRate(m);
        if (ir.Count == 0 || m.Clipping || ir.Count - m.ImpulsePeakIndex < rate*.003)
        {
            Empty(m.Clipping ? "输入削波，无法可靠计算衰减。" : "缺少有效 M1 脉冲、采样率或足够的峰后记录。");
            return;
        }

        double available = (ir.Count-m.ImpulsePeakIndex)*1000d/rate;
        double range = Number(RangeCombo);
        bool perFrequency = NormCombo.SelectedIndex == 0;
        double span = Number(SpanCombo);
        DecayGrid? grid;
        if (span == 0)
        {
            if (!ReferenceEquals(m,_cachedMeasurement))
            {
                _cachedDecay = HeadphoneDecayAnalyzer.Analyze([m]);
                _cachedMeasurement = m;
            }
            grid = _bass ? _cachedDecay?.BassGrid : _cachedDecay?.HighGrid;
            if (grid == null)
            {
                Empty($"峰后记录 {available:0.##} ms，可分析的时间或频率范围不足以显示此预设。");
                return;
            }
            if (range != 40 || !perFrequency)
            {
                double requested = _bass ? Math.Min(40,Math.Floor(available*.48)) : Math.Min(5,Math.Floor(available*.5));
                double window = Math.Min(_bass ? 38 : 15,available-requested-.15);
                grid = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir,m.ImpulsePeakIndex,rate,requested,range,
                    grid.TimesMs.Count,grid.FrequenciesHz.Count,grid.FrequenciesHz[0],grid.FrequenciesHz[^1],perFrequency,window);
            }
            else StatusText.Text = _bass ? _cachedDecay!.BassConclusion : _cachedDecay!.HighConclusion;
        }
        else
        {
            grid = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir,m.ImpulsePeakIndex,rate,span,range,56,180,20,20000,perFrequency);
        }
        if (grid.TimesMs.Count < 2 || grid.FrequenciesHz.Count < 2)
        {
            Empty("有效脉冲过短，无法计算当前范围的衰减。");
            return;
        }
        var f = grid.FrequenciesHz;
        var t = grid.TimesMs;
        HeaderInfoText.Text = $"{f[0]:0.#}–{f[^1]:0.#} Hz   /   {t[0]:0.##}–{t[^1]:0.##} ms";
        Heatmap.SubtitleText = $"{choice.Label} · M1 · {(perFrequency ? "各频点峰值" : "全局峰值")}归一";
        Heatmap.SetData(grid);
        MethodInfoText.Text = grid.Method + "。时间零点为脉冲峰。拖动可调整 3D 视角，双击复位。";
        DetailsText.Text = $"M1 · {rate} Hz · 峰后记录 {available:0.##} ms · 脉冲 {ir.Count} 点 · 群延迟 {m.GroupDelayMs.Count} 点 · 衰减图 {f.Count} 个频点 × {t.Count} 个时刻。\n"
            + $"峰值 {m.PeakDb:0.0} dBFS · {(m.RepeatCount>1 ? "估算信噪比" : "信噪比")} {m.SnrDb:0.0} dB。低频分辨率受分析窗长度限制。\n"
            + RepeatabilityLine(choice);
    }

    private string RepeatabilityLine(SideChoice choice)
    {
        var m = choice.Result;
        var parts = new List<string>();
        if (m != null && m.RepeatCount >= 2)
        {
            double snrGain = 10.0 * Math.Log10(m.RepeatCount);
            if (m.RepeatStdMeanDb >= 0)
                parts.Add($"同位连测平均（本次自动 {m.RepeatCount} 次 · 非相关噪声下信噪比理论改善约 +{snrGain:0.0} dB）：100 Hz–8 kHz 采集波动 平均 {m.RepeatStdMeanDb:0.00} dB · P95 {m.RepeatStdP95Db:0.00} dB · 最大 {m.RepeatStdMaxDb:0.00} dB。");
            else
                parts.Add($"同位连测平均（本次自动 {m.RepeatCount} 次 · 非相关噪声下信噪比理论改善约 +{snrGain:0.0} dB）。");
        }

        bool left = ReferenceEquals(m, _session.Left);
        var hist = left ? _session.LeftHistory : _session.RightHistory;
        int n = hist.Count;
        if (n < 2)
        {
            parts.Add("重戴一致性（不影响单次 CSD 瀑布图）：目前不足 2 组历史记录；如想对比不同佩戴位置的差异，可在取下重戴后再测几组。");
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
