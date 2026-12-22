using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>在相对参考的频响上寻找有带宽的起伏，再匹配调音台。阈值仅供筛选听感提示。</summary>
internal static class TonalHighlights
{
    private readonly record struct Sample(double Hz, double Db, double Bias, double L, double R);
    private sealed record Cue(double Score, double Lo, double Hi, int Sign, bool Local, string Heading, ListeningInsight Value);

    public static (string Title, IReadOnlyList<ListeningInsight> Items) Analyze(
        IReadOnlyList<CurvePoint> avg, IReadOnlyList<CurvePoint> target,
        IReadOnlyList<CurvePoint>? left, IReadOnlyList<CurvePoint>? right)
    {
        if (!Usable(avg) || !Usable(target) || left != null && !Usable(left) || right != null && !Usable(right))
            return ("频响信息不足", [new("频响","缺少可比较的频响数据","30 Hz–8 kHz")]);

        bool pair = left != null && right != null;
        string prefix = !pair && left != null ? "左耳 · " : !pair && right != null ? "右耳 · " : "";
        // 每倍频程约 48 点。宽度和均值不受原始测点疏密影响。
        var raw = FrequencyCurve.CreateLogGrid(389,30,8000).Select(f =>
        {
            double db = FrequencyCurve.InterpolateLog(avg,f);
            double reference = FrequencyCurve.InterpolateLog(target,f);
            return new Sample(f,db,db-reference,
                pair ? FrequencyCurve.InterpolateLog(left!,f)-reference : db-reference,
                pair ? FrequencyCurve.InterpolateLog(right!,f)-reference : db-reference);
        }).ToArray();
        var data = raw.Select((p,i) =>
        {
            var neighbours = raw.Skip(Math.Clamp(i-3,0,raw.Length-7)).Take(7).ToArray();
            double Median(Func<Sample,double> get) => neighbours.Select(get).Order().ElementAt(3);
            return new Sample(p.Hz,Median(s=>s.Db),Median(s=>s.Bias),Median(s=>s.L),Median(s=>s.R));
        }).ToArray();
        // 阈值和排序使用平滑后的轮廓，证据则回到原曲线，在显示的边界间等对数间隔取均值。
        double BandMean(double a,double b) =>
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
            string text = sign>0 ? match.Up : match.Down;
            if (match.Slider.Id=="pipe_organ_sub" && sign<0 && band.Average(p=>p.Db)>=3)
                text = "管风琴低音仍有分量，深沉感稍收";
            double actual = BandMean(start,stop);
            if (sign*actual<=0 || Math.Abs(actual-mean)>1) continue;
            var insight = new ListeningInsight(match.Label,text,Range(start,stop),match.Icon)
            {
                DeltaDb=actual, MarkerHz=height>=2.35 ? data[marker].Hz : null, SliderId=match.Slider.Id
            };
            cues.Add(new(score,data[lo].Hz,data[hi].Hz,sign,local,Heading(data[marker].Hz,sign),insight));
        }

        var ordered = cues.OrderByDescending(c=>c.Score).ToList();
        var selected = new List<Cue>();
        void Add(Cue? next)
        {
            if (next == null || selected.Count>=4) return;
            // 多段同向的轻微偏差只展示最有依据的一段。
            if (Math.Abs(next.Value.DeltaDb!.Value)<1.5 && selected.Any(c=>c.Sign==next.Sign &&
                Math.Abs(c.Value.DeltaDb!.Value)<1.5)) return;
            if (selected.Any(c=>c.Value.SliderId==next.Value.SliderId || c.Value.Label==next.Value.Label ||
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
        // 相同峰谷只占一行。第二件乐器必须和主推子在本段同时有足够覆盖。
        var used = items.Select(item=>ToneSliderLibrary.Find(item.SliderId!)!.Instrument).ToHashSet();
        for (int i=0; i<selected.Count; i++)
        {
            var cue=selected[i];
            var source=TonalSlider.Library.First(s=>s.Slider.Id==cue.Value.SliderId);
            double a=Math.Max(source.Lo,cue.Lo), b=Math.Min(source.Hi,cue.Hi);
            bool Shared(string id)
            {
                var other=TonalSlider.Library.FirstOrDefault(s=>s.Slider.Id==id);
                if (other==null || used.Contains(other.Slider.Instrument) ||
                    Math.Log2(Math.Min(b,other.Hi)/Math.Max(a,other.Lo))<.6*Math.Log2(b/a)) return false;
                used.Add(other.Slider.Instrument);
                return true;
            }
            bool up=cue.Sign>0;
            string text=source.Slider.Id switch
            {
                "vocal_sibilance" when Shared("brass_rasp") => up ? "「丝、嘶」声和铜管泛音更突出" : "「丝、嘶」声和铜管泛音较柔和",
                "male_tenor" when Shared("brass_warmth") => up ? "男高音与圆号的底色更厚" : "男高音与圆号的底色偏薄",
                "male_tenor" when Shared("viola_fundamental") => up ? "嗓音稍厚，中提琴也更饱满" : "嗓音稍薄，中提琴也偏轻",
                "brass_warmth" when Shared("male_tenor") => up ? "圆号与男高音的底色更厚" : "圆号与男高音的底色偏薄",
                "male_bass" when Shared("cello_fundamental") => up ? "男低音和大提琴更厚实" : "男低音和大提琴的厚度偏轻",
                "female_air" when Shared("piano_presence") => up ? "女声泛音和钢琴触键更鲜明" : "女声泛音和钢琴触键偏柔",
                "kick_thump" when Shared("bass_bottom") => up ? "底鼓和贝斯的低音更重" : "底鼓和贝斯的低音较轻",
                "bass_bottom" when Shared("kick_thump") => up ? "贝斯和底鼓的低音更重" : "贝斯和底鼓的低音较轻",
                _ => cue.Value.Text
            };
            items[i]=cue.Value with { Text=text };
        }
        var gaps = new[] { (30,120),(120,500),(500,2000),(2000,5000),(5000,8000) }
            .Select(b=>(b.Item1,b.Item2,Points:data.Where(p=>p.Hz>=b.Item1 && p.Hz<=b.Item2).ToArray()))
            .Select(b=>(b.Item1,b.Item2,b.Points,Gap:b.Points.Average(p=>p.L-p.R)))
            .Where(b=>Math.Abs(b.Gap)>=(b.Item1>=5000 ? 3 : 2) &&
                b.Points.Count(p=>(p.L-p.R)*Math.Sign(b.Gap)>1)>=.65*b.Points.Length)
            .OrderByDescending(b=>Math.Abs(b.Gap)).ToList();
        if (pair && gaps.Count>0 && items.Count<4)
        {
            var b = gaps[0];
            string side = b.Gap>0 ? "左" : "右";
            items.Add(new("左右差异",$"{side}耳在这一段更突出",Range(b.Item1,b.Item2),"balance")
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
                .Where(m=>m.Band.Length>=12 && m.Band.All(p=>Math.Max(Math.Abs(p.L),Math.Abs(p.R))<=1.5))
                .Select(m=>(m.Tone, Mean:BandMean(m.Tone.Lo,m.Tone.Hi),
                    Error:Math.Sqrt(m.Band.Average(p=>(p.L*p.L+p.R*p.R)*.5))))
                .Where(m=>m.Error<=.85 && Math.Abs(m.Mean)<=.85)
                .OrderBy(m=>m.Error-.18*Math.Log2(m.Tone.Hi/m.Tone.Lo)).FirstOrDefault();
            var tone=candidate.Tone;
            if (tone==null) break;
            items.Add(new(tone.Label, $"{tone.Label}所在频段接近参考",Range(tone.Lo,tone.Hi),tone.Icon)
                { SliderId=tone.Slider.Id, DeltaDb=candidate.Mean });
            used.Add(tone.Slider.Instrument);
            occupied.Add((tone.Lo,tone.Hi));
        }
        double rms = Math.Sqrt(data.Average(p=>p.Bias*p.Bias));
        string title = selected.Count>0 ? string.Join(" · ",selected.Select(c=>c.Heading).Distinct().Take(2))
            : gaps.Count>0 ? "左右音色有差别" : rms<1.5 ? "整体接近参考" : "频响有局部起伏";
        if (items.Count==0)
            items.Add(new("整体","起伏不够一致，难判断整体倾向","30 Hz–8 kHz") { Reading=$"均方根差 {rms:0.0} dB" });
        return (prefix+title,items);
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

    private static string Heading(double hz,int sign) => (hz,sign>0) switch
    {
        (<60,true)=>"深低音突出", (<60,false)=>"深低音稍收",
        (<200,true)=>"低频饱满", (<200,false)=>"低频偏轻",
        (<500,true)=>"中低频偏厚", (<500,false)=>"中低频偏薄",
        (<2000,true)=>"中频突出", (<2000,false)=>"中频稍退",
        (<5000,true)=>"中高频鲜明", (<5000,false)=>"中高频柔和",
        (_,true)=>"高频明亮", _=>"高频柔和"
    };

    private static bool Usable(IReadOnlyList<CurvePoint>? curve) =>
        curve is { Count: >= 2 } && curve.All(p=>p!=null && double.IsFinite(p.Frequency) && p.Frequency>0 &&
            double.IsFinite(p.ValueDb) && Math.Abs(p.ValueDb)<200) &&
        curve[0].Frequency <= 30.001 && curve[^1].Frequency >= 7999.99 &&
        !curve.Skip(1).Where((p,i)=>p.Frequency <= curve[i].Frequency).Any();

    private static double Rounded(double f) => f<1000 ? Math.Round(f) : 10*Math.Round(f/10);

    private static string Range(double lo,double hi) => lo >= 1000
        ? FormattableString.Invariant($"{lo/1000:0.##}–{hi/1000:0.##} kHz")
        : hi > 1000 ? FormattableString.Invariant($"{lo:0} Hz–{hi/1000:0.##} kHz")
        : FormattableString.Invariant($"{lo:0}–{hi:0} Hz");
}
