using System.IO;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class RigFitGuardTests
{
    private static EarLabSession Offline() => new(Directory.CreateTempSubdirectory("RlaRigFit-").FullName);

    private static MeasurementResult Shot(RigProfile? profile) => new()
    {
        MeasurementRig = profile, Side = ChannelSide.Left, HasSignal = true, Quality = "Usable",
        CaptureSampleRate = 48000, OutputSampleRate = 48000, PeakDb = -7,
        NoiseFloorDb = -45, SignalRmsDb = -20, SnrDb = 25,
        RawUncalibrated = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, 0)).ToList(),
        SmoothCalibrated = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, 0)).ToList()
    };

    [Fact]
    public void RepeatsRequireIdenticalRigProfiles()
    {
        using var session = Offline();
        var rig = new RigProfile { Kind = RigKind.Iec711, Model = "A" };
        var merged = GuidedAutoRunner.MergeSweepRepeats(session, [Shot(rig), Shot(rig with { })]);
        Assert.Equal(rig, merged.MeasurementRig);
        foreach (var other in new RigProfile?[] { null, rig with { Model = "B" }, rig with { Kind = RigKind.Bk5128 } })
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                GuidedAutoRunner.MergeSweepRepeats(session, [Shot(rig), Shot(other)]));
            Assert.Contains("人工耳档案不一致", ex.Message);
        }
    }

    [Theory]
    [InlineData(RigKind.Unknown, "harman-ie-2019")]
    [InlineData(RigKind.Bk5128, "harman-ie-2019")]
    [InlineData(RigKind.Bk5128, "")]
    [InlineData(RigKind.Iec711, "missing")]
    [InlineData(RigKind.Iec711, "lmg-5128-06")]
    [InlineData(RigKind.Iec711, "unverified")]
    public async Task BlockedFitDoesNotPickFallbackOrReplaceSlots(RigKind original, string targetId)
    {
        using var session = Offline();
        session.Settings.InputDeviceId = "offline";
        session.Settings.MeasurementRigs["offline"] = new RigProfile { Kind = RigKind.Iec711 };
        session.SetMeasurement(Shot(original == RigKind.Unknown ? null : new RigProfile { Kind = original }));
        session.Targets.Add(new TargetCurve { Id = "unverified", Rig = "711", Points = session.Left!.SmoothCalibrated });
        session.TargetId = targetId;
        Assert.Contains(session.Targets, t => t.Id == "harman-ie-2019");
        var slots = session.AbcdSlots.Select(s => s.SavedAt).ToArray();
        var progress = new List<string>();
        var result = await GuidedAutoRunner.FitWithDefaultsAsync(session, progress: progress.Add);
        Assert.False(result.Success);
        Assert.Empty(progress);
        Assert.Equal(targetId, session.TargetId);
        Assert.Empty(session.CurrentBands);
        Assert.Equal(slots, session.AbcdSlots.Select(s => s.SavedAt));
    }

    [Theory]
    [InlineData(RigKind.Iec711, "harman-ie-2019", RigKind.Bk5128)]
    [InlineData(RigKind.Bk5128, "lmg-5128-06", RigKind.Iec711)]
    public async Task OfflineFitUsesOriginalRigWhileLiveVerificationRequiresSameRig(
        RigKind original, string targetId, RigKind current)
    {
        using var session = Offline();
        session.Settings.InputDeviceId = "offline";
        session.Settings.MeasurementRigs["offline"] = new RigProfile { Kind = current };
        session.SetMeasurement(Shot(new RigProfile { Kind = original }));
        session.TargetId = targetId;
        Assert.False(GuidedAutoRunner.CanVerifyRig(session));
        var rejected = await GuidedAutoRunner.FitWithDefaultsAsync(session, runAcousticVerification: true);
        Assert.False(rejected.Success);
        Assert.Contains("原测量", rejected.Message);
        var fit = await GuidedAutoRunner.FitWithDefaultsAsync(session);
        Assert.True(fit.Success, fit.Message);
        Assert.NotEmpty(session.CurrentBands);
        Assert.Equal(original, session.Left!.MeasurementRig!.Kind);
    }

    [Fact]
    public async Task EffectiveCurveCannotSubstituteAnotherRig()
    {
        using var session = Offline();
        session.SetMeasurement(Shot(new RigProfile { Kind = RigKind.Iec711 }));
        session.TargetId = "harman-ie-2019";
        var other = session.Targets.Single(t => t.Id == "lmg-5128-06");
        var blocked = await GuidedAutoRunner.FitWithDefaultsAsync(session, effectiveTargetPoints: other.Points);
        Assert.False(blocked.Success);
        Assert.Contains("拟合曲线", blocked.Message);
        Assert.Empty(session.CurrentBands);
    }

    [Fact]
    public async Task SwitchingToIncompatibleTargetDuringFitPreservesEq()
    {
        using var session = Offline();
        session.SetMeasurement(Shot(new RigProfile { Kind = RigKind.Iec711 }));
        session.TargetId = "harman-ie-2019";
        var result = await GuidedAutoRunner.FitWithDefaultsAsync(session, progress: _ => session.TargetId = "lmg-5128-06");
        Assert.False(result.Success);
        Assert.Equal("lmg-5128-06", session.TargetId);
        Assert.Empty(session.CurrentBands);
    }
}
