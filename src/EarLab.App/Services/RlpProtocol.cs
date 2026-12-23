using System.IO;
using System.Text.Json;
using Rla.RlpImporter;

namespace EarLab.App.Services;

internal static class RlpProtocol
{
    internal static string BuildLink(string name, string peqJson)
    {
        var peq = JsonSerializer.Deserialize<RlpPeqState>(peqJson);
        if (peq is not { Bypass: 0, Bands.Count: 20 } ||
            peq.Bands.Where((b, i) => b == null || b.I != i + 1).Any())
            throw new InvalidDataException("需要完整且按编号排列的 20 段 EQ。");
        return RlpLinkCodec.Encode(name, peq.Preamp, peq.Bands.Select(b => new RlpLinkCodec.Band
        {
            On = b.On, Type = b.Type, Freq = b.Freq, Gain = b.Gain, Q = b.Q
        }).ToArray());
    }
}
