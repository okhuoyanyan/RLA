using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EarLab.Dsp;

public sealed class OpraProduct
{
    public string Id { get; set; } = "";
    public string VendorId { get; set; } = "";
    public string VendorName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Subtype { get; set; } = "";
    public string LineArtSvg { get; set; } = "";
    public string LineArtPng { get; set; } = "";
    public List<OpraPreset> Presets { get; set; } = new();

    public string DisplayName => string.IsNullOrWhiteSpace(VendorName) ? Name : $"{VendorName} · {Name}";
    public string SubtypeLabel => SubtypeZh(Subtype);
    public int PresetCount => Presets.Count;

    public static string SubtypeZh(string? subtype) => subtype switch
    {
        "in_ear" => "入耳式",
        "over_the_ear" => "头戴式",
        "on_ear" => "压耳式",
        "earbuds" => "平头/半入耳",
        _ => subtype ?? "未知"
    };
}

public sealed class OpraPreset
{
    public string Id { get; set; } = "";
    public string ProductId { get; set; } = "";
    public string Author { get; set; } = "";
    public string Details { get; set; } = "";
    public string Type { get; set; } = "";
    public double GainDb { get; set; }
    public string Link { get; set; } = "";
    public List<EqBand> Bands { get; set; } = new();
    public int UnsupportedBandCount { get; set; }
    public string ReferenceGroupKey { get; set; } = "";
    public string ReferenceGroupLabel { get; set; } = "";

    public string Summary => $"{Author} · {Details} · {Bands.Count} 段";
    public string GroupDetail => Details.Split('•')[0].Trim();
}

public sealed class OpraTransferCandidate
{
    public OpraProduct Product { get; init; } = null!;
    public List<OpraPreset> Presets { get; init; } = new();
}

public sealed class OpraDatabase
{
    public List<OpraProduct> Products { get; private set; } = new();
    public List<OpraPreset> Presets { get; private set; } = new();
    public Dictionary<string, OpraProduct> ProductById { get; private set; } = new();
    public int VendorCount { get; private set; }
    public int EqCount => Presets.Count;
    public int ProductCount => Products.Count;

    public static OpraDatabase LoadJsonl(string path, Action<double>? progress = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("找不到 OPRA 数据文件。", path);
        var db = new OpraDatabase();
        var vendors = new Dictionary<string, string>(StringComparer.Ordinal);
        var products = new Dictionary<string, OpraProduct>(StringComparer.Ordinal);
        var pendingEq = new List<(string productId, OpraPreset preset)>();
        var productOrder = new List<string>();
        long lineCount = 0, totalBytes = new FileInfo(path).Length, bytesRead = 0;
        using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            lineCount++; bytesRead += line.Length + 1;
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            string type = root.GetProperty("type").GetString() ?? "";
            string id = root.GetProperty("id").GetString() ?? "";
            var data = root.GetProperty("data");
            if (type == "vendor")
            {
                string name = data.TryGetProperty("name", out var np) ? np.GetString() ?? id : id;
                vendors[id] = name;
            }
            else if (type == "product")
            {
                var p = new OpraProduct
                {
                    Id = id,
                    VendorId = data.TryGetProperty("vendor_id", out var vp) ? vp.GetString() ?? "" : "",
                    Name = data.TryGetProperty("name", out var pn) ? pn.GetString() ?? id : id,
                    Subtype = data.TryGetProperty("subtype", out var sp) ? sp.GetString() ?? "" : "",
                    LineArtSvg = data.TryGetProperty("line_art_svg", out var lp) ? lp.GetString() ?? "" : "",
                    LineArtPng = data.TryGetProperty("line_art_96x64_png", out var pp) ? pp.GetString() ?? "" : ""
                };
                products[id] = p; productOrder.Add(id);
            }
            else if (type == "eq")
            {
                var preset = ParsePreset(id, data);
                string productId = data.TryGetProperty("product_id", out var pip) ? pip.GetString() ?? "" : "";
                if (productId.Length > 0) pendingEq.Add((productId, preset));
            }
            if ((lineCount & 1023) == 0) progress?.Invoke(Math.Min(1.0, (double)bytesRead / Math.Max(1, totalBytes)));
        }
        db.VendorCount = vendors.Count;
        foreach (var pid in productOrder)
        {
            var p = products[pid];
            if (vendors.TryGetValue(p.VendorId, out var vn)) p.VendorName = vn;
        }
        foreach (var (pid, preset) in pendingEq)
        {
            if (!products.TryGetValue(pid, out var p)) continue;
            preset.ProductId = pid;
            var info = ReferenceGrouping.Classify(preset, p);
            preset.ReferenceGroupKey = info.Key; preset.ReferenceGroupLabel = info.Label;
            p.Presets.Add(preset); db.Presets.Add(preset);
        }
        foreach (var p in products.Values)
            p.Presets.Sort((a, b) => string.CompareOrdinal(a.Author + "|" + a.Details, b.Author + "|" + b.Details));
        db.Products = products.Values.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        db.ProductById = products;
        progress?.Invoke(1.0);
        return db;
    }

    private static OpraPreset ParsePreset(string id, JsonElement data)
    {
        var preset = new OpraPreset
        {
            Id = id,
            Author = data.TryGetProperty("author", out var ap) ? ap.GetString() ?? "" : "",
            Details = data.TryGetProperty("details", out var dp) ? dp.GetString() ?? "" : "",
            Type = data.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "",
            Link = data.TryGetProperty("link", out var lp) ? lp.GetString() ?? "" : ""
        };
        if (!data.TryGetProperty("parameters", out var pars)) return preset;
        if (pars.TryGetProperty("gain_db", out var gp) && gp.TryGetDouble(out double gain)) preset.GainDb = gain;
        if (!pars.TryGetProperty("bands", out var bands) || bands.ValueKind != JsonValueKind.Array) return preset;
        foreach (var b in bands.EnumerateArray())
        {
            string bt = b.TryGetProperty("type", out var btp) ? btp.GetString() ?? "" : "";
            double freq = b.TryGetProperty("frequency", out var fp) && fp.TryGetDouble(out double fv) ? fv : 0;
            double bandGain = b.TryGetProperty("gain_db", out var bgp) && bgp.TryGetDouble(out double gv) ? gv : 0;
            double q = b.TryGetProperty("q", out var qp) && qp.TryGetDouble(out double qv) ? qv : 0.707;
            double? slope = b.TryGetProperty("slope", out var slp) && slp.TryGetDouble(out double sv) ? sv : null;
            EqBandType? type = bt switch
            {
                "peak_dip" => EqBandType.Peak,
                "low_shelf" => EqBandType.LowShelf,
                "high_shelf" => EqBandType.HighShelf,
                "low_pass" => EqBandType.LowPass,
                "high_pass" => EqBandType.HighPass,
                "band_pass" => EqBandType.BandPass,
                "band_stop" => EqBandType.Notch,
                _ => null
            };
            if (type == null || freq <= 0) { preset.UnsupportedBandCount++; continue; }
            if ((type == EqBandType.LowPass || type == EqBandType.HighPass) && q == 0.707) q = 0.7071;
            preset.Bands.Add(new EqBand { Type = type.Value, Frequency = freq, GainDb = bandGain, Q = q, Slope = slope, Enabled = true });
        }
        return preset;
    }

    public List<OpraTransferCandidate> FindTransferCandidates(OpraPreset presetB, OpraProduct productB)
    {
        if (string.IsNullOrEmpty(presetB.ReferenceGroupKey)) return new();
        var map = new Dictionary<string, OpraTransferCandidate>(StringComparer.Ordinal);
        foreach (var p in Products)
        {
            if (p.Id == productB.Id || p.Subtype != "in_ear") continue;
            foreach (var preset in p.Presets)
            {
                if (!string.Equals(preset.ReferenceGroupKey, presetB.ReferenceGroupKey, StringComparison.Ordinal)) continue;
                if (!map.TryGetValue(p.Id, out var c))
                {
                    c = new OpraTransferCandidate { Product = p };
                    map[p.Id] = c;
                }
                c.Presets.Add(preset);
            }
        }
        return map.Values.OrderBy(c => c.Product.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public readonly record struct OpraGroupInfo(string Key, string Label, bool Experimental);

public static class ReferenceGrouping
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    public static OpraGroupInfo Classify(OpraPreset preset, OpraProduct product)
    {
        string author = (preset.Author ?? "").Trim();
        string first = (preset.Details ?? "").Split('•')[0].Trim();
        string norm = Spaces.Replace(first.ToLowerInvariant(), " ");
        string subtype = product.Subtype ?? "";
        string a;
        if (author.Equals("AutoEQ", StringComparison.OrdinalIgnoreCase)) a = "autoeq";
        else if (author.Contains("oratory1990", StringComparison.OrdinalIgnoreCase)) a = "oratory1990";
        else if (author.StartsWith("Rtings", StringComparison.OrdinalIgnoreCase)) a = "rtings_autoeq";
        else a = Regex.Replace(author.ToLowerInvariant(), @"[^a-z0-9]+", "_");
        string key = $"{a}|{norm}|{subtype}";
        string zh = OpraProduct.SubtypeZh(subtype);
        string label = author.Contains("oratory1990", StringComparison.OrdinalIgnoreCase)
            ? $"oratory1990 · {first} · {zh}"
            : author.Equals("AutoEQ", StringComparison.OrdinalIgnoreCase)
                ? $"AutoEQ · {first} · {zh}"
                : $"{author} · {first} · {zh}";
        // 自动归并的参考组尚未逐组人工审计，界面一律按实验性近似提示。
        return new OpraGroupInfo(key, label, true);
    }
}
