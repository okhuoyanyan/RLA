using System.IO;
using System.Text.Json;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.App.Views;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class RigProfileTests
{
    private static readonly RigProfile Rig = new()
    {
        Kind = RigKind.Iec711, Manufacturer = "厂商", Model = "型号", Pinna = "软耳廓"
    };

    [Fact]
    public void PairReviewRequiresTheSameRigIncludingPinna()
    {
        var left = new MeasurementResult { InputDeviceId = "MIC", MeasurementRig = Rig };
        var right = new MeasurementResult { InputDeviceId = "mic", MeasurementRig = Rig with { }, Side = ChannelSide.Right };
        Assert.True(MeasurementReview.SameSetup(left, right));
        right.MeasurementRig = Rig with { Pinna = "另一副耳廓" };
        Assert.False(MeasurementReview.SameSetup(left, right));
        right.MeasurementRig = null;
        Assert.False(MeasurementReview.SameSetup(left, right));
        left.MeasurementRig = null;
        Assert.True(MeasurementReview.SameSetup(left, right));
    }

    [Fact]
    public void LegacySettingsAndCaseVariantsDoNotEraseOtherSettings()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""
            {"FitBands":5,"MeasurementRigs":{"MIC":{"Kind":1},"mic":{"Kind":3}}}
            """)!;
        Assert.Equal(5, settings.FitBands);
        Assert.Single(settings.MeasurementRigs);
        Assert.Equal(RigKind.Bk5128, settings.MeasurementRigs["MiC"].Kind);
        Assert.Empty(JsonSerializer.Deserialize<AppSettings>("{}")!.MeasurementRigs);
        Assert.Empty(JsonSerializer.Deserialize<AppSettings>("""{"MeasurementRigs":null}""")!.MeasurementRigs);
    }

    [Fact]
    public void InputProfilesSurviveRestartAndCaptureUsesRequestedInput()
    {
        var root = Directory.CreateTempSubdirectory("RlaRig-").FullName;
        using (var session = new EarLabSession(root))
        {
            session.SelectInputDevice("Mic-A");
            session.SetCurrentRig(Rig);
            session.Settings.OutputDeviceId = "other";
            Assert.Equal(Rig, session.CurrentRig);
            session.SelectInputDevice("Mic-B");
            Assert.Equal(RigKind.Unknown, session.CurrentRig.Kind);
            session.SetCurrentRig(new() { Kind = RigKind.Bk5128 });
            var snapshot = session.Audio.RigForInput("mic-a");
            session.SelectInputDevice("MIC-A");
            session.SetCurrentRig(Rig with { Model = "新型号" });
            Assert.Equal(Rig, snapshot);
            session.SetMeasurement(new() { InputDeviceId = "Mic-A", MeasurementRig = snapshot });
        }
        using var restored = new EarLabSession(root);
        Assert.Equal(2, restored.Settings.MeasurementRigs.Count);
        Assert.Equal("新型号", restored.Audio.RigForInput("mic-a").Model);
        Assert.Equal(RigKind.Bk5128, restored.Audio.RigForInput("MIC-B").Kind);
        Assert.Equal(Rig, restored.Left?.MeasurementRig);
    }

    [Theory]
    [InlineData(null, null, RigKind.Unknown, false)]
    [InlineData(RigKind.Iec711, null, RigKind.Iec711, false)]
    [InlineData(null, RigKind.Bk5128, RigKind.Bk5128, false)]
    [InlineData(RigKind.Iec711, RigKind.Unknown, RigKind.Unknown, false)]
    [InlineData(RigKind.Unknown, RigKind.GrasRa0045, RigKind.Unknown, false)]
    [InlineData(RigKind.GrasRa0045, RigKind.Iec711, RigKind.Unknown, true)]
    [InlineData(RigKind.GrasRa0045, RigKind.GrasRa0045, RigKind.GrasRa0045, false)]
    public void TypeComesOnlyFromMeasurements(RigKind? left, RigKind? right, RigKind expected, bool conflict)
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RlaRig-").FullName);
        session.SelectInputDevice("mic");
        session.SetCurrentRig(new() { Kind = RigKind.Custom });
        if (left.HasValue) session.SetMeasurement(new() { MeasurementRig = new() { Kind = left.Value } });
        if (right.HasValue) session.SetMeasurement(new() { Side = ChannelSide.Right, MeasurementRig = new() { Kind = right.Value } });
        Assert.Equal(expected, session.MeasuredRigKind);
        Assert.Equal(conflict, session.RigConflict);
    }

    [Fact]
    public void LegacyResultsRequireExplicitConfirmationPerEarAndCannotBeRetagged()
    {
        var root = Directory.CreateTempSubdirectory("RlaRig-").FullName;
        using (var session = new EarLabSession(root))
        {
            var older = new MeasurementResult { InputDeviceId = "mic" };
            var current = new MeasurementResult { InputDeviceId = "mic" };
            session.SetMeasurement(older);
            session.SetMeasurement(current);
            session.SetMeasurement(new() { Side = ChannelSide.Right, MeasurementRig = new() });
            session.SelectInputDevice("mic");
            session.SetCurrentRig(Rig);
            Assert.Null(current.MeasurementRig);
            Assert.False(session.ConfirmMeasurementRig(older, Rig));
            Assert.False(session.ConfirmMeasurementRig(current, new()));
            Assert.True(session.ConfirmMeasurementRig(current, Rig));
            Assert.False(session.ConfirmMeasurementRig(current, new() { Kind = RigKind.Bk5128 }));
            session.SetMeasurement(older);
            Assert.Null(older.MeasurementRig);
            session.SetMeasurement(current);
        }
        using var restored = new EarLabSession(root);
        Assert.Equal(Rig, restored.Left?.MeasurementRig);
        Assert.Equal(RigKind.Unknown, restored.Right?.MeasurementRig?.Kind);
        Assert.Equal(RigKind.Unknown, restored.MeasuredRigKind);
        Assert.False(restored.RigConflict);
    }
}
