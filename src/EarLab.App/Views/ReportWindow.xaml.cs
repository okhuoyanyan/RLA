using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using EarLab.App.Services;
using EarLab.Dsp;
using Microsoft.Win32;

namespace EarLab.App.Views;

public partial class ReportWindow : Window
{
    private HeadphoneInspectionSummary _info;
    private Lazy<string> _eqSection;
    private BitmapSource _image;
    private byte[]? _png;
    private byte[]? _gif;
    private BitmapSource[]? _pages;
    private int _page;
    private bool _encoding;
    private bool _closed;
    private readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval=TimeSpan.FromSeconds(4.8) };
    private BitmapSource[] Pages => _pages ??= ReportArtwork.Pages(_info);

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
        _eqSection = ReportEq.Capture(session, _info);
        _image = ReportArtwork.Render(_info);
        Preview.Source = _image;
        _timer.Tick += (_,_) =>
        {
            _page=(_page+1)%Pages.Length;
            ShowSlide();
        };
        Closed += (_,_)=>{ _closed=true; _timer.Stop(); };
        LongView.Checked += (_,_)=>SelectView();
        DataView.Checked += (_,_)=>SelectView();
        GifView.Checked += (_,_)=>SelectView();
        SelectView();
        void SelectGroup(object sender, RoutedEventArgs args)
        {
            _info = TuningReportBuilder.Inspect(session,ReferenceEquals(sender,OverEar));
            _eqSection = ReportEq.Capture(session, _info);
            _image = ReportArtwork.Render(_info);
            _png = null;
            _gif = null;
            _pages = null;
            SelectView();
            Preview.Source = _image;
            if (_info.TargetCurve != null)
                Status.Text = "已切换" + _info.TargetGroup + "，已更新曲线对照与解读，原机实测和播放 EQ 不变。";
        }
        InEar.Checked += SelectGroup;
        OverEar.Checked += SelectGroup;
    }

    private void ShowSlide()
    {
        Slide.Source=Pages[_page];
        PageInfo.Text=$"第 {_page+1} / {Pages.Length} 页   ·   每页 4.8 秒";
    }

    private void SelectView()
    {
        _timer.Stop();
        bool canAnimate=ReportArtwork.PageCount(_info)>1;
        UpdateGifActions();
        GifView.IsEnabled=canAnimate;
        if (!canAnimate && GifView.IsChecked==true) LongView.IsChecked=true;
        bool animate=GifView.IsChecked==true;
        bool detail=DataView.IsChecked==true;
        Slide.Source=null;
        Slide.Visibility=animate ? Visibility.Visible : Visibility.Collapsed;
        LongScroll.Visibility=animate || detail ? Visibility.Collapsed : Visibility.Visible;
        DetailsScroll.Visibility=detail ? Visibility.Visible : Visibility.Collapsed;
        PageInfo.Text=detail ? "HTML 含完整数据，可离线查看" : "PNG 长图   ·   宽 1800 像素";
        if (animate)
        {
            _page=0;
            ShowSlide();
            Status.Text="点击「复制 GIF」后粘贴到聊天窗口。「复制长图」只复制静态图片。";
            _timer.Start();
        }
        else if (detail)
        {
            Details.Document=ReportDetails.Document(_info);
            DetailsScroll.ScrollToTop();
            Status.Text="可选中并复制数据。保存 HTML 可查看分频段对比表。";
        }
        else
        {
            LongScroll.ScrollToTop();
            Status.Text=canAnimate ? "「复制长图」分享静态图片，「复制 GIF」分享轮播动图。" : "当前报告没有足够的内容生成轮播动图。";
        }
        if (_info.HasAny && _info.MeasuredRigKind == RigKind.Unknown)
            Status.Text = "旧记录或未标注的测量仅展示原机数据。可在「硬件设置 → 人工耳档案」逐耳补标。";
    }

    private void UpdateGifActions()
    {
        GifCopy.IsEnabled=GifSave.IsEnabled=!_encoding && ReportArtwork.PageCount(_info)>1;
        ImageCopy.IsEnabled=HtmlCopy.IsEnabled=!_encoding;
    }

    private async void CopyGif(object sender, RoutedEventArgs e) => await ExportGifAsync(null);

    private async void SaveGif(object sender, RoutedEventArgs e)
    {
        if (_encoding || ReportArtwork.PageCount(_info)<2) return;
        var dialog=new SaveFileDialog
        {
            FileName=ProjectFileDialogs.SafeName(_info.Model)+"_RLA",
            Filter="GIF 轮播图 (*.gif)|*.gif",DefaultExt=".gif", OverwritePrompt=true
        };
        if (dialog.ShowDialog(this)!=true) return;
        await ExportGifAsync(dialog.FileName);
    }

    private async Task ExportGifAsync(string? path)
    {
        if (_closed || _encoding || ReportArtwork.PageCount(_info)<2) return;
        _encoding=true;
        UpdateGifActions();
        var snapshot=_info;
        try
        {
            Status.Text="正在生成 GIF 轮播图…";
            var pages=Pages;
            var gif=_gif ?? await Task.Run(()=>ReportGif.Encode(pages));
            if (ReferenceEquals(snapshot,_info)) _gif=gif;
            if (path!=null)
            {
                await File.WriteAllBytesAsync(path,gif);
                if (ReferenceEquals(snapshot,_info)) Status.Text=$"已保存 {pages.Length} 页 GIF 至 {path}";
                return;
            }
            // 交给聊天软件完整的文件，避免粘贴时被当作静态位图。换参考或关窗后不再写剪贴板。
            if (_closed || !ReferenceEquals(snapshot,_info)) return;
            var data=await ReportGifClipboard.PrepareAsync(gif,snapshot.Model);
            if (_closed || !ReferenceEquals(snapshot,_info)) return;
            Clipboard.SetDataObject(data,true);
            Status.Text=$"已复制 {pages.Length} 页 GIF 文件，可在 QQ 或文件夹中按 Ctrl+V 粘贴。";
        }
        catch(Exception ex)
        {
            if (ReferenceEquals(snapshot,_info))
                Status.Text=(path==null ? "复制动图失败，可重试或选择「保存 GIF」。" : "未能保存动图。")+ex.Message;
        }
        finally
        {
            _encoding=false;
            UpdateGifActions();
        }
    }

    public byte[] BuildPng()
    {
        return _png ??= EncodePng(_image);
    }

    internal static byte[] EncodePng(BitmapSource image)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        return stream.ToArray();
    }

    public string BuildHtml() => BuildHtml(_info,BuildPng(),_eqSection.Value);

    internal static string BuildHtml(HeadphoneInspectionSummary summary,byte[] png,string eqSection = "")
    {
        var title = WebUtility.HtmlEncode(summary.Model + " · 耳机检测报告 · RLA");
        var alt = WebUtility.HtmlEncode(TuningReportBuilder.Describe(summary));
        return $"""
            <!doctype html><html lang="zh-CN"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{title}</title></head><body style="margin:0;background:#070d16;color:white">
            <!--StartFragment--><img width="900" style="display:block;width:100%;max-width:900px;height:auto;margin:auto"
             alt="{alt}" src="data:image/png;base64,{Convert.ToBase64String(png)}">
            {ReportDetails.Html(summary)}{eqSection}<!--EndFragment-->
            </body></html>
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
    private async void CopyHtml(object sender, RoutedEventArgs e) => await ExportHtmlAsync(true);
    private async void SaveHtml(object sender, RoutedEventArgs e) => await ExportHtmlAsync(false);
    private async Task ExportHtmlAsync(bool copy)
    {
        if (_encoding || _closed) return;
        var snapshot = _eqSection;
        _encoding = true;
        UpdateGifActions();
        try
        {
            Status.Text = "正在根据双耳原始实测生成 HTML…";
            await Task.Run(() => snapshot.Value);
            if (_closed || snapshot != _eqSection) return;
            if (copy) Copy(true);
            else
            {
                Status.Text = "HTML 已生成，请选择保存位置。";
                Save(true);
            }
        }
        catch (Exception ex) { Status.Text = "生成 HTML 失败。" + ex.Message; }
        finally { _encoding = false; UpdateGifActions(); }
    }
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
            Status.Text = html ? "已复制 HTML，粘贴到纯文本编辑器可获取源码。" : "已复制静态长图。";
        }
        catch (Exception ex) { Status.Text = "复制失败，可重试或保存文件。" + ex.Message; }
    }

    private void SavePng(object sender, RoutedEventArgs e) => Save(false);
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
