using EarLab.Dsp;
using Xunit;

namespace EarLab.Dsp.Tests;

public class RoomMeasurementTests
{
    private const int Fs = 48000;

    [Theory]
    [InlineData("FL", 0, 15000)]
    [InlineData("FR", 96, 30000)]
    [InlineData("FR", -48, 20000)]
    public void ReferenceRemovesIndependentStartupDelay(string id, int delta, int startup)
    {
        var channel = SpeakerLayoutLibrary.Find("2.0").Channels.Single(c => c.Id == id);
        var (output, sweep, chirp, _) = SpeakerSweep.Build(Fs, 2, channel, SpeakerWiringMode.StandardDirect, .1, true);
        Assert.NotEmpty(chirp);
        var mono = new double[output.Length / 2 + startup + Fs / 4];
        for (int i = 0; i < output.Length / 2; i++)
        {
            mono[i + startup] += output[i * 2];
            mono[i + startup + delta] += output[i * 2 + 1];
        }
        var result = SpeakerSweep.AnalyzeCapture(mono, Fs, sweep, chirp, Fs);
        Assert.Equal(delta / 48.0, result.DelayMs!.Value, 2);
        Assert.InRange(result.RmsDb, -23.5, -22.9);
        Assert.True(result.Impulse.ValidTailSamples >= Fs * .65);
    }

    [Fact]
    public void NoiseCannotServeAsTimingReference()
    {
        var rng = new Random(121);
        var noise = Enumerable.Range(0, Fs).Select(i => rng.NextDouble() - .5).ToArray();
        Assert.Equal(-1, RoomAcoustics.LocateTimingChirpSample(noise, RoomAcoustics.GenerateAcousticTimingChirp(Fs)));
    }

    private static SweepImpulseResult Decay(double rt)
    {
        var rng = new Random(301);
        var ir = Enumerable.Range(0, Fs).Select(i =>
            (rng.NextDouble() - .5) * Math.Pow(10, -3 * i / (Fs * rt))).ToArray();
        ir[0] = .51;
        return new([], ir, Fs, 0, 220);
    }

    [Fact]
    public void KnownExponentialDecayAndBroadbandClarity()
    {
        var report = RoomImpulseAnalysis.Analyze(Decay(.6));
        var band = report.BandDecays.Single(b => b.CenterHz == 2000);
        Assert.InRange(band.EdtSec, .48, .72);
        Assert.InRange(band.T20Sec, .55, .65);
        Assert.InRange(band.T30Sec, .55, .65);
        // C(t) = 10 log10(exp(ln(10^6) t / RT) - 1)
        Assert.True(report.HasClarityC50 && report.HasClarityC80);
        Assert.InRange(report.ClarityC50Db, 3.0, 3.7);
        Assert.InRange(report.ClarityC80Db, 6.9, 7.6);
    }

    [Fact]
    public void StationaryNoiseAndShortTailCannotProduceValidDecayOrClarity()
    {
        foreach (var report in new[] { RoomImpulseAnalysis.Analyze(Decay(double.PositiveInfinity)),
            RoomImpulseAnalysis.Analyze(Decay(.6), validTailSamples: Fs / 10) })
        {
            Assert.DoesNotContain(report.BandDecays, b => b.Reliable);
            Assert.False(report.HasClarityC50 || report.HasClarityC80);
            Assert.Empty(report.LowFreqSlices);
            Assert.DoesNotContain("均衡", report.SummaryVerdict);
        }
    }

    [Fact]
    public void SubwooferStaysWithinExcitedBand()
    {
        var report = RoomImpulseAnalysis.Analyze(Decay(.65), "LFE", true, 180);
        Assert.Empty(report.EarlyReflections);
        Assert.False(report.HasClarityC50);
        Assert.All(report.BandDecays, b => Assert.True(b.CenterHz * Math.Sqrt(2) <= 180));
        Assert.All(report.LowFreqSlices, s => Assert.True(s.FreqHz * Math.Pow(2, .22) <= 180));
    }

    [Fact]
    public void LowPassGridSurvivesSmoothingSpatialAverageAndEq()
    {
        var curve = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, f is > 50 and < 65 ? 7 : 0)).ToList();
        var (raw, smooth) = SpeakerSweep.PrepareResponse(new(curve, [], Fs, 0, 220), 180, true, null);
        var readings = Enumerable.Range(0, 5).Select(i => new MicReading(new("测试", i, 1, 1), new()
        {
            ["LFE"] = new() { ChannelId = "LFE", IsUsable = true, RawCalibrated = raw, SmoothCalibrated = smooth }
        })).ToList();
        var avg = MicPlan.Combine(MicPlanKind.Listening5, readings)["LFE"];
        Assert.Equal(raw[^1].Frequency, avg.SmoothCalibrated[^1].Frequency);
        Assert.InRange(avg.SmoothCalibrated[^1].Frequency, 170, 180);
        Assert.Equal(0, FrequencyCurve.InterpolateLog(avg.SmoothCalibrated, 80), 6);
        var fit = RoomEqOptimizer.FitRoomChannel(avg.SmoothCalibrated, RoomTargetLibrary.Find(null).Points);
        Assert.NotEmpty(fit.Bands);
        Assert.All(fit.Bands, b => Assert.InRange(b.Frequency, 30, raw[^1].Frequency));
        Assert.True(fit.AfterWeightedRmsDb < fit.BeforeWeightedRmsDb);
        readings[2].Channels["LFE"].CaptureSetup = "不同的麦克风";
        Assert.Throws<InvalidOperationException>(() => MicPlan.Combine(MicPlanKind.Listening5, readings));
    }

    [Fact]
    public void ChirpOnlyAndTruncatedRecordingDoNotPassAsMeasurement()
    {
        var ch = SpeakerLayoutLibrary.Find("2.0").Channels.Single(c => c.Id == "FR");
        var (output, sweep, chirp, _) = SpeakerSweep.Build(Fs, 2, ch, SpeakerWiringMode.StandardDirect, .1, true);
        var mono = Enumerable.Range(0, output.Length / 2).Select(i => (double)output[2 * i]).ToArray();
        Assert.Throws<InvalidOperationException>(() => SpeakerSweep.AnalyzeCapture(mono, Fs, sweep, chirp, Fs));
        for (int i = 0; i < mono.Length; i++) mono[i] += output[2 * i + 1];
        Assert.Throws<InvalidOperationException>(() => SpeakerSweep.AnalyzeCapture(mono[..^26000], Fs, sweep, chirp, Fs));
    }

    [Fact]
    public void NoiseCanLeaveEnoughRoomForT20ButNotT30()
    {
        var decay = Decay(.55);
        var random = new Random(802);
        for (int i = 0; i < decay.ImpulseResponse.Length; i++)
            decay.ImpulseResponse[i] += (random.NextDouble() - .5) * .011;
        var band = RoomImpulseAnalysis.Analyze(decay).BandDecays.Single(b => b.CenterHz == 4000);
        Assert.InRange(band.T20Sec, .49, .61);
        Assert.Equal(0, band.T30Sec);
        Assert.Equal(band.T20Sec, band.Rt60BestSec);
    }

    [Fact]
    public void DifferentDevicesCannotProduceRoomChangeOrEqSuggestions()
    {
        var before = new SpeakerChannelMeasurement { ChannelId = "FL", CaptureSetup = "A" };
        var after = new SpeakerChannelMeasurement { ChannelId = "FL", CaptureSetup = "B" };
        var delta = RoomImpulseAnalysis.CompareDailySnapshot(before, after);
        Assert.False(delta.NeedsRefresh);
        Assert.Empty(delta.ResidualCurve);
        Assert.Contains("不一致", RoomImpulseAnalysis.CompareTreatment(before, after).VerdictHeadline);
    }
}
