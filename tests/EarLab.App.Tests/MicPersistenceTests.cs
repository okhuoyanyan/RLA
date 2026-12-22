using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class MicPersistenceTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }
    };

    private static void AddRun(SpeakerSessionData data, MicPlanKind plan, int seed)
    {
        data.CompletedPlan = plan;
        data.Room = new RoomConfig
        {
            LayoutId = "7.1.4", WiringMode = SpeakerWiringMode.StandardDirect, SoundcardChannels = 12,
            RoomWidthM = 5, RoomLengthM = 6, ListenerFromFrontM = 3,
            ListenerEarHeightM = 1 + .01 * seed
        };
        var channels = SpeakerLayoutLibrary.Find(data.Room.LayoutId).Channels;
        data.PointReadings = MicPlan.Create(data.Room,plan).Select((point,index) =>
            new MicReading(point,channels.ToDictionary(c => c.Id, c =>
            {
                double tag = 100 * seed + 10 * index + c.WaveChannelIndex;
                return new SpeakerChannelMeasurement
                {
                    ChannelId = c.Id, ChannelName = c.Name, IsUsable = true,
                    RelativeSplDb = 65 + seed, AcousticDelayMs = tag / 100, SnrDb = 41, PeakDb = -15,
                    RawCalibrated = [new(40,index), new(80,0), new(1000,0)],
                    SmoothCalibrated = [new(40,seed + .1 * index), new(80,0), new(1000,0)],
                    PhaseDegrees = [new(40,-tag), new(80,0)],
                    TimeDomain = new() { EtcEnvelopeDb = [0, -tag], LowFreqDecaySec = seed / 10.0 }
                };
            }))).ToList();
        data.Measurements = MicPlan.Combine(plan,data.PointReadings);
        data.AbcdSlots[2].Name = $"听音区 {seed}";
        data.AbcdSlots[2].HasData = true;
        data.AbcdSlots[2].ToneSliderGains["vocal_fullness"] = -seed;
        data.ActiveAbcdIndex = 2;
        data.ToneSliderGains = new(data.AbcdSlots[2].ToneSliderGains);
        data.PlanKind = MicPlanKind.Listening9;
    }

    private static void CheckRun(SpeakerSessionData room, MicPlanKind plan, int seed)
    {
        Assert.Equal(MicPlanKind.Listening9, room.PlanKind);
        Assert.Equal(plan, room.CompletedPlan);
        Assert.Equal(1 + .01 * seed, room.Room.ListenerEarHeightM, 6);
        Assert.Equal(MicPlan.Create(room.Room,plan), room.PointReadings.Select(r => r.Point));
        Assert.Equal(12, room.Measurements.Count);
        var channels = SpeakerLayoutLibrary.Find("7.1.4").Channels;
        var combined = MicPlan.Combine(plan,room.PointReadings);
        foreach (var c in channels)
        {
            var actual = room.Measurements[c.Id];
            Assert.Equal(c.Id,actual.ChannelId);
            Assert.Equal(combined[c.Id].SmoothCalibrated[0].ValueDb, actual.SmoothCalibrated[0].ValueDb, 8);
            Assert.Equal((100 * seed + c.WaveChannelIndex) / 100.0, actual.AcousticDelayMs, 8);
            for (int i = 0; i < room.PointReadings.Count; i++)
            {
                var reading = room.PointReadings[i];
                Assert.Equal(12, reading.Channels.Count);
                var m = reading.Channels[c.Id];
                double tag = 100 * seed + 10 * i + c.WaveChannelIndex;
                Assert.Equal(-tag,m.TimeDomain!.EtcEnvelopeDb[1]);
                Assert.Equal(-tag,m.PhaseDegrees[0].ValueDb);
                Assert.Equal(i,m.RawCalibrated[0].ValueDb);
                Assert.Equal(seed + .1 * i,m.SmoothCalibrated[0].ValueDb, 8);
            }
        }
        Assert.Equal($"听音区 {seed}", room.AbcdSlots[2].Name);
        Assert.Equal(-seed, room.AbcdSlots[2].ToneSliderGains["vocal_fullness"]);
    }

    [Fact]
    public void ProjectCopyHistoryAndLocalRecoveryKeepIndependentPointSets()
    {
        string root = Directory.CreateTempSubdirectory("RLA-mic-offline-").FullName;
        string project = Path.Combine(root,"听音区.rlaroom"), copy = Path.Combine(root,"独立副本.rlaroom");
        using (var session = new EarLabSession(root))
        {
            AddRun(session.Speaker,MicPlanKind.Listening25,1);
            session.SaveSpeakerProjectTo(project);
            session.SaveSpeakerProjectTo(copy,copy:true);
            Assert.Equal(project,session.SpeakerProjectPath);
            session.ArchiveSpeakerGroup();
            session.Speaker.PointReadings[0].Channels["FL"].TimeDomain!.EtcEnvelopeDb[1] = -999;
            CheckRun(Assert.Single(session.Speaker.PreviousGroups),MicPlanKind.Listening25,1);
            AddRun(session.Speaker,MicPlanKind.Corners5,2);
            session.SaveSpeakerSession();
            Assert.Null(session.SaveError);
        }
        using (var restored = new EarLabSession(root))
        {
            CheckRun(restored.Speaker,MicPlanKind.Corners5,2);
            var saved = JsonSerializer.Deserialize<SpeakerSessionData>(File.ReadAllText(project),Options)!;
            restored.ReplaceSpeakerProject(saved,project);
            CheckRun(restored.Speaker,MicPlanKind.Corners5,2);
            var previous = Assert.Single(restored.Speaker.PreviousGroups);
            restored.RestoreSpeakerGroup(previous);
            CheckRun(restored.Speaker,MicPlanKind.Listening25,1);
            CheckRun(Assert.Single(restored.Speaker.PreviousGroups),MicPlanKind.Corners5,2);
            Assert.True(restored.LoadSpeakerAbcdSlotToBridge(3));
            CheckRun(restored.Speaker,MicPlanKind.Listening25,1);
            restored.SaveSpeakerSession();
            Assert.Null(restored.SaveError);
        }
        var independent = JsonSerializer.Deserialize<SpeakerSessionData>(File.ReadAllText(copy),Options)!;
        Assert.Empty(independent.PreviousGroups);
        CheckRun(independent,MicPlanKind.Listening25,1);
        using var reopened = new EarLabSession(root);
        CheckRun(reopened.Speaker,MicPlanKind.Listening25,1);
        Assert.Equal(3,reopened.Speaker.ActiveAbcdIndex);
        CheckRun(Assert.Single(reopened.Speaker.PreviousGroups),MicPlanKind.Corners5,2);
    }

    [Fact]
    public void LegacySingleMeasurementNeverCreatesImaginaryPoints()
    {
        var room = JsonSerializer.Deserialize<SpeakerSessionData>(
            """{"ProjectName":"旧房间","Measurements":{"FL":{"ChannelId":"FL","AcousticDelayMs":4.3}}}""", Options)!;
        Assert.Equal(MicPlanKind.Single, room.CompletedPlan);
        Assert.Empty(room.PointReadings);
        Assert.Equal(4.3,room.Measurements["FL"].AcousticDelayMs);
    }
}
