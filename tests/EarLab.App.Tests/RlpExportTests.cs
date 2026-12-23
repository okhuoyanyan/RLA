using System.IO;
using System.Text;
using System.Text.Json;
using EarLab.App.Services;
using EarLab.App.Views;
using EarLab.Dsp;

namespace EarLab.App.Tests;

public sealed class RlpExportTests
{
    private static EqBand Band(double hz = 1000) => new() { Frequency = hz, GainDb = -1.23456, Q = 1.23456 };

    [Fact]
    public void OfflineAndLocalUseTheSameTwentySlots()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RLA-offline-").FullName);
        session.SetEq([new() { Type = EqBandType.LowShelf, Frequency = 10, GainDb = -24, Q = 0.1 },
            new() { Enabled = false, Frequency = 800 }, Band(1234.5678),
            new() { Type = EqBandType.HighShelf, Frequency = 20000, GainDb = 24, Q = 20 }],
            -2.34567, "离线测试", autoSave: false);
        var choice = Assert.Single(RlpExport.HeadphoneChoices(session));
        var (form, error) = RlpBridgeService.BuildSaveForm(session, new() { Version = "3.6.24" }, "16", "离线测试");
        Assert.Null(error);
        Assert.Contains("action=store", form);
        Assert.Contains("apply=0", form);
        Assert.Equal(choice.PeqJson, Uri.UnescapeDataString(form!.Split('&').Single(p => p.StartsWith("peq="))[4..]));
        var state = JsonSerializer.Deserialize<RlpPeqState>(choice.PeqJson!)!;
        Assert.Equal(0, state.Bypass);
        Assert.Equal(-2.346, state.Preamp);
        Assert.Equal(Enumerable.Range(1, 20), state.Bands.Select(b => b.I));
        Assert.Equal("LS", state.Bands[0].Type);
        Assert.Equal("HS", state.Bands[3].Type);
        Assert.Equal(1234.568, state.Bands[2].Freq);
        Assert.Equal(-1.235, state.Bands[2].Gain);
        Assert.Equal(1.2346, state.Bands[2].Q);
        Assert.Equal(17, state.Bands.Count(b => !b.On));
        Assert.All(state.Bands.Where(b => !b.On), b => Assert.Equal(("PK", 1000d, 0d, 1.41), (b.Type, b.Freq, b.Gain, b.Q)));
    }

    [Fact]
    public void HeadphonesIgnoreActiveSpeakerBridgeAndPreserveAllChoices()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RLA-offline-").FullName);
        session.SetStereoMatchedEq([Band(500)], [Band(100)], [Band(800)], -4, 2, "离线测试", autoSave: false);
        session.ActiveSpeakerBridgeSlot = 1;
        var choices = RlpExport.HeadphoneChoices(session);
        Assert.Equal(new[] { "公用", "左耳", "右耳" }, choices.Select(c => c.Channel));
        var states = choices.Select(c => JsonSerializer.Deserialize<RlpPeqState>(c.PeqJson!)!).ToArray();
        Assert.Equal(new double[] { 500, 100, 800 }, states.Select(s => s.Bands[0].Freq));
        Assert.All(states, s => Assert.Equal(-4, s.Preamp));
        Assert.Equal(1, session.ActiveSpeakerBridgeSlot);
        Assert.True(session.StereoMatchEnabled);
        Assert.Equal(2, session.ChannelBalanceDb);
    }

    [Fact]
    public void SpeakerUsesCurrentChannelsAndSlidersWithoutMutatingProject()
    {
        var speaker = new SpeakerSessionData();
        speaker.ChannelEqs["FL"] = [Band(120)];
        speaker.ChannelEqs["FR"] = [Band(160)];
        speaker.ToneSliderGains["vocal_presence"] = 2;
        speaker.AbcdSlots[0].ChannelEqs["FL"] = [Band(55)];
        var (fl, fr, pre) = SpeakerView.BuildEffectiveStereoEq(speaker, out int omitted);
        Assert.Equal(0, omitted);
        Assert.Equal(Math.Min(EqMath.ComputeSafePreampDb(fl, 48000), EqMath.ComputeSafePreampDb(fr, 48000)), pre);
        var choices = RlpExport.SpeakerChoices(fl, fr, pre);
        Assert.Equal(new[] { "前左 FL", "前右 FR" }, choices.Select(c => c.Channel));
        Assert.Equal(new double[] { 120, 160 }, choices.Select(c => JsonSerializer.Deserialize<RlpPeqState>(c.PeqJson!)!.Bands[0].Freq));
        Assert.Equal(2, fl[1].GainDb);
        Assert.Equal(2, fr[1].GainDb);
        Assert.Single(speaker.ChannelEqs["FL"]);
        Assert.Single(speaker.ChannelEqs["FR"]);
        Assert.Equal(55, speaker.AbcdSlots[0].ChannelEqs["FL"][0].Frequency);
        Assert.Single(RlpExport.SpeakerChoices(fl, fl.Select(b => b.Clone()).ToList(), pre));
    }

    [Fact]
    public void InvalidOrOversizedEqNeverProducesPartialJson()
    {
        void Reject(IReadOnlyList<EqBand> bands, double pre = 0)
        {
            var (json, error) = RlpBridgeService.BuildPeq(bands, pre);
            Assert.Null(json);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        Reject([]);
        Reject([new() { Enabled = false }]);
        Reject([new() { Type = EqBandType.Notch }]);
        Reject(Enumerable.Repeat(Band(), 21).ToList());
        Assert.NotNull(RlpBridgeService.BuildPeq(Enumerable.Repeat(Band(), 20).ToList(), -24).PeqJson);
        Assert.NotNull(RlpBridgeService.BuildPeq([Band()], 24).PeqJson);
        Reject([Band(9.9999)]);
        Reject([Band(20000.01)]);
        Reject([new() { Q = 0.09999 }]);
        Reject([new() { Q = 20.1 }]);
        foreach (double v in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -24.01, 24.01 })
        {
            Reject([Band()], v);
            Reject([new() { GainDb = v }]);
            if (!double.IsFinite(v))
            {
                Reject([Band(v)]);
                Reject([new() { Q = v }]);
            }
        }
    }

    [Fact]
    public void CommonEqUsesModelAndFittedTargetWithoutPlayerOrSlot()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RLA-offline-").FullName);
        session.HeadphoneName = " ND PLANET 行星 ";
        session.SetEq([Band()], -2, "离线测试", autoSave: false, fittedTargetName: "Harman In-Ear 2019");
        string name = RlpExport.HeadphoneName(session, "公用");
        Assert.Equal("ND PLANET 行星 · Harman In-Ear 2019", name);
        Assert.Equal("ND PLANET 行星 · Harman In-Ear 2019.exe", RlpExport.FileName(name));
    }

    [Fact]
    public void HeadphoneFallsBackToProjectAndManualEq()
    {
        using var session = new EarLabSession(Directory.CreateTempSubdirectory("RLA-offline-").FullName);
        session.ProjectName = "随身听";
        session.SetEq([Band()], -2, "离线测试", autoSave: false);
        Assert.Equal("随身听 · 手动调音", RlpExport.HeadphoneName(session));
        session.HeadphoneName = "ND PLANET 行星";
        Assert.Equal("ND PLANET 行星 · 手动调音 · 右耳", RlpExport.HeadphoneName(session, "右耳"));
    }

    [Fact]
    public void SpeakerOnlyNamesTargetForFittedFrontEq()
    {
        var speaker = new SpeakerSessionData { ProjectName = "客厅", TargetId = "toole_cinema" };
        speaker.ChannelEqs["SL"] = [Band()];
        speaker.ChannelEqs["FL"] = [];
        Assert.Equal("客厅 · 手动调音", RlpExport.SpeakerName(speaker, "前置公用"));
        speaker.ChannelEqs["FL"] = [Band()];
        Assert.Equal("客厅 · Toole / 影院沉浸曲线", RlpExport.SpeakerName(speaker, "前置公用"));
        Assert.Equal("客厅 · Toole _ 影院沉浸曲线 · 前左 FL.exe",
            RlpExport.FileName(RlpExport.SpeakerName(speaker, "前左 FL")));
    }

    [Theory]
    [InlineData("我改的名字 🎧", "我改的名字 🎧.exe")]
    [InlineData("cOn.test", "_cOn.test.exe")]
    [InlineData("LPT²", "_LPT².exe")]
    [InlineData("试听:版本? ...", "试听_版本_.exe")]
    public void CustomNamesRemainUsableOnWindows(string name, string expected)
        => Assert.Equal(expected, RlpExport.FileName(name));

    [Theory]
    [InlineData("🎵")]
    [InlineData("测试耳机")]
    [InlineData("Headphone")]
    public void DefaultNameReservesSpaceForTargetAndChannel(string model)
    {
        string repeated = string.Concat(Enumerable.Repeat(model, 100));
        string result = RlpExport.DefaultName("耳\t" + repeated, "曲线" + repeated, "左耳");
        Assert.StartsWith("耳" + model + model, result);
        Assert.Contains(" · 曲线" + model + model, result);
        Assert.EndsWith(" · 左耳", result);
        Assert.DoesNotContain('�', result);
        Assert.DoesNotContain('\t', result);
        Assert.True(result.Length <= 64);
        Assert.True(new UTF8Encoding(false, true).GetByteCount(result) <= 140);
    }
}
