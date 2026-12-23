namespace EarLab.Dsp;

// 项目存档中的枚举值保持稳定。第一个点始终是主听位。
public enum MicPlanKind { Single = 0, Listening5 = 1, Listening9 = 2, Listening25 = 3, Corners5 = 4 }
public sealed record MicPoint(string Name, double X, double Y, double Height);
public sealed record MicReading(MicPoint Point, Dictionary<string, SpeakerChannelMeasurement> Channels);

public static class MicPlan
{
    public static List<MicPoint> Create(RoomConfig room, MicPlanKind kind)
    {
        if (!double.IsFinite(room.ListenerEarHeightM) || room.ListenerEarHeightM <= 0 ||
            !double.IsFinite(room.RoomHeightM) || room.ListenerEarHeightM >= room.RoomHeightM ||
            !double.IsFinite(room.ListenerFromFrontM) || !double.IsFinite(room.ListenerOffsetX) ||
            !double.IsFinite(room.RoomWidthM) || room.RoomWidthM is < 1 or > 100 ||
            !double.IsFinite(room.RoomLengthM) || room.RoomLengthM is < 1 or > 100)
            throw new InvalidOperationException("请检查房间尺寸、听音位和麦克风高度。");
        var listener = RoomGeometryEngine.GetListenerPosition(room);
        var points = new List<MicPoint>();
        if (!Enum.IsDefined(kind)) throw new InvalidOperationException("请选择有效的测量方案。");

        bool Clear(double x, double y, double gap)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) ||
                x < gap || y < gap || x > room.RoomWidthM - gap || y > room.RoomLengthM - gap) return false;
            if (room.Polygon.Count >= 3)
            {
                if (!RoomGeometryEngine.IsInsidePolygon(new(x, y), room.Polygon)) return false;
                for (int i = 0; i < room.Polygon.Count; ++i)
                {
                    var a = room.Polygon[i];
                    var b = room.Polygon[(i + 1) % room.Polygon.Count];
                    double dx = b.X - a.X, dy = b.Y - a.Y;
                    double t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / Math.Max(1e-12, dx * dx + dy * dy), 0, 1);
                    if (Distance2(x, y, a.X + t * dx, a.Y + t * dy) < gap * gap) return false;
                }
            }
            if (room.Obstacles.Any(o => o.BaseElevationM <= room.ListenerEarHeightM &&
                o.BaseElevationM + o.HeightM >= room.ListenerEarHeightM - 0.1 &&
                Math.Abs(x - o.CenterX) < o.WidthM / 2 + 0.08 && Math.Abs(y - o.CenterY) < o.DepthM / 2 + 0.08))
                return false;
            return !room.SpeakerPositions.Values.Any(s => Distance2(x, y, s.X, s.Y) < 0.30 * 0.30)
                && !points.Any(p => Distance2(x, y, p.X, p.Y) < 0.299 * 0.299);
        }
        if (!Clear(listener.X, listener.Y, 0.1))
            throw new InvalidOperationException("主听位越界或与家具、音箱重叠，请在房间摆位中调整座位。");
        points.Add(new("主听位", listener.X, listener.Y, room.ListenerEarHeightM));
        if (kind == MicPlanKind.Single) return points;
        if (kind == MicPlanKind.Corners5)
        {
            // 对异形房间按实际可用的墙角分布，绝不将矩形包围框外的点算入。
            foreach (var (name, fx, fy) in new[] { ("左前角", 0, 0), ("右前角", 1, 0), ("右后角", 1, 1), ("左后角", 0, 1) })
            {
                double x0 = fx * room.RoomWidthM, y0 = fy * room.RoomLengthM;
                MicPoint? best = null;
                double score = double.PositiveInfinity;
                // 由房间外接矩形的角逐渐向内搜索，优先离前后墙、侧墙各 35 cm。
                for (double dx = 0.35; dx < room.RoomWidthM / 2 && dx * dx < score; dx += 0.05)
                for (double dy = 0.35; dy < room.RoomLengthM / 2 && dx * dx + dy * dy < score; dy += 0.05)
                {
                    double x = Math.Round(x0 + (1 - 2 * fx) * dx, 2);
                    double y = Math.Round(y0 + (1 - 2 * fy) * dy, 2);
                    if (!Clear(x, y, 0.30)) continue;
                    best = new(name, x, y, room.ListenerEarHeightM);
                    score = dx * dx + dy * dy;
                }
                points.Add(best ?? throw new InvalidOperationException($"{name}没有可用测点。请检查房间轮廓与家具，或改选听音区。"));
            }
            return points;
        }

        void Add(string label, int column, int row)
        {
            double x = Math.Round(listener.X + 0.35 * column, 3), y = Math.Round(listener.Y + 0.35 * row, 3);
            if (!Clear(x, y, 0.15))
                throw new InvalidOperationException($"「{label}」靠墙、越界或被遮挡。请调整主听位，或选择更少测点。");
            points.Add(new(label, x, y, room.ListenerEarHeightM));
        }
        if (kind == MicPlanKind.Listening5)
        {
            Add("左侧", -1, 0); Add("前方", 0, -1); Add("右侧", 1, 0); Add("后方", 0, 1);
            return points;
        }
        // 由内向外环绕，尽量避免测量者在房间两端反复走动。
        for (int r = 1; r <= (kind == MicPlanKind.Listening25 ? 2 : 1); ++r)
        {
            void Grid(int col, int row)
            {
                string label = (col == 0 ? "" : $"{(col < 0 ? "左" : "右")}{35 * Math.Abs(col)}") +
                    (row == 0 ? "" : $"{(row < 0 ? "前" : "后")}{35 * Math.Abs(row)}");
                Add(label + " cm", col, row);
            }
            for (int i = -r; i < r; i++) Grid(i, -r);
            for (int i = -r; i < r; i++) Grid(r, i);
            for (int i = r; i > -r; i--) Grid(i, r);
            for (int i = r; i > -r; i--) Grid(-r, i);
        }
        return points;
    }

    private static double Distance2(double x, double y, double a, double b) =>
        (x - a) * (x - a) + (y - b) * (y - b);

    public static Dictionary<string, SpeakerChannelMeasurement> Combine(MicPlanKind kind, IReadOnlyList<MicReading> completed)
    {
        int expected = kind switch
        {
            MicPlanKind.Single => 1, MicPlanKind.Listening5 or MicPlanKind.Corners5 => 5,
            MicPlanKind.Listening9 => 9, MicPlanKind.Listening25 => 25, _ => 0
        };
        if (expected == 0 || completed.Count != expected || completed[0].Channels.Count == 0 ||
            completed.Any(r => !double.IsFinite(r.Point.X) || !double.IsFinite(r.Point.Y) ||
                !double.IsFinite(r.Point.Height) || r.Point.Height <= 0) ||
            completed.Select(r => (r.Point.X, r.Point.Y, r.Point.Height)).Distinct().Count() != expected)
            throw new InvalidOperationException("测点不完整或包含重复位置，原有结果已保留。");
        var main = completed[0].Channels;
        var result = new Dictionary<string, SpeakerChannelMeasurement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, first) in main)
        {
            if (string.IsNullOrWhiteSpace(id) ||
                completed.Any(r => r.Channels.Count != main.Count || !r.Channels.TryGetValue(id, out var m) ||
                !m.IsUsable || m.ChannelId != id || m.CaptureSetup != first.CaptureSetup || !double.IsFinite(m.AcousticDelayMs) ||
                !double.IsFinite(m.PeakDb) || !double.IsFinite(m.SnrDb) || !double.IsFinite(m.RelativeSplDb) ||
                !Valid(m.SmoothCalibrated) || (m.RawCalibrated.Count > 0 && !Valid(m.RawCalibrated))))
                throw new InvalidOperationException($"{id} 存在缺测或无效曲线，未合并测点。");
            if (kind is MicPlanKind.Corners5 or MicPlanKind.Single)
            {
                result[id] = first;
                continue;
            }
            // 频响在各测点间对齐电平并做非相干能量平均。时域、相位、声压与到达时间只取主听位。
            var captures = completed.Select(r => r.Channels[id]).ToArray();
            result[id] = new SpeakerChannelMeasurement
            {
                ChannelId = id, ChannelName = first.ChannelName, IsUsable = true,
                Quality = captures.All(c => c.Quality == "Good") ? "Good" : "Usable",
                SnrDb = captures.Min(c => c.SnrDb), PeakDb = captures.Max(c => c.PeakDb),
                CalibrationNote = first.CalibrationNote, PointCaptureId = first.PointCaptureId, CaptureSetup = first.CaptureSetup,
                HasTimingReference = first.HasTimingReference, TimingNote = first.TimingNote,
                AcousticDelayMs = first.AcousticDelayMs, RelativeSplDb = first.RelativeSplDb,
                TimeDomain = first.TimeDomain, PhaseDegrees = first.PhaseDegrees,
                RawCalibrated = Average(captures.Select(c => c.RawCalibrated).ToArray()),
                SmoothCalibrated = Average(captures.Select(c => c.SmoothCalibrated).ToArray())
            };
        }
        return result;
    }

    private static bool Valid(List<CurvePoint> points)
    {
        double last = 0;
        foreach (var p in points)
        {
            if (!double.IsFinite(p.ValueDb) || !double.IsFinite(p.Frequency) || p.Frequency <= last) return false;
            last = p.Frequency;
        }
        return points.Count >= 2;
    }

    private static List<CurvePoint> Average(List<CurvePoint>[] traces)
    {
        if (traces.All(t => t.Count == 0)) return [];
        var grid = traces[0];
        if (grid.Count < 2 || traces.Any(t => t.Count != grid.Count ||
            t.Where((p, i) => !double.IsFinite(p.ValueDb) || !double.IsFinite(p.Frequency) ||
                p.Frequency <= 0 || Math.Abs(p.Frequency - grid[i].Frequency) > 1e-5).Any()))
            throw new InvalidOperationException("各测点的扫频范围不同，无法合并。");
        bool sub = grid[^1].Frequency < 500;
        double lo = sub ? 40 : 250, hi = sub ? 100 : 2000;
        var offsets = traces.Select(t => t.Where(p => p.Frequency >= lo && p.Frequency <= hi)
            .Select(p => p.ValueDb).DefaultIfEmpty(0).Average()).ToArray();
        var average = new List<CurvePoint>(grid.Count);
        for (int i = 0; i < grid.Count; i++)
        {
            double power = 0;
            for (int j = 0; j < traces.Length; j++)
                power += Math.Pow(10, (traces[j][i].ValueDb - offsets[j]) / 10);
            double db = 10 * Math.Log10(power / traces.Length);
            if (!double.IsFinite(db)) throw new InvalidOperationException("某个测点电平异常，无法合并。");
            average.Add(new(grid[i].Frequency, db));
        }
        return FrequencyCurve.NormalizeAt(average, sub ? 80 : 1000);
    }
}
