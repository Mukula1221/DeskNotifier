using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.Release;

/// <summary>插件索引和主程式索引一樣的部分：開頭的欄位、檔案的內容、簽章。讀的那一邊是 DeskKit 的 <see cref="SignedIndex"/>。</summary>
internal static class IndexFile
{
    /// <summary>抓索引或簽章最久等多久。</summary>
    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(1);

    /// <summary>兩種索引都有的欄位，其他的由呼叫的人接著加。</summary>
    public static JsonObject Start(Uri source, long serial, string tag, DateTimeOffset published) => new()
    {
        ["format"] = 1,
        ["source"] = source.AbsoluteUri,
        ["serial"] = serial,
        ["tag"] = tag,
        ["published"] = published.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
    };

    /// <summary>索引檔的內容，簽章也是簽這一份。</summary>
    public static byte[] ToBytes(JsonObject index) => Encoding.UTF8.GetBytes(index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>簽章檔的內容。</summary>
    public static byte[] Sign(ECDsa key, byte[] index) => Encoding.ASCII.GetBytes(Convert.ToBase64String(
        key.SignData(index, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

    /// <summary>第一次發布：確認真的還沒有任何索引，不然 serial 從 1 開始，主程式會當成舊的而不用。</summary>
    /// <param name="downloader">用它抓。</param>
    /// <param name="address">索引的網址。</param>
    /// <param name="maxBytes">索引最大幾個 byte。</param>
    /// <param name="name">錯誤訊息裡怎麼稱呼這份索引。</param>
    /// <exception cref="InvalidOperationException">已經發布過，或確認不了。</exception>
    public static async Task RefusePublishedAsync(Downloader downloader, Uri address, int maxBytes, string name)
    {
        try
        {
            await downloader.GetBytesAsync(address, maxBytes, DownloadTimeout);
        }
        catch (DownloadException ex) when (ex.StatusCode == 404)
        {
            return;
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException($"確認不了是不是第一次發布：{UpdateErrors.Reason(ex)}", ex);
        }

        throw new InvalidOperationException($"已經有發布過的{name}，不是第一次發布，拿掉 --first 再跑一次。");
    }
}
