using DeskKit.Core.Text;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>整理好的完整內文，存在內文檔，閱讀畫面顯示的就是這一份。</summary>
/// <param name="Text">內文，最多 <see cref="ContentCleaner.MaxTextLength"/> 字，保留換行。</param>
/// <param name="Format">只會是 <see cref="ContentFormat.PlainText"/> 或 <see cref="ContentFormat.Markdown"/>。</param>
/// <param name="Attachments">附件，最多 <see cref="ContentCleaner.MaxAttachments"/> 個，檔名整理過。</param>
/// <param name="IsTruncated">內文不完整：插件只抓了開頭，或主程式截斷了。</param>
/// <param name="AttachmentsTruncated">附件超過 <see cref="ContentCleaner.MaxAttachments"/> 個，後面的沒有列出來。</param>
public sealed record StoredContent(
    string Text, ContentFormat Format, IReadOnlyList<ContentAttachment> Attachments, bool IsTruncated, bool AttachmentsTruncated)
{
    /// <summary>內文裡可以直接顯示的圖片和影片，最多 <see cref="MediaLimits.MaxPerItem"/> 個。</summary>
    public IReadOnlyList<ContentMedia> Media { get; init; } = [];

    /// <summary>只有格式、字數和附件數，不列出內文和檔名，不小心寫進 log 才不會洩漏。</summary>
    public override string ToString() => $"StoredContent（{Format}，{Text.Length} 字，{Attachments.Count} 個附件）";
}

/// <summary>整理插件送來的完整內文。插件給什麼都要經過這裡，存進內文檔的是整理後的結果。</summary>
public static class ContentCleaner
{
    /// <summary>內文最多幾個 UTF-16 單位。</summary>
    public const int MaxTextLength = 20_000;

    /// <summary>附件最多列出幾個。</summary>
    public const int MaxAttachments = 50;

    /// <summary>附件檔名最多幾個字。</summary>
    public const int MaxAttachmentNameLength = 200;

    /// <summary>整理完是空的檔名改寫成這個。</summary>
    public const string NoFileName = "（沒有檔名）";

    /// <summary>
    /// 拿掉看不見的字元，限制長度和附件數量。看不懂的格式當成純文字。插件送了 null 或整理完什麼都沒有，回傳 null，通知照收，只是沒有內文。
    /// </summary>
    /// <param name="content">插件送來的，可以是 null，裡面也可以有 null。</param>
    /// <returns>整理好的內文，沒有內文就是 null。</returns>
    public static StoredContent? Clean(MessageContent? content)
    {
        if (content?.Text is not { } text) return null;

        var cleaned = MultilineText.Clean(text, MaxTextLength);
        var given = (content.Attachments ?? []).OfType<ContentAttachment>().ToList();
        List<ContentAttachment> attachments = [.. given.Take(MaxAttachments).Select(CleanAttachment)];
        if (cleaned.Text.Length == 0 && attachments.Count == 0) return null;

        var format = content.Format is ContentFormat.Markdown ? ContentFormat.Markdown : ContentFormat.PlainText;
        return new StoredContent(cleaned.Text, format, attachments, content.IsTruncated || cleaned.IsTruncated, given.Count > MaxAttachments)
        {
            Media = format == ContentFormat.Markdown ? CleanMedia(content.Media) : [],
        };
    }

    private static ContentAttachment CleanAttachment(ContentAttachment attachment) =>
        new(CleanText.Or(attachment.Name, MaxAttachmentNameLength, NoFileName), attachment.Size is >= 0 ? attachment.Size : null)
        {
            Reference = IsUsable(attachment.Reference) ? attachment.Reference : null,
            Checksum = CleanChecksum(attachment.Checksum),
        };

    private static IReadOnlyList<ContentMedia> CleanMedia(IReadOnlyList<ContentMedia>? media) => media is not { Count: > 0 } ? [] :
        [.. media.Where(m => m is { Kind: ContentMediaKind.Image or ContentMediaKind.Video } && IsUsable(m.Address) && IsUsable(m.Reference))
            .DistinctBy(m => m.Address).Take(MediaLimits.MaxPerItem)
            .Select(m => m with { Name = DisplayText.Clean(m.Name ?? "", MaxAttachmentNameLength) })];

    private static bool IsUsable(string? value) => value is { Length: > 0 and <= MediaLimits.MaxReferenceLength };

    // 使用者會拿去比對，看起來怪怪的就不要顯示
    private static ContentChecksum? CleanChecksum(ContentChecksum? checksum) =>
        checksum is { Algorithm: { Length: > 0 and <= 20 } algorithm, Value: { Length: >= 8 and <= 128 } value }
            && algorithm.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '/') && value.All(char.IsAsciiHexDigit)
            ? checksum with { Value = value.ToLowerInvariant() } : null;
}
