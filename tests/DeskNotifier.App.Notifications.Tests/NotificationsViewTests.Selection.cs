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

namespace DeskNotifier.App.Tests;

// 設計：docs/superpowers/specs/2026-12-09-list-selection-and-looks-design.md 第 1 節，勾選好幾則一起處理
public sealed partial class NotificationsViewTests
{
    private static readonly string[] Three = ["同事 A", "同事 B", "同事 C"];

    [Fact]
    public Task Select_ShowsTheBar_AndEveryCheckbox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Assert.All(new[] { "同事 B", "同事 C" }, title => Assert.Equal(0, SelectBox(window, title).Opacity));
        Assert.False(SelectionBar(window).IsVisible);
        var topOfA = Item(window, "同事 A").TranslatePoint(default, window);

        Click(window, SelectBox(window, "同事 B"));

        Assert.Equal(["同事 B"], Selected(desk));
        Assert.True(SelectionBar(window).IsEffectivelyVisible);
        Assert.Contains("已選 1 則", Texts(SelectionBar(window)));
        Assert.True(HasButton(SelectionBar(window), "刪除"));
        Assert.True(HasButton(SelectionBar(window), "取消選取"));
        Assert.All(Three, title => Assert.Equal(1, SelectBox(window, title).Opacity));
        Assert.Equal(Resource(window, "DeskKitAccentBackgroundBrush"), Assert.IsAssignableFrom<ISolidColorBrush>(Item(window, "同事 B").Background).Color);

        // 選取列浮在清單下面，清單不會往下跳
        Assert.False(SearchBox(window).IsEffectivelyEnabled);
        Assert.Equal(topOfA, Item(window, "同事 A").TranslatePoint(default, window));

        Click(window, ButtonWith(SelectionBar(window), "取消選取"));

        Assert.Empty(Selected(desk));
        Assert.False(SelectionBar(window).IsVisible);
        Assert.True(SearchBox(window).IsEffectivelyEnabled);
    });

    [Fact]
    public Task SelectAll_SelectsOnlyWhatIsShown() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Search(window, "會議");
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "搜尋之後不是只有一則");

        Item(window, "同事 B").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.A, Command);
        Assert.Equal(["同事 B"], Selected(desk));

        // 搜尋清掉之後，原本看不到的不會自動勾起，「全選」是半勾
        ListOf(desk).ClearSearch();
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清掉搜尋之後沒有回到三則");
        Assert.Equal(["同事 B"], Selected(desk));
        Assert.Null(ListSelectAll(window).IsChecked);

        Click(window, ListSelectAll(window));
        Assert.Equal(Three, Selected(desk));
        Assert.True(ListSelectAll(window).IsChecked);
        Assert.Contains("已選 3 則", Texts(SelectionBar(window)));

        // 已經全選，再按一次是全部取消
        Click(window, ListSelectAll(window));
        Assert.Empty(Selected(desk));
        Assert.False(SelectionBar(window).IsVisible);
    });

    // 還沒勾任何一則，清單上方就有「全選」，位置和每一則的勾選框一樣
    [Fact]
    public Task SelectAll_ShownBeforeAnythingIsSelected() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var header = ListSelectAll(window);

        Assert.True(header.IsEffectivelyVisible);
        Assert.False(header.IsChecked);
        Assert.Equal("全選", AutomationProperties.GetName(header));
        Assert.Equal("全選", ToolTip.GetTip(header));
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            desk.Services.Settings.Update(s => s with { Appearance = new Appearance(style, ColorMode.Light, AccentColor.Teal) });
            await HeadlessApp.Until(() => window.Classes.Contains(style.ToString().ToLowerInvariant()), $"{style} 沒有套用");
            window.UpdateLayout();
            Assert.Equal(SelectBox(window, "同事 A").TranslatePoint(default, window)!.Value.X, header.TranslatePoint(default, window)!.Value.X, 0.5);
            Assert.Equal(header.Bounds.Width, header.Bounds.Height, 0.5);
        }

        Click(window, header);

        Assert.Equal(Three, Selected(desk));
        Assert.True(SelectionBar(window).IsEffectivelyVisible);
        Assert.True(ListSelectAll(window).IsChecked);
        Assert.Contains("已選 3 則", Texts(SelectionBar(window)));
        Click(window, ListSelectAll(window));
        Assert.Empty(Selected(desk));
        Assert.True(header.IsEffectivelyVisible);
        Assert.False(header.IsChecked);
    });

    // 選取列在下面，「全選」還在原地，焦點不用移
    [Fact]
    public Task SelectAll_FromTheKeyboard_KeepsFocus() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        TabTo(window, ListSelectAll(window));
        Press(window, PhysicalKey.Space);
        Assert.Equal(Three, Selected(desk));
        Assert.Same(ListSelectAll(window), Focused(window));

        // 下一個就是選取列。清單可能有上千則，排在清單後面的話用 Tab 走不到
        Press(window, PhysicalKey.Tab);
        Assert.Same(ButtonWith(SelectionBar(window), "加星號"), Focused(window));

        ListSelectAll(window).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Escape);
        Assert.Empty(Selected(desk));
        Assert.Same(ListSelectAll(window), Focused(window));

        // 從選取列按 Esc，選取列收起來了，焦點要有地方去
        Press(window, PhysicalKey.Space);
        ButtonWith(SelectionBar(window), "刪除").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Escape);
        Assert.Empty(Selected(desk));
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "選取列收起來之後，焦點沒有移到原本勾的第一則");
    });

    // 篩選會換掉清單，「全部標成已讀」「清空回收桶」容易和選取列上的弄混，有勾選時都不能按
    [Fact]
    public Task Toolbar_OnlySelectAllWorks_WhileSelecting() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Control[] others = [.. Enum.GetValues<ReadFilter>().Select(f => FilterChip(window, f)), ButtonWith(window, "全部標成已讀")];
        Assert.All(others, o => Assert.True(o.IsEffectivelyEnabled));

        Click(window, SelectBox(window, "同事 A"));
        Assert.All(others, o => Assert.True(o.IsEffectivelyVisible && !o.IsEffectivelyEnabled));
        Assert.True(ListSelectAll(window).IsEffectivelyEnabled);
        ListOf(desk).ClearSelection();
        Assert.All(others, o => Assert.True(o.IsEffectivelyEnabled));

        desk.Services.Notifications.MoveToTrash("demo", "1");
        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => ListOf(desk).IsTrash && Titles(window).Count == 1, "回收桶沒有那一則");
        Assert.True(ButtonWith(window, "清空回收桶").IsEffectivelyEnabled);
        Click(window, SelectBox(window, "同事 A"));
        Assert.False(ButtonWith(window, "清空回收桶").IsEffectivelyEnabled);
        Assert.Contains(TrashNotice, Texts(window));
    });

    // 「全選」看不到時位置還留著，「全部／未讀／已讀」才不會跟著有沒有通知左右移動
    [Fact]
    public Task SelectAll_HiddenWhenTheListIsEmpty_ButKeepsItsPlace() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        window.UpdateLayout();
        var all = ChipX(window, ReadFilter.All);

        Assert.Equal(0, ListSelectAll(window).Opacity);
        Assert.False(ListSelectAll(window).IsEffectivelyEnabled);

        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => ListSelectAll(window).IsEffectivelyEnabled, "有通知之後「全選」不能按");
        window.UpdateLayout();
        Assert.Equal(1, ListSelectAll(window).Opacity);
        Assert.Equal(all, ChipX(window, ReadFilter.All));
    });

    [Fact]
    public Task Filters_StayPut_WhenTheirListIsEmpty() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var before = Enum.GetValues<ReadFilter>().Select(f => ChipX(window, f)).ToList();

        Click(window, FilterChip(window, ReadFilter.Read));
        await HeadlessApp.Until(() => Titles(window).Count == 0, "「已讀」還有通知");
        window.UpdateLayout();

        Assert.Equal(before, Enum.GetValues<ReadFilter>().Select(f => ChipX(window, f)).ToList());
        HeadlessApp.SaveLook(window, "filters-empty.png");
    });

    [Fact]
    public Task Filters_SlideTheListInFromTheChosenSide() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "ListScroll");
        var empty = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "Empty");
        var list = window.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "List");

        var listShifts = RecordShifts(scroll);
        var emptyShifts = RecordShifts(empty);

        // 往右邊的選項換：從右邊滑進來
        Click(window, FilterChip(window, ReadFilter.Read));
        HeadlessApp.PlayAnimationsUntil(() => scroll.Opacity == 1 && ShiftOf(scroll) == 0 && empty.Opacity == 1 && ShiftOf(empty) == 0);
        Assert.True(listShifts is [> 0, ..], $"清單沒有從右邊滑進來：{string.Join("、", listShifts)}");
        Assert.True(emptyShifts is [> 0, ..], $"「沒有已讀的通知」沒有從右邊滑進來：{string.Join("、", emptyShifts)}");

        // 往左邊的選項換：從左邊滑進來
        listShifts.Clear();
        Click(window, FilterChip(window, ReadFilter.All));
        HeadlessApp.PlayAnimationsUntil(() => scroll.Opacity == 1 && ShiftOf(scroll) == 0);
        Assert.True(listShifts is [< 0, ..], $"清單沒有從左邊滑進來：{string.Join("、", listShifts)}");
        await HeadlessApp.Until(() => Titles(window).Count == 3, "回到「全部」沒有三則");

        // 整份清單換掉時原本的淡入不再疊上去
        Assert.Null(list.RenderTransform);
    });

    // 換得比 250 ms 的動畫還快時，原本前一段會在最後又滑一次，點兩下看到三次
    [Fact]
    public Task Filters_SwitchedQuickly_DoNotSlideAgainAtTheEnd() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        var scroll = ListViewer(window);
        var shifts = RecordShifts(scroll);

        // 用滑鼠點的話，第一下的動畫會先跑完才輪到第二下
        ListOf(desk).Filter = ReadFilter.Unread;
        ListOf(desk).Filter = ReadFilter.All;

        // 停下來之後再多等幾格，才知道不會又動起來
        var still = 0;
        HeadlessApp.PlayAnimationsUntil(() => scroll.Opacity == 1 && ShiftOf(scroll) == 0 && ++still > 10);
        Assert.Equal([-16], shifts.Where(x => Math.Abs(x) == 16));
    });

    private static double ChipX(MainWindow window, ReadFilter filter) => FilterChip(window, filter).TranslatePoint(default, window)!.Value.X;

    private static double ShiftOf(Visual visual) => (visual.RenderTransform as TranslateTransform)?.X ?? 0;

    // 動畫照真的時間走，只有 250 ms。CI 忙的時候等點完才量，動畫可能已經跑完了。
    // 記下每一格，第一格一定是起點，電腦多慢都看得出從哪一邊進來
    private static List<double> RecordShifts(Visual visual, StyledProperty<double>? along = null, Action? onEach = null)
    {
        along ??= TranslateTransform.XProperty;
        var transform = (TranslateTransform)(visual.RenderTransform ??= new TranslateTransform());
        var shifts = new List<double>();
        transform.PropertyChanged += (_, e) =>
        {
            if (e.Property != along) return;
            shifts.Add(transform.GetValue(along));
            onEach?.Invoke();
        };
        return shifts;
    }

    [Fact]
    public Task ShiftClick_SelectsTheRange() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        string[] five = ["同事 A", "同事 B", "同事 C", "同事 D", "同事 E"];
        for (var i = 0; i < five.Length; i++) Publish(desk, Demo, $"{i + 1}", five[i], $"內文 {i + 1}", TimeSpan.FromMinutes(i + 1));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(five), "清單沒有五則");

        Click(window, SelectBox(window, "同事 A"));
        ShiftClick(window, SelectBox(window, "同事 D"));
        Assert.Equal(["同事 A", "同事 B", "同事 C", "同事 D"], Selected(desk));

        // 整段跟著這一次的結果：B 變成沒勾，D 到 B 都取消
        ShiftClick(window, SelectBox(window, "同事 B"));
        Assert.Equal(["同事 A"], Selected(desk));

        // 換到別的地方就重新開始，不會從剛才勾的那一則算起
        Click(window, NavRow(window, "示範插件"));
        await HeadlessApp.Until(() => ListOf(desk).Place.Kind == ListKind.Plugin && Titles(window).Count == 5, "沒有換到示範插件的清單");
        ShiftClick(window, SelectBox(window, "同事 D"));
        Assert.Equal(["同事 D"], Selected(desk));
    });

    [Fact]
    public Task DeleteSelected_MovesThemToTrash_AndUndoBringsThemBack() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        center.MarkRead("demo", "1");
        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "同事 A 沒有標成已讀");

        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 C"));
        Click(window, ButtonWith(SelectionBar(window), "刪除"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "勾選的兩則沒有從清單拿掉");
        Assert.Equal(["1", "3"], center.Trash.Select(i => i.Item.Id).Order());
        Assert.True(UndoBar(window).IsOpen);
        Assert.Contains("已將 2 則移到回收桶", Texts(UndoBar(window)));
        Assert.Empty(Selected(desk));
        Assert.False(SelectionBar(window).IsVisible);

        Click(window, ButtonWith(window, "復原"));

        await HeadlessApp.Until(() => Titles(window).Count == 3, "按了「復原」沒有全部回來");
        Assert.Empty(center.Trash);
        Assert.True(IsRead(window, "同事 A"));
        Assert.False(IsRead(window, "同事 C"));

        // 只勾一則時和單則刪除說的一樣
        Click(window, SelectBox(window, "同事 B"));
        Click(window, ButtonWith(SelectionBar(window), "刪除"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "勾選的那一則沒有從清單拿掉");
        Assert.Contains("已移到回收桶", Texts(UndoBar(window)));
    });

    [Fact]
    public Task DeleteSelected_CtrlZ() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));
        Click(window, ButtonWith(SelectionBar(window), "刪除"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "勾選的兩則沒有從清單拿掉");

        Press(window, PhysicalKey.Z, Command);

        await HeadlessApp.Until(() => Titles(window).Count == 3, "按 Ctrl+Z 沒有全部回來");
        Assert.Empty(desk.Services.Notifications.Trash);
    });

    // 勾了之後才看不到的，例如搜尋改了，不能跟著被刪掉
    [Fact]
    public Task Search_DropsHiddenSelection_SoTheyAreNotDeleted() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));

        ListOf(desk).SearchText = "會議";
        _time.Advance(TimeSpan.FromSeconds(0.2));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "搜尋之後不是只有一則");

        Assert.Equal(["同事 B"], Selected(desk));
        Assert.Contains("已選 1 則", Texts(SelectionBar(window)));
        Click(window, ButtonWith(SelectionBar(window), "刪除"));

        await HeadlessApp.Until(() => desk.Services.Notifications.Trash.Count == 1, "沒有移進回收桶");
        Assert.Equal("2", Assert.Single(desk.Services.Notifications.Trash).Item.Id);
        Assert.Equal(["1", "3"], desk.Services.Notifications.Inbox.Select(i => i.Item.Id).Order());
    });

    [Fact]
    public Task ChangingPlace_ClearsSelection() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, SelectBox(window, "同事 A"));

        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => ListOf(desk).IsTrash, "沒有換到回收桶");
        Assert.Empty(Selected(desk));
        Assert.False(SelectionBar(window).IsVisible);

        Click(window, NavRow(window, "所有通知"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "沒有回到所有通知");
        Assert.Empty(Selected(desk));
        Assert.All(Three, title => Assert.False(SelectBox(window, title).IsChecked));
    });

    // 插件說某一則在來源被刪掉了，勾選跟著拿掉。新送來的不會自動勾起
    [Fact]
    public Task VanishedItem_LeavesTheSelection() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, ListSelectAll(window));
        Assert.Equal(Three, Selected(desk));

        desk.Services.Notifications.Delete("demo", "1");
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 D", "同事 B", "同事 C"]), "清單沒有跟著變");

        Assert.Equal(["同事 B", "同事 C"], Selected(desk));
        Assert.Contains("已選 2 則", Texts(SelectionBar(window)));
        Assert.Null(ListSelectAll(window).IsChecked);
    });

    [Fact]
    public Task Trash_RestoreSelected() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;
        Assert.False(HasButton(SelectionBar(window), "刪除"));
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));
        Assert.False(HasButton(SelectionBar(window), "刪除"));

        Click(window, ButtonWith(SelectionBar(window), "移回收件夾"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "勾選的兩則沒有移回收件夾");
        Assert.Equal(["1", "2"], desk.Services.Notifications.Inbox.Select(i => i.Item.Id).Order());
        Assert.False(UndoBar(window).IsOpen);
        Assert.Empty(Selected(desk));
    });

    [Fact]
    public Task Trash_DeleteSelectedForever_AsksWithTheCount() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));

        Click(window, ButtonWith(SelectionBar(window), "永久刪除"));
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains("要永久刪除選取的 2 則通知嗎？", Texts(dialog));
        Assert.Contains("刪除後找不回來。", Texts(dialog));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");

        Assert.Equal(3, center.Trash.Count);
        Assert.Equal(["同事 A", "同事 B"], Selected(desk));
        Assert.Same(ButtonWith(SelectionBar(window), "永久刪除"), Focused(window));

        Click(window, ButtonWith(SelectionBar(window), "永久刪除"));
        dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "刪除"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "勾選的兩則沒有永久刪除");
        Assert.Equal("3", Assert.Single(center.Trash).Item.Id);
        Assert.Empty(Selected(desk));
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "刪掉之後焦點沒有移到下一則");
    });

    // 問的時候勾著、按下去時還在回收桶的才刪。問完之後移回收件夾或新移進來的不動
    [Fact]
    public Task Trash_DeleteForever_OnlyWhatWasAsked() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;
        var center = desk.Services.Notifications;
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));
        Click(window, ButtonWith(SelectionBar(window), "永久刪除"));
        var dialog = await DialogAsync<ConfirmDialog>(window);

        center.Restore("demo", "1");
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        center.MoveToTrash("demo", "4");
        Click(dialog, ButtonWith(dialog, "刪除"));

        await HeadlessApp.Until(() => center.Trash.All(i => i.Item.Id != "2"), "同事 B 沒有永久刪除");
        Assert.Equal(["3", "4"], center.Trash.Select(i => i.Item.Id).Order());
        Assert.Equal("1", Assert.Single(center.Inbox).Item.Id);
    });

    [Fact]
    public Task Keyboard_CtrlA_Esc_Delete() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        // 搜尋框裡的 Ctrl+A 是選取打的字
        SearchBox(window).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.A, Command);
        Assert.Empty(Selected(desk));

        Item(window, "同事 A").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.A, Command);
        Assert.Equal(Three, Selected(desk));
        Press(window, PhysicalKey.Escape);
        Assert.Empty(Selected(desk));

        // 沒有勾選時，Delete 刪焦點那一則
        Press(window, PhysicalKey.Delete);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "按 Delete 沒有刪掉焦點那一則");
        Assert.Contains("已移到回收桶", Texts(UndoBar(window)));
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 B"), "焦點沒有移到下一則");

        // 有勾選時，Delete 刪勾選的
        Press(window, PhysicalKey.A, Command);
        Press(window, PhysicalKey.Delete);
        await HeadlessApp.Until(() => Titles(window).Count == 0, "按 Delete 沒有刪掉勾選的");
        Assert.Contains("已將 2 則移到回收桶", Texts(UndoBar(window)));

        // 回收桶裡的 Delete 是永久刪除，一樣要問
        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "回收桶沒有三則");
        Item(window, "同事 A").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Delete);
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains("要永久刪除這則通知嗎？", Texts(dialog));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");

        // 有勾選的話，問的是勾選的那幾則
        Press(window, PhysicalKey.A, Command);
        Press(window, PhysicalKey.Delete);
        dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains("要永久刪除選取的 3 則通知嗎？", Texts(dialog));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");
        Assert.Equal(3, desk.Services.Notifications.Trash.Count);
    });

    // 勾選框排在整則後面、右邊的按鈕前面：從上一則按 Tab 還是先到整則
    [Fact]
    public Task Keyboard_TabReachesTheCheckbox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Item(window, "同事 A").Focus(NavigationMethod.Tab);

        Press(window, PhysicalKey.Tab);
        Assert.Same(SelectBox(window, "同事 A"), Focused(window));
        Assert.Equal(1, SelectBox(window, "同事 A").Opacity);

        Press(window, PhysicalKey.Space);
        Assert.Equal(["同事 A"], Selected(desk));

        Press(window, PhysicalKey.Tab);
        Assert.Same(ActionButton(window, "同事 A", "打開網頁"), Focused(window));
    });

    [Fact]
    public Task FocusAfterDeleteSelected_GoesToTheNextItem() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        string[] five = ["同事 A", "同事 B", "同事 C", "同事 D", "同事 E"];
        for (var i = 0; i < five.Length; i++) Publish(desk, Demo, $"{i + 1}", five[i], $"內文 {i + 1}", TimeSpan.FromMinutes(i + 1));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(five), "清單沒有五則");

        await DeleteByKeyboardAsync("同事 B", "同事 C");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 D"), "焦點沒有移到刪掉的後面那一則");

        // 刪掉的是最後幾則，移到前面那一則
        await DeleteByKeyboardAsync("同事 D", "同事 E");
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 A"), "焦點沒有移到前面那一則");

        await DeleteByKeyboardAsync("同事 A");
        await HeadlessApp.Until(() => Focused(window) is Border { Name: "HeadingFrame" }, "全部刪掉之後焦點沒有停在標題");

        async Task DeleteByKeyboardAsync(params string[] titles)
        {
            foreach (var title in titles)
            {
                SelectBox(window, title).Focus(NavigationMethod.Tab);
                Press(window, PhysicalKey.Space);
            }

            var left = Titles(window).Count - titles.Length;
            TabTo(window, ButtonWith(SelectionBar(window), "刪除"));
            Press(window, PhysicalKey.Enter);
            await HeadlessApp.Until(() => Titles(window).Count == left, "勾選的沒有從清單拿掉");
        }
    });

    [Fact]
    public Task Checkbox_HasAName() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Assert.Equal("選取", AutomationProperties.GetName(SelectBox(window, "同事 A")));
        Assert.Equal("選取", ToolTip.GetTip(SelectBox(window, "同事 A")));

        Click(window, SelectBox(window, "同事 A"));
        Assert.Equal("全選", AutomationProperties.GetName(ListSelectAll(window)));
    });

    // 勾選框和右邊的按鈕一樣疊在整則上面：不能把一列撐高，方框在整則的正中間，焦點的外框貼著方框
    [Fact]
    public Task Checkbox_FitsEveryLook() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            desk.Services.Settings.Update(s => s with { Appearance = new Appearance(style, ColorMode.Light, AccentColor.Teal) });
            await HeadlessApp.Until(() => window.Classes.Contains(style.ToString().ToLowerInvariant()), $"{style} 沒有套用");
            window.UpdateLayout();

            var item = Item(window, "同事 A");
            var box = SelectBox(window, "同事 A");
            Assert.Equal(item.Bounds.Height + item.Margin.Bottom, ((Control)item.GetVisualParent()!).Bounds.Height, 0.5);
            Assert.Equal(MiddleOf(item, window), MiddleOf(box, window), 1.0);
            Assert.Equal(box.Bounds.Width, box.Bounds.Height, 0.5);

            // 使用者 2026-12-30 說勾選框太大。方框 16，按得到的範圍還是 20
            Assert.Equal(20, box.Bounds.Width);
            Assert.All(new[] { box, ListSelectAll(window) }, b => Assert.Equal(new Size(16, 16), b.GetVisualDescendants().OfType<Border>().Single(p => p.Name == "NormalRectangle").Bounds.Size));

            var top = item.TranslatePoint(default, window);
            Click(window, SelectBox(window, "同事 A"));
            Click(window, SelectBox(window, "同事 C"));
            window.UpdateLayout();
            Assert.Equal(top, item.TranslatePoint(default, window));
            var selectAll = ListSelectAll(window);
            Assert.Equal(box.TranslatePoint(default, window)!.Value.X, selectAll.TranslatePoint(default, window)!.Value.X, 0.5);
            Assert.Equal(selectAll.Bounds.Width, selectAll.Bounds.Height, 0.5);
            HeadlessApp.SaveLook(window, $"selection-{style}.png".ToLowerInvariant());
            ListOf(desk).ClearSelection();
        }

        static double MiddleOf(Control control, Window window) => control.TranslatePoint(new Point(0, control.Bounds.Height / 2), window)!.Value.Y;
    });

    // 和 Gmail 一樣，勾了之後一次標成已讀或未讀。勾的裡面有未讀的是「標成已讀」，全是已讀才是「標成未讀」。勾選留著，方便接著刪除
    [Fact]
    public Task MarkSelectedRead_ThenUnread_KeepsTheSelection() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.MarkRead("demo", "1");
        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "沒有變成已讀");

        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 C"));
        Assert.False(HasButton(SelectionBar(window), "標成未讀"));
        var markRead = ButtonWith(SelectionBar(window), "標成已讀");
        Assert.True(markRead.TranslatePoint(default, window)!.Value.X < ButtonWith(SelectionBar(window), "刪除").TranslatePoint(default, window)!.Value.X);

        Click(window, markRead);

        await HeadlessApp.Until(() => IsRead(window, "同事 C"), "勾的那幾則沒有變成已讀");
        Assert.True(IsRead(window, "同事 A"));
        Assert.False(IsRead(window, "同事 B"));
        Assert.Equal(["同事 A", "同事 C"], Selected(desk));
        Assert.Contains("已選 2 則", Texts(SelectionBar(window)));
        Assert.False(HasButton(SelectionBar(window), "標成已讀"));

        Click(window, ButtonWith(SelectionBar(window), "標成未讀"));

        await HeadlessApp.Until(() => !IsRead(window, "同事 A") && !IsRead(window, "同事 C"), "勾的那幾則沒有變回未讀");
        Assert.Equal(["同事 A", "同事 C"], Selected(desk));
        Assert.True(HasButton(SelectionBar(window), "標成已讀"));
    });

    // 選了「未讀」時一次標成已讀，那幾則先留著，換選項才拿掉，和一則一則按的一樣
    [Fact]
    public Task MarkSelectedRead_WhileShowingUnread_KeepsThemInTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, FilterChip(window, ReadFilter.Unread));
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));

        Click(window, ButtonWith(SelectionBar(window), "標成已讀"));

        await HeadlessApp.Until(() => IsRead(window, "同事 A") && IsRead(window, "同事 B"), "勾的那幾則沒有變成已讀");
        Assert.Equal(Three, Titles(window));
        Assert.Equal(["同事 A", "同事 B"], Selected(desk));

        Click(window, ButtonWith(SelectionBar(window), "取消選取"));
        Click(window, FilterChip(window, ReadFilter.All));
        Click(window, FilterChip(window, ReadFilter.Unread));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "換選項之後，剛讀過的還在");
    });

    // 回收桶沒有「全部標成已讀」，勾選之後也不能標
    [Fact]
    public Task Trash_SelectionBar_HasNoMarkReadOrUnread() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;

        Click(window, SelectBox(window, "同事 A"));

        Assert.True(HasButton(SelectionBar(window), "移回收件夾"));
        Assert.False(HasButton(SelectionBar(window), "標成已讀"));
        Assert.False(HasButton(SelectionBar(window), "標成未讀"));
    });

    private async Task<Desk> OpenWithThreeAsync()
    {
        var desk = Open(seenWelcome: true);
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(1));
        Publish(desk, Demo, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Demo, "3", "同事 C", "這版的驗收清單麻煩看一下", TimeSpan.FromMinutes(3));
        await HeadlessApp.Until(() => Titles(desk.Window).SequenceEqual(Three), "清單沒有三則");
        return desk;
    }

    private async Task<Desk> OpenTrashWithThreeAsync()
    {
        var desk = await OpenWithThreeAsync();
        foreach (var id in new[] { "1", "2", "3" }) desk.Services.Notifications.MoveToTrash("demo", id);
        ListOf(desk).Show(ListPlace.Trash);
        await HeadlessApp.Until(() => Titles(desk.Window).SequenceEqual(Three), "回收桶沒有準備好");
        return desk;
    }

    private static List<string> Selected(Desk desk) =>
        [.. ListOf(desk).Groups.SelectMany(g => g.Items).Where(i => i.IsSelected).Select(i => i.Title)];

    // 使用者 2026-12-30 決定：選取列只留圖示，名稱放在提示文字。圖示和每一則右邊的按鈕、右鍵選單一樣
    [Fact]
    public Task SelectionBar_ButtonsAreIcons_WithTips() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, ListSelectAll(window));

        Assert.Equal([("加星號", "StarIcon"), ("標成已讀", "MarkReadIcon"), ("稍後提醒", "ClockIcon"), ("刪除", "TrashIcon"), ("取消選取", "CloseIcon")], Shown(window));

        Click(window, ButtonWith(SelectionBar(window), "標成已讀"));
        await HeadlessApp.Until(() => HasButton(SelectionBar(window), "標成未讀"), "沒有換成標成未讀");
        Assert.Contains(("標成未讀", "MarkUnreadIcon"), Shown(window));

        desk.Services.Notifications.Snooze([.. desk.Services.Notifications.Inbox.Where(i => i.Item.Id == "1")], _time.GetUtcNow() + Hour);
        desk.Services.Notifications.MoveToTrash(Demo.Id, "2");
        Click(window, NavRow(window, "稍後提醒"));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "稍後提醒沒有那一則");
        Click(window, SelectBox(window, Titles(window)[0]));
        Assert.Equal([("取消提醒", "ClockIcon"), ("加星號", "StarIcon"), ("刪除", "TrashIcon"), ("取消選取", "CloseIcon")], Shown(window));

        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).Count == 1 && ListOf(desk).IsTrash, "回收桶沒有那一則");
        Assert.Equal(("EmptyTrashIcon", true), LookOf(ButtonWith(window, "清空回收桶")));
        Click(window, SelectBox(window, Titles(window)[0]));
        Assert.Equal([("移回收件夾", "RestoreIcon"), ("永久刪除", "TrashIcon"), ("取消選取", "CloseIcon")], Shown(window));

        static List<(string, string)> Shown(MainWindow window)
        {
            var buttons = SelectionBar(window).GetVisualDescendants().OfType<IconTextButton>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.All(buttons, b => Assert.False(LookOf(b).HasText));
            Assert.All(buttons, b => Assert.Equal(b.Content, ToolTip.GetTip(b)));
            return [.. buttons.Select(b => ((string)b.Content!, LookOf(b).Icon))];
        }
    });

    // 選取列蓋到的那一則，勾選框、時間和右邊的按鈕還要看得到。視窗最窄、「已選 2000 則」也是
    [Fact]
    public Task SelectionBar_LeavesBothSidesOfTheRowOpen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        foreach (var isTrash in new[] { false, true })
        {
            if (isTrash)
            {
                foreach (var id in new[] { "1", "2", "3" }) desk.Services.Notifications.MoveToTrash("demo", id);
                ListOf(desk).Show(ListPlace.Trash);
                await HeadlessApp.Until(() => ListOf(desk).IsTrash && Titles(window).Count == 3, "回收桶沒有三則");
            }

            Click(window, ListSelectAll(window));
            foreach (var look in EveryLook())
            {
                await ApplyLookAsync(desk, look);
                window.Width = window.MinWidth;
                var count = SelectionBar(window).GetVisualDescendants().OfType<TextBlock>().First();
                count.SetCurrentValue(TextBlock.TextProperty, "已選 2000 則");
                window.UpdateLayout();

                var bar = AreaIn(window, SelectionBar(window));
                var box = AreaIn(window, SelectBox(window, "同事 A"));
                var right = isTrash
                    ? AreaIn(window, TrashButton(window, "同事 A", "移回收件夾"))
                    : AreaIn(window, Item(window, "同事 A").GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("meta")));
                Assert.True(box.Right < bar.Left, $"{look}：選取列 {bar} 蓋到勾選框 {box}");
                Assert.True(bar.Right < right.Left, $"{look}：選取列 {bar} 蓋到右邊的 {right}");
            }

            if (!isTrash) HeadlessApp.SaveLook(window, "selection-bar-narrow.png");
            ListOf(desk).ClearSelection();
        }
    });

    // 選取列會蓋到下面那一則的按鈕，所以有勾選時滑鼠移過去不出現，時間留著。用鍵盤走到的照樣出現，不會在選取列後面
    [Fact]
    public Task RowButtons_StayAwayFromTheMouse_WhileSelecting() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.MouseMove(CenterOf(window, Item(window, "同事 B")));
        RunJobs(window);
        Assert.Equal((1, false), Shown("同事 B"));

        Click(window, SelectBox(window, "同事 A"));
        window.MouseMove(CenterOf(window, Item(window, "同事 B")));
        RunJobs(window);
        Assert.Equal((0, true), Shown("同事 B"));
        Assert.False(ActionButton(window, "同事 B", "刪除").IsHitTestVisible);

        Item(window, "同事 C").Focus(NavigationMethod.Tab);
        RunJobs(window);
        Assert.Equal((1, false), Shown("同事 C"));

        ListOf(desk).ClearSelection();
        RunJobs(window);
        Assert.Equal((1, false), Shown("同事 B"));

        (double Buttons, bool Time) Shown(string title) =>
            (ActionButton(window, title, "刪除").Opacity, Item(window, title).GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("meta")).IsVisible);
    });

    // 使用者 2026-12-31 決定：回收桶平常一直看得到的按鈕，有勾選時也要藏起來，和通知一樣。時間留在原本的位置
    [Fact]
    public Task RowButtonsInTheTrash_AreHidden_WhileSelecting() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;
        window.UpdateLayout();
        var time = TimeOf("同事 B");
        Assert.All(new[] { "移回收件夾", "永久刪除" }, name => Assert.Equal((1, true), Shown("同事 B", name)));

        Click(window, SelectBox(window, "同事 A"));
        window.MouseMove(CenterOf(window, Item(window, "同事 B")));
        RunJobs(window);
        foreach (var title in new[] { "同事 A", "同事 B", "同事 C" })
            Assert.All(new[] { "移回收件夾", "永久刪除" }, name => Assert.Equal((0, false), Shown(title, name)));
        Assert.Equal(time, TimeOf("同事 B"));

        // 用鍵盤走到的那一則照樣出現
        Item(window, "同事 C").Focus(NavigationMethod.Tab);
        RunJobs(window);
        Assert.Equal((1, true), Shown("同事 C", "永久刪除"));

        ListOf(desk).ClearSelection();
        RunJobs(window);
        Assert.Equal((1, true), Shown("同事 B", "永久刪除"));

        (double Opacity, bool CanPress) Shown(string title, string name) => (ActionButton(window, title, name).Opacity, ActionButton(window, title, name).IsHitTestVisible);

        Point TimeOf(string title) => Item(window, title).GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("meta")).TranslatePoint(default, window)!.Value;
    });

    // 使用者 2026-12-30 問：會不會蓋住最後一項。捲到底時，最後一則要整則在選取列上面
    [Fact]
    public Task SelectionBar_NeverHidesTheLastRow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HideHalfOfTheLastRowAsync(desk);
        Click(window, SelectBox(window, "同事 1"));

        foreach (var style in Enum.GetValues<LookStyle>())
        {
            await ApplyLookAsync(desk, new Appearance(style, ColorMode.Light, AccentColor.Teal));
            var viewer = ListViewer(window);
            viewer.ScrollToEnd();
            await HeadlessApp.Until(() =>
            {
                window.UpdateLayout();
                viewer.ScrollToEnd();
                return Titles(window).Contains("同事 30");
            }, $"{style}：捲不到最後一則");
            window.UpdateLayout();

            var (row, bar) = (AreaIn(window, Item(window, "同事 30")), AreaIn(window, SelectionBar(window)));
            Assert.True(row.Bottom < bar.Top, $"{style}：最後一則 {row} 在選取列 {bar} 後面");
        }
    });

    // 用鍵盤走到或勾起來的那一則，不能停在選取列後面。用滑鼠勾的清單不動，不然滑鼠底下會換成別則
    [Fact]
    public Task SelectionBar_NeverHidesTheFocusedRow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var half = await HideHalfOfTheLastRowAsync(desk);
        var viewer = ListViewer(window);

        var before = viewer.Offset;
        ClickAt(window, SelectBox(window, half).TranslatePoint(new Point(10, 4), window)!.Value);
        Assert.Equal([half], Selected(desk));
        window.UpdateLayout();
        Assert.Equal(before, viewer.Offset);
        ListOf(desk).ClearSelection();

        SelectBox(window, half).Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Space);
        Assert.Equal([half], Selected(desk));
        ExpectAboveTheBar(half);
        for (var i = 0; i < 12; i++)
        {
            Press(window, PhysicalKey.Tab);
            window.UpdateLayout();
            ExpectAboveTheBar(((NotificationItemViewModel)((Control)Focused(window)!).DataContext!).Title);
        }

        void ExpectAboveTheBar(string title)
        {
            window.UpdateLayout();
            var (row, bar) = (AreaIn(window, Item(window, title)), AreaIn(window, SelectionBar(window)));
            Assert.True(row.Bottom <= bar.Top, $"「{title}」{row} 在選取列 {bar} 後面");
        }
    });

    // 刪除後 5 秒內又勾了別則：「復原」讓到選取列上面，兩個都按得到。取消勾選之後回到原本的位置
    [Fact]
    public Task UndoBar_MovesAboveTheSelectionBar() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "沒有刪掉");
        window.UpdateLayout();
        var usual = AreaIn(window, UndoBar(window));

        Click(window, SelectBox(window, "同事 B"));
        window.UpdateLayout();
        var (undo, bar) = (AreaIn(window, UndoBar(window)), AreaIn(window, SelectionBar(window)));
        Assert.Equal(8, bar.Top - undo.Bottom, 1.0);
        Assert.Equal(usual.Bottom, bar.Bottom, 0.5);

        // 勾著的時候刪別則，訊息直接出現在上面
        ActionButton(window, "同事 C", "刪除").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Titles(window).Count == 1, "沒有刪掉");
        window.UpdateLayout();
        Assert.True(AreaIn(window, UndoBar(window)).Bottom < AreaIn(window, SelectionBar(window)).Top);

        Click(window, ButtonWith(SelectionBar(window), "取消選取"));
        window.UpdateLayout();
        Assert.Equal(usual.Bottom, AreaIn(window, UndoBar(window)).Bottom, 0.5);
        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).Count == 2, "按了「復原」沒有回來");
    });

    // 按了選取列之後滑鼠沒移開就接著滾，清單要會動。「復原」訊息也是浮著的，一樣
    [Fact]
    public Task FloatingBars_PassTheWheelToTheList() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => Titles(window).Count > 5, "清單沒有準備好");
        var viewer = ListViewer(window);
        Click(window, ActionButton(window, Titles(window)[0], "刪除"));
        Click(window, SelectBox(window, Titles(window)[1]));
        window.UpdateLayout();

        foreach (var bar in new Control[] { SelectionBar(window), UndoBar(window) })
        {
            var before = viewer.Offset.Y;
            window.MouseWheel(CenterOf(window, bar), new Vector(0, -2));
            window.UpdateLayout();
            Assert.Equal(before + 100, viewer.Offset.Y);
        }

        window.MouseWheel(CenterOf(window, SelectionBar(window)), new Vector(0, 9));
        Assert.Equal(0, viewer.Offset.Y);
    });

    // 使用者 2026-12-30 決定：選取列消失時和出現時一樣有動畫。收起來的途中字和圖示不變，連點兩下的第二下也不會按到後面的那一則
    [Fact]
    public Task SelectionBar_LeavesWithMotion_StillShowingWhatWasSelected() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.Classes.Add("motion");
        desk.Services.Notifications.SetStarred([.. desk.Services.Notifications.Inbox], true);
        desk.Services.Notifications.MarkAllRead([.. desk.Services.Notifications.Inbox]);
        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "沒有標成已讀");
        var bar = SelectionBar(window);
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));
        HeadlessApp.PlayAnimationsUntil(() => bar.Opacity == 1);
        string[] shown = [.. SelectionButtons(window)!];
        Assert.Contains("標成未讀", shown);
        Assert.Contains("移除星號", shown);

        var delete = CenterOf(window, ButtonWith(bar, "刪除"));
        ClickAt(window, delete);
        Assert.Empty(Selected(desk));
        Assert.True(bar.IsVisible);
        Assert.Contains("已選 2 則", Texts(bar));
        Assert.Equal(shown, SelectionButtons(window));

        ClickAt(window, delete);
        HeadlessApp.PlayAnimationsUntil(() => !bar.IsVisible);
        Assert.False(ListOf(desk).IsReading);
        Assert.Equal(["同事 C"], Titles(window));

        // 換地方時選取列上的按鈕會換掉，直接藏起來
        Click(window, SelectBox(window, "同事 C"));
        HeadlessApp.PlayAnimationsUntil(() => bar.Opacity == 1);
        Click(window, NavRow(window, "回收桶"));
        Assert.False(bar.IsVisible);
        await HeadlessApp.Until(() => Titles(window).Count == 2, "回收桶沒有兩則");
        Click(window, SelectBox(window, "同事 A"));
        HeadlessApp.PlayAnimationsUntil(() => bar.IsVisible && bar.Opacity == 1);
        Assert.Equal(["移回收件夾", "永久刪除", "取消選取"], SelectionButtons(window));
    });

    private static Rect AreaIn(Window window, Visual visual) => new(visual.TranslatePoint(default, window)!.Value, visual.Bounds.Size);

    private static (string Icon, bool HasText) LookOf(Button button)
    {
        var icon = Assert.Single(button.GetVisualDescendants().OfType<LineIcon>(), i => i.IsEffectivelyVisible).Data;
        var name = new[] { "StarIcon", "MarkReadIcon", "MarkUnreadIcon", "ClockIcon", "TrashIcon", "RestoreIcon", "CloseIcon", "EmptyTrashIcon", "MarkAllIcon" }
            .Single(key => ReferenceEquals(Application.Current!.FindResource(key), icon));
        return (name, Texts(button).Contains((string)button.Content!));
    }

    private static Border SelectionBar(MainWindow window) => window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SelectionBar");

    private static CheckBox ListSelectAll(MainWindow window) =>
        window.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ListSelectAll");

    private static void ShiftClick(Window window, Control control)
    {
        window.UpdateLayout();
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center, RawInputModifiers.Shift);
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.Shift);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
