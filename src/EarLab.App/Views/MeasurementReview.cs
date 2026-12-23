using System.Windows;
using EarLab.App.Audio;
using EarLab.App.Services;
using EarLab.Dsp;

namespace EarLab.App.Views;

// 只从采集完成的路径进入。载入工程、切换方案和验证 EQ 不触发弹窗。
internal static class MeasurementReview
{
    internal static bool SameSetup(MeasurementResult left, MeasurementResult right) =>
        left.InputDeviceId == right.InputDeviceId && left.OutputDeviceId == right.OutputDeviceId &&
        left.ModeCode == right.ModeCode && left.CaptureSampleRate == right.CaptureSampleRate &&
        left.OutputSampleRate == right.OutputSampleRate && left.IsStereoCapture == right.IsStereoCapture &&
        left.AnalysisMethod == right.AnalysisMethod &&
        (left.IsStereoCapture || left.CalibrationName == right.CalibrationName &&
            string.Equals(left.CalibrationSha256,right.CalibrationSha256,StringComparison.OrdinalIgnoreCase));

    internal static double? ShapeDifference(MeasurementResult? left, MeasurementResult? right)
    {
        var a = ReportMeasurement.Read(left,ChannelSide.Left,null);
        var b = ReportMeasurement.Read(right,ChannelSide.Right,null);
        if (a == null || b == null || !a.Compatible(b) ||
            Math.Max(a.Low,b.Low) > 100.0001 || Math.Min(a.High,b.High) < 7999.9999) return null;
        return ReportComparison.Rms(ReportMeasurement.Prepare(a.Points,100,8000),ReportMeasurement.Prepare(b.Points,100,8000));
    }

    internal static string? Check(MeasurementResult? left, MeasurementResult? right)
    {
        if (!GuidedAutoRunner.IsUsable(left) || !GuidedAutoRunner.IsUsable(right))
            return "两侧测量均有效后可生成双耳报告。请检查未通过的一侧。";
        if (!SameSetup(left!, right!))
            return "两耳使用了不同的设备或测法，请统一测量条件后再对比。";
        // 提醒只留在测量步骤，不能用单次佩戴把差异直接归因于耳机。
        if (new[] { left!, right! }.Any(m => m.Warnings.Any(w => w.Contains("密封压紧"))))
            return "低频衰减较大，建议检查耳塞密封后复测。";
        // 操作提醒的经验值，和报告共用形状误差算法，不作为产品合格界线。
        if (ShapeDifference(left,right) is > 3.5)
            return "左右差异较大，建议检查佩戴深度和接线后复测。";
        return null;
    }

    internal static void Completed(FrameworkElement view, EarLabSession session, Action<string> notice)
    {
        var left = session.Left;
        var right = session.Right;
        if (session.SaveError != null)
        {
            notice(session.SaveError);
            return;
        }
        if (Check(left, right) is { } reason)
        {
            notice(reason + " 也可手动查看检测报告。");
            return;
        }
        if (!session.Settings.AutoOpenReport) return;
        // 让采集方先执行 finally，释放忙状态和设备，再打开模态窗口。
        view.Dispatcher.InvokeAsync(() =>
        {
            if (!view.IsVisible || session.Left != left || session.Right != right ||
                !session.Settings.AutoOpenReport || Window.GetWindow(view) is not { IsVisible: true } owner) return;
            try { new ReportWindow(session) { Owner = owner }.ShowDialog(); }
            catch (Exception e) { notice("测量已完成，报告打开失败。" + e.Message); }
        });
    }
}
