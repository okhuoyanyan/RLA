using EarLab.Dsp;
using Xunit;

namespace EarLab.Dsp.Tests;

public class SpeakerAcousticsTests
{
    [Fact]
    public void Layouts_IncludeAllRequiredTopologiesAndCorrectWiringDefaults()
    {
        foreach (string id in new[] { "2.0", "2.1", "4.0", "4.1", "5.1", "7.1", "5.1.2", "7.1.2", "5.1.4", "7.1.4" })
            Assert.NotNull(SpeakerLayoutLibrary.Find(id));

        Assert.Equal(SpeakerWiringMode.StereoDacPhysical21, SpeakerLayoutLibrary.DefaultWiringFor("2.1", 2));
        Assert.Equal(SpeakerWiringMode.VirtualPhantomCenter, SpeakerLayoutLibrary.DefaultWiringFor("4.1", 6));
        Assert.Equal(SpeakerWiringMode.VirtualNoCenterNoSub, SpeakerLayoutLibrary.DefaultWiringFor("4.0", 6));
        Assert.Equal(12, SpeakerLayoutLibrary.Find("7.1.4").TotalCount);
    }

    [Fact]
    public void RoomModes_TimingChirp_And_SubAlignment_WorkDeterministically()
    {
        var room = new RoomConfig { RoomLengthM = 5.0, RoomWidthM = 4.0, RoomHeightM = 2.8, LayoutId = "2.1" };
        var modes = RoomAcoustics.ComputeAxialModes(room);
        // 长度 5.0 m 一阶驻波理论值 = 343 / 10 = 34.3 Hz
        Assert.Contains(modes, m => m.Axis == "长度方向" && m.Order == 1 && Math.Abs(m.FrequencyHz - 34.3) < 0.2);

        double sch = RoomAcoustics.EstimateSchroederHz(room);
        Assert.InRange(sch, 200, 380);

        // 验证 REW 声学时间基准哨音互相关定位精度
        int fs = 48000;
        var chirp = RoomAcoustics.GenerateAcousticTimingChirp(fs);
        var buf = new double[fs * 2];
        int offset = 12345;
        Array.Copy(chirp, 0, buf, offset, chirp.Length);
        int found = RoomAcoustics.LocateTimingChirpSample(buf, chirp);
        Assert.InRange(Math.Abs(found - offset), 0, 2);

        // 验证 2.0->2.1 交界凹陷不能单独证明反相
        var grid = FrequencyCurve.CreateLogGrid(120, 20, 20000);
        var mains = grid.Select(f => new CurvePoint(f, 0)).ToList();
        var subCombined = grid.Select(f => new CurvePoint(f, f is > 65 and < 95 ? -8.5 : 0)).ToList();
        var coach = SubwooferAlignment.Analyze(mains, subCombined, 80, is20SplitterMode: true);
        Assert.False(coach.RecommendInvertPolarity);
        Assert.True(coach.CrossoverDipBeforeDb >= 5.0);
        Assert.Contains("无法确定相位", coach.KnobCoachSummary);
        Assert.Equal(coach.CrossoverDipBeforeDb, coach.CrossoverDipAfterDb);
    }

    [Fact]
    public void RoomEqOptimizer_CrushesPeaksWithoutDangerousDipBoost_And_ExportsVirtualApo()
    {
        var grid = FrequencyCurve.CreateLogGrid(240, 20, 20000);
        var target = RoomTargetLibrary.Find("harman_room").Points;
        // 制造 55 Hz 处 +12 dB 客厅驻波大峰 与 135 Hz 处 -12 dB 相位深谷
        var measured = grid.Select(f =>
        {
            double tv = FrequencyCurve.InterpolateLog(target, f);
            double peak = 12.0 * Math.Exp(-0.5 * Math.Pow(Math.Log2(f / 55.0) / 0.14, 2));
            double dip = -12.0 * Math.Exp(-0.5 * Math.Pow(Math.Log2(f / 135.0) / 0.12, 2));
            return new CurvePoint(f, tv + peak + dip);
        }).ToList();

        var res = RoomEqOptimizer.FitRoomChannel(measured, target, schroederHz: 300, maxBands: 14);
        Assert.True(res.Bands.Count > 0);
        Assert.True(res.AfterWeightedRmsDb < res.BeforeWeightedRmsDb);
        // 严守 REW 铁律：单段提升不得无限制硬推（最高不超过 6.5 dB）
        Assert.All(res.Bands, b => Assert.True(b.GainDb <= 6.5));

        var layout40 = SpeakerLayoutLibrary.Find("4.0");
        var room40 = new RoomConfig { LayoutId = "4.0", WiringMode = SpeakerWiringMode.VirtualNoCenterNoSub };
        var delays = RoomAcoustics.ComputeDelays(layout40, room40).ToDictionary(d => d.ChannelId);
        var apo = MultiChannelApoExporter.BuildConfig(
            room40, layout40,
            new Dictionary<string, IReadOnlyList<EqBand>> { ["FL"] = res.Bands, ["FR"] = res.Bands },
            delays, "客厅4.0测试");

        Assert.Contains("Copy: L=L+0.707*C+0.5*LFE", apo);
        Assert.Contains("Filter: ON HPQ Fc 38.0 Hz", apo);
    }

    [Fact]
    public void RoomGeometryEngine_DetectsRearPortClearance_Sbir_And_MirrorReflections()
    {
        var layout = SpeakerLayoutLibrary.Find("2.1");
        var room = new RoomConfig
        {
            LayoutId = "2.1",
            RoomShapeId = "l_right",
            RoomWidthM = 4.2,
            RoomLengthM = 5.0,
            RoomHeightM = 2.8,
            ListenerFromFrontM = 2.5, // 正好 50% 驻波坑
            SpeakerDepthCm = 30,
            PortLocation = BassPortLocation.Rear
        };
        room.Polygon = RoomGeometryEngine.BuildPresetPolygon("l_right", 4.2, 5.0);
        RoomGeometryEngine.EnsureInitialized(room, layout);
        // 把 FL 拉到离前墙仅 22 cm（中心 22 cm - 半深 15 cm = 背面仅 7 cm）
        room.SpeakerPositions["FL"] = new RoomVertex(1.1, 0.22);

        var adv = RoomGeometryEngine.EvaluateDiagnostics(room, layout);
        Assert.Contains(adv, a => a.Severity == AdviceSeverity.Critical && a.Category == "后置倒相孔");
        Assert.Contains(adv, a => a.Category == "听音位建议" && a.Title.Contains("50%"));

        var refs = RoomGeometryEngine.ComputeFirstReflections(room, layout);
        Assert.Contains(refs, r => r.WallLabel.Contains("侧墙") && r.Treatment == TreatmentKind.Absorption);
        Assert.Contains(refs, r => r.WallLabel == "天花板" && r.Treatment == TreatmentKind.Absorption);
        Assert.Contains(refs, r => r.WallLabel == "后墙" && r.Treatment == TreatmentKind.Diffusion);

        // 3D 家具遮挡与预估频响仿真测试：在主箱与人耳之间放置 90 cm 高器材架
        room.Obstacles.Add(new RoomObstacle
        {
            Name = "器材架", Kind = ObstacleKind.EquipmentRack,
            CenterX = 1.6, CenterY = 1.4, WidthM = 1.5, DepthM = 0.6, HeightM = 0.95
        });
        var sim = RoomGeometryEngine.SimulatePlacement(room, layout);
        Assert.Contains(sim.ObstacleAlerts, o => o.DirectPathBlocked && o.Severity == AdviceSeverity.Critical);
        Assert.True(sim.PredictedLowMidCurve.Count > 100);
        Assert.InRange(sim.OverallScore, 10, 100);
    }
}
