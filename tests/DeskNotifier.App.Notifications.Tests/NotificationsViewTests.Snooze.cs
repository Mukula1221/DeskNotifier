using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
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

        Assert.Equal(["所有通知", "示範插件", "稍後提醒", "已加星號", "回收桶", "插件", "設定"], NavTexts(window));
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

        Assert.Equal(["取消提醒", "打開網頁", "加星號", "刪除"], RowButtons(window, "同事 A"));
        Assert.False(IsRead(window, "同事 A"));
        Assert.True(IsRead(window, "同事 B"));

        Click(window, TrashButton(window, "同事 B", "取消提醒"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "取消提醒之後還在稍後提醒");
        Assert.True(notifications.Inbox.Single(i => i.Item.Id == "2") is { IsRead: true, IsSnoozed: false });

        Click(window, ActionButton(window, "同事 A", "刪除"));
        await HeadlessApp.Until(() => Texts(window).Contains("沒有稍後提醒的通知"), "刪除之後還在稍後提醒");
        Assert.True(Assert.Single(notifications.Trash) is { IsRead: false, IsSnoozed: false });
        Assert.True(UndoBar(window).IsOpen);
    });

    [Fact]
    public Task SnoozedPlace_ClickCancelInPlace_CancelsOneAfterAnother() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;

        ClickInPlace(window, TrashButton(window, "同事 A", "取消提醒"), times: 2);

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]), "停在原地點兩下「取消提醒」，沒有取消兩則");
        Assert.Equal(["1", "2"], desk.Services.Notifications.Inbox.Select(i => i.Item.Id).Order());
    });

    [Fact]
    public Task SnoozedPlace_RowButtons_ShowOnHover() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        Assert.All(RowButtonControls(window, "同事 A"), button => Assert.Equal(0, button.Opacity));

        var item = Item(window, "同事 A");
        window.MouseMove(Avalonia.VisualExtensions.TranslatePoint(item, new Avalonia.Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.All(RowButtonControls(window, "同事 A"), button => Assert.Equal(1, button.Opacity));
        Assert.All(RowButtonControls(window, "同事 B"), button => Assert.Equal(0, button.Opacity));
    });

    [Fact]
    public Task SnoozedPlace_SelectionBar_CancelsOrDeletes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;

        Click(window, SelectBox(window, "同事 A"));

        Assert.Equal(["取消提醒", "加星號", "刪除", "取消選取"], SelectionButtons(window));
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

    private static MenuFlyout OpenSnoozeMenu(MainWindow window)
    {
        var button = ReadingButton(window, "稍後提醒");
        Click(window, button);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        Assert.True(menu.IsOpen, "按了「稍後提醒」沒有打開選單");

        // 選單的項目要排版過才在畫面上，才點得到
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return menu;
    }

    // 選項左邊是名稱，右邊是時間
    private static string MenuText(MenuItem item) =>
        item.Header as string ?? string.Join(" ", ((Panel)item.Header!).Children.OfType<TextBlock>().Select(t => t.Text));

    private static List<string> MenuTexts(MenuFlyout menu) => [.. menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).Select(MenuText)];

    private static MenuItem SnoozeMenuItem(MenuFlyout menu, string name) =>
        menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).Single(i => MenuText(i) == name || MenuText(i).StartsWith($"{name} ", StringComparison.Ordinal));

    private static List<string?> ReadingButtonNames(MainWindow window) =>
        [.. ReadingOf(window).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => AutomationProperties.GetName(b) ?? b.Content as string)];

    private static async Task OpenReadingAsync(Desk desk, string title)
    {
        Click(desk.Window, Item(desk.Window, title));
        await HeadlessApp.Until(() => ListOf(desk).Reading?.Title == title, $"沒有打開「{title}」的閱讀畫面");
    }

    [Fact]
    public Task Snoozed_EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        foreach (var look in Looks())
        {
            await UseLookAsync(desk, look);
            HeadlessApp.SaveLook(window, $"snoozed-{look.Style}-{look.Mode}.png".ToLowerInvariant());
            ExpectTextIsWhole(window, look);
        }

        await OpenReadingAsync(desk, "同事 A");
        foreach (var look in Looks())
        {
            await UseLookAsync(desk, look);
            var menu = OpenSnoozeMenu(window);
            HeadlessApp.SaveLook(window, $"reading-snooze-menu-{look.Style}-{look.Mode}.png".ToLowerInvariant());
            menu.Hide();
        }
    });

    [Fact]
    public Task Reading_CustomSnooze_Duration_Snoozes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        await OpenReadingAsync(desk, "同事 B");

        var dialog = await OpenCustomSnoozeAsync(window);
        Assert.Equal("稍後提醒", dialog.Title);
        Assert.Equal([0m, 0m, 30m], new[] { "天", "小時", "分鐘" }.Select(name => Named<NumericUpDown>(dialog, name).Value));
        Assert.Contains("會在 今天 10:30 提醒", Texts(dialog));
        Assert.Equal("2026/12/4", Named<CalendarDatePicker>(dialog, "日期").Text);

        Named<NumericUpDown>(dialog, "天").Value = 1;
        Named<NumericUpDown>(dialog, "小時").Value = 2;
        Named<NumericUpDown>(dialog, "分鐘").Value = 0;
        Assert.Contains("會在 明天 12:00 提醒", Texts(dialog));

        // 數字框裡按 Enter 等於按「設定提醒」
        Named<NumericUpDown>(dialog, "分鐘").GetVisualDescendants().OfType<TextBox>().Single().Focus();
        PressToClose(dialog, PhysicalKey.Enter);

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Titles(window).SequenceEqual(["同事 A", "同事 C"]), "設定之後小視窗沒有關、那一則沒有離開清單");
        Assert.Null(ListOf(desk).Reading);
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromHours(26), Assert.Single(notifications.Snoozed).RemindAt);
        Assert.Contains("會在 明天 12:00 提醒", Texts(UndoBar(window)));
    });

    [Fact]
    public Task Reading_CustomSnooze_Time_Snoozes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 B");

        var dialog = await OpenCustomSnoozeAsync(window);
        Click(dialog, ChoiceWith(dialog, "指定時間"));
        Named<CalendarDatePicker>(dialog, "日期").SelectedDate = new DateTime(2026, 12, 5);
        Named<ComboBox>(dialog, "時").SelectedItem = "14";
        Named<ComboBox>(dialog, "分").SelectedItem = "37";
        Assert.Contains("會在 12/5 14:37 提醒", Texts(dialog));
        HeadlessApp.SaveLook(dialog, "snooze-dialog-time.png");
        Click(dialog, ButtonWith(dialog, "設定提醒"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了「設定提醒」小視窗沒有關");
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 14, 37, 0, TimeSpan.Zero), Assert.Single(desk.Services.Notifications.Snoozed).RemindAt);
    });

    [Fact]
    public Task Reading_CustomSnooze_TypedDecimal_ShowsWhatIsUsed() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 B");
        var dialog = await OpenCustomSnoozeAsync(window);
        var box = Named<NumericUpDown>(dialog, "分鐘").GetVisualDescendants().OfType<TextBox>().Single();

        box.Focus();
        box.SelectAll();
        foreach (var key in "1.5") dialog.KeyTextInput(key.ToString());
        Press(dialog, PhysicalKey.Tab);

        Assert.Equal("1", box.Text);
        Assert.Contains("會在 今天 10:01 提醒", Texts(dialog));

        // 已經是 1 再打 1.5，一樣是 1
        box.Focus();
        box.SelectAll();
        foreach (var key in "1.5") dialog.KeyTextInput(key.ToString());
        Press(dialog, PhysicalKey.Tab);

        Assert.Equal("1", box.Text);
    });

    [Fact]
    public Task Reading_CustomSnooze_OtherRowIsLocked() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 B");
        var dialog = await OpenCustomSnoozeAsync(window);
        Control[] duration = [Named<NumericUpDown>(dialog, "天"), Named<NumericUpDown>(dialog, "小時"), Named<NumericUpDown>(dialog, "分鐘")];
        Control[] time = [Named<CalendarDatePicker>(dialog, "日期"), Named<ComboBox>(dialog, "時"), Named<ComboBox>(dialog, "分")];

        Assert.All(duration, c => Assert.True(c.IsEffectivelyEnabled));
        Assert.All(time, c => Assert.False(c.IsEffectivelyEnabled));

        // 數字框沒有上下的按鈕，鍵盤的上下鍵還是能加減
        var minutes = Named<NumericUpDown>(dialog, "分鐘");
        minutes.GetVisualDescendants().OfType<TextBox>().Single().Focus();
        Press(dialog, PhysicalKey.ArrowUp);
        Assert.Equal(31m, minutes.Value);

        Click(dialog, ChoiceWith(dialog, "指定時間"));

        Assert.All(duration, c => Assert.False(c.IsEffectivelyEnabled));
        Assert.All(time, c => Assert.True(c.IsEffectivelyEnabled));
        Assert.Equal(60, Named<ComboBox>(dialog, "分").ItemCount);
        dialog.Close();
    });

    [Fact]
    public Task Reading_CustomSnooze_Problem_DisablesTheButton() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 B");
        var dialog = await OpenCustomSnoozeAsync(window);

        Named<NumericUpDown>(dialog, "分鐘").Value = 0;

        Assert.Contains("至少要 1 分鐘", Texts(dialog));
        HeadlessApp.SaveLook(dialog, "snooze-dialog-problem.png");
        Assert.False(ButtonWith(dialog, "設定提醒").IsEffectivelyEnabled);
        Named<NumericUpDown>(dialog, "分鐘").GetVisualDescendants().OfType<TextBox>().Single().Focus();
        PressToClose(dialog, PhysicalKey.Enter);
        Assert.Single(window.OwnedWindows);
        Assert.Empty(desk.Services.Notifications.Snoozed);
        dialog.Close();
    });

    [Fact]
    public Task Reading_CustomSnooze_Cancel_ChangesNothing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 B");
        var dialog = await OpenCustomSnoozeAsync(window);

        PressToClose(dialog, PhysicalKey.Escape);

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按 Esc 小視窗沒有關");
        Assert.Equal("同事 B", ListOf(desk).Reading?.Title);
        Assert.Empty(desk.Services.Notifications.Snoozed);
        await HeadlessApp.Until(() => ReadingButton(window, "稍後提醒").IsFocused, "焦點沒有回到時鐘按鈕");
    });

    [Fact]
    public Task CustomSnooze_EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");
        foreach (var look in Looks())
        {
            await UseLookAsync(desk, look);
            var dialog = await OpenCustomSnoozeAsync(window);
            HeadlessApp.SaveLook(dialog, $"snooze-dialog-{look.Style}-{look.Mode}.png".ToLowerInvariant());
            Click(dialog, ButtonWith(dialog, "取消"));
            await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按取消小視窗沒有關");
        }
    });

    private static Task<SnoozeDialog> OpenCustomSnoozeAsync(MainWindow window)
    {
        Click(window, SnoozeMenuItem(OpenSnoozeMenu(window), "自訂…"));
        return DialogAsync<SnoozeDialog>(window);
    }

    // 按下去就關掉的鍵只送按下：放開時視窗已經關了，送不進去
    private static void PressToClose(Window dialog, PhysicalKey key)
    {
        dialog.KeyPressQwerty(key, RawInputModifiers.None);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    // 小視窗的輸入框用螢幕報讀的名稱找，名稱本身也是要測的
    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);

    private static RadioButton ChoiceWith(Visual root, string text) =>
        root.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Content as string == text);

    private static IEnumerable<Appearance> Looks() =>
        from style in Enum.GetValues<LookStyle>()
        from mode in new[] { ColorMode.Light, ColorMode.Dark }
        select new Appearance(style, mode, AccentColor.Teal);

    private static async Task UseLookAsync(Desk desk, Appearance look)
    {
        desk.Services.Settings.Update(s => s with { Appearance = look });
        await HeadlessApp.Until(() => desk.Window.Classes.Contains(look.Style.ToString().ToLowerInvariant()), $"{look} 沒有套用");
        desk.Window.UpdateLayout();
    }

    [Fact]
    public Task Reading_SnoozeMenu_ListsTheChoicesWithTheirTimes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");

        var button = ReadingButton(window, "稍後提醒");
        Assert.Equal("稍後提醒", ToolTip.GetTip(button));
        Assert.Equal(["加星號", "標成未讀", "稍後提醒", "刪除", "打開網頁", "返回", "上一則", "下一則，未讀"], ReadingButtonNames(window));
        var menu = OpenSnoozeMenu(window);
        Assert.Equal(["30 分鐘後 10:30", "1 小時後 11:00", "今天下班前 18:00", "明天上班時 週五 09:00", "下週一上班時 12/7 09:00", "自訂…"], MenuTexts(menu));
        var custom = SnoozeMenuItem(menu, "自訂…");
        Assert.IsType<Separator>(menu.Items[menu.Items.IndexOf(custom) - 1]);

        // 選項是名稱和時間兩段字，報讀軟體要念得到整句
        Assert.Equal(MenuTexts(menu)[..^1], menu.Items.OfType<MenuItem>().Where(i => i.IsVisible && i != custom).Select(AutomationProperties.GetName));
        HeadlessApp.SaveLook(window, "reading-snooze-menu.png");
        menu.Hide();

        // 上下班的整點照「通知規則」
        desk.Services.Settings.Update(s => s with { ToastRules = new() { WorkStartHour = 8, WorkEndHour = 17 } });
        menu = OpenSnoozeMenu(window);
        Assert.Equal(["30 分鐘後 10:30", "1 小時後 11:00", "今天下班前 17:00", "明天上班時 週五 08:00", "下週一上班時 12/7 08:00", "自訂…"], MenuTexts(menu));
        menu.Hide();

        // 過了下班時間就沒有「今天下班前」
        _time.Advance(TimeSpan.FromHours(8));
        menu = OpenSnoozeMenu(window);
        Assert.Equal(["30 分鐘後 18:30", "1 小時後 19:00", "明天上班時 週五 08:00", "下週一上班時 12/7 08:00", "自訂…"], MenuTexts(menu));
        menu.Hide();
    });

    [Fact]
    public Task Reading_Snooze_GoesBack_AndUndoBringsItBack() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        await OpenReadingAsync(desk, "同事 B");

        Click(window, SnoozeMenuItem(OpenSnoozeMenu(window), "1 小時後"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "那一則沒有離開清單");
        Assert.Null(ListOf(desk).Reading);
        Assert.Equal(_time.GetUtcNow() + Hour, Assert.Single(notifications.Snoozed).RemindAt);
        Assert.True(UndoBar(window).IsOpen);
        Assert.Contains("會在 今天 11:00 提醒", Texts(UndoBar(window)));

        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "復原沒有放回來");
        Assert.Empty(notifications.Snoozed);
        Assert.True(notifications.Inbox.Single(i => i.Item.Id == "2").IsRead);

        // Ctrl+Z 和按「復原」一樣
        await OpenReadingAsync(desk, "同事 C");
        Click(window, SnoozeMenuItem(OpenSnoozeMenu(window), "明天上班時"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 B"]), "那一則沒有離開清單");
        Assert.Contains("會在 明天 09:00 提醒", Texts(UndoBar(window)));
        Press(window, PhysicalKey.Z, Command);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "Ctrl+Z 沒有放回來");
        Assert.Empty(notifications.Snoozed);
    });

    [Fact]
    public Task Reading_FromSnoozed_HasCancel_AndNoReadToggle() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        await OpenReadingAsync(desk, "同事 A");

        Assert.Equal(["加星號", "稍後提醒", "刪除", "打開網頁", "返回", "上一則", "下一則，未讀"], ReadingButtonNames(window));
        var menu = OpenSnoozeMenu(window);
        Assert.Equal(["自訂…", "取消提醒"], MenuTexts(menu)[^2..]);

        // 換一個時間，「復原」回到原本的時間
        Click(window, SnoozeMenuItem(menu, "下週一上班時"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C", "同事 A"]), "換了時間沒有重排");
        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "復原沒有回到原本的時間");
        Assert.Equal(_time.GetUtcNow() + Hour, notifications.Snoozed[0].RemindAt);

        await OpenReadingAsync(desk, "同事 A");
        Click(window, SnoozeMenuItem(OpenSnoozeMenu(window), "取消提醒"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "取消提醒之後還在稍後提醒");
        Assert.Null(ListOf(desk).Reading);
        Assert.True(notifications.Inbox.Single(i => i.Item.Id == "1") is { IsRead: false, IsSnoozed: false });
    });

    [Fact]
    public Task Reading_FromSnoozed_Delete_MovesToTrash() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        await OpenReadingAsync(desk, "同事 A");

        Click(window, ReadingButton(window, "刪除"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "那一則沒有從稍後提醒拿掉");
        Assert.Null(ListOf(desk).Reading);
        Assert.Equal("1", Assert.Single(notifications.Trash).Item.Id);
        Assert.True(UndoBar(window).IsOpen);

        // 復原回到「所有通知」，沒有提醒
        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => notifications.Trash.Count == 0, "復原沒有放回來");
        Assert.False(notifications.Inbox.Single(i => i.Item.Id == "1").IsSnoozed);
        Assert.Equal(2, notifications.Snoozed.Count);
    });

    [Fact]
    public Task Reading_OpenInBrowser_WhileSnoozed_CancelsIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");

        Click(window, ButtonWith(ReadingOf(window), "打開網頁"));

        await HeadlessApp.Until(() => !_opened.IsEmpty, "沒有打開瀏覽器");
        Assert.True(desk.Services.Notifications.Inbox.Single(i => i.Item.Id == "1") is { IsRead: true, IsSnoozed: false });
    });

    [Fact]
    public Task Reading_InTrash_HasNoClock() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;

        await OpenReadingAsync(desk, "同事 A");

        Assert.Null(ReadingButtonOrNull(window, "稍後提醒"));
    });

    [Fact]
    public Task Reading_DueWhileOpen_StaysOpen_WithTheUsualButtons() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;
        await OpenReadingAsync(desk, "同事 A");

        _time.Advance(Hour);

        await HeadlessApp.Until(() => ReadingButtonOrNull(window, "標成已讀") is not null, "到時間之後閱讀畫面沒有換成一般的按鈕");
        Assert.Equal("同事 A", ListOf(desk).Reading?.Title);
        var menu = OpenSnoozeMenu(window);
        Assert.DoesNotContain("取消提醒", MenuTexts(menu));
        menu.Hide();
    });

    // 勾選後一次稍後提醒：選單和閱讀畫面一樣。勾的移到稍後提醒，勾選清掉，「復原」全部放回來
    [Fact]
    public Task SnoozeSelected_MovesThem_AndUndoBringsThemBack() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 C"));
        Assert.Equal(["加星號", "標成已讀", "稍後提醒", "刪除", "取消選取"], SelectionButtons(window));

        var menu = OpenSelectionSnoozeMenu(window);
        Assert.Equal(["30 分鐘後 10:30", "1 小時後 11:00", "今天下班前 18:00", "明天上班時 週五 09:00", "下週一上班時 12/7 09:00", "自訂…"], MenuTexts(menu));
        HeadlessApp.SaveLook(window, "selection-snooze-menu.png");
        Click(window, SnoozeMenuItem(menu, "1 小時後"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "勾的那幾則沒有離開清單");
        Assert.False(ListOf(desk).HasSelection);
        Assert.Equal(["1", "3"], notifications.Snoozed.Select(i => i.Item.Id).Order());
        Assert.All(notifications.Snoozed, i => Assert.Equal(_time.GetUtcNow() + Hour, i.RemindAt));
        Assert.Contains("2 則會在 今天 11:00 提醒", Texts(UndoBar(window)));

        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "復原沒有全部放回來");
        Assert.Empty(notifications.Snoozed);
        Assert.False(notifications.Inbox.Single(i => i.Item.Id == "1").IsRead);
    });

    [Fact]
    public Task SnoozeSelected_Custom_CancelKeepsThem_SetSnoozes() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var notifications = desk.Services.Notifications;
        Click(window, SelectBox(window, "同事 A"));
        Click(window, SelectBox(window, "同事 B"));

        var dialog = await OpenSelectionCustomSnoozeAsync(window);
        PressToClose(dialog, PhysicalKey.Escape);
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "取消之後小視窗沒有關");
        Assert.Empty(notifications.Snoozed);
        Assert.Equal(3, Titles(window).Count);
        Assert.Equal(2, ListOf(desk).SelectedCount);
        Assert.Same(ButtonWith(SelectionBar(window), "稍後提醒"), Focused(window));

        dialog = await OpenSelectionCustomSnoozeAsync(window);
        Named<NumericUpDown>(dialog, "天").Value = 1;
        Named<NumericUpDown>(dialog, "分鐘").Value = 0;
        Named<NumericUpDown>(dialog, "分鐘").GetVisualDescendants().OfType<TextBox>().Single().Focus();
        PressToClose(dialog, PhysicalKey.Enter);

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Titles(window).SequenceEqual(["同事 C"]), "設定之後勾的那幾則沒有離開清單");
        Assert.All(notifications.Snoozed, i => Assert.Equal(_time.GetUtcNow() + TimeSpan.FromDays(1), i.RemindAt));
        Assert.Equal(2, notifications.Snoozed.Count);
        Assert.Contains("2 則會在 明天 10:00 提醒", Texts(UndoBar(window)));
    });

    // 使用者 2026-12-30 決定：清單的每一則右邊也有「稍後提醒」，和閱讀畫面一樣，不用先打開
    [Fact]
    public Task Row_Snooze_OffersTheSameTimes_AndCanBeUndone() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var button = ActionButton(window, "同事 B", "稍後提醒");
        Assert.Equal("稍後提醒", ToolTip.GetTip(button));

        var menu = OpenRowSnoozeMenu(window, "同事 B");

        // 滑鼠移到選單上之後，那一則的按鈕還在，看得出選單是哪一則的。別則沒有
        window.MouseMove(new Point(5, window.Bounds.Height - 5));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal((1, 0), (button.Opacity, ActionButton(window, "同事 C", "稍後提醒").Opacity));
        Click(window, SnoozeMenuItem(menu, "1 小時後"));

        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A", "同事 C"]), "那一則沒有離開清單");
        Assert.Equal(_time.GetUtcNow() + Hour, Assert.Single(desk.Services.Notifications.Snoozed).RemindAt);
        Assert.Contains("會在 今天 11:00 提醒", Texts(UndoBar(window)));

        // 補上來的那一則不能還是選單開著的樣子
        window.UpdateLayout();
        Assert.All(new[] { "同事 A", "同事 C" }, title => Assert.Equal(0, ActionButton(window, title, "稍後提醒").Opacity));

        Click(window, ButtonWith(UndoBar(window), "復原"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(Three), "按了「復原」沒有回來");
    });

    [Fact]
    public Task Row_Snooze_FromTheKeyboard() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        // 「自訂…」按取消，焦點回到同一顆按鈕
        TabTo(window, ActionButton(window, "同事 B", "稍後提醒"));
        Press(window, PhysicalKey.Enter);
        var menu = Assert.IsType<MenuFlyout>(ActionButton(window, "同事 B", "稍後提醒").Flyout);
        Assert.True(menu.IsOpen, "按 Enter 沒有打開選單");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Click(window, SnoozeMenuItem(menu, "自訂…"));
        var dialog = await DialogAsync<SnoozeDialog>(window);
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && Focused(window) == ActionButton(window, "同事 B", "稍後提醒"), "取消之後焦點沒有回到「稍後提醒」");
        Assert.Empty(desk.Services.Notifications.Snoozed);

        // 選了時間，那一則離開清單，焦點到下一則。只處理按的那一則，勾選的不動
        ListOf(desk).Select((NotificationItemViewModel)Item(window, "同事 A").DataContext!, true, false);
        Press(window, PhysicalKey.Enter);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Click(window, SnoozeMenuItem(menu, "30 分鐘後"));
        await HeadlessApp.Until(() => Focused(window) == Item(window, "同事 C"), "焦點沒有移到下一則");
        Assert.Equal("2", Assert.Single(desk.Services.Notifications.Snoozed).Item.Id);
        Assert.Equal(["同事 A"], Selected(desk));
    });

    private static MenuFlyout OpenRowSnoozeMenu(MainWindow window, string title)
    {
        var button = ActionButton(window, title, "稍後提醒");
        window.MouseMove(CenterOf(window, button));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Click(window, button);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        Assert.True(menu.IsOpen, "按了那一則的「稍後提醒」沒有打開選單");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return menu;
    }

    private static MenuFlyout OpenSelectionSnoozeMenu(MainWindow window)
    {
        var button = ButtonWith(SelectionBar(window), "稍後提醒");
        Click(window, button);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        Assert.True(menu.IsOpen, "按了勾選列的「稍後提醒」沒有打開選單");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return menu;
    }

    private static Task<SnoozeDialog> OpenSelectionCustomSnoozeAsync(MainWindow window)
    {
        Click(window, SnoozeMenuItem(OpenSelectionSnoozeMenu(window), "自訂…"));
        return DialogAsync<SnoozeDialog>(window);
    }
}
