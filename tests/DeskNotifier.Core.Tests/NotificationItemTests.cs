using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public class NotificationItemTests
{
    [Fact]
    public void ToString_HasNoContent()
    {
        // record 預設會印出所有內容，不小心寫進 log 就洩漏了信件主旨
        var item = new NotificationItem(
            "mail-1", "秘密標題", "秘密內文", DateTimeOffset.UnixEpoch, new Uri("https://example.com/secret"), new NotificationKind("封", "新信"), IsCatchUp: false);
        var result = new PollResult("10", [item]);

        Assert.Contains("mail-1", $"{item}");
        Assert.All([$"{item}", $"{result}"], text => Assert.DoesNotContain("secret", text.Replace("秘密", "secret")));
    }

    [Fact]
    public void Content_ToString_HasNoTextOrFileNames()
    {
        var content = new MessageContent("秘密的完整內文", ContentFormat.Markdown) { Attachments = [new("秘密報價單.pdf", 2048), new("秘密.txt", null)] };
        var item = new NotificationItem(
            "mail-1", "標題", "內文", DateTimeOffset.UnixEpoch, new Uri("https://example.com/"), new NotificationKind("封", "新信"), IsCatchUp: false) { Content = content };

        Assert.Equal("MessageContent（Markdown，7 字，2 個附件）", $"{content}");
        Assert.Equal("ContentAttachment（2048 bytes）", $"{content.Attachments[0]}");
        Assert.Equal("ContentAttachment（大小不明）", $"{content.Attachments[1]}");
        Assert.Equal("NotificationItem（mail-1）", $"{item}");
    }

    [Fact]
    public void Content_HasDefaults_AndIsCopiedWithTheItem()
    {
        var content = new MessageContent("內文", ContentFormat.PlainText);
        var item = new NotificationItem(
            "1", "標題", "內文", DateTimeOffset.UnixEpoch, new Uri("https://example.com/"), new NotificationKind("封", "新信"), IsCatchUp: false);

        Assert.Null(item.Content);
        Assert.Empty(content.Attachments);
        Assert.False(content.IsTruncated);
        Assert.Same(content, (item with { Content = content } with { IsCatchUp = true }).Content);
    }
}
