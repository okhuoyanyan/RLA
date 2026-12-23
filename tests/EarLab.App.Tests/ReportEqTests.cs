using System.Net;
using System.Text;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.App.Views;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class ReportEqTests
{
    private static EarLabSession Fixture(RigKind rig)
    {
        var session = new EarLabSession(System.IO.Directory.CreateTempSubdirectory("RLA-report-eq-").FullName);
        session.NewProject("测试 🎧 & <B>");
        foreach (var side in new[] {ChannelSide.Left, ChannelSide.Right})
        {
            var measurement = new MeasurementResult
            {
                MeasurementRig = new() { Kind = rig }, Side = side, Quality = "Good", HasSignal = true,
                CaptureSampleRate = 48000, OutputSampleRate = 48000,
                RawUncalibrated = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, 0)).ToList(),
                SmoothCalibrated = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, 42)).ToList()
            };
            session.SetMeasurement(measurement);
            measurement.CalibrationName = "test";
            measurement.CalibrationMinHz = 100;
            measurement.CalibrationMaxHz = 8000;
            measurement.RawCalibrated = measurement.RawUncalibrated.Select(p => new CurvePoint(p.Frequency,
                p.Frequency is < 100 or > 8000 ? 90 : (side == ChannelSide.Left ? 1 : 3) * Math.Sin(Math.Log(p.Frequency)))).ToList();
        }
        return session;
    }

    [Theory]
    [InlineData(RigKind.Iec711, false, "harman-ie-2019", "harman-ie-2019-nobass", "df-kemar-ra0045")]
    [InlineData(RigKind.GrasRa0045, true, "harman-oe-2018", "harman-oe-2018-nobass", "df-kemar-ra0045")]
    [InlineData(RigKind.Bk5128, false, "jm-1-harman", "jm-1-harman-treble", "df-5128")]
    [InlineData(RigKind.Bk5128, true, "lmg-5128-06", "lmg-5128-06-nobass", "df-5128")]
    public void BothHtmlFormatsContainIndependentRawFits(RigKind rig, bool overEar, string first, string second, string third)
    {
        using var session = Fixture(rig);
        var info = TuningReportBuilder.Inspect(session, overEar);
        info.AvgCurve!.Clear();
        var manual = new EqBand { Frequency = 135, GainDb = 17, Locked = true };
        session.CurrentBands.Add(manual);
        var section = ReportEq.Capture(session, info);
        var average = session.Left!.RawCalibrated.Where(p => p.Frequency is >= 100 and <= 8000)
            .Select(p => new CurvePoint(p.Frequency, 2 * Math.Sin(Math.Log(p.Frequency)))).ToArray();
        session.Right!.RawCalibrated.Clear();
        string html = ReportWindow.BuildHtml(info, [1, 2, 3], section.Value);
        Assert.Same(manual, Assert.Single(session.CurrentBands));
        Assert.Equal(17, manual.GainDb);
        Assert.Contains("</details><section", html);
        Assert.Contains("</section><!--EndFragment-->", html);
        Assert.Contains("测试", html);
        Assert.DoesNotContain("<B>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("https://", html);
        Assert.Equal(3, html.Split("href=\"rlplayer:").Length - 1);
        var clipboard = ReportWindow.ClipboardHtml(html);
        var bytes = Encoding.UTF8.GetBytes(clipboard);
        int Offset(string key) => int.Parse(clipboard.Split(key)[1][..10]);
        var fragment = Encoding.UTF8.GetString(bytes[Offset("StartFragment:")..Offset("EndFragment:")]);
        Assert.EndsWith(section.Value, fragment);
        foreach (string id in new[] {first, second, third})
        {
            var target = session.Targets.Single(t => t.Id == id);
            var name = id == "df-5128" ? "Diffuse Field · B&K 5128" : target.Name;
            var fit = EqOptimizer.Fit(average, target.Points.Where(p => p.Frequency is >= 100 and <= 8000).ToArray(),
                new EqFitOptions { FMin = 100, FMax = 8000 });
            var (peq, _) = RlpBridgeService.BuildPeq(fit.Bands, EqMath.ComputeSafePreampDb(fit.Bands));
            var link = RlpProtocol.BuildLink(RlpExport.DefaultName(info.Model, name, ""), peq!);
            Assert.Contains(WebUtility.HtmlEncode(link), fragment);
            Assert.Contains(WebUtility.HtmlEncode(name), fragment);
        }
    }

    [Fact]
    public void MeasuredLevelAndHiddenNameCharactersDoNotChangeLinks()
    {
        using var session = Fixture(RigKind.Iec711);
        var expected = ReportEq.Capture(session, TuningReportBuilder.Inspect(session)).Value;
        session.ProjectName = "测\u200B试 🎧 & <B>\u202E";
        foreach (var point in session.Left!.RawCalibrated) point.ValueDb += 75;
        foreach (var point in session.Right!.RawCalibrated) point.ValueDb += 82;
        Assert.Equal(expected, ReportEq.Capture(session, TuningReportBuilder.Inspect(session)).Value);
    }

    [Fact]
    public void MissingFieldDoesNotSubstituteUnverifiedOrCrossRigData()
    {
        using var session = Fixture(RigKind.Iec711);
        var field = session.Targets.Single(t => t.Id == "df-kemar-ra0045");
        session.Targets.Remove(field);
        session.Targets.Add(new TargetCurve {Id = field.Id, Name = field.Name, Points = field.Points});
        var html = ReportEq.Capture(session, TuningReportBuilder.Inspect(session)).Value;
        Assert.Equal(2, html.Split("href=\"rlplayer:").Length - 1);
        Assert.DoesNotContain("Diffuse Field", html);
    }

    [Fact]
    public void IncompleteOrIncompatibleRecordsCannotProduceLinks()
    {
        using var session = Fixture(RigKind.Iec711);
        var info = TuningReportBuilder.Inspect(session);
        void Check() => Assert.DoesNotContain("href=", ReportEq.Capture(session, info).Value);
        var right = session.Right!;
        right.CalibrationMaxHz = 7999;
        Check();
        right.CalibrationMaxHz = right.CalibrationMinHz = 0;
        Check();
        right.CalibrationMinHz = 100;
        right.CalibrationMaxHz = 8000;
        right.MeasurementRig = new() { Kind = RigKind.Bk5128 };
        Check();
        right.MeasurementRig = session.Left!.MeasurementRig;
        right.CalibrationName = "未校准";
        Check();
        right.CalibrationName = "test";
        right.RawCalibrated.Clear();
        Check();
    }
}
