using System.Text;

namespace DeskNotifier.Core;

/// <summary>把例外寫進 log 的方法。</summary>
public static class ErrorText
{
    /// <summary>例外的型別、HResult 和呼叫堆疊，包含內層的例外，但是沒有訊息。訊息可能是外面來的文字，例如通知的標題。</summary>
    /// <param name="error">要記的例外。</param>
    /// <returns>可以直接寫進 log 的文字。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static string WithoutMessages(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var text = new StringBuilder();
        for (Exception? current = error; current is not null; current = current.InnerException)
            text.Append($"{current.GetType().FullName}（0x{current.HResult:X8}）{Environment.NewLine}{current.StackTrace}{Environment.NewLine}");
        return text.ToString();
    }
}
