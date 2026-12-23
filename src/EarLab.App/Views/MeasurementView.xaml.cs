using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class MeasurementView : UserControl
{
    private readonly EarLabSession _session;
    private bool _syncing;
    private bool _projectSyncing;
    private bool _busy;
    private bool _awaitingRight;
    private MeasurementResult? _pendingFirstSide;
    private CancellationTokenSource? _cts;
    private bool _subscribed;

    private sealed record Choice(string Value, string Label);
    private static readonly Choice[] ModeChoices =
    {
        new("auto", "自动 M1/M2"), new("sweep", "强制 M1 扫频"), new("noise", "强制 M2 幅频")
    };
    private static readonly Choice[] AmpChoices =
    {
        new("0.08", "低 · 0.08"), new("0.18", "标准 · 0.18"), new("0.28", "较响 · 0.28")
    };

    public MeasurementView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        InputCombo.SelectionChanged += InputCombo_SelectionChanged;
        OutputCombo.SelectionChanged += OutputCombo_SelectionChanged;
        ModeCombo.SelectionChanged += ModeCombo_SelectionChanged;
        AmpCombo.SelectionChanged += AmpCombo_SelectionChanged;
        ModeCombo.ItemsSource = ModeChoices; AmpCombo.ItemsSource = AmpChoices;
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => { _cts?.Cancel(); Unsubscribe(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) _cts?.Cancel(); };
        SyncAll();
    }

    private void Subscribe()
    {
        if (_subscribed) { SyncAll(); return; }
        _subscribed = true;
        _session.DevicesChanged += OnDevicesChanged;
        _session.OutputSelectionChanged += OnOutputSelectionChanged;
        _session.MeasurementsChanged += OnMeasurementsChanged;
        _session.CalibrationChanged += OnCalibrationChanged;
        SyncAll();
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return; _subscribed = false;
        _session.DevicesChanged -= OnDevicesChanged;
        _session.OutputSelectionChanged -= OnOutputSelectionChanged;
        _session.MeasurementsChanged -= OnMeasurementsChanged;
        _session.CalibrationChanged -= OnCalibrationChanged;
    }

    private void OnDevicesChanged() => Dispatcher.Invoke(SyncAll);
    private void OnOutputSelectionChanged() => Dispatcher.Invoke(SyncAll);
    private void OnMeasurementsChanged() => Dispatcher.Invoke(RefreshView);
    private void OnCalibrationChanged() => Dispatcher.Invoke(SyncCalibration);

    public void OnActivated() { SyncAll(); }

    private void SyncAll()
    {
        SyncDevices(); SyncCalibration(); SyncSettings(); SyncProjectFields(); RefreshView();
    }

    private void SyncProjectFields()
    {
        _projectSyncing = true;
        try
        {
            if (ProjectNameBox.Text != _session.ProjectName) ProjectNameBox.Text = _session.ProjectName;
            if (HeadphoneBox.Text != _session.HeadphoneName) HeadphoneBox.Text = _session.HeadphoneName;
            ProjectStatusText.Text = "本机草稿：已自动保存";
        }
        finally { _projectSyncing = false; }
    }

    private void ProjectNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_projectSyncing) return;
        _session.ProjectName = string.IsNullOrWhiteSpace(ProjectNameBox.Text) ? "未命名项目" : ProjectNameBox.Text.Trim();
        _session.HeadphoneName = string.IsNullOrWhiteSpace(HeadphoneBox.Text) ? "我的耳机" : HeadphoneBox.Text.Trim();
        _session.AutoSave();
    }

    private void SaveLocalButton_Click(object sender, RoutedEventArgs e)
    {
        _session.AutoSave();
        ProjectStatusText.Text = "本机草稿已保存 " + DateTime.Now.ToString("HH:mm:ss");
    }

    private void SaveAsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = ProjectFileDialogs.SaveAs(_session);
            if (path != null) ProjectStatusText.Text = "工程已保存：" + path;
        }
        catch (Exception ex) { ProjectStatusText.Text = "保存失败：" + ex.Message; }
    }

    private void LoadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var path = ProjectFileDialogs.LoadFrom(_session);
            if (path != null) { SyncAll(); ProjectStatusText.Text = "已载入工程：" + path; }
        }
        catch (Exception ex) { ProjectStatusText.Text = "载入失败：" + ex.Message; }
    }

    private void SyncDevices()
    {
        _syncing = true;
        try
        {
            InputCombo.ItemsSource = _session.CaptureDevices;
            OutputCombo.ItemsSource = _session.RenderDevices;
            InputCombo.SelectedItem = _session.CaptureDevices.FirstOrDefault(d => d.Id == _session.InputDeviceId);
            OutputCombo.SelectedItem = _session.RenderDevices.FirstOrDefault(d => d.Id == _session.OutputDeviceId);
        }
        finally { _syncing = false; }
        UpdateModeUi();
    }

    private void SyncSettings()
    {
        _syncing = true;
        try
        {
            ModeCombo.SelectedItem = ModeChoices.FirstOrDefault(c => c.Value == _session.ModeOverride) ?? ModeChoices[0];
            var amp = _session.OutputAmplitude;
            var chosen = AmpChoices.OrderBy(c => Math.Abs(double.Parse(c.Value, System.Globalization.CultureInfo.InvariantCulture) - amp)).First();
            AmpCombo.SelectedItem = chosen;
        }
        finally { _syncing = false; }
    }

    private void SyncCalibration()
    {
        if (_session.Calibration != null)
        {
            var c = _session.Calibration;
            CalText.Text = $"校准：{c.Name} · {c.RangeLabel} · 标准扣除";
            CalText.Foreground = (Brush)FindResource("GreenBrush");
            CalText.ToolTip = $"校准文件 SHA-256：{c.Sha256[..12]}…\n来源：{c.SourcePath}\n测量值 − 校准文件第二列。";
        }
        else
        {
            CalText.Text = "校准：未加载 — 曲线仅作探索";
            CalText.Foreground = (Brush)FindResource("GoldBrush");
        }
    }

    private void UpdateModeUi()
    {
        var mode = _session.CurrentMode();
        ModeBadgeText.Text = mode.Label;
        ModeBadge.BorderBrush = mode.Experimental ? new SolidColorBrush(Color.FromRgb(104, 86, 48)) : new SolidColorBrush(Color.FromRgb(42, 82, 106));
        ModeBadgeText.Foreground = mode.Experimental ? (Brush)FindResource("GoldBrush") : (Brush)FindResource("AccentBrush");
        ModeDetailText.Text = mode.Detail;
    }

    private void RefreshView()
    {
        RefreshChart(); RefreshQuality(); RefreshButtons();
    }

    private static ChartSeries Series(string label, IEnumerable<CurvePoint>? points, Color color, bool dashed = false, double thickness = 2.0)
    {
        var src = points?.ToList();
        IReadOnlyList<CurvePoint> pts = src == null ? Array.Empty<CurvePoint>() : FrequencyCurve.NormalizeAt(src);
        return new ChartSeries { Label = label, Points = pts, Color = color, Dashed = dashed, Thickness = thickness };
    }

    private void RefreshChart()
    {
        var list = new List<ChartSeries>();
        var target = _session.ActiveTarget;
        if (target != null) list.Add(Series("目标 · " + target.Name, target.Points, Color.FromRgb(244, 199, 90), true, 1.8));
        if (_session.Left?.SmoothCalibrated.Count > 0) list.Add(Series("左耳 L", _session.Left.SmoothCalibrated, Color.FromRgb(93, 183, 255), false, 2.0));
        if (_session.Right?.SmoothCalibrated.Count > 0) list.Add(Series("右耳 R", _session.Right.SmoothCalibrated, Color.FromRgb(255, 138, 128), false, 2.0));
        var avg = _session.GetAveragedCurve();
        if (avg != null) list.Add(Series("平均", avg, Color.FromRgb(242, 246, 252), false, 2.4));
        Chart.SetData(list);
    }

    private void RefreshQuality()
    {
        var items = new List<(string side, MeasurementResult m)>();
        if (_session.Left != null) items.Add(("左耳", _session.Left));
        if (_session.Right != null) items.Add(("右耳", _session.Right));
        if (items.Count == 0)
        {
            QualityText.Text = "尚无测量结果。";
            QualityText.Foreground = (Brush)FindResource("TextSecondary");
            WarningText.Text = "削波、底噪、有效范围和校准缺失都会记在这里；不通过时曲线仍可查看，但会带警告。";
            return;
        }
        var worst = items.Any(i => i.m.Quality == "NeedsRetake") ? "NeedsRetake" : (items.Any(i => i.m.Quality == "Usable") ? "Usable" : "Good");
        (string, Brush) q = worst switch { "Good" => ("通过", (Brush)FindResource("GreenBrush")), "Usable" => ("可用 · 注意", (Brush)FindResource("GoldBrush")), _ => ("需重测", (Brush)FindResource("RedBrush")) };
        QualityText.Text = $"{q.Item1}  ·  " + string.Join(" / ", items.Select(i => $"{i.side} {QualLabel(i.m.Quality)}"));
        QualityText.Foreground = q.Item2;
        var lines = new List<string>();
        foreach (var (side, m) in items)
        {
            lines.Add($"{side}峰值 {m.PeakDb:0.0} dBFS · 估计信噪比 {CsdInput.DiagnosticSnr(m):0.0} dB{(CsdInput.LegacyGain(m) ? "（已扣除旧版理论增益）" : "")} · {m.ModeCode} · {QualLabel(m.Quality)}");
            if (m.NoiseRms20HzTo20KHzDb is double bandNoise && double.IsFinite(bandNoise))
                lines.Add($"播放前底噪（dBFS） · 全频 {m.NoiseFloorDb:0.0} · 20 Hz–20 kHz {bandNoise:0.0}");
        }
        if (_session.Left != null && _session.Right != null)
        {
            if (_session.Left.OutputDeviceId != _session.Right.OutputDeviceId)
                lines.Add("注意：左右耳使用了不同的输出链，对比前请确认这是有意切换。");
            if (_session.Left.ModeCode != _session.Right.ModeCode)
                lines.Add("注意：左右耳使用了不同测量模式（M1/M2），左右差包含方法差异。");
            if (MeasurementReview.ShapeDifference(_session.Left,_session.Right) is double diff)
                lines.Add($"左右形状误差（100 Hz–8 kHz，扣除平均电平差）{diff:0.00} dB" +
                    (diff > 3.5 ? "。建议检查佩戴深度和接线。" : ""));
            else lines.Add("两耳的有效频段或测量条件不一致，暂不比较左右形状。");
        }
        var allWarn = items.SelectMany(i => i.m.Warnings).Where(w=>!w.Contains("IR 底噪约")).Distinct().ToList();
        WarningText.Text = string.Join("\n", lines.Concat(allWarn).Distinct());
    }

    private static string QualLabel(string q) => q switch { "Good" => "通过", "Usable" => "可用", _ => "需重测" };

    private void RefreshButtons()
    {
        if (_pendingFirstSide != null && _pendingFirstSide != _session.Left && _pendingFirstSide != _session.Right)
        {
            _pendingFirstSide = null;
            _awaitingRight = false;
        }
        bool stopping = _cts?.IsCancellationRequested == true;
        StartButton.IsEnabled = !stopping;
        TestLevelButton.IsEnabled = !_busy;
        if (_busy) StartButton.Content = stopping ? "正在停止…" : "停止";
        else if (_awaitingRight) StartButton.Content = "继续：换好右耳塞后测右耳";
        else StartButton.Content = "开始测量：先左耳";
        LeftOnlyButton.IsEnabled = !_busy; RightOnlyButton.IsEnabled = !_busy;
        GoTuneButton.IsEnabled = _session.HasMeasurement && !_busy;
        if (_busy) StepText.Text = "正在采集与计算，请保持安静并不要碰耳机。";
        else if (_awaitingRight) StepText.Text = "① 左耳完成 ✓   ② 请换成右耳塞 → 点上方『继续：换好右耳塞后测右耳』";
        else if (_session.Left != null && _session.Right != null) StepText.Text = "左右耳均已完成 ✓  可直接去调音，或用下方按钮单边重测。";
        else if (_session.Left != null) StepText.Text = "左耳已完成 ✓  可测右耳，或只保留单边。";
        else if (_session.Right != null) StepText.Text = "右耳已完成 ✓  可测左耳，或只保留单边。";
        else StepText.Text = "① 放入左耳塞 → 点开始 → ② 换成右耳塞 → 点继续";
        UpdateModeUi();
    }

    private void InputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (InputCombo.SelectedItem is AudioDeviceInfo d) { _session.SelectInputDevice(d.Id); UpdateModeUi(); }
    }

    private void OutputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (OutputCombo.SelectedItem is AudioDeviceInfo d) { _session.SelectOutputDevice(d.Id); UpdateModeUi(); }
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return; if (ModeCombo.SelectedItem is Choice c) { _session.SetModeOverride(c.Value); UpdateModeUi(); }
    }

    private void AmpCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return; if (AmpCombo.SelectedItem is Choice c) _session.SetOutputAmplitude(double.Parse(c.Value, System.Globalization.CultureInfo.InvariantCulture));
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) { _session.RefreshDevices(); StatusText.Text = "已刷新音频设备。"; }

    private void ImportCalButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择人工耳校准文件", Filter = "校准文本|*.txt;*.csv;*.frd;*.cal|所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        _session.LoadCalibration(dlg.FileName);
        SyncCalibration();
        StatusText.Text = _session.Calibration != null ? $"已加载校准：{Path.GetFileName(_session.Calibration.SourcePath)}" + (_session.CalibrationWarnings.Count > 0 ? "（有提醒，见校准页面）" : "") : "校准加载失败：" + string.Join("；", _session.CalibrationWarnings);
    }

    private async void TestLevelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true; _cts = new CancellationTokenSource(); RefreshButtons();
        LevelText.Text = "正在试音并采集输入…"; StatusText.Text = "正在试音，点击「停止」可取消。";
        try
        {
            var res = await _session.Audio.CheckLevelAsync(_session.OutputDeviceId, _session.InputDeviceId, ChannelSide.Left, _session.OutputAmplitude, _cts.Token);
            _cts.Token.ThrowIfCancellationRequested();
            LevelText.Text = res.Message;
            LevelText.Foreground = res.HasSignal ? (Brush)FindResource("GreenBrush") : (Brush)FindResource("GoldBrush");
            StatusText.Text = res.HasSignal ? "试音通过：输入有有效信号。" : "试音完成，但输入信号不足。";
        }
        catch (Exception ex) when (ex is OperationCanceledException || _cts?.IsCancellationRequested == true)
        {
            LevelText.Text = "";
            StatusText.Text = "试音已停止。";
        }
        catch (Exception ex) { LevelText.Text = "试音失败：" + ex.Message; LevelText.Foreground = (Brush)FindResource("RedBrush"); }
        finally { _busy = false; _cts?.Dispose(); _cts = null; RefreshButtons(); }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            _cts?.Cancel();
            RefreshButtons();
            return;
        }
        if (_awaitingRight) await MeasureSideAsync(ChannelSide.Right, false);
        else await MeasureSideAsync(ChannelSide.Left, true);
    }

    private async void LeftOnlyButton_Click(object sender, RoutedEventArgs e) { if (!_busy) await MeasureSideAsync(ChannelSide.Left, false); }
    private async void RightOnlyButton_Click(object sender, RoutedEventArgs e) { if (!_busy) await MeasureSideAsync(ChannelSide.Right, false); }

    private async Task MeasureSideAsync(ChannelSide side, bool armRightAfter)
    {
        if (_busy) return;
        _busy = true; _cts = new CancellationTokenSource(); RefreshButtons(); LevelText.Text = "";
        try
        {
            var result = await MeasureOneAsync(side);
            _cts.Token.ThrowIfCancellationRequested();
            if (!GuidedAutoRunner.IsUsable(result))
            {
                StatusText.Text = result.Clipping ? "输入过强，请降低电平后重测。已保留原数据。" :
                    GuidedAutoRunner.SealRetakeMessage(result, side == ChannelSide.Left ? "左耳" : "右耳")
                    ?? "测量未通过。请检查接线、密封和底噪后重测，原数据已保留。";
                return;
            }
            // 从实际完成的这一组配对，不能从上个项目或旧报告取回另一耳。
            bool completesPair = !armRightAfter && _pendingFirstSide is { } first && first.Side != result.Side
                && (first == _session.Left || first == _session.Right);
            if (completesPair && !MeasurementReview.SameSetup(_pendingFirstSide!, result))
            {
                StatusText.Text = "测量条件已改变。请恢复原设备和测量模式，或从左耳重新开始。";
                _awaitingRight = false;
                return;
            }
            if (!completesPair) _session.ResetGuidedRun();
            _session.SetMeasurement(result);
            _pendingFirstSide = completesPair ? null : result;
            _awaitingRight = !completesPair && armRightAfter;
            _session.InitializePresetsFromMeasurement(singleSideComplete: !completesPair && !armRightAfter);
            StatusText.Text = _awaitingRight ? "左耳已出曲线，请换右耳塞后继续。" : "测量完成。";
            if (completesPair) MeasurementReview.Completed(this, _session, message => StatusText.Text = message);
        }
        catch (Exception ex) when (ex is OperationCanceledException || _cts?.IsCancellationRequested == true) { LevelText.Text = ""; StatusText.Text = "已取消测量，保留原数据。"; }
        catch (Exception ex) { StatusText.Text = "测量失败：" + ex.Message; StatusText.Foreground = (Brush)FindResource("RedBrush"); }
        finally
        {
            _busy = false; _cts?.Dispose(); _cts = null; RefreshButtons(); RefreshView();
            if (StatusText.Text.StartsWith("测量失败")) StatusText.Foreground = (Brush)FindResource("RedBrush"); else StatusText.Foreground = (Brush)FindResource("TextSecondary");
        }
    }

    private async Task<MeasurementResult> MeasureOneAsync(ChannelSide side)
    {
        var mode = _session.CurrentMode();
        if (string.IsNullOrEmpty(_session.OutputDeviceId) || string.IsNullOrEmpty(_session.InputDeviceId)) throw new InvalidOperationException("请先选择输入与输出设备。");
        var req = new MeasurementRequest
        {
            InputDeviceId = _session.InputDeviceId, OutputDeviceId = _session.OutputDeviceId, Side = side,
            ModeOverride = _session.ModeOverride, Amplitude = _session.OutputAmplitude,
            SweepSeconds = 3.2, NoiseSeconds = 6.0
        };
        string sideName = side == ChannelSide.Left ? "左耳" : "右耳";
        StatusText.Text = $"正在测量{sideName} · {mode.Label}…";
        var token = _cts!.Token;
        var progress = new Progress<string>(s => { if (!token.IsCancellationRequested && _cts?.Token == token) StatusText.Text = $"{sideName}：{s}"; });
        var result = await _session.Audio.MeasureAsync(req, _session.Calibration, progress, token);
        token.ThrowIfCancellationRequested();
        LevelText.Text = $"最近：{sideName} · 峰值 {result.PeakDb:0.0} dBFS · SNR {result.SnrDb:0.0} dB";
        LevelText.Foreground = result.Quality == "Good" ? (Brush)FindResource("GreenBrush") : (result.Quality == "Usable" ? (Brush)FindResource("GoldBrush") : (Brush)FindResource("RedBrush"));
        return result;
    }

    private void GoTuneButton_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowPage("tune");
}
