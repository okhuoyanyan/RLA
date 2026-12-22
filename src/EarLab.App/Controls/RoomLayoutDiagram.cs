using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EarLab.Dsp;

namespace EarLab.App.Controls;

/// <summary>
/// 交互式 2D 房间声学平面图：
/// - 任意多边形墙角可拖拽变形（支持 L 型、异形、标准矩形）
/// - 音箱按实际宽/深厘米缩放绘制（带倒相孔朝向标）并可鼠标直接拖动，实时显示与墙面距离 (cm)
/// - 皇帝位可拖动，实时通过镜像声源法绘制第一反射点并标记「吸音」与「扩散」
/// - 点击音箱图标触发发声核对
/// </summary>
public sealed class RoomLayoutDiagram : FrameworkElement
{
    private SpeakerLayoutSpec _layout = SpeakerLayoutLibrary.Find("2.1");
    private RoomConfig _room = new();
    private string? _activeChannelId;
    private string? _hoverChannelId;
    private int _hoverVertexIdx = -1;
    private bool _hoverListener;

    private enum DragKind { None, Speaker, Listener, Vertex, Obstacle, ObstacleResize }
    private enum ObsHandle { None = -1, TL, TR, BR, BL, Left, Right, Top, Bottom }
    private DragKind _dragKind = DragKind.None;
    private string _dragChannelId = "";
    private string _dragObstacleId = "";
    private ObsHandle _dragObsHandle = ObsHandle.None;
    private double _dragObsAnchorLeft, _dragObsAnchorRight, _dragObsAnchorTop, _dragObsAnchorBottom;
    private int _dragVertexIdx = -1;
    private string? _hoverObstacleId;
    private ObsHandle _hoverObsHandle = ObsHandle.None;
    private Point _mouseDownPt;
    private bool _movedDuringDrag;

    private double _scale, _originX, _originY;
    private readonly List<(SpeakerChannelSpec Channel, Point Center, double Radius)> _speakerHits = new();
    private readonly List<(RoomObstacle Obs, Rect Bounds)> _obstacleHits = new();
    private readonly List<(RoomObstacle Obs, ObsHandle Handle, Point Center)> _obsHandleHits = new();
    private readonly List<(RoomObstacle Obs, ObsHandle Handle, Point A, Point B)> _obsEdgeHits = new();
    private readonly List<(int Index, Point Center)> _vertexHits = new();
    private readonly List<(int WallIndex, Point A, Point B, double LengthM)> _wallSegHits = new();
    private readonly List<(int WallIndex, Rect LabelRect, double LengthM)> _wallLabelHits = new();
    private readonly List<Rect> _labelBounds = new();
    private Point _listenerPt;
    private double[,]? _cachedHeatmapRef;
    private System.Windows.Media.Imaging.WriteableBitmap? _heatmapBmp;

    public bool ShowReflections { get; set; } = true;
    public bool ShowWallClearances { get; set; } = true;
    public bool ShowPressureHeatmap { get; set; }
    public bool ShowXRayEllipses { get; set; } = true;
    public bool ShowScreenReference { get; set; }
    public string ReflectionGroupFilter { get; set; } = "MAINS"; // MAINS / FC / SURROUND / REAR / ALL
    public double[,]? PressureHeatmap { get; set; }
    public List<DetectedReflection> XRayReflections { get; set; } = new();
    public DetectedReflection? HighlightedReflection { get; set; }

    private readonly Typeface _typeface = new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _bold = new(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public event Action<SpeakerChannelSpec>? ChannelClicked;
    public event Action? GeometryChanged;
    public event Action<SpeakerToeInMode, double>? ToeInChangeRequested;
    public event Action? OptimizeRequested;
    public event Action? ToggleHeatmapRequested;
    public event Action? ToggleRefsRequested;

    public RoomLayoutDiagram()
    {
        ClipToBounds = true;
    }

    public void UpdateDiagram(SpeakerLayoutSpec layout, RoomConfig room, string? activeChannelId = null)
    {
        _layout = layout;
        _room = room;
        _activeChannelId = activeChannelId;
        RoomGeometryEngine.EnsureInitialized(_room, _layout);
        InvalidateVisual();
    }

    public void SetActiveChannel(string? channelId)
    {
        _activeChannelId = channelId;
        InvalidateVisual();
    }

    private Point ToPx(RoomVertex v) => new(_originX + v.X * _scale, _originY + v.Y * _scale);
    private RoomVertex ToMeters(Point p) => new((p.X - _originX) / Math.Max(1, _scale), (p.Y - _originY) / Math.Max(1, _scale));

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 160 || h < 160) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        RoomGeometryEngine.EnsureInitialized(_room, _layout);
        _speakerHits.Clear();
        _obstacleHits.Clear();
        _obsHandleHits.Clear();
        _obsEdgeHits.Clear();
        _vertexHits.Clear();
        _wallSegHits.Clear();
        _wallLabelHits.Clear();

        var bg = new SolidColorBrush(Color.FromRgb(10, 17, 29)); bg.Freeze();
        var roomFill = new SolidColorBrush(Color.FromRgb(14, 24, 41)); roomFill.Freeze();
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(22, 37, 58)), 0.75); gridPen.Freeze();
        var wallPen = new Pen(new SolidColorBrush(Color.FromRgb(74, 110, 152)), 2.4) { LineJoin = PenLineJoin.Round }; wallPen.Freeze();
        var textSoft = new SolidColorBrush(Color.FromRgb(166, 189, 214)); textSoft.Freeze();
        var textMute = new SolidColorBrush(Color.FromRgb(115, 138, 170)); textMute.Freeze();

        var cyan = Color.FromRgb(55, 214, 230);
        var green = Color.FromRgb(111, 227, 161);
        var gold = Color.FromRgb(244, 199, 89);
        var red = Color.FromRgb(255, 123, 134);
        var cyanBrush = new SolidColorBrush(cyan); cyanBrush.Freeze();
        var greenBrush = new SolidColorBrush(green); greenBrush.Freeze();
        var goldBrush = new SolidColorBrush(gold); goldBrush.Freeze();

        dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, w, h), 8, 8);

        _labelBounds.Clear();
        var annotations = new List<(Point Anchor, Vector Direction, FormattedText Text)>();
        // 预留完整的双行墙面标注和底部图例。小窗口仍保留足够的房间拖动区域。
        double side = ShowReflections ? Math.Clamp((w - 160) / 2, 48, 98) : 56;
        double padL = side, padR = side, padT = ShowReflections ? 54 : 30, padB = padT + 24;
        double availW = Math.Max(80, w - padL - padR);
        double availH = Math.Max(80, h - padT - padB);
        double roomW = Math.Max(2.0, _room.RoomWidthM);
        double roomL = Math.Max(2.0, _room.RoomLengthM);
        _scale = Math.Min(availW / roomW, availH / roomL);
        _originX = padL + (availW - roomW * _scale) / 2;
        _originY = padT + (availH - roomL * _scale) / 2;

        // 绘制多边形地板与 1m 网格
        var polyGeo = new StreamGeometry();
        using (var ctx = polyGeo.Open())
        {
            for (int i = 0; i < _room.Polygon.Count; i++)
            {
                var pt = ToPx(_room.Polygon[i]);
                if (i == 0) ctx.BeginFigure(pt, true, true);
                else ctx.LineTo(pt, true, true);
            }
        }
        polyGeo.Freeze();

        dc.PushClip(polyGeo);
        dc.DrawGeometry(roomFill, null, polyGeo);
        // 低频驻波声压热力图叠加层（WriteableBitmap 缓存，避免每帧新建上千个画刷！）
        if (ShowPressureHeatmap && PressureHeatmap != null)
        {
            int rows = PressureHeatmap.GetLength(0);
            int cols = PressureHeatmap.GetLength(1);
            if (!ReferenceEquals(_cachedHeatmapRef, PressureHeatmap) || _heatmapBmp == null || _heatmapBmp.PixelWidth != cols || _heatmapBmp.PixelHeight != rows)
            {
                _cachedHeatmapRef = PressureHeatmap;
                _heatmapBmp = BuildHeatmapBitmap(PressureHeatmap, cols, rows);
            }
            dc.DrawImage(_heatmapBmp, new Rect(_originX, _originY, roomW * _scale, roomL * _scale));
        }
        for (double xm = 0.5; xm < roomW; xm += 0.5)
        {
            double x = _originX + xm * _scale;
            var pen = Math.Abs(xm - Math.Round(xm)) < 0.01 ? gridPen : new Pen(new SolidColorBrush(Color.FromRgb(18, 30, 48)), 0.5);
            pen.Freeze();
            dc.DrawLine(pen, new Point(x, _originY), new Point(x, _originY + roomL * _scale));
        }
        for (double ym = 0.5; ym < roomL; ym += 0.5)
        {
            double y = _originY + ym * _scale;
            var pen = Math.Abs(ym - Math.Round(ym)) < 0.01 ? gridPen : new Pen(new SolidColorBrush(Color.FromRgb(18, 30, 48)), 0.5);
            pen.Freeze();
            dc.DrawLine(pen, new Point(_originX, y), new Point(_originX + roomW * _scale, y));
        }
        dc.Pop();

        // 墙线 + 每面墙精确米数标签
        dc.DrawGeometry(null, wallPen, polyGeo);
        for (int i = 0; i < _room.Polygon.Count; i++)
        {
            var a = _room.Polygon[i];
            var b = _room.Polygon[(i + 1) % _room.Polygon.Count];
            var pa = ToPx(a);
            var pb = ToPx(b);
            double edgeLen = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            double mx = 0.5 * (pa.X + pb.X), my = 0.5 * (pa.Y + pb.Y);
            double nx = -(pb.Y - pa.Y), ny = (pb.X - pa.X);
            double nlen = Math.Max(1, Math.Sqrt(nx * nx + ny * ny));
            nx /= nlen; ny /= nlen;
            // 外推标注位置
            var midMeters = new RoomVertex(0.5 * (a.X + b.X), 0.5 * (a.Y + b.Y));
            var outProbe = new RoomVertex(midMeters.X + nx * 0.1, midMeters.Y + ny * 0.1);
            if (RoomGeometryEngine.IsInsidePolygon(outProbe, _room.Polygon)) { nx = -nx; ny = -ny; }

            var lenTxt = Txt($"{edgeLen:0.00} m", 11.5, textSoft, dpi, true);
            var labelPos = new Point(mx + nx * 30 - lenTxt.Width / 2, my + ny * 14 - lenTxt.Height / 2);
            _labelBounds.Add(new Rect(labelPos.X-3,labelPos.Y-2,lenTxt.Width+6,lenTxt.Height+4));
            dc.DrawText(lenTxt, labelPos);
            _wallSegHits.Add((i, pa, pb, edgeLen));
            _wallLabelHits.Add((i, new Rect(labelPos.X - 6, labelPos.Y - 4, lenTxt.Width + 12, lenTxt.Height + 8), edgeLen));
        }

        // 可选：前墙电视/幕布参考示意（纯 Hi-Fi / 桌面场景默认隐藏，避免莫名横条）
        if (ShowScreenReference)
        {
            double tvW = Math.Min(roomW * _scale * 0.38, 160);
            var tvRect = new Rect(_originX + roomW * _scale * 0.5 - tvW / 2, _originY + 5, tvW, 6);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(28, 52, 78)), new Pen(cyanBrush, 1.0), tvRect, 2, 2);
            var tvTxt = Txt("电视/幕布", 9.5, new SolidColorBrush(Color.FromArgb(180, 55, 214, 230)), dpi, false);
            dc.DrawText(tvTxt, new Point(tvRect.X + (tvRect.Width - tvTxt.Width) * 0.5, tvRect.Bottom + 2));
        }

        // 可拖拽墙角顶点手柄
        for (int i = 0; i < _room.Polygon.Count; i++)
        {
            var vp = ToPx(_room.Polygon[i]);
            _vertexHits.Add((i, vp));
            _labelBounds.Add(new Rect(vp.X-7,vp.Y-7,14,14));
            bool activeV = _dragKind == DragKind.Vertex && _dragVertexIdx == i || _hoverVertexIdx == i;
            var vFill = new SolidColorBrush(activeV ? cyan : Color.FromRgb(26, 48, 72)); vFill.Freeze();
            var vPen = new Pen(activeV ? Brushes.White : cyanBrush, activeV ? 2.0 : 1.2); vPen.Freeze();
            dc.DrawRectangle(vFill, vPen, new Rect(vp.X - 4.5, vp.Y - 4.5, 9, 9));
            if (activeV)
            {
                double ang = RoomGeometryEngine.ComputeCornerAngleDeg(_room.Polygon, i);
                var at = Txt($"{ang:0.0}°", 9.5, cyanBrush, dpi, true);
                dc.DrawText(at, new Point(vp.X + 8, vp.Y - at.Height - 4));
            }
        }

        // 若开启主箱对称联调，画出听音中轴对称虚线
        if (_room.LinkStereoSymmetry && _room.SpeakerPositions.ContainsKey("FL") && _room.SpeakerPositions.ContainsKey("FR"))
        {
            double axisX = _originX + (_room.RoomWidthM * 0.5 + _room.ListenerOffsetX) * _scale;
            var symPen = new Pen(new SolidColorBrush(Color.FromArgb(60, 55, 214, 230)), 1.0)
            {
                DashStyle = new DashStyle(new double[] { 4, 5 }, 0)
            };
            symPen.Freeze();
            dc.DrawLine(symPen, new Point(axisX, _originY + 8), new Point(axisX, _originY + roomL * _scale - 8));
        }

        // 皇帝位位置
        var listenerM = RoomGeometryEngine.GetListenerPosition(_room);
        _listenerPt = ToPx(listenerM);

        // 距后墙 38%（即距前墙 62%）黄金听音线，与一键寻优器完全一致，避开正中 50% 驻波坑！
        double optY = _originY + _room.RoomLengthM * 0.62 * _scale;
        var optPen = new Pen(new SolidColorBrush(Color.FromArgb(65, 111, 227, 161)), 1.0) { DashStyle = new DashStyle(new double[] { 6, 4 }, 0) };
        optPen.Freeze();
        dc.DrawLine(optPen, new Point(_originX + 10, optY), new Point(_originX + roomW * _scale - 10, optY));
        var optTxt = Txt("听音参考线 · 距后墙 38%", 10.5, new SolidColorBrush(Color.FromArgb(190, 111, 227, 161)), dpi, true);
        double optLeft = Math.Clamp(_listenerPt.X - optTxt.Width / 2, 3, w - optTxt.Width - 3);
        double optTop = optY - optTxt.Height - (Math.Abs(optY - _listenerPt.Y) < 24 ? 20 : 3);
        dc.DrawText(optTxt, new Point(optLeft, optTop));
        _labelBounds.Add(new Rect(optLeft, optTop, optTxt.Width, optTxt.Height));

        // 声学 X 光：基于实测 ETC 脉冲峰画真实声程椭圆轨迹（以音箱和麦克风为两焦点）
        if (ShowXRayEllipses && XRayReflections.Count > 0)
        {
            foreach (var xr in XRayReflections)
            {
                string srcId = string.IsNullOrEmpty(xr.ChannelId) ? "FL" : xr.ChannelId;
                if (!_room.SpeakerPositions.TryGetValue(srcId, out var srcM))
                {
                    if (!_room.SpeakerPositions.TryGetValue("FL", out srcM)) continue;
                }
                var ellPts = RoomImpulseAnalysis.ComputeEchoEllipsePoints(srcM, listenerM, xr.PathDiffM, 88);
                if (ellPts.Count < 8) continue;
                bool isSel = HighlightedReflection != null &&
                             Math.Abs(HighlightedReflection.TimeMs - xr.TimeMs) < 0.05 &&
                             string.Equals(HighlightedReflection.ChannelId, xr.ChannelId, StringComparison.OrdinalIgnoreCase);
                Color ec = xr.Severity == "Critical" ? red : xr.Severity == "Warning" ? gold : cyan;
                byte alpha = isSel ? (byte)235 : (byte)115;
                var ePen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, ec.R, ec.G, ec.B)), isSel ? 2.4 : 1.3)
                {
                    DashStyle = isSel ? DashStyles.Solid : new DashStyle(new double[] { 5, 3 }, 0)
                };
                ePen.Freeze();
                var eg = new StreamGeometry();
                using (var ctx = eg.Open())
                {
                    for (int i = 0; i < ellPts.Count; i++)
                    {
                        var ep = ToPx(ellPts[i]);
                        if (i == 0) ctx.BeginFigure(ep, false, true);
                        else ctx.LineTo(ep, true, false);
                    }
                }
                eg.Freeze();
                dc.PushClip(polyGeo);
                dc.DrawGeometry(null, ePen, eg);
                dc.Pop();

                if (isSel || xr.Severity == "Critical")
                {
                    var labelAnchor = ellPts.OrderBy(p => p.Y).FirstOrDefault(p => RoomGeometryEngine.IsInsidePolygon(p, _room.Polygon)) ?? ellPts[0];
                    var lp = ToPx(labelAnchor);
                    var xt = Txt($"+{xr.TimeMs:0.0}ms ({xr.LevelDb:0.0}dB)", 9, new SolidColorBrush(ec), dpi, isSel);
                    dc.DrawText(xt, new Point(Math.Clamp(lp.X - xt.Width / 2, _originX + 4, _originX + roomW * _scale - xt.Width - 4), Math.Max(_originY + 6, lp.Y + 2)));
                }
            }
        }

        // 第一反射点声线 & 吸音/扩散标识（按声道组筛选，避免多声道线条混乱！）
        if (ShowReflections)
        {
            bool MatchesRefFilter(string cid) => ReflectionGroupFilter switch
            {
                "ALL" => true,
                "FC" => cid == "FC",
                "SURROUND" => cid is "SL" or "SR",
                "REAR" => cid is "SBL" or "SBR",
                _ => cid is "FL" or "FR"
            };
            var refs = RoomGeometryEngine.ComputeFirstReflections(_room, _layout)
                .Where(r => MatchesRefFilter(r.SourceChannelId)).ToList();
            foreach (var r in refs)
            {
                if (r.WallIndex == -1)
                {
                    // 天花板反射投影标（柔和虚圆点）
                    var cPt = ToPx(new RoomVertex(r.HitX, r.HitY));
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(130, 55, 214, 230)), new Pen(cyanBrush, 1.0), cPt, 5, 5);
                    var ct = Txt("顶·吸音云", 10.5, cyanBrush, dpi, true);
                    annotations.Add((cPt, new Vector(0,1), ct));
                    continue;
                }
                if (r.WallIndex == -3)
                {
                    // 地面 / 桌面第一反射点（提示铺设厚羊毛地毯 / 桌面吸音垫）
                    var gPt = ToPx(new RoomVertex(r.HitX, r.HitY));
                    var amber = Color.FromRgb(235, 148, 86);
                    var amberBrush = new SolidColorBrush(amber); amberBrush.Freeze();
                    var gPen = new Pen(amberBrush, 1.2) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) }; gPen.Freeze();
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(55, amber.R, amber.G, amber.B)), gPen,
                        new Rect(gPt.X - 10, gPt.Y - 6, 20, 12), 3, 3);
                    string gTxtStr = r.WallLabel == "桌面" ? "桌面·吸音垫" : "地毯·吸音";
                    var gt = Txt(gTxtStr, 10.0, amberBrush, dpi, true);
                    annotations.Add((gPt, new Vector(0,-1), gt));
                    continue;
                }

                if (!_room.SpeakerPositions.TryGetValue(r.SourceChannelId, out var spkM)) continue;
                bool isMainCh = r.SourceChannelId is "FL" or "FR";
                var spkPx = ToPx(spkM);
                var hitPx = ToPx(new RoomVertex(r.HitX, r.HitY));
                bool isDiff = r.Treatment == TreatmentKind.Diffusion;
                Color rc = isDiff ? gold : green;
                var rayPen = new Pen(new SolidColorBrush(Color.FromArgb(isMainCh ? (byte)125 : (byte)65, rc.R, rc.G, rc.B)), isMainCh ? 1.2 : 0.85)
                {
                    DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
                };
                rayPen.Freeze();
                dc.DrawLine(rayPen, spkPx, hitPx);
                dc.DrawLine(rayPen, hitPx, _listenerPt);

                var mFill = new SolidColorBrush(Color.FromArgb(isMainCh ? (byte)225 : (byte)165, rc.R, rc.G, rc.B)); mFill.Freeze();
                var mPen = new Pen(Brushes.White, isMainCh ? 1.2 : 0.8); mPen.Freeze();
                string tag = isDiff ? "扩散" : "吸音";
                if (isDiff)
                {
                    double sz = isMainCh ? 13 : 10;
                    dc.DrawRectangle(mFill, mPen, new Rect(hitPx.X - sz * 0.5, hitPx.Y - sz * 0.5, sz, sz));
                }
                else dc.DrawEllipse(mFill, mPen, hitPx, isMainCh ? 6 : 4.8, isMainCh ? 6 : 4.8);
                _labelBounds.Add(new Rect(hitPx.X-8,hitPx.Y-8,16,16));
                if (r.WallIndex < 0 || r.WallIndex >= _room.Polygon.Count)
                {
                    annotations.Add((hitPx, new Vector(0,1), Txt($"{r.WallLabel}·{tag}",10.5,new SolidColorBrush(rc),dpi,true)));
                    continue;
                }

                // 以实际命中的墙段为准。斜墙也沿墙度量，凹角房间不能按房间中线猜方位。
                var a = _room.Polygon[r.WallIndex];
                var b = _room.Polygon[(r.WallIndex+1) % _room.Polygon.Count];
                var edge = new Vector(b.X-a.X, b.Y-a.Y);
                if (edge.Length < 1e-6) continue;
                double along = Math.Clamp(Vector.Multiply(new Vector(r.HitX-a.X,r.HitY-a.Y),edge) / edge.Length,0,edge.Length);
                bool fromA = Math.Abs(along-edge.Length/2) < 1e-6
                    ? (Math.Abs(edge.Y) > Math.Abs(edge.X) ? a.Y < b.Y : a.X < b.X)
                    : along < edge.Length/2;
                double distance = fromA ? along : edge.Length-along;
                var start = fromA ? a : b;
                var end = fromA ? b : a;
                bool vertical = Math.Abs(edge.Y) > Math.Abs(edge.X);
                string corner = vertical ? (start.Y < end.Y ? "前" : "后") : (start.X < end.X ? "左" : "右");
                if (vertical && isMainCh && !isDiff)
                {
                    double facing = _room.EffectiveFacingAngleDeg(r.SourceChannelId, spkM, listenerM);
                    double ray = Math.Atan2(r.HitX-spkM.X,r.HitY-spkM.Y) * 180 / Math.PI;
                    double angle = Math.Abs(Math.IEEERemainder(ray-facing,360));
                    if (angle >= 55) tag += "(弱)";
                    else if (angle <= 35) tag += "(强)";
                }
                var normal = new Vector(-edge.Y,edge.X);
                normal.Normalize();
                if (RoomGeometryEngine.IsInsidePolygon(new RoomVertex((a.X+b.X)/2+normal.X*0.01,(a.Y+b.Y)/2+normal.Y*0.01),_room.Polygon))
                    normal = -normal;
                var dimPen = new Pen(new SolidColorBrush(Color.FromArgb(128,rc.R,rc.G,rc.B)),1) { DashStyle = DashStyles.Dot };
                dc.DrawLine(dimPen,ToPx(start)+normal*6,hitPx+normal*6);
                string prefix = ReflectionGroupFilter == "ALL" || !isMainCh ? r.SourceChannelId + " · " : "";
                var label = Txt($"{prefix}{tag}\n距{corner}角 {distance:0.00}m",10.5,new SolidColorBrush(rc),dpi,true);
                annotations.Add((hitPx,normal,label));
            }
        }

        // 皇帝位沙发 + 麦中心点
        bool listHi = _hoverListener || _dragKind == DragKind.Listener;
        var sofaFill = new SolidColorBrush(listHi ? Color.FromRgb(26, 62, 88) : Color.FromRgb(24, 42, 66)); sofaFill.Freeze();
        var sofaPen = new Pen(listHi ? Brushes.White : cyanBrush, listHi ? 2.0 : 1.3); sofaPen.Freeze();
        dc.DrawRoundedRectangle(sofaFill, sofaPen, new Rect(_listenerPt.X - 28, _listenerPt.Y - 10, 56, 22), 6, 6);
        dc.DrawEllipse(cyanBrush, new Pen(Brushes.White, 1.2), _listenerPt, 5, 5);
        var micLbl = Txt(roomW * _scale >= 270
            ? $"皇帝位 (距前 {listenerM.Y:0.00}m · 耳高 {_room.ListenerEarHeightM * 100:0}cm)"
            : roomW * _scale < 205 ? $"距前 {listenerM.Y:0.00}m\n耳高 {_room.ListenerEarHeightM * 100:0}cm"
            : $"距前 {listenerM.Y:0.00}m · 耳高 {_room.ListenerEarHeightM * 100:0}cm", 11.5, cyanBrush, dpi, true);
        var micPos = new Point(Math.Clamp(_listenerPt.X-micLbl.Width/2,3,Math.Max(3,w-micLbl.Width-3)),_listenerPt.Y+15);
        dc.DrawText(micLbl, micPos);
        _labelBounds.Add(new Rect(micPos.X,micPos.Y,micLbl.Width,micLbl.Height));
        _labelBounds.Add(new Rect(_listenerPt.X-28,_listenerPt.Y-10,56,22));

        // 绘制家具 / 器材架 / 茶几障碍物（支持拖拽移动与遮挡红框标亮）
        var sim = RoomGeometryEngine.SimulatePlacement(_room, _layout);
        foreach (var obs in _room.Obstacles)
        {
            var cp = ToPx(new RoomVertex(obs.CenterX, obs.CenterY));
            double ow = Math.Max(22, obs.WidthM * _scale);
            double od = Math.Max(18, obs.DepthM * _scale);
            var rect = new Rect(cp.X - ow * 0.5, cp.Y - od * 0.5, ow, od);
            _obstacleHits.Add((obs, rect));

            var alert = sim.ObstacleAlerts.FirstOrDefault(a => a.ObstacleId == obs.Id);
            bool blocked = alert?.DirectPathBlocked == true;
            bool bounce = alert?.TopReflectionRisk == true && alert?.Severity != AdviceSeverity.Good;
            bool isSupport = alert?.Severity == AdviceSeverity.Good && alert?.TopReflectionRisk == true;
            bool isHov = _hoverObstacleId == obs.Id || (_dragKind == DragKind.Obstacle && _dragObstacleId == obs.Id);

            Color oc = blocked ? red : bounce ? gold : isSupport ? cyan : Color.FromRgb(120, 146, 178);
            var oFill = new SolidColorBrush(Color.FromArgb((byte)(isHov ? 185 : isSupport ? 95 : 130), blocked ? (byte)95 : (byte)28, blocked ? (byte)28 : (byte)54, blocked ? (byte)38 : (byte)80));
            oFill.Freeze();
            var oPen = new Pen(new SolidColorBrush(isHov ? Colors.White : oc), isHov || blocked ? 2.0 : 1.3);
            oPen.Freeze();
            dc.DrawRoundedRectangle(oFill, oPen, rect, 5, 5);
            var oTxt = Txt($"{obs.Name} {obs.WidthM * 100:0}×{obs.DepthM * 100:0}cm\n高 {obs.HeightM * 100:0}cm", 11, new SolidColorBrush(oc), dpi, true);
            oTxt.TextAlignment = TextAlignment.Center;
            dc.DrawText(oTxt, new Point(cp.X - oTxt.Width / 2, cp.Y - oTxt.Height / 2));

            // 4 条边可直接推动调整尺寸（贴墙端绝对锁定，零抽搐！）
            var edges = new[]
            {
                (ObsHandle.Left,   rect.TopLeft,    rect.BottomLeft),
                (ObsHandle.Right,  rect.TopRight,   rect.BottomRight),
                (ObsHandle.Top,    rect.TopLeft,    rect.TopRight),
                (ObsHandle.Bottom, rect.BottomLeft, rect.BottomRight)
            };
            foreach (var (eh, ea, eb) in edges)
            {
                _obsEdgeHits.Add((obs, eh, ea, eb));
                bool hiE = (_hoverObstacleId == obs.Id && _hoverObsHandle == eh) || (_dragKind == DragKind.ObstacleResize && _dragObstacleId == obs.Id && _dragObsHandle == eh);
                if (hiE)
                {
                    var ep = new Pen(new SolidColorBrush(cyan), 3.0); ep.Freeze();
                    dc.DrawLine(ep, ea, eb);
                }
            }

            // 4 个可直接拖拽拉伸大小的角手柄（锚定对角，零抽搐！）
            var corners = new[]
            {
                (ObsHandle.TL, rect.TopLeft),
                (ObsHandle.TR, rect.TopRight),
                (ObsHandle.BR, rect.BottomRight),
                (ObsHandle.BL, rect.BottomLeft)
            };
            foreach (var (ch, cpCorner) in corners)
            {
                _obsHandleHits.Add((obs, ch, cpCorner));
                bool hiC = isHov || (_hoverObstacleId == obs.Id && _hoverObsHandle == ch) || (_dragKind == DragKind.ObstacleResize && _dragObstacleId == obs.Id && _dragObsHandle == ch);
                var hf = new SolidColorBrush(hiC ? cyan : Color.FromArgb(170, 38, 66, 98)); hf.Freeze();
                var hp = new Pen(new SolidColorBrush(hiC ? Colors.White : oc), 1.0); hp.Freeze();
                dc.DrawRectangle(hf, hp, new Rect(cpCorner.X - 3.5, cpCorner.Y - 3.5, 7, 7));
            }
        }

        // 绘制所有音箱（按实际箱体尺寸缩放 + 倒相孔标识 + 实时离墙虚线标尺）
        double depthM = Math.Clamp(_room.SpeakerDepthCm, 10, 90) / 100.0;
        double widthM = Math.Clamp(_room.SpeakerWidthCm, 10, 90) / 100.0;
        foreach (var ch in _layout.Channels)
        {
            if (!_room.SpeakerPositions.TryGetValue(ch.Id, out var posM)) continue;
            var spkPt = ToPx(posM);
            bool isActive = string.Equals(_activeChannelId, ch.Id, StringComparison.OrdinalIgnoreCase);
            bool isHover = string.Equals(_hoverChannelId, ch.Id, StringComparison.OrdinalIgnoreCase)
                           || (_dragKind == DragKind.Speaker && string.Equals(_dragChannelId, ch.Id, StringComparison.OrdinalIgnoreCase));

            // 距离听音位线
            var distLinePen = new Pen(new SolidColorBrush(isActive || isHover ? cyan : Color.FromArgb(80, 120, 155, 195)), isHover ? 1.5 : 1.0)
            {
                DashStyle = new DashStyle(new double[] { 3, 3 }, 0)
            };
            distLinePen.Freeze();
            dc.DrawLine(distLinePen, _listenerPt, spkPt);

            // 实时墙距虚线：正拖/悬停或主箱始终标出最近两面墙的距离
            if (ShowWallClearances && (isHover || isActive || ch.Id is "FL" or "FR" or "LFE"))
            {
                var walls = RoomGeometryEngine.AllWallClearances(posM, _room.Polygon)
                    .OrderBy(x => x.DistanceM).Take(2).ToList();
                foreach (var wl in walls)
                {
                    if (wl.DistanceM > 2.2 && !isHover) continue;
                    var wPt = ToPx(wl.ClosestPoint);
                    double netCm = Math.Max(0, (wl.DistanceM - depthM * 0.5) * 100.0);
                    bool isFrontOrBackRule = wl.WallLabel.Contains("前") || wl.WallLabel.Contains("后");
                    bool danger = ch.Id is "FL" or "FR" && isFrontOrBackRule && _room.PortLocation == BassPortLocation.Rear && netCm < 16;
                    var wBrush = new SolidColorBrush(danger ? red : Color.FromRgb(244, 199, 89));
                    wBrush.Freeze();
                    var wPen = new Pen(wBrush, 1.1) { DashStyle = new DashStyle(new double[] { 2, 2 }, 0) };
                    wPen.Freeze();
                    dc.DrawLine(wPen, spkPt, wPt);
                    bool isFrontWall = wl.WallLabel.Contains("前") && ch.Id is "FL" or "FR";
                    string distText;
                    if (isFrontWall)
                    {
                        double baffleCm = (wl.DistanceM + depthM * 0.5) * 100.0;
                        string sep = w < 490 ? "\n" : " / ";
                        distText = $"中心{wl.DistanceM * 100:0}{sep}前面{baffleCm:0}" + (isHover ? $"{sep}后背{netCm:0}" : "") + "cm";
                    }
                    else
                    {
                        distText = $"{wl.DistanceM * 100:0}cm";
                    }
                    var wt = Txt(distText, 11, wBrush, dpi, true);
                    var center = new Point((spkPt.X+wPt.X)/2,(spkPt.Y+wPt.Y)/2);
                    annotations.Add((center,new Vector(),wt));
                }
            }

            if (isActive)
            {
                for (int wave = 1; wave <= 3; wave++)
                {
                    var wp = new Pen(new SolidColorBrush(Color.FromArgb((byte)(190 - wave * 45), cyan.R, cyan.G, cyan.B)), 1.7);
                    wp.Freeze();
                    dc.DrawEllipse(null, wp, spkPt, 15 + wave * 6, 15 + wave * 6);
                }
            }

            // 按比例与最小可点尺寸画音箱箱体 + 真实内拗朝向 + 倒相孔小灯
            double bw = Math.Max(26, widthM * _scale);
            double bd = Math.Max(24, depthM * _scale);
            double facingDeg = _room.EffectiveFacingAngleDeg(ch.Id, posM, listenerM);
            double angleDeg = -facingDeg; // WPF +Y 向下：正朝向(向右偏)对应逆时针(-angleDeg)

            // 主箱真实声轴指向线（直观看清 正向平行 0° vs 轻微内拗 15° vs 三角直指）
            if (ch.Id is "FL" or "FR")
            {
                double fRad = facingDeg * Math.PI / 180.0;
                double rayLen = Math.Min(92, Math.Max(46, 0.95 * _scale));
                var axisEnd = new Point(spkPt.X + Math.Sin(fRad) * rayLen, spkPt.Y + Math.Cos(fRad) * rayLen);
                var axisPen = new Pen(new SolidColorBrush(Color.FromArgb(145, cyan.R, cyan.G, cyan.B)), 1.3)
                {
                    DashStyle = new DashStyle(new double[] { 6, 4 }, 0)
                };
                axisPen.Freeze();
                dc.DrawLine(axisPen, spkPt, axisEnd);
            }

            Color borderC = ch.IsHeight ? gold : ch.IsSubwoofer ? Color.FromRgb(255, 168, 76) : Color.FromRgb(93, 183, 255);
            if (isActive || isHover) borderC = cyan;
            var fillB = new SolidColorBrush(isActive ? Color.FromRgb(18, 66, 86) : Color.FromRgb(18, 36, 58)); fillB.Freeze();
            var borderP = new Pen(new SolidColorBrush(borderC), isActive || isHover ? 2.2 : 1.5); borderP.Freeze();

            dc.PushTransform(new RotateTransform(angleDeg, spkPt.X, spkPt.Y));
            if (ch.IsSubwoofer)
            {
                double subM = Math.Clamp((_room.SubwooferSizeInches * 3.0 + 10.0) / 100.0, 0.25, 0.68);
                double s = Math.Max(26, subM * _scale);
                dc.DrawRoundedRectangle(fillB, borderP, new Rect(spkPt.X - s / 2, spkPt.Y - s / 2, s, s), 5, 5);
                dc.DrawEllipse(null, borderP, spkPt, s * 0.26, s * 0.26);
            }
            else if (ch.IsHeight)
            {
                dc.DrawEllipse(fillB, borderP, spkPt, 13, 13);
            }
            else
            {
                dc.DrawRoundedRectangle(fillB, borderP, new Rect(spkPt.X - bw / 2, spkPt.Y - bd / 2, bw, bd), 4, 4);
                // 高音单元朝听音位方向小圆
                dc.DrawEllipse(cyanBrush, null, new Point(spkPt.X, spkPt.Y + bd * 0.34), 2.5, 2.5);
                // 倒相孔小指示（后/前）
                if (_room.PortLocation == BassPortLocation.Rear)
                    dc.DrawEllipse(goldBrush, null, new Point(spkPt.X, spkPt.Y - bd * 0.36), 3.2, 2.2);
                else if (_room.PortLocation == BassPortLocation.Front)
                    dc.DrawEllipse(goldBrush, null, new Point(spkPt.X - bw * 0.22, spkPt.Y + bd * 0.34), 2.4, 2.4);
            }
            dc.Pop();

            var tagTxt = Txt(ch.ShortTag, ch.ShortTag.Length >= 3 ? 10 : 11.5, Brushes.White, dpi, true);
            dc.DrawText(tagTxt, new Point(spkPt.X - tagTxt.Width / 2, spkPt.Y - tagTxt.Height / 2 - 0.5));

            if (isHover || isActive)
            {
                double dL = _room.ChannelDistancesM.TryGetValue(ch.Id, out var dv) ? dv : ch.DefaultDistanceM;
                var infoT = Txt($"{ch.Name} · {dL:0.00}m", 9.5, cyanBrush, dpi, true);
                dc.DrawText(infoT, new Point(spkPt.X - infoT.Width / 2, spkPt.Y + bd / 2 + 4));
            }

            _speakerHits.Add((ch, spkPt, Math.Max(bw, bd) * 0.6 + 6));
        }

        foreach (var (channel,point,radius) in _speakerHits)
        {
            double size = channel.IsSubwoofer ? Math.Max(radius,(_room.SubwooferSizeInches*3+10)*_scale/200) : radius;
            _labelBounds.Add(new Rect(point.X-size,point.Y-size,2*size,2*size));
        }
        foreach (var item in _obstacleHits) _labelBounds.Add(item.Bounds);
        DrawAnnotations(dc,annotations,w,h);
        var legend = Txt(w >= 520 ? "● 绿 吸音    ■ 黄 扩散    ● 青 顶吸音     ·     双击墙长改尺寸    ·    右键改角度或加节点"
            : w >= 330 ? "● 绿 吸音    ■ 黄 扩散    ● 青 顶吸音    ·    双击墙长改尺寸" : "● 绿 吸音   ■ 黄 扩散   ● 青 顶吸音",10.5,textSoft,dpi);
        dc.DrawText(legend,new Point((w-legend.Width)/2,h-20));
    }

    private void DrawAnnotations(DrawingContext dc, List<(Point Anchor,Vector Direction,FormattedText Text)> labels, double width, double height)
    {
        var placed = new List<(Rect Box,FormattedText Text)>();
        var fill = new SolidColorBrush(Color.FromRgb(10,18,30));
        // 先安排墙面，再安排室内读数。始终以完整标签为单位，不单独丢弃距离行。
        foreach (var (anchor,dir,text) in labels.OrderByDescending(x => x.Direction.LengthSquared > 0 && x.Text.Text.Contains('\n')))
        {
            double w = Math.Ceiling(text.Width)+8, h = Math.Ceiling(text.Height)+3;
            double distance = dir.LengthSquared == 0 ? 0 : 10 + Math.Abs(dir.X)*w/2 + Math.Abs(dir.Y)*h/2;
            var target = anchor + distance*dir;
            var best = Rect.Empty;
            double min = double.PositiveInfinity;
            void Try(double x,double y)
            {
                var box = new Rect(Math.Clamp(x-w/2,3,Math.Max(3,width-w-3)),Math.Clamp(y-h/2,3,Math.Max(3,height-h-24)),w,h);
                double dx = box.X+w/2-target.X, dy = box.Y+h/2-target.Y;
                double cost = dx*dx+dy*dy+6*Math.Pow(dx*dir.X+dy*dir.Y,2);
                if (cost >= min) return;
                foreach (var existing in _labelBounds)
                {
                    var shared = Rect.Intersect(box,existing);
                    if (!shared.IsEmpty) cost += 1e6 + shared.Width*shared.Height*100;
                    if (cost >= min) return;
                }
                best = box;
                min = cost;
            }
            Try(target.X,target.Y);
            for (int i=1; i<=Math.Max(width,height)/6 && min >= (6*i)*(6*i); i++)
            {
                for (int j=-i; j<=i; j++)
                {
                    Try(target.X+6*j,target.Y-6*i);
                    Try(target.X+6*j,target.Y+6*i);
                    Try(target.X-6*i,target.Y+6*j);
                    Try(target.X+6*i,target.Y+6*j);
                }
            }
            _labelBounds.Add(Rect.Inflate(best,2,2));
            var endpoint = new Point(Math.Clamp(anchor.X,best.Left,best.Right),Math.Clamp(anchor.Y,best.Top,best.Bottom));
            if ((endpoint-anchor).Length > 4)
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(165,152,183,206)),1),anchor,endpoint);
            placed.Add((best,text));
        }
        foreach (var (box,text) in placed)
        {
            dc.DrawRoundedRectangle(fill,null,box,3,3);
            dc.DrawText(text,new Point(box.X+4,box.Y+1));
        }
    }

    private FormattedText Txt(string text, double size, Brush brush, double dpi, bool bold = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? _bold : _typeface, size, brush, dpi);

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        var p = e.GetPosition(this);
        var menu = new ContextMenu();

        // 1. 右键音箱：改朝向 / 播测试音 / 恢复默认位置
        foreach (var s in _speakerHits)
        {
            double dx = p.X - s.Center.X, dy = p.Y - s.Center.Y;
            if (dx * dx + dy * dy <= s.Radius * s.Radius)
            {
                var ch = s.Channel;
                var hdr = new MenuItem { Header = $"音箱：{ch.Name} ({ch.ShortTag})", IsEnabled = false };
                menu.Items.Add(hdr);
                menu.Items.Add(new Separator());
                var miPlay = new MenuItem { Header = "播放测试音确认接线" };
                miPlay.Click += (_, _) => ChannelClicked?.Invoke(ch);
                menu.Items.Add(miPlay);

                string? peer = RoomGeometryEngine.GetPeerChannelId(ch.Id);
                if (peer != null)
                {
                    var miMirror = new MenuItem { Header = $"镜像对齐到对侧 ({peer})" };
                    miMirror.Click += (_, _) =>
                    {
                        RoomGeometryEngine.MirrorSpeakerPair(_room, ch.Id);
                        InvalidateVisual();
                        GeometryChanged?.Invoke();
                    };
                    var miMirrorAll = new MenuItem { Header = "一键对齐所有左右成对音箱" };
                    miMirrorAll.Click += (_, _) =>
                    {
                        RoomGeometryEngine.AlignAllSymmetricPairs(_room);
                        InvalidateVisual();
                        GeometryChanged?.Invoke();
                    };
                    menu.Items.Add(miMirror);
                    menu.Items.Add(miMirrorAll);
                    menu.Items.Add(new Separator());
                }
                if (ch.Id is "FL" or "FR")
                {
                    var m0 = new MenuItem { Header = "朝向：正向平行 0°", IsChecked = _room.ToeInMode == SpeakerToeInMode.StraightForward };
                    m0.Click += (_, _) => ToeInChangeRequested?.Invoke(SpeakerToeInMode.StraightForward, 0);
                    var m15 = new MenuItem { Header = "朝向：轻微内拗 15°", IsChecked = _room.ToeInMode == SpeakerToeInMode.GentleIn15 };
                    m15.Click += (_, _) => ToeInChangeRequested?.Invoke(SpeakerToeInMode.GentleIn15, 15);
                    var mTri = new MenuItem { Header = "朝向：三角直指皇帝位", IsChecked = _room.ToeInMode == SpeakerToeInMode.EquilateralPointToListener };
                    mTri.Click += (_, _) => ToeInChangeRequested?.Invoke(SpeakerToeInMode.EquilateralPointToListener, 30);
                    var mCust = new MenuItem { Header = $"自定义内拗角度… (当前 {_room.ToeInDeg:0}°)" };
                    mCust.Click += (_, _) =>
                    {
                        if (PromptNumber("自定义内拗角度 (度)", "输入主箱向内偏转角度 (0°–55°)：", _room.ToeInDeg, out double deg))
                            ToeInChangeRequested?.Invoke(SpeakerToeInMode.Custom, Math.Clamp(deg, 0, 55));
                    };
                    menu.Items.Add(m0); menu.Items.Add(m15); menu.Items.Add(mTri); menu.Items.Add(mCust);
                }
                menu.IsOpen = true;
                e.Handled = true;
                return;
            }
        }

        // 2. 右键墙角顶点：删除节点
        foreach (var v in _vertexHits)
        {
            if ((p.X - v.Center.X) * (p.X - v.Center.X) + (p.Y - v.Center.Y) * (p.Y - v.Center.Y) <= 13 * 13)
            {
                int idx = v.Index;
                double curAng = RoomGeometryEngine.ComputeCornerAngleDeg(_room.Polygon, idx);
                var miAng = new MenuItem { Header = $"精确修改墙角夹角… (当前 {curAng:0.0}°)" };
                miAng.Click += (_, _) =>
                {
                    if (PromptNumber("修改墙角夹角 (°)", "输入此墙角内夹角（15°–175°，直角请填 90）：", curAng, out double target))
                    {
                        RoomGeometryEngine.SetCornerAngle(_room, idx, target);
                        InvalidateVisual();
                        GeometryChanged?.Invoke();
                    }
                };
                var miDel = new MenuItem { Header = "删除此墙角节点", IsEnabled = _room.Polygon.Count > 3 };
                miDel.Click += (_, _) =>
                {
                    if (RoomGeometryEngine.RemoveWallVertex(_room, idx))
                    {
                        InvalidateVisual();
                        GeometryChanged?.Invoke();
                    }
                };
                var miOrtho = new MenuItem { Header = "一键校正全部墙角为 90° 直角" };
                miOrtho.Click += (_, _) =>
                {
                    RoomGeometryEngine.OrthogonalizePolygon(_room);
                    InvalidateVisual();
                    GeometryChanged?.Invoke();
                };
                menu.Items.Add(miAng);
                menu.Items.Add(miOrtho);
                menu.Items.Add(new Separator());
                menu.Items.Add(miDel);
                menu.IsOpen = true;
                e.Handled = true;
                return;
            }
        }

        // 3. 右键皇帝位：快捷黄金纵深 / 居中
        if ((p.X - _listenerPt.X) * (p.X - _listenerPt.X) + (p.Y - _listenerPt.Y) * (p.Y - _listenerPt.Y) <= 32 * 32)
        {
            var m38 = new MenuItem { Header = "皇帝位设为黄金 38% 纵深" };
            m38.Click += (_, _) => { _room.ListenerFromFrontM = Math.Round(_room.RoomLengthM * 0.38, 2); InvalidateVisual(); GeometryChanged?.Invoke(); };
            var m62 = new MenuItem { Header = "皇帝位设为 62% 避坑位置" };
            m62.Click += (_, _) => { _room.ListenerFromFrontM = Math.Round(_room.RoomLengthM * 0.62, 2); InvalidateVisual(); GeometryChanged?.Invoke(); };
            var mCenter = new MenuItem { Header = "皇帝位水平居中" };
            mCenter.Click += (_, _) => { _room.ListenerOffsetX = 0; InvalidateVisual(); GeometryChanged?.Invoke(); };
            menu.Items.Add(m38); menu.Items.Add(m62); menu.Items.Add(mCenter);
            menu.IsOpen = true;
            e.Handled = true;
            return;
        }

        // 3b. 右键障碍物（茶几/器材架/书桌）：改高度 / 删除
        foreach (var o in _obstacleHits)
        {
            if (o.Bounds.Contains(p))
            {
                var obs = o.Obs;
                var miW = new MenuItem { Header = $"修改宽度… (当前 {obs.WidthM * 100:0} cm)" };
                miW.Click += (_, _) =>
                {
                    if (PromptNumber("修改家具宽度 (cm)", $"输入宽度（20–{_room.RoomWidthM * 100:0} cm）：", obs.WidthM * 100.0, out double wcm))
                    {
                        obs.WidthM = wcm / 100.0;
                        RoomGeometryEngine.ClampObstacleInside(obs, _room);
                        InvalidateVisual(); GeometryChanged?.Invoke();
                    }
                };
                var miD = new MenuItem { Header = $"修改深度/长度… (当前 {obs.DepthM * 100:0} cm)" };
                miD.Click += (_, _) =>
                {
                    if (PromptNumber("修改家具深度/长度 (cm)", $"输入深度（16–{_room.RoomLengthM * 100:0} cm）：", obs.DepthM * 100.0, out double dcm))
                    {
                        obs.DepthM = dcm / 100.0;
                        RoomGeometryEngine.ClampObstacleInside(obs, _room);
                        InvalidateVisual(); GeometryChanged?.Invoke();
                    }
                };
                var miH = new MenuItem { Header = $"修改高度… (当前 {obs.HeightM * 100:0} cm)" };
                miH.Click += (_, _) =>
                {
                    if (PromptNumber("修改家具高度 (cm)", $"输入高度（15–{(_room.RoomHeightM - 0.05) * 100:0} cm）：", obs.HeightM * 100.0, out double hcm))
                    {
                        obs.HeightM = hcm / 100.0;
                        RoomGeometryEngine.ClampObstacleInside(obs, _room);
                        InvalidateVisual(); GeometryChanged?.Invoke();
                    }
                };
                var miDel = new MenuItem { Header = $"删除「{obs.Name}」" };
                miDel.Click += (_, _) =>
                {
                    _room.Obstacles.Remove(obs);
                    InvalidateVisual();
                    GeometryChanged?.Invoke();
                };
                menu.Items.Add(miW); menu.Items.Add(miD); menu.Items.Add(miH);
                menu.Items.Add(new Separator()); menu.Items.Add(miDel);
                menu.IsOpen = true;
                e.Handled = true;
                return;
            }
        }

        // 4. 右键墙壁线段：添加节点 / 修改墙长 / 重置矩形
        foreach (var seg in _wallSegHits)
        {
            double d = DistPointToSegment(p, seg.A, seg.B);
            if (d <= 12)
            {
                int wIdx = seg.WallIndex;
                var clickMeters = ToMeters(p);
                var miAdd = new MenuItem { Header = "在此处添加墙角节点（拖拽成 L 型/异形）" };
                miAdd.Click += (_, _) =>
                {
                    RoomGeometryEngine.InsertWallVertex(_room, wIdx, clickMeters);
                    InvalidateVisual();
                    GeometryChanged?.Invoke();
                };
                var miLen = new MenuItem { Header = $"修改此墙长度… (当前 {seg.LengthM:0.00} m)" };
                miLen.Click += (_, _) => EditWallLength(wIdx, seg.LengthM);
                var miReset = new MenuItem { Header = "重置为标准矩形房间" };
                miReset.Click += (_, _) =>
                {
                    _room.RoomShapeId = "rect";
                    _room.Polygon = RoomGeometryEngine.BuildPresetPolygon("rect", _room.RoomWidthM, _room.RoomLengthM);
                    InvalidateVisual();
                    GeometryChanged?.Invoke();
                };
                menu.Items.Add(miAdd); menu.Items.Add(miLen); menu.Items.Add(new Separator()); menu.Items.Add(miReset);
                menu.IsOpen = true;
                e.Handled = true;
                return;
            }
        }

        // 5. 右键空白区域
        var mOpt = new MenuItem { Header = "一键寻优最佳摆位" };
        mOpt.Click += (_, _) => OptimizeRequested?.Invoke();
        var mHeat = new MenuItem { Header = "显示/隐藏低频驻波热力图", IsChecked = ShowPressureHeatmap };
        mHeat.Click += (_, _) => ToggleHeatmapRequested?.Invoke();
        var mRefs = new MenuItem { Header = "显示/隐藏第一反射点", IsChecked = ShowReflections };
        mRefs.Click += (_, _) => ToggleRefsRequested?.Invoke();
        menu.Items.Add(mOpt); menu.Items.Add(mHeat); menu.Items.Add(mRefs);
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void EditWallLength(int wallIndex, double currentLen)
    {
        if (PromptNumber("修改墙壁长度 (米)", "请输入该墙的目标长度（1.0–18.0 m）：", currentLen, out double target))
        {
            RoomGeometryEngine.SetWallLength(_room, wallIndex, target);
            InvalidateVisual();
            GeometryChanged?.Invoke();
        }
    }

    private static double DistPointToSegment(Point p, Point a, Point b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double lenSq = vx * vx + vy * vy;
        if (lenSq < 1e-4) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / lenSq, 0, 1);
        double px = a.X + vx * t, py = a.Y + vy * t;
        return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
    }

    private bool PromptNumber(string title, string prompt, double current, out double result) =>
        EarLab.App.Views.RlaDialog.PromptNumber(Window.GetWindow(this), title, prompt, current, out result);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        _mouseDownPt = p;
        _movedDuringDrag = false;

        // 0. 双击墙面长度数字直接编辑墙长！
        if (e.ClickCount == 2)
        {
            foreach (var wl in _wallLabelHits)
            {
                if (wl.LabelRect.Contains(p))
                {
                    EditWallLength(wl.WallIndex, wl.LengthM);
                    e.Handled = true;
                    return;
                }
            }
        }

        // 1. 先命中音箱
        foreach (var s in _speakerHits)
        {
            double dx = p.X - s.Center.X, dy = p.Y - s.Center.Y;
            if (dx * dx + dy * dy <= s.Radius * s.Radius)
            {
                _dragKind = DragKind.Speaker;
                _dragChannelId = s.Channel.Id;
                CaptureMouse();
                e.Handled = true;
                return;
            }
        }
        // 2. 命中皇帝位
        if ((p.X - _listenerPt.X) * (p.X - _listenerPt.X) + (p.Y - _listenerPt.Y) * (p.Y - _listenerPt.Y) <= 32 * 32)
        {
            _dragKind = DragKind.Listener;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        // 3a. 优先命中障碍物四角拉伸手柄，再命中四条边推动拉伸（锚定对边/对角，彻底杜绝贴墙抽搐！）
        foreach (var h in _obsHandleHits)
        {
            if (Math.Abs(p.X - h.Center.X) <= 8 && Math.Abs(p.Y - h.Center.Y) <= 8)
            {
                StartObstacleResize(h.Obs, h.Handle);
                e.Handled = true;
                return;
            }
        }
        var hitEdge = HitTestObstacleEdge(p);
        if (hitEdge.Obs != null)
        {
            StartObstacleResize(hitEdge.Obs, hitEdge.Handle);
            e.Handled = true;
            return;
        }
        // 3b. 命中家具/障碍物主体（拖动移动）
        foreach (var o in _obstacleHits)
        {
            if (o.Bounds.Contains(p))
            {
                _dragKind = DragKind.Obstacle;
                _dragObstacleId = o.Obs.Id;
                CaptureMouse();
                e.Handled = true;
                return;
            }
        }
        // 4. 命中墙角顶点
        foreach (var v in _vertexHits)
        {
            if (Math.Abs(p.X - v.Center.X) <= 10 && Math.Abs(p.Y - v.Center.Y) <= 10)
            {
                _dragKind = DragKind.Vertex;
                _dragVertexIdx = v.Index;
                CaptureMouse();
                e.Handled = true;
                return;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_dragKind != DragKind.None)
        {
            if (Math.Abs(p.X - _mouseDownPt.X) > 3 || Math.Abs(p.Y - _mouseDownPt.Y) > 3) _movedDuringDrag = true;
            var m = ToMeters(p);
            if (_dragKind == DragKind.Speaker && !string.IsNullOrEmpty(_dragChannelId))
            {
                var clamped = RoomGeometryEngine.ClampInside(m, _room.Polygon, 0.14);
                _room.SpeakerPositions[_dragChannelId] = new RoomVertex(Math.Round(clamped.X, 2), Math.Round(clamped.Y, 2));
                if (_room.LinkStereoSymmetry)
                    RoomGeometryEngine.MirrorSpeakerPair(_room, _dragChannelId);
                RoomGeometryEngine.EnsureInitialized(_room, _layout);
                InvalidateVisual();
                GeometryChanged?.Invoke();
            }
            else if (_dragKind == DragKind.Listener)
            {
                var clamped = RoomGeometryEngine.ClampInside(m, _room.Polygon, 0.25);
                _room.ListenerFromFrontM = Math.Round(clamped.Y, 2);
                _room.ListenerOffsetX = Math.Round(clamped.X - _room.RoomWidthM * 0.5, 2);
                RoomGeometryEngine.EnsureInitialized(_room, _layout);
                InvalidateVisual();
                GeometryChanged?.Invoke();
            }
            else if (_dragKind == DragKind.Obstacle && !string.IsNullOrEmpty(_dragObstacleId))
            {
                var obs = _room.Obstacles.FirstOrDefault(o => o.Id == _dragObstacleId);
                if (obs != null)
                {
                    obs.CenterX = m.X;
                    obs.CenterY = m.Y;
                    RoomGeometryEngine.ClampObstacleInside(obs, _room);
                    InvalidateVisual();
                    GeometryChanged?.Invoke();
                }
            }
            else if (_dragKind == DragKind.ObstacleResize && !string.IsNullOrEmpty(_dragObstacleId))
            {
                var obs = _room.Obstacles.FirstOrDefault(o => o.Id == _dragObstacleId);
                if (obs != null)
                {
                    ApplyAnchoredObstacleResize(obs, m);
                    InvalidateVisual();
                    GeometryChanged?.Invoke();
                }
            }
            else if (_dragKind == DragKind.Vertex && _dragVertexIdx >= 0 && _dragVertexIdx < _room.Polygon.Count)
            {
                _room.RoomShapeId = "custom";
                double nx = Math.Round(Math.Clamp(m.X, -3, 18), 2);
                double ny = Math.Round(Math.Clamp(m.Y, -3, 18), 2);
                // 自动正交磁吸：与相邻墙角 X 或 Y 差值 <= 0.10 m 时自动吸齐为精确 90° 直角！
                int n = _room.Polygon.Count;
                var prev = _room.Polygon[(_dragVertexIdx - 1 + n) % n];
                var next = _room.Polygon[(_dragVertexIdx + 1) % n];
                if (Math.Abs(nx - prev.X) <= 0.10) nx = prev.X;
                else if (Math.Abs(nx - next.X) <= 0.10) nx = next.X;
                if (Math.Abs(ny - prev.Y) <= 0.10) ny = prev.Y;
                else if (Math.Abs(ny - next.Y) <= 0.10) ny = next.Y;

                var v = _room.Polygon[_dragVertexIdx];
                v.X = nx;
                v.Y = ny;
                RoomGeometryEngine.SyncBoundingBoxFromPolygon(_room);
                RoomGeometryEngine.EnsureInitialized(_room, _layout);
                InvalidateVisual();
                GeometryChanged?.Invoke();
            }
            return;
        }

        // Hover 状态
        string? hovSpk = _speakerHits.FirstOrDefault(s => (p.X - s.Center.X) * (p.X - s.Center.X) + (p.Y - s.Center.Y) * (p.Y - s.Center.Y) <= s.Radius * s.Radius).Channel?.Id;
        bool hovList = hovSpk == null && (p.X - _listenerPt.X) * (p.X - _listenerPt.X) + (p.Y - _listenerPt.Y) * (p.Y - _listenerPt.Y) <= 30 * 30;
        var hovH = _obsHandleHits.FirstOrDefault(h => Math.Abs(p.X - h.Center.X) <= 8 && Math.Abs(p.Y - h.Center.Y) <= 8);
        var hovEdge = hovH.Obs == null && hovSpk == null && !hovList ? HitTestObstacleEdge(p) : (Obs: (RoomObstacle?)null, Handle: ObsHandle.None);
        string? hovObs = hovH.Obs != null ? hovH.Obs.Id : hovEdge.Obs != null ? hovEdge.Obs.Id : (hovSpk == null && !hovList ? _obstacleHits.FirstOrDefault(o => o.Bounds.Contains(p)).Obs?.Id : null);
        ObsHandle hovHandle = hovH.Obs != null ? hovH.Handle : hovEdge.Obs != null ? hovEdge.Handle : ObsHandle.None;
        int hovVert = hovSpk == null && !hovList && hovObs == null ? _vertexHits.Where(v => Math.Abs(p.X - v.Center.X) <= 10 && Math.Abs(p.Y - v.Center.Y) <= 10).Select(v => v.Index).DefaultIfEmpty(-1).First() : -1;

        if (hovSpk != _hoverChannelId || hovList != _hoverListener || hovObs != _hoverObstacleId || hovHandle != _hoverObsHandle || hovVert != _hoverVertexIdx)
        {
            _hoverChannelId = hovSpk;
            _hoverListener = hovList;
            _hoverObstacleId = hovObs;
            _hoverObsHandle = hovHandle;
            _hoverVertexIdx = hovVert;
            Cursor = hovHandle is ObsHandle.TL or ObsHandle.BR ? Cursors.SizeNWSE
                   : hovHandle is ObsHandle.TR or ObsHandle.BL ? Cursors.SizeNESW
                   : hovHandle is ObsHandle.Left or ObsHandle.Right ? Cursors.SizeWE
                   : hovHandle is ObsHandle.Top or ObsHandle.Bottom ? Cursors.SizeNS
                   : hovSpk != null || hovList || hovObs != null || hovVert >= 0 ? Cursors.SizeAll : Cursors.Arrow;
            InvalidateVisual();
        }
    }

    private void StartObstacleResize(RoomObstacle obs, ObsHandle handle)
    {
        _dragKind = DragKind.ObstacleResize;
        _dragObstacleId = obs.Id;
        _dragObsHandle = handle;
        _dragObsAnchorLeft = obs.CenterX - obs.WidthM * 0.5;
        _dragObsAnchorRight = obs.CenterX + obs.WidthM * 0.5;
        _dragObsAnchorTop = obs.CenterY - obs.DepthM * 0.5;
        _dragObsAnchorBottom = obs.CenterY + obs.DepthM * 0.5;
        CaptureMouse();
    }

    private (RoomObstacle? Obs, ObsHandle Handle) HitTestObstacleEdge(Point p)
    {
        const double tol = 6.0;
        foreach (var e in _obsEdgeHits)
        {
            if (e.Handle is ObsHandle.Left or ObsHandle.Right)
            {
                if (Math.Abs(p.X - e.A.X) <= tol && p.Y >= Math.Min(e.A.Y, e.B.Y) + 5 && p.Y <= Math.Max(e.A.Y, e.B.Y) - 5)
                    return (e.Obs, e.Handle);
            }
            else
            {
                if (Math.Abs(p.Y - e.A.Y) <= tol && p.X >= Math.Min(e.A.X, e.B.X) + 5 && p.X <= Math.Max(e.A.X, e.B.X) - 5)
                    return (e.Obs, e.Handle);
            }
        }
        return (null, ObsHandle.None);
    }

    private void ApplyAnchoredObstacleResize(RoomObstacle obs, RoomVertex m)
    {
        double rw = Math.Max(1.0, _room.RoomWidthM);
        double rl = Math.Max(1.0, _room.RoomLengthM);
        const double minW = 0.20, minD = 0.16, snapWall = 0.05;

        double left = _dragObsAnchorLeft;
        double right = _dragObsAnchorRight;
        double top = _dragObsAnchorTop;
        double bottom = _dragObsAnchorBottom;

        if (_dragObsHandle is ObsHandle.Left or ObsHandle.TL or ObsHandle.BL)
        {
            double nl = Math.Clamp(m.X, 0.0, right - minW);
            if (nl <= snapWall) nl = 0.0;
            left = nl;
        }
        if (_dragObsHandle is ObsHandle.Right or ObsHandle.TR or ObsHandle.BR)
        {
            double nr = Math.Clamp(m.X, left + minW, rw);
            if (rw - nr <= snapWall) nr = rw;
            right = nr;
        }
        if (_dragObsHandle is ObsHandle.Top or ObsHandle.TL or ObsHandle.TR)
        {
            double nt = Math.Clamp(m.Y, 0.0, bottom - minD);
            if (nt <= snapWall) nt = 0.0;
            top = nt;
        }
        if (_dragObsHandle is ObsHandle.Bottom or ObsHandle.BL or ObsHandle.BR)
        {
            double nb = Math.Clamp(m.Y, top + minD, rl);
            if (rl - nb <= snapWall) nb = rl;
            bottom = nb;
        }

        double newW = Math.Round(right - left, 2);
        double newD = Math.Round(bottom - top, 2);
        double newCx = Math.Round((left + right) * 0.5, 3);
        double newCy = Math.Round((top + bottom) * 0.5, 3);
        // L 型 / 自定义凹多边形保护：若拉伸会把家具四角挤出凹角外则忽略本帧越界步长
        if (_room.Polygon != null && _room.Polygon.Count >= 3 &&
            !RoomGeometryEngine.AreObstacleCornersInside(newCx, newCy, newW * 0.5, newD * 0.5, _room.Polygon))
            return;
        obs.WidthM = newW;
        obs.DepthM = newD;
        obs.CenterX = newCx;
        obs.CenterY = newCy;
    }

    private static System.Windows.Media.Imaging.WriteableBitmap BuildHeatmapBitmap(double[,] data, int cols, int rows)
    {
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(cols, rows, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[cols * rows * 4];
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double v = Math.Clamp(data[r, c], 0, 1);
                byte a, cr, cg, cb;
                if (v < 0.45)
                {
                    double t = v / 0.45;
                    a = (byte)(105 * (1 - t * 0.65)); cr = 40; cg = (byte)(145 + t * 50); cb = 215;
                }
                else
                {
                    double t = (v - 0.45) / 0.55;
                    a = (byte)(35 + t * 115); cr = (byte)(180 + t * 75); cg = (byte)(165 - t * 88); cb = (byte)(65 + t * 15);
                }
                int idx = (r * cols + c) * 4;
                pixels[idx + 0] = cb;
                pixels[idx + 1] = cg;
                pixels[idx + 2] = cr;
                pixels[idx + 3] = a;
            }
        }
        bmp.WritePixels(new Int32Rect(0, 0, cols, rows), pixels, cols * 4, 0);
        bmp.Freeze();
        return bmp;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragKind == DragKind.None) return;
        var kind = _dragKind;
        string cid = _dragChannelId;
        _dragKind = DragKind.None;
        ReleaseMouseCapture();

        // 若是点击而非拖拽，播放该声道测试音
        if (kind == DragKind.Speaker && !_movedDuringDrag && !string.IsNullOrEmpty(cid))
        {
            var spec = _layout.Channels.FirstOrDefault(c => string.Equals(c.Id, cid, StringComparison.OrdinalIgnoreCase));
            if (spec != null)
            {
                _activeChannelId = cid;
                InvalidateVisual();
                ChannelClicked?.Invoke(spec);
            }
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_dragKind == DragKind.None)
        {
            _hoverChannelId = null; _hoverListener = false; _hoverObstacleId = null; _hoverVertexIdx = -1;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }
}
