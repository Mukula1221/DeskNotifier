using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;

namespace DeskNotifier.App.Tests;

// 閱讀畫面的「上一則」「下一則」，看 docs/superpowers/specs/2027-01-01-next-notification-design.md
public sealed partial class NotificationsViewTests
{
    private static Button Arrow(MainWindow window, string name) => ReadingOf(window).FindControl<Button>(name)!;

    private static bool HasDot(MainWindow window, string name) => Arrow(window, name).GetVisualDescendants().OfType<Ellipse>().Single().IsEffectivelyVisible;

    private static Task ShowsAsync(Desk desk, string title) => HeadlessApp.Until(() =>
    {
        desk.Window.UpdateLayout();
        return ListOf(desk).Reading?.Title == title;
    }, $"沒有換到「{title}」");

    [Fact]
    public Task Neighbors_FollowTheListOrder_AndStopAtBothEnds() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, Item(window, "同事 A"));
        await ShowsAsync(desk, "同事 A");
        Assert.Equal((false, true), (Arrow(window, "Previous").IsEffectivelyEnabled, Arrow(window, "Next").IsEffectivelyEnabled));

        // 滑鼠停在原地一直按
        var next = CenterOf(window, Arrow(window, "Next"));
        foreach (var title in new[] { "同事 B", "同事 C" })
        {
            Click(window, Arrow(window, "Next"));
            await ShowsAsync(desk, title);
            Assert.Equal(next, CenterOf(window, Arrow(window, "Next")));
        }

        Assert.Equal((true, false), (Arrow(window, "Previous").IsEffectivelyEnabled, Arrow(window, "Next").IsEffectivelyEnabled));
        await HeadlessApp.Until(() => desk.Services.Notifications.Inbox.All(i => i.IsRead), "看過的沒有標成已讀");

        Click(window, Arrow(window, "Previous"));
        await ShowsAsync(desk, "同事 B");
    });

    // 使用者 2027-01-01 要求：上一則、下一則是未讀的，箭頭上要有標記
    [Fact]
    public Task Neighbors_ThatAreUnread_HaveADot() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.MarkRead("demo", "3");
        Click(window, Item(window, "同事 A"));
        await ShowsAsync(desk, "同事 A");
        Assert.Equal((false, true), (HasDot(window, "Previous"), HasDot(window, "Next")));
        Assert.Equal(("上一則", "下一則，未讀"), (AutomationProperties.GetName(Arrow(window, "Previous")), AutomationProperties.GetName(Arrow(window, "Next"))));

        // 再下一則才是已讀的，不看
        Click(window, Arrow(window, "Next"));
        await ShowsAsync(desk, "同事 B");
        await HeadlessApp.Until(() => !HasDot(window, "Previous") && !HasDot(window, "Next"), "看過的還有圓點");

        // 正在看的時候來了新的，或別的地方改了已讀，圓點跟著變
        Publish(desk, Demo, "4", "同事 D", "剛剛傳的", TimeSpan.FromSeconds(90));
        await HeadlessApp.Until(() => HasDot(window, "Previous"), "新通知進來沒有圓點");
        desk.Services.Notifications.MarkUnread("demo", "3");
        await HeadlessApp.Until(() => HasDot(window, "Next"), "改成未讀沒有圓點");
        Assert.Equal("同事 B", ListOf(desk).Reading!.Title);
    });

    // 選「未讀」時一直看未讀的。看過的先留在清單上，順序才不會亂
    [Fact]
    public Task Neighbors_StayInsideTheFilter() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.MarkRead("demo", "2");
        ListOf(desk).Filter = ReadFilter.Unread;
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "沒有只列出未讀的");
        Click(window, Item(window, "同事 A"));
        await ShowsAsync(desk, "同事 A");

        Click(window, Arrow(window, "Next"));
        await ShowsAsync(desk, "同事 C");
        await HeadlessApp.Until(() => desk.Services.Notifications.Inbox.All(i => i.IsRead), "看過的沒有標成已讀");
        Click(window, Arrow(window, "Previous"));
        await ShowsAsync(desk, "同事 A");
    });

    // 回收桶的看完留在回收桶。稍後提醒的不標成已讀，標了就等於取消提醒
    [Theory, InlineData(true), InlineData(false)]
    public Task Neighbors_InTheTrashOrSnoozed_StayWhereTheyAre(bool inTrash) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        if (inTrash) foreach (var id in new[] { "1", "2", "3" }) center.MoveToTrash("demo", id);
        else center.Snooze([.. center.Inbox], _time.GetLocalNow().AddHours(3));
        ListOf(desk).Show(inTrash ? ListPlace.Trash : ListPlace.Snoozed);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有準備好");
        var titles = Titles(window);

        Click(window, Item(window, titles[0]));
        await ShowsAsync(desk, titles[0]);
        Click(window, Arrow(window, "Next"));
        await ShowsAsync(desk, titles[1]);

        Assert.Equal(3, (inTrash ? center.Trash : center.Snoozed).Count);
    });

    [Fact]
    public Task Neighbors_WithTheKeyboard() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        TabTo(window, Item(window, "同事 A"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "Header" }, "焦點沒有放在標頭");

        // 快速鍵：焦點在標題，報讀程式才會念
        Press(window, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await ShowsAsync(desk, "同事 B");
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "Header" }, "焦點沒有放在標頭");
        Press(window, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        await ShowsAsync(desk, "同事 A");

        // 到頭了，再按沒有作用
        Press(window, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Assert.Equal("同事 A", ListOf(desk).Reading!.Title);

        // 在按鈕上一直按 Enter。到最後一則時按鈕不能按了，焦點不能不見
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "Header" }, "焦點沒有放在標頭");
        TabTo(window, Arrow(window, "Next"));
        Press(window, PhysicalKey.Enter);
        await ShowsAsync(desk, "同事 B");
        RunJobs(window);
        Assert.Same(Arrow(window, "Next"), Focused(window));
        Press(window, PhysicalKey.Enter);
        await ShowsAsync(desk, "同事 C");
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "Header" }, "焦點不見了");
    });

    // 返回時停在最後看的那一則，不是一開始點開的
    [Fact]
    public Task Back_ReturnsToTheLastOneShown_EvenWhenItIsOutOfView() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(inbox: 80, trash: 0, body: "內容");
        await using var desk = Open();
        var window = desk.Window;
        await HeadlessApp.Until(() => Items(window).Any(), "清單沒有準備好");
        Click(window, Items(window).First(IsInView));
        await HeadlessApp.Until(() => ListOf(desk).Reading is not null, "沒有打開閱讀畫面");
        for (var i = 0; i < 40; i++) ListOf(desk).Reading!.NextCommand.Execute(null);
        var last = ListOf(desk).Reading!.ItemId;
        Assert.Equal(last, ListOf(desk).Groups.SelectMany(g => g.Items).ElementAt(40).ItemId);

        ListOf(desk).Reading!.BackCommand.Execute(null);

        await HeadlessApp.Until(() => IsItem(Focused(window), last), "焦點沒有回到最後看的那一則");
        window.UpdateLayout();
        Assert.True(IsInView((Button)Focused(window)!), "最後看的那一則在畫面外");
    });

    // 刪掉之後回到清單，不自動打開下一則
    [Fact]
    public Task Delete_AfterMovingToTheNextOne_GoesBackToTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, Item(window, "同事 A"));
        await ShowsAsync(desk, "同事 A");
        Click(window, Arrow(window, "Next"));
        await ShowsAsync(desk, "同事 B");

        Click(window, ReadingButton(window, "刪除"));

        await HeadlessApp.Until(() => ListOf(desk).Reading is null && Titles(window).SequenceEqual(["同事 A", "同事 C"]), "沒有回到清單");
        await HeadlessApp.Until(() => IsItem(Focused(window), "3"), "焦點沒有到原本位置的下一則");
    });

    // 視窗最窄時不能和右邊的按鈕疊在一起
    [Fact]
    public Task Arrows_FitAtTheMinimumWindowWidth() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");
        window.Width = window.MinWidth;
        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            window.UpdateLayout();
            var next = Arrow(window, "Next");
            var right = next.TranslatePoint(new Point(next.Bounds.Width, 0), window)!.Value.X;
            var star = ReadingButton(window, "加星號").TranslatePoint(default, window)!.Value.X;
            Assert.True(right + 8 <= star, $"{look}：箭頭的右邊 {right} 太靠近星號 {star}");
        }
    });
}
