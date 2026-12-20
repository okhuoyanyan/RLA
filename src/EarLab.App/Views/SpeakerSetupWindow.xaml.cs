using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EarLab.App.Audio;
using EarLab.App.Controls;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

public partial class SpeakerSetupWindow : Window
{
    private readonly AudioService _audio;
    private readonly SpeakerMeasurementService _measService;
    private readonly List<AudioDeviceInfo> _renderDevices;
    private readonly RoomConfig _workingRoom;
    private string _selectedOutputId;
    private SpeakerLayoutSpec _layout;
    private readonly Dictionary<string, TextBox> _distanceBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _layoutButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _shapeButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _testButtons = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _testCts;
    private bool _syncing;
    private bool _uiReady;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public RoomConfig ResultRoom => _workingRoom;
    public string ResultOutputId => _selectedOutputId;
    public bool Confirmed { get; private set; }

    public SpeakerSetupWindow(AudioService audio, List<AudioDeviceInfo> renderDevices, RoomConfig currentRoom, string outputDeviceId)
    {
        _audio = audio;
        _measService = new SpeakerMeasurementService(audio);
        _renderDevices = renderDevices;
        _workingRoom = new RoomConfig
        {
            LayoutId = currentRoom.LayoutId,
            WiringMode = currentRoom.WiringMode,
            SoundcardChannels = currentRoom.SoundcardChannels,
            RoomShapeId = currentRoom.RoomShapeId,
            RoomLengthM = currentRoom.RoomLengthM,
            RoomWidthM = currentRoom.RoomWidthM,
            RoomHeightM = currentRoom.RoomHeightM,
            ListenerFromFrontM = currentRoom.ListenerFromFrontM,
            ListenerOffsetX = currentRoom.ListenerOffsetX,
            ListenerEarHeightM = currentRoom.ListenerEarHeightM,
            CrossoverHz = currentRoom.CrossoverHz,
            InvertSubPolarity = currentRoom.InvertSubPolarity,
            FormFactor = currentRoom.FormFactor,
            SpeakerWidthCm = currentRoom.SpeakerWidthCm,
            SpeakerHeightCm = currentRoom.SpeakerHeightCm,
            SpeakerDepthCm = currentRoom.SpeakerDepthCm,
            StandOrDeskHeightCm = currentRoom.StandOrDeskHeightCm,
            PortLocation = currentRoom.PortLocation,
            PortDiameterCm = currentRoom.PortDiameterCm,
            TweeterHeightM = currentRoom.TweeterHeightM,
            Polygon = currentRoom.Polygon.Select(v => new RoomVertex(v.X, v.Y)).ToList(),
            Obstacles = currentRoom.Obstacles.Select(o => new RoomObstacle
            {
                Id = o.Id, Name = o.Name, Kind = o.Kind,
                CenterX = o.CenterX, CenterY = o.CenterY,
                WidthM = o.WidthM, DepthM = o.DepthM, HeightM = o.HeightM, BaseElevationM = o.BaseElevationM
            }).ToList(),
            SpeakerPositions = currentRoom.SpeakerPositions.ToDictionary(k => k.Key, k => new RoomVertex(k.Value.X, k.Value.Y), StringComparer.OrdinalIgnoreCase),
            ChannelDistancesM = new Dictionary<string, double>(currentRoom.ChannelDistancesM, StringComparer.OrdinalIgnoreCase)
        };
        _selectedOutputId = outputDeviceId;
        _layout = SpeakerLayoutLibrary.Find(_workingRoom.LayoutId);
        RoomGeometryEngine.EnsureInitialized(_workingRoom, _layout);

        InitializeComponent();
        _uiReady = true;
        Diagram.ChannelClicked += ch => _ = PlaySingleChannelTestAsync(ch);
        Diagram.GeometryChanged += OnGeometryDragged;
        Room3D.ChannelClicked += ch => _ = PlaySingleChannelTestAsync(ch);
        Room3D.GeometryChanged += OnGeometryDragged;
        Closed += (_, _) => { _testCts?.Cancel(); _testCts?.Dispose(); };

        BuildShapeButtons();
        BuildLayoutButtons();
        PopulateDevices();
        SyncInputsFromRoom();
        RefreshAll();
    }

    private void OnGeometryDragged()
    {
        SyncInputsFromRoom();
        foreach (var kv in _distanceBoxes)
            if (_workingRoom.ChannelDistancesM.TryGetValue(kv.Key, out double d))
                kv.Value.Text = d.ToString("0.00", Inv);
        UpdateDiagnosticsAndPreview();
    }

    private void BuildShapeButtons()
    {
        RoomShapePanel.Children.Clear();
        _shapeButtons.Clear();
        foreach (var (id, label) in RoomGeometryEngine.PresetShapes)
        {
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 5, 4),
                FontSize = 11.5,
                MinHeight = 25
            };
            string shapeId = id;
            btn.Click += (_, _) => ApplyPresetRoomShape(shapeId);
            _shapeButtons[id] = btn;
            RoomShapePanel.Children.Add(btn);
        }
    }

    private void ApplyPresetRoomShape(string shapeId)
    {
        _workingRoom.RoomShapeId = shapeId;
        _workingRoom.Polygon = RoomGeometryEngine.BuildPresetPolygon(shapeId, _workingRoom.RoomWidthM, _workingRoom.RoomLengthM);
        _workingRoom.SpeakerPositions.Clear();
        RoomGeometryEngine.EnsureInitialized(_workingRoom, _layout);
        SyncInputsFromRoom();
        RefreshAll();
    }

    private void BuildLayoutButtons()
    {
        LayoutPillsPanel.Children.Clear();
        _layoutButtons.Clear();
        foreach (var l in SpeakerLayoutLibrary.All)
        {
            var btn = new Button
            {
                Content = l.Id,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 5),
                FontSize = 11.5,
                MinHeight = 26,
                ToolTip = $"{l.Label}\n{l.Description}"
            };
            var captured = l;
            btn.Click += (_, _) => SelectLayout(captured);
            _layoutButtons[l.Id] = btn;
            LayoutPillsPanel.Children.Add(btn);
        }
    }

    private void PopulateDevices()
    {
        _syncing = true;
        try
        {
            var list = _renderDevices.Where(d => !EarLabSession.IsVirtualSoundCard(d)).ToList();
            if (list.Count == 0) list = _renderDevices.ToList();
            OutputDeviceCombo.ItemsSource = list;
            var hit = list.FirstOrDefault(d => d.Id == _selectedOutputId) ?? list.FirstOrDefault();
            OutputDeviceCombo.SelectedItem = hit;
            if (hit != null)
            {
                _selectedOutputId = hit.Id;
                _workingRoom.SoundcardChannels = hit.Channels;
            }
            SelectWiringCombo(_workingRoom.WiringMode);
            foreach (ComboBoxItem item in PortLocationCombo.Items)
                if (int.TryParse(item.Tag?.ToString(), out int pv) && pv == (int)_workingRoom.PortLocation)
                { PortLocationCombo.SelectedItem = item; break; }
        }
        finally { _syncing = false; }
    }

    private void SelectWiringCombo(SpeakerWiringMode mode)
    {
        foreach (ComboBoxItem item in WiringModeCombo.Items)
        {
            if (int.TryParse(item.Tag?.ToString(), out int v) && v == (int)mode)
            { WiringModeCombo.SelectedItem = item; return; }
        }
    }

    private void SelectLayout(SpeakerLayoutSpec spec)
    {
        _layout = spec;
        _workingRoom.LayoutId = spec.Id;
        int devCh = (OutputDeviceCombo.SelectedItem as AudioDeviceInfo)?.Channels ?? 2;
        _workingRoom.WiringMode = SpeakerLayoutLibrary.DefaultWiringFor(spec.Id, devCh);
        _workingRoom.SpeakerPositions.Clear();
        RoomGeometryEngine.EnsureInitialized(_workingRoom, _layout);
        _syncing = true;
        try { SelectWiringCombo(_workingRoom.WiringMode); }
        finally { _syncing = false; }
        RefreshAll();
    }

    private void SyncInputsFromRoom()
    {
        _syncing = true;
        try
        {
            LengthBox.Text = _workingRoom.RoomLengthM.ToString("0.00", Inv);
            WidthBox.Text = _workingRoom.RoomWidthM.ToString("0.00", Inv);
            HeightBox.Text = _workingRoom.RoomHeightM.ToString("0.00", Inv);
            ListenerFrontBox.Text = _workingRoom.ListenerFromFrontM.ToString("0.00", Inv);
            EarHeightBox.Text = Math.Round(_workingRoom.ListenerEarHeightM * 100.0).ToString("0", Inv);

            FormBookshelfRadio.IsChecked = _workingRoom.FormFactor == SpeakerFormFactor.BookshelfStand;
            FormFloorRadio.IsChecked = _workingRoom.FormFactor == SpeakerFormFactor.Floorstanding;
            FormDesktopRadio.IsChecked = _workingRoom.FormFactor == SpeakerFormFactor.Desktop;

            SpkWidthBox.Text = _workingRoom.SpeakerWidthCm.ToString("0", Inv);
            SpkHeightBox.Text = _workingRoom.SpeakerHeightCm.ToString("0", Inv);
            SpkDepthBox.Text = _workingRoom.SpeakerDepthCm.ToString("0", Inv);
            StandHeightBox.Text = _workingRoom.StandOrDeskHeightCm.ToString("0", Inv);

            StandHeightWrap.IsEnabled = _workingRoom.FormFactor != SpeakerFormFactor.Floorstanding;
            StandHeightLabel.Text = _workingRoom.FormFactor == SpeakerFormFactor.Desktop ? "桌面高cm" : "脚架cm";
        }
        finally { _syncing = false; }
    }

    private void RefreshAll()
    {
        foreach (var kv in _shapeButtons)
        {
            bool active = string.Equals(kv.Key, _workingRoom.RoomShapeId, StringComparison.OrdinalIgnoreCase);
            kv.Value.BorderBrush = active ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(45, 65, 90));
            kv.Value.Background = active ? new SolidColorBrush(Color.FromRgb(18, 56, 74)) : new SolidColorBrush(Color.FromRgb(18, 32, 50));
            kv.Value.Foreground = active ? Brushes.White : (Brush)FindResource("TextSecondary");
        }
        foreach (var kv in _layoutButtons)
        {
            bool active = string.Equals(kv.Key, _layout.Id, StringComparison.OrdinalIgnoreCase);
            kv.Value.BorderBrush = active ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(49, 70, 95));
            kv.Value.Background = active ? new SolidColorBrush(Color.FromRgb(18, 60, 78)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
            kv.Value.Foreground = active ? Brushes.White : (Brush)FindResource("TextSecondary");
        }

        DistancesGrid.Children.Clear();
        _distanceBoxes.Clear();
        ChannelTestGrid.Children.Clear();
        _testButtons.Clear();

        foreach (var ch in _layout.Channels)
        {
            double d = _workingRoom.ChannelDistancesM.TryGetValue(ch.Id, out var dv) && dv > 0.2 ? dv : ch.DefaultDistanceM;
            _workingRoom.ChannelDistancesM[ch.Id] = d;

            var cell = new StackPanel { Margin = new Thickness(0, 0, 6, 4) };
            cell.Children.Add(new TextBlock { Text = $"{ch.ShortTag} {ShortName(ch.Name)}", FontSize = 10, Foreground = (Brush)FindResource("TextMuted") });
            var box = new TextBox { Text = d.ToString("0.00", Inv), FontSize = 11.5, Padding = new Thickness(6, 1, 6, 1), MinHeight = 25, Height = 25 };
            var cid = ch.Id;
            box.LostFocus += (_, _) => { CommitDistancesAndScale(); UpdateDiagnosticsAndPreview(); Diagram.UpdateDiagram(_layout, _workingRoom); };
            cell.Children.Add(box);
            _distanceBoxes[cid] = box;
            DistancesGrid.Children.Add(cell);

            var testBtn = new Button
            {
                Content = $"🔊 {ch.ShortTag}",
                Height = 28,
                Margin = new Thickness(0, 0, 5, 4),
                Padding = new Thickness(6, 1, 6, 1),
                FontSize = 11.5,
                ToolTip = $"点击通过「{ch.Name}」播测试音"
            };
            var captured = ch;
            testBtn.Click += async (_, _) => await PlaySingleChannelTestAsync(captured);
            _testButtons[ch.Id] = testBtn;
            ChannelTestGrid.Children.Add(testBtn);
        }

        RefreshObstaclesList();
        Diagram.UpdateDiagram(_layout, _workingRoom);
        UpdateDiagnosticsAndPreview();
    }

    private void RefreshObstaclesList()
    {
        ObstaclesListPanel.Children.Clear();
        if (_workingRoom.Obstacles.Count == 0)
        {
            ObstaclesListPanel.Children.Add(new TextBlock
            {
                Text = "未添加障碍物；可点右上「+茶几 / +器材架 / +电脑桌」并在图中拖动检测是否挡住声音。",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMuted"),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var obs in _workingRoom.Obstacles)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

            row.Children.Add(new TextBlock
            {
                Text = $"{obs.Name} ({obs.WidthM * 100:0}×{obs.DepthM * 100:0}cm)",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var hBox = new TextBox
            {
                Text = Math.Round(obs.HeightM * 100).ToString("0", Inv),
                FontSize = 11.5,
                Padding = new Thickness(5, 1, 5, 1),
                MinHeight = 24,
                Height = 24,
                Margin = new Thickness(4, 0, 4, 0),
                ToolTip = "障碍物高度 (cm)"
            };
            var capturedObs = obs;
            hBox.LostFocus += (_, _) =>
            {
                if (double.TryParse(hBox.Text, NumberStyles.Float, Inv, out double hcm))
                {
                    capturedObs.HeightM = Math.Clamp(hcm / 100.0, 0.15, _workingRoom.RoomHeightM - 0.1);
                    Diagram.UpdateDiagram(_layout, _workingRoom);
                    UpdateDiagnosticsAndPreview();
                }
            };
            Grid.SetColumn(hBox, 1);
            row.Children.Add(hBox);

            var del = new Button { Content = "✕", Style = (Style)FindResource("SmallButton"), MinHeight = 24, Height = 24, Padding = new Thickness(2, 0, 2, 0) };
            del.Click += (_, _) =>
            {
                _workingRoom.Obstacles.Remove(capturedObs);
                RefreshObstaclesList();
                Diagram.UpdateDiagram(_layout, _workingRoom);
                UpdateDiagnosticsAndPreview();
            };
            Grid.SetColumn(del, 2);
            row.Children.Add(del);
            ObstaclesListPanel.Children.Add(row);
        }
    }

    private static string ShortName(string s) => s.Length <= 4 ? s : s[..4];

    private void CommitDistancesAndScale()
    {
        double oldW = _workingRoom.RoomWidthM, oldL = _workingRoom.RoomLengthM;
        double newW = double.TryParse(WidthBox.Text, NumberStyles.Float, Inv, out double w) ? Math.Clamp(w, 2.0, 18.0) : oldW;
        double newL = double.TryParse(LengthBox.Text, NumberStyles.Float, Inv, out double l) ? Math.Clamp(l, 2.0, 18.0) : oldL;

        if ((Math.Abs(newW - oldW) > 0.01 || Math.Abs(newL - oldL) > 0.01) && oldW > 0.1 && oldL > 0.1)
        {
            double sx = newW / oldW, sy = newL / oldL;
            foreach (var v in _workingRoom.Polygon) { v.X *= sx; v.Y *= sy; }
            foreach (var sp in _workingRoom.SpeakerPositions.Values) { sp.X *= sx; sp.Y *= sy; }
            foreach (var ob in _workingRoom.Obstacles) { ob.CenterX *= sx; ob.CenterY *= sy; }
            _workingRoom.ListenerOffsetX *= sx;
            _workingRoom.RoomWidthM = newW;
            _workingRoom.RoomLengthM = newL;
        }
        if (double.TryParse(HeightBox.Text, NumberStyles.Float, Inv, out double h)) _workingRoom.RoomHeightM = Math.Clamp(h, 2.0, 6.0);
        if (double.TryParse(ListenerFrontBox.Text, NumberStyles.Float, Inv, out double lf)) _workingRoom.ListenerFromFrontM = Math.Clamp(lf, 0.7, _workingRoom.RoomLengthM - 0.35);
        if (double.TryParse(EarHeightBox.Text, NumberStyles.Float, Inv, out double eh)) _workingRoom.ListenerEarHeightM = Math.Clamp(eh / 100.0, 0.55, _workingRoom.RoomHeightM - 0.25);

        if (double.TryParse(SpkWidthBox.Text, NumberStyles.Float, Inv, out double sw)) _workingRoom.SpeakerWidthCm = Math.Clamp(sw, 10, 90);
        if (double.TryParse(SpkHeightBox.Text, NumberStyles.Float, Inv, out double sh)) _workingRoom.SpeakerHeightCm = Math.Clamp(sh, 15, 160);
        if (double.TryParse(SpkDepthBox.Text, NumberStyles.Float, Inv, out double sd)) _workingRoom.SpeakerDepthCm = Math.Clamp(sd, 10, 90);
        if (double.TryParse(StandHeightBox.Text, NumberStyles.Float, Inv, out double sth)) _workingRoom.StandOrDeskHeightCm = Math.Clamp(sth, 0, 140);

        var listener = RoomGeometryEngine.GetListenerPosition(_workingRoom);
        foreach (var kv in _distanceBoxes)
        {
            if (!double.TryParse(kv.Value.Text, NumberStyles.Float, Inv, out double dv)) continue;
            dv = Math.Clamp(dv, 0.4, 15.0);
            if (_workingRoom.SpeakerPositions.TryGetValue(kv.Key, out var sp))
            {
                double cur = Math.Sqrt((sp.X - listener.X) * (sp.X - listener.X) + (sp.Y - listener.Y) * (sp.Y - listener.Y));
                if (cur > 0.05 && Math.Abs(dv - cur) > 0.03)
                {
                    double ratio = dv / cur;
                    var moved = new RoomVertex(listener.X + (sp.X - listener.X) * ratio, listener.Y + (sp.Y - listener.Y) * ratio);
                    _workingRoom.SpeakerPositions[kv.Key] = RoomGeometryEngine.ClampInside(moved, _workingRoom.Polygon, 0.14);
                }
            }
        }
        RoomGeometryEngine.EnsureInitialized(_workingRoom, _layout);
    }

    private void UpdateDiagnosticsAndPreview()
    {
        var sim = RoomGeometryEngine.SimulatePlacement(_workingRoom, _layout);
        double sch = RoomAcoustics.EstimateSchroederHz(_workingRoom);
        var modes = RoomAcoustics.ComputeAxialModes(_workingRoom);
        var topModes = modes.Where(m => m.Order <= 2).Take(4).Select(m => $"{m.Axis}{m.FrequencyHz:0}Hz");

        SchroederText.Text = $"Schroeder ~{sch:0} Hz";
        HeightMatchBadge.Text = $"高音 {sim.EffectiveTweeterHeightM * 100:0}cm · 建议耳高 {sim.RecommendedEarHeightM * 100:0}cm";
        BounceFreqLabel.Text = $"{(_workingRoom.FormFactor == SpeakerFormFactor.Desktop ? "桌面" : "地面")}谷 ~{sim.FloorOrDeskBounceHz:0}Hz";
        ModesBarText.Text = $"驻波预判：{string.Join(" · ", topModes)}";

        ScoreBadgeText.Text = $"声学评分：{sim.OverallScore} / 100";
        Color sc = sim.OverallScore >= 82 ? Color.FromRgb(111, 227, 161) : sim.OverallScore >= 62 ? Color.FromRgb(244, 199, 89) : Color.FromRgb(255, 123, 134);
        ScoreBadgeText.Foreground = new SolidColorBrush(sc);
        ScoreBadgeBorder.BorderBrush = new SolidColorBrush(sc);

        // 更新预估 20–500 Hz 低中频响应图
        PreviewChart.SetData(new[]
        {
            new ChartSeries { Label = "预估房间响应", Points = sim.PredictedLowMidCurve, Color = Color.FromRgb(55, 214, 230), Thickness = 2.0 },
            new ChartSeries { Label = "理想平直", Points = new[] { new CurvePoint(20, 0), new CurvePoint(500, 0) }, Color = Color.FromRgb(244, 199, 89), Dashed = true, Thickness = 1.2 }
        });

        DiagnosticsPanel.Children.Clear();
        foreach (var adv in sim.Advisories)
        {
            Color col = adv.Severity switch
            {
                AdviceSeverity.Critical => Color.FromRgb(255, 123, 134),
                AdviceSeverity.Warning => Color.FromRgb(244, 199, 89),
                _ => Color.FromRgb(111, 227, 161)
            };
            string dot = adv.Severity switch { AdviceSeverity.Critical => "● 需调整", AdviceSeverity.Warning => "▲ 建议", _ => "✓ 良好" };
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 5) };
            var head = new DockPanel();
            var badge = new TextBlock { Text = $"{dot} · {adv.Category}", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(col), Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(badge, Dock.Left);
            var title = new TextBlock { Text = adv.Title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap };
            head.Children.Add(badge);
            head.Children.Add(title);
            row.Children.Add(head);
            row.Children.Add(new TextBlock { Text = adv.Detail, FontSize = 10.5, Foreground = (Brush)FindResource("TextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 1, 0, 0) });
            DiagnosticsPanel.Children.Add(row);
        }

        var refs = RoomGeometryEngine.ComputeFirstReflections(_workingRoom, _layout);
        var sb = new StringBuilder();
        foreach (var r in refs.Take(6))
        {
            string act = r.Treatment == TreatmentKind.Diffusion ? "【扩散】" : "【吸音】";
            sb.AppendLine($"· {r.SourceChannelId} → {r.WallLabel} {act}：{r.Reason}");
        }
        ReflectionsSummaryText.Text = sb.Length > 0 ? sb.ToString().TrimEnd() : "暂无";

        if (Room3D.Visibility == Visibility.Visible)
            Room3D.UpdateModel(_layout, _workingRoom);
    }

    private void AddCoffeeTable_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "茶几", Kind = ObstacleKind.CoffeeTable, CenterX = _workingRoom.RoomWidthM * 0.5, CenterY = Math.Max(0.8, _workingRoom.ListenerFromFrontM - 0.85), WidthM = 1.15, DepthM = 0.65, HeightM = 0.45 });

    private void AddRack_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "器材架", Kind = ObstacleKind.EquipmentRack, CenterX = _workingRoom.RoomWidthM * 0.5, CenterY = 0.75, WidthM = 1.10, DepthM = 0.50, HeightM = 0.82 });

    private void AddDesk_Click(object sender, RoutedEventArgs e) =>
        AddObstacle(new RoomObstacle { Name = "书桌/茶台", Kind = ObstacleKind.Desk, CenterX = _workingRoom.RoomWidthM * 0.5, CenterY = Math.Max(0.8, _workingRoom.ListenerFromFrontM - 0.65), WidthM = 1.45, DepthM = 0.75, HeightM = 0.75 });

    private void AddObstacle(RoomObstacle obs)
    {
        _workingRoom.Obstacles.Add(obs);
        RefreshObstaclesList();
        Diagram.UpdateDiagram(_layout, _workingRoom);
        UpdateDiagnosticsAndPreview();
    }

    private void FormFactor_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing || !_workingRoom.SpeakerPositions.Any()) return;
        if (FormFloorRadio.IsChecked == true)
        {
            _workingRoom.FormFactor = SpeakerFormFactor.Floorstanding;
            _workingRoom.SpeakerWidthCm = 24; _workingRoom.SpeakerHeightCm = 104; _workingRoom.SpeakerDepthCm = 35;
        }
        else if (FormDesktopRadio.IsChecked == true)
        {
            _workingRoom.FormFactor = SpeakerFormFactor.Desktop;
            _workingRoom.SpeakerWidthCm = 17; _workingRoom.SpeakerHeightCm = 27; _workingRoom.SpeakerDepthCm = 23;
            _workingRoom.StandOrDeskHeightCm = 76; _workingRoom.ListenerEarHeightM = 1.16;
        }
        else
        {
            _workingRoom.FormFactor = SpeakerFormFactor.BookshelfStand;
            _workingRoom.SpeakerWidthCm = 21; _workingRoom.SpeakerHeightCm = 36; _workingRoom.SpeakerDepthCm = 29;
            _workingRoom.StandOrDeskHeightCm = 68; _workingRoom.ListenerEarHeightM = 1.02;
        }
        SyncInputsFromRoom();
        Diagram.UpdateDiagram(_layout, _workingRoom);
        UpdateDiagnosticsAndPreview();
    }

    private void ViewSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing || Diagram == null || Room3D == null) return;
        bool is3d = View3DRadio.IsChecked == true;
        Diagram.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        Room3D.Visibility = is3d ? Visibility.Visible : Visibility.Collapsed;
        if (is3d) Room3D.UpdateModel(_layout, _workingRoom);
    }

    private void OverlayToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing || Diagram == null) return;
        Diagram.ShowReflections = ShowRefsCheck.IsChecked == true;
        Diagram.ShowWallClearances = ShowClearanceCheck.IsChecked == true;
        Diagram.InvalidateVisual();
    }

    private void OutputDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _syncing || OutputDeviceCombo.SelectedItem is not AudioDeviceInfo dev) return;
        _selectedOutputId = dev.Id;
        _workingRoom.SoundcardChannels = dev.Channels;
        _workingRoom.WiringMode = SpeakerLayoutLibrary.DefaultWiringFor(_layout.Id, dev.Channels);
        _syncing = true;
        try { SelectWiringCombo(_workingRoom.WiringMode); }
        finally { _syncing = false; }
        RefreshAll();
    }

    private void WiringModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _syncing || WiringModeCombo.SelectedItem is not ComboBoxItem ci || !int.TryParse(ci.Tag?.ToString(), out int v)) return;
        _workingRoom.WiringMode = (SpeakerWiringMode)v;
        RefreshAll();
    }

    private void PortLocationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _syncing || PortLocationCombo.SelectedItem is not ComboBoxItem ci || !int.TryParse(ci.Tag?.ToString(), out int v)) return;
        _workingRoom.PortLocation = (BassPortLocation)v;
        Diagram.InvalidateVisual();
        UpdateDiagnosticsAndPreview();
    }

    private void RoomInput_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        CommitDistancesAndScale();
        Diagram.UpdateDiagram(_layout, _workingRoom);
        UpdateDiagnosticsAndPreview();
    }

    private void CabinetInput_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _syncing) return;
        CommitDistancesAndScale();
        Diagram.UpdateDiagram(_layout, _workingRoom);
        UpdateDiagnosticsAndPreview();
    }

    private void FillDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        // 自动按黄金 38% 纵深、等边 58° 三角与充足后墙间隙重置最优位置
        _workingRoom.RoomShapeId = "rect";
        _workingRoom.RoomLengthM = 4.8;
        _workingRoom.RoomWidthM = 3.6;
        _workingRoom.RoomHeightM = 2.7;
        _workingRoom.ListenerFromFrontM = 2.95; // ~61.5% 避开 50% 驻波坑，或离前墙 2.95m
        _workingRoom.ListenerOffsetX = 0;
        _workingRoom.ListenerEarHeightM = _workingRoom.EffectiveTweeterHeightM();
        _workingRoom.Polygon = RoomGeometryEngine.BuildPresetPolygon("rect", 3.6, 4.8);
        _workingRoom.SpeakerPositions.Clear();
        RoomGeometryEngine.EnsureInitialized(_workingRoom, _layout);
        SyncInputsFromRoom();
        RefreshAll();
    }

    private async Task PlaySingleChannelTestAsync(SpeakerChannelSpec ch)
    {
        if (string.IsNullOrEmpty(_selectedOutputId))
        {
            TestToneStatusText.Text = "请先选择输出声卡。";
            return;
        }
        _testCts?.Cancel();
        _testCts?.Dispose();
        var cts = new CancellationTokenSource();
        _testCts = cts;
        HighlightTestButton(ch.Id);
        Diagram.SetActiveChannel(ch.Id);
        if (Room3D.Visibility == Visibility.Visible) Room3D.SetActiveChannel(ch.Id);
        TestToneStatusText.Text = $"正在播音：{ch.Name} ({ch.ShortTag})…";
        TestToneStatusText.Foreground = (Brush)FindResource("AccentBrush");
        try
        {
            await _measService.PlayChannelTestToneAsync(_selectedOutputId, ch, _workingRoom.WiringMode, _layout.RecommendedSoundcardChannels, 0.16, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                TestToneStatusText.Text = $"{ch.Name} ({ch.ShortTag}) 发声完成";
                TestToneStatusText.Foreground = (Brush)FindResource("GreenBrush");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            TestToneStatusText.Text = "发声失败：" + ex.Message;
            TestToneStatusText.Foreground = (Brush)FindResource("RedBrush");
        }
        finally
        {
            if (ReferenceEquals(_testCts, cts))
            {
                HighlightTestButton(null);
                Diagram.SetActiveChannel(null);
                if (Room3D.Visibility == Visibility.Visible) Room3D.SetActiveChannel(null);
            }
        }
    }

    private async void SequenceTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedOutputId)) return;
        _testCts?.Cancel();
        _testCts?.Dispose();
        var cts = new CancellationTokenSource();
        _testCts = cts;
        SequenceTestButton.IsEnabled = false;
        try
        {
            foreach (var ch in _layout.Channels)
            {
                cts.Token.ThrowIfCancellationRequested();
                HighlightTestButton(ch.Id);
                Diagram.SetActiveChannel(ch.Id);
                if (Room3D.Visibility == Visibility.Visible) Room3D.SetActiveChannel(ch.Id);
                TestToneStatusText.Text = $"点名中：{ch.Name} ({ch.ShortTag})";
                TestToneStatusText.Foreground = (Brush)FindResource("AccentBrush");
                await _measService.PlayChannelTestToneAsync(_selectedOutputId, ch, _workingRoom.WiringMode, _layout.RecommendedSoundcardChannels, 0.16, cts.Token);
                await Task.Delay(300, cts.Token);
            }
            TestToneStatusText.Text = $"全部 {_layout.TotalCount} 只声道测试完成";
            TestToneStatusText.Foreground = (Brush)FindResource("GreenBrush");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            TestToneStatusText.Text = "测试中断：" + ex.Message;
            TestToneStatusText.Foreground = (Brush)FindResource("RedBrush");
        }
        finally
        {
            HighlightTestButton(null);
            Diagram.SetActiveChannel(null);
            if (Room3D.Visibility == Visibility.Visible) Room3D.SetActiveChannel(null);
            SequenceTestButton.IsEnabled = true;
        }
    }

    private void HighlightTestButton(string? activeId)
    {
        foreach (var kv in _testButtons)
        {
            bool active = activeId != null && string.Equals(kv.Key, activeId, StringComparison.OrdinalIgnoreCase);
            kv.Value.BorderBrush = active ? (Brush)FindResource("AccentBrush") : new SolidColorBrush(Color.FromRgb(43, 65, 95));
            kv.Value.Background = active ? new SolidColorBrush(Color.FromRgb(18, 60, 78)) : new SolidColorBrush(Color.FromRgb(20, 37, 59));
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _testCts?.Cancel();
        Confirmed = false;
        Close();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        _testCts?.Cancel();
        CommitDistancesAndScale();
        Confirmed = true;
        Close();
    }
}
