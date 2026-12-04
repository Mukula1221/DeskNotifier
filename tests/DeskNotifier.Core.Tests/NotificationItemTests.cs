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
}
