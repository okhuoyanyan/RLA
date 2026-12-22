using System.Globalization;
using EarLab.Dsp;

namespace EarLab.App.Services;

// 每项听感属于推子的一个具体维度。频率上下限和中心权重只从调音库读取。
internal sealed record TonalSlider(ToneSlider Slider, double Lo, double Hi, string Label, string Up, string Down, string Icon)
{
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
        (string label, string up, string down) = slider.Id switch
        {
            "vocal_fullness" => ("人声厚度","嗓音底色更厚","嗓音底色偏薄"),
            "vocal_boom" => ("人声力度","歌声的胸腔感更足","歌声的胸腔感较轻"),
            "vocal_presence" => ("咬字","人声咬字更鲜明","人声咬字较柔和"),
            "vocal_sibilance" => ("齿音","丝、嘶等齿音可能更抢耳","丝、嘶等齿音较收敛"),
            "male_bass" => ("男低音","男低音更厚实","男低音的厚度偏轻"),
            "male_baritone" => ("男中音","男中音更温厚","男中音的厚度较轻"),
            "male_tenor" => ("男高音","男高音的主体更突出","男高音的主体稍淡"),
            "female_alto" => ("女低音","女低音更醇厚","女低音的厚度稍轻"),
            "female_mezzo" => ("女中音","女中音更饱满","女中音的主体偏轻"),
            "female_soprano" => ("女高音","女高音的主音更突出","女高音的主音稍淡"),
            "female_air" => ("女声泛音","女声的高音泛音更突出","女声的高音泛音更柔和"),
            "kick_thump" => ("底鼓","底鼓低音更有分量","底鼓的低音偏轻"),
            "kick_boxiness" => ("底鼓鼓腔","底鼓的鼓腔声更突出","底鼓的鼓腔声较轻"),
            "kick_attack" => ("底鼓鼓槌","鼓槌敲击声更突出","鼓槌敲击声更柔和"),
            "snare_fatness" => ("军鼓鼓腔","军鼓听起来更厚实","军鼓听起来较轻薄"),
            "snare_slap" => ("军鼓响弦","军鼓的响弦声更突出","军鼓的响弦声偏柔"),
            "hihat_gong" => ("踩镲","踩镲的金属底音更厚","踩镲的金属底音偏轻"),
            "hihat_bite" => ("踩镲锐度","踩镲的敲击声更锐利","踩镲的敲击声偏柔"),
            "hihat_crispness" => ("踩镲亮度","踩镲的开合声更亮","踩镲的开合声偏暗"),
            "hihat_sizzle" => ("踩镲泛音","踩镲泛音更亮","踩镲泛音较淡"),
            "cymbal_clunk" => ("大镲底音","大镲的金属底音更厚","大镲的金属底音较轻"),
            "cymbal_overtone" => ("大镲泛音","大镲的泛音更亮","大镲的泛音偏柔"),
            "cymbal_sizzle" => ("大镲亮度","大镲的高音更显眼","大镲的高音偏淡"),
            "perc_timpani" => ("定音鼓","定音鼓的低音更厚","定音鼓的低音较轻"),
            "perc_marimba" => ("木琴","木琴的主音更突出","木琴的主音较淡"),
            "perc_celeste" => ("钢片琴","钢片琴的敲击声更亮","钢片琴的敲击声偏柔"),
            "bass_rumble" => ("贝斯低音","贝斯的深低音更重","贝斯的深低音较轻"),
            "bass_bottom" => ("贝斯厚度","贝斯的低音更厚","贝斯的低音偏轻"),
            "bass_pluck" => ("贝斯拨弦","贝斯拨弦声更突出","贝斯拨弦声较柔和"),
            "bass_pop" => ("贝斯击弦","贝斯击弦声更明显","贝斯击弦声偏柔"),
            "eguitar_hum" => ("吉他低音","电吉他的低频嗡声更明显","电吉他的低频嗡声较轻"),
            "eguitar_fullness" => ("电吉他","电吉他和弦更厚实","电吉他和弦偏薄"),
            "eguitar_bite" => ("电吉他","电吉他的高音更锐利","电吉他的高音更柔和"),
            "aguitar_bottom" => ("木吉他","木吉他的低音弦更厚","木吉他的低音弦偏轻"),
            "aguitar_body" => ("吉他箱体","木吉他箱体声更饱满","木吉他箱体声偏轻"),
            "aguitar_hardness" => ("木吉他","木吉他的中音更硬朗","木吉他的中音更柔和"),
            "aguitar_clarity" => ("吉他拨弦","木吉他拨弦更鲜明","木吉他拨弦偏柔"),
            "piano_pedal" => ("钢琴踏板","踩踏板时的低沉声更明显","踩踏板时的低沉声较轻"),
            "piano_bottom" => ("钢琴低音","钢琴左手低音更厚实","钢琴左手低音偏轻"),
            "piano_presence" => ("钢琴触键","钢琴触键声更鲜明","钢琴触键声偏柔"),
            "piano_shrill" => ("钢琴泛音","钢琴高音的泛音更亮","钢琴高音的泛音更柔和"),
            "piano_attack" => ("钢琴高音","钢琴高音更亮","钢琴高音偏暗"),
            "organ_bottom" => ("电子琴","电子琴的低音更厚","电子琴的低音较轻"),
            "organ_presence" => ("电子琴","电子琴的高音更突出","电子琴的高音偏柔"),
            "pipe_organ_sub" => ("深低音","管风琴的深低音更有分量","管风琴的深低音较收敛"),
            "synth_harmonics" => ("合成器","合成器的泛音更亮","合成器的泛音偏柔"),
            "violin_fundamental" => ("小提琴","小提琴主旋律更突出","小提琴主旋律稍淡"),
            "violin_bow" => ("小提琴","小提琴高把位更明亮","小提琴高把位更柔和"),
            "violin_scratch" => ("弓弦摩擦","琴弓擦弦声更明显","琴弓擦弦声较轻"),
            "viola_fundamental" => ("中提琴","中提琴的中音更厚","中提琴的中音偏薄"),
            "viola_fullness" => ("中提琴","中提琴的琴体声更饱满","中提琴的琴体声偏轻"),
            "viola_contour" => ("中提琴","中提琴运弓声更突出","中提琴运弓声稍淡"),
            "cello_fundamental" => ("大提琴","大提琴低音更醇厚","大提琴低音偏轻"),
            "cello_fullness" => ("大提琴","大提琴的琴体声更厚","大提琴的琴体声偏薄"),
            "cello_bow" => ("大提琴","大提琴弓弦声更突出","大提琴弓弦声稍淡"),
            "brass_warmth" => ("铜管","圆号和长号的底色更厚","圆号和长号的底色偏薄"),
            "brass_honk" => ("铜管","小号主音更突出","小号主音稍淡"),
            "brass_rasp" => ("铜管亮度","铜管的金属亮音更突出","铜管的金属亮音偏柔"),
            "brass_shrill" => ("铜管泛音","铜管高音更亮","铜管高音偏暗"),
            "woodwind_low" => ("木管低音","巴松管的低音更厚","巴松管的低音偏轻"),
            "woodwind_reed" => ("簧片木管","单簧管的中音更突出","单簧管的中音稍淡"),
            "woodwind_air" => ("长笛","长笛吹奏的气声更明显","长笛吹奏的气声偏轻"),
            _ => ("音色", "该频段相对突出", "该频段相对收敛")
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
        return new(slider,Math.Max(30,lo),Math.Min(8000,hi),label,up,down,icon);
    }
}
