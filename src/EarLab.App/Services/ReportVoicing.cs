using EarLab.Dsp;

namespace EarLab.App.Services;

internal static class ReportVoicing
{
    internal static (string Title, IReadOnlyList<ListeningInsight> Items, string Music) Analyze(
        List<CurvePoint> avg, List<CurvePoint>? left, List<CurvePoint>? right, List<ReportComparison.Candidate> ranked)
    {
        var targets=ranked.Where(c=>ReportComparison.IsClose(c.Error,ranked[0].Error))
            .Select(c=>(IReadOnlyList<CurvePoint>)c.Curve).ToArray();
        var result=TonalHighlights.AnalyzeBands(avg,targets,left,right);
        var items=result.Items;
        if (result.Directional==0)
        {
            if (!result.Valid) return (result.Title,items,"频响信息不足，暂不推荐曲目");
            if (items.Any(i=>i.Icon=="balance")) return (result.Title,items,"先用单声道人声核对左右响度");
            if (result.Near) return (result.Title,items,"可用熟悉的人声和钢琴合奏对比音色");
            return (targets.Length>1 ? "未见一致的声底特征" : "未见稳定的声底特征",items,"暂不按曲风推荐，先试听熟悉的曲目");
        }

        // 有方向的项目排在左右差异和近似中性项之前。标题与建议只采用这些项目。
        var rows=items.ToArray();
        var headings=new List<string>();
        string music="";
        for (int i=0;i<result.Directional;i++)
        {
            var row=rows[i];
            var voice=TonalSlider.Describe(row.SliderId!,row.DeltaDb>0);
            rows[i]=row with { Text=voice.Text };
            if (i==0) music=voice.Music;
            if (!headings.Contains(voice.Heading)) headings.Add(voice.Heading);
        }
        string prefix=left!=null && right==null ? "左耳 · " : right!=null && left==null ? "右耳 · " : "";
        string title=string.Join(" · ",headings.Take(prefix.Length==0 ? 2 : 1));
        return (prefix+title,rows,music);
    }
}
