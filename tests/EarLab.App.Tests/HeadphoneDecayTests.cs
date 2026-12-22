using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class HeadphoneDecayTests
{
    private static MeasurementResult Ir(double hz = 0, double tauMs = 25, int fs = 48000, int ms = 90,
        ChannelSide side = ChannelSide.Left)
    {
        var m = new MeasurementResult { Side = side, ModeCode = "M1", CaptureSampleRate = fs,
            Quality = "Good", HasSignal = true, ImpulsePeakIndex = 0 };
        for (int i = 0; i < fs * ms / 1000; i++)
        {
            double t = i / (double)fs;
            m.ImpulseResponse.Add(i == 0 ? 1 : .08 * Math.Exp(-1000 * t / tauMs) * Math.Sin(2 * Math.PI * hz * t));
        }
        return m;
    }

    [Fact]
    public void WaterfallUsesOnePhysicalClockAndDoesNotExtendTruncatedData()
    {
        var capture = Ir(120,40);
        var ir = capture.ImpulseResponse.ToArray();
        var report = HeadphoneDecayAnalyzer.Analyze([capture])!;
        var grid = report.WaterfallGrid!;
        Assert.Equal(60,grid.FrequenciesHz[0],6);
        Assert.Equal(10000,grid.FrequenciesHz[^1],6);
        Assert.Equal(81,grid.TimesMs.Count);
        Assert.Equal(0,grid.TimesMs[0]);
        Assert.Equal(4,grid.TimesMs[44]);
        Assert.Equal(40,grid.TimesMs[^1]);
        Assert.All(grid.TimesMs.Zip(grid.TimesMs.Skip(1)),t=>Assert.True(t.First<t.Second));
        Assert.All(grid.LevelsDb,row=>Assert.Equal(grid.TimesMs.Count,row.Count));
        Assert.Equal(ir,capture.ImpulseResponse);

        var mixed = HeadphoneDecayAnalyzer.Analyze([capture,Ir(fs:44100,ms:45,side:ChannelSide.Right)])!;
        Assert.InRange(Math.Abs(21-mixed.WaterfallGrid!.TimesMs[^1]),0,1000d/44100);
        Assert.True(mixed.WaterfallGrid.FrequenciesHz[0]>=89);
        Assert.False(mixed.BassSettled);
        var highOnly = HeadphoneDecayAnalyzer.Analyze([Ir(ms:7)])!;
        Assert.Same(highOnly.HighGrid,highOnly.WaterfallGrid);
        Assert.False(highOnly.BassSettled);
        Assert.False(highOnly.HighSettled);
        Assert.Empty(DecayListening.ForReport(highOnly,null));
    }

    [Fact]
    public void HighFrequencyEnergyAfterFiveMillisecondsIsMeasuredNotPasted()
    {
        var m = Ir();
        // 在脉冲之后的 21–24 ms 加一小段高音。短窗的最后一帧无法看到这段。
        for (int i = 1008; i < 1152; i++)
            m.ImpulseResponse[i] = .03 * Math.Sin(2*Math.PI*6000*i/48000);
        var report = HeadphoneDecayAnalyzer.Analyze([m])!;
        var grid = report.WaterfallGrid!;
        int bin = Enumerable.Range(0,grid.FrequenciesHz.Count).MinBy(i=>Math.Abs(grid.FrequenciesHz[i]-6000));
        Assert.True(grid.LevelsDb[bin][grid.TimesMs.IndexOf(20)]>-12);
        Assert.Equal(-40,grid.LevelsDb[bin][grid.TimesMs.IndexOf(30)]);
        Assert.Null(report.HighResonanceHz);
        Assert.DoesNotContain(DecayListening.ForReport(report,6000),l=>l.Text.Contains("持续金属"));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(3000)]
    public void StationaryToneIsNotDecayingResonance(double hz)
    {
        var report = HeadphoneDecayAnalyzer.Analyze([Ir(hz,double.PositiveInfinity)])!;
        Assert.Null(report.HighResonanceHz);
        Assert.Null(report.BassResonanceHz);
        Assert.DoesNotContain(DecayListening.ForReport(report,null),line => line.Text.Contains("拖长"));
    }

    [Fact]
    public void SettledRequiresSufficientDurationAndNoVerifiedTone()
    {
        var settled = HeadphoneDecayAnalyzer.Analyze([Ir()])!;
        Assert.True(settled.HighSettled);
        Assert.True(settled.BassSettled);
        var neutral = DecayListening.ForReport(settled,null);
        Assert.Equal(2,neutral.Count);
        Assert.Equal(2,neutral.Select(l=>l.Text).Distinct().Count());
        Assert.All(neutral,l=>Assert.Equal("≤−40 dB",l.Reading));
        var report = HeadphoneDecayAnalyzer.Analyze([Ir(120,40),Ir(3000,2.5,side:ChannelSide.Right)])!;
        Assert.False(report.HighSettled);
        Assert.False(report.BassSettled);
        var rows = DecayListening.ForReport(report,null);
        Assert.Equal(2,rows.Count);
        Assert.Equal("贝斯",rows[0].Label);
        Assert.Equal("弦乐",rows[1].Label);
        Assert.All(rows,row =>
        {
            Assert.InRange(row.Text.Length,1,17);
            Assert.InRange(row.Label.Length,1,4);
            Assert.EndsWith(" ms",row.Evidence);
            Assert.EndsWith(" dB",row.Reading);
        });
    }

    [Fact]
    public void ImpulseAndShortWindows()
    {
        var report = HeadphoneDecayAnalyzer.Analyze([Ir()])!;
        Assert.Contains("仅左耳", report.SourceLabel);
        Assert.Equal(5, report.HighGrid!.TimesMs[^1]);
        Assert.Equal(40, report.BassGrid!.TimesMs[^1]);
        Assert.All(report.HighGrid.LevelsDb, r => Assert.Equal(-40, r[^1]));
        Assert.All(report.BassGrid.LevelsDb, r => Assert.Equal(-40, r[^1]));
        Assert.DoesNotContain("余振", report.BassConclusion);
        var shortReport = HeadphoneDecayAnalyzer.Analyze([Ir(ms: 7)])!;
        Assert.Null(shortReport.BassGrid);
        Assert.NotNull(shortReport.HighGrid);
        Assert.True(shortReport.HighGrid!.TimesMs[^1] < 7);
        Assert.Contains("太短", shortReport.BassConclusion);
    }

    [Fact]
    public void OldHannWindowCannotAmplifyTheTailOrModifyTheCapture()
    {
        var m = Ir(ms:120);
        m.ImpulsePeakIndex = 1440;
        m.ImpulseResponse = Enumerable.Range(0,5760)
            .Select(i => (i == 1440 ? 1 : 0.01) * (.5 - .5 * Math.Cos(2 * Math.PI * i / 5759))).ToList();
        var original = m.ImpulseResponse.ToArray();
        Assert.Same(m.ImpulseResponse, CsdInput.For(m));
        m.Decay = new DecayGrid { Method = "M1 相干平均（3 次）" };
        var separate = CsdInput.For(m);
        Assert.Equal(1, separate[1440], 8);
        Assert.Equal(.01, separate[2880], 8);
        Assert.Equal(.01, separate[4320], 8);
        Assert.Equal(original,m.ImpulseResponse);
    }

    [Fact]
    public void NoSyntheticTimeData()
    {
        var m = Ir();
        m.ModeCode = "M2";
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([m]));
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([]));
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([Ir(ms: 1)]));
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([new MeasurementResult()]));
        var broken = Ir();
        broken.ImpulseResponse[200] = double.NaN;
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([broken]));
        Assert.Contains("仅右耳", HeadphoneDecayAnalyzer.Analyze([broken, Ir(side: ChannelSide.Right)])!.SourceLabel);
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([Ir(fs: 1000)]));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    public void SustainedBassAndNarrowTreble(int rate)
    {
        var l = Ir(120, 40, rate);
        var r = Ir(3000, 2.5, 48000, side: ChannelSide.Right);
        var report = HeadphoneDecayAnalyzer.Analyze([l, r])!;
        Assert.Contains("左右", report.SourceLabel);
        Assert.Contains("持续余振", report.HighConclusion);
        Assert.Contains("持续余振", report.BassConclusion);
        Assert.Contains("3.0kHz", report.HighConclusion);
        Assert.Contains("Hz", report.BassConclusion);
        Assert.Equal(60, report.BassGrid!.FrequenciesHz[0]);
        Assert.Equal(40, report.BassGrid.DynamicRangeDb);
        Assert.All(report.BassGrid.LevelsDb, row => Assert.All(row, x => Assert.InRange(x, -40, 0)));
    }

    [Fact]
    public void BroadNoiseOrOneLateSpikeIsNotARidge()
    {
        var noise = Ir();
        var random = new Random(17);
        for (int i = 1; i < noise.ImpulseResponse.Count; i++)
            noise.ImpulseResponse[i] = .08 * (random.NextDouble() - .5);
        var spike = Ir();
        spike.ImpulseResponse[1100] = .5;
        foreach (var m in new[] { noise, spike })
        {
            var report = HeadphoneDecayAnalyzer.Analyze([m])!;
            Assert.DoesNotContain("余振", report.HighConclusion);
            Assert.DoesNotContain("余振", report.BassConclusion);
        }
    }

    [Fact]
    public void TailIsMeasuredFromPeakAndUsesCaptureClock()
    {
        var m = Ir(120, 35, 48000, 45);
        m.OutputSampleRate = 96000;
        m.ImpulsePeakIndex = 2400;
        m.ImpulseResponse.InsertRange(0, new double[m.ImpulsePeakIndex]);
        var original = m.ImpulseResponse.ToArray();
        var report = HeadphoneDecayAnalyzer.Analyze([m])!;
        Assert.Equal(21, report.BassGrid!.TimesMs[^1]);
        Assert.InRange(report.BassGrid.FrequenciesHz[0], 89, 92);
        Assert.Equal(original, m.ImpulseResponse);
        m.ImpulsePeakIndex = m.ImpulseResponse.Count;
        Assert.Null(HeadphoneDecayAnalyzer.Analyze([m]));
    }

    [Fact]
    public void EqualWindowsKeepAContinuousToneFlatAtHighSampleRate()
    {
        var m = Ir(100, double.PositiveInfinity, 192000, 140);
        var grid = ResponseTimeAnalysis.ComputeCumulativeSpectralDecay(m.ImpulseResponse, 0, 192000,
            timeSpanMs: 40, timeSlices: 21, freqPoints: 81, fMin: 60, fMax: 300, normalizePerFrequency: true, windowMs: 95);
        int bin = Enumerable.Range(0, 81).MinBy(i => Math.Abs(grid.FrequenciesHz[i] - 100));
        Assert.All(grid.LevelsDb[bin], d => Assert.InRange(d, -1, 0));
        var shortGrid = HeadphoneDecayAnalyzer.Analyze([Ir(120, 30, ms: 48)])!.BassGrid!;
        Assert.True(shortGrid.TimesMs[^1] < 40);
        Assert.True(shortGrid.FrequenciesHz[0] * (48 - shortGrid.TimesMs[^1]) >= 2000);
    }
}
