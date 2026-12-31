using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;
using SkiaSharp;

namespace DeskNotifier.Core.Tests;

public sealed partial class HostSessionTests
{
    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(4, 2);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public async Task ImageRequest_SendsThePixels_NotTheFile()
    {
        (string, string, string?) asked = default;
        var session = await StartLoadedAsync(new FakePlugin
        {
            File = async (reference, values, to, ct) =>
            {
                asked = (reference, values.Text("server"), values.Secret("password"));
                await to.WriteAsync(Png(), ct);
                return true;
            },
        });

        await session.SendAsync(new ImageRequest(7, "a.png", new Dictionary<string, string> { ["server"] = "https://a" }, new Dictionary<string, string> { ["password"] = "pw" }));

        var image = await session.NextAsync<ImageLoaded>();
        Assert.Equal((7L, 4, 2, "png"), (image.RequestId, image.Image.Width, image.Image.Height, image.Extension));
        Assert.Equal(255, image.Image.Unpack()![2]);
        Assert.Equal(("a.png", "https://a", "pw"), asked);
        var done = await session.NextAsync<Done>();
        Assert.Equal((7L, false, null), (done.RequestId, done.IsMissing, done.Error));
    }

    public static TheoryData<string> ImagesThatCannotBeShown => ["不見了", "不是圖片", "太大"];

    [Theory]
    [MemberData(nameof(ImagesThatCannotBeShown))]
    public async Task ImageThatCannotBeShown_IsMissing(string why)
    {
        var session = await StartLoadedAsync(new FakePlugin
        {
            File = async (_, _, to, ct) =>
            {
                if (why == "不見了") return false;
                if (why == "不是圖片") await to.WriteAsync("這不是圖片"u8.ToArray(), ct);
                else for (var i = 0; i <= MediaLimits.MaxImageBytes; i += 1024 * 1024) await to.WriteAsync(new byte[1024 * 1024], ct);
                return true;
            },
        });

        await session.SendAsync(new ImageRequest(1, "a", None, None));

        var done = await session.NextAsync<Done>();
        Assert.Equal((true, null), (done.IsMissing, done.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileRequest_SendsEveryByteInOrder(bool isSynchronous)
    {
        var file = new byte[(MediaLimits.ChunkBytes * 2) + 1000];
        new Random(1).NextBytes(file);
        var session = await StartLoadedAsync(new FakePlugin
        {
            File = async (_, _, to, ct) =>
            {
                for (var at = 0; at < file.Length; at += 70_000)
                {
                    var part = file.AsMemory(at, Math.Min(70_000, file.Length - at));
                    if (isSynchronous) to.Write(part.Span);
                    else await to.WriteAsync(part, ct);
                }

                return true;
            },
        });

        await session.SendAsync(new FileRequest(3, "a", None, None));

        List<byte> got = [];
        for (var i = 0; i < 3; i++) got.AddRange((await session.NextAsync<FileChunk>()).Bytes);
        Assert.False((await session.NextAsync<Done>()).IsMissing);
        Assert.Equal(file, got);
    }

    // 主程式存檔比較慢時，好幾 GB 的附件不能堆在沙箱的記憶體裡
    [Fact]
    public async Task FileRequest_WaitsForTheMainProgram()
    {
        var written = 0;
        var session = await StartLoadedAsync(new FakePlugin
        {
            File = async (_, _, to, ct) =>
            {
                for (var i = 0; i < 100; i++)
                {
                    await to.WriteAsync(new byte[MediaLimits.ChunkBytes], ct);
                    Interlocked.Increment(ref written);
                }

                return true;
            },
        });

        await session.SendAsync(new FileRequest(1, "a", None, None));
        await session.NextAsync<FileChunk>();
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.InRange(Volatile.Read(ref written), 1, 20);
        for (var i = 1; i < 100; i++) await session.NextAsync<FileChunk>();
        await session.NextAsync<Done>();
    }

    [Fact]
    public async Task CancelledFile_StopsThePlugin_EvenWhileItWaits()
    {
        var session = await StartLoadedAsync(new FakePlugin
        {
            File = async (_, _, to, ct) =>
            {
                while (true) await to.WriteAsync(new byte[MediaLimits.ChunkBytes], CancellationToken.None);
            },
        });
        await session.SendAsync(new FileRequest(1, "a", None, None));
        await session.NextAsync<FileChunk>();

        await session.SendAsync(new CancelRequest(1));

        while (true)
        {
            if (await session.NextAsync() is not Done done) continue;
            Assert.Contains("Canceled", done.Error!.TypeName, StringComparison.Ordinal);
            return;
        }
    }
}
