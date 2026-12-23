using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using EarLab.App.Services;
using EarLab.Dsp;
using Rla.RlpImporter;

namespace EarLab.App.Tests;

public sealed class RlpProtocolTests
{
    private static string Link(string name = "ND PLANET 行星 · Harman In-Ear 2019（无低频增益）")
    {
        var bands = Enumerable.Range(0, 20).Select(i => new EqBand
        {
            Frequency = 123.456 + 800*i, GainDb = 1.234 - i, Q = .1111 + i,
            Type = i == 0 ? EqBandType.LowShelf : i == 19 ? EqBandType.HighShelf : EqBandType.Peak
        }).ToArray();
        return RlpProtocol.BuildLink(name, RlpBridgeService.BuildPeq(bands, -3.125).PeqJson!);
    }

    [Fact]
    public void LinkRoundTripsAllBandsAndUnicodeNamesAtRlpPrecision()
    {
        var uri = Link();
        Assert.Matches(@"^rlplayer://import-eq/v1/[a-zA-Z0-9_-]+$", uri);
        Assert.True(Link(new string('耳',46)).Length <= 620);
        RlpLinkCodec.Decode(uri, out string name, out string json);
        Assert.Equal("ND PLANET 行星 · Harman In-Ear 2019（无低频增益）", name);
        Assert.Equal(20, LocalRlp.ValidatePeq(json, out var preamp));
        Assert.Equal(-3.125, preamp);
        var bands = JsonSerializer.Deserialize<RlpPeqState>(json)!.Bands;
        Assert.Equal("LS", bands[0].Type);
        Assert.Equal("HS", bands[19].Type);
        Assert.Equal(19.1111, bands[^1].Q);
        Assert.Equal(15323.456, bands[^1].Freq);
        Assert.Equal(-17.766, bands[^1].Gain);
        RlpLinkCodec.Decode(Link("A"), out var one, out _);
        Assert.Equal("A", one);
    }

    [Fact]
    public void TruncationExtraCommandsAndMalformedDataAreRejected()
    {
        string link = Link();
        foreach (var bad in new[] { "", link[..^5], link + "#", link + "?slot=4", link + "%20",
                    link + "\" --register", link.Replace("v1/", "v2/"), link.Replace("import-eq","open"),
                    "https" + link[8..], link[..40] + (link[40]=='a' ? "b" : "a") + link[41..], link + new string('a',900) })
            Assert.Throws<InvalidDataException>(() => RlpLinkCodec.Decode(bad, out _, out _));
        Assert.Throws<InvalidDataException>(() => Link("a\u202Etxt"));
        Assert.Throws<InvalidDataException>(() => Link("x\ny"));
        Assert.Throws<InvalidDataException>(() => Link(new string('耳',50)));
    }

    [Fact]
    public void EvenValidChecksumCannotAuthorizeBoostInvalidKindsOrInvalidFrequencies()
    {
        var uri = Link("x");
        int at = uri.LastIndexOf('/') + 1;
        string part = uri[at..].Replace('-','+').Replace('_','/');
        foreach (int offset in new[] { 2, 6, 10 })
        {
            var bytes = Convert.FromBase64String(part.PadRight((part.Length + 3) / 4 * 4,'='));
            if (offset == 2) BitConverter.GetBytes(1).CopyTo(bytes,2);
            else bytes[offset] = 0x7f;
            SHA256.HashData(bytes.AsSpan(0,bytes.Length-32)).CopyTo(bytes,bytes.Length-32);
            string bad = uri[..at] + Convert.ToBase64String(bytes).TrimEnd('=').Replace('/','_').Replace('+','-');
            Assert.Throws<InvalidDataException>(() => RlpLinkCodec.Decode(bad, out _, out _));
        }
    }
}
