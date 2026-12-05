using System.Text.RegularExpressions;

namespace DeskNotifier.Core;

/// <summary>
/// 插件的 Id 和 connectionId 的格式：小寫英文、數字和 <c>-</c>，開頭不能是 <c>-</c>，最長 64 個字。
/// 兩個值都會變成檔名，載入、匯入和存 checkpoint 都用這裡檢查。
/// </summary>
internal static partial class IdFormat
{
    /// <summary>格式對不對。null 算不對。</summary>
    public static bool IsValid(string? id) => id is not null && Pattern().IsMatch(id);

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}\z")]
    private static partial Regex Pattern();
}
