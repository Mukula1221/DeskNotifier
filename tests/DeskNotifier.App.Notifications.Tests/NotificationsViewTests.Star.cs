using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;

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

    private static bool IsStarred(Desk desk, string id) => desk.Services.Notifications.Inbox.Single(i => i.Item.Id == id).IsStarred;

    [Fact]
    public Task Row_Star_TogglesAndSaysWhatItDoes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Assert.Equal(["打開網頁", "加星號", "標成已讀", "稍後提醒", "刪除"], RowButtons(window, "同事 A"));
        Assert.Equal("加星號", ToolTip.GetTip(ActionButton(window, "同事 A", "加星號")));
        Click(window, ActionButton(window, "同事 A", "加星號"));

        await HeadlessApp.Until(() => RowButtons(window, "同事 A").Contains("移除星號"), "按了加星號沒有變成移除星號");
        Assert.True(IsStarred(desk, "1"));
        Assert.Equal("移除星號", ToolTip.GetTip(ActionButton(window, "同事 A", "移除星號")));

        await WaitOutDoubleClick();
        Click(window, ActionButton(window, "同事 A", "移除星號"));

        await HeadlessApp.Until(() => RowButtons(window, "同事 A").Contains("加星號"), "按了移除星號沒有變回加星號");
        Assert.False(IsStarred(desk, "1"));
    });

    // 連點兩下的第二下被擋掉，星號不會加了又馬上拿掉
    [Fact]
    public Task DoubleClickStar_LeavesItStarred() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        DoubleClick(window, ActionButton(window, "同事 A", "加星號"));

        await HeadlessApp.Until(() => RowButtons(window, "同事 A").Contains("移除星號"), "連點兩下加星號之後沒有星號");
        Assert.True(IsStarred(desk, "1"));
    });

    // 有星號的，平常在時間左邊看得到實心的星號，不用滑過去才知道是哪幾則
    [Fact]
    public Task Row_Starred_ShowsTheStarWithoutHover() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Star(desk, "2");

        await HeadlessApp.Until(() => StarMark("同事 B").IsEffectivelyVisible, "加了星號，清單上看不到");
        Assert.False(StarMark("同事 C").IsEffectivelyVisible);
        Assert.Equal(0, ActionButton(window, "同事 B", "移除星號").Opacity);
        var (star, accent) = (StarMark("同事 B"), Resource(window, "DeskKitAccentBrush"));
        var time = Item(window, "同事 B").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("caption"));
        Assert.True(star.TranslatePoint(new Point(star.Bounds.Width, 0), window)!.Value.X <= time.TranslatePoint(default, window)!.Value.X, "星號不在時間的左邊");
        using (var frame = window.CaptureRenderedFrame()!)
            Assert.Equal(accent, PixelAt(frame, CenterOf(window, star)));

        // 回收桶沒有星號
        desk.Services.Notifications.MoveToTrash("demo", "2");
        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "回收桶沒有那一則");
        Assert.False(StarMark("同事 B").IsEffectivelyVisible);

        LineIcon StarMark(string title) => Item(window, title).GetVisualDescendants().OfType<LineIcon>().Single(i => i.Classes.Contains("star"));
    });

    [Fact]
    public Task Reading_Star_Toggles() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 B");

        Assert.Equal(["加星號", "標成未讀", "稍後提醒", "刪除", "打開網頁", "返回", "上一則，未讀", "下一則，未讀"], ReadingButtonNames(window));
        Click(window, ReadingButtonOrNull(window, "加星號")!);

        await HeadlessApp.Until(() => ReadingButtonNames(window).Contains("移除星號"), "閱讀畫面按了加星號沒有變成移除星號");
        Assert.True(IsStarred(desk, "2"));
    });

    [Fact]
    public Task Starred_Unstar_StaysUntilLeaving() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "1");
        Star(desk, "2");
        Click(window, NavRow(window, "已加星號"));
        await HeadlessApp.Until(() => Titles(window).Order().SequenceEqual(["同事 A", "同事 B"]), "已加星號沒有列出兩則");

        Click(window, ActionButton(window, "同事 A", "移除星號"));

        await HeadlessApp.Until(() => RowButtons(window, "同事 A").Contains("加星號"), "移除星號後那一則沒有留著");
        Assert.False(IsStarred(desk, "1"));
        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "所有通知沒有三則");
        Click(window, NavRow(window, "已加星號"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "離開再回來，移除星號的那一則還在");
    });

    // 讀過的那一則打開時什麼都沒變，星號要一打開就對，按了才會移除
    [Fact]
    public Task Reading_ReadAndStarred_ShowsTheStarRightAway() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.MarkRead("demo", "2");
        Star(desk, "2");
        await HeadlessApp.Until(() => RowButtons(window, "同事 B").Contains("移除星號"), "清單上那一則沒有星號");

        await OpenReadingAsync(desk, "同事 B");

        Assert.Equal(["移除星號", "標成未讀", "稍後提醒", "刪除", "打開網頁", "返回", "上一則，未讀", "下一則，未讀"], ReadingButtonNames(window));
        Click(window, ReadingButton(window, "移除星號"));
        await HeadlessApp.Until(() => !IsStarred(desk, "2"), "按了閱讀畫面的「移除星號」沒有移除");
    });

    [Fact]
    public Task Trash_HasNoStar() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "1");
        var notifications = desk.Services.Notifications;
        notifications.MoveToTrash(notifications.Inbox.Single(i => i.Item.Id == "1").ConnectionId, "1");

        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "回收桶沒有同事 A");

        Assert.Equal(["移回收件夾", "永久刪除"], RowButtons(window, "同事 A"));
        await OpenReadingAsync(desk, "同事 A");
        Assert.DoesNotContain("加星號", ReadingButtonNames(window));
        Assert.DoesNotContain("移除星號", ReadingButtonNames(window));
    });

    [Fact]
    public Task Star_EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "2");
        await HeadlessApp.Until(() => RowButtons(window, "同事 B").Contains("移除星號"), "加了星號那一列沒有移除星號");
        foreach (var look in Looks())
        {
            await UseLookAsync(desk, look);
            HeadlessApp.SaveLook(window, $"star-row-{look.Style}-{look.Mode}.png".ToLowerInvariant());
        }

        await OpenReadingAsync(desk, "同事 B");
        foreach (var look in Looks())
        {
            await UseLookAsync(desk, look);
            HeadlessApp.SaveLook(window, $"star-reading-{look.Style}-{look.Mode}.png".ToLowerInvariant());
        }
    });

    // 勾選後一次加星號：勾的有一則沒星號是「加星號」，全都有才是「移除星號」。勾選留著，和「標成已讀」一樣
    [Fact]
    public Task StarSelected_ThenUnstar_KeepsTheSelection() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "1");

        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 C"));
        var star = ButtonWith(SelectionBar(window), "加星號");
        Assert.True(star.TranslatePoint(default, window)!.Value.X < ButtonWith(SelectionBar(window), "標成已讀").TranslatePoint(default, window)!.Value.X);

        Click(window, star);

        await HeadlessApp.Until(() => IsStarred(desk, "3"), "勾的那幾則沒有加星號");
        Assert.True(IsStarred(desk, "1"));
        Assert.False(IsStarred(desk, "2"));
        Assert.Equal(["同事 A", "同事 C"], Selected(desk));
        Assert.False(HasButton(SelectionBar(window), "加星號"));

        Click(window, ButtonWith(SelectionBar(window), "移除星號"));

        await HeadlessApp.Until(() => !IsStarred(desk, "1") && !IsStarred(desk, "3"), "勾的那幾則沒有移除星號");
        Assert.Equal(["同事 A", "同事 C"], Selected(desk));
        Assert.True(HasButton(SelectionBar(window), "加星號"));
    });

    // 在「已加星號」一次移除，那幾則先留著，離開再回來才不見
    [Fact]
    public Task Starred_UnstarSelected_StaysUntilLeaving() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Star(desk, "1");
        Star(desk, "2");
        Click(window, NavRow(window, "已加星號"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "已加星號沒有列出兩則");

        Click(window, ListSelectAll(window));
        Click(window, ButtonWith(SelectionBar(window), "移除星號"));

        await HeadlessApp.Until(() => !IsStarred(desk, "1") && !IsStarred(desk, "2"), "勾的那幾則沒有移除星號");
        Assert.Equal(2, Titles(window).Count);
        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "所有通知沒有三則");
        Click(window, NavRow(window, "已加星號"));
        await HeadlessApp.Until(() => Texts(window).Contains("沒有加星號的通知"), "離開再回來，移除星號的還在");
    });

    [Fact]
    public Task Trash_SelectionBar_HasNoStar() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;

        Click(window, SelectBox(window, "同事 A"));

        Assert.True(HasButton(SelectionBar(window), "移回收件夾"));
        Assert.False(HasButton(SelectionBar(window), "加星號"));
        Assert.False(HasButton(SelectionBar(window), "移除星號"));
    });
}
