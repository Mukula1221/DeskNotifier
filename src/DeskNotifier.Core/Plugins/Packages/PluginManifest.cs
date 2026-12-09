using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>
/// 插件檔的說明檔，放在 zip 根目錄，名稱是 <see cref="FileName"/>。寫的是插件的主檔名稱、識別碼、名稱和版本。
/// </summary>
/// <param name="MainName">
/// 主檔名稱，主檔是 zip 根目錄的 <c>{MainName}.dll</c>。說明檔裡的 key 是 <c>folder</c>，以前是插件資料夾的名稱。
/// <see cref="Parse"/> 檢查過格式，也不會是 <c>CON</c>、<c>NUL</c> 這種 Windows 的裝置名稱。
/// </param>
/// <param name="Id">插件的識別碼，<see cref="Parse"/> 檢查過格式。</param>
/// <param name="Name">
/// 插件的名稱。<see cref="Parse"/> 回傳的名稱經過 <c>DisplayText.Clean</c> 整理，最長 50 個字，整理完沒有字的話是識別碼，
/// 所以 <see cref="object.ToString"/> 也不會帶出控制字元和改變文字方向的字元。自己建立的 <see cref="PluginManifest"/> 不會整理。
/// </param>
/// <param name="Version">插件的版本。</param>
/// <param name="MinimumHostVersion">插件需要的主程式版本，比這個舊的主程式不能安裝。</param>
public sealed partial record PluginManifest(string MainName, string Id, string Name, Version Version, Version MinimumHostVersion)
{
    /// <summary>說明檔的名稱。</summary>
    public const string FileName = "desk-notifier-plugin.json";

    /// <summary>說明檔最大幾個 byte。</summary>
    internal const int MaxBytes = 64 * 1024;

    private const int Format = 1;

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // 預設會把中文寫成 \uXXXX，維護者打開檔案看不懂
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    /// <summary>寫成說明檔的內容，format 是 1。</summary>
    /// <returns>JSON 格式的說明檔。</returns>
    public string ToJson() => new JsonObject
    {
        ["format"] = Format,
        ["folder"] = MainName,
        ["id"] = Id,
        ["name"] = Name,
        ["version"] = Version.ToString(),
        ["minimumHostVersion"] = MinimumHostVersion.ToString(),
    }.ToJsonString(WriteOptions);

    /// <summary>讀說明檔。不認得的欄位略過。</summary>
    /// <param name="json">說明檔的內容。</param>
    /// <returns>說明檔寫的內容。資料夾名稱和識別碼檢查過格式，名稱整理過。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> 是 null。</exception>
    /// <exception cref="PluginPackageException">看不懂說明檔，或說明檔來自比較新的版本。</exception>
    public static PluginManifest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonDocument document;
        try
        {
            // 同一個欄位寫兩次的話，不同的程式可能讀到不同的那一個
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        // 檢查重複時，欄位名稱只剩一半的 surrogate 會丟 InvalidOperationException
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw NotAPlugin();
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)) throw NotAPlugin();
            if (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version < Format) throw NotAPlugin();

            // 新的格式可能換掉其他欄位，所以先看 format
            if (version > Format) throw new PluginPackageException(PluginPackage.NewerFormat);

            // key 還是 folder，舊的插件檔才裝得起來
            var mainName = Text(root, "folder");
            var id = Text(root, "id");
            if (!IsMainName(mainName) || !IdFormat.IsValid(id)) throw NotAPlugin();

            var name = DisplayText.Clean(Text(root, "name"), PluginInspection.MaxPluginNameLength);
            return new(mainName, id, name.Length > 0 ? name : id, VersionOf(root, "version"), VersionOf(root, "minimumHostVersion"));
        }
    }

    /// <summary>讀 UTF-8 的說明檔，開頭可以有 BOM。</summary>
    /// <exception cref="PluginPackageException">看不懂說明檔，或說明檔來自比較新的版本。</exception>
    internal static PluginManifest Parse(ReadOnlySpan<byte> utf8)
    {
        // 記事本存的 UTF-8 可能有 BOM
        if (utf8.StartsWith(Encoding.UTF8.Preamble)) utf8 = utf8[Encoding.UTF8.Preamble.Length..];
        return Parse(Encoding.UTF8.GetString(utf8));
    }

    /// <summary>讀裝好的插件資料夾裡的說明檔。從插件檔裝的插件才有，開發時手動放的資料夾沒有。</summary>
    /// <param name="pluginFolder">插件資料夾的完整路徑。</param>
    /// <returns>說明檔寫的內容。沒有說明檔的話是 null。</returns>
    /// <exception cref="PluginPackageException">看不懂說明檔、說明檔太大，或來自比較新的版本。</exception>
    /// <exception cref="IOException">讀不了說明檔。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀說明檔。</exception>
    internal static PluginManifest? ReadFrom(string pluginFolder)
    {
        var buffer = new byte[MaxBytes + 1];
        int count;
        try
        {
            using var file = new FileStream(Path.Combine(pluginFolder, FileName), FileMode.Open, FileAccess.Read, FileShare.Read);
            count = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        if (count > MaxBytes) throw new PluginPackageException(PluginPackage.NotAPlugin);
        return Parse(buffer.AsSpan(0, count));
    }

    /// <summary>主檔名稱的格式對不對。主檔名稱會變成檔名，格式不對的可能指到別的地方。Windows 會拿掉結尾的 .，所以也不能以 . 結尾。</summary>
    internal static bool IsMainName(string name) => MainNamePattern().IsMatch(name) && !name.EndsWith('.') && !FileNames.IsDeviceName(name);

    private static PluginPackageException NotAPlugin() => new(PluginPackage.NotAPlugin);

    private static Version VersionOf(JsonElement root, string name) =>
        Version.TryParse(Text(root, name), out var version) ? version : throw NotAPlugin();

    private static string Text(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) throw NotAPlugin();
        try
        {
            return value.GetString()!;
        }
        // 只剩一半的 surrogate 變不成 string
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw NotAPlugin();
        }
    }

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z")]
    private static partial Regex MainNamePattern();
}
