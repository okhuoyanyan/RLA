using System.IO;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class RigReportTests : IDisposable
{
    private readonly EarLabSession session = new(Directory.CreateTempSubdirectory("RlaRigReport-").FullName);
    public void Dispose() => session.Dispose();

    private void Add(ChannelSide side, RigKind? kind, string model = "")
    {
        var m = new MeasurementResult
        {
            Side = side, HasSignal = true, SnrDb = 42, ModeCode = "M2", Quality = "Good",
            MeasurementRig = kind == null ? null : new() { Kind = kind.Value, Model = model },
            InputDeviceId = "private-endpoint-id",
            RawUncalibrated = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, 0)).ToList()
        };
        session.SetMeasurement(m);
        m.RawCalibrated = m.RawUncalibrated;
        m.CalibrationName = "fixture";
    }

    [Fact]
    public void EntireCatalogHasPinnedSourcesAndKnownEligibility()
    {
        Assert.Equal(62,session.Targets.Count);
        Assert.All(session.Targets,t =>
        {
            Assert.True(t.VerifiedSource,t.Id);
            if (t.Id is "df-kemar-ra0045" or "rla-df-ra0045-1db")
                Assert.Contains("1xYMoNmf1PuD0smciJeKP6JbsuoXdZTzkvSrhQMowJ-U", t.SourceUrl);
            else
                Assert.Contains("/7ae0f56d53074872b028649617a22bbb4232feb7/targets/",t.SourceUrl);
            Assert.NotEqual("测量体系待核实",t.Rig);
            Assert.False(RigCompatibility.Evaluate(RigKind.Unknown,t).CanAutoFit);
            Assert.False(RigCompatibility.Evaluate(RigKind.Custom,t).CanAutoFit);
        });
        var iec = session.Targets.Where(t => RigCompatibility.Evaluate(RigKind.Iec711,t).CanAutoFit).ToList();
        var bk = session.Targets.Where(t => RigCompatibility.Evaluate(RigKind.Bk5128,t).CanAutoFit).ToList();
        Assert.Equal(22,iec.Count);
        Assert.Equal(8,bk.Count);
        Assert.All(iec,t => Assert.False(RigCompatibility.Evaluate(RigKind.Bk5128,t).CanExplore));
        Assert.All(bk,t => Assert.False(RigCompatibility.Evaluate(RigKind.Iec711,t).CanExplore));
        Assert.DoesNotContain(iec,t => t.Id.Contains("rtings") || t.Id.Contains("crinacle"));
    }

    [Fact]
    public void AuditionCurvesHaveKnownSlopesAndStayOutOfPreferenceRanking()
    {
        TargetCurve T(string id) => session.Targets.Single(t => t.Id == id);
        double At(string id, double hz) => FrequencyCurve.InterpolateLog(T(id).Points, hz);
        Assert.True(RigCompatibility.CanAuditionField(RigKind.Iec711, T("df-kemar-ra0045")));
        Assert.False(RigCompatibility.CanAuditionField(RigKind.Iec711, T("df-gras-kemar")));
        Assert.False(RigCompatibility.CanAuditionField(RigKind.Iec711, T("df-5128")));
        Assert.Equal(0, At("df-kemar-ra0045", 1000), 4);
        Assert.Equal(2, At("rla-df-ra0045-1db",250) - At("df-kemar-ra0045",250), 4);
        Assert.Equal(-1, At("rla-df-5128-half",4000) - At("df-5128",4000), 4);
        foreach (var (id, source) in new[] { ("rla-ie-half","harman-ie-2019"), ("rla-oe-half","harman-oe-2018"), ("rla-lmg-half","lmg-5128-06") })
        {
            var noGain = source + "-nobass";
            var expected = (At(source,80) - At(source,1000) + At(noGain,80) - At(noGain,1000))/2;
            Assert.Equal(expected, At(id,80), 2);
        }
        foreach (var t in session.Targets.Where(t => t.Id.StartsWith("rla-") || t.Id.StartsWith("df-")))
            foreach (var kind in Enum.GetValues<RigKind>())
                Assert.False(RigCompatibility.CanRank(kind,t,true) || RigCompatibility.CanRank(kind,t,false));
    }

    [Theory]
    [InlineData(RigKind.Iec711,false,10,"711 类")]
    [InlineData(RigKind.GrasRa0045,true,7,"711 类")]
    [InlineData(RigKind.Bk5128,false,2,"B&K 5128")]
    [InlineData(RigKind.Bk5128,true,2,"B&K 5128")]
    public void MatchingUsesRecordedRigAndFormEvenWhenLiveDeviceChanges(RigKind rig,bool over,int count,string label)
    {
        Add(ChannelSide.Left,rig,"Model <A>");
        session.Settings.InputDeviceId="another";
        session.Settings.MeasurementRigs["another"]=new() { Kind=RigKind.Custom };
        var summary = TuningReportBuilder.Inspect(session,over);
        Assert.Equal(count,summary.CandidateCount);
        Assert.Equal(label,summary.TargetRig);
        Assert.Contains(label,summary.RigLine);
        Assert.All(summary.Evidence!.Ranking,r =>
        {
            var t=session.Targets.Single(t=>t.Name==r.Name);
            Assert.Equal(over ? "头戴参考" : "入耳参考",t.Group);
            Assert.True(RigCompatibility.Evaluate(rig,t).CanAutoFit);
        });
        var html=ReportDetails.Html(summary);
        Assert.Contains("Model &lt;A&gt;",html);
        Assert.DoesNotContain("private-endpoint-id",html);
    }

    [Fact]
    public void NoLegacyGuessAndNoUnverifiedFileEvenWithKnownId()
    {
        Add(ChannelSide.Left,null);
        session.Settings.InputDeviceId="private-endpoint-id";
        session.Settings.MeasurementRigs[session.InputDeviceId]=new() { Kind=RigKind.Iec711 };
        var old=TuningReportBuilder.Inspect(session);
        Assert.True(old.HasLeft);
        Assert.Null(old.TargetCurve);
        Assert.Null(old.Evidence);
        Assert.NotEmpty(old.Bands);
        session.Left!.MeasurementRig=new() { Kind=RigKind.Iec711 };
        var original=session.Targets.First(t=>t.Id=="harman-ie-2019");
        session.Targets.Clear();
        session.Targets.Add(new() { Id=original.Id, Group=original.Group, Name=original.Name, Points=original.Points });
        Assert.False(RigCompatibility.Evaluate(session,session.Targets[0]).CanAutoFit);
        Assert.Null(TuningReportBuilder.Inspect(session).TargetCurve);
    }

    [Theory]
    [InlineData(RigKind.Bk5128,"")]
    [InlineData(RigKind.Iec711,"other")]
    public void MixedProfilesNeverProduceJointFitOrJointReport(RigKind right,string model)
    {
        Add(ChannelSide.Left,RigKind.Iec711);
        Add(ChannelSide.Right,right,model);
        Assert.True(session.RigConflict);
        Assert.False(RigCompatibility.Evaluate(session,session.Targets.First()).CanAutoFit);
        Assert.False(TuningReportBuilder.Inspect(session).HasAny);
        session.Right!.Clipping=true;
        Assert.Equal(10,TuningReportBuilder.Inspect(session).CandidateCount);
    }
}
