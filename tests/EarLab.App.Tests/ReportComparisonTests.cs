using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class ReportComparisonTests
{
    private static List<CurvePoint> Curve(Func<double,double> response,double a=20,double b=20000) =>
        FrequencyCurve.CreateLogGrid(480,a,b).Select(f=>new CurvePoint(f,response(f))).ToList();
    private static MeasurementResult Capture() => new()
    {
        Side=ChannelSide.Left, HasSignal=true, Quality="Good", CalibrationName="711", CalibrationSha256="abc",
        RawCalibrated=Curve(_=>0), RawUncalibrated=Curve(_=>0), SmoothCalibrated=Curve(_=>0)
    };
    private static ReportMeasurement? Read(MeasurementResult m, CalibrationProfile? profile=null) =>
        ReportMeasurement.Read(m,m.Side,profile);

    [Fact]
    public void UnknownCalibrationRangeUsesOnlyTheIdenticalProfile()
    {
        var m=Capture();
        var profile=new CalibrationProfile { Name="711", Sha256="other", MinFrequency=200, MaxFrequency=5000 };
        Assert.False(Read(m,profile)!.RangeKnown);
        profile.Sha256="abc";
        Assert.Equal(200,Read(m,profile)!.Low);
        Assert.Equal(5000,Read(m,profile)!.High);
        m.CalibrationMinHz=100;
        m.CalibrationMaxHz=6000;
        Assert.Equal(6000,Read(m,profile)!.High);
        m.CalibrationMaxHz=900;
        Assert.Null(Read(m,profile));
    }

    [Fact]
    public void ConflictingSourcesCannotBeAveraged()
    {
        var a=Read(Capture())!;
        foreach (Action<MeasurementResult> change in new Action<MeasurementResult>[]
            { m=>m.CaptureSampleRate=48000, m=>m.CalibrationSha256="xyz", m=>m.OutputDeviceId="x",
              m=>m.InputDeviceId="y",m=>m.ModeCode="M2",m=>m.AnalysisMethod="sweep-gate-v2",m=>m.IsStereoCapture=true })
        {
            var m=Capture();
            change(m);
            Assert.False(a.Compatible(Read(m)!));
        }
    }

    [Fact]
    public void PaddedDisplayDoesNotRestoreMissingCoverage()
    {
        var m=Capture();
        m.RawUncalibrated=Curve(_=>0,300,4000);
        Assert.Equal(300,Read(m)!.Low,4);
        Assert.Equal(4000,Read(m)!.High,4);
        m.RawCalibrated.RemoveAll(p=>p.Frequency is >400 and <800);
        Assert.Null(Read(m));
        m.RawCalibrated=Curve(_=>0);
        m.RawUncalibrated[110].ValueDb=double.NaN;
        Assert.Null(Read(m));
        m.RawCalibrated=[];
        Assert.Null(Read(m));
    }

    [Fact]
    public void RestrictedLibraryIsDeterministicAndRejectsSparseAndTransferredTargets()
    {
        var flat=Curve(_=>0);
        var gap=Curve(_=>0);
        gap.RemoveAll(p=>p.Frequency is >2000 and <3500);
        TargetCurve Target(string id,List<CurvePoint> points) =>
            new(){ Id=id,Name=id,Group="入耳参考",VerifiedSource=true,Points=points };
        TargetCurve[] lib=[Target("oratory1990-ie",flat),Target("harman-ie-2019",flat),
            Target("harman-ie-2016",gap),Target("harman-ie-2017-1",Curve(_=>0,150,6000)),
            Target("innerfidelity-harman-oe-2018",flat),Target("harman-oe-2018",flat)];
        var results=ReportComparison.Rank(lib,false,flat,null,null,RigKind.Iec711);
        Assert.Equal(2,results.Count);
        Assert.Equal(results.First().Target.Id,ReportComparison.Rank(lib.Reverse(),false,flat,null,null,RigKind.Iec711).First().Target.Id);
        Assert.Contains("并列",ReportComparison.Sensitivity(results));
        Assert.Empty(ReportComparison.Rank(lib,true,flat,null,null,RigKind.Iec711));
    }

    [Fact]
    public void ChangingTheCutoffExposesAnUnstableWinner()
    {
        var flat=Curve(_=>0);
        var a=new TargetCurve{Id="harman-ie-2019",Name="A",Group="入耳参考",VerifiedSource=true,Points=Curve(f=>f>6000?15:0)};
        var b=new TargetCurve{Id="harman-ie-2016",Name="B",Group="入耳参考",VerifiedSource=true,Points=Curve(f=>f>1000?3:0)};
        var results=ReportComparison.Rank([a,b],false,flat,flat,null,RigKind.Iec711);
        Assert.Equal("B",results.First().Target.Name);
        Assert.Contains("排序不稳",ReportComparison.Sensitivity(results));
    }

    [Fact]
    public void ShapeIsIndependentOfLevelAndOutsideBandResponses()
    {
        var grid=Curve(f=>f<100 || f>8000 ? 90 : 8);
        var prepared=ReportMeasurement.Prepare(FrequencyCurve.EnsureSorted(grid),20,20000);
        Assert.Equal(0,ReportComparison.Rms(prepared,Curve(_=>-12)),6);
        Assert.Equal(1,ReportComparison.Rms(Curve(f=>Math.Log2(f/100)*Math.Sqrt(12)/Math.Log2(80)),Curve(_=>0)),2);
    }
}
