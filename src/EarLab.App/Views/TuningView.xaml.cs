using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class TuningView : UserControl
{
    private readonly EarLabSession _session;
    private readonly List<BandVm> _bands = new();
    private readonly List<BandRowUi> _rows = new();
    private double _preampDb;
    private string _source = "未调音";
    private bool _autoPreamp = true;
    private bool _syncing;
    private bool _suppressSessionEvent;
    private bool _busy;
    private bool _subscribed;
    private bool _chartDragUndoArmed = true;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Color MeasuredColor = Color.FromRgb(242, 246, 252);
    private static readonly Color TargetColor = Color.FromRgb(244, 199, 90);
    private static readonly Color EffectColor = Color.FromRgb(185, 156, 255);
    private static readonly Color PredictedColor = Color.FromRgb(111, 227, 161);
    private static readonly Color HandleColor = Color.FromRgb(55, 214, 230);

    private sealed record FitChoice(int Bands, string Label);
    private sealed record TypeChoice(EqBandType Type, string Label);
    private static readonly FitChoice[] FitChoices = { new(20, "20 段 · 默认"), new(10, "10 段"), new(5, "5 段 · 快速") };
    private static readonly TypeChoice[] TypeChoices =
    {
        new(EqBandType.Peak, "PK 峰值"), new(EqBandType.LowShelf, "LSC 低架"), new(EqBandType.HighShelf, "HSC 高架"),
        new(EqBandType.LowPass, "低通"), new(EqBandType.HighPass, "高通"), new(EqBandType.BandPass, "带通"), new(EqBandType.Notch, "陷波")
    };

    private sealed class BandVm
    {
        public bool Enabled = true, Locked;
        public EqBandType Type = EqBandType.Peak;
        public double Frequency = 1000, GainDb = 0, Q = 1.0;
        public static BandVm FromModel(EqBand b) => new() { Enabled = b.Enabled, Locked = b.Locked, Type = b.Type, Frequency = b.Frequency, GainDb = b.GainDb, Q = b.Q };
        public EqBand ToModel() => new() { Enabled = Enabled, Locked = Locked, Type = Type, Frequency = Frequency, GainDb = GainDb, Q = Q };
    }

    private sealed class BandRowUi
    {
        public BandVm Band = null!;
        public CheckBox Enabled = null!; public ComboBox Type = null!; public TextBox Frequency = null!, Gain = null!, Q = null!; public Button Delete = null!;
    }

    public TuningView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        FitBandsCombo.ItemsSource = FitChoices;
        FitBandsCombo.SelectionChanged += FitBandsCombo_SelectionChanged;
        Chart.HandleDragged += Chart_HandleDragged;
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
        SyncAll();
    }

    private void Subscribe()
    {
        if (_subscribed) { SyncAll(); return; }
        _subscribed = true;
        _session.EqChanged += OnExternalEqChanged;
        _session.MeasurementsChanged += OnMeasurementsChanged;
        _session.MeasurementSystemChanged += OnMeasurementsChanged;
        _session.SavedVersionChanged += OnSavedVersionChanged;
        _session.CalibrationChanged += OnCalibrationChanged;
        _session.Player.StateChanged += OnPlayerStateChanged;
        SyncAll();
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return; _subscribed = false;
        _session.EqChanged -= OnExternalEqChanged;
        _session.MeasurementsChanged -= OnMeasurementsChanged;
        _session.MeasurementSystemChanged -= OnMeasurementsChanged;
        _session.SavedVersionChanged -= OnSavedVersionChanged;
        _session.CalibrationChanged -= OnCalibrationChanged;
        _session.Player.StateChanged -= OnPlayerStateChanged;
    }

    private void OnExternalEqChanged() { if (_suppressSessionEvent) return; Dispatcher.Invoke(() => { if (!_busy) ReloadFromSession(); }); }
    private void OnMeasurementsChanged() => Dispatcher.Invoke(() => { SyncTargets(); UpdateAll(); });
    private void OnSavedVersionChanged() => Dispatcher.Invoke(UpdateSavedText);
    private void OnCalibrationChanged() => Dispatcher.Invoke(UpdateAll);
    private void OnPlayerStateChanged() => Dispatcher.BeginInvoke(UpdateSavedText);
    public void OnActivated()
    {
        SyncAll();
        if (!string.IsNullOrWhiteSpace(_session.StatusMessage))
        {
            TuneStatusText.Text = _session.StatusMessage;
            TuneStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
    }

    private void SyncAll() { SyncTargets(); SyncFitCombo(); ReloadFromSession(); }

    private void SyncTargets()
    {
        _syncing = true;
        try
        {
            var t = _session.ActiveTarget;
            TargetHubView.ShowCompatibility(_session, t, RigDecisionText);
            AutoFitButton.IsEnabled = !_busy && t != null && RigCompatibility.Evaluate(_session, t).CanAutoFit &&
                (GuidedAutoRunner.IsUsable(_session.Left) || GuidedAutoRunner.IsUsable(_session.Right));
            TargetPickerButton.Content = t == null ? "选择调音目标…" : $"{t.Name}  ▾";
            TargetPickerButton.ToolTip = t == null ? "打开调音目标中心" : $"当前：{t.Group} · {t.Name}\n点击查看详细介绍或更换标准 / 耳机曲线库。";
        }
        finally { _syncing = false; }
    }

    private void SyncFitCombo()
    {
        _syncing = true;
        try { FitBandsCombo.SelectedItem = FitChoices.FirstOrDefault(c => c.Bands == _session.Settings.FitBands) ?? FitChoices[0]; }
        finally { _syncing = false; }
    }

    private void ReloadFromSession()
    {
        if (_busy) return;
        _syncing = true;
        try
        {
            _bands.Clear();
            foreach (var b in _session.CurrentBands) _bands.Add(BandVm.FromModel(b));
            _preampDb = _session.CurrentPreampDb; _source = _session.CurrentEqSource; _autoPreamp = true;
            PreampBox.Text = Fmt(_preampDb);
            SyncTargets();
            RebuildRows();
            UpdateAll();
        }
        finally { _syncing = false; }
        UpdateSavedText();
    }

    private static string Fmt(double v) => v.ToString("0.0", Inv);
    private static string Fmt2(double v) => v.ToString("0.##", Inv);

    private void RebuildRows()
    {
        BandsPanel.Children.Clear(); _rows.Clear();
        for (int i = 0; i < _bands.Count; i++) BandsPanel.Children.Add(BuildRow(i, _bands[i]));
        EmptyBandsText.Visibility = _bands.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BandCountText.Text = $"{_bands.Count} / 20 段";
    }

    private Grid BuildRow(int index, BandVm vm)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        var rowUi = new BandRowUi { Band = vm };
        var check = new CheckBox { IsChecked = vm.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), ToolTip = "启用/旁路该段" };
        check.Click += (_, _) => { vm.Enabled = check.IsChecked == true; ApplyUserChange(false, true); };
        Grid.SetColumn(check, 0); row.Children.Add(check); rowUi.Enabled = check;
        var num = new TextBlock { Text = (index + 1).ToString(Inv), Foreground = (Brush)FindResource("TextMuted"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(num, 1); row.Children.Add(num);
        var type = new ComboBox { ItemsSource = TypeChoices, DisplayMemberPath = "Label", SelectedItem = TypeChoices.First(t => t.Type == vm.Type), Padding = new Thickness(3, 1, 2, 1), FontSize = 11.5, MinHeight = 27, Height = 27, Margin = new Thickness(0, 0, 4, 0) };
        type.SelectionChanged += (_, _) =>
        {
            if (_syncing || type.SelectedItem is not TypeChoice tc || vm.Type == tc.Type) return;
            vm.Type = tc.Type;
            if (vm.Type == EqBandType.LowShelf) { vm.Q = Math.Clamp(vm.Q, 0.5, 1.2); vm.Q = 0.7; rowUi.Q.Text = Fmt2(vm.Q); }
            else if (vm.Type == EqBandType.HighShelf) { vm.Q = 0.7; rowUi.Q.Text = Fmt2(vm.Q); }
            ApplyUserChange(false, true);
        };
        Grid.SetColumn(type, 2); row.Children.Add(type); rowUi.Type = type;
        var freq = NumBox(vm.Frequency, "0.##"); var gain = NumBox(vm.GainDb, "0.##"); var q = NumBox(vm.Q, "0.###");
        freq.ToolTip = "中心/转折频率 Hz（20–20,000）"; gain.ToolTip = "增益 dB（−24…+24；建议在自动拟合范围内）"; q.ToolTip = "Q 值（0.1–10）；高频窄峰请谨慎";
        freq.LostFocus += (_, _) => CommitNumber(freq, vm, NumKind.Frequency); gain.LostFocus += (_, _) => CommitNumber(gain, vm, NumKind.Gain); q.LostFocus += (_, _) => CommitNumber(q, vm, NumKind.Q);
        freq.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitNumber(freq, vm, NumKind.Frequency); e.Handled = true; } };
        gain.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitNumber(gain, vm, NumKind.Gain); e.Handled = true; } };
        q.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitNumber(q, vm, NumKind.Q); e.Handled = true; } };
        Grid.SetColumn(freq, 3); Grid.SetColumn(gain, 4); Grid.SetColumn(q, 5); row.Children.Add(freq); row.Children.Add(gain); row.Children.Add(q);
        rowUi.Frequency = freq; rowUi.Gain = gain; rowUi.Q = q;
        var del = new Button { Content = "✕", Style = (Style)FindResource("SmallButton"), Padding = new Thickness(2, 1, 2, 1), MinWidth = 24, MinHeight = 26, FontSize = 10.5, ToolTip = "删除该频段" };
        del.Click += (_, _) => { _bands.Remove(vm); _autoPreamp = true; ApplyUserChange(true, true); };
        Grid.SetColumn(del, 6); row.Children.Add(del); rowUi.Delete = del;
        _rows.Add(rowUi);
        return row;
    }

    private enum NumKind { Frequency, Gain, Q }
    private TextBox NumBox(double value, string fmt) => new() { Text = value.ToString(fmt, Inv), FontSize = 11.5, Padding = new Thickness(4, 2, 4, 2), Height = 27, Margin = new Thickness(0, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center };

    private static bool TryParseNumber(string? s, out double v) => double.TryParse(s, NumberStyles.Float, Inv, out v) || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v);

    private void CommitNumber(TextBox box, BandVm vm, NumKind kind)
    {
        if (_syncing) return;
        if (!TryParseNumber(box.Text, out double v)) { ResetNumBox(box, vm, kind); return; }
        switch (kind)
        {
            case NumKind.Frequency: v = Math.Clamp(v, 20, 20000); vm.Frequency = v; box.Text = v.ToString("0.##", Inv); break;
            case NumKind.Gain: v = Math.Clamp(v, -24, 24); vm.GainDb = v; box.Text = v.ToString("0.##", Inv); break;
            case NumKind.Q: v = Math.Clamp(v, 0.1, 10); vm.Q = v; box.Text = v.ToString("0.###", Inv); break;
        }
        ApplyUserChange(false, true);
    }

    private void ResetNumBox(TextBox box, BandVm vm, NumKind kind) => box.Text = (kind switch { NumKind.Frequency => vm.Frequency.ToString("0.##", Inv), NumKind.Gain => vm.GainDb.ToString("0.##", Inv), _ => vm.Q.ToString("0.###", Inv) });

    private void EnsureSafePreamp()
    {
        var enabled = _bands.Where(b => b.Enabled).Select(b => b.ToModel()).ToList();
        double safe = EqMath.ComputeSafePreampDb(enabled, 48000);
        if (_autoPreamp || _preampDb > safe + 1e-6) { _preampDb = safe; _autoPreamp = true; }
        PreampBox.Text = Fmt(_preampDb);
    }

    private void ApplyUserChange(bool rebuildRows, bool autoSave, bool markManual = true, string? status = null, bool pushUndo = true)
    {
        if (_syncing || _busy) return;
        EnsureSafePreamp();
        if (markManual)
        {
            if (_source == "未调音" || string.IsNullOrWhiteSpace(_source)) _source = "手动 EQ";
            else if (!_source.EndsWith(" · 手调", StringComparison.Ordinal)) _source += " · 手调";
        }
        _suppressSessionEvent = true;
        try { _session.SetEq(_bands.Select(b => b.ToModel()).ToList(), _preampDb, _source, false, autoSave, pushUndo: pushUndo, manualEdit: true); }
        finally { _suppressSessionEvent = false; }
        if (rebuildRows) RebuildRows();
        UpdateAll();
        if (status != null) { TuneStatusText.Text = status; TuneStatusText.Foreground = (Brush)FindResource("TextSecondary"); }
    }

    private void UpdateAll()
    {
        UpdateChart(); UpdateResidual(); UpdateSavedText();
        EmptyBandsText.Visibility = _bands.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BandCountText.Text = $"{_bands.Count} / 20 段";
    }

    private void UpdateChart()
    {
        var measured = _session.GetAveragedCurve();
        var mNorm = measured != null ? FrequencyCurve.NormalizeAt(measured) : null;
        var target = _session.ActiveTarget;
        if (target != null && RigCompatibility.Evaluate(_session, target) is { CanAutoFit: false, CanExplore: false }) target = null;
        var tNorm = target != null ? FrequencyCurve.NormalizeAt(target.Points) : null;
        var models = _bands.Where(b => b.Enabled).Select(b => b.ToModel()).ToList();
        var effect = EqMath.EffectCurve(models, 48000, 480);
        double e1k = FrequencyCurve.InterpolateLog(effect, 1000);
        var effectNorm = effect.Select(p => new CurvePoint(p.Frequency, p.ValueDb - e1k)).ToList();
        var series = new List<ChartSeries>();
        if (mNorm != null) series.Add(new ChartSeries { Label = "实测平均", Points = mNorm, Color = MeasuredColor, Thickness = 2.2 });
        if (tNorm != null) series.Add(new ChartSeries { Label = "目标 · " + target!.Name, Points = tNorm, Color = TargetColor, Thickness = 1.8, Dashed = true });
        bool hasEnabled = models.Count > 0;
        if (hasEnabled)
        {
            series.Add(new ChartSeries { Label = "EQ 效果", Points = effectNorm, Color = EffectColor, Thickness = 1.8 });
            if (mNorm != null)
            {
                var pred = mNorm.Select(p => new CurvePoint(p.Frequency, p.ValueDb + FrequencyCurve.InterpolateLog(effectNorm, p.Frequency))).ToList();
                series.Add(new ChartSeries { Label = "预测（非实测）", Points = pred, Color = PredictedColor, Thickness = 2.3, Dashed = true });
            }
        }
        var handles = new List<ChartHandle>();
        for (int i = 0; i < _bands.Count; i++)
        {
            var b = _bands[i];
            if (b.Enabled && b.Type is EqBandType.Peak or EqBandType.LowShelf or EqBandType.HighShelf)
                handles.Add(new ChartHandle { Index = i, Frequency = b.Frequency, GainDb = b.GainDb, Color = HandleColor });
        }
        Chart.SetData(series, handles);
    }

    private void UpdateResidual()
    {
        var measured = _session.GetAveragedCurve(); var target = _session.ActiveTarget;
        if (target != null && !RigCompatibility.Evaluate(_session, target).CanAutoFit)
        {
            ResidualText.Text = "测量与目标尚未确认兼容，暂停计算贴合度。可继续手动调整频段。";
            ResidualText.Foreground = Brushes.Gold;
            return;
        }
        if (measured == null || target == null)
        {
            ResidualText.Text = target == null ? "残差：没有可用目标曲线。" : "残差：先到测量页测一条曲线，才可计算与目标的贴合度；仍可手动/载入 OPRA 预置试听。";
            ResidualText.Foreground = (Brush)FindResource("TextSecondary"); return;
        }
        var grid = FrequencyCurve.CreateLogGrid();
        var M = FrequencyCurve.ResampleLog(FrequencyCurve.NormalizeAt(measured), grid);
        var T = FrequencyCurve.ResampleLog(FrequencyCurve.NormalizeAt(target.Points), grid);
        var models = _bands.Where(b => b.Enabled).Select(b => b.ToModel()).ToList();
        var effect = EqMath.EffectCurve(models, 48000, 480);
        double e1k = FrequencyCurve.InterpolateLog(effect, 1000);
        var E = FrequencyCurve.ResampleLog(effect, grid).Select(v => v - e1k).ToArray();
        double before = 0, after = 0; int n = 0;
        for (int i = 0; i < grid.Length; i++)
        {
            if (grid[i] < 100 || grid[i] > 8000) continue;
            double r0 = T[i] - M[i]; double r1 = T[i] - M[i] - E[i];
            before += r0 * r0; after += r1 * r1; n++;
        }
        before = n > 0 ? Math.Sqrt(before / n) : 0; after = n > 0 ? Math.Sqrt(after / n) : 0;
        bool any = models.Count > 0;
        ResidualText.Text = $"残差（100 Hz–8 kHz RMS）：{before:0.00} dB → {after:0.00} dB" + (any ? "（预测，非实测）" : "（当前无启用 EQ）");
        ResidualText.Foreground = any && after < before - 0.05 ? (Brush)FindResource("GreenBrush") : (Brush)FindResource("TextSecondary");
    }

    private void UpdateSavedText()
    {
        var v = _session.SavedVersion;
        if (v == null)
        {
            SavedText.Text = "尚未锁定基准 · 点「设为基准」后再调参数即可耳听对比改动前后";
            CompareAbButton.IsEnabled = false;
            CompareAbButton.Content = "切至基准";
        }
        else
        {
            var pst = _session.Player.GetState();
            bool listeningRef = pst.ReferenceAvailable && pst.UseReference;
            SavedText.Text = $"已锁定：{v.Name} · {v.Bands.Count(b => b.Enabled)} 段 · 前置 {v.PreampDb:0.0} dB ({v.CreatedAt:HH:mm})" +
                             (listeningRef ? " · 正在试听基准" : "");
            CompareAbButton.IsEnabled = !_busy && pst.ReferenceAvailable;
            CompareAbButton.Content = listeningRef ? "切回当前" : "切至基准";
        }
    }

    private void TargetPickerButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) (Window.GetWindow(this) as MainWindow)?.ShowTargetLibrary("tune");
    }

    private void FitBandsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || FitBandsCombo.SelectedItem is not FitChoice c) return;
        _session.SetFitBands(c.Bands);
        TuneStatusText.Text = $"自动拟合上限 {c.Bands} 段；选择 20 段时会尽量用满 20 段，不再悄悄压回 6 段。听感配方/自动校验同样使用此段数。"; TuneStatusText.Foreground = (Brush)FindResource("TextMuted");
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SyncTargets();
        AddBandButton.IsEnabled = !busy && _bands.Count < 20; ClearButton.IsEnabled = !busy;
        AutoPreampButton.IsEnabled = !busy; PreampBox.IsEnabled = !busy;
        SaveVersionButton.IsEnabled = !busy;
        CompareAbButton.IsEnabled = !busy && _session.SavedVersion != null && _session.Player.GetState().ReferenceAvailable;
        ExportApoButton.IsEnabled = !busy; ExportCsvButton.IsEnabled = !busy;
        ImportRlpButton.IsEnabled = !busy; ImportReportButton.IsEnabled = !busy;
        FitBandsCombo.IsEnabled = !busy; TargetPickerButton.IsEnabled = !busy; Chart.AllowHandleDrag = !busy;
    }

    private async void AutoFitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var usableResults = new[] { _session.Left, _session.Right }.Where(GuidedAutoRunner.IsUsable).ToList();
        if (usableResults.Count == 0) { TuneStatusText.Text = "还没有可用的实测曲线：请先完成至少一边质量合格的测量，或载入 OPRA 预置试听。"; TuneStatusText.Foreground = (Brush)FindResource("GoldBrush"); return; }
        var target = _session.ActiveTarget;
        if (target == null) { TuneStatusText.Text = "没有可用目标曲线。"; TuneStatusText.Foreground = (Brush)FindResource("RedBrush"); return; }
        var decision = RigCompatibility.Evaluate(_session, target);
        if (!decision.CanAutoFit) { TuneStatusText.Text = decision.Reason; TuneStatusText.Foreground = Brushes.Gold; return; }
        int n = FitBandsCombo.SelectedItem is FitChoice fc ? fc.Bands : 20;
        _session.SetFitBands(n);
        SetBusy(true);
        TuneStatusText.Text = $"正在按实测曲线拟合 EQ（{n} 段）…"; TuneStatusText.Foreground = (Brush)FindResource("TextSecondary");
        try
        {
            var outcome = await GuidedAutoRunner.FitWithDefaultsAsync(_session, CancellationToken.None, msg => Dispatcher.Invoke(() => TuneStatusText.Text = msg));
            if (!outcome.Success)
            {
                TuneStatusText.Text = outcome.Message; TuneStatusText.Foreground = (Brush)FindResource("RedBrush");
            }
            else
            {
                TuneStatusText.Text = _session.StatusMessage;
                TuneStatusText.Foreground = (Brush)FindResource("GreenBrush");
            }
        }
        catch (Exception ex) { TuneStatusText.Text = "自动调音失败：" + ex.Message; TuneStatusText.Foreground = (Brush)FindResource("RedBrush"); }
        finally { SetBusy(false); ReloadFromSession(); }
    }

    private void AddBandButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return; if (_bands.Count >= 20) { TuneStatusText.Text = "最多 20 段。"; TuneStatusText.Foreground = (Brush)FindResource("GoldBrush"); return; }
        _bands.Add(new BandVm { Enabled = true, Type = EqBandType.Peak, Frequency = 1000, GainDb = 0, Q = 1.0 });
        _autoPreamp = true; ApplyUserChange(true, true); TuneStatusText.Text = "已添加一段 PK 1 kHz（默认 0 dB）；请修改参数后再试听。"; TuneStatusText.Foreground = (Brush)FindResource("TextSecondary");
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return; _bands.Clear(); _preampDb = 0; _autoPreamp = true; PreampBox.Text = "0.0"; _source = "未调音"; ApplyUserChange(true, true, markManual: false);
        TuneStatusText.Text = "已清空 EQ（播放器进入无 EQ 对等响度模式）。"; TuneStatusText.Foreground = (Brush)FindResource("TextSecondary");
    }

    private void AutoPreampButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return; _autoPreamp = true; EnsureSafePreamp(); ApplyUserChange(false, true);
        TuneStatusText.Text = $"前置增益已按 20 Hz–20 kHz 叠加峰值设为安全值 {_preampDb:0.0} dB。"; TuneStatusText.Foreground = (Brush)FindResource("TextSecondary");
    }

    private void PreampBox_LostFocus(object sender, RoutedEventArgs e) => CommitPreamp();
    private void PreampBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) { CommitPreamp(); e.Handled = true; } }

    private void CommitPreamp()
    {
        if (_syncing || _busy) return;
        if (!TryParseNumber(PreampBox.Text, out double v)) { PreampBox.Text = Fmt(_preampDb); return; }
        double safe = EqMath.ComputeSafePreampDb(_bands.Where(b => b.Enabled).Select(b => b.ToModel()).ToList(), 48000);
        if (v > safe + 0.001) { v = safe; TuneStatusText.Text = $"前置增益不能高于安全值 {safe:0.0} dB，已限制为安全值。"; TuneStatusText.Foreground = (Brush)FindResource("GoldBrush"); }
        _preampDb = Math.Clamp(v, -48, 12); _autoPreamp = false; PreampBox.Text = Fmt(_preampDb);
        ApplyUserChange(false, true, markManual: false);
    }

    private void Chart_HandleDragged(object? sender, ChartBandEditEventArgs e)
    {
        if (_busy || e.Index < 0 || e.Index >= _bands.Count) return;
        if (_chartDragUndoArmed)
        {
            _chartDragUndoArmed = false;
            _session.PushUndoSnapshot();
        }
        var vm = _bands[e.Index];
        vm.Frequency = Math.Clamp(e.Frequency, 20, 20000); vm.GainDb = Math.Clamp(e.GainDb, -24, 24);
        if (e.Index < _rows.Count)
        {
            _rows[e.Index].Frequency.Text = vm.Frequency.ToString("0.##", Inv);
            _rows[e.Index].Gain.Text = vm.GainDb.ToString("0.##", Inv);
        }
        ApplyUserChange(false, e.Completed, status: e.Completed ? $"已手动调整第 {e.Index + 1} 段：{vm.Frequency:0} Hz / {vm.GainDb:+0.0;-0.0;0.0} dB（Ctrl+Z 可撤销）。" : null, pushUndo: false);
        if (e.Completed) _chartDragUndoArmed = true;
    }

    private void SaveVersionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var v = _session.SaveVersion();
        UpdateSavedText(); TuneStatusText.Text = $"已锁定对比基准：{v.Name}。现在改动任意频段后点「切至基准」或底部对比按钮即可 A/B 盲听。"; TuneStatusText.Foreground = (Brush)FindResource("GreenBrush");
    }

    private void CompareAbButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var pst = _session.Player.GetState();
        if (!pst.ReferenceAvailable) return;
        bool next = !pst.UseReference;
        _session.UseReference(next);
        UpdateSavedText();
        TuneStatusText.Text = next ? "试听已切至：锁定的对比基准版本。" : "试听已切回：当前编辑中的调音方案。";
        TuneStatusText.Foreground = (Brush)FindResource("AccentBrush");
    }

    private void ExportApoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var enabled = _bands.Where(b => b.Enabled).Select(b => b.ToModel()).ToList();
        if (enabled.Count == 0) { TuneStatusText.Text = "没有启用中的 EQ 频段，未导出。"; TuneStatusText.Foreground = (Brush)FindResource("GoldBrush"); return; }
        double safe = EqMath.ComputeSafePreampDb(enabled, 48000);
        if (_preampDb > safe + 0.001) { _preampDb = safe; PreampBox.Text = Fmt(_preampDb); EnsureSafePreamp(); }
        var dlg = new SaveFileDialog { Title = "导出 Equalizer APO 参数 EQ 配置", Filter = "Equalizer APO 配置 (*.txt)|*.txt", FileName = SafeFileName($"RLA_{_session.HeadphoneName}_APO_{(string.IsNullOrEmpty(_session.ActiveTarget?.Name) ? "EQ" : _session.ActiveTarget!.Name)}.txt") };
        if (dlg.ShowDialog() != true) return;
        var outDev = _session.RenderDevices.FirstOrDefault(d => d.Id == _session.OutputDeviceId)?.Name ?? _session.OutputDeviceId;
        string header = $"RLA · {_session.ProjectName}\n耳机：{_session.HeadphoneName}\n目标：{_session.ActiveTarget?.Name ?? "未选择"}\n输出链：{outDev}\n方案：{_source}\n生成：{DateTime.Now:yyyy-MM-dd HH:mm}";
        string text = ApoExporter.BuildParametric(enabled, _preampDb, header);
        try
        {
            File.WriteAllText(dlg.FileName, text, new UTF8Encoding(true));
            TuneStatusText.Text = $"已导出 APO 配置（{enabled.Count} 段，Preamp {_preampDb:0.0} dB）：{dlg.FileName}"; TuneStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
        catch (Exception ex) { TuneStatusText.Text = "导出失败：" + ex.Message; TuneStatusText.Foreground = (Brush)FindResource("RedBrush"); }
    }

    private void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new SaveFileDialog { Title = "导出曲线 CSV", Filter = "CSV 曲线 (*.csv)|*.csv", FileName = SafeFileName($"RLA_{_session.HeadphoneName}_curves.csv") };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var grid = FrequencyCurve.CreateLogGrid();
            var m = _session.GetAveragedCurve(); var mn = m != null ? FrequencyCurve.NormalizeAt(m) : null; var t = _session.ActiveTarget; var tn = t != null ? FrequencyCurve.NormalizeAt(t.Points) : null;
            var models = _bands.Where(b => b.Enabled).Select(b => b.ToModel()).ToList();
            var eff = EqMath.EffectCurve(models, 48000, 480); double e1k = FrequencyCurve.InterpolateLog(eff, 1000); var en = eff.Select(p => new CurvePoint(p.Frequency, p.ValueDb - e1k)).ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"# RLA curves | headphone: {_session.HeadphoneName} | target: {t?.Name} | source: {_source} | predicted, not measured");
            sb.AppendLine("frequency_hz,measured_smoothed_1_24_db,target_db,eq_effect_db,predicted_db");
            foreach (double f in grid)
            {
                string ms = mn != null ? FrequencyCurve.InterpolateLog(mn, f).ToString("0.000", Inv) : "";
                string ts = tn != null ? FrequencyCurve.InterpolateLog(tn, f).ToString("0.000", Inv) : "";
                string es = en.Count > 0 ? FrequencyCurve.InterpolateLog(en, f).ToString("0.000", Inv) : "";
                string ps = mn != null && en.Count > 0 ? (FrequencyCurve.InterpolateLog(mn, f) + FrequencyCurve.InterpolateLog(en, f)).ToString("0.000", Inv) : "";
                sb.AppendLine($"{f.ToString("0.###", Inv)},{ms},{ts},{es},{ps}");
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            TuneStatusText.Text = "已导出曲线 CSV：" + dlg.FileName; TuneStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
        catch (Exception ex) { TuneStatusText.Text = "导出失败：" + ex.Message; TuneStatusText.Foreground = (Brush)FindResource("RedBrush"); }
    }

    private void RlpMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ImportRlpButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = ImportRlpButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ExportRlpFile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        RlpExport.ShowHeadphone(Window.GetWindow(this), _session);
    }

    private void ImportRlpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new RlpImportWindow(_session) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        if (dlg.Imported)
        {
            TuneStatusText.Text = $"已导出到 RLP：槽位 {dlg.ImportedSlotId.PadLeft(2, '0')}「{dlg.ImportedName}」→ 配置组 {dlg.ActiveGroup}。RLP 已载入该 EQ；RLA 工程未改。";
            TuneStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
    }

    private void ImportReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        new ReportWindow(_session) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private static string SafeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length > 120 ? name[..120] : name;
    }
}
