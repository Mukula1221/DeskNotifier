using DeskKit.Core.Text;

namespace DeskNotifier.Core;

/// <summary>整理別人給的文字，例如插件的名稱、通知的標題。</summary>
internal static class CleanText
{
    /// <summary>用 <see cref="DisplayText.Clean"/> 整理成一行，整理完沒有字的話換成 <paramref name="fallback"/>。</summary>
    /// <param name="text">原本的文字，null 當成沒有字。</param>
    /// <param name="maxLength">最長幾個字，太長的截斷。</param>
    /// <param name="fallback">沒有字時用的文字，不會整理。</param>
    public static string Or(string? text, int maxLength, string fallback) =>
        DisplayText.Clean(text ?? "", maxLength) is { Length: > 0 } cleaned ? cleaned : fallback;
}
