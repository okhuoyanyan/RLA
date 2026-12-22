using EarLab.Dsp;
using Xunit;

namespace EarLab.Dsp.Tests;

public class SpeakerSweepTests
{
    private static SpeakerChannelSpec Sub => SpeakerLayoutLibrary.Find("2.1").Channels.Single(c => c.IsSubwoofer);

    [Theory]
    [InlineData(44100, false)]
    [InlineData(48000, true)]
    [InlineData(96000, true)]
    public void SharedBassUsesExactReferenceAndFitsBuffer(int rate, bool timing)
    {
        var (output, sweep, chirp, end) = SpeakerSweep.Build(rate, 2, Sub, SpeakerWiringMode.StereoDacPhysical21, 0.1, timing);
        Assert.Equal(180, end);
        Assert.Equal((int)(2.4 * rate), sweep.Length);
        int start = rate / 4 + chirp.Length + (timing ? (int)(rate * 0.18) : 0);
        Assert.Equal(2 * (start + sweep.Length + (int)(rate * 0.15)), output.Length);
        for (int i = 0; i < sweep.Length; i++)
        {
            int offset = 2 * (start + i);
            Assert.Equal((float)(sweep[i] * 0.7071), output[offset]);
            Assert.Equal(output[offset], output[offset + 1]);
        }
    }

    [Fact]
    public void MissingPhysicalOutputNeverFallsBackToRightSpeaker()
    {
        Assert.Throws<InvalidOperationException>(() => SpeakerSweep.Build(48000, 2, Sub, SpeakerWiringMode.StandardDirect, 0.1, false));
        Assert.Throws<InvalidOperationException>(() => SpeakerSweep.Build(48000, 1, Sub, SpeakerWiringMode.StereoDacPhysical21, 0.1, false));
    }

    [Fact]
    public void IndependentSubOnlyUsesFourthOutput()
    {
        var (output, sweep, _, end) = SpeakerSweep.Build(48000, 6, Sub, SpeakerWiringMode.StandardDirect, 0.1, false);
        Assert.Equal(220, end);
        Assert.Contains(output, x => x != 0);
        for (int i = 0; i < output.Length; i++)
            if (i % 6 != 3) Assert.Equal(0f, output[i]);
        Assert.Equal((int)(48000 * 2.2), sweep.Length);
    }
}
