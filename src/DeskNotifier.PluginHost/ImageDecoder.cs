using DeskNotifier.PluginProtocol;
using SkiaSharp;

namespace DeskNotifier.PluginHost;

/// <summary>
/// 解開別人給的圖檔，縮小，變成像素。只能在沙箱裡的插件執行程式做：圖檔的格式很複雜，解圖的函式庫以前出過
/// 「打開圖片就能執行程式」的漏洞，主程式中招的話全部的密碼都拿得到。
/// </summary>
internal static class ImageDecoder
{
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <returns>像素，和圖檔真正的格式（副檔名）。不是 PNG、JPEG、GIF、WebP，壞掉，或太大，都是 null。會動的只有第一格。</returns>
    public static (ImagePixels Pixels, string Extension)? Decode(ReadOnlySpan<byte> file)
    {
        using var data = SKData.CreateCopy(file);
        using var codec = SKCodec.Create(data);
        if (codec is not { EncodedFormat: SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Gif or SKEncodedImageFormat.Webp, Info: { Width: > 0, Height: > 0 } stored }) return null;
        if ((long)stored.Width * stored.Height > MediaLimits.MaxSourcePixels) return null;

        using var full = new SKBitmap(new SKImageInfo(stored.Width, stored.Height, SKColorType.Bgra8888, SKAlphaType.Premul));

        // 檔案少了結尾的，前面還是看得到
        if (codec.GetPixels(full.Info, full.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
        using var image = SKImage.FromBitmap(full);

        // 手機直著拍的照片存成橫的，另外寫要怎麼轉
        var isTurned = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (width, height) = isTurned ? (stored.Height, stored.Width) : (stored.Width, stored.Height);
        for (var scale = Math.Min(1, Math.Min((double)MediaLimits.MaxWidth / width, (double)MediaLimits.MaxHeight / height)); ; scale *= 0.8)
        {
            var packed = Draw(image, codec.EncodedOrigin, isTurned, Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));

            // 雜訊很多的照片壓不下去，再縮小一點
            if (packed.Packed.Length <= MediaLimits.MaxPackedBytes) return (packed, codec.EncodedFormat == SKEncodedImageFormat.Jpeg ? "jpg" : codec.EncodedFormat.ToString().ToLowerInvariant());
        }
    }

    private static ImagePixels Draw(SKImage image, SKEncodedOrigin origin, bool isTurned, int width, int height)
    {
        using var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(target))
        {
            // 透明的截圖多半是黑字，深色外觀底下要看得到
            canvas.Clear(SKColors.White);
            canvas.Concat(TurnedTo(origin, width, height));
            canvas.DrawImage(image, isTurned ? new SKRect(0, 0, height, width) : new SKRect(0, 0, width, height), Smooth);
        }

        var pixels = target.GetPixelSpan();
        var colors = new byte[width * height * 3];
        for (int from = 0, to = 0, y = 0; y < height; y++)
        {
            from = y * target.RowBytes;
            for (var x = 0; x < width; x++, from += 4, to += 3) (colors[to], colors[to + 1], colors[to + 2]) = (pixels[from], pixels[from + 1], pixels[from + 2]);
        }

        return ImagePixels.Pack(colors, width, height);
    }

    // 八種方向各自要怎麼翻、怎麼轉，width 和 height 是轉好之後的
    private static SKMatrix TurnedTo(SKEncodedOrigin origin, int width, int height) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, width, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, width, -1, 0, height, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, height, 0, 0, 1),
        _ => SKMatrix.Identity,
    };
}
