using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Net;
using System.Text;

namespace EarLab.App.Services;

internal static class ReportDetails
{
    private const string Method="同一段实测先与各条参考分别对齐，再计算差值。正值表示实测较高，负值表示较低。数值只描述调音，不能据此给解析力、失真或混响打分。";
    private const string Rule="相近参考的形状差相距首位不超过 0.2 dB。主结论取这些曲线共同支持的特征，图示偏差以第一条为准。分歧栏中小于 1 dB 的偏差记为接近。以上界限为 RLA 的展示规则。";
    private static string Error(double? db) => db.HasValue ? $"{db:0.00}" : "—";
    private static IEnumerable<ReferenceBand> Rows(ReportEvidence e) =>
        e.Bands.Concat(e.Shared).Concat(e.Contrasts.Where(c=>c.Label!=null));

    internal static FlowDocument Document(HeadphoneInspectionSummary s)
    {
        var doc=new FlowDocument { PagePadding=new Thickness(12), FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=14 };
        var accent=new SolidColorBrush(Color.FromRgb(98,246,220));
        var secondary=new SolidColorBrush(Color.FromRgb(177,197,219));
        var head=new SolidColorBrush(Color.FromRgb(30,55,75));
        var stripe=new SolidColorBrush(Color.FromRgb(20,39,60));
        void Line(string value,bool section=false)
        {
            doc.Blocks.Add(new Paragraph(new Run(value)){
                Foreground=section ? accent : secondary,FontSize=section ? 18 : 14,
                FontWeight=section ? FontWeights.SemiBold : FontWeights.Normal, LineHeight=section ? 29 : 23,
                Margin=new Thickness(3,section ? 14 : 4,3,5)});
        }

        void TableBlock(double[] widths, IEnumerable<string[]> content)
        {
            var table=new Table { CellSpacing=0,Margin=new Thickness(0,7,0,8),FontSize=13 };
            foreach(double width in widths)
                table.Columns.Add(new TableColumn { Width=new GridLength(width,GridUnitType.Star) });
            var group=new TableRowGroup();
            table.RowGroups.Add(group);
            foreach(var cells in content)
            {
                int n=group.Rows.Count;
                var row=new TableRow { Background=n==0 ? head : n%2==0 ? stripe : Brushes.Transparent };
                group.Rows.Add(row);
                for(int i=0;i<cells.Length;i++)
                {
                    var para=new Paragraph(new Run(cells[i])) { Margin=new Thickness(0), LineHeight=20,
                        TextAlignment=i==0 ? TextAlignment.Left : TextAlignment.Right };
                    row.Cells.Add(new TableCell(para){Padding=new Thickness(6,7,6,7),
                        Foreground=n==0 ? accent : Brushes.White,FontWeight=n==0 ? FontWeights.SemiBold : FontWeights.Normal});
                }
            }
            doc.Blocks.Add(table);
        }

        Line(s.Model+"   /   "+s.ChannelLabel,true);
        if (!s.HasAny) { Line(s.TargetName); return doc; }
        Line(s.RigMethod);
        Line(s.Conditions+"    ·    "+s.Coverage);
        if (s.Evidence is { } e)
        {
            Line("频段对照   /   dB",true);
            Line("原机列以 1 kHz 为零。右侧以各条参考为零，正值表示实测较高，负值表示较低。");
            int count=Math.Min(2,e.Ranking.Count);
            List<string[]> rows=[["频段","原机",..e.Ranking.Take(count).Select(m=>m.Name)]];
            rows.AddRange(Rows(e).Select(b=>new []{(b.Label==null ? "" : b.Label+" ")+b.Range, b.RelativeTo1k.ToString("+0.0;-0.0;0.0")}
                .Concat(b.Differences.Take(count).Select(v=>v.ToString("+0.0;-0.0;0.0"))).ToArray()));
            TableBlock(count==1 ? [2,1,2] : [2,1,2,2],rows);
            Line("参考曲线排名   /   形状差越小，曲线越接近",true);
            Line("全段为 100 Hz–8 kHz。其余各列分别更改频率上限、对齐方式或仅取单耳，单位为 dB。");
            rows=[["名称","全段","至6 kHz","1k 对齐","左耳","右耳"]];
            rows.AddRange(e.Ranking.Select(m=>new[]{m.Name,Error(m.ErrorDb),Error(m.ShortDb),
                Error(m.AnchorDb),Error(m.LeftDb),Error(m.RightDb)}));
            TableBlock([3.4,1,1.3,1.3,1,1],rows);
            Line(s.Sensitivity);
            Line("解读依据",true);
            Line(s.Method);
            Line(Rule);
        }
        else {Line(s.TargetName); Line(s.Method);}
        if(s.ChannelDiffAllDb is double pair)
        {
            Line($"左右形状差   {pair:0.00} dB",true);
            Line("在 100 Hz–8 kHz 分别扣除两耳平均电平后比较左右形状，绝对音量差不计入。");
        }
        if(s.Timing is { } t) {Line("过剩群延迟",true);Line(t.Summary);Line(t.Detail);}
        Line("测量范围",true);
        Line(s.Limits);
        Line(s.Scope);
        return doc;
    }

    internal static string Html(HeadphoneInspectionSummary s)
    {
        if (!s.HasAny) return "";
        static string H(string str) => WebUtility.HtmlEncode(str);
        var html=new StringBuilder("""
            <details style="max-width:900px;margin:auto;background:#101c2d;color:#dce7f4;font:16px/1.65 'Microsoft YaHei',sans-serif">
            <summary style="padding:18px 5%;color:#62f6dc;cursor:pointer;font-weight:bold">专业详情 · 测量与对照数据</summary>
            <div style="padding:0 5% 32px;overflow-wrap:anywhere">
            """);
        void P(string value) => html.Append("<p>").Append(H(value)).Append("</p>");
        void Row(bool heading,params string[] cells)
        {
            html.Append("<tr>");
            foreach(string value in cells)
                html.Append(heading ? "<th" : "<td").Append(" style=\"text-align:left;padding:9px 12px;border-bottom:1px solid #26384c;white-space:nowrap\">")
                    .Append(H(value)).Append(heading ? "</th>" : "</td>");
            html.Append("</tr>");
        }
        const string open="<div style=\"overflow-x:auto\"><table style=\"border-collapse:collapse;width:100%;font-size:14px\">";
        const string close="</table></div>";
        P(s.RigMethod);
        P($"{s.Conditions} · {s.ChannelLabel} · {s.Coverage}");
        P(s.Method);
        if (s.Evidence is { } e)
        {
            P(Method);
            html.Append("<h3>同一实测，换参考后的差异</h3>").Append(open);
            Row(true,["频段","原机相对 1 kHz",..e.Ranking.Select(x=>x.Name)]);
            foreach (var b in Rows(e))
                Row(false,[(b.Label==null ? "" : b.Label+" ")+b.Range,ReportEvidence.Signed(b.RelativeTo1k),..b.Differences.Select(ReportEvidence.Signed)]);
            html.Append(close).Append("<h3>参考曲线排名 · 形状差 / dB</h3>").Append(open);
            Row(true,"名称","100 Hz–8 kHz","截止至 6 kHz","1 kHz 对齐","左耳","右耳");
            foreach(var m in e.Ranking)
                Row(false,m.Name,Error(m.ErrorDb),Error(m.ShortDb),Error(m.AnchorDb),Error(m.LeftDb),Error(m.RightDb));
            html.Append(close);
            P(Rule);
            P(s.Sensitivity);
        }
        else P(s.TargetName);
        if (s.ChannelDiffAllDb.HasValue)
            P("左右形状差在 100 Hz–8 kHz 分别扣除左右平均电平后计算，反映两侧调音的接近程度。");
        if (s.Timing is { } t)
        {
            html.Append("<h3>过剩群延迟</h3>");
            P(t.Summary);
            P(t.Detail);
        }
        P(s.Limits);
        P(s.Scope);
        return html.Append("</div></details>").ToString();
    }
}
