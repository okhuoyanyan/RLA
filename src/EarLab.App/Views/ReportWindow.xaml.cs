using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using EarLab.App.Services;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class ReportWindow : Window
{
    private HeadphoneInspectionSummary _info;
    private BitmapSource _image;
    private byte[]? _png;

    public ReportWindow(EarLabSession session)
    {
        InitializeComponent();
        AutoOpen.IsChecked = session.Settings.AutoOpenReport;
        AutoOpen.Click += (_,_) =>
        {
            session.Settings.AutoOpenReport = AutoOpen.IsChecked == true;
            session.SaveSettings();
        };
        MaxHeight = SystemParameters.WorkArea.Height;
        _info = TuningReportBuilder.Inspect(session);
        _image = ReportArtwork.Render(_info);
        Preview.Source = _image;
        void SelectGroup(object sender, RoutedEventArgs args)
        {
            _info = TuningReportBuilder.Inspect(session,ReferenceEquals(sender,OverEar),_info.DecayReport);
            _image = ReportArtwork.Render(_info);
            _png = null;
            Preview.Source = _image;
            Status.Text = "已切换" + _info.TargetGroup + "，实测和调音均未改变。";
        }
        InEar.Checked += SelectGroup;
        OverEar.Checked += SelectGroup;
    }

    public byte[] BuildPng()
    {
        if (_png != null) return _png;
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(_image));
        encoder.Save(stream);
        return _png = stream.ToArray();
    }

    public string BuildHtml()
    {
        var title = WebUtility.HtmlEncode(_info.Model + " · 耳机检测报告 · RLA");
        var alt = WebUtility.HtmlEncode(TuningReportBuilder.Describe(_info));
        return $"""
            <!doctype html><html lang="zh-CN"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{title}</title></head><body style="margin:0;background:#070d16;color:white">
            <!--StartFragment--><img width="900" style="display:block;width:100%;max-width:900px;height:auto;margin:auto"
             alt="{alt}" src="data:image/png;base64,{Convert.ToBase64String(BuildPng())}"><!--EndFragment-->
            <pre hidden>{alt}</pre></body></html>
            """;
    }

    internal static string ClipboardHtml(string html)
    {
        const string header = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        int start = string.Format(header,0,0,0,0).Length;
        int Offset(int pos) => start + Encoding.UTF8.GetByteCount(html.AsSpan(0,pos));
        const string marker = "<!--StartFragment-->";
        int from = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        int to = html.IndexOf("<!--EndFragment-->", StringComparison.Ordinal);
        return string.Format(header,start,Offset(html.Length),Offset(from),Offset(to)) + html;
    }

    private void CopyImage(object sender, RoutedEventArgs e) => Copy(false);
    private void CopyHtml(object sender, RoutedEventArgs e) => Copy(true);
    private void Copy(bool html)
    {
        try
        {
            var data = new DataObject();
            if (html)
            {
                var page = BuildHtml();
                data.SetData(DataFormats.Html, ClipboardHtml(page));
                data.SetText(page, TextDataFormat.UnicodeText);
            }
            data.SetImage(_image);
            data.SetData("PNG",new MemoryStream(BuildPng()));
            Clipboard.SetDataObject(data,true);
            Status.Text = html ? "已复制 HTML，粘贴到纯文本编辑器可获取源码。" : "已复制图片";
        }
        catch (Exception ex) { Status.Text = "复制失败，可重试或保存文件。" + ex.Message; }
    }

    private void SavePng(object sender, RoutedEventArgs e) => Save(false);
    private void SaveHtml(object sender, RoutedEventArgs e) => Save(true);
    private void Save(bool html)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                FileName = ProjectFileDialogs.SafeName(_info.Model) + "_RLA",
                Filter = html ? "离线网页 (*.html)|*.html" : "PNG 图片 (*.png)|*.png",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            if (html) File.WriteAllText(dialog.FileName,BuildHtml(),new UTF8Encoding(false));
            else File.WriteAllBytes(dialog.FileName,BuildPng());
            Status.Text = "已保存至 " + dialog.FileName;
        }
        catch (Exception ex) { Status.Text = "未能保存文件。" + ex.Message; }
    }
}
