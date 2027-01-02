using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskKit.Updates;
using DeskNotifier.App.Views;
using DeskNotifier.App.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Tests;

namespace DeskNotifier.App.Tests;

// 設計第 12.1、12.2 節：「設定」畫面最下面的「版本」區塊，和主視窗上方的橫條
public sealed partial class SettingsViewTests
{
    private const string AutoDownload = "自動下載新版";
    private const string NotInstalled = "這一份不是安裝版，不會自動更新";
    private const string HostNotes = "修正搜尋有時候找不到剛收到的通知";

    private static readonly Uri HostSource = new("https://github.com/owner/desk-notifier/releases");

    private readonly List<Uri> _openedPages = [];

    private static string Current => PluginManager.HostVersion.ToString(3);

    private static string Next => new Version(PluginManager.HostVersion.Major, PluginManager.HostVersion.Minor, PluginManager.HostVersion.Build + 1).ToString();

    [Fact]
    public Task Version_NotInstalled_HasNoButtonOrSwitch() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        var texts = Texts(page);
        Assert.Equal(["版本", $"目前版本 {Current}", NotInstalled], texts.SkipWhile(t => t != "版本").TakeWhile(t => t != "開發者"));
        Assert.False(HasButton(page, "檢查更新"));
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<ToggleSwitch>(), s => s.IsEffectivelyVisible && AutomationProperties.GetName(s) == AutoDownload);
        Assert.False(Banner(desk.Window).IsEffectivelyVisible);

        foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
        {
            var look = new Appearance(LookStyle.Cards, mode, AccentColor.Teal);
            desk.Services.Settings.Update(s => s with { Appearance = look });
            await HeadlessApp.Until(() => desk.Window.ViewModel.Appearance == look, $"{look} 沒有套用");
            page.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "VersionSection").BringIntoView();
            desk.Window.UpdateLayout();
            HeadlessApp.SaveLook(desk.Window, $"version-not-installed-{mode}.png".ToLowerInvariant());
        }
    });

    // 放在「匯出和匯入設定」後面。最下面是「開發者」，插件沙箱的設計（2026-12-09）這樣排
    [Fact]
    public Task Version_ComesBeforeDeveloper() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);

        var headings = page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("subheading")).Select(t => t.Text).ToList();
        Assert.Equal(["外觀", "一般", "通知規則", "匯出和匯入設定", "版本", "開發者", "移除"], headings);
    });

    [Fact]
    public Task Version_CheckFindsNothing_UntilLeavingThePage() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Current);
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), releases);
        var window = desk.Window;
        var page = ShowPage(window);
        Assert.DoesNotContain(NotInstalled, Texts(page));
        Assert.True(ButtonWith(page, "檢查更新").IsEffectivelyEnabled);

        Click(window, ButtonWith(page, "檢查更新"));
        await HeadlessApp.Until(() => Texts(page).Contains("已經是最新版"), "按了檢查更新，沒有說已經是最新版");

        Click(window, NavRow(window, "所有通知"));
        page = ShowPage(window);
        Assert.DoesNotContain("已經是最新版", Texts(page));
        Assert.True(HasButton(page, "檢查更新"));
    });

    // 使用者 2026-12-15 決定：按鈕和「目前版本」同一列，靠右
    [Fact]
    public Task Version_ButtonIsBesideTheCurrentVersion() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), new FakeReleases());
        var window = desk.Window;
        var page = ShowPage(window);
        page.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "VersionSection").BringIntoView();
        window.UpdateLayout();

        var current = page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == $"目前版本 {Current}");
        var button = ButtonWith(page, "檢查更新");
        var text = current.TranslatePoint(default, window)!.Value;
        var at = button.TranslatePoint(default, window)!.Value;
        Assert.True(at.X >= text.X + current.Bounds.Width, "按鈕不在「目前版本」的右邊");
        Assert.True(at.Y < text.Y + current.Bounds.Height && at.Y + button.Bounds.Height > text.Y, "按鈕和「目前版本」不在同一列");
        HeadlessApp.SaveLook(window, "version-check.png");
    });

    // 使用者 2026-12-15 決定：按「檢查更新」找到新版，先問要不要下載並更新。「自動下載新版」打開也一樣
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Version_CheckFindsANewVersion_AsksBeforeDownloading(bool agree) => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next, HostNotes);
        var host = new FakeHostInstaller();
        await using var desk = await OpenInstalledAsync(host, releases);
        var window = desk.Window;
        var page = ShowPage(window);

        Click(window, ButtonWith(page, "檢查更新"));

        var dialog = await DialogAsync<ConfirmDialog>(window);
        Assert.Contains($"有新版 {Next}，要下載並更新嗎？", Texts(dialog));
        Assert.Contains("下載好之後重新啟動就會更新。", Texts(dialog));
        Assert.Contains(HostNotes, Texts(dialog));
        Assert.Equal(["下載並更新", "取消"], dialog.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string));
        Assert.False(host.IsPreparing);
        if (agree) HeadlessApp.SaveLook(dialog, "version-ask.png");

        Click(dialog, ButtonWith(dialog, agree ? "下載並更新" : "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");

        if (agree)
        {
            await HeadlessApp.Until(() => Texts(page).Contains($"新版 {Next} 已經下載好，重新啟動後更新"), "按了下載並更新，沒有下載");
            return;
        }

        await HeadlessApp.Until(() => Texts(page).Contains($"有新版 {Next}"), "取消之後，「版本」區塊沒有說有新版");
        Assert.True(HasButton(page, "下載並更新"));
        Assert.False(host.IsPreparing);
        page.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "VersionSection").BringIntoView();
        window.UpdateLayout();
        HeadlessApp.SaveLook(window, "version-found.png");
    });

    // 說明最多 20 行、每行 200 字。寫滿時視窗也不能比螢幕高，不然看不到「下載並更新」
    [Fact]
    public Task Version_AsksWithTheLongestNotes_ButtonsStayVisible() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next, string.Join('\n', Enumerable.Repeat(new string('長', 200), 20)));
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), releases);
        var window = desk.Window;

        Click(window, ButtonWith(ShowPage(window), "檢查更新"));

        var dialog = await DialogAsync<ConfirmDialog>(window);
        dialog.UpdateLayout();
        Assert.True(dialog.ClientSize.Height <= 560, $"確認視窗高 {dialog.ClientSize.Height}");
        foreach (var text in new[] { "下載並更新", "取消" })
        {
            var button = ButtonWith(dialog, text);
            Assert.True(button.TranslatePoint(new Point(0, button.Bounds.Height), dialog)!.Value.Y <= dialog.ClientSize.Height, $"看不到「{text}」");
        }

        HeadlessApp.SaveLook(dialog, "version-ask-long.png");
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "確認視窗沒有關掉");
    });

    // 使用者 2026-12-30 回報：新版的說明全部擠在一起。一條自己一段，換行對齊第一行，和上面的版本、下面的開關用線隔開
    [Fact]
    public Task Version_Notes_AreSeparateItems_InTheirOwnRow() => HeadlessApp.RunAsync(async () =>
    {
        string[] notes = ["短的一條", new string('長', 90), "最後一條"];
        var releases = new FakeReleases();
        PublishHost(releases, Next, string.Join('\n', notes));
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), releases, autoDownload: false);
        var window = desk.Window;
        var page = ShowPage(window);
        await desk.Services.HostUpdates!.CheckAsync(byUser: false);
        await HeadlessApp.Until(() => Texts(page).Contains("最後一條"), "沒有新版的說明");
        window.UpdateLayout();

        var shown = notes.Select(Text).ToList();
        Assert.Single(shown.Select(t => t.TranslatePoint(default, page)!.Value.X).Distinct());
        Assert.True(shown[1].TextLayout.TextLines.Count > 1, "長的那一條沒有換行");
        for (var i = 1; i < shown.Count; i++) Assert.True(Top(shown[i]) - Bottom(shown[i - 1]) >= 8, "條和條之間太擠");

        var rows = new[] { Text($"目前版本 {Current}"), shown[0], Text(AutoDownload) }.Select(t => t.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("setting"))).ToList();
        Assert.Equal(3, rows.Distinct().Count());
        Assert.Equal([0, 1, 1], rows.Select(r => r.BorderThickness.Top));
        Assert.True(Bottom(rows[0]) <= Top(rows[1]) + 0.5 && Bottom(rows[1]) <= Top(rows[2]) + 0.5, "版本、說明、開關沒有照順序往下排");

        TextBlock Text(string text) => page.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text && t.IsEffectivelyVisible);
        double Top(Control control) => control.TranslatePoint(default, page)!.Value.Y;
        double Bottom(Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height), page)!.Value.Y;
    });

    // 「再試一次」是使用者自己按的下載，不用再問
    [Fact]
    public Task Version_Retry_DoesNotAsk() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next);
        var host = new FakeHostInstaller { Failure = new IOException("測試用的寫入失敗") };
        await using var desk = await OpenInstalledAsync(host, releases);
        var window = desk.Window;
        var page = ShowPage(window);
        await desk.Services.HostUpdates!.CheckAsync(byUser: false);
        await HeadlessApp.Until(() => HasButton(page, "再試一次"), "自動下載失敗，沒有「再試一次」");
        host.Failure = null;

        Click(window, ButtonWith(page, "再試一次"));

        await HeadlessApp.Until(() => Texts(page).Contains($"新版 {Next} 已經下載好，重新啟動後更新"), "按了再試一次，沒有下載");
        Assert.Empty(window.OwnedWindows);
    });

    [Fact]
    public Task Version_AutoDownload_IsOnByDefault_AndSavesAtOnce() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), new FakeReleases());
        var page = ShowPage(desk.Window);
        var option = Option(page, AutoDownload);
        Assert.True(option.IsChecked);

        Click(desk.Window, option);

        Assert.False(desk.Services.Settings.Current.AutoDownloadHostUpdates);
    });

    // 「自動下載新版」關著：橫條和區塊說有新版，按了下載，下載好之後換成「重新啟動並更新」
    [Fact]
    public Task Banner_WithoutAutoDownload_DownloadsThenOffersRestart() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next, HostNotes);
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), releases, autoDownload: false);
        var window = desk.Window;
        var requests = 0;
        desk.Services.HostUpdateRequested += () => requests++;

        await desk.Services.HostUpdates!.CheckAsync(byUser: false);
        await HeadlessApp.Until(() => Texts(Banner(window)).Contains($"有新版 {Next}"), "自動下載關著，有新版時主視窗上方沒有橫條");
        var page = ShowPage(window);
        Assert.Contains($"有新版 {Next}", Texts(page));
        Assert.Contains(HostNotes, Texts(page));
        Assert.True(HasButton(page, "下載並更新"));

        Click(window, ButtonWith(Banner(window), "下載並更新"));
        var ready = $"新版 {Next} 已經下載好，重新啟動後更新";
        await HeadlessApp.Until(() => Texts(Banner(window)).Contains(ready), "下載好之後，橫條沒有說要重新啟動");

        // 橫條看新版準備好了沒有，區塊先看下載工作。工作收尾會晚幾毫秒
        await HeadlessApp.Until(() => Texts(page).Contains(ready), "下載好之後，「版本」區塊沒有說要重新啟動");
        Assert.True(HasButton(page, "重新啟動並更新"));

        Click(window, ButtonWith(Banner(window), "重新啟動並更新"));

        Assert.Equal(1, requests);
    });

    // 自動下載打開時，下載中和失敗只在「版本」區塊看得到，下載好才有橫條
    [Fact]
    public Task Banner_WithAutoDownload_OnlyWhenReady() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next);
        var host = new FakeHostInstaller { Failure = new IOException("測試用的寫入失敗") };
        await using var desk = await OpenInstalledAsync(host, releases);
        var window = desk.Window;
        var page = ShowPage(window);

        await desk.Services.HostUpdates!.CheckAsync(byUser: false);
        await HeadlessApp.Until(() => Texts(page).Any(t => t.StartsWith("更新沒有完成：", StringComparison.Ordinal)), "下載失敗，「版本」區塊沒有說");
        Assert.False(Banner(window).IsEffectivelyVisible);

        host.Failure = null;
        Click(window, ButtonWith(page, "再試一次"));
        await HeadlessApp.Until(() => Banner(window).IsEffectivelyVisible, "自動下載好之後，主視窗上方沒有橫條");

        Assert.Contains($"新版 {Next} 已經下載好，重新啟動後更新", Texts(Banner(window)));
        Assert.True(HasButton(Banner(window), "重新啟動並更新"));
    });

    [Fact]
    public Task Version_NewerFormat_OpensTheDownloadPage() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next, format: 2);
        await using var desk = await OpenInstalledAsync(new FakeHostInstaller(), releases);
        var window = desk.Window;
        var page = ShowPage(window);

        Click(window, ButtonWith(page, "檢查更新"));
        await HeadlessApp.Until(() => HasButton(page, "打開下載頁"), "主程式索引的格式比較新，沒有「打開下載頁」");
        Assert.Contains("這一版沒辦法自動更新，請到 GitHub 下載新版", Texts(page));

        Click(window, ButtonWith(page, "打開下載頁"));

        Assert.Equal([HostReleases.DownloadPage(HostSource)], _openedPages);
    });

    // 設計第 25 節第 27 條：每一種外觀組合裡，新加的文字、進度條對比至少 4.5，不能按的按鈕除外
    [Fact]
    public Task Version_TextAndProgress_AreReadableInEveryLook() => HeadlessApp.RunAsync(async () =>
    {
        var releases = new FakeReleases();
        PublishHost(releases, Next, HostNotes);
        var host = new FakeHostInstaller { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var desk = await OpenInstalledAsync(host, releases, autoDownload: false);
        var window = desk.Window;
        var updates = desk.Services.HostUpdates!;
        await updates.CheckAsync(byUser: false);
        updates.Download();
        await HeadlessApp.Until(() => host.IsPreparing, "按了下載並更新，沒有開始下載");
        updates.DownloadProgress.Report(new HostFileProgress("DeskNotifierApp-full.nupkg", 18L * 1024 * 1024, 47L * 1024 * 1024));
        var page = ShowPage(window);
        await HeadlessApp.Until(() => Texts(page).Contains($"下載 {Next}… 18 / 47 MB"), "沒有顯示下載的進度");
        var section = Assert.Single(page.GetVisualDescendants().OfType<Control>(), c => c.Name == "VersionSection");
        Assert.True(Banner(window).IsEffectivelyVisible);

        var problems = new List<string>();
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                foreach (var accent in Enum.GetValues<AccentColor>())
                {
                    var look = new Appearance(style, mode, accent);
                    desk.Services.Settings.Update(s => s with { Appearance = look });
                    await HeadlessApp.Until(() => window.ViewModel.Appearance == look, $"{look} 沒有套用");
                    section.BringIntoView();
                    window.UpdateLayout();
                    if (accent == AccentColor.Teal) HeadlessApp.SaveLook(window, $"version-{style}-{mode}.png".ToLowerInvariant());

                    foreach (var text in new Visual[] { section, Banner(window) }.SelectMany(root => root.GetVisualDescendants().OfType<TextBlock>()))
                    {
                        if (!text.IsEffectivelyVisible || text.Text is not { Length: > 0 } || text.FindAncestorOfType<Button>() is { IsEffectivelyEnabled: false }) continue;
                        var under = BackgroundOf(text);
                        var contrast = Palette.Contrast(Over(under, text.Foreground), under);
                        if (contrast < 4.5) problems.Add($"{look}：「{text.Text}」{contrast:F2}");
                    }

                    var bar = Assert.Single(section.GetVisualDescendants().OfType<ProgressBar>(), b => b.IsEffectivelyVisible);
                    var filled = bar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_Indicator");
                    var around = BackgroundOf(bar);
                    var barContrast = Palette.Contrast(Over(around, filled.Background), around);
                    if (barContrast < 4.5) problems.Add($"{look}：進度條 {barContrast:F2}");
                }
            }
        }

        Assert.Empty(problems);
    });

    private static Border Banner(MainWindow window) =>
        window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "HostUpdate");

    // 底下真正看到的顏色：往上找第一個有底色的，半透明的再疊在更下面的底色上
    private static Color BackgroundOf(Visual visual)
    {
        for (var parent = visual.GetVisualParent(); parent is not null; parent = parent.GetVisualParent())
        {
            var brush = parent switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                ContentPresenter presenter => presenter.Background,
                TemplatedControl control => control.Background,
                _ => null,
            };
            if (brush is ISolidColorBrush { Color.A: > 0 } solid)
                return solid.Color.A == 255 && solid.Opacity >= 1 ? solid.Color : Over(BackgroundOf(parent), solid);
        }

        return Colors.White;
    }

    // 筆刷畫在底色上之後看到的顏色
    private static Color Over(Color under, IBrush? brush)
    {
        var solid = Assert.IsAssignableFrom<ISolidColorBrush>(brush);
        var alpha = solid.Color.A / 255.0 * solid.Opacity;
        return Color.FromRgb(Mix(under.R, solid.Color.R), Mix(under.G, solid.Color.G), Mix(under.B, solid.Color.B));

        byte Mix(byte bottom, byte top) => (byte)Math.Round(bottom + ((top - bottom) * alpha));
    }

    /// <summary>發布主程式索引、簽章和完整版的更新檔，簽章用 <paramref name="releases"/> 的測試金鑰。</summary>
    private static void PublishHost(FakeReleases releases, string version, string? notes = null, int format = 1)
    {
        var tag = $"v{version}";
        var file = $"DeskNotifierApp-{version}-full.nupkg";
        var content = Encoding.UTF8.GetBytes($"套件 {version} " + new string('x', 2000));
        var index = new JsonObject
        {
            ["format"] = format,
            ["source"] = HostSource.AbsoluteUri,
            ["serial"] = 1,
            ["tag"] = tag,
            ["version"] = version,
            ["system"] = HostUpdatePolicy.ThisSystem == HostSystem.MacOS ? "macos" : null,
            ["notes"] = notes is null ? new JsonArray() : new JsonArray([.. notes.Split('\n').Select(note => (JsonNode?)note)]),
            ["packages"] = new JsonArray(new JsonObject
            {
                ["kind"] = "full",
                ["file"] = file,
                ["size"] = content.Length,
                ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(content)),
            }),
        };
        var json = Encoding.UTF8.GetBytes(index.ToJsonString());
        releases.Serve(HostReleases.IndexAddress(HostSource, HostUpdatePolicy.ThisSystem), json);
        releases.Serve(HostReleases.SignatureAddress(HostSource, tag, HostUpdatePolicy.ThisSystem), releases.Sign(json));
        releases.Serve(HostReleases.FileAddress(HostSource, tag, file), content);
    }

    /// <summary>安裝版：有 <paramref name="host"/>，主程式索引從 <see cref="HostSource"/> 抓。</summary>
    private Task<Desk> OpenInstalledAsync(FakeHostInstaller host, FakeReleases releases, bool autoDownload = true)
    {
        var startup = new FakeStartup();
        var files = new FakeFilePicker();
        var platform = new PlatformServices(_secrets, _toasts, startup, new FakeWakeMonitor(), new InProcessPluginLauncher())
        {
            OpenBrowser = _openedPages.Add,
            Network = releases,
            HostInstaller = host,
        };
        var folders = new AppFolders(Data, PluginFolder.WithDemoPlugin) { HostReleases = HostSource };
        var services = new AppServices(folders, platform, _time, releases.Keys);
        services.Start();
        services.Settings.Update(s => s with { HasSeenWelcome = true, AutoDownloadHostUpdates = autoDownload });

        var window = new MainWindow(services, _time, files);
        window.Show();
        return Task.FromResult(new Desk(services, window, startup, files, _time));
    }
}
