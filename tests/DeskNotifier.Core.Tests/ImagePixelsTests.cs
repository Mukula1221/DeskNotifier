using System.IO.Compression;
using System.Text;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public class ImagePixelsTests
{
    private static byte[] Colors(int width, int height) => [.. Enumerable.Range(0, width * height * 3).Select(i => (byte)(i * 7))];

    [Theory, InlineData(1, 1), InlineData(5, 3), InlineData(1920, 2)]
    public void Pack_ThenUnpack_GivesTheSameColors(int width, int height)
    {
        var colors = Colors(width, height);

        var pixels = ImagePixels.Pack(colors, width, height).Unpack();

        Assert.NotNull(pixels);
        Assert.Equal(width * height * 4, pixels.Length);
        Assert.Equal(colors, pixels.Where((_, i) => i % 4 != 3));
        Assert.All(pixels.Where((_, i) => i % 4 == 3), alpha => Assert.Equal(255, alpha));
    }

    [Fact]
    public void Pack_WrongLength_Throws() => Assert.Throws<ArgumentException>(() => ImagePixels.Pack(new byte[10], 2, 2));

    // 插件執行程式在沙箱裡，送來的東西不能相信
    [Theory]
    [InlineData(0, 3)]
    [InlineData(5, -1)]
    [InlineData(5, 2)]
    [InlineData(5, 4)]
    [InlineData(MediaLimits.MaxWidth + 1, 1)]
    [InlineData(1, MediaLimits.MaxHeight + 1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void Unpack_SizeThatDoesNotMatch_IsNull(int width, int height)
    {
        var good = ImagePixels.Pack(Colors(5, 3), 5, 3);

        Assert.Null((good with { Width = width, Height = height }).Unpack());
    }

    [Fact]
    public void Unpack_BrokenData_IsNull()
    {
        var good = ImagePixels.Pack(Colors(50, 30), 50, 30);

        Assert.Null((good with { Packed = [] }).Unpack());
        Assert.Null((good with { Packed = null! }).Unpack());
        Assert.Null((good with { Packed = [1, 2, 3, 4] }).Unpack());
        Assert.Null((good with { Packed = good.Packed[..(good.Packed.Length / 2)] }).Unpack());
        Assert.Null((good with { Packed = new byte[MediaLimits.MaxPackedBytes + 1] }).Unpack());
    }

    // 幾 KB 可以解開成好幾 GB
    [Fact]
    public void Unpack_ReadsOnlyWhatTheSizeNeeds()
    {
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var zeros = new byte[1024 * 1024];
            for (var i = 0; i < 200; i++) zip.Write(zeros);
        }

        var bomb = new ImagePixels(10, 10, packed.ToArray());
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(bomb.Unpack());
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1024 * 1024);
    }

    [Fact]
    public void BiggestImageAndChunk_FitInOneMessage()
    {
        Assert.InRange(Protocol.Write(new ImageLoaded(3, new ImagePixels(1920, 4000, new byte[MediaLimits.MaxPackedBytes]), "webp")).Length, 1, Protocol.MaxMessageBytes);
        Assert.InRange(Protocol.Write(new FileChunk(3, new byte[MediaLimits.ChunkBytes])).Length, 1, Protocol.MaxMessageBytes);
    }

    [Fact]
    public void MediaAndReferences_ReachTheMainProgram()
    {
        var media = new ContentMedia("/uploads/a.png", "ref", "a.png", ContentMediaKind.Video);
        var attachment = new ContentAttachment("b.pdf", 5) { Reference = "ref-b", Checksum = new ContentChecksum("MD5", "00") };
        var item = new NotificationItem("1", "標題", "內文", DateTimeOffset.UnixEpoch, new Uri("https://example.com/"), new NotificationKind("則", "通知"), false)
        {
            Content = new MessageContent("內文", ContentFormat.Markdown) { Media = [media], Attachments = [attachment] },
        };

        var content = ((Published)Protocol.ReadHost(Protocol.Write(new Published(1, item)))).Item!.Content!;

        Assert.Equal([media], content.Media);
        Assert.Equal([attachment], content.Attachments);
    }

    [Fact]
    public void ToString_DoesNotShowTheAddress() =>
        Assert.Equal("ContentMedia（Image）", new ContentMedia("https://example.com/secret.png", "secret", "secret.png", ContentMediaKind.Image).ToString());
}
