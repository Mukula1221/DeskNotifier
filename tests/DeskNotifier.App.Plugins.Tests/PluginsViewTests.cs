using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.Core.SignIn;
using DeskKit.Forms;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;
using PathShape = Avalonia.Controls.Shapes.Path;
using PluginFolder = DeskNotifier.Core.Tests.PluginFolder;

namespace DeskNotifier.App.Tests;

public sealed partial class PluginsViewTests : IDisposable
{
    private const string SavedPassword = "已儲存，要換才需要輸入";
    private const string AskToDiscard = "設定還沒儲存，要放棄修改嗎？";
    private const string InstallText = "從檔案安裝…";
    private const string NotAPlugin = "這不是 Desk Notifier 的插件檔";
    private static string Warning => "這個插件沒有簽章，沒辦法確認是誰做的。它會在沙箱裡執行，但還是拿得到你在這個插件填的帳號密碼。只安裝你信得過的人給的檔案。";

    // 測試用的假密碼，不是任何真的帳號
    private const string FakePassword = "not-a-real-password";

    // 示範插件的密碼在密碼庫裡的名稱開頭。密碼庫裡還有通知清單的金鑰，不能只看是不是空的
    private const string DemoSecrets = "connection/demo/";

    private static readonly PluginInfo Mail = new(
        "mail", "信箱", "測試用的信箱插件", new Version(1, 0), new Version(0, 1), "M3 6h18v12H3z M3 6l9 7l9-7", "#185FA5");

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-plugins-");

    // 12/3 星期四上午十點，時區是 UTC
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeToastService _toasts = new();
    private readonly TestSecretStore _secrets = new();
    private readonly FakeReleases _releases = new();
    private Action<Uri> _openBrowser = _ => { };
    private Func<SignInService, BrowserSignIn>? _signIn;

    // 有的話是安裝版，畫面會有主程式更新的按鈕
    private FakeHostInstaller? _host;

    // 打開「插件」畫面就會檢查更新。先放一份空的插件索引，沒在測更新的測試才不會多出「檢查更新失敗」
    public PluginsViewTests() => _releases.Publish(1, Array.Empty<System.Text.Json.Nodes.JsonObject>());

    private string Data => Path.Combine(_root.FullName, "data");

    public void Dispose() => FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));

    [Fact]
    public Task SelectingAPlugin_ShowsItsForm() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(DemoAndMail());
        var page = ShowPage(desk.Window);

        // 一打開就是第一個插件。哪一個排第一看語系，所以接著用名稱點
        Assert.Equal(["信箱", "示範插件"], PluginNames(page).Order(StringComparer.Ordinal));
        Assert.True(PluginButtons(page).First().IsChecked);
        Assert.Contains(PluginNames(page)[0], Headings(page));

        Click(desk.Window, PluginButton(page, "示範插件"));

        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Contains("示範插件", Headings(page));
        Assert.Contains("送假的通知，用來試用 Desk Notifier。不會連到任何主機。", Texts(page));
        Assert.Equal("https://demo.example.com", Input<TextBox>(page, "Server 網址（必填）").Text);
        Assert.False(HasInput(page, "信箱網址（必填）"));

        Click(desk.Window, PluginButton(page, "信箱"));

        Assert.True(PluginButton(page, "信箱").IsChecked);
        Assert.False(PluginButton(page, "示範插件").IsChecked);
        Assert.Contains("信箱", Headings(page));
        Assert.Contains("測試用的信箱插件", Texts(page));
        Assert.True(HasInput(page, "信箱網址（必填）"));
        Assert.False(HasInput(page, "Server 網址（必填）"));
    });

    [Fact]
    public Task NoPlugins_SaysSo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var page = ShowPage(desk.Window);

        Assert.Contains("還沒有插件", Texts(page));
        Assert.Empty(PluginNames(page));
        Assert.False(HasButton(page, "儲存"));
    });

    [Fact]
    public Task Save_ShowsProblemsNextToTheField() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        var server = Input<TextBox>(page, "Server 網址（必填）");

        Replace(window, server, "");
        Click(window, ButtonWith(page, "儲存"));

        // 網址、帳號、密碼都沒填，問題在各自的欄位下面
        await HeadlessApp.Until(() => Problems(page).Count == 3, "沒有三個「還沒填」");
        var problems = Problems(page);
        ExpectBetween(problems[0], server, Input<ComboBox>(page, "登入方式（必填）"));
        ExpectBetween(problems[1], Input<TextBox>(page, "帳號（必填）"), Input<TextBox>(page, "密碼（必填）"));
        ExpectBetween(problems[2], Input<TextBox>(page, "密碼（必填）"), Input<ToggleSwitch>(page, "私訊"));
        Assert.Empty(desk.Services.Settings.Current.Connections);
        Assert.DoesNotContain(Texts(page), t => t.StartsWith("已儲存", StringComparison.Ordinal) && t != SavedPassword);

        void ExpectBetween(Rect problem, Control above, Control below)
        {
            Assert.True(problem.Top >= Area(above, page).Bottom, "問題不在欄位下面");
            Assert.True(problem.Bottom <= Area(below, page).Top, "問題不在下一個欄位上面");
        }
    });

    [Fact]
    public Task Save_ThenEnable_StartsThePlugin() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        Click(window, ButtonWith(page, "儲存"));

        await HeadlessApp.Until(() => Texts(page).Contains("已儲存，還沒啟用"), "按了儲存沒有說存好了");
        var demo = DemoOf(desk);
        Assert.Equal("tester", demo.Values["account"]);
        Assert.True(demo.HasSecret("password", demo.Values));
        Assert.Equal(SavedPassword, Input<TextBox>(page, "密碼（必填）").PlaceholderText);
        Assert.False(HasButton(page, "儲存"));
        Assert.Equal("已停用", StatusOf(page, "示範插件"));

        ClickMenuItem(window, page, "啟用");

        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "正常" && DetailTexts(page).Contains("正常"), "啟用之後狀態沒有變成「正常」");
        Assert.Equal(PluginCondition.Ok, demo.State.Condition);

        ClickMenuItem(window, page, "停用");

        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "已停用" && HasMenuItem(window, page, "啟用"), "停用之後狀態沒有變成「已停用」");
        Assert.Equal(PluginCondition.Disabled, demo.State.Condition);
    });

    [Fact]
    public Task Test_ShowsTheReasonInPlainWords() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);

        Input<ComboBox>(page, "模擬狀況（必填）").SelectedIndex = 4;
        Assert.Equal("sign-in", desk.Window.ViewModel.Plugins.Detail!.Form.Values["scenario"]);
        Click(window, ButtonWith(page, "測試連線"));

        await HeadlessApp.Until(() => ProblemTexts(page).Contains("帳號或密碼錯誤"), "測試連線失敗，沒有用白話說原因");

        // 改了設定，剛才的結果就不算數了
        Input<ComboBox>(page, "模擬狀況（必填）").SelectedIndex = 0;
        window.UpdateLayout();
        Assert.DoesNotContain("帳號或密碼錯誤", Texts(page));

        Click(window, ButtonWith(page, "測試連線"));

        await HeadlessApp.Until(() => Texts(page).Contains("連線成功"), "測試連線成功，沒有說成功");
        Assert.Empty(ProblemTexts(page));

        // 測試連線不會存任何東西
        Assert.Empty(desk.Services.Settings.Current.Connections);
        Assert.False(DemoOf(desk).HasSecret("password", desk.Window.ViewModel.Plugins.Detail!.Form.Values));
    });

    [Fact]
    public Task Test_IsCancelled_ByLeavingThePage_OrDiscarding_OrChoosingAnotherPlugin() => HeadlessApp.RunAsync(async () =>
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mail = new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
            Test = (_, token) =>
            {
                started.TrySetResult(token);
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
        };
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        folder.Add("Other", () => new FakePlugin { Info = Mail with { Id = "other", Name = "Other" } });
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "信箱"));

        Click(window, ButtonWith(page, "測試連線"));
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Contains("測試中…", Texts(page));
        Assert.True(ShowsProgress());

        Click(window, NavRow(window, "所有通知"));

        await HeadlessApp.Until(() => token.IsCancellationRequested, "離開插件畫面，測試連線沒有取消");
        ShowPage(window);
        Assert.DoesNotContain("測試中…", Texts(page));
        Assert.False(ShowsProgress());

        // 關掉視窗也是離開
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(window, ButtonWith(page, "測試連線"));
        token = await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        window.Hide();

        await HeadlessApp.Until(() => token.IsCancellationRequested, "關掉視窗，測試連線沒有取消");
        window.Show();
        Assert.DoesNotContain("測試中…", Texts(page));

        // 放棄修改之後，測試的結果講的是已經不要的設定
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Replace(window, Input<TextBox>(page, "信箱網址（必填）"), "https://other.example.com");
        Click(window, ButtonWith(page, "測試連線"));
        token = await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Click(window, ButtonWith(page, "放棄修改"));

        await HeadlessApp.Until(() => token.IsCancellationRequested, "放棄修改，測試連線沒有取消");
        Assert.DoesNotContain("測試中…", Texts(page));
        Assert.True(ButtonWith(page, "測試連線").IsEffectivelyEnabled);

        // 換到別的插件
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(window, ButtonWith(page, "測試連線"));
        token = await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Click(window, PluginButton(page, "Other"));

        await HeadlessApp.Until(() => token.IsCancellationRequested, "換到別的插件，測試連線沒有取消");

        bool ShowsProgress() => page.GetVisualDescendants().OfType<ProgressBar>().Any(p => p.IsEffectivelyVisible);
    });

    // 點了「信箱 需要重新登入」這類通知
    [Fact]
    public Task StatusRequest_ShowsThatPlugin_AndAsksBeforeDiscarding() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(DemoAndMail(), seenWelcome: true);
        var window = desk.Window;
        Assert.True(window.ViewModel.ShowsNotifications);

        window.ViewModel.ShowConnection("mail");
        window.UpdateLayout();

        var page = window.GetVisualDescendants().OfType<PluginsView>().Single();
        Assert.True(page.IsEffectivelyVisible);
        Assert.Equal("插件", window.ViewModel.SelectedNav?.Text);
        Assert.True(NavRow(window, "插件").IsChecked);
        Assert.True(PluginButton(page, "信箱").IsChecked);
        Assert.True(HasInput(page, "信箱網址（必填）"));

        // 正在改信箱的時候，點了示範插件的通知
        Type(window, Input<TextBox>(page, "信箱網址（必填）"), "https://mail.example.com");
        window.ViewModel.ShowConnection("demo");
        window.UpdateLayout();

        Assert.Contains(AskToDiscard, Texts(page));
        Assert.True(PluginButton(page, "信箱").IsChecked);
        Assert.Equal("https://mail.example.com", Input<TextBox>(page, "信箱網址（必填）").Text);

        Click(window, ButtonWith(Prompt(page), "放棄修改"));

        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.True(HasInput(page, "Server 網址（必填）"));

        // 不認得的連線就停在插件畫面，不換插件
        window.ViewModel.ShowConnection("gone");
        Assert.True(PluginButton(page, "示範插件").IsChecked);
    });

    [Fact]
    public Task UnsavedChanges_AskBeforeLeaving() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(DemoAndMail());
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "示範插件"));
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        var typed = window.ViewModel.Plugins.Detail!.Form;

        Click(window, PluginButton(page, "信箱"));

        Assert.Contains(AskToDiscard, Texts(page));
        ExpectStillOnTheDemo();

        Click(window, ButtonWith(Prompt(page), "繼續編輯"));

        // 問題收起來了，焦點回到選到的插件
        Assert.DoesNotContain(AskToDiscard, Texts(page));
        ExpectStillOnTheDemo();
        Assert.Same(PluginButton(page, "示範插件"), Focused(window));

        Click(window, PluginButton(page, "信箱"));
        Click(window, ButtonWith(Prompt(page), "放棄修改"));

        Assert.DoesNotContain(AskToDiscard, Texts(page));
        Assert.Same(PluginButton(page, "信箱"), Focused(window));
        Assert.True(PluginButton(page, "信箱").IsChecked);
        Assert.False(PluginButton(page, "示範插件").IsChecked);
        Assert.True(HasInput(page, "信箱網址（必填）"));
        Assert.Empty(typed.TypedSecrets);

        // 信箱沒有改過，直接換回去，剛才填的已經放棄了
        Click(window, PluginButton(page, "示範插件"));
        Assert.DoesNotContain(AskToDiscard, Texts(page));
        Assert.True(string.IsNullOrEmpty(Input<TextBox>(page, "帳號（必填）").Text));
        Assert.Empty(desk.Services.Settings.Current.Connections);

        void ExpectStillOnTheDemo()
        {
            Assert.True(PluginButton(page, "示範插件").IsChecked);
            Assert.False(PluginButton(page, "信箱").IsChecked);
            Assert.Equal("tester", Input<TextBox>(page, "帳號（必填）").Text);
            Assert.Equal(FakePassword, typed.TypedSecrets["password"]);
        }
    });

    [Fact]
    public Task Status_IsReadOut() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);
        Assert.Equal("已停用", StatusOf(page, "示範插件"));
        Assert.Contains("已停用", DetailTexts(page));

        await SaveDemoAsync(desk.Services, "sign-in");
        await desk.Services.Plugins.SetEnabledAsync("demo", true);

        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "需要重新登入：帳號或密碼錯誤", "左欄沒有說「需要重新登入」和原因");
        await HeadlessApp.Until(() => DetailTexts(page) is var texts && texts.Contains("需要重新登入") && texts.Contains("帳號或密碼錯誤"), "右欄沒有說為什麼要重新登入");
    });

    [Fact]
    public Task StoppedPlugin_CanBeRestarted() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services => SaveDemoAsync(services, "crash"));
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.False(CanUseMenuItem(window, page, "重新啟動"));

        await desk.Services.Plugins.SetEnabledAsync("demo", true);

        // 插件一直出錯，每次等一段時間再試，第 5 次就停下來
        const string stopped = "出錯已停止：插件發生錯誤，已經試了 5 次";
        await HeadlessApp.Until(
            () =>
            {
                _time.Advance(TimeSpan.FromMinutes(1));
                return StatusOf(page, "示範插件") == stopped;
            },
            "插件一直出錯，沒有停下來");
        Assert.Contains("出錯已停止", DetailTexts(page));
        Assert.Contains("插件發生錯誤，已經試了 5 次", DetailTexts(page));

        ClickMenuItem(window, page, "重新啟動");

        // 重新啟動之後又開始試，出錯了會等一下再試，所以是「連不上」。左欄和右欄講的要一樣
        const string retrying = "連不上：插件發生錯誤，等一下再試";
        await HeadlessApp.Until(
            () => StatusOf(page, "示範插件") == retrying && DetailTexts(page).Contains("連不上") && DetailTexts(page).Contains("插件發生錯誤，等一下再試") && !CanUseMenuItem(window, page, "重新啟動"),
            "按了重新啟動，插件沒有重新開始");
    });

    [Fact]
    public Task BrokenPlugin_IsListedWithTheReason() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Id = "Bad ID" } });
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);

        Assert.Equal(["示範插件", "Broken"], PluginNames(page));
        Assert.Equal("沒有載入", StatusOf(page, "Broken"));

        Click(window, PluginButton(page, "Broken"));

        Assert.Contains("Broken", Headings(page));
        Assert.Contains(DetailTexts(page), t => t.StartsWith("插件的識別碼格式不對：「Bad ID」", StringComparison.Ordinal));
        Assert.False(HasButton(page, "儲存"));
        Assert.False(HasButton(page, "測試連線"));
        Assert.False(CanUseMenuItem(window, page, "啟用"));
    });

    [Fact]
    public Task DetailHeader_HasMoreButtonInsteadOfEnableAndRestart() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        Assert.False(HasButton(page, "重新啟動"));
        Assert.False(HasButton(page, "停用"));

        // 下面的長條可以有「啟用」，標題那一列只有改名和「更多操作」
        var more = MoreButton(page);
        var header = more.GetVisualAncestors().OfType<DockPanel>()
            .First(d => d.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Classes.Contains("name")));
        Assert.DoesNotContain(header.GetVisualDescendants().OfType<Button>(), b => b.Content as string is "啟用" or "停用" or "重新啟動");
        Assert.Contains("flat", more.Classes);
        Assert.Equal("更多操作", ToolTip.GetTip(more));

        // 報讀軟體只念按鈕上的字的話，使用者不知道這個圖示按鈕做什麼
        Assert.Equal("更多操作", AutomationProperties.GetName(more));
        Assert.IsType<MenuFlyout>(more.Flyout);
    });

    [Fact]
    public Task MoreMenu_RunningPlugin_RestartIsDisabledWithReason() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);
        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "正常", "插件沒有連上");

        var menu = OpenMenu(window, page);
        var items = MenuItems(menu);
        Assert.Equal(["停用", "重新啟動", "不跳通知", "新增一組連線", "移除這組連線…", "移除整個插件…"], items.Select(i => i.Header as string));
        Assert.Equal([true, true, true, true, false, true], items.Select(i => i.IsEffectivelyVisible));
        Assert.True(items[0].IsEffectivelyEnabled);
        Assert.Null(ToolTip.GetTip(items[0]));

        var restart = items[1];
        Assert.False(restart.IsEffectivelyEnabled);
        Assert.Equal("插件出錯停止時才能重新啟動", ToolTip.GetTip(restart));
        Assert.True(ToolTip.GetShowOnDisabled(restart));

        // 反灰的項目滑鼠移上去也要跳出說明。Avalonia 預設不顯示，要 ShowOnDisabled
        var root = TopLevel.GetTopLevel(restart)!;
        root.MouseMove(restart.TranslatePoint(new Point(restart.Bounds.Width / 2, restart.Bounds.Height / 2), root)!.Value);
        await HeadlessApp.Until(() => ToolTip.GetIsOpen(restart), "滑鼠移到反灰的「重新啟動」上，沒有跳出說明");
        menu.Hide();
    });

    // 每一項前面有圖示。會刪東西的那幾項上面有一條線，不容易按錯
    [Fact]
    public Task MoreMenu_HasIcons_AndALineAboveRemoving() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        var menu = OpenMenu(window, page);
        window.UpdateLayout();
        foreach (var item in MenuItems(menu).Where(i => i.IsEffectivelyVisible))
        {
            var icon = Assert.IsType<LineIcon>(item.Icon);
            Assert.True(icon.IsEffectivelyVisible && icon.Data is not null, $"「{item.Header}」沒有圖示");
        }

        var line = Assert.Single(menu.Items.OfType<Separator>());
        var at = menu.Items.IndexOf(line);
        Assert.All(menu.Items.Skip(at + 1).OfType<MenuItem>(), i => Assert.StartsWith("移除", i.Header as string));
        Assert.All(menu.Items.Take(at).OfType<MenuItem>(), i => Assert.False((i.Header as string)!.StartsWith("移除", StringComparison.Ordinal)));
        menu.Hide();
    });

    // 左欄和右欄的圖示用插件自己的顏色，深色主題也看得清楚。顏色寫錯的用主題色
    [Fact]
    public Task PluginIcons_UseTheirOwnColors() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.Add("Mail", () => new FakePlugin { Info = Mail with { AccentColor = "#0052CC" } });
        folder.Add("Plain", () => new FakePlugin { Info = Mail with { Id = "plain", Name = "沒有顏色", AccentColor = "blue" } });
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
        {
            var look = new Appearance(LookStyle.Cards, mode, AccentColor.Teal);
            desk.Services.Settings.Update(s => s with { Appearance = look });
            await HeadlessApp.Until(() => window.ViewModel.Appearance == look, $"{look} 沒有套用");
            var colors = Palette.Get(mode == ColorMode.Dark, AccentColor.Teal);
            foreach (var (name, expected) in new[] { (Mail.Name, Palette.WithAccent(colors, Color.Parse("#0052CC"))), ("沒有顏色", colors) })
            {
                Click(window, PluginButton(page, name));
                window.UpdateLayout();
                var icons = page.GetVisualDescendants().OfType<LineIcon>().Where(i => i.IsEffectivelyVisible && i.FindAncestorOfType<Button>() is null or RadioButton).ToList();
                var inList = PluginButton(page, name).GetVisualDescendants().OfType<LineIcon>().Single();
                var inHeader = icons.Single(i => i.FindAncestorOfType<RadioButton>() is null);
                foreach (var icon in new[] { inList, inHeader })
                {
                    Assert.Equal(expected.Accent, ((ISolidColorBrush)icon.Foreground!).Color);
                    Assert.Equal(expected.AccentBackground, ((ISolidColorBrush)Assert.IsType<Border>(icon.Parent).Background!).Color);
                }
            }
        }
    });

    // 馬上生效，不用按儲存，也不用重新連線
    [Fact]
    public Task MoreMenu_MuteToasts_TakesEffectAtOnce_AndShowsInTheStatus() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);
        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "正常", "插件沒有連上");

        ClickMenuItem(window, page, "不跳通知");

        await HeadlessApp.Until(
            () => StatusOf(page, "示範插件") == "正常，不跳通知" && DetailTexts(page).Contains("正常，不跳通知") && HasMenuItem(window, page, "恢復跳通知"),
            "按了「不跳通知」，狀態沒有寫「不跳通知」");
        Assert.Equal(["demo"], desk.Services.Notifications.MutedConnections);
        Assert.True(desk.Services.Settings.Current.Connections.Single().MuteToasts);
        Assert.Equal(PluginCondition.Ok, DemoOf(desk).State.Condition);
        var menu = OpenMenu(window, page);
        HeadlessApp.SaveLook(window, "plugins-muted.png");
        menu.Hide();

        ClickMenuItem(window, page, "恢復跳通知");

        await HeadlessApp.Until(
            () => StatusOf(page, "示範插件") == "正常" && HasMenuItem(window, page, "不跳通知"), "按了「恢復跳通知」，狀態沒有變回來");
        Assert.Empty(desk.Services.Notifications.MutedConnections);
    });

    [Fact]
    public Task MoreMenu_MuteThatCannotBeSaved_SaysWhy() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync(before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);

        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ClickMenuItem(window, page, "不跳通知");
            await HeadlessApp.Until(() => ProblemTexts(page).Contains(SettingsMessages.NotSaved), "存不進去沒有說原因");
        }

        Assert.True(HasMenuItem(window, page, "不跳通知"));
        Assert.Empty(desk.Services.Notifications.MutedConnections);
    });

    // 改了別的插件的名稱，順序跟著變，左欄會整份重建。選到的插件沒有載入，也要留在原來那一個
    [Fact]
    public Task BrokenPlugin_StaysSelected_WhenTheListIsRebuilt() => HeadlessApp.RunAsync(async () =>
    {
        var folder = Named(("alpha", "Alpha"), ("beta", "Beta"));
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Id = "Bad ID" } });
        await using var desk = await OpenAsync(folder);
        var page = ShowPage(desk.Window);
        Click(desk.Window, PluginButton(page, "Broken"));
        Assert.True(PluginButton(page, "Broken").IsChecked);

        Assert.Empty(await desk.Services.Plugins.SaveAsync("alpha", new Dictionary<string, string>(), new Dictionary<string, string>(), "Gamma"));
        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["Beta", "Gamma", "Broken"]), "左欄沒有照新名稱重排");

        Assert.True(PluginButton(page, "Broken").IsChecked);
        Assert.False(PluginButton(page, "Beta").IsChecked);
    });

    [Fact]
    public Task PendingInstall_StaysSelected_WhenTheListIsRebuilt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(Named(("alpha", "Alpha"), ("beta", "Beta")));
        var page = ShowPage(desk.Window);
        await InstallAsync(desk, page, "0.1.0");
        await HeadlessApp.Until(() => PluginNames(page).Contains("示範插件"), "左欄沒有列出排隊的插件");
        Click(desk.Window, PluginButton(page, "示範插件"));
        Assert.True(PluginButton(page, "示範插件").IsChecked);

        Assert.Empty(await desk.Services.Plugins.SaveAsync("alpha", new Dictionary<string, string>(), new Dictionary<string, string>(), "Gamma"));
        await HeadlessApp.Until(() => PluginNames(page).Where(n => n != "示範插件").SequenceEqual(["Beta", "Gamma"]), "左欄沒有照新名稱重排");

        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.False(PluginButton(page, "Beta").IsChecked);
    });

    [Fact]
    public Task MoreMenu_BrokenPlugin_ToggleDisabledRemoveEnabled() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Id = "Bad ID" } });
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "Broken"));
        Assert.Equal("更多操作", AutomationProperties.GetName(MoreButton(page)));

        var menu = OpenMenu(window, page);
        var items = MenuItems(menu);
        Assert.Equal(["啟用", "重新啟動", "不跳通知", "新增一組連線", "移除這組連線…", "移除整個插件…"], items.Select(i => i.Header as string));
        Assert.Equal([true, true, false, true, false, true], items.Select(i => i.IsEffectivelyVisible));
        Assert.False(items[0].IsEffectivelyEnabled);
        Assert.Equal("插件沒有載入，不能啟用", ToolTip.GetTip(items[0]));
        Assert.False(items[1].IsEffectivelyEnabled);
        Assert.Equal("插件出錯停止時才能重新啟動", ToolTip.GetTip(items[1]));
        Assert.False(items[3].IsEffectivelyEnabled);
        Assert.Equal("插件沒有載入，不能新增連線", ToolTip.GetTip(items[3]));
        Assert.True(items[5].IsEffectivelyEnabled);
        Assert.Null(ToolTip.GetTip(items[5]));
        menu.Hide();
    });

    [Fact]
    public Task MoreMenu_PrepareProblemRow_RemoveDisabledWithReason() => HeadlessApp.RunAsync(async () =>
    {
        // plugins 變成檔案，列不出裡面的插件，左欄只有一列說明原因
        var folder = new PluginFolder();
        Directory.Delete(folder.Path);
        File.WriteAllText(folder.Path, "不是資料夾");
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Contains("讀不了放插件的資料夾，詳細內容在 log。", DetailTexts(page));

        var menu = OpenMenu(window, page);
        var remove = MenuItemWith(menu, "移除整個插件…");
        Assert.False(remove.IsEffectivelyEnabled);
        Assert.Equal("讀不到已安裝的插件紀錄，重新啟動後再試", ToolTip.GetTip(remove));
        Assert.True(ToolTip.GetShowOnDisabled(remove));
        menu.Hide();
    });

    [Fact]
    public Task AddConnection_AddsARow_AndSelectsIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.False(HasMenuItem(window, page, "移除這組連線…"));

        ClickMenuItem(window, page, "新增一組連線");

        await HeadlessApp.Until(
            () => PluginNames(page).SequenceEqual(["示範插件", "示範插件 2"]) && PluginButton(page, "示範插件 2").IsChecked == true,
            "按了「新增一組連線」，左欄沒有多一列、也沒有選到新的那一列");
        Assert.Contains("示範插件 2", Headings(page));
        Assert.Equal("已停用", StatusOf(page, "示範插件 2"));
        Assert.Empty(ProblemTexts(page));
        await HeadlessApp.Until(() => Focused(window) == MoreButton(page), "新增之後焦點不見了");
        Assert.Equal(["demo", "示範插件 2"], desk.Services.Settings.Current.Connections.Select(c => c.DisplayName ?? c.ConnectionId));
        Assert.True(HasMenuItem(window, page, "移除這組連線…"));

        ClickMenuItem(window, page, "新增一組連線");
        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["示範插件", "示範插件 2", "示範插件 3"]), "不能再新增第三組");
    });

    [Fact]
    public Task AddConnection_ThatCannotBeSaved_SaysWhy_AndWorksAfterwards() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ClickMenuItem(window, page, "新增一組連線");
            await HeadlessApp.Until(() => ProblemTexts(page).Contains(SettingsMessages.NotSaved), "存不進去沒有說原因");
        }

        Assert.Equal(["示範插件"], PluginNames(page));

        ClickMenuItem(window, page, "新增一組連線");
        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["示範插件", "示範插件 2"]), "存得進去之後還是不能新增");
        Assert.Empty(ProblemTexts(page));
    });

    [Fact]
    public Task AddConnection_WithUnsavedChanges_AsksBeforeSwitching() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Replace(window, Input<TextBox>(page, "Server 網址（必填）"), "https://other.example.com");

        ClickMenuItem(window, page, "新增一組連線");

        // 新的那一列已經存好了，問的只是要不要換過去
        await HeadlessApp.Until(() => PluginNames(page).Count == 2 && Prompt(page).IsEffectivelyVisible, "有還沒存的修改，新增之後沒有問要不要放棄");
        Assert.Contains(AskToDiscard, Texts(page));
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Equal("https://other.example.com", Input<TextBox>(page, "Server 網址（必填）").Text);

        Click(window, ButtonWith(Prompt(page), "放棄修改"));

        Assert.True(PluginButton(page, "示範插件 2").IsChecked);
        Assert.Contains("示範插件 2", Headings(page));
    });

    [Fact]
    public Task RemoveConnection_OnlyWithTwoOrMore() => HeadlessApp.RunAsync(async () =>
    {
        // 信箱叫「示範」，是「示範插件」的開頭，哪種語系都排在最前面。移除後要選到示範插件剩下的那組，不是左欄第一個
        var folder = WithDemo();
        folder.Add("Mail", () => new FakePlugin { Info = Mail with { Name = "示範" } });
        await using var desk = await OpenAsync(folder, before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
            await services.Plugins.AddConnectionAsync("demo");
        });
        var window = desk.Window;
        var page = ShowPage(window);
        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "正常", "插件沒有連上");
        Assert.Equal(["示範", "示範插件", "示範插件 2"], PluginNames(page));
        Assert.False(HasMenuItem(window, page, "移除這組連線…"));
        Click(window, PluginButton(page, "示範插件 2"));

        ClickMenuItem(window, page, "移除這組連線…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        var shown = Texts(dialog);
        Assert.Contains("要移除「示範插件 2」這組連線嗎？", shown);
        Assert.Contains("這組連線的設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件和其他連線不受影響。", shown);
        Click(dialog, ButtonWith(dialog, "取消"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了「取消」，確認視窗沒有關起來");
        Assert.Equal(["示範", "示範插件", "示範插件 2"], PluginNames(page));
        Assert.Equal(2, desk.Services.Settings.Current.Connections.Count);

        ClickMenuItem(window, page, "移除這組連線…");
        dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "移除"));

        await HeadlessApp.Until(
            () => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked && PluginNames(page).SequenceEqual(["示範", "示範插件"]),
            "按了移除，左欄那一列沒有消失");
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Contains("示範插件", Headings(page));
        Assert.Empty(ProblemTexts(page));
        await HeadlessApp.Until(() => Focused(window) == MoreButton(page), "移除之後焦點不見了");
        Assert.Equal(["demo"], desk.Services.Settings.Current.Connections.Select(c => c.ConnectionId));
        Assert.Contains(_secrets.Names, n => n.StartsWith(DemoSecrets, StringComparison.Ordinal));
        Assert.Equal("正常", StatusOf(page, "示範插件"));
        Assert.False(HasMenuItem(window, page, "移除這組連線…"));
    });

    // 選的是其中一組時，只寫那一組的名稱的話，使用者會以為只刪那一組
    [Fact]
    public Task Remove_WithSeveralConnections_SaysThatAllOfThemGo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo(), before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.AddConnectionAsync("demo");
        });
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "示範插件 2"));

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        HeadlessApp.SaveLook(dialog, "remove-plugin-with-two-connections.png");
        var shown = Texts(dialog);
        Assert.Contains("要移除整個「示範插件」插件嗎？", shown);
        Assert.Contains("下面 2 組連線的設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。", shown);
        Assert.Contains("示範插件", shown);
        Assert.Contains("示範插件 2", shown);
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了取消，確認視窗還在");
        Assert.Equal(2, desk.Services.Plugins.Plugins.Count);

        ClickMenuItem(window, page, "移除整個插件…");
        dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "移除"));
        await HeadlessApp.Until(() => desk.Services.Settings.Current.Connections.Count == 0, "兩組連線沒有一起刪掉");
    });

    [Fact]
    public Task RemoveConnection_ThatCannotBeSaved_SaysWhy_AndKeepsIt() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync(before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.AddConnectionAsync("demo");
        });
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "示範插件 2"));
        ClickMenuItem(window, page, "移除這組連線…");
        var dialog = await DialogAsync<ConfirmDialog>(window);

        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(dialog, ButtonWith(dialog, "移除"));
            await HeadlessApp.Until(() => ProblemTexts(page).Contains(SettingsMessages.NotSaved), "存不進去沒有說原因");
        }

        Assert.Equal(["示範插件", "示範插件 2"], PluginNames(page));
        Assert.True(HasMenuItem(window, page, "移除這組連線…"));
    });

    [Fact]
    public Task MoreMenu_Toggle_DisablesPlugin() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);
        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "正常", "插件沒有連上");

        ClickMenuItem(window, page, "停用");

        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "已停用" && HasMenuItem(window, page, "啟用"), "按了「停用」插件沒有停下來");
        Assert.Equal(PluginCondition.Disabled, DemoOf(desk).State.Condition);
        Assert.False(desk.Services.Settings.Current.Connections.Single().IsEnabled);

        // 選單關起來之後焦點回到「更多操作」，用鍵盤的人才不用從頭再走一次
        Assert.Equal(MoreButton(page), Focused(window));
    });

    // 沒改過的時候只有「測試連線」，已啟用的插件不會一直有兩顆反灰的按鈕
    [Fact]
    public Task SaveAndDiscard_AppearOnlyAfterAChange() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Equal(["測試連線"], ActionButtons(page));
        Assert.Null(ToolTip.GetTip(ButtonWith(page, "測試連線")));
        var test = Area(ButtonWith(page, "測試連線"), page);

        Rename(window, page, "我的示範");
        Assert.Equal(["測試連線", "放棄修改", "儲存"], ActionButtons(page));
        foreach (var text in new[] { "儲存", "放棄修改" })
        {
            Assert.True(ButtonWith(page, text).IsEffectivelyEnabled);
            Assert.Null(ToolTip.GetTip(ButtonWith(page, text)));
            Assert.True(ToolTip.GetShowOnDisabled(ButtonWith(page, text)));
        }

        // 多出來的在右邊，「測試連線」不會移動
        window.UpdateLayout();
        Assert.Equal(test, Area(ButtonWith(page, "測試連線"), page));

        // 改回原本的樣子就是沒有改
        Rename(window, page, "示範插件");
        Assert.Equal(["測試連線"], ActionButtons(page));
    });

    [Fact]
    public Task Testing_DisablesTheOtherActions_WithTheReason() => HeadlessApp.RunAsync(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mail = new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
            Test = (_, token) =>
            {
                started.TrySetResult();
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
        };
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);

        Click(window, ButtonWith(page, "測試連線"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        const string testing = "正在測試連線，完成後才能操作";
        var test = ButtonWith(page, "測試連線");
        Assert.False(test.IsEffectivelyEnabled);
        Assert.Equal(testing, ToolTip.GetTip(test));
        Assert.True(ToolTip.GetShowOnDisabled(test));
        Assert.Equal(testing, ToolTip.GetTip(ButtonWith(page, "啟用")));
        Assert.Equal([testing, testing, testing, testing, testing], MenuReasons(window, page));

        // 離開畫面會取消測試，回來之後又能按
        Click(window, NavRow(window, "所有通知"));
        ShowPage(window);
        Assert.True(ButtonWith(page, "測試連線").IsEffectivelyEnabled);
        Assert.Null(ToolTip.GetTip(ButtonWith(page, "測試連線")));
    });

    // 測試連線時還可以按「儲存」。兩個都在跑，說的是剛按的儲存
    [Fact]
    public Task Saving_DuringATest_SaysSaving() => HeadlessApp.RunAsync(async () =>
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mail = new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
            IgnoresCancellation = true,
            Test = (_, token) =>
            {
                started.TrySetResult();
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
        };
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        await using var desk = await OpenAsync(folder, services => services.Plugins.SetEnabledAsync("mail", true));
        await mail.NextRunAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, ButtonWith(page, "測試連線"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Replace(window, Input<TextBox>(page, "信箱網址（必填）"), "https://other.example.com");
        Click(window, ButtonWith(page, "儲存"));

        // 插件不理會取消，存檔要等 10 秒
        Assert.True(window.ViewModel.Plugins.IsBusy);
        await HeadlessApp.Until(() => ToolTip.GetTip(ButtonWith(page, "測試連線")) as string == "正在儲存，完成後才能操作", "沒有說正在儲存");

        mail.IgnoresCancellation = false;
        _time.Advance(TimeSpan.FromSeconds(10));
        await HeadlessApp.Until(() => !window.ViewModel.Plugins.IsBusy, "插件停下來之後沒有存好");
    });

    [Fact]
    public Task InstallButton_WhileBlocked_ShowsReason() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        var plugins = window.ViewModel.Plugins;
        Assert.Null(ToolTip.GetTip(ButtonWith(page, InstallText)));

        plugins.IsBlocked = true;
        window.UpdateLayout();

        var install = ButtonWith(page, InstallText);
        Assert.False(install.IsEffectivelyEnabled);
        Assert.Equal("正在安裝，完成後才能操作", ToolTip.GetTip(install));
        Assert.True(ToolTip.GetShowOnDisabled(install));

        // 反灰的是整頁，不是按鈕自己，滑鼠移上去照樣要跳出說明
        window.MouseMove(install.TranslatePoint(new Point(install.Bounds.Width / 2, install.Bounds.Height / 2), window)!.Value);
        await HeadlessApp.Until(() => ToolTip.GetIsOpen(install), "整頁擋住時滑鼠移到「從檔案安裝…」上，沒有跳出說明");

        plugins.IsBlocked = false;
        Assert.Null(ToolTip.GetTip(ButtonWith(page, InstallText)));
    });

    [Fact]
    public Task StatusIcon_ShowsTheStateAsATooltip() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Id = "Bad ID" } });
        folder.Add("Failing", () => new FakePlugin
        {
            Info = Mail with { Id = "failing", Name = "出錯" },
            FailsAtOnce = _ => new InvalidOperationException("測試用的錯誤"),
        });
        await using var desk = await OpenAsync(folder);
        var page = ShowPage(desk.Window);

        ExpectIcon("示範插件", StatusKind.Idle, "已停用");
        ExpectIcon("Broken", StatusKind.NotLoaded, "沒有載入");

        await desk.Services.Plugins.SetEnabledAsync("failing", true);
        await HeadlessApp.Until(() => KindOf("出錯") == StatusKind.Attention, "連不上沒有換成驚嘆號");
        ExpectIcon("出錯", StatusKind.Attention, "連不上：插件發生錯誤，等一下再試");

        await SaveDemoAsync(desk.Services, "sign-in");
        await desk.Services.Plugins.SetEnabledAsync("demo", true);
        await HeadlessApp.Until(() => KindOf("示範插件") == StatusKind.Attention, "需要重新登入沒有換成驚嘆號");
        ExpectIcon("示範插件", StatusKind.Attention, "需要重新登入：帳號或密碼錯誤");

        await SaveDemoAsync(desk.Services, "normal");
        await HeadlessApp.Until(() => KindOf("示範插件") == StatusKind.Ok, "連上了沒有換成實心圓");
        ExpectIcon("示範插件", StatusKind.Ok, "正常");

        // 插件一直出錯，每次等一段時間再試，第 5 次就停下來
        await SaveDemoAsync(desk.Services, "crash");
        await HeadlessApp.Until(
            () =>
            {
                _time.Advance(TimeSpan.FromMinutes(1));
                return DemoOf(desk).State.Condition == PluginCondition.Stopped;
            },
            "插件一直出錯，沒有停下來");
        await HeadlessApp.Until(() => StatusOf(page, "示範插件").StartsWith("出錯已停止", StringComparison.Ordinal), "左欄沒有換成出錯已停止");
        ExpectIcon("示範插件", StatusKind.Attention, "出錯已停止：插件發生錯誤，已經試了 5 次");

        StatusKind KindOf(string name) => Assert.IsType<PluginItemViewModel>(PluginButton(page, name).DataContext).StatusKind;

        void ExpectIcon(string name, StatusKind kind, string text)
        {
            Assert.Equal(kind, KindOf(name));
            var icon = StatusIcon(page, name);
            Assert.True(icon.IsEffectivelyVisible);
            Assert.Equal(text, ToolTip.GetTip(icon));
            Assert.Equal(text, AutomationProperties.GetName(icon));

            // 形狀和顏色用 DeskKit 的狀態圖示：正常是綠色實心圓，空心圓用次要文字色，驚嘆號和叉叉用錯誤色
            var shape = Assert.Single(icon.GetVisualDescendants().OfType<PathShape>());
            Assert.Same(shape.FindResource($"DeskKitStatus{kind}Icon"), shape.Data);

            // 名稱下面寫狀態，原因太長放不下，滑鼠移過去才看得到。有問題的是錯誤色
            var label = Assert.Single(icon.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal(text.Split('：')[0], label.Text);
            Assert.True(label.TextLayout.TextLines.All(l => !l.HasCollapsed), $"「{label.Text}」放不下");
            Assert.True(Area(label, page).Top >= Area(PluginButton(page, name).GetVisualDescendants().OfType<TextBlock>().First(), page).Bottom - 1, "狀態不在名稱下面");
            Assert.Same(label.FindResource(kind is StatusKind.Attention or StatusKind.NotLoaded ? "DeskKitProblemBrush" : "DeskKitSubtleBrush"), label.Foreground);
            var (brush, key) = kind switch
            {
                StatusKind.Ok => (shape.Fill, "DeskKitOkBrush"),
                StatusKind.Idle => (shape.Stroke, "DeskKitSubtleBrush"),
                _ => (shape.Stroke, "DeskKitProblemBrush"),
            };
            Assert.Same(shape.FindResource(key), brush);
        }
    });

    // 左側選單「插件」旁邊的數字是現在可以按「更新」的插件
    [Fact]
    public Task Nav_CountsPluginsThatCanBeUpdated() => HeadlessApp.RunAsync(async () =>
    {
        var folder = WithDemo();
        var first = await OpenAsync(folder, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            return Task.CompletedTask;
        });
        await first.DisposeAsync();
        await using var desk = await OpenAsync(folder);
        Assert.Equal(0, desk.Window.ViewModel.PluginsNav.Count);

        _releases.Publish(5, FakeReleases.Plugin("demo", "0.2.0"));
        await desk.Services.Updates.CheckAsync(byUser: true);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, desk.Window.ViewModel.PluginsNav.Count);
    });

    // Review Focus 1：新版沒有裝上去、繼續用舊版時，右欄要看得到原因
    [Fact]
    public Task FailedUpdate_IsExplainedInTheDetails() => HeadlessApp.RunAsync(async () =>
    {
        var folder = WithDemo();
        var first = await OpenAsync(folder, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.2.0"), PluginManager.HostVersion));

            // 新版的主檔壞了，下次啟動載入不了
            var queued = Assert.Single(Directory.GetDirectories(folder.Path), f => Path.GetFileName(f) != "DemoPlugin");
            File.WriteAllText(Path.Combine(queued, "DemoPlugin.dll"), "不是 DLL");
            return Task.CompletedTask;
        });
        await first.DisposeAsync();

        await using var desk = await OpenAsync(folder);
        var page = ShowPage(desk.Window);
        page.UpdateLayout();

        // .NET 的英文訊息和完整路徑只寫進 log
        var problem = DemoOf(desk).InstallProblem;
        Assert.Equal(
            "示範插件 0.2.0 沒有裝上去：讀不了主檔「DemoPlugin.dll」，可能不是 .NET 函式庫、檔案壞了，或被別的程式鎖住。現在用的是 0.1.0，要更新請再從檔案安裝一次",
            problem);
        Assert.Contains(problem, ProblemTexts(page));
        Assert.Contains(problem, DetailTexts(page));

        var shown = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == problem);
        var description = Assert.Single(
            page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "送假的通知，用來試用 Desk Notifier。不會連到任何主機。");
        Assert.True(Area(shown, page).Top >= Area(description, page).Bottom, "沒有裝上去的原因不在說明下面");
    });

    [Fact]
    public Task Keyboard_CanFillInAndSave() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        TabTo(window, PluginButton(page, "示範插件"));
        TabTo(window, Input<TextBox>(page, "帳號（必填）"));
        window.KeyTextInput("tester");
        TabTo(window, Input<TextBox>(page, "密碼（必填）"));
        window.KeyTextInput(FakePassword);
        TabTo(window, ButtonWith(page, "儲存"));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => DemoOf(desk).Values["account"] == "tester", "用鍵盤按儲存沒有存起來");
        Assert.True(DemoOf(desk).HasSecret("password", DemoOf(desk).Values));

        // 儲存按鈕存好之後就不見了，焦點移到標題的「更多操作」，用鍵盤的人才不用從頭走一次。表單裡的按鈕會讓畫面捲走，所以不用
        await HeadlessApp.Until(() => Focused(window) == MoreButton(page), "存好之後焦點不見了");
        Assert.Contains(":focus-visible", MoreButton(page).Classes);
    });

    [Fact]
    public Task ChangingTheServer_AsksForThePasswordAgain() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);
        var server = Input<TextBox>(page, "Server 網址（必填）");
        var password = Input<TextBox>(page, "密碼（必填）");
        Assert.Equal(SavedPassword, password.PlaceholderText);

        Replace(window, server, "https://other.example.com");

        Assert.True(string.IsNullOrEmpty(password.PlaceholderText), "換了伺服器還說密碼已儲存");
        Click(window, ButtonWith(page, "儲存"));
        await HeadlessApp.Until(() => Problems(page).Count == 1, "換了伺服器沒有要求重新輸入密碼");
        Assert.True(Problems(page)[0].Top >= Area(password, page).Bottom);
        Assert.Equal("https://demo.example.com", DemoOf(desk).Values["server"]);

        Replace(window, server, "https://demo.example.com");
        Assert.Equal(SavedPassword, password.PlaceholderText);
    });

    [Fact]
    public Task TypedPassword_IsForgotten_WhenTheWindowIsHidden() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        var form = window.ViewModel.Plugins.Detail!.Form;
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        Assert.Equal(FakePassword, form.TypedSecrets["password"]);

        // 按 X 只是收起來，視窗和表單都還在
        window.Hide();
        Assert.Empty(form.TypedSecrets);
        window.Show();
        Assert.Same(form, window.ViewModel.Plugins.Detail!.Form);
        Assert.True(string.IsNullOrEmpty(Input<TextBox>(page, "密碼（必填）").Text));

        // 放棄修改也一樣
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        Click(window, ButtonWith(page, "放棄修改"));

        Assert.Empty(form.TypedSecrets);
        Assert.Empty(window.ViewModel.Plugins.Detail!.Form.TypedSecrets);
        Assert.True(string.IsNullOrEmpty(Input<TextBox>(page, "帳號（必填）").Text));
        Assert.True(string.IsNullOrEmpty(Input<TextBox>(page, "密碼（必填）").Text));
        Assert.False(HasButton(page, "儲存"));
    });

    [Fact]
    public Task ChosenChannels_ShowTheirNames_AfterReopening() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync(before: services => SaveDemoAsync(services, "normal")))
        {
            var window = desk.Window;
            var page = ShowPage(window);
            Click(window, LoadButton(page, "指定頻道"));
            await HeadlessApp.Until(() => HasOption(page, "閒聊"), "載入清單之後沒有頻道");

            Click(window, Option(page, "閒聊"));
            Click(window, ButtonWith(page, "儲存"));
            await HeadlessApp.Until(() => Texts(page).Contains("已儲存，還沒啟用"), "按了儲存沒有說存好了");
        }

        // 打開過的列出來，其他的要按「載入清單」才看得到
        await using (var reopened = await OpenAsync())
        {
            var page = ShowPage(reopened.Window);
            Assert.True(Option(page, "閒聊").IsChecked);
            Assert.Single(Options(page));
            Assert.DoesNotContain("c2", DetailTexts(page));
        }
    });

    // 存好之後表單是新的一份，清單不見的話要再載入一次，畫面也會突然變短
    [Fact]
    public Task LoadedChannels_StayAfterSavingOrDiscarding_UnlessTheServerChanged() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, LoadButton(page, "指定頻道"));
        await HeadlessApp.Until(() => HasOption(page, "閒聊"), "載入清單之後沒有頻道");
        Assert.Equal(3, Count());

        Click(window, Option(page, "閒聊"));
        Click(window, ButtonWith(page, "儲存"));
        await HeadlessApp.Until(() => Texts(page).Contains("已儲存，還沒啟用"), "按了儲存沒有說存好了");
        window.UpdateLayout();
        Assert.Equal(3, Count());
        Assert.True(Option(page, "閒聊").IsChecked);

        Click(window, Option(page, "閒聊"));
        Click(window, ButtonWith(page, "放棄修改"));
        window.UpdateLayout();
        Assert.Equal(3, Count());
        Assert.True(Option(page, "閒聊").IsChecked);

        // 清單可能是用還沒存的網址載入的
        Type(window, Input<TextBox>(page, "Server 網址（必填）"), "x");
        Click(window, ButtonWith(page, "放棄修改"));
        window.UpdateLayout();
        Assert.Equal(1, Count());
        Assert.True(Option(page, "閒聊").IsChecked);

        // 沒有捲到的不會在畫面上，所以看清單裡有幾個
        int Count() => page.GetVisualDescendants().OfType<ItemsControl>().Single(l => l.IsEffectivelyVisible && AutomationProperties.GetName(l) == "指定頻道").ItemCount;
    });

    [Fact]
    public Task Enable_ThatCannotBeSaved_SaysWhy() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ClickMenuItem(window, page, "啟用");
            await HeadlessApp.Until(() => DetailTexts(page).Any(t => t.StartsWith("設定檔存不進去", StringComparison.Ordinal)), "設定檔存不進去，畫面上沒有說");
        }

        Assert.True(HasMenuItem(window, page, "啟用"));
        Assert.Equal("已停用", StatusOf(page, "示範插件"));

        // 再按一次就好，之前的說明要消失
        ClickMenuItem(window, page, "啟用");
        await HeadlessApp.Until(() => HasMenuItem(window, page, "停用"), "第二次按啟用沒有作用");
        Assert.DoesNotContain(DetailTexts(page), t => t.StartsWith("設定檔存不進去", StringComparison.Ordinal));
    });

    // 「設定」畫面和匯入都用同一句，使用者才知道是同一件事
    [Fact]
    public Task Save_ThatCannotBeSaved_UsesTheSameWordsAsTheSettingsPage() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);

        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, ButtonWith(page, "儲存"));
            await HeadlessApp.Until(() => DetailTexts(page).Any(t => t.Contains("設定檔存不進去", StringComparison.Ordinal)), "設定檔存不進去，畫面上沒有說");
        }

        Assert.Contains(DetailTexts(page), t => t.Contains("設定檔存不進去，可能有別的程式正開著，請再試一次。", StringComparison.Ordinal));
    });

    // 匯入設定時，「設定」畫面會擋住這一頁，匯入完再換成新的設定
    [Fact]
    public Task BlockedPage_CannotBeUsed_AndShowsNewSettingsAfterwards() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);
        var plugins = window.ViewModel.Plugins;

        plugins.IsBlocked = true;

        Assert.False(ButtonWith(page, "測試連線").IsEffectivelyEnabled);
        Assert.False(MoreButton(page).IsEffectivelyEnabled);
        Assert.False(Input<TextBox>(page, "Server 網址（必填）").IsEffectivelyEnabled);
        Assert.False(PluginButton(page, "示範插件").IsEffectivelyEnabled);

        desk.Services.Settings.Update(s => s with
        {
            Connections = [.. s.Connections.Select(c => c with { Values = new Dictionary<string, string>(c.Values) { ["account"] = "imported" } })],
        });
        await desk.Services.Plugins.ReloadAsync();
        plugins.IsBlocked = false;
        window.UpdateLayout();

        Assert.True(ButtonWith(page, "測試連線").IsEffectivelyEnabled);
        Assert.Equal("imported", Input<TextBox>(page, "帳號（必填）").Text);
    });

    // 存檔要等插件停下來，這段時間匯入不能開始
    [Fact]
    public Task Saving_KeepsThePageBusy_UntilItIsDone() => HeadlessApp.RunAsync(async () =>
    {
        var mail = new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
            IgnoresCancellation = true,
        };
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        await using var desk = await OpenAsync(folder, services => services.Plugins.SetEnabledAsync("mail", true));
        await mail.NextRunAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.False(window.ViewModel.Plugins.IsBusy);

        Replace(window, Input<TextBox>(page, "信箱網址（必填）"), "https://other.example.com");
        Click(window, ButtonWith(page, "儲存"));

        // 插件不理會取消，要等 10 秒才放棄它
        const string saving = "正在儲存，完成後才能操作";
        Assert.True(window.ViewModel.Plugins.IsBusy);

        // 過一下才變灰，但是一按下去就不能改了
        var server = Input<TextBox>(page, "信箱網址（必填）");
        Assert.True(server.IsEffectivelyEnabled);
        Click(window, server);
        server.Focus();
        window.KeyTextInput("x");
        Press(window, PhysicalKey.Backspace);
        Assert.Equal("https://other.example.com", server.Text);
        await HeadlessApp.Until(() => !server.IsEffectivelyEnabled, "存很久還沒有變灰");
        window.UpdateLayout();
        Assert.Equal("儲存中…", BarText(page));
        Assert.Equal(saving, ToolTip.GetTip(ButtonWith(page, "測試連線")));
        Assert.Equal([saving, saving, saving, saving, saving], MenuReasons(window, page));

        // 存好之後的新執行要理會取消，測試結束時關程式才不會一直等假的時間
        mail.IgnoresCancellation = false;
        _time.Advance(TimeSpan.FromSeconds(10));

        await HeadlessApp.Until(() => !window.ViewModel.Plugins.IsBusy && Texts(page).Contains("已儲存"), "插件停下來之後沒有存好");
        Assert.True(Input<TextBox>(page, "信箱網址（必填）").IsEffectivelyEnabled);
        Assert.Equal("https://other.example.com", desk.Services.Plugins.Plugins.Single().Values["server"]);
    });

    [Fact]
    public Task EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Id = "Bad ID" } });

        // 四種狀態圖示都要畫出來：示範插件正常、信箱停用、Broken 沒有載入、出錯的插件連不上
        folder.Add("Mail", () => new FakePlugin { Info = Mail });
        folder.Add("Failing", () => new FakePlugin
        {
            Info = Mail with { Id = "failing", Name = "出錯" },
            FailsAtOnce = _ => new InvalidOperationException("測試用的錯誤"),
        });
        await using var desk = await OpenAsync(folder, async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("failing", true);
        }, seenWelcome: true);
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "示範插件"));
        ClickMenuItem(window, page, "啟用");
        Click(window, ButtonWith(page, "測試連線"));
        await HeadlessApp.Until(
            () => StatusOf(page, "示範插件") == "正常" && StatusOf(page, "出錯").StartsWith("連不上", StringComparison.Ordinal) && Texts(page).Contains("連線成功"),
            "插件狀態或測試結果沒有準備好");

        // 每種風格和明暗用預設的主題色。另外兩種主題色只畫卡片風格，看「正常」的綠色和錯誤色分不分得出來
        Appearance[] looks =
        [
            .. from style in Enum.GetValues<LookStyle>() from mode in new[] { ColorMode.Light, ColorMode.Dark } select new Appearance(style, mode, AccentColor.Teal),
            .. from accent in new[] { AccentColor.Blue, AccentColor.Coral } from mode in new[] { ColorMode.Light, ColorMode.Dark }
               select new Appearance(LookStyle.Cards, mode, accent),
        ];
        foreach (var look in looks)
        {
            desk.Services.Settings.Update(s => s with { Appearance = look });
            var accent = Palette.Get(look.Mode == ColorMode.Dark, look.Accent).Accent;
            await HeadlessApp.Until(
                () => window.Classes.Contains(look.Style.ToString().ToLowerInvariant())
                    && window.FindResource("DeskKitAccentBrush") is ISolidColorBrush brush && brush.Color == accent,
                $"{look} 沒有套用");
            window.UpdateLayout();

            var file = look.Accent == AccentColor.Teal ? $"plugins-{look.Style}-{look.Mode}.png" : $"plugins-{look.Style}-{look.Mode}-{look.Accent}.png";
            HeadlessApp.SaveLook(window, file.ToLowerInvariant());
            ExpectTextIsWhole(window, look);
        }
    });

    [Fact]
    public Task InstallButton_HiddenUntilAllowed() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder, allowPluginFiles: false);
        var page = ShowPage(desk.Window);
        Assert.False(HasButton(page, InstallText));

        desk.Services.Settings.Update(s => s with { AllowUnsignedPluginFiles = true });
        await HeadlessApp.Until(() => HasButton(page, InstallText), "打開開發者選項之後，看不到「從檔案安裝…」");

        desk.Services.Settings.Update(s => s with { AllowUnsignedPluginFiles = false });
        await HeadlessApp.Until(() => !HasButton(page, InstallText), "關掉開發者選項之後，「從檔案安裝…」還在");

        // 按鈕藏起來時，直接呼叫安裝也不會讀檔案、不會問
        desk.Files.ToReadBytes = PluginFile("0.1.0");
        var asked = false;
        await desk.Window.ViewModel.Plugins.InstallAsync(_ =>
        {
            asked = true;
            return Task.FromResult(true);
        });
        Assert.False(asked);
        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));
    });

    [Fact]
    public Task InstallButton_IsShown_EvenWithoutPlugins() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var page = ShowPage(desk.Window);
        page.UpdateLayout();

        var heading = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "還沒有插件");
        var install = ButtonWith(page, InstallText);
        Assert.True(install.IsEffectivelyEnabled);
        Assert.True(Area(install, page).Top >= Area(heading, page).Bottom, "「從檔案安裝…」不在「還沒有插件」下面");
    });

    [Fact]
    public Task Install_AsksFirst_WithTheWarning() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.1.0");

        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);

        var shown = Texts(dialog);
        Assert.Contains("要安裝「示範插件」嗎？", shown);
        Assert.Contains("版本 0.1.0", shown);
        Assert.Contains(Warning, shown);
        Assert.True(HasButton(dialog, "安裝"));
        Assert.True(HasButton(dialog, "取消"));

        // 問的時候整頁擋住，按「安裝」之前什麼都沒寫
        Assert.True(window.ViewModel.Plugins.IsBlocked);
        Assert.False(ButtonWith(page, InstallText).IsEffectivelyEnabled);
        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));

        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked, "按了取消，確認視窗沒有關掉");
    });

    [Fact]
    public Task Install_ThenConfirm_ShowsItIsWaitingForARestart() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.False(PendingBar(page).IsEffectivelyVisible);

        await InstallAsync(desk, page, "0.1.0");

        Assert.Contains("重新啟動後才會裝好：示範插件 0.1.0", Texts(PendingBar(page)));
        Assert.True(ButtonWith(PendingBar(page), "重新啟動").IsEffectivelyEnabled);
        Assert.Equal(["demo"], desk.Services.Installer.Pending.Select(p => p.Id));
        Assert.True(File.Exists(Path.Combine(Assert.Single(Directory.GetDirectories(folder.Path)), "DemoPlugin.dll")));

        // 重新啟動之前還沒有裝好，左欄列出來，才有地方點「移除…」
        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["示範插件"]), "左欄沒有列出排隊的插件");
        Assert.Equal("重新啟動後才會裝好", StatusOf(page, "示範插件"));
        Assert.DoesNotContain("還沒有插件", Texts(page));
        Assert.False(window.ViewModel.Plugins.IsBlocked);
        Assert.True(ButtonWith(page, InstallText).IsEffectivelyEnabled);
    });

    [Fact]
    public Task Install_ThenCancel_ChangesNothing() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.1.0");

        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked, "按了取消，確認視窗沒有關掉");

        // 用 X 關掉也是取消
        Click(window, ButtonWith(page, InstallText));
        dialog = await DialogAsync<InstallDialog>(window);
        dialog.Close();
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked, "確認視窗沒有關掉");

        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));
        Assert.Empty(desk.Services.Installer.Pending);
        Assert.False(PendingBar(page).IsEffectivelyVisible);
        Assert.Empty(ProblemTexts(page));
    });

    [Fact]
    public Task InstallingANewerVersion_SaysWhatItReplaces() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.2.0");

        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);

        var shown = Texts(dialog);
        Assert.Contains("要把「示範插件」換成 0.2.0 嗎？", shown);
        Assert.Contains("目前是 0.1.0", shown);
        Assert.Contains(Warning, shown);

        Click(dialog, ButtonWith(dialog, "安裝"));
        await HeadlessApp.Until(() => Texts(PendingBar(page)).Contains("重新啟動後才會裝好：示範插件 0.2.0"), "換版本之後沒有說要重新啟動");

        // 舊版照常用到重新啟動
        Assert.Equal(["示範插件"], PluginNames(page));
        Assert.Equal(new Version(0, 1, 0), DemoOf(desk).Info.Version);
    });

    [Fact]
    public Task BadFile_IsExplained_WithoutAsking() => HeadlessApp.RunAsync(async () =>
    {
        var folder = WithDemo();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = Encoding.UTF8.GetBytes("改了副檔名的文字檔");

        Click(window, ButtonWith(page, InstallText));

        await HeadlessApp.Until(() => ProblemTexts(page).Contains(NotAPlugin), "不是插件檔，沒有在按鈕下面說原因");
        Assert.Empty(window.OwnedWindows);
        Assert.False(window.ViewModel.Plugins.IsBlocked);
        Assert.Equal([Path.Combine(folder.Path, "DemoPlugin")], Directory.GetFileSystemEntries(folder.Path));

        // 再選一次對的檔案，舊的原因就拿掉
        desk.Files.ToReadBytes = PluginFile("0.2.0");
        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);
        Assert.Empty(ProblemTexts(page));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了取消，確認視窗沒有關掉");
    });

    [Fact]
    public Task FileThatIsTooLarge_IsExplained() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ReadFailure = new InvalidDataException("檔案太大，最多只能 100 MB。");

        Click(window, ButtonWith(page, InstallText));

        // 和插件檔解開太大的時候同一句話，使用者才看得出是同一件事
        await HeadlessApp.Until(() => ProblemTexts(page).Contains("插件檔太大，沒有安裝"), "太大的檔案沒有說原因");
        Assert.DoesNotContain("檔案太大，最多只能 100 MB。", Texts(page));
        Assert.Empty(window.OwnedWindows);
        Assert.False(window.ViewModel.Plugins.IsBlocked);
    });

    [Fact]
    public Task FileThatCannotBeRead_IsExplained() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ReadFailure = new IOException("測試用的讀檔失敗");

        Click(window, ButtonWith(page, InstallText));

        await HeadlessApp.Until(() => ProblemTexts(page).Contains("讀不到檔案，請確認檔案還在，再試一次"), "讀不到檔案沒有說原因");
        Assert.Empty(window.OwnedWindows);
        Assert.False(window.ViewModel.Plugins.IsBlocked);
    });

    [Fact]
    public Task InstallThatCannotBeWritten_SaysSo_AndLogsItOnce() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);

        // 放插件的資料夾變成檔案的話，裡面建不了資料夾，Stage 寫不進去
        Directory.Delete(folder.Path);
        File.WriteAllText(folder.Path, "不是資料夾");
        desk.Files.ToReadBytes = PluginFile("0.2.0");

        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);
        Click(dialog, ButtonWith(dialog, "安裝"));

        await HeadlessApp.Until(() => ProblemTexts(page).Contains("插件存不進去，詳細內容在 log"), "存不進去沒有說原因");
        Assert.False(PendingBar(page).IsEffectivelyVisible);
        Assert.False(window.ViewModel.Plugins.IsBlocked);

        // PluginInstaller 已經記過了，畫面不再記一次
        var log = LogLines();
        Assert.Single(log, l => l.Contains("[安裝插件]", StringComparison.Ordinal));
        Assert.DoesNotContain(log, l => l.Contains("[畫面]", StringComparison.Ordinal));
    });

    // 像防毒軟體拿著 plugins 資料夾、不讓別人寫：裡面還建得了資料夾，解好的 .stage- 資料夾卻改不了名
    [Fact]
    public Task InstallThatCannotBeWritten_SaysWhy() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.1.0");

        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);
        using (HeldFolder.Open(folder.Path, FileShare.Read))
        {
            Click(dialog, ButtonWith(dialog, "安裝"));
            await HeadlessApp.Until(() => !window.ViewModel.Plugins.IsBusy, "按了安裝一直沒有做完");
        }

        Assert.Contains("插件存不進去：檔案被其他程式使用中，可能是防毒軟體", ProblemTexts(page));
        Assert.False(PendingBar(page).IsEffectivelyVisible);
        Assert.Empty(desk.Services.Installer.Pending);
        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));
    });

    [Fact]
    public Task InstallWithBrokenCompressedData_IsExplained_AndLogged() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.2.0", withBrokenEntry: true);

        // 檢查只讀 zip 的目錄，壓縮資料壞掉要到解開時才知道，所以還是會問
        Click(window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(window);
        Click(dialog, ButtonWith(dialog, "安裝"));

        await HeadlessApp.Until(() => ProblemTexts(page).Contains(NotAPlugin), "壓縮資料壞掉沒有說原因");
        Assert.False(PendingBar(page).IsEffectivelyVisible);
        Assert.Contains(LogLines(), l => l.Contains("[畫面]", StringComparison.Ordinal) && l.Contains(nameof(InvalidDataException), StringComparison.Ordinal));
    });

    // 匯入設定的規矩：「插件」畫面正在存檔時先等它存好再擋住。不然存好的結果會在解開時被清掉
    [Fact]
    public Task Install_WaitsUntilTheSaveEnds_AndKeepsItsMessage() => HeadlessApp.RunAsync(async () =>
    {
        var mail = new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
            IgnoresCancellation = true,
        };
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        await using var desk = await OpenAsync(folder, services => services.Plugins.SetEnabledAsync("mail", true));
        await mail.NextRunAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        var plugins = window.ViewModel.Plugins;
        desk.Files.ToReadBytes = PluginFile("0.1.0");

        Replace(window, Input<TextBox>(page, "信箱網址（必填）"), "https://other.example.com");
        Click(window, ButtonWith(page, "儲存"));
        Assert.True(plugins.IsBusy);

        try
        {
            Click(window, ButtonWith(page, InstallText));
            Dispatcher.UIThread.RunJobs();

            Assert.False(plugins.IsBlocked);
            Assert.Empty(window.OwnedWindows);
        }
        finally
        {
            // 插件不理會取消，要等 10 秒才放棄它。上面失敗時也要推進時間，不然關程式時會一直等假的時間
            mail.IgnoresCancellation = false;
            _time.Advance(TimeSpan.FromSeconds(10));
        }

        var dialog = await DialogAsync<InstallDialog>(window);
        Assert.True(plugins.IsBlocked);
        Assert.Equal("https://other.example.com", desk.Services.Plugins.Plugins.Single().Values["server"]);

        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && !plugins.IsBlocked, "按了取消，確認視窗沒有關掉");
        Assert.Equal("https://other.example.com", Input<TextBox>(page, "信箱網址（必填）").Text);
    });

    [Fact]
    public Task Import_WaitsUntilTheInstallEnds() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var window = desk.Window;
        var page = ShowPage(window);
        var plugins = window.ViewModel.Plugins;
        var choosing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        desk.Files.ReadGate = choosing.Task;
        desk.Files.ToReadBytes = PluginFile("0.2.0");

        Click(window, ButtonWith(page, InstallText));
        await HeadlessApp.Until(() => plugins.IsBusy && plugins.IsBlocked, "按了從檔案安裝，沒有開始安裝");

        // 使用者還在選插件檔，就到「設定」畫面按「匯入設定」
        desk.SettingsFiles.ToRead = desk.Services.Transfer.Export(includeIdentity: true);
        Click(window, NavRow(window, "設定"));
        var settings = window.GetVisualDescendants().OfType<SettingsView>().Single();
        Click(window, ButtonWith(settings, "匯入設定"));
        await HeadlessApp.Until(() => Texts(settings).Contains("匯入中…"), "沒有說正在匯入");
        Assert.Empty(window.OwnedWindows);

        choosing.SetResult();
        var install = await DialogAsync<InstallDialog>(window);
        Click(install, ButtonWith(install, "安裝"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 1 && window.OwnedWindows[0] is ImportDialog, "安裝做完之後沒有開始匯入");
        Assert.Equal(["demo"], desk.Services.Installer.Pending.Select(p => p.Id));
        Assert.True(plugins.IsBlocked);

        var import = window.OwnedWindows[0];
        Click(import, ButtonWith(import, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && !plugins.IsBlocked && !plugins.IsBusy, "匯入沒有結束");
    });

    [Fact]
    public Task Restart_WithUnsavedChanges_AsksBeforeDiscarding() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var window = desk.Window;
        var page = ShowPage(window);
        var restarts = 0;
        desk.Services.RestartRequested += () => restarts++;
        await InstallAsync(desk, page, "0.2.0");
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");

        Click(window, ButtonWith(PendingBar(page), "重新啟動"));

        Assert.True(Prompt(page).IsEffectivelyVisible);
        Assert.Contains(AskToDiscard, Texts(Prompt(page)));
        Assert.Equal(0, restarts);

        Click(window, ButtonWith(Prompt(page), "繼續編輯"));

        Assert.False(Prompt(page).IsEffectivelyVisible);
        Assert.Equal(0, restarts);
        Assert.Equal("tester", Input<TextBox>(page, "帳號（必填）").Text);

        Click(window, ButtonWith(PendingBar(page), "重新啟動"));
        Click(window, ButtonWith(Prompt(page), "放棄修改"));

        Assert.Equal(1, restarts);
        Assert.False(Prompt(page).IsEffectivelyVisible);
        Assert.NotEqual("tester", Input<TextBox>(page, "帳號（必填）").Text);
    });

    [Fact]
    public Task Restart_RequestsARestart() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var window = desk.Window;
        var page = ShowPage(window);
        var restarts = 0;
        desk.Services.RestartRequested += () => restarts++;
        await InstallAsync(desk, page, "0.2.0");

        Click(window, ButtonWith(PendingBar(page), "重新啟動"));

        Assert.Equal(1, restarts);
        Assert.False(Prompt(page).IsEffectivelyVisible);
    });

    // Review Focus 5：使用者還在讀警告時按了 Enter，不能就這樣裝下去
    [Fact]
    public Task Enter_DoesNotInstall() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.1.0");

        TabTo(window, ButtonWith(page, InstallText));
        Press(window, PhysicalKey.Enter);
        var dialog = await DialogAsync<InstallDialog>(window);

        // 只送按下去：裝了的話視窗會關掉，放開的按鍵送不進去
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(dialog, Assert.Single(window.OwnedWindows));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked, "按了取消，確認視窗沒有關掉");
        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));
        Assert.Empty(desk.Services.Installer.Pending);
    });

    [Fact]
    public Task Keyboard_CanInstall_WithTab() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToReadBytes = PluginFile("0.1.0");

        TabTo(window, ButtonWith(page, InstallText));
        Press(window, PhysicalKey.Enter);
        var dialog = await DialogAsync<InstallDialog>(window);
        TabTo(dialog, ButtonWith(dialog, "安裝"));

        // 按下去視窗就關了，放開的按鍵送不進去
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        await HeadlessApp.Until(() => Texts(PendingBar(page)).Contains("重新啟動後才會裝好：示範插件 0.1.0"), "用鍵盤按「安裝」沒有排進去");
        Assert.Empty(window.OwnedWindows);

        // 按鈕擋住時焦點會不見，用鍵盤的人要回到原本的按鈕
        await HeadlessApp.Until(() => Focused(window) == ButtonWith(page, InstallText), "裝好之後焦點不見了");
    });

    // 一欄最左邊的扁平按鈕，字要和上面的文字對齊。每種風格都量，順便存下每種外觀的空白畫面
    [Fact]
    public Task FlushFlatButton_LinesUpWithTheTextAbove() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var window = desk.Window;
        var problems = new List<string>();
        foreach (var look in from style in Enum.GetValues<LookStyle>() from mode in new[] { ColorMode.Light, ColorMode.Dark } select new Appearance(style, mode, AccentColor.Teal))
        {
            desk.Services.Settings.Update(s => s with { Appearance = look });
            var theme = look.Mode == ColorMode.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
            await HeadlessApp.Until(
                () => window.Classes.Contains(look.Style.ToString().ToLowerInvariant()) && window.ActualThemeVariant == theme, $"{look} 沒有套用");

            var page = ShowPage(window);
            HeadlessApp.SaveLook(window, $"plugins-empty-{look.Style}-{look.Mode}.png".ToLowerInvariant());
            problems.Add(Misaligned(look, page, "還沒有插件", InstallText));
        }

        problems.RemoveAll(p => p.Length == 0);
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    });

    // Review Focus 5：flush 的按鈕往左伸出去，伸出去的那一段焦點外框不能被切掉
    [Fact]
    public Task FlushFlatButton_FocusRingIsNotClipped() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync(new PluginFolder()))
        {
            // 一打開這一頁就在背景檢查更新，「檢查中…」消失時，置中的整塊會往下移
            var page = ShowPage(desk.Window);
            await HeadlessApp.Until(() => !desk.Services.Updates.IsChecking && !desk.Window.ViewModel.Plugins.IsChecking, "背景檢查更新沒有結束");
            ExpectWholeFocusRing(desk.Window, ButtonWith(page, InstallText));
            ExpectWholeFocusRing(desk.Window, ButtonWith(ShowSettings(desk.Window), "匯出設定"));
        }

        await using (var desk = await OpenAsync())
            ExpectWholeFocusRing(desk.Window, ButtonWith(ShowPage(desk.Window), "測試連線"));
    });

    [Fact]
    public Task PendingInstalls_AreShown_AfterReopening() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo(), before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.2.0"), PluginManager.HostVersion));
            return Task.CompletedTask;
        });

        // 排隊是打開視窗之前的事，沒有事件可以等，一打開就要讀到
        var page = ShowPage(desk.Window);
        page.UpdateLayout();
        Assert.True(PendingBar(page).IsEffectivelyVisible);
        Assert.Contains("重新啟動後才會裝好：示範插件 0.2.0", Texts(PendingBar(page)));
    });

    [Fact]
    public Task Remove_Confirmed_PluginShowsRemovingAndBannerUpdates() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo(), before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);
        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "正常", "插件沒有連上");

        // 還沒存的修改不用問，設定本來就要刪
        Replace(window, Input<TextBox>(page, "Server 網址（必填）"), "https://other.example.com");
        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        var shown = Texts(dialog);
        Assert.Contains("要移除「示範插件」嗎？", shown);
        Assert.Contains("設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。", shown);
        Click(dialog, ButtonWith(dialog, "移除"));

        await HeadlessApp.Until(
            () => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked && StatusOf(page, "示範插件") == "重新啟動後移除" && PendingBar(page).IsEffectivelyVisible,
            "按了移除，左欄沒有變成重新啟動後移除");
        Assert.Equal(["重新啟動後才會移除：示範插件"], Texts(PendingBar(page)).Where(t => t != "重新啟動"));
        Assert.Empty(ProblemTexts(page));
        Assert.False(window.ViewModel.Plugins.IsBlocked);
        Assert.False(Prompt(page).IsEffectivelyVisible);
        await HeadlessApp.Until(() => Focused(window) == MoreButton(page), "移除之後焦點不見了");
        Assert.NotEqual("https://other.example.com", Input<TextBox>(page, "Server 網址（必填）").Text);
        Assert.Empty(desk.Services.Settings.Current.Connections);
        Assert.DoesNotContain(_secrets.Names, n => n.StartsWith(DemoSecrets, StringComparison.Ordinal));

        var menu = OpenMenu(window, page);
        Assert.All(MenuItems(menu), i =>
        {
            Assert.False(i.IsEffectivelyEnabled);
            Assert.Equal("重新啟動後就會移除", ToolTip.GetTip(i));
        });
        menu.Hide();
        Dispatcher.UIThread.RunJobs();

        // 插件已經不能存也不能測試，按了會出錯
        Assert.False(HasButton(page, "儲存"));
        Assert.False(ButtonWith(page, "測試連線").IsEffectivelyEnabled);
        Assert.Equal("重新啟動後就會移除", ToolTip.GetTip(ButtonWith(page, "測試連線")));
        window.UpdateLayout();
        Assert.False(Input<TextBox>(page, "Server 網址（必填）").IsEffectivelyEnabled);
    });

    [Fact]
    public Task Remove_Cancelled_ChangesNothing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo(), before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了取消，確認視窗沒有關掉");

        // 用 X 關掉也是取消
        ClickMenuItem(window, page, "移除整個插件…");
        dialog = await DialogAsync<ConfirmDialog>(window);
        dialog.Close();
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");

        Assert.Equal("已停用", StatusOf(page, "示範插件"));
        Assert.False(PendingBar(page).IsEffectivelyVisible);
        Assert.Empty(desk.Services.Installer.Removals);
        Assert.Single(desk.Services.Settings.Current.Connections);
        Assert.Contains(_secrets.Names, n => n.StartsWith(DemoSecrets, StringComparison.Ordinal));
        Assert.Empty(ProblemTexts(page));
        Assert.True(CanUseMenuItem(window, page, "移除整個插件…"));
    });

    [Fact]
    public Task Remove_PendingNewInstall_DisappearsFromList() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        await InstallAsync(desk, page, "0.1.0");

        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["示範插件"]), "左欄沒有列出排隊的插件");
        Assert.Equal("重新啟動後才會裝好", StatusOf(page, "示範插件"));
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Contains("示範插件", Headings(page));
        Assert.Contains("版本 0.1.0", DetailTexts(page));
        var menu = OpenMenu(window, page);
        var items = MenuItems(menu);
        Assert.Equal(["啟用", "重新啟動", "不跳通知", "新增一組連線", "移除這組連線…", "移除整個插件…"], items.Select(i => i.Header as string));
        Assert.All(items.Take(5), i =>
        {
            Assert.False(i.IsEffectivelyEnabled);
            Assert.Equal("重新啟動後才能使用", ToolTip.GetTip(i));
        });
        Assert.True(items[5].IsEffectivelyEnabled);
        menu.Hide();
        Dispatcher.UIThread.RunJobs();

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains("要移除「示範插件」嗎？", Texts(dialog));
        Assert.Contains("插件還沒裝好，移除後不會安裝。", Texts(dialog));
        Click(dialog, ButtonWith(dialog, "移除"));

        await HeadlessApp.Until(() => !window.ViewModel.Plugins.IsBlocked && PluginNames(page).Count == 0 && !PendingBar(page).IsEffectivelyVisible, "取消安裝之後，左欄或上方的提示還在");
        Assert.Contains("還沒有插件", Texts(page));
        Assert.Empty(desk.Services.Installer.Pending);
        Assert.Empty(desk.Services.Installer.Removals);
        Assert.Empty(Directory.GetFileSystemEntries(folder.Path));
        Assert.Empty(ProblemTexts(page));
    });

    [Fact]
    public Task Remove_SecretsLeft_ShowsMessage() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo(), before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);
        _secrets.FailsToDelete = _ => true;

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "移除"));

        await HeadlessApp.Until(
            () => ProblemTexts(page).Contains("插件已經排定移除，但有些密碼刪不掉，詳細內容在 log"), "密碼刪不掉沒有說");
        await HeadlessApp.Until(() => StatusOf(page, "示範插件") == "重新啟動後移除", "密碼刪不掉時沒有照樣排定移除");
        Assert.Empty(desk.Services.Settings.Current.Connections);
        Assert.Contains(_secrets.Names, n => n.StartsWith(DemoSecrets, StringComparison.Ordinal));
    });

    [Fact]
    public Task Remove_ListCannotBeSaved_ShowsMessageAndKeepsPlugin() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync(WithDemo(), before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);

        // 像別的程式開著 plugins.json
        using (new FileStream(Path.Combine(Data, "plugins.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(dialog, ButtonWith(dialog, "移除"));
            await HeadlessApp.Until(
                () => ProblemTexts(page).Contains("沒辦法移除，已安裝的插件紀錄存不進去。可能有別的程式正開著這個檔案，關掉之後再試一次"),
                "已安裝的插件紀錄存不進去沒有說");
        }

        Assert.False(window.ViewModel.Plugins.IsBlocked);
        Assert.Equal("已停用", StatusOf(page, "示範插件"));
        Assert.Empty(desk.Services.Installer.Removals);
        Assert.False(PendingBar(page).IsEffectivelyVisible);
        Assert.Single(desk.Services.Settings.Current.Connections);
        Assert.Contains(_secrets.Names, n => n.StartsWith(DemoSecrets, StringComparison.Ordinal));
        Assert.True(CanUseMenuItem(window, page, "移除整個插件…"));
    });

    [Fact]
    public Task Banner_InstallAndRemoval_JoinedWithPeriod() => HeadlessApp.RunAsync(async () =>
    {
        var folder = WithDemo();
        folder.Add("Mail", () => new FakePlugin { Info = Mail });
        await using var desk = await OpenAsync(folder, before: async services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.2.0"), PluginManager.HostVersion));
            Assert.Equal(RemoveResult.Removed, await services.Remover.RemoveAsync("Mail", "mail"));
        });

        var page = ShowPage(desk.Window);
        page.UpdateLayout();
        Assert.Contains("重新啟動後才會裝好：示範插件 0.2.0。重新啟動後才會移除：信箱", Texts(PendingBar(page)));
        Assert.Equal("重新啟動後移除", StatusOf(page, "信箱"));

        // 有新版排隊的插件還在用現在那一份，不另外列一行
        Assert.Equal(["信箱", "示範插件"], PluginNames(page).Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task RemoveDialog_RemoveIsNotDefaultButton() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var window = desk.Window;
        var page = ShowPage(window);

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        var buttons = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        Assert.Equal(["移除", "取消"], buttons.Select(b => b.Content as string));
        Assert.False(buttons[0].IsDefault);
        Assert.True(buttons[1].IsCancel);

        // 只送按下去：移除了的話視窗會關掉，放開的按鍵送不進去
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(dialog, Assert.Single(window.OwnedWindows));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了取消，確認視窗沒有關掉");
        Assert.Empty(desk.Services.Installer.Removals);
    });

    [Fact]
    public Task Removal_FolderNotDeletedAtStartup_IsListedAsRemoving() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        var folder = WithDemo();
        await using (await OpenAsync(folder, before: async services => await services.Remover.RemoveAsync("DemoPlugin", "demo")))
        {
        }

        // 像檔案總管開著那個資料夾，下次啟動刪不掉
        using var held = HeldFolder.Open(Path.Combine(folder.Path, "DemoPlugin"));
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        page.UpdateLayout();

        Assert.Equal(["示範插件"], PluginNames(page));
        Assert.Equal("重新啟動後移除", StatusOf(page, "示範插件"));
        Assert.Contains("插件的檔案還刪不掉，下次啟動再刪。", DetailTexts(page));
        Assert.Contains("重新啟動後才會移除：示範插件", Texts(PendingBar(page)));
        var menu = OpenMenu(window, page);
        Assert.All(MenuItems(menu), i =>
        {
            Assert.False(i.IsEffectivelyEnabled);
            Assert.Equal("重新啟動後就會移除", ToolTip.GetTip(i));
        });
        menu.Hide();
    });

    // 上次啟動資料夾刪不掉的插件已經移除了，通知也刪了，左側選單不列
    [Fact]
    public Task Nav_ListsDisabledBrokenAndPendingPlugins_ButNotLeftovers() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        var folder = new PluginFolder();
        folder.Add("Mail", () => new FakePlugin { Info = Mail });
        folder.Add("Chat", () => new FakePlugin { Info = Mail with { Id = "chat", Name = "聊天" } });
        folder.Add("Broken", () => new FakePlugin { Info = Mail with { Id = "Bad ID" } });
        await using (await OpenAsync(folder, before: async services => Assert.Equal(RemoveResult.Removed, await services.Remover.RemoveAsync("Mail", "mail"))))
        {
        }

        using var held = HeldFolder.Open(Path.Combine(folder.Path, "Mail"));
        await using var desk = await OpenAsync(folder, seenWelcome: true, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            return Task.CompletedTask;
        });
        var window = desk.Window;

        Assert.Equal(["聊天", "Broken", "示範插件", "信箱"], window.ViewModel.Plugins.Items.Select(i => i.Name));
        Assert.Equal("已停用", window.ViewModel.Plugins.Items[0].StatusText);

        // 「Broken」不知道是哪一組連線，記不住順序，固定排在最後面
        Assert.Equal(["所有通知", "稍後提醒", "已加星號", "回收桶", "聊天", "示範插件", "Broken", "插件", "設定"], NavTexts(window));
        Assert.Equal("plugin:chat", ((SideNavItem)NavRow(window, "聊天").DataContext!).Key);
        Assert.Equal("plugin:demo", ((SideNavItem)NavRow(window, "示範插件").DataContext!).Key);

        // 還沒有通知可以看，但點得進去
        Click(window, NavRow(window, "Broken"));
        Assert.Equal("Broken", window.ViewModel.Notifications.Heading);
        Assert.Contains("還沒有通知", Texts(window));
        Click(window, NavRow(window, "示範插件"));
        Assert.Equal(ListPlace.Plugin("demo", "示範插件"), window.ViewModel.Notifications.Place);
        Assert.Contains("還沒有通知", Texts(window));
    });

    // 從插件檔裝的那一份載入失敗，手動放的資料夾是同一個識別碼、載入好了。兩列的通知是同一組連線
    [Fact]
    public Task Nav_ListsOneRowPerConnection_EvenWhenAFailedCopyHasTheSameId() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using (await OpenAsync(folder, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            var queued = Assert.Single(Directory.GetDirectories(folder.Path));
            File.WriteAllText(Path.Combine(queued, "DemoPlugin.dll"), "不是真的 DLL");
            return Task.CompletedTask;
        }))
        {
        }

        folder.Add("Zzz", () => new FakePlugin { Info = Mail with { Id = "demo", Name = "手動放的示範插件" } });
        await using var desk = await OpenAsync(folder, seenWelcome: true);
        var window = desk.Window;
        Assert.Equal(["手動放的示範插件", "示範插件"], window.ViewModel.Plugins.Items.Select(i => i.Name));
        Assert.All(window.ViewModel.Plugins.Items, i => Assert.Equal("demo", i.ConnectionId));

        Assert.Equal(["所有通知", "稍後提醒", "已加星號", "回收桶", "手動放的示範插件", "插件", "設定"], NavTexts(window));
        Assert.Equal("plugin:demo", ((SideNavItem)NavRow(window, "手動放的示範插件").DataContext!).Key);
    });

    [Fact]
    public Task RemovedPluginWhileSelected_FallsBackToAll() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder(), seenWelcome: true, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            return Task.CompletedTask;
        });
        var window = desk.Window;
        Click(window, NavRow(window, "示範插件"));
        Assert.Equal(ListPlace.Plugin("demo", "示範插件"), window.ViewModel.Notifications.Place);

        // 取消還沒裝好的插件，那一列就不見了
        var queued = Assert.Single(desk.Services.Installer.Pending);
        Assert.Equal(RemoveResult.InstallCancelled, await Task.Run(() => desk.Services.Remover.RemoveAsync(queued.Folder, queued.Id), TestContext.Current.CancellationToken));

        await HeadlessApp.Until(() => NavTexts(window).SequenceEqual(["所有通知", "稍後提醒", "已加星號", "回收桶", "插件", "設定"]), "取消安裝之後，選單還列著那個插件");
        Assert.Equal("所有通知", window.ViewModel.SelectedNav?.Text);
        Assert.True(NavRow(window, "所有通知").IsChecked);
        Assert.Equal(ListPlace.All, window.ViewModel.Notifications.Place);
        Assert.True(window.ViewModel.ShowsNotifications);
    });

    [Fact]
    public Task Remove_SettingsCannotBeSaved_ShowsMessage() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync(WithDemo(), before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);

        // 像別的程式開著 settings.json
        using (new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(dialog, ButtonWith(dialog, "移除"));
            await HeadlessApp.Until(
                () => !window.ViewModel.Plugins.IsBlocked && ProblemTexts(page).Contains("插件已經排定移除，但設定存不進去，詳細內容在 log"),
                "設定存不進去沒有說");
        }

        Assert.Equal("重新啟動後移除", StatusOf(page, "示範插件"));
        Assert.Contains("重新啟動後才會移除：示範插件", Texts(PendingBar(page)));
        Assert.DoesNotContain(_secrets.Names, n => n.StartsWith(DemoSecrets, StringComparison.Ordinal));
    });

    // 從檔案新裝的插件重新啟動後載入失敗，Commit 已經拿掉 plugins.json 那一筆、刪掉資料夾，左欄那一列還在
    [Fact]
    public Task Remove_FailedNewInstallWithoutRecord_ShowsRemoving() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using (await OpenAsync(folder, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            var queued = Assert.Single(Directory.GetDirectories(folder.Path));
            File.WriteAllText(Path.Combine(queued, "DemoPlugin.dll"), "不是真的 DLL");
            return Task.CompletedTask;
        }))
        {
        }

        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Equal("沒有載入", StatusOf(page, "示範插件"));
        var broken = Assert.Single(desk.Services.Plugins.Broken);
        Assert.False(desk.Services.Installer.IsRecorded(broken.Folder!));

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "移除"));

        await HeadlessApp.Until(
            () => !window.ViewModel.Plugins.IsBlocked && StatusOf(page, "示範插件") == "重新啟動後移除", "載入失敗、沒有紀錄的插件移除後，左欄沒有變成重新啟動後移除");
        Assert.Empty(window.OwnedWindows);
        Assert.Empty(ProblemTexts(page));
        Assert.False(CanUseMenuItem(window, page, "移除整個插件…"));
    });

    [Fact]
    public Task Remove_BrokenPlugin_StaysListedAsRemoving() => HeadlessApp.RunAsync(async () =>
    {
        var folder = WithDemo();
        folder.Add("Broken", () => throw new InvalidOperationException("建構式壞掉了"));
        folder.Add("Other", () => throw new InvalidOperationException("建構式壞掉了"));
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "Broken"));
        Assert.Equal("沒有載入", StatusOf(page, "Broken"));

        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "移除"));

        await HeadlessApp.Until(() => !window.ViewModel.Plugins.IsBlocked && StatusOf(page, "Broken") == "重新啟動後移除", "沒有載入的插件移除後，左欄沒有變成重新啟動後移除");
        Assert.Equal(["示範插件", "Broken", "Other"], PluginNames(page));
        Assert.Equal("沒有載入", StatusOf(page, "Other"));
        Assert.Contains("重新啟動後才會移除：Broken", Texts(PendingBar(page)));
        Assert.False(CanUseMenuItem(window, page, "移除整個插件…"));
    });

    [Fact]
    public Task Remove_BrokenPlugin_ListCannotBeSaved_ShowsMessageAndKeepsIt() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var folder = WithDemo();
        folder.Add("Broken", () => throw new InvalidOperationException("建構式壞掉了"));
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "Broken"));
        ClickMenuItem(window, page, "移除整個插件…");
        var dialog = await DialogAsync<ConfirmDialog>(window);

        using (new FileStream(Path.Combine(Data, "plugins.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(dialog, ButtonWith(dialog, "移除"));
            await HeadlessApp.Until(
                () => ProblemTexts(page).Any(t => t.StartsWith("沒辦法移除，已安裝的插件紀錄存不進去", StringComparison.Ordinal)),
                "已安裝的插件紀錄存不進去沒有說");
        }

        Assert.Equal("沒有載入", StatusOf(page, "Broken"));
        Assert.True(CanUseMenuItem(window, page, "移除整個插件…"));
    });

    [Fact]
    public Task Rename_ShowsTheNewName_InTheListAndHeading() => HeadlessApp.RunAsync(async () =>
    {
        // 英文名稱在每種語系的排序都一樣
        await using var desk = await OpenAsync(Named(("alpha", "Alpha"), ("beta", "Beta")));
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Equal(["Alpha", "Beta"], PluginNames(page));
        Assert.Equal("Alpha", TitleOf(page));

        Rename(window, page, "Gamma");
        Click(window, ButtonWith(page, "儲存"));

        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["Beta", "Gamma"]), "左欄沒有換成新名稱，或沒有依新名稱排序");
        Assert.True(PluginButton(page, "Gamma").IsChecked);
        Assert.Contains("Gamma", Headings(page));
        Assert.DoesNotContain("Alpha", Headings(page));
        Assert.Contains("已儲存，還沒啟用", Texts(page));
        Assert.Equal("Gamma", TitleOf(page));
        Assert.False(HasButton(page, "儲存"));
        Assert.Equal("Gamma", desk.Services.Settings.Current.Connections.Single(c => c.ConnectionId == "alpha").DisplayName);
    });

    // Review Focus 4：識別碼不同、名稱一樣的兩個插件
    [Fact]
    public Task TwoPluginsWithTheSameName_AreBothListed() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(Named(("mail-b", "郵件"), ("mail-a", "郵件")));
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Equal(["郵件", "郵件"], PluginNames(page));

        // 名稱一樣時依識別碼排，第二個是 mail-b
        Click(window, PluginButtons(page).ElementAt(1));
        Assert.Equal("mail-b", window.ViewModel.Plugins.Selected!.Entry!.ConnectionId);
        Rename(window, page, "公司郵件");
        Click(window, ButtonWith(page, "儲存"));

        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["公司郵件", "郵件"]), "左欄沒有換成新名稱");
        Assert.True(PluginButton(page, "公司郵件").IsChecked);
        Assert.Contains("公司郵件", Headings(page));
        Assert.Equal("已停用", StatusOf(page, "公司郵件"));
        Assert.Equal("已停用", StatusOf(page, "郵件"));
    });

    [Fact]
    public Task DiscardChanges_AlsoUndoesTheDisplayName() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(DemoAndMail());
        var window = desk.Window;
        var page = ShowPage(window);
        Click(window, PluginButton(page, "示範插件"));
        Assert.False(HasButton(page, "儲存"));

        Rename(window, page, "我的示範");
        Assert.True(ButtonWith(page, "儲存").IsEffectivelyEnabled);
        Click(window, ButtonWith(page, "放棄修改"));

        Assert.Equal("示範插件", TitleOf(page));
        Assert.False(HasButton(page, "儲存"));

        // 只改了顯示名稱，換插件也要先問
        Rename(window, page, "我的示範");
        Click(window, PluginButton(page, "信箱"));
        Assert.Contains(AskToDiscard, Texts(page));
        Click(window, ButtonWith(Prompt(page), "放棄修改"));
        Click(window, PluginButton(page, "示範插件"));

        Assert.Equal("示範插件", TitleOf(page));
        Assert.Contains("示範插件", PluginNames(page));
        Assert.Empty(desk.Services.Settings.Current.Connections);
    });

    // 示範插件還沒設定，必填的密碼是空的，只改名稱也要存得進去
    [Fact]
    public Task Rename_BeforeTheFormIsFilledIn_SavesTheName() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        Rename(window, page, "公司的聊天室");
        Click(window, ButtonWith(page, "儲存"));

        await HeadlessApp.Until(() => PluginNames(page).SequenceEqual(["公司的聊天室"]), "左欄沒有換成新名稱");
        Assert.Contains("已儲存，還沒啟用", Texts(page));
        Assert.Contains("公司的聊天室", Headings(page));
        var stored = desk.Services.Settings.Current.Connections.Single();
        Assert.Equal(("公司的聊天室", false), (stored.DisplayName, stored.IsEnabled));
    });

    [Fact]
    public Task NotEnabled_WithChanges_PrimaryIsSaveAndEnable() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");

        Assert.True(ButtonWith(page, "儲存並啟用").IsEffectivelyEnabled);
        Assert.True(ButtonWith(page, "儲存").IsEffectivelyEnabled);
        Assert.False(HasButton(page, "啟用"));
        Assert.Contains("primary", ButtonWith(page, "儲存並啟用").Classes);
        Assert.DoesNotContain("primary", ButtonWith(page, "儲存").Classes);
        Assert.Equal(["測試連線", "放棄修改", "儲存", "儲存並啟用"], ActionButtons(page));
        Assert.True(ToolTip.GetShowOnDisabled(ButtonWith(page, "儲存並啟用")));
    });

    [Fact]
    public Task NotEnabled_NoChanges_PrimaryIsEnable() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services => SaveDemoAsync(services, "normal"));
        var window = desk.Window;
        var page = ShowPage(window);

        Assert.Equal(["測試連線", "啟用"], ActionButtons(page));
        Assert.True(ButtonWith(page, "啟用").IsEffectivelyEnabled);

        Click(window, ButtonWith(page, "啟用"));

        // 等於「更多操作」選單的「啟用」，不顯示訊息
        await HeadlessApp.Until(() => HasMenuItem(window, page, "停用"), "按了「啟用」沒有啟用");
        Assert.Null(window.ViewModel.Plugins.Detail!.Message);
        Assert.Equal(["測試連線"], ActionButtons(page));
    });

    [Fact]
    public Task Enabled_OnlySave() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: async services =>
        {
            await SaveDemoAsync(services, "normal");
            await services.Plugins.SetEnabledAsync("demo", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);

        Assert.Equal(["測試連線"], ActionButtons(page));

        Type(window, Input<TextBox>(page, "帳號（必填）"), "other");

        Assert.Equal(["測試連線", "放棄修改", "儲存"], ActionButtons(page));
        Assert.Contains("primary", ButtonWith(page, "儲存").Classes);
        Assert.True(ButtonWith(page, "儲存").IsEffectivelyEnabled);
    });

    [Fact]
    public Task SaveAndEnable_SavesEnablesAndSaysSo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);

        Click(window, ButtonWith(page, "儲存並啟用"));

        await HeadlessApp.Until(() => Texts(page).Contains("已儲存並啟用"), "按了「儲存並啟用」沒有說存好並啟用了");
        Assert.True(desk.Services.Settings.Current.Connections.Single(c => c.ConnectionId == "demo").IsEnabled);
        Assert.Equal("tester", DemoOf(desk).Values["account"]);
        Assert.True(HasMenuItem(window, page, "停用"));
        Assert.Equal(["測試連線"], ActionButtons(page));
        Assert.False(window.ViewModel.Plugins.Detail!.MessageIsProblem);
    });

    [Fact]
    public Task SaveAndEnable_ShowsProgress() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        var detail = window.ViewModel.Plugins.Detail!;
        var messages = new List<(string Message, string Button)>();
        detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginDetailViewModel.Message) && detail.Message is { } message) messages.Add((message, detail.PrimaryText));
        };

        Click(window, ButtonWith(page, "儲存並啟用"));

        await HeadlessApp.Until(() => Texts(page).Contains("已儲存並啟用"), "按了「儲存並啟用」沒有說存好並啟用了");
        Assert.Equal(["儲存中…", "啟用中…"], messages.Select(m => m.Message));

        // 存好之後就沒有還沒存的修改了，按鈕上的字不能做到一半變成「啟用」
        Assert.All(messages, m => Assert.Equal("儲存並啟用", m.Button));
    });

    [Fact]
    public Task SaveAndEnable_FieldProblems_NothingSavedOrEnabled() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Replace(window, Input<TextBox>(page, "Server 網址（必填）"), "");

        Click(window, ButtonWith(page, "儲存並啟用"));

        await HeadlessApp.Until(() => Problems(page).Count == 3, "沒有三個「還沒填」");
        var detail = window.ViewModel.Plugins.Detail!;
        Assert.Null(detail.Message);
        Assert.DoesNotContain(Texts(page), t => t is "儲存中…" or "啟用中…" or "已儲存並啟用");
        Assert.Empty(desk.Services.Settings.Current.Connections);
        Assert.False(detail.IsInUse);
        Assert.True(ButtonWith(page, "儲存並啟用").IsEffectivelyEnabled);
        Assert.True(HasMenuItem(window, page, "啟用"));
    });

    [Fact]
    public Task SaveAndEnable_EnableFails_SaysSavedButNotEnabled() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        var detail = window.ViewModel.Plugins.Detail!;

        // 設定存好了，在要啟用之前像別的程式開著 settings.json
        FileStream? locked = null;
        detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginDetailViewModel.Message) && detail.Message == "啟用中…" && locked is null)
                locked = new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        };

        try
        {
            Click(window, ButtonWith(page, "儲存並啟用"));
            await HeadlessApp.Until(() => detail.Message?.StartsWith("已儲存，但沒有啟用：", StringComparison.Ordinal) == true, "沒有說啟用失敗");
        }
        finally
        {
            locked?.Dispose();
        }

        Assert.Equal("已儲存，但沒有啟用：設定檔存不進去，可能有別的程式正開著，請再試一次。", detail.Message);
        Assert.True(detail.MessageIsProblem);
        Assert.Equal("tester", DemoOf(desk).Values["account"]);
        Assert.False(detail.IsInUse);
        Assert.True(HasMenuItem(window, page, "啟用"));
        Assert.Equal(["測試連線", "啟用"], ActionButtons(page));
    });

    [Fact]
    public Task SaveAndEnable_WhileRunning_TipsSayWhatIsRunning() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        var detail = window.ViewModel.Plugins.Detail!;
        string?[] Tips() => [detail.PrimaryTip, detail.TestTip, detail.ToggleState.Reason, detail.RestartState.Reason, detail.RemoveState.Reason];

        // 存好之後擋住設定檔，讓啟用失敗，留下一個存好、沒啟用的插件，再按一次「啟用」
        FileStream? locked = null;
        string?[]? savingTips = null;
        detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginDetailViewModel.Message) && detail.Message == "啟用中…" && locked is null)
            {
                savingTips = Tips();
                locked = new FileStream(Path.Combine(Data, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            }
        };

        try
        {
            Click(window, ButtonWith(page, "儲存並啟用"));
            await HeadlessApp.Until(() => detail.Message?.StartsWith("已儲存，但沒有啟用：", StringComparison.Ordinal) == true, "沒有說啟用失敗");
        }
        finally
        {
            locked?.Dispose();
        }

        const string savingAndEnabling = "正在儲存並啟用，完成後才能操作";
        Assert.Equal([savingAndEnabling, savingAndEnabling, savingAndEnabling, savingAndEnabling, savingAndEnabling], Assert.IsType<string?[]>(savingTips));

        string?[]? enablingTips = null;
        detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginDetailViewModel.RemoveState) && !detail.CanPrimary && enablingTips is null)
                enablingTips = Tips();
        };
        Click(window, ButtonWith(page, "啟用"));
        await HeadlessApp.Until(() => detail.IsInUse, "按了「啟用」沒有啟用");

        const string enabling = "正在啟用，完成後才能操作";
        Assert.Equal([enabling, enabling, enabling, enabling, enabling], Assert.IsType<string?[]>(enablingTips));
    });

    [Fact]
    public Task PlainSave_DoesNotEnable() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);

        Click(window, ButtonWith(page, "儲存"));

        await HeadlessApp.Until(() => Texts(page).Contains("已儲存，還沒啟用"), "按了儲存沒有說存好了");
        Assert.False(desk.Services.Settings.Current.Connections.Single(c => c.ConnectionId == "demo").IsEnabled);
        Assert.True(HasMenuItem(window, page, "啟用"));
        Assert.Equal(["測試連線", "啟用"], ActionButtons(page));
    });

    [Fact]
    public Task SaveAndEnable_PressedTwice_RunsOnce() => HeadlessApp.RunAsync(async () =>
    {
        var mail = new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
        };
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        await using var desk = await OpenAsync(folder);
        var window = desk.Window;
        var page = ShowPage(window);
        Replace(window, Input<TextBox>(page, "信箱網址（必填）"), "https://other.example.com");
        var detail = window.ViewModel.Plugins.Detail!;
        var messages = new List<string>();
        var pressable = new List<string>();
        var again = new List<Task>();
        detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PluginDetailViewModel.Message) || detail.Message is not { } message) return;
            messages.Add(message);

            // 存的時候，和存好之後、啟用之前的空檔，又按一次
            if (message is "儲存中…" or "啟用中…")
            {
                if (detail.CanPrimary) pressable.Add(message);
                again.Add(detail.SaveOrEnableAsync());
            }
        };

        Click(window, ButtonWith(page, "儲存並啟用"));
        await HeadlessApp.Until(() => Texts(page).Contains("已儲存並啟用"), "沒有說存好並啟用了");
        await Task.WhenAll(again);
        Assert.Equal(2, again.Count);
        Assert.Empty(pressable);

        await mail.NextRunAsync();
        await mail.ExpectNoNewRunAsync();
        Assert.Equal(1, mail.Runs);
        Assert.Equal(["儲存中…", "啟用中…"], messages);

        // 已經啟用，沒有修改，再按也不會再存或啟用
        await detail.SaveOrEnableAsync();
        Assert.Equal(["儲存中…", "啟用中…"], messages);
    });

    [Fact]
    public Task SaveAndEnable_WhileEnabling_NothingElseCanBeUsed() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");
        Type(window, Input<TextBox>(page, "密碼（必填）"), FakePassword);
        var detail = window.ViewModel.Plugins.Detail!;
        var seen = new List<string>();
        detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PluginDetailViewModel.Message) || detail.Message != "啟用中…") return;

            // 存好了，正在啟用
            if (detail.CanEdit) seen.Add("欄位能改");
            if (detail.CanTest) seen.Add("「測試連線」能按");
            if (detail.CanSave) seen.Add("「儲存」和「放棄修改」能按");
            if (detail.CanPrimary) seen.Add("「儲存並啟用」能按");
            seen.Add("checked");
        };

        Click(window, ButtonWith(page, "儲存並啟用"));
        await HeadlessApp.Until(() => Texts(page).Contains("已儲存並啟用"), "沒有說存好並啟用了");

        Assert.Equal(["checked"], seen);
        Assert.True(Input<TextBox>(page, "帳號（必填）").IsEffectivelyEnabled);
        Assert.True(ButtonWith(page, "測試連線").IsEffectivelyEnabled);
    });

    [Fact]
    public Task SaveAndEnable_Buttons_FitAtTheMinimumWindowWidth() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(seenWelcome: true);
        var window = desk.Window;
        var page = ShowPage(window);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");

        Appearance[] looks =
        [
            Appearance.Default,
            .. from style in Enum.GetValues<LookStyle>() from mode in new[] { ColorMode.Light, ColorMode.Dark } select new Appearance(style, mode, AccentColor.Teal),
        ];
        foreach (var look in looks)
        {
            desk.Services.Settings.Update(s => s with { Appearance = look });
            await HeadlessApp.Until(() => window.Classes.Contains(look.Style.ToString().ToLowerInvariant()) && window.ViewModel.Appearance == look, $"{look} 沒有套用");
            window.Width = window.MinWidth;
            window.UpdateLayout();

            var buttons = ActionButtons(page).Select(text => ButtonWith(page, text)).ToList();
            Assert.Equal(4, buttons.Count);
            for (var i = 0; i < buttons.Count; i++)
            {
                var area = Area(buttons[i], page);
                Assert.True(area.Left >= -0.5 && area.Right <= page.Bounds.Width + 0.5, $"{look}：「{buttons[i].Content}」超出畫面，右邊 {area.Right}，畫面寬 {page.Bounds.Width}");
                for (var j = 0; j < i; j++)
                    Assert.False(area.Intersects(Area(buttons[j], page).Deflate(0.5)), $"{look}：「{buttons[i].Content}」蓋到「{buttons[j].Content}」");

                ExpectTextIsWhole(buttons[i], look);
            }
        }
    });

    private static List<string> ActionButtons(PluginsView page)
    {
        var names = new[] { "測試連線", "啟用", "儲存並啟用", "儲存", "放棄修改" };
        return [.. page.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.Content is string text && names.Contains(text))
            // 「測試連線」在表單裡，其他的在下面的長條
            // 按鈕放開後還在從 98% 彈回來，用 Area 量會往下偏一點，順序就反了。Bounds 不受縮放影響
            .OrderBy(b => b.Name == "TestButton" ? 0 : 1).ThenBy(b => b.Bounds.Top).ThenBy(b => b.Bounds.Left)
            .Select(b => (string)b.Content!)];
    }

    // 會安裝插件的測試用自己的 plugins 資料夾。共用的那一份別的測試也在用，啟動時會刪掉沒記錄的資料夾
    private static PluginFolder WithDemo()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        return folder;
    }

    private static PluginEntry DemoOf(Desk desk) => desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo");

    private static PluginsView ShowPage(MainWindow window)
    {
        Click(window, NavRow(window, "插件"));
        return window.GetVisualDescendants().OfType<PluginsView>().Single();
    }

    private static SettingsView ShowSettings(MainWindow window)
    {
        Click(window, NavRow(window, "設定"));
        return window.GetVisualDescendants().OfType<SettingsView>().Single();
    }

    // 按鈕上的字和上面的文字，左邊相差 1 以上就回傳說明，對齊的話回傳空字串
    private static string Misaligned(Appearance look, Control root, string above, string button)
    {
        root.UpdateLayout();
        var heading = Assert.Single(root.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == above);
        var text = Assert.Single(ButtonWith(root, button).GetVisualDescendants().OfType<TextBlock>());
        var offset = Area(text, root).Left - Area(heading, root).Left;
        return Math.Abs(offset) < 1 ? "" : $"{look}：「{button}」的字比「{above}」往右 {offset:0.#}";
    }

    // 扁平按鈕的焦點外框是按鈕自己的邊框，2 個點粗。被父層切掉的那一邊，有焦點前後的顏色不會變
    private static void ExpectWholeFocusRing(MainWindow window, Button button)
    {
        // 按鈕在捲動區看不到的地方時，Tab 到它會先捲過去，所以拍第一張之前就捲好
        window.FocusManager!.Focus(null);
        button.BringIntoView();
        window.UpdateLayout();
        using var before = window.CaptureRenderedFrame()!;
        var moved = Area(button, window);
        TabTo(window, button);
        window.UpdateLayout();
        using var after = window.CaptureRenderedFrame()!;

        // 兩張畫面比的是同一個位置。按鈕移動過的話，比到的是別的東西，失敗的原因會看錯
        var area = Area(button, window);
        Assert.True(area == moved, $"「{button.Content}」在量的時候移動了：{moved} 變成 {area}");
        foreach (var clip in button.GetVisualAncestors().Where(v => v.ClipToBounds))
            Assert.True(Area(clip, window).Contains(area), $"「{button.Content}」被 {clip.GetType().Name} 切掉了：{area} 不在 {Area(clip, window)} 裡");

        var accent = ((ISolidColorBrush)window.FindResource("DeskKitAccentBrush")!).Color;
        var (left, top) = ((int)Math.Round(area.Left), (int)Math.Round(area.Top));
        var (right, bottom) = ((int)Math.Round(area.Right) - 1, (int)Math.Round(area.Bottom) - 1);
        var (x, y) = ((left + right) / 2, (top + bottom) / 2);
        Side("左邊", Enumerable.Range(left, 3).Select(i => (i, y)));
        Side("右邊", Enumerable.Range(right - 2, 3).Select(i => (i, y)));
        Side("上面", Enumerable.Range(top, 3).Select(i => (x, i)));
        Side("下面", Enumerable.Range(bottom - 2, 3).Select(i => (x, i)));

        void Side(string name, IEnumerable<(int X, int Y)> points) => Assert.True(
            points.Any(p => IsNear(Pixel(after, p), accent) && !IsNear(Pixel(before, p), accent)),
            $"「{button.Content}」的焦點外框{name}不見了");
    }

    // 外框的邊緣不一定剛好在整數的位置，顏色會差一點點
    private static bool IsNear(Color a, Color b) => Math.Abs(a.R - b.R) <= 16 && Math.Abs(a.G - b.G) <= 16 && Math.Abs(a.B - b.B) <= 16;

    private static Color Pixel(WriteableBitmap frame, (int X, int Y) point)
    {
        using var buffer = frame.Lock();
        var bytes = new byte[4];
        Marshal.Copy(buffer.Address + (point.Y * buffer.RowBytes) + (point.X * 4), bytes, 0, 4);
        return buffer.Format == PixelFormat.Bgra8888 ? Color.FromRgb(bytes[2], bytes[1], bytes[0]) : Color.FromRgb(bytes[0], bytes[1], bytes[2]);
    }

    // 頁面的大標題，和右欄插件名稱那種區塊標題
    private static List<string> Headings(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && (t.Classes.Contains("heading") || t.Classes.Contains("name") || t.Classes.Contains("subheading"))).Select(t => t.Text!)];

    // 右欄的文字，不含左欄的插件清單
    private static List<string> DetailTexts(PluginsView page) =>
        [.. page.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Text is { Length: > 0 } && t.FindAncestorOfType<RadioButton>() is null)
            .Select(t => t.Text!)];

    private static IEnumerable<RadioButton> PluginButtons(PluginsView page) =>
        page.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible);

    private static List<string> PluginNames(PluginsView page) => [.. PluginButtons(page).Select(r => Texts(r)[0])];

    private static RadioButton PluginButton(PluginsView page, string name) => Assert.Single(PluginButtons(page), r => Texts(r)[0] == name);

    // 左欄的狀態是圖示加短短的字，原因在 tooltip 和報讀名稱
    private static Control StatusIcon(PluginsView page, string name) =>
        Assert.Single(PluginButton(page, name).GetVisualDescendants().OfType<Control>(), c => c.Name == "StatusIcon");

    private static string StatusOf(PluginsView page, string name) => AutomationProperties.GetName(StatusIcon(page, name)) ?? "";

    private static Control Prompt(PluginsView page) => page.FindControl<Control>("DiscardPrompt")!;

    private static Control PendingBar(PluginsView page) => page.FindControl<Control>("PendingInstalls")!;

    private static List<string> ProblemTexts(Visual root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Classes.Contains("problem") && t.Text is { Length: > 0 }).Select(t => t.Text!)];

    // 選插件檔、按「安裝」，等到說要重新啟動
    private static async Task InstallAsync(Desk desk, PluginsView page, string version)
    {
        desk.Files.ToReadBytes = PluginFile(version);
        Click(desk.Window, ButtonWith(page, InstallText));
        var dialog = await DialogAsync<InstallDialog>(desk.Window);
        Click(dialog, ButtonWith(dialog, "安裝"));
        await HeadlessApp.Until(
            () => desk.Window.OwnedWindows.Count == 0 && !desk.Window.ViewModel.Plugins.IsBlocked && PendingBar(page).IsEffectivelyVisible,
            "按了安裝沒有排進去");
    }

    /// <summary>
    /// 示範插件的插件檔，和維護者打包出來的一樣，說明檔寫 <paramref name="version"/>。
    /// <paramref name="withBrokenEntry"/> 的話多一個壓縮資料壞掉的項目，目錄和標頭都正常，要解開時才會發現。
    /// 換了 <paramref name="id"/> 的只能測到「重新啟動後才會裝好」，裡面的程式還是示範插件。
    /// </summary>
    private static byte[] PluginFile(string version, bool withBrokenEntry = false, string id = "demo", string name = "示範插件")
    {
        const string broken = "broken.txt";
        var manifest = new PluginManifest("DemoPlugin", id, name, Version.Parse(version), new Version(0, 1, 0));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry(PluginManifest.FileName).Open()) entry.Write(Encoding.UTF8.GetBytes(manifest.ToJson()));
            foreach (var file in Directory.GetFiles(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin")))
                zip.CreateEntryFromFile(file, Path.GetFileName(file));
            if (withBrokenEntry)
            {
                using var entry = zip.CreateEntry(broken, CompressionLevel.Optimal).Open();
                entry.Write(Encoding.UTF8.GetBytes(new string('x', 1000)));
            }
        }

        var bytes = stream.ToArray();
        if (!withBrokenEntry) return bytes;

        // 0xFF 是 deflate 不存在的區塊種類，解壓時丟 InvalidDataException。本機標頭 30 byte 之後接檔名和 extra 欄位，再來才是壓縮資料
        var entryName = Encoding.UTF8.GetBytes(broken);
        for (var at = 0; at + 30 + entryName.Length <= bytes.Length; at++)
        {
            if (bytes[at] != 0x50 || bytes[at + 1] != 0x4B || bytes[at + 2] != 3 || bytes[at + 3] != 4) continue;
            if (!bytes.AsSpan(at + 30, entryName.Length).SequenceEqual(entryName)) continue;
            bytes[at + 30 + BitConverter.ToUInt16(bytes, at + 26) + BitConverter.ToUInt16(bytes, at + 28)] = 0xFF;
            return bytes;
        }

        throw new InvalidOperationException($"插件檔裡找不到 {broken}。");
    }

    private List<string> LogLines()
    {
        var folder = Path.Combine(Data, "logs");
        return Directory.Exists(folder) ? [.. Directory.GetFiles(folder, "*.log").SelectMany(File.ReadAllLines)] : [];
    }

    // 用螢幕報讀程式會讀到的名稱找，所以找得到就代表名稱是對的
    private static IEnumerable<Control> Inputs(Visual root) =>
        root.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.TemplatedParent is null);

    private static T Input<T>(Visual root, string name)
        where T : Control => Assert.Single(Inputs(root).OfType<T>(), c => AutomationProperties.GetName(c) == name);

    private static bool HasInput(Visual root, string name) => Inputs(root).Any(c => AutomationProperties.GetName(c) == name);

    // 按鉛筆，改好按 Enter
    private static void Rename(Window window, PluginsView page, string name)
    {
        Click(window, page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RenameButton" && b.IsEffectivelyVisible));
        Replace(window, Input<TextBox>(page, "名稱"), name);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.UpdateLayout();
    }

    // 右欄的標題，包含還沒儲存的名稱
    private static string TitleOf(PluginsView page) =>
        page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("name") && t.IsEffectivelyVisible).Text!;

    // 「載入清單」或「重新載入」
    private static Button LoadButton(Visual root, string field) =>
        Assert.Single(Inputs(root).OfType<Button>(), b => AutomationProperties.GetName(b)?.StartsWith(field + "：", StringComparison.Ordinal) == true);

    private static IEnumerable<ToggleSwitch> Options(Visual root) => Inputs(root).OfType<ToggleSwitch>().Where(c => c.DataContext?.GetType().Name == "OptionModel");

    private static ToggleSwitch Option(Visual root, string label) => Assert.Single(Options(root), c => c.DataContext!.ToString() == label);

    private static bool HasOption(Visual root, string label) => Options(root).Any(c => c.DataContext!.ToString() == label);

    private static List<Rect> Problems(PluginsView page)
    {
        page.UpdateLayout();
        return [.. page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text == "還沒填").Select(t => Area(t, page)).OrderBy(a => a.Top)];
    }

    private static Rect Area(Visual control, Visual root) => new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    // 「更多操作」是圖示按鈕，用螢幕報讀的名稱找
    private static Button MoreButton(Visual root) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "更多操作");

    // 選單關著的時候項目不在畫面上，綁定的文字和能不能按都不會更新，所以要先按「更多操作」打開
    private static MenuFlyout OpenMenu(Window window, PluginsView page)
    {
        var more = MoreButton(page);
        Click(window, more);
        var menu = Assert.IsType<MenuFlyout>(more.Flyout);
        Assert.True(menu.IsOpen, "按了「更多操作」沒有打開選單");
        return menu;
    }

    private static List<MenuItem> MenuItems(MenuFlyout menu) => [.. menu.Items.OfType<MenuItem>()];

    private static MenuItem MenuItemWith(MenuFlyout menu, string header) =>
        Assert.Single(MenuItems(menu), i => i.IsEffectivelyVisible && i.Header as string == header);

    // 看完就關起來，不然下一次點畫面會先被拿去關選單
    private static T ReadMenu<T>(Window window, PluginsView page, Func<MenuFlyout, T> read)
    {
        var menu = OpenMenu(window, page);
        try
        {
            return read(menu);
        }
        finally
        {
            menu.Hide();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // 看得到的每一項不能用的原因，由上到下。能用的是 null
    private static List<string?> MenuReasons(Window window, PluginsView page) => ReadMenu(window, page, menu =>
        MenuItems(menu).Where(i => i.IsEffectivelyVisible).Select(i => i.IsEffectivelyEnabled ? null : ToolTip.GetTip(i) as string).ToList());

    private static bool HasMenuItem(Window window, PluginsView page, string header) =>
        ReadMenu(window, page, menu => MenuItems(menu).Any(i => i.IsEffectivelyVisible && i.Header as string == header));

    private static bool CanUseMenuItem(Window window, PluginsView page, string header) =>
        ReadMenu(window, page, menu => MenuItemWith(menu, header).IsEffectivelyEnabled);

    // 點了項目選單會自己關起來
    private static void ClickMenuItem(Window window, PluginsView page, string header)
    {
        var menu = OpenMenu(window, page);
        var item = MenuItemWith(menu, header);
        Assert.True(item.IsEffectivelyEnabled, $"「{header}」不能按");
        Click(window, item);
        Assert.False(menu.IsOpen, $"按了「{header}」選單沒有關起來");
    }

    private static void Type(Window window, Control input, string text)
    {
        input.Focus();
        window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Replace(Window window, TextBox input, string text)
    {
        input.Focus();
        input.SelectAll();
        if (text.Length == 0) Press(window, PhysicalKey.Delete);
        else window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
    }

    private static PluginFolder DemoAndMail()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Mail", () => new FakePlugin
        {
            Info = Mail,
            Fields =
            [
                new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true },
                new SettingField("password", "密碼", FieldKind.Secret) { IsRequired = true },
            ],
        });
        return folder;
    }

    // 沒有欄位的假插件，資料夾名稱照順序編號
    private static PluginFolder Named(params (string Id, string Name)[] plugins)
    {
        var folder = new PluginFolder();
        for (var i = 0; i < plugins.Length; i++)
        {
            var (id, name) = plugins[i];
            folder.Add($"Plugin{i}", () => new FakePlugin { Info = Mail with { Id = id, Name = name } });
        }

        return folder;
    }

    private static async Task SaveDemoAsync(AppServices services, string scenario)
    {
        var values = new Dictionary<string, string>
        {
            ["server"] = "https://demo.example.com", ["login"] = "password", ["account"] = "tester", ["scenario"] = scenario,
        };
        Assert.Empty(await services.Plugins.SaveAsync("demo", values, new Dictionary<string, string> { ["password"] = FakePassword }));
    }

    /// <summary>
    /// 啟動主程式的零件，打開主視窗。和重新啟動一樣，每次都從資料夾讀設定。
    /// <paramref name="before"/> 在打開視窗之前執行，表單打開時讀到的才是準備好的設定。
    /// </summary>
    private async Task<Desk> OpenAsync(PluginFolder? plugins = null, Func<AppServices, Task>? before = null, bool seenWelcome = false, bool allowPluginFiles = true)
    {
        var platform = new PlatformServices(_secrets, _toasts, new FakeStartup(), new FakeWakeMonitor(), new InProcessPluginLauncher()) { OpenBrowser = address => _openBrowser(address), Network = _releases, HostInstaller = _host, SignIn = _signIn };
        var services = new AppServices(
            new AppFolders(Data, plugins?.Path ?? PluginFolder.WithDemoPlugin) { PluginReleases = FakeReleases.Source }, platform, _time, _releases.Keys);
        services.Start();

        // 有主程式安裝器時，新的資料夾算「第一次啟動新版」，Start 會在背景抓插件索引。
        // 不等它的話，之後發布的版本可能被這次檢查蓋掉：測試的 CheckedAsync 會等到這一次的結果，裡面還沒有新發布的
        await Eventually.Done(services.Updates.LastCheck);
        if (seenWelcome) services.Settings.Update(s => s with { HasSeenWelcome = true });

        // 「從檔案安裝…」要打開開發者選項才看得到，這一頁的測試大多會用到
        services.Settings.Update(s => s with { AllowUnsignedPluginFiles = allowPluginFiles });
        if (before is not null) await before(services);

        var files = new FakeFilePicker();
        var settingsFiles = new FakeFilePicker();
        var window = new MainWindow(services, _time, settingsFiles, files);
        window.Show();
        return new Desk(services, window, files, settingsFiles, _time);
    }

    /// <param name="Files">「從檔案安裝…」選的插件檔。</param>
    /// <param name="SettingsFiles">「設定」畫面匯入、匯出的設定檔。</param>
    private sealed record Desk(AppServices Services, MainWindow Window, FakeFilePicker Files, FakeFilePicker SettingsFiles, FakeTimeProvider Time) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await CloseAsync(Window, Services, Time);
    }
}
