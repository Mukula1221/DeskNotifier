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

    private static void Drag(MainWindow window, Control row, Point to)
    {
        var from = CenterOf(window, row);
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);

        window.MouseMove(new Point(from.X, (from.Y + to.Y) / 2), RawInputModifiers.LeftMouseButton);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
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
        var group = window.ViewModel.NewGroup([demo, mail])!;
        window.ViewModel.Rename(new SideNavRename(group, "工作"));
        window.UpdateLayout();
        Assert.Equal(["工作", "示範插件", "信箱"], Middle(window));
        return group;
    }

    [Fact]
    public Task Nav_PickTwoPlugins_MakeAGroup_ThenDragOneOut() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        await using (var desk = Open(plugins, seenWelcome: true))
        {
            var window = desk.Window;
            // 疊在一起只會換順序，不會變成群組
            Drag(window, NavRow(window, "信箱"), CenterOf(window, NavRow(window, "示範插件")));
            Assert.Equal(["信箱", "示範插件"], Middle(window));
            Drag(window, NavRow(window, "信箱"), CenterOf(window, NavRow(window, "示範插件")));
            Assert.Equal(["示範插件", "信箱"], Middle(window));

            PickNav(window, "示範插件", "信箱");
            ChooseNav(window, "信箱", "組成群組");
            window.UpdateLayout();
            Assert.Empty(NavOf(window).PickedItems);

            Assert.Equal(["新群組", "示範插件", "信箱"], Middle(window));
            Assert.Equal("所有通知", window.ViewModel.SelectedNav?.Text);

            var name = Assert.IsType<TextBox>(Focused(window));
            Assert.Equal("新群組", name.SelectedText);
            window.KeyTextInput("工作");
            Press(window, PhysicalKey.Enter);
            Assert.Equal(["工作", "示範插件", "信箱"], Middle(window));

            // 拖到群組前面，離開群組
            Drag(window, NavRow(window, "信箱"), CenterOf(window, NavRow(window, "工作")) - new Point(0, 12));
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
        var group = window.ViewModel.NewGroup([NavItem(window, "示範插件"), NavItem(window, "信箱")])!;
        window.ViewModel.Rename(new SideNavRename(group, "工作"));

        Click(window, NavRow(window, "工作"));
        await HeadlessApp.Until(() => Titles(window).SequenceEqual(["同事 B", "同事 A"]), "群組裡不是兩個插件的通知");
        Assert.Contains("工作", TextsWithClass(window, "heading"));
        Assert.Contains("未讀 2", Texts(window));
        Assert.True(ListOf(desk).ShowsFilters);
        Assert.False(ListOf(desk).HasWebsite);

        // 放進另一個插件，清單跟著多一則，搜尋還在
        SearchBox(window).Text = "同事";
        window.ViewModel.AddToGroup([NavItem(window, "聊天")], group);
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

    [Fact]
    public Task Nav_Menu_OfAPlugin() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        await EnableDemoAsync(desk.Services);
        var window = desk.Window;
        Publish(desk, Demo, "1", "同事 A", "測試環境好了，可以看了", TimeSpan.FromMinutes(3));
        Publish(desk, Mail, "2", "同事 B", "明天會議改到下午三點", TimeSpan.FromMinutes(2));
        await HeadlessApp.Until(() => NavItem(window, "示範插件").Count == 1, "示範插件沒有未讀");

        Assert.Equal(["重新整理", "打開網頁", "全部標成已讀", "不跳通知", "—", "移到群組", "上移", "下移", "—", "插件設定"], NavMenuOf(window, "示範插件"));
        Assert.Equal(["重新整理", "全部標成已讀", "不跳通知", "—", "移到群組", "上移", "下移", "—", "插件設定"], NavMenuOf(window, "信箱"));
        Assert.Null(OpenNavMenu(window, "所有通知"));

        // 選了那一項的選單才打開，選單不會改選到的地方
        Assert.False(NavMenuItem(window, "示範插件", "上移").IsEnabled);
        Press(window, PhysicalKey.Escape);
        ChooseNav(window, "示範插件", "下移");
        Assert.Equal(["信箱", "示範插件"], Middle(window));
        Assert.Equal(ListPlace.All, ListOf(desk).Place);

        ChooseNav(window, "示範插件", "打開網頁");
        Assert.Equal(new Uri("https://demo.example.com"), Assert.Single(_opened));

        ChooseNav(window, "示範插件", "全部標成已讀");
        await HeadlessApp.Until(() => NavItem(window, "示範插件").Count == 0, "沒有標成已讀");
        Assert.False(IsRead(window, "同事 B"));
        Assert.False(NavMenuItem(window, "示範插件", "全部標成已讀").IsEnabled);
        Press(window, PhysicalKey.Escape);

        ChooseNav(window, "信箱", "不跳通知");
        await HeadlessApp.Until(() => desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "mail").MutesToasts, "沒有改成不跳通知");
        Assert.Contains("恢復跳通知", NavMenuOf(window, "信箱"));

        ChooseNav(window, "信箱", "插件設定");
        Assert.True(window.ViewModel.ShowsPlugins);
        Assert.Equal("信箱", window.ViewModel.Plugins.Selected?.Name);
    });

    [Fact]
    public Task Nav_Menu_MakesAndEditsGroups() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;

        Click(window, GroupChoice(window, "信箱", "新群組…"));
        Assert.Equal(["示範插件", "新群組", "信箱"], Middle(window));
        Assert.IsType<TextBox>(Focused(window));
        window.KeyTextInput("工作_1");
        Press(window, PhysicalKey.Enter);
        Assert.Equal(["示範插件", "工作_1", "信箱"], Middle(window));

        Click(window, GroupChoice(window, "示範插件", "工作_1"));
        Assert.Equal(["工作_1", "信箱", "示範插件"], Middle(window));
        Assert.Equal(["重新整理", "全部標成已讀", "不跳通知", "—", "移到群組", "移出群組", "上移", "下移", "—", "插件設定"], NavMenuOf(window, "信箱"));

        Assert.Equal(["重新整理", "全部標成已讀", "—", "收合", "改名", "上移", "下移", "—", "解散群組"], NavMenuOf(window, "工作_1"));
        ChooseNav(window, "工作_1", "改名");
        Assert.Equal("工作_1", Assert.IsType<TextBox>(Focused(window)).SelectedText);
        window.KeyTextInput("專案");
        Press(window, PhysicalKey.Enter);

        ChooseNav(window, "專案", "收合");
        Assert.Equal(["專案"], Middle(window));
        ChooseNav(window, "專案", "展開");
        ChooseNav(window, "信箱", "移出群組");
        Assert.Equal(["專案", "示範插件", "信箱"], Middle(window));
        ChooseNav(window, "專案", "解散群組");
        Assert.Equal(["示範插件", "信箱"], Middle(window));
    });

    // 收成只剩圖示時，群組裡的插件在小視窗裡按右鍵
    [Fact]
    public Task Nav_Menu_WorksInTheGroupWindow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        GroupBoth(window);
        Click(window, CollapseButton(window));

        Assert.Equal(["重新整理", "全部標成已讀", "—", "改名", "上移", "下移", "—", "解散群組"], NavMenuOf(window, "工作"));
        ChooseNav(window, "工作", "改名");
        Assert.Equal("工作", Assert.IsType<TextBox>(Focused(window)).SelectedText);
        window.KeyTextInput("專案");
        Press(window, PhysicalKey.Enter);
        Assert.Equal("專案", NavItem(window, "專案").Text);
        Assert.Equal(["專案", "示範插件", "信箱"], FlyoutRows(window).Select(r => ((SideNavItem)r.DataContext!).Text));

        ChooseIn(window, FlyoutRow(window, "信箱"), "上移");
        Assert.Equal(["專案", "信箱", "示範插件"], FlyoutRows(window).Select(r => ((SideNavItem)r.DataContext!).Text));
        ChooseIn(window, FlyoutRow(window, "信箱"), "移出群組");
        Assert.Equal(["專案", "信箱"], Middle(window));
        Assert.Equal(["專案", "示範插件"], FlyoutRows(window).Select(r => ((SideNavItem)r.DataContext!).Text));

        // 最後一個也移出去，小視窗和群組都不見了
        ChooseIn(window, FlyoutRow(window, "示範插件"), "移出群組");
        Assert.Empty(FlyoutRows(window));
        Assert.Equal(["示範插件", "信箱"], Middle(window));
    });

    [Fact]
    public Task Nav_Menu_OpensWithTheKeyboard() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = Open(TwoPlugins(), seenWelcome: true);
        var window = desk.Window;
        NavRow(window, "示範插件").Focus(NavigationMethod.Tab);

        Press(window, PhysicalKey.ContextMenu);
        Assert.NotNull(OpenedMenu(window));
        Press(window, PhysicalKey.Escape);
        Assert.Same(NavRow(window, "示範插件"), Focused(window));
    });

    [Fact]
    public Task Nav_PickedPlugins_HaveTheirOwnMenu() => HeadlessApp.RunAsync(async () =>
    {
        var plugins = TwoPlugins();
        plugins.Add("Chat", () => new FakePlugin { Info = Mail with { Id = "chat", Name = "聊天" } });
        await using var desk = Open(plugins, seenWelcome: true);
        var window = desk.Window;
        PickNav(window, "示範插件", "信箱");
        Assert.Equal(["組成群組"], NavMenuOf(window, "信箱"));

        // 名稱清空，再點畫面上空白的地方：用預設的名稱
        ChooseNav(window, "信箱", "組成群組");
        window.UpdateLayout();
        Assert.IsType<TextBox>(Focused(window)).Text = "";
        var content = window.FindControl<Control>("ContentArea")!;
        ClickAt(window, content.TranslatePoint(new Point(8, content.Bounds.Height - 8), window)!.Value);
        window.UpdateLayout();
        Assert.Empty(NavOf(window).GetVisualDescendants().OfType<TextBox>());
        Assert.Equal(["新群組", "示範插件", "信箱"], Middle(window).Take(3));

        // 一個在群組裡、一個不在，兩個都放進那個群組
        PickNav(window, "信箱", "聊天");
        Assert.Equal(["組成群組", "移到群組"], NavMenuOf(window, "聊天"));
        Click(window, GroupChoice(window, "聊天", "新群組"));
        RunJobs(window);
        Assert.Equal(["新群組", "示範插件", "信箱", "聊天"], Middle(window));
        Assert.Empty(NavOf(window).PickedItems);

        // 已經全部在那個群組裡的，不用再移
        PickNav(window, "信箱", "聊天");
        Assert.Equal(["組成群組"], NavMenuOf(window, "聊天"));
    });

    // 按住 Ctrl 一個一個選
    private static void PickNav(MainWindow window, params string[] rows)
    {
        foreach (var row in rows)
        {
            var at = CenterOf(window, NavRow(window, row));
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.Control);
        }

        Assert.Equal(rows, NavOf(window).PickedItems.Select(i => i.Text));
    }

    private static List<MenuItem>? OpenMenu(MainWindow window, Control row)
    {
        RightClick(window, CenterOf(window, row));
        return OpenedMenu(window)?.Items.OfType<MenuItem>().ToList();
    }

    private static List<MenuItem>? OpenNavMenu(MainWindow window, string row) => OpenMenu(window, NavRow(window, row));

    private static List<string?> NavMenuOf(MainWindow window, string row)
    {
        OpenNavMenu(window, row);
        List<string?> texts = [.. OpenedMenu(window)!.Items.Select(i => i is Separator ? "—" : ((MenuItem)i!).Header as string)];
        Press(window, PhysicalKey.Escape);
        Assert.Null(OpenedMenu(window));
        return texts;
    }

    private static MenuItem NavMenuItem(MainWindow window, string row, string text) => OpenNavMenu(window, row)!.Single(i => i.Header as string == text);

    private static void ChooseNav(MainWindow window, string row, string text) => ChooseIn(window, NavRow(window, row), text);

    private static void ChooseIn(MainWindow window, Control row, string text)
    {
        Click(window, OpenMenu(window, row)!.Single(i => i.Header as string == text));
        RunJobs(window);
    }

    // 「移到群組」的下一層
    private static MenuItem GroupChoice(MainWindow window, string row, string text)
    {
        var groups = NavMenuItem(window, row, "移到群組");
        groups.IsSubMenuOpen = true;
        RunJobs(window);
        return groups.Items.OfType<MenuItem>().Single(i => (i.Header as string ?? (i.Header as TextBlock)?.Text) == text);
    }

    [Fact]
    public Task Window_SizeAndPlace_AreRemembered() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = Open(seenWelcome: true))
        {
            var window = desk.Window;
            Assert.Equal(new Size(1100, 720), window.ClientSize);
            window.Width = 900;
            window.Height = 600;
            window.Position = new PixelPoint(120, 80);
            await HeadlessApp.Until(() => window.ClientSize == new Size(900, 600), "視窗沒有變小");

            // 收起來就存，不用等程式結束
            window.Hide();
            var saved = desk.Services.Settings.Current;
            Assert.Equal((900, 600, 120, 80, false), (saved.WindowWidth, saved.WindowHeight, saved.WindowX, saved.WindowY, saved.IsWindowMaximized));
        }

        await using (var restarted = Open(seenWelcome: true))
        {
            var window = restarted.Window;
            await HeadlessApp.Until(() => window.ClientSize == new Size(900, 600), "重開之後大小不一樣");
            Assert.Equal(new PixelPoint(120, 80), window.Position);

            // 最大化之後，記住的還是原本的大小。測試的視窗不會自己變大，所以自己改
            window.WindowState = WindowState.Maximized;
            window.Width = 1600;
            await HeadlessApp.Until(() => window.ClientSize.Width == 1600, "視窗沒有變大");
        }

        await using (var maximized = Open(seenWelcome: true))
        {
            var window = maximized.Window;
            Assert.Equal(WindowState.Maximized, window.WindowState);
            var saved = maximized.Services.Settings.Current;
            Assert.Equal((900, 600, 120, 80, true), (saved.WindowWidth, saved.WindowHeight, saved.WindowX, saved.WindowY, saved.IsWindowMaximized));
        }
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
