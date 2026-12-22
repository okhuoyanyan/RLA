using System.IO;
using Microsoft.Win32;

namespace EarLab.App.Services;

/// <summary>工程文件保存/载入对话框，供测量相关页面直接使用（设置页不再承担工程保存）。</summary>
public static class ProjectFileDialogs
{
    public static string SafeName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "RLA" : name.Trim();
    }

    /// <summary>返回保存路径；取消返回 null。失败抛出异常，由调用者给出简短提示。</summary>
    public static string? SaveAs(EarLabSession session, bool copy = false)
    {
        var dlg = new SaveFileDialog
        {
            Title = "保存 RLA 工程",
            Filter = "RLA 工程 (*.rla.json)|*.rla.json|旧 RLE 工程 (*.rle.json)|*.rle.json|JSON (*.json)|*.json",
            FileName = SafeName(session.HeadphoneName) + ".rla.json",
            AddExtension = true, DefaultExt = ".rla.json", OverwritePrompt = true
        };
        if (dlg.ShowDialog() != true) return null;
        if (copy) session.SaveCopy(dlg.FileName); else session.SaveProjectTo(dlg.FileName);
        return dlg.FileName;
    }

    /// <summary>返回载入路径；取消返回 null。失败抛出异常。</summary>
    public static string? LoadFrom(EarLabSession session)
    {
        var dlg = new OpenFileDialog
        {
            Title = "载入 RLA 工程",
            Filter = "RLA 工程 (*.rla.json;*.rle.json;*.earlab.json;*.json)|*.rla.json;*.rle.json;*.earlab.json;*.json|所有文件|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return null;
        session.LoadProjectFrom(dlg.FileName);
        return dlg.FileName;
    }
}
