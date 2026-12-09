using System.Text.RegularExpressions;
using DeskKit.Core.Updates;

namespace DeskNotifier.Core.Updates;

/// <summary>組主程式索引、簽章和更新套件在 GitHub Releases 上的網址。</summary>
/// <remarks>和 <see cref="PluginReleases"/> 一樣，主程式索引只寫 tag 和檔名，網址由主程式自己組。</remarks>
public static partial class HostReleases
{
    /// <summary>主程式索引的檔名。</summary>
    public const string IndexFileName = "host-index.json";

    /// <summary>簽章的檔名。</summary>
    public const string SignatureFileName = IndexFileName + ".sig";

    /// <summary>主程式預設去抓更新的 Releases。</summary>
    public static Uri Default { get; } = new("https://github.com/Mukula1221/desk-notifier/releases");

    /// <summary>最新一個 Release 的主程式索引。</summary>
    public static Uri IndexAddress(Uri source) => ReleaseAddress.Under(source, $"latest/download/{IndexFileName}");

    /// <summary>某一個 Release 的簽章。用主程式索引寫的 tag，不用 latest，抓到的才會和主程式索引是同一個 Release。</summary>
    public static Uri SignatureAddress(Uri source, string tag) =>
        ReleaseAddress.Under(source, $"download/{Uri.EscapeDataString(tag)}/{SignatureFileName}");

    /// <summary>某一個 Release 裡的更新套件。</summary>
    public static Uri FileAddress(Uri source, string tag, string file) =>
        ReleaseAddress.Under(source, $"download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}");

    /// <summary>給人打開的下載頁，是最新一個 Release。</summary>
    public static Uri DownloadPage(Uri source) => ReleaseAddress.Under(source, "latest");

    /// <summary>驗章之前先看主程式索引的 tag，才知道去哪個 Release 抓簽章。</summary>
    /// <exception cref="HostIndexException">不是 JSON，或 tag 不是 <c>v</c> 加三段版本號。</exception>
    public static string TagOf(byte[] json) =>
        SignedIndex.PeekTag(json, TagPattern(), "主程式索引", (problem, detail) => new HostIndexException(problem, detail));

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^v[0-9]+\.[0-9]+\.[0-9]+\z")]
    private static partial Regex TagPattern();
}
