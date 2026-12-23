using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class SpeakerView
{
    private enum ScanKind { Full, Daily, Treatment, Sub }
    private int _guideStep;
    private string? _guideActive, _guideNext;

    private void GuideShot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int shot))
            Guide3D.ShowGuide(Layout, S.Room, _guideActive, _guideNext, shot, _points, _pointIndex);
    }

    private void GuidePrev_Click(object sender, RoutedEventArgs e)
    {
        if (_guideStep == 0 && _pointIndex > 0)
        {
            _pointIndex--;
            _guideStep = Layout.Channels.Count + 2;
        }
        else _guideStep--;
        ShowPreview();
    }

    private void GuideNext_Click(object sender, RoutedEventArgs e)
    {
        if (_guideStep >= Layout.Channels.Count + 3)
        {
            _guideStep = 0;
            _pointIndex = 0;
        }
        else if (_guideStep == Layout.Channels.Count + 2 && _pointIndex+1 < _points.Count)
        {
            _pointIndex++;
            _guideStep = 0;
        }
        else _guideStep++;
        ShowPreview();
    }

    private void Guide(string title, string action, int step, int total, string? active = null, string? next = null, int shot = 0)
    {
        GuideTitle.Text = title;
        GuideAction.Text = action;
        GuideProgress.Maximum = total;
        GuideProgress.Value = step;
        GuideFooter.Text = $"{(_busy ? "实测" : "静音预演")}   {step} / {total}    ·    测点  {_pointIndex+1} / {_points.Count}    ·    " +
            (next == null ? $"耳高 {S.Room.ListenerEarHeightM * 100:0} cm" : $"接下来  {Layout.Channels.First(c => c.Id == next).Name}");
        _guideActive = active;
        _guideNext = next;
        Guide3D.ShowGuide(Layout, S.Room, active, next, shot, _points, _pointIndex);
    }

    private string RouteHint(SpeakerChannelSpec ch)
    {
        string timing = TimingRefCheck.IsChecked == true ? "先由左前箱发出短促定位音。" : "";
        if (ch.IsSubwoofer && S.Room.WiringMode is SpeakerWiringMode.StereoDacPhysical21 or SpeakerWiringMode.VirtualNoCenterNoSub)
            return timing + "左右主箱同时输出低频，测到的是分接后的合成低频。麦克风留在原位。";
        if (ch.Id == "FC" && S.Room.WiringMode is SpeakerWiringMode.VirtualPhantomCenter or SpeakerWiringMode.VirtualNoCenterNoSub)
            return timing + "左右主箱同时发声，模拟中置。麦克风留在原位。";
        return timing +
            "沿青色线核对声道，麦克风留在原位。";
    }

    private void ShowPreview()
    {
        if (!PreparePreview()) return;
        var channels = Layout.Channels;
        int total = channels.Count + 4;
        _guideStep = Math.Clamp(_guideStep, 0, total - 1);
        int n = _guideStep + 1;
        GuidePrev.IsEnabled = n > 1 || _pointIndex > 0;
        GuideNext.Content = n == total ? "重新预演" :
            n == total-1 && _pointIndex+1 < _points.Count ? "下一个测点" : "下一步";
        var p = _points[_pointIndex];
        if (n == 1 && _points.Count > 1)
            Guide($"第 {_pointIndex+1} 点 · {p.Name}",Describe(p),n,total,shot:2);
        else if (n == 1)
            Guide("把麦头放在双耳正中", $"把支架放在座前，伸出悬臂。麦头对准平时坐下时两耳之间的位置，离地 {p.Height * 100:0} cm。", n, total, shot: 1);
        else if (n == 2)
            Guide("麦头竖直朝上",Describe(p)+"使用这支麦克风的 90° 校准文件。",n,total,shot:_points.Count > 1 ? 1 : 2);
        else if (n == 3)
            Guide("离开座位，保持安静", "正式开始后先录环境声，再由左前主箱发出测试音。请先将音箱调到较低音量。", n, total, "FL");
        else if (n == total)
            Guide("预演完成 · 未播放或录音", _points.Count > 1 ? "正式测量从主听位开始。每次移动麦克风后，确认摆好才会发声。" :
                "确认麦头朝上、周围无遮挡后，点击右侧全自动扫频。复测时请保持同一位置和高度。", n, total);
        else
        {
            var ch = channels[n - 4];
            Guide($"模拟扫频 · {ch.Name}", RouteHint(ch), n, total, ch.Id, channels.ElementAtOrDefault(n - 3)?.Id);
        }
    }

    private void SetScanMode(bool running)
    {
        _busy = running;
        if (running)
        {
            GuideNext.Content = "下一步";
            GuideNext.IsEnabled = true;
        }
        MicPlanCombo.IsEnabled = ReflectionsListPanel.IsEnabled = !running;
        MicPointCombo.IsEnabled = !running && _points.Count > 1;
        PointPickerLabel.Text = running ? "正在测量" : "静音查看测点";
        ChartModes.IsEnabled = TabPlacementRadio.IsEnabled = TabToneRadio.IsEnabled =
            ProjectMenuButton.IsEnabled = AutoMeasureAllBtn.IsEnabled = TimingRefCheck.IsEnabled = CountdownCombo.IsEnabled = !running;
        GuideNext.Visibility = GuidePrev.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        GuideStop.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ScanAsync(ScanKind kind)
    {
        if (_busy) return;
        _testCts?.Cancel();
        TabXRayRadio.IsChecked = true;
        XRayGuideRadio.IsChecked = true;
        SetScanMode(true);
        using var run = new CancellationTokenSource();
        _runCts = run;
        var ct = run.Token;
        var channels = Layout.Channels.Where(ch => kind switch
        {
            ScanKind.Sub => ch.IsSubwoofer,
            ScanKind.Daily => ch.Id is "FL" or "FR",
            ScanKind.Treatment => ch.Id == "FL",
            _ => true
        }).ToList();
        var plan = kind == ScanKind.Full ? S.PlanKind : MicPlanKind.Single;
        var completed = new List<MicReading>();
        try
        {
            ScanProgressText.Foreground = (Brush)FindResource("AccentBrush");
            _pointIndex = 0;
            _points = CreatePlan(plan);
            MicPointCombo.ItemsSource = _points.Select((p,i) => $"{i+1:00}  {p.Name}").ToList();
            MicPointCombo.SelectedIndex = 0;
            if (kind != ScanKind.Full)
                PlanExplanation.Text = "本次仅复测主听位，请把麦克风放回主听位。";
            Guide("检查硬件与测点", "麦头朝上，保持座位周围安静。", 1, _points.Count*(channels.Count+2)+1, shot: _points.Count > 1 ? 2 : 1);
            if (channels.Count == 0) throw new InvalidOperationException("当前布局没有低音炮，请先检查房间摆位。");
            if (kind is ScanKind.Treatment or ScanKind.Daily && !S.BaselineMeasurements.ContainsKey("FL"))
                throw new InvalidOperationException("请先完成一次全自动扫频，建立左前主箱基准。");
            if (!_session.RenderDevices.Any(d => d.Id == S.OutputDeviceId) || !_session.CaptureDevices.Any(d => d.Id == S.InputDeviceId))
                throw new InvalidOperationException("请在硬件设置中选择可用的输出声卡和测量麦克风。");
            var (_, count) = SpeakerMeasurementService.InspectOutputFormat(S.OutputDeviceId);
            foreach (var ch in channels) SpeakerMeasurementService.ValidateRouting(count, S.Room.WiringMode, ch);
            RoomLevelCheckResult? firstLevel = null;
            for (int i = 0; i < _points.Count; i++)
            {
                _pointIndex = i;
                var (reading,level) = await ScanPointAsync(kind,channels,count,firstLevel?.SuggestedAmplitude,ct);
                firstLevel ??= level;
                completed.Add(reading);
            }
            ct.ThrowIfCancellationRequested();
            var fresh = kind == ScanKind.Full ? MicPlan.Combine(plan,completed) : completed[0].Channels;
            ct.ThrowIfCancellationRequested();
            SaveScan(kind, fresh, firstLevel!, completed, plan);
            RefreshXRayView();
            if (_session.SaveError is string error)
                throw new InvalidOperationException("本次结果已在内存中，保存失败。请另存工程。" + error);
            ScanProgressText.Foreground = (Brush)FindResource("GreenBrush");
            ScanProgressText.Text = kind switch
            {
                ScanKind.Treatment => S.LastTreatmentComparison?.VerdictHeadline ?? "验收完成。",
                ScanKind.Daily => "快扫完成，前往「听感与快扫」查看今日变化。",
                ScanKind.Sub => MultiResult ? "点击「低频拖尾」查看本次主听位复测，仅供本次查看。多点汇总保持不变。" : "低音复测完成，点击「低频拖尾」查看结果。",
                _ when MultiResult => "在「频响对比」选择汇总或任一测点。回声和混响使用主听位数据。",
                _ => "点击上方「回声图」或「频响对比」查看结果。复测时保持麦克风原位。"
            };
            Guide($"完成 · {completed.Count} 点 × {channels.Count} 声道", ScanProgressText.Text, 1, 1);
        }
        catch (Exception ex)
        {
            bool cancelled = ct.IsCancellationRequested || ex is OperationCanceledException;
            GuideTitle.Text = cancelled ? "测量已停止" : "请检查后重试";
            ScanProgressText.Foreground = (Brush)FindResource(cancelled ? "TextMuted" : "RedBrush");
            GuideAction.Text = ScanProgressText.Text = cancelled ? "未保存本次测量，已有数据保持不变。" : ex.Message;
        }
        finally
        {
            _runCts = null;
            SetScanMode(false);
            _guideStep = Layout.Channels.Count + 3;
            GuideNext.Content = "重新预演";
            GuidePrev.IsEnabled = false;
            GuideFooter.Text = $"已测 {completed.Count} / {_points.Count} 点  ·  耳高 {S.Room.ListenerEarHeightM * 100:0} cm";
            if (kind != ScanKind.Full)
            {
                _pointIndex = 0;
                PreparePreview();
            }
        }
    }

    private void SaveScan(ScanKind kind, Dictionary<string, SpeakerChannelMeasurement> fresh, RoomLevelCheckResult level,
        List<MicReading> completed, MicPlanKind plan)
    {
        if (kind == ScanKind.Full) _session.ArchiveSpeakerGroup();
        if (kind == ScanKind.Full || !MultiResult)
        {
            S.AmbientNoiseFloorDb = level.NoiseFloorDb;
            S.SafeAmplitude = level.SuggestedAmplitude;
            S.LevelChecked = true;
        }
        if (kind == ScanKind.Full)
        {
            S.CompletedPlan = plan;
            S.PointReadings = completed;
            S.Measurements = fresh;
            InitializeSpeakerPresetsFromMeasurement();
        }
        else if (MultiResult)
        {
            if (kind == ScanKind.Sub) _subCheck = fresh.Values.First();
        }
        else
        {
            foreach (var pair in fresh)
            {
                S.Measurements[pair.Key] = pair.Value;
                if (S.PointReadings.Count == 1) S.PointReadings[0].Channels[pair.Key] = pair.Value;
            }
            if (kind == ScanKind.Sub) RefitAllMeasuredChannels();
        }
        S.SelectedChannelView = fresh.Keys.First();
        if (kind == ScanKind.Full && S.BaselineMeasurements.Count == 0)
        {
            S.BaselineMeasurements = new(ReferenceChannels, StringComparer.OrdinalIgnoreCase);
            S.BaselineLabel = $"主听位基准 ({DateTime.Now:MM-dd HH:mm})";
        }
        else if (S.BaselineMeasurements.TryGetValue("FL", out var before) && completed[0].Channels.TryGetValue("FL", out var after))
        {
            if (kind == ScanKind.Daily)
            {
                S.LastDailyDelta = RoomImpulseAnalysis.CompareDailySnapshot(before, after);
                RenderDailyDelta(S.LastDailyDelta);
                UpdateTonePreviewChart();
            }
            else S.LastTreatmentComparison = RoomImpulseAnalysis.CompareTreatment(before, after, S.BaselineLabel, $"最新 ({DateTime.Now:HH:mm})");
        }
        _session.SaveSpeakerSession();
    }
}
