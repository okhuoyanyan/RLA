using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class SpeakerView
{
    private List<MicPoint> _points = new();
    private int _pointIndex;
    private bool _updatingPickers;
    private TaskCompletionSource<bool>? _placementConfirmed;
    private SpeakerChannelMeasurement? _subCheck;
    private List<MicReading>? _shownReadings;
    private sealed class PointRetryException(string message) : InvalidOperationException(message);

    private bool MultiResult => S.PointReadings.Count > 1;
    private Dictionary<string,SpeakerChannelMeasurement> ReferenceChannels =>
        MultiResult ? S.PointReadings[0].Channels : S.Measurements;

    private static string Describe(MicPoint p) =>
        $"左起 {p.X:0.00} m，前起 {p.Y:0.00} m，离地 {p.Height * 100:0} cm。麦头竖直朝上。";

    private void MicPlanCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _updatingPickers || _busy || MicPlanCombo.SelectedItem is not ComboBoxItem item ||
            !Enum.TryParse<MicPlanKind>(item.Tag?.ToString(),out var kind)) return;
        S.PlanKind = kind;
        _guideStep = _pointIndex = 0;
        ScanProgressText.Foreground = (Brush)FindResource("TextMuted");
        ScanProgressText.Text = "静音预演不会发声。正式测量从主听位开始。";
        XRayGuideRadio.IsChecked = true;
        ShowPreview();
        _session.SaveSpeakerSession();
    }

    private void MicPointCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _updatingPickers || _busy || MicPointCombo.SelectedIndex < 0) return;
        _pointIndex = MicPointCombo.SelectedIndex;
        _guideStep = 0;
        XRayGuideRadio.IsChecked = true;
        ShowPreview();
    }

    private void ReadingCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_uiReady && !_updatingPickers && !_busy) RefreshXRayView();
    }

    private void RefreshReadingPicker(bool showFrequency)
    {
        bool changed = !ReferenceEquals(_shownReadings,S.PointReadings);
        if (changed)
        {
            _updatingPickers = true;
            try
            {
                _shownReadings = S.PointReadings;
                _subCheck = null;
                ReadingCombo.Items.Clear();
                ReadingCombo.Items.Add(S.CompletedPlan == MicPlanKind.Corners5 ? "主听位 · 四角仅供诊断" :
                    $"汇总 · {S.PointReadings.Count} 点平均");
                foreach (var r in S.PointReadings)
                    ReadingCombo.Items.Add($"{ReadingCombo.Items.Count:00}  {r.Point.Name}");
                ReadingCombo.SelectedIndex = 0;
            }
            finally { _updatingPickers = false; }
        }
        ReadingBar.Visibility = showFrequency && MultiResult ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<MicPoint> CreatePlan(MicPlanKind kind)
    {
        var points = MicPlan.Create(S.Room,kind);
        int expected = kind switch
        {
            MicPlanKind.Listening25 => 25, MicPlanKind.Listening9 => 9,
            MicPlanKind.Listening5 or MicPlanKind.Corners5 => 5, _ => 1
        };
        if (points.Count != expected)
            throw new InvalidOperationException("房间放不下完整测点，请检查听音位和家具，或选择更小的测量范围。");
        return points;
    }

    private bool PreparePreview()
    {
        _updatingPickers = true;
        try
        {
            MicPlanCombo.SelectedItem = MicPlanCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => i.Tag?.ToString() == S.PlanKind.ToString());
            _points = CreatePlan(S.PlanKind);
            _pointIndex = Math.Clamp(_pointIndex,0,_points.Count-1);
            MicPointCombo.ItemsSource = _points.Select((p,i) => $"{i+1:00}  {p.Name}").ToList();
            MicPointCombo.SelectedIndex = _pointIndex;
            MicPointCombo.IsEnabled = _points.Count > 1;
            AutoMeasureAllBtn.IsEnabled = GuideNext.IsEnabled = true;
            AutoMeasureAllBtn.Content = _points.Count > 1 ? $"准备测量 {_points.Count} 点 · 逐点确认" : "开始全自动扫频（会发声）";
            PlanExplanation.Foreground = (Brush)FindResource("TextSecondary");
            PlanExplanation.Text = S.PlanKind switch
            {
                MicPlanKind.Single => "麦克风留在主听位，依次测量各声道。",
                MicPlanKind.Corners5 => "先测主听位，再看四角低频。调音只用主听位，四角可分别查看。",
                _ => $"逐点测量 {_points.Count} 个位置，频响取多点平均。回声和混响使用主听位。"
            };
            return true;
        }
        catch (InvalidOperationException ex)
        {
            _points = new();
            _pointIndex = 0;
            MicPointCombo.ItemsSource = null;
            MicPointCombo.IsEnabled = AutoMeasureAllBtn.IsEnabled = GuideNext.IsEnabled = GuidePrev.IsEnabled = false;
            AutoMeasureAllBtn.Content = "测点不完整 · 请调整方案";
            GuideNext.Content = "下一步";
            PlanExplanation.Foreground = (Brush)FindResource("GoldBrush");
            PlanExplanation.Text = ex.Message;
            Guide("测点无法完整放置","请调整听音位或家具，或选择更小的测量范围。",0,1,shot:2);
            GuideFooter.Text = "静音预演 · 当前方案不可测量";
            return false;
        }
        finally { _updatingPickers = false; }
    }

    private void ConfirmPoint_Click(object sender, RoutedEventArgs e) => _placementConfirmed?.TrySetResult(true);

    private async Task WaitForPointAsync(CancellationToken ct)
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _placementConfirmed = ready;
        ConfirmPointButton.Visibility = Visibility.Visible;
        ScanProgressText.Text = $"第 {_pointIndex+1} 点就位后点「{ConfirmPointButton.Content}」，倒计时 {SelectedCountdownSec()} 秒后会发声。";
        try { await ready.Task.WaitAsync(ct); }
        finally
        {
            _placementConfirmed = null;
            ConfirmPointButton.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<(MicReading Reading,RoomLevelCheckResult Level)> ScanPointAsync(
        ScanKind kind, List<SpeakerChannelSpec> channels, int count, double? fixedGain, CancellationToken ct)
    {
        var point = _points[_pointIndex];
        int block = channels.Count + 2;
        int offset = _pointIndex*block;
        int total = block*_points.Count + 1;
        string? retry = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_points.Count > 1)
            {
                MicPointCombo.SelectedIndex = _pointIndex;
                Guide($"第 {_pointIndex+1} 点 · {point.Name}", retry ?? Describe(point),offset+1,total,shot:2);
                ConfirmPointButton.Content = retry == null ? "已摆好，继续" : "仅重测此点";
                try { await WaitForPointAsync(ct); }
                finally { ConfirmPointButton.Content = "已摆好，继续"; }
            }
            try { return await CapturePointAsync(kind, channels, count, fixedGain, point, offset, total, ct); }
            catch (PointRetryException ex) when (_points.Count > 1 && !ct.IsCancellationRequested)
            {
                // 只重测当前点。不得在用户还在搬动麦克风时自动重放。
                retry = ex.Message + $"  前 {_pointIndex} 点已暂存。请保持设备音量不变，或停止本组测量。";
            }
        }
    }

    private async Task<(MicReading Reading,RoomLevelCheckResult Level)> CapturePointAsync(
        ScanKind kind, List<SpeakerChannelSpec> channels, int count, double? fixedGain, MicPoint point,
        int offset, int total, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        for (int i = SelectedCountdownSec(); i > 0; i--)
        {
            ScanProgressText.Text = $"倒计时 {i} 秒，请离开座位。";
            GuideTitle.Text = $"还有 {i} 秒 · 请离开麦克风";
            await Task.Delay(1000,ct);
        }
        ScanProgressText.Text = "检查环境噪声与录音电平…";
        Guide("检查环境声与音量", "先录环境声，再由左前主箱发声。请保持安静。",offset+2,total,"FL",channels[0].Id);
        var level = await _measService.CheckRoomNoiseAndLevelAsync(S.OutputDeviceId,S.InputDeviceId,count,ct);
        ct.ThrowIfCancellationRequested();
        if (!level.Ok)
        {
            if (level.CanRetryPoint)
                throw new PointRetryException("环境声过大或输入不足，请检查麦克风位置，待房间安静后重测。");
            throw new InvalidOperationException(level.Message);
        }
        // 用第一点确定整组幅度，留出余量。后续点若不适合这个幅度则停止，避免悄悄改变各点之间的电平关系。
        double amplitude = fixedGain ?? (_points.Count > 1 ? Math.Min(0.09,level.SuggestedAmplitude) : level.SuggestedAmplitude);
        if (amplitude > level.SuggestedAmplitude)
            throw new InvalidOperationException("本点音量过高，无法保持整组相同增益。请降低音箱音量后从主听位重新开始。");
        Guid captureId = Guid.NewGuid();
        var fresh = new Dictionary<string,SpeakerChannelMeasurement>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < channels.Count; i++)
        {
            var ch = channels[i];
            ScanProgressText.Text = $"第 {_pointIndex+1} 点 · {ch.Name}  {i+1} / {channels.Count}";
            Guide(ScanProgressText.Text,RouteHint(ch),offset+i+3,total,ch.Id,channels.ElementAtOrDefault(i+1)?.Id);
            var m = await _measService.MeasureChannelAsync(S.OutputDeviceId,S.InputDeviceId,ch,
                S.Room.WiringMode,count,S.ActiveCalibration,amplitude,TimingRefCheck.IsChecked == true,false,
                ct,S.Room,kind == ScanKind.Daily ? 2 : 0,micPoint: point);
            ct.ThrowIfCancellationRequested();
            if (!m.IsUsable && m.PeakDb >= -0.1)
                throw new InvalidOperationException(ch.Name + "录音失真，请调低音量后重新开始。");
            if (!m.IsUsable)
                throw new PointRetryException($"{ch.Name}信号不足（信噪比 {m.SnrDb:0} dB）。请核对接线、麦克风位置并保持安静后重测。");
            m.PointCaptureId = captureId;
            fresh.Add(ch.Id,m);
        }
        return (new MicReading(point,fresh),level with { SuggestedAmplitude = amplitude });
    }
}
