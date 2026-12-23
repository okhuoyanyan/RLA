using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class SpeakerView : UserControl
{
    private readonly EarLabSession _session;
    private readonly SpeakerMeasurementService _measService;
    private readonly Dictionary<string, Button> _shapeButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _layoutButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _toneGroupButtons = new(StringComparer.OrdinalIgnoreCase);

    private bool _uiReady, _syncing, _busy, _mapExpanded;
    private string _refGroupFilter = "MAINS";
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _testCts;
    private double[,]? _cachedHeatmap;
    private DetectedReflection? _selectedReflection;
    private readonly System.Windows.Threading.DispatcherTimer _dragCommitTimer;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static readonly Color[] ChannelColors =
    {
        Color.FromRgb(93, 183, 255), Color.FromRgb(255, 127, 142), Color.FromRgb(185, 156, 255),
        Color.FromRgb(244, 199, 89), Color.FromRgb(79, 219, 178), Color.FromRgb(255, 176, 92),
        Color.FromRgb(138, 196, 255), Color.FromRgb(255, 154, 176), Color.FromRgb(190, 224, 118),
        Color.FromRgb(247, 146, 218), Color.FromRgb(130, 216, 226), Color.FromRgb(235, 185, 128)
    };

    public SpeakerView(EarLabSession session)
    {
        _session = session;
        _measService = new SpeakerMeasurementService(session.Audio);
        InitializeComponent();
        _dragCommitTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _dragCommitTimer.Tick += (_, _) =>
        {
            _dragCommitTimer.Stop();
            if (ShowHeatmapCheck.IsChecked == true)
            {
                _cachedHeatmap = RoomPlacementOptimizer.ComputePressureHeatmap(S.Room);
                if (Placement3D.Visibility == Visibility.Visible) { Placement3D.PressureHeatmap = _cachedHeatmap; Placement3D.UpdateModel(Layout, S.Room); }
                else { PlacementDiagram.PressureHeatmap = _cachedHeatmap; PlacementDiagram.UpdateDiagram(Layout, S.Room); }
            }
            _session.SaveSpeakerSession();
        };
        _uiReady = true;

        PlacementDiagram.ChannelClicked += ch => _ = PlaySingleChannelTestAsync(ch);
        PlacementDiagram.GeometryChanged += OnRoomGeometryChanged;
        PlacementDiagram.ToeInChangeRequested += OnToeInFromDiagram;
        PlacementDiagram.OptimizeRequested += () => OptimizePlacement_Click(this, new RoutedEventArgs());
        PlacementDiagram.ToggleHeatmapRequested += () => { ShowHeatmapCheck.IsChecked = !(ShowHeatmapCheck.IsChecked == true); };
        PlacementDiagram.ToggleRefsRequested += () => { ShowRefsCheck.IsChecked = !(ShowRefsCheck.IsChecked == true); };
        Placement3D.ChannelClicked += ch => _ = PlaySingleChannelTestAsync(ch);
        Placement3D.GeometryChanged += OnRoomGeometryChanged;
        XRayRoomDiagram.ChannelClicked += ch => _ = PlaySingleChannelTestAsync(ch);
        XRayRoomDiagram.GeometryChanged += OnRoomGeometryChanged;
        XRayRoomDiagram.ToeInChangeRequested += OnToeInFromDiagram;

        Unloaded += (_, _) => { _testCts?.Cancel(); _runCts?.Cancel(); };
        Loaded += (_, _) => OnActivated();
    }

    private SpeakerSessionData S => _session.Speaker;
    private SpeakerLayoutSpec Layout => SpeakerLayoutLibrary.Find(S.Room.LayoutId);

    public void OnActivated()
    {
        if (!_uiReady) return;
        EnsureAbcdSlots();
        EnsureDefaultDevices();
        RoomGeometryEngine.EnsureInitialized(S.Room, Layout);
        BuildShapeButtons();
        BuildLayoutButtons();
        BuildToneGroupTabs();
        SaveCurrentIntoActiveAbcdSlot();
        SyncAllFromSession();
    }

    private void EnsureAbcdSlots()
    {
        string[] defNames = { "A", "B", "C", "D" };
        while (S.AbcdSlots.Count < 4)
            S.AbcdSlots.Add(new SpeakerAbcdSlot { Name = defNames[S.AbcdSlots.Count] });
        S.ActiveAbcdIndex = Math.Clamp(S.ActiveAbcdIndex, 0, 3);
    }

    private void EnsureDefaultDevices()
    {
        var outs = _session.RenderDevices.Where(d => !EarLabSession.IsVirtualSoundCard(d)).ToList();
        if (outs.Count == 0) outs = _session.RenderDevices.ToList();
        if (string.IsNullOrEmpty(S.OutputDeviceId) || outs.All(d => d.Id != S.OutputDeviceId))
            S.OutputDeviceId = outs.FirstOrDefault()?.Id ?? _session.OutputDeviceId;
        if (string.IsNullOrEmpty(S.InputDeviceId) || _session.CaptureDevices.All(d => d.Id != S.InputDeviceId))
            S.InputDeviceId = _session.InputDeviceId;
    }

    private void OnRoomGeometryChanged()
    {
        if (!_uiReady) return;
        SyncDimInputsFromRoom();
        _cachedHeatmap = null;
        // 拖拽期间只刷新当前可见视图与评分，延迟防抖重算热力图与落盘保存（告别卡顿雪崩！）
        RefreshPlacementVisuals(deferHeatmapAndSave: true);
        _dragCommitTimer.Stop();
        _dragCommitTimer.Start();
    }

    private static void SelectComboByTag(ComboBox cb, int tagValue)
    {
        foreach (ComboBoxItem item in cb.Items)
            if (int.TryParse(item.Tag?.ToString(), out int v) && v == tagValue)
            { cb.SelectedItem = item; return; }
    }

    private void SyncAllFromSession()
    {
        _syncing = true;
        try
        {
            ProjectNameBox.Text = S.ProjectName;
            ShowScreenCheck.IsChecked = S.Room.ShowScreenReference;
            LinkSymmetryCheck.IsChecked = S.Room.LinkStereoSymmetry;
            ToeStraightRadio.IsChecked = S.Room.ToeInMode == SpeakerToeInMode.StraightForward;
            ToeGentleRadio.IsChecked = S.Room.ToeInMode == SpeakerToeInMode.GentleIn15;
            ToeTriangleRadio.IsChecked = S.Room.ToeInMode is SpeakerToeInMode.EquilateralPointToListener or SpeakerToeInMode.Custom;
            FormBookshelfRadio.IsChecked = S.Room.FormFactor == SpeakerFormFactor.BookshelfStand;
            FormFloorRadio.IsChecked = S.Room.FormFactor == SpeakerFormFactor.Floorstanding;
            FormDesktopRadio.IsChecked = S.Room.FormFactor == SpeakerFormFactor.Desktop;
            SelectComboByTag(PortLocationCombo, (int)S.Room.PortLocation);
        }
        finally { _syncing = false; }

        SyncDimInputsFromRoom();
        RefreshHardwareCard();
        RefreshAbcdButtons();
        ApplyWorkModeUi(updateHeatmap: false, switchInspectorTab: false);
        UpdateHeaderPills();
        RefreshPlacementVisuals();
        RefreshXRayView();
        RefreshToneTab();
        RefreshObstaclesList();
        RefreshSceneSnapshots();
    }

    private void RefreshHardwareCard()
    {
        string outName = _session.RenderDevices.FirstOrDefault(d => d.Id == S.OutputDeviceId)?.Name ?? "未选输出";
        string inName = _session.CaptureDevices.FirstOrDefault(d => d.Id == S.InputDeviceId)?.Name ?? "未选麦克风";
        DeviceLine.Text = $"{outName} → {inName}";
        MicStateText.Text = "校准：" + S.MicrophoneStatus;
        MicHeightGuideText.Text = $"耳高 {S.Room.ListenerEarHeightM * 100:0} cm  ·  麦头朝上 90°\n{S.MicrophoneStatus}";
    }

    private void SyncDimInputsFromRoom()
    {
        _syncing = true;
        try
        {
            LengthBox.Text = S.Room.RoomLengthM.ToString("0.00", Inv);
            WidthBox.Text = S.Room.RoomWidthM.ToString("0.00", Inv);
            HeightBox.Text = S.Room.RoomHeightM.ToString("0.00", Inv);
            EarHeightBox.Text = Math.Round(S.Room.ListenerEarHeightM * 100.0).ToString("0", Inv);
            StandHeightBox.Text = Math.Round(S.Room.StandOrDeskHeightCm).ToString("0", Inv);
            StandHeightWrap.IsEnabled = S.Room.FormFactor != SpeakerFormFactor.Floorstanding;
            StandHeightLabel.Text = S.Room.FormFactor == SpeakerFormFactor.Desktop ? "桌面 (cm)" : "脚架 (cm)";
            WooferSizeBox.Text = S.Room.WooferSizeInches.ToString("0.##", Inv);
            SubSizeBox.Text = S.Room.SubwooferSizeInches.ToString("0.##", Inv);
            bool hasSub = Layout.Channels.Any(c => c.IsSubwoofer);
            SubSizeWrap.Visibility = hasSub ? Visibility.Visible : Visibility.Collapsed;
            UnitSizesGrid.Columns = hasSub ? 3 : 2;
            UnitSizeSectionLabel.Text = hasSub ? "主单元 / 低音炮口径与支架高度（支持小数）" : "主单元口径与支架高度（支持小数）";
            CabinetEstimateText.Text = $"已按主单元 {S.Room.WooferSizeInches:0.##} 寸估算：宽{S.Room.SpeakerWidthCm:0}×高{S.Room.SpeakerHeightCm:0}×深{S.Room.SpeakerDepthCm:0}cm" + (hasSub ? $" · 炮 {S.Room.SubwooferSizeInches:0.##} 寸" : "") + "。";
            if (MicHeightGuideText != null)
                MicHeightGuideText.Text = $"耳高 {S.Room.ListenerEarHeightM * 100:0} cm  ·  麦头朝上 90°\n{S.MicrophoneStatus}";
        }
        finally { _syncing = false; }
    }

    private void UpdateHeaderPills()
    {
        LayoutPillText.Text = $"{Layout.Id} · {S.Room.DescribeToeIn()}";
        SchroederPillText.Text = $"估算 Schroeder ~{RoomAcoustics.EstimateSchroederHz(S.Room):0} Hz";

        foreach (var kv in _shapeButtons)
        {
            bool act = string.Equals(kv.Key, S.Room.RoomShapeId, StringComparison.OrdinalIgnoreCase);
            kv.Value.BorderBrush = act ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(45, 65, 90));
            kv.Value.Background = act ? new SolidColorBrush(Color.FromRgb(18, 56, 74)) : new SolidColorBrush(Color.FromRgb(18, 32, 50));
            kv.Value.Foreground = act ? Brushes.White : (Brush)FindResource("TextSecondary");
        }
        foreach (var kv in _layoutButtons)
        {
            bool act = string.Equals(kv.Key, Layout.Id, StringComparison.OrdinalIgnoreCase);
            kv.Value.BorderBrush = act ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(49, 70, 95));
            kv.Value.Background = act ? new SolidColorBrush(Color.FromRgb(18, 60, 78)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
            kv.Value.Foreground = act ? Brushes.White : (Brush)FindResource("TextSecondary");
        }
    }

    // ==================== ABCD 四套即时保存预设 ====================
    private void RefreshAbcdButtons()
    {
        EnsureAbcdSlots();
        Button[] btns = { Abcd0Button, Abcd1Button, Abcd2Button, Abcd3Button };
        string[] letters = { "A", "B", "C", "D" };
        for (int i = 0; i < 4; i++)
        {
            var slot = S.AbcdSlots[i];
            bool active = i == S.ActiveAbcdIndex;
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = $"{(active ? "● " : "")}{letters[i]}",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = active ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("GoldBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            stack.Children.Add(new TextBlock
            {
                Text = SpeakerLabel(slot, i),
                FontSize = 10,
                Foreground = active ? Brushes.White : (Brush)FindResource("TextMuted"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            btns[i].Content = stack;
            btns[i].BorderBrush = active ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(42, 61, 88));
            btns[i].Background = active ? new SolidColorBrush(Color.FromRgb(16, 48, 66)) : new SolidColorBrush(Color.FromRgb(16, 27, 45));
        }
    }

    private void SaveCurrentIntoActiveAbcdSlot()
    {
        EnsureAbcdSlots();
        var slot = S.AbcdSlots[S.ActiveAbcdIndex];
        slot.TargetId = S.TargetId;
        slot.ToneSliderGains = new Dictionary<string, double>(S.ToneSliderGains, StringComparer.OrdinalIgnoreCase);
        slot.ChannelEqs = S.ChannelEqs.ToDictionary(k => k.Key, k => k.Value.Select(b => new EqBand { Type = b.Type, Enabled = b.Enabled, Frequency = b.Frequency, GainDb = b.GainDb, Q = b.Q }).ToList(), StringComparer.OrdinalIgnoreCase);
        slot.HasData = true;
        _session.ActiveSpeakerBridgeSlot = S.ActiveAbcdIndex;
        _session.SyncAudioEnginesEq();
        RefreshAbcdButtons();
    }

    private void AbcdSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || !int.TryParse(b.Tag?.ToString(), out int idx)) return;
        TrySwitchAbcdByShortcut(idx);
    }

    internal static string SpeakerLabel(SpeakerAbcdSlot slot, int index)
    {
        if (!string.IsNullOrEmpty(slot.Name) && slot.Name != EarLabSession.SlotLetter(index)) return slot.Name;
        if (!string.IsNullOrEmpty(slot.TargetId))
            return RoomTargetLibrary.All.FirstOrDefault(t => t.Id == slot.TargetId)?.Name ?? "曲线不可用";
        return slot.ChannelEqs.Count > 0 || slot.ToneSliderGains.Values.Any(x => Math.Abs(x) >= .05) ? "手动调音" : "原声";
    }

    internal bool TrySwitchAbcdByShortcut(int index)
    {
        if (_busy || !_session.LoadSpeakerAbcdSlotToBridge(index)) return false;
        RefreshAbcdButtons();
        RefreshToneTab();
        SpeakerStatusText.Text = _session.SaveError ?? $"正在听音响 {EarLabSession.SlotLetter(index)} · {SpeakerLabel(S.AbcdSlots[index], index)}";
        return true;
    }

    private void InitializeSpeakerPresetsFromMeasurement()
    {
        _roomHistory.Remove(S);
        S.AbcdSlots = new();
        S.ActiveAbcdIndex = 0;
        S.ProjectVersion = 3;
        EnsureAbcdSlots();
        foreach (var slot in S.AbcdSlots) slot.HasData = true;
        _session.LoadSpeakerAbcdSlotToBridge(0);
        RefreshAbcdButtons();
        RefreshToneTab();
    }

    private sealed class RoomEdits
    {
        public List<SpeakerAbcdSlot> Undo { get; } = new();
        public List<SpeakerAbcdSlot> Redo { get; } = new();
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpeakerSessionData, RoomEdits[]> _roomHistory = new();
    private RoomEdits Edits => _roomHistory.GetValue(S, _ => Enumerable.Range(0, 4).Select(_ => new RoomEdits()).ToArray())[S.ActiveAbcdIndex];

    private SpeakerAbcdSlot CurrentRoomEdit() =>
        JsonSerializer.Deserialize<SpeakerAbcdSlot>(JsonSerializer.Serialize(S.AbcdSlots[S.ActiveAbcdIndex], JsonOpts), JsonOpts)!;

    private void RememberRoomEdit()
    {
        Edits.Undo.Add(CurrentRoomEdit());
        if (Edits.Undo.Count > 30) Edits.Undo.RemoveAt(0);
        Edits.Redo.Clear();
    }

    internal void UndoRoomEdit(bool redo)
    {
        if (_busy) return;
        var from = redo ? Edits.Redo : Edits.Undo;
        if (from.Count == 0) return;
        (redo ? Edits.Undo : Edits.Redo).Add(CurrentRoomEdit());
        S.AbcdSlots[S.ActiveAbcdIndex] = from[^1];
        from.RemoveAt(from.Count - 1);
        TrySwitchAbcdByShortcut(S.ActiveAbcdIndex);
    }

    private void RoomTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var menu = new ContextMenu { PlacementTarget = RoomTargetButton };
        void Option(string text, string id)
        {
            var item = new MenuItem { Header = text, IsChecked = id == S.TargetId };
            item.Click += (_, _) =>
            {
                if (_busy) return;
                if (id != "" && S.Measurements.Count == 0) { SpeakerStatusText.Text = "请先测量房间。"; return; }
                RememberRoomEdit();
                S.TargetId = id;
                RefitAllMeasuredChannels();
                SaveCurrentIntoActiveAbcdSlot();
                RefreshToneTab();
                _session.SaveSpeakerSession();
            };
            menu.Items.Add(item);
        }
        Option("无 · 移除目标并保留手调", "");
        foreach (var target in RoomTargetLibrary.All) Option(target.Name, target.Id);
        menu.IsOpen = true;
    }

    private void RoomReset_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        RememberRoomEdit();
        S.AbcdSlots[S.ActiveAbcdIndex] = new SpeakerAbcdSlot { HasData = true };
        TrySwitchAbcdByShortcut(S.ActiveAbcdIndex);
    }

    private void AbcdRename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || !int.TryParse(mi.Tag?.ToString(), out int idx)) return;
        var slot = S.AbcdSlots[idx];
        string? renamed = RlaDialog.PromptText(Window.GetWindow(this), $"重命名预设 {"ABCD"[idx]}", "输入预设名称：", slot.Name);
        if (!string.IsNullOrWhiteSpace(renamed))
        {
            slot.Name = renamed;
            RefreshAbcdButtons();
            _session.SaveSpeakerSession();
        }
    }

    private void AbcdCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || mi.Tag?.ToString() is not string tag) return;
        var parts = tag.Split("->");
        if (parts.Length != 2 || !int.TryParse(parts[0], out int src) || !int.TryParse(parts[1], out int dst)) return;
        if (_busy) return;
        if ((S.AbcdSlots[dst].ChannelEqs.Count > 0 || S.AbcdSlots[dst].ToneSliderGains.Count > 0) &&
            !RlaDialog.Confirm(Window.GetWindow(this), "覆盖方案", "确认替换该方案的调音？", "替换", "取消")) return;
        if (src == S.ActiveAbcdIndex) SaveCurrentIntoActiveAbcdSlot();
        var s = S.AbcdSlots[src];
        S.AbcdSlots[dst] = new SpeakerAbcdSlot
        {
            Name = s.Name == EarLabSession.SlotLetter(src) ? EarLabSession.SlotLetter(dst) : s.Name,
            TargetId = s.TargetId,
            ToneSliderGains = new Dictionary<string, double>(s.ToneSliderGains, StringComparer.OrdinalIgnoreCase),
            ChannelEqs = s.ChannelEqs.ToDictionary(k => k.Key, k => k.Value.Select(b => new EqBand { Type = b.Type, Enabled = b.Enabled, Frequency = b.Frequency, GainDb = b.GainDb, Q = b.Q }).ToList(), StringComparer.OrdinalIgnoreCase),
            HasData = true
        };
        if (dst == S.ActiveAbcdIndex) TrySwitchAbcdByShortcut(dst);
        RefreshAbcdButtons();
        _session.SaveSpeakerSession();
        SpeakerStatusText.Text = $"已将预设 {"ABCD"[src]} 复制到 {"ABCD"[dst]}";
    }

    private void AbcdClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || !int.TryParse(mi.Tag?.ToString(), out int idx)) return;
        if (_busy) return;
        if (idx == S.ActiveAbcdIndex) RememberRoomEdit();
        S.AbcdSlots[idx] = new SpeakerAbcdSlot { HasData = true };
        if (idx == S.ActiveAbcdIndex) TrySwitchAbcdByShortcut(idx);
        RefreshAbcdButtons();
        _session.SaveSpeakerSession();
    }

    // ==================== 统一硬件设置 & 项目文件 & 导出菜单 ====================
    private void OpenHardwareSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _testCts?.Cancel();
        var dlg = new HardwareSettingsWindow(_session, isSpeakerMode: true) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            RefreshHardwareCard();
            SpeakerStatusText.Text = "已更新音响声卡、测量麦克风与校准文件。";
        }
    }

    private void ProjectMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectMenuButton.ContextMenu != null)
        {
            ProjectMenuButton.ContextMenu.PlacementTarget = ProjectMenuButton;
            ProjectMenuButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            ProjectMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void ExportMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (ExportMenuButton.ContextMenu != null)
        {
            ExportMenuButton.ContextMenu.PlacementTarget = ExportMenuButton;
            ExportMenuButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            ExportMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void NewSpeakerProject_Click(object sender, RoutedEventArgs e)
    {
        if (!RlaDialog.Confirm(Window.GetWindow(this), "新建音响工程", "确定新建空白音响工程？（未保存的当前工程将被重置）", "新建", "取消")) return;
        _session.ReplaceSpeakerProject(new SpeakerSessionData { ProjectName = "新客厅音响工程" });
        EnsureDefaultDevices();
        InitializeSpeakerPresetsFromMeasurement();
        _cachedHeatmap = null;
        EnsureAbcdSlots();
        RoomGeometryEngine.EnsureInitialized(S.Room, Layout);
        SyncAllFromSession();
        _session.SaveSpeakerSession();
        SpeakerStatusText.Text = "已创建新音响工程。";
    }

    private void RoomHistory_Open(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || !ReferenceEquals(e.OriginalSource, menu)) return;
        menu.Items.Clear();
        foreach (var group in S.PreviousGroups.AsEnumerable().Reverse())
        {
            var item = new MenuItem { Header = $"测量组 {S.PreviousGroups.IndexOf(group) + 1} · {group.ProjectName} · {group.Measurements.Count} 声道" };
            item.Click += (_, _) =>
            {
                if (_busy) return;
                _session.RestoreSpeakerGroup(group);
                _cachedHeatmap = null;
                OnActivated();
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "暂无历史测量", IsEnabled = false });
    }

    internal void SaveByShortcut() => SaveSpeakerProject_Click(this, new RoutedEventArgs());

    private void SaveSpeakerProject_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SaveCurrentIntoActiveAbcdSlot();
        bool copy = (sender as MenuItem)?.Tag as string == "copy";
        if (!copy && _session.SpeakerProjectPath != null)
        {
            _session.SaveSpeakerSession();
            SpeakerStatusText.Text = _session.SaveError ?? "音响工程已保存";
            return;
        }
        var dlg = new SaveFileDialog
        {
            Title = "保存音响工程到文件",
            Filter = "RLA 音响工程 (*.rlaroom)|*.rlaroom|JSON 文件 (*.json)|*.json",
            FileName = ProjectFileDialogs.SafeName(S.ProjectName) + ".rlaroom"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            _session.SaveSpeakerProjectTo(dlg.FileName, copy);
            SpeakerStatusText.Text = "工程已保存：" + Path.GetFileName(dlg.FileName);
            SpeakerStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
        catch (Exception ex) { SpeakerStatusText.Text = "保存失败：" + ex.Message; }
    }

    private void LoadSpeakerProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入音响工程文件",
            Filter = "RLA 音响工程 (*.rlaroom;*.rleroom;*.json)|*.rlaroom;*.rleroom;*.json|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            _session.FlushEdits();
            var loaded = JsonSerializer.Deserialize<SpeakerSessionData>(File.ReadAllText(dlg.FileName), JsonOpts);
            if (loaded == null) throw new InvalidDataException("文件内容无效。");
            _session.ReplaceSpeakerProject(loaded, dlg.FileName);
            EnsureAbcdSlots();
            SaveCurrentIntoActiveAbcdSlot();
            _cachedHeatmap = null;
            EnsureAbcdSlots();
            EnsureDefaultDevices();
            RoomGeometryEngine.EnsureInitialized(S.Room, Layout);
            SyncAllFromSession();
            _session.SaveSpeakerSession();
            SpeakerStatusText.Text = "已导入工程：" + Path.GetFileName(dlg.FileName);
            SpeakerStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
        catch (Exception ex) { SpeakerStatusText.Text = "导入失败：" + ex.Message; }
    }

    // ==================== 房间形状 / 声道布局 / 右侧精简检查器 ====================
    private void BuildShapeButtons()
    {
        RoomShapePanel.Children.Clear();
        _shapeButtons.Clear();
        foreach (var (id, label) in RoomGeometryEngine.PresetShapes)
        {
            var btn = new Button { Content = label, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 5, 5), FontSize = 11.5, MinHeight = 27 };
            string sid = id;
            btn.Click += (_, _) =>
            {
                S.Room.RoomShapeId = sid;
                S.Room.Polygon = RoomGeometryEngine.BuildPresetPolygon(sid, S.Room.RoomWidthM, S.Room.RoomLengthM);
                S.Room.SpeakerPositions.Clear();
                foreach (var ob in S.Room.Obstacles) RoomGeometryEngine.ClampObstacleInside(ob, S.Room);
                RoomGeometryEngine.EnsureInitialized(S.Room, Layout);
                _cachedHeatmap = null;
                UpdateHeaderPills();
                RefreshPlacementVisuals();
                if (TabXRayRadio.IsChecked == true) RefreshXRayView();
                _session.SaveSpeakerSession();
            };
            _shapeButtons[id] = btn;
            RoomShapePanel.Children.Add(btn);
        }
    }

    private void BuildLayoutButtons()
    {
        LayoutPillsPanel.Children.Clear();
        _layoutButtons.Clear();
        foreach (var l in SpeakerLayoutLibrary.All)
        {
            var btn = new Button { Content = l.Id, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 4, 4), FontSize = 11.5, MinHeight = 25, ToolTip = $"{l.Label}\n{l.Description}" };
            var spec = l;
            btn.Click += (_, _) =>
            {
                S.Room.LayoutId = spec.Id;
                int devCh = _session.RenderDevices.FirstOrDefault(d => d.Id == S.OutputDeviceId)?.Channels ?? S.Room.SoundcardChannels;
                S.Room.WiringMode = SpeakerLayoutLibrary.DefaultWiringFor(spec.Id, devCh);
                S.Room.SpeakerPositions.Clear();
                RoomGeometryEngine.EnsureInitialized(S.Room, spec);
                SyncDimInputsFromRoom();
                UpdateHeaderPills();
                RefreshPlacementVisuals();
                _session.SaveSpeakerSession();
            };
            _layoutButtons[l.Id] = btn;
            LayoutPillsPanel.Children.Add(btn);
        }
    }

    private void RefreshPlacementVisuals(bool deferHeatmapAndSave = false)
    {
        RoomGeometryEngine.EnsureInitialized(S.Room, Layout);
        if (ShowHeatmapCheck.IsChecked == true && _cachedHeatmap == null && !deferHeatmapAndSave)
            _cachedHeatmap = RoomPlacementOptimizer.ComputePressureHeatmap(S.Room);

        bool showRefs = ShowRefsCheck.IsChecked == true;
        bool showClear = ShowClearanceCheck.IsChecked == true;
        bool showHeat = ShowHeatmapCheck.IsChecked == true;
        bool showScreen = ShowScreenCheck.IsChecked == true;
        S.Room.ShowScreenReference = showScreen;

        if (!deferHeatmapAndSave)
            BuildRefFilterPills();

        bool is3D = Placement3D.Visibility == Visibility.Visible;
        if (!is3D || !deferHeatmapAndSave)
        {
            PlacementDiagram.ShowReflections = showRefs;
            PlacementDiagram.ShowWallClearances = showClear;
            PlacementDiagram.ShowPressureHeatmap = showHeat;
            PlacementDiagram.ShowScreenReference = showScreen;
            PlacementDiagram.ReflectionGroupFilter = _refGroupFilter;
            PlacementDiagram.PressureHeatmap = _cachedHeatmap;
            PlacementDiagram.UpdateDiagram(Layout, S.Room);
        }

        Placement3D.ShowReflections = showRefs;
        Placement3D.ShowWallClearances = showClear;
        Placement3D.ShowPressureHeatmap = showHeat;
        Placement3D.ShowScreenReference = showScreen;
        Placement3D.ReflectionGroupFilter = _refGroupFilter;
        Placement3D.PressureHeatmap = _cachedHeatmap;
        if (is3D)
            Placement3D.UpdateModel(Layout, S.Room);

        var sim = RoomGeometryEngine.SimulatePlacement(S.Room, Layout);
        ScoreBadgeText.Text = $"模拟评分 {sim.OverallScore} / 100";
        Color sc = sim.OverallScore >= 82 ? Color.FromRgb(111, 227, 161) : sim.OverallScore >= 62 ? Color.FromRgb(244, 199, 89) : Color.FromRgb(255, 123, 134);
        ScoreBadgeText.Foreground = new SolidColorBrush(sc);
        ScoreBadgeBorder.BorderBrush = new SolidColorBrush(sc);
        PlacementSummaryText.Text = $"高音 {sim.EffectiveTweeterHeightM * 100:0}cm · 建议耳高 {sim.RecommendedEarHeightM * 100:0}cm · 双击墙长改尺寸 · 右键墙角改夹角";

        // 精简右侧卡片：仅显示最关键的 3 条（避免臃肿），点「全部建议」查看完整报告
        PlacementAdvisoriesPanel.Children.Clear();
        var top3 = sim.Advisories.OrderByDescending(a => (int)a.Severity).Take(3).ToList();
        foreach (var adv in top3)
        {
            Color col = adv.Severity == AdviceSeverity.Critical ? Color.FromRgb(255, 123, 134) : adv.Severity == AdviceSeverity.Warning ? Color.FromRgb(244, 199, 89) : Color.FromRgb(111, 227, 161);
            PlacementAdvisoriesPanel.Children.Add(new TextBlock
            {
                Text = $"{(adv.Severity == AdviceSeverity.Critical ? "●" : adv.Severity == AdviceSeverity.Warning ? "▲" : "✓")} {adv.Title}",
                FontSize = 11.2,
                Foreground = new SolidColorBrush(col),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 2),
                ToolTip = adv.Detail
            });
        }
    }

    private void ShowAllAdvisories_Click(object sender, RoutedEventArgs e)
    {
        var sim = RoomGeometryEngine.SimulatePlacement(S.Room, Layout);
        var sb = new StringBuilder();
        sb.AppendLine($"当前摆位总评：{sim.OverallScore} / 100（{S.Room.DescribeToeIn()}）\n");
        foreach (var a in sim.Advisories)
        {
            string dot = a.Severity == AdviceSeverity.Critical ? "● 需调整" : a.Severity == AdviceSeverity.Warning ? "▲ 建议" : "✓ 良好";
            sb.AppendLine($"[{dot}] {a.Title}");
            sb.AppendLine($"    {a.Detail}\n");
        }
        RlaDialog.ShowInfo(Window.GetWindow(this), "房间摆位完整声学建议", sb.ToString().TrimEnd());
    }

    private void ModePlanBtn_Click(object sender, RoutedEventArgs e)
    {
        S.WorkMode = "plan";
        ApplyWorkModeUi(updateHeatmap: true, switchInspectorTab: true);
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void ModeLiveBtn_Click(object sender, RoutedEventArgs e)
    {
        S.WorkMode = "live";
        ApplyWorkModeUi(updateHeatmap: true, switchInspectorTab: true);
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void ApplyWorkModeUi(bool updateHeatmap, bool switchInspectorTab)
    {
        bool isPlan = S.WorkMode == "plan";
        var activeBg = new SolidColorBrush(Color.FromRgb(19, 125, 145));
        var idleBg = Brushes.Transparent;

        ModePlanBtn.Background = isPlan ? activeBg : idleBg;
        ModePlanBtn.Foreground = isPlan ? Brushes.White : (Brush)FindResource("TextMuted");
        ModeLiveBtn.Background = !isPlan ? activeBg : idleBg;
        ModeLiveBtn.Foreground = !isPlan ? Brushes.White : (Brush)FindResource("TextMuted");

        PlanOptimizerBox.Visibility = isPlan ? Visibility.Visible : Visibility.Collapsed;
        RoomTipsBox.Visibility = isPlan ? Visibility.Collapsed : Visibility.Visible;
        GoToXRayBtn.Content = isPlan ? "查看 3D 测量演示 →" : "摆位已确认 → 进入测量与分析";

        if (updateHeatmap)
        {
            _syncing = true;
            try { ShowHeatmapCheck.IsChecked = isPlan; }
            finally { _syncing = false; }
        }
        if (switchInspectorTab)
            InspRoomRadio.IsChecked = true;
        UpdateInspectorPanels();
    }

    private void InspectorTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        UpdateInspectorPanels();
    }

    private void UpdateInspectorPanels()
    {
        InspRoomPanel.Visibility = InspRoomRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        InspSpeakerPanel.Visibility = InspSpeakerRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildRefFilterPills()
    {
        RefFilterPillsPanel.Children.Clear();
        var options = new List<(string Key, string Label)> { ("MAINS", "主箱反射") };
        if (Layout.Channels.Any(c => c.Id == "FC")) options.Add(("FC", "中置"));
        if (Layout.Channels.Any(c => c.Id is "SL" or "SR")) options.Add(("SURROUND", "环绕"));
        if (Layout.Channels.Any(c => c.Id is "SBL" or "SBR")) options.Add(("REAR", "后环"));
        if (options.Count > 1) options.Add(("ALL", "全部"));
        if (options.All(o => o.Key != _refGroupFilter)) _refGroupFilter = "MAINS";

        foreach (var (key, label) in options)
        {
            bool act = key == _refGroupFilter;
            var b = new Button
            {
                Content = label,
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(2, 0, 2, 0),
                MinHeight = 22,
                FontSize = 10.5,
                BorderBrush = act ? (Brush)FindResource("GreenBrush") : new SolidColorBrush(Color.FromRgb(40, 58, 82)),
                Background = act ? new SolidColorBrush(Color.FromRgb(18, 56, 48)) : new SolidColorBrush(Color.FromRgb(16, 26, 42)),
                Foreground = act ? Brushes.White : (Brush)FindResource("TextMuted")
            };
            string k = key;
            b.Click += (_, _) => { _refGroupFilter = k; RefreshPlacementVisuals(); };
            RefFilterPillsPanel.Children.Add(b);
        }
    }

    private void ExpandMapBtn_Click(object sender, RoutedEventArgs e)
    {
        _mapExpanded = !_mapExpanded;
        PlacementRightCol.Width = _mapExpanded ? new GridLength(0) : new GridLength(356);
        ExpandMapBtn.Content = _mapExpanded ? "还原属性栏" : "放大画布";
    }

    private void SubSizeBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        if (double.TryParse(SubSizeBox.Text.Trim(), NumberStyles.Float, Inv, out double inches) && inches >= 4.0)
        {
            S.Room.SubwooferSizeInches = Math.Clamp(Math.Round(inches, 1), 4.0, 21.0);
            SyncDimInputsFromRoom();
            RefreshPlacementVisuals();
            _session.SaveSpeakerSession();
        }
    }

    private void OrthoWalls_Click(object sender, RoutedEventArgs e)
    {
        RoomGeometryEngine.OrthogonalizePolygon(S.Room);
        _cachedHeatmap = null;
        SyncDimInputsFromRoom();
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
        SpeakerStatusText.Text = "已一键将全部墙角校正为 90° 直角。";
    }

    private void AlignAllPairs_Click(object sender, RoutedEventArgs e)
    {
        RoomGeometryEngine.AlignAllSymmetricPairs(S.Room);
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
        SpeakerStatusText.Text = "已一键镜像对齐全部左右成对音箱。";
    }

    private void MainTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        TabPlacementGrid.Visibility = TabPlacementRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TabXRayGrid.Visibility = TabXRayRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TabToneGrid.Visibility = TabToneRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabPlacementRadio.IsChecked == true) RefreshPlacementVisuals();
        else if (TabXRayRadio.IsChecked == true)
        {
            _testCts?.Cancel();
            _pointIndex = _guideStep = 0;
            XRayGuideRadio.IsChecked = true;
            RefreshXRayView();
        }
        else if (TabToneRadio.IsChecked == true) RefreshToneTab();
    }

    private void GoToXRayTab_Click(object sender, RoutedEventArgs e)
    {
        S.LayoutConfirmed = true;
        _session.SaveSpeakerSession();
        TabXRayRadio.IsChecked = true;
    }

    private void RoomViewSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        bool is3d = View3DRadio.IsChecked == true;
        PlacementDiagram.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        Placement3D.Visibility = is3d ? Visibility.Visible : Visibility.Collapsed;
        if (is3d) Placement3D.UpdateModel(Layout, S.Room);
    }

    private void OverlayCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        RefreshPlacementVisuals();
    }

    private void LinkSymmetry_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        S.Room.LinkStereoSymmetry = LinkSymmetryCheck.IsChecked == true;
        if (S.Room.LinkStereoSymmetry)
            RoomGeometryEngine.MirrorSpeakerPair(S.Room, "FL");
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void OptimizePlacement_Click(object sender, RoutedEventArgs e)
    {
        var opt = RoomPlacementOptimizer.Optimize(S.Room, Layout);
        S.Room.ListenerFromFrontM = opt.OptimalListenerFromFrontM;
        S.Room.ListenerOffsetX = opt.OptimalListenerOffsetX;
        S.Room.ToeInMode = opt.OptimalToeInMode;
        S.Room.SpeakerPositions = opt.OptimalSpeakerPositions;
        _cachedHeatmap = opt.PressureHeatmap;
        _syncing = true;
        try
        {
            ShowHeatmapCheck.IsChecked = true;
            ToeStraightRadio.IsChecked = S.Room.ToeInMode == SpeakerToeInMode.StraightForward;
            ToeGentleRadio.IsChecked = S.Room.ToeInMode == SpeakerToeInMode.GentleIn15;
            ToeTriangleRadio.IsChecked = S.Room.ToeInMode is SpeakerToeInMode.EquilateralPointToListener or SpeakerToeInMode.Custom;
        }
        finally { _syncing = false; }

        OptimizeResultText.Text = opt.Headline + "\n\n装修预留建议：\n• " + string.Join("\n• ", opt.RenovationTips);
        OptimizeResultText.Foreground = (Brush)FindResource("GreenBrush");
        UpdateHeaderPills();
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void RoomDim_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        double oldW = S.Room.RoomWidthM, oldL = S.Room.RoomLengthM;
        double newW = double.TryParse(WidthBox.Text, NumberStyles.Float, Inv, out double w) ? Math.Clamp(w, 2.0, 18.0) : oldW;
        double newL = double.TryParse(LengthBox.Text, NumberStyles.Float, Inv, out double l) ? Math.Clamp(l, 2.0, 18.0) : oldL;
        if ((Math.Abs(newW - oldW) > 0.01 || Math.Abs(newL - oldL) > 0.01) && oldW > 0.1 && oldL > 0.1)
        {
            double sx = newW / oldW, sy = newL / oldL;
            foreach (var v in S.Room.Polygon) { v.X *= sx; v.Y *= sy; }
            foreach (var sp in S.Room.SpeakerPositions.Values) { sp.X *= sx; sp.Y *= sy; }
            foreach (var ob in S.Room.Obstacles) { ob.CenterX *= sx; ob.CenterY *= sy; }
            S.Room.ListenerOffsetX *= sx;
            S.Room.ListenerFromFrontM *= sy;
            S.Room.RoomWidthM = newW;
            S.Room.RoomLengthM = newL;
            foreach (var ob in S.Room.Obstacles) RoomGeometryEngine.ClampObstacleInside(ob, S.Room);
        }
        if (double.TryParse(HeightBox.Text, NumberStyles.Float, Inv, out double h)) S.Room.RoomHeightM = Math.Clamp(h, 2.0, 6.0);
        if (double.TryParse(EarHeightBox.Text, NumberStyles.Float, Inv, out double eh)) S.Room.ListenerEarHeightM = Math.Clamp(eh / 100.0, 0.55, S.Room.RoomHeightM - 0.25);
        SyncDimInputsFromRoom();
        _cachedHeatmap = null;
        UpdateHeaderPills();
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void OnToeInFromDiagram(SpeakerToeInMode mode, double deg)
    {
        S.Room.ToeInMode = mode;
        if (mode == SpeakerToeInMode.Custom) S.Room.ToeInDeg = Math.Clamp(deg, 0, 55);
        _syncing = true;
        try
        {
            ToeStraightRadio.IsChecked = mode == SpeakerToeInMode.StraightForward;
            ToeGentleRadio.IsChecked = mode == SpeakerToeInMode.GentleIn15;
            ToeTriangleRadio.IsChecked = mode is SpeakerToeInMode.EquilateralPointToListener or SpeakerToeInMode.Custom;
        }
        finally { _syncing = false; }
        UpdateHeaderPills();
        RefreshPlacementVisuals();
        if (TabXRayRadio.IsChecked == true) RefreshXRayView();
        _session.SaveSpeakerSession();
    }

    private void ToeIn_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        if (ToeStraightRadio.IsChecked == true) S.Room.ToeInMode = SpeakerToeInMode.StraightForward;
        else if (ToeGentleRadio.IsChecked == true) S.Room.ToeInMode = SpeakerToeInMode.GentleIn15;
        else S.Room.ToeInMode = SpeakerToeInMode.EquilateralPointToListener;
        UpdateHeaderPills();
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void FormFactor_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        if (FormFloorRadio.IsChecked == true)
        {
            S.Room.FormFactor = SpeakerFormFactor.Floorstanding;
            RoomGeometryEngine.ApplyWooferPreset(S.Room, 6.5);
        }
        else if (FormDesktopRadio.IsChecked == true)
        {
            S.Room.FormFactor = SpeakerFormFactor.Desktop;
            RoomGeometryEngine.ApplyWooferPreset(S.Room, 4.0);
            S.Room.StandOrDeskHeightCm = 76; S.Room.ListenerEarHeightM = 1.16;
        }
        else
        {
            S.Room.FormFactor = SpeakerFormFactor.BookshelfStand;
            RoomGeometryEngine.ApplyWooferPreset(S.Room, 5.25);
            S.Room.StandOrDeskHeightCm = 68; S.Room.ListenerEarHeightM = 1.02;
        }
        SyncDimInputsFromRoom();
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void WooferSizeBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        if (double.TryParse(WooferSizeBox.Text.Trim(), NumberStyles.Float, Inv, out double inches) && inches >= 2.0)
        {
            RoomGeometryEngine.ApplyWooferPreset(S.Room, inches);
            SyncDimInputsFromRoom();
            RefreshPlacementVisuals();
            _session.SaveSpeakerSession();
        }
    }

    private void StandHeight_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        if (double.TryParse(StandHeightBox.Text, NumberStyles.Float, Inv, out double sth)) S.Room.StandOrDeskHeightCm = Math.Clamp(sth, 0, 140);
        SyncDimInputsFromRoom();
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void PortLocationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _syncing || PortLocationCombo.SelectedItem is not ComboBoxItem ci || !int.TryParse(ci.Tag?.ToString(), out int v)) return;
        S.Room.PortLocation = (BassPortLocation)v;
        RefreshPlacementVisuals();
        _session.SaveSpeakerSession();
    }

    private void ProjectNameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        string name = ProjectNameBox.Text.Trim();
        if (!string.IsNullOrEmpty(name)) S.ProjectName = name;
        _session.SaveSpeakerSession();
    }

    private async Task PlaySingleChannelTestAsync(SpeakerChannelSpec ch)
    {
        if (_busy) return;
        if (string.IsNullOrEmpty(S.OutputDeviceId)) { SpeakerStatusText.Text = "请先在右上角「硬件设置」选择输出声卡。"; return; }
        _testCts?.Cancel(); _testCts?.Dispose();
        var cts = new CancellationTokenSource(); _testCts = cts;
        PlacementDiagram.SetActiveChannel(ch.Id);
        Placement3D.SetActiveChannel(ch.Id);
        SpeakerStatusText.Text = $"正在播音：{ch.Name} ({ch.ShortTag})…";
        try
        {
            await _measService.PlayChannelTestToneAsync(S.OutputDeviceId, ch, S.Room.WiringMode, S.Room.SoundcardChannels, 0.16, cts.Token);
            if (!cts.IsCancellationRequested) SpeakerStatusText.Text = $"「{ch.Name}」发声完毕。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SpeakerStatusText.Text = "发声失败：" + ex.Message; }
        finally { if (_testCts == cts) { PlacementDiagram.SetActiveChannel(null); Placement3D.SetActiveChannel(null); } }
    }

    // ==================== TAB 2：声学体检与 X 光验收 ====================
    private void XRayChartMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        RefreshXRayView();
    }

    private void RefreshXRayView()
    {
        XRayChannelPills.Children.Clear();
        foreach (var ch in Layout.Channels.Where(c => S.Measurements.ContainsKey(c.Id)))
        {
            bool act = string.Equals(S.SelectedChannelView, ch.Id, StringComparison.OrdinalIgnoreCase);
            var b = new Button { Content = ch.ShortTag, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(3, 0, 0, 0), MinHeight = 23, FontSize = 11, BorderBrush = act ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(42, 62, 88)) };
            string cid = ch.Id;
            b.Click += (_, _) => { S.SelectedChannelView = cid; RefreshXRayView(); };
            XRayChannelPills.Children.Add(b);
        }

        string activeCh = S.Measurements.ContainsKey(S.SelectedChannelView) ? S.SelectedChannelView
            : S.Measurements.Keys.FirstOrDefault() ?? "FL";
        S.Measurements.TryGetValue(activeCh, out var curM);
        S.BaselineMeasurements.TryGetValue(activeCh, out var baseM);

        bool showMap = XRayMapRadio.IsChecked == true;
        bool showFr = XRayFrRadio.IsChecked == true;
        RefreshReadingPicker(showFr);
        bool subRetest = XRayBassRadio.IsChecked == true && activeCh == _subCheck?.ChannelId;
        if (subRetest) curM = _subCheck;
        if (baseM?.CaptureSetup != curM?.CaptureSetup) baseM = null;
        XRayRoomDiagram.Visibility = showMap ? Visibility.Visible : Visibility.Collapsed;
        SpeakerChart.Visibility = showFr ? Visibility.Visible : Visibility.Collapsed;
        bool guide = XRayGuideRadio.IsChecked == true;
        GuidePanel.Visibility = guide ? Visibility.Visible : Visibility.Collapsed;
        ChartFooter.Visibility = XRayChannelPills.Visibility = guide ? Visibility.Collapsed : Visibility.Visible;
        DecayChart.Visibility = (!guide && !showMap && !showFr) ? Visibility.Visible : Visibility.Collapsed;
        if (guide && !_busy && TabXRayRadio.IsChecked == true) ShowPreview();

        var allRefs = S.Measurements.Values
            .Where(m => m.TimeDomain != null && (m.ChannelId == activeCh || activeCh == "ALL"))
            .SelectMany(m => m.TimeDomain!.EarlyReflections)
            .OrderByDescending(r => r.LevelDb).Take(6).ToList();

        XRayRoomDiagram.ShowXRayEllipses = true;
        XRayRoomDiagram.XRayReflections = allRefs;
        XRayRoomDiagram.HighlightedReflection = _selectedReflection;
        XRayRoomDiagram.ReflectionGroupFilter = _refGroupFilter;
        XRayRoomDiagram.ShowWallClearances = false;
        XRayRoomDiagram.ShowReflections = true;
        XRayRoomDiagram.UpdateDiagram(Layout, S.Room);

        if (XRayEtcRadio.IsChecked == true)
            DecayChart.SetData(AcousticChartMode.EtcCurve, curM?.TimeDomain, baseM?.TimeDomain);
        else if (XRayRt60Radio.IsChecked == true)
            DecayChart.SetData(AcousticChartMode.BandDecayRt60, curM?.TimeDomain, baseM?.TimeDomain);
        else if (XRayBassRadio.IsChecked == true)
            DecayChart.SetData(AcousticChartMode.LowWaterfall, curM?.TimeDomain, baseM?.TimeDomain);
        else if (showFr)
        {
            var series = new List<ChartSeries>();
            int idx = 0;
            var readings = MultiResult && ReadingCombo.SelectedIndex > 0
                ? S.PointReadings[ReadingCombo.SelectedIndex-1].Channels : S.Measurements;
            foreach (var kv in readings)
            {
                series.Add(new ChartSeries { Label = kv.Key, Points = kv.Value.SmoothCalibrated, Color = ChannelColors[idx % ChannelColors.Length], Thickness = 1.9 });
                idx++;
            }
            if (baseM != null && baseM.SmoothCalibrated.Count > 0)
                series.Add(new ChartSeries { Label = $"主听位基准({activeCh})", Points = baseM.SmoothCalibrated, Color = Color.FromRgb(244, 199, 89), Dashed = true, Thickness = 1.4 });
            SpeakerChart.SetData(series);
        }

        TimeDomainHeadlineText.Text = curM?.TimeDomain != null
            ? $"[{curM.ChannelId}] {curM.TimeDomain.SummaryVerdict}"
            : "扫频后可查看主听位早期反射、衰减与清晰度估计。";
        if (MultiResult)
            TimeDomainHeadlineText.Text = showFr
                ? $"{ReadingCombo.SelectedItem} · {(baseM == null ? "" : "虚线为主听位基准，")}回声及混响仅分析主听位。"
                : (subRetest ? "本次主听位低音复测 · " : "主听位 · ") + TimeDomainHeadlineText.Text;
        // 只在同一组、同一点且双方均有参考时才显示相对差。低音炮主峰受分频器影响，不能解释为距离。
        if (curM != null)
        {
            if (string.IsNullOrEmpty(curM.CaptureSetup))
                TimeDomainHeadlineText.Text = "旧版结果（未核验尾音与噪声），建议重新测量。";
            else if (curM.ChannelId == "LFE" && S.Room.WiringMode is SpeakerWiringMode.StereoDacPhysical21 or SpeakerWiringMode.VirtualNoCenterNoSub)
                TimeDomainHeadlineText.Text = "左右合成低频 · " + TimeDomainHeadlineText.Text;
            var timing = curM.HasTimingReference && S.Measurements.TryGetValue("FL", out var left) && left.HasTimingReference &&
                curM.PointCaptureId != Guid.Empty && curM.PointCaptureId == left.PointCaptureId && !subRetest
                ? $"主听位相对 FL 主峰约 {curM.AcousticDelayMs - left.AcousticDelayMs:+0.0;-0.0;0.0} ms（未校正时钟漂移，含分频影响）"
                : "没有同组左前定位参考，无法比较到达差";
            var bands = curM.TimeDomain?.BandDecays.Select(b =>
                $"{b.CenterHz:0} Hz · EDT {Seconds(b.EdtSec)} · T20 {Seconds(b.T20Sec)} · T30 {Seconds(b.T30Sec)} · {b.Note}");
            static string Seconds(double sec) => sec > 0 ? $"{sec:0.000}s" : "—";
            var detail = TimeDomainHeadlineText.Text + "\n" + timing + "\n" + curM.CalibrationNote +
                "\n时域以主峰为零点。低频反映测点的局部衰减。缺项表示信噪比、尾长或拟合不足。" +
                "\n" + string.Join("\n", bands ?? []);
            TimeDomainHeadlineText.ToolTip = DecayChart.ToolTip = detail;
        }
        else TimeDomainHeadlineText.ToolTip = DecayChart.ToolTip = null;
        TimeDomainHeadlineText.Foreground = (Brush)FindResource("TextSecondary");

        ReflectionsListPanel.Children.Clear();
        if (allRefs.Count == 0)
            ReflectionsListPanel.Children.Add(new TextBlock { Text = "暂无早期强反射数据（完成扫频后自动生成）。", FontSize = 11, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap });
        else
        {
            foreach (var r in allRefs)
            {
                bool isSel = _selectedReflection != null && Math.Abs(_selectedReflection.TimeMs - r.TimeMs) < 0.05 && _selectedReflection.ChannelId == r.ChannelId;
                Color col = r.Severity == "Critical" ? Color.FromRgb(255, 118, 130) : r.Severity == "Warning" ? Color.FromRgb(244, 199, 89) : Color.FromRgb(55, 214, 230);
                var btn = new Button
                {
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 0, 0, 5),
                    Background = new SolidColorBrush(isSel ? Color.FromRgb(24, 52, 74) : Color.FromRgb(16, 28, 44)),
                    BorderBrush = new SolidColorBrush(isSel ? col : Color.FromRgb(40, 58, 82)),
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{r.ChannelId} · +{r.TimeMs:0.0} ms · 估计声程差 {r.PathDiffM:0.00} m · {r.LevelDb:0.0} dB", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(col) },
                            new TextBlock { Text = $"疑似反射位置：{r.LikelySource}", FontSize = 10.5, Foreground = (Brush)FindResource("TextSecondary") }
                        }
                    }
                };
                var capR = r;
                btn.Click += (_, _) => { _selectedReflection = capR; XRayMapRadio.IsChecked = true; RefreshXRayView(); };
                ReflectionsListPanel.Children.Add(btn);
            }
        }

        BaselineStatusText.Text = S.BaselineMeasurements.Count > 0
            ? $"基准：{S.BaselineLabel}（{string.Join(", ", S.BaselineMeasurements.Keys)}）"
            : "基准：尚未保存";
        VerdictDetailsPanel.Children.Clear();
        if (S.LastTreatmentComparison != null)
        {
            var rep = S.LastTreatmentComparison;
            VerdictHeadlineText.Text = rep.VerdictHeadline;
            VerdictHeadlineText.Foreground = rep.VerdictKind switch
            {
                "Good" => (Brush)FindResource("GreenBrush"),
                "Warning" or "Bad" => (Brush)FindResource("RedBrush"),
                "Partial" => (Brush)FindResource("GoldBrush"),
                _ => (Brush)FindResource("TextSecondary")
            };
            foreach (var d in rep.Details)
                VerdictDetailsPanel.Children.Add(new TextBlock { Text = d, FontSize = 11, Foreground = (Brush)FindResource("TextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        }
        else VerdictHeadlineText.Text = "";
    }

    private int SelectedCountdownSec() =>
        CountdownCombo.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int s) ? s : 5;

    private async void AutoMeasureAll_Click(object sender, RoutedEventArgs e) => await ScanAsync(ScanKind.Full);
    private async void QuickSubRetestButton_Click(object sender, RoutedEventArgs e) => await ScanAsync(ScanKind.Sub);
    private void StopMeasure_Click(object sender, RoutedEventArgs e) => _runCts?.Cancel();

    private void SaveBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (S.Measurements.Count == 0) { SpeakerStatusText.Text = "请先完成一次扫描再设为基准。"; return; }
        S.BaselineMeasurements = ReferenceChannels.ToDictionary(k => k.Key, k => k.Value, StringComparer.OrdinalIgnoreCase);
        S.BaselineLabel = $"主听位基准 ({DateTime.Now:MM-dd HH:mm})";
        S.LastTreatmentComparison = null;
        _session.SaveSpeakerSession();
        RefreshXRayView();
        SpeakerStatusText.Text = "已存为改造前基准！";
    }

    private async void CompareTreatment_Click(object sender, RoutedEventArgs e) => await ScanAsync(ScanKind.Treatment);

    private void AddCoffeeTable_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "茶几", Kind = ObstacleKind.CoffeeTable, CenterX = S.Room.RoomWidthM * 0.5, CenterY = Math.Max(0.8, S.Room.ListenerFromFrontM - 0.85), WidthM = 1.15, DepthM = 0.65, HeightM = 0.45 });
    private void AddRack_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "器材架", Kind = ObstacleKind.EquipmentRack, CenterX = S.Room.RoomWidthM * 0.5, CenterY = 0.52, WidthM = 1.20, DepthM = 0.48, HeightM = 0.72 });
    private void AddDesk_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "书桌", Kind = ObstacleKind.Desk, CenterX = S.Room.RoomWidthM * 0.5, CenterY = Math.Max(0.8, S.Room.ListenerFromFrontM - 0.65), WidthM = 1.45, DepthM = 0.75, HeightM = 0.75 });
    private void AddBookshelf_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "书架", Kind = ObstacleKind.Bookshelf, CenterX = 0.18, CenterY = S.Room.RoomLengthM * 0.5, WidthM = 0.36, DepthM = 1.60, HeightM = 1.85 });
    private void AddCabinet_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "柜子", Kind = ObstacleKind.SideCabinet, CenterX = S.Room.RoomWidthM - 0.22, CenterY = S.Room.RoomLengthM * 0.5, WidthM = 0.44, DepthM = 1.40, HeightM = 1.60 });
    private void AddChair_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "椅子", Kind = ObstacleKind.Chair, CenterX = Math.Min(S.Room.RoomWidthM - 0.5, S.Room.RoomWidthM * 0.5 + 1.05), CenterY = S.Room.ListenerFromFrontM, WidthM = 0.62, DepthM = 0.62, HeightM = 0.88 });

    private void AddObstacle(RoomObstacle obs)
    {
        RoomGeometryEngine.ClampObstacleInside(obs, S.Room);
        S.Room.Obstacles.Add(obs);
        RefreshObstaclesList();
        RefreshPlacementVisuals();
        RefreshXRayView();
        _session.SaveSpeakerSession();
    }

    private void RefreshObstaclesList()
    {
        ObstaclesListPanel.Children.Clear();
        foreach (var obs in S.Room.Obstacles)
        {
            var card = new Border { Background = new SolidColorBrush(Color.FromRgb(14, 26, 42)), BorderBrush = new SolidColorBrush(Color.FromRgb(30, 48, 72)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 4, 6, 4), Margin = new Thickness(0, 0, 0, 4) };
            var sp = new StackPanel();
            var top = new DockPanel();
            var del = new Button { Content = "✕", Style = (Style)FindResource("SmallButton"), MinHeight = 20, Padding = new Thickness(5, 0, 5, 0), FontSize = 10.5 };
            DockPanel.SetDock(del, Dock.Right);
            var cap = obs;
            del.Click += (_, _) => { S.Room.Obstacles.Remove(cap); RefreshObstaclesList(); RefreshPlacementVisuals(); RefreshXRayView(); _session.SaveSpeakerSession(); };
            top.Children.Add(del);
            top.Children.Add(new TextBlock { Text = obs.Name, FontSize = 11.2, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(top);

            var dims = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
            TextBox MakeDimBox(string lbl, double valCm, Action<double> apply)
            {
                var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                cell.Children.Add(new TextBlock { Text = lbl, FontSize = 10, Foreground = (Brush)FindResource("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 3, 0) });
                var tb = new TextBox { Text = Math.Round(valCm).ToString("0", Inv), Width = 46, Height = 23, FontSize = 11, Padding = new Thickness(4, 1, 4, 1) };
                tb.LostFocus += (_, _) =>
                {
                    if (double.TryParse(tb.Text.Trim(), NumberStyles.Float, Inv, out double cm) && cm > 10)
                    {
                        apply(cm / 100.0);
                        RoomGeometryEngine.ClampObstacleInside(cap, S.Room);
                        tb.Text = Math.Round(lbl == "宽" ? cap.WidthM * 100 : lbl == "深" ? cap.DepthM * 100 : cap.HeightM * 100).ToString("0", Inv);
                        RefreshPlacementVisuals();
                        RefreshXRayView();
                        _session.SaveSpeakerSession();
                    }
                };
                cell.Children.Add(tb);
                dims.Children.Add(cell);
                return tb;
            }
            MakeDimBox("宽", obs.WidthM * 100, v => cap.WidthM = v);
            MakeDimBox("深", obs.DepthM * 100, v => cap.DepthM = v);
            MakeDimBox("高", obs.HeightM * 100, v => cap.HeightM = v);
            sp.Children.Add(dims);
            card.Child = sp;
            ObstaclesListPanel.Children.Add(card);
        }
    }

    // ==================== TAB 3：听感滑杆 & 5秒快扫 ====================
    private void BuildToneGroupTabs()
    {
        ToneGroupTabsPanel.Children.Clear();
        _toneGroupButtons.Clear();
        foreach (var g in ToneSliderLibrary.All.Select(s => s.Group).Distinct())
        {
            var btn = new Button { Content = g, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 4, 4), FontSize = 11.5, MinHeight = 25 };
            string grp = g;
            btn.Click += (_, _) => { S.ActiveToneGroup = grp; RefreshToneTab(); };
            _toneGroupButtons[g] = btn;
            ToneGroupTabsPanel.Children.Add(btn);
        }
    }

    private void RefreshToneTab()
    {
        foreach (var kv in _toneGroupButtons)
        {
            bool act = kv.Key == S.ActiveToneGroup;
            kv.Value.BorderBrush = act ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(45, 65, 90));
            kv.Value.Background = act ? new SolidColorBrush(Color.FromRgb(18, 56, 74)) : new SolidColorBrush(Color.FromRgb(18, 32, 50));
            kv.Value.Foreground = act ? Brushes.White : (Brush)FindResource("TextSecondary");
        }
        ToneSlidersPanel.Children.Clear();
        foreach (var sl in ToneSliderLibrary.All.Where(s => s.Group == S.ActiveToneGroup))
        {
            double curVal = S.ToneSliderGains.TryGetValue(sl.Id, out var cv) ? cv : 0;
            var card = new Border { Background = new SolidColorBrush(Color.FromRgb(17, 30, 48)), BorderBrush = new SolidColorBrush(Color.FromRgb(32, 50, 76)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 6) };
            var sp = new StackPanel();
            var head = new DockPanel();
            var valTxt = new TextBlock { Text = $"{curVal:+0.0;-0.0;0.0} dB", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentBrush") };
            DockPanel.SetDock(valTxt, Dock.Right);
            head.Children.Add(valTxt);
            head.Children.Add(new TextBlock { Text = $"{sl.Instrument} · {sl.Name}", FontSize = 12, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(head);
            if (!string.IsNullOrEmpty(sl.RangeLabel))
                sp.Children.Add(new TextBlock { Text = sl.RangeLabel, FontSize = 10, Foreground = (Brush)FindResource("TextMuted") });
            var bar = new Slider { Minimum = sl.MinDb, Maximum = sl.MaxDb, Value = curVal, TickFrequency = 0.5, IsSnapToTickEnabled = true, Margin = new Thickness(0, 4, 0, 0) };
            var captured = sl;
            bool startingDrag = true;
            bar.PreviewMouseLeftButtonDown += (_, _) => startingDrag = true;
            bar.ValueChanged += (_, _) =>
            {
                if (_busy) return;
                if (startingDrag || !bar.IsMouseCaptureWithin) RememberRoomEdit();
                startingDrag = false;
                S.ToneSliderGains[captured.Id] = Math.Round(bar.Value, 1);
                valTxt.Text = $"{bar.Value:+0.0;-0.0;0.0} dB";
                SaveCurrentIntoActiveAbcdSlot();
                UpdateTonePreviewChart();
                _session.ScheduleSave(true);
            };
            sp.Children.Add(bar);
            card.Child = sp;
            ToneSlidersPanel.Children.Add(card);
        }
        UpdateTonePreviewChart();
        if (S.LastDailyDelta != null) RenderDailyDelta(S.LastDailyDelta);
    }

    private void UpdateTonePreviewChart()
    {
        var flat = FrequencyCurve.CreateLogGrid(120, 20, 20000).Select(f => new CurvePoint(f, 0)).ToList();
        var curve = ToneSliderLibrary.Apply(flat, S.ToneSliderGains);
        var list = new List<ChartSeries>
        {
            new() { Label = "主观听感偏移", Points = curve, Color = Color.FromRgb(55, 214, 230), Thickness = 2.2 },
            new() { Label = "零基准", Points = new[] { new CurvePoint(20, 0), new CurvePoint(20000, 0) }, Color = Color.FromRgb(100, 125, 155), Dashed = true, Thickness = 1.0 }
        };
        if (S.LastDailyDelta != null && S.LastDailyDelta.ResidualCurve.Count > 0)
            list.Add(new ChartSeries { Label = "今日房间变化", Points = S.LastDailyDelta.ResidualCurve, Color = Color.FromRgb(244, 199, 89), Dashed = true, Thickness = 1.6 });
        var target = RoomTargetLibrary.All.FirstOrDefault(t => t.Id == S.TargetId);
        RoomTargetButton.Content = target?.Name ?? (S.TargetId == "" ? "无 · 选择目标曲线 ▾" : "曲线不可用 ▾");
        if (target != null) list.Add(new ChartSeries { Label = target.Name, Points = target.Points, Color = Colors.Gold, Thickness = 1.5 });
        TonePreviewChart.SetData(list);
        ToneSummaryText.Text = "当前：" + ToneSliderLibrary.Describe(S.ToneSliderGains);
    }

    private void ResetToneSliders_Click(object sender, RoutedEventArgs e)
    {
        RememberRoomEdit();
        S.ToneSliderGains.Clear();
        SaveCurrentIntoActiveAbcdSlot();
        RefreshToneTab();
        _session.SaveSpeakerSession();
    }

    private async void QuickDailyScan_Click(object sender, RoutedEventArgs e) => await ScanAsync(ScanKind.Daily);

    private void RenderDailyDelta(DailyRoomDeltaReport delta)
    {
        DailyDeltaHeadlineText.Text = delta.Headline + (delta.NeedsRefresh && MultiResult ? "请全组复测后再调音。" : "");
        DailyDeltaHeadlineText.Foreground = delta.NeedsRefresh ? (Brush)FindResource("GoldBrush") : (Brush)FindResource("GreenBrush");
        DailyDeltaCausesPanel.Children.Clear();
        foreach (var c in delta.PossibleCauses)
            DailyDeltaCausesPanel.Children.Add(new TextBlock { Text = "• " + c, FontSize = 11, Foreground = (Brush)FindResource("TextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        ApplyDailyTrimBtn.Visibility = delta.NeedsRefresh && !MultiResult ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyDailyTrim_Click(object sender, RoutedEventArgs e)
    {
        if (S.TargetId == "") { SpeakerStatusText.Text = "请先选择目标曲线。"; return; }
        RefitAllMeasuredChannels();
        SaveCurrentIntoActiveAbcdSlot();
        _session.SaveSpeakerSession();
        SyncVirtualCardButton_Click(sender, e);
        DailyDeltaHeadlineText.Text = "✓ 已按今日房间变化刷新均衡并同步至 RLA 虚拟声卡！";
        DailyDeltaHeadlineText.Foreground = (Brush)FindResource("GreenBrush");
    }

    private void SaveSceneSnapshot_Click(object sender, RoutedEventArgs e)
    {
        string name = SceneNameBox.Text.Trim();
        if (string.IsNullOrEmpty(name)) name = $"场景 {S.SceneSnapshots.Count + 1}";
        S.SceneSnapshots.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        S.SceneSnapshots.Add(new RoomSceneSnapshot
        {
            Name = name,
            ChannelEqs = S.ChannelEqs.ToDictionary(k => k.Key, k => k.Value.Select(b => new EqBand { Type = b.Type, Enabled = b.Enabled, Frequency = b.Frequency, GainDb = b.GainDb, Q = b.Q }).ToList(), StringComparer.OrdinalIgnoreCase),
            TargetId = S.TargetId,
            ToneSliderGains = new Dictionary<string, double>(S.ToneSliderGains)
        });
        RefreshSceneSnapshots();
        _session.SaveSpeakerSession();
        SpeakerStatusText.Text = $"已保存场景「{name}」";
    }

    private void RefreshSceneSnapshots()
    {
        SceneSnapshotsPanel.Children.Clear();
        foreach (var snap in S.SceneSnapshots)
        {
            var b = new Button { Content = snap.Name, Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 5, 5), FontSize = 11.5, MinHeight = 26 };
            var cap = snap;
            b.Click += (_, _) =>
            {
                S.ChannelEqs = cap.ChannelEqs.ToDictionary(k => k.Key, k => k.Value.ToList(), StringComparer.OrdinalIgnoreCase);
                S.ToneSliderGains = new Dictionary<string, double>(cap.ToneSliderGains);
                S.TargetId = cap.TargetId;
                SaveCurrentIntoActiveAbcdSlot();
                RefreshToneTab();
                SyncVirtualCardButton_Click(b, new RoutedEventArgs());
                SpeakerStatusText.Text = $"已秒切场景「{cap.Name}」";
            };
            SceneSnapshotsPanel.Children.Add(b);
        }
    }

    // ==================== 拟合、虚拟声卡同步与 APO/RLP 导出 ====================
    private void RefitAllMeasuredChannels()
    {
        var target = RoomTargetLibrary.All.FirstOrDefault(t => t.Id == S.TargetId);
        if (target == null) { if (S.TargetId == "") S.ChannelEqs.Clear(); return; }
        var effectiveTarget = target.Points.ToList();
        double sch = RoomAcoustics.EstimateSchroederHz(S.Room);
        S.ChannelEqs.Clear();
        foreach (var kv in S.Measurements)
        {
            if (kv.Value.SmoothCalibrated.Count < 10) continue;
            bool isSub = string.Equals(kv.Key, "LFE", StringComparison.OrdinalIgnoreCase);
            var res = RoomEqOptimizer.FitRoomChannel(kv.Value.SmoothCalibrated, effectiveTarget, schroederHz: sch, maxBands: isSub ? 10 : 16, fMin: 22, fMax: isSub ? 200 : 12000);
            S.ChannelEqs[kv.Key] = res.Bands;
        }
    }

    private (List<EqBand> Fl, List<EqBand> Fr, double Preamp) BuildEffectiveStereoEq() =>
        BuildEffectiveStereoEq(S, out _);

    internal static (List<EqBand> Fl, List<EqBand> Fr, double Preamp) BuildEffectiveStereoEq(
        SpeakerSessionData speaker, out int omittedToneBands)
    {
        // 与 SyncSpeakerAudio 保持一致，使用当前编辑中的参数，不读已保存槽位。
        bool hasFl = speaker.ChannelEqs.TryGetValue("FL", out var eqFl) && eqFl.Count > 0;
        var fl = hasFl ? eqFl!.ToList() : new List<EqBand>();
        var fr = hasFl && speaker.ChannelEqs.TryGetValue("FR", out var eqFr) && eqFr.Count > 0
            ? eqFr.ToList() : fl.ToList();
        int limit = hasFl ? 12 : 16;
        var tone = ToneSliderLibrary.ToDirectEqBands(speaker.ToneSliderGains, int.MaxValue);
        omittedToneBands = Math.Max(0, tone.Count - limit);
        fl.AddRange(tone.Take(limit));
        fr.AddRange(tone.Take(limit));
        double pre = fl.Count > 0 ? Math.Min(EqMath.ComputeSafePreampDb(fl, 48000), EqMath.ComputeSafePreampDb(fr, 48000)) : 0;
        return (fl, fr, pre);
    }

    private void SyncVirtualCardButton_Click(object sender, RoutedEventArgs e)
    {
        var (fl, fr, pre) = BuildEffectiveStereoEq();

        _session.LoadSpeakerAbcdSlotToBridge(S.ActiveAbcdIndex);
        SpeakerStatusText.Text = "已同步至 RLA 虚拟声卡！";
        SpeakerStatusText.Foreground = (Brush)FindResource("GreenBrush");
    }

    private void ExportRlpFile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var owner = Window.GetWindow(this);
        if (S.ChannelEqs.TryGetValue("FR", out var right) && right.Count > 0 &&
            (!S.ChannelEqs.TryGetValue("FL", out var left) || left.Count == 0))
        {
            RlaDialog.ShowWarning(owner, "无法导出", "当前只有前右声道校正，试听方案未使用该校正。请先补测前左声道。");
            return;
        }
        var (fl, fr, pre) = BuildEffectiveStereoEq(S, out int omitted);
        if (omitted > 0 && !RlaDialog.Confirm(owner, "确认导出当前试听效果",
            $"当前试听的 EQ 未使用其中 {omitted} 段听感调节。要按实际试听效果导出吗？", "按试听效果导出")) return;
        RlpExport.ShowSpeaker(owner, S, fl, fr, pre);
    }

    private void ExportRlpButton_Click(object sender, RoutedEventArgs e)
    {
        var (fl, fr, pre) = BuildEffectiveStereoEq();
        if (fl.Count == 0) { SpeakerStatusText.Text = "请先扫描房间或调整听感滑杆后再写入 RLP。"; return; }
        _session.LoadSpeakerAbcdSlotToBridge(S.ActiveAbcdIndex);
        var dlg = new RlpImportWindow(_session) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        if (dlg.Imported)
            SpeakerStatusText.Text = $"已写入 RLP 槽位 {dlg.ImportedSlotId.PadLeft(2, '0')}「{dlg.ImportedName}」";
    }

    private void ExportApoButton_Click(object sender, RoutedEventArgs e)
    {
        var (fl, fr, _) = BuildEffectiveStereoEq();
        if (fl.Count == 0) { SpeakerStatusText.Text = "尚无可导出的 EQ。"; return; }
        var dlg = new SaveFileDialog { Title = "导出 Equalizer APO 多声道配置", Filter = "Equalizer APO 配置 (*.txt)|*.txt", FileName = ProjectFileDialogs.SafeName(S.ProjectName) + $"_{Layout.Id}_APO.txt" };
        if (dlg.ShowDialog() != true) return;
        var delays = RoomAcoustics.ComputeDelays(Layout, S.Room).ToDictionary(d => d.ChannelId, StringComparer.OrdinalIgnoreCase);
        var roEqs = S.ChannelEqs.ToDictionary(k => k.Key, k => (IReadOnlyList<EqBand>)k.Value, StringComparer.OrdinalIgnoreCase);
        roEqs["FL"] = fl; roEqs["FR"] = fr;
        File.WriteAllText(dlg.FileName, MultiChannelApoExporter.BuildConfig(S.Room, Layout, roEqs, delays, S.ProjectName), new UTF8Encoding(true));
        SpeakerStatusText.Text = "已导出 APO（含几何估算延时）：" + Path.GetFileName(dlg.FileName);
        SpeakerStatusText.Foreground = (Brush)FindResource("GreenBrush");
    }

    private void ExportAvrGuideButton_Click(object sender, RoutedEventArgs e)
    {
        var delays = RoomAcoustics.ComputeDelays(Layout, S.Room);
        var sb = new StringBuilder();
        sb.AppendLine("按摆位或默认距离、声速 343 m/s 估算。未计入设备与分频器延迟。");
        sb.AppendLine($"布局：{Layout.Label} · 朝向：{S.Room.DescribeToeIn()} · 估算 Schroeder ~{RoomAcoustics.EstimateSchroederHz(S.Room):0} Hz\n");
        foreach (var d in delays)
            sb.AppendLine($"• {d.ChannelId} ({d.Name})：距离 {d.DistanceM:0.00} m → 延时 {d.DelayMs:0.00} ms");
        RlaDialog.ShowInfo(Window.GetWindow(this), "功放几何延时估计", sb.ToString());
    }
}
