using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using EarLab.Dsp;

namespace EarLab.App.Controls;

/// <summary>
/// 全功能可交互 3D 房间声学建模（WPF Viewport3D）：
/// - 支持左键直接点击 3D 音箱发声核对、左键拖拽音箱/沙发/茶几/器材架（切换模式或右键旋转视角）
/// - 完整建模层高、落地/脚架/桌面音箱、真实高音耳高、3D 家具遮挡射线（阻塞变红警告）
/// - 真实标注吸音板（绿/青）、扩散体（金）、天花板吸音云与地面/桌面弹跳路径
/// </summary>
public sealed partial class Room3DPreview : Grid
{
    private readonly Viewport3D _viewport;
    private readonly PerspectiveCamera _camera;
    private readonly Model3DGroup _scene = new();
    private readonly Model3DGroup _farWalls = new();
    private readonly List<(GeometryModel3D Model, Point3D Mid, Vector3D OutNormal)> _wallEntries = new();
    private SpeakerLayoutSpec _layout = SpeakerLayoutLibrary.Find("2.1");
    private RoomConfig _room = new();
    private double _yawDeg = 32;
    private double _pitchDeg = 32;
    private double _radius = 7.8;
    private Vector3D _panOffset;
    private bool _firstPersonMode;
    private double _fpYawDeg;   // 0 = 正视前墙 (-Z)
    private double _fpPitchDeg = -4;

    private bool _editDragMode = true; // 默认左键可直接拖 3D 物体/点击发声；右键旋转视角；中键平移
    private bool _orbiting;
    private bool _panning;
    private Point _lastMouse;
    private Point _downMouse;
    private bool _moved;

    private enum DragTargetKind { None, Speaker, Listener, Obstacle }
    private DragTargetKind _dragKind = DragTargetKind.None;
    private string _dragId = "";
    private string? _activeChannelId;

    private readonly Dictionary<Model3D, (DragTargetKind Kind, string Id)> _pickMap = new();
    private readonly List<(Point3D WorldPos, string Label, Color Color)> _projectedLabels = new();
    private readonly Canvas _overlayCanvas;
    private readonly Button _modeToggleBtn;
    private readonly TextBlock _hudInfoText;

    public bool ShowReflections { get; set; } = true;
    public bool ShowWallClearances { get; set; } = true;
    public bool ShowPressureHeatmap { get; set; }
    public bool ShowScreenReference { get; set; }
    public string ReflectionGroupFilter { get; set; } = "MAINS";
    public double[,]? PressureHeatmap { get; set; }
    public List<DetectedReflection> XRayReflections { get; set; } = new();
    public DetectedReflection? HighlightedReflection { get; set; }

    public event Action<SpeakerChannelSpec>? ChannelClicked;
    public event Action? GeometryChanged;

    public Room3DPreview()
    {
        Background = new SolidColorBrush(Color.FromRgb(10, 17, 29));
        ClipToBounds = true;

        _camera = new PerspectiveCamera { FieldOfView = 45, NearPlaneDistance = 0.1, FarPlaneDistance = 80 };
        _viewport = new Viewport3D { Camera = _camera };
        _viewport.Children.Add(new ModelVisual3D { Content = _scene });
        _viewport.Children.Add(new ModelVisual3D { Content = _farWalls });
        _viewport.SizeChanged += (_, _) => RenderProjectedLabels();
        Children.Add(_viewport);

        _overlayCanvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        Children.Add(_overlayCanvas);

        // 顶部交互按钮条
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10)
        };

        _modeToggleBtn = MakeBarBtn("✋ 左键拖动音箱/家具", () =>
        {
            _editDragMode = !_editDragMode;
            RefreshModeButton();
        });
        bar.Children.Add(_modeToggleBtn);

        bar.Children.Add(MakeBarBtn("俯视斜角", () => { _firstPersonMode = false; _panOffset = new Vector3D(); _yawDeg = 30; _pitchDeg = 38; _radius = Math.Max(4.8, Math.Max(_room.RoomWidthM, _room.RoomLengthM) * 1.45); UpdateCameraAndOverlays(); }));
        bar.Children.Add(MakeBarBtn("皇帝位人耳视角", () =>
        {
            _firstPersonMode = true;
            _fpYawDeg = 0;
            _fpPitchDeg = -3;
            _panOffset = new Vector3D();
            UpdateCameraAndOverlays();
        }));
        bar.Children.Add(MakeBarBtn("侧视高程声线", () => { _firstPersonMode = false; _panOffset = new Vector3D(); _yawDeg = 90; _pitchDeg = 14; _radius = Math.Max(4.8, _room.RoomWidthM * 1.45); UpdateCameraAndOverlays(); }));
        _guideToolbar = bar;
        Children.Add(bar);

        _hudInfoText = new TextBlock
        {
            Text = "左键拖动音箱/家具 · 右键原地旋转 · 中键平移 · 滚轮缩放 · 单击音箱发声",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(154, 178, 206)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 0, 8),
            IsHitTestVisible = false
        };
        Children.Add(_hudInfoText);

        var legend = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 10, 6),
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(190, 10, 18, 30)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(38, 60, 88)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "●绿 墙面吸音 · ■金 后墙/书架扩散 · ●青 顶吸音云 · ▬橙 地面羊毛毯/桌面吸音垫",
                FontSize = 10.0,
                Foreground = new SolidColorBrush(Color.FromRgb(198, 214, 232))
            }
        };
        _guideLegend = legend;
        Children.Add(legend);
        RefreshModeButton();

        MouseRightButtonDown += (_, e) => { _orbiting = true; _lastMouse = e.GetPosition(this); CaptureMouse(); e.Handled = true; };
        MouseRightButtonUp += (_, e) => { _orbiting = false; ReleaseMouseCapture(); e.Handled = true; };
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                _panning = true; _lastMouse = e.GetPosition(this); CaptureMouse(); e.Handled = true;
            }
        };
        MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && _panning)
            {
                _panning = false; ReleaseMouseCapture(); e.Handled = true;
            }
        };
        MouseLeftButtonDown += OnLeftDown;
        MouseLeftButtonUp += OnLeftUp;
        MouseMove += OnMouseMoved;
        MouseWheel += (_, e) =>
        {
            if (_firstPersonMode)
            {
                _camera.FieldOfView = Math.Clamp(_camera.FieldOfView + (e.Delta > 0 ? -3.0 : 3.0), 32, 85);
            }
            else
            {
                _radius = Math.Clamp(_radius * (e.Delta > 0 ? 0.88 : 1.12), 1.8, 24.0);
                UpdateCameraAndOverlays();
            }
        };
    }

    private Button MakeBarBtn(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 5, 0),
            FontSize = 11,
            MinHeight = 25,
            Background = new SolidColorBrush(Color.FromArgb(215, 16, 32, 52)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(49, 82, 114)),
            Foreground = Brushes.White
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void RefreshModeButton()
    {
        _modeToggleBtn.Content = _editDragMode ? "✋ 左键: 拖动音箱/家具" : "🔄 左键: 旋转 3D 视角";
        _modeToggleBtn.BorderBrush = new SolidColorBrush(_editDragMode ? Color.FromRgb(55, 214, 230) : Color.FromRgb(244, 199, 89));
        _hudInfoText.Text = _editDragMode
            ? "左键拖动音箱/家具 · 右键原地旋转 · 中键平移 · 滚轮缩放 · 单击音箱发声"
            : "左键/右键原地旋转 · 中键平移 · 滚轮缩放 · 切回「拖动模式」可移动 3D 物体";
    }

    public void SetActiveChannel(string? channelId)
    {
        _activeChannelId = channelId;
        RebuildScene();
    }

    public void UpdateModel(SpeakerLayoutSpec layout, RoomConfig room)
    {
        _layout = layout;
        _room = room;
        RoomGeometryEngine.EnsureInitialized(_room, _layout);
        UpdateCamera();
        RebuildScene();
    }

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _downMouse = p;
        _lastMouse = p;
        _moved = false;

        if (!_editDragMode)
        {
            _orbiting = true;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        // 命中 3D 模型（音箱 / 沙发 / 家具）
        var hit = VisualTreeHelper.HitTest(_viewport, e.GetPosition(_viewport)) as RayMeshGeometry3DHitTestResult;
        if (hit != null && _pickMap.TryGetValue(hit.ModelHit, out var target))
        {
            _dragKind = target.Kind;
            _dragId = target.Id;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        // 点击空白地板则直接旋转视角，操作丝滑自然
        _orbiting = true;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMoved(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _downMouse.X) > 3 || Math.Abs(p.Y - _downMouse.Y) > 3) _moved = true;

        if (_panning)
        {
            double dx = p.X - _lastMouse.X;
            double dy = p.Y - _lastMouse.Y;
            _lastMouse = p;
            var look = _camera.LookDirection; look.Normalize();
            var right = Vector3D.CrossProduct(look, _camera.UpDirection); right.Normalize();
            var up = Vector3D.CrossProduct(right, look); up.Normalize();
            double speed = (_firstPersonMode ? 0.004 : _radius * 0.0018);
            _panOffset += -right * dx * speed + up * dy * speed;
            UpdateCameraAndOverlays();
            return;
        }

        if (_orbiting)
        {
            if (_firstPersonMode)
            {
                // 第一人称坐在皇帝位上：右键只转动头部朝向，绝不飞离座位！
                _fpYawDeg += (p.X - _lastMouse.X) * 0.35;
                _fpPitchDeg = Math.Clamp(_fpPitchDeg - (p.Y - _lastMouse.Y) * 0.28, -55, 65);
            }
            else
            {
                _yawDeg += (p.X - _lastMouse.X) * 0.45;
                _pitchDeg = Math.Clamp(_pitchDeg + (p.Y - _lastMouse.Y) * 0.35, 4, 82);
            }
            _lastMouse = p;
            UpdateCameraAndOverlays();
            return;
        }

        if (_dragKind != DragTargetKind.None && ScreenToFloorXZ(e.GetPosition(_viewport), 0.35, out double wx, out double wz))
        {
            if (_dragKind == DragTargetKind.Speaker && !string.IsNullOrEmpty(_dragId))
            {
                var clamped = RoomGeometryEngine.ClampInside(new RoomVertex(wx, wz), _room.Polygon, 0.14);
                _room.SpeakerPositions[_dragId] = new RoomVertex(Math.Round(clamped.X, 2), Math.Round(clamped.Y, 2));
                if (_room.LinkStereoSymmetry)
                    RoomGeometryEngine.MirrorSpeakerPair(_room, _dragId);
                RoomGeometryEngine.EnsureInitialized(_room, _layout);
                RebuildScene();
                GeometryChanged?.Invoke();
            }
            else if (_dragKind == DragTargetKind.Listener)
            {
                var clamped = RoomGeometryEngine.ClampInside(new RoomVertex(wx, wz), _room.Polygon, 0.25);
                _room.ListenerFromFrontM = Math.Round(clamped.Y, 2);
                _room.ListenerOffsetX = Math.Round(clamped.X - _room.RoomWidthM * 0.5, 2);
                RoomGeometryEngine.EnsureInitialized(_room, _layout);
                RebuildScene();
                GeometryChanged?.Invoke();
            }
            else if (_dragKind == DragTargetKind.Obstacle && !string.IsNullOrEmpty(_dragId))
            {
                var obs = _room.Obstacles.FirstOrDefault(o => o.Id == _dragId);
                if (obs != null)
                {
                    obs.CenterX = wx;
                    obs.CenterY = wz;
                    RoomGeometryEngine.ClampObstacleInside(obs, _room);
                    RebuildScene();
                    GeometryChanged?.Invoke();
                }
            }
        }
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_orbiting) { _orbiting = false; ReleaseMouseCapture(); }
        if (_dragKind != DragTargetKind.None)
        {
            var kind = _dragKind;
            var id = _dragId;
            _dragKind = DragTargetKind.None;
            ReleaseMouseCapture();

            if (kind == DragTargetKind.Speaker && !_moved && !string.IsNullOrEmpty(id))
            {
                var spec = _layout.Channels.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
                if (spec != null)
                {
                    _activeChannelId = id;
                    RebuildScene();
                    ChannelClicked?.Invoke(spec);
                }
            }
        }
    }

    private bool ScreenToFloorXZ(Point pt, double planeY, out double worldX, out double worldZ)
    {
        worldX = 0; worldZ = 0;
        double w = _viewport.ActualWidth, h = _viewport.ActualHeight;
        if (w < 10 || h < 10) return false;

        Vector3D look = _camera.LookDirection; look.Normalize();
        Vector3D right = Vector3D.CrossProduct(look, _camera.UpDirection); right.Normalize();
        Vector3D up = Vector3D.CrossProduct(right, look); up.Normalize();

        double fovRad = _camera.FieldOfView * Math.PI / 180.0;
        double halfW = Math.Tan(fovRad * 0.5);
        double halfH = halfW * (h / w);

        double ndcX = (2.0 * pt.X / w - 1.0) * halfW;
        double ndcY = (1.0 - 2.0 * pt.Y / h) * halfH;
        Vector3D rayDir = look + right * ndcX + up * ndcY;
        rayDir.Normalize();

        if (Math.Abs(rayDir.Y) < 1e-5) return false;
        double t = (planeY - _camera.Position.Y) / rayDir.Y;
        if (t <= 0.05) return false;

        worldX = _camera.Position.X + rayDir.X * t;
        worldZ = _camera.Position.Z + rayDir.Z * t;
        return true;
    }

    private void UpdateCamera()
    {
        if (_firstPersonMode)
        {
            var l = RoomGeometryEngine.GetListenerPosition(_room);
            double earH = Math.Clamp(_room.ListenerEarHeightM, 0.72, _room.RoomHeightM - 0.30);
            _camera.Position = new Point3D(l.X + _panOffset.X, earH + 0.08 + _panOffset.Y, l.Y + _panOffset.Z);
            double yR = _fpYawDeg * Math.PI / 180.0;
            double pR = _fpPitchDeg * Math.PI / 180.0;
            _camera.LookDirection = new Vector3D(Math.Sin(yR) * Math.Cos(pR), Math.Sin(pR), -Math.Cos(yR) * Math.Cos(pR));
            _camera.UpDirection = new Vector3D(0, 1, 0);
            return;
        }

        _camera.FieldOfView = 45;
        double cx = _room.RoomWidthM * 0.5 + _panOffset.X;
        double cz = _room.RoomLengthM * 0.5 + _panOffset.Z;
        double cy = _room.RoomHeightM * 0.34 + _panOffset.Y;

        double yRad = _yawDeg * Math.PI / 180.0;
        double pRad = _pitchDeg * Math.PI / 180.0;
        double px = cx + _radius * Math.Cos(pRad) * Math.Sin(yRad);
        double py = cy + _radius * Math.Sin(pRad);
        double pz = cz + _radius * Math.Cos(pRad) * Math.Cos(yRad);

        _camera.Position = new Point3D(px, Math.Max(0.25, py), pz);
        _camera.LookDirection = new Vector3D(cx - px, cy - py, cz - pz);
        _camera.UpDirection = new Vector3D(0, 1, 0);
    }

    private void UpdateCameraAndOverlays()
    {
        UpdateCamera();
        RefreshFarWallCutaway();
        RenderProjectedLabels();
    }

    private void RebuildScene()
    {
        _scene.Children.Clear();
        _farWalls.Children.Clear();
        _wallEntries.Clear();
        _pickMap.Clear();
        _projectedLabels.Clear();
        _scene.Children.Add(new AmbientLight(Color.FromRgb(126, 144, 168)));
        _scene.Children.Add(new DirectionalLight(Color.FromRgb(215, 228, 248), new Vector3D(-0.4, -1.0, -0.6)));
        _scene.Children.Add(new DirectionalLight(Color.FromRgb(95, 130, 165), new Vector3D(0.5, -0.4, 0.7)));

        double H = Math.Clamp(_room.RoomHeightM, 2.0, 6.0);
        var poly = _room.Polygon;
        if (poly.Count < 3) return;

        var sim = RoomGeometryEngine.SimulatePlacement(_room, _layout);

        // 1. 地板（使用耳切法三角剖分，彻底支持 L 型 / 任意凹多边形不破面！）
        var floorMat = MakeMat(Color.FromRgb(16, 28, 44));
        var floorMesh = TriangulatePolygonFloor(poly);
        _scene.Children.Add(new GeometryModel3D(floorMesh, floorMat) { BackMaterial = floorMat });

        // 1b. 3D 低频驻波声压热力图铺在地板上（联动勾选框！）
        if (ShowPressureHeatmap && PressureHeatmap != null)
        {
            int rows = PressureHeatmap.GetLength(0);
            int cols = PressureHeatmap.GetLength(1);
            double cw = _room.RoomWidthM / cols;
            double ch = _room.RoomLengthM / rows;
            for (int r = 0; r < rows; r++)
            {
                double czCell = (r + 0.5) * ch;
                for (int c = 0; c < cols; c++)
                {
                    double cxCell = (c + 0.5) * cw;
                    if (!RoomGeometryEngine.IsInsidePolygon(new RoomVertex(cxCell, czCell), poly)) continue;
                    double v = Math.Clamp(PressureHeatmap[r, c], 0, 1);
                    Color hc = v < 0.45
                        ? Color.FromRgb(22, (byte)(68 + v * 90), (byte)(128 + v * 70))
                        : Color.FromRgb((byte)(120 + (v - 0.45) * 235), (byte)(120 - (v - 0.45) * 105), 48);
                    double x0 = c * cw, z0 = r * ch;
                    var qm = CreateQuad(new Point3D(x0, 0.008, z0), new Point3D(x0 + cw, 0.008, z0), new Point3D(x0 + cw, 0.008, z0 + ch), new Point3D(x0, 0.008, z0 + ch));
                    var mat = MakeMat(hc);
                    _scene.Children.Add(new GeometryModel3D(qm, mat) { BackMaterial = mat });
                }
            }
        }

        // 可选：前墙电视/幕布参考板（纯 Hi-Fi / 桌面场景默认隐藏，避免莫名灰板）
        if (ShowScreenReference)
        {
            double tvW = Math.Min(1.9, _room.RoomWidthM * 0.42);
            AddBox(new Point3D(_room.RoomWidthM * 0.5, 1.15, 0.045), tvW + 0.06, 1.11, 0.03, 0, Color.FromRgb(42, 68, 96));
            AddBox(new Point3D(_room.RoomWidthM * 0.5, 1.15, 0.065), tvW, 1.05, 0.02, 0, Color.FromRgb(16, 36, 58));
            _projectedLabels.Add((new Point3D(_room.RoomWidthM * 0.5, 1.78, 0.06), "电视/幕布", Color.FromRgb(130, 185, 225)));
        }

        // 2. 仅绘制框架棱线（不透明实体全部先画，半透明背墙最后画，彻底杜绝遮挡音箱与沙发！）
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            AddBeam(new Point3D(a.X, 0.01, a.Y), new Point3D(b.X, 0.01, b.Y), 0.022, Color.FromRgb(65, 105, 148));
            if (_guided) continue;
            AddBeam(new Point3D(a.X, H, a.Y), new Point3D(b.X, H, b.Y), 0.018, Color.FromRgb(52, 85, 122));
            AddBeam(new Point3D(a.X, 0, a.Y), new Point3D(a.X, H, a.Y), 0.018, Color.FromRgb(52, 85, 122));
        }

        // 3. 皇帝位沙发 + 实填耳朵高度标志球（可拖拽）
        var listener = RoomGeometryEngine.GetListenerPosition(_room);
        double earZ = Math.Clamp(_room.ListenerEarHeightM, 0.55, H - 0.25);
        var micTip = _guided && SelectedMic is { } mic
            ? new Point3D(mic.X, mic.Height, mic.Y)
            : new Point3D(listener.X, earZ, listener.Y);
        if (_guided)
        {
            AddSeat(listener);
            AddMicrophone(micTip);
        }
        else
        {
            AddBox(new Point3D(listener.X, 0.22, listener.Y), 1.45, 0.44, 0.78, 0, Color.FromRgb(32, 55, 84), DragTargetKind.Listener, "LISTENER");
            AddBox(new Point3D(listener.X, 0.56, listener.Y + 0.30), 1.45, 0.50, 0.18, 0, Color.FromRgb(38, 66, 98), DragTargetKind.Listener, "LISTENER");
            AddBox(new Point3D(listener.X, earZ, listener.Y), 0.12, 0.15, 0.12, 0, Color.FromRgb(55, 214, 230), DragTargetKind.Listener, "LISTENER");
        }

        // 4. 真实形态 3D 家具建模（茶几 / 书桌 / 多层器材架 / 书架 / 椅子）
        foreach (var obs in _room.Obstacles)
        {
            if (_guided && _shot == 1) break;
            var alert = sim.ObstacleAlerts.FirstOrDefault(a => a.ObstacleId == obs.Id);
            Color oc = alert?.DirectPathBlocked == true
                ? Color.FromRgb(225, 76, 90)
                : (alert?.TopReflectionRisk == true && alert?.Severity != AdviceSeverity.Good)
                    ? Color.FromRgb(228, 178, 72)
                    : Color.FromRgb(74, 102, 134);
            Color legCol = Color.FromRgb(46, 66, 90);
            double hBox = Math.Max(0.15, obs.HeightM - obs.BaseElevationM);
            double cxO = obs.CenterX, czO = obs.CenterY, wO = obs.WidthM, dO = obs.DepthM;

            switch (obs.Kind)
            {
                case ObstacleKind.Desk:
                case ObstacleKind.CoffeeTable:
                {
                    double topThick = obs.Kind == ObstacleKind.Desk ? 0.05 : 0.04;
                    double legH = Math.Max(0.08, hBox - topThick);
                    double legW = 0.06;
                    AddBox(new Point3D(cxO, hBox - topThick * 0.5, czO), wO, topThick, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    foreach (var sx in new[] { -1, 1 })
                        foreach (var sz in new[] { -1, 1 })
                            AddBox(new Point3D(cxO + sx * (wO * 0.5 - 0.08), legH * 0.5, czO + sz * (dO * 0.5 - 0.08)), legW, legH, legW, 0, legCol, DragTargetKind.Obstacle, obs.Id);
                    break;
                }
                case ObstacleKind.EquipmentRack:
                {
                    // 三层开放式 HIFI 器材架
                    int tiers = 3;
                    for (int t = 0; t < tiers; t++)
                    {
                        double y = 0.08 + (hBox - 0.08) * t / (tiers - 1);
                        AddBox(new Point3D(cxO, y, czO), wO, 0.04, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    }
                    foreach (var sx in new[] { -1, 1 })
                        foreach (var sz in new[] { -1, 1 })
                            AddBox(new Point3D(cxO + sx * (wO * 0.5 - 0.05), hBox * 0.5, czO + sz * (dO * 0.5 - 0.05)), 0.05, hBox, 0.05, 0, legCol, DragTargetKind.Obstacle, obs.Id);
                    break;
                }
                case ObstacleKind.Bookshelf:
                {
                    // 高立式书架（背板 + 4 层隔板 + 彩色书脊质感块）
                    AddBox(new Point3D(cxO, hBox * 0.5, czO - dO * 0.42), wO, hBox, 0.04, 0, legCol, DragTargetKind.Obstacle, obs.Id);
                    for (int t = 0; t < 4; t++)
                    {
                        double y = 0.08 + (hBox - 0.12) * t / 3.0;
                        AddBox(new Point3D(cxO, y, czO), wO, 0.035, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    }
                    AddBox(new Point3D(cxO - wO * 0.48, hBox * 0.5, czO), 0.04, hBox, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    AddBox(new Point3D(cxO + wO * 0.48, hBox * 0.5, czO), 0.04, hBox, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    break;
                }
                case ObstacleKind.Chair:
                {
                    // 座椅 / 听音扶手椅
                    double seatY = Math.Min(0.46, hBox * 0.52);
                    AddBox(new Point3D(cxO, seatY, czO), wO, 0.08, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    AddBox(new Point3D(cxO, seatY + (hBox - seatY) * 0.5, czO + dO * 0.38), wO, Math.Max(0.2, hBox - seatY), 0.09, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    foreach (var sx in new[] { -1, 1 })
                        foreach (var sz in new[] { -1, 1 })
                            AddBox(new Point3D(cxO + sx * (wO * 0.40), seatY * 0.5, czO + sz * (dO * 0.38)), 0.05, seatY, 0.05, 0, legCol, DragTargetKind.Obstacle, obs.Id);
                    break;
                }
                case ObstacleKind.SideCabinet:
                {
                    // 双门储物柜 / 电视边柜
                    AddBox(new Point3D(cxO, hBox * 0.5, czO), wO, hBox, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    AddBox(new Point3D(cxO, hBox * 0.5, czO + dO * 0.51), 0.02, hBox * 0.88, 0.015, 0, legCol, DragTargetKind.Obstacle, obs.Id);
                    AddBox(new Point3D(cxO - 0.06, hBox * 0.55, czO + dO * 0.52), 0.02, 0.14, 0.02, 0, Color.FromRgb(185, 204, 224), DragTargetKind.Obstacle, obs.Id);
                    AddBox(new Point3D(cxO + 0.06, hBox * 0.55, czO + dO * 0.52), 0.02, 0.14, 0.02, 0, Color.FromRgb(185, 204, 224), DragTargetKind.Obstacle, obs.Id);
                    break;
                }
                default:
                    AddBox(new Point3D(cxO, obs.BaseElevationM + hBox * 0.5, czO), wO, hBox, dO, 0, oc, DragTargetKind.Obstacle, obs.Id);
                    break;
            }
        }

        // 5. 音箱实体模型（区分落地箱 / 脚架书架箱 / 桌面音箱 + 倒相孔 + 直达视线是否被遮挡）
        double spkW = Math.Clamp(_room.SpeakerWidthCm, 12, 85) / 100.0;
        double spkH = Math.Clamp(_room.SpeakerHeightCm, 16, 155) / 100.0;
        double spkD = Math.Clamp(_room.SpeakerDepthCm, 14, 85) / 100.0;
        double twH = _room.EffectiveTweeterHeightM();
        double baseH = _room.EffectiveBaseHeightM();

        foreach (var ch in _layout.Channels)
        {
            if (_guided && _shot == 1) break;
            if (!_room.SpeakerPositions.TryGetValue(ch.Id, out var pos)) continue;
            double yaw = _room.EffectiveFacingAngleDeg(ch.Id, pos, listener);
            bool isActive = string.Equals(_activeChannelId, ch.Id, StringComparison.OrdinalIgnoreCase);

            if (_guided)
            {
                isActive |= SharedOutput(ch);
                AddGuideRoute(ch, new Point3D(pos.X, ch.IsHeight ? H - 0.14 : ch.IsSubwoofer ?
                    Math.Clamp((_room.SubwooferSizeInches * 3 + 10) / 200, 0.13, 0.34) : twH, pos.Y),
                    micTip, isActive);
                AddCabinet(pos, ch, yaw, isActive);
                continue;
            }

            if (ch.IsSubwoofer)
            {
                double subM = Math.Clamp((_room.SubwooferSizeInches * 3.0 + 10.0) / 100.0, 0.26, 0.68);
                AddBox(new Point3D(pos.X, subM * 0.5, pos.Y), subM, subM, subM, yaw, isActive ? Color.FromRgb(55, 214, 230) : Color.FromRgb(244, 168, 72), DragTargetKind.Speaker, ch.Id);
            }
            else if (ch.IsHeight)
            {
                AddBox(new Point3D(pos.X, H - 0.14, pos.Y), 0.22, 0.14, 0.22, yaw, isActive ? Color.FromRgb(55, 214, 230) : Color.FromRgb(244, 199, 89), DragTargetKind.Speaker, ch.Id);
            }
            else
            {
                if (_room.FormFactor == SpeakerFormFactor.BookshelfStand && baseH > 0.08)
                    AddBox(new Point3D(pos.X, baseH * 0.5, pos.Y), 0.09, baseH, 0.09, yaw, Color.FromRgb(46, 66, 90), DragTargetKind.Speaker, ch.Id);
                else if (_room.FormFactor == SpeakerFormFactor.Desktop && baseH > 0.15)
                    AddBox(new Point3D(pos.X, baseH * 0.5, pos.Y), Math.Max(0.45, spkW * 1.8), baseH, Math.Max(0.45, spkD * 1.5), yaw, Color.FromRgb(36, 56, 78), DragTargetKind.Speaker, ch.Id);

                double centerY = baseH + spkH * 0.5;
                AddBox(new Point3D(pos.X, centerY, pos.Y), spkW, spkH, spkD, yaw, isActive ? Color.FromRgb(46, 175, 200) : Color.FromRgb(30, 62, 92), DragTargetKind.Speaker, ch.Id);

                // 高音单元指示点 & 倒相孔高亮块
                var rad = yaw * Math.PI / 180.0;
                AddBox(new Point3D(pos.X + (spkD * 0.51) * Math.Sin(rad), twH, pos.Y + (spkD * 0.51) * Math.Cos(rad)),
                    0.06, 0.06, 0.02, yaw, Color.FromRgb(55, 214, 230), DragTargetKind.Speaker, ch.Id);

                if (_room.PortLocation != BassPortLocation.Sealed)
                {
                    double portOffsetZ = _room.PortLocation == BassPortLocation.Rear ? -spkD * 0.51 : _room.PortLocation == BassPortLocation.Front ? spkD * 0.51 : 0;
                    double py = _room.PortLocation == BassPortLocation.Bottom ? baseH + 0.02 : centerY - spkH * 0.18;
                    AddBox(new Point3D(pos.X + portOffsetZ * Math.Sin(rad), py, pos.Y + portOffsetZ * Math.Cos(rad)),
                        0.08, 0.08, 0.03, yaw, Color.FromRgb(255, 199, 89), DragTargetKind.Speaker, ch.Id);
                }

                // 主箱直达听音人耳声线（按实际被遮挡声道精确标红，不再连坐未遮挡音箱！）
                if (!_guided && ch.Id is "FL" or "FR")
                {
                    bool chBlocked = sim.ObstacleAlerts.Any(a => a.DirectPathBlocked &&
                        (a.BlockedChannels == null || a.BlockedChannels.Contains(ch.Id, StringComparer.OrdinalIgnoreCase)));
                    AddBeam(new Point3D(pos.X, twH, pos.Y), new Point3D(listener.X, earZ, listener.Y),
                        chBlocked ? 0.022 : 0.012, chBlocked ? Color.FromRgb(255, 95, 110) : Color.FromRgb(55, 214, 230));
                }
            }

            // 3D 墙距标尺（移出 else 分支，修复低音炮 LFE 墙距标尺永远不可达的 Bug！）
            if (ShowWallClearances && ch.Id is "FL" or "FR" or "LFE")
            {
                var walls = RoomGeometryEngine.AllWallClearances(pos, poly).OrderBy(x => x.DistanceM).Take(2);
                foreach (var wl in walls)
                {
                    if (wl.DistanceM > 2.2) continue;
                    bool isFrontOrBack = wl.WallLabel.Contains("前") || wl.WallLabel.Contains("后");
                    bool danger = ch.Id is "FL" or "FR" && isFrontOrBack && _room.PortLocation == BassPortLocation.Rear && (wl.DistanceM - spkD * 0.5) < 0.16;
                    Color wc = danger ? Color.FromRgb(255, 105, 118) : Color.FromRgb(244, 199, 89);
                    AddBeam(new Point3D(pos.X, 0.05, pos.Y), new Point3D(wl.ClosestPoint.X, 0.05, wl.ClosestPoint.Y), 0.014, wc);
                }
            }
        }

        // 6. 第一反射点 3D 吸音板/扩散体 + 激光声线（按声道组筛选！）
        if (ShowReflections)
        {
            bool MatchRef(string cid) => ReflectionGroupFilter switch
            {
                "ALL" => true,
                "FC" => cid == "FC",
                "SURROUND" => cid is "SL" or "SR",
                "REAR" => cid is "SBL" or "SBR",
                _ => cid is "FL" or "FR"
            };
            var refs = RoomGeometryEngine.ComputeFirstReflections(_room, _layout).Where(r => MatchRef(r.SourceChannelId));
            foreach (var r in refs)
            {
                if (!_room.SpeakerPositions.TryGetValue(r.SourceChannelId, out var src)) continue;
                var srcPt = new Point3D(src.X, twH, src.Y);
                var hitPt = new Point3D(r.HitX, r.HitHeightM, r.HitY);
                var earPt = new Point3D(listener.X, earZ, listener.Y);
                bool isDiff = r.Treatment == TreatmentKind.Diffusion;
                Color panelCol = isDiff ? Color.FromRgb(244, 199, 89) : Color.FromRgb(111, 227, 161);

                if (r.WallIndex == -1)
                {
                    var cloudCol = Color.FromRgb(55, 214, 230);
                    AddBox(new Point3D(r.HitX, H - 0.03, r.HitY), 0.85, 0.05, 0.85, 0, cloudCol);
                    AddBeam(srcPt, new Point3D(r.HitX, H - 0.04, r.HitY), 0.012, cloudCol);
                    AddBeam(new Point3D(r.HitX, H - 0.04, r.HitY), earPt, 0.012, cloudCol);
                    _projectedLabels.Add((new Point3D(r.HitX, H - 0.08, r.HitY), "天花板·吸音云", cloudCol));
                    continue;
                }
                if (r.WallIndex == -3)
                {
                    var rugCol = Color.FromRgb(235, 148, 86);
                    bool isDesk = r.WallLabel == "桌面";
                    AddBox(new Point3D(r.HitX, r.HitHeightM + 0.015, r.HitY), isDesk ? 0.46 : 0.90, 0.025, isDesk ? 0.34 : 0.65, 0, rugCol);
                    var bouncePt = new Point3D(r.HitX, r.HitHeightM + 0.02, r.HitY);
                    AddBeam(srcPt, bouncePt, 0.011, rugCol);
                    AddBeam(bouncePt, earPt, 0.011, rugCol);
                    _projectedLabels.Add((new Point3D(r.HitX, r.HitHeightM + 0.10, r.HitY), isDesk ? "桌面·吸音垫" : "地面·厚羊毛毯(吸音)", rugCol));
                    continue;
                }
                else if (r.WallIndex == -2)
                {
                    // 反射实际落在书架/柜子表面（标出一个小光点表示真实撞击面）
                    AddBox(hitPt, 0.12, 0.28, 0.12, 0, panelCol);
                    _projectedLabels.Add((new Point3D(hitPt.X, hitPt.Y + 0.22, hitPt.Z), isDiff ? "书架·散射" : $"{r.WallLabel}·吸音", panelCol));
                }
                else if (r.WallIndex >= 0 && r.WallIndex < poly.Count)
                {
                    var a = poly[r.WallIndex];
                    var b = poly[(r.WallIndex + 1) % poly.Count];
                    double wallYaw = Math.Atan2(b.X - a.X, b.Y - a.Y) * 180.0 / Math.PI;
                    AddBox(hitPt, 0.06, 1.05, 0.62, wallYaw, panelCol);
                    _projectedLabels.Add((new Point3D(hitPt.X, hitPt.Y + 0.60, hitPt.Z), isDiff ? "后墙·扩散" : "侧墙·吸音", panelCol));
                }

                AddBeam(srcPt, hitPt, 0.013, panelCol);
                AddBeam(hitPt, earPt, 0.013, panelCol);
            }
        }

        // 7. 声学 X 光：在 3D 地板面绘制实测早期反射声程椭圆环
        if (XRayReflections.Count > 0)
        {
            foreach (var xr in XRayReflections)
            {
                string srcId = string.IsNullOrEmpty(xr.ChannelId) ? "FL" : xr.ChannelId;
                if (!_room.SpeakerPositions.TryGetValue(srcId, out var srcPos)) continue;
                var pts = RoomImpulseAnalysis.ComputeEchoEllipsePoints(srcPos, listener, xr.PathDiffM, 48);
                if (pts.Count < 6) continue;
                bool isSel = HighlightedReflection != null &&
                             Math.Abs(HighlightedReflection.TimeMs - xr.TimeMs) < 0.05 &&
                             string.Equals(HighlightedReflection.ChannelId, xr.ChannelId, StringComparison.OrdinalIgnoreCase);
                Color ec = xr.Severity == "Critical" ? Color.FromRgb(255, 110, 120) : xr.Severity == "Warning" ? Color.FromRgb(244, 199, 89) : Color.FromRgb(55, 214, 230);
                double yRing = isSel ? 0.045 : 0.025;
                double thick = isSel ? 0.028 : 0.012;
                for (int i = 0; i < pts.Count; i++)
                {
                    var p0 = pts[i];
                    var p1 = pts[(i + 1) % pts.Count];
                    if (!RoomGeometryEngine.IsInsidePolygon(p0, poly) && !RoomGeometryEngine.IsInsidePolygon(p1, poly)) continue;
                    AddBeam(new Point3D(p0.X, yRing, p0.Y), new Point3D(p1.X, yRing, p1.Y), thick, ec);
                }
            }
        }

        // 8. 建筑剖视背墙（使用 IsInsidePolygon 判定精确外法线，支持凹角 L 型房间；视角旋转时仅切换可见性零重建！）
        if (_guided)
        {
            RenderProjectedLabels();
            return;
        }
        var wallFarMat = MakeMat(Color.FromArgb(46, 52, 86, 126));
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            double mx = 0.5 * (a.X + b.X), my = 0.5 * (a.Y + b.Y);
            double edx = b.X - a.X, edy = b.Y - a.Y;
            double len = Math.Sqrt(edx * edx + edy * edy);
            if (len < 1e-4) continue;
            double nx = -edy / len, ny = edx / len;
            // 用内部探针法判定真实指向室外的法向量，凹角多边形绝不反转！
            if (RoomGeometryEngine.IsInsidePolygon(new RoomVertex(mx + nx * 0.06, my + ny * 0.06), poly))
            {
                nx = -nx; ny = -ny;
            }
            var wm = CreateQuad(new Point3D(a.X, 0, a.Y), new Point3D(b.X, 0, b.Y), new Point3D(b.X, H, b.Y), new Point3D(a.X, H, a.Y));
            var model = new GeometryModel3D(wm, wallFarMat) { BackMaterial = wallFarMat };
            _wallEntries.Add((model, new Point3D(mx, H * 0.5, my), new Vector3D(nx, 0, ny)));
        }

        RefreshFarWallCutaway();
        RenderProjectedLabels();
    }

    private void RefreshFarWallCutaway()
    {
        _farWalls.Children.Clear();
        var camPos = _camera.Position;
        foreach (var (model, mid, outN) in _wallEntries)
        {
            double dot = outN.X * (camPos.X - mid.X) + outN.Z * (camPos.Z - mid.Z);
            if (dot <= 0.15)
                _farWalls.Children.Add(model);
        }
    }

    /// <summary>耳切法 2D 多边形三角剖分，保证 L 型与任意凹多边形地板绝不破面。</summary>
    private static MeshGeometry3D TriangulatePolygonFloor(IReadOnlyList<RoomVertex> poly)
    {
        var mesh = new MeshGeometry3D();
        foreach (var v in poly) mesh.Positions.Add(new Point3D(v.X, 0, v.Y));
        if (poly.Count < 3) return mesh;

        // 统一转为正面积逆时针顺序
        double area = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            area += a.X * b.Y - b.X * a.Y;
        }
        var idx = Enumerable.Range(0, poly.Count).ToList();
        if (area < 0) idx.Reverse();

        static double Cross(RoomVertex o, RoomVertex a, RoomVertex b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        static bool PointInTri(RoomVertex p, RoomVertex a, RoomVertex b, RoomVertex c) =>
            Cross(a, b, p) >= -1e-6 && Cross(b, c, p) >= -1e-6 && Cross(c, a, p) >= -1e-6;

        int guard = 0;
        while (idx.Count > 3 && guard++ < 500)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int iPrev = idx[(i - 1 + idx.Count) % idx.Count];
                int iCurr = idx[i];
                int iNext = idx[(i + 1) % idx.Count];
                var a = poly[iPrev]; var b = poly[iCurr]; var c = poly[iNext];
                if (Cross(a, b, c) <= 1e-6) continue;
                bool hasInside = false;
                for (int j = 0; j < idx.Count; j++)
                {
                    int k = idx[j];
                    if (k == iPrev || k == iCurr || k == iNext) continue;
                    if (PointInTri(poly[k], a, b, c)) { hasInside = true; break; }
                }
                if (hasInside) continue;
                mesh.TriangleIndices.Add(iPrev);
                mesh.TriangleIndices.Add(iCurr);
                mesh.TriangleIndices.Add(iNext);
                idx.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break;
        }
        if (idx.Count == 3)
        {
            mesh.TriangleIndices.Add(idx[0]);
            mesh.TriangleIndices.Add(idx[1]);
            mesh.TriangleIndices.Add(idx[2]);
        }
        return mesh;
    }

    /// <summary>将 3D 吸音板/扩散体/天花板吸音云/地面厚羊毛毯标签实时投影到 2D 视口叠加层，避免视角旋转后无法辨识。</summary>
    private void RenderProjectedLabels()
    {
        _overlayCanvas.Children.Clear();
        double w = _viewport.ActualWidth, h = _viewport.ActualHeight;
        if (w < 40 || h < 40 || _projectedLabels.Count == 0) return;

        Vector3D look = _camera.LookDirection; look.Normalize();
        Vector3D right = Vector3D.CrossProduct(look, _camera.UpDirection);
        if (right.LengthSquared < 1e-8) return;
        right.Normalize();
        Vector3D up = Vector3D.CrossProduct(right, look); up.Normalize();

        double fovRad = _camera.FieldOfView * Math.PI / 180.0;
        double halfW = Math.Tan(fovRad * 0.5);
        double halfH = halfW * (h / w);

        var placed = new List<Rect>();
        foreach (var (wp, text, col) in _projectedLabels)
        {
            Vector3D d = wp - _camera.Position;
            double z = Vector3D.DotProduct(d, look);
            if (z <= 0.25) continue;

            double x = Vector3D.DotProduct(d, right) / z;
            double y = Vector3D.DotProduct(d, up) / z;
            double sx = (x / halfW * 0.5 + 0.5) * w;
            double sy = (0.5 - y / halfH * 0.5) * h;
            if (sx < 10 || sx > w - 10 || sy < (_guided ? 12 : 40) || sy > h - 32) continue;
            if (_guided && _shot == 2 && _micPoints.Count > 1 && int.TryParse(text, out int pointNo))
            {
                bool current = pointNo == _micIndex + 1;
                double size = current ? 29 : 23;
                var marker = new Border
                {
                    Width = size, Height = size, CornerRadius = new CornerRadius(size/2),
                    Background = new SolidColorBrush(current ? Mint : Color.FromRgb(9,25,44)),
                    BorderBrush = new SolidColorBrush(col), BorderThickness = new Thickness(current ? 2 : 1),
                    Child = new TextBlock
                    {
                        Text = text, FontSize = current ? 13 : 11, FontWeight = FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = new SolidColorBrush(current ? Color.FromRgb(6,28,34) : col)
                    }
                };
                Canvas.SetLeft(marker, sx - size/2);
                Canvas.SetTop(marker, sy - size/2);
                _overlayCanvas.Children.Add(marker);
                placed.Add(new Rect(sx - size/2, sy - size/2, size, size));
                continue;
            }

            double estW = text.Length * 9.5 + 16;
            double estH = 19;
            var rect = new Rect(sx - estW * 0.5, sy - estH * 0.5, estW, estH);
            if (_guided)
            {
                if (_shot != 1)
                {
                    bool mic = text.Contains("测点");
                    bool sub = text.Contains("低音");
                    rect.X += (mic ? 1 : sub ? -1 : sx < w / 2 ? -1 : 1) * (0.5 * estW + (sub ? 68 : 38));
                    rect.Y += mic ? (_shot == 2 ? 42 : -18) : sub ? (_shot == 2 ? -32 : 28) : -34;
                    rect.Y = Math.Clamp(rect.Y, 4, h - 25);
                }
                rect.X = Math.Clamp(rect.X, 3, Math.Max(3, w - estW - 3));
                while (rect.Y > 23 && placed.Any(pr => pr.IntersectsWith(rect))) rect.Y -= 22;
            }
            if (placed.Any(pr => pr.IntersectsWith(rect))) continue;
            placed.Add(rect);
            if (_guided && _shot != 1)
                _overlayCanvas.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = sx, Y1 = sy, X2 = rect.X + rect.Width / 2, Y2 = rect.Y + 9,
                    Stroke = new SolidColorBrush(col), Opacity = 0.68, StrokeThickness = 1.2
                });

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(205, 10, 18, 30)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(190, col.R, col.G, col.B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 10.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(col)
                }
            };
            Canvas.SetLeft(badge, rect.X);
            Canvas.SetTop(badge, rect.Y);
            _overlayCanvas.Children.Add(badge);
        }
    }

    private static Material MakeMat(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        var m = new DiffuseMaterial(b);
        m.Freeze();
        return m;
    }

    private static MeshGeometry3D CreateQuad(Point3D p0, Point3D p1, Point3D p2, Point3D p3)
    {
        var m = new MeshGeometry3D();
        m.Positions.Add(p0); m.Positions.Add(p1); m.Positions.Add(p2); m.Positions.Add(p3);
        m.TriangleIndices.Add(0); m.TriangleIndices.Add(1); m.TriangleIndices.Add(2);
        m.TriangleIndices.Add(0); m.TriangleIndices.Add(2); m.TriangleIndices.Add(3);
        return m;
    }

    private void AddBox(Point3D center, double w, double h, double d, double yawDeg, Color color, DragTargetKind pickKind = DragTargetKind.None, string pickId = "")
    {
        double hx = w * 0.5, hy = h * 0.5, hz = d * 0.5;
        var pts = new[]
        {
            new Point3D(-hx,-hy,-hz), new Point3D(hx,-hy,-hz), new Point3D(hx,hy,-hz), new Point3D(-hx,hy,-hz),
            new Point3D(-hx,-hy, hz), new Point3D(hx,-hy, hz), new Point3D(hx,hy, hz), new Point3D(-hx,hy, hz)
        };
        var rad = yawDeg * Math.PI / 180.0;
        double s = Math.Sin(rad), c = Math.Cos(rad);
        var mesh = new MeshGeometry3D();
        foreach (var p in pts)
        {
            double rx = p.X * c + p.Z * s;
            double rz = -p.X * s + p.Z * c;
            mesh.Positions.Add(new Point3D(center.X + rx, center.Y + p.Y, center.Z + rz));
        }
        int[] tris =
        {
            0,2,1, 0,3,2, 4,5,6, 4,6,7,
            0,1,5, 0,5,4, 2,3,7, 2,7,6,
            0,4,7, 0,7,3, 1,2,6, 1,6,5
        };
        foreach (int t in tris) mesh.TriangleIndices.Add(t);
        var mat = MakeMat(color);
        var gm = new GeometryModel3D(mesh, mat) { BackMaterial = mat };
        _scene.Children.Add(gm);
        if (pickKind != DragTargetKind.None)
            _pickMap[gm] = (pickKind, pickId);
    }

    private void AddBeam(Point3D a, Point3D b, double thickness, Color color)
    {
        var v = b - a;
        double len = v.Length;
        if (len < 0.02) return;
        var dir = v; dir.Normalize();
        var up = Math.Abs(dir.Y) > 0.9 ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        var side = Vector3D.CrossProduct(dir, up); side.Normalize();
        var ortho = Vector3D.CrossProduct(side, dir); ortho.Normalize();
        double t = thickness * 0.5;
        var mesh = new MeshGeometry3D();
        Point3D P(Point3D c, Vector3D o1, Vector3D o2) => c + o1 + o2;
        mesh.Positions.Add(P(a, side * t, ortho * t));
        mesh.Positions.Add(P(a, -side * t, ortho * t));
        mesh.Positions.Add(P(a, -side * t, -ortho * t));
        mesh.Positions.Add(P(a, side * t, -ortho * t));
        mesh.Positions.Add(P(b, side * t, ortho * t));
        mesh.Positions.Add(P(b, -side * t, ortho * t));
        mesh.Positions.Add(P(b, -side * t, -ortho * t));
        mesh.Positions.Add(P(b, side * t, -ortho * t));
        int[] tris = { 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 };
        foreach (int idx in tris) mesh.TriangleIndices.Add(idx);
        var mat = MakeMat(color);
        _scene.Children.Add(new GeometryModel3D(mesh, mat) { BackMaterial = mat });
    }
}
