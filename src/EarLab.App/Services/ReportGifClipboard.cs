using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace EarLab.App.Services;

internal static class ReportGifClipboard
{
    private static readonly Lock CacheLock = new();

    internal static async Task<DataObject> PrepareAsync(byte[] gif, string model, string? cacheRoot = null)
    {
        ArgumentNullException.ThrowIfNull(gif);
        if (gif.Length < 14 || !gif.AsSpan().StartsWith("GIF89a"u8) || gif[^1] != 0x3b)
            throw new InvalidDataException("报告 GIF 数据不完整。");

        var root = cacheRoot ?? Path.Combine(Path.GetTempPath(), "RLA", "ReportGif");
        string path = await Task.Run(() =>
        {
            lock (CacheLock) return Store(gif, model, root);
        });
        // 仅提供文件，避免接收程序优先选中静态位图。关闭报告窗口后，原文件仍可用于粘贴。
        var data = new DataObject();
        data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
        return data;
    }

    private static string Store(byte[] gif, string model, string root)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((model ?? "").Take(60).Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        if (name.Length > 0 && char.IsHighSurrogate(name[^1])) name = name[..^1];
        name = name.Trim(' ', '.', '_');
        string title = name.Length == 0 ? "RLA 报告" : $"RLA 报告 - {name}";
        string hash = Convert.ToHexString(SHA256.HashData(gif))[..16];
        var folder = Directory.CreateDirectory(root);
        for (int i = 0; ; i++)
        {
            var suffix = i == 0 ? "" : $"-{i}";
            var path = Path.Combine(folder.FullName, $"{title}-{hash}{suffix}.gif");
            if (File.Exists(path))
            {
                var existing = new FileInfo(path);
                if (existing.LinkTarget == null && existing.Length == gif.Length &&
                    File.ReadAllBytes(path).AsSpan().SequenceEqual(gif)) return path;
                continue;
            }

            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(gif);
            return path;
        }
    }
}
