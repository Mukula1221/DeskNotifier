using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

// 使用者在這裡移到回收桶、移回收件夾的，要交給插件同步回來源
public sealed partial class NotificationCenterTests
{
    private readonly List<string> _trashHere = [];

    private void WatchTrashHere() =>
        _center.TrashChangedHere += (connection, changes) =>
            _trashHere.Add($"{connection} {string.Join(",", changes.Select(c => $"{c.ItemId}:{(c.IsTrashed ? "丟" : "回")}").Order(StringComparer.Ordinal))}");

    [Fact]
    public void MoveToTrash_AndRestore_TellOnlyWhenItReallyMoved()
    {
        PublishMail(1);
        WatchTrashHere();

        _center.Restore("mail", "1");
        _center.MoveToTrash("mail", "1");
        _center.MoveToTrash("mail", "1");
        _center.MoveToTrash("mail", "gone");
        _center.Restore("mail", "1");
        _center.Restore("mail", "1");

        Assert.Equal(["mail 1:丟", "mail 1:回"], _trashHere);
    }

    [Fact]
    public void ManyAtOnce_EachConnectionGetsItsOwnTrash()
    {
        PublishMail(1, 2, 3);
        _center.Publish("chat", "聊天", Mail(4));
        _center.MoveToTrash("mail", "2");
        WatchTrashHere();

        // 2 已經在回收桶
        var all = _center.Inbox.Concat(_center.Trash).ToList();
        _center.MoveToTrash(all);
        Assert.Equal(["chat 4:丟", "mail 1:丟,3:丟"], _trashHere.Order(StringComparer.Ordinal));

        _trashHere.Clear();
        _center.Restore(_center.Trash.Where(i => i.ConnectionId == "mail").ToList());
        Assert.Equal(["mail 1:回,2:回,3:回"], _trashHere);
    }

    // 工具自己清理的、永久刪除的、來源那邊刪掉的，都不是使用者按「刪除」
    [Fact]
    public void AutomaticCleanup_AndDeletingForever_DoNotTell()
    {
        PublishMail(1, 2, 3);
        _center.MoveToTrash("mail", "2");
        WatchTrashHere();

        _center.Delete("mail", "3");
        _center.EmptyTrash();
        _time.Advance(TimeSpan.FromDays(30) + TimeSpan.FromHours(1));
        PublishMail(4);
        Assert.Equal("1", Assert.Single(_center.Trash).Item.Id);
        _time.Advance(TimeSpan.FromDays(30) + TimeSpan.FromHours(1));
        PublishMail(5);

        Assert.DoesNotContain(_center.Trash, i => i.Item.Id == "1");
        Assert.Empty(_trashHere);
    }

    // 刪除的同時有別則滿 30 天，只說使用者刪的那一則
    [Fact]
    public void MoveToTrash_WhileOthersExpire_TellsOnlyTheChosenOne()
    {
        PublishMail(1);
        _time.Advance(TimeSpan.FromDays(29));
        PublishMail(2);
        WatchTrashHere();
        _time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromHours(2));

        _center.MoveToTrash("mail", "2");

        Assert.Equal(["mail 2:丟"], _trashHere);
    }
}
