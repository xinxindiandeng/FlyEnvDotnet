using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FlyEnv.Ui.Shots;

/// <summary>
/// 一张截图的原始像素（BGRA/RGBA，见 <see cref="Format"/>）+ 尺寸。
/// 抽出来是为了让比较逻辑只吃字节，不吃 Bitmap（合成图自证时不需要真实窗口）。
/// </summary>
internal sealed record FramePixels(byte[] Pixels, int Width, int Height, int Stride, PixelFormat Format)
{
    /// <summary>从渲染产物读取像素。</summary>
    /// <param name="bitmap">Avalonia 位图（CaptureRenderedFrame 的返回值）。</param>
    public static FramePixels From(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var size = bitmap.PixelSize;
        var stride = size.Width * 4;
        var buffer = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(
                new PixelRect(0, 0, size.Width, size.Height),
                handle.AddrOfPinnedObject(),
                buffer.Length,
                stride);
        }
        finally
        {
            handle.Free();
        }
        return new FramePixels(buffer, size.Width, size.Height, stride, bitmap.Format ?? PixelFormat.Bgra8888);
    }
}

/// <summary>
/// 比对统计。<see cref="DifferentPixels"/> 只统计"通道差 &gt; 容差"的像素；
/// <see cref="MaxChannelDelta"/> 是全部像素的最大通道差（含未超容差的），用于区分
/// "整屏轻微抗锯齿抖动"与"确实有改动"——只看比例会把前者误判成回归。
/// </summary>
internal readonly record struct FrameStats(
    int Width,
    int Height,
    int TotalPixels,
    int DifferentPixels,
    int MaxChannelDelta,
    int MinX,
    int MinY,
    int MaxX,
    int MaxY)
{
    /// <summary>差异像素占比（0~1）。</summary>
    public double Ratio => TotalPixels == 0 ? 0 : (double)DifferentPixels / TotalPixels;

    /// <summary>是否完全相同（逐字节一致）。</summary>
    public bool Identical => DifferentPixels == 0;

    /// <summary>差异包围盒描述（无差异时为空串）。</summary>
    public string Box => DifferentPixels == 0
        ? "-"
        : $"({MinX},{MinY})-({MaxX},{MaxY}) {MaxX - MinX + 1}x{MaxY - MinY + 1}";

    /// <summary>
    /// 差异像素在包围盒内的密度。整体位移/文字变化是"细条纹 + 低密度"，
    /// 整块变色/元素消失是"高密度"——同样的包围盒面积，成因完全不同，报告要能区分。
    /// </summary>
    public double Density => DifferentPixels == 0
        ? 0
        : (double)DifferentPixels / ((MaxX - MinX + 1) * (MaxY - MinY + 1));

    /// <summary>
    /// 门禁判定：完全一致通过；否则只容忍"极小面积 + 极浅色差"（跨机抗锯齿噪声）。
    /// 任何成块位移、文字变化、颜色改动都会同时越过比例或色差之一，从而被判红。
    /// </summary>
    /// <param name="maxNoiseRatio">允许的噪声面积占比。</param>
    /// <param name="maxNoiseDelta">允许的噪声单通道色差。</param>
    public bool IsAcceptable(double maxNoiseRatio = 0.0005, int maxNoiseDelta = 24)
        => Identical || (Ratio <= maxNoiseRatio && MaxChannelDelta <= maxNoiseDelta);
}

/// <summary>
/// 截图像素比对（无第三方图像库：读像素用 Bitmap.CopyPixels，写差异图用 WriteableBitmap）。
/// </summary>
internal static class FrameDiff
{
    /// <summary>单像素单通道容差：吸收绘制管线末位的舍入差，不掩盖可见改动。</summary>
    public const int ChannelTolerance = 3;

    /// <summary>比较两张同尺寸截图。</summary>
    /// <param name="a">基线像素。</param>
    /// <param name="b">本次像素。</param>
    /// <param name="tolerance">单通道容差。</param>
    public static FrameStats Compare(FramePixels a, FramePixels b, int tolerance = ChannelTolerance)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        // 尺寸变了就不是"像素回归"而是"形态变了"：直接满额差异，并给出双方尺寸。
        if (a.Width != b.Width || a.Height != b.Height)
        {
            return new FrameStats(
                b.Width, b.Height,
                Math.Max(a.Total(), b.Total()),
                Math.Max(a.Total(), b.Total()),
                255, 0, 0, Math.Max(a.Width, b.Width) - 1, Math.Max(a.Height, b.Height) - 1);
        }

        var width = a.Width;
        var height = a.Height;
        // 两张图的 stride 各自可能不同（Bitmap 允许行填充），逐行各用自己的。
        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = -1;
        var maxY = -1;
        var different = 0;
        var maxDelta = 0;

        for (var y = 0; y < height; y++)
        {
            var rowA = y * a.Stride;
            var rowB = y * b.Stride;
            for (var x = 0; x < width; x++)
            {
                var oa = rowA + x * 4;
                var ob = rowB + x * 4;
                var d0 = Math.Abs(a.Pixels[oa] - b.Pixels[ob]);
                var d1 = Math.Abs(a.Pixels[oa + 1] - b.Pixels[ob + 1]);
                var d2 = Math.Abs(a.Pixels[oa + 2] - b.Pixels[ob + 2]);
                var d3 = Math.Abs(a.Pixels[oa + 3] - b.Pixels[ob + 3]);
                var delta = Math.Max(Math.Max(d0, d1), Math.Max(d2, d3));
                if (delta > maxDelta)
                    maxDelta = delta;
                if (delta <= tolerance)
                    continue;

                different++;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
        }

        return different == 0
            ? new FrameStats(width, height, width * height, 0, maxDelta, 0, 0, 0, 0)
            : new FrameStats(width, height, width * height, different, maxDelta, minX, minY, maxX, maxY);
    }

    /// <summary>
    /// 写差异图：原图压暗作底，差异像素标亮红，差异包围盒描边。
    /// 底图压暗（而非纯黑）是为了让"哪里变了"能直接对回界面结构。
    /// </summary>
    /// <param name="path">输出 PNG 路径。</param>
    /// <param name="baseline">基线像素（用于定位差异位置）。</param>
    /// <param name="current">本次截图（差异图以它为准，便于看出改动后的样子）。</param>
    /// <param name="stats">比较结果。</param>
    public static void WriteMarked(string path, FramePixels baseline, FramePixels current, FrameStats stats)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        var width = current.Width;
        var height = current.Height;
        var stride = width * 4;
        var bgra = current.Format == PixelFormat.Bgra8888;
        var output = new byte[stride * height];
        Array.Copy(current.Pixels, output, Math.Min(output.Length, current.Pixels.Length));

        // 压暗 + 降饱和（近似灰度），让红色差异更加醒目。
        for (var i = 0; i + 3 < output.Length; i += 4)
        {
            var c0 = bgra ? output[i + 2] : output[i]; // R
            var c1 = output[i + 1];                   // G
            var c2 = bgra ? output[i] : output[i + 2]; // B
            var luma = (byte)((c0 * 30 + c1 * 59 + c2 * 11) / 100 * 0.45);
            Set(output, i, bgra, luma, luma, luma, 255);
        }

        if (stats.DifferentPixels == 0)
        {
            Save(path, output, width, height, stride, current.Format);
            return;
        }

        // 差异像素标红：位置由与基线的比较决定（不能拿本次图自比，那永远是 0 差异）。
        var sameSize = baseline.Width == width && baseline.Height == height;
        for (var y = 0; sameSize && y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var off = y * stride + x * 4;
                var ob = y * baseline.Stride + x * 4;
                if (MaxDelta(baseline.Pixels, ob, current.Pixels, off) <= ChannelTolerance)
                    continue;
                Set(output, off, bgra, 235, 40, 40, 255);
            }
        }

        DrawBox(output, width, height, stride, bgra, stats, (byte)250, (byte)200, (byte)40);
        Save(path, output, width, height, stride, current.Format);
    }

    private static void DrawBox(byte[] buffer, int width, int height, int stride, bool bgra, FrameStats stats, byte r, byte g, byte b)
    {
        var x0 = Math.Max(0, stats.MinX - 2);
        var y0 = Math.Max(0, stats.MinY - 2);
        var x1 = Math.Min(width - 1, stats.MaxX + 2);
        var y1 = Math.Min(height - 1, stats.MaxY + 2);

        for (var x = x0; x <= x1; x++)
        {
            Set(buffer, y0 * stride + x * 4, bgra, r, g, b, 255);
            Set(buffer, y1 * stride + x * 4, bgra, r, g, b, 255);
        }
        for (var y = y0; y <= y1; y++)
        {
            Set(buffer, y * stride + x0 * 4, bgra, r, g, b, 255);
            Set(buffer, y * stride + x1 * 4, bgra, r, g, b, 255);
        }
    }

    private static void Set(byte[] buffer, int offset, bool bgra, byte r, byte g, byte b, byte a)
    {
        if (bgra)
        {
            buffer[offset] = b;
            buffer[offset + 1] = g;
            buffer[offset + 2] = r;
        }
        else
        {
            buffer[offset] = r;
            buffer[offset + 1] = g;
            buffer[offset + 2] = b;
        }
        buffer[offset + 3] = a;
    }

    private static int MaxDelta(byte[] a, int oa, byte[] b, int ob)
        => Math.Max(
            Math.Max(Math.Abs(a[oa] - b[ob]), Math.Abs(a[oa + 1] - b[ob + 1])),
            Math.Max(Math.Abs(a[oa + 2] - b[ob + 2]), Math.Abs(a[oa + 3] - b[ob + 3])));

    private static void Save(string path, byte[] pixels, int width, int height, int stride, PixelFormat format)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), format, AlphaFormat.Opaque);
        using (var frame = bitmap.Lock())
        {
            for (var y = 0; y < height; y++)
                Marshal.Copy(pixels, y * stride, IntPtr.Add(frame.Address, y * frame.RowBytes), Math.Min(stride, frame.RowBytes));
        }
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static int Total(this FramePixels frame) => frame.Width * frame.Height;
}
