using DeskKit.Core.Text;

namespace DeskNotifier.Core.Notifications;

/// <summary>把內文轉成閱讀畫面畫的段落。</summary>
public static class ContentBlocks
{
    /// <summary>純文字切成段落，網址變成連結。</summary>
    /// <param name="content">整理好的內文。</param>
    /// <returns>段落。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> 是 null。</exception>
    public static IReadOnlyList<RichBlock> Of(StoredContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return PlainTextBlocks.Parse(content.Text);
    }

    /// <summary>沒有內文的通知，閱讀畫面顯示清單那一行預覽的全文。</summary>
    /// <param name="body">清單那一行的預覽，整理過。</param>
    /// <returns>段落。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> 是 null。</exception>
    public static IReadOnlyList<RichBlock> OfPreview(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return PlainTextBlocks.Parse(body);
    }
}
