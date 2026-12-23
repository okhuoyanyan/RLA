using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed class RlpBridgeException : Exception
{
    public RlpBridgeException(string message) : base(message) { }
}

public sealed class RlpEqSlotInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "custom";
    public bool Empty { get; set; } = true;
    public bool Bypass { get; set; }
    public double PreampDb { get; set; }
    public List<EqBand> Bands { get; set; } = new();
}

public sealed class RlpConnectionStatus
{
    public string Version { get; set; } = "";
    public string ActiveId { get; set; } = "";
    public string ActiveName { get; set; } = "";
    public List<RlpEqSlotInfo> Slots { get; set; } = new();
}

/// <summary>
/// 与正在运行的 RLP 播放器（RLPlayer）本地 HTTP 接口通信。只调用它已有的公开接口，不改 RLP 项目或安装文件：
///   GET  /api/ping
///   GET  /api/workbench/profiles        → 当前 A–D 配置组
///   GET  /api/workbench/eqpresets      → 16 个 EQ 保存槽位
///   POST /api/workbench/eqpresets      → action=store 仅写入选定 EQ 槽位（不覆盖 A–D 配置组、不校验输出设备；RLP 3.6.24+）
/// 端口为 rtaweb 启动参数里的本地端口，RLP 默认 8899。
/// </summary>
public static class RlpBridgeService
{
    public const string BaseUrl = "http://127.0.0.1:8899";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static string FriendlyError(Exception ex) => ex switch
    {
        HttpRequestException => "未连接到 RLP 播放器。请先打开 RLP（等它完全启动），再点「重新检测」。",
        TaskCanceledException => "连接 RLP 超时。请确认 RLP 正在运行后再试。",
        _ => "RLP 接口返回异常：" + ex.Message
    };

    private static string ExtractRlpError(string text, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String)
            {
                string msg = er.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(msg)) return msg;
            }
        }
        catch { }
        return $"HTTP {statusCode}: {text}";
    }

    /// <summary>RLP 3.6.24+ 支持仅保存 EQ 槽位而不覆盖当前 A–D 配置组。</summary>
    public static bool SupportsStoreOnly(RlpConnectionStatus? status)
    {
        if (status == null || string.IsNullOrWhiteSpace(status.Version)) return false;
        string v = status.Version.Trim().TrimStart('v', 'V');
        return Version.TryParse(v, out var parsed) && parsed >= new Version(3, 6, 24);
    }

    public static async Task<RlpConnectionStatus> GetStatusAsync(CancellationToken ct = default)
    {
        try
        {
            string pingText = await Http.GetStringAsync(BaseUrl + "/api/ping", ct);
            using (var ping = JsonDocument.Parse(pingText))
            {
                if (!ping.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) throw new InvalidOperationException("ping 没有返回 ok。");
            }
            string profilesText = await Http.GetStringAsync(BaseUrl + "/api/workbench/profiles", ct);
            string slotsText = await Http.GetStringAsync(BaseUrl + "/api/workbench/eqpresets", ct);
            string version = "";
            using (var doc = JsonDocument.Parse(pingText)) if (doc.RootElement.TryGetProperty("version", out var v)) version = v.GetString() ?? "";
            string active = "";
            string activeName = "";
            using (var doc = JsonDocument.Parse(profilesText))
            {
                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) throw new InvalidOperationException("无法读取当前配置组。");
                if (root.TryGetProperty("active", out var a)) active = a.GetString() ?? "";
                if (root.TryGetProperty("slots", out var slots))
                    foreach (var s in slots.EnumerateArray())
                        if ((s.TryGetProperty("id", out var id) && id.GetString() == active) && s.TryGetProperty("name", out var nm)) activeName = nm.GetString() ?? active;
            }
            var result = new RlpConnectionStatus { Version = version, ActiveId = active, ActiveName = activeName };
            using (var doc = JsonDocument.Parse(slotsText))
            {
                var root = doc.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean()) throw new InvalidOperationException("无法读取 16 个 EQ 槽位。");
                if (root.TryGetProperty("slots", out var slots))
                    foreach (var s in slots.EnumerateArray())
                    {
                        var item = new RlpEqSlotInfo
                        {
                            Id = s.TryGetProperty("id", out var id) ? (id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : id.ToString()) : "",
                            Name = s.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "",
                            Source = s.TryGetProperty("source", out var src) ? src.GetString() ?? "custom" : "custom",
                            Empty = !s.TryGetProperty("empty", out var e) || e.GetBoolean()
                        };
                        // 旧版可能没有 empty 字段，以 peq 是否为 null 兜底。
                        if (s.TryGetProperty("peq", out var peq) && peq.ValueKind == JsonValueKind.Object)
                        {
                            if (!s.TryGetProperty("empty", out _)) item.Empty = false;
                            if (peq.TryGetProperty("bypass", out var bp))
                            {
                                item.Bypass = bp.ValueKind == JsonValueKind.True || (bp.ValueKind == JsonValueKind.Number && bp.TryGetInt32(out int bv) && bv != 0);
                            }
                            if (peq.TryGetProperty("preamp", out var pa) && pa.ValueKind == JsonValueKind.Number && pa.TryGetDouble(out double pv))
                                item.PreampDb = Math.Clamp(pv, -48, 24);
                            if (peq.TryGetProperty("bands", out var bandsArr) && bandsArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var bEl in bandsArr.EnumerateArray())
                                {
                                    bool on = bEl.TryGetProperty("on", out var onEl) && (onEl.ValueKind == JsonValueKind.True || (onEl.ValueKind == JsonValueKind.Number && onEl.TryGetInt32(out int ov) && ov != 0));
                                    double freq = bEl.TryGetProperty("freq", out var fEl) && fEl.TryGetDouble(out double fv) ? Math.Clamp(fv, 10, 20000) : 1000;
                                    double gain = bEl.TryGetProperty("gain", out var gEl) && gEl.TryGetDouble(out double gv) ? Math.Clamp(gv, -24, 24) : 0;
                                    double q = bEl.TryGetProperty("q", out var qEl) && qEl.TryGetDouble(out double qv) ? Math.Clamp(qv, 0.1, 20) : 1.41;
                                    string tRaw = bEl.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "PK") : "PK";
                                    var bType = ParseRlpBandType(tRaw);
                                    if (!on && Math.Abs(gain) < 1e-6 && bType == EqBandType.Peak && Math.Abs(freq - 1000) < 1e-6) continue;
                                    item.Bands.Add(new EqBand { Enabled = on, Type = bType, Frequency = freq, GainDb = gain, Q = q });
                                }
                            }
                        }
                        else
                        {
                            item.Empty = true;
                        }
                        result.Slots.Add(item);
                    }
            }
            if (result.Slots.Count != 16) throw new InvalidOperationException($"RLP 返回 {result.Slots.Count} 个槽位，预期 16 个。");
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new RlpBridgeException(FriendlyError(ex)); }
    }

    private static EqBandType ParseRlpBandType(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "LS" or "LSC" or "LOWSHELF" => EqBandType.LowShelf,
        "HS" or "HSC" or "HIGHSHELF" => EqBandType.HighShelf,
        "LP" or "LOWPASS" => EqBandType.LowPass,
        "HP" or "HIGHPASS" => EqBandType.HighPass,
        "BP" or "BANDPASS" => EqBandType.BandPass,
        "NT" or "NOTCH" => EqBandType.Notch,
        _ => EqBandType.Peak
    };

    /// <summary>本机写入与离线文件共用的 20 段 PEQ 格式。关闭的频段保留位置并填入 RLP 默认值。</summary>
    internal static (string? PeqJson, string? Error) BuildPeq(IReadOnlyList<EqBand> bands, double preampDb)
    {
        if (bands.Count == 0 || bands.All(b => !b.Enabled)) return (null, "当前没有已启用的 EQ 频段，不能导入。请先完成自动拟合或载入一个方案。");
        if (bands.Count > 20) return (null, $"当前 EQ 有 {bands.Count} 段，超过 RLP 的 20 段上限。");
        foreach (var b in bands.Where(b => b.Enabled))
        {
            if (b.Type is not (EqBandType.Peak or EqBandType.LowShelf or EqBandType.HighShelf))
                return (null, $"RLP 的 20 段 PEQ 只接受峰值/低架/高架滤波器；当前方案含「{EqBand.TypeLabel(b.Type)}」。请用「按当前目标重新拟合」生成自动方案后再导入。");
            if (!double.IsFinite(b.Frequency) || !double.IsFinite(b.GainDb) || !double.IsFinite(b.Q) ||
                b.Frequency < 10 || b.Frequency > 20000 || Math.Abs(b.GainDb) > 24 || b.Q < 0.1 || b.Q > 20)
                return (null, "RLP 的频段范围是 10–20000 Hz、增益 ±24 dB、Q 0.1–20；当前方案有频段超出范围，请重新自动拟合后再导入。");
        }
        if (!double.IsFinite(preampDb) || preampDb < -24 || preampDb > 24)
            return (null, "当前前置增益超出 RLP 的 −24 至 +24 dB 范围，不能安全导入。请重新自动拟合。");
        var output = new List<RlpPeqBand>(20);
        for (int i = 0; i < 20; i++)
        {
            if (i < bands.Count && bands[i].Enabled)
            {
                var b = bands[i];
                output.Add(new RlpPeqBand { I = i + 1, On = true, Type = b.Type switch { EqBandType.LowShelf => "LS", EqBandType.HighShelf => "HS", _ => "PK" }, Freq = Math.Round(b.Frequency, 3), Gain = Math.Round(b.GainDb, 3), Q = Math.Round(b.Q, 4) });
            }
            else
            {
                output.Add(new RlpPeqBand { I = i + 1, On = false, Type = "PK", Freq = 1000, Gain = 0, Q = 1.41 });
            }
        }
        var peq = new RlpPeqState { Bypass = 0, Preamp = Math.Round(preampDb, 3), Bands = output };
        string peqJson = JsonSerializer.Serialize(peq, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return (peqJson, null);
    }

    public static (string? FormBody, string? Error) BuildSaveForm(EarLabSession session, RlpConnectionStatus status, string slotId, string name)
    {
        var (peqJson, error) = BuildPeq(session.PlaybackBands, session.PlaybackPreamp);
        if (peqJson == null) return (null, error);
        if (string.IsNullOrWhiteSpace(name)) return (null, "请填写预设名称。");
        name = name.Trim();
        if (name.Length > 64) name = name[..64];
        if (name.Any(c => c < 32 || c == 127)) return (null, "预设名称不能包含控制字符。");
        bool storeOnly = SupportsStoreOnly(status);
        var fields = new Dictionary<string, string>
        {
            ["action"] = storeOnly ? "store" : "save",
            ["id"] = slotId,
            ["name"] = name,
            ["peq"] = peqJson
        };
        if (storeOnly) fields["apply"] = "0";
        else fields["slotId"] = status.ActiveId;
        string body = string.Join("&", fields.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        return (body, null);
    }

    /// <summary>写入 RLP 的 16 个 EQ 槽位之一。RLP 3.6.24+ 使用 action=store（不覆盖 A–D 配置组、不校验输出设备）。</summary>
    public static async Task<string> ImportAsync(EarLabSession session, RlpConnectionStatus status, string slotId, string name, CancellationToken ct = default)
    {
        var (form, error) = BuildSaveForm(session, status, slotId, name);
        if (error != null) throw new RlpBridgeException(error);
        try
        {
            using var content = new StringContent(form!, Encoding.UTF8, "application/x-www-form-urlencoded");
            using var resp = await Http.PostAsync(BaseUrl + "/api/workbench/eqpresets", content, ct);
            string text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new RlpBridgeException(ExtractRlpError(text, (int)resp.StatusCode));
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                throw new RlpBridgeException(ExtractRlpError(text, (int)resp.StatusCode));
            return text;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (RlpBridgeException) { throw; }
        catch (Exception ex) { throw new RlpBridgeException(FriendlyError(ex)); }
    }
}

internal sealed class RlpPeqState
{
    [JsonPropertyName("bypass")] public int Bypass { get; set; }
    [JsonPropertyName("preamp")] public double Preamp { get; set; }
    [JsonPropertyName("bands")] public List<RlpPeqBand> Bands { get; set; } = new();
}
internal sealed class RlpPeqBand
{
    [JsonPropertyName("i")] public int I { get; set; }
    [JsonPropertyName("on")] public bool On { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "PK";
    [JsonPropertyName("freq")] public double Freq { get; set; }
    [JsonPropertyName("gain")] public double Gain { get; set; }
    [JsonPropertyName("q")] public double Q { get; set; }
}