using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Tests;

// 星號
public sealed partial class NotificationsViewTests
{
    private static void Star(Desk desk, string id)
    {
        var notifications = desk.Services.Notifications;
        notifications.SetStarred([notifications.Inbox.Single(i => i.Item.Id == id)], true);
    }

    [Fact]
    public Task Nav_HasStarred_AfterSnoozed_WithoutACount() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Assert.Equal(["所有通知", "示範插件", "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(window));
        Assert.NotNull(NavItem(window, "已加星號").Icon);

        Star(desk, "1");
        Click(window, NavRow(window, "已加星號"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "已加星號沒有列出同事 A");

        Assert.Equal(0, NavItem(window, "已加星號").Count);
    });

    [Fact]
    public Task Starred_ListsOnlyStarredInbox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "1");
        Star(desk, "2");
        Snooze(desk, "2", Hour);

        Click(window, NavRow(window, "已加星號"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "已加星號應該只列同事 A");
        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => Titles(window).Contains("同事 A"), "加了星號的不在所有通知裡");
    });

    [Fact]
    public Task Starred_Empty_SaysSo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Click(window, NavRow(window, "已加星號"));

        await HeadlessApp.Until(() => Texts(window).Contains("沒有加星號的通知"), "空的時候沒有寫沒有加星號的通知");
    });

    [Fact]
    public Task Starred_HasTheReadFilters() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "1");

        Click(window, NavRow(window, "已加星號"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "已加星號沒有列出同事 A");

        Assert.True(FilterChip(window, ReadFilter.Unread).IsEffectivelyVisible);
    });
}
