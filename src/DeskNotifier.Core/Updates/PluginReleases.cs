using System.Globalization;
using System.Text.RegularExpressions;
using DeskKit.Core.Updates;

namespace DeskNotifier.Core.Updates;

/// <summary>組插件索引、簽章和插件檔在 GitHub Releases 上的網址，和每次發布的標籤。</summary>
/// <remarks>插件索引裡只寫 tag 和檔名，網址由主程式自己組，所以就算插件索引被換掉，也只會去同一個 Releases 抓。</remarks>
public static partial class PluginReleases
{
    /// <summary>插件索引和簽章的檔名。</summary>
    public const string IndexFileName = "plugin-index.json";

    /// <summary>簽章的檔名。</summary>
    public const string SignatureFileName = IndexFileName + ".sig";

    private const string TagDate = "yyyy.MM.dd";

    /// <summary>主程式預設去抓插件的 Releases。</summary>
    public static Uri Default { get; } = new("https://github.com/Mukula1221/DeskNotifierPlugins/releases");

    /// <summary>最新一個 Release 的插件索引。</summary>
    public static Uri IndexAddress(Uri source) => ReleaseAddress.Under(source, $"latest/download/{IndexFileName}");

    /// <summary>某一個 Release 的簽章。用插件索引寫的 tag，不用 latest，抓到的才會和插件索引是同一個 Release。</summary>
    public static Uri SignatureAddress(Uri source, string tag) => ReleaseAddress.Under(source, $"download/{Uri.EscapeDataString(tag)}/{SignatureFileName}");

    /// <summary>某一個 Release 裡的插件檔。</summary>
    public static Uri FileAddress(Uri source, string tag, string file) =>
        ReleaseAddress.Under(source, $"download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}");

    /// <summary>下一次發布的標籤：發布那天的日期，例如 2026.12.11。同一天第二次起加 .2、.3。</summary>
    /// <param name="today">維護者電腦上的今天。</param>
    /// <param name="current">目前發布的那一次的標籤，還沒發布過是 null。</param>
    public static string NextTag(DateOnly today, string? current)
    {
        var date = today.ToString(TagDate, CultureInfo.InvariantCulture);
        if (current is null || !IsTag(current) || !current.StartsWith(date, StringComparison.Ordinal)) return date;

        var count = current.Length == date.Length ? 1 : int.Parse(current.AsSpan(date.Length + 1), CultureInfo.InvariantCulture);
        return $"{date}.{count + 1}";
    }

    /// <summary>是不是 <see cref="NextTag"/> 會產生的標籤：真的有那一天，同一天的序號從 2 開始。</summary>
    public static bool IsTag(string tag) =>
        DateTagPattern().IsMatch(tag)
        && DateOnly.TryParseExact(tag.AsSpan(0, TagDate.Length), TagDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    // 同一天的序號不收 .1 和 0 開頭，一個 Release 才只有一種寫法。用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^[0-9]{4}\.[0-9]{2}\.[0-9]{2}(\.([2-9]|[1-9][0-9]{1,3}))?\z")]
    private static partial Regex DateTagPattern();

    // 驗章之前先用這個看標籤，再拿標籤組簽章的網址，所以只收數字、點和 1.0.0 之前的 release-{serial}。
    // 驗過章之後 PluginIndex 才逐字檢查
    [GeneratedRegex(@"^([0-9]{4}\.[0-9]{2}\.[0-9]{2}(\.[0-9]{1,4})?|release-[1-9][0-9]{0,17})\z")]
    internal static partial Regex TagPattern();
}
