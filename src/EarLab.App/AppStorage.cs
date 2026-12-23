using System.IO;

namespace EarLab.App;

// 预览包在独立目录中保存项目、设备偏好和录音，可以与已有正式版并存。
internal static class AppStorage
{
#if RLA_PREVIEW
    private const string FolderName = "RLA-Preview-111";
    public const string VersionLabel = "RLA 1.1.1 测量预览版 3";
#else
    private const string FolderName = "RLA";
    public const string VersionLabel = "RLA 1.1.1";
#endif
    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);
}
