using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>插件索引和主程式索引共用的檢查：驗章、讀 JSON、共同欄位的格式。</summary>
/// <remarks>錯誤由呼叫端給的 <c>error</c> 建，兩份索引各自丟自己的例外型別。</remarks>
internal static partial class SignedIndex
{
    /// <summary>檔名最長幾個字。</summary>
    public const int MaxFileLength = 100;

    /// <summary>檢查大小、驗章，驗過才讀成 JSON。呼叫端要 Dispose 回傳的文件。</summary>
    /// <param name="what">寫進 log 的名稱，例如「插件索引」。</param>
    public static JsonDocument Open(
        byte[] json,
        byte[] signature,
        IEnumerable<ReadOnlyMemory<byte>> keys,
        int maxBytes,
        int maxSignatureBytes,
        string what,
        Func<IndexProblem, string, Exception> error)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(keys);

        if (json.Length > maxBytes) throw error(IndexProblem.BadSignature, $"{what}超過 {maxBytes / 1024} KB");
        if (signature.Length > maxSignatureBytes) throw error(IndexProblem.BadSignature, $"簽章檔超過 {maxSignatureBytes / 1024} KB");
        if (!SignatureCheck.IsValid(json, Decode(signature, maxSignatureBytes), keys)) throw error(IndexProblem.BadSignature, "簽章不對");

        try
        {
            // 同一個欄位寫兩次的話，不同的程式可能讀到不同的那一個
            return JsonDocument.Parse(WithoutBom(json), new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        // 檢查重複時，欄位名稱只剩一半的 surrogate 會丟 InvalidOperationException
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw error(IndexProblem.BadSignature, $"{what}不是 JSON");
        }
    }

    /// <summary>驗章之前就要知道 tag 才抓得到簽章，所以先看一眼。格式不對的不拿來組網址。</summary>
    public static string PeekTag(byte[] json, Regex pattern, string what, Func<IndexProblem, string, Exception> error)
    {
        ArgumentNullException.ThrowIfNull(json);

        string? tag = null;
        try
        {
            using var document = JsonDocument.Parse(WithoutBom(json));
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("tag", out var value) && value.ValueKind == JsonValueKind.String)
            {
                tag = value.GetString();
            }
        }
        // 只剩一半的 surrogate 變不成 string
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw error(IndexProblem.BadSignature, $"{what}不是 JSON");
        }

        return tag is not null && pattern.IsMatch(tag) ? tag : throw error(IndexProblem.BadSignature, "tag 的格式不對");
    }

    /// <summary>檢查 <c>format</c>、<c>source</c>、<c>serial</c>，回傳 <c>format</c> 和 <c>serial</c>。</summary>
    /// <exception cref="Exception"><c>format</c> 比 <paramref name="currentFormat"/> 新時丟 <see cref="IndexProblem.NewerFormat"/>。</exception>
    public static (int Format, long Serial) Header(
        JsonElement root,
        Uri source,
        int currentFormat,
        string what,
        Func<IndexProblem, string, Exception> error)
    {
        if (root.ValueKind != JsonValueKind.Object) throw error(IndexProblem.BadSignature, $"{what}不是 JSON 物件");
        if (!root.TryGetProperty("format", out var formatValue) || formatValue.ValueKind != JsonValueKind.Number
            || !formatValue.TryGetInt32(out var format) || format < currentFormat)
        {
            throw error(IndexProblem.BadSignature, "format 不對");
        }

        // 新的格式可能換掉其他欄位，所以先看 format
        if (format > currentFormat) throw error(IndexProblem.NewerFormat, $"{what}的 format 是 {format}");

        if (Text(root, "source", error) != source.AbsoluteUri) throw error(IndexProblem.BadSignature, "source 和主程式用的 Releases 不一樣");

        var serial = Number(root, "serial", error);
        if (serial < 1) throw error(IndexProblem.BadSignature, "serial 不是正整數");

        return (format, serial);
    }

    public static long Number(JsonElement element, string name, Func<IndexProblem, string, Exception> error) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : throw error(IndexProblem.BadSignature, $"{name} 不是整數");

    public static string Text(JsonElement element, string name, Func<IndexProblem, string, Exception> error) =>
        OptionalText(element, name, error) ?? throw error(IndexProblem.BadSignature, $"沒有 {name}");

    public static string? OptionalText(JsonElement element, string name, Func<IndexProblem, string, Exception> error)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw error(IndexProblem.BadSignature, $"{name} 不是文字");
        try
        {
            return value.GetString()!;
        }
        // 只剩一半的 surrogate 變不成 string
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw error(IndexProblem.BadSignature, $"{name} 不是文字");
        }
    }

    /// <summary>檔名會接在下載資料夾後面，所以不能有路徑，也不能是 CON 這種 Windows 的裝置名稱。</summary>
    /// <param name="extension">要有的副檔名，含開頭的 <c>.</c>，大小寫要一樣。</param>
    public static bool IsFileName(string file, string extension) =>
        file.Length <= MaxFileLength && file.Length > extension.Length && file.EndsWith(extension, StringComparison.Ordinal)
        && FilePattern().IsMatch(file) && !file.Contains("..", StringComparison.Ordinal) && !PluginPackage.IsDeviceName(file);

    public static bool IsSha256(string text) => Sha256Pattern().IsMatch(text);

    private static ReadOnlyMemory<byte> WithoutBom(byte[] json)
    {
        ReadOnlyMemory<byte> content = json;
        // 記事本存的 UTF-8 可能有 BOM
        return content.Span.StartsWith(Encoding.UTF8.Preamble) ? content[Encoding.UTF8.Preamble.Length..] : content;
    }

    private static byte[] Decode(byte[] signature, int maxSignatureBytes)
    {
        var buffer = new byte[maxSignatureBytes];
        // Base64 以外的字元，包括非 ASCII 變成的 ?，都會讓 TryFromBase64String 失敗。結尾的換行會被略過
        return Convert.TryFromBase64String(Encoding.ASCII.GetString(signature).Trim(), buffer, out var written) ? buffer[..written] : [];
    }

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^[A-Za-z0-9_-][A-Za-z0-9._-]*\z")]
    private static partial Regex FilePattern();

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex Sha256Pattern();
}
