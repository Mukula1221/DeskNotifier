using DeskKit.Core.Toasts;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

// 稍後提醒。Start 是 2026-12-03 星期四 10:00，FakeTimeProvider 的時區是 UTC
public sealed partial class NotificationCenterTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private StoredItem InboxMail(int number) => _center.Inbox.Single(i => i.ConnectionId == "mail" && i.Item.Id == $"{number}");

    private void SnoozeMail(int number, TimeSpan length) => _center.Snooze([InboxMail(number)], _time.GetUtcNow() + length);

    [Fact]
    public void Snooze_LeavesInbox_AndUnreadCount_AndWithdrawsTheToast()
    {
        _center.StartReminders();
        PublishMail(1, 2);
        var changes = _changes;

        SnoozeMail(1, Hour);

        Assert.Equal(["2"], _center.Inbox.Select(i => i.Item.Id));
        Assert.Equal(1, _center.UnreadCount);
        Assert.Equal(["1"], _center.Snoozed.Select(i => i.Item.Id));
        Assert.Equal(["item|mail|2"], VisibleIds);
        Assert.Equal(changes + 1, _changes);
    }

    [Fact]
    public void Snoozed_ComesFirstWhenRemindedFirst()
    {
        PublishMail(1, 2);

        SnoozeMail(1, 2 * Hour);
        SnoozeMail(2, Hour);

        Assert.Equal(["2", "1"], _center.Snoozed.Select(i => i.Item.Id));
    }

    [Fact]
    public void Due_BecomesUnread_AndShowsTheItem()
    {
        _center.StartReminders();
        PublishMail(1);
        _center.MarkRead("mail", "1");
        SnoozeMail(1, Hour);

        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _center.UnreadCount);

        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal([ItemToast("item|mail|1", "信箱：寄件人 1", "主旨 1")], _toasts.Visible);
        Assert.Equal(1, _center.UnreadCount);
        Assert.Empty(_center.Snoozed);
        Assert.Equal(Start + Hour, Assert.Single(_center.Inbox).RemindedAt);
    }

    // 取消之後沒有要提醒的，倒數會停掉。再設一個更晚的，要重新開始倒數
    [Fact]
    public void SnoozedAgainForLonger_AfterCancelling_StillReminds()
    {
        _center.StartReminders();
        PublishMail(1);
        SnoozeMail(1, Hour);
        _center.CancelSnooze([.. _center.Snoozed]);
        _center.MarkRead("mail", "1");
        SnoozeMail(1, 2 * Hour);

        _time.Advance(Hour);
        Assert.Empty(_toasts.Visible);
        _time.Advance(Hour);

        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void TwoDueTogether_AreMerged_AndClickOpensTheList()
    {
        _center.StartReminders();
        PublishMail(1, 2);
        _center.Snooze([.. _center.Inbox], _time.GetUtcNow() + Hour);

        _time.Advance(Hour);

        Assert.Equal([new Toast("remind", "Desk Notifier", "有 2 則稍後提醒的通知")], _toasts.Visible);
        Assert.Equal(2, _center.UnreadCount);

        // 兩則都讀過才收回
        _center.MarkRead("mail", "1");
        Assert.Equal(["remind"], VisibleIds);
        _toasts.Click("remind");
        Assert.Equal(1, _listRequests);
        _center.MarkRead("mail", "2");
        Assert.Equal("withdraw remind", _toasts.Calls[^1]);
    }

    [Fact]
    public void Due_WhilePaused_ReturnsWithoutToast()
    {
        _center.StartReminders();
        PublishMail(1);
        SnoozeMail(1, Hour);
        _center.Pause(2 * Hour);

        _time.Advance(Hour);

        Assert.Empty(_toasts.Visible);
        Assert.Equal(1, _center.UnreadCount);
        Assert.Empty(_center.Snoozed);
    }

    [Fact]
    public void Due_IgnoresMutedConnectionAndRules()
    {
        _center.StartReminders();
        _center.MutedConnections = ["mail"];
        _center.Rules = new ToastRules { MutedWords = ["寄件人"] };
        PublishMail(1);
        Assert.Empty(_toasts.Visible);
        SnoozeMail(1, Hour);

        _time.Advance(Hour);

        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void Due_WithHideContent_ShowsOnlyTheKind()
    {
        _center.StartReminders();
        _center.HideContent = true;
        PublishMail(1);
        SnoozeMail(1, Hour);

        _time.Advance(Hour);

        Assert.Equal([new Toast("item|mail|1", "信箱", "1 封新信") { Buttons = [OpenButton, ReadButton, SnoozeButton] }], _toasts.Visible);
    }

    [Fact]
    public void SnoozeButton_SnoozesForAnHour()
    {
        _center.StartReminders();
        PublishMail(1);

        _toasts.ClickButton("item|mail|1", "snooze");

        Assert.Empty(_toasts.Visible);
        Assert.Equal(Start + Hour, Assert.Single(_center.Snoozed).RemindAt);
        Assert.Equal(0, _listRequests);
        Assert.Empty(_opened);
        _time.Advance(Hour);
        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void SnoozeButton_OnAGoneItem_DoesNothing()
    {
        PublishMail(1);

        _toasts.ClickButton("item|mail|gone", "snooze");

        Assert.Empty(_center.Snoozed);
        Assert.Equal(0, _listRequests);
    }

    [Fact]
    public void MarkRead_WhileSnoozed_NoReminder()
    {
        _center.StartReminders();
        PublishMail(1);
        SnoozeMail(1, Hour);

        _center.MarkRead("mail", "1");

        Assert.Empty(_center.Snoozed);
        Assert.True(Assert.Single(_center.Inbox).IsRead);
        _time.Advance(2 * Hour);
        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void MovedToTrash_Deleted_OrConnectionForgotten_WhileSnoozed_NoReminder()
    {
        _center.StartReminders();
        PublishMail(1, 2);
        _center.Publish("chat", ChatPlugin.Name, Chat(3));
        SnoozeMail(1, Hour);
        SnoozeMail(2, Hour);
        _center.Snooze([.. _center.Inbox], _time.GetUtcNow() + Hour);

        Assert.True(_center.MoveToTrash("mail", "1"));
        _center.Delete("mail", "2");
        _center.ForgetConnection("chat");

        Assert.Empty(_center.Snoozed);
        Assert.False(Assert.Single(_center.Trash).IsSnoozed);
        _time.Advance(2 * Hour);
        Assert.Equal(3, _toasts.ShownCount);
        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public void BeforeStartReminders_NothingIsReminded()
    {
        PublishMail(1);
        SnoozeMail(1, Hour);

        _time.Advance(2 * Hour);
        Assert.Equal(1, _toasts.ShownCount);
        Assert.Single(_center.Snoozed);

        _center.StartReminders();
        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void AfterRestart_DueOnesShowAtStart_AndTheRestOnTime()
    {
        PublishMail(1, 2);
        SnoozeMail(1, Hour);
        SnoozeMail(2, 3 * Hour);

        Restart();
        _time.Advance(2 * Hour);
        _center.StartReminders();

        Assert.Equal(["item|mail|1"], VisibleIds);
        _time.Advance(Hour);
        Assert.Equal(["item|mail|1", "item|mail|2"], VisibleIds);
    }

    // 倒數最長 1 分鐘，後來設的比較早的不會等到下一次才提醒
    [Fact]
    public void EarlierSnooze_IsNotLate()
    {
        _center.StartReminders();
        PublishMail(1, 2);
        SnoozeMail(1, 3 * Hour);
        Advance(30);

        SnoozeMail(2, TimeSpan.FromSeconds(10));
        Advance(10);

        Assert.Equal(["item|mail|2"], VisibleIds);
    }

    // 沒有新通知、也沒有人操作的時候，照樣每分鐘看一次
    [Fact]
    public void LongSnooze_IsRemindedOnTime_WithoutAnythingElseHappening()
    {
        _center.StartReminders();
        PublishMail(1);
        SnoozeMail(1, 3 * Hour);

        _time.Advance(3 * Hour - TimeSpan.FromSeconds(1));
        Assert.Empty(_toasts.Visible);
        Advance(1);

        Assert.Equal(["item|mail|1"], VisibleIds);
    }
}
