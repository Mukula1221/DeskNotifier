using DeskKit.Forms;
using DeskNotifier.PluginProtocol;

namespace DeskNotifier.Core.Plugins;

/// <summary>從插件拿到的一張圖片，已經在插件的沙箱裡解開。</summary>
/// <param name="Pixels">像素。</param>
/// <param name="Extension">圖檔真正的格式：<c>png</c>、<c>jpg</c>、<c>gif</c>、<c>webp</c>。不知道是空字串。</param>
public sealed record LoadedImage(ImagePixels Pixels, string Extension);

/// <summary>請插件下載一張圖片，在沙箱裡解開。</summary>
internal interface IImageLoader
{
    /// <returns>檔案不見了、太大，或不是看得懂的圖檔是 null。</returns>
    Task<LoadedImage?> LoadImageAsync(string reference, FieldValues values, CancellationToken ct);
}
