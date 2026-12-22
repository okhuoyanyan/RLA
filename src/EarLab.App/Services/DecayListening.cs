using EarLab.Dsp;

namespace EarLab.App.Services;

/// <summary>把归一化衰减读数转为试听线索。频响突出与时域余振均须由调用方另行验证。</summary>
internal static class DecayListening
{
    private sealed record Band(double Low, double High, string Label, string Icon,
        string Resonant);

    private static readonly Band[] Bass =
    [
        new(60, 105, "底鼓", "drum", "底鼓收尾可能拖长，留意下一拍"),
        new(105, 180, "贝斯", "bass", "贝斯连弹时，前后两音可能叠在一起"),
        new(180, 300, "低弦", "string", "低音弦乐换音时可能带着上一音")
    ];

    private static readonly Band[] High =
    [
        new(200, 850, "钢琴", "piano", "钢琴中音连奏可能多一层余音"),
        new(850, 2000, "人声", "vocal", "人声元音收尾可能带一点余音"),
        new(2000, 5000, "弦乐", "string", "小提琴换弓时可能留下偏亮的余音"),
        new(5000, 10000, "镲片", "treble", "镲片敲击后可能多一缕金属余音")
    ];

    private sealed record Trace(Band Band, string Region, double Early, double Middle, double Late,
        double Rebound, double TailMax, bool HasAttack)
    {
        // 门槛仅筛选试听线索。检查判读时刻以后的回升，避免把短暂的谷底当成已经消退。
        public bool Faded => Middle <= -25 && Late <= -29 && TailMax <= -27 && Rebound <= 5;
        public bool Lingering => Early >= -27 && Middle >= -27 && Late >= -27;
    }

    private sealed record Profile(double Time,double Range,List<Trace> Traces,Trace? Resonance,Trace? Bright)
    {
        public string Db(double value) => value <= -Range+.01 ? $"≤−{Range:0}" :
            value > -.5 ? "0" : $"−{-value:0}";
    }

    private static Profile? Measure(DecayGrid? grid,bool bass,double? resonantHz,double? treblePeakHz)
    {
        if (grid is null || grid.Method?.Contains("M2", StringComparison.OrdinalIgnoreCase) == true ||
            grid.Method?.Contains("全局峰值归一") == true ||
            grid.TimesMs is not { Count: >= 6 } times || grid.FrequenciesHz is not { Count: >= 3 } hz ||
            grid.LevelsDb is not { } levels || levels.Count != hz.Count ||
            !Ordered(times) || !Ordered(hz) || hz[0] <= 0 || times[0] != 0 ||
            times[^1] < (bass ? 20 : 4) || !double.IsFinite(grid.DynamicRangeDb) || grid.DynamicRangeDb < 30 ||
            levels.Any(row => row == null || row.Count != times.Count ||
                row.Any(v => !double.IsFinite(v) || v > 0 || v < -grid.DynamicRangeDb - .01)))
            return null;

        // 与图中结论使用相同的末次读数，三次观察均取真实切片，不假定固定步长。
        int At(double ratio) => Enumerable.Range(0,times.Count).MinBy(i => Math.Abs(times[i] - Math.Min(times[^1],bass ? 40 : 5)*ratio));
        int early = At(bass ? .25 : .30), middle = At(.45), late = At(.60);
        if (early == 0 || middle <= early || late <= middle || times[late] < (bass ? 12 : 2.3)) return null;
        var bands = bass ? Bass : High;

        Trace? Read(Band band, int[] bins, string region)
        {
            if (bins.Length < 3 || bins.Any(i => levels[i].Max() < -.1)) return null;
            double Median(int at)
            {
                var sorted = bins.Select(i => levels[i][at]).Order().ToArray();
                return (sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])/2;
            }
            var trend = Enumerable.Range(0,times.Count).Select(Median).ToArray();
            double low = trend[early], rebound = 0;
            for (int i = early+1; i < trend.Length; i++)
            {
                low = Math.Min(low,trend[i]);
                rebound = Math.Max(rebound,trend[i]-low);
            }
            // 第一片本身因归一化往往为 0，不能只凭它判别信号和稳定底噪。
            bool attack = early > 1 && trend.Skip(1).Take(early-1).Max() >= trend[early]+5;
            return new(band,region,trend[early],trend[middle],trend[late],rebound,trend.Skip(late).Max(),attack);
        }
        Trace? Local(double? value)
        {
            if (value is not double f || !double.IsFinite(f) || f < hz[0] || f > hz[^1]) return null;
            var band = bands.LastOrDefault(b => b.Low <= f && f <= b.High);
            if (band == null) return null;
            int i = Enumerable.Range(0,hz.Count).MinBy(k => Math.Abs(hz[k]-f));
            int start = Math.Clamp(i-1,0,hz.Count-3);
            if (hz[start+2]/hz[start] > 1.45 || Math.Abs(hz[i]-f) > f*.08) return null;
            return Read(band,[start,start+1,start+2],Frequency(f));
        }

        var traces = new List<Trace>();
        foreach (var b in bands)
        {
            int[] bins = Enumerable.Range(0,hz.Count).Where(i => hz[i] >= b.Low &&
                (hz[i] < b.High || b == bands[^1] && hz[i] <= b.High)).ToArray();
            if (bins.Length < 3 || hz[bins[^1]]/hz[bins[0]] < 1.2) continue;
            double lo = Math.Max(hz[0],b.Low), hi = Math.Min(hz[^1],b.High);
            string range = hi >= 1000 ? $"{lo/1000:0.##}–{hi/1000:0.##} kHz" : $"{lo:0}–{hi:0} Hz";
            if (Read(b,bins,range) is { } trace) traces.Add(trace);
        }
        return new(times[late],grid.DynamicRangeDb,traces,Local(resonantHz),
            bass || treblePeakHz is not >= 3000 ? null : Local(treblePeakHz));
    }

    /// <summary>读数只取报告瀑布图。短窗、分频图和原始脉冲的验证只决定措辞，不能替换读数。</summary>
    public static IReadOnlyList<ListeningInsight> ForReport(HeadphoneDecayReport report,double? treblePeakHz)
    {
        var grid = report.WaterfallGrid;
        if (grid == null) return [];
        var rows = new List<ListeningInsight>(4);
        var used = new HashSet<Band>();
        void Add(Profile view,Trace t,string text)
        {
            if (rows.Count >= 4 || !used.Add(t.Band)) return;
            rows.Add(new(t.Band.Label,text,$"{t.Region} · {view.Time:0.##} ms",t.Band.Icon)
            {
                Reading = $"{view.Db(t.Late)} dB"
            });
        }

        var bass = report.BassGrid == null ? null : Measure(grid,true,report.BassResonanceHz,null);
        var high = report.HighGrid == null ? null : Measure(grid,false,report.HighResonanceHz,treblePeakHz);
        var bassCheck = Measure(report.BassGrid,true,report.BassResonanceHz,null);
        var highCheck = Measure(report.HighGrid,false,report.HighResonanceHz,treblePeakHz);

        // 同一频率必须在图上及独立分析中持续存在。证据不同时仅展示频段读数。
        void Resonance(Profile? view,Profile? check)
        {
            if (view?.Resonance is not { Lingering:true } t ||
                check?.Resonance is not { Lingering:true } reference || t.Band != reference.Band ||
                Math.Abs(t.Late-reference.Late) > 6) return;
            Add(view,t,t.Band.Resonant);
        }
        Resonance(bass,bassCheck);
        Resonance(high,highCheck);

        static string Tail(Trace t,bool high)
        {
            if (t.TailMax > t.Late+7) return "此后残留回升，来源未明";
            if (t.Faded) return high ? "起音后残留已较低" : "低音残留已较低";
            if (t.Lingering && !t.HasAttack) return high ? "持续信号与底噪难以区分" : "残留持续，可能含底噪";
            if (t.Early-t.Late >= 8) return "相对起音已有明显衰减";
            return "仍有残留，未确认余振";
        }

        void Region(Profile? view, Profile? check, Band band, string? cue = null, bool peak = false)
        {
            if (view == null || used.Contains(band)) return;
            var t = peak ? view.Bright : view.Traces.Find(t => t.Band == band);
            if (t == null) return;
            var reference = peak ? check?.Bright : check?.Traces.Find(t => t.Band == band);
            bool agree = reference != null && Math.Abs(t.Late-reference.Late) <= 5 &&
                Math.Abs(t.Early-reference.Early) <= 7 && t.Rebound < 7 && reference.Rebound < 7;
            string text = Tail(t,view == high);
            if (cue != null && agree && view.Resonance?.Band != band && reference!.Faded && t.Faded)
                text = cue;
            Add(view,t,text);
        }

        // 对照低频和中低频。只有前后多片的差距一致才给出音乐层面的试听方向。
        static bool Contrasts(Profile? profile, Band low, Band upper, double gap)
        {
            var a = profile?.Traces.Find(t => t.Band == low);
            var b = profile?.Traces.Find(t => t.Band == upper);
            return a != null && b != null && a.HasAttack && b.HasAttack && b.Faded &&
                a.Rebound < 7 && b.Rebound < 7 && a.Late > -profile!.Range+4 &&
                a.Early-b.Early >= gap && a.Middle-b.Middle >= gap*.4 && a.Late-b.Late >= gap;
        }

        // 优先最有信息的频段，稳定背景与明显回升都应展示实测值，但不附加音色判断。
        static IEnumerable<Trace> Ranked(Profile view) => view.Traces
            .OrderByDescending(t => Math.Max(t.Late,t.TailMax-5))
            .ThenByDescending(t => t.Middle);

        void Representative(Profile? view,Profile? check,bool force = false)
        {
            if (view == null || rows.Count >= 4 || (!force && view.Traces.Any(t => used.Contains(t.Band)))) return;
            var t = Ranked(view).FirstOrDefault(t => !used.Contains(t.Band));
            if (t != null) Region(view,check,t.Band);
        }

        bool bassContrast = report.BassResonanceHz == null && Contrasts(bass,Bass[0],Bass[2],5)
            && Contrasts(bassCheck,Bass[0],Bass[2],5);
        if (bassContrast)
        {
            Region(bass,bassCheck,Bass[0],"鼓声低沉的部分可能稍晚消退");
            Region(bass,bassCheck,Bass[2],"停弓后的中低音可能收得较快");
        }
        else Representative(bass,bassCheck);

        if (high != null)
        {
            bool pianoContrast = report.HighResonanceHz == null &&
                Contrasts(high,High[0],High[2],9) && Contrasts(highCheck,High[0],High[2],9);
            if (pianoContrast && high.Traces.Find(t => t.Band == High[0]) is { } body)
                Add(high,body,"琴身中音可能比触键亮音更持久");
            if (high.Bright is { } peak)
                Region(high,highCheck,peak.Band,peak.Band == High[3]
                    ? "敲击可能偏亮，未见持续金属余振" : "弓弦可能偏亮，未见持续余振",true);
            else if (pianoContrast)
                Region(high,highCheck,High[2],"停弓后明亮的泛音可能收得较快");
            else Representative(high,highCheck);
        }
        // 短录音只有中高频时，第二项也取自真实可用的频带。
        if (rows.Count < 2) Representative(high,highCheck,true);
        if (rows.Count < 2) Representative(bass,bassCheck,true);
        return rows;
    }

    private static bool Ordered(List<double> values) =>
        values.All(double.IsFinite) && values.Zip(values.Skip(1)).All(p => p.First < p.Second);

    private static string Frequency(double hz) => hz >= 1000 ? $"{hz/1000:0.##} kHz" : $"{hz:0} Hz";
}
