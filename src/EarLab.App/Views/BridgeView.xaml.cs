using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class BridgeView : UserControl
{
    private readonly EarLabSession _session;
    private readonly DispatcherTimer _timer;
    private AudioDeviceInfo? _capture;
    private AudioDeviceInfo? _virtualRender;
    private EarLabSession.VirtualSoundCardRoute _route = EarLabSession.VirtualSoundCardRoute.UsbIp;
    private readonly List<RlpEqSlotInfo> _rlpSlots = new();
    private string _activeRlpSlotId = "";
    private bool _busy, _loading, _subscribed, _uiReady, _rlpBusy;

    public BridgeView(EarLabSession session)
    {
        _session = session;
        InitializeComponent();
        _uiReady = true;
        _session.Bridge.StateChanged += OnBridgeStateChanged;
        _session.EqChanged += OnSessionDataChanged;
        _session.AbcdChanged += OnSessionDataChanged;
        _session.DevicesChanged += OnDevicesChanged;
        _session.WatcherNotice += OnWatcherNotice;
        EqCheck.Checked += EqCheck_Changed;
        EqCheck.Unchecked += EqCheck_Changed;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) =>
        {
            var st = _session.Bridge.GetStatus();
            if (st.IsRunning) RefreshMetersAndState(st);
        };
        Loaded += (_, _) => { _subscribed = true; _timer.Start(); ReloadAll(); };
        Unloaded += (_, _) => { _subscribed = false; _timer.Stop(); };
    }

    public void OnActivated()
    {
        if (_subscribed) ReloadAll();
    }

    private void OnBridgeStateChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshState();
        else Dispatcher.BeginInvoke(new Action(RefreshState));
    }

    private void OnSessionDataChanged()
    {
        if (Dispatcher.CheckAccess()) { RefreshQuickSlots(); RefreshPresetSummary(); RefreshRlpPresetGrid(); RefreshState(); }
        else Dispatcher.BeginInvoke(new Action(() => { RefreshQuickSlots(); RefreshPresetSummary(); RefreshRlpPresetGrid(); RefreshState(); }));
    }

    private void OnDevicesChanged()
    {
        if (Dispatcher.CheckAccess()) ReloadAll();
        else Dispatcher.BeginInvoke(new Action(ReloadAll));
    }

    private void OnWatcherNotice(string msg)
    {
        Dispatcher.BeginInvoke(() =>
        {
            BridgeDetailText.Text = msg;
            ReloadAll();
        });
    }

    private void ReloadAll()
    {
        _loading = true;
        try
        {
            _route = _session.SelectedVirtualRoute;
            SelectComboByTag(RouteCombo, _route == EarLabSession.VirtualSoundCardRoute.KernelDriver ? "kernel" : "usb");
            _capture = _session.FindVirtualCaptureDevice(_route);
            _virtualRender = _session.FindVirtualRenderDevice(_route);
            SourceText.Text = _route == EarLabSession.VirtualSoundCardRoute.UsbIp
                ? (_virtualRender?.Name ?? "未检测到 RLA AUDIO USB 播放端点")
                : (_capture?.Name ?? "未检测到内核虚拟声卡采集端点");

            var outputs = _session.RenderDevices.Where(d => !EarLabSession.IsVirtualSoundCard(d)).ToList();
            OutputCombo.ItemsSource = outputs;
            var selected = outputs.FirstOrDefault(d => d.Id == _session.Settings.RlaAudioOutputId)
                           ?? outputs.FirstOrDefault(d => d.Id == _session.OutputDeviceId)
                           ?? outputs.FirstOrDefault();
            OutputCombo.SelectedItem = selected;
            if (selected != null && selected.Id != _session.Settings.RlaAudioOutputId)
            {
                _session.Settings.RlaAudioOutputId = selected.Id;
                _session.SaveSettings();
            }

            AutoTakeoverCheck.IsChecked = _session.Settings.AutoTakeoverWindowsDefault;
            LoudnessMatchCheck.IsChecked = _session.Settings.LoudnessMatchAbcd;
            LimiterCheck.IsChecked = _session.Settings.BridgeLimiterEnabled;
            TrayCheck.IsChecked = _session.Settings.MinimizeToTray;
            AutoDacRouteCheck.IsChecked = _session.Settings.AutoRouteOnDacPlugIn;
            MasterGainSlider.Value = _session.Settings.BridgeMasterGainDb;
            MasterGainText.Text = FormatGainDb(_session.Settings.BridgeMasterGainDb);
            BalanceSlider.Value = _session.Settings.BridgeBalanceDb;
            BalanceText.Text = FormatBalanceDb(_session.Settings.BridgeBalanceDb);

            SelectComboByTag(OutputModeCombo, _session.Settings.BridgePreferExclusive ? "exclusive" : "shared");
            SelectComboByTag(LatencyCombo, _session.Settings.BridgeLatencyMs.ToString());
        }
        finally { _loading = false; }

        RefreshQuickSlots();
        RefreshPresetSummary();
        RefreshRlpPresetGrid();
        RefreshState();
    }

    private static void SelectComboByTag(ComboBox cb, string tag)
    {
        foreach (ComboBoxItem item in cb.Items)
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            { cb.SelectedItem = item; return; }
        if (cb.Items.Count > 0) cb.SelectedIndex = 0;
    }

    private AudioDeviceInfo? SelectedOutput => OutputCombo.SelectedItem as AudioDeviceInfo;

    private void SaveChoice()
    {
        if (_loading || SelectedOutput == null) return;
        _session.Settings.RlaAudioOutputId = SelectedOutput.Id;
        _session.SaveSettings();
    }

    private void OutputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        SaveChoice(); RefreshState();
    }

    private void RouteCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loading || RouteCombo.SelectedItem is not ComboBoxItem item) return;
        var route = EarLabSession.ParseVirtualRoute(item.Tag?.ToString());
        if (route == _route) return;
        if (_busy || _session.Bridge.GetStatus().State is GlobalBridgeState.Running or GlobalBridgeState.Starting) return;
        _route = route;
        _session.Settings.VirtualSoundCardRoute = route == EarLabSession.VirtualSoundCardRoute.KernelDriver ? "kernel" : "usb";
        _session.SaveSettings();
        ReloadAll();
    }

    private void EqCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        _session.Bridge.SetEqEnabled(EqCheck.IsChecked == true);
        RefreshState();
    }

    private void AutoTakeoverCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        _session.Settings.AutoTakeoverWindowsDefault = AutoTakeoverCheck.IsChecked == true;
        _session.SaveSettings();
    }

    private void LoudnessMatchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        _session.Settings.LoudnessMatchAbcd = LoudnessMatchCheck.IsChecked == true;
        _session.SaveSettings();
        _session.SyncAudioEnginesEq();
    }

    private void MasterGainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _loading) return;
        double v = Math.Round(MasterGainSlider.Value * 2) / 2;
        _session.Settings.BridgeMasterGainDb = v;
        MasterGainText.Text = FormatGainDb(v);
        _session.SaveSettings();
        _session.SyncAudioEnginesEq();
    }

    private void ResetMasterGain_Click(object sender, RoutedEventArgs e) => MasterGainSlider.Value = 0;

    private void BalanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _loading) return;
        double v = Math.Round(BalanceSlider.Value * 5) / 5;
        _session.Settings.BridgeBalanceDb = v;
        BalanceText.Text = FormatBalanceDb(v);
        _session.SaveSettings();
        _session.SyncAudioEnginesEq();
    }

    private void ResetBalance_Click(object sender, RoutedEventArgs e) => BalanceSlider.Value = 0;

    private void AutoBalanceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session.Left == null || _session.Right == null)
        {
            RlaDialog.ShowInfo(Window.GetWindow(this), "提示", "请先完成左右双耳测量后再采纳实测声道平衡。");
            return;
        }
        double bal = EqOptimizer.ComputeRecommendedBalanceDb(_session.Left.SmoothCalibrated, _session.Right.SmoothCalibrated);
        BalanceSlider.Value = bal;
    }

    private void OutputModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loading || OutputModeCombo.SelectedItem is not ComboBoxItem ci) return;
        bool exclusive = ci.Tag?.ToString() == "exclusive";
        _session.Settings.BridgePreferExclusive = exclusive;
        _session.Bridge.PreferExclusive = exclusive;
        _session.SaveSettings();
    }

    private void LatencyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loading || LatencyCombo.SelectedItem is not ComboBoxItem ci || !int.TryParse(ci.Tag?.ToString(), out int ms)) return;
        _session.Settings.BridgeLatencyMs = ms;
        _session.Bridge.LatencyMs = ms;
        _session.SaveSettings();
    }

    private void LimiterCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        _session.Settings.BridgeLimiterEnabled = LimiterCheck.IsChecked == true;
        _session.SaveSettings();
        _session.SyncAudioEnginesEq();
        RefreshState();
    }

    private void TrayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        _session.Settings.MinimizeToTray = TrayCheck.IsChecked == true;
        _session.SaveSettings();
    }

    private void AutoDacRouteCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loading) return;
        _session.Settings.AutoRouteOnDacPlugIn = AutoDacRouteCheck.IsChecked == true;
        _session.SaveSettings();
    }

    private void HpSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag || !int.TryParse(tag, out int i)) return;
        if (_session.AbcdSlots[i].IsSaved)
        {
            _session.LoadAbcdSlot(i);
            RefreshQuickSlots();
            RefreshPresetSummary();
        }
    }

    private void SpkSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag || !int.TryParse(tag, out int i)) return;
        if (_session.LoadSpeakerAbcdSlotToBridge(i))
        {
            RefreshQuickSlots();
            RefreshPresetSummary();
        }
    }

    private void RefreshQuickSlots()
    {
        bool isSpeakerActive = _session.ActiveSpeakerBridgeSlot is >= 0 and <= 3;

        var hpButtons = new[] { HpSlot0, HpSlot1, HpSlot2, HpSlot3 };
        for (int i = 0; i < 4; i++)
        {
            var s = _session.AbcdSlots[i];
            var btn = hpButtons[i];
            string letter = EarLabSession.SlotLetter(i);
            bool active = !isSpeakerActive && _session.ActiveAbcdSlot == i && s.IsSaved;
            btn.IsEnabled = s.IsSaved;
            btn.Content = s.IsSaved ? $"{letter} · {ShortText(s.Name, 8)}" : $"{letter}（空）";
            btn.BorderBrush = active ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(42, 61, 88));
            btn.Background = active ? new SolidColorBrush(Color.FromRgb(18, 45, 68)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
            btn.ToolTip = s.IsSaved ? $"耳机工作台预设 {letter}：{s.Name}" : $"耳机工作台预设 {letter} 尚无数据";
        }

        var spkSlots = _session.Speaker.AbcdSlots;
        var spkButtons = new[] { SpkSlot0, SpkSlot1, SpkSlot2, SpkSlot3 };
        for (int i = 0; i < 4; i++)
        {
            var btn = spkButtons[i];
            string letter = EarLabSession.SlotLetter(i);
            SpeakerAbcdSlot? s = i < spkSlots.Count ? spkSlots[i] : null;
            bool hasData = s != null;
            bool active = isSpeakerActive && _session.ActiveSpeakerBridgeSlot == i;
            btn.IsEnabled = hasData;
            btn.Content = hasData ? $"{letter} · {ShortText(SpeakerView.SpeakerLabel(s!, i), 8)}" : $"{letter}（空）";
            btn.BorderBrush = active ? (Brush)FindResource("GoldBrush") : new SolidColorBrush(Color.FromRgb(42, 61, 88));
            btn.Background = active ? new SolidColorBrush(Color.FromRgb(58, 46, 20)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
            btn.ToolTip = hasData ? $"音响工作台预设 {letter}：{s!.Name}" : $"音响工作台预设 {letter} 尚无数据";
        }
    }

    private void RefreshPresetSummary()
    {
        string slotLabel;
        if (_session.ActiveSpeakerBridgeSlot is >= 0 and <= 3 && _session.ActiveSpeakerBridgeSlot < _session.Speaker.AbcdSlots.Count)
        {
            var spkSlot = _session.Speaker.AbcdSlots[_session.ActiveSpeakerBridgeSlot];
            slotLabel = $"音响工作台 {EarLabSession.SlotLetter(_session.ActiveSpeakerBridgeSlot)} · {SpeakerView.SpeakerLabel(spkSlot, _session.ActiveSpeakerBridgeSlot)}";
        }
        else if (_session.ActiveAbcdSlot is >= 0 and <= 3)
        {
            slotLabel = $"耳机工作台 {EarLabSession.SlotLetter(_session.ActiveAbcdSlot)} · {_session.AbcdSlots[_session.ActiveAbcdSlot].Name}";
        }
        else
        {
            slotLabel = "当前实时方案";
        }
        ActivePresetNameText.Text = $"当前：{slotLabel}";
        int cnt = _session.PlaybackBands.Count(b => b.Enabled);
        ActivePresetDetailText.Text = cnt > 0
            ? $"{cnt} 段 PEQ · 前置 {_session.PlaybackPreamp:0.0} dB · {(_session.StereoMatchEnabled ? "含双耳/左右独立修正 · " : "")}{_session.CurrentEqSource}"
            : "当前尚未加载 EQ（直通模式）。请在「耳机工作台」或「音响工作台」完成测量/调音后即可在此热切。";
        DspEngineSummary.Text = cnt > 0 ? $"EQ 激活 · {cnt} 段" : "EQ 待命 · 0 段";
        ClipBadge.Text = _session.Settings.BridgeLimiterEnabled ? "防爆限幅已开" : "限幅未开启";
        ClipBadge.Foreground = (Brush)FindResource(_session.Settings.BridgeLimiterEnabled ? "GreenBrush" : "GoldBrush");
    }

    private void RefreshMetersAndState(GlobalBridgeStatus? status = null)
    {
        var st = status ?? _session.Bridge.GetStatus();
        SetMeter(InMeterL, InDbL, st.InputPeakL);
        SetMeter(InMeterR, InDbR, st.InputPeakR);
        SetMeter(OutMeterL, OutDbL, st.OutputPeakL);
        SetMeter(OutMeterR, OutDbR, st.OutputPeakR);
        if (st.State == GlobalBridgeState.Running)
        {
            DspFormatSummary.Text = $"{st.OutputMode} · 缓冲 {st.BufferMs:0} ms · {st.CapturedSeconds:0.0} s";
            if (st.RecentClipCount > 0)
            {
                ClipBadge.Text = _session.Settings.BridgeLimiterEnabled ? "已自动限幅保护" : "检测到削波！";
                ClipBadge.Foreground = (Brush)FindResource(_session.Settings.BridgeLimiterEnabled ? "GoldBrush" : "RedBrush");
            }
        }
    }

    private static void SetMeter(ProgressBar bar, TextBlock label, float linear)
    {
        double db = linear <= 1e-6f ? -72 : 20.0 * Math.Log10(linear);
        bar.Value = Math.Clamp((db + 60.0) / 60.0 * 100.0, 0, 100);
        label.Text = db <= -65 ? "-∞" : $"{db:0.0}dB";
    }

    private void RefreshState()
    {
        var st = _session.Bridge.GetStatus();
        bool active = st.State is GlobalBridgeState.Running or GlobalBridgeState.Starting;
        bool isUsb = _route == EarLabSession.VirtualSoundCardRoute.UsbIp;
        bool routeOnline = isUsb ? _virtualRender != null : (_virtualRender != null && _capture != null);
        bool canAutoStartUsb = isUsb && UsbIpVirtualCardManager.FindBundledServerExe() != null && SelectedOutput != null;
        bool ready = (routeOnline || canAutoStartUsb) && SelectedOutput != null;
        bool usbAvailable = _session.RenderDevices.Any(EarLabSession.IsRlaUsbAudio);
        bool kernelAvailable = _session.FindVirtualRenderDevice(EarLabSession.VirtualSoundCardRoute.KernelDriver) != null
                               && _session.FindVirtualCaptureDevice(EarLabSession.VirtualSoundCardRoute.KernelDriver) != null;
        bool driverReady = UsbIpVirtualCardManager.IsDriverInstalledAndRunning();
        RouteAvailabilityText.Text = isUsb
            ? (usbAvailable ? "内置 USB/IP 端点在线" : (driverReady ? "内置虚拟声卡待机（点启动自动挂载）" : "首次启动将自动安装内置驱动"))
            : (kernelAvailable ? "旧内核端点在线（需测试模式）" : "未加载内核驱动（需要测试模式）");
        RouteAvailabilityText.Foreground = (Brush)FindResource(usbAvailable || kernelAvailable ? "GreenBrush" : (canAutoStartUsb ? "AccentBrush" : "GoldBrush"));
        StartButton.IsEnabled = !_busy && !active && ready;
        StopButton.IsEnabled = !_busy && st.State is GlobalBridgeState.Running or GlobalBridgeState.Error;
        DetachUsbButton.Visibility = isUsb && (usbAvailable || UsbIpVirtualCardManager.IsServerProcessRunning()) && !active
            ? Visibility.Visible : Visibility.Collapsed;
        DetachUsbButton.IsEnabled = !_busy && !active;
        RefreshButton.IsEnabled = !_busy && !active;
        RouteCombo.IsEnabled = !_busy && !active;
        OutputCombo.IsEnabled = !_busy && !active;
        OutputModeCombo.IsEnabled = !_busy && !active;
        LatencyCombo.IsEnabled = !_busy && !active;
        EqCheck.IsEnabled = !_busy;
        StartButton.Content = st.State == GlobalBridgeState.Starting ? "正在接管声音…" : "启动并接管 Windows 声音";

        string? defId = WindowsAudioPolicy.GetDefaultRenderDeviceId();
        bool isWinDefaultVirtual = _virtualRender != null && string.Equals(defId, _virtualRender.Id, StringComparison.OrdinalIgnoreCase);
        WinDefaultBadge.Text = isWinDefaultVirtual ? "Windows 默认输出 ✓" : "Windows 未切入虚拟声卡";
        WinDefaultBadge.Foreground = (Brush)FindResource(isWinDefaultVirtual ? "GreenBrush" : "GoldBrush");

        DriverHealthText.Text = routeOnline
            ? (isUsb ? "RLA AUDIO USB 纯播放在线（内置 USB/IP · 免测试模式）" : "内核虚拟声卡在线（旧方案 · 需测试模式）")
            : (isUsb ? (canAutoStartUsb ? "内置 USB/IP 已就绪（点击「启动并接管」自动拉起并挂载）" : "未检测到 RLA AUDIO USB 端点") : "未检测到旧内核虚拟声卡（需测试模式与驱动）");
        DriverHealthText.Foreground = (Brush)FindResource(routeOnline ? "GreenBrush" : (canAutoStartUsb ? "AccentBrush" : "RedBrush"));

        if (!routeOnline)
        {
            if (isUsb && canAutoStartUsb)
            {
                SetPill("待机（一键启动）", Color.FromRgb(18, 42, 62), Color.FromRgb(42, 86, 120), Color.FromRgb(93, 183, 255));
                BridgeDetailText.Text = "已内置 RlaUsbAudio 虚拟声卡助手：直接点击「启动并接管 Windows 声音」，RLA 会自动启动并挂载虚拟声卡，无需任何外部软件或脚本。";
            }
            else
            {
                SetPill("未检测到", Color.FromRgb(61, 26, 36), Color.FromRgb(122, 53, 68), Color.FromRgb(255, 168, 180));
                BridgeDetailText.Text = isUsb
                    ? "未找到内置 RlaUsbAudio.exe 或系统 USB/IP 端点，请检查安装包是否完整。"
                    : "未找到旧内核虚拟声卡端点；该路线需要开启测试模式并安装旧内核驱动。";
            }
        }
        else switch (st.State)
        {
            case GlobalBridgeState.Running:
                SetPill("接管运行中", Color.FromRgb(16, 55, 47), Color.FromRgb(37, 105, 86), Color.FromRgb(111, 227, 161));
                BridgeDetailText.Text = $"正在接管（{(isUsb ? "USB/IP" : "内核驱动")}）：{st.OutputName} · {st.FormatText} · {(st.EqEnabled ? "已加载当前调音 EQ" : "直通无 EQ 对比")}";
                break;
            case GlobalBridgeState.Starting:
                SetPill("正在启动", Color.FromRgb(55, 45, 18), Color.FromRgb(120, 96, 33), Color.FromRgb(244, 199, 90));
                BridgeDetailText.Text = "正在接管系统声音并连接耳机 DAC…";
                break;
            case GlobalBridgeState.Error:
                SetPill("已中断", Color.FromRgb(61, 26, 36), Color.FromRgb(122, 53, 68), Color.FromRgb(255, 168, 180));
                BridgeDetailText.Text = "虚拟声卡路由中断；查看下方报错后重试。";
                break;
            default:
                SetPill("待机未接管", Color.FromRgb(21, 38, 58), Color.FromRgb(42, 64, 90), Color.FromRgb(168, 187, 212));
                DspFormatSummary.Text = "待机中";
                SetMeter(InMeterL, InDbL, 0); SetMeter(InMeterR, InDbR, 0);
                SetMeter(OutMeterL, OutDbL, 0); SetMeter(OutMeterR, OutDbR, 0);
                BridgeDetailText.Text = ready ? "点「启动并接管 Windows 声音」即可将全局系统音通过当前 EQ 送到你的耳机。" : "请先选择真实耳机输出设备。";
                break;
        }
        BridgeErrorCard.Visibility = string.IsNullOrWhiteSpace(st.Error) ? Visibility.Collapsed : Visibility.Visible;
        BridgeErrorText.Text = st.Error ?? "";
    }

    private void SetPill(string text, Color bg, Color border, Color fg)
    {
        BridgeStatePill.Background = new SolidColorBrush(bg);
        BridgeStatePill.BorderBrush = new SolidColorBrush(border);
        BridgeStateText.Foreground = new SolidColorBrush(fg);
        BridgeStateText.Text = text;
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var output = SelectedOutput;
        if (output == null) { RefreshState(); return; }
        bool isUsb = _route == EarLabSession.VirtualSoundCardRoute.UsbIp;
        bool routeOnline = isUsb ? _virtualRender != null : (_virtualRender != null && _capture != null);
        if (!isUsb && !routeOnline) { RefreshState(); return; }

        _busy = true;
        BridgeErrorCard.Visibility = Visibility.Collapsed;
        RefreshState();
        try
        {
            SaveChoice();
            if (isUsb && !routeOnline)
            {
                SetPill("正在准备声卡", Color.FromRgb(55, 45, 18), Color.FromRgb(120, 96, 33), Color.FromRgb(244, 199, 90));
                var (ok, err) = await UsbIpVirtualCardManager.EnsureReadyAndAttachAsync(
                    _session,
                    Window.GetWindow(this),
                    msg => Dispatcher.Invoke(() => BridgeDetailText.Text = msg));
                ReloadAll();
                if (!ok)
                {
                    BridgeErrorText.Text = err ?? "未能启动内置 USB/IP 虚拟声卡。";
                    BridgeErrorCard.Visibility = Visibility.Visible;
                    return;
                }
            }
            var (_, warn) = await _session.StartVirtualSoundCardAsync(output.Id);
            if (!string.IsNullOrWhiteSpace(warn))
            {
                BridgeErrorText.Text = warn + "（可点击「Windows 声音设置」手动设为默认）";
                BridgeErrorCard.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            BridgeErrorText.Text = "启动虚拟声卡失败：" + ex.Message;
            BridgeErrorCard.Visibility = Visibility.Visible;
        }
        finally { _busy = false; RefreshState(); }
    }

    private async void DetachUsbButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        RefreshState();
        try
        {
            var (ok, err) = await UsbIpVirtualCardManager.DetachAndStopAsync(_session, msg =>
            {
                Dispatcher.Invoke(() => BridgeDetailText.Text = msg);
            });
            ReloadAll();
            if (!ok)
            {
                BridgeErrorText.Text = err ?? "卸载虚拟设备失败。";
                BridgeErrorCard.Visibility = Visibility.Visible;
            }
        }
        finally { _busy = false; RefreshState(); }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        string? warn = _session.StopVirtualSoundCard(restoreDefault: _session.Settings.AutoTakeoverWindowsDefault);
        RefreshState();
        if (!string.IsNullOrWhiteSpace(warn))
        {
            BridgeErrorText.Text = "已停止路由，但还原 Windows 默认输出时提示：" + warn;
            BridgeErrorCard.Visibility = Visibility.Visible;
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _session.Bridge.GetStatus().State is GlobalBridgeState.Running or GlobalBridgeState.Starting) return;
        _session.RefreshDevices();
        ReloadAll();
    }

    private void OpenSoundButton_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
        catch (Exception ex)
        {
            BridgeErrorText.Text = "无法打开 Windows 声音设置：" + ex.Message;
            BridgeErrorCard.Visibility = Visibility.Visible;
        }
    }

    private async void ReadRlpPresetsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_rlpBusy) return;
        _rlpBusy = true;
        ReadRlpPresetsButton.IsEnabled = false;
        RlpSyncStatusText.Text = "正在连接 RLPlayer 读取 16 组 EQ…";
        RlpSyncStatusText.Foreground = (Brush)FindResource("TextSecondary");
        try
        {
            var st = await RlpBridgeService.GetStatusAsync();
            _rlpSlots.Clear();
            _rlpSlots.AddRange(st.Slots);
            int filled = _rlpSlots.Count(s => !s.Empty && s.Bands.Any(b => b.Enabled));
            RlpSyncStatusText.Text = $"已连接 RLPlayer {st.Version} · 当前组 {st.ActiveId} · 已读取 {filled}/16 组有参数 EQ";
            RlpSyncStatusText.Foreground = (Brush)FindResource("GreenBrush");
            RefreshRlpPresetGrid();
        }
        catch (Exception ex)
        {
            RlpSyncStatusText.Text = ex.Message;
            RlpSyncStatusText.Foreground = (Brush)FindResource("GoldBrush");
        }
        finally
        {
            _rlpBusy = false;
            ReadRlpPresetsButton.IsEnabled = true;
        }
    }

    private void RefreshRlpPresetGrid()
    {
        if (RlpPresetGrid == null) return;
        RlpPresetGrid.Children.Clear();
        for (int i = 0; i < 16; i++)
        {
            RlpEqSlotInfo? slot = i < _rlpSlots.Count ? _rlpSlots[i] : null;
            string slotNum = (slot?.Id ?? (i + 1).ToString()).PadLeft(2, '0');
            bool hasData = slot != null && !slot.Empty && slot.Bands.Count > 0;
            bool isSelected = hasData && string.Equals(_activeRlpSlotId, slot!.Id, StringComparison.OrdinalIgnoreCase)
                              && _session.CurrentEqSource.StartsWith("RLP · ", StringComparison.Ordinal);

            string title = slot == null
                ? $"{slotNum} · 未读取"
                : slot.Empty
                    ? $"{slotNum} · 空位"
                    : $"{slotNum} · {ShortText(string.IsNullOrWhiteSpace(slot.Name) ? "未命名" : slot.Name, 6)}";

            var btn = new Button
            {
                Content = title,
                Height = 32,
                Margin = new Thickness(i % 4 == 0 ? 0 : 2, i < 4 ? 0 : 4, i % 4 == 3 ? 0 : 2, 0),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 11,
                IsEnabled = hasData,
                BorderBrush = isSelected ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(40, 58, 82)),
                Background = isSelected ? new SolidColorBrush(Color.FromRgb(18, 45, 68)) : new SolidColorBrush(Color.FromRgb(17, 30, 48)),
                ToolTip = slot == null
                    ? "请先点上方「读取 RLP 16 组 EQ」"
                    : slot.Empty
                        ? $"RLP 槽位 {slotNum} 为空"
                        : $"槽位 {slotNum}：{slot.Name}\n有效段数 {slot.Bands.Count(b => b.Enabled)} 段 · 前置 {slot.PreampDb:0.0} dB\n点击立即应用到 RLA 虚拟声卡与当前活动槽位"
            };
            if (hasData)
            {
                var captured = slot!;
                btn.Click += (_, _) => ApplyRlpSlot(captured);
            }
            RlpPresetGrid.Children.Add(btn);
        }
    }

    private void ApplyRlpSlot(RlpEqSlotInfo slot)
    {
        var enabledCount = slot.Bands.Count(b => b.Enabled);
        string displayName = string.IsNullOrWhiteSpace(slot.Name) ? "未命名预设" : slot.Name.Trim();
        string source = $"RLP · {slot.Id.PadLeft(2, '0')} {displayName}";
        _session.SelectHeadphonePlayback();
        _session.SetEq(slot.Bands.Select(b => b.Clone()).ToList(), slot.PreampDb, source, autoPreamp: false, autoSave: true, pushUndo: true);
        _activeRlpSlotId = slot.Id;
        RefreshRlpPresetGrid();
        RlpSyncStatusText.Text = $"已载入：{source}（{enabledCount} 段，前置 {slot.PreampDb:0.0} dB），当前虚拟声卡实时生效。";
        RlpSyncStatusText.Foreground = (Brush)FindResource("AccentBrush");
    }

    private static string FormatGainDb(double v) => Math.Abs(v) < 0.05 ? "0.0 dB" : $"{v:+0.0;-0.0} dB";
    private static string FormatBalanceDb(double v) => Math.Abs(v) < 0.05 ? "居中" : (v > 0 ? $"偏右 {v:0.0} dB" : $"偏左 {-v:0.0} dB");
    private static string ShortText(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
