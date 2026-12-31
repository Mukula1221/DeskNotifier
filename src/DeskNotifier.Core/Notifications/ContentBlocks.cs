using DeskKit.Core.Text;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>把內文轉成閱讀畫面畫的段落。</summary>
public static class ContentBlocks
{
    /// <summary>Markdown 照白名單轉成區塊，其他格式當成純文字切成段落，網址變成連結。</summary>
    /// <param name="content">整理好的內文。</param>
    /// <param name="media">可以直接顯示的圖片和影片，key 是 Markdown 裡寫的網址。沒有給的都是連結。</param>
    /// <returns>段落。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> 是 null。</exception>
    public static IReadOnlyList<RichBlock> Of(StoredContent content, IReadOnlyDictionary<string, ShownMedia>? media = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return content.Format == ContentFormat.Markdown ? MarkdownBlocks.Parse(content.Text, media) : PlainTextBlocks.Parse(content.Text);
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
