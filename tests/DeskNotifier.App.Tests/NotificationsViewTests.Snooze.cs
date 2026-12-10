using Avalonia.Controls;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;

namespace DeskNotifier.App.Tests;

// 稍後提醒。12/3 星期四上午十點，時區是 UTC
public sealed partial class NotificationsViewTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private void Snooze(Desk desk, string id, TimeSpan length)
    {
        var notifications = desk.Services.Notifications;
        notifications.Snooze([notifications.Inbox.Single(i => i.Item.Id == id)], _time.GetUtcNow() + length);
    }

    private static SideNavItem NavItem(MainWindow window, string text) => (SideNavItem)NavRow(window, text).DataContext!;

    private static List<string?> SelectionButtons(MainWindow window) =>
        [.. SelectionBar(window).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b is not CheckBox).Select(b => b.Content as string)];

    private async Task<Desk> OpenSnoozedWithThreeAsync()
    {
        var desk = await OpenWithThreeAsync();
        Snooze(desk, "1", Hour);
        Snooze(desk, "2", 2 * Hour);
        Snooze(desk, "3", 3 * Hour);
        Click(desk.Window, NavRow(desk.Window, "稍後提醒"));
        await HeadlessApp.Until(() => Titles(desk.Window).SequenceEqual(Three), "稍後提醒沒有三則");
        return desk;
    }

    [Fact]
    public Task Nav_HasSnoozedBetweenAllAndTrash_WithACount() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Assert.Equal(["所有通知", "示範插件", "稍後提醒", "回收桶", "插件", "設定"], NavTexts(window));
        Assert.NotNull(NavItem(window, "稍後提醒").Icon);
        Assert.Equal(0, NavItem(window, "稍後提醒").Count);

        Snooze(desk, "1", Hour);

        await HeadlessApp.Until(() => NavItem(window, "稍後提醒").Count == 1, "稍後提醒的數字沒有變成 1");
        Assert.Equal(2, NavItem(window, "所有通知").Count);
        Assert.Equal(["同事 B", "同事 C"], Titles(window));
    });

    [Fact]
    public Task SnoozedPlace_ListsByRemindTime_WithTheRemindTime() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Snooze(desk, "1", TimeSpan.FromDays(1));
        Snooze(desk, "2", 8 * Hour);

        Click(window, NavRow(window, "稍後提醒"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "稍後提醒沒有照提醒時間排");
        Assert.Equal(ListPlace.Snoozed, ListOf(desk).Place);
        Assert.Equal("稍後提醒", ListOf(desk).Heading);
        Assert.Equal(["今天 18:00", "明天 10:00"], Times(window));
        Assert.Equal(["今天", "明天"], Groups(window));
        HeadlessApp.SaveLook(window, "snoozed-list.png");
    });

    [Fact]
    public Task SnoozedPlace_HasNoFilters_AndSaysWhenEmpty() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Click(window, NavRow(window, "稍後提醒"));
        await HeadlessApp.Until(() => Texts(window).Contains("沒有稍後提醒的通知"), "稍後提醒是空的時候沒有說");
        Assert.False(ListSelectAll(window).IsEffectivelyVisible);

        Snooze(desk, "1", Hour);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "稍後提醒沒有那一則");
        Assert.True(ListSelectAll(window).IsEffectivelyVisible);
        Assert.False(FilterChip(window, ReadFilter.Unread).IsEffectivelyVisible);
        Assert.False(HasButton(window, "全部標成已讀"));
    });

    [Fact]
    public Task SnoozedPlace_Rows_CancelOrDelete() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        notifications.MarkRead("demo", "2");
        Snooze(desk, "1", Hour);
        Snooze(desk, "2", 2 * Hour);
        Click(window, NavRow(window, "稍後提醒"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 B"]), "稍後提醒沒有兩則");

        Assert.Equal(["取消提醒", "刪除"], RowButtons(window, "同事 A"));
        Assert.False(IsRead(window, "同事 A"));
        Assert.True(IsRead(window, "同事 B"));

        Click(window, TrashButton(window, "同事 B", "取消提醒"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "取消提醒之後還在稍後提醒");
        Assert.True(notifications.Inbox.Single(i => i.Item.Id == "2") is { IsRead: true, IsSnoozed: false });

        Click(window, RowButtonControls(window, "同事 A")[1]);
        await HeadlessApp.Until(() => Texts(window).Contains("沒有稍後提醒的通知"), "刪除之後還在稍後提醒");
        Assert.True(Assert.Single(notifications.Trash) is { IsRead: false, IsSnoozed: false });
        Assert.True(UndoBar(window).IsOpen);
    });

    [Fact]
    public Task SnoozedPlace_SelectionBar_CancelsOrDeletes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;

        Click(window, SelectBox(window, "同事 A"));

        Assert.Equal(["取消提醒", "刪除", "取消選取"], SelectionButtons(window));
        Click(window, ButtonWith(SelectionBar(window), "取消提醒"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "取消提醒之後還在稍後提醒");
        Assert.False(notifications.Inbox.Single(i => i.Item.Id == "1").IsSnoozed);
        Assert.False(ListOf(desk).HasSelection);

        Click(window, SelectBox(window, "同事 B"));
        Click(window, ButtonWith(SelectionBar(window), "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "刪除之後還在稍後提醒");
        Assert.Equal(["2"], notifications.Trash.Select(i => i.Item.Id));
    });

    [Fact]
    public Task SnoozedPlace_Open_DoesNotMarkItRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;

        Click(window, Item(window, "同事 A"));

        await HeadlessApp.Until(() => ListOf(desk).IsReading, "沒有打開閱讀畫面");
        var snoozed = desk.Services.Notifications.Snoozed;
        Assert.Equal(3, snoozed.Count);
        Assert.All(snoozed, i => Assert.False(i.WasRead));
    });

    [Fact]
    public Task Reminded_IsOnTopOfAll_WithTheRemindTime() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Snooze(desk, "3", Hour);

        _time.Advance(Hour);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C", "同事 A", "同事 B"]), "提醒的那一則沒有排到最上面");
        Assert.Equal(["剛剛", "1 小時前", "1 小時前"], Times(window));
        Assert.Equal(3, NavItem(window, "所有通知").Count);
    });
}
