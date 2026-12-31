using DeskKit.Forms;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Remote;

namespace DeskNotifier.App.Tests;

/// <summary>請沙箱裡的示範插件下載一張圖片和一個檔案。Windows 和 macOS 的沙箱測試共用。</summary>
internal static class SandboxedFiles
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly FieldValues Values = new(new Dictionary<string, string> { ["server"] = "https://example.invalid", ["scenario"] = "normal" }, _ => null);

    public static async Task ExpectAsync(RemotePlugin plugin, CancellationToken ct)
    {
        // 圖檔要在沙箱裡解得開，主程式收到的只有像素
        var image = await ((IImageLoader)plugin).LoadImageAsync("chart", Values, ct).WaitAsync(Patience, ct);
        Assert.NotNull(image);
        Assert.Equal((640, 320, "png"), (image.Pixels.Width, image.Pixels.Height, image.Extension));

        // 左上角的標題列是紫色
        Assert.Equal([194, 87, 126, 255], image.Pixels.Unpack()![..4]);

        using var file = new MemoryStream();
        Assert.True(await plugin.LoadFileAsync("notes", Values, file, ct).WaitAsync(Patience, ct));
        Assert.Equal("示範插件送的假會議紀錄。", System.Text.Encoding.UTF8.GetString(file.ToArray()));
    }
}
