using EarLab.App.Audio;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed partial class EarLabSession
{
    public RigProfile CurrentRig => GetRigForInput(InputDeviceId);

    internal RigProfile GetRigForInput(string inputId) =>
        Settings.MeasurementRigs.GetValueOrDefault(inputId) ?? new();

    public void SetCurrentRig(RigProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(InputDeviceId))
            throw new InvalidOperationException("请先选择人工耳输入设备。");
        if (profile == CurrentRig) return;
        Settings.MeasurementRigs[InputDeviceId] = profile;
        SaveSettings();
        MeasurementSystemChanged?.Invoke();
    }

    private static RigKind KindOf(MeasurementResult? result) =>
        result?.MeasurementRig is { } rig && Enum.IsDefined(rig.Kind) ? rig.Kind : RigKind.Unknown;

    public RigKind MeasuredRigKind => (Left, Right) switch
    {
        (null, _) => KindOf(Right),
        (_, null) => KindOf(Left),
        _ => KindOf(Left) == KindOf(Right) ? KindOf(Left) : RigKind.Unknown
    };

    public bool RigConflict => KindOf(Left) != RigKind.Unknown && KindOf(Right) != RigKind.Unknown
        && Left!.MeasurementRig != Right!.MeasurementRig;

    // 仅供用户逐耳确认后调用。弹窗期间若切换了记录，不能把确认移到另一条记录上。
    internal bool ConfirmMeasurementRig(MeasurementResult measurement, RigProfile profile)
    {
        if ((measurement != Left && measurement != Right) || KindOf(measurement) != RigKind.Unknown
            || profile.Kind == RigKind.Unknown || !Enum.IsDefined(profile.Kind)) return false;
        measurement.MeasurementRig = profile;
        MeasurementsChanged?.Invoke();
        AutoSave();
        return true;
    }
}
