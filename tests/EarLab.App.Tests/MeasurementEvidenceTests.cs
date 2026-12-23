using System.IO;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public class MeasurementEvidenceTests
{
    [Fact]
    public void LegacySnrGainIsRemovedOnlyForDiagnostics()
    {
        var m = new MeasurementResult { SnrDb = 30, RepeatCount = 3, Warnings = ["平均：IR 底噪约 -4.8 dB"] };
        Assert.Equal(30 - 10*Math.Log10(3), CsdInput.DiagnosticSnr(m), 6);
        Assert.Equal(30, m.SnrDb);
        m.AnalysisMethod = "sweep-gate-v2";
        Assert.Equal(30, CsdInput.DiagnosticSnr(m));
    }

    [Fact]
    public void EqualRepeatsDoNotInventSnrGainAndKeepWavReferences()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RlaLab-").FullName);
        MeasurementResult Trial(int i)
        {
            var m = new MeasurementResult { Side=ChannelSide.Left, Quality="Usable", HasSignal=true,
                PeakDb=-12+i, NoiseFloorDb=-48, SignalRmsDb=-23, SnrDb=25, WavPath=$"test{i}.wav",
                CaptureSampleRate=48000, OutputSampleRate=48000, ImpulsePeakIndex=1440,
                ImpulseResponse=Enumerable.Range(0,5760).Select(j=>j==1440 ? 1d : 0d).ToList(),
                RawUncalibrated=FrequencyCurve.CreateLogGrid().Select(f=>new CurvePoint(f,0)).ToList() };
            session.Audio.ApplyCalibrationAndQuality(m,null);
            return m;
        }
        var merged = GuidedAutoRunner.MergeSweepRepeats(session,[Trial(0),Trial(1),Trial(2)]);
        Assert.Equal(25,merged.SnrDb,6);
        Assert.Equal(-48,merged.NoiseFloorDb,6);
        Assert.Equal(-10,merged.PeakDb,6);
        Assert.Equal(0,merged.RepeatStdMeanDb);
        Assert.Equal(3,merged.RepeatWavPaths.Count);
        Assert.Equal("Usable",merged.Quality);
        Assert.InRange(merged.RepeatPhaseSpreadP95Deg!.Value,0,.001);
    }

    [Fact]
    public void RepeatNoiseRequiresAllWindowsAndRetainsIsolatedStartFromLaterCapture()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RlaLevel-").FullName);
        MeasurementResult Shot(double? band, double? first = null) => new()
        {
            PeakDb=-7, NoiseFloorDb=-45, SignalRmsDb=-20, SnrDb=25, Quality="Usable",
            HasSignal=true, CaptureSampleRate=48000, OutputSampleRate=48000,
            NoiseRms20HzTo20KHzDb=band, ExcludedFirstSampleDb=first,
            RawUncalibrated=FrequencyCurve.CreateLogGrid().Select(f=>new CurvePoint(f,0)).ToList()
        };
        var result = GuidedAutoRunner.MergeSweepRepeats(session,[Shot(-50),Shot(-60,-.02)]);
        Assert.Equal(10*Math.Log10(5.5e-6), result.NoiseRms20HzTo20KHzDb!.Value, 6);
        Assert.Equal(-.02,result.ExcludedFirstSampleDb);
        Assert.Contains(result.Warnings,x=>x.Contains("孤立尖峰"));
        Assert.Equal(25,result.SnrDb,6);
        var old = GuidedAutoRunner.MergeSweepRepeats(session,[Shot(null),Shot(-49)]);
        Assert.Null(old.NoiseRms20HzTo20KHzDb);
        Assert.Null(old.ExcludedFirstSampleDb);
    }

    [Fact]
    public void PartialCalibrationAndLimitedInputDoNotExpandCoverage()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RlaLab-").FullName);
        var cal = CalibrationParser.Parse("200 4\n500 4\n1000 4\n6000 4","test",invert:true).Profile;
        var m = new MeasurementResult { Side=ChannelSide.Left, HasSignal=true, Quality="Good",
            RawUncalibrated=FrequencyCurve.CreateLogGrid(160,100,8000).Select(f=>new CurvePoint(f,2)).ToList() };
        session.Audio.ApplyCalibrationAndQuality(m,cal);
        Assert.Equal(200,m.CalibrationMinHz);
        Assert.Equal(6000,m.CalibrationMaxHz);
        Assert.Equal(2,m.RawCalibrated[0].ValueDb);
        Assert.Equal(-2,m.RawCalibrated[90].ValueDb);
        Assert.Equal(2,m.RawCalibrated[^1].ValueDb);
        Assert.Equal(8000,m.SmoothCalibrated[^1].Frequency,5);
        Assert.Contains(m.Warnings,w=>w.StartsWith("校准范围"));
    }
}
