using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class HardwareSettingsWindow : Window
{
    private readonly EarLabSession _session;
    private readonly SpeakerMeasurementService _measService;
    private readonly bool _isSpeakerMode;
    private CancellationTokenSource? _testCts;
    private bool _ready;
    private SpeakerWiringMode _wiring;
    private CalibrationProfile? _speakerCal;
    private string _calInput = "";
    private int _sequence;

    private void UpdateCalibrationStatus()
    {
        CalStatusText.Text = !_isSpeakerMode ? _session.CalibrationStatus :
            _speakerCal != null && _calInput == (InputCombo.SelectedItem as AudioDeviceInfo)?.Id
                ? $"{_speakerCal.Name} · {_speakerCal.RangeLabel}" : "此麦克风未校准 · 请导入 90° 文件";
    }
    public bool Saved { get; private set; }
    public string SelectedOutputId { get; private set; } = "";
    public string SelectedInputId { get; private set; } = "";

    public HardwareSettingsWindow(EarLabSession session, bool isSpeakerMode)
    {
        _session = session;
        _measService = new SpeakerMeasurementService(session.Audio);
        _isSpeakerMode = isSpeakerMode;
        InitializeComponent();
        Closed += (_, _) => { _sequence++; _testCts?.Cancel(); _testCts?.Dispose(); };
        _wiring = session.Speaker.Room.WiringMode;
        _speakerCal = session.Speaker.MicrophoneCalibration;
        _calInput = session.Speaker.CalibratedInputId;

        SubtitleText.Text = isSpeakerMode
            ? "当前为音响模式：统一设置输出声卡、测量麦克风、校准文件与各声道发声自检。"
            : "当前为耳机模式：统一设置耳机 DAC/声卡、人工耳输入与校准文件。";

        var outs = _isSpeakerMode
            ? _session.RenderDevices.Where(d => !EarLabSession.IsVirtualSoundCard(d)).ToList()
            : _session.RenderDevices.ToList();
        if (outs.Count == 0) outs = _session.RenderDevices.ToList();

        OutputCombo.ItemsSource = outs;
        InputCombo.ItemsSource = _session.CaptureDevices;

        SelectedOutputId = _isSpeakerMode ? _session.Speaker.OutputDeviceId : _session.OutputDeviceId;
        SelectedInputId = _isSpeakerMode ? _session.Speaker.InputDeviceId : _session.InputDeviceId;

        OutputCombo.SelectedItem = outs.FirstOrDefault(d => d.Id == SelectedOutputId) ?? outs.FirstOrDefault();
        InputCombo.SelectedItem = _session.CaptureDevices.FirstOrDefault(d => StringComparer.OrdinalIgnoreCase.Equals(d.Id, SelectedInputId)) ?? _session.CaptureDevices.FirstOrDefault();

        if (_isSpeakerMode)
        {
            SpeakerWiringCard.Visibility = Visibility.Visible;
            var layout = SpeakerLayoutLibrary.Find(_session.Speaker.Room.LayoutId);
            SpeakerWiringTitle.Text = $"4. 声道接线与发声自检（当前 {layout.Id}）";
            RebuildWiringOptions(layout);
            BuildChannelTestButtons(layout);
        }
        else
        {
            Height = Math.Min(730, SystemParameters.WorkArea.Height);
            RigCard.Visibility = Visibility.Visible;
            RigCombo.ItemsSource = Enum.GetValues<RigKind>().Select(kind => new
            {
                Kind = kind, Label = kind == RigKind.Unknown ? "未知" : RigProfile.TypeLabel(kind)
            }).ToList();
            RigCombo.DisplayMemberPath = "Label";
            RigCombo.SelectedValuePath = "Kind";
            LoadRig();
            UpdateRigStatus();
        }

        _ready = true;
        UpdateMeta();
        UpdateCalibrationStatus();
    }

    private void RebuildWiringOptions(SpeakerLayoutSpec layout)
    {
        var items = new List<(SpeakerWiringMode Mode, string Label)>();
        switch (layout.Id)
        {
            case "2.0":
                items.Add((SpeakerWiringMode.StandardDirect, "标准直连（立体声 2.0，无需混音）"));
                break;
            case "2.1":
                items.Add((SpeakerWiringMode.StereoDacPhysical21, "2.0 声卡接物理 2.1（模拟分接低音炮）"));
                items.Add((SpeakerWiringMode.StandardDirect, "标准直连（多声道声卡真 2.1）"));
                break;
            case "4.0":
                items.Add((SpeakerWiringMode.VirtualNoCenterNoSub, "4.0 虚拟中置 + 低音重定向至 FL/FR"));
                items.Add((SpeakerWiringMode.StandardDirect, "标准直连（4 独立声道）"));
                break;
            case "4.1":
                items.Add((SpeakerWiringMode.VirtualPhantomCenter, "4.1 虚拟中置（中置混入 FL/FR）"));
                items.Add((SpeakerWiringMode.StandardDirect, "标准直连（独立环绕 + 低音炮）"));
                break;
            default:
                items.Add((SpeakerWiringMode.StandardDirect, $"标准直连（{layout.Id} 各物理声道独立输出）"));
                items.Add((SpeakerWiringMode.VirtualPhantomCenter, "兼容：无实体中置（混入 FL/FR）"));
                break;
        }
        if (items.All(x => x.Mode != _wiring))
            _wiring = items[0].Mode;
        WiringCombo.Items.Clear();
        foreach (var (m, lbl) in items)
            WiringCombo.Items.Add(new ComboBoxItem { Tag = ((int)m).ToString(), Content = lbl });
        WiringCombo.IsEnabled = items.Count > 1;
        foreach (ComboBoxItem ci in WiringCombo.Items)
            if (int.TryParse(ci.Tag?.ToString(), out int v) && v == (int)_wiring)
            { WiringCombo.SelectedItem = ci; break; }
    }

    private void BuildChannelTestButtons(SpeakerLayoutSpec layout)
    {
        ChannelTestGrid.Children.Clear();
        foreach (var ch in layout.Channels)
        {
            var btn = new Button
            {
                Content = $"播音 {ch.ShortTag}",
                Height = 29,
                Margin = new Thickness(0, 0, 5, 5),
                Padding = new Thickness(6, 1, 6, 1),
                FontSize = 11.5,
                ToolTip = $"点击播放「{ch.Name}」辨识音"
            };
            var c = ch;
            btn.Click += async (_, _) => { _sequence++; await PlayChannelAsync(c); };
            ChannelTestGrid.Children.Add(btn);
        }
    }

    private async Task PlayChannelAsync(SpeakerChannelSpec ch)
    {
        string outId = (OutputCombo.SelectedItem as AudioDeviceInfo)?.Id ?? SelectedOutputId;
        int chCount = (OutputCombo.SelectedItem as AudioDeviceInfo)?.Channels ?? _session.Speaker.Room.SoundcardChannels;
        if (string.IsNullOrEmpty(outId)) { TestToneStatusText.Text = "请先选择输出声卡。"; return; }
        _testCts?.Cancel(); _testCts?.Dispose();
        var cts = new CancellationTokenSource(); _testCts = cts;
        TestToneStatusText.Text = $"正在播音：{ch.Name} ({ch.ShortTag})…";
        try
        {
            await _measService.PlayChannelTestToneAsync(outId, ch, _wiring, chCount, 0.16, cts.Token);
            if (!cts.IsCancellationRequested) TestToneStatusText.Text = $"「{ch.Name}」发声完成。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _sequence++; TestToneStatusText.Text = "播音失败：" + ex.Message; }
    }

    private async void TestAllChannels_Click(object sender, RoutedEventArgs e)
    {
        var layout = SpeakerLayoutLibrary.Find(_session.Speaker.Room.LayoutId);
        int sequence = ++_sequence;
        foreach (var ch in layout.Channels)
        {
            if (sequence != _sequence || !IsVisible) break;
            await PlayChannelAsync(ch);
            await Task.Delay(250);
        }
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateMeta()
    {
        if (OutputCombo.SelectedItem is AudioDeviceInfo o)
            OutputMetaText.Text = $"{o.SampleRate} Hz · {o.Channels} 声道";
        if (InputCombo.SelectedItem is AudioDeviceInfo i)
            InputMetaText.Text = $"{i.SampleRate} Hz · {i.Channels} 声道";
    }

    private void OutputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _sequence++;
        _testCts?.Cancel();
        UpdateMeta();
    }

    private void InputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (!_isSpeakerMode) LoadRig();
        UpdateMeta();
        UpdateCalibrationStatus();
    }

    private void LoadRig()
    {
        RigHint.Text = InputCombo.SelectedItem is AudioDeviceInfo
            ? "按输入设备保存，供下次录音使用。类型与单耳或双耳采集无关。不确定时请选择「未知」。"
            : "未检测到输入设备。此时只能为已有测量补标，无法保存设备档案。";
        var profile = InputCombo.SelectedItem is AudioDeviceInfo input
            ? _session.GetRigForInput(input.Id) : new RigProfile();
        RigCombo.SelectedValue = Enum.IsDefined(profile.Kind) ? profile.Kind : RigKind.Unknown;
        RigManufacturer.Text = profile.Manufacturer;
        RigModel.Text = profile.Model;
        RigPinna.Text = profile.Pinna;
    }

    private RigProfile ReadRig() => new()
    {
        Kind = RigCombo.SelectedValue is RigKind kind ? kind : RigKind.Unknown,
        Manufacturer = RigManufacturer.Text.Trim(),
        Model = RigModel.Text.Trim(),
        Pinna = RigPinna.Text.Trim()
    };

    private void UpdateRigStatus()
    {
        static string Describe(MeasurementResult? m) =>
            m == null ? "未测量" : m.MeasurementRig?.Description ?? "未标注";
        static Visibility CanTag(MeasurementResult? m) =>
            m != null && (m.MeasurementRig?.Kind ?? RigKind.Unknown) == RigKind.Unknown
                ? Visibility.Visible : Visibility.Collapsed;
        TagLeft.Visibility = CanTag(_session.Left);
        TagRight.Visibility = CanTag(_session.Right);
        RigStatus.Text = $"当前测量　左耳 {Describe(_session.Left)}　右耳 {Describe(_session.Right)}"
            + (_session.RigConflict ? "\n左右耳人工耳档案不同，请核对测量记录。" : "");
    }

    private void TagRig_Click(object sender, RoutedEventArgs e)
    {
        bool left = sender == TagLeft;
        var measurement = left ? _session.Left : _session.Right;
        if (measurement == null) return;
        var profile = ReadRig();
        if (profile.Kind == RigKind.Unknown)
        {
            RlaDialog.ShowWarning(this, "无法补标", "请先选择测量时实际使用的人工耳类型。");
            return;
        }
        string side = left ? "左耳" : "右耳";
        string input = string.IsNullOrWhiteSpace(measurement.InputDeviceName) ? "输入名称未记录" : measurement.InputDeviceName;
        if (!RlaDialog.Confirm(this, $"补标{side}测量",
            $"{measurement.Timestamp:yyyy-MM-dd HH:mm} · {input}\n确认当时使用的是 {profile.Description}？\n只修改这条测量，确认后立即保存。取消硬件设置不会撤销补标。",
            "确认补标", "取消")) return;
        if (!_session.ConfirmMeasurementRig(measurement, profile))
            RlaDialog.ShowWarning(this, "未补标", "测量记录已变化，请核对后再试。");
        UpdateRigStatus();
    }

    private void WiringCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || WiringCombo.SelectedItem is not ComboBoxItem ci || !int.TryParse(ci.Tag?.ToString(), out int v)) return;
        _sequence++;
        _testCts?.Cancel();
        _wiring = (SpeakerWiringMode)v;
    }

    private void ImportCal_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = _isSpeakerMode ? "导入测量麦克风 90° 校准文件" : "导入人工耳 / 麦克风校准文件",
            Filter = "校准文件 (*.txt;*.cal)|*.txt;*.cal|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            if (_isSpeakerMode)
            {
                if (InputCombo.SelectedItem is not AudioDeviceInfo mic)
                    throw new InvalidOperationException("请先选择测量麦克风。");
                var parsed = CalibrationParser.ParseFile(dlg.FileName, invert: true);
                if (parsed.Profile == null)
                    throw new InvalidOperationException(string.Join(" ", parsed.Warnings));
                if (!RlaDialog.Confirm(this, "确认麦克风方向", $"请确认 {parsed.Profile.Name} 是 {mic.Name} 的 90° 朝上校准文件。", "确认导入", "取消")) return;
                _speakerCal = parsed.Profile;
                _calInput = mic.Id;
            }
            else _session.LoadCalibration(dlg.FileName);
            UpdateCalibrationStatus();
        }
        catch (Exception ex)
        {
            RlaDialog.ShowWarning(this, "硬件设置", "导入校准文件失败：\n" + ex.Message);
        }
    }

    private void ClearCal_Click(object sender, RoutedEventArgs e)
    {
        if (_isSpeakerMode)
        {
            _speakerCal = null;
            _calInput = "";
        }
        else _session.ClearCalibration();
        UpdateCalibrationStatus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (OutputCombo.SelectedItem is AudioDeviceInfo o) SelectedOutputId = o.Id;
        if (InputCombo.SelectedItem is AudioDeviceInfo i) SelectedInputId = i.Id;

        if (_isSpeakerMode)
        {
            _session.Speaker.Room.WiringMode = _wiring;
            _session.Speaker.MicrophoneCalibration = _speakerCal;
            _session.Speaker.CalibratedInputId = _calInput;
            _session.Speaker.OutputDeviceId = SelectedOutputId;
            _session.Speaker.InputDeviceId = SelectedInputId;
            if (OutputCombo.SelectedItem is AudioDeviceInfo so)
                _session.Speaker.Room.SoundcardChannels = so.Channels;
            _session.SaveSpeakerSession();
        }
        else
        {
            _session.SelectOutputDevice(SelectedOutputId);
            _session.SelectInputDevice(SelectedInputId);
            if (InputCombo.SelectedItem is AudioDeviceInfo) _session.SetCurrentRig(ReadRig());
        }

        Saved = true;
        DialogResult = true;
    }
}
