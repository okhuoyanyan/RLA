using EarLab.Dsp;

namespace EarLab.App.Services;

internal sealed record RigDecision(bool CanAutoFit, bool CanExplore, string Label, string Reason,
    string TargetLabel, string MeasurementLabel);

internal static class RigCompatibility
{
    // 扩散场可以作为试听起点。它描述整套人工头，不能充当裸耦合器校准或偏好排名。
    internal static bool CanAuditionField(RigKind kind, TargetCurve target) =>
        target.VerifiedSource && (kind switch
        {
            RigKind.Iec711 or RigKind.GrasRa0045 => target.Id is "df-kemar-ra0045" or "rla-df-ra0045-1db",
            RigKind.Bk5128 => target.Id is "df-5128" or "df-5128-1db" or "rla-df-5128-half",
            _ => false
        });

    // 按明确的 ID 与佩戴类型登记评分候选，排除跨测量台转换、未知来源和扩散场变体。
    private static bool Is5128Reference(TargetCurve t, bool overEar) => overEar
        ? t.Id is "lmg-5128-06" or "lmg-5128-06-nobass"
        : t.Id is "jm-1-harman" or "jm-1-harman-treble";

    private static bool Is711Reference(TargetCurve t, bool overEar) => overEar
        ? t.Id is "harman-oe-2013" or "harman-oe-2013-nobass" or "harman-oe-2015" or "harman-oe-2015-nobass"
            or "harman-oe-2018" or "harman-oe-2018-nobass" or "oratory1990-optimum-oe"
        : t.Id is "harman-ie-2019" or "harman-ie-2019-nobass" or "harman-ie-2017-1" or "harman-ie-2017-1-nobass"
            or "harman-ie-2017-2" or "harman-ie-2017-2-nobass" or "harman-ie-2016" or "harman-ie-2016-nobass"
            or "oratory1990-ie" or "oratory1990-ie-nobass";

    internal static bool CanRank(RigKind kind, TargetCurve target, bool overEar) =>
        target.VerifiedSource && target.Group == (overEar ? "头戴参考" : "入耳参考") &&
        (kind switch
        {
            RigKind.Iec711 or RigKind.GrasRa0045 => Is711Reference(target,overEar),
            RigKind.Bk5128 => Is5128Reference(target,overEar),
            _ => false
        });

    internal static RigDecision Evaluate(EarLabSession session, TargetCurve target) =>
        Evaluate(session.Left == null && session.Right == null ? session.CurrentRig.Kind : session.MeasuredRigKind,
            target, session.RigConflict);

    internal static RigDecision Evaluate(RigKind kind, TargetCurve target, bool conflict = false)
    {
        bool target711 = Is711Reference(target, false) || Is711Reference(target, true) || target.Id == "autoeq-ie";
        bool target5128 = Is5128Reference(target, false) || Is5128Reference(target, true);
        bool field = target.Id.StartsWith("df-", StringComparison.Ordinal);
        bool requires5128 = target5128 || target.Id is "df-5128" or "df-5128-1db" or "rla-df-5128-half" or "rla-lmg-half";
        bool requires711 = target711 || target.Id is "df-kemar-ra0045" or "rla-df-ra0045-1db" or "rla-ie-half" or "rla-oe-half";
        bool is711 = kind is RigKind.Iec711 or RigKind.GrasRa0045;
        string label = target711 ? "711 类" : target5128 ? "B&K 5128" : target.Rig;
        RigDecision Result(bool fit, bool explore, string state, string reason) =>
            new(fit, explore, state, reason, label, conflict ? "左右测量台不一致" : RigProfile.TypeLabel(kind));

        if (conflict) return Result(false, false, "左右冲突", "左右耳的测量台不同，不能合并拟合。");
        if (target.Id == "harman-inroom-flat-2013")
            return Result(false, false, "音箱参考", "房间响应不能作为耳机拟合目标。");
        if (is711 && requires5128 || kind == RigKind.Bk5128 && requires711)
            return Result(false, false, "测量台不匹配", "目标与实测属于不同的人工耳体系，不能直接比较或拟合。");
        if (!target.VerifiedSource)
            return Result(false, true, "曲线未核实", "无法核对本地曲线与原文件，仅供手动对照。");
        if (target.Id.StartsWith("hms-ii3-", StringComparison.Ordinal) || target.Id.StartsWith("crinacle-ears-", StringComparison.Ordinal))
            return Result(false, false, "专用夹具", "此版本仅适用于标明的专用夹具，不能直接套用。");
        if (kind == RigKind.Unknown)
            return Result(false, true, "人工耳未标注", "请在硬件设置中确认测量使用的人工耳，确认前仅供手动对照。");
        if (CanAuditionField(kind, target))
            return Result(true, true, "扩散场试听", "仅作同类测量台的试听起点，不是本机校准，不参加调音风格排名。");
        if ((is711 && target.Id is "rla-ie-half" or "rla-oe-half") ||
            (kind == RigKind.Bk5128 && target.Id == "rla-lmg-half"))
            return Result(true, true, "试听变体", "由原版和无低频增益版按 dB 取中间值，仅供试听，不参加排名。");
        if (is711 && target711 || kind == RigKind.Bk5128 && target5128)
            return Result(true, true, "同类参考", "测量体系相同，具体夹具、耳廓与佩戴仍会影响曲线。");
        return Result(false, true, "仅供对照", field ? "扩散场曲线只用于手动对照。" :
            "未核实该目标与测量台的对应关系，仅供手动对照。");
    }
}
