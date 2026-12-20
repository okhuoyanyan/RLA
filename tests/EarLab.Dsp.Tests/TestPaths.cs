using EarLab.Dsp;

namespace EarLab.Dsp.Tests;

internal static class TestPaths
{
    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "data"))) dir = dir.Parent;
            return dir?.FullName ?? throw new DirectoryNotFoundException("找不到仓库 data 目录。");
        }
    }
    public static string Data(params string[] parts) => Path.Combine(new[] { RepoRoot, "data" }.Concat(parts).ToArray());
}
