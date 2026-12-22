using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public sealed class MicPlanTests
{
    private static RoomConfig Room() => new()
    {
        RoomWidthM = 4, RoomLengthM = 6, ListenerFromFrontM = 3, ListenerEarHeightM = 1.15,
        Polygon = [new(0, 0), new(4, 0), new(4, 6), new(0, 6)]
    };

    [Theory]
    [InlineData(MicPlanKind.Single, 1)]
    [InlineData(MicPlanKind.Listening5, 5)]
    [InlineData(MicPlanKind.Listening9, 9)]
    [InlineData(MicPlanKind.Listening25, 25)]
    [InlineData(MicPlanKind.Corners5, 5)]
    public void PlansStartAtEarAndStaySeparated(MicPlanKind kind, int count)
    {
        var room = Room();
        var points = MicPlan.Create(room, kind);
        Assert.Equal(count, points.Count);
        Assert.Equal(new MicPoint("主听位", 2, 3, 1.15), points[0]);
        Assert.Equal(count, points.DistinctBy(p => p.Name).Count());
        Assert.Equal(points, MicPlan.Create(room, kind));
        foreach (var p in points)
        {
            Assert.Equal(1.15, p.Height);
            Assert.InRange(p.X, .15, 3.85);
            Assert.InRange(p.Y, .15, 5.85);
            foreach (var q in points.Where(q => q != p))
                Assert.True(Math.Pow(p.X - q.X, 2) + Math.Pow(p.Y - q.Y, 2) >= .299 * .299);
        }
        if (kind == MicPlanKind.Corners5)
        {
            Assert.Equal([(0.35, 0.35), (3.65, 0.35), (3.65, 5.65), (0.35, 5.65)],
                points.Skip(1).Select(p => (p.X, p.Y)));
            return;
        }
        int radius = kind == MicPlanKind.Single ? 0 : kind == MicPlanKind.Listening25 ? 2 : 1;
        var expected = from x in Enumerable.Range(-radius, 2 * radius + 1)
                       from y in Enumerable.Range(-radius, 2 * radius + 1)
                       where kind != MicPlanKind.Listening5 || x == 0 || y == 0
                       select (X: Math.Round(2 + .35 * x, 3), Y: Math.Round(3 + .35 * y, 3));
        Assert.Equal(expected.Order(), points.Select(p => (p.X, p.Y)).Order());
    }

    [Fact]
    public void ConcaveRearWallAndBlockedCornerUseInteriorPositions()
    {
        var room = Room();
        room.Polygon = [new(0,0), new(4,0), new(4,4), new(2.8,4), new(2.8,6), new(0,6)];
        room.SpeakerPositions["FL"] = new(.35,.35);
        room.Obstacles.Add(new() { CenterX = 3.65, CenterY = .35, WidthM = .4, DepthM = .4, HeightM = 2 });
        var corners = MicPlan.Create(room, MicPlanKind.Corners5);
        Assert.Equal(5, corners.Count);
        foreach (var p in corners.Skip(1))
        {
            Assert.True(RoomGeometryEngine.IsInsidePolygon(new(p.X,p.Y), room.Polygon));
            Assert.False(p.X > 2.8 && p.Y > 4);
            Assert.True(Math.Pow(p.X - .35, 2) + Math.Pow(p.Y - .35, 2) >= .09);
            Assert.False(Math.Abs(p.X - 3.65) < .28 && Math.Abs(p.Y - .35) < .28);
        }
        room.ListenerOffsetX = .6;
        room.ListenerFromFrontM = 5;
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, MicPlanKind.Listening5));
    }

    [Fact]
    public void AGridNeverShrinksOrMovesAroundABarrier()
    {
        var room = Room();
        room.ListenerOffsetX = -1.4;
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, MicPlanKind.Listening25));
        Assert.Equal(9, MicPlan.Create(room, MicPlanKind.Listening9).Count);
        room.ListenerOffsetX = 0;
        var block = new RoomObstacle { CenterX = 2.35, CenterY = 3, WidthM = .2, DepthM = .2, HeightM = .45 };
        room.Obstacles.Add(block);
        Assert.Equal(5, MicPlan.Create(room, MicPlanKind.Listening5).Count);
        block.HeightM = 1.5;
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, MicPlanKind.Listening5));
        block.BaseElevationM = 1.8;
        Assert.Equal(5, MicPlan.Create(room, MicPlanKind.Listening5).Count);
        room.SpeakerPositions["FR"] = new(2.35,3.1);
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, MicPlanKind.Listening5));
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, (MicPlanKind)123));
    }

    [Theory]
    [InlineData(MicPlanKind.Single)]
    [InlineData(MicPlanKind.Listening5)]
    [InlineData(MicPlanKind.Corners5)]
    public void MainPointAlsoRequiresClearance(MicPlanKind kind)
    {
        var room = Room();
        room.Obstacles.Add(new() { CenterX = 2, CenterY = 3, WidthM = .2, DepthM = .2, HeightM = 2 });
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, kind));
        room.Obstacles.Clear();
        room.SpeakerPositions["FL"] = new(2,3);
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, kind));
        room.SpeakerPositions.Clear();
        room.ListenerEarHeightM = double.NaN;
        Assert.Throws<InvalidOperationException>(() => MicPlan.Create(room, kind));
    }

    private static SpeakerChannelMeasurement Channel(string id, int index)
    {
        // 主听位与其余点各有不同的整体电平，只有末点在参考频带以外多出 10 dB。
        double offset = new[] { 7, -13, 4, 19, -22 }[index % 5];
        var freqs = id == "LFE" ? new[] { 25, 40, 80, 100, 150 } : new[] { 100, 250, 1000, 2000, 8000 };
        List<CurvePoint> Trace(double bump) => freqs.Select(f =>
            new CurvePoint(f, offset + (f == freqs[0] && index == 4 ? bump : 0))).ToList();
        return new()
        {
            ChannelId = id, ChannelName = id, IsUsable = true, Quality = index == 1 ? "Usable" : "Good",
            SnrDb = 50 - index, PeakDb = -30 + index, AcousticDelayMs = 3.2 + index, RelativeSplDb = 75 + index,
            SmoothCalibrated = Trace(10), RawCalibrated = Trace(20),
            TimeDomain = new() { LowFreqDecaySec = .25 + index, EtcEnvelopeDb = [0, -10 - index] },
            PhaseDegrees = [new(80, -23 - index), new(100, 12 + index)]
        };
    }

    private static List<MicReading> Measurements(MicPlanKind kind) =>
        MicPlan.Create(Room(),kind).Select((p,i) =>
            new MicReading(p, new() { ["FL"] = Channel("FL",i), ["LFE"] = Channel("LFE",i) })).ToList();

    [Theory]
    [InlineData(MicPlanKind.Listening5)]
    [InlineData(MicPlanKind.Listening9)]
    [InlineData(MicPlanKind.Listening25)]
    public void MeanIsInPowerAfterLevelAlignmentButTimingIsFromListener(MicPlanKind kind)
    {
        var input = Measurements(kind);
        int n = input.Count;
        var combined = MicPlan.Combine(kind, input);
        Assert.Equal(2, combined.Count);
        foreach (var m in combined.Values)
        {
            Assert.Equal(10 * Math.Log10((n - 1 + 10.0) / n), m.SmoothCalibrated[0].ValueDb, 8);
            Assert.Equal(10 * Math.Log10((n - 1 + 100.0) / n), m.RawCalibrated[0].ValueDb, 8);
            Assert.All(m.SmoothCalibrated.Skip(1), p => Assert.Equal(0, p.ValueDb, 8));
            Assert.Equal(3.2, m.AcousticDelayMs);
            Assert.Equal(75, m.RelativeSplDb);
            Assert.Equal(.25, m.TimeDomain!.LowFreqDecaySec);
            Assert.Equal(-10, m.TimeDomain.EtcEnvelopeDb[1]);
            Assert.Equal(-23, m.PhaseDegrees[0].ValueDb);
            Assert.Equal(50 - (n - 1), m.SnrDb);
            Assert.Equal(-30 + n - 1, m.PeakDb);
            Assert.Equal("Usable", m.Quality);
            Assert.Equal(-12, input[4].Channels[m.ChannelId].SmoothCalibrated[0].ValueDb);
        }
    }

    [Theory]
    [InlineData(MicPlanKind.Single)]
    [InlineData(MicPlanKind.Corners5)]
    public void CornerResponsesAreForDiagnosisOnly(MicPlanKind kind)
    {
        var data = Measurements(kind);
        var combined = MicPlan.Combine(kind, data);
        Assert.All(combined.Values, c =>
        {
            Assert.Equal(7, c.RawCalibrated[0].ValueDb);
            Assert.Equal(7, c.SmoothCalibrated[0].ValueDb);
            Assert.Equal(50, c.SnrDb);
            Assert.Equal("Good", c.Quality);
        });
    }

    [Fact]
    public void AllTwelveChannelsUseIdsEvenWhenDisplayNamesAreMissing()
    {
        var layout = SpeakerLayoutLibrary.Find("7.1.4");
        var data = MicPlan.Create(Room(), MicPlanKind.Listening5).Select((p,i) =>
            new MicReading(p, layout.Channels.ToDictionary(c => c.Id, c =>
            {
                var m = Channel(c.Id,i);
                m.ChannelName = "";
                m.AcousticDelayMs = 2 * i + c.WaveChannelIndex * .3;
                return m;
            }))).ToList();
        var result = MicPlan.Combine(MicPlanKind.Listening5,data);
        Assert.Equal(12,result.Count);
        foreach (var c in layout.Channels)
        {
            Assert.Equal(c.Id,result[c.Id].ChannelId);
            Assert.Equal(c.WaveChannelIndex * .3,result[c.Id].AcousticDelayMs, 6);
        }
        data[^1].Channels["TRR"].IsUsable = false;
        Assert.Throws<InvalidOperationException>(() => MicPlan.Combine(MicPlanKind.Listening5,data));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("blankId")]
    [InlineData("badSpl")]
    [InlineData("badSnr")]
    [InlineData("duplicate")]
    [InlineData("unusable")]
    [InlineData("missingChannel")]
    [InlineData("wrongId")]
    [InlineData("missingRaw")]
    [InlineData("wrongGrid")]
    [InlineData("badCurve")]
    [InlineData("badPosition")]
    [InlineData("badTiming")]
    [InlineData("duplicateFrequency")]
    [InlineData("reversed")]
    public void RejectIncompleteOrInvalidSets(string defect)
    {
        var data = Measurements(MicPlanKind.Listening5);
        var m = data[^1].Channels["FL"];
        switch (defect)
        {
            case "blankId":
                foreach (var entry in data)
                {
                    var channel = entry.Channels["FL"];
                    channel.ChannelId = " ";
                    entry.Channels.Remove("FL");
                    entry.Channels.Add(channel.ChannelId,channel);
                }
                break;
            case "badSpl": m.RelativeSplDb = double.NaN; break;
            case "badSnr": m.SnrDb = double.NegativeInfinity; break;
            case "missing": data.RemoveAt(1); break;
            case "duplicate": data[1] = data[0]; break;
            case "unusable": m.IsUsable = false; break;
            case "missingChannel": data[1].Channels.Remove("LFE"); break;
            case "wrongId": m.ChannelId = "FR"; break;
            case "missingRaw": m.RawCalibrated.Clear(); break;
            case "wrongGrid": m.SmoothCalibrated[0].Frequency += 1; break;
            case "badCurve": m.SmoothCalibrated[1].ValueDb = double.NaN; break;
            case "badPosition": data[0] = data[0] with { Point = data[0].Point with { X = double.NaN } }; break;
            case "badTiming": m.AcousticDelayMs = double.PositiveInfinity; break;
            case "duplicateFrequency":
                foreach (var r in data) r.Channels["FL"].SmoothCalibrated[1].Frequency = 100;
                break;
            case "reversed":
                foreach (var r in data) r.Channels["FL"].SmoothCalibrated.Reverse();
                break;
        }
        Assert.Throws<InvalidOperationException>(() => MicPlan.Combine(MicPlanKind.Listening5, data));
    }
}
