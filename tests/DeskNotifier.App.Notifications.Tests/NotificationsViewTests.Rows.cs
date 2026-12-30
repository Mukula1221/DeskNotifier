using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.Tests;

// 設計：docs/superpowers/specs/2026-12-29-interface-refresh-design.md 第 1 節，一則通知平常和滑鼠移過去的樣子
public sealed partial class NotificationsViewTests
{
    [Theory]
    [InlineData(ColorMode.Light)]
    [InlineData(ColorMode.Dark)]
    public Task Cards_OneSection_IsOneCard(ColorMode mode) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await ApplyLookAsync(desk, new Appearance(LookStyle.Cards, mode, AccentColor.Teal));
        Publish(desk, Demo, "4", "昨天 A", "昨天的內文", TimeSpan.FromHours(20));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");
        ExpectCards(["同事 A", "同事 B", "同事 C"], ["昨天 A"]);

        // 新來的變成第一則，原本的第一則不能留著圓角
        Publish(desk, Demo, "5", "剛到", "新的內文", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).Count == 5, "新的沒有進清單");
        ExpectCards(["剛到", "同事 A", "同事 B", "同事 C"], ["昨天 A"]);

        // 刪掉頭尾，補上來的要有圓角
        foreach (var id in new[] { "5", "3" }) desk.Services.Notifications.MoveToTrash("demo", id);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "刪掉的還在清單上");
        ExpectCards(["同事 A", "同事 B"], ["昨天 A"]);

        void ExpectCards(params string[][] sections)
        {
            window.UpdateLayout();
            foreach (var titles in sections)
            {
                var rows = titles.Select(t => (Control)Item(window, t).GetVisualParent()!).ToList();
                for (var i = 0; i < rows.Count; i++)
                {
                    var (isFirst, isLast) = (i == 0, i == rows.Count - 1);
                    var item = Item(window, titles[i]);
                    Assert.Equal(new CornerRadius(isFirst ? 8 : 0, isFirst ? 8 : 0, isLast ? 8 : 0, isLast ? 8 : 0), item.CornerRadius);
                    Assert.Equal(new Thickness(1, isFirst ? 1 : 0, 1, isLast ? 1 : 0), item.BorderThickness);

                    // 除了最後一則，下面都有一條線，從標題的左邊開始
                    var line = LineOf(rows[i]);
                    Assert.Equal(!isLast, line.IsEffectivelyVisible);
                    if (isLast) continue;
                    Assert.Equal(LeftOf(TitleOf(window, titles[i])), LeftOf(line), 0.5);
                    Assert.Equal(TopOf(rows[i]) + rows[i].Bounds.Height, TopOf(line) + line.Bounds.Height, 0.5);
                    Assert.Equal(TopOf(rows[i]) + rows[i].Bounds.Height, TopOf(rows[i + 1]), 0.01);
                }
            }

            // 兩段之間是分開的
            Assert.True(TopOf(Item(window, sections[1][0])) - TopOf(Item(window, sections[0][^1])) > Item(window, sections[0][^1]).Bounds.Height + 20);
        }

        double LeftOf(Visual visual) => visual.TranslatePoint(default, window)!.Value.X;
        double TopOf(Visual visual) => visual.TranslatePoint(default, window)!.Value.Y;
    });

    // 簡潔照舊每則下面一條線，緊湊照舊一則一格，不用另外的線
    [Theory]
    [InlineData(LookStyle.Lines, 0)]
    [InlineData(LookStyle.Compact, 4)]
    public Task OtherStyles_KeepTheirRows(LookStyle style, double radius) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        await ApplyLookAsync(desk, new Appearance(style, ColorMode.Light, AccentColor.Teal));

        foreach (var title in Three)
        {
            var item = Item(window, title);
            Assert.False(LineOf((Control)item.GetVisualParent()!).IsEffectivelyVisible);
            Assert.Equal(new CornerRadius(radius), item.CornerRadius);
        }
    });

    [Fact]
    public Task Hover_ShowsTheCheckbox_AndSwapsTheTimeForTheButtons() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            await ApplyLookAsync(desk, new Appearance(style, ColorMode.Light, AccentColor.Teal));
            ExpectNormal("同事 A", "同事 B", "同事 C");

            Hover(window, Item(window, "同事 B"));
            ExpectSwapped("同事 B");
            ExpectNormal("同事 A", "同事 C");

            // 移到右邊的按鈕上，還是同一則
            Hover(window, ActionButton(window, "同事 B", "刪除"));
            ExpectSwapped("同事 B");

            window.MouseMove(new Point(1, 1));
            RunJobs(window);
            ExpectNormal("同事 A", "同事 B", "同事 C");
        }

        void ExpectNormal(params string[] titles) => Assert.All(titles, title => Assert.Equal((1, 0, true, 0), StateOf(window, title)));
        void ExpectSwapped(string title) => Assert.Equal((1, 1, false, 1), StateOf(window, title));
    });

    // 平常看不到按鈕，那裡是時間。用觸控按時間沒有「滑鼠移過去」，不能按到看不見的「刪除」
    [Fact]
    public Task HiddenButtons_CannotBePressed() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        window.MouseMove(new Point(1, 1));
        RunJobs(window);

        foreach (var button in RowButtonControls(window, "同事 A"))
        {
            var hit = window.InputHitTest(CenterOf(window, button)) as Visual;
            Assert.Same(Item(window, "同事 A"), hit?.FindAncestorOfType<Button>(includeSelf: true));
        }
    });

    [Fact]
    public Task Touch_OnTheTime_OpensThatRow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var at = CenterOf(window, RowButtonControls(window, "同事 A").Last());

        window.TouchEnd(window.TouchBegin(at), at);
        await HeadlessApp.Until(() => ListOf(desk).IsReading, "點時間沒有打開那一則");

        Assert.Equal("同事 A", ListOf(desk).Reading!.Title);
        Assert.Empty(desk.Services.Notifications.Trash);
    });

    // 點過的那一則還有焦點，但是滑鼠移開之後要看得到時間和圖示
    [Fact]
    public Task ClickedRow_LooksNormal_AfterTheMouseLeaves() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Click(window, ActionButton(window, "同事 A", "加星號"));
        await HeadlessApp.Until(() => RowButtons(window, "同事 A").Contains("移除星號"), "沒有加上星號");
        Assert.Equal("1", (Focused(window) as Control)?.DataContext is NotificationItemViewModel item ? item.ItemId : null);
        window.MouseMove(new Point(1, 1));
        RunJobs(window);

        Assert.Equal((1, 0, true, 0), StateOf(window, "同事 A"));
    });

    // 用鍵盤走到的那一則，沒有滑鼠也看得到勾選框和按鈕
    [Fact]
    public Task KeyboardFocus_ShowsTheCheckboxAndTheButtons() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        TabTo(window, Item(window, "同事 B"));
        Assert.Equal((1, 1, false, 1), StateOf(window, "同事 B"));
        Assert.Equal((1, 0, true, 0), StateOf(window, "同事 A"));

        TabTo(window, ActionButton(window, "同事 B", "刪除"));
        Assert.Equal((1, 1, false, 1), StateOf(window, "同事 B"));
    });

    // 視窗最窄、標題和內文都很長：平常可以寫到時間旁邊，滑鼠移過去時在按鈕前面用「…」截掉
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LongText_StopsBeforeTheButtons(bool isSnoozed) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        var title = string.Concat(Enumerable.Repeat("很長的標題", 12));
        Publish(desk, Demo, "1", title, string.Concat(Enumerable.Repeat("很長的內文", 20)), TimeSpan.FromMinutes(2));
        Star(desk, "1");
        if (isSnoozed)
        {
            Snooze(desk, "1", Hour);
            Click(window, NavRow(window, "稍後提醒"));
        }

        await HeadlessApp.Until(() => Titles(window).Count == 1 && RowButtons(window, title).Contains("移除星號"), "清單沒有準備好");
        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            window.Width = window.MinWidth;
            window.MouseMove(new Point(1, 1));
            RunJobs(window);
            var time = Item(window, title).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("caption"));
            Assert.True(RightOf(TitleOf(window, title)) <= LeftOf(time), $"{look}：標題蓋到時間");
            var normal = TitleOf(window, title).Bounds.Width;

            Hover(window, Item(window, title));
            var buttons = RowButtonControls(window, title);
            Assert.All(new[] { "title", "preview" }, name =>
            {
                var text = Item(window, title).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains(name));
                Assert.True(RightOf(text) <= buttons.Min(LeftOf), $"{look}：{name} 的右邊 {RightOf(text)} 跑到按鈕 {buttons.Min(LeftOf)} 底下");

                // 緊湊風格的內文接在標題後面，標題太長時就沒有位置
                Assert.True(text.TextLayout.TextLines[0].HasCollapsed || text.Bounds.Width < 1, $"{look}：{name} 沒有用「…」截掉");
            });
            Assert.True(TitleOf(window, title).Bounds.Width <= normal, $"{look}：平常就替按鈕讓出位置了");
            Assert.True(RightOf(buttons[^1]) <= RightOf(Item(window, title)), $"{look}：按鈕超出這一則");
        }

        double LeftOf(Visual visual) => visual.TranslatePoint(default, window)!.Value.X;
        double RightOf(Visual visual) => LeftOf(visual) + visual.Bounds.Width;
    });

    // 未讀的圓點疊在圖示的右上角，已讀的沒有，標題都在同一個位置
    [Fact]
    public Task UnreadDot_SitsOnTheCornerOfTheIcon() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.MarkRead("demo", "2");
        await HeadlessApp.Until(() => IsRead(window, "同事 B"), "沒有變成已讀");

        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            var (dot, icon) = (AreaOf(DotOf(window, "同事 A")), AreaOf(TileOf(window, "同事 A")));
            Assert.True(dot.Contains(icon.TopRight), $"{look}：圓點 {dot} 不在圖示 {icon} 的右上角");
            Assert.True(dot.Width < icon.Width / 2, $"{look}：圓點 {dot} 蓋住圖示 {icon}");
            Assert.True(AreaOf(Item(window, "同事 A")).Contains(dot), $"{look}：圓點 {dot} 超出這一則");
            Assert.Equal((1, 0), (DotOf(window, "同事 A").Opacity, DotOf(window, "同事 B").Opacity));
            Assert.Equal(AreaOf(TitleOf(window, "同事 A")).X, AreaOf(TitleOf(window, "同事 B")).X);
        }

        Rect AreaOf(Visual visual) => new(visual.TranslatePoint(default, window)!.Value, visual.Bounds.Size);
    });

    // 勾選框在圖示左邊自己一格，和圖示的中間一樣高。每個系統的字高不一樣，所以換幾種高度試。
    // 圖示和勾選框各自對齊到整數像素，上下最多會差 1
    [Fact]
    public Task Checkbox_SitsLeftOfTheIcon() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var off = new List<string>();
        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            foreach (var title in Three)
            {
                var texts = Item(window, title).GetVisualDescendants().OfType<DockPanel>().First();
                var height = Math.Ceiling(texts.Bounds.Height);
                for (var taller = 0; taller < 4; taller++)
                {
                    texts.MinHeight = height + taller;
                    var (icon, box) = (CenterOf(window, TileOf(window, title)), CenterOf(window, SelectBox(window, title)));
                    var gap = icon.X - (TileOf(window, title).Bounds.Width / 2) - (box.X + (SelectBox(window, title).Bounds.Width / 2));
                    if (gap is < 10 or > 14 || Math.Abs(icon.Y - box.Y) > 1)
                        off.Add($"{look.Style}、{look.Mode}，「{title}」字高 {texts.MinHeight}：圖示在 {icon}，勾選框在 {box}");
                }

                texts.ClearValue(Layoutable.MinHeightProperty);
            }
        }

        Assert.True(off.Count == 0, string.Join('\n', off));
    });

    // 沒點準方框，點到旁邊的空白也勾得起來，不會打開那一則。再點一次取消，Shift 一樣是勾一整段
    [Fact]
    public Task Gutter_SelectsLikeTheCheckbox() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            await ApplyLookAsync(desk, new Appearance(style, ColorMode.Light, AccentColor.Teal));
            var row = Item(window, "同事 B").TranslatePoint(default, window)!.Value;
            var tile = TileOf(window, "同事 B").TranslatePoint(default, window)!.Value;

            // 那一格的左上角，和圖示左邊緊貼著的地方
            foreach (var at in new[] { row + new Point(2, 3), new Point(tile.X - 2, tile.Y + 2) })
            {
                ClickAt(window, at);
                Assert.Equal(["同事 B"], Selected(desk));
                Assert.False(ListOf(desk).IsReading, $"{style}：點 {at - row} 打開了那一則");
                Click(window, SelectBox(window, "同事 B"));
                Assert.Empty(Selected(desk));
            }
        }

        Click(window, SelectBox(window, "同事 A"));
        var last = Item(window, "同事 C").TranslatePoint(new Point(2, 3), window)!.Value;
        window.MouseMove(last, RawInputModifiers.Shift);
        window.MouseDown(last, MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(last, MouseButton.Left, RawInputModifiers.Shift);
        RunJobs(window);
        Assert.Equal(Three, Selected(desk));
    });

    // 有任何一則勾了，每一則都出現勾選框，圖示和時間還在
    [Fact]
    public Task Selecting_ShowsEveryCheckbox_AndKeepsTheIconAndTheTime() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        Click(window, SelectBox(window, "同事 B"));
        window.MouseMove(new Point(1, 1));
        RunJobs(window);

        Assert.All(Three, title => Assert.Equal((1, 1, true, 0), StateOf(window, title)));
    });

    [Fact]
    public Task OpenInBrowser_OpensThePage_AndMarksItRead() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        Click(window, FilterChip(window, ReadFilter.Unread));
        await HeadlessApp.Until(() => ListOf(desk).Filter == ReadFilter.Unread, "沒有換到未讀");

        // 連點兩下只開一次
        DoubleClick(window, ActionButton(window, "同事 A", "打開網頁"));

        await HeadlessApp.Until(() => IsRead(window, "同事 A"), "打開網頁沒有標成已讀");
        Assert.Equal(new Uri("https://demo.example.com/messages/1"), Assert.Single(_opened));
        Assert.False(ListOf(desk).IsReading);

        // 和按「標成已讀」一樣，先留在「未讀」的清單上
        Assert.Equal(Three, Titles(window));
    });

    // 打開網頁就算處理過了，提醒一起取消（12-10 的設計），那一則離開「稍後提醒」。連點兩下不能把下一則也打開
    [Fact]
    public Task OpenInBrowser_InSnoozed_LeavesTheList() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenSnoozedWithThreeAsync();
        var window = desk.Window;

        DoubleClick(window, ActionButton(window, "同事 A", "打開網頁"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 C"]), "打開網頁之後還在稍後提醒");
        Assert.Equal(new Uri("https://demo.example.com/messages/1"), Assert.Single(_opened));

        // 用鍵盤按的，焦點接到下一則
        TabTo(window, ActionButton(window, "同事 B", "打開網頁"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 C"]) && Focused(window) == Item(window, "同事 C"), "焦點沒有移到下一則");
    });

    // 網址不能安全打開的、在回收桶的，沒有「打開網頁」
    [Fact]
    public Task OpenInBrowser_OnlyWhenItCan() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        desk.Services.Notifications.Publish(Demo.Id, Demo.Name, new NotificationItem(
            "4", "同事 D", "網址是 http", _time.GetUtcNow(), new Uri("http://demo.example.com/messages/4"), new NotificationKind("則", "私訊"), IsCatchUp: false));
        await HeadlessApp.Until(() => Titles(window).Count == 4, "清單沒有四則");

        Assert.Equal(["打開網頁", "加星號", "標成已讀", "稍後提醒", "刪除"], RowButtons(window, "同事 A"));
        Assert.Equal("打開網頁", ToolTip.GetTip(ActionButton(window, "同事 A", "打開網頁")));
        Assert.Equal(["加星號", "標成已讀", "稍後提醒", "刪除"], RowButtons(window, "同事 D"));

        desk.Services.Notifications.MoveToTrash("demo", "1");
        Click(window, NavRow(window, "回收桶"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 A"]), "回收桶沒有那一則");
        Assert.Equal(["移回收件夾", "永久刪除"], RowButtons(window, "同事 A"));
    });

    // 使用者 2026-12-30 決定：回收桶每一則的兩顆按鈕只留圖示，名稱放在提示文字。閱讀畫面的也一樣
    [Fact]
    public Task Trash_ButtonsAreIcons_WithTheNameInTheTooltip() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;

        ExpectIcons(name => TrashButton(window, "同事 A", name));

        Click(window, Item(window, "同事 A"));
        await HeadlessApp.Until(() => ListOf(desk).Reading is { IsInTrash: true }, "沒有打開閱讀畫面");
        window.UpdateLayout();
        ExpectIcons(name => ReadingButton(window, name));

        static void ExpectIcons(Func<string, Button> find)
        {
            foreach (var (name, icon) in new[] { ("移回收件夾", "RestoreIcon"), ("永久刪除", "TrashIcon") })
            {
                var button = find(name);
                Assert.Equal(name, ToolTip.GetTip(button));
                Assert.Empty(Texts(button));
                Assert.Same(Application.Current!.FindResource(icon), Assert.Single(button.GetVisualDescendants().OfType<LineIcon>()).Data);
            }
        }
    });

    // 回收桶的按鈕平常就看得到，時間也一直在
    [Fact]
    public Task Trash_ShowsTheTimeAndTheButtons() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenTrashWithThreeAsync();
        var window = desk.Window;
        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            window.Width = window.MinWidth;
            foreach (var hovers in new[] { false, true })
            {
                if (hovers) Hover(window, Item(window, "同事 A"));
                else window.MouseMove(new Point(1, 1));
                RunJobs(window);
                Assert.Equal((1, hovers ? 1 : 0, true, 1), StateOf(window, "同事 A"));
                var time = Item(window, "同事 A").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("caption"));
                var right = time.TranslatePoint(new Point(time.Bounds.Width, 0), window)!.Value.X;
                var left = RowButtonControls(window, "同事 A")[0].TranslatePoint(default, window)!.Value.X;
                Assert.True(right <= left, $"{look}：時間的右邊 {right} 蓋到按鈕 {left}");
            }
        }
    });

    // 插件給的顏色不管多淺、多深，圖示都要看得清楚。沒有給、寫錯的用主題色
    [Theory]
    [InlineData("#FFFF00")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#1E325C")]
    [InlineData("")]
    [InlineData("purple")]
    public Task PluginColor_IsAlwaysReadable(string color) => HeadlessApp.RunAsync(async () =>
    {
        var plugins = new PluginFolder();
        plugins.Add("Colored", () => new FakePlugin { Info = Demo with { AccentColor = color } });
        await using var desk = Open(plugins, seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有那一則");

        foreach (var look in EveryLook())
        {
            await ApplyLookAsync(desk, look);
            var icon = ((ISolidColorBrush)IconOf(window, "同事 A").Stroke!).Color;
            List<Color> backgrounds = [Resource(window, "DeskKitBackgroundBrush"), Resource(window, "DeskKitCardBrush")];
            if (TileOf(window, "同事 A").Background is ISolidColorBrush tile) backgrounds.Add(tile.Color);
            Assert.Equal(look.Style == LookStyle.Cards ? 3 : 2, backgrounds.Count);
            Assert.All(backgrounds, b => Assert.True(Palette.Contrast(icon, b) >= 4.5, $"{look}：{icon} 在 {b} 上的對比只有 {Palette.Contrast(icon, b):0.0}"));
        }
    });

    // 搜尋框有放大鏡，「全部標成已讀」有圖示，字還是原本的
    [Fact]
    public Task Header_HasIcons() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;

        var search = SearchBox(window);
        var glass = Assert.Single(search.GetVisualDescendants().OfType<LineIcon>(), i => i.IsEffectivelyVisible);
        Assert.Same(Application.Current!.FindResource("SearchIcon"), glass.Data);
        Assert.True(glass.TranslatePoint(default, search)!.Value.X < 20, "放大鏡不在左邊");

        var markAll = ButtonWith(window, "全部標成已讀");
        Assert.Same(Application.Current!.FindResource("MarkAllIcon"), Assert.Single(markAll.GetVisualDescendants().OfType<LineIcon>()).Data);
        Assert.Contains("全部標成已讀", Texts(markAll));
    });

    // 圖示、勾選框的不透明度，時間看不看得到，按鈕的不透明度
    private static (double Icon, double Checkbox, bool Time, double Buttons) StateOf(MainWindow window, string title)
    {
        window.UpdateLayout();
        var item = Item(window, title);
        var time = item.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("caption"));
        var buttons = RowButtonControls(window, title).Select(b => b.Opacity).Distinct();
        var icon = item.GetVisualDescendants().OfType<Panel>().Single(p => p.Classes.Contains("badge"));
        return (icon.Opacity, SelectBox(window, title).Opacity, time.IsEffectivelyVisible, Assert.Single(buttons));
    }

    private static Border TileOf(MainWindow window, string title) =>
        Item(window, title).GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tile"));

    private static Border LineOf(Control row) => row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("line"));

    private static void Hover(Window window, Control control)
    {
        window.UpdateLayout();
        window.MouseMove(CenterOf(window, control));
        RunJobs(window);
    }

    private static void RunJobs(Window window)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    // 使用者 2026-12-30 回報：快速捲動時會卡。一列重建要 12 ms，所以捲出畫面的列要留給下一則用，換了 Avalonia 的版本也要是這樣
    [Fact]
    public Task Rows_AreReused_WhileScrolling() => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await HeadlessApp.Until(() => Titles(window).Count > 5, "清單沒有準備好");
        var viewer = ListViewer(window);
        var seen = new HashSet<Button>(Items(window));
        var shown = seen.Count;

        for (var i = 0; i < 40; i++)
        {
            viewer.Offset += new Vector(0, i < 25 ? 370 : -370);
            window.UpdateLayout();
            seen.UnionWith(Items(window));
        }

        Assert.True(seen.Count <= shown + 4, $"畫面上看得到 {shown} 列，捲動時建了 {seen.Count} 列");
    });

    // 一列拿去給別則用之後，不能還留著上一則的樣子：勾選的底色、滑鼠移過去的按鈕、星號、已讀
    [Theory]
    [InlineData(LookStyle.Cards)]
    [InlineData(LookStyle.Lines)]
    [InlineData(LookStyle.Compact)]
    public Task Rows_ShowOnlyTheirOwnState_AfterScrolling(LookStyle style) => HeadlessApp.RunAsync(async () =>
    {
        WriteInboxAndTrash(300, 0, body: "測試環境好了，可以看了");
        await using var desk = Open(seenWelcome: true);
        var window = desk.Window;
        await ApplyLookAsync(desk, new Appearance(style, ColorMode.Light, AccentColor.Teal));
        window.Classes.Add("motion");
        await HeadlessApp.Until(() => Titles(window).Count > 5, "清單沒有準備好");
        var center = desk.Services.Notifications;
        center.MarkAllRead([.. center.Inbox.Where((_, i) => i % 3 == 0)]);
        center.SetStarred([.. center.Inbox.Where((_, i) => i % 5 == 0)], true);
        var items = ListOf(desk).Groups.SelectMany(g => g.Items).ToList();
        for (var i = 0; i < items.Count; i += 4) ListOf(desk).Select(items[i], true, false);
        RunJobs(window);
        window.MouseMove(CenterOf(window, Items(window).ElementAt(3)));
        var (selected, viewer) = (Resource(window, "DeskKitAccentBackgroundBrush"), ListViewer(window));

        // 剛勾選的底色會漸變，先等一開始就在畫面上的那幾列變完。之後才是要看的：換給別則用的列，一出現就要是對的
        HeadlessApp.PlayAnimationsUntil(() => Items(window).All(HasItsOwnBackground));

        for (var step = 0; step < 30; step++)
        {
            viewer.Offset += new Vector(0, step < 20 ? 230 : -410);

            // 排好就看，不等動畫跑完：捲動時每一格都會畫出來
            window.UpdateLayout();
            foreach (var row in Items(window))
            {
                var item = (NotificationItemViewModel)row.DataContext!;
                var parts = row.GetVisualParent()!;
                Assert.Equal(item.Title, TextsWithClass(row, "title").Single());
                Assert.True(HasItsOwnBackground(row), $"第 {step} 次捲動，「{item.Title}」勾選是 {item.IsSelected}，底色是 {row.Background}");
                Assert.Equal(item.IsSelected, SelectBox(window, item.Title).IsChecked);
                Assert.Equal(item.IsRead ? 0 : 1, row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single().Opacity);
                Assert.Equal(item.IsStarred, IconOn(ActionButton(window, item.Title, item.StarText)).IsFilled);
                Assert.True(((InputElement)parts).IsPointerOver || ActionButton(window, item.Title, "刪除").Opacity == 0, $"滑鼠不在「{item.Title}」上，按鈕卻看得到");
            }
        }

        bool HasItsOwnBackground(Button row) => ((NotificationItemViewModel)row.DataContext!).IsSelected == ((row.Background as ISolidColorBrush)?.Color == selected);
    });

    // 選單開著時那一則不見了，那一列給別則用，不能還是選單開著的樣子
    [Fact]
    public Task Rows_ForgetTheOpenMenu_WhenTheItemIsGone() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithThreeAsync();
        var window = desk.Window;
        var menu = OpenRowSnoozeMenu(window, "同事 A");

        desk.Services.Notifications.MoveToTrash("demo", "1");
        await HeadlessApp.Until(() => Titles(window).Count == 2, "那一則沒有離開清單");
        menu.Hide();
        Publish(desk, Demo, "4", "同事 D", "新的訊息", TimeSpan.Zero);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");

        window.MouseMove(new Point(5, window.Bounds.Height - 5));
        RunJobs(window);
        Assert.All(Items(window), i => Assert.DoesNotContain("snoozing", ((Control)i.GetVisualParent()!).Classes));
        Assert.All(Titles(window), title => Assert.Equal(0, ActionButton(window, title, "刪除").Opacity));
    });
}
