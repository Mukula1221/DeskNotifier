using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using Page = DeskNotifier.App.ViewModels.Page;

namespace DeskNotifier.App.Tests;

// 「通知」畫面的鍵盤操作和焦點
public sealed partial class NotificationsViewTests
{
    [Fact]
    public Task Keyboard_UndoFocusesTheRestoredItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        TabTo(window, ActionButton(window, "同事 B", "刪除"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "焦點沒有移到補上來的那一則");

        // 訊息列在清單下面，從清單往下按 Tab 就到：整則、勾選框、打開網頁、加星號、標成已讀、稍後提醒、刪除，下一個是「復原」
        for (var i = 0; i < 7; i++) Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(window, "復原"), Focused(window));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "按了「復原」沒有回到清單");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 B"), "按了「復原」，焦點沒有移到移回來的那一則");
        Assert.Contains(":focus-visible", Item(window, "同事 B").Classes);
    });

    // 清單一長，用 Tab 走到清單下面的「復原」要按上百下，5 秒內走不到，所以 Ctrl+Z 等於按「復原」
    [Fact]
    public Task Keyboard_CtrlZ_UndoesTheDelete_InALongList() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(30, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 30, "收件夾沒有 30 則");
        center.MarkRead("demo", "i3");
        await HeadlessApp.Until(() => IsRead(window, "同事 i3"), "第 3 則沒有變成已讀");

        ActionButton(window, "同事 i3", "刪除").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => IsItem(Focused(window), "i4"), "焦點沒有移到補上來的那一則");
        Assert.Equal("i3", Assert.Single(center.Trash).Item.Id);
        Assert.True(UndoBar(window).IsOpen);

        Press(window, PhysicalKey.Z, Command);

        await HeadlessApp.Until(() => IsItem(Focused(window), "i3"), "按了 Ctrl+Z，焦點沒有移到移回來的那一則");
        Assert.False(UndoBar(window).IsOpen);
        Assert.Empty(center.Trash);
        Assert.Equal(30, center.Inbox.Count);
        Assert.True(center.Inbox.Single(i => i.Item.Id == "i3").IsRead);
        Assert.True(IsRead(window, "同事 i3"));
        Assert.Contains(":focus-visible", Item(window, "同事 i3").Classes);
        Assert.True(IsInView(Item(window, "同事 i3")), "移回來的那一則沒有捲進來");
        Assert.Equal(SystemText.Current.UndoKeys, UndoBar(window).ActionTip);
    });

    // 搜尋框自己的 Ctrl+Z 是復原打的字
    [Fact]
    public Task CtrlZ_InTheSearchBox_DoesNotUndoTheDelete() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "刪除的那一則還在清單裡");

        Search(window, "同事");
        Press(window, PhysicalKey.Z, Command);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.Background);

        Assert.True(UndoBar(window).IsOpen);
        Assert.Equal("1", Assert.Single(center.Trash).Item.Id);
        Assert.Equal(["同事 B"], Titles(window));
    });

    // 按完「全部標成已讀」按鈕就藏起來，焦點要留在看得到的地方，下一次 Tab 才不會從視窗最前面開始
    [Fact]
    public Task Keyboard_MarkAllRead_FocusMovesToTheFirstItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        ButtonWith(window, "全部標成已讀").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Texts(window).Contains("未讀"), "全部標成已讀，「未讀」上還有數字");
        await HeadlessApp.Until(() => IsItem(Focused(window), "3"), "按了「全部標成已讀」，焦點沒有移到第一則");
        Assert.Contains(":focus-visible", Item(window, "同事 C").Classes);
        Assert.False(HasButton(window, "全部標成已讀"));
    });

    // 按下去的同時，清單上的通知都在來源被刪掉了
    [Fact]
    public Task Keyboard_MarkAllRead_EmptyList_FocusMovesToTheSearchBox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var markAllRead = ButtonWith(window, "全部標成已讀");
        markAllRead.Click += (_, _) =>
        {
            center.Delete("demo", "1");
            center.Delete("demo", "2");
        };

        markAllRead.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Texts(window).Contains("還沒有通知"), "清單沒有變成空的");
        await HeadlessApp.Until(() => Focused(window) == SearchBox(window), "按了「全部標成已讀」，清單是空的，焦點沒有移到搜尋框");
    });

    // 和「設定」的 chip 一樣，三個選項 Tab 都會停
    [Fact]
    public Task Toolbar_TabOrder_FollowsWhatYouSee() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var selectAll = window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ListSelectAll");

        window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RefreshButton").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab);
        Assert.Same(SearchBox(window), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(selectAll, Focused(window));
        foreach (var filter in Enum.GetValues<ReadFilter>())
        {
            Press(window, PhysicalKey.Tab);
            Assert.Same(FilterChip(window, filter), Focused(window));
        }

        Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(window, "全部標成已讀"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 B"), Focused(window));

        FilterChip(window, ReadFilter.Unread).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Space);
        Assert.True(FilterChip(window, ReadFilter.Unread).IsChecked);
        Assert.Equal(ReadFilter.Unread, ListOf(desk).Filter);
    });

    // 和大部分 Windows 程式一樣，Ctrl+F 跳到搜尋框，已經打的字選起來，直接打就換掉。焦點在左側選單也可以
    [Fact]
    public Task CtrlF_GoesToTheSearchBox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "搜尋之後不是只有一則");

        Item(window, "同事 B").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(SearchBox(window), Focused(window));
        Assert.Equal("會議", SearchBox(window).SelectedText);

        NavRow(window, "所有通知").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(SearchBox(window), Focused(window));

        // 有勾選時搜尋框不能用
        Click(window, window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ListSelectAll"));
        var focused = Focused(window);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(focused, Focused(window));
        ListOf(desk).ClearSelection();

        // 閱讀畫面開著時搜尋框藏起來了
        Click(window, Item(window, "同事 B"));
        await HeadlessApp.Until(() => ListOf(desk).IsReading, "沒有打開閱讀畫面");
        focused = Focused(window);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(focused, Focused(window));

        // 在別的畫面不做事
        Click(window, NavRow(window, "設定"));
        focused = Focused(window);
        Press(window, PhysicalKey.F, Command);
        Assert.Same(focused, Focused(window));
    });

    // 每一則有整則、勾選框、打開網頁、加星號、標成已讀、稍後提醒、刪除七個地方可以停。一路按 Tab 往下，不能跳回前面，也不能跑出清單
    [Fact]
    public Task Keyboard_ReachesTheLastOfManyItems() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        TabTo(window, Item(window, "同事 i1"));

        var reached = 1;
        for (var presses = 0; reached < 300; presses++)
        {
            Assert.True(presses < 7 * 300, $"按了 {presses} 次 Tab，停在第 {reached} 則");
            Press(window, PhysicalKey.Tab);
            var at = Focused(window) is Control { DataContext: NotificationItemViewModel item } ? int.Parse(item.ItemId[1..]) : 0;
            Assert.True(at == reached || at == reached + 1, $"焦點從第 {reached} 則跳到{(at == 0 ? "清單外面" : $"第 {at} 則")}");
            reached = at;
        }

        Assert.Same(Item(window, "同事 i300"), Focused(window));
        Assert.True(IsInView(Item(window, "同事 i300")), "焦點走到最後一則，但是那一則沒有捲進來");
    });

    [Fact]
    public Task Keyboard_ShiftTab_ReachesTheFirstOfManyItems() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        ListViewer(window).ScrollToEnd();
        window.UpdateLayout();
        ActionButton(window, "同事 i300", "刪除").Focus(NavigationMethod.Tab);

        var reached = 300;
        for (var presses = 0; reached > 1 || !IsItem(Focused(window), "i1"); presses++)
        {
            Assert.True(presses < 7 * 300, $"按了 {presses} 次 Shift+Tab，停在第 {reached} 則");
            Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
            var at = Focused(window) is Control { DataContext: NotificationItemViewModel item } ? int.Parse(item.ItemId[1..]) : 0;
            Assert.True(at == reached || at == reached - 1, $"焦點從第 {reached} 則跳到{(at == 0 ? "清單外面" : $"第 {at} 則")}");
            reached = at;
        }

        Assert.True(IsInView(Item(window, "同事 i1")), "焦點走到第一則，但是那一則沒有捲進來");
    });

    // 新建和重複使用的列不一定照順序排在畫面物件裡，Tab 還是要照畫面上由上到下的順序
    [Fact]
    public Task Keyboard_TabOrderFollowsTheScreen_AfterTheListChanges() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        Publish(desk, Mail, "4", "人事公告", "年底特休結算說明", TimeSpan.FromMinutes(4));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");

        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "刪除的那一則還在清單裡");
        Click(window, ButtonWith(window, "復原"));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "按了「復原」沒有回到清單");
        Assert.Equal(["同事 A", "同事 B", "同事 C", "人事公告"], TabOrder(window));

        Publish(desk, Mail, "5", "同事 D", "新的訊息", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).Count == 5, "新的通知沒有出現");
        Assert.Equal(["同事 D", "同事 A", "同事 B", "同事 C", "人事公告"], TabOrder(window));

        desk.Services.Settings.Update(s => s with { GroupBySource = true });
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["信箱", "示範插件"]), "沒有依來源分段");
        Assert.Equal(["同事 D", "同事 B", "人事公告", "同事 A", "同事 C"], TabOrder(window));

        desk.Services.Settings.Update(s => s with { GroupBySource = false });
        await HeadlessApp.Until(() => Groups(window).SequenceEqual(["今天"]), "沒有改回依時間");
        Assert.Equal(["同事 D", "同事 A", "同事 B", "同事 C", "人事公告"], TabOrder(window));
    });

    // 清單的頭尾接回清單外面的控制項。新通知的那一列排在畫面物件的最後面，照畫面物件的順序走會走錯
    [Fact]
    public Task Keyboard_LeavesTheListAtBothEnds() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        Click(window, ActionButton(window, "同事 B", "刪除"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "刪除的那一則還在清單裡");
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 D", "同事 A", "同事 C"]), "新的通知沒有出現");

        ActionButton(window, "同事 C", "刪除").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(window, "復原"), Focused(window));

        Item(window, "同事 D").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(ButtonWith(window, "全部標成已讀"), Focused(window));

        // 從清單外面進來，落在畫面上的第一則和最後一則
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 D"), Focused(window));
        ButtonWith(window, "復原").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(ActionButton(window, "同事 C", "刪除"), Focused(window));
    });

    // 焦點在最後一個建好的列的「刪除」，再把清單捲回最上面：那一列還留著，下一列還沒建出來
    [Fact]
    public Task Delete_FocusMovesToTheNextItem_EvenIfItWasNotBuiltYet() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        var rows = ListOf(desk).Rows;
        var lastBuilt = Items(window).First().FindAncestorOfType<VirtualizingStackPanel>()!.LastRealizedIndex;
        var deleted = (NotificationItemViewModel)rows[lastBuilt];
        var next = (NotificationItemViewModel)rows[lastBuilt + 1];
        var delete = ActionButton(window, deleted.Title, "刪除");
        delete.Focus(NavigationMethod.Tab);
        window.UpdateLayout();
        ListViewer(window).Offset = default;
        window.UpdateLayout();
        Assert.Same(delete, Focused(window));
        Assert.DoesNotContain(next.Title, Titles(window));

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => IsItem(Focused(window), next.ItemId), "刪除後焦點沒有移到下一則");
        Assert.True(IsInView(Item(window, next.Title)), "焦點移到下一則，但是那一則沒有捲進來");
        Assert.Contains(":focus-visible", Item(window, next.Title).Classes);
        Assert.Equal(deleted.ItemId, Assert.Single(desk.Services.Notifications.Trash).Item.Id);
    });

    // 方向鍵、Home、End 和只建看得到的列之前一樣什麼都不做，PageDown、PageUp 一樣捲一頁
    // Avalonia 的 ItemsControl 按這幾個鍵會一列一列往下找能給焦點的列，每找一列就建一列
    [Fact]
    public Task ArrowKeys_InTheList_DoNotMoveOrBuildEveryRow() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        var list = Items(window).First().FindAncestorOfType<ItemsControl>()!;
        var prepared = 0;
        list.ContainerPrepared += (_, _) => prepared++;

        foreach (var key in new[] { PhysicalKey.ArrowDown, PhysicalKey.ArrowUp, PhysicalKey.ArrowLeft, PhysicalKey.ArrowRight, PhysicalKey.Home, PhysicalKey.End, PhysicalKey.PageDown, PhysicalKey.PageUp })
        {
            ListViewer(window).Offset = new Vector(0, 200);
            window.UpdateLayout();
            var item = Item(window, "同事 i5");
            item.Focus(NavigationMethod.Tab);
            window.UpdateLayout();
            var before = ListViewer(window).Offset.Y;
            prepared = 0;

            Press(window, key);
            window.UpdateLayout();

            Assert.Same(item, Focused(window));
            Assert.True(prepared <= 30, $"按 {key} 建了 {prepared} 列");
            var after = ListViewer(window).Offset.Y;
            if (key == PhysicalKey.PageDown) Assert.True(after > before, "按 PageDown 沒有往下捲一頁");
            else if (key == PhysicalKey.PageUp) Assert.True(after < before, "按 PageUp 沒有往上捲一頁");
            else Assert.Equal(before, after);
        }
    });

    // 一次進來的通知比畫面上原本的還多時（分段標題和兩則，進來四則），清單會整份換掉，焦點要留在原來那一則的同一個按鈕
    [Fact]
    public Task ManyNewItemsAtOnce_KeepTheFocusWhereItWas() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        var delete = ActionButton(window, "同事 B", "刪除");
        TabTo(window, delete);

        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.Zero);
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        Publish(desk, Demo, "5", "同事 E", "下週的值班表", TimeSpan.Zero);
        Publish(desk, Demo, "6", "同事 F", "午餐訂便當", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).Count == 6, "新的通知沒有出現");

        var focused = Assert.IsAssignableFrom<Button>(Focused(window));
        Assert.Equal("同事 B", Assert.IsType<NotificationItemViewModel>(focused.DataContext).Title);
        Assert.Equal("刪除", AutomationProperties.GetName(focused));
        Assert.Contains(":focus-visible", focused.Classes);
    });

    // 「復原」沒出現時清單是視窗裡最後一個能按的。從側邊第一個按鈕按 Shift+Tab 會繞到最後，要落在最後一則，不是最後建出來的那一列
    [Fact]
    public Task ShiftTab_WrappingFromTheTopOfTheWindow_LandsOnTheLastItem() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(2000, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 2000, "收件夾沒有 2000 則");
        Assert.DoesNotContain("同事 i2000", Titles(window));
        var first = Assert.IsAssignableFrom<Control>(FocusManager.FindFirstFocusableElement(window));
        first.Focus(NavigationMethod.Tab);

        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);

        var focused = Assert.IsAssignableFrom<Button>(Focused(window));
        Assert.Equal("同事 i2000", Assert.IsType<NotificationItemViewModel>(focused.DataContext).Title);
        Assert.Equal("刪除", AutomationProperties.GetName(focused));
        Assert.True(IsInView(Item(window, "同事 i2000")), "焦點移到最後一則，但是那一則沒有捲進來");
    });

    // 焦點所在的那一則捲到很遠的地方，那一列不會被拿去給別則用，按 Enter 刪的還是原來那一則
    [Fact]
    public Task Focus_StaysOnItsItem_WhenScrolledFarAway() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        var first = (NotificationItemViewModel)ListOf(desk).Rows[1];
        var second = (NotificationItemViewModel)ListOf(desk).Rows[2];
        var delete = ActionButton(window, first.Title, "刪除");
        delete.Focus(NavigationMethod.Tab);

        // 清單的總高度是照看得到的列估的，捲過去才知道真正的高度，所以捲兩次才到最下面
        for (var i = 0; i < 2; i++)
        {
            ListViewer(window).ScrollToEnd();
            window.UpdateLayout();
        }

        Assert.True(IsInView(Item(window, "同事 i300")), "清單沒有捲到最下面");
        Assert.Same(delete, Focused(window));
        Assert.Same(first, delete.DataContext);

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => IsItem(Focused(window), second.ItemId), "刪除後焦點沒有移到下一則");
        Assert.True(IsInView(Item(window, second.Title)), "焦點移到下一則，但是那一則沒有捲進來");
        Assert.Equal(first.ItemId, Assert.Single(desk.Services.Notifications.Trash).Item.Id);
    });

    // 刪除後把清單捲到最下面再按「復原」，移回來的那一則在畫面外，還沒建出來
    [Fact]
    public Task Undo_ScrollsTheRestoredItemIntoView_AndFocusesIt() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 300, "收件夾沒有 300 則");
        Click(window, ActionButton(window, "同事 i1", "刪除"));
        await HeadlessApp.Until(() => ListOf(desk).Groups.Sum(g => g.Items.Count) == 299, "刪除的那一則還在清單裡");
        ListViewer(window).ScrollToEnd();
        window.UpdateLayout();
        Assert.DoesNotContain("同事 i3", Titles(window));

        Click(window, ButtonWith(window, "復原"));

        await HeadlessApp.Until(() => IsItem(Focused(window), "i1"), "按了「復原」，焦點沒有移到移回來的那一則");
        Assert.True(IsInView(Item(window, "同事 i1")), "移回來的那一則沒有捲進來");
        Assert.Empty(desk.Services.Notifications.Trash);
    });

    [Fact]
    public Task Keyboard_CanMarkAnItemAsRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "清單沒有兩則");
        TabTo(window, ActionButton(window, "同事 A", "標成已讀"));

        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "用鍵盤按「標成已讀」沒有作用");
        Assert.Equal(["同事 B", "同事 A"], Titles(window));
        Assert.Empty(_opened);
    });

    // 用鍵盤一則一則刪除，不用每次從左側重新按 Tab。新通知進來也不能打斷
    [Fact]
    public Task Keyboard_StaysInTheList_AfterDeletingItems() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open();
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        TabTo(window, ActionButton(window, "同事 B", "刪除"));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "用鍵盤按「刪除」沒有作用");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "焦點沒有移到補上來的那一則");

        var focused = Focused(window);
        await Task.Run(() => Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero), TestContext.Current.CancellationToken);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "新的通知沒有出現");
        Assert.Same(focused, Focused(window));

        // 最後一則刪掉了，焦點移到上一則
        TabTo(window, ActionButton(window, "同事 C", "刪除"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "最後一則刪掉了，焦點沒有移到上一則");

        // 全部刪掉了，焦點停在標題
        TabTo(window, ActionButton(window, "同事 A", "刪除"));
        Press(window, PhysicalKey.Enter);
        TabTo(window, ActionButton(window, "同事 D", "刪除"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Focused(window) is Control c && Texts(c).Contains("所有通知"), "全部刪掉了，焦點不在標題");
        Assert.Empty(_opened);
        Assert.Equal(4, desk.Services.Notifications.Trash.Count);
    });

    // 每則是整則、移回收件夾、永久刪除。動作之後那一則離開回收桶，焦點和收件夾的「刪除」一樣移到下一則
    [Fact]
    public Task Keyboard_Trash_TabsThroughBothButtons_AndFocusMovesOn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        foreach (var id in new[] { "1", "2", "3" }) center.MoveToTrash("demo", id);
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 B", "同事 C"]), "回收桶沒有準備好");

        // 「清空回收桶」在清單上面，和清單前後相接
        TabTo(window, ButtonWith(window, "清空回收桶"));
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 A"), Focused(window));
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(ButtonWith(window, "清空回收桶"), Focused(window));
        Press(window, PhysicalKey.Tab);

        Press(window, PhysicalKey.Tab);
        Assert.Same(SelectBox(window, "同事 A"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(TrashButton(window, "同事 A", "移回收件夾"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(TrashButton(window, "同事 A", "永久刪除"), Focused(window));
        Press(window, PhysicalKey.Tab);
        Assert.Same(Item(window, "同事 B"), Focused(window));
        Press(window, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(TrashButton(window, "同事 A", "永久刪除"), Focused(window));

        // 永久刪除中間那一則，焦點移到下一則
        TabTo(window, TrashButton(window, "同事 B", "永久刪除"));
        Press(window, PhysicalKey.Enter);
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "永久刪除的那一則還在");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "永久刪除之後，焦點沒有移到下一則");
        Assert.Contains(":focus-visible", Item(window, "同事 C").Classes);

        // 移回最後一則，焦點移到上一則
        TabTo(window, TrashButton(window, "同事 C", "移回收件夾"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "移回收件夾的那一則還在");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "移回收件夾之後，焦點沒有移到上一則");

        // 最後一則也永久刪除了，焦點停在標題
        TabTo(window, TrashButton(window, "同事 A", "永久刪除"));
        Press(window, PhysicalKey.Enter);
        dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "刪除"));
        await HeadlessApp.Until(() => Focused(window) is Control c && Texts(c).Contains("回收桶"), "回收桶空了，焦點不在標題");
        Assert.Empty(center.Trash);
        Assert.Equal("3", Assert.Single(center.Inbox).Item.Id);
    });

    [Fact]
    public Task Nav_KeyboardMovesBetweenPlaces() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        NavRow(window, "所有通知").Focus(NavigationMethod.Tab);

        for (var i = 0; i < 4; i++) Press(window, PhysicalKey.ArrowDown);

        Assert.Same(NavRow(window, "示範插件"), Focused(window));
        Assert.Equal("示範插件", window.ViewModel.SelectedNav?.Text);
        Assert.Equal("示範插件", ListOf(desk).Heading);
        Assert.Contains("示範插件", TextsWithClass(window, "heading"));

        Press(window, PhysicalKey.End);
        Assert.Equal(Page.Settings, window.ViewModel.CurrentPage);

        // 插件、信箱、示範插件、回收桶
        for (var i = 0; i < 4; i++) Press(window, PhysicalKey.ArrowUp);
        Assert.Same(NavRow(window, "回收桶"), Focused(window));
        Assert.Equal(ListPlace.Trash, ListOf(desk).Place);
        Assert.True(window.ViewModel.ShowsNotifications);
    });
}
