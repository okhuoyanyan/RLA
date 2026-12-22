using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using EarLab.Dsp;

namespace EarLab.App.Controls;

public sealed partial class Room3DPreview
{
    private readonly StackPanel _guideToolbar;
    private readonly Border _guideLegend;
    private bool _guided;
    private string? _nextId;
    private int _shot;
    private static readonly Color Mint = Color.FromRgb(64, 245, 216);
    private static readonly Color Amber = Color.FromRgb(255, 199, 85);

    private IReadOnlyList<MicPoint> _micPoints = [];
    private int _micIndex;
    private MicPoint? SelectedMic => _micPoints.Count == 0 ? null : _micPoints[_micIndex];

    public void ShowGuide(SpeakerLayoutSpec layout, RoomConfig room, string? active, string? next, int shot,
        IReadOnlyList<MicPoint>? points = null, int pointIndex = 0)
    {
        _micPoints = points ?? [];
        _micIndex = Math.Clamp(pointIndex, 0, Math.Max(0, _micPoints.Count - 1));
        if (!_guided)
        {
            _guided = true;
            _editDragMode = ShowReflections = ShowWallClearances = false;
            _guideLegend.Visibility = _guideToolbar.Visibility = Visibility.Collapsed;
            _hudInfoText.Text = "拖动旋转   ·   滚轮缩放   ·   中键平移";
            _viewport.SizeChanged += (_, _) => FrameGuide(_shot);
        }
        _activeChannelId = active;
        _nextId = next;
        _shot = shot;
        UpdateModel(layout, room);
        FrameGuide(shot);
    }

    // 0 全景，1 近看麦克风，2 从上方确认听音位
    public void FrameGuide(int shot)
    {
        _shot = shot;
        double aspect = ActualHeight > 0 ? ActualWidth / ActualHeight : 1.5;
        var p = RoomGeometryEngine.GetListenerPosition(_room);
        double w = _room.RoomWidthM, d = _room.RoomLengthM, h = _room.RoomHeightM;
        _panOffset = new Vector3D();
        _yawDeg = shot == 1 ? 125 : shot == 2 ? 0 : -34;
        _pitchDeg = shot == 1 ? 15 : shot == 2 ? 89 : 29;
        _radius = Math.Max(1.6 * w + 0.45 * d, (shot == 2 ? 1.42 * d : 0.83 * d + 0.76 * h) * aspect) + d * 0.27;
        if (shot == 0)
        {
            _panOffset.Y = -0.21 * h;
            _radius *= 0.835;
        }
        if (shot == 1)
        {
            if (SelectedMic is { } selected) p = new RoomVertex(selected.X, selected.Y);
            double ear = SelectedMic?.Height ?? _room.ListenerEarHeightM;
            _panOffset = new Vector3D(p.X - w / 2, (ear + 0.35) / 2 - h * 0.34, p.Y - d / 2);
            _radius = Math.Max(2.55, (ear + 0.72) * 1.45 * aspect);
        }
        if (shot == 2 && _micPoints.Count > 1)
        {
            // 保持前墙朝上。听音区网格居中放大，四角诊断保留整个房间。
            var center = _micPoints[0];
            double farthest = _micPoints.Max(pt => Math.Max(Math.Abs(pt.X - center.X), Math.Abs(pt.Y - center.Y)));
            if (farthest < 1)
            {
                _panOffset = new Vector3D(center.X - w/2, center.Height - h*0.34, center.Y - d/2);
                _radius = Math.Max(3.1, 2.25 * (farthest + .63) * aspect);
            }
        }
        UpdateCameraAndOverlays();
    }

    private bool SharedOutput(SpeakerChannelSpec ch) => ch.Id is "FL" or "FR" &&
        (_activeChannelId == "LFE" && _room.WiringMode == SpeakerWiringMode.StereoDacPhysical21
         || _activeChannelId == "FC" && _room.WiringMode == SpeakerWiringMode.VirtualPhantomCenter);

    private void AddGuideRoute(SpeakerChannelSpec ch, Point3D source, Point3D ear, bool active)
    {
        if (_shot == 1) return;
        bool routed = SharedOutput(ch);
        bool next = _nextId == ch.Id;
        Color color = active || routed ? Mint : next ? Amber : Color.FromRgb(175, 205, 235);
        string tag = ch.Id switch { "FL" => "左 · FL", "FR" => "右 · FR", "LFE" => "低音炮", _ => ch.ShortTag };
        _projectedLabels.Add((source,
            (routed ? "同时  " : active ? "当前  " : next ? "下一只  " : "") + tag, color));
        if (active || routed)
        {
            Axial(source, ear, 0.014, 0.014, color);
            Ring(new Point3D(source.X, 0.025, source.Z), 0.34, 0.025, color);
        }
        else if (next)
            Ring(new Point3D(source.X, 0.022, source.Z), 0.32, 0.017, Amber);
    }

    private void Ring(Point3D center, double radius, double width, Color color)
    {
        Point3D PointAt(int i) => center + new Vector3D(Math.Cos(i * Math.PI / 16) * radius, 0, Math.Sin(i * Math.PI / 16) * radius);
        for (int i = 0; i < 32; i++) AddBeam(PointAt(i), PointAt(i + 1), width, color);
    }

    private void AddMicrophone(Point3D tip)
    {
        Color steel = Color.FromRgb(190, 212, 230);
        Color dark = Color.FromRgb(71, 97, 127);
        double h = tip.Y;
        // 靠前墙时把支架移到麦头后方，以免模型穿墙。
        double direction = tip.Z < 1.12 ? -1 : 1;
        Point3D P(double x, double y, double z = 0) => new(tip.X + x, y, tip.Z + direction*z);
        if (_micPoints.Count > 1 && _shot != 1)
        {
            for (int i = 0; i < _micPoints.Count; ++i)
            {
                var pt = _micPoints[i];
                var center = new Point3D(pt.X, pt.Height, pt.Y);
                var color = i == _micIndex ? Mint : i == _micIndex + 1 ? Amber :
                    i == 0 ? Color.FromRgb(186,215,255) : Color.FromRgb(119,157,200);
                if (_shot == 2)
                    _projectedLabels.Add((center, (i + 1).ToString(), color));
                if (i == _micIndex) continue;
                Axial(center, center + new Vector3D(0,0.018,0),.05,.05,color);
            }
            if (_shot == 2)
            {
                Ring(tip, 0.14, 0.018, Mint);
                _hudInfoText.Text = $"青色  当前测点 {_micIndex + 1} · {SelectedMic!.Name}" +
                    (_micIndex + 1 < _micPoints.Count ? $"      黄色  下一点 {_micIndex + 2}" : "      最后一个测点");
                return;
            }
        }
        _hudInfoText.Text = "拖动旋转   ·   滚轮缩放   ·   中键平移";
        // 三脚架放在沙发前，悬臂把拾音头送到双耳正中。
        var hub = P(0, 0.32, -0.74);
        for (int i = 0; i < 3; i++)
        {
            double a = 2 * Math.PI * i / 3;
            var foot = P(0.31 * Math.Sin(a), 0.025, -0.74 + 0.31 * Math.Cos(a));
            Axial(hub, foot, 0.015, 0.012, steel);
            Axial(foot, foot + (hub-foot)*0.16, 0.022,0.021,dark);
            Axial(P(0,0.18,-0.74),foot+(hub-foot)*0.42,0.007,0.007,dark);
        }
        var joint = P(0, Math.Max(0.48, h - 0.25), -0.74);
        Axial(P(0,0.16,-0.74), joint, 0.021, 0.013, steel);
        Axial(P(0,0.29,-0.74),P(0,0.35,-0.74),0.036,0.035,dark);
        Axial(P(-0.048,joint.Y,-0.74),P(0.048,joint.Y,-0.74),0.045,0.045,dark);
        Axial(P(0.048,joint.Y,-0.74),P(0.06,joint.Y,-0.74),0.02,0.02,steel);
        var clip = P(0, Math.Max(0.48, h - 0.17));
        Axial(joint,clip,0.016,0.012,steel);
        Axial(joint,joint+(joint-clip)*0.22,0.022,0.024,dark);
        void Tube(double lo, double hi, double bottom, double top, Color color) =>
            Axial(P(0,lo),P(0,hi),bottom,top,color);
        Tube(h-0.25,h-0.095,0.032,0.032,steel);
        Tube(clip.Y-0.021,clip.Y+0.021,0.042,0.042,dark);
        Tube(h-0.095,h-0.072,0.032,0.015,steel);
        Tube(h-0.074,h-0.009,0.015,0.015,steel);
        Tube(h-0.011,h,0.016,0.016,Mint);
        Ring(tip, 0.146, 0.011, Mint);
        if (_shot == 1)
        {
            AddBeam(P(-0.67,h), P(0.67,h), 0.008, Mint);
            // 沿镜头的水平轴放置标尺，刻度顶端在屏幕上与麦头齐平。
            var offset = new Vector3D(0.58,0,0.828);
            AddBeam(P(0,0)+offset,tip+offset,0.011,Amber);
            foreach (var y in new[] {0.01,h})
                AddBeam(P(0,y)+0.94*offset,P(0,y)+1.06*offset,0.016,Amber);
            _projectedLabels.Add((P(0,h/2)+offset, $"耳高 {h*100:0} cm", Amber));
            _projectedLabels.Add((P(0,0.38,-1.06), _micIndex == 0 && direction > 0 ? "支架在座前" : "三脚支架", steel));
        }
        if (_shot == 1)
        {
            Tube(h+0.048,h+0.24,0.014,0.014,Mint);
            Tube(h+0.24,h+0.34,0.052,0,Mint);
        }
        string pointLabel = _micPoints.Count > 1 ? $"测点 {_micIndex + 1} · {SelectedMic!.Name}" : "测点 · 双耳正中";
        _projectedLabels.Add((_shot == 1 ? P(0,h+0.44) : tip, _shot == 1 ? "麦头朝上 90°" : pointLabel, Mint));
    }
}
