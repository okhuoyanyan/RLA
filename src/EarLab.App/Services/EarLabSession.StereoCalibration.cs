using System.IO;
using EarLab.Dsp;

namespace EarLab.App.Services;

public sealed record StereoCalibrationFiles(string? LeftPath = null, string? RightPath = null);

public sealed partial class EarLabSession
{
    public StereoCalibrationFiles StereoFiles =>
        Settings.StereoCalibrations.GetValueOrDefault(MeasurementSystemKey) ?? new();

    // 选择设备只影响下一次采集。历史结果携带自己的校准后频响、文件名和校验值。
    public void SetStereoCalibration(string? leftPath,string? rightPath)
    {
        if (string.IsNullOrWhiteSpace(OutputDeviceId) || string.IsNullOrWhiteSpace(InputDeviceId))
            throw new InvalidOperationException("请先选择输出与输入设备。");
        var left = ReadStereoProfile(leftPath,"左");
        var right = ReadStereoProfile(rightPath,"右");
        if (left == null && right == null) Settings.StereoCalibrations.Remove(MeasurementSystemKey);
        else Settings.StereoCalibrations[MeasurementSystemKey] = new(left?.SourcePath,right?.SourcePath);
        SaveSettings();
    }

    public (CalibrationProfile? Left,CalibrationProfile? Right) GetStereoCalibration()
    {
        var pair = StereoFiles;
        return (ReadStereoProfile(pair.LeftPath,"左"),ReadStereoProfile(pair.RightPath,"右"));
    }

    internal static CalibrationProfile? ReadStereoProfile(string? path,string side)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var result = CalibrationParser.ParseFile(path,true);
            return result.Profile ?? throw new InvalidDataException("文件不存在或有效频点不足。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            throw new InvalidOperationException($"{side}侧校准文件不可用，请在测量方式中重选或清除。{ex.Message}",ex);
        }
    }
}
