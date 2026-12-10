using DeskKit.Core.Toasts;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

// 通知規則和暫停通知。Start 是 2026-12-03 星期四 10:00，FakeTimeProvider 的時區是 UTC
public sealed partial class NotificationCenterTests
{
    private static readonly ToastRules NoAds = new() { MutedWords = ["廣告"] };

    private void PublishAd(int number) => _center.Publish("mail", MailPlugin.Name, Mail(number) with { Body = $"週年慶廣告 {number}" });

    [Fact]
    public void Rules_Muted_StaysInInboxWithoutToast()
    {
        _center.Rules = NoAds;

        PublishAd(1);

        Assert.Empty(_toasts.Visible);
        Assert.Equal(0, _toasts.ShownCount);
        Assert.Equal(1, _center.UnreadCount);
        Assert.Equal(1, _changes);
    }

    [Fact]
    public void Rules_UseTheTitleWithoutThePluginName()
    {
        _center.Rules = new ToastRules { MutedWords = ["信箱"] };

        PublishMail(1);

        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void Rules_BurstCountsOnlyAllowed()
    {
        _center.Rules = NoAds;

        PublishMail(1, 2, 3);
        PublishAd(4);
        PublishAd(5);
        Assert.Equal(["item|mail|1", "item|mail|2", "item|mail|3"], VisibleIds);

        PublishMail(6);
        Assert.Equal(new Toast("burst|mail", "信箱", "有 4 則新通知"), Assert.Single(_toasts.Visible));
        Assert.Equal(6, _center.UnreadCount);
    }

    [Fact]
    public void Rules_CatchUp_CountsOnlyAllowed()
    {
        _center.Rules = NoAds;
        StartCatchUp(MailPlugin);

        _center.Publish("mail", MailPlugin.Name, Mail(1) with { IsCatchUp = true });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { IsCatchUp = true, Body = "廣告" });
        _center.Publish("mail", MailPlugin.Name, Mail(3) with { IsCatchUp = true });
        _center.CatchUpFinished("mail");

        Assert.Equal(new Toast("catch-up", "Desk Notifier", "你不在時有 2 封新信"), Assert.Single(_toasts.Visible));
    }

    [Fact]
    public void Rules_CatchUp_OneAllowed_ShowsThatOne()
    {
        _center.Rules = NoAds;
        StartCatchUp(MailPlugin);

        _center.Publish("mail", MailPlugin.Name, Mail(1) with { IsCatchUp = true, Body = "廣告" });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { IsCatchUp = true });
        _center.CatchUpFinished("mail");

        Assert.Equal(["item|mail|2"], VisibleIds);
    }

    [Fact]
    public void Rules_CatchUp_AllBlocked_NoToast()
    {
        _center.Rules = NoAds;
        StartCatchUp(MailPlugin);

        _center.Publish("mail", MailPlugin.Name, Mail(1) with { IsCatchUp = true, Body = "廣告" });
        _center.Publish("mail", MailPlugin.Name, Mail(2) with { IsCatchUp = true, Body = "廣告" });
        _center.CatchUpFinished("mail");
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, _toasts.ShownCount);
        Assert.Equal(2, _center.UnreadCount);
    }

    // 規則看的是跳出來那一刻的時間，不是收到的時間
    [Fact]
    public void Rules_HeldItem_CheckedWhenItAppears()
    {
        _center.Rules = new ToastRules { QuietOutsideWorkHours = true, WorkStartHour = 9, WorkEndHour = 11 };
        _time.Advance(TimeSpan.FromSeconds(59 * 60 + 30));

        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { HoldFor = TimeSpan.FromSeconds(60) });
        Advance(60);

        Assert.Single(_center.Inbox);
        Assert.Equal(0, _toasts.ShownCount);
    }

    [Fact]
    public void Rules_Changed_AppliesToTheNextOne()
    {
        PublishAd(1);
        _center.Rules = NoAds;
        PublishAd(2);

        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void MutedConnection_StaysInInboxWithoutToast_OthersStillShow()
    {
        _center.MutedConnections = ["mail"];

        PublishMail(1);
        _center.Publish("chat", ChatPlugin.Name, Chat(1));

        Assert.Equal(["item|chat|1"], VisibleIds);
        Assert.Equal(2, _center.UnreadCount);
        Assert.Equal(["mail"], _center.MutedConnections);
    }

    // 使用者自己把這一組關掉的，「一定要跳的人」也不跳
    [Fact]
    public void MutedConnection_BeatsAlwaysFrom()
    {
        _center.Rules = new ToastRules { AlwaysFrom = ["寄件人"] };
        _center.MutedConnections = ["mail"];

        PublishMail(1);

        Assert.Equal(0, _toasts.ShownCount);
    }

    [Fact]
    public void MutedConnection_CatchUp_CountsOnlyTheOthers()
    {
        _center.MutedConnections = ["mail"];
        StartCatchUp(MailPlugin);
        StartCatchUp(ChatPlugin);

        _center.Publish("mail", MailPlugin.Name, Mail(1) with { IsCatchUp = true });
        _center.Publish("chat", ChatPlugin.Name, Chat(1) with { IsCatchUp = true });
        _center.CatchUpFinished("mail");
        _center.CatchUpFinished("chat");

        Assert.Equal(["item|chat|1"], VisibleIds);
    }

    // 斷線、需要登入和內容無關，使用者還是要知道
    [Fact]
    public void MutedConnection_StatusStillShows()
    {
        _center.MutedConnections = ["mail"];

        _center.ShowStatus("mail", "信箱 需要重新登入", "帳號或密碼錯誤");

        Assert.Equal(1, _toasts.ShownCount);
    }

    [Fact]
    public void MutedConnection_Changed_AppliesToTheNextOne_AndKeepsShown()
    {
        PublishMail(1);
        _center.MutedConnections = ["mail"];
        PublishMail(2);
        Assert.Equal(["item|mail|1"], VisibleIds);

        _center.MutedConnections = [];
        PublishMail(3);
        Assert.Equal(["item|mail|1", "item|mail|3"], VisibleIds);
    }

    [Fact]
    public void MutedConnections_Null_Throws() => Assert.Throws<ArgumentNullException>(() => _center.MutedConnections = null!);

    [Fact]
    public void Pause_BlocksItemsAndStatus()
    {
        _center.Pause(TimeSpan.FromHours(1));

        PublishMail(1);
        _center.ShowStatus("mail", "信箱 需要重新登入", "帳號或密碼錯誤");

        Assert.Equal(0, _toasts.ShownCount);
        Assert.Equal(1, _center.UnreadCount);
        Assert.Equal(Start + TimeSpan.FromHours(1), _center.PausedUntil);
    }

    // 「一定要跳的人」也不跳：暫停是使用者剛剛自己按的
    [Fact]
    public void Pause_BeatsAlwaysFrom()
    {
        _center.Rules = new ToastRules { AlwaysFrom = ["寄件人"] };
        _center.Pause(TimeSpan.FromHours(1));

        PublishMail(1);

        Assert.Equal(0, _toasts.ShownCount);
    }

    [Fact]
    public void Pause_EndsByItself_RaisesPauseChanged()
    {
        var raised = 0;
        _center.PauseChanged += () => raised++;

        _center.Pause(TimeSpan.FromHours(1));
        Assert.Equal(1, raised);

        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.NotNull(_center.PausedUntil);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(_center.PausedUntil);
        Assert.Equal(2, raised);
        PublishMail(1);
        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void Resume_ShowsTheNextOne_AndTheOldCountdownDoesNothing()
    {
        var raised = 0;
        _center.PauseChanged += () => raised++;
        _center.Pause(TimeSpan.FromHours(1));
        PublishMail(1);

        _center.Resume();
        Assert.Null(_center.PausedUntil);
        Assert.Equal(2, raised);
        PublishMail(2);
        Assert.Equal(["item|mail|2"], VisibleIds);

        // 舊的倒數到了不能再發一次
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(2, raised);
    }

    [Fact]
    public void Pause_Again_ExtendsFromNow()
    {
        _center.Pause(TimeSpan.FromHours(1));
        _time.Advance(TimeSpan.FromMinutes(30));
        _center.Pause(TimeSpan.FromHours(1));

        _time.Advance(TimeSpan.FromMinutes(45));

        Assert.Equal(Start + TimeSpan.FromMinutes(90), _center.PausedUntil);
    }

    [Fact]
    public void Pause_DoesNotWithdrawShown()
    {
        PublishMail(1);

        _center.Pause(TimeSpan.FromHours(1));

        Assert.Equal(["item|mail|1"], VisibleIds);
    }

    [Fact]
    public void Resume_WhenNotPaused_ChangesNothing()
    {
        var raised = 0;
        _center.PauseChanged += () => raised++;

        _center.Resume();

        Assert.Equal(0, raised);
    }
}
