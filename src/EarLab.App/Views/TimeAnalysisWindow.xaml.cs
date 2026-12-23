using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using EarLab.App.Audio;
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
    private HeadphonePhase? _phase;
    private ExcessDelayCurve? _cachedEgd;

    private void EgdScale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) ShowExcessDelay();
    }

    private void ShowExcessDelay()
    {
        if (_cachedEgd is not { } curve || EgdPanel.Visibility != Visibility.Visible) return;
        double extent = EgdScale.SelectedIndex switch
        {
            1 => 1, 2 => .5, 3 => .1,
            4 => ExcessDelayCurve.Extent(curve.Deviation, automatic: true),
            _ => ExcessDelayCurve.Extent(curve.Deviation)
        };
        PhasePlot.ExcessDelay(curve, extent);
        string mode = curve.Deviation > extent ? "部分超出显示范围，选自动可看全图" :
            EgdScale.SelectedIndex == 0 && extent > ExcessDelayCurve.StandardExtent ? "已自动扩展" : "仅为显示范围";
        string peak = curve.Deviation < .0005 ? "最大偏离 < 0.0005 ms" :
            $"最大偏离 {curve.Peak.Milliseconds:+0.000;-0.000;0} ms @ {curve.Peak.Hz:0} Hz" +
            (curve.AtEdge ? "（段端）" : "");
        EgdReading.Text = $"±{extent:0.##} ms · {mode} · |偏离| P95 {curve.AbsoluteP95:0.000} ms · {peak}";
    }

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
        PhasePlot.Delay([]);
        EgdPanel.Visibility = Visibility.Collapsed;
        AngleChart.PhaseAngle([]);
        AnglePanel.Visibility = Visibility.Collapsed;
        GroupDelayChart.Delay([]);
        PhasePlot.Visibility = ImpulsePlot.Visibility = Visibility.Collapsed;
        PhaseInfoText.Text = "相位诊断不可用，需有效的 M1 扫频、脉冲和相位记录。";
        ImpulseTitle.Text = MethodInfoText.Text = DetailsText.Text = StatusText.Text = "";
        ResponseCombo.IsEnabled = false;
        void Fallback()
        {
            _updating = true;
            try { ResponseCombo.SelectedIndex = 0; }
            finally { _updating = false; }
        }
        void Empty(string message)
        {
            if (!ResponseCombo.IsEnabled) Fallback();
            HeaderInfoText.Text = choice.Label + " · 无可用衰减图";
            Heatmap.EmptyText = message;
            Heatmap.SubtitleText = "";
            Heatmap.SetData(null);
        }
        if (m == null || m.ModeCode != "M1")
        {
            Empty(m == null ? "这一侧还没有测量记录。" : "仅有幅频响应，无法分析时域衰减。");
            DetailsText.Text = m == null ? "暂无采集记录。" : "该记录不含有效相位或脉冲响应。";
            return;
        }

        var ir = CsdInput.For(m);
        int rate = CsdInput.SampleRate(m);
        if (ir.Count == 0 || m.Clipping || ir.Count - m.ImpulsePeakIndex < rate*.003)
        {
            Empty(m.Clipping ? "输入削波，无法可靠计算衰减。" : "缺少有效 M1 脉冲、采样率或足够的峰后记录。");
            return;
        }

        if (!ReferenceEquals(m, _cachedMeasurement))
        {
            _phase = CsdInput.Diagnose(m, ir);
            _cachedEgd = _phase == null ? null : ExcessDelayCurve.Create(_phase.Delay, (double)rate / ir.Count);
            _cachedMeasurement = m;
        }
        string limits = "";
        if (_phase is { } phase && _cachedEgd is { } curve)
        {
            ResponseCombo.IsEnabled = true;
            ir = ResponseCombo.SelectedIndex switch { 1 => phase.Minimum, 2 => phase.Excess, _ => phase.Measured };
            EgdPanel.Visibility = Visibility.Visible;
            ShowExcessDelay();
            AngleChart.PhaseAngle(phase.ExcessAngles);
            AnglePanel.Visibility = Visibility.Visible;
            PhasePlot.Visibility = Visibility.Visible;
            limits = $"过剩相位仅在 {curve.Band} 的 EGD 连续段内参考。";
            PhaseInfoText.Text = $"{choice.Label} · 过剩群延迟 EGD（ms）＝实测群延迟 − 同幅最小相位群延迟，再扣除 500–2000 Hz 中位值 {phase.OffsetMs:+0.000;-0.000;0} ms。"
                + $"有效点分布在 {curve.Band}，相对谱峰低于 {phase.ThresholdDb:0} dB 的弱点及不可靠区段留空。"
                + "把有效点按偏离零线的距离从小到大排列，P95 是排在 95% 位置的读数。段端指距边界一个原始频格以内，易受分析窗影响。纵轴仅为显示范围。";
            GroupDelayChart.Delay(CsdInput.MaskStoredDelay(m.GroupDelayMs ?? [],phase.Delay));
        }
        else
        {
            Fallback();
            PhaseInfoText.Text = "仅显示实测脉冲。缺少有效相位、信号不足、信噪比低于 20 dB、记录过短或中频有效点不足时，停用参考和过剩相位诊断。";
        }
        string source = ((ComboBoxItem)ResponseCombo.SelectedItem).Content.ToString()!;
        ImpulsePlot.Impulse(ir, m.ImpulsePeakIndex, rate);
        ImpulsePlot.Visibility = Visibility.Visible;
        ImpulseTitle.Text = $"{choice.Label} · {source} · 主峰附近波形（各自峰值归一，共用实测峰时间原点）";
        double available = (ir.Count-m.ImpulsePeakIndex)*1000d/rate;
        double range = Number(RangeCombo);
        bool perFrequency = NormCombo.SelectedIndex == 0;
        double span = Number(SpanCombo);
        DecayGrid grid;
        if (span == 0)
        {
            double requested = _bass ? Math.Min(40,Math.Floor(available*.48)) : Math.Min(5,Math.Floor(available*.5));
            double window = Math.Min(_bass ? 38 : 15,available-requested-.15);
            double minHz = Math.Max(_bass ? 60 : 200, Math.Ceiling(2150 / window));
            double maxHz = Math.Min(_bass ? 300 : 10000, Math.Floor(rate * .46));
            if ((_bass && (requested < 15 || minHz > 150)) || maxHz < minHz * 2)
            {
                Empty($"峰后记录 {available:0.##} ms，时间或频率范围不足以显示此预设。");
                return;
            }
            grid = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(ir,m.ImpulsePeakIndex,rate,requested,range,
                41,_bass ? 81 : 161,minHz,maxHz,perFrequency,window);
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
        if (ResponseCombo.SelectedIndex == 2 && _phase != null &&
            !_phase.Delay.Any(p => p.Milliseconds.HasValue && p.Hz >= f[0] && p.Hz <= f[^1]))
        {
            Empty("本段没有可用的过剩相位。请切换到实测脉冲或其他频段。");
            MethodInfoText.Text = limits;
            StatusText.Text = "缺少可靠数据，无法判断该频段的过剩相位。";
            DetailsText.Text = SweepWindowNote(m.AnalysisMethod) + "\n" + RepeatabilityLine(choice);
            return;
        }
        HeaderInfoText.Text = $"{f[0]:0.#}–{f[^1]:0.#} Hz   /   {t[0]:0.##}–{t[^1]:0.##} ms";
        Heatmap.SubtitleText = $"{choice.Label} · M1 · {source} · {(perFrequency ? "各频点峰值" : "全局峰值")}归一";
        Heatmap.SetData(grid);
        MethodInfoText.Text = grid.Method + "。零点为实测峰。" + limits +
            (Heatmap.Waterfall3D ? "拖动可调整 3D 视角，双击复位。" : "");
        StatusText.Text = "仅为有窗估计。请摘下重戴后复测，观察相同特征能否重现。单次拖尾不能判断音质。";
        DetailsText.Text = "从有限带宽的 M1 脉冲估计。参考由对数幅度重建，检测到带边截止时以边界幅值延拓。低频截止时，EGD 至少要求窗内有 40 个周期且频率不低于 280 Hz。过剩副本只保留相位差，弱频点渐隐。窗边、深谷和频带两端可能出现人为拖尾，瀑布图在 EGD 有效范围外仅供观察。\n"
            + $"M1 · {rate} Hz · 峰后记录 {available:0.##} ms · 脉冲 {ir.Count} 点 · 群延迟 {m.GroupDelayMs?.Count ?? 0} 点 · 衰减图 {f.Count} 个频点 × {t.Count} 个时刻。\n"
            + $"峰值 {m.PeakDb:0.0} dBFS · 信噪比估计 {CsdInput.DiagnosticSnr(m):0.0} dB{(CsdInput.LegacyGain(m) ? "（已扣除旧版理论增益）" : "")}。低频分辨率受分析窗长度限制。\n"
            + SweepWindowNote(m.AnalysisMethod) + "\n" + RepeatabilityLine(choice);
    }

    internal static string SweepWindowNote(string? method) => method switch
    {
        AudioService.ExtendedSweepMethod => "100 Hz 以下幅频采用 300 ms 长窗，60–100 Hz 平滑过渡。相位和脉冲沿用 120 ms 窗。",
        AudioService.StandardSweepMethod => "幅频、相位和脉冲均采用 120 ms 窗。",
        _ => "该记录的扫频分析窗长度无法确认。"
    };

    private string RepeatabilityLine(SideChoice choice)
    {
        var m = choice.Result;
        var parts = new List<string>();
        if (m != null && m.RepeatCount >= 2)
        {
            parts.Add(m.RepeatPhaseSpreadP95Deg is double deg && double.IsFinite(deg)
                ? $"同位连测峰对齐后，100 Hz–8 kHz 相位离散度 P95 为 {deg:0.0}°。离散越大，越应谨慎解释过剩相位。"
                : "本次缺少同位连测相位一致性数据。");
            parts.Add("连测若相位不一致，叠加平均可能抵消部分细节。同位连测不能验证摘下重戴后的稳定性。");
            if (m.RepeatStdMeanDb >= 0)
                parts.Add($"{m.RepeatCount} 次同位采集 · 100 Hz–8 kHz 幅度离散度{(m.AnalysisMethod == null ? "（旧版口径）" : "")} · 平均 {m.RepeatStdMeanDb:0.00} dB · P95 {m.RepeatStdP95Db:0.00} dB · 最大 {m.RepeatStdMaxDb:0.00} dB。");
            else
                parts.Add($"{m.RepeatCount} 次同位采集，缺少幅度离散度数据。");
        }

        bool left = ReferenceEquals(m, _session.Left);
        var hist = left ? _session.LeftHistory : _session.RightHistory;
        var usable = hist.Where(h => m != null && h.ModeCode == m.ModeCode && h.AnalysisMethod == m.AnalysisMethod &&
            h.InputDeviceId == m.InputDeviceId && h.OutputDeviceId == m.OutputDeviceId && h.CaptureSampleRate == m.CaptureSampleRate &&
            h.CalibrationSha256 == m.CalibrationSha256 && h.CalibrationName == m.CalibrationName &&
            h.HasSignal && !h.Clipping && h.Quality != "NeedsRetake" && h.SmoothCalibrated is { Count: >= 2 } c &&
            c[0].Frequency <= 100.00001 && c[^1].Frequency >= 7999.999).DistinctBy(h=>h.Timestamp).TakeLast(8).ToArray();
        int n = usable.Length;
        if (n < 2)
        {
            parts.Add("同一测量链的可比历史不足两组。");
        }
        else
        {
            try
            {
                var grid = FrequencyCurve.CreateLogGrid(180, 100, 8000);
                var curves = usable.Select(h => FrequencyCurve.NormalizeAt(h.SmoothCalibrated)).ToList();
                var stds = new List<double>();
                foreach (double f in grid)
                {
                    double mean = curves.Average(c => FrequencyCurve.InterpolateLog(c, f));
                    double var = curves.Sum(c => { double d = FrequencyCurve.InterpolateLog(c, f) - mean; return d * d; }) / (n-1);
                    stds.Add(Math.Sqrt(var));
                }
                stds.Sort();
                double avg = stds.Average(), p95 = stds[(int)Math.Ceiling(stds.Count * .95)-1], mx = stds[^1];
                parts.Add($"历史幅频波动（最近 {curves.Count} 组，无法确认是否重戴）：100 Hz–8 kHz 逐点标准差 平均 {avg:0.00} dB · P95 {p95:0.00} dB · 最大 {mx:0.00} dB。");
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
