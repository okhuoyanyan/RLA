using System.IO;
using System.Text;
using System.Text.Json;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.App.Views;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class WorkbenchTests : IDisposable
{
    private readonly EarLabSession _app = new(Directory.CreateTempSubdirectory("RLA-offline-").FullName);
    public void Dispose() => _app.Dispose();

    private void MeasurePair()
    {
        _app.ResetGuidedRun();
        var target = _app.Targets.Single(t => t.Id == "oratory1990-ie");
        var curve = FrequencyCurve.CreateLogGrid().Select(f =>
            new CurvePoint(f, FrequencyCurve.InterpolateLog(target.Points, f))).ToList();
        foreach (var side in new[] { ChannelSide.Left, ChannelSide.Right })
        {
            var m = new MeasurementResult
            {
                Side = side, HasSignal = true, SnrDb = 44, ModeCode = "M2", Quality = "Good",
                RawUncalibrated = curve, RawCalibrated = curve, SmoothCalibrated = curve
            };
            _app.SetMeasurement(m);
            m.CalibrationName = "fixture";
        }
        _app.InitializePresetsFromMeasurement();
    }

    [Fact]
    public void PresetsShareTheMeasurementAndKeepIndependentEditingAndUndo()
    {
        MeasurePair();
        var l = _app.Left;
        var r = _app.Right;
        Assert.Equal(0, _app.ActiveAbcdSlot);
        Assert.Equal(4, _app.AbcdSlots.Count);
        foreach (int i in new[] { 1, 2, 3, 0 })
        {
            Assert.True(_app.LoadAbcdSlot(i));
            Assert.Null(_app.ActiveTarget);
            Assert.Empty(_app.CurrentBands);
            Assert.Empty(_app.ToneSliderGains);
            Assert.Same(l, _app.Left);
            Assert.Same(r, _app.Right);
        }
        _app.LoadAbcdSlot(1);
        _app.SetToneSliderGains(new Dictionary<string,double> { ["vocal_fullness"] = -2 });
        _app.SetActiveTarget("harman-ie-2019");
        _app.SetActiveTarget(null);
        Assert.NotEmpty(_app.CurrentBands);
        _app.LoadAbcdSlot(2);
        Assert.False(_app.Undo());
        Assert.Empty(_app.CurrentBands);
        _app.Player.SetEqEnabled(false);
        _app.LoadAbcdSlot(1);
        Assert.True(_app.Player.GetState().EqEnabled);
        Assert.Equal(-2, _app.ToneSliderGains["vocal_fullness"]);
        Assert.Null(_app.ActiveTarget);
        Assert.True(_app.Undo());
        Assert.Equal("harman-ie-2019",_app.TargetId);
    }

    [Fact]
    public void WholeProjectPersistsAndRemeasurementCanBeReversed()
    {
        MeasurePair();
        var path = Path.Combine(_app.LocalRoot,"project.json");
        _app.SaveProjectTo(path);
        _app.LoadAbcdSlot(2);
        _app.SetActiveTarget("harman-ie-2019");
        _app.LoadAbcdSlot(3);
        _app.RenameAbcdSlot(3,"室内乐");
        _app.AutoSave();
        Assert.Null(_app.SaveError);
        _app.NewProject("其他项目");
        _app.LoadProjectFrom(path);
        Assert.Equal(3, _app.ActiveAbcdSlot);
        Assert.Equal("室内乐",_app.AbcdSlots[3].Name);
        _app.LoadAbcdSlot(2);
        Assert.Equal("harman-ie-2019",_app.TargetId);
        MeasurePair();
        Assert.Null(_app.ActiveTarget);
        _app.RestoreGroup(Assert.Single(_app.PreviousGroups));
        Assert.Equal(2, _app.ActiveAbcdSlot);
        Assert.Equal("harman-ie-2019",_app.TargetId);
        Assert.Equal("室内乐",_app.AbcdSlots[3].Name);
    }

    [Fact]
    public void SwitchingToSpeakersCannotOverwriteTheHeadphoneProject()
    {
        MeasurePair();
        _app.SetEq([new EqBand { Frequency = 1000, Q = 1, GainDb = -3 }],0,"自调");
        var before = JsonSerializer.Serialize(_app.BuildProject());
        _app.Speaker.AbcdSlots[1].ToneSliderGains["vocal_fullness"] = -2;
        Assert.True(_app.LoadSpeakerAbcdSlotToBridge(1));
        Assert.NotEmpty(_app.PlaybackBands);
        Assert.True(_app.LoadSpeakerAbcdSlotToBridge(3));
        Assert.Empty(_app.PlaybackBands);
        Assert.Equal(before,JsonSerializer.Serialize(_app.BuildProject()));
        _app.SelectHeadphonePlayback();
        Assert.Equal(-3, Assert.Single(_app.PlaybackBands).GainDb);
    }

    [Fact]
    public void ReportUsesUntunedResponseAndActualDataAvailability()
    {
        _app.NewProject("弦乐 & 人声");
        MeasurePair();
        var info = TuningReportBuilder.Inspect(_app);
        Assert.Equal("弦乐 & 人声",info.Model);
        Assert.True(info.HasBoth);
        Assert.Equal("oratory1990 In-Ear",info.TargetName);
        Assert.InRange(info.OverallWeightedRmsDb!.Value,0,0.2);
        Assert.True(info.CandidateCount > 1);
        Assert.Equal(0,info.ChannelDiffAllDb!.Value,4);
        Assert.DoesNotContain("复测",TuningReportBuilder.Describe(info));
        Assert.DoesNotContain("ms",info.Timing);
        Assert.Null(MeasurementReview.Check(_app.Left,_app.Right));
        _app.SetActiveTarget("harman-ie-2019");
        Assert.Equal(info.TargetName,TuningReportBuilder.Inspect(_app).TargetName);
        Assert.NotEqual(info.TargetName,TuningReportBuilder.Inspect(_app,true).TargetName);
        _app.Right!.Clipping = true;
        Assert.NotNull(MeasurementReview.Check(_app.Left,_app.Right));
        Assert.Null(TuningReportBuilder.Inspect(_app).ChannelDiffAllDb);
        _app.Left!.CalibrationName = "未校准";
        Assert.Equal(0,TuningReportBuilder.Inspect(_app).CandidateCount);
    }

    [Fact]
    public void ListeningNotesFollowTheMeasuredFeatureAndDoNotInventTimeData()
    {
        MeasurePair();
        var flat = TuningReportBuilder.Inspect(_app);
        Assert.All(flat.Highlights, row => Assert.True(row.DeltaDb == null || Math.Abs(row.DeltaDb.Value) < .2));
        Assert.Null(flat.FeatureHz);
        Assert.Empty(flat.DecayInsights);
        Assert.DoesNotContain("瀑布图", TuningReportBuilder.Describe(flat));
        var baseline = _app.Left!.SmoothCalibrated;
        HeadphoneInspectionSummary Shape(double hz, double gain)
        {
            foreach (var m in new[] { _app.Left!, _app.Right! })
                m.SmoothCalibrated = baseline.Select(p => new CurvePoint(p.Frequency, p.ValueDb +
                    gain * Math.Exp(-Math.Pow(Math.Log2(p.Frequency/hz)/.48, 2)))).ToList();
            return TuningReportBuilder.Inspect(_app);
        }
        var bass = Shape(105, 8);
        var mid = Shape(3150, -8);
        Assert.InRange(bass.FeatureHz!.Value, 80, 135);
        Assert.True(bass.FeatureDeltaDb > 0);
        Assert.InRange(mid.FeatureHz!.Value, 2450, 4000);
        Assert.True(mid.FeatureDeltaDb < 0);
        Assert.NotEqual(bass.Highlights.First().SliderId, mid.Highlights.First().SliderId);
        Assert.NotEqual(flat.SignatureTitle, bass.SignatureTitle);
        _app.SetActiveTarget("harman-ie-2019");
        Assert.Equal(mid.Highlights.ToArray(), TuningReportBuilder.Inspect(_app).Highlights.ToArray());
    }

    [Fact]
    public void PeaksAndDipsUseTheSliderLibraryAndExportTheirMeasuredRegion()
    {
        MeasurePair();
        foreach (var m in new[] { _app.Left!, _app.Right! })
            m.SmoothCalibrated = m.SmoothCalibrated.Select(p => new CurvePoint(p.Frequency, p.ValueDb
                - 7 * Math.Exp(-Math.Pow(Math.Log2(p.Frequency/550)/.31,2))
                + 6 * Math.Exp(-Math.Pow(Math.Log2(p.Frequency/2550)/.26,2)))).ToList();
        var s = TuningReportBuilder.Inspect(_app);
        Assert.InRange(s.Highlights.Count, 2, 4);
        Assert.Contains(s.Highlights, r => r.MarkerHz is >= 430 and <= 690 && r.DeltaDb < -2);
        Assert.Contains(s.Highlights, r => r.MarkerHz is >= 2050 and <= 3050 && r.DeltaDb > 2);
        var text = TuningReportBuilder.Describe(s);
        foreach (var item in s.Highlights)
        {
            Assert.NotNull(ToneSliderLibrary.Find(item.SliderId!));
            Assert.Contains(item.Text, text);
            Assert.Contains(item.Evidence, text);
            Assert.Contains(item.ValueLabel, text);
        }
    }

    [Fact]
    public void BothMeasuredRidgesShareOneWaterfallInTheExport()
    {
        MeasurePair();
        foreach (var (m, hz, tau) in new[] { (_app.Left!, 3000, 2.5), (_app.Right!, 120, 40.0) })
        {
            m.ModeCode = "M1";
            m.CaptureSampleRate = m.OutputSampleRate = 48000;
            m.ImpulsePeakIndex = 0;
            m.ImpulseResponse = Enumerable.Range(0,4320).Select(i => i == 0 ? 1 :
                .08 * Math.Exp(-i / (48 * tau)) * Math.Sin(2 * Math.PI * hz * i / 48000)).ToList();
        }
        var info = TuningReportBuilder.Inspect(_app);
        Assert.InRange(info.DecayReport!.HighResonanceHz!.Value, 2700, 3300);
        Assert.InRange(info.DecayReport.BassResonanceHz!.Value, 100, 140);
        var grid = Assert.IsType<DecayGrid>(info.DecayReport.WaterfallGrid);
        Assert.Equal(60, grid.FrequenciesHz.First(), 2);
        Assert.Equal(10000, grid.FrequenciesHz.Last(), 2);
        Assert.Equal(40, grid.TimesMs.Last(), 2);
        Assert.InRange(info.DecayInsights.Count, 2, 4);
        var text = TuningReportBuilder.Describe(info);
        string waterfall = text.Split("3D 瀑布图").Single(t => t.Contains("60–10000 Hz"));
        Assert.DoesNotContain("热力图", text);
        Assert.Equal(2, text.Split("瀑布图").Length);
        Assert.Contains(info.DecayHeadline, waterfall);
        foreach (var item in info.DecayInsights)
        {
            Assert.Contains(item.Text, waterfall);
            Assert.Contains(item.Evidence, waterfall);
            Assert.Contains("dB", item.ValueLabel);
            Assert.Contains(item.ValueLabel, waterfall);
        }
    }

    [Fact]
    public void ReferenceLibraryOnlyChangesTheComparison()
    {
        MeasurePair();
        Assert.Null(TuningReportBuilder.Inspect(_app).DecayReport);
        foreach (var m in new[] { _app.Left!, _app.Right! })
        {
            m.ModeCode = "M1";
            m.CaptureSampleRate = m.OutputSampleRate = 48000;
            m.ImpulseResponse = new double[4320].ToList();
            m.ImpulseResponse[0] = 1;
        }
        string before = JsonSerializer.Serialize(_app.BuildProject());
        var ear = TuningReportBuilder.Inspect(_app);
        var over = TuningReportBuilder.Inspect(_app,true);
        Assert.NotEqual(ear.TargetName,over.TargetName);
        Assert.Equal(ear.AvgCurve!.Select(p => p.ValueDb),over.AvgCurve!.Select(p => p.ValueDb));
        Assert.Equal(ear.ChannelDiffAllDb,over.ChannelDiffAllDb);
        Assert.NotNull(ear.DecayReport?.BassGrid);
        Assert.Equal(JsonSerializer.Serialize(ear.DecayReport), JsonSerializer.Serialize(over.DecayReport));
        Assert.Equal(before, JsonSerializer.Serialize(_app.BuildProject()));
        string htmlText = TuningReportBuilder.Describe(over);
        Assert.Contains("3D 瀑布图",htmlText);
        Assert.DoesNotContain("热力图",htmlText);
    }

    [Fact]
    public void DualCalibrationIsScopedToTheDevicePairAndSurvivesMonoChanges()
    {
        _app.Settings.InputDeviceId = "input-1";
        _app.Settings.OutputDeviceId = "output-1";
        string left = Path.Combine(_app.LocalRoot, "left.txt"), right = Path.Combine(_app.LocalRoot, "right.txt");
        File.WriteAllText(left, "20 1\n200 2\n1000 0\n8000 4\n20000 1");
        File.WriteAllText(right, "20 -1\n200 -2\n1000 0\n8000 -4\n20000 -1");
        _app.LoadCalibration(left);
        Assert.Null(_app.GetStereoCalibration().Left);
        _app.SetStereoCalibration(left, null);
        Assert.Null(_app.GetStereoCalibration().Right);
        _app.SetStereoCalibration(left, right);
        _app.Settings.InputDeviceId = "input-2";
        Assert.Null(_app.GetStereoCalibration().Left);
        _app.Settings.InputDeviceId = "input-1";
        var pair = _app.GetStereoCalibration();
        foreach (var side in new[] { ChannelSide.Left, ChannelSide.Right })
        {
            var m = new MeasurementResult
            {
                IsStereoCapture = true, Side = side, HasSignal = true, ModeCode = "M2", Quality = "Good",
                RawUncalibrated = FrequencyCurve.CreateLogGrid().Select(f => new CurvePoint(f, 0)).ToList()
            };
            _app.Audio.ApplyCalibrationAndQuality(m, side == ChannelSide.Left ? pair.Left : pair.Right);
            _app.SetMeasurement(m);
        }
        _app.ClearCalibration();
        Assert.Equal("left.txt",_app.Left!.CalibrationName);
        Assert.Equal("right.txt",_app.Right!.CalibrationName);
        Assert.True(_app.Left.RawCalibrated[0].ValueDb < 0 && _app.Right.RawCalibrated[0].ValueDb > 0);
        Assert.True(TuningReportBuilder.Inspect(_app).CandidateCount > 0);
    }

    [Fact]
    public void FailedSavePreservesExternalChangesAndTheLocalDraft()
    {
        MeasurePair();
        string file = Path.Combine(_app.LocalRoot, "example.json");
        _app.SaveProjectTo(file);
        File.WriteAllText(file, "external");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
        _app.ProjectName = "保存到恢复稿";
        _app.AutoSave();
        Assert.NotNull(_app.SaveError);
        Assert.Equal("external",File.ReadAllText(file));
        using var draft = JsonDocument.Parse(File.ReadAllText(Path.Combine(_app.LocalRoot,"last_project.json")));
        Assert.Equal(_app.ProjectName,draft.RootElement.GetProperty("ProjectName").GetString());
    }

    [Fact]
    public void ChineseClipboardOffsetsAreInUtf8Bytes()
    {
        const string item = "<img alt='左声道与右声道 🎧'>";
        string html = $"<html>中文<!--StartFragment-->{item}<!--EndFragment--></html>";
        string payload = ReportWindow.ClipboardHtml(html);
        var bytes = Encoding.UTF8.GetBytes(payload);
        int Index(string name) => int.Parse(payload.Split(name + ":")[1][..10]);
        Assert.Equal(html, Encoding.UTF8.GetString(bytes[Index("StartHTML")..Index("EndHTML")]));
        Assert.Equal(item, Encoding.UTF8.GetString(bytes[Index("StartFragment")..Index("EndFragment")]));
    }
}
