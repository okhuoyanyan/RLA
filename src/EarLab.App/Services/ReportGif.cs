using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EarLab.App.Services;

internal static class ReportGif
{
    internal static byte[] Encode(IReadOnlyList<BitmapSource> pages, int delayCentiseconds = 480)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("至少需要一页报告。", nameof(pages));
        if (delayCentiseconds is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(delayCentiseconds));
        foreach (var page in pages)
        {
            ArgumentNullException.ThrowIfNull(page);
            if (page.PixelWidth != pages[0].PixelWidth || page.PixelHeight != pages[0].PixelHeight ||
                page.PixelWidth > ushort.MaxValue || page.PixelHeight > ushort.MaxValue)
                throw new ArgumentException("GIF 各页尺寸必须一致，且宽高不能超过 65535 像素。", nameof(pages));
        }

        // WPF 的 GIF 编码器会丢弃逐帧延时。保留它写出的局部色表和 LZW 数据，
        // 由这里统一写入 GIF89a 的循环扩展和各页的图形控制扩展。
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("GIF89a"u8);
        writer.Write((ushort)pages[0].PixelWidth);
        writer.Write((ushort)pages[0].PixelHeight);
        writer.Write(new byte[] { 0x70, 0, 0, 0x21, 0xff, 11 });
        writer.Write("NETSCAPE2.0"u8);
        writer.Write(new byte[] { 3, 1, 0, 0, 0 });
        foreach (var page in pages)
        {
            var encoder = new GifBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(IndexedPage(page)));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var gif = stream.GetBuffer().AsSpan(0, checked((int)stream.Length));
            // 不设置全局色表时，WIC 在 13 字节文件头之后直接写入带局部色表的图像。
            if ((gif[10] & 0x80) != 0 || gif[13] != 0x2c || (gif[22] & 0x80) == 0 || gif[^1] != 0x3b)
                throw new InvalidDataException("系统 GIF 编码器未生成独立的报告页色表。");
            writer.Write(new byte[] { 0x21, 0xf9, 4, 4 });
            writer.Write((ushort)delayCentiseconds);
            writer.Write((ushort)0);
            writer.Write(gif[13..^1]);
        }
        writer.Write((byte)0x3b);
        return output.ToArray();
    }

    // 每帧独立分配 256 色。按原色计数，不加抖动，避免在字边和深色背景产生难压缩的噪点。
    private static BitmapSource IndexedPage(BitmapSource page)
    {
        int w = page.PixelWidth, h = page.PixelHeight;
        var pixels = new int[checked(w * h)];
        if (page.Format != PixelFormats.Pbgra32 && page.Format != PixelFormats.Bgra32)
            page = new FormatConvertedBitmap(page, PixelFormats.Bgra32, null, 0);
        page.CopyPixels(pixels, w * 4, 0);
        var counts = new Dictionary<int, int>();
        foreach (int rgb in pixels) counts[rgb] = counts.GetValueOrDefault(rgb) + 1;

        var colors = counts.Keys.ToArray();
        var boxes = new PriorityQueue<(int Start, int Length, int Shift), double>();
        void AddBox(int start, int length)
        {
            int range = 0, shift = 0, population = 0;
            foreach (int color in colors.AsSpan(start, length)) population += counts[color];
            for (int channel = 0; channel <= 16; channel += 8)
            {
                int min = 255, max = 0;
                foreach (int color in colors.AsSpan(start, length))
                {
                    int value = (color >> channel) & 255;
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                }
                if (max - min > range) (range, shift) = (max - min, channel);
            }
            // 兼顾色差和面积，避免背景占满色表后细线失色。
            boxes.Enqueue((start, length, shift), -range * range * Math.Sqrt(population));
        }
        AddBox(0, colors.Length);
        while (boxes.Count < 256 && boxes.TryPeek(out _, out var priority) && priority < 0)
        {
            var (start, length, shift) = boxes.Dequeue();
            var span = colors.AsSpan(start, length);
            int Channel(int color) => (color >> shift) & 255;
            span.Sort((a, b) => Channel(a) - Channel(b));
            int midpoint = (Channel(span[0]) + Channel(span[^1])) / 2;
            int cut = 1;
            while (Channel(span[cut]) <= midpoint) cut++;
            AddBox(start, cut);
            AddBox(start + cut, length - cut);
        }

        var palette = new List<Color>();
        while (boxes.TryDequeue(out var box, out _))
        {
            long r = 0, g = 0, b = 0, total = 0;
            foreach (int color in colors.AsSpan(box.Start, box.Length))
            {
                long n = counts[color];
                r += ((color >> 16) & 255) * n;
                g += ((color >> 8) & 255) * n;
                b += (color & 255) * n;
                total += n;
                counts[color] = palette.Count;
            }
            byte Mean(long sum) => (byte)((sum + total / 2) / total);
            palette.Add(Color.FromRgb(Mean(r), Mean(g), Mean(b)));
        }
        var indices = new byte[pixels.Length];
        for (int i = 0; i < indices.Length; i++) indices[i] = (byte)counts[pixels[i]];
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Indexed8, new BitmapPalette(palette), indices, w);
    }
}
