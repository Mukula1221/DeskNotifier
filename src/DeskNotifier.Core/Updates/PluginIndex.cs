using System.Text.Json;
using DeskKit.Core.Text;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>插件索引不能用。</summary>
/// <param name="problem">不能用的原因。</param>
/// <param name="detail">寫進 log 的說明，不含插件索引裡的文字。</param>
public sealed class PluginIndexException(IndexProblem problem, string detail) : Exception(detail)
{
    /// <summary>不能用的原因。</summary>
    public IndexProblem Problem { get; } = problem;
}

/// <summary>插件索引裡的一個插件。文字經過 <c>DisplayText.Clean</c> 整理。</summary>
/// <param name="Id">插件識別碼，格式檢查過。</param>
/// <param name="Name">名稱，最長 50 字，整理完沒有字的話是識別碼。</param>
/// <param name="Description">一句話說明，最長 300 字，沒有寫的話是空字串。</param>
/// <param name="Icon">圖示，沒檢查過，畫面要交給 <c>PluginLook</c>。沒有寫或不是文字的話是 null。</param>
/// <param name="AccentColor">代表色，沒檢查過，畫面要交給 <c>PluginLook</c>。沒有寫或不是文字的話是 null。</param>
/// <param name="Version">插件版本，三段。</param>
/// <param name="MinimumHostVersion">需要的主程式最低版本。</param>
/// <param name="Notes">這一版改了什麼，最長 200 字。沒有寫的話是 null。</param>
/// <param name="File">Release 裡的檔名，只有英文、數字、<c>.</c>、<c>_</c>、<c>-</c>，以 <c>.dnplugin</c> 結尾。</param>
/// <param name="Size">插件檔的 byte 數，1 到 100 MB。</param>
/// <param name="Sha256">插件檔的 SHA-256，64 個小寫十六進位字。</param>
public sealed record IndexedPlugin(
    string Id,
    string Name,
    string Description,
    string? Icon,
    string? AccentColor,
    Version Version,
    Version MinimumHostVersion,
    string? Notes,
    string File,
    long Size,
    string Sha256)
{
    /// <summary>給「可安裝插件」小視窗看的介紹。沒有寫或讀不懂的話是 <see cref="PluginPreview.Empty"/>。</summary>
    public PluginPreview Preview { get; init; } = PluginPreview.Empty;
}

/// <summary>維護者發布、簽過章的插件索引，寫著每個插件最新的版本和插件檔。</summary>
/// <param name="Format">格式版本，現在是 1。</param>
/// <param name="Source">這份插件索引是給哪個 Releases 用的。</param>
/// <param name="Serial">發布的流水號，每次加一。</param>
/// <param name="Tag">這次 Release 的標籤：發布那天的日期，例如 <c>2026.12.11</c>，同一天第二次起加 <c>.2</c>。1.0.0 之前發布的是 <c>release-{Serial}</c>。</param>
/// <param name="Plugins">每個插件一筆，識別碼不重複。</param>
public sealed record PluginIndex(int Format, Uri Source, long Serial, string Tag, IReadOnlyList<IndexedPlugin> Plugins)
{
    /// <summary>插件索引最大幾個 byte。</summary>
    public const int MaxBytes = 256 * 1024;

    /// <summary>簽章檔最大幾個 byte。</summary>
    public const int MaxSignatureBytes = 1024;

    private const int CurrentFormat = 1;
    private const int MaxPlugins = 200;
    private const int MaxNotesLength = 200;

    /// <summary>先驗章，驗過才讀內容。認不得的欄位略過。</summary>
    /// <param name="json">下載下來的插件索引，原始 bytes。</param>
    /// <param name="signature">簽章檔的內容：一行 ASCII，是 64 bytes 簽章的 Base64。</param>
    /// <param name="source">主程式自己組網址用的 Releases，插件索引寫的要和這個一模一樣。</param>
    /// <param name="keys">信任的公鑰，平常是 <see cref="SigningKeys.Trusted"/>。</param>
    /// <exception cref="ArgumentNullException">有參數是 null。</exception>
    /// <exception cref="PluginIndexException">簽章或內容不對，或來自比較新的格式。</exception>
    public static PluginIndex Read(byte[] json, byte[] signature, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var document = SignedIndex.Open(json, signature, keys, MaxBytes, MaxSignatureBytes, "插件索引", Error);
        return Parse(document.RootElement, source);
    }

    private static PluginIndex Parse(JsonElement root, Uri source)
    {
        var (format, serial) = SignedIndex.Header(root, source, CurrentFormat, "插件索引", Error);

        var tag = Text(root, "tag");
        // 1.0.0 之前的標籤是 release-{serial}，抓過 release-1 的電腦升級後還要讀得懂存下來的那一份
        if (!PluginReleases.IsTag(tag) && tag != $"release-{serial}") throw Bad("tag 不是發布那天的日期");

        if (!root.TryGetProperty("plugins", out var list) || list.ValueKind != JsonValueKind.Array) throw Bad("plugins 不是陣列");
        if (list.GetArrayLength() > MaxPlugins) throw Bad("plugins 超過 200 筆");

        var plugins = new List<IndexedPlugin>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list.EnumerateArray())
        {
            var plugin = Plugin(item);
            if (!ids.Add(plugin.Id)) throw Bad("plugins 裡有重複的識別碼");
            plugins.Add(plugin);
        }

        return new(format, source, serial, tag, plugins.AsReadOnly());
    }

    private static IndexedPlugin Plugin(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) throw Bad("plugins 裡有一筆不是物件");

        var id = Text(item, "id");
        if (!IdFormat.IsValid(id)) throw Bad("id 的格式不對");

        var name = PluginInspection.ShownName(Text(item, "name"), id);
        var description = DisplayText.Clean(OptionalText(item, "description") ?? "", PluginInspection.MaxDescriptionLength);
        var notes = OptionalText(item, "notes") is { } text ? DisplayText.Clean(text, MaxNotesLength) : null;

        var version = Version.TryParse(Text(item, "version"), out var parsed) && parsed.Build >= 0 && parsed.Revision < 0
            ? parsed
            : throw Bad("version 不是三段的版本號");
        var minimumHostVersion = Version.TryParse(Text(item, "minimumHostVersion"), out var host)
            ? host
            : throw Bad("minimumHostVersion 不是版本號");

        var file = Text(item, "file");
        if (!SignedIndex.IsFileName(file, ".dnplugin")) throw Bad("file 的格式不對");

        var size = Number(item, "size");
        if (size is < 1 or > PluginPackage.MaxFileBytes) throw Bad("size 不在 1 byte 到 100 MB 之間");

        var sha256 = Text(item, "sha256");
        if (!SignedIndex.IsSha256(sha256)) throw Bad("sha256 不是 64 個小寫十六進位字");

        return new(
            id,
            name,
            description,
            ShownOnly(item, "icon"),
            ShownOnly(item, "accentColor"),
            version,
            minimumHostVersion,
            notes is { Length: > 0 } ? notes : null,
            file,
            size,
            sha256) { Preview = PluginPreview.Read(item) };
    }

    private static long Number(JsonElement element, string name) => SignedIndex.Number(element, name, Error);

    private static string Text(JsonElement element, string name) => SignedIndex.Text(element, name, Error);

    private static string? OptionalText(JsonElement element, string name) => SignedIndex.OptionalText(element, name, Error);

    // 圖示和顏色讀不懂就用鈴鐺，不讓整份插件索引不能用
    private static string? ShownOnly(JsonElement element, string name)
    {
        try
        {
            return OptionalText(element, name);
        }
        catch (PluginIndexException)
        {
            return null;
        }
    }

    private static PluginIndexException Bad(string detail) => new(IndexProblem.BadSignature, detail);

    private static PluginIndexException Error(IndexProblem problem, string detail) => new(problem, detail);
}
