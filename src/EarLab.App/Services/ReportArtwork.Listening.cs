using System.Windows;
using System.Windows.Media;

namespace EarLab.App.Services;

internal sealed partial class ReportArtwork
{
    private static string IconPath(string key) => key switch
    {
        "vocal" => "M12,10 A6,6 0 0 1 24,10 V19 A6,6 0 0 1 12,19 Z M6,16 V19 A12,12 0 0 0 30,19 V16 M18,31 V37 M11,37 H25",
        "piano" => "M2,6 H36 V34 H2 Z M13,6 V34 M25,6 V34 M10,7 V20 H15 V7 M22,7 V20 H27 V7",
        "drum" => "M3,17 C3,10 35,10 35,17 C35,24 3,24 3,17 V31 C3,38 35,38 35,31 V17 M8,20 L13,34 L19,23 L25,34 L30,20 M18,15 L32,3",
        "bass" => "M7,2 H31 Q34,2 34,5 V34 Q34,37 31,37 H7 Q4,37 4,34 V5 Q4,2 7,2 Z M16,10 A3,3 0 1 0 22,10 A3,3 0 1 0 16,10 M10,24 A9,9 0 1 0 28,24 A9,9 0 1 0 10,24 M17,24 A2,2 0 1 0 21,24 A2,2 0 1 0 17,24",
        "string" => "M22,10 Q17,5 13,10 Q11,13 12,17 Q13,20 8,20 C-3,23 10,43 18,35 Q21,33 21,29 Q20,25 24,26 Q34,25 28,16 Z M17,21 L34,4 M30,4 L35,9 M8,25 L14,31 M15,19 A3,3 0 1 0 19,23 A3,3 0 1 0 15,19",
        "wind" => "M2,13 H25 A5,5 0 1 0 20,8 M2,20 H31 A5,5 0 1 1 26,25 M5,27 H15 A5,5 0 1 1 10,32",
        "guitar" => "M23,12 C17,7 12,12 12,16 Q12,19 8,20 C-3,22 6,41 16,35 Q20,33 20,28 Q20,25 24,25 C29,25 32,19 27,16 Z M21,16 L32,4 L35,7 L24,19 M14,19 A4,4 0 1 0 20,25 A4,4 0 1 0 14,19 M7,25 L14,32 M31,3 L36,8",
        "treble" => "M3,27 H8 L11,14 L15,34 L20,4 L24,31 L28,12 L31,27 H36",
        "balance" => "M19,4 V35 M12,35 H26 M3,10 H35 M9,10 L2,24 A7,6 0 0 0 16,24 Z M29,10 L22,24 A7,6 0 0 0 36,24 Z M2,24 H16 M22,24 H36",
        _ => "M2,21 H7 L11,13 L15,32 L20,5 L25,35 L29,15 L33,21 H37"
    };

    private const int RowHeight = 67;

    private static int ListeningHeight(IReadOnlyList<ListeningInsight> rows) => rows.Count * RowHeight;

    private static int FeatureHeight(HeadphoneInspectionSummary s)
    {
        int content=s.TargetCurve==null ? s.Bands.Count*RowHeight : ListeningHeight(s.Highlights);
        return content==0 ? 0 : 78+content;
    }

    private void DrawFeatures(HeadphoneInspectionSummary s,int y)
    {
        if (FeatureHeight(s)==0) return;
        Rule(48,y,852,y);
        if (s.TargetCurve==null)
        {
            Text("频段分布",48,y+15,30,White,true);
            Text("实测均值   /   相对 1 kHz",852,y+25,20,Muted,false,530,true);
            dc.PushTransform(new TranslateTransform(0,y+76));
            for(int i=0;i<s.Bands.Count;i++) BandRow(i,s.Bands[i]);
            dc.Pop();
            return;
        }
        Text("听感取向",48,y+15,30,White,true);
        Text("由频响推断    /    偏差相对图示参考",852,y+25,19,Muted,false,530,true);
        DrawListening(s.Highlights,y+74);
    }

    private void DrawListening(IReadOnlyList<ListeningInsight> rows,int y)
    {
        // 每组共用列宽。长标签和频段读数按内容预留空间，正文始终单行。
        int labelWidth=rows.Any(r=>r.Label.Length>=4) ? 98 : 78;
        int body=105+labelWidth+22;
        int evidenceWidth=rows.Any(r=>r.Evidence.Length>12) ? 165 : 126;
        const int evidenceRight=718;
        var pen=new Pen(Ink(Mint),2.5){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        foreach(var row in rows)
        {
            dc.PushTransform(new TranslateTransform(48,y+5));
            dc.DrawGeometry(null,pen,Geometry.Parse(IconPath(row.Icon)));
            dc.Pop();
            Text(row.Label,105,y+5,26,White,true,labelWidth);
            Text(row.Text,body,y+7,24,"#DCE7F4",false,evidenceRight-evidenceWidth-14-body);
            Text(row.Evidence,evidenceRight,y+10,19,Muted,false,evidenceWidth,true);
            Text(row.ValueLabel,852,y+6,24,Mint,true,121,true);
            y+=RowHeight;
        }
    }
}
