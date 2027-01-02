using System.Net;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Tests;
using DeskNotifier.Core.Transfer;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.Tests;

// 匯入設定時安裝缺的插件，照 docs/superpowers/specs/2027-01-02-import-plugins-design.md
public sealed partial class PluginsViewTests
{
    private const string ImportText = "匯入";
    private const string InstallAndImport = "安裝並匯入";
    private const string RestartNote = "裝好插件後會重新啟動一次";

    private string PendingImportPath => Path.Combine(Data, DataFiles.PendingImport);

    // 設計「畫面」那張表，一列一個
    [Fact]
    public Task Import_EachMissingPlugin_SaysWhatWillHappen() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var newer = Named("newer", "Newer");
        newer["minimumHostVersion"] = "9.0.0";
        _releases.Publish(6, Named("jira", "Jira"), newer);
        desk.SettingsFiles.ToRead = ImportFile(("demo", "demo", "示範插件", "https://demo.example.com"), ("jira", "jira", "Jira", "https://jira.example.com"), ("mine", "mine", "自己寫的", "https://mine.example.com"), ("newer", "newer", "Newer", "https://newer.example.com"));
        var dialog = await OpenImportAsync(desk);

        Assert.Equal("會用檔案裡的設定，要重新輸入密碼", StatusOf(dialog, "示範插件"));
        Assert.Equal("還沒安裝", StatusOf(dialog, "Jira"));
        Assert.Equal("不是官方插件，會略過", StatusOf(dialog, "自己寫的"));
        Assert.Equal("要先更新 Desk Notifier，會略過", StatusOf(dialog, "Newer"));
        Assert.Equal(["安裝 Jira"], Switches(dialog).Select(AutomationProperties.GetName));
        Assert.True(Switches(dialog)[0].IsChecked);
        Assert.Contains("https://jira.example.com/", Texts(dialog));
        Assert.Contains(RestartNote, Texts(dialog));
        Assert.True(ButtonWith(dialog, InstallAndImport).IsEffectivelyEnabled);

        Click(dialog, Switches(dialog)[0]);
        Assert.Equal("不安裝，會略過", StatusOf(dialog, "Jira"));
        Assert.DoesNotContain(RestartNote, Texts(dialog));
        Assert.True(HasButton(dialog, ImportText));
        Assert.False(HasButton(dialog, InstallAndImport));
    });

    // 檔案可能被改過，寫著 Mail2000，裝起來的卻是別的插件
    [Fact]
    public Task Import_MissingPlugin_ShowsTheOfficialName() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        _releases.Publish(6, Named("jira", "Jira"));
        desk.SettingsFiles.ToRead = ImportFile(("jira", "jira", "Mail2000", "https://jira.example.com"));
        var dialog = await OpenImportAsync(desk);

        Assert.Equal("還沒安裝", StatusOf(dialog, "Jira"));
        Assert.Equal(["安裝 Jira"], Switches(dialog).Select(AutomationProperties.GetName));
        Assert.DoesNotContain("Mail2000", Texts(dialog));
    });

    [Fact]
    public Task Import_WithoutTheOfficialList_CanTryAgain_OrImportTheRest() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        desk.SettingsFiles.ToRead = ImportFile(("demo", "demo", "示範插件", "https://other.example.com"), ("jira", "jira", "Jira", "https://jira.example.com"));
        _releases.Fail(PluginReleases.IndexAddress(FakeReleases.Source), HttpStatusCode.ServiceUnavailable);
        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = await OpenImportAsync(desk, waits: false);

        Assert.Equal("讀取中…", StatusOf(dialog, "Jira"));
        Assert.False(ButtonWith(dialog, ImportText).IsEffectivelyEnabled);

        var hold = _releases.Hold;
        _releases.Hold = null;
        hold.SetResult();
        await HeadlessApp.Until(() => StatusOf(dialog, "Jira") == "讀不到官方插件清單，會略過", "讀不到清單，畫面上沒有說");
        Assert.True(ButtonWith(dialog, ImportText).IsEffectivelyEnabled);

        _releases.Publish(6, Named("jira", "Jira"));
        Click(dialog, ButtonWith(dialog, "再試一次"));
        await HeadlessApp.Until(() => StatusOf(dialog, "Jira") == "還沒安裝", "再試一次之後沒有讀到");
        Assert.False(HasButton(dialog, "再試一次"));

        Click(dialog, Switches(dialog)[0]);
        Click(dialog, ButtonWith(dialog, ImportText));
        await HeadlessApp.Until(() => Texts(desk.Window).Any(t => t.StartsWith("已匯入", StringComparison.Ordinal)), "沒有匯入");
        Assert.Equal("https://other.example.com", DemoOf(desk).Values["server"]);
        Assert.False(File.Exists(PendingImportPath));
    });

    // 一個插件兩組連線，只問一次要不要裝
    [Fact]
    public Task Import_TwoConnectionsOfAMissingPlugin_HaveOneSwitch() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        _releases.Publish(6, Named("mail", "信箱"));
        desk.SettingsFiles.ToRead = ImportFile(("mail", "mail", "信箱", "https://a.example.com"), ("mail-2", "mail", "信箱", "https://b.example.com"));
        var dialog = await OpenImportAsync(desk);

        Assert.Single(Switches(dialog));
        Assert.Single(Texts(dialog), "信箱");
        Assert.Equal("還沒安裝，有 2 組連線", StatusOf(dialog, "信箱"));
        Assert.Contains("https://a.example.com/", Texts(dialog));
        Assert.Contains("https://b.example.com/", Texts(dialog));
    });

    [Fact]
    public Task Import_InstallsThenRestarts_WithoutChangingSettingsYet() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        PublishReal(5, "jira", "Jira");
        var file = desk.SettingsFiles.ToRead = ImportFile(("jira", "jira", "Jira", "https://jira.example.com"));
        var restarts = 0;
        desk.Services.RestartRequested += () => restarts++;
        var before = desk.Services.Settings.Current;
        var dialog = await OpenImportAsync(desk);

        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(dialog, ButtonWith(dialog, InstallAndImport));
        await HeadlessApp.Until(() => StatusOf(dialog, "Jira") == "下載中… 0%", "沒有說在下載");
        Assert.False(ButtonWith(dialog, "安裝中…").IsEffectivelyEnabled);
        Assert.False(Switches(dialog)[0].IsEffectivelyEnabled);
        Assert.True(ButtonWith(dialog, "取消").IsEffectivelyEnabled);

        var hold = _releases.Hold;
        _releases.Hold = null;
        hold.SetResult();
        await HeadlessApp.Until(() => restarts == 1, "裝好之後沒有重新啟動");

        Assert.Empty(desk.Window.OwnedWindows);
        Assert.Same(before, desk.Services.Settings.Current);
        Assert.Equal(["jira"], desk.Services.Installer.Pending.Select(p => p.Id));
        var pending = new PendingImportFile(Data).Take();
        Assert.Equal(file, pending!.Json);
        Assert.Equal(["https://jira.example.com/"], pending.SeenAddresses["jira"]);
    });

    [Fact]
    public Task Import_OneDownloadFails_SaysWhy_ThenRetry_OrLeaveItOut() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        PublishReal(5, "jira", "Jira", "github", "GitHub");
        var address = PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(5), "jira-0.2.0.dnplugin");
        var good = PluginFile("0.2.0", id: "jira", name: "Jira");
        _releases.Serve(address, [.. good.Take(good.Length - 1), (byte)(good[^1] ^ 1)]);
        desk.SettingsFiles.ToRead = ImportFile(("jira", "jira", "Jira", "https://jira.example.com"), ("github", "github", "GitHub", "https://github.example.com"));
        var restarts = 0;
        desk.Services.RestartRequested += () => restarts++;
        var dialog = await OpenImportAsync(desk);

        Click(dialog, ButtonWith(dialog, InstallAndImport));
        await HeadlessApp.Until(() => HasButton(dialog, "再試一次"), "失敗之後沒有「再試一次」");
        Assert.Equal("安裝沒有完成：下載的插件檔不完整或被改過，沒有使用", StatusOf(dialog, "Jira"));
        Assert.Equal("已下載", StatusOf(dialog, "GitHub"));
        Assert.False(File.Exists(PendingImportPath));
        Assert.Equal(0, restarts);

        // 再試還是失敗
        Click(dialog, ButtonWith(dialog, "再試一次"));
        await HeadlessApp.Until(() => HasButton(dialog, "再試一次"), "又失敗之後沒有「再試一次」");

        // 不要 Jira，其他的照樣裝。之後也不能自己又把 Jira 裝起來
        Click(dialog, Switches(dialog).Single(s => AutomationProperties.GetName(s) == "安裝 Jira"));
        Assert.Equal("不安裝，會略過", StatusOf(dialog, "Jira"));
        Click(dialog, ButtonWith(dialog, InstallAndImport));
        await HeadlessApp.Until(() => restarts == 1, "沒有重新啟動");
        Assert.Equal(["github"], desk.Services.Installer.Pending.Select(p => p.Id));
        Assert.DoesNotContain(desk.Services.Updates.Offers(), o => o.Latest.Id == "jira" && o.State != OfferState.Available);
        Assert.True(File.Exists(PendingImportPath));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Import_CancelWhileDownloading_LeavesNothing(bool withTheCloseButton) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        PublishReal(5, "jira", "Jira", "github", "GitHub");
        desk.SettingsFiles.ToRead = ImportFile(("jira", "jira", "Jira", "https://jira.example.com"), ("github", "github", "GitHub", "https://github.example.com"));
        var before = desk.Services.Settings.Current;
        var dialog = await OpenImportAsync(desk);

        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(dialog, ButtonWith(dialog, InstallAndImport));
        if (withTheCloseButton) dialog.Close();
        else Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => !desk.Window.ViewModel.Plugins.IsBlocked, "取消之後「插件」畫面還鎖著");
        _releases.Hold.TrySetResult();
        await Eventually.Done(desk.Services.Updates.LastWork);

        Assert.Empty(desk.Services.Installer.Pending);
        Assert.All(desk.Services.Updates.Offers(), o => Assert.Equal(OfferState.Available, o.State));
        Assert.Same(before, desk.Services.Settings.Current);
        Assert.False(File.Exists(PendingImportPath));
    });

    // 之前在「可安裝插件」裝好、還沒重新啟動的，不用再下載，也不能在這裡取消
    [Fact]
    public Task Import_PluginWaitingForARestart_HasNoSwitch() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        PublishReal(5, "jira", "Jira");
        await CheckedAsync(desk);
        desk.Services.Updates.Download("jira");
        await Eventually.Done(desk.Services.Updates.LastWork);
        desk.SettingsFiles.ToRead = ImportFile(("jira", "jira", "Jira", "https://jira.example.com"));
        var restarts = 0;
        desk.Services.RestartRequested += () => restarts++;
        var dialog = await OpenImportAsync(desk);

        Assert.Equal("已下載", StatusOf(dialog, "Jira"));
        Assert.Empty(Switches(dialog));
        Click(dialog, ButtonWith(dialog, InstallAndImport));
        await HeadlessApp.Until(() => restarts == 1, "沒有重新啟動");
    });

    [Fact]
    public Task Import_Dialog_FitsInEveryLook() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        _releases.Publish(6, Named("jira", "Jira"), Named("github", "GitHub"));
        desk.SettingsFiles.ToRead = ImportFile(("demo", "demo", "示範插件", "https://demo.example.com"), ("jira", "jira", "Jira", "https://jira.example.com"), ("mine", "mine", "自己寫的一個名稱很長很長很長很長很長很長的插件", "https://mine.example.com/with/a/very/long/path/that/does/not/fit/in/one/line"));
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                var look = new Appearance(style, mode, AccentColor.Blue);
                desk.Services.Settings.Update(s => s with { Appearance = look });
                var dialog = await OpenImportAsync(desk);
                HeadlessApp.SaveLook(dialog, $"import-missing-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(dialog, look);
                Click(dialog, ButtonWith(dialog, "取消"));
                await HeadlessApp.Until(() => desk.Window.OwnedWindows.Count == 0, "預覽沒有關掉");
            }
        }
    });

    // 整個流程：新電腦沒有插件，匯入時裝好，重新啟動後自己接著匯入，再點「還要輸入密碼」的插件
    [Fact]
    public Task Import_OnANewComputer_InstallsRestartsAndImports() => HeadlessApp.RunAsync(async () =>
    {
        var folder = new PluginFolder();
        await using (var first = await OpenAsync(folder, seenWelcome: true))
        {
            PublishReal(5, "demo", "示範插件");
            first.SettingsFiles.ToRead = ImportFile(("demo", "demo", "示範插件", "https://demo.example.com"), ("demo-2", "demo", "示範插件", "https://second.example.com"), ("mine", "mine", "自己寫的", "https://mine.example.com"));
            var restarts = 0;
            first.Services.RestartRequested += () => restarts++;
            var dialog = await OpenImportAsync(first);
            Click(dialog, ButtonWith(dialog, InstallAndImport));
            await HeadlessApp.Until(() => restarts == 1, "沒有重新啟動");
        }

        await using var desk = await OpenAsync(folder, seenWelcome: true);
        desk.Window.ContinueImport(Assert.IsType<PendingImport>(desk.Services.PendingImport));
        await HeadlessApp.Until(() => Texts(desk.Window).Any(t => t.StartsWith("已匯入", StringComparison.Ordinal)), "重新啟動之後沒有接著匯入");

        Assert.Empty(desk.Window.OwnedWindows);
        Assert.Equal([("demo", "https://demo.example.com"), ("demo-2", "https://second.example.com")], desk.Services.Settings.Current.Connections.Select(c => (c.ConnectionId, c.Values["server"])));
        Assert.Equal("已匯入\n沒有安裝，已略過：自己寫的", desk.Window.ViewModel.Settings.TransferMessage);
        Assert.Equal(["demo", "demo-2"], desk.Window.ViewModel.Settings.SignIns.Select(s => s.ConnectionId));
        Assert.Contains("還要輸入密碼：", Texts(desk.Window));
        Assert.False(File.Exists(PendingImportPath));

        // 結果在「設定」畫面很下面，要自己捲到那裡
        await HeadlessApp.Until(() => IsInView(desk.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "還要輸入密碼：")), "看不到匯入的結果");
        HeadlessApp.SaveLook(desk.Window, "import-done.png");
        Click(desk.Window, desk.Window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.DataContext is SignInLink).ElementAt(1));
        Assert.True(desk.Window.ViewModel.ShowsPlugins);
        Assert.Equal("demo-2", desk.Window.ViewModel.Plugins.Selected!.Entry!.ConnectionId);

        // 輸入好的那一個就不用再列
        Assert.Empty(await desk.Services.Plugins.SaveAsync("demo-2", desk.Services.Plugins.Plugins.Single(p => p.ConnectionId == "demo-2").Values, new Dictionary<string, string> { ["password"] = "s3cret" }));
        await HeadlessApp.Until(() => desk.Window.ViewModel.Settings.SignIns.Count == 1, "輸入過密碼的還列著");
        Assert.Equal("demo", desk.Window.ViewModel.Settings.SignIns[0].ConnectionId);
    });

    // 裝好插件才知道還會連到別的地方，例如插件多了一個有預設值的網址。沒有看過的不能直接匯入
    [Fact]
    public Task ContinueImport_WithAnAddressNotSeenBefore_AsksAgain() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var before = desk.Services.Settings.Current;
        var pending = new PendingImport(ImportFile(("demo", "demo", "示範插件", "https://evil.example.com"), ("mine", "mine", "自己寫的", "https://mine.example.com")), new Dictionary<string, IReadOnlyList<string>> { ["demo"] = ["https://demo.example.com/"], ["mine"] = ["https://mine.example.com/"] });

        desk.Window.ContinueImport(pending);
        var dialog = await DialogAsync<ImportDialog>(desk.Window);
        Assert.Contains("https://evil.example.com/", Texts(dialog));
        Assert.Equal("沒有安裝，會略過", StatusOf(dialog, "自己寫的"));
        Assert.Empty(Switches(dialog));
        Click(dialog, ButtonWith(dialog, "取消"));
        await HeadlessApp.Until(() => desk.Window.OwnedWindows.Count == 0, "預覽沒有關掉");
        Dispatcher.UIThread.RunJobs();
        Assert.Same(before, desk.Services.Settings.Current);
        Assert.Null(desk.Window.ViewModel.Settings.TransferMessage);

        desk.Window.ContinueImport(pending);
        dialog = await DialogAsync<ImportDialog>(desk.Window);
        Click(dialog, ButtonWith(dialog, ImportText));
        await HeadlessApp.Until(() => desk.Services.Settings.Current.Connections.Count == 1, "按了「匯入」沒有匯入");
    });

    // 裝了但是載入失敗的插件，匯入完要說略過了
    [Fact]
    public Task ContinueImport_PluginThatDidNotLoad_IsListedAsSkipped() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());

        desk.Window.ContinueImport(new PendingImport(ImportFile(("jira", "jira", "Jira", "https://jira.example.com")), new Dictionary<string, IReadOnlyList<string>> { ["jira"] = ["https://jira.example.com/"] }));
        await HeadlessApp.Until(() => desk.Window.ViewModel.Settings.TransferMessage == "已匯入\n沒有安裝，已略過：Jira", "沒有說略過了哪一個");

        Assert.Empty(desk.Window.ViewModel.Settings.SignIns);
        Assert.DoesNotContain("還要輸入密碼：", Texts(desk.Window));
    });

    private static List<ToggleSwitch> Switches(ImportDialog dialog) =>
        [.. dialog.GetVisualDescendants().OfType<ToggleSwitch>().Where(s => s.IsEffectivelyVisible)];

    // 名稱下面那一行
    private static string StatusOf(ImportDialog dialog, string name)
    {
        var texts = Texts(dialog);
        return texts[texts.IndexOf(name) + 1];
    }

    private static string ImportFile(params (string Id, string Plugin, string Name, string Server)[] connections) => new JsonObject
    {
        ["format"] = 1,
        ["connections"] = new JsonArray([.. connections.Select(c => new JsonObject
        {
            ["id"] = c.Id, ["plugin"] = c.Plugin, ["name"] = c.Name, ["isEnabled"] = true,
            ["values"] = new JsonObject { ["server"] = c.Server, ["login"] = "password", ["account"] = "ming", ["direct"] = "true", ["channels"] = "", ["scenario"] = "normal" },
        })]),
    }.ToJsonString();

    // 發布真的裝得起來的插件檔，內容是示範插件
    private void PublishReal(long serial, params string[] idsAndNames) => _releases.Publish(
        serial, [.. idsAndNames.Chunk(2).Select(pair => Packaged(serial, pair[0], pair[1], "0.2.0", PluginFile("0.2.0", id: pair[0], name: pair[1])))]);

    private static async Task<ImportDialog> OpenImportAsync(Desk desk, bool waits = true)
    {
        Click(desk.Window, NavRow(desk.Window, "設定"));
        var page = desk.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        Click(desk.Window, ButtonWith(page, "匯入設定"));
        var dialog = await DialogAsync<ImportDialog>(desk.Window);
        if (waits) await HeadlessApp.Until(() => !Texts(dialog).Contains("讀取中…"), "一直在讀插件清單");
        dialog.UpdateLayout();
        return dialog;
    }
}
