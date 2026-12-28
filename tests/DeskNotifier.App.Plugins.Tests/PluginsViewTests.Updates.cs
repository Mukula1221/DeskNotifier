using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Tests;
using DeskNotifier.Core.Updates;
using PathShape = Avalonia.Controls.Shapes.Path;
using PluginFolder = DeskNotifier.Core.Tests.PluginFolder;

namespace DeskNotifier.App.Tests;

public sealed partial class PluginsViewTests
{
    private const string Notes = "修正私訊有時候不跳通知";
    private const string Tampered = "下載的插件檔不完整或被改過，沒有使用";

    [Fact]
    public Task NewVersion_ShowsArrowAndBar_AndUpdateQueuesIt() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithInstalledDemoAsync();
        var window = desk.Window;
        PublishDemo(5, "0.2.0", notes: Notes);
        var page = ShowPage(window);
        await CheckedAsync(desk);

        var arrow = UpdateIcon(page, "示範插件");
        Assert.True(arrow.IsEffectivelyVisible);
        Assert.Equal("有新版 0.2.0", AutomationProperties.GetName(arrow));
        Assert.Equal("有新版 0.2.0", ToolTip.GetTip(arrow));
        Assert.True(Area(arrow, page).Right <= Area(StatusIcon(page, "示範插件"), page).Left, "箭頭不在狀態圖示左邊");

        var bar = UpdateBar(page);
        Assert.True(bar.IsEffectivelyVisible);
        Assert.Equal(["有新版 0.2.0，現在是 0.1.0", Notes], BarTexts(page));
        var description = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "送假的通知，用來試用 Desk Notifier。不會連到任何主機。");
        Assert.True(Area(bar, page).Top >= Area(description, page).Bottom, "新版的橫條不在說明下面");

        // 只用鍵盤按「更新」
        TabTo(window, ButtonWith(bar, "更新"));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => PendingBar(page).IsEffectivelyVisible && !ShowsUpdateBar(page), "按了更新沒有排進去");
        Assert.Contains("重新啟動後才會裝好：示範插件 0.2.0", Texts(PendingBar(page)));
        Assert.False(UpdateIcon(page, "示範插件").IsEffectivelyVisible);
    });

    [Fact]
    public Task NewVersion_NeedingNewerHost_HasNoButtonOrArrow() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithInstalledDemoAsync();
        PublishDemo(5, "0.2.0", minimumHostVersion: "9.0.0");
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);

        Assert.Equal(["有新版 0.2.0，需要更新主程式才能安裝"], BarTexts(page));
        Assert.DoesNotContain(UpdateBar(page).GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible);
        Assert.False(UpdateIcon(page, "示範插件").IsEffectivelyVisible);
    });

    // 安裝版才有「更新主程式」。按了換到「設定」畫面，把「版本」區塊捲進畫面
    [Fact]
    public Task NewVersion_NeedingNewerHost_OnInstalledCopy_GoesToVersion() => HeadlessApp.RunAsync(async () =>
    {
        _host = new FakeHostInstaller();
        await using var desk = await OpenWithInstalledDemoAsync();
        var window = desk.Window;
        PublishDemo(5, "0.2.0", minimumHostVersion: "9.0.0");
        var page = ShowPage(window);
        await CheckedAsync(desk);
        Assert.Contains("有新版 0.2.0，需要更新主程式才能安裝", Texts(UpdateBar(page)));

        Click(window, ButtonWith(UpdateBar(page), "更新主程式"));

        Assert.True(window.ViewModel.ShowsSettings);
        var settings = window.GetVisualDescendants().OfType<SettingsView>().Single();
        var version = Assert.Single(settings.GetVisualDescendants().OfType<Control>(), c => c.Name == "VersionSection");
        await HeadlessApp.Until(() => IsInView(version), "「版本」區塊沒有捲進畫面");
        Assert.True(version.FindAncestorOfType<ScrollViewer>()!.Offset.Y > 0, "「版本」區塊本來就看得到，測不出有沒有捲");
    });

    [Fact]
    public Task Available_NeedingNewerHost_OnInstalledCopy_HasHostButton() => HeadlessApp.RunAsync(async () =>
    {
        _host = new FakeHostInstaller();
        await using var desk = await OpenAsync();
        var alpha = Named("alpha", "Alpha");
        alpha["minimumHostVersion"] = "9.0.0";
        _releases.Publish(6, alpha);
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);

        Click(desk.Window, PluginButton(page, "Alpha"));

        Assert.Contains(PluginPackage.NeedsNewerHost, DetailTexts(page));
        Assert.True(ButtonWith(page, "更新主程式").IsEffectivelyEnabled);
        Assert.False(HasButton(page, "安裝"));
    });

    [Fact]
    public Task Update_WhileDownloading_IsGreyedOut_ThenRetryWorks() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithInstalledDemoAsync();
        var window = desk.Window;
        var file = PublishDemo(5, "0.2.0");
        var address = PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(5), "demo-0.2.0.dnplugin");
        _releases.Serve(address, [.. file.Take(file.Length - 1), (byte)(file[^1] ^ 1)]);
        var page = ShowPage(window);
        await CheckedAsync(desk);

        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(window, ButtonWith(UpdateBar(page), "更新"));
        await HeadlessApp.Until(() => BarTexts(page).Any(t => t.StartsWith("下載中…", StringComparison.Ordinal)), "沒有顯示下載中");
        var busy = ButtonWith(UpdateBar(page), "更新");
        Assert.False(busy.IsEffectivelyEnabled);
        Assert.Equal("正在更新", ToolTip.GetTip(busy));

        // 檔案被改過：雜湊對不起來
        _releases.Hold.SetResult();
        _releases.Hold = null;
        await HeadlessApp.Until(() => HasButton(UpdateBar(page), "再試一次"), "失敗之後沒有「再試一次」");
        Assert.Equal([$"更新沒有完成：{Tampered}。之後會自動再試"], BarTexts(page));

        // 只用鍵盤按「再試一次」
        _releases.Serve(address, file);
        TabTo(window, ButtonWith(UpdateBar(page), "再試一次"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => PendingBar(page).IsEffectivelyVisible && !ShowsUpdateBar(page), "再試一次沒有排進去");
    });

    // 新版載入失敗、退回舊版時，橫條已經講了，原本的紅字不再講一次
    [Fact]
    public Task NewVersionThatFailedToLoad_ReplacesTheOldRedText() => HeadlessApp.RunAsync(async () =>
    {
        var folder = WithDemo();
        await (await OpenAsync(folder, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            return Task.CompletedTask;
        })).DisposeAsync();
        PublishDemo(5, "0.2.0");
        await (await OpenAsync(folder, before: async services =>
        {
            await services.Updates.CheckAsync(byUser: false);
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.2.0"), PluginManager.HostVersion));
            var queued = Directory.GetDirectories(folder.Path).OrderByDescending(Directory.GetCreationTimeUtc).First();
            File.WriteAllText(Path.Combine(queued, "DemoPlugin.dll"), "不是 DLL");
        })).DisposeAsync();

        await using var desk = await OpenAsync(folder);
        var page = ShowPage(desk.Window);
        page.UpdateLayout();

        Assert.NotNull(DemoOf(desk).InstallProblem);
        var shown = Assert.Single(BarTexts(page));
        Assert.StartsWith("0.2.0 裝不上去：", shown, StringComparison.Ordinal);
        Assert.True(HasButton(UpdateBar(page), "再試一次"));
        Assert.DoesNotContain(DemoOf(desk).InstallProblem!, Texts(page));
    });

    [Fact]
    public Task Available_AreListedByName_UnderTheirOwnCaption() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);
        Assert.DoesNotContain("可以安裝", Texts(page));

        // 示範插件已經裝了（手動放的資料夾也算），不再列
        _releases.Publish(6, Named("zeta", "Zeta"), Named("demo", "示範插件"), Named("alpha", "Alpha"));
        await desk.Services.Updates.CheckAsync(byUser: true);
        Dispatcher.UIThread.RunJobs();
        page.UpdateLayout();

        Assert.Contains("已安裝", Texts(page));
        Assert.Contains("可以安裝", Texts(page));
        Assert.Equal(["示範插件", "Alpha", "Zeta"], PluginNames(page));

        // 報讀軟體念的是這個名稱
        Assert.Equal(["示範插件", "Alpha", "Zeta"], PluginButtons(page).Select(AutomationProperties.GetName));
        var caption = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "可以安裝");
        Assert.True(Area(caption, page).Top >= Area(PluginButton(page, "示範插件"), page).Bottom, "「可以安裝」不在已安裝的插件下面");
        Assert.True(Area(caption, page).Bottom <= Area(PluginButton(page, "Alpha"), page).Top, "「可以安裝」不在 Alpha 上面");
        Assert.DoesNotContain(PluginButton(page, "Alpha").GetVisualDescendants().OfType<Control>(), c => c.Name is "StatusIcon" or "UpdateIcon");

        // 選到「可以安裝」的插件：版本、說明和「安裝」
        Click(desk.Window, PluginButton(page, "Alpha"));
        Assert.Contains("Alpha", Headings(page));
        Assert.Contains("版本 0.2.0", DetailTexts(page));
        Assert.Contains("alpha 的說明", DetailTexts(page));
        Assert.True(ButtonWith(page, "安裝").IsEffectivelyEnabled);
        Assert.False(HasButton(page, "測試連線"));
        Assert.False(HasMoreButton(page));
    });

    [Fact]
    public Task NothingInstalled_ButAvailable_ShowsTwoColumns_AndInstallMovesItUp() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var window = desk.Window;
        _releases.Publish(5, Demo(5, "0.2.0", PluginFile("0.2.0")), Named("alpha", "Alpha"));
        var page = ShowPage(window);
        await CheckedAsync(desk);

        Assert.DoesNotContain("還沒有插件", Texts(page));
        Assert.DoesNotContain("已安裝", Texts(page));
        Assert.Contains("可以安裝", Texts(page));
        // 英文和中文哪一個排前面看語系，只看預設選了第一個
        var first = PluginNames(page)[0];
        Assert.Equal(["Alpha", "示範插件"], PluginNames(page).Order(StringComparer.Ordinal));
        Assert.True(PluginButton(page, first).IsChecked);
        Assert.Contains(first, Headings(page));

        // 只用鍵盤選到示範插件，按「安裝」
        foreach (var name in new[] { "Alpha", "示範插件" })
        {
            TabTo(window, PluginButton(page, name));
            Press(window, PhysicalKey.Space);
            await HeadlessApp.Until(() => Headings(page).Contains(name), $"用鍵盤選不到{name}");
        }

        TabTo(window, ButtonWith(page, "安裝"));
        Press(window, PhysicalKey.Enter);

        await HeadlessApp.Until(() => PendingBar(page).IsEffectivelyVisible && PluginNames(page).SequenceEqual(["示範插件", "Alpha"]), "按了安裝沒有排進去");
        Assert.Contains("已安裝", Texts(page));
        Assert.Equal("重新啟動後才會裝好", StatusOf(page, "示範插件"));
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Contains("重新啟動後才會裝好：示範插件 0.2.0", Texts(PendingBar(page)));
    });

    // 不用自己按「檢查更新」
    [Fact]
    public Task OpeningThePage_LooksForUpdates() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, Named("alpha", "Alpha"));

        var page = ShowPage(desk.Window);

        await HeadlessApp.Until(() => PluginNames(page).Contains("Alpha"), "打開「插件」畫面沒有檢查更新");
    });

    // 程式開著的時候又發布了新版，左欄和右欄都要換成新的內容
    [Fact]
    public Task Available_ShowsTheNewDetails_WhenANewerOneIsPublished() => HeadlessApp.RunAsync(async () =>
    {
        _host = new FakeHostInstaller();
        await using var desk = await OpenAsync();
        _releases.Publish(6, Named("alpha", "Alpha"));
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);
        Click(desk.Window, PluginButton(page, "Alpha"));
        Assert.True(HasButton(page, "安裝"));
        Assert.False(HasButton(page, "更新主程式"));

        var newer = Named("alpha", "Alpha Pro");
        newer["version"] = "0.3.0";
        newer["file"] = "alpha-0.3.0.dnplugin";
        newer["minimumHostVersion"] = "9.0.0";
        _releases.Publish(7, newer);
        await desk.Services.Updates.CheckAsync(byUser: true);
        Dispatcher.UIThread.RunJobs();
        desk.Window.UpdateLayout();

        Assert.Equal(["示範插件", "Alpha Pro"], PluginNames(page));
        Assert.Contains("Alpha Pro", Headings(page));
        Assert.Contains("版本 0.3.0", DetailTexts(page));
        Assert.Contains(PluginPackage.NeedsNewerHost, DetailTexts(page));
        Assert.True(HasButton(page, "更新主程式"));
        Assert.False(HasButton(page, "安裝"));
    });

    [Fact]
    public Task Available_DownloadThatFails_SaysWhy_ThenRetryWorks() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var window = desk.Window;
        var file = PluginFile("0.2.0");
        _releases.Publish(5, Demo(5, "0.2.0", file));
        var address = PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(5), "demo-0.2.0.dnplugin");
        _releases.Serve(address, [.. file.Take(file.Length - 1), (byte)(file[^1] ^ 1)]);
        var page = ShowPage(window);
        await CheckedAsync(desk);

        Click(window, ButtonWith(page, "安裝"));
        await HeadlessApp.Until(() => ProblemTexts(page).Any(t => t.Contains(Tampered, StringComparison.Ordinal)), "下載失敗沒有說原因");

        _releases.Serve(address, file);
        Click(window, ButtonWith(page, "再試一次"));
        await HeadlessApp.Until(() => PendingBar(page).IsEffectivelyVisible, "再試一次沒有排進去");
        Assert.Empty(ProblemTexts(page));
    });

    [Fact]
    public Task SwitchingToAvailable_WithUnsavedChanges_AsksFirst() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        _releases.Publish(6, Named("alpha", "Alpha"));
        var page = ShowPage(window);
        await CheckedAsync(desk);
        Type(window, Input<TextBox>(page, "帳號（必填）"), "tester");

        Click(window, PluginButton(page, "Alpha"));

        Assert.True(Prompt(page).IsEffectivelyVisible);
        Assert.Contains("示範插件", Headings(page));
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Click(window, ButtonWith(Prompt(page), "放棄修改"));
        Assert.Contains("Alpha", Headings(page));
    });

    [Fact]
    public Task CheckButton_ShowsProgressThenResult() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var window = desk.Window;
        var page = ShowPage(window);
        await CheckedAsync(desk);
        Assert.DoesNotContain(Texts(page), t => t.Contains("檢查", StringComparison.Ordinal) && t != "檢查更新");

        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TabTo(window, ButtonWith(page, "檢查更新"));
        Press(window, PhysicalKey.Enter);
        await HeadlessApp.Until(() => Texts(page).Contains("檢查中…"), "沒有顯示檢查中");
        var button = ButtonWith(page, "檢查更新");
        Assert.False(button.IsEffectivelyEnabled);
        Assert.Equal("正在檢查", ToolTip.GetTip(button));
        var caption = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "檢查中…");
        Assert.True(Area(caption, page).Top >= Area(button, page).Bottom, "檢查的結果不在按鈕下面");
        Assert.True(Area(button, page).Top >= Area(ButtonWith(page, InstallText), page).Bottom, "「檢查更新」不在「從檔案安裝…」下面");

        _releases.Hold.SetResult();
        _releases.Hold = null;
        await HeadlessApp.Until(() => Texts(page).Contains("都是最新版"), "沒有顯示都是最新版");

        // 換到別的畫面再回來就消失
        ShowSettings(window);
        page = ShowPage(window);
        Assert.DoesNotContain("都是最新版", Texts(page));

        _releases.Fail(PluginReleases.IndexAddress(FakeReleases.Source), HttpStatusCode.ServiceUnavailable);
        Click(window, ButtonWith(page, "檢查更新"));
        await HeadlessApp.Until(() => Texts(page).Contains("檢查更新失敗：GitHub 回應錯誤（503）"), "沒有顯示檢查失敗的原因");
    });

    // 沒有插件時「檢查更新」也看得到，和「從檔案安裝…」對齊
    [Fact]
    public Task CheckButton_IsShown_EvenWithoutPlugins() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);

        Assert.Contains("還沒有插件", Texts(page));
        Assert.True(ButtonWith(page, "檢查更新").IsEffectivelyEnabled);
        Assert.Equal("", Misaligned(Appearance.Default, page, "還沒有插件", "檢查更新"));
    });

    [Fact]
    public Task UpdateLooks_AreReadable_InEveryAppearance() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenWithInstalledDemoAsync();
        var window = desk.Window;
        _releases.Publish(5, Demo(5, "0.2.0", PluginFile("0.2.0"), Notes), Named("alpha", "Alpha"));
        var page = ShowPage(window);
        await CheckedAsync(desk);

        Appearance[] looks = [.. from style in Enum.GetValues<LookStyle>() from mode in new[] { ColorMode.Light, ColorMode.Dark } select new Appearance(style, mode, AccentColor.Teal)];
        foreach (var look in looks)
        {
            desk.Services.Settings.Update(s => s with { Appearance = look });
            var accent = Palette.Get(look.Mode == ColorMode.Dark, look.Accent).Accent;
            await HeadlessApp.Until(
                () => window.Classes.Contains(look.Style.ToString().ToLowerInvariant())
                    && window.FindResource("DeskKitAccentBrush") is ISolidColorBrush brush && brush.Color == accent,
                $"{look} 沒有套用");

            foreach (var (selected, name) in new[] { ("示範插件", "installed"), ("Alpha", "available") })
            {
                Click(window, PluginButton(page, selected));
                window.UpdateLayout();
                HeadlessApp.SaveLook(window, $"plugins-update-{name}-{look.Style}-{look.Mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(window, look);

                // 從別的插件換過來，也要看得到「更新」
                Assert.Equal(name == "installed", ShowsUpdateBar(page));
                Assert.Equal(StatusIcon(page, "示範插件").Bounds.Height, UpdateIcon(page, "示範插件").Bounds.Height, 0.5);
                var arrow = Assert.Single(UpdateIcon(page, "示範插件").GetVisualDescendants().OfType<PathShape>());
                Assert.Equal(accent, ((ISolidColorBrush)arrow.Stroke!).Color);
            }
        }
    });

    // 先從插件檔裝好 0.1.0 再重新啟動：資料夾是 32 個十六進位字，才算是可以更新的插件
    private async Task<Desk> OpenWithInstalledDemoAsync()
    {
        var folder = WithDemo();
        await (await OpenAsync(folder, before: services =>
        {
            services.Installer.Stage(PluginPackage.Read(PluginFile("0.1.0"), PluginManager.HostVersion));
            return Task.CompletedTask;
        })).DisposeAsync();
        return await OpenAsync(folder);
    }

    /// <summary>發布只有示範插件的插件索引，插件檔也放上去。</summary>
    /// <returns>插件檔。</returns>
    private byte[] PublishDemo(long serial, string version, string? notes = null, string minimumHostVersion = "0.1.0")
    {
        var file = PluginFile(version);
        _releases.Publish(serial, Demo(serial, version, file, notes, minimumHostVersion));
        return file;
    }

    // 插件檔放上 serial 那一個 Release，插件索引寫的大小和雜湊照這個檔案
    private JsonObject Demo(long serial, string version, byte[] file, string? notes = null, string minimumHostVersion = "0.1.0")
    {
        var plugin = FakeReleases.Plugin("demo", version, minimumHostVersion, Convert.ToHexStringLower(SHA256.HashData(file)), file.Length);
        plugin["name"] = "示範插件";
        if (notes is not null) plugin["notes"] = notes;
        _releases.Serve(PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(serial), $"demo-{version}.dnplugin"), file);
        return plugin;
    }

    private static JsonObject Named(string id, string name)
    {
        var plugin = FakeReleases.Plugin(id);
        plugin["name"] = name;
        return plugin;
    }

    // 打開「插件」畫面時在背景抓插件索引，等它做完，結果排進畫面執行緒
    private static async Task CheckedAsync(Desk desk)
    {
        await desk.Services.Updates.CheckAsync(byUser: false);
        Dispatcher.UIThread.RunJobs();
        desk.Window.UpdateLayout();
    }

    private static Control UpdateBar(PluginsView page) =>
        Assert.Single(page.GetVisualDescendants().OfType<Control>(), c => c.Name == "UpdateBar" && c.IsEffectivelyVisible);

    private static bool ShowsUpdateBar(PluginsView page) =>
        page.GetVisualDescendants().OfType<Control>().Any(c => c.Name == "UpdateBar" && c.IsEffectivelyVisible);

    // 橫條上的字，不含按鈕
    private static List<string> BarTexts(PluginsView page) =>
        [.. Texts(UpdateBar(page)).Where(t => t is not ("更新" or "再試一次"))];

    private static bool HasMoreButton(PluginsView page) =>
        page.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "更多操作");

    private static Control UpdateIcon(PluginsView page, string name) =>
        Assert.Single(PluginButton(page, name).GetVisualDescendants().OfType<Control>(), c => c.Name == "UpdateIcon");
}
