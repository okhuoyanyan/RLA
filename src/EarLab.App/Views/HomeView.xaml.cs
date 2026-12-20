using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

/// <summary>
/// 一键调音主工作台：测量 → 拟合 → 傻瓜听感调音（所拉即所见/所听）→ ABCD 实时自动保存对比 → 导出/虚拟声卡接管。
/// </summary>
public partial class HomeView : UserControl
{
    private enum Phase { ReadyLeft, AwaitingRight, Completed }

    private readonly EarLabSession _session;
    private Phase _phase = Phase.ReadyLeft;
    private bool _busy, _subscribed, _autoRecoveryTried, _uiReady, _syncingControls;
    private string _progressText = "";
    private string? _error;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _liveFitCts;
    private GuidedFitOutcome? _lastFit;
    private string? _lastUiTargetId;

    private readonly Dictionary<string, double> _toneSliderValues = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, double> _fittedToneGains = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Slider> _toneSliderControls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _toneSliderValueTexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Slider> _groupGangSliders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _groupGangTexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _groupGangLastValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _instrumentBadgeTexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Expander> _instrumentExpanders = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Button> _groupButtons = new();
    private string _selectedGroup = "全部";
    private bool _settingToneSliders;
    private bool _settingGroupGang;
    private bool _toneDragUndoArmed, _isApplyingLiveFit;
    private long _lastSliderUndoTicks;

    public HomeView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        _uiReady = true;
        BuildGroupGangAndFilterTabs();
        BuildToneSliders();
        ProjectNameBox.Text = _session.ProjectName;
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Unsubscribe();
        SyncPhaseFromSession();
        RefreshAll();
    }

    private void Subscribe()
    {
        if (_subscribed) { RefreshAll(); return; }
        _subscribed = true;
        _session.MeasurementsChanged += OnSessionChanged;
        _session.EqChanged += OnSessionChanged;
        _session.SavedVersionChanged += OnSessionChanged;
        _session.DevicesChanged += OnSessionChanged;
        _session.OutputSelectionChanged += OnSessionChanged;
        _session.CalibrationChanged += OnSessionChanged;
        _session.MeasurementSystemChanged += OnSessionChanged;
        _session.AbcdChanged += OnSessionChanged;
        _session.UndoRedoChanged += OnUndoRedoChanged;
        RefreshAll();
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        _session.MeasurementsChanged -= OnSessionChanged;
        _session.EqChanged -= OnSessionChanged;
        _session.SavedVersionChanged -= OnSessionChanged;
        _session.DevicesChanged -= OnSessionChanged;
        _session.OutputSelectionChanged -= OnSessionChanged;
        _session.CalibrationChanged -= OnSessionChanged;
        _session.MeasurementSystemChanged -= OnSessionChanged;
        _session.AbcdChanged -= OnSessionChanged;
        _session.UndoRedoChanged -= OnUndoRedoChanged;
    }

    public void OnActivated()
    {
        var id = _session.ActiveTarget?.Id ?? "";
        if (_lastUiTargetId != null && _lastUiTargetId != id && !_busy)
        {
            _error = null; _autoRecoveryTried = true;
            if (IsAutoSource(_session.CurrentEqSource) && _phase == Phase.Completed && HasActiveTune(_session))
                _ = FinishOnlyAsync();
            else if (_phase == Phase.Completed)
            {
                SetExportStatus("已切换目标曲线；点「按当前目标重新拟合」即可按新目标重算。", false);
                ExportStatusText.Foreground = (Brush)FindResource("GoldBrush");
            }
        }
        _lastUiTargetId = id;
        RefreshAll();
    }

    private void OnUndoRedoChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshUndoRedoButtons();
        else Dispatcher.BeginInvoke(new Action(RefreshUndoRedoButtons));
    }

    private void OnSessionChanged()
    {
        if (Dispatcher.CheckAccess()) HandleSessionChanged();
        else Dispatcher.BeginInvoke(new Action(HandleSessionChanged));
    }

    private void HandleSessionChanged()
    {
        if (!_isApplyingLiveFit) CancelLiveToneSync();
        if (_busy) { UpdateUi(); return; }
        RefreshAll();
    }

    internal void CancelLiveToneSync()
    {
        _liveFitCts?.Cancel();
        _liveFitCts?.Dispose();
        _liveFitCts = null;
    }

    internal void ShowShortcutHint(string msg) => SetExportStatus(msg, false);

    internal bool TrySwitchAbcdByShortcut(int idx)
    {
        if (!_uiReady || _busy || idx < 0 || idx >= _session.AbcdSlots.Count) return false;
        if (!_session.AbcdSlots[idx].IsSaved) return false;
        _lastFit = null;
        if (!_session.LoadAbcdSlot(idx)) return false;
        SetExportStatus($"已切换到 {EarLabSession.SlotLetter(idx)} 方案（快捷键 {idx + 1}）", false);
        return true;
    }

    internal void ResetToneSlidersByShortcut()
    {
        if (!_uiReady || _busy) return;
        ResetToneSlidersCore();
        SetExportStatus("已归零全部听感拉条 (Ctrl+0)", false);
    }

    private static bool IsAutoSource(string source) =>
        source.StartsWith("一键自动", StringComparison.Ordinal) ||
        source.StartsWith("自动调音", StringComparison.Ordinal) ||
        source.StartsWith("自动拟合", StringComparison.Ordinal) ||
        source.StartsWith("实时听感", StringComparison.Ordinal);

    private static bool HasActiveTune(EarLabSession s) => s.CurrentBands.Count > 0;
    private static bool IsPristineSource(string source) => source == "未调音" || source.StartsWith("待重新自动调音", StringComparison.Ordinal);

    private void SyncPhaseFromSession()
    {
        bool left = GuidedAutoRunner.IsUsable(_session.Left);
        bool right = GuidedAutoRunner.IsUsable(_session.Right);
        if ((left || right) && HasActiveTune(_session)) _phase = Phase.Completed;
        else if (left && !right) _phase = Phase.AwaitingRight;
        else _phase = Phase.ReadyLeft;
    }

    private void RefreshAll()
    {
        if (_busy) { UpdateUi(); return; }
        SyncPhaseFromSession();
        _error = null;
        UpdateUi();
        bool bothValid = GuidedAutoRunner.IsUsable(_session.Left) && GuidedAutoRunner.IsUsable(_session.Right);
        bool pristine = !HasActiveTune(_session) && _session.SavedVersion == null && IsPristineSource(_session.CurrentEqSource);
        if (bothValid && pristine && !_autoRecoveryTried)
        {
            _autoRecoveryTried = true;
            _ = FinishOnlyAsync();
        }
    }

    private void UpdateUi()
    {
        _syncingControls = true;
        try
        {
            LoudnessMatchCheck.IsChecked = _session.Settings.LoudnessMatchAbcd;
            StereoMatchCheck.IsChecked = _session.StereoMatchEnabled;
            StereoMatchCheck.IsEnabled = !_busy && GuidedAutoRunner.IsUsable(_session.Left) && GuidedAutoRunner.IsUsable(_session.Right);
        }
        finally { _syncingControls = false; }

        SyncTargets();
        RefreshDevices();
        RefreshToneSlidersFromSession();
        RefreshChart();
        RefreshAbcdUi();
        RefreshUndoRedoButtons();
        RenderPhase();
        if (!ProjectNameBox.IsKeyboardFocusWithin && ProjectNameBox.Text != _session.ProjectName)
            ProjectNameBox.Text = _session.ProjectName;
    }

    private void RefreshUndoRedoButtons()
    {
        if (UndoButton == null || RedoButton == null) return;
        UndoButton.IsEnabled = !_busy && _session.CanUndo;
        RedoButton.IsEnabled = !_busy && _session.CanRedo;
    }

    private void SyncTargets()
    {
        var t = _session.ActiveTarget;
        TargetPickerButton.Content = t == null ? "选择调音目标…  ▾" : $"{t.Name}  ▾";
        TargetPickerButton.ToolTip = t == null
            ? "打开调音目标中心，查看每条参考标准的详细介绍或进入 OPRA 耳机曲线库。"
            : $"当前：{t.Group} · {t.Name}\n{t.FitFor}\n点击更换标准或进入 OPRA 耳机曲线库。";
    }

    private void RefreshDevices()
    {
        var output = _session.RenderDevices.FirstOrDefault(d => d.Id == _session.OutputDeviceId);
        var input = _session.CaptureDevices.FirstOrDefault(d => d.Id == _session.InputDeviceId);
        string o = output != null ? ShortDevice(output.Name) : "未连接输出";
        string i = input != null ? ShortDevice(input.Name) : "未连接人工耳";
        DeviceLine.Text = $"{o}  →  {i}";
        DeviceLine.ToolTip = $"输出：{output?.Name ?? "未选择"}\n输入：{input?.Name ?? "未选择"}";
        string sys = _session.MeasurementSystem switch
        {
            CaptureSystemKind.Stereo => "双声道系统 · 双耳同时测",
            CaptureSystemKind.Mono => "单声道系统 · 左右依次测",
            _ => "开始后自动识别测量系统"
        };
        DeviceState.Text = output == null || input == null ? "请连接设备" : (_session.Calibration == null ? "未找到校准文件" : sys + " · 已就绪");
    }

    private static string ShortDevice(string name)
    {
        int a = name.IndexOf('('); int b = name.LastIndexOf(')');
        return a >= 0 && b > a ? name.Substring(a + 1, b - a - 1).Trim() : name;
    }

    private static ChartSeries Series(string label, IEnumerable<CurvePoint> points, Color color, bool dashed, double thickness)
    {
        var src = points.ToList();
        IReadOnlyList<CurvePoint> pts = src.Count == 0 ? Array.Empty<CurvePoint>() : FrequencyCurve.NormalizeAt(src);
        return new ChartSeries { Label = label, Points = pts, Color = color, Dashed = dashed, Thickness = thickness };
    }

    private List<CurvePoint>? UsableAverage()
    {
        var valid = new List<MeasurementResult>();
        if (GuidedAutoRunner.IsUsable(_session.Left)) valid.Add(_session.Left!);
        if (GuidedAutoRunner.IsUsable(_session.Right)) valid.Add(_session.Right!);
        if (valid.Count == 0) return null;
        var curves = valid.Select(m => FrequencyCurve.SmoothFractionalOctave(m.SmoothCalibrated, 24)).ToList();
        var grid = FrequencyCurve.CreateLogGrid();
        var avg = new List<CurvePoint>(grid.Length);
        foreach (double f in grid)
        {
            double v = 0; foreach (var c in curves) v += FrequencyCurve.InterpolateLog(c, f);
            avg.Add(new CurvePoint(f, v / curves.Count));
        }
        return avg;
    }

    private void RefreshChart()
    {
        var leftOk = GuidedAutoRunner.IsUsable(_session.Left);
        var rightOk = GuidedAutoRunner.IsUsable(_session.Right);
        var target = _session.ActiveTarget ?? _session.Targets.FirstOrDefault();
        bool hasAny = leftOk || rightOk;
        bool hasSliderOffset = _toneSliderValues.Values.Any(v => Math.Abs(v) >= 0.05);
        var enabled = _session.CurrentBands.Where(b => b.Enabled).ToList();
        bool predAvailable = hasAny && (enabled.Count > 0 || hasSliderOffset);

        ShowLeftCheck.Visibility = leftOk ? Visibility.Visible : Visibility.Collapsed;
        ShowRightCheck.Visibility = rightOk ? Visibility.Visible : Visibility.Collapsed;
        ShowAvgCheck.Visibility = leftOk && rightOk ? Visibility.Visible : Visibility.Collapsed;
        ShowEffectiveTargetCheck.Visibility = hasSliderOffset ? Visibility.Visible : Visibility.Collapsed;
        ShowPredCheck.Visibility = predAvailable ? Visibility.Visible : Visibility.Collapsed;

        if (target == null)
        {
            Chart.SetData(Array.Empty<ChartSeries>());
            return;
        }

        var list = new List<ChartSeries>();
        var effectiveTarget = hasSliderOffset ? ToneSliderLibrary.Apply(target.Points, _toneSliderValues) : target.Points;

        if (ShowTargetCheck.IsChecked != false)
            list.Add(Series("标准目标", target.Points, Color.FromRgb(244, 199, 90), true, 1.6));
        if (hasSliderOffset && ShowEffectiveTargetCheck.IsChecked != false)
            list.Add(Series("听感后目标", effectiveTarget, Color.FromRgb(255, 174, 82), true, 2.0));

        if (leftOk && ShowLeftCheck.IsChecked != false)
            list.Add(Series("左耳", _session.Left!.SmoothCalibrated, Color.FromRgb(93, 183, 255), false, 1.6));
        if (rightOk && ShowRightCheck.IsChecked != false)
            list.Add(Series("右耳", _session.Right!.SmoothCalibrated, Color.FromRgb(255, 138, 128), false, 1.6));

        var avg = UsableAverage();
        if (leftOk && rightOk && avg != null && ShowAvgCheck.IsChecked != false)
            list.Add(Series("平均", avg, Color.FromRgb(242, 246, 252), false, 2.2));

        // 实时计算当前滑杆相对于已拟合 EQ 的增量（60fps 零延迟跟手）
        if (predAvailable && avg != null && ShowPredCheck.IsChecked != false)
        {
            var effect = enabled.Count > 0 ? EqMath.EffectCurve(enabled, 48000, 480) : null;
            double e1k = effect != null ? FrequencyCurve.InterpolateLog(effect, 1000) : 0;
            var zero = avg.Select(p => new CurvePoint(p.Frequency, 0)).ToList();
            var curToneCurve = hasSliderOffset ? ToneSliderLibrary.Apply(zero, _toneSliderValues) : zero;
            var fittedToneCurve = _fittedToneGains.Count > 0 ? ToneSliderLibrary.Apply(zero, _fittedToneGains) : zero;
            double d1k = FrequencyCurve.InterpolateLog(curToneCurve, 1000) - FrequencyCurve.InterpolateLog(fittedToneCurve, 1000);
            var norm = FrequencyCurve.NormalizeAt(avg);
            var predicted = norm.Select(p =>
            {
                double eqDb = effect != null ? FrequencyCurve.InterpolateLog(effect, p.Frequency) - e1k : 0;
                double deltaDb = (FrequencyCurve.InterpolateLog(curToneCurve, p.Frequency) - FrequencyCurve.InterpolateLog(fittedToneCurve, p.Frequency)) - d1k;
                return new CurvePoint(p.Frequency, p.ValueDb + eqDb + deltaDb);
            }).ToList();
            list.Add(Series("调音后（实时预测）", predicted, Color.FromRgb(111, 227, 161), false, 2.3));
        }
        else if (!hasAny && enabled.Count > 0)
        {
            var eqCurve = EqMath.EffectCurve(enabled, 48000, 480);
            list.Add(new ChartSeries { Label = "当前 EQ 曲线", Points = eqCurve, Color = Color.FromRgb(111, 227, 161), Thickness = 2.0 });
        }

        Chart.SetData(list);
    }

    private void RenderPhase()
    {
        var sysKind = _session.MeasurementSystem;
        switch (_phase)
        {
            case Phase.ReadyLeft:
                if (sysKind == CaptureSystemKind.Stereo)
                {
                    StepText.Text = "双耳同时测";
                    HeadlineText.Text = "准备测双耳";
                    InstructionText.Text = "左右耳塞放好后开始；未测前也可先用右侧听感调音台实时试听";
                }
                else if (sysKind == CaptureSystemKind.Mono)
                {
                    StepText.Text = "左耳 1 / 2";
                    HeadlineText.Text = "先测左耳";
                    InstructionText.Text = "左耳塞装紧后开始（可先点「气密性预检」确认低频不漏气）";
                }
                else
                {
                    StepText.Text = "自动识别";
                    HeadlineText.Text = "先放好耳塞";
                    InstructionText.Text = "单声道先测左耳；双声道同时测。没接人工耳也可直接拖动右侧拉杆调音";
                }
                break;
            case Phase.AwaitingRight:
                StepText.Text = "右耳 2 / 2";
                HeadlineText.Text = "换右耳";
                InstructionText.Text = "左耳已测，换右耳塞后继续";
                break;
            case Phase.Completed:
                StepText.Text = "完成";
                HeadlineText.Text = _session.StereoMatchEnabled ? "调音已就绪 · 双耳独立修正" : "调音已就绪";
                InstructionText.Text = "拖动右侧拉条可即时改变曲线与声音；全部修改自动存入当前 A/B/C/D 槽";
                break;
        }
        TargetPickerButton.IsEnabled = !_busy;
        if (_busy)
        {
            InstructionText.Text = _progressText.Contains("识别", StringComparison.Ordinal) ? "正在识别测量系统…" : "正在处理，请稍候…";
            ProgressBorder.Visibility = Visibility.Visible;
            ProgressBar.IsIndeterminate = true;
            ProgressText.Text = string.IsNullOrWhiteSpace(_progressText) ? "正在准备…" : _progressText;
            PrimaryButton.Visibility = Visibility.Collapsed;
            SecondaryButton.Visibility = Visibility.Collapsed;
            CompletedActionsPanel.Visibility = Visibility.Collapsed;
            ExportStatusText.Visibility = Visibility.Collapsed;
            ErrorCard.Visibility = Visibility.Collapsed;
            ResultCard.Visibility = _phase == Phase.Completed ? Visibility.Visible : Visibility.Collapsed;
            if (_phase == Phase.Completed) SetCompletedResult();
            return;
        }
        ProgressBorder.Visibility = Visibility.Collapsed;
        PrimaryButton.IsEnabled = true;
        ExportStatusText.Visibility = !string.IsNullOrWhiteSpace(ExportStatusText.Text) ? Visibility.Visible : Visibility.Collapsed;
        PrimaryButton.Visibility = Visibility.Visible;
        SecondaryButton.Visibility = Visibility.Collapsed;
        CompletedActionsPanel.Visibility = Visibility.Collapsed;
        switch (_phase)
        {
            case Phase.ReadyLeft:
                PrimaryButton.Content = "开始测量";
                ResultCard.Visibility = Visibility.Collapsed;
                break;
            case Phase.AwaitingRight:
                PrimaryButton.Content = "换好右耳，继续";
                SecondaryButton.Visibility = Visibility.Visible; SecondaryButton.IsEnabled = true; SecondaryButton.Content = "只保留左耳";
                ResultCard.Visibility = Visibility.Visible;
                ResultTitleText.Text = "左耳完成";
                ResultBodyText.Text = "换右耳继续";
                ResultFootText.Text = "";
                break;
            case Phase.Completed:
                PrimaryButton.Visibility = Visibility.Collapsed;
                SecondaryButton.Visibility = Visibility.Collapsed;
                CompletedActionsPanel.Visibility = Visibility.Visible;
                ResultCard.Visibility = Visibility.Visible;
                SetCompletedResult();
                break;
        }
        ErrorCard.Visibility = string.IsNullOrWhiteSpace(_error) ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Text = _error ?? "";
    }

    private void SetCompletedResult()
    {
        var ver = _session.Verification;
        bool isAuto = IsAutoSource(_session.CurrentEqSource) || ver != null;
        ResultTitleText.Foreground = (Brush)FindResource(ver == null ? "AccentBrush" : (ver.Converged ? "GreenBrush" : "GoldBrush"));
        if (ver != null)
        {
            ResultTitleText.Text = ver.Converged ? "已通过实测校验" : "未达容差 · 保留最佳方案";
            ResultBodyText.Text = $"{ver.UsedBands} 段 · 实测残余 {ver.VerifiedRmsDb:0.00} dB（容差 ≤{ver.ToleranceDb:0.0}）· {ver.Rounds} 轮";
            ResultFootText.Text = _session.StereoMatchEnabled ? $"已启用左右独立修正（建议平衡 {_session.ChannelBalanceDb:+0.0;-0.0;0.0} dB）" : "";
        }
        else if (_lastFit?.Fit != null)
        {
            ResultTitleText.Text = "自动拟合完成 · 已生效";
            ResultBodyText.Text = $"{_lastFit.Fit.Bands.Count} 段 · 预测残余 {_lastFit.Fit.AfterWeightedRmsDb:0.00} dB";
            ResultFootText.Text = "已同步至试听与 RLA 虚拟声卡（无需等待校验音）；如需硬件闭环复测可点右侧「实测校验当前听感」。";
        }
        else
        {
            ResultTitleText.Text = isAuto ? "实时方案已就绪" : "调音方案已就绪";
            ResultBodyText.Text = $"{_session.CurrentBands.Count} 段 EQ · {_session.CurrentEqSource}";
            ResultFootText.Text = _session.StereoMatchEnabled ? $"已启用左右独立修正（平衡 {_session.ChannelBalanceDb:+0.0;-0.0;0.0} dB）" : "";
        }
    }

    private void BeginBusy(string initialProgress)
    {
        _busy = true; _error = null; _progressText = initialProgress;
        _cts?.Dispose(); _cts = new CancellationTokenSource();
        ExportStatusText.Text = "";
        RefreshUndoRedoButtons();
    }

    private void EndBusy()
    {
        _busy = false; _cts?.Dispose(); _cts = null; UpdateUi();
    }

    private void SetProgress(string text)
    {
        void Apply() { _progressText = text; if (_busy) ProgressText.Text = text; }
        if (Dispatcher.CheckAccess()) Apply(); else Dispatcher.BeginInvoke(new Action(Apply));
    }

    private async void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_phase == Phase.ReadyLeft)
        {
            if (_session.MeasurementSystem == CaptureSystemKind.Unknown && !AskMeasureMode()) return;
            await RunLeftAsync();
        }
        else if (_phase == Phase.AwaitingRight) await RunRightAsync();
    }

    private async void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!AskMeasureMode()) return;
        await RunLeftAsync();
    }

    private bool AskMeasureMode()
    {
        var outDev = _session.RenderDevices.FirstOrDefault(d => d.Id == _session.OutputDeviceId);
        var inDev = _session.CaptureDevices.FirstOrDefault(d => d.Id == _session.InputDeviceId);
        if (outDev == null || inDev == null)
        {
            _error = "请先在右上角「更换」中连接可用的耳机输出与人工耳输入设备。";
            UpdateUi();
            return false;
        }
        var dlg = new MeasureModeDialog(outDev.Name, inDev.Name, Math.Max(1, inDev.Channels), _session.MeasurementSystem)
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() != true || dlg.SelectedMode is not { } chosen) return false;
        _session.SetMeasurementSystem(chosen);
        UpdateUi();
        return true;
    }

    private void ResetLegendChecks()
    {
        ShowTargetCheck.IsChecked = true; ShowEffectiveTargetCheck.IsChecked = true;
        ShowLeftCheck.IsChecked = true; ShowRightCheck.IsChecked = true;
        ShowAvgCheck.IsChecked = true; ShowPredCheck.IsChecked = true;
    }

    private async Task RunLeftAsync()
    {
        BeginBusy("正在准备测量…"); _phase = Phase.ReadyLeft; _lastFit = null; _autoRecoveryTried = false;
        ExportStatusText.Text = ""; ResetLegendChecks(); UpdateUi();
        var snapshot = _session.BuildProject();
        bool resetDone = false, keepNew = false;
        void RollBackOrRestoreView()
        {
            if (resetDone && !keepNew) _session.RestoreProjectSnapshot(snapshot);
            keepNew = true; _lastFit = null; _autoRecoveryTried = true;
            SyncPhaseFromSession();
        }
        try
        {
            if (_session.MeasurementSystem == CaptureSystemKind.Unknown)
            {
                _error = "请先选择单耳轮流测试或双耳同步测试。";
                RollBackOrRestoreView();
                return;
            }
            _session.ResetGuidedRun(); resetDone = true; UpdateUi();
            if (_session.MeasurementSystem == CaptureSystemKind.Stereo)
            {
                var stereo = await GuidedAutoRunner.MeasureStereoAsync(_session, SetProgress, _cts!.Token);
                if (!stereo.Success) { _error = stereo.Message; RollBackOrRestoreView(); return; }
                keepNew = true; _phase = Phase.Completed;
                _session.SetMeasurement(stereo.Measurement!);
                _session.SetMeasurement(stereo.RightMeasurement!);
                await FinishCoreAsync();
                return;
            }
            var outcome = await GuidedAutoRunner.MeasureSideAsync(_session, ChannelSide.Left, SetProgress, _cts!.Token);
            if (!outcome.Success) { _error = outcome.Message; RollBackOrRestoreView(); return; }
            keepNew = true; _phase = Phase.AwaitingRight;
            _session.SetMeasurement(outcome.Measurement!);
        }
        catch (Exception ex) { _error = "测量时遇到问题：" + ex.Message; if (!keepNew) RollBackOrRestoreView(); }
        finally { EndBusy(); }
    }

    private async Task RunRightAsync()
    {
        if (!GuidedAutoRunner.IsUsable(_session.Left)) { _phase = Phase.ReadyLeft; UpdateUi(); return; }
        BeginBusy("正在准备右耳测量…"); _autoRecoveryTried = true; _lastFit = null; UpdateUi();
        bool measured = false;
        try
        {
            var outcome = await GuidedAutoRunner.MeasureSideAsync(_session, ChannelSide.Right, SetProgress, _cts!.Token);
            if (!outcome.Success) { _error = outcome.Message; _phase = Phase.AwaitingRight; return; }
            _phase = Phase.AwaitingRight;
            _session.SetMeasurement(outcome.Measurement!);
            measured = true;
            await FinishCoreAsync();
        }
        catch (Exception ex) { _error = "测量时遇到问题：" + ex.Message; _phase = Phase.AwaitingRight; }
        finally { if (!measured && _phase != Phase.AwaitingRight) _phase = Phase.AwaitingRight; EndBusy(); }
    }

    private async Task FinishCoreAsync()
    {
        _progressText = "正在瞬时拟合 EQ 曲线…";
        ProgressText.Text = _progressText;
        var gains = _toneSliderValues.Where(kv => Math.Abs(kv.Value) >= 0.05).ToDictionary(kv => kv.Key, kv => kv.Value);
        var target = _session.ActiveTarget;
        var effective = gains.Count > 0 && target != null ? ToneSliderLibrary.Apply(target.Points, gains) : null;
        string? evalName = gains.Count > 0 && target != null ? $"{target.Name} · {ToneSliderLibrary.Describe(gains)}" : null;
        var fit = await GuidedAutoRunner.FitWithDefaultsAsync(_session, _cts?.Token ?? CancellationToken.None, SetProgress,
            effective, evalName, gains.Count > 0 ? "sliders" : null, gains.Count > 0 ? ToneSliderLibrary.Describe(gains) : null, 0, null,
            gains.Count > 0 ? gains : null, _session.StereoMatchEnabled, runAcousticVerification: false);
        if (fit.Success)
        {
            _lastFit = fit; _phase = Phase.Completed; _error = null; _autoRecoveryTried = true;
            _fittedToneGains = new Dictionary<string, double>(gains, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            _error = fit.Message;
            _phase = (GuidedAutoRunner.IsUsable(_session.Left) && !GuidedAutoRunner.IsUsable(_session.Right)) ? Phase.AwaitingRight : _phase;
        }
    }

    private async Task FinishOnlyAsync()
    {
        if (_busy) return;
        BeginBusy("正在生成调音方案…"); UpdateUi();
        try { await FinishCoreAsync(); }
        catch (Exception ex) { _error = "自动调音遇到问题：" + ex.Message; }
        finally { EndBusy(); }
    }

    private async void SealCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        BeginBusy("正在进行 1 秒佩戴气密性预检（60 Hz + 1 kHz）…"); UpdateUi();
        try
        {
            var res = await _session.Audio.CheckSealAsync(_session.OutputDeviceId, _session.InputDeviceId, ChannelSide.Left, 0.08, _session.Calibration, _cts!.Token);
            SetExportStatus($"[{res.StatusLabel}] {res.Message}", !res.HasSignal || !res.Sealed);
        }
        catch (Exception ex) { SetExportStatus("气密性检测异常：" + ex.Message, true); }
        finally { EndBusy(); }
    }

    private void SecondaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && _phase == Phase.AwaitingRight) _ = FinishOnlyAsync();
    }

    private void ChangeDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new HardwareSettingsWindow(_session, isSpeakerMode: false) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            RefreshDevices();
            SetExportStatus("已更新耳机硬件与校准设置。", false);
        }
    }

    private void ApplyVirtualCardButton_Click(object sender, RoutedEventArgs e)
    {
        (Window.GetWindow(this) as MainWindow)?.ShowPage("bridge");
        SetExportStatus("已切换到 RLA 虚拟声卡页面，可一键接管系统音频。", false);
    }

    private void TopExportMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (TopExportMenuButton.ContextMenu != null)
        {
            TopExportMenuButton.ContextMenu.PlacementTarget = TopExportMenuButton;
            TopExportMenuButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            TopExportMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void SeriesToggle_Changed(object sender, RoutedEventArgs e) { if (_uiReady) RefreshChart(); }

    private void TargetPickerButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) (Window.GetWindow(this) as MainWindow)?.ShowTargetLibrary("home");
    }

    private void StereoMatchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingControls || !_uiReady || _busy) return;
        bool want = StereoMatchCheck.IsChecked == true;
        if (!want)
        {
            _session.ClearStereoMatch();
            SetExportStatus("已关闭双耳独立修正，恢复双耳统一 EQ。", false);
            return;
        }
        if (!GuidedAutoRunner.IsUsable(_session.Left) || !GuidedAutoRunner.IsUsable(_session.Right))
        {
            SetExportStatus("需要完成左右双耳有效测量后才能启用独立修正。", true);
            _syncingControls = true; StereoMatchCheck.IsChecked = false; _syncingControls = false;
            return;
        }
        ApplyFastToneOrTargetFit(enableStereoMatch: true, pushUndo: true);
        SetExportStatus($"已开启左右独立修正（建议声道平衡 {_session.ChannelBalanceDb:+0.0;-0.0;0.0} dB）。", false);
    }

    private void ReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) new ReportWindow(_session) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void SetExportStatus(string text, bool error = false)
    {
        ExportStatusText.Text = text;
        ExportStatusText.Foreground = (Brush)FindResource(error ? "RedBrush" : "GreenBrush");
        ExportStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _error = null; _autoRecoveryTried = true; _lastFit = null;
        _ = FinishOnlyAsync();
    }

    private void ExportMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ExportContextMenu == null) return;
        ExportContextMenu.PlacementTarget = ExportMenuButton;
        ExportContextMenu.IsOpen = true;
    }

    private void ExportApoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var enabled = _session.CurrentBands.Where(b => b.Enabled).ToList();
        if (enabled.Count == 0) { SetExportStatus("当前没有可导出的 EQ 频段。", true); return; }
        var dlg = new SaveFileDialog
        {
            Title = "导出给 Equalizer APO", Filter = "Equalizer APO 配置 (*.txt)|*.txt",
            FileName = ProjectFileDialogs.SafeName(_session.HeadphoneName) + "_RLA_APO.txt", OverwritePrompt = true
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            string chain = string.Join(" → ", new[] { _session.Left?.OutputDeviceName, _session.Right?.OutputDeviceName }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()
                .Concat(new[] { _session.Left?.InputDeviceName, _session.Right?.InputDeviceName }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()));
            string header = $"RLA · {_session.ProjectName}\n耳机：{_session.HeadphoneName}\n目标：{_session.ActiveTarget?.Name ?? "未选择"}\n测量链路：{chain}\n方案：{_session.CurrentEqSource}\n生成：{DateTime.Now:yyyy-MM-dd HH:mm}";
            string content = _session.StereoMatchEnabled && _session.LeftBands.Count > 0 && _session.RightBands.Count > 0
                ? ApoExporter.BuildStereoParametric(_session.LeftBands, _session.RightBands, _session.CurrentPreampDb, header)
                : ApoExporter.BuildParametric(enabled, _session.CurrentPreampDb, header);
            File.WriteAllText(dlg.FileName, content, new UTF8Encoding(true));
            SetExportStatus($"已导出 Equalizer APO 配置（{(_session.StereoMatchEnabled ? "左右独立通道" : $"{enabled.Count} 段")}）：{dlg.FileName}");
        }
        catch (Exception ex) { SetExportStatus("导出失败：" + ex.Message, true); }
    }

    private void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var avg = UsableAverage();
        if (avg == null) { SetExportStatus("还没有可导出的实测曲线。", true); return; }
        var dlg = new SaveFileDialog
        {
            Title = "导出曲线 CSV", Filter = "CSV 曲线 (*.csv)|*.csv",
            FileName = ProjectFileDialogs.SafeName(_session.HeadphoneName) + "_RLA_curves.csv", OverwritePrompt = true
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var grid = FrequencyCurve.CreateLogGrid();
            var mn = FrequencyCurve.NormalizeAt(avg);
            var target = _session.ActiveTarget; var tn = target != null ? FrequencyCurve.NormalizeAt(target.Points) : null;
            var models = _session.CurrentBands.Where(b => b.Enabled).ToList();
            var eff = EqMath.EffectCurve(models, 48000, 480); double e1k = FrequencyCurve.InterpolateLog(eff, 1000);
            var en = eff.Select(q => new CurvePoint(q.Frequency, q.ValueDb - e1k)).ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"# RLA curves | headphone: {_session.HeadphoneName} | target: {target?.Name} | source: {_session.CurrentEqSource} | calibration: subtract (ARTA/REW standard)");
            sb.AppendLine("frequency_hz,measured_smoothed_1_24_db,target_db,eq_effect_db,predicted_db");
            foreach (double f in grid)
            {
                double mV = FrequencyCurve.InterpolateLog(mn, f);
                string ts = tn != null ? FrequencyCurve.InterpolateLog(tn, f).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "";
                string es = en.Count > 0 ? FrequencyCurve.InterpolateLog(en, f).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "";
                string ps = en.Count > 0 ? (mV + FrequencyCurve.InterpolateLog(en, f)).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "";
                sb.AppendLine($"{f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)},{mV.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)},{ts},{es},{ps}");
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            SetExportStatus("已导出曲线 CSV：" + dlg.FileName);
        }
        catch (Exception ex) { SetExportStatus("导出失败：" + ex.Message, true); }
    }

    private void ImportRlpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _phase != Phase.Completed) return;
        var dlg = new RlpImportWindow(_session) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        if (dlg.Imported)
            SetExportStatus($"已导入 RLP：槽位 {dlg.ImportedSlotId.PadLeft(2, '0')}「{dlg.ImportedName}」→ 当前配置组 {dlg.ActiveGroup}。");
    }

    private void ProjectMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ProjectFileContextMenu == null) return;
        ProjectFileContextMenu.PlacementTarget = ProjectMenuButton;
        ProjectFileContextMenu.IsOpen = true;
    }

    private void SaveProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            CommitProjectName();
            var path = ProjectFileDialogs.SaveAs(_session);
            if (path != null) SetExportStatus("工程已保存：" + path);
        }
        catch (Exception ex) { SetExportStatus("保存工程失败：" + ex.Message, true); }
    }

    private void LoadProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            _lastFit = null; _autoRecoveryTried = false; _error = null;
            var path = ProjectFileDialogs.LoadFrom(_session);
            if (path != null)
            {
                ProjectNameBox.Text = _session.ProjectName;
                RefreshAll();
                SetExportStatus("已载入工程：" + path);
            }
        }
        catch (Exception ex) { SetExportStatus("载入工程失败：" + ex.Message, true); }
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && _session.Undo()) SetExportStatus("已撤销上一步修改。", false);
    }

    private void RedoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && _session.Redo()) SetExportStatus("已重做修改。", false);
    }

    private void ManualMeasureButton_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.ShowExpertOverlay("measure");

    private void ExpertEqButton_Click(object sender, RoutedEventArgs e) =>
        (Window.GetWindow(this) as MainWindow)?.ShowExpertOverlay("tune");

    private void TimeAnalysisButton_Click(object sender, RoutedEventArgs e) =>
        new TimeAnalysisWindow(_session) { Owner = Window.GetWindow(this) }.ShowDialog();

    // ---------------- ABCD 即时自动保存对比槽 + 等响盲听 ----------------

    private Button[] AbcdButtons => new[] { Abcd0Button, Abcd1Button, Abcd2Button, Abcd3Button };

    private void RefreshAbcdUi()
    {
        if (_session.AbcdSlots.Count < 4) return;
        int active = _session.ActiveAbcdSlot;
        for (int i = 0; i < 4; i++)
        {
            var b = AbcdButtons[i]; var s = _session.AbcdSlots[i]; string letter = EarLabSession.SlotLetter(i);
            bool isActive = active == i;

            var panel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
            var topRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 7, Height = 7, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = !s.IsSaved
                    ? new SolidColorBrush(Color.FromRgb(75, 95, 120))
                    : s.Verification?.Converged == true
                        ? (Brush)FindResource("GreenBrush")
                        : isActive ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("GoldBrush")
            };
            var title = new TextBlock
            {
                Text = letter, FontSize = 12.5, FontWeight = FontWeights.Bold,
                Foreground = isActive ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            topRow.Children.Add(dot); topRow.Children.Add(title);

            string sub = !s.IsSaved
                ? "+ 空白对比槽"
                : ShortSlotLabel(s.Name, s.TargetName);
            var subBlock = new TextBlock
            {
                Text = sub, FontSize = 11, Margin = new Thickness(0, 2, 0, 0),
                Foreground = !s.IsSaved ? (Brush)FindResource("TextMuted") : (Brush)FindResource("TextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 114
            };
            panel.Children.Add(topRow);
            panel.Children.Add(subBlock);
            b.Content = panel;

            b.BorderBrush = isActive ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(42, 61, 88));
            b.Background = isActive ? new SolidColorBrush(Color.FromRgb(18, 45, 68)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
            b.ToolTip = !s.IsSaved
                ? $"{letter} 槽目前为空：点击立即从当前方案新建对比，所有后续调整会自动保存。"
                : $"{letter} · {s.Name}\n目标：{s.TargetName}\n状态：{s.Source}\n保存：{s.SavedAt:MM-dd HH:mm}\n左键热切试听（数字键 1–4 同样有效）· 右键可重命名/复制/清空";
            b.IsEnabled = !_busy;
        }
        BlindTestButton.IsEnabled = !_busy && _session.AbcdSlots.Count(s => s.IsSaved) >= 2;
    }

    private static string ShortSlotLabel(string name, string targetName)
    {
        string raw = string.IsNullOrWhiteSpace(name) ? targetName : name;
        raw = raw.Replace("Rtings · ", "").Replace("Crinacle · ", "").Replace("Harman In-Ear ", "Harman ");
        return raw.Length > 11 ? raw[..10] + "…" : raw;
    }

    private void AbcdSlotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button b || b.Tag is not string tag || !int.TryParse(tag, out int i)) return;
        if (_session.AbcdSlots.Count < 4) return;
        if (!_session.AbcdSlots[i].IsSaved)
        {
            _session.CopyCurrentToSlot(i);
            SetExportStatus($"已在 {EarLabSession.SlotLetter(i)} 槽创建对比方案，后续改动将实时自动保存。", false);
            return;
        }
        _lastFit = null;
        _session.LoadAbcdSlot(i);
    }

    private void AbcdMenuRename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || mi.Tag is not string tag || !int.TryParse(tag, out int i)) return;
        var slot = _session.AbcdSlots[i];
        string? input = PromptText("重命名对比方案", $"请输入 {EarLabSession.SlotLetter(i)} 槽显示名称：", slot.IsSaved ? slot.Name : $"{EarLabSession.SlotLetter(i)} 方案");
        if (!string.IsNullOrWhiteSpace(input)) _session.RenameAbcdSlot(i, input);
    }

    private void AbcdMenuCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || mi.Tag is not string tag) return;
        var parts = tag.Split("->");
        if (parts.Length != 2 || !int.TryParse(parts[0], out int src) || !int.TryParse(parts[1], out int dst)) return;
        if (_session.AbcdSlots[src].IsSaved) _session.LoadAbcdSlot(src);
        _session.CopyCurrentToSlot(dst);
        SetExportStatus($"已将 {EarLabSession.SlotLetter(src)} 复制到 {EarLabSession.SlotLetter(dst)}。", false);
    }

    private void AbcdMenuClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || mi.Tag is not string tag || !int.TryParse(tag, out int i)) return;
        _session.ClearAbcdSlot(i);
    }

    private void LoudnessMatchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingControls || !_uiReady) return;
        _session.Settings.LoudnessMatchAbcd = LoudnessMatchCheck.IsChecked == true;
        _session.SaveSettings();
        _session.SyncAudioEnginesEq();
    }

    private void BlindTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session.AbcdSlots.Count(s => s.IsSaved) < 2) return;
        new BlindTestWindow(_session) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    // ---------------- Sound On Sound 全量人声/器乐多维听感调音台 + 组联调 ----------------

    private void BuildGroupGangAndFilterTabs()
    {
        GroupGangPanel.Children.Clear();
        _groupGangSliders.Clear();
        _groupGangTexts.Clear();
        _groupGangLastValues.Clear();

        foreach (var grp in ToneSliderLibrary.Groups)
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 2), ToolTip = $"拖动可联动「{grp}」内所有主要音色维度的拉杆；双击归零整组" };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });

            var lbl = new TextBlock { Text = grp + "组", FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = (Brush)FindResource("TextSecondary"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lbl, 0);

            var slider = new Slider
            {
                Minimum = -6, Maximum = 6, Value = 0, TickFrequency = 0.5, IsSnapToTickEnabled = true,
                SmallChange = 0.5, LargeChange = 1, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                IsMoveToPointEnabled = true, Style = (Style)FindResource("ToneSliderStyle")
            };
            Grid.SetColumn(slider, 1);

            var valText = new TextBlock { Text = "0.0 dB", FontSize = 11, Foreground = (Brush)FindResource("TextMuted"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(valText, 2);

            string gName = grp;
            slider.PreviewMouseLeftButtonDown += (_, _) => _toneDragUndoArmed = true;
            slider.ValueChanged += (_, _) => OnGroupGangSliderChanged(gName);
            slider.MouseDoubleClick += (_, _) => ResetGroupSliders(gName);

            row.Children.Add(lbl); row.Children.Add(slider); row.Children.Add(valText);
            GroupGangPanel.Children.Add(row);
            _groupGangSliders[gName] = slider;
            _groupGangTexts[gName] = valText;
            _groupGangLastValues[gName] = 0;
        }

        GroupFilterPanel.Children.Clear();
        _groupButtons.Clear();
        var groups = new List<string> { "全部" };
        groups.AddRange(ToneSliderLibrary.Groups);
        foreach (var g in groups)
        {
            var btn = new Button
            {
                Content = g,
                Tag = g,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 4, 4),
                FontSize = 11.5,
                MinHeight = 26
            };
            string groupName = g;
            btn.Click += (_, _) => { _selectedGroup = groupName; RefreshGroupFilterStyles(); ApplyToneFilter(); };
            _groupButtons.Add(btn);
            GroupFilterPanel.Children.Add(btn);
        }
        RefreshGroupFilterStyles();
    }

    private void ArmOrPushSliderUndo()
    {
        long now = Environment.TickCount64;
        if (_toneDragUndoArmed)
        {
            _toneDragUndoArmed = false;
            _lastSliderUndoTicks = now;
            _session.PushUndoSnapshot();
        }
        else if (now - _lastSliderUndoTicks > 650)
        {
            _lastSliderUndoTicks = now;
            _session.PushUndoSnapshot();
        }
    }

    private void OnGroupGangSliderChanged(string group)
    {
        if (_settingGroupGang || !_groupGangSliders.TryGetValue(group, out var gangSlider)) return;
        ArmOrPushSliderUndo();
        double newVal = Math.Round(gangSlider.Value * 2) / 2;
        double oldVal = _groupGangLastValues.TryGetValue(group, out var prev) ? prev : 0;
        double delta = newVal - oldVal;
        _groupGangLastValues[group] = newVal;
        if (_groupGangTexts.TryGetValue(group, out var gt))
        {
            gt.Text = ToneGainText(newVal);
            gt.Foreground = (Brush)FindResource(Math.Abs(newVal) >= 0.05 ? "AccentBrush" : "TextMuted");
        }
        if (Math.Abs(delta) < 1e-6) return;

        _settingToneSliders = true;
        try
        {
            foreach (var s in ToneSliderLibrary.All.Where(x => x.Group == group && x.GroupLinkWeight > 0))
            {
                double cur = _toneSliderValues.TryGetValue(s.Id, out var c) ? c : 0;
                double next = Math.Round(Math.Clamp(cur + delta * s.GroupLinkWeight, s.MinDb, s.MaxDb) * 2) / 2;
                _toneSliderValues[s.Id] = next;
                if (_toneSliderControls.TryGetValue(s.Id, out var child)) child.Value = next;
                UpdateSliderRowVisual(s.Id, next);
            }
            UpdateInstrumentBadges();
        }
        finally { _settingToneSliders = false; }

        _session.SetToneSliderGains(_toneSliderValues, pushUndo: false, autoSave: false);
        RefreshChart();
        ToneSliderDirtyText.Text = "正在实时同步…";
        ScheduleLiveToneSync();
    }

    private void ResetGroupSliders(string group)
    {
        _session.PushUndoSnapshot();
        _settingToneSliders = true;
        try
        {
            foreach (var s in ToneSliderLibrary.All.Where(x => x.Group == group))
            {
                _toneSliderValues[s.Id] = 0;
                if (_toneSliderControls.TryGetValue(s.Id, out var child)) child.Value = 0;
                UpdateSliderRowVisual(s.Id, 0);
            }
            UpdateInstrumentBadges();
        }
        finally { _settingToneSliders = false; }
        SyncGroupGangReadouts();
        _session.SetToneSliderGains(_toneSliderValues, pushUndo: false, autoSave: false);
        RefreshChart();
        ApplyFastToneOrTargetFit(_session.StereoMatchEnabled, pushUndo: false);
    }

    private void SyncGroupGangReadouts()
    {
        _settingGroupGang = true;
        try
        {
            foreach (var grp in ToneSliderLibrary.Groups)
            {
                double avg = ToneSliderLibrary.ComputeGroupAverageDb(grp, _toneSliderValues);
                _groupGangLastValues[grp] = avg;
                if (_groupGangSliders.TryGetValue(grp, out var s)) s.Value = avg;
                if (_groupGangTexts.TryGetValue(grp, out var t))
                {
                    t.Text = ToneGainText(avg);
                    t.Foreground = (Brush)FindResource(Math.Abs(avg) >= 0.05 ? "AccentBrush" : "TextMuted");
                }
            }
        }
        finally { _settingGroupGang = false; }
    }

    private void RefreshGroupFilterStyles()
    {
        foreach (var b in _groupButtons)
        {
            bool sel = Equals(b.Tag as string, _selectedGroup);
            b.Background = sel ? new SolidColorBrush(Color.FromRgb(20, 127, 147)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
            b.BorderBrush = sel ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(43, 65, 95));
            b.Foreground = sel ? Brushes.White : (Brush)FindResource("TextSecondary");
        }
    }

    private void BuildToneSliders()
    {
        ToneSliderPanel.Children.Clear();
        _toneSliderControls.Clear();
        _toneSliderValueTexts.Clear();
        _toneSliderValues.Clear();
        _instrumentBadgeTexts.Clear();
        _instrumentExpanders.Clear();

        foreach (var instGroup in ToneSliderLibrary.All.GroupBy(s => (s.Group, s.Instrument)))
        {
            string inst = instGroup.Key.Instrument;
            string grp = instGroup.Key.Group;

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(14, 26, 43)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(32, 50, 74)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(8, 5, 8, 5),
                Tag = $"{grp}|{inst}"
            };

            var headerGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleText = new TextBlock
            {
                Text = inst,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var groupCap = new TextBlock
            {
                Text = $" · {grp}（{instGroup.Count()} 维）",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMuted"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var badge = new TextBlock
            {
                Text = "",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 4, 0)
            };
            Grid.SetColumn(titleText, 0);
            Grid.SetColumn(groupCap, 1);
            Grid.SetColumn(badge, 2);
            headerGrid.Children.Add(titleText);
            headerGrid.Children.Add(groupCap);
            headerGrid.Children.Add(badge);
            _instrumentBadgeTexts[inst] = badge;

            var innerPanel = new StackPanel { Margin = new Thickness(2, 6, 2, 2) };
            foreach (var s in instGroup)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 3), ToolTip = s.Hint, Background = Brushes.Transparent };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

                var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                labelStack.Children.Add(new TextBlock
                {
                    Text = s.Name, FontSize = 12, Foreground = (Brush)FindResource("TextPrimary"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                if (!string.IsNullOrWhiteSpace(s.RangeLabel))
                    labelStack.Children.Add(new TextBlock { Text = s.RangeLabel, FontSize = 10, Foreground = (Brush)FindResource("TextMuted") });
                Grid.SetColumn(labelStack, 0);

                var slider = new Slider
                {
                    Minimum = s.MinDb, Maximum = s.MaxDb, Value = 0, TickFrequency = 0.5, IsSnapToTickEnabled = true,
                    SmallChange = 0.5, LargeChange = 1, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                    IsMoveToPointEnabled = true, Style = (Style)FindResource("ToneSliderStyle"), ToolTip = s.Hint + "\n（双击滑杆可单独归零）"
                };
                Grid.SetColumn(slider, 1);

                var valueText = new TextBlock
                {
                    Text = "0.0 dB", FontSize = 11, Foreground = (Brush)FindResource("TextSecondary"),
                    TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(valueText, 2);

                var capturedSlider = s;
                string id = s.Id;
                slider.ValueChanged += (_, _) => OnToneSliderChanged(id);
                slider.PreviewMouseLeftButtonDown += (_, _) => { _toneDragUndoArmed = true; HighlightSliderBand(capturedSlider); };
                slider.MouseDoubleClick += (_, _) => { _toneDragUndoArmed = true; slider.Value = 0; };
                row.MouseEnter += (_, _) => HighlightSliderBand(capturedSlider);
                row.MouseLeave += (_, _) => Chart.SetHighlightBand(null, null);

                row.Children.Add(labelStack); row.Children.Add(slider); row.Children.Add(valueText);
                innerPanel.Children.Add(row);

                _toneSliderControls[id] = slider;
                _toneSliderValueTexts[id] = valueText;
                _toneSliderValues[id] = 0;
            }

            var expander = new Expander
            {
                Header = headerGrid,
                Content = innerPanel,
                IsExpanded = grp == "人声" || inst is "小提琴" or "大提琴",
                Foreground = (Brush)FindResource("TextPrimary"),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Tag = card
            };
            card.Child = expander;
            _instrumentExpanders[inst] = expander;
            ToneSliderPanel.Children.Add(card);
        }
        ApplyToneFilter();
    }

    private void HighlightSliderBand(ToneSlider s)
    {
        var (lo, hi) = ToneSliderLibrary.GetHighlightBand(s);
        Chart.SetHighlightBand(lo, hi, $"{s.Instrument}·{s.Name} ({s.RangeLabel})");
    }

    private void ToneSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;
        ToneSearchPlaceholder.Visibility = string.IsNullOrWhiteSpace(ToneSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyToneFilter();
    }

    private void ApplyToneFilter()
    {
        string kw = ToneSearchBox.Text?.Trim() ?? "";
        bool hasKw = !string.IsNullOrEmpty(kw);
        foreach (var instGroup in ToneSliderLibrary.All.GroupBy(s => (s.Group, s.Instrument)))
        {
            string inst = instGroup.Key.Instrument;
            string grp = instGroup.Key.Group;
            if (!_instrumentExpanders.TryGetValue(inst, out var exp) || exp.Tag is not Border card) continue;

            bool groupMatch = _selectedGroup == "全部" || grp == _selectedGroup;
            bool textMatch = !hasKw || inst.Contains(kw, StringComparison.OrdinalIgnoreCase) || grp.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                             instGroup.Any(s => s.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) || (s.Hint?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false));
            card.Visibility = groupMatch && textMatch ? Visibility.Visible : Visibility.Collapsed;
            if (hasKw && textMatch) exp.IsExpanded = true;
        }
    }

    private static string ToneGainText(double v) => Math.Abs(v) < 0.05 ? "0.0 dB" : $"{v:+0.0;-0.0} dB";

    private void OnToneSliderChanged(string id)
    {
        if (_settingToneSliders || !_toneSliderControls.TryGetValue(id, out var slider)) return;
        ArmOrPushSliderUndo();
        double v = Math.Round(slider.Value * 2) / 2;
        _toneSliderValues[id] = v;
        UpdateSliderRowVisual(id, v);
        UpdateInstrumentBadges();
        SyncGroupGangReadouts();
        _session.SetToneSliderGains(_toneSliderValues, pushUndo: false, autoSave: false);
        RefreshChart();
        ToneSliderDirtyText.Text = "正在实时同步…";
        ScheduleLiveToneSync();
    }

    private void UpdateSliderRowVisual(string id, double v)
    {
        if (_toneSliderValueTexts.TryGetValue(id, out var text))
        {
            text.Text = ToneGainText(v);
            bool active = Math.Abs(v) >= 0.05;
            text.Foreground = (Brush)FindResource(active ? (v > 0 ? "AccentBrush" : "GoldBrush") : "TextSecondary");
            text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void UpdateInstrumentBadges()
    {
        foreach (var g in ToneSliderLibrary.All.GroupBy(s => s.Instrument))
        {
            int cnt = g.Count(s => _toneSliderValues.TryGetValue(s.Id, out var v) && Math.Abs(v) >= 0.05);
            if (_instrumentBadgeTexts.TryGetValue(g.Key, out var b))
                b.Text = cnt > 0 ? $"已调 {cnt} 项" : "";
        }
    }

    private void ScheduleLiveToneSync()
    {
        _liveFitCts?.Cancel();
        _liveFitCts?.Dispose();
        var cts = new CancellationTokenSource();
        _liveFitCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(75, cts.Token);
                await Dispatcher.InvokeAsync(() => ApplyFastToneOrTargetFit(_session.StereoMatchEnabled, pushUndo: false, cts.Token));
            }
            catch (OperationCanceledException) { }
        });
    }

    private void ApplyFastToneOrTargetFit(bool enableStereoMatch, bool pushUndo, CancellationToken ct = default)
    {
        var gains = _toneSliderValues.Where(kv => Math.Abs(kv.Value) >= 0.05).ToDictionary(kv => kv.Key, kv => kv.Value);
        var avg = UsableAverage();
        var target = _session.ActiveTarget;
        if (avg == null || target == null)
        {
            var direct = ToneSliderLibrary.ToDirectEqBands(gains);
            string desc = gains.Count > 0 ? $"实时听感 · {ToneSliderLibrary.Describe(gains)}" : "中性直通";
            _session.SetEq(direct, 0, desc, autoPreamp: true, autoSave: true, pushUndo: pushUndo);
            _fittedToneGains = new Dictionary<string, double>(gains, StringComparer.OrdinalIgnoreCase);
            return;
        }

        var effective = gains.Count > 0 ? ToneSliderLibrary.Apply(target.Points, gains) : target.Points;
        int requested = _session.Settings.FitBands is 5 or 10 or 20 ? _session.Settings.FitBands : 20;
        var opts = new EqFitOptions { MaxBands = requested, SampleRate = 48000, FMin = 30, FMax = 10000, FillBands = true, ExtraBandMinImprovementDb = 0 };
        var snapshotGains = new Dictionary<string, double>(gains, StringComparer.OrdinalIgnoreCase);
        bool doStereo = enableStereoMatch && GuidedAutoRunner.IsUsable(_session.Left) && GuidedAutoRunner.IsUsable(_session.Right);
        var leftCurve = _session.Left?.SmoothCalibrated;
        var rightCurve = _session.Right?.SmoothCalibrated;

        _ = Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var fit = EqOptimizer.Fit(avg, effective, opts);
            if (doStereo && leftCurve != null && rightCurve != null)
            {
                var (lf, rf, recBal, safePreamp) = EqOptimizer.FitStereoPair(leftCurve, rightCurve, effective, opts);
                return (fit, lf.Bands, rf.Bands, Math.Min(fit.PreampDb, safePreamp), recBal, true);
            }
            return (fit, new List<EqBand>(), new List<EqBand>(), fit.PreampDb, 0.0, false);
        }, ct).ContinueWith(t =>
        {
            if (t.IsCanceled || t.IsFaulted || ct.IsCancellationRequested) return;
            var res = t.Result;
            Dispatcher.BeginInvoke(() =>
            {
                if (ct.IsCancellationRequested) return;
                string label = snapshotGains.Count > 0 ? $"实时听感 · {ToneSliderLibrary.Describe(snapshotGains)}" : "实时听感 · 中性目标拟合";
                _fittedToneGains = snapshotGains;
                _isApplyingLiveFit = true;
                try
                {
                    if (res.Item6)
                        _session.SetStereoMatchedEq(res.fit.Bands, res.Item2, res.Item3, res.Item4, res.Item5, label, autoSave: true);
                    else
                        _session.SetEq(res.fit.Bands, res.fit.PreampDb, label, autoPreamp: false, autoSave: true, pushUndo: pushUndo);
                }
                finally { _isApplyingLiveFit = false; }
            });
        });
    }

    private void SetToneSliderValues(IReadOnlyDictionary<string, double>? values)
    {
        var norm = ToneSliderLibrary.NormalizeValues(values);
        _settingToneSliders = true;
        try
        {
            foreach (var s in ToneSliderLibrary.All)
            {
                double v = norm.TryGetValue(s.Id, out var got) ? Math.Clamp(got, s.MinDb, s.MaxDb) : 0;
                _toneSliderValues[s.Id] = v;
                if (_toneSliderControls.TryGetValue(s.Id, out var slider)) slider.Value = v;
                UpdateSliderRowVisual(s.Id, v);
            }
            UpdateInstrumentBadges();
            SyncGroupGangReadouts();
        }
        finally { _settingToneSliders = false; }
    }

    private void RefreshToneSlidersFromSession()
    {
        if (_toneSliderControls.Count == 0) return;
        var src = _session.ToneSliderGains.Count > 0
            ? _session.ToneSliderGains
            : (_session.Verification?.ToneSliderGains ?? new Dictionary<string, double>());
        SetToneSliderValues(src);
        _fittedToneGains = ToneSliderLibrary.NormalizeValues(src);

        bool hasMeas = new[] { _session.Left, _session.Right }.Any(GuidedAutoRunner.IsUsable);
        foreach (var s in _toneSliderControls.Values) s.IsEnabled = !_busy;
        ApplyToneSlidersButton.IsEnabled = !_busy && hasMeas && _phase == Phase.Completed;
        ResetToneSlidersButton.IsEnabled = !_busy;

        if (_busy)
        {
            ToneSliderDirtyText.Text = "";
            ToneSliderStatusText.Text = "";
        }
        else if (_session.Verification is { } v)
        {
            ToneSliderDirtyText.Text = v.Converged ? "已实测校验 ✓" : "已校验 · 未达容差";
            ToneSliderStatusText.Text = $"实测残余 {v.VerifiedRmsDb:0.00} dB · 拖动任意拉条可继续实时调音";
        }
        else if (HasActiveTune(_session))
        {
            ToneSliderDirtyText.Text = "实时同步试听中";
            ToneSliderStatusText.Text = hasMeas ? "拖动即实时更新曲线与试听；如需人工耳硬件确认请点下方「实测校验」" : "未接人工耳时同样可实时调音试听";
        }
        else
        {
            ToneSliderDirtyText.Text = "拖动即可实时试听";
            ToneSliderStatusText.Text = hasMeas ? "等待拟合" : "可先测量耳机，或直接拖动拉条听感调音";
        }
    }

    private void ResetToneSlidersButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ResetToneSlidersCore();
        SetExportStatus("已将全部听感拉杆归零，恢复中性目标。", false);
    }

    private void ResetToneSlidersCore()
    {
        CancelLiveToneSync();
        _session.PushUndoSnapshot();
        SetToneSliderValues(null);
        _session.SetToneSliderGains(null, pushUndo: false, autoSave: false);
        RefreshChart();
        ApplyFastToneOrTargetFit(_session.StereoMatchEnabled, pushUndo: false);
    }

    private async void ApplyToneSlidersButton_Click(object sender, RoutedEventArgs e) => await RunToneSliderFitAsync();

    private async Task RunToneSliderFitAsync()
    {
        if (_busy) return;
        var target = _session.ActiveTarget;
        if (target == null) { ToneSliderStatusText.Text = "没有可用目标"; return; }
        if (!new[] { _session.Left, _session.Right }.Any(GuidedAutoRunner.IsUsable))
        {
            ToneSliderStatusText.Text = "请先完成耳机测量后再执行人工耳实测校验"; return;
        }
        var gains = _toneSliderValues.Where(kv => Math.Abs(kv.Value) >= 0.05).ToDictionary(kv => kv.Key, kv => kv.Value);
        bool hasGains = gains.Count > 0;
        BeginBusy(hasGains ? "正在应用听感调音并实测校验…" : "正在执行中性纠偏并实测校验…");
        UpdateUi();
        try
        {
            var effective = hasGains ? ToneSliderLibrary.Apply(target.Points, gains) : null;
            string summary = hasGains ? ToneSliderLibrary.Describe(gains) : "";
            string evalName = hasGains ? $"{target.Name} · {summary}" : target.Name;
            string sourceLabel = hasGains ? $"听感调音 · {summary} · 实测校验" : "中性纠偏 · 实测校验";
            var outcome = await GuidedAutoRunner.FitWithDefaultsAsync(_session, _cts?.Token ?? CancellationToken.None, SetProgress,
                effective, evalName, hasGains ? "sliders" : null, hasGains ? summary : null, 0, sourceLabel,
                hasGains ? gains : null, _session.StereoMatchEnabled, runAcousticVerification: true);
            if (outcome.Success)
            {
                _lastFit = outcome; _phase = Phase.Completed; _error = null; _autoRecoveryTried = true;
                _fittedToneGains = new Dictionary<string, double>(gains, StringComparer.OrdinalIgnoreCase);
            }
            else _error = outcome.Message;
        }
        catch (Exception ex) { _error = "实测校验失败：" + ex.Message; }
        finally { EndBusy(); }
    }

    // ---- 项目：直接命名，新建 / 保存 / 读取 ----
    private void ProjectNameBox_LostFocus(object sender, RoutedEventArgs e) => CommitProjectName();
    private void ProjectNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitProjectName(); Keyboard.ClearFocus(); e.Handled = true;
    }

    private void CommitProjectName()
    {
        string name = string.IsNullOrWhiteSpace(ProjectNameBox.Text) ? "未命名项目" : ProjectNameBox.Text.Trim();
        if (ProjectNameBox.Text != name) ProjectNameBox.Text = name;
        if (_session.ProjectName == name) return;
        _session.ProjectName = name; _session.AutoSave();
    }

    private void NewProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (HasActiveTune(_session) || _session.Left != null || _session.Right != null)
        {
            if (!RlaDialog.Confirm(Window.GetWindow(this), "新建项目", "新建项目会清空当前测量与调音，继续？", "新建", "取消")) return;
        }
        CommitProjectName();
        string newName = string.IsNullOrWhiteSpace(ProjectNameBox.Text) ? "未命名项目" : ProjectNameBox.Text.Trim();
        _session.NewProject(newName);
        _lastFit = null; _autoRecoveryTried = false; _error = null;
        _fittedToneGains.Clear();
        ProjectNameBox.Text = _session.ProjectName;
        RefreshAll();
    }

    private string? PromptText(string title, string prompt, string defaultText)
    {
        var win = new Window
        {
            Title = title, Width = 380, Height = 170, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("BgRoot"), Foreground = (Brush)FindResource("TextPrimary")
        };
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8), FontSize = 12.5 });
        var tb = new TextBox { Text = defaultText, Margin = new Thickness(0, 0, 0, 12) };
        tb.SelectAll();
        sp.Children.Add(tb);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "确定", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(12, 5, 12, 5), IsCancel = true };
        ok.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btns.Children.Add(ok); btns.Children.Add(cancel);
        sp.Children.Add(btns);
        win.Content = sp;
        tb.Focus();
        return win.ShowDialog() == true ? tb.Text : null;
    }
}
