using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EarLab.App.Services;

namespace EarLab.App.Tests;

public sealed class ReportGifTests
{
    private static BitmapSource Page(int[] pixels, int width = 1) =>
        BitmapSource.Create(width, pixels.Length / width, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);

    private static int[] DecodePixels(BitmapSource frame)
    {
        var pixels = new int[frame.PixelWidth * frame.PixelHeight];
        new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, frame.PixelWidth * 4, 0);
        return pixels;
    }

    [Theory]
    [InlineData(480)]
    [InlineData(137)]
    public void FramesKeepOrderDelayAndInfiniteLoop(int delay)
    {
        int[] colors = [unchecked((int)0xff62f6dc), unchecked((int)0xffffd288), unchecked((int)0xfff3f8ff)];
        var pages = colors.Select(c => Page([c])).ToArray();
        byte[] gif = delay == 480 ? ReportGif.Encode(pages) : ReportGif.Encode(pages, delay);
        Assert.True(gif.AsSpan().StartsWith("GIF89a"u8));
        int pos = gif.AsSpan().IndexOf("NETSCAPE2.0"u8);
        Assert.True(pos >= 16);
        Assert.Equal(new byte[] { 0x21, 0xff, 11 }, gif[(pos-3)..pos]);
        Assert.Equal(new byte[] { 3, 1, 0, 0, 0 }, gif[(pos+11)..(pos+16)]);
        using var stream = new MemoryStream(gif);
        var frames = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        Assert.Equal(colors.Length, frames.Count);
        for (int i = 0; i < frames.Count; i++)
        {
            Assert.Equal(colors[i], Assert.Single(DecodePixels(frames[i])));
            var metadata = Assert.IsType<BitmapMetadata>(frames[i].Metadata);
            Assert.Equal((ushort)delay, metadata.GetQuery("/grctlext/Delay"));
        }
    }

    [Fact]
    public void DarkGradientAndFineAccentsSurviveQuantization()
    {
        const int w = 256;
        var pixels = new int[w * w];
        for (int y = 0; y < w; y++)
            for (int x = 0; x < w; x++)
                pixels[y * w + x] = unchecked((int)0xff090f1b) + ((y / 16) << 16) + ((x / 5) << 8) + (x + y) / 10;
        for (int x = 0; x < w; x++)
        {
            pixels[x] = unchecked((int)0xfff3f8ff);
            pixels[w + x] = unchecked((int)0xff62f6dc);
            pixels[2 * w + x] = unchecked((int)0xffffd288);
        }
        var page = Page(pixels, w);
        using var stream = new MemoryStream(ReportGif.Encode([page, page]));
        var frames = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        Assert.Equal(2, frames.Count);
        int[] actual = DecodePixels(frames[1]);
        Assert.Equal(pixels[..(3*w)], actual[..(3*w)]);
        for (int i = 3*w; i < pixels.Length; i++)
            for (int shift = 0; shift < 24; shift += 8)
                Assert.InRange(Math.Abs(((pixels[i] >> shift) & 255) - ((actual[i] >> shift) & 255)), 0, 5);
    }

    [Fact]
    public void RejectsInvalidInputs()
    {
        var page = Page([-1]);
        Assert.Throws<ArgumentNullException>(() => ReportGif.Encode(null!));
        Assert.Throws<ArgumentNullException>(() => ReportGif.Encode([page, null!]));
        Assert.Throws<ArgumentException>(() => ReportGif.Encode([]));
        Assert.Throws<ArgumentException>(() => ReportGif.Encode([page, Page([-1, -1])]));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReportGif.Encode([page], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReportGif.Encode([page], 65536));
    }
}
