using EarLab.Dsp;
using Xunit;

namespace EarLab.Dsp.Tests;

public class RoomXRayAndOptimizerTests
{
    [Fact]
    public void ImpulseAnalysis_DetectsInjectedEarlyReflectionAndDecay()
    {
        int fs = 48000;
        int pre = (int)(fs * 0.005);
        int len = pre + (int)(fs * 0.65);
        var ir = new double[len];
        var rng = new Random(42);
        // Direct sound spike
        ir[pre] = 1.0;
        // Inject a strong +5.0 ms early reflection (-6 dB ≈ 0.5)
        int reflIdx = pre + (int)(fs * 0.005);
        ir[reflIdx] = 0.5;
        // Exponential reverberation tail (~0.45 s RT60)
        double tau = 0.45 / 6.9078;
        for (int i = 1; i < len - pre; i++)
        {
            double t = i / (double)fs;
            ir[pre + i] += (rng.NextDouble() * 2 - 1) * 0.045 * Math.Exp(-t / tau);
        }

        var sweepRes = new SweepImpulseResult(new List<CurvePoint>(), ir, fs, pre, 120);
        var report = RoomImpulseAnalysis.Analyze(sweepRes, "FL", isSubwoofer: false);

        Assert.NotEmpty(report.EtcEnvelopeDb);
        Assert.NotEmpty(report.EarlyReflections);
        Assert.Contains(report.EarlyReflections, r => Math.Abs(r.TimeMs - 5.0) <= 0.6 && r.LevelDb > -10.5);
        Assert.InRange(report.MidHighDecaySec, 0.20, 0.80);
    }

    [Fact]
    public void EchoEllipse_SatisfiesExactFocalSumProperty()
    {
        var s = new RoomVertex(1.0, 0.8);
        var l = new RoomVertex(1.8, 3.0);
        double d0 = Math.Sqrt(Math.Pow(l.X - s.X, 2) + Math.Pow(l.Y - s.Y, 2));
        double pathDiff = 1.44;
        var pts = RoomImpulseAnalysis.ComputeEchoEllipsePoints(s, l, pathDiff, 64);

        Assert.Equal(64, pts.Count);
        foreach (var p in pts)
        {
            double d = Math.Sqrt(Math.Pow(p.X - s.X, 2) + Math.Pow(p.Y - s.Y, 2))
                     + Math.Sqrt(Math.Pow(p.X - l.X, 2) + Math.Pow(p.Y - l.Y, 2));
            Assert.InRange(Math.Abs(d - (d0 + pathDiff)), 0, 1e-3);
        }
    }

    [Fact]
    public void TreatmentArbiter_FlagsOverDampingAlert()
    {
        var before = new SpeakerChannelMeasurement
        {
            ChannelId = "FL",
            SmoothCalibrated = MakeFlatCurve(3.0),
            TimeDomain = new RoomTimeDomainReport
            {
                EtcEnvelopeDb = Enumerable.Repeat(-22.0, 160).ToList(),
                LowFreqDecaySec = 0.55,
                MidHighDecaySec = 0.42,
                ClarityC50Db = 4.0,
                IsOverDamped = false
            }
        };
        var after = new SpeakerChannelMeasurement
        {
            ChannelId = "FL",
            SmoothCalibrated = MakeFlatCurve(2.5),
            TimeDomain = new RoomTimeDomainReport
            {
                EtcEnvelopeDb = Enumerable.Repeat(-26.0, 160).ToList(),
                LowFreqDecaySec = 0.54,
                MidHighDecaySec = 0.13,
                ClarityC50Db = 5.0,
                IsOverDamped = true
            }
        };

        var verdict = RoomImpulseAnalysis.CompareTreatment(before, after);
        Assert.True(verdict.OverDampingAlert);
        Assert.Equal("Warning", verdict.VerdictKind);
    }

    [Fact]
    public void PlacementOptimizer_ReturnsValidLayoutAndNormalizedHeatmap()
    {
        var room = new RoomConfig { LayoutId = "2.1", RoomLengthM = 4.8, RoomWidthM = 3.6, RoomHeightM = 2.7 };
        var layout = SpeakerLayoutLibrary.Find("2.1");
        RoomGeometryEngine.EnsureInitialized(room, layout);

        var opt = RoomPlacementOptimizer.Optimize(room, layout);
        Assert.InRange(opt.AfterScore, opt.BeforeScore, 100);
        Assert.True(opt.OptimalSpeakerPositions.ContainsKey("FL"));
        Assert.True(opt.OptimalSpeakerPositions.ContainsKey("FR"));
        Assert.True(opt.PressureHeatmap.GetLength(0) >= 12);
        Assert.InRange(opt.PressureHeatmap[0, 0], 0.0, 1.0);
    }

    [Fact]
    public void RoomConfig_ToeInAnglesMatchModes()
    {
        var room = new RoomConfig();
        var fl = new RoomVertex(0.8, 0.8);
        var fr = new RoomVertex(2.8, 0.8);
        var listener = new RoomVertex(1.8, 2.8);

        room.ToeInMode = SpeakerToeInMode.StraightForward;
        Assert.Equal(0.0, room.EffectiveFacingAngleDeg("FL", fl, listener), 3);
        Assert.Equal(0.0, room.EffectiveFacingAngleDeg("FR", fr, listener), 3);

        room.ToeInMode = SpeakerToeInMode.GentleIn15;
        Assert.Equal(15.0, room.EffectiveFacingAngleDeg("FL", fl, listener), 3);
        Assert.Equal(-15.0, room.EffectiveFacingAngleDeg("FR", fr, listener), 3);

        room.ToeInMode = SpeakerToeInMode.EquilateralPointToListener;
        Assert.True(room.EffectiveFacingAngleDeg("FL", fl, listener) > 20.0);
        Assert.True(room.EffectiveFacingAngleDeg("FR", fr, listener) < -20.0);
    }

    [Fact]
    public void DailySnapshot_DetectsCurtainAndHighFreqShift()
    {
        var baseCurve = MakeFlatCurve(0.5);
        var todayCurve = baseCurve.Select(p => new CurvePoint(p.Frequency, p.Frequency >= 2000 ? p.ValueDb - 2.2 : p.ValueDb)).ToList();
        var b = new SpeakerChannelMeasurement
        {
            ChannelId = "FL",
            SmoothCalibrated = baseCurve,
            TimeDomain = new RoomTimeDomainReport { MidHighDecaySec = 0.36 }
        };
        var t = new SpeakerChannelMeasurement
        {
            ChannelId = "FL",
            SmoothCalibrated = todayCurve,
            TimeDomain = new RoomTimeDomainReport { MidHighDecaySec = 0.28 }
        };
        var delta = RoomImpulseAnalysis.CompareDailySnapshot(b, t);
        Assert.True(delta.NeedsRefresh);
        Assert.True(delta.HighFreqDeltaDb < -1.5);
        Assert.NotEmpty(delta.PossibleCauses);
    }

    [Fact]
    public void RoomGeometry_SupportsInsertRemoveVertexAndSetWallLength()
    {
        var room = new RoomConfig { RoomShapeId = "rect", RoomWidthM = 4.0, RoomLengthM = 5.0 };
        var layout = SpeakerLayoutLibrary.Find("2.1");
        RoomGeometryEngine.EnsureInitialized(room, layout);
        Assert.Equal(4, room.Polygon.Count);

        RoomGeometryEngine.SetWallLength(room, 0, 5.2);
        Assert.Equal(5.2, room.RoomWidthM, 2);

        RoomGeometryEngine.InsertWallVertex(room, 1, new RoomVertex(5.2, 2.5));
        Assert.Equal(5, room.Polygon.Count);
        Assert.Equal("custom", room.RoomShapeId);

        Assert.True(RoomGeometryEngine.RemoveWallVertex(room, 2));
        Assert.Equal(4, room.Polygon.Count);
    }

    [Fact]
    public void RoomGeometry_CornerAngleAndStereoMirrorWorkAccurately()
    {
        var room = new RoomConfig { RoomShapeId = "rect", RoomWidthM = 4.0, RoomLengthM = 5.0, ListenerOffsetX = 0 };
        var layout = SpeakerLayoutLibrary.Find("2.1");
        RoomGeometryEngine.EnsureInitialized(room, layout);

        // Rectangle corner should be 90°
        Assert.InRange(RoomGeometryEngine.ComputeCornerAngleDeg(room.Polygon, 0), 89.5, 90.5);

        // Set corner angle to 120°
        RoomGeometryEngine.SetCornerAngle(room, 1, 120.0);
        Assert.InRange(RoomGeometryEngine.ComputeCornerAngleDeg(room.Polygon, 1), 118.0, 122.0);

        // Mirror FL -> FR across listener centerline
        var rectRoom = new RoomConfig { RoomShapeId = "rect", RoomWidthM = 4.0, RoomLengthM = 5.0, ListenerOffsetX = 0 };
        RoomGeometryEngine.EnsureInitialized(rectRoom, layout);
        rectRoom.SpeakerPositions["FL"] = new RoomVertex(0.85, 0.72);
        RoomGeometryEngine.MirrorSpeakerPair(rectRoom, "FL");
        Assert.Equal(3.15, rectRoom.SpeakerPositions["FR"].X, 2);
        Assert.Equal(0.72, rectRoom.SpeakerPositions["FR"].Y, 2);

        // Multi-pair mirroring (SL <-> SR) in 5.1 layout
        var l51 = SpeakerLayoutLibrary.Find("5.1");
        var r51 = new RoomConfig { LayoutId = "5.1", RoomWidthM = 5.0, RoomLengthM = 6.0, ListenerOffsetX = 0 };
        RoomGeometryEngine.EnsureInitialized(r51, l51);
        r51.SpeakerPositions["SL"] = new RoomVertex(0.45, 3.8);
        RoomGeometryEngine.MirrorSpeakerPair(r51, "SL");
        Assert.Equal(4.55, r51.SpeakerPositions["SR"].X, 2);
        Assert.Equal(3.8, r51.SpeakerPositions["SR"].Y, 2);

        // OrthogonalizePolygon restores 90° angles across skewed corners
        var skew = new RoomConfig { RoomShapeId = "rect", RoomWidthM = 4.0, RoomLengthM = 5.0 };
        RoomGeometryEngine.EnsureInitialized(skew, layout);
        skew.Polygon[1].X += 0.25;
        skew.Polygon[1].Y += 0.18;
        RoomGeometryEngine.OrthogonalizePolygon(skew);
        for (int i = 0; i < skew.Polygon.Count; i++)
            Assert.InRange(RoomGeometryEngine.ComputeCornerAngleDeg(skew.Polygon, i), 89.0, 91.0);

        // Woofer size preset updates cabinet depth continuously (including 3" and 3.5"!)
        RoomGeometryEngine.ApplyWooferPreset(rectRoom, 3.0);
        Assert.Equal(3.0, rectRoom.WooferSizeInches, 2);
        double d3 = rectRoom.SpeakerDepthCm;
        RoomGeometryEngine.ApplyWooferPreset(rectRoom, 3.5);
        Assert.Equal(3.5, rectRoom.WooferSizeInches, 2);
        Assert.True(rectRoom.SpeakerDepthCm > d3);
        RoomGeometryEngine.ApplyWooferPreset(rectRoom, 8);
        Assert.True(rectRoom.SpeakerDepthCm >= 33);

        // 7.1.4 reflections include surround/center channels beyond FL/FR and skip LFE
        var l714 = SpeakerLayoutLibrary.Find("7.1.4");
        var r714 = new RoomConfig { LayoutId = "7.1.4", RoomWidthM = 5.8, RoomLengthM = 5.2 };
        RoomGeometryEngine.EnsureInitialized(r714, l714);
        var refs714 = RoomGeometryEngine.ComputeFirstReflections(r714, l714);
        Assert.Contains(refs714, r => r.SourceChannelId is "FC" or "SL" or "SR" or "SBL" or "SBR");
        Assert.DoesNotContain(refs714, r => r.SourceChannelId == "LFE");

        // All 5 preset shapes exist
        Assert.Equal(5, RoomGeometryEngine.PresetShapes.Length);

        // Desktop speakers placed ON TOP of a Desk must NOT trigger a false DirectPathBlocked alert
        var deskRoom = new RoomConfig
        {
            LayoutId = "7.1.4",
            FormFactor = SpeakerFormFactor.Desktop,
            StandOrDeskHeightCm = 75,
            RoomWidthM = 5.0,
            RoomLengthM = 5.0,
            ListenerFromFrontM = 1.95,
            ListenerEarHeightM = 1.16
        };
        var dLayout = SpeakerLayoutLibrary.Find("7.1.4");
        RoomGeometryEngine.EnsureInitialized(deskRoom, dLayout);
        deskRoom.Obstacles.Add(new RoomObstacle
        {
            Name = "书桌",
            Kind = ObstacleKind.Desk,
            CenterX = 2.5,
            CenterY = deskRoom.SpeakerPositions["FL"].Y,
            WidthM = 3.0,
            DepthM = 0.85,
            HeightM = 0.75
        });
        var deskReport = RoomGeometryEngine.SimulatePlacement(deskRoom, dLayout);
        Assert.DoesNotContain(deskReport.ObstacleAlerts, a => a.DirectPathBlocked);
    }

    [Fact]
    public void ClampObstacleInside_EnforcesBoundsSnapsAndAllowsFullRoomSpan()
    {
        var room = new RoomConfig { RoomWidthM = 5.0, RoomLengthM = 5.0, RoomHeightM = 2.8 };

        // Oversized bookshelf should clamp dynamically to room span (NOT capped at 1.85m or 3.5m)
        var longShelf = new RoomObstacle
        {
            Name = "整墙书架",
            Kind = ObstacleKind.Bookshelf,
            CenterX = 0.01,
            CenterY = 2.5,
            WidthM = 0.30,
            DepthM = 4.5,
            HeightM = 1.9
        };
        RoomGeometryEngine.ClampObstacleInside(longShelf, room);
        Assert.Equal(4.5, longShelf.DepthM, 2);
        // Should clamp strictly inside and snap flush to left wall (CenterX == WidthM/2 == 0.15)
        Assert.Equal(0.15, longShelf.CenterX, 2);
        Assert.True(longShelf.CenterX - longShelf.WidthM * 0.5 >= -1e-6);

        // Cabinet dragged past right/bottom edges should snap flush inside right/bottom walls
        var cabinet = new RoomObstacle
        {
            Name = "边柜",
            Kind = ObstacleKind.SideCabinet,
            CenterX = 8.0,
            CenterY = 9.0,
            WidthM = 1.2,
            DepthM = 0.45,
            HeightM = 0.9
        };
        RoomGeometryEngine.ClampObstacleInside(cabinet, room);
        Assert.Equal(5.0 - 0.6, cabinet.CenterX, 2);
        Assert.Equal(5.0 - 0.225, cabinet.CenterY, 2);

        // Obstacle taller than ceiling height clamps below ceiling
        var tall = new RoomObstacle
        {
            Name = "超高书架",
            Kind = ObstacleKind.Bookshelf,
            CenterX = 2.5,
            CenterY = 2.5,
            WidthM = 1.0,
            DepthM = 0.3,
            HeightM = 4.0
        };
        RoomGeometryEngine.ClampObstacleInside(tall, room);
        Assert.Equal(2.75, tall.HeightM, 2);
    }

    [Fact]
    public void ComputeFirstReflections_HitsTallBookshelfAndCabinetInsteadOfWall()
    {
        var layout = SpeakerLayoutLibrary.Find("2.0");
        var room = new RoomConfig
        {
            LayoutId = "2.0",
            RoomWidthM = 4.6,
            RoomLengthM = 5.0,
            RoomHeightM = 2.7,
            ListenerFromFrontM = 3.0,
            ListenerOffsetX = 0.0,
            ListenerEarHeightM = 1.05
        };
        RoomGeometryEngine.EnsureInitialized(room, layout);
        room.SpeakerPositions["FL"] = new RoomVertex(1.2, 0.9);
        room.SpeakerPositions["FR"] = new RoomVertex(3.4, 0.9);

        // First compute baseline left-wall reflection Y coordinate for FL
        var baseRefs = RoomGeometryEngine.ComputeFirstReflections(room, layout);
        var leftRef = baseRefs.First(r => r.SourceChannelId == "FL" && r.WallLabel.Contains("左"));

        // Place a tall Bookshelf flush against the left wall spanning that reflection point
        var shelf = new RoomObstacle
        {
            Name = "书架",
            Kind = ObstacleKind.Bookshelf,
            CenterX = 0.16,
            CenterY = leftRef.HitY,
            WidthM = 0.32,
            DepthM = 2.8,
            HeightM = 1.85
        };
        RoomGeometryEngine.ClampObstacleInside(shelf, room);
        room.Obstacles.Add(shelf);

        var shelfRefs = RoomGeometryEngine.ComputeFirstReflections(room, layout);
        var hitShelf = shelfRefs.FirstOrDefault(r => r.SourceChannelId == "FL" && r.WallIndex == -2);
        Assert.NotNull(hitShelf);
        Assert.Equal("书架正面", hitShelf!.WallLabel);
        Assert.Equal(TreatmentKind.Diffusion, hitShelf.Treatment);
        Assert.InRange(hitShelf.HitX, 0.30, 0.34); // Front face of 0.32m-deep bookshelf, NOT x=0 wall!

        // Replace Bookshelf with a hard SideCabinet at the same spot -> Absorption on cabinet face
        room.Obstacles.Clear();
        var cab = new RoomObstacle
        {
            Name = "柜子",
            Kind = ObstacleKind.SideCabinet,
            CenterX = 0.20,
            CenterY = leftRef.HitY,
            WidthM = 0.40,
            DepthM = 2.4,
            HeightM = 1.60
        };
        RoomGeometryEngine.ClampObstacleInside(cab, room);
        room.Obstacles.Add(cab);

        var cabRefs = RoomGeometryEngine.ComputeFirstReflections(room, layout);
        var hitCab = cabRefs.FirstOrDefault(r => r.SourceChannelId == "FL" && r.WallIndex == -2);
        Assert.NotNull(hitCab);
        Assert.Equal("柜子表面", hitCab!.WallLabel);
        Assert.Equal(TreatmentKind.Absorption, hitCab.Treatment);
        Assert.InRange(hitCab.HitX, 0.38, 0.42);

        // Floor & Ceiling reflections should both be present with Absorption treatment
        Assert.Contains(cabRefs, r => r.SourceChannelId == "FL" && r.WallIndex == -1 && r.WallLabel == "天花板" && r.Treatment == TreatmentKind.Absorption);
        var floorRef = cabRefs.FirstOrDefault(r => r.SourceChannelId == "FL" && r.WallIndex == -3);
        Assert.NotNull(floorRef);
        Assert.Equal("地面", floorRef!.WallLabel);
        Assert.Equal(TreatmentKind.Absorption, floorRef.Treatment);
        Assert.Contains("羊毛地毯", floorRef.Reason);
    }

    [Fact]
    public void AuditFixes_PolygonShiftLShapeSubMode3dDistAndSideWallPort()
    {
        // #1: SyncBoundingBoxFromPolygon must shift speakers, obstacles, and listener together with polygon
        var l51 = SpeakerLayoutLibrary.Find("5.1");
        var room = new RoomConfig { LayoutId = "5.1", RoomWidthM = 4.0, RoomLengthM = 5.0, ListenerFromFrontM = 3.0, ListenerOffsetX = 0.0 };
        RoomGeometryEngine.EnsureInitialized(room, l51);
        double flX0 = room.SpeakerPositions["FL"].X;
        double flY0 = room.SpeakerPositions["FL"].Y;
        var cab = new RoomObstacle { Name = "边柜", Kind = ObstacleKind.SideCabinet, CenterX = 1.0, CenterY = 2.0, WidthM = 0.6, DepthM = 0.4, HeightM = 0.9 };
        room.Obstacles.Add(cab);
        // Simulate dragging left/top wall vertex outward by (-0.5, -0.4)
        room.Polygon[0].X -= 0.5;
        room.Polygon[0].Y -= 0.4;
        RoomGeometryEngine.SyncBoundingBoxFromPolygon(room);
        Assert.Equal(flX0 + 0.5, room.SpeakerPositions["FL"].X, 2);
        Assert.Equal(flY0 + 0.4, room.SpeakerPositions["FL"].Y, 2);
        Assert.Equal(1.5, cab.CenterX, 2);
        Assert.Equal(2.4, cab.CenterY, 2);
        Assert.Equal(3.4, room.ListenerFromFrontM, 2);

        // #5: L-shaped room must keep furniture corners out of the top-left missing cutout corner
        var lRoom = new RoomConfig { RoomShapeId = "l_tl", RoomWidthM = 5.0, RoomLengthM = 5.0 };
        lRoom.Polygon = RoomGeometryEngine.BuildPresetPolygon("l_tl", 5.0, 5.0);
        var shelf = new RoomObstacle { Name = "书架", Kind = ObstacleKind.Bookshelf, CenterX = 0.3, CenterY = 0.3, WidthM = 0.5, DepthM = 0.5, HeightM = 1.8 };
        RoomGeometryEngine.ClampObstacleInside(shelf, lRoom);
        Assert.True(RoomGeometryEngine.AreObstacleCornersInside(shelf.CenterX, shelf.CenterY, shelf.WidthM * 0.5, shelf.DepthM * 0.5, lRoom.Polygon));

        // #10: Height channel distance must include vertical delta (3D distance > 2D horizontal distance)
        var l512 = SpeakerLayoutLibrary.Find("5.1.2");
        var hRoom = new RoomConfig { LayoutId = "5.1.2", RoomWidthM = 4.5, RoomLengthM = 5.0, RoomHeightM = 2.8, ListenerEarHeightM = 1.0 };
        RoomGeometryEngine.EnsureInitialized(hRoom, l512);
        var listener = RoomGeometryEngine.GetListenerPosition(hRoom);
        var tfl = hRoom.SpeakerPositions["TFL"];
        double d2d = Math.Sqrt(Math.Pow(tfl.X - listener.X, 2) + Math.Pow(tfl.Y - listener.Y, 2));
        Assert.True(hRoom.ChannelDistancesM["TFL"] > d2d + 0.35);

        // #7: Rear-port critical alert must NOT falsely trigger on the side wall
        var l20 = SpeakerLayoutLibrary.Find("2.0");
        var sRoom = new RoomConfig
        {
            LayoutId = "2.0",
            RoomWidthM = 4.0,
            RoomLengthM = 5.0,
            PortLocation = BassPortLocation.Rear,
            SpeakerDepthCm = 30,
            SpeakerWidthCm = 18
        };
        RoomGeometryEngine.EnsureInitialized(sRoom, l20);
        sRoom.SpeakerPositions["FL"] = new RoomVertex(0.18, 1.2); // 0.18m from LEFT side wall, 1.2m from FRONT wall!
        sRoom.SpeakerPositions["FR"] = new RoomVertex(3.82, 1.2);
        var sRep = RoomGeometryEngine.SimulatePlacement(sRoom, l20);
        Assert.DoesNotContain(sRep.Advisories, a => a.Category == "后置倒相孔" && a.Title.Contains("左"));

        // #3: Subwoofer modal penalty must actually differentiate placements and heatmap reacts to LFE position
        double p1 = RoomGeometryEngine.ComputeSubModalPenalty(new RoomVertex(0.4, 0.4), 0.25, new RoomVertex(2.5, 3.1), 1.02, 5.0, 5.0, 2.7);
        double p2 = RoomGeometryEngine.ComputeSubModalPenalty(new RoomVertex(2.5, 2.5), 0.25, new RoomVertex(2.5, 3.1), 1.02, 5.0, 5.0, 2.7);
        Assert.NotEqual(p1, p2);
        var hmRoom = new RoomConfig { LayoutId = "2.1", RoomWidthM = 4.8, RoomLengthM = 5.2, RoomHeightM = 2.7 };
        var l21 = SpeakerLayoutLibrary.Find("2.1");
        RoomGeometryEngine.EnsureInitialized(hmRoom, l21);
        hmRoom.SpeakerPositions["LFE"] = new RoomVertex(0.5, 0.5);
        var hmA = RoomPlacementOptimizer.ComputePressureHeatmap(hmRoom);
        hmRoom.SpeakerPositions["LFE"] = new RoomVertex(2.4, 2.6);
        var hmB = RoomPlacementOptimizer.ComputePressureHeatmap(hmRoom);
        Assert.Contains(Enumerable.Range(0, hmA.GetLength(0)), r => Math.Abs(hmA[r, 4] - hmB[r, 4]) > 1e-4);
    }

    private static List<CurvePoint> MakeFlatCurve(double ripple)
    {
        var list = new List<CurvePoint>();
        for (int i = 0; i < 60; i++)
        {
            double f = 25 * Math.Pow(16000 / 25.0, i / 59.0);
            list.Add(new CurvePoint(f, Math.Sin(i * 0.4) * ripple));
        }
        return list;
    }
}
