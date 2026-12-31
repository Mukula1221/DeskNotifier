using DeskNotifier.PluginHost;
using DeskNotifier.PluginProtocol;
using SkiaSharp;

namespace DeskNotifier.Core.Tests;

public class ImageDecoderTests
{
    // 左上角四分之一是紅的，其他是藍的，轉錯方向看得出來
    private static SKBitmap Corner(int width, int height, SKColor? rest = null)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++) bitmap.SetPixel(x, y, x < width / 2 && y < height / 2 ? SKColors.Red : rest ?? SKColors.Blue);
        }

        return bitmap;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using (bitmap)
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(format, 100)) return data.ToArray();
    }

    private static (int Blue, int Green, int Red) At(ImagePixels image, double x, double y)
    {
        var pixels = image.Unpack()!;
        var at = (((int)(image.Height * y) * image.Width) + (int)(image.Width * x)) * 4;
        return (pixels[at], pixels[at + 1], pixels[at + 2]);
    }

    private static void ExpectRed((int Blue, int Green, int Red) color) => Assert.True(color.Red > 200 && color.Blue < 60, $"{color} 不是紅的");

    private static void ExpectBlue((int Blue, int Green, int Red) color) => Assert.True(color.Blue > 200 && color.Red < 60, $"{color} 不是藍的");

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void SupportedFormats_AreDecoded(SKEncodedImageFormat format)
    {
        var decoded = ImageDecoder.Decode(Encode(Corner(80, 40), format))!.Value;
        var image = decoded.Pixels;

        Assert.Equal((80, 40), (image.Width, image.Height));
        ExpectRed(At(image, 0.25, 0.25));
        ExpectBlue(At(image, 0.75, 0.75));
        Assert.Equal(format switch { SKEncodedImageFormat.Png => "png", SKEncodedImageFormat.Jpeg => "jpg", _ => "webp" }, decoded.Extension);
    }

    // Skia 不會寫 GIF，這是一張 2x1、有兩格的動畫，第一格左紅右藍
    [Fact]
    public void AnimatedGif_ShowsTheFirstFrame()
    {
        byte[] gif =
        [
            .. "GIF89a"u8, 2, 0, 1, 0, 0x80, 0, 0, 255, 0, 0, 0, 0, 255,
            0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 2, 0, 1, 0, 0, 2, 2, 0x44, 0x0A, 0,
            0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 2, 0, 1, 0, 0, 2, 2, 0x4C, 0x0A, 0, 0x3B,
        ];

        var image = ImageDecoder.Decode(gif)!.Value.Pixels;

        Assert.Equal((2, 1), (image.Width, image.Height));
    }

    [Theory]
    [InlineData(3838, 2050, 1920, 1026)]
    [InlineData(500, 8000, 250, 4000)]
    [InlineData(1920, 100, 1920, 100)]
    public void BigImages_AreMadeSmaller(int width, int height, int expectedWidth, int expectedHeight)
    {
        var image = ImageDecoder.Decode(Encode(Corner(width, height)))!.Value.Pixels;

        Assert.Equal((expectedWidth, expectedHeight), (image.Width, image.Height));
        ExpectRed(At(image, 0.25, 0.25));
        ExpectBlue(At(image, 0.25, 0.75));
    }

    // 深色外觀底下，透明的地方要是白的，黑字才看得到
    [Fact]
    public void Transparency_BecomesWhite()
    {
        var image = ImageDecoder.Decode(Encode(Corner(80, 40, SKColors.Transparent)))!.Value.Pixels;

        ExpectRed(At(image, 0.25, 0.25));
        Assert.Equal((255, 255, 255), At(image, 0.75, 0.75));
    }

    // 手機直著拍的照片，檔案裡是橫的，另外寫要轉幾度
    [Theory]
    [InlineData(1, 80, 40, 0.25, 0.25)]
    [InlineData(2, 80, 40, 0.75, 0.25)]
    [InlineData(3, 80, 40, 0.75, 0.75)]
    [InlineData(4, 80, 40, 0.25, 0.75)]
    [InlineData(5, 40, 80, 0.25, 0.25)]
    [InlineData(6, 40, 80, 0.75, 0.25)]
    [InlineData(7, 40, 80, 0.75, 0.75)]
    [InlineData(8, 40, 80, 0.25, 0.75)]
    public void Photos_AreTurnedTheRightWay(int orientation, int width, int height, double redX, double redY)
    {
        var jpeg = Encode(Corner(80, 40), SKEncodedImageFormat.Jpeg);
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, .. "MM\0*"u8, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];

        var image = ImageDecoder.Decode([.. jpeg[..2], .. exif, .. jpeg[2..]])!.Value.Pixels;

        Assert.Equal((width, height), (image.Width, image.Height));
        ExpectRed(At(image, redX, redY));
        ExpectBlue(At(image, 1 - redX, 1 - redY));
    }

    // 壓不下去的照片，要再縮小到送得出去
    [Fact]
    public void Noise_IsMadeSmaller_UntilItFits()
    {
        var bitmap = new SKBitmap(new SKImageInfo(1920, 1200, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var noise = new byte[1920 * 1200 * 4];
        new Random(1).NextBytes(noise);
        System.Runtime.InteropServices.Marshal.Copy(noise, 0, bitmap.GetPixels(), noise.Length);

        var image = ImageDecoder.Decode(Encode(bitmap))!.Value.Pixels;

        Assert.InRange(image.Packed.Length, 1, MediaLimits.MaxPackedBytes);
        Assert.InRange(image.Width, 600, 1919);
        Assert.InRange((double)image.Width / image.Height, 1.59, 1.61);
        Assert.NotNull(image.Unpack());
    }

    [Fact]
    public void OtherFiles_AreNull()
    {
        var png = Encode(Corner(80, 40));

        Assert.Null(ImageDecoder.Decode([]));
        Assert.Null(ImageDecoder.Decode("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()));
        Assert.Null(ImageDecoder.Decode("<html>登入</html>"u8.ToArray()));
        Assert.Null(ImageDecoder.Decode(png[..20]));
    }

    // 標頭寫 60000x60000，內容只有幾十個 byte
    [Fact]
    public void ImagesThatAreTooBig_AreNotDecoded()
    {
        var png = Encode(Corner(80, 40));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 60_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 60_000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), System.IO.Hashing.Crc32.HashToUInt32(png.AsSpan(12, 17)));

        Assert.Null(ImageDecoder.Decode(png));
    }
}
