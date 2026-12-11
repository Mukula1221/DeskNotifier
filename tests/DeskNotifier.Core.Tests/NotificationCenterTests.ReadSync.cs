using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

// 使用者在這裡標的已讀、未讀，要交給插件同步回來源
public sealed partial class NotificationCenterTests
{
    private readonly List<string> _readHere = [];

    private void WatchReadHere() =>
        _center.ReadChangedHere += (connection, changes) => _readHere.Add($"{connection} {string.Join(",", changes.Select(c => $"{c.ItemId}:{(c.IsRead ? "讀" : "未讀")}"))}");

    [Fact]
    public void MarkRead_TellsOnlyWhenItReallyChanged()
    {
        PublishMail(1);
        WatchReadHere();

        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "1");
        _center.MarkRead("mail", "gone");

        Assert.Equal(["mail 1:讀"], _readHere);
    }

    [Fact]
    public void MarkUnread_Tells()
    {
        PublishMail(1);
        _center.MarkRead("mail", "1");
        WatchReadHere();

        _center.MarkUnread("mail", "1");

        Assert.Equal(["mail 1:未讀"], _readHere);
    }

    [Fact]
    public void ManyAtOnce_EachConnectionGetsItsOwn()
    {
        PublishMail(1, 2);
        _center.Publish("chat", "聊天", Mail(3));
        _center.MarkRead("mail", "2");
        WatchReadHere();

        _center.MarkAllRead(_center.Inbox);

        Assert.Equal(["mail 1:讀", "chat 3:讀"], _readHere.Order(StringComparer.Ordinal).Reverse());

        _readHere.Clear();
        _center.MarkUnread(_center.Inbox.Where(i => i.ConnectionId == "mail").ToList());

        // 同一批裡每一則只出現一次，順序不重要
        var told = Assert.Single(_readHere);
        Assert.Equal(["1:未讀", "2:未讀"], told["mail ".Length..].Split(',').Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ToastButtons_Tell()
    {
        PublishMail(1, 2, 3);
        WatchReadHere();

        _toasts.ClickButton("item|mail|1", "read");
        _toasts.ClickButton("item|mail|2", "open");
        _toasts.Click("item|mail|3");

        Assert.Equal(["mail 1:讀", "mail 2:讀", "mail 3:讀"], _readHere);
    }

    // 插件說在別的地方讀過的，不能再送回去
    [Fact]
    public void ReadElsewhere_DoesNotTell()
    {
        PublishMail(1);
        WatchReadHere();

        _center.MarkReadElsewhere("mail", "1");

        Assert.True(InboxMail(1).IsRead);
        Assert.Empty(_readHere);
    }
}
