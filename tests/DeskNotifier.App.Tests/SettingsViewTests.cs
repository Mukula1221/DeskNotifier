using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskKit.UI;
using DeskNotifier.App.Removal;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.App.Tests;

public sealed partial class SettingsViewTests : IDisposable
{
    private const string StartWithSystem = "開機時自動啟動";
    private const string AlertWhenDisconnected = "斷線超過 10 分鐘時通知我";
    private const string HideToastContent = "通知不顯示內容";
    private const string IncludeMyAccount = "包含我的帳號";
    private const string AllowPluginFiles = "允許從檔案安裝沒有簽章的插件";
    private const string AllowPluginFilesWarning = "沒有簽章的插件沒辦法確認是誰做的。它會在沙箱裡執行，但還是拿得到你在那個插件填的帳號密碼。只在測試自己寫的插件時打開。";
    private const string CannotSave = "設定檔存不進去，可能有別的程式正開著，請再試一次。";
    private const string StartupFailed = "開機啟動沒有設定成功，詳細內容在 log";

    // 測試用的假密碼，不是任何真的帳號
    private const string FakePassword = "not-a-real-password";

    private static readonly PluginInfo Mail = new(
        "mail", "信箱", "測試用的信箱插件", new Version(1, 0), new Version(0, 1), "M3 6h18v12H3z M3 6l9 7l9-7", "#185FA5");

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-settings-");

    // 12/3 星期四上午十點，時區是 UTC
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeToastService _toasts = new();
    private readonly MemorySecretStore _secrets = new();

    private string Data => Path.Combine(_root.FullName, "data");

    private string SettingsFile => Path.Combine(Data, "settings.json");

    public void Dispose() => FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));

    [Fact]
    public Task Appearance_HasAllChoices() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync())
        {
            var window = desk.Window;
            var page = ShowPage(window);

            Assert.Equal(["卡片", "簡潔", "緊湊", "跟著系統", "淺色", "深色", "主題色跟著系統", "綠", "紫", "橘", "依時間", "依來源"], Chips(page).Select(Label));
            Assert.Equal(["卡片", "跟著系統", "主題色跟著系統", "依時間"], Chips(page).Where(c => c.IsChecked == true).Select(Label));
            Assert.Contains("風格", Texts(page));
            Assert.Contains("明暗", Texts(page));
            Assert.Contains("主題色", Texts(page));
            Assert.Contains("通知的排列", Texts(page));

            // 一改就生效並存檔，沒有「儲存」按鈕
            Assert.False(HasButton(page, "儲存"));

            Click(window, Chip(page, "緊湊"));
            await HeadlessApp.Until(() => window.Classes.Contains("compact"), "選了緊湊，畫面沒有馬上變");
            Assert.Equal(LookStyle.Compact, desk.Services.Settings.Current.Appearance.Style);
            Assert.False(Chip(page, "卡片").IsChecked);

            Click(window, Chip(page, "深色"));
            Click(window, Chip(page, "橘"));
            Click(window, Chip(page, "依來源"));
            await HeadlessApp.Until(
                () => window.ViewModel.Appearance == new Appearance(LookStyle.Compact, ColorMode.Dark, AccentColor.Coral),
                "選了深色和橘，畫面沒有馬上變");
            Assert.Equal(new Appearance(LookStyle.Compact, ColorMode.Dark, AccentColor.Coral), desk.Services.Settings.Current.Appearance);
            Assert.True(desk.Services.Settings.Current.GroupBySource);
            Assert.Equal(["緊湊", "深色", "橘", "依來源"], Chips(page).Where(c => c.IsChecked == true).Select(Label));
        }

        // 重開後保留
        await using (var reopened = await OpenAsync())
        {
            var page = ShowPage(reopened.Window);
            Assert.Equal(["緊湊", "深色", "橘", "依來源"], Chips(page).Where(c => c.IsChecked == true).Select(Label));
            Assert.Contains("compact", reopened.Window.Classes);
        }
    });

    [Fact]
    public Task Accent_Purple_IsSaved() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        Click(window, Chip(page, "紫"));

        await HeadlessApp.Until(() => window.ViewModel.Appearance.Accent == AccentColor.Purple, "選了紫，畫面沒有馬上變");
        Assert.Equal(AccentColor.Purple, desk.Services.Settings.Current.Appearance.Accent);
        Assert.Equal(["紫"], Chips(page).Where(c => c.IsChecked == true && c.GroupName == "accent").Select(Label));
    });

    // 系統的主題色常常就是藍色，畫成色塊會和固定的顏色撞在一起，所以用文字標籤，圓點只是提示現在的顏色。
    // 畫面上寫「跟著系統」，和「明暗」那一列一樣，螢幕報讀念「主題色跟著系統」才分得出來
    [Fact]
    public Task Accent_FollowSystem_IsAChipWithADot() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        var follow = Chip(page, "主題色跟著系統");

        Assert.Contains("chip", follow.Classes);
        Assert.DoesNotContain("swatch", follow.Classes);
        Assert.Equal(["跟著系統"], follow.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        var dot = Assert.Single(follow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>());
        var system = Assert.IsAssignableFrom<ISolidColorBrush>(follow.FindResource("DeskKitSwatchSystemBrush"));
        Assert.Equal(system.Color, Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill).Color);
    });

    // 0.5.0 之前可以選藍色，選過的人設定檔裡還是藍色。顏色照舊，只是畫面上沒有對應的選項
    [Fact]
    public Task Accent_OldBlue_SelectsNothing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services =>
        {
            services.Settings.Update(s => s with { Appearance = s.Appearance with { Accent = AccentColor.Blue } });
            return Task.CompletedTask;
        });
        var page = ShowPage(desk.Window);

        Assert.DoesNotContain(Chips(page), c => c.IsChecked == true && c.GroupName == "accent");
        Assert.Equal(AccentColor.Blue, desk.Window.ViewModel.Appearance.Accent);
    });

    [Fact]
    public Task StartWithSystem_RegistersAndUnregisters() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        var option = Option(page, StartWithSystem);

        // 第一次執行時已經打開了
        Assert.True(option.IsChecked);
        Assert.Equal([true], desk.Startup.Sets);

        Click(window, option);

        Assert.Equal([true, false], desk.Startup.Sets);
        Assert.False(option.IsChecked);
        Assert.False(desk.Services.Settings.Current.StartWithSystem);

        Click(window, option);

        Assert.Equal([true, false, true], desk.Startup.Sets);
        Assert.True(option.IsChecked);
        Assert.True(desk.Services.Settings.Current.StartWithSystem);

        // 例如路徑太長，Windows 不讓登記
        desk.Startup.Failure = new InvalidOperationException("路徑太長");
        Click(window, option);

        await HeadlessApp.Until(() => Texts(page).Contains(StartupFailed) && option.IsChecked == true, "開機啟動沒有設定成功，畫面上沒有說，或沒有顯示真的狀態");
        Assert.True(desk.Startup.IsEnabled);
        Assert.True(desk.Services.Settings.Current.StartWithSystem);

        // 再試一次成功的話，說明要消失
        desk.Startup.Failure = null;
        Click(window, option);

        Assert.False(desk.Startup.IsEnabled);
        Assert.DoesNotContain(StartupFailed, Texts(page));
    });

    [Fact]
    public Task StartWithSystem_ShowsTheRealState() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.True(Option(page, StartWithSystem).IsChecked);

        // 使用者在工作管理員關掉了
        Click(window, NavRow(window, "所有通知"));
        desk.Startup.IsEnabled = false;
        page = ShowPage(window);

        Assert.False(Option(page, StartWithSystem).IsChecked);

        // 寫回設定，匯出檔帶的才是真的狀態
        Assert.False(desk.Services.Settings.Current.StartWithSystem);

        // 視窗收起來再打開也要重新讀
        desk.Startup.IsEnabled = true;
        window.Hide();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(Option(page, StartWithSystem).IsChecked);
        Assert.True(desk.Services.Settings.Current.StartWithSystem);

        // 系統的設定只有讀，沒有改
        Assert.Equal([true], desk.Startup.Sets);
    });

    // 使用者在工作管理員關掉的開機啟動，只有匯入的檔案真的改了這個選項時才會打開
    // 讀不到不代表使用者關掉了，設定要留著。讀得到之後，那句話要自己消失
    [Fact]
    public Task StartWithSystem_ThatCannotBeRead_SaysSo_UntilItCanBeRead() => HeadlessApp.RunAsync(async () =>
    {
        const string notRead = "讀不到開機啟動的設定，詳細內容在 log";
        await using var desk = await OpenAsync();
        var window = desk.Window;
        desk.Startup.ReadFailure = new UnauthorizedAccessException("不能讀");

        var page = ShowPage(window);

        Assert.Contains(notRead, Texts(page));
        Assert.False(Option(page, StartWithSystem).IsChecked);
        Assert.True(desk.Services.Settings.Current.StartWithSystem);

        Click(window, NavRow(window, "所有通知"));
        desk.Startup.ReadFailure = null;
        page = ShowPage(window);

        Assert.DoesNotContain(notRead, Texts(page));
        Assert.True(Option(page, StartWithSystem).IsChecked);
    });

    [Fact]
    public Task Import_ChangesStartWithSystem_OnlyWhenTheFileChangesIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        Assert.Equal([true], desk.Startup.Sets);
        desk.Startup.IsEnabled = false;
        var page = ShowPage(window);
        Assert.False(desk.Services.Settings.Current.StartWithSystem);

        // 檔案和匯入前一樣是關的，不動系統的設定
        desk.Files.ToRead = WithStartWithSystem(FileFrom(desk.Services, "https://demo.example.com"), false);
        await ImportAsync(window, page);
        Assert.Equal([true], desk.Startup.Sets);

        // 檔案說要打開，照檔案
        var on = WithStartWithSystem(FileFrom(desk.Services, "https://demo.example.com"), true);
        desk.Files.ToRead = on;
        await ImportAsync(window, page);
        Assert.Equal([true, true], desk.Startup.Sets);
        Assert.True(desk.Startup.IsEnabled);
        Assert.True(desk.Services.Settings.Current.StartWithSystem);
        Assert.True(Option(page, StartWithSystem).IsChecked);

        // 同一份檔案再匯入一次，值沒有變，不再呼叫
        await ImportAsync(window, page);
        Assert.Equal([true, true], desk.Startup.Sets);
    });

    [Fact]
    public Task Import_ThatFails_KeepsUnsavedEditsOnThePluginsPage() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        Click(window, NavRow(window, "插件"));
        var plugins = window.GetVisualDescendants().OfType<PluginsView>().Single();
        var account = plugins.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.IsEffectivelyVisible && AutomationProperties.GetName(t) == "帳號（必填）");
        account.Focus();
        account.SelectAll();
        window.KeyTextInput("edited");
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.ViewModel.Plugins.Detail!.Form.HasChanges);

        var page = ShowPage(window);
        desk.Files.ToRead = "{ 壞掉的檔案";
        Click(window, ButtonWith(page, "匯入設定"));
        await HeadlessApp.Until(() => Texts(page).Contains("這不是 Desk Notifier 的設定檔"), "壞掉的檔案沒有說原因");

        desk.Files.ToRead = FileFrom(desk.Services, "https://other.example.com");
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, ButtonWith(page, "匯入設定"));
            var dialog = await DialogAsync<ImportDialog>(window);
            Click(dialog, ButtonWith(dialog, "匯入"));
            await HeadlessApp.Until(() => Texts(page).Contains("設定檔存不進去，沒有匯入。可能有別的程式正開著，請再試一次。"), "存不進去，畫面上沒有說");
        }

        // 什麼都沒有匯入，插件畫面打到一半的修改要留著
        Assert.False(window.ViewModel.Plugins.IsBlocked);
        Assert.True(window.ViewModel.Plugins.Detail!.Form.HasChanges);
        Assert.Equal("edited", window.ViewModel.Plugins.Detail.Form.Values["account"]);
    });

    [Fact]
    public Task StartWithSystem_ThatFailedAtFirstStart_SaysSo() => HeadlessApp.RunAsync(async () =>
    {
        var startup = new FakeStartup { Failure = new InvalidOperationException("路徑太長") };
        await using var desk = await OpenAsync(startup: startup);
        var page = ShowPage(desk.Window);

        Assert.False(Option(page, StartWithSystem).IsChecked);
        Assert.Contains(StartupFailed, Texts(page));
    });

    // 例如開機啟動的指令太長。使用者沒有說不要，設定檔要留著「要開機啟動」，說明也要一直在
    [Fact]
    public Task StartWithSystem_ThatFailedAtFirstStart_KeepsTheSetting() => HeadlessApp.RunAsync(async () =>
    {
        var startup = new FakeStartup { Failure = new InvalidOperationException("路徑太長") };
        await using var desk = await OpenAsync(startup: startup);
        var window = desk.Window;
        var page = ShowPage(window);

        Assert.True(desk.Services.Settings.Current.StartWithSystem);

        // 換頁回來、視窗收起來再打開，都會重新讀開機啟動
        Click(window, NavRow(window, "所有通知"));
        page = ShowPage(window);
        window.Hide();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(desk.Services.Settings.Current.StartWithSystem);
        Assert.Contains(StartupFailed, Texts(page));
        Assert.False(Option(page, StartWithSystem).IsChecked);

        // 自己打勾成功之後就是平常的樣子，取消勾選要存成不要
        startup.Failure = null;
        Click(window, Option(page, StartWithSystem));
        Assert.True(startup.IsEnabled);
        Assert.DoesNotContain(StartupFailed, Texts(page));

        Click(window, Option(page, StartWithSystem));
        Assert.False(startup.IsEnabled);
        Assert.False(desk.Services.Settings.Current.StartWithSystem);
    });

    [Fact]
    public Task DisconnectAlert_IsSaved() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync())
        {
            var page = ShowPage(desk.Window);
            var option = Option(page, AlertWhenDisconnected);
            Assert.True(option.IsChecked);

            Click(desk.Window, option);

            Assert.False(option.IsChecked);
            Assert.False(desk.Services.Settings.Current.AlertWhenDisconnected);
        }

        Assert.False(new JsonStore<AppSettings>(SettingsFile, AppSettings.Default).Current.AlertWhenDisconnected);
        await using var reopened = await OpenAsync();
        Assert.False(Option(ShowPage(reopened.Window), AlertWhenDisconnected).IsChecked);
    });

    [Fact]
    public Task HideToastContent_IsSaved_AndWorksAtOnce() => HeadlessApp.RunAsync(async () =>
    {
        await using (var desk = await OpenAsync())
        {
            var page = ShowPage(desk.Window);
            var option = Option(page, HideToastContent);
            Assert.False(option.IsChecked);

            Click(desk.Window, option);

            Assert.True(option.IsChecked);
            Assert.True(desk.Services.Settings.Current.HideToastContent);

            // 不用重開，下一則通知就只寫哪個插件有幾則
            var demo = DemoOf(desk).DisplayName;
            desk.Services.Notifications.Publish("demo", demo, new NotificationItem(
                "1", "同事 A", "測試環境好了，可以看了", _time.GetUtcNow(), new Uri("https://demo.example.com/1"), new NotificationKind("則", "私訊"), IsCatchUp: false));

            await HeadlessApp.Until(() => _toasts.Visible.Count == 1, "沒有跳通知");
            var toast = _toasts.Visible[0];
            Assert.DoesNotContain("同事 A", toast.Title + toast.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("測試環境", toast.Title + toast.Body, StringComparison.Ordinal);
        }

        await using var reopened = await OpenAsync();
        Assert.True(Option(ShowPage(reopened.Window), HideToastContent).IsChecked);
        Assert.True(reopened.Services.Notifications.HideContent);
    });

    [Fact]
    public Task Option_ThatCannotBeSaved_SaysWhy_AndShowsTheSavedValue() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, Option(page, HideToastContent));
            await HeadlessApp.Until(() => Texts(page).Contains(CannotSave) && Option(page, HideToastContent).IsChecked == false, "存不進去，畫面上沒有說，或沒有換回存好的值");
            Assert.False(desk.Services.Notifications.HideContent);

            Click(window, Chip(page, "緊湊"));
            await HeadlessApp.Until(() => Chip(page, "卡片").IsChecked == true && Chip(page, "緊湊").IsChecked == false, "外觀存不進去，沒有換回存好的值");
            Assert.Contains("cards", window.Classes);
        }

        Click(window, Option(page, HideToastContent));

        Assert.True(desk.Services.Settings.Current.HideToastContent);
        Assert.DoesNotContain(CannotSave, Texts(page));
    });

    [Fact]
    public Task DeveloperSwitch_TurnOn_AsksFirst() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.Contains("開發者", Texts(page));
        var option = Option(page, AllowPluginFiles);
        Assert.False(option.IsChecked);

        Click(window, option);
        var dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains("要允許從檔案安裝沒有簽章的插件嗎？", Texts(dialog));
        Assert.Contains(AllowPluginFilesWarning, Texts(dialog));
        HeadlessApp.SaveLook(dialog, "settings-allow-plugin-files.png");
        Click(dialog, ButtonWith(dialog, "取消"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && option.IsChecked == false, "按了取消，開關沒有回到關");
        Assert.False(desk.Services.Settings.Current.AllowUnsignedPluginFiles);

        Click(window, option);
        dialog = await DialogAsync<ConfirmDialog>(window);
        Click(dialog, ButtonWith(dialog, "允許"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0 && option.IsChecked == true, "按了允許，開關沒有打開");
        HeadlessApp.SaveLook(window, "settings-developer.png");
        Assert.True(desk.Services.Settings.Current.AllowUnsignedPluginFiles);
    });

    [Fact]
    public Task DeveloperSwitch_TurnOff_DoesNotAsk() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: services =>
        {
            services.Settings.Update(s => s with { AllowUnsignedPluginFiles = true });
            return Task.CompletedTask;
        });
        var window = desk.Window;
        var option = Option(ShowPage(window), AllowPluginFiles);
        Assert.True(option.IsChecked);

        Click(window, option);

        await HeadlessApp.Until(() => option.IsChecked == false, "開關沒有關掉");
        Assert.Empty(window.OwnedWindows);
        Assert.False(desk.Services.Settings.Current.AllowUnsignedPluginFiles);
    });

    [Fact]
    public Task Export_WarnsAboutCompanyAddresses() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        Assert.Contains("檔案裡有公司網址，不要放到公開的地方", Texts(page));
        Assert.Empty(desk.Files.Written);
    });

    [Fact]
    public Task Export_IncludesMyAccount_ByDefault() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);
        var include = Option(page, IncludeMyAccount);
        Assert.True(include.IsChecked);

        Click(window, ButtonWith(page, "匯出設定"));

        await HeadlessApp.Until(() => Texts(page).Contains("已匯出"), "匯出之後沒有說好了");
        var (name, text) = Assert.Single(desk.Files.Written);
        Assert.Equal("desk-notifier-settings", name);
        Assert.Equal("tester", JsonNode.Parse(text)!["connections"]![0]!["values"]!["account"]!.GetValue<string>());
        Assert.DoesNotContain(FakePassword, text, StringComparison.Ordinal);

        Click(window, include);
        Click(window, ButtonWith(page, "匯出設定"));

        await HeadlessApp.Until(() => desk.Files.Written.Count == 2, "第二次沒有匯出");
        Assert.DoesNotContain("tester", desk.Files.Written[1].Text, StringComparison.Ordinal);
    });

    [Fact]
    public Task Export_ThatCannotBeWritten_SaysWhy() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        desk.Files.WriteFailure = new IOException("磁碟滿了");
        Click(window, ButtonWith(page, "匯出設定"));

        await HeadlessApp.Until(() => Texts(page).Contains("檔案存不進去，請換個位置再試一次"), "檔案存不進去，畫面上沒有說");

        // 取消不是錯誤，之前的說明也收起來
        desk.Files.WriteFailure = null;
        desk.Files.CancelsWriting = true;
        Click(window, ButtonWith(page, "匯出設定"));

        await HeadlessApp.Until(() => !Texts(page).Contains("檔案存不進去，請換個位置再試一次"), "按了取消，之前的說明還在");
        Assert.DoesNotContain("已匯出", Texts(page));
    });

    [Fact]
    public Task Import_ShowsAPreview_BeforeChangingAnything() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToRead = FileFrom(desk.Services, "https://other.example.com", withMail: true);
        var settings = desk.Services.Settings.Current;
        var saved = File.ReadAllText(SettingsFile);

        Click(window, ButtonWith(page, "匯入設定"));
        var dialog = await DialogAsync<ImportDialog>(window);

        await HeadlessApp.Until(() => !Texts(dialog).Contains("讀取中…"), "一直在讀插件清單");

        var shown = string.Join('\n', Texts(dialog));
        Assert.Contains("示範插件", shown, StringComparison.Ordinal);
        Assert.Contains("會蓋掉現在的設定", shown, StringComparison.Ordinal);
        Assert.Contains("網址會改變", shown, StringComparison.Ordinal);
        Assert.Contains("https://other.example.com/", shown, StringComparison.Ordinal);
        Assert.Contains("信箱", shown, StringComparison.Ordinal);
        Assert.Contains("讀不到官方插件清單，會略過", shown, StringComparison.Ordinal);

        Assert.Same(settings, desk.Services.Settings.Current);
        Assert.Equal(saved, File.ReadAllText(SettingsFile));
        Assert.True(DemoOf(desk).HasSecret("password", DemoOf(desk).Values));

        Click(dialog, ButtonWith(dialog, "匯入"));

        await HeadlessApp.Until(() => Texts(page).Any(t => t.StartsWith("已匯入", StringComparison.Ordinal)), "按了匯入沒有說好了");
        Assert.Empty(window.OwnedWindows);
        Assert.Equal("https://other.example.com", DemoOf(desk).Values["server"]);
        Assert.False(window.ViewModel.Plugins.IsBlocked);
    });

    [Fact]
    public Task Import_Cancelled_ChangesNothing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToRead = FileFrom(desk.Services, "https://other.example.com");
        var settings = desk.Services.Settings.Current;
        var saved = File.ReadAllText(SettingsFile);

        Click(window, ButtonWith(page, "匯入設定"));
        var dialog = await DialogAsync<ImportDialog>(window);
        Click(dialog, ButtonWith(dialog, "取消"));

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "按了取消，預覽沒有關掉");
        Dispatcher.UIThread.RunJobs();
        Assert.Same(settings, desk.Services.Settings.Current);
        Assert.Equal(saved, File.ReadAllText(SettingsFile));
        Assert.True(DemoOf(desk).HasSecret("password", DemoOf(desk).Values));
        Assert.DoesNotContain(Texts(page), t => t.Contains("匯入中", StringComparison.Ordinal) || t.StartsWith("已匯入", StringComparison.Ordinal));
        Assert.False(window.ViewModel.Plugins.IsBlocked);

        // 用 X 關掉也是取消
        Click(window, ButtonWith(page, "匯入設定"));
        dialog = await DialogAsync<ImportDialog>(window);
        dialog.Close();

        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "預覽沒有關掉");
        Dispatcher.UIThread.RunJobs();
        Assert.Same(settings, desk.Services.Settings.Current);
    });

    [Fact]
    public Task Import_OfABadFile_ShowsTheReason() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);
        var settings = desk.Services.Settings.Current;

        desk.Files.ToRead = "{ 壞掉的檔案";
        Click(window, ButtonWith(page, "匯入設定"));
        await HeadlessApp.Until(() => Texts(page).Contains("這不是 Desk Notifier 的設定檔"), "壞掉的檔案沒有說原因");
        Assert.Contains("problem", page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == "這不是 Desk Notifier 的設定檔").Classes);

        desk.Files.ToRead = """{ "format": 2 }""";
        Click(window, ButtonWith(page, "匯入設定"));
        await HeadlessApp.Until(() => Texts(page).Contains("這個檔案來自比較新的版本，請先更新程式"), "比較新的檔案沒有說原因");

        desk.Files.ReadFailure = new InvalidDataException("檔案太大，最多只能 1 MB。");
        Click(window, ButtonWith(page, "匯入設定"));
        await HeadlessApp.Until(() => Texts(page).Contains("檔案太大，最多只能 1 MB。"), "太大的檔案沒有說原因");

        desk.Files.ReadFailure = new IOException("別的程式正開著");
        Click(window, ButtonWith(page, "匯入設定"));
        await HeadlessApp.Until(() => Texts(page).Contains(SettingsMessages.FileNotRead), "讀不到的檔案沒有說原因");

        Assert.Empty(window.OwnedWindows);
        Assert.Same(settings, desk.Services.Settings.Current);
    });

    [Fact]
    public Task Import_ThatNeedsSignIn_SaysWhichPlugins() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);

        // 網址一樣，密碼留著，不用重新輸入
        desk.Files.ToRead = FileFrom(desk.Services, "https://demo.example.com");
        await ImportAsync(window, page);
        Assert.DoesNotContain("還要輸入密碼：", Texts(page));

        desk.Files.ToRead = FileFrom(desk.Services, "https://other.example.com", withMail: true);
        await ImportAsync(window, page);

        var message = Texts(page).Single(t => t.StartsWith("已匯入", StringComparison.Ordinal));
        Assert.Equal([new SignInLink("示範插件", "demo")], window.ViewModel.Settings.SignIns);
        Assert.Contains("沒有安裝，已略過：信箱", message, StringComparison.Ordinal);
        Assert.False(DemoOf(desk).HasSecret("password", DemoOf(desk).Values));
    });

    // 「插件」畫面正在存檔時，匯入要等它存好，不然存檔會蓋掉匯入的設定
    [Fact]
    public Task Import_WaitsUntilThePluginsPageHasSaved() => HeadlessApp.RunAsync(async () =>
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

        // 檔案的網址和「插件」畫面正在存的一樣。預覽要等存好再算，才不會標成「網址會改變」
        var file = FileFrom(desk.Services, "https://other.example.com", connection: "mail");

        Click(window, NavRow(window, "插件"));
        var plugins = window.GetVisualDescendants().OfType<PluginsView>().Single();
        var server = plugins.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.IsEffectivelyVisible && AutomationProperties.GetName(t) == "信箱網址（必填）");
        server.Focus();
        server.SelectAll();
        window.KeyTextInput("https://other.example.com");
        Click(window, ButtonWith(plugins, "儲存"));
        Assert.True(window.ViewModel.Plugins.IsBusy);

        var page = ShowPage(window);
        desk.Files.ToRead = file;
        Click(window, ButtonWith(page, "匯入設定"));

        try
        {
            await HeadlessApp.Until(() => Texts(page).Contains("匯入中…"), "沒有說正在匯入");
            Assert.Empty(window.OwnedWindows);
            Assert.False(window.ViewModel.Plugins.IsBlocked);
            Assert.Equal("https://mail.example.com", desk.Services.Plugins.Plugins.Single().Values["server"]);
        }
        finally
        {
            // 插件不理會取消，要等 10 秒才放棄它。上面失敗時也要推進時間，不然關程式時會一直等假的時間
            mail.IgnoresCancellation = false;
            _time.Advance(TimeSpan.FromSeconds(10));
        }

        var dialog = await DialogAsync<ImportDialog>(window);
        Assert.Equal("https://other.example.com", desk.Services.Plugins.Plugins.Single().Values["server"]);
        Assert.DoesNotContain("網址會改變", Texts(dialog));
        Click(dialog, ButtonWith(dialog, "匯入"));

        await HeadlessApp.Until(() => Texts(page).Any(t => t.StartsWith("已匯入", StringComparison.Ordinal)), "存好之後沒有匯入");
        Assert.Equal("https://other.example.com", desk.Services.Plugins.Plugins.Single().Values["server"]);
        Assert.False(window.ViewModel.Plugins.IsBlocked);
    });

    [Fact]
    public Task Import_ThatCannotBeSaved_ChangesNothing_AndSaysWhy() => HeadlessApp.RunAsync(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToRead = FileFrom(desk.Services, "https://other.example.com");
        var settings = desk.Services.Settings.Current;

        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, ButtonWith(page, "匯入設定"));
            var dialog = await DialogAsync<ImportDialog>(window);
            Click(dialog, ButtonWith(dialog, "匯入"));
            await HeadlessApp.Until(() => Texts(page).Contains("設定檔存不進去，沒有匯入。可能有別的程式正開著，請再試一次。"), "存不進去，畫面上沒有說");
        }

        Assert.Same(settings, desk.Services.Settings.Current);
        Assert.True(DemoOf(desk).HasSecret("password", DemoOf(desk).Values));
        Assert.False(window.ViewModel.Plugins.IsBlocked);
    });

    [Fact]
    public Task Import_ThatFailsAfterSaving_SaysItWentThrough() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(before: SaveDemoAsync);
        var window = desk.Window;
        var page = ShowPage(window);
        desk.Files.ToRead = FileFrom(desk.Services, "https://other.example.com");
        desk.Services.Settings.Changed += Fail;
        try
        {
            await ImportAsync(window, page);
        }
        finally
        {
            desk.Services.Settings.Changed -= Fail;
        }

        var message = Texts(page).Single(t => t.StartsWith("已匯入", StringComparison.Ordinal));
        Assert.Contains("已匯入，但是後面的步驟出錯，詳細內容在 log", message, StringComparison.Ordinal);
        Assert.Equal([new SignInLink("示範插件", "demo")], window.ViewModel.Settings.SignIns);
        Assert.Equal("https://other.example.com", DemoOf(desk).Values["server"]);
        Assert.False(window.ViewModel.Plugins.IsBlocked);
        Assert.Contains(
            Directory.GetFiles(Path.Combine(Data, "logs")).Select(File.ReadAllText),
            log => log.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));

        static void Fail() => throw new InvalidOperationException("測試用的錯誤");
    });

    [Fact]
    public Task Keyboard_ReachesEverySetting_AndShowsWhereItIs() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);

        Control[] targets =
        [
            Chip(page, "主題色跟著系統"), Option(page, StartWithSystem), Option(page, AlertWhenDisconnected), Option(page, HideToastContent),
            Option(page, IncludeMyAccount), ButtonWith(page, "匯出設定"), ButtonWith(page, "匯入設定"),
        ];
        foreach (var target in targets)
        {
            window.FocusManager!.Focus(null);
            target.BringIntoView();
            window.UpdateLayout();
            var before = AreaPixels(window, target);

            for (var presses = 0; window.FocusManager.GetFocusedElement() != target; presses++)
            {
                Assert.True(presses < 40, $"用 Tab 走不到「{Label(target)}」");
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            }
            window.UpdateLayout();
            Assert.False(before.SequenceEqual(AreaPixels(window, target)), $"「{Label(target)}」有焦點時看不出來");
        }

        // 色塊用空白鍵選
        var coral = Chip(page, "橘");
        coral.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        await HeadlessApp.Until(() => desk.Services.Settings.Current.Appearance.Accent == AccentColor.Coral, "按空白鍵沒有選到橘色");

        static string? Label(Control control) => control switch
        {
            ContentControl { Content: string text } => text,
            _ => AutomationProperties.GetName(control),
        };
    });

    // 控制項四周多 4 個點的範圍，焦點外框畫在控制項外面也看得到
    private static byte[] AreaPixels(Window window, Control control)
    {
        using var frame = window.CaptureRenderedFrame()!;
        using var buffer = frame.Lock();
        var area = new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size).Inflate(4);
        var (left, top) = (Math.Max(0, (int)area.Left), Math.Max(0, (int)area.Top));
        var (right, bottom) = (Math.Min(buffer.Size.Width, (int)area.Right), Math.Min(buffer.Size.Height, (int)area.Bottom));
        var pixels = new List<byte>();
        var row = new byte[(right - left) * 4];
        for (var y = top; y < bottom; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(buffer.Address + (y * buffer.RowBytes) + (left * 4), row, 0, row.Length);
            pixels.AddRange(row);
        }
        return [.. pixels];
    }

    [Fact]
    public Task EveryLook_IsDrawn() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        folder.Add("Mail", () => new FakePlugin
        {
            Info = Mail,
            Fields = [new SettingField("server", "信箱網址", FieldKind.Url) { IsRequired = true, Default = "https://mail.example.com" }],
        });
        await using var desk = await OpenAsync(folder, async services =>
        {
            await SaveDemoAsync(services);
            await services.Plugins.SetEnabledAsync("mail", true);
        });
        var window = desk.Window;
        var page = ShowPage(window);
        var file = JsonNode.Parse(FileFrom(desk.Services, "https://other.example.com"))!;
        file["connections"]!.AsArray().Add(new JsonObject { ["id"] = "chat", ["plugin"] = "chat", ["name"] = "聊天", ["values"] = new JsonObject() });
        desk.Files.ToRead = file.ToJsonString();

        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                var look = new Appearance(style, mode, AccentColor.Teal);
                desk.Services.Settings.Update(s => s with { Appearance = look });
                await HeadlessApp.Until(() => window.Classes.Contains(style.ToString().ToLowerInvariant()), $"{look} 沒有套用");
                window.UpdateLayout();

                HeadlessApp.SaveLook(window, $"settings-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(window, look);

                Click(window, ButtonWith(page, "匯入設定"));
                var dialog = await DialogAsync<ImportDialog>(window);
                dialog.UpdateLayout();
                HeadlessApp.SaveLook(dialog, $"settings-import-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(dialog, look);
                Click(dialog, ButtonWith(dialog, "取消"));
                await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "預覽沒有關掉");
            }
        }
    });

    [Fact]
    public Task Removal_OpensTheWindow_AndTheManual() => HeadlessApp.RunAsync(async () =>
    {
        var opened = 0;
        var addresses = new List<Uri>();
        await using var desk = await OpenAsync(openRemoval: () => opened++, openBrowser: addresses.Add);
        var page = ShowPage(desk.Window);
        Assert.Contains("移除 Desk Notifier", Texts(page));

        Click(desk.Window, ButtonWith(page, "移除…"));
        Assert.Equal(1, opened);

        Click(desk.Window, ButtonWith(page, "打開"));
        Assert.Equal([ManualSteps.Manual], addresses);
    });

    [Fact]
    public Task Removal_ThatCannotOpen_SaysSo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(openRemoval: () => throw new System.ComponentModel.Win32Exception(5));
        var page = ShowPage(desk.Window);

        Click(desk.Window, ButtonWith(page, "移除…"));

        Assert.Contains("移除程式打不開，詳細內容在 log", Texts(page));
    });

    // 從 bin 執行的開發版沒有東西可以移除，手冊還是看得到
    [Fact]
    public Task Removal_InADevelopmentBuild_OnlyHasTheManual() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        Assert.DoesNotContain("移除 Desk Notifier", Texts(page));
        Assert.False(HasButton(page, "移除…"));
        Assert.Contains("手動移除的步驟", Texts(page));
    });

    private static PluginEntry DemoOf(Desk desk) => desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo");

    private static SettingsView ShowPage(MainWindow window)
    {
        Click(window, NavRow(window, "設定"));
        return window.GetVisualDescendants().OfType<SettingsView>().Single();
    }

    // 匯入並等到結果出來
    private static async Task ImportAsync(MainWindow window, SettingsView page)
    {
        Click(window, ButtonWith(page, "匯入設定"));
        var dialog = await DialogAsync<ImportDialog>(window);
        await HeadlessApp.Until(() => ButtonWith(dialog, "匯入").IsEffectivelyEnabled, "一直在讀插件清單");
        Click(dialog, ButtonWith(dialog, "匯入"));
        await HeadlessApp.Until(
            () => window.OwnedWindows.Count == 0 && !window.ViewModel.Plugins.IsBlocked && Texts(page).Any(t => t.StartsWith("已匯入", StringComparison.Ordinal)),
            "匯入沒有完成");
    }

    private static IEnumerable<RadioButton> Chips(Visual root) => root.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible);

    private static RadioButton Chip(Visual root, string text) => Assert.Single(Chips(root), r => Label(r) == text);

    // 主題色的色塊上沒有字，用螢幕報讀的名稱
    private static string? Label(RadioButton chip) => chip.Content as string ?? AutomationProperties.GetName(chip);

    // 馬上生效的設定是 ToggleSwitch，用螢幕報讀的名稱找。「包含我的帳號」是勾選框，用上面的字找
    private static ToggleButton Option(Visual root, string text) =>
        Assert.Single(root.GetVisualDescendants().OfType<ToggleButton>(), c => c.IsEffectivelyVisible && c is ToggleSwitch or CheckBox
            && (c.Content as string ?? AutomationProperties.GetName(c)) == text);

    /// <summary>
    /// 用這台電腦匯出的檔案，換掉第一組連線的網址。<paramref name="withMail"/> 的話，前面加一組這台電腦沒有安裝的信箱。
    /// </summary>
    private static string FileFrom(AppServices services, string server, bool withMail = false, string connection = "demo")
    {
        var file = JsonNode.Parse(services.Transfer.Export(includeIdentity: true))!;
        var connections = file["connections"]!.AsArray();
        connections.Single(c => c!["id"]!.GetValue<string>() == connection)!["values"]!["server"] = server;
        if (withMail)
            connections.Insert(0, new JsonObject { ["id"] = "mail", ["plugin"] = "mail", ["name"] = "信箱", ["values"] = new JsonObject() });
        return file.ToJsonString();
    }

    private static string WithStartWithSystem(string file, bool isEnabled)
    {
        var json = JsonNode.Parse(file)!;
        json["startWithSystem"] = isEnabled;
        return json.ToJsonString();
    }

    private static async Task SaveDemoAsync(AppServices services)
    {
        var values = new Dictionary<string, string>
        {
            ["server"] = "https://demo.example.com", ["login"] = "password", ["account"] = "tester", ["scenario"] = "normal",
        };
        Assert.Empty(await services.Plugins.SaveAsync("demo", values, new Dictionary<string, string> { ["password"] = FakePassword }));
    }

    /// <summary>
    /// 啟動主程式的零件，打開主視窗。和重新啟動一樣，每次都從資料夾讀設定。
    /// <paramref name="before"/> 在打開視窗之前執行，畫面打開時讀到的才是準備好的設定。
    /// </summary>
    private async Task<Desk> OpenAsync(PluginFolder? plugins = null, Func<AppServices, Task>? before = null, FakeStartup? startup = null, Action? openRemoval = null, Action<Uri>? openBrowser = null)
    {
        startup ??= new FakeStartup();
        var files = new FakeFilePicker();
        var platform = new PlatformServices(_secrets, _toasts, startup, new FakeWakeMonitor(), new InProcessPluginLauncher()) { OpenBrowser = openBrowser ?? (_ => { }), Network = new FakeReleases(), OpenRemoval = openRemoval };
        var services = new AppServices(new AppFolders(Data, plugins?.Path ?? PluginFolder.WithDemoPlugin), platform, _time);
        services.Start();
        if (!services.Settings.Current.HasSeenWelcome) services.Settings.Update(s => s with { HasSeenWelcome = true });
        if (before is not null) await before(services);

        var window = new MainWindow(services, _time, files);
        window.Show();
        return new Desk(services, window, startup, files, _time);
    }

    private sealed record Desk(AppServices Services, MainWindow Window, FakeStartup Startup, FakeFilePicker Files, FakeTimeProvider Time) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await CloseAsync(Window, Services, Time);
    }
}
