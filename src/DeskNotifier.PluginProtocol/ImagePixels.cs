using System.IO.Compression;

namespace DeskNotifier.PluginProtocol;

/// <summary>
/// 解開之後的圖片，只有寬、高和像素。插件執行程式在沙箱裡解開圖檔，主程式只收這個，
/// 圖檔裡藏了攻擊程式也碰不到主程式。
/// </summary>
/// <param name="Width">寬，1 到 <see cref="MediaLimits.MaxWidth"/>。</param>
/// <param name="Height">高，1 到 <see cref="MediaLimits.MaxHeight"/>。</param>
/// <param name="Packed">壓縮過的像素，最多 <see cref="MediaLimits.MaxPackedBytes"/>。</param>
public sealed record ImagePixels(int Width, int Height, byte[] Packed)
{
    private const int Channels = 3;

    /// <summary>壓縮像素。每一列先減掉上一列，截圖這種上下很像的圖會小很多。</summary>
    /// <param name="colors">從左上角開始一列一列排，每個像素是藍、綠、紅，沒有透明度。</param>
    /// <exception cref="ArgumentException">長度不是 <c>width * height * 3</c>。</exception>
    public static ImagePixels Pack(ReadOnlySpan<byte> colors, int width, int height)
    {
        if (width <= 0 || height <= 0 || colors.Length != (long)width * height * Channels) throw new ArgumentException("像素的長度和寬高對不起來。", nameof(colors));

        var stride = width * Channels;
        var row = new byte[stride];
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                var current = colors.Slice(y * stride, stride);
                var above = y == 0 ? default : colors.Slice((y - 1) * stride, stride);
                for (var x = 0; x < stride; x++) row[x] = (byte)(current[x] - (y == 0 ? 0 : above[x]));
                zip.Write(row);
            }
        }

        return new ImagePixels(width, height, packed.ToArray());
    }

    /// <summary>還原成像素。</summary>
    /// <returns>
    /// 每個像素 4 bytes：藍、綠、紅、255。寬高超過上限、和內容對不起來，或壓縮壞掉的話是 null。
    /// 只讀寬高需要的長度，所以很小卻能解開成好幾 GB 的內容不會用掉記憶體。
    /// </returns>
    public byte[]? Unpack()
    {
        if (Width is < 1 or > MediaLimits.MaxWidth || Height is < 1 or > MediaLimits.MaxHeight || Packed is not { Length: > 0 and <= MediaLimits.MaxPackedBytes }) return null;

        try
        {
            using var zip = new ZLibStream(new MemoryStream(Packed, writable: false), CompressionMode.Decompress);

            // 先確認讀得到第一列，才配置整張圖的記憶體
            var row = new byte[Width * Channels];
            zip.ReadExactly(row);
            var above = new byte[row.Length];
            var pixels = new byte[Width * Height * 4];
            for (var y = 0; ; )
            {
                for (var x = 0; x < row.Length; x++) row[x] += above[x];
                for (var x = 0; x < Width; x++)
                {
                    var to = ((y * Width) + x) * 4;
                    (pixels[to], pixels[to + 1], pixels[to + 2], pixels[to + 3]) = (row[x * 3], row[(x * 3) + 1], row[(x * 3) + 2], 255);
                }

                if (++y == Height) break;
                (row, above) = (above, row);
                zip.ReadExactly(row);
            }

            return zip.ReadByte() < 0 ? pixels : null;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>只有寬高。</summary>
    public override string ToString() => $"ImagePixels（{Width}x{Height}）";
}
