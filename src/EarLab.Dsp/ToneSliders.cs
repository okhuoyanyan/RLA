namespace EarLab.Dsp;

/// <summary>
/// 按 Sound On Sound / SAE「乐器频率 + 主观音频听感」双图构建的人声/器乐多维听感拉条。<br/>
/// GroupLinkWeight 控制组联调推子带动该项的权重（0 = 消噪/防刺耳类纠偏项，不随组联调一起抬升）。
/// </summary>
public sealed record ToneSlider(
    string Id,
    string Name,
    string Group,
    string Instrument,
    double CenterHz,
    double WidthOctaves,
    double MinDb = -6,
    double MaxDb = 6,
    string? RangeLabel = null,
    string? Hint = null,
    double GroupLinkWeight = 1.0);

public static class ToneSliderLibrary
{
    public static IReadOnlyList<ToneSlider> All { get; } = new List<ToneSlider>
    {
        // ==================== 1. 人声（人声四维听感 + 男声 + 女声） ====================
        // 主观音频听感四维（对应图表底部 VOCALS：肥厚感 120 Hz、力量感 200–250 Hz、清晰度 5 kHz、齿音 7–10 kHz）
        new("vocal_fullness", "肥厚感", "人声", "人声四维听感", 120, 0.52, RangeLabel: "100–140 Hz",
            Hint: "对应图表「肥厚感 (120 Hz)」：过多易闷糊，适度减可使人声更干净", GroupLinkWeight: 0.0),
        new("vocal_boom", "力量感", "人声", "人声四维听感", 225, 0.48, RangeLabel: "200–250 Hz",
            Hint: "对应图表「力量感 (200–250 Hz)」：强化人声胸腔底气与中低频冲击力", GroupLinkWeight: 0.85),
        new("vocal_presence", "清晰度", "人声", "人声四维听感", 5000, 0.55, RangeLabel: "4–5.5 kHz",
            Hint: "对应图表「清晰度 (5 kHz)」：让男女声咬字、口型与结像都更靠前抓耳", GroupLinkWeight: 0.75),
        new("vocal_sibilance", "齿音", "人声", "人声四维听感", 8500, 0.45, RangeLabel: "7–10 kHz",
            Hint: "对应图表「齿音 (7–10 kHz)」：左拉消除刺耳嘶嘶声（不随组联调抬升）", GroupLinkWeight: 0.0),

        // 男声（对应图 3：男低音 82–330 Hz、男中音 110–370 Hz、男高音 130–523 Hz）
        new("male_bass", "男低音", "人声", "男声", 145, 0.58, RangeLabel: "82–330 Hz",
            Hint: "男低音下潜与低沉磁性，增加厚实稳重感", GroupLinkWeight: 0.85),
        new("male_baritone", "男中音", "人声", "男声", 215, 0.58, RangeLabel: "110–370 Hz",
            Hint: "流行/民谣男声胸腔主体，增强实体感与温暖度", GroupLinkWeight: 1.0),
        new("male_tenor", "男高音", "人声", "男声", 330, 0.62, RangeLabel: "130–523 Hz",
            Hint: "男高音核心音区与向上穿透张力", GroupLinkWeight: 1.0),

        // 女声（对应图 3：女低音 174–698 Hz、女中音 247–880 Hz、女高音 262–1397 Hz + 空气延伸）
        new("female_alto", "女低音", "人声", "女声", 380, 0.60, RangeLabel: "174–698 Hz",
            Hint: "女低音醇厚磁性与中低音饱满度", GroupLinkWeight: 0.90),
        new("female_mezzo", "女中音", "人声", "女声", 560, 0.62, RangeLabel: "247–880 Hz",
            Hint: "主流女声基频主声区，增强温润亲切感", GroupLinkWeight: 1.0),
        new("female_soprano", "女高音", "人声", "女声", 950, 0.65, RangeLabel: "262–1397 Hz",
            Hint: "女高音明亮度、清甜感与花腔通透度", GroupLinkWeight: 1.0),
        new("female_air", "女声细腻泛音", "人声", "女声", 3600, 0.62, RangeLabel: "2.5–5.5 kHz",
            Hint: "女声气声细节、微弱泛音与甜润空气感", GroupLinkWeight: 0.80),

        // ==================== 2. 鼓组与打击乐（Drums & Percussion） ====================
        new("kick_thump", "重量感 / 下潜", "鼓组与打击", "底鼓", 70, 0.50, RangeLabel: "60–80 Hz",
            Hint: "对应图表「底鼓重量感 (60–80 Hz)」：增强拳拳到肉的低频冲击与下潜", GroupLinkWeight: 1.0),
        new("kick_boxiness", "轮廓 / 消箱音", "鼓组与打击", "底鼓", 500, 0.55, RangeLabel: "400–600 Hz",
            Hint: "对应图表「底鼓轮廓 (500 Hz)」：向左拉去除纸盒闷响（不随组联调抬升）", GroupLinkWeight: 0.0),
        new("kick_attack", "表皮质感 / 踩槌", "鼓组与打击", "底鼓", 3500, 0.65, RangeLabel: "2–6 kHz",
            Hint: "对应图表「底鼓表皮质感 (2–6 kHz)」：强化鼓槌击打鼓皮的脆响与速度感", GroupLinkWeight: 0.85),

        new("snare_fatness", "丰满度 / 鼓腔", "鼓组与打击", "军鼓", 240, 0.55, RangeLabel: "200–280 Hz",
            Hint: "对应图表「军鼓丰满度 (240 Hz)」：让军鼓敲击更有肉感与实体感", GroupLinkWeight: 0.90),
        new("snare_slap", "冲击感 / 响弦", "鼓组与打击", "军鼓", 2500, 0.55, RangeLabel: "2–3 kHz",
            Hint: "对应图表「军鼓冲击感 (2.5 kHz)」：突出军鼓抽打爆发力与响弦脆度", GroupLinkWeight: 0.95),

        new("hihat_gong", "金属色调", "鼓组与打击", "踩镲", 200, 0.55, RangeLabel: "180–250 Hz",
            Hint: "对应图表「踩镲金属色调 (200 Hz)」：控制踩镲下方混入的金属体量感", GroupLinkWeight: 0.0),
        new("hihat_bite", "临场锐度", "鼓组与打击", "踩镲", 2000, 0.50, RangeLabel: "1.8–2.5 kHz",
            Hint: "对应图表「踩镲临场感 (2 kHz)」：增强节拍踩镲的颗粒清晰度", GroupLinkWeight: 0.70),
        new("hihat_crispness", "清脆度", "鼓组与打击", "踩镲", 5500, 0.52, RangeLabel: "4–7 kHz",
            Hint: "对应图表「踩镲清脆度 (4–7 kHz)」：控制擦片开合时的碎亮节奏感", GroupLinkWeight: 0.85),
        new("hihat_sizzle", "丝滑亮度", "鼓组与打击", "踩镲", 10000, 0.50, RangeLabel: "8–12 kHz",
            Hint: "对应图表「踩镲亮度 (8–12 kHz)」：高频泛音飘逸感与空间余韵", GroupLinkWeight: 0.75),

        new("cymbal_clunk", "沉闷金属体", "鼓组与打击", "大镲", 180, 0.65, RangeLabel: "100–300 Hz",
            Hint: "对应图表「大镲沉闷金属声 (100–300 Hz)」：降低可使大镲更轻盈不浑浊", GroupLinkWeight: 0.0),
        new("cymbal_overtone", "泛音明暗度", "鼓组与打击", "大镲", 2800, 0.85, RangeLabel: "1–6 kHz",
            Hint: "对应图表「大镲泛音明暗度 (1–6 kHz)」：控制吊镲爆裂延音的密度与刺激度", GroupLinkWeight: 0.65),
        new("cymbal_sizzle", "高频延展", "鼓组与打击", "大镲", 10200, 0.50, RangeLabel: "8–12 kHz",
            Hint: "对应图表「大镲亮度 (8–12 kHz)」：提升空气感与金属光泽", GroupLinkWeight: 0.75),

        new("perc_timpani", "定音鼓低频共鸣", "鼓组与打击", "音高打击乐", 130, 0.62, RangeLabel: "82–196 Hz",
            Hint: "覆盖定音鼓基频区，增强交响打击乐的底座气势", GroupLinkWeight: 0.85),
        new("perc_marimba", "木琴 / 颤音琴", "鼓组与打击", "音高打击乐", 680, 0.85, RangeLabel: "131–2093 Hz",
            Hint: "覆盖马林巴木琴与颤音琴主声区，增强温润敲击共鸣", GroupLinkWeight: 0.80),
        new("perc_celeste", "钢片琴 / 编钟", "鼓组与打击", "音高打击乐", 2400, 0.72, RangeLabel: "262–2093 Hz",
            Hint: "提升钢片琴、管状编钟等清亮敲击乐的晶莹感", GroupLinkWeight: 0.80),

        // ==================== 3. 吉他与贝斯（Guitars & Bass） ====================
        new("bass_rumble", "超低频隆声", "吉他与贝斯", "贝斯", 25, 0.50, RangeLabel: "20–30 Hz",
            Hint: "对应图表「贝斯超低频隆声 (20–30 Hz)」：极低频震动感，过多易掩蔽细节", GroupLinkWeight: 0.40),
        new("bass_bottom", "体积感 / 厚度", "吉他与贝斯", "贝斯", 70, 0.52, RangeLabel: "60–80 Hz",
            Hint: "对应图表「贝斯体积感 (60–80 Hz)」：决定贝斯线的饱满量感与下盘稳度", GroupLinkWeight: 1.0),
        new("bass_pluck", "拨弦颗粒感", "吉他与贝斯", "贝斯", 850, 0.52, RangeLabel: "700 Hz–1 kHz",
            Hint: "对应图表「贝斯拨弦声 (700Hz–1kHz)」：增强手指/拨片勾弦质感，让贝斯更清晰", GroupLinkWeight: 0.90),
        new("bass_pop", "临场弹跳感", "吉他与贝斯", "贝斯", 2500, 0.50, RangeLabel: "2–3 kHz",
            Hint: "对应图表「贝斯临场感 (2.5 kHz)」：突出 Slap 击弦瞬态与线条轮廓", GroupLinkWeight: 0.85),

        new("eguitar_hum", "低频嗡嗡声控制", "吉他与贝斯", "电吉他", 55, 0.45, RangeLabel: "50–60 Hz",
            Hint: "对应图表「电吉他低频嗡嗡声 (50–60 Hz)」：左拉削弱音箱交流底噪（不随组联调抬升）", GroupLinkWeight: 0.0),
        new("eguitar_fullness", "丰满度 / 失真厚度", "吉他与贝斯", "电吉他", 240, 0.58, RangeLabel: "200–300 Hz",
            Hint: "对应图表「电吉他丰满度 (240 Hz)」：增强强力和弦与 Solo 的厚实临场感", GroupLinkWeight: 0.95),
        new("eguitar_bite", "锐利度 / 撕裂感", "吉他与贝斯", "电吉他", 2500, 0.62, RangeLabel: "2–3 kHz",
            Hint: "对应图表「电吉他锐利度 (2.5 kHz)」：让电吉他音色更有攻击性与存在感", GroupLinkWeight: 0.95),

        new("aguitar_bottom", "箱体肥厚度", "吉他与贝斯", "原声吉他", 90, 0.50, RangeLabel: "80–100 Hz",
            Hint: "对应图表「原声吉他肥厚度 (80–100 Hz)」：控制木吉他低音弦箱体共鸣", GroupLinkWeight: 0.65),
        new("aguitar_body", "躯体木质感", "吉他与贝斯", "原声吉他", 240, 0.55, RangeLabel: "200–280 Hz",
            Hint: "对应图表「原声吉他躯体 (240 Hz)」：增加木箱共鸣的温暖度与真实感", GroupLinkWeight: 0.95),
        new("aguitar_hardness", "软硬度控制", "吉他与贝斯", "原声吉他", 700, 0.58, RangeLabel: "500–900 Hz",
            Hint: "对应图表「原声吉他软硬度 (500–900 Hz)」：向左柔和耐听，向右硬朗突出", GroupLinkWeight: 0.50),
        new("aguitar_clarity", "拨弦清晰度", "吉他与贝斯", "原声吉他", 2250, 0.52, RangeLabel: "2–2.5 kHz",
            Hint: "对应图表「原声吉他清晰度 (2–2.5 kHz)」：突出指弹扫弦与泛音细节", GroupLinkWeight: 1.0),

        // ==================== 4. 键盘与弦乐（Keyboards & Strings） ====================
        new("piano_pedal", "踏板低频噪音", "键盘与弦乐", "钢琴", 40, 0.50, RangeLabel: "30–50 Hz",
            Hint: "对应图表「钢琴踏板噪音 (30–50 Hz)」：左拉过滤机械轰鸣（不随组联调抬升）", GroupLinkWeight: 0.0),
        new("piano_bottom", "丰满度 / 琴体", "键盘与弦乐", "钢琴", 100, 0.55, RangeLabel: "80–120 Hz",
            Hint: "对应图表「钢琴丰满度 (80–120 Hz)」：增强左手低音区的宏阔共鸣", GroupLinkWeight: 0.90),
        new("piano_presence", "临场感 / 琴键", "键盘与弦乐", "钢琴", 3500, 0.65, RangeLabel: "2.5–5 kHz",
            Hint: "对应图表「钢琴临场感 (2.5–5 kHz)」：决定钢琴前排听感与颗粒结像", GroupLinkWeight: 1.0),
        new("piano_shrill", "泛音质感", "键盘与弦乐", "钢琴", 6200, 0.48, RangeLabel: "5–7.5 kHz",
            Hint: "对应图表「钢琴泛音质感 (5–7.5 kHz)」：控制敲击尖锐感", GroupLinkWeight: 0.35),
        new("piano_attack", "高频光泽度", "键盘与弦乐", "钢琴", 10000, 0.50, RangeLabel: "9–12 kHz",
            Hint: "对应图表「钢琴光泽度 (10 kHz)」：增添高音琴键的晶莹透亮与厅堂空气感", GroupLinkWeight: 0.85),

        new("organ_bottom", "电子琴肥厚感", "键盘与弦乐", "电子琴与管风琴", 100, 0.55, RangeLabel: "80–120 Hz",
            Hint: "对应图表「电子琴肥厚感 (80–120 Hz)」：电风琴底盘厚度", GroupLinkWeight: 0.85),
        new("organ_presence", "电子琴临场感", "键盘与弦乐", "电子琴与管风琴", 2500, 0.55, RangeLabel: "2–3 kHz",
            Hint: "对应图表「电子琴临场感 (2.5 kHz)」：增强风琴穿透合奏的能力", GroupLinkWeight: 0.90),
        new("pipe_organ_sub", "管风琴极低频", "键盘与弦乐", "电子琴与管风琴", 45, 0.70, RangeLabel: "16–100 Hz",
            Hint: "覆盖管风琴超低音管区（16 Hz 起），营造教堂管风琴宏大包围感", GroupLinkWeight: 0.70),
        new("synth_harmonics", "合成器华丽泛音", "键盘与弦乐", "合成器", 4500, 0.80, RangeLabel: "2–8 kHz",
            Hint: "电子合成器主音色明亮度与华丽泛音延展", GroupLinkWeight: 0.90),

        new("violin_fundamental", "小提琴主声区", "键盘与弦乐", "小提琴", 880, 0.78, RangeLabel: "196–1976 Hz",
            Hint: "对应图表小提琴基频区（G3–B6）：调节小提琴主旋律线条的鲜活与亮度", GroupLinkWeight: 0.95),
        new("violin_bow", "小提琴泛音明亮感", "键盘与弦乐", "小提琴", 2600, 0.68, RangeLabel: "1.5–4 kHz",
            Hint: "突出小提琴高把位延音与穿透感，过多易发紧", GroupLinkWeight: 0.85),
        new("violin_scratch", "松香摩擦 / 丝滑度", "键盘与弦乐", "小提琴", 8700, 0.48, RangeLabel: "7.5–10 kHz",
            Hint: "对应图表「弦乐摩擦声 (7.5–10 kHz)」：左拉减少干涩刺耳（不随组联调抬升）", GroupLinkWeight: 0.0),

        new("viola_fundamental", "中提琴温暖声区", "键盘与弦乐", "中提琴", 330, 0.70, RangeLabel: "131–1319 Hz",
            Hint: "对应耳研图表「Viola (131–1319 Hz)」：醇厚内声部与丝绒般的中频韵味", GroupLinkWeight: 0.95),
        new("viola_fullness", "中提琴箱体丰满度", "键盘与弦乐", "中提琴", 240, 0.55, RangeLabel: "200–300 Hz",
            Hint: "对应图表「弦乐丰满度 (200–300 Hz)」：强化中提琴共鸣厚度与柔和质感", GroupLinkWeight: 0.95),
        new("viola_contour", "中提琴运弓轮廓", "键盘与弦乐", "中提琴", 1700, 0.60, RangeLabel: "1–2.4 kHz",
            Hint: "提升中提琴在室内乐与合奏中的分离度与细节", GroupLinkWeight: 0.85),

        new("cello_fundamental", "大提琴低沉共鸣", "键盘与弦乐", "大提琴", 145, 0.72, RangeLabel: "65–659 Hz",
            Hint: "对应图表「Cello (65–659 Hz)」：增强大提琴 C/G 弦的深沉木香与松弛感", GroupLinkWeight: 1.0),
        new("cello_fullness", "大提琴腔体厚实度", "键盘与弦乐", "大提琴", 245, 0.52, RangeLabel: "200–300 Hz",
            Hint: "强化大提琴箱体共鸣肉感，让独奏与低音织体更稳重", GroupLinkWeight: 0.95),
        new("cello_bow", "大提琴揉弦质地", "键盘与弦乐", "大提琴", 1350, 0.65, RangeLabel: "800 Hz–2 kHz",
            Hint: "塑造大提琴琴弓咬弦颗粒与木质光泽", GroupLinkWeight: 0.85),

        // ==================== 5. 管乐（Brass & Woodwinds） ====================
        new("brass_warmth", "温暖度", "管乐", "铜管", 280, 0.65, RangeLabel: "200–400 Hz",
            Hint: "对应图表「铜管温暖度 (200–400 Hz)」：法国号、长号、大号的醇厚铜管共鸣", GroupLinkWeight: 0.95),
        new("brass_honk", "主频穿透力", "管乐", "铜管", 2000, 0.75, RangeLabel: "1–3.5 kHz",
            Hint: "对应图表「铜管主要频率 (1–3.5 kHz)」：小号吹奏张力；左拉避免刺耳鼻音", GroupLinkWeight: 0.85),
        new("brass_rasp", "铜管摩擦质感", "管乐", "铜管", 7000, 0.45, RangeLabel: "6–8 kHz",
            Hint: "对应图表「铜管摩擦声 (6–8 kHz)」：大声压吹奏时的金属嘶鸣感", GroupLinkWeight: 0.30),
        new("brass_shrill", "铜管高频泛音", "管乐", "铜管", 10000, 0.48, RangeLabel: "8–12 kHz",
            Hint: "对应图表「铜管高频泛音 (8–12 kHz)」：铜管华丽亮泽感", GroupLinkWeight: 0.70),

        new("woodwind_low", "巴松 / 低音萨克斯", "管乐", "木管", 260, 0.72, RangeLabel: "58–466 Hz",
            Hint: "覆盖巴松管、低音单簧管与中音/上低音萨克斯主声区，增强木管醇厚感", GroupLinkWeight: 0.90),
        new("woodwind_reed", "单簧管 / 双簧管 / 萨克斯", "管乐", "木管", 1050, 0.75, RangeLabel: "196–1865 Hz",
            Hint: "覆盖簧片木管的核心中频共鸣区，调节木管质地与柔润度", GroupLinkWeight: 0.95),
        new("woodwind_air", "长笛 / 短笛 / 口琴气感", "管乐", "木管", 2600, 0.72, RangeLabel: "392–4186 Hz",
            Hint: "覆盖长笛、短笛、口琴及高音萨克斯明亮度，增强吹奏气感与空灵度", GroupLinkWeight: 1.0)
    };

    public static IReadOnlyList<string> Groups { get; } = All.Select(s => s.Group).Distinct().ToList();

    private static readonly Dictionary<string, string[]> LegacyIdMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["voice"] = new[] { "vocal_presence" },
        ["male"] = new[] { "male_baritone", "vocal_boom" },
        ["female"] = new[] { "female_mezzo", "female_soprano" },
        ["vocal_male_low"] = new[] { "male_bass", "male_baritone" },
        ["vocal_boom"] = new[] { "vocal_boom" },
        ["male_chest_boom"] = new[] { "vocal_boom" },
        ["vocal_tenor_alto"] = new[] { "male_tenor", "female_alto" },
        ["vocal_female_bright"] = new[] { "female_soprano" },
        ["kick"] = new[] { "kick_thump" },
        ["snare"] = new[] { "snare_fatness" },
        ["cymbal"] = new[] { "cymbal_sizzle" },
        ["bass"] = new[] { "bass_bottom" },
        ["guitar"] = new[] { "aguitar_clarity" },
        ["piano"] = new[] { "piano_bottom" },
        ["strings"] = new[] { "violin_bow" },
        ["strings_cello"] = new[] { "cello_fundamental" },
        ["strings_fullness"] = new[] { "viola_fullness" },
        ["strings_bow"] = new[] { "violin_bow" },
        ["strings_scratch"] = new[] { "violin_scratch" },
        ["brass"] = new[] { "brass_honk" },
        ["woodwind"] = new[] { "woodwind_air" },
        ["synth"] = new[] { "synth_harmonics" },
        ["percussion"] = new[] { "perc_celeste" }
    };

    public static ToneSlider? Find(string id) => All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>将旧版本单滑杆 ID 或未知键规范化为当前库的有效 ID。</summary>
    public static Dictionary<string, double> NormalizeValues(IReadOnlyDictionary<string, double>? values)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (values == null) return result;
        foreach (var kv in values)
        {
            if (Math.Abs(kv.Value) < 1e-9) continue;
            var direct = Find(kv.Key);
            if (direct != null)
            {
                result[direct.Id] = Math.Clamp(kv.Value, direct.MinDb, direct.MaxDb);
                continue;
            }
            if (LegacyIdMap.TryGetValue(kv.Key, out var mapped))
            {
                foreach (var targetId in mapped)
                {
                    var s = Find(targetId);
                    if (s == null) continue;
                    double v = result.TryGetValue(s.Id, out var cur) ? cur + kv.Value : kv.Value;
                    result[s.Id] = Math.Clamp(v, s.MinDb, s.MaxDb);
                }
            }
        }
        return result;
    }

    /// <summary>计算单个拉条对应的建议高亮频率范围（用于左侧图表实时提示影响频段）。</summary>
    public static (double MinHz, double MaxHz) GetHighlightBand(ToneSlider slider)
    {
        double fLo = Math.Max(20, slider.CenterHz / Math.Pow(2.0, slider.WidthOctaves));
        double fHi = Math.Min(20000, slider.CenterHz * Math.Pow(2.0, slider.WidthOctaves));
        return (fLo, fHi);
    }

    /// <summary>计算该分组中联调成员的当前加权均值（用于组联调推子的当前读数同步）。</summary>
    public static double ComputeGroupAverageDb(string group, IReadOnlyDictionary<string, double> values)
    {
        var linked = All.Where(s => s.Group == group && s.GroupLinkWeight > 0).ToList();
        if (linked.Count == 0) return 0;
        double sum = 0, wSum = 0;
        foreach (var s in linked)
        {
            double v = values.TryGetValue(s.Id, out var val) ? val : 0;
            sum += v * s.GroupLinkWeight;
            wSum += s.GroupLinkWeight;
        }
        return Math.Round((wSum > 0 ? sum / wSum : 0) * 2) / 2;
    }

    /// <summary>将各独立拉条叠加后的总 dB 偏移曲线（用于 60fps 实时波形叠加）。</summary>
    public static List<CurvePoint> Apply(IReadOnlyList<CurvePoint> target, IReadOnlyDictionary<string, double> values)
    {
        var normalized = NormalizeValues(values);
        var result = new List<CurvePoint>(target.Count);
        foreach (var p in target)
        {
            double lf = Math.Log2(Math.Clamp(p.Frequency, 20, 20000)), gain = 0;
            foreach (var s in All)
                if (normalized.TryGetValue(s.Id, out double v) && Math.Abs(v) > 1e-9)
                    gain += Math.Clamp(v, s.MinDb, s.MaxDb) * Math.Exp(-0.5 * Math.Pow((lf - Math.Log2(s.CenterHz)) / s.WidthOctaves, 2));
            result.Add(new CurvePoint(p.Frequency, p.ValueDb + Math.Clamp(gain, -12, 12)));
        }
        return result;
    }

    /// <summary>在尚未做物理测量时，直接把听感拉条转换为可实时试听的等效 PEQ 频段。</summary>
    public static List<EqBand> ToDirectEqBands(IReadOnlyDictionary<string, double> values, int maxBands = 20)
    {
        var normalized = NormalizeValues(values);
        var list = new List<EqBand>();
        foreach (var s in All)
        {
            if (!normalized.TryGetValue(s.Id, out double v) || Math.Abs(v) < 0.05) continue;
            double q = Math.Clamp(0.56 / Math.Max(0.25, s.WidthOctaves), 0.45, 2.8);
            list.Add(new EqBand
            {
                Type = EqBandType.Peak,
                Enabled = true,
                Frequency = s.CenterHz,
                GainDb = Math.Clamp(Math.Round(v, 2), s.MinDb, s.MaxDb),
                Q = Math.Round(q, 2)
            });
        }
        return list.OrderByDescending(b => Math.Abs(b.GainDb)).Take(maxBands).ToList();
    }

    public static string Describe(IReadOnlyDictionary<string, double> values)
    {
        var normalized = NormalizeValues(values);
        var parts = All.Where(s => normalized.TryGetValue(s.Id, out var v) && Math.Abs(v) >= 0.05)
            .Select(s => $"{s.Instrument}·{s.Name} {normalized[s.Id]:+0.0;-0.0} dB").ToList();
        return parts.Count == 0 ? "中性" : string.Join("、", parts);
    }
}
