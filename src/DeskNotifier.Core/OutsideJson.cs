using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace DeskNotifier.Core;

/// <summary>讀寫會離開這台電腦的 JSON 檔，例如插件檔的說明檔和匯出的設定檔。讀進來的可能被人改過，兩種檔案用同一套檢查。</summary>
/// <remarks>錯誤由呼叫的人給的函式建立，每種檔案丟自己的例外。簽過章的索引用 DeskKit 的 <c>SignedIndex</c>，檢查的規則一樣。</remarks>
internal static class OutsideJson
{
    /// <summary>寫檔的格式：有縮排，中文照原樣寫。預設會把中文寫成 <c>\uXXXX</c>，打開檔案的人看不懂。</summary>
    public static JsonSerializerOptions Readable { get; } = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    /// <summary>讀成 JSON。呼叫的人要 Dispose 回傳的文件。</summary>
    /// <param name="json">檔案的內容。</param>
    /// <param name="broken">建立要丟的例外：不是 JSON，或有重複的欄位。</param>
    public static JsonDocument Parse(string json, Func<Exception> broken)
    {
        try
        {
            // 同一個欄位寫兩次的話，不同的程式可能讀到不同的那一個
            return JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        // 檢查重複時，欄位名稱只剩一半的 surrogate 會丟 InvalidOperationException
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw broken();
        }
    }

    /// <summary>檢查最上層的 <c>format</c>。新的格式可能換掉其他欄位，所以要在讀其他欄位之前呼叫。</summary>
    /// <param name="root">檔案的最上層。</param>
    /// <param name="current">程式認得的格式版本。</param>
    /// <param name="broken">建立要丟的例外：最上層不是物件，或 <c>format</c> 不對。</param>
    /// <param name="newer">建立要丟的例外：檔案來自比較新的版本。</param>
    public static void CheckFormat(JsonElement root, int current, Func<Exception> broken, Func<Exception> newer)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)) throw broken();
        if (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out var version) || version < current) throw broken();
        if (version > current) throw newer();
    }

    /// <summary>讀一段文字。</summary>
    /// <param name="value">欄位的值。</param>
    /// <param name="broken">建立要丟的例外：不是文字，或文字壞掉了。</param>
    public static string Text(JsonElement value, Func<Exception> broken)
    {
        if (value.ValueKind != JsonValueKind.String) throw broken();
        try
        {
            return value.GetString()!;
        }
        // 只剩一半的 surrogate 變不成 string
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            throw broken();
        }
    }
}
