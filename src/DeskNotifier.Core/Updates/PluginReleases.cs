namespace DeskNotifier.Core.Updates;

/// <summary>組插件索引、簽章和插件檔在 GitHub Releases 上的網址。</summary>
/// <remarks>插件索引裡只寫 tag 和檔名，網址由主程式自己組，所以就算插件索引被換掉，也只會去同一個 Releases 抓。</remarks>
public static class PluginReleases
{
    /// <summary>插件索引和簽章的檔名。</summary>
    public const string IndexFileName = "plugin-index.json";

    /// <summary>簽章的檔名。</summary>
    public const string SignatureFileName = IndexFileName + ".sig";

    /// <summary>主程式預設去抓插件的 Releases。</summary>
    public static Uri Default { get; } = new("https://github.com/Mukula1221/desk-notifier-plugins/releases");

    /// <summary>最新一個 Release 的插件索引。</summary>
    public static Uri IndexAddress(Uri source) => Under(source, $"latest/download/{IndexFileName}");

    /// <summary>某一個 Release 的簽章。用插件索引寫的 tag，不用 latest，抓到的才會和插件索引是同一個 Release。</summary>
    public static Uri SignatureAddress(Uri source, string tag) => Under(source, $"download/{Uri.EscapeDataString(tag)}/{SignatureFileName}");

    /// <summary>某一個 Release 裡的插件檔。</summary>
    public static Uri FileAddress(Uri source, string tag, string file) =>
        Under(source, $"download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}");

    internal static Uri Under(Uri source, string path)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new Uri(source.AbsoluteUri.TrimEnd('/') + "/" + path);
    }
}
