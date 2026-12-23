using EarLab.App.Views;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class ReportIsolationTests
{
    [Fact]
    public void SingleAndDualPeaksCannotAffectAnyPublicReportOutput()
    {
        using var session = new EarLabSession(System.IO.Directory.CreateTempSubdirectory("RLA-report-").FullName);
        foreach (var side in new[]{ChannelSide.Left,ChannelSide.Right})
        {
            var m = new MeasurementResult
            { MeasurementRig=new() { Kind=RigKind.Iec711 },
                ModeCode="M1", Side=side, Quality="Good", HasSignal=true, CaptureSampleRate=48000,
                RawUncalibrated=FrequencyCurve.CreateLogGrid().Select(f=>new CurvePoint(f,0)).ToList()
            };
            session.SetMeasurement(m);
            m.RawCalibrated=m.RawUncalibrated;
            m.CalibrationName="fixture";
        }
        string summary = System.Text.Json.JsonSerializer.Serialize(TuningReportBuilder.Inspect(session));
        string markdown = TuningReportBuilder.BuildMarkdown(session);
        Assert.Contains("形状误差",markdown);
        foreach (var m in new[]{session.Left!,session.Right!})
        {
            double hz = m.Side==ChannelSide.Left ? 3000 : 120;
            m.ImpulseResponse=Enumerable.Range(0,4320).Select(i=>i==0 ? 1 :
                .08*Math.Exp(-i/(hz==120 ? 1920 : 120))*Math.Sin(2*Math.PI*hz*i/48000)).ToList();
            m.GroupDelayMs=[new CurvePoint(1000,100)];
            m.Decay = new DecayGrid { Method="强烈回波" };
            Assert.Equal(summary,System.Text.Json.JsonSerializer.Serialize(TuningReportBuilder.Inspect(session)));
            Assert.Equal(markdown,TuningReportBuilder.BuildMarkdown(session));
        }
        foreach (string term in new[]{"瀑布","拖尾","回波","振铃","停弓","群延迟","余振","时域","亮度","失真"})
            Assert.DoesNotContain(term,markdown);
    }

    [Fact]
    public void LegacyHannOnlyCorrectsIdentifiedCapturesAndPreservesInput()
    {
        var m = new MeasurementResult { MeasurementRig=new() { Kind=RigKind.Iec711 }, ModeCode="M1", CaptureSampleRate=48000, ImpulsePeakIndex=1440,
            ImpulseResponse=Enumerable.Range(0,5760)
                .Select(i=>(i==1440 ? 1 : .01)*(.5-.5*Math.Cos(2*Math.PI*i/5759))).ToList() };
        var original=m.ImpulseResponse.ToArray();
        Assert.Same(m.ImpulseResponse,CsdInput.For(m));
        m.Decay=new DecayGrid { Method="M1 相干平均（3 次）" };
        var corrected=CsdInput.For(m);
        Assert.Equal(1,corrected[1440],8);
        Assert.Equal(.01,corrected[2880],8);
        Assert.Equal(.01,corrected[4320],8);
        Assert.Equal(original,m.ImpulseResponse);
    }

    [Fact]
    public void OfflineHtmlEmbedsTheSamePngAndEscapedSummaryWithoutOpeningAWindow()
    {
        Exception? failure=null;
        var thread=new Thread(()=>
        {
            try
            {
                using var session = new EarLabSession(System.IO.Directory.CreateTempSubdirectory("RLA-png-").FullName);
                session.NewProject("A & <B>");
                var m=new MeasurementResult { MeasurementRig=new() { Kind=RigKind.Iec711 }, Side=ChannelSide.Left,HasSignal=true,Quality="Good",
                    RawUncalibrated=FrequencyCurve.CreateLogGrid().Select(f=>new CurvePoint(f,0)).ToList() };
                session.SetMeasurement(m);
                m.RawCalibrated=m.RawUncalibrated;
                m.CalibrationName="fixture";
                var info=TuningReportBuilder.Inspect(session);
                Assert.True(info.CandidateCount>1);
                var image=ReportArtwork.Render(info);
                Assert.Equal(1800,image.PixelWidth);
                Assert.True(image.PixelHeight>2000);
                var png=ReportWindow.EncodePng(image);
                Assert.Equal(new byte[]{137,80,78,71,13,10,26,10},png[..8]);
                string html=ReportWindow.BuildHtml(info,png);
                Assert.Contains("A &amp; &lt;B&gt;",html);
                Assert.Contains(System.Net.WebUtility.HtmlEncode(TuningReportBuilder.Describe(info)),html);
                Assert.Contains("data:image/png;base64,"+Convert.ToBase64String(png),html);
                Assert.DoesNotContain("瀑布",html);
            }
            catch (Exception error) { failure=error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(failure);
    }
}
