using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public class ContentCleanerTests
{
    [Fact]
    public void NoContent_OrNoText_MeansNoContent()
    {
        Assert.Null(ContentCleaner.Clean(null));
        Assert.Null(ContentCleaner.Clean(new MessageContent(null!, ContentFormat.PlainText)));
        Assert.Null(ContentCleaner.Clean(new MessageContent("\u200B\n\n  \n", ContentFormat.PlainText)));
    }

    [Fact]
    public void Text_KeepsLineBreaksAndIndents_WithoutHiddenCharacters()
    {
        var cleaned = ContentCleaner.Clean(new MessageContent("各位好，\r\n\r\n\r\n\r\n- 登入\u202E改版  \n    var x = 1;\u0007", ContentFormat.Markdown));

        Assert.Equal(new StoredContent("各位好，\n\n- 登入改版\n    var x = 1;", ContentFormat.Markdown, [], false, false), cleaned! with { Attachments = [] });
    }

    [Fact]
    public void UnknownFormats_AreShownAsPlainText() =>
        Assert.Equal(ContentFormat.PlainText, ContentCleaner.Clean(new MessageContent("內文", (ContentFormat)7))!.Format);

    [Fact]
    public void LongText_IsTruncated_AndSaysSo()
    {
        var cleaned = ContentCleaner.Clean(new MessageContent(new string('字', 25_000), ContentFormat.PlainText))!;

        Assert.Equal(ContentCleaner.MaxTextLength, cleaned.Text.Length);
        Assert.True(cleaned.IsTruncated);
        Assert.False(cleaned.AttachmentsTruncated);
    }

    [Fact]
    public void PluginsThatOnlyFetchedTheStart_AreTruncatedToo() =>
        Assert.True(ContentCleaner.Clean(new MessageContent("開頭", ContentFormat.PlainText) { IsTruncated = true })!.IsTruncated);

    [Fact]
    public void Attachments_AreCleaned_AndLimitedTo50()
    {
        List<ContentAttachment> given = [new("報價\u202Egpj.exe", 32_768), null!, new("\u200B", -5), new(null!, null), .. Enumerable.Range(1, 60).Select(i => new ContentAttachment($"{i}.txt", i))];

        var cleaned = ContentCleaner.Clean(new MessageContent("", ContentFormat.PlainText) { Attachments = given })!;

        Assert.Equal(50, cleaned.Attachments.Count);
        Assert.Equal(new ContentAttachment("報價gpj.exe", 32_768), cleaned.Attachments[0]);
        Assert.Equal(new ContentAttachment(ContentCleaner.NoFileName, null), cleaned.Attachments[1]);
        Assert.Equal(new ContentAttachment(ContentCleaner.NoFileName, null), cleaned.Attachments[2]);
        Assert.Equal("47.txt", cleaned.Attachments[^1].Name);
        Assert.True(cleaned.AttachmentsTruncated);
        Assert.False(cleaned.IsTruncated);
        Assert.Equal("", cleaned.Text);
    }

    [Fact]
    public void ExactlyFiftyAttachments_AreNotTruncated() =>
        Assert.False(ContentCleaner.Clean(new MessageContent("內文", ContentFormat.PlainText)
        {
            Attachments = [.. Enumerable.Range(1, 50).Select(i => new ContentAttachment($"{i}.txt", i))],
        })!.AttachmentsTruncated);

    [Fact]
    public void NullAttachmentList_MeansNoAttachments() =>
        Assert.Empty(ContentCleaner.Clean(new MessageContent("內文", ContentFormat.PlainText) { Attachments = null! })!.Attachments);

    [Fact]
    public void ToString_HasNoTextOrFileNames() =>
        Assert.Equal("StoredContent（PlainText，4 字，1 個附件）", $"{new StoredContent("秘密內文", ContentFormat.PlainText, [new("秘密.pdf", 1)], false, false)}");
}
