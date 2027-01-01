using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;
using DeskNotifier.Core.Tests;

namespace DeskNotifier.App.Tests;

// 左側選單：插件分群組、換順序、收成只剩圖示、記住設定
public sealed partial class NotificationsViewTests
{
    private static readonly string[] Places = ["所有通知", "稍後提醒", "已加星號", "回收桶"];

    // 中間那一塊：插件和群組
    private static List<string> Middle(MainWindow window) => [.. NavTexts(window).Skip(Places.Length).SkipLast(2)];

    private static SideNav NavOf(MainWindow window) => window.GetVisualDescendants().OfType<SideNav>().Single();

    private static List<RadioButton> FlyoutRows(MainWindow window) =>
        [.. window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("flyout") && b.IsHitTestVisible).SelectMany(b => b.GetVisualDescendants().OfType<RadioButton>())];

    private static RadioButton FlyoutRow(MainWindow window, string text) => Assert.Single(FlyoutRows(window), r => ((SideNavItem)r.DataContext!).Text == text);

    private static async Task DragAsync(MainWindow window, Control row, Point to)
    {
        var from = CenterOf(window, row);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);

        // 按住 0.3 秒之後才是拖
        await Task.Delay(400, TestContext.Current.CancellationToken);
        window.MouseMove(new Point(from.X, (from.Y + to.Y) / 2));
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Button CollapseButton(MainWindow window) =>
        NavOf(window).GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) is "收合側邊選單" or "展開側邊選單");

    // 「示範插件」和「信箱」放在「工作」
    private static SideNavItem GroupBoth(MainWindow window)
    {
        var (demo, mail) = (NavItem(window, "示範插件"), NavItem(window, "信箱"));
        var group = window.ViewModel.Drop(new SideNavDrop(mail, demo, SideNavPlace.Into))!;
        window.ViewModel.Rename(new SideNavRename(group, "工作"));
        window.UpdateLayout();
        Assert.Equal(["工作", "示範插件", "信箱"], Middle(window));
        return group;
    }

    [Fact]
    public Task Nav_DragOntoAnotherPlugin_MakesAGroup_AndAsksForItsName() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        await using (var desk = Open(plugins, seenWelcome: true))
        {
            var window = desk.Window;
            await DragAsync(window, NavRow(window, "信箱"), CenterOf(window, NavRow(window, "示範插件")));

            Assert.Equal(["新群組", "示範插件", "信箱"], Middle(window));
            Assert.Equal("所有通知", window.ViewModel.SelectedNav?.Text);

            var name = Assert.IsType<TextBox>(Focused(window));
            Assert.Equal("新群組", name.SelectedText);
            window.KeyTextInput("工作");
            Press(window, PhysicalKey.Enter);
            Assert.Equal(["工作", "示範插件", "信箱"], Middle(window));

            // 拖到群組前面，離開群組
            var group = NavRow(window, "工作");
            await DragAsync(window, NavRow(window, "信箱"), group.TranslatePoint(new Point(60, 1), window)!.Value);
            Assert.Equal(["信箱", "工作", "示範插件"], Middle(window));
        }

        await using (var restarted = Open(plugins, seenWelcome: true))
        {
            Assert.Equal(["信箱", "工作", "示範插件"], Middle(restarted.Window));
        }
    });

    [Fact]
    public Task Nav_Group_ShowsAllItsNotifications() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        plugins.Add("Chat", () => new FakePlugin { Info = Mail with { Id = "chat", Name = "聊天" } });
        await using var desk = Open(plugins, seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Publish(desk, Mail with { Id = "chat", Name = "聊天" }, "3", "同事 C", "午餐吃什麼", TimeSpan.FromMinutes(1));
        await HeadlessApp.Until(() => Titles(window).Count == 3, "清單沒有三則");
        var group = window.ViewModel.Drop(new SideNavDrop(NavItem(window, "信箱"), NavItem(window, "示範插件"), SideNavPlace.Into))!;
        window.ViewModel.Rename(new SideNavRename(group, "工作"));

        Click(window, NavRow(window, "工作"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "群組裡不是兩個插件的通知");
        Assert.Contains("工作", TextsWithClass(window, "heading"));
        Assert.Contains("未讀 2", Texts(window));
        Assert.True(ListOf(desk).ShowsFilters);
        Assert.False(ListOf(desk).HasWebsite);

        // 放進另一個插件，清單跟著多一則，搜尋還在
        SearchBox(window).Text = "同事";
        window.ViewModel.AddToGroup(NavItem(window, "聊天"), group);
        await HeadlessApp.Until(() => Titles(window).Count == 3, "放進群組的插件，通知沒有出現");
        Assert.Equal("同事", SearchBox(window).Text);

        // 展開時不顯示合計，底下各列已經有了
        Assert.DoesNotContain("3", Texts(NavRow(window, "工作")));
        NavRow(window, "工作").Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.ArrowLeft);
        Assert.Equal(["工作"], Middle(window));
        Assert.Contains("3", Texts(NavRow(window, "工作")));

        // 解散之後群組不在了，回到所有通知
        window.ViewModel.Dissolve(group);
        window.UpdateLayout();
        Assert.Equal(["示範插件", "信箱", "聊天"], Middle(window));
        Assert.Equal(ListPlace.All, ListOf(desk).Place);
        Assert.True(NavRow(window, "所有通知").IsChecked);
    });

    [Fact]
    public Task Nav_MovingTheSelectedPlugin_KeepsWhatIsShown() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        Click(window, NavRow(window, "信箱"));
        await HeadlessApp.Until(() => Titles(window).Count == 1, "清單沒有一則");
        Click(window, Item(window, "同事 B"));
        Assert.True(ListOf(desk).IsReading);

        GroupBoth(window);
        Assert.True(NavRow(window, "信箱").IsChecked);
        window.ViewModel.TakeOutOfGroup(NavItem(window, "信箱"));
        window.UpdateLayout();
        Assert.Equal(["工作", "示範插件", "信箱"], Middle(window));
        Assert.Null(window.ViewModel.GroupOf(NavItem(window, "信箱")));

        Assert.Equal(ListPlace.Plugin("mail", "信箱"), ListOf(desk).Place);
        Assert.True(ListOf(desk).IsReading);
        Assert.True(NavRow(window, "信箱").IsChecked);

        // 群組最後一個插件移走，群組就消失
        window.ViewModel.TakeOutOfGroup(NavItem(window, "示範插件"));
        window.UpdateLayout();
        Assert.Equal(["示範插件", "信箱"], Middle(window));
        Assert.Empty(desk.Services.Settings.Current.NavGroups);
    });

    [Fact]
    public Task Nav_CollapsedToIcons_IsRemembered_AndGroupsOpenAWindow() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        await using (var desk = Open(plugins, seenWelcome: true))
        {
            var window = desk.Window;
            var before = window.FindControl<Control>("ContentArea")!.Bounds.Width;
            GroupBoth(window);
            Click(window, CollapseButton(window));

            Assert.Equal(["工作"], Middle(window));
            Assert.Equal(SideNav.CollapsedWidth, NavOf(window).Bounds.Width);
            Assert.Equal(before + SideNav.DefaultPaneWidth - SideNav.CollapsedWidth, window.FindControl<Control>("ContentArea")!.Bounds.Width);
        }

        await using (var restarted = Open(plugins, seenWelcome: true))
        {
            var window = restarted.Window;
            Publish(restarted, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
            window.UpdateLayout();
            Assert.Equal(SideNav.CollapsedWidth, NavOf(window).Bounds.Width);

            Click(window, NavRow(window, "工作"));
            Assert.Equal(["工作", "示範插件", "信箱"], FlyoutRows(window).Select(r => ((SideNavItem)r.DataContext!).Text));
            Assert.Equal(ListPlace.All, ListOf(restarted).Place);

            Click(window, FlyoutRow(window, "信箱"));
            await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B"]), "在小視窗選了信箱，清單沒有換過去");
            Assert.Empty(FlyoutRows(window));
            Assert.Equal(ListPlace.Plugin("mail", "信箱"), ListOf(restarted).Place);
            Assert.True(NavRow(window, "工作").IsChecked);

            // 群組自己有沒有展開和收合選單無關
            Click(window, CollapseButton(window));
            Assert.Equal(["工作", "示範插件", "信箱"], Middle(window));
            Assert.False(restarted.Services.Settings.Current.IsSideNavCollapsed);
        }
    });

    [Fact]
    public Task Nav_WidthIsRemembered_AndGivesWayWhenTheWindowIsNarrow() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        await using (var desk = Open(plugins, seenWelcome: true))
        {
            var window = desk.Window;
            window.Width = 1100;
            await HeadlessApp.Until(() => window.ClientSize.Width == 1100, "視窗沒有變寬");
            window.UpdateLayout();
            var right = NavOf(window).TranslatePoint(new Point(NavOf(window).Bounds.Width - 2, 200), window)!.Value;
            window.MouseMove(right);
            window.MouseDown(right, MouseButton.Left);
            window.MouseMove(right + new Point(96, 0));
            window.MouseUp(right + new Point(96, 0), MouseButton.Left);
            window.UpdateLayout();
            Assert.Equal(320, NavOf(window).Bounds.Width);
        }

        await using (var restarted = Open(plugins, seenWelcome: true))
        {
            var window = restarted.Window;
            window.Width = 1100;
            await HeadlessApp.Until(() => window.ClientSize.Width == 1100, "視窗沒有變寬");
            window.UpdateLayout();
            Assert.Equal(320, NavOf(window).Bounds.Width);

            window.Width = window.MinWidth;
            await HeadlessApp.Until(() =>
            {
                window.UpdateLayout();
                return NavOf(window).Bounds.Width == 224;
            }, "視窗縮到最小，左側選單沒有讓出位置");
            Assert.Equal(512, window.FindControl<Control>("ContentArea")!.Bounds.Width);
            Assert.Equal(320, restarted.Services.Settings.Current.SideNavWidth);
        }
    });

    [Fact]
    public Task Nav_ChangesThatCannotBeSaved_StillShow_AndAreSavedNextTime() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;

        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            GroupBoth(window);
            Click(window, CollapseButton(window));
            Assert.Equal(SideNav.CollapsedWidth, NavOf(window).Bounds.Width);
            Click(window, CollapseButton(window));
        }

        Assert.Empty(desk.Services.Settings.Current.NavGroups);
        window.ViewModel.Shift(NavItem(window, "信箱"), -1);
        window.UpdateLayout();
        Assert.Equal(["工作", "信箱", "示範插件"], Middle(window));
        Assert.Equal(["mail", "demo"], Assert.Single(desk.Services.Settings.Current.NavGroups).Connections);
    });

    // 例如匯入設定
    [Fact]
    public Task Nav_FollowsSettingsChangedElsewhere() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;

        desk.Services.Settings.Update(s => s with { NavGroups = [new NavGroup("group:1", "工作", ["mail"])], NavOrder = ["group:1", "demo"] });

        await HeadlessApp.Until(() => Middle(window).SequenceEqual(["工作", "信箱", "示範插件"]), "設定改了，選單沒有跟著變");
    });
}
