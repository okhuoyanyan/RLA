using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EarLab.App.Services;

namespace EarLab.App.Tests;

public sealed class ReportGifClipboardTests
{
    private static byte[] Animation(int delay = 100)
    {
        BitmapSource Page(int color) =>
            BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new[] { color }, 4);
        return ReportGif.Encode([Page(-1), Page(-65536)], delay);
    }

    private static Task RunSta(Func<string, Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test(Directory.CreateTempSubdirectory("RLA-GifTests-").FullName);
                    done.SetResult();
                }
                catch (Exception error) { done.SetException(error); }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static string FilePath(DataObject data)
    {
        Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
        Assert.Equal([DataFormats.FileDrop], data.GetFormats(false));
        Assert.False(data.ContainsImage());
        Assert.False(data.GetDataPresent("PNG"));
        return Assert.Single(Assert.IsType<string[]>(data.GetData(DataFormats.FileDrop, false)));
    }

    [Fact]
    public Task FileDropPreservesBothFramesAndReusesIdenticalFiles() => RunSta(async root =>
    {
        var gif = Animation();
        var copies = await Task.WhenAll(ReportGifClipboard.PrepareAsync(gif, "耳机", root),
            ReportGifClipboard.PrepareAsync(gif, "耳机", root));
        string first = FilePath(copies[0]);
        Assert.Equal(first, FilePath(copies[1]));
        Assert.Equal(first, FilePath(await ReportGifClipboard.PrepareAsync(gif, "耳机", root)));
        var other = Animation(200);
        string second = FilePath(await ReportGifClipboard.PrepareAsync(other, "耳机", root));
        Assert.NotEqual(first, second);
        Assert.Equal(2, Directory.GetFiles(root).Length);
        Assert.Equal(other, File.ReadAllBytes(second));
        Assert.Equal(gif, File.ReadAllBytes(first));
        using var stream = File.OpenRead(first);
        Assert.Equal(2, new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count);
    });

    [Fact]
    public Task FileNamesStayInCache() => RunSta(async root =>
    {
        foreach (var model in new[] { "CON", "NUL.txt", "... ", @"..\..\C:/耳机*?|<>", new string('声', 59) + "🎧" })
        {
            string path = FilePath(await ReportGifClipboard.PrepareAsync(Animation(), model, root));
            Assert.Equal(root, Path.GetDirectoryName(path));
            Assert.Equal(".gif", Path.GetExtension(path));
            Assert.True(File.Exists(path));
            if (model.Contains("耳机")) Assert.Contains("耳机", Path.GetFileName(path));
        }
    });

    [Fact]
    public Task RejectsBrokenInputAndPropagatesWriteFailures() => RunSta(async root =>
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => ReportGifClipboard.PrepareAsync(null!, "", root));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReportGifClipboard.PrepareAsync(Animation()[..^1], "", root));
        Assert.Empty(Directory.GetFiles(root));
        string file = FilePath(await ReportGifClipboard.PrepareAsync(Animation(), "", root));
        await Assert.ThrowsAnyAsync<IOException>(() => ReportGifClipboard.PrepareAsync(Animation(), "", file));
    });
}
