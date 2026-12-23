using System.Text.Json.Serialization;

namespace EarLab.Dsp;

// 未知为旧工程的缺省值。描述用户申报的物理夹具，不从 USB 名称、声道数或校准文件名猜测。
public enum RigKind { Unknown, Iec711, GrasRa0045, Bk5128, Custom }

public sealed record RigProfile
{
    public RigKind Kind { get; init; }
    public string Manufacturer { get; init; } = "";
    public string Model { get; init; } = "";
    public string Pinna { get; init; } = "";

    public static string TypeLabel(RigKind kind) => kind switch
    {
        RigKind.Iec711 => "IEC 60318-4（711 类）",
        RigKind.GrasRa0045 => "GRAS RA0045（711 类）",
        RigKind.Bk5128 => "B&K 5128（Type 4.3）",
        RigKind.Custom => "自定义人工耳",
        _ => "人工耳未标注"
    };

    [JsonIgnore] public string Label => TypeLabel(Kind);
    [JsonIgnore] public string Description => string.Join(" · ",new[] { Label, Manufacturer, Model,
        string.IsNullOrWhiteSpace(Pinna) ? "" : "耳廓 "+Pinna }.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct());
}
