using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>在相对参考的频响上寻找有带宽的起伏，再匹配调音台。阈值仅供筛选听感提示。</summary>
internal static class TonalHighlights
{
    private readonly record struct Sample(double Hz, double Bias, double L, double R, double Worst);
    private sealed record Cue(double Score, double Lo, double Hi, int Sign, double Strength, bool Local, string Heading, ListeningInsight Value);

    internal sealed record BandResult(string Title,IReadOnlyList<ListeningInsight> Items,int Directional,bool Near,bool Valid=true);

    public static (string Title, IReadOnlyList<ListeningInsight> Items) Analyze(
        IReadOnlyList<CurvePoint> avg, IReadOnlyList<CurvePoint> target,
        IReadOnlyList<CurvePoint>? left, IReadOnlyList<CurvePoint>? right)
    {
        var result=AnalyzeBands(avg,[target],left,right);
        return (result.Title,result.Items);
    }

    internal static BandResult AnalyzeBands(
        IReadOnlyList<CurvePoint> avg, IReadOnlyList<IReadOnlyList<CurvePoint>> targets,
        IReadOnlyList<CurvePoint>? left, IReadOnlyList<CurvePoint>? right)
    {
        if (!Usable(avg) || targets.Count==0 || targets.Any(t=>!Usable(t)) || left != null && !Usable(left) || right != null && !Usable(right))
            return new("频响信息不足", [new("频响","缺少可比较的频响数据","100 Hz–8 kHz")],0,false,false);

        bool pair = left != null && right != null;
        string prefix = !pair && left != null ? "左耳 · " : !pair && right != null ? "右耳 · " : "";
        // 每倍频程约 48 点。宽度和均值不受原始测点疏密影响。
        var raw = FrequencyCurve.CreateLogGrid(305,100,8000).Select(f =>
        {
            double db = FrequencyCurve.InterpolateLog(avg,f);
            // 落在参考之间时没有共同方向。落在外面时只保留每条参考都支持的幅度。
            var values = targets.Select(t=>FrequencyCurve.InterpolateLog(t,f)).ToArray();
            double low=values.Min(), high=values.Max(), reference=Math.Clamp(db,low,high);
            double l=pair ? FrequencyCurve.InterpolateLog(left!,f) : db;
            double r=pair ? FrequencyCurve.InterpolateLog(right!,f) : db;
            // 判断“接近”时恰好相反，最远的参考和偏差较大的耳朵也必须接近。
            double worst=Math.Max(Math.Max(l,r)-low,high-Math.Min(l,r));
            return new Sample(f,db-reference,l-reference,r-reference,worst);
        }).ToArray();
        var data = raw.Select((p,i) =>
        {
            var neighbours = raw.Skip(Math.Clamp(i-3,0,raw.Length-7)).Take(7).ToArray();
            double Median(Func<Sample,double> get) => neighbours.Select(get).Order().ElementAt(3);
            return new Sample(p.Hz,Median(s=>s.Bias),Median(s=>s.L),Median(s=>s.R),Median(s=>s.Worst));
        }).ToArray();
        // 阈值和排序使用平滑后的轮廓，证据则回到原曲线，在显示的边界间等对数间隔取均值。
        double BandMean(double a,double b,IReadOnlyList<CurvePoint> target) =>
            FrequencyCurve.CreateLogGrid(80, Rounded(a), Rounded(b))
                .Average(f=>FrequencyCurve.InterpolateLog(avg,f)-FrequencyCurve.InterpolateLog(target,f));
        var cues = new List<Cue>();
        // 一段连续同方向的偏差只认一个最突出位置，除非中间回落且有两个独立峰。
        for (int i=0; i<data.Length; i++)
        {
            int sign = Math.Sign(data[i].Bias);
            double height = Math.Abs(data[i].Bias);
            if (height < (pair ? 1.4 : 1.65)) continue;
            if (i>0 && sign*data[i-1].Bias >= height || i+1<data.Length && sign*data[i+1].Bias>height) continue;
            int end = i;
            while (end+1<data.Length && sign*data[end+1].Bias==height) end++;
            if (end+1<data.Length && sign*data[end+1].Bias>height) continue;
            int center = (i+end)/2;
            double shoulder = Math.Max(data.Skip(Math.Max(0,i-34)).Take(i-Math.Max(0,i-34)+1).Min(p=>sign*p.Bias),
                data.Skip(end).Take(35).Min(p=>sign*p.Bias));
            double prominence = height-shoulder;
            bool local = height>=2.35 && prominence>=1.65;
            double floor = local ? height-Math.Min(height,prominence)*.55 : Math.Max(1.0,height*.62);
            int lo=i, hi=end;
            while (lo>0 && sign*data[lo-1].Bias>=floor) lo--;
            while (hi+1<data.Length && sign*data[hi+1].Bias>=floor) hi++;
            bool edge = lo==0 || hi==data.Length-1;
            if (hi-lo < (local || edge ? 8 : 14) || height<2 && hi-lo<22) continue;
            if (lo>0 && hi<data.Length-1 && !local && data[lo..(hi+1)].Any(p=>sign*p.Bias>height+.1)) continue;

            // 位置可回到未做中值滤波的数据，但不能由单点毛刺决定。
            int marker = Enumerable.Range(i,end-i+1).OrderByDescending(j=>
                Math.Abs(raw[j].Bias-data[j].Bias)<1.25 ? sign*raw[j].Bias : 0).ThenBy(j=>Math.Abs(j-center)).First();
            if (Math.Min(data[marker].L*sign,data[marker].R*sign)<.42*height) continue;
            // 最低频端可能刚好落在第一个推子的边缘，按带内稳定部分匹配。
            var match = Match(data[marker].Hz,data[lo].Hz,data[hi].Hz);
            if (match == null && edge)
            {
                marker=(lo+hi)/2;
                match=Match(data[marker].Hz,data[lo].Hz,data[hi].Hz);
            }
            if (match == null) continue;
            double start = Math.Max(match.Lo,data[lo].Hz), stop = Math.Min(match.Hi,data[hi].Hz);
            var band = data.Where(p=>p.Hz>=start && p.Hz<=stop).ToArray();
            if (band.Length<6 || avg.Count(p=>p.Frequency>=start && p.Frequency<=stop)<3) continue;
            if (band.Count(p=>Math.Min(sign*p.L,sign*p.R)>=Math.Abs(p.Bias)*.4)<.8*band.Length) continue;
            double mean = band.Average(p=>p.Bias);
            if (Math.Abs(mean)<(height<2 ? 1.25 : 1.55)) continue;
            double mismatch = band.Average(p=>Math.Abs(p.L-p.R));
            double score = (.55*height+.45*Math.Abs(mean))*Math.Min(1,Math.Sqrt((hi-lo)/16.0))/(1+.08*mismatch);
            if (local) score += 1.5;
            string text = (sign>0 ? "高于参考" : "低于参考") + " · " + TonalSlider.Describe(match.Slider.Id,sign>0).Text;
            var means = targets.Select(t=>BandMean(start,stop,t)).ToArray();
            if (means.Any(d=>sign*d<(height<2 ? 1.2 : 1.5)) || targets.Count==1 && Math.Abs(means[0]-mean)>1) continue;
            // 标记落在证据区间内的实测点，排除平滑掩盖的反向毛刺。
            var support=raw[Math.Max(0,marker-3)..Math.Min(raw.Length,marker+4)];
            double? point = height<2.35 ? null : avg
                .Where(p=>p.Frequency>=Math.Max(start,Rounded(start)) && p.Frequency<=Math.Min(stop,Rounded(stop)) &&
                    Math.Abs(Math.Log2(p.Frequency/data[marker].Hz))<=.07 &&
                    targets.All(t=>
                    {
                        double d=sign*(p.ValueDb-FrequencyCurve.InterpolateLog(t,p.Frequency));
                        if (d<.65*height) return false;
                        // 各参考幅度可不同，标记附近各自都要有持续支持。
                        return support.Count(s=>
                            sign*(FrequencyCurve.InterpolateLog(avg,s.Hz)-FrequencyCurve.InterpolateLog(t,s.Hz))>=.55*d)>=4;
                    }))
                .MinBy(p=>Math.Abs(Math.Log2(p.Frequency/data[marker].Hz)))?.Frequency;
            var insight = new ListeningInsight(match.Label,text,Range(start,stop),match.Icon)
            {
                DeltaDb=means[0], MarkerHz=point, SliderId=match.Slider.Id, LowHz=Rounded(start), HighHz=Rounded(stop)
            };
            cues.Add(new(score,data[lo].Hz,data[hi].Hz,sign,Math.Abs(mean),local,Heading(data[marker].Hz,sign),insight));
        }

        var ordered = cues.OrderByDescending(c=>c.Score).ToList();
        var selected = new List<Cue>();
        void Add(Cue? next)
        {
            if (next == null || selected.Count>=4) return;
            // 多段同向的轻微偏差只展示最有依据的一段。
            if (next.Strength<1.5 && selected.Any(c=>c.Sign==next.Sign && c.Strength<1.5)) return;
            if (selected.Any(c=>c.Value.SliderId==next.Value.SliderId || c.Value.Label==next.Value.Label || c.Value.Text==next.Value.Text ||
                ToneSliderLibrary.Find(c.Value.SliderId!)?.Instrument==ToneSliderLibrary.Find(next.Value.SliderId!)?.Instrument &&
                    c.Sign==next.Sign ||
                c.Sign==next.Sign && (Math.Max(c.Lo,next.Lo)<=Math.Min(c.Hi,next.Hi)*1.08 ||
                    c.Heading==next.Heading && c.Value.Icon==next.Value.Icon))) return;
            selected.Add(next);
        }
        Add(ordered.FirstOrDefault());
        // 同一方向的多个强峰不能挤掉有证据的谷，反之亦然。
        if (selected.Count>0)
            Add(ordered.FirstOrDefault(c=>c.Sign!=selected[0].Sign && c.Local));
        foreach (var cue in ordered) Add(cue);

        var items = selected.Select(c=>c.Value).ToList();
        var used = items.Select(item=>ToneSliderLibrary.Find(item.SliderId!)!.Instrument).ToHashSet();
        var gaps = new[] { (100,200),(200,500),(500,2000),(2000,5000),(5000,8000) }
            .Select(b=>(b.Item1,b.Item2,Points:data.Where(p=>p.Hz>=b.Item1 && p.Hz<=b.Item2).ToArray()))
            .Select(b=>(b.Item1,b.Item2,b.Points,Gap:b.Points.Average(p=>p.L-p.R)))
            .Where(b=>Math.Abs(b.Gap)>=(b.Item1>=5000 ? 3 : 2) &&
                b.Points.Count(p=>(p.L-p.R)*Math.Sign(b.Gap)>1)>=.65*b.Points.Length)
            .OrderByDescending(b=>Math.Abs(b.Gap)).ToList();
        if (pair && gaps.Count>0 && items.Count<4)
        {
            var b = gaps[0];
            string side = b.Gap>0 ? "左" : "右";
            items.Add(new("左右差异",$"{side}侧该频段均值更高",Range(b.Item1,b.Item2),"balance")
                { Reading=$"{side}高{Math.Abs(b.Gap):0.0} dB" });
        }
        // 只有少量明显起伏时，补充最稳定的另一段。绝对偏差和两耳各自的
        // 偏差都要小，避免用正负抵消制造“均衡”。中性范围不在图上伪造峰谷。
        var occupied=selected.Select(c=>(c.Lo,c.Hi)).ToList();
        occupied.AddRange(gaps.Select(g=>((double)g.Item1,(double)g.Item2)));
        while (items.Count<2)
        {
            var candidate = TonalSlider.Library
                .Where(m=>m.Slider.GroupLinkWeight>0 && !used.Contains(m.Slider.Instrument)
                    && !items.Any(item=>item.Label==m.Label)
                    && !occupied.Any(r=>r.Lo<m.Hi*1.15 && r.Hi>m.Lo/1.15))
                .Select(m=>(Tone:m, Band:data.Where(p=>p.Hz>=m.Lo && p.Hz<=m.Hi).ToArray()))
                .Where(m=>m.Band.Length>=12 && m.Band.All(p=>p.Worst<=1.5))
                .Select(m=>(m.Tone, Error:Math.Sqrt(m.Band.Average(p=>p.Worst*p.Worst))))
                .Where(m=>m.Error<=.85)
                .Select(m=>(m.Tone,m.Error,Means:targets.Select(t=>BandMean(m.Tone.Lo,m.Tone.Hi,t)).ToArray()))
                .Where(m=>m.Means.All(d=>Math.Abs(d)<=.85))
                .OrderBy(m=>m.Error-.18*Math.Log2(m.Tone.Hi/m.Tone.Lo)).FirstOrDefault();
            var tone=candidate.Tone;
            if (tone==null) break;
            items.Add(new(tone.Label, $"{tone.Label}所在频段接近参考",Range(tone.Lo,tone.Hi),tone.Icon)
                { SliderId=tone.Slider.Id, DeltaDb=candidate.Means[0], LowHz=Rounded(tone.Lo), HighHz=Rounded(tone.Hi) });
            used.Add(tone.Slider.Instrument);
            occupied.Add((tone.Lo,tone.Hi));
        }
        double rms = Math.Sqrt(data.Average(p=>p.Worst*p.Worst));
        bool near=rms<1.5 && data.All(p=>p.Worst<2);
        string title = selected.Count>0 ? string.Join(" · ",selected.Select(c=>c.Heading).Distinct().Take(2))
            : gaps.Count>0 ? "左右频响有差别" : near ? "整体接近参考" : "频响有局部起伏";
        if (items.Count==0)
            items.Add(new("整体","未筛出一致的频段偏差","100 Hz–8 kHz"));
        return new(prefix+title,items,selected.Count,near);
    }

    private static TonalSlider? Match(double hz,double lo,double hi)
    {
        // 同频推子优先匹配实际影响宽度，再比较中心距离。范围标签与推子影响带均须覆盖标注点。
        return TonalSlider.Library.Where(m=>hz>=m.Lo && hz<=m.Hi && Math.Log2(Math.Min(m.Hi,hi)/Math.Max(m.Lo,lo))>=.11)
            .MaxBy(m=>
            {
                double d = Math.Log2(hz/m.Slider.CenterHz)/m.Slider.WidthOctaves;
                double overlap = Math.Log2(Math.Min(m.Hi,hi)/Math.Max(m.Lo,lo))/Math.Log2(Math.Max(m.Hi,hi)/Math.Min(m.Lo,lo));
                return Math.Exp(-.5*d*d) + .7*overlap + (m.Slider.Group=="人声" ? .14 : 0) - (m.Slider.Id is "eguitar_hum" or "piano_pedal" ? .6 : 0);
            });
    }

    private static string Heading(double hz,int sign)
    {
        string band = hz switch { <200=>"低频", <500=>"中低频", <2000=>"中频", <5000=>"中高频", _=>"高频" };
        return band+(sign>0 ? "高于参考" : "低于参考");
    }

    private static bool Usable(IReadOnlyList<CurvePoint>? curve) =>
        ReportMeasurement.Continuous(curve) && curve is { Count: >= 2 } && curve.All(p=>p!=null && double.IsFinite(p.Frequency) && p.Frequency>0 &&
            double.IsFinite(p.ValueDb) && Math.Abs(p.ValueDb)<200) &&
        curve[0].Frequency <= 100.001 && curve[^1].Frequency >= 7999.99 &&
        !curve.Skip(1).Where((p,i)=>p.Frequency <= curve[i].Frequency).Any();

    private static double Rounded(double f) => f<1000 ? Math.Round(f) : 10*Math.Round(f/10);

    private static string Range(double lo,double hi) => lo >= 1000
        ? FormattableString.Invariant($"{lo/1000:0.##}–{hi/1000:0.##} kHz")
        : hi > 1000 ? FormattableString.Invariant($"{lo:0} Hz–{hi/1000:0.##} kHz")
        : FormattableString.Invariant($"{lo:0}–{hi:0} Hz");
}
