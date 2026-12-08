using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskKit.Core.Text;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>插件索引為什麼不能用。</summary>
public enum IndexProblem
{
    /// <summary>簽章不對，或內容的格式不對。兩種都當成不是維護者發的。</summary>
    BadSignature,

    /// <summary>簽章對，但插件索引來自比較新的格式，要先更新主程式。</summary>
    NewerFormat,
}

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
    string Sha256);

/// <summary>維護者發布、簽過章的插件索引，寫著每個插件最新的版本和插件檔。</summary>
/// <param name="Format">格式版本，現在是 1。</param>
/// <param name="Source">這份插件索引是給哪個 Releases 用的。</param>
/// <param name="Serial">發布的流水號，每次加一。</param>
/// <param name="Tag">這次 Release 的標籤，一定是 <c>release-{Serial}</c>。</param>
/// <param name="Plugins">每個插件一筆，識別碼不重複。</param>
public sealed partial record PluginIndex(int Format, Uri Source, long Serial, string Tag, IReadOnlyList<IndexedPlugin> Plugins)
{
    /// <summary>插件索引最大幾個 byte。</summary>
    public const int MaxBytes = 256 * 1024;

    /// <summary>簽章檔最大幾個 byte。</summary>
    public const int MaxSignatureBytes = 1024;

    private const int CurrentFormat = 1;
    private const int MaxPlugins = 200;
    private const int MaxNotesLength = 200;
    private const int MaxFileLength = 100;

    /// <summary>先驗章，驗過才讀內容。認不得的欄位略過。</summary>
    /// <param name="json">下載下來的插件索引，原始 bytes。</param>
    /// <param name="signature">簽章檔的內容：一行 ASCII，是 64 bytes 簽章的 Base64。</param>
    /// <param name="source">主程式自己組網址用的 Releases，插件索引寫的要和這個一模一樣。</param>
    /// <param name="keys">信任的公鑰，平常是 <see cref="SigningKeys.Trusted"/>。</param>
    /// <exception cref="ArgumentNullException">有參數是 null。</exception>
    /// <exception cref="PluginIndexException">簽章或內容不對，或來自比較新的格式。</exception>
    public static PluginIndex Read(byte[] json, byte[] signature, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keys);

        if (json.Length > MaxBytes) throw Bad("插件索引超過 256 KB");
        if (signature.Length > MaxSignatureBytes) throw Bad("簽章檔超過 1 KB");
        if (!SignatureCheck.IsValid(json, Decode(signature), keys)) throw Bad("簽章不對");

        ReadOnlyMemory<byte> content = json;
        // 記事本存的 UTF-8 可能有 BOM
        if (content.Span.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];

        JsonDocument document;
        try
        {
            // 同一個欄位寫兩次的話，不同的程式可能讀到不同的那一個
            document = JsonDocument.Parse(content, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        // 檢查重複時，欄位名稱只剩一半的 surrogate 會丟 InvalidOperationException
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw Bad("插件索引不是 JSON");
        }

        using (document)
        {
            return Parse(document.RootElement, source);
        }
    }

    private static PluginIndex Parse(JsonElement root, Uri source)
    {
        if (root.ValueKind != JsonValueKind.Object) throw Bad("插件索引不是 JSON 物件");
        if (!root.TryGetProperty("format", out var formatValue) || formatValue.ValueKind != JsonValueKind.Number
            || !formatValue.TryGetInt32(out var format) || format < CurrentFormat)
        {
            throw Bad("format 不對");
        }

        // 新的格式可能換掉其他欄位，所以先看 format
        if (format > CurrentFormat) throw new PluginIndexException(IndexProblem.NewerFormat, $"插件索引的 format 是 {format}");

        if (Text(root, "source") != source.AbsoluteUri) throw Bad("source 和主程式用的 Releases 不一樣");

        var serial = Number(root, "serial");
        if (serial < 1) throw Bad("serial 不是正整數");

        var tag = Text(root, "tag");
        if (tag != $"release-{serial}") throw Bad("tag 不是 release-{serial}");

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

        var name = DisplayText.Clean(Text(item, "name"), PluginInspection.MaxPluginNameLength);
        var description = DisplayText.Clean(OptionalText(item, "description") ?? "", PluginInspection.MaxDescriptionLength);
        var notes = OptionalText(item, "notes") is { } text ? DisplayText.Clean(text, MaxNotesLength) : null;

        var version = Version.TryParse(Text(item, "version"), out var parsed) && parsed.Build >= 0 && parsed.Revision < 0
            ? parsed
            : throw Bad("version 不是三段的版本號");
        var minimumHostVersion = Version.TryParse(Text(item, "minimumHostVersion"), out var host)
            ? host
            : throw Bad("minimumHostVersion 不是版本號");

        var file = Text(item, "file");
        if (!IsFileName(file)) throw Bad("file 的格式不對");

        var size = Number(item, "size");
        if (size is < 1 or > PluginPackage.MaxFileBytes) throw Bad("size 不在 1 byte 到 100 MB 之間");

        var sha256 = Text(item, "sha256");
        if (!Sha256Pattern().IsMatch(sha256)) throw Bad("sha256 不是 64 個小寫十六進位字");

        return new(
            id,
            name.Length > 0 ? name : id,
            description,
            ShownOnly(item, "icon"),
            ShownOnly(item, "accentColor"),
            version,
            minimumHostVersion,
            notes is { Length: > 0 } ? notes : null,
            file,
            size,
            sha256);
    }

    // 檔名會接在下載資料夾後面，所以不能有路徑，也不能是 CON 這種 Windows 的裝置名稱
    private static bool IsFileName(string file) =>
        file.Length <= MaxFileLength && FilePattern().IsMatch(file) && !file.Contains("..", StringComparison.Ordinal)
        && !PluginPackage.IsDeviceName(file);

    private static byte[] Decode(byte[] signature)
    {
        var buffer = new byte[MaxSignatureBytes];
        // Base64 以外的字元，包括非 ASCII 變成的 ?，都會讓 TryFromBase64String 失敗。結尾的換行會被略過
        return Convert.TryFromBase64String(Encoding.ASCII.GetString(signature).Trim(), buffer, out var written) ? buffer[..written] : [];
    }

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : throw Bad($"{name} 不是整數");

    private static string Text(JsonElement element, string name) =>
        OptionalText(element, name) ?? throw Bad($"沒有 {name}");

    private static string? OptionalText(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw Bad($"{name} 不是文字");
        try
        {
            return value.GetString()!;
        }
        // 只剩一半的 surrogate 變不成 string
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw Bad($"{name} 不是文字");
        }
    }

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

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^[A-Za-z0-9_-][A-Za-z0-9._-]*\.dnplugin\z")]
    private static partial Regex FilePattern();

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex Sha256Pattern();
}
