using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

public class OpraAndToneTransferTests
{
    private static readonly Lazy<OpraDatabase> LazyDb = new(() => OpraDatabase.LoadJsonl(TestPaths.Data("opra_database.jsonl")));

    [Fact]
    public void OpraSnapshot_LoadsKnownCounts()
    {
        var db = LazyDb.Value;
        Assert.Equal(714, db.VendorCount);
        Assert.Equal(6230, db.ProductCount);
        Assert.Equal(12594, db.EqCount);
        Assert.Equal(19538, db.VendorCount + db.ProductCount + db.EqCount);
        Assert.True(db.Presets.All(p => p.ReferenceGroupKey.Length > 0));
        Assert.Contains(db.Products, p => p.DisplayName.Contains("HD 620S", StringComparison.OrdinalIgnoreCase) || p.DisplayName.Contains("HD 650", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void OpraInEarCandidates_AndToneTransfer_ProduceSafeFit()
    {
        var db = LazyDb.Value;
        OpraProduct? productB = null; OpraPreset? presetB = null; List<OpraTransferCandidate>? candidates = null;
        foreach (var p in db.Products.Where(p => p.Subtype == "in_ear" && p.Presets.Count > 0))
        {
            foreach (var pr in p.Presets)
            {
                if (!pr.ReferenceGroupKey.StartsWith("autoeq|measured by crinacle|", StringComparison.Ordinal)) continue;
                var c = db.FindTransferCandidates(pr, p);
                if (c.Count >= 1) { productB = p; presetB = pr; candidates = c; break; }
            }
            if (productB != null) break;
        }
        Assert.NotNull(productB); Assert.NotNull(presetB); Assert.NotEmpty(candidates!);
        var cand = candidates![0];
        var presetA = cand.Presets[0];
        var result = ToneTransfer.CreateTransfer(presetA, cand.Product, presetB!, productB!, maxBands: 10);
        Assert.Equal(presetB!.ReferenceGroupKey, result.GroupKey);
        Assert.InRange(result.Fit.Bands.Count, 1, 10);
        Assert.True(result.Fit.AfterWeightedRmsDb <= result.Fit.BeforeWeightedRmsDb + 1e-6);
        Assert.True(result.Fit.PreampDb <= 0);
        Assert.Contains("近似", result.Summary);
        Assert.Contains("非实测", result.Summary);
    }

    [Fact]
    public void ToneTransfer_RejectsDifferentReferenceGroups()
    {
        var db = LazyDb.Value;
        var inEar = db.Products.First(p => p.Subtype == "in_ear" && p.Presets.Count >= 2 && p.Presets.Select(x => x.ReferenceGroupKey).Distinct().Count() >= 2);
        var a = inEar.Presets[0];
        var b = inEar.Presets.First(x => x.ReferenceGroupKey != a.ReferenceGroupKey);
        Assert.Throws<InvalidOperationException>(() => ToneTransfer.CreateTransfer(a, inEar, b, inEar, 10));
    }

    [Fact]
    public void ReferenceGrouping_UsesAuthorTargetAndSubtype()
    {
        var p = new OpraProduct { Id = "v::p", Subtype = "in_ear", Name = "P", VendorName = "V" };
        var a = new OpraPreset { Author = "oratory1990", Details = "Harman Target" };
        var b = new OpraPreset { Author = "oratory1990", Details = "Harman Target • note" };
        var c = new OpraPreset { Author = "oratory1990", Details = "USound Target" };
        var ka = ReferenceGrouping.Classify(a, p); var kb = ReferenceGrouping.Classify(b, p); var kc = ReferenceGrouping.Classify(c, p);
        Assert.Equal(ka.Key, kb.Key);
        Assert.NotEqual(ka.Key, kc.Key);
        Assert.True(ka.Experimental);
        Assert.Contains("oratory1990", ka.Label);
    }
}
