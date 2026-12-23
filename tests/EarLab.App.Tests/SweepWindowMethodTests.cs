using System.IO;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.App.Views;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class SweepWindowMethodTests
{
    [Theory]
    [InlineData(true, "sweep-gate-v3-bass300")]
    [InlineData(false, "sweep-gate-v2")]
    public void ActualWindowDeterminesMethodAndLabel(bool extended, string expected)
    {
        var detail = new SweepTimeAnalysis { ExtendedBassWindow = extended };
        var method = AudioService.SweepMethod(detail);
        Assert.Equal(expected, method);
        var note = TimeAnalysisWindow.SweepWindowNote(method);
        Assert.Contains("120 ms", note);
        Assert.Equal(extended, note.Contains("300 ms"));
        Assert.Equal(extended, note.Contains("60–100 Hz"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    public void UnknownMethodsDoNotClaimAWindow(string? method)
    {
        Assert.DoesNotContain("ms", TimeAnalysisWindow.SweepWindowNote(method));
    }

    [Theory]
    [InlineData("sweep-gate-v3-bass300", "sweep-gate-v2")]
    [InlineData("sweep-gate-v2", "sweep-gate-v3-bass300")]
    [InlineData(null, "sweep-gate-v3-bass300")]
    public void MixedSweepMethodsCannotBeAveraged(string? first, string second)
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RlaSweep-").FullName);
        MeasurementResult Trial(string? method) => new() { ModeCode = "M1", AnalysisMethod = method };
        var error = Assert.Throws<InvalidOperationException>(() =>
            GuidedAutoRunner.MergeSweepRepeats(session, [Trial(first), Trial(first), Trial(second)]));
        Assert.Contains("分析方法不一致", error.Message);
    }
}
