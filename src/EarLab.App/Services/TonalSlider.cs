using System.Globalization;
using EarLab.Dsp;

namespace EarLab.App.Services;

// 每项听感属于推子的一个具体维度。频率上下限和中心权重只从调音库读取。
internal sealed record TonalSlider(ToneSlider Slider, double Lo, double Hi, string Label, string Icon)
{
    // 听感只针对命中的拉条维度。例如女声基音和泛音分别描述厚度与亮度。
    internal static (string Heading,string Text,string Music) Describe(string id,bool up) => id switch
    {
        "vocal_sibilance" => up ? ("齿音突出","丝、嘶声更显眼","对齿音敏感，先试听近录人声")
            : ("齿音收敛","丝、嘶声更轻","喜欢齿音轻的人声，可试听清唱"),
        "vocal_presence" => up ? ("咬字鲜明","字头的辅音更突出","偏爱咬字鲜明，可试听说唱")
            : ("咬字柔和","字头的辅音更轻","偏爱柔和的咬字，可试听民谣"),
        "female_air" => up ? ("女声偏亮","高音的泛音更亮","偏爱明亮女声，可试听流行独唱")
            : ("女声柔和","高音的泛音更柔和","偏爱柔和女声，可试听抒情独唱"),
        "male_bass" or "male_baritone" or "vocal_fullness" or "vocal_boom" =>
            up ? ("人声偏厚","低声区更厚实","偏爱厚实的低声部，可试听男声民谣")
            : ("人声偏轻","低声区的厚度较轻","偏爱轻盈的低声部，可试听男声弹唱"),
        "female_alto" or "female_mezzo" or "female_soprano" or "male_tenor" =>
            up ? ("歌声饱满","歌声的主体更饱满","喜欢饱满的歌声，可试听独唱")
            : ("歌声偏轻","歌声的主体偏轻","喜欢轻盈的歌声，可试听弹唱"),
        "piano_presence" or "piano_attack" => up ? ("触键鲜明","琴键起音更突出","偏爱鲜明的触键，可试听钢琴快板")
            : ("触键柔和","琴键起音更柔和","偏爱柔和的触键，可试听钢琴夜曲"),
        "piano_shrill" => up ? ("高音明亮","高音区的泛音更亮","钢琴独奏 · 适合偏爱明亮琴音的听众")
            : ("高音柔和","高音区的泛音更柔和","钢琴夜曲、小编制爵士 · 适合偏爱柔和高音的听众"),
        "synth_harmonics" => up ? ("高音明亮","高音区更明亮","电子乐 · 偏爱亮丽的合成器高音")
            : ("高音柔和","高音区亮度收敛","氛围电子乐 · 偏爱柔和的合成器音色"),
        "bass_pluck" or "bass_pop" or "aguitar_clarity" => up ? ("拨弦突出","拨弦起音更突出","偏爱鲜明的拨弦，可试听指弹乐曲")
            : ("拨弦柔和","拨弦起音更柔和","偏爱柔和的拨弦，可试听原声弹唱"),
        "kick_attack" or "snare_slap" or "hihat_bite" or "perc_marimba" or "perc_celeste" =>
            up ? ("敲击突出","敲击起音更鲜明","喜欢突出的节拍，可试听打击乐合奏")
            : ("敲击柔和","敲击起音更柔和","偏爱轻柔的节拍，可试听打击乐小品"),
        "hihat_crispness" or "cymbal_overtone" => up ? ("镲声明亮","金属泛音更显眼","偏爱明亮镲声，可试听爵士鼓独奏")
            : ("镲声收敛","金属泛音较轻","偏爱镲声靠后，可试听爵士三重奏"),
        "brass_rasp" or "brass_honk" or "woodwind_air" or "woodwind_reed" =>
            up ? ("管乐突出","吹奏声更突出","喜欢管乐领奏，可试听爵士大乐队")
            : ("管乐柔和","吹奏声更含蓄","偏爱柔和的管乐，可试听管乐室内乐"),
        "violin_bow" or "violin_scratch" or "viola_contour" or "cello_bow" =>
            up ? ("弓弦鲜明","运弓声更突出","喜欢鲜明的弓弦声，可试听弦乐四重奏")
            : ("弓弦柔和","运弓声更含蓄","喜欢柔和的弓弦声，可试听弦乐慢板"),
        "eguitar_bite" or "aguitar_hardness" => up ? ("吉他硬朗","琴弦听感更硬朗","偏爱硬朗的琴声，可试听吉他独奏")
            : ("吉他柔和","琴弦听感更柔和","偏爱柔和的琴声，可试听吉他弹唱"),
        "violin_fundamental" or "viola_fundamental" or "cello_fundamental" or "viola_fullness" or "cello_fullness" =>
            up ? ("弦乐厚实","琴身共鸣更饱满","喜欢厚实的琴声，可试听弦乐重奏")
            : ("弦乐偏轻","琴身共鸣偏轻","喜欢轻盈的琴声，可试听弦乐小品"),
        "eguitar_fullness" or "aguitar_body" => up ? ("吉他厚实","和弦更饱满","喜欢饱满的和弦，可试听吉他伴奏")
            : ("吉他偏轻","和弦厚度收敛","喜欢轻盈的和弦，可试听吉他伴奏"),
        "organ_presence" => up ? ("琴声突出","键盘声更突出","喜欢键盘领奏，可试听电子琴合奏")
            : ("琴声收敛","键盘声较轻","喜欢较轻的键盘伴奏，可试听电子琴合奏"),
        "brass_warmth" or "woodwind_low" => up ? ("管乐厚实","低声部更饱满","喜欢浑厚的低声部，可试听管乐重奏")
            : ("管乐偏轻","低声部偏轻","喜欢轻盈的低声部，可试听管乐重奏"),
        "kick_boxiness" or "snare_fatness" or "perc_timpani" => up ? ("鼓声厚实","鼓腔共鸣更突出","喜欢厚实的鼓声，可试听鼓乐合奏")
            : ("鼓声偏轻","鼓腔共鸣偏轻","喜欢轻盈的鼓声，可试听鼓乐合奏"),
        "hihat_gong" or "cymbal_clunk" => up ? ("镲声偏厚","敲镲的底音较重","喜欢厚重的镲声，可试听爵士鼓")
            : ("镲声轻盈","敲镲的底音较轻","喜欢轻盈的镲声，可试听爵士鼓"),
        "piano_bottom" or "organ_bottom" => up ? ("低音偏厚","低音和弦更厚实","喜欢厚实的低音，可试听键盘独奏")
            : ("低音收敛","低音和弦偏轻","喜欢轻盈的低音，可试听键盘独奏"),
        _ => up ? ("局部突出","该频段更突出","可用熟悉的独奏曲对照这一频段")
            : ("局部收敛","该频段较轻","可用熟悉的独奏曲对照这一频段")
    };

    internal static readonly TonalSlider[] Library = ToneSliderLibrary.All.Select(Create).Where(s=>s.Hi>s.Lo).ToArray();

    private static TonalSlider Create(ToneSlider slider)
    {
        var (lo, hi) = ToneSliderLibrary.GetHighlightBand(slider);
        // 兼容 700 Hz–1 kHz、1.5–4 kHz、60–80 Hz 三种标法。
        if (slider.RangeLabel?.Split('–') is [var first,var second])
        {
            static double Read(string token, bool inheritKhz)
            {
                bool khz = token.Contains("kHz") || !token.Contains("Hz") && inheritKhz;
                return double.TryParse(token.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture,
                    out double value) ? value*(khz ? 1000 : 1) : double.NaN;
            }
            double a = Read(first,second.Contains("kHz")), b = Read(second,false);
            if (a < b && a < hi && b > lo) { lo = Math.Max(lo,a); hi = Math.Min(hi,b); }
        }
        string label = slider.Id switch
        {
            "vocal_fullness" => "人声低音",
            "vocal_boom" => "人声低音",
            "vocal_presence" => "咬字",
            "vocal_sibilance" => "齿音",
            "male_bass" => "男低音",
            "male_baritone" => "男中音",
            "male_tenor" => "男高音",
            "female_alto" => "女低音",
            "female_mezzo" => "女中音",
            "female_soprano" => "女高音",
            "female_air" => "女声泛音",
            "kick_thump" => "底鼓",
            "kick_boxiness" => "底鼓鼓腔",
            "kick_attack" => "底鼓鼓槌",
            "snare_fatness" => "军鼓鼓腔",
            "snare_slap" => "军鼓响弦",
            "hihat_gong" => "踩镲",
            "hihat_bite" => "踩镲敲击",
            "hihat_crispness" => "踩镲高音",
            "hihat_sizzle" => "踩镲泛音",
            "cymbal_clunk" => "大镲底音",
            "cymbal_overtone" => "大镲泛音",
            "cymbal_sizzle" => "大镲高音",
            "perc_timpani" => "定音鼓",
            "perc_marimba" => "木琴",
            "perc_celeste" => "钢片琴",
            "bass_rumble" => "贝斯低音",
            "bass_bottom" => "贝斯低音",
            "bass_pluck" => "贝斯拨弦",
            "bass_pop" => "贝斯击弦",
            "eguitar_hum" => "吉他低音",
            "eguitar_fullness" => "电吉他",
            "eguitar_bite" => "电吉他",
            "aguitar_bottom" => "木吉他",
            "aguitar_body" => "吉他箱体",
            "aguitar_hardness" => "木吉他",
            "aguitar_clarity" => "吉他拨弦",
            "piano_pedal" => "钢琴踏板",
            "piano_bottom" => "钢琴低音",
            "piano_presence" => "钢琴触键",
            "piano_shrill" => "钢琴泛音",
            "piano_attack" => "钢琴高音",
            "organ_bottom" => "电子琴",
            "organ_presence" => "电子琴",
            "pipe_organ_sub" => "深低音",
            "synth_harmonics" => "合成器",
            "violin_fundamental" => "小提琴",
            "violin_bow" => "小提琴",
            "violin_scratch" => "弓弦摩擦",
            "viola_fundamental" => "中提琴",
            "viola_fullness" => "中提琴",
            "viola_contour" => "中提琴",
            "cello_fundamental" => "大提琴",
            "cello_fullness" => "大提琴",
            "cello_bow" => "大提琴",
            "brass_warmth" => "铜管",
            "brass_honk" => "铜管",
            "brass_rasp" => "铜管高音",
            "brass_shrill" => "铜管泛音",
            "woodwind_low" => "木管低音",
            "woodwind_reed" => "簧片木管",
            "woodwind_air" => "长笛",
            _ => "音色"
        };
        string icon = slider.Group switch
        {
            "人声" => slider.Id == "vocal_sibilance" ? "treble" : "vocal",
            "鼓组与打击" => slider.Instrument is "踩镲" or "大镲" ? "treble" : "drum",
            "吉他与贝斯" => slider.Instrument == "贝斯" ? "bass" : "guitar",
            "管乐" => "wind",
            "键盘与弦乐" when slider.Id == "pipe_organ_sub" => "bass",
            "键盘与弦乐" => slider.Instrument.EndsWith("提琴") ? "string" : "piano",
            _ => "wave"
        };
        return new(slider,Math.Max(100,lo),Math.Min(8000,hi),label,icon);
    }
}
