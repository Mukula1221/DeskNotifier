using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.Tests;

// 設計：docs/superpowers/specs/2026-12-29-interface-refresh-design.md 第 6 節，在一則通知上按右鍵的選單
public sealed partial class NotificationsViewTests
{
    [Fact]
    public Task Menu_HasWhatTheRowCanDo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        Star(desk, "2");
        notifications.MarkRead("demo", "2");
        await HeadlessApp.Until(() => IsRead(window, "同事 B") && RowButtons(window, "同事 B").Contains("移除星號"), "清單沒有準備好");

        Assert.Equal(["打開網頁", "加星號", "標成已讀", "稍後提醒", "—", "刪除"], MenuOf(window, "同事 A"));
        Assert.Equal(["打開網頁", "移除星號", "標成未讀", "稍後提醒", "—", "刪除"], MenuOf(window, "同事 B"));

        Snooze(desk, "1", Hour);
        Click(window, NavRow(window, "稍後提醒"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "稍後提醒沒有那一則");
        Assert.Equal(["打開網頁", "加星號", "取消提醒", "—", "刪除"], MenuOf(window, "同事 A"));

        notifications.MoveToTrash("demo", "2");
        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "回收桶沒有那一則");
        Assert.Equal(["打開網頁", "移回收件夾", "—", "永久刪除"], MenuOf(window, "同事 B"));
    });

    // 網址不能安全打開的沒有「打開網頁」。分段標題和空白的地方沒有選單
    [Fact]
    public Task Menu_OnlyOnARow_AndOnlyWithASafeAddress() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.Publish(Demo.Id, Demo.Name, new NotificationItem(
            "4", "同事 D", "網址是 http", _time.GetUtcNow(), new Uri("http://demo.example.com/messages/4"), new NotificationKind("則", "私訊"), IsCatchUp: false));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");
        Assert.Equal(["加星號", "標成已讀", "稍後提醒", "—", "刪除"], MenuOf(window, "同事 D"));

        var group = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("group") && t.IsEffectivelyVisible);
        RightClick(window, CenterOf(window, group));
        Assert.Null(OpenedMenu(window));
    });

    [Fact]
    public Task Menu_StarReadAndOpen_ActOnThatRow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Choose(window, "同事 B", "加星號");
        await HeadlessApp.Until(() => RowButtons(window, "同事 B").Contains("移除星號"), "沒有加上星號");
        Choose(window, "同事 B", "標成已讀");
        await HeadlessApp.Until(() => IsRead(window, "同事 B"), "沒有標成已讀");
        Choose(window, "同事 C", "打開網頁");
        await HeadlessApp.Until(() => IsRead(window, "同事 C"), "打開網頁沒有標成已讀");

        Assert.Equal(new Uri("https://demo.example.com/messages/3"), Assert.Single(_opened));
        Assert.False(IsRead(window, "同事 A"));
        Assert.False(ListOf(desk).IsReading);
        Assert.Equal(Three, Titles(window));
    });

    [Fact]
    public Task Menu_DeleteAndSnooze_LeaveTheList_AndCanBeUndone() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;

        Choose(window, "同事 B", "刪除");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "刪除之後還在清單上");
        Assert.Equal("2", Assert.Single(notifications.Trash).Item.Id);

        // 焦點接到補上來的那一則，用滑鼠按的不畫外框
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "焦點沒有移到下一則");
        Assert.DoesNotContain(":focus-visible", Item(window, "同事 C").Classes);
        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "復原沒有放回來");

        // 稍後提醒的下一層和閱讀畫面的選單一樣
        var choices = OpenSnoozeChoices(window, "同事 A");
        Assert.Equal(["30 分鐘後 10:30", "1 小時後 11:00", "今天下班前 18:00", "明天上班時 週五 09:00", "下週一上班時 12/7 09:00", "自訂…"], choices.Select(i => AutomationProperties.GetName(i) ?? i.Header as string));
        Click(window, choices[1]);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "稍後提醒之後還在清單上");
        Assert.Equal(_time.GetUtcNow() + Hour, Assert.Single(notifications.Snoozed).RemindAt);
        Assert.Contains("會在 今天 11:00 提醒", Texts(UndoBar(window)));
        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "復原沒有放回來");
        Assert.Empty(notifications.Snoozed);
    });

    [Fact]
    public Task Menu_CustomSnooze_AsksForTheTime() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, OpenSnoozeChoices(window, "同事 A").Single(i => i.Header as string == "自訂…"));

        var dialog = await DialogAsync<SnoozeDialog>(window);
        Click(dialog, ButtonWith(dialog, "設定提醒"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Titles(window).SequenceEqual(["同事 B", "同事 C"]), "設定之後那一則還在清單上");
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromMinutes(30), Assert.Single(desk.Services.Notifications.Snoozed).RemindAt);
    });

    [Fact]
    public Task Menu_InSnoozedAndTrash_LeavesTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;

        Choose(window, "同事 A", "取消提醒");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "取消提醒之後還在");
        Assert.False(notifications.Inbox.Single(i => i.Item.Id == "1").IsSnoozed);

        // 打開網頁就算處理過了，提醒一起取消
        Choose(window, "同事 B", "打開網頁");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "打開網頁之後還在稍後提醒");

        foreach (var id in new[] { "1", "2" }) notifications.MoveToTrash("demo", id);
        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 B"]), "回收桶沒有兩則");
        Choose(window, "同事 A", "移回收件夾");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "移回收件夾之後還在回收桶");

        // 永久刪除要先問，取消就什麼都沒有變
        Choose(window, "同事 B", "永久刪除");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");
        Assert.Single(notifications.Trash);
        Choose(window, "同事 B", "永久刪除");
        dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "刪除"));
        await HeadlessApp.Until(() => notifications.Trash.Count == 0, "沒有永久刪除");
    });

    // 在勾選的那幾則上按右鍵是對全部勾選的做，在沒勾的上面按只對那一則，勾選留著
    [Fact]
    public Task Menu_OnSelectedRows_ActsOnAllOfThem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        Star(desk, "1");
        await HeadlessApp.Until(() => RowButtons(window, "同事 A").Contains("移除星號"), "沒有加上星號");
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));

        // 勾的有一則沒有星號，所以是「加星號」，和勾選列的按鈕一樣
        Assert.Equal(["加星號", "標成已讀", "稍後提醒", "—", "刪除"], MenuOf(window, "同事 A"));
        Choose(window, "同事 B", "標成已讀");
        await HeadlessApp.Until(() => IsRead(window, "同事 A") && IsRead(window, "同事 B"), "勾的兩則沒有都變成已讀");
        Assert.Equal(["同事 A", "同事 B"], Selected(desk));

        Assert.Equal(["打開網頁", "加星號", "標成已讀", "稍後提醒", "—", "刪除"], MenuOf(window, "同事 C"));
        Choose(window, "同事 C", "加星號");
        await HeadlessApp.Until(() => notifications.Inbox.Single(i => i.Item.Id == "3").IsStarred, "沒勾的那一則沒有加上星號");
        Assert.False(notifications.Inbox.Single(i => i.Item.Id == "2").IsStarred);
        Assert.Equal(["同事 A", "同事 B"], Selected(desk));

        Choose(window, "同事 A", "刪除");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "勾的兩則沒有一起刪除");
        Assert.Equal(2, notifications.Trash.Count);
        Assert.False(ListOf(desk).HasSelection);
        Assert.Contains("已將 2 則移到回收桶", Texts(UndoBar(window)));
    });

    // 選單鍵打得開，選單在那一則下面。做完焦點接到下一則，看得到外框。Shift+F10 是 Avalonia 在 Windows 上才加的，測試用的視窗沒有
    [Fact]
    public Task Menu_FromTheKeyboard() => HeadlessApp.RunAsync(async () =>
    {
        const PhysicalKey key = PhysicalKey.ContextMenu;
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS 的鍵盤沒有打開右鍵選單的按鍵");
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        TabTo(window, Item(window, "同事 A"));

        Press(window, key);
        var menu = OpenedMenu(window);
        Assert.NotNull(menu);
        var row = (Control)Item(window, "同事 A").GetVisualParent()!;
        Assert.True(menu.TranslatePoint(default, window)!.Value.Y >= row.TranslatePoint(new Point(0, row.Bounds.Height), window)!.Value.Y - 1, "選單蓋住那一則");

        // Esc 只關掉選單，焦點還在那一則
        Press(window, PhysicalKey.Escape);
        Assert.Null(OpenedMenu(window));
        Assert.Same(Item(window, "同事 A"), Focused(window));

        // 一直往下走到「刪除」再按 Enter
        Press(window, key);
        for (var i = 0; i < 10 && (Focused(window) as MenuItem)?.Header as string != "刪除"; i++) Press(window, PhysicalKey.ArrowDown);
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]) && Focused(window) == Item(window, "同事 B"), "焦點沒有接到下一則");
        Assert.Contains(":focus-visible", Item(window, "同事 B").Classes);
    });

    // 選單開著時，那一則在來源被刪掉了：按下去什麼都不做，不會動到補上來的那一則
    [Fact]
    public Task Menu_ItemGoneWhileOpen_DoesNothing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        var delete = OpenRowMenu(window, "同事 A").Single(i => i.Header as string == "刪除");

        notifications.Delete("demo", "1");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "那一則還在清單上");
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        RunJobs(window);

        Assert.Equal(["同事 B", "同事 C"], Titles(window));
        Assert.Empty(notifications.Trash);
        Assert.False(UndoBar(window).IsOpen);
    });

    // 滑鼠移到選單上之後，看得出選單是哪一則的
    [Fact]
    public Task Menu_KeepsItsRowHighlighted_UntilItCloses() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var menu = OpenRowMenu(window, "同事 B");
        Hover(window, menu[^1]);

        Assert.Equal(Resource(window, "DeskKitSubtleHoverBrush"), ((ISolidColorBrush)Item(window, "同事 B").Background!).Color);
        Assert.Equal(Resource(window, "DeskKitCardBrush"), ((ISolidColorBrush)Item(window, "同事 A").Background!).Color);

        Press(window, PhysicalKey.Escape);
        window.MouseMove(new Point(1, 1));
        RunJobs(window);
        Assert.Equal(Resource(window, "DeskKitCardBrush"), ((ISolidColorBrush)Item(window, "同事 B").Background!).Color);
    });

    // 選單還開著，又在另一則上叫出選單：只有新的那一則是淡灰底，選單對新的那一則做
    [Fact]
    public Task Menu_MovedToAnotherRow_LeavesTheFirstOne() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        OpenRowMenu(window, "同事 B");
        window.MouseMove(new Point(1, 1));

        Item(window, "同事 A").RaiseEvent(new ContextRequestedEventArgs());
        RunJobs(window);
        Assert.Equal(Resource(window, "DeskKitSubtleHoverBrush"), BackgroundOf("同事 A"));
        Assert.Equal(Resource(window, "DeskKitCardBrush"), BackgroundOf("同事 B"));

        Click(window, OpenedMenu(window)!.Items.OfType<MenuItem>().Single(i => i.IsVisible && i.Header as string == "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "刪掉的不是新的那一則");
        window.MouseMove(new Point(1, 1));
        RunJobs(window);
        Assert.Equal(Resource(window, "DeskKitCardBrush"), BackgroundOf("同事 B"));

        Color BackgroundOf(string title) => ((ISolidColorBrush)Item(window, title).Background!).Color;
    });

    // 手指按住會打開選單。放開之後選單還在，不會又打開那一則
    [Fact]
    public Task Menu_HoldingAFinger_OpensIt_AndLiftingKeepsIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var at = CenterOf(window, TitleOf(window, "同事 B"));

        var finger = window.TouchBegin(at);
        await HeadlessApp.Until(() => OpenedMenu(window) is not null, "按住沒有打開選單");
        window.TouchEnd(finger, at);
        RunJobs(window);

        Assert.False(ListOf(desk).IsReading, "放開手指打開了那一則");
        Assert.NotNull(OpenedMenu(window));
        Assert.False(IsRead(window, "同事 B"));
    });

    [Fact]
    public Task Menu_EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            var menu = OpenRowMenu(window, "同事 B");
            foreach (var item in menu) Assert.True(item.Icon is LineIcon { Data: not null }, $"「{item.Header}」沒有圖示");
            menu.Single(i => i.Header as string == "稍後提醒").IsSubMenuOpen = true;
            RunJobs(window);
            HeadlessApp.SaveLook(window, $"menu-{look.Style}-{look.Mode}.png".ToLowerInvariant());
            Press(window, PhysicalKey.Escape);
            Press(window, PhysicalKey.Escape);
            Assert.Null(OpenedMenu(window));
        }
    });

    // 選單上看得到的項目，由上到下，分隔線是「—」
    private static List<string?> MenuOf(MainWindow window, string title)
    {
        OpenRowMenu(window, title);
        var presenter = OpenedMenu(window)!;
        List<string?> texts = [.. presenter.Items.OfType<Control>().Where(i => i.IsVisible).Select(i => i is MenuItem item ? item.Header as string : "—")];
        Press(window, PhysicalKey.Escape);
        Assert.Null(OpenedMenu(window));
        return texts;
    }

    private static void Choose(MainWindow window, string title, string text) => Click(window, OpenRowMenu(window, title).Single(i => i.Header as string == text));

    private static List<MenuItem> OpenRowMenu(MainWindow window, string title)
    {
        RightClick(window, CenterOf(window, TitleOf(window, title)));
        var menu = OpenedMenu(window);
        Assert.True(menu is not null, $"在「{title}」上按右鍵沒有打開選單");
        return [.. menu!.Items.OfType<MenuItem>().Where(i => i.IsVisible)];
    }

    private static List<MenuItem> OpenSnoozeChoices(MainWindow window, string title)
    {
        var snooze = OpenRowMenu(window, title).Single(i => i.Header as string == "稍後提醒");
        snooze.IsSubMenuOpen = true;

        // 下一層的位置要等排隊的工作做完才擺好
        RunJobs(window);
        return [.. snooze.Items.OfType<MenuItem>().Where(i => i.IsVisible)];
    }

    private static MenuFlyoutPresenter? OpenedMenu(Window window) =>
        window.GetVisualDescendants().OfType<MenuFlyoutPresenter>().SingleOrDefault(p => p.IsEffectivelyVisible);

    private static void RightClick(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        RunJobs(window);
    }
}
