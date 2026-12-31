using System.Net;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Tests;
using DeskNotifier.Core.Updates;
using PluginFolder = DeskNotifier.Core.Tests.PluginFolder;

namespace DeskNotifier.App.Tests;

// 「查看可安裝插件」的小視窗，照 docs/superpowers/specs/2026-12-31-plugin-store-window-design.md
public sealed partial class PluginsViewTests
{
    private const string BrowseText = "查看可安裝插件";
    private const string SamplesTitle = "通知的樣子";
    private const string SetupTitle = "要準備";
    private const string Ready = "重新啟動後才會裝好";

    [Fact]
    public Task Store_ListsNotInstalledFirst_ThenInstalled() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, Named("zeta", "Zeta"), Named("demo", "示範插件"), Named("alpha", "Alpha"));
        var store = await OpenStoreAsync(desk);

        Assert.Equal("可安裝插件", store.Title);
        Assert.Equal(["Alpha", "Zeta", "示範插件"], StoreNames(store));
        Assert.Equal([null, null, "已安裝"], StoreNames(store).Select(name => LabelOf(store, name)));
        Assert.True(StoreRow(store, "Alpha").IsChecked);

        // 報讀軟體念得出名稱和狀態
        Assert.Equal(["Alpha", "Zeta", "示範插件，已安裝"], StoreRows(store).Select(AutomationProperties.GetName));
    });

    [Fact]
    public Task Store_ShowsThePreview() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, WithPreview(Named("alpha", "Alpha"), [("王小明 私訊你", "測試環境好了"), ("web 的 pipeline 失敗", "")], ["Alpha 的網址", "帳號和密碼"]), Named("zeta", "Zeta"));
        var store = await OpenStoreAsync(desk);

        Assert.Contains("Alpha", Headings(store));
        Assert.Equal(
            ["Alpha", "版本 0.2.0", "alpha 的說明", SamplesTitle, "王小明 私訊你", "測試環境好了", "web 的 pipeline 失敗", SetupTitle, "Alpha 的網址", "帳號和密碼"],
            StoreTexts(store).Where(t => t != "安裝"));

        Click(store, StoreRow(store, "Zeta"));
        Assert.Equal(["Zeta", "版本 0.2.0", "zeta 的說明"], StoreTexts(store).Where(t => t != "安裝"));
    });

    // 設計第 2 節的表，由上到下
    [Fact]
    public Task Store_ShowsEachState() => HeadlessApp.RunAsync(async () =>
    {
        _host = new FakeHostInstaller();
        var folder = WithDemo();
        folder.Add("Mail", () => new FakePlugin { Info = Mail });
        await using var desk = await OpenAsync(folder);
        var newer = Named("newer", "Newer");
        newer["minimumHostVersion"] = "9.0.0";
        _releases.Publish(6, Named("alpha", "Alpha"), Named("broken", "Broken"), newer, Named("demo", "示範插件"), Named("mail", "信箱"));
        await CheckedAsync(desk);
        desk.Services.Updates.RecordLoadResults(
            [new CandidateResult(new PluginCandidate(new Core.Plugins.Packages.PluginFolder("broken", "Broken"), null, "broken", "Broken", new Version(0, 2, 0), null), FirstLoaded: false, Problem: null, Reason: "插件建立時出錯")]);
        var mail = desk.Services.Plugins.Plugins.Single(p => p.Info.Id == "mail");
        await desk.Services.Remover.RemoveAsync(mail.FolderName, "mail");
        var store = await OpenStoreAsync(desk);

        Expect("Alpha", "版本 0.2.0", "安裝", canPress: true, status: null);
        Expect("Broken", "版本 0.2.0", null, canPress: false, "0.2.0 裝不上去：插件建立時出錯");
        Expect("Newer", "版本 0.2.0", null, canPress: false, PluginPackage.NeedsNewerHost);
        Assert.True(ButtonWith(store, "更新主程式").IsEffectivelyEnabled);
        Expect("示範插件", $"版本 {DemoOf(desk).Info.Version}", null, canPress: false, "已安裝");
        Expect("信箱", "版本 1.0", null, canPress: false, "重新啟動後移除");
        Assert.Equal("重新啟動後移除", LabelOf(store, "信箱"));

        void Expect(string name, string version, string? button, bool canPress, string? status)
        {
            Click(store, StoreRow(store, name));
            Assert.Contains(version, StoreTexts(store));
            foreach (var text in new[] { "安裝", "再試一次" }) Assert.Equal(text == button, HasButton(store, text));
            if (button is not null) Assert.Equal(canPress, ButtonWith(store, button).IsEffectivelyEnabled);
            Assert.Equal(status, StatusOf(store));
        }
    });

    [Fact]
    public Task Store_WhileInstalling_SaysHowFar_ThenWhyItFailed_ThenRetryWorks() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var file = PluginFile("0.2.0");
        _releases.Publish(5, Demo(5, "0.2.0", file));
        var address = PluginReleases.FileAddress(FakeReleases.Source, FakeReleases.TagOf(5), "demo-0.2.0.dnplugin");
        _releases.Serve(address, [.. file.Take(file.Length - 1), (byte)(file[^1] ^ 1)]);
        var store = await OpenStoreAsync(desk);

        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(store, ButtonWith(store, "安裝"));
        await StoreUntil(store, () => StatusOf(store)?.StartsWith("下載中…", StringComparison.Ordinal) == true, "沒有顯示下載中");
        Assert.False(ButtonWith(store, "安裝").IsEffectivelyEnabled);
        Assert.Equal("正在安裝", ToolTip.GetTip(ButtonWith(store, "安裝")));

        // 檔案被改過：雜湊對不起來
        _releases.Hold.SetResult();
        _releases.Hold = null;
        await StoreUntil(store, () => HasButton(store, "再試一次"), "失敗之後沒有「再試一次」");
        Assert.Equal($"安裝沒有完成：{Tampered}。之後會自動再試", StatusOf(store));
        Assert.Equal([StatusOf(store)!], ProblemTexts(store));

        _releases.Serve(address, file);
        Click(store, ButtonWith(store, "再試一次"));
        await StoreUntil(store, () => StatusOf(store) == Ready, "再試一次沒有排進去");
        Assert.Empty(ProblemTexts(store));
        Assert.False(HasButton(store, "安裝"));
        Assert.Contains("版本 0.2.0", StoreTexts(store));
    });

    [Fact]
    public Task Store_InstallsSeveral_WithoutClosing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        var (demo, other) = (PluginFile("0.2.0"), PluginFile("0.3.0", id: "other", name: "Other"));
        _releases.Publish(5, Demo(5, "0.2.0", demo), Packaged(5, "other", "Other", "0.3.0", other), Named("zeta", "Zeta"));
        var store = await OpenStoreAsync(desk);
        var names = StoreNames(store);

        // 兩個都按了才放行，第二個要排隊等第一個
        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var name in new[] { "示範插件", "Other" })
        {
            Click(store, StoreRow(store, name));
            Click(store, ButtonWith(store, "安裝"));
        }

        await StoreUntil(store, () => StatusOf(store) == "等待中…", "第二個沒有排隊");
        _releases.Hold.SetResult();
        _releases.Hold = null;

        await StoreUntil(store, () => LabelOf(store, "Other") == "重新啟動後裝好" && LabelOf(store, "示範插件") == "重新啟動後裝好", "兩個沒有都裝好");
        Assert.Equal(names, StoreNames(store));
        Assert.True(StoreRow(store, "Other").IsChecked);
        Assert.Null(LabelOf(store, "Zeta"));
        Assert.Single(desk.Window.OwnedWindows);
        var bar = StoreBar(store);
        Assert.True(bar.IsEffectivelyVisible);
        Assert.Contains(Texts(bar), t => t.StartsWith("重新啟動後才會裝好：", StringComparison.Ordinal) && t.Contains("示範插件 0.2.0", StringComparison.Ordinal) && t.Contains("Other 0.3.0", StringComparison.Ordinal));
    });

    [Fact]
    public Task Store_ShowsLoading_ThenWhyItFailed_ThenRetries() => HeadlessApp.RunAsync(async () =>
    {
        var index = PluginReleases.IndexAddress(FakeReleases.Source);
        _releases.Fail(index, HttpStatusCode.ServiceUnavailable);
        await using var desk = await OpenAsync();
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);

        // 剛檢查失敗，還不到 10 分鐘。沒有插件可以看，所以不等
        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(desk.Window, ButtonWith(page, BrowseText));
        var store = await DialogAsync<PluginStoreDialog>(desk.Window);
        await StoreUntil(store, () => Texts(store).SequenceEqual(["讀取中…"]), "沒有顯示讀取中");

        _releases.Hold.SetResult();
        _releases.Hold = null;
        await StoreUntil(store, () => HasButton(store, "再試一次"), "抓不到沒有「再試一次」");
        Assert.Contains("讀不到可安裝的插件：GitHub 回應錯誤（503）", Texts(store));

        _releases.Publish(6, Named("alpha", "Alpha"));
        Click(store, ButtonWith(store, "再試一次"));
        await StoreUntil(store, () => StoreNames(store).SequenceEqual(["Alpha"]), "再試一次沒有列出插件");
        Assert.True(HasButton(store, "安裝"));
        Assert.DoesNotContain(Texts(store), t => t.StartsWith("讀", StringComparison.Ordinal));
    });

    [Fact]
    public Task Store_WithoutAnyPlugin_SaysSo() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        var store = await OpenStoreAsync(desk);

        Assert.Equal(["目前沒有可安裝的插件"], Texts(store));
        Assert.False(HasButton(store, "再試一次"));
    });

    [Fact]
    public Task Store_StartsAtTheTop_ForEachPlugin() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, Longest("alpha"), Longest("zeta"));
        var store = await OpenStoreAsync(desk);
        var details = store.FindControl<ScrollViewer>("Details")!;
        Assert.True(details.Extent.Height > details.Viewport.Height, "內容不夠長，測不出來");
        details.Offset = new Vector(0, details.Extent.Height);
        store.UpdateLayout();
        Assert.True(details.Offset.Y > 0);

        Click(store, StoreRows(store)[1]);
        store.UpdateLayout();

        Assert.Equal(0, details.Offset.Y);
    });

    // 發布指令和主程式都會擋住更長的，這裡是最長的情況
    [Fact]
    public Task Store_LongTexts_KeepTheButtonInView() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, Longest("alpha"));
        var store = await OpenStoreAsync(desk);
        HeadlessApp.SaveLook(store, "store-longest.png");

        var button = Area(ButtonWith(store, "安裝"), store);
        Assert.True(new Rect(store.ClientSize).Contains(button), $"「安裝」在 {button}，超出視窗 {store.ClientSize}");
        foreach (var viewer in store.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.IsEffectivelyVisible))
            Assert.True(viewer.Extent.Width <= viewer.Viewport.Width + 0.5, $"{viewer.Name} 可以左右捲");

        // 說明和要準備的換行，全部看得到。範例和收件夾一樣一行，放不下的用「…」
        var wrapped = store.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text is ['說' or '備', ..]).ToList();
        Assert.Equal(1 + PluginPreview.MaxSetup, wrapped.Count);
        Assert.All(wrapped, t => Assert.True(t.TextLayout.TextLines.Count > 1 && t.TextLayout.TextLines.All(l => !l.HasCollapsed), $"「{t.Text![..10]}」沒有換行"));
    });

    [Fact]
    public Task Store_KeepsTheSelection_WhenANewIndexArrives() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, Named("alpha", "Alpha"), Named("mid", "Mid"), Named("zeta", "Zeta"));
        var store = await OpenStoreAsync(desk);
        Click(store, StoreRow(store, "Mid"));

        // 選到的改了名稱和版本，另外多一個排在最前面的
        var renamed = WithPreview(Named("mid", "Mid Pro"), [("新的範例", "")], []);
        renamed["version"] = "0.3.0";
        renamed["file"] = "mid-0.3.0.dnplugin";
        _releases.Publish(7, Named("aaa", "AAA"), Named("alpha", "Alpha"), renamed, Named("zeta", "Zeta"));
        await PublishedAsync(desk, store);

        Assert.Equal(["Alpha", "Mid Pro", "Zeta", "AAA"], StoreNames(store));
        Assert.True(StoreRow(store, "Mid Pro").IsChecked);
        Assert.Contains("版本 0.3.0", StoreTexts(store));
        Assert.Contains("新的範例", StoreTexts(store));

        // 選到的拿掉了
        _releases.Publish(8, Named("aaa", "AAA"), Named("zeta", "Zeta"));
        await PublishedAsync(desk, store);

        Assert.Equal(["Zeta", "AAA"], StoreNames(store));
        Assert.True(StoreRow(store, "Zeta").IsChecked);
        Assert.Contains("Zeta", Headings(store));
    });

    [Fact]
    public Task Store_Looks_AreReadable_InEveryAppearance() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        _releases.Publish(5, Realistic(5));
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);

        // 先裝好一個，下面那一條和左邊的狀態才看得到
        desk.Services.Updates.Download("demo");
        await HeadlessApp.Until(() => PendingBar(page).IsEffectivelyVisible, "沒有裝好");

        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                var look = new Appearance(style, mode, AccentColor.Teal);
                desk.Services.Settings.Update(s => s with { Appearance = look });
                var accent = Palette.Get(mode == ColorMode.Dark, look.Accent).Accent;
                await HeadlessApp.Until(
                    () => desk.Window.Classes.Contains(style.ToString().ToLowerInvariant())
                        && desk.Window.FindResource("DeskKitAccentBrush") is ISolidColorBrush brush && brush.Color == accent,
                    $"{look} 沒有套用");

                Click(desk.Window, ButtonWith(page, BrowseText));
                var store = await DialogAsync<PluginStoreDialog>(desk.Window);
                Dispatcher.UIThread.RunJobs();
                store.UpdateLayout();
                HeadlessApp.SaveLook(store, $"store-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(store, look);
                store.Close();
                await ClosedAsync(desk);
            }
        }
    });

    [Fact]
    public Task Page_HasNoAvailableList_ButABrowseButton() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync();
        _releases.Publish(6, Named("alpha", "Alpha"));
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);

        Assert.Equal(["示範插件"], PluginNames(page));
        Assert.DoesNotContain("可以安裝", Texts(page));
        var tops = new[] { BrowseText, InstallText, "檢查更新" }.Select(text => Area(ButtonWith(page, text), page).Top).ToList();
        Assert.Equal(tops.Order(), tops);
        Assert.Contains("flat", ButtonWith(page, BrowseText).Classes);
        ExpectWholeFocusRing(desk.Window, ButtonWith(page, BrowseText));
    });

    [Fact]
    public Task EmptyPage_OffersToBrowse() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        _releases.Publish(5, Demo(5, "0.2.0", PluginFile("0.2.0")), Named("alpha", "Alpha"));
        var window = desk.Window;
        var page = ShowPage(window);
        await CheckedAsync(desk);
        Assert.Contains("還沒有插件", Texts(page));
        Assert.Contains("primary", ButtonWith(page, BrowseText).Classes);
        Assert.Equal(Area(ButtonWith(page, BrowseText), page).Left, Area(TextOf(page, "還沒有插件"), page).Left, 1);

        // 只用鍵盤
        TabTo(window, ButtonWith(page, BrowseText));
        Press(window, PhysicalKey.Enter);
        var store = await DialogAsync<PluginStoreDialog>(window);
        TabTo(store, StoreRow(store, "示範插件"));
        Press(store, PhysicalKey.Space);
        store.UpdateLayout();
        TabTo(store, ButtonWith(store, "安裝"));
        Press(store, PhysicalKey.Enter);
        await StoreUntil(store, () => LabelOf(store, "示範插件") == "重新啟動後裝好", "按了安裝沒有排進去");
        store.Close();
        await ClosedAsync(desk);

        Assert.Equal(["示範插件"], PluginNames(page));
        Assert.Equal(Ready, StatusOf(page, "示範插件"));
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Contains("重新啟動後才會裝好：示範插件 0.2.0", Texts(PendingBar(page)));
    });

    [Fact]
    public Task Store_KeepsUnsavedChanges() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        _releases.Publish(5, Packaged(5, "other", "Other", "0.3.0", PluginFile("0.3.0", id: "other", name: "Other")));
        var page = ShowPage(desk.Window);
        Type(desk.Window, Input<TextBox>(page, "帳號（必填）"), "tester");
        var store = await OpenStoreAsync(desk);

        Click(store, ButtonWith(store, "安裝"));
        await StoreUntil(store, () => LabelOf(store, "Other") == "重新啟動後裝好", "按了安裝沒有排進去");
        store.Close();
        await ClosedAsync(desk);

        Assert.Equal(["示範插件", "Other"], PluginNames(page));
        Assert.True(PluginButton(page, "示範插件").IsChecked);
        Assert.Equal("tester", Input<TextBox>(page, "帳號（必填）").Text);
        Assert.False(Prompt(page).IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Store_Restart_ClosesFirst_ThenAsksAboutUnsavedChanges(bool hasChanges) => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(WithDemo());
        var page = ShowPage(desk.Window);
        var restarts = 0;
        desk.Services.RestartRequested += () => restarts++;

        // 打開「插件」畫面時在背景抓了一次。不等它的話，後面的檢查會沿用這一次的結果，裡面還沒有新發布的
        await Eventually.Done(desk.Services.Updates.LastCheck);
        await InstallAsync(desk, page, "0.2.0");
        if (hasChanges) Type(desk.Window, Input<TextBox>(page, "帳號（必填）"), "tester");
        _releases.Publish(5, Named("alpha", "Alpha"));
        var store = await OpenStoreAsync(desk);

        Click(store, ButtonWith(StoreBar(store), "重新啟動"));
        await ClosedAsync(desk);

        Assert.Equal(hasChanges ? 0 : 1, restarts);
        Assert.Equal(hasChanges, Prompt(page).IsEffectivelyVisible);
    });

    // 小視窗開著時主視窗不能操作，不關掉的話會擋住使用者要看的東西
    [Theory]
    [InlineData("Esc", nameof(MainViewModel.ShowsPlugins))]
    [InlineData("更新主程式", nameof(MainViewModel.ShowsSettings))]
    [InlineData("點一則通知", nameof(MainViewModel.ShowsNotifications))]
    [InlineData("點合併的通知", nameof(MainViewModel.ShowsNotifications))]
    [InlineData("點需要重新登入", nameof(MainViewModel.ShowsPlugins))]
    public Task Store_Closes(string how, string shows) => HeadlessApp.RunAsync(async () =>
    {
        _host = new FakeHostInstaller();
        await using var desk = await OpenAsync(DemoAndMail());
        var newer = Named("alpha", "Alpha");
        newer["minimumHostVersion"] = "9.0.0";
        _releases.Publish(5, newer);
        var main = desk.Window.ViewModel;
        var store = await OpenStoreAsync(desk);

        switch (how)
        {
            // 按下去視窗就關了，放開那一下不會送到已經關掉的視窗
            case "Esc": store.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); break;
            case "更新主程式": Click(store, ButtonWith(store, "更新主程式")); break;
            case "點一則通知": main.ShowItem("demo", "1"); break;
            case "點合併的通知": main.ShowListOnRequest(); break;
            case "點需要重新登入": main.ShowConnection("mail"); break;
            default: throw new ArgumentOutOfRangeException(nameof(how));
        }

        await ClosedAsync(desk);
        Assert.Equal(true, typeof(MainViewModel).GetProperty(shows)!.GetValue(main));
        if (how == "點需要重新登入") Assert.Contains("信箱", Headings(desk.Window));
        if (how == "更新主程式")
        {
            var version = Assert.Single(desk.Window.GetVisualDescendants().OfType<Control>(), c => c.Name == "VersionSection");
            await HeadlessApp.Until(() => IsInView(version), "「版本」區塊沒有捲進畫面");
        }
    });

    [Fact]
    public Task Store_ClosedWhileDownloading_KeepsGoing() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        _releases.Publish(5, Demo(5, "0.2.0", PluginFile("0.2.0")));
        var store = await OpenStoreAsync(desk);
        _releases.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(store, ButtonWith(store, "安裝"));
        await StoreUntil(store, () => StatusOf(store)?.StartsWith("下載中…", StringComparison.Ordinal) == true, "沒有顯示下載中");
        store.Close();
        await ClosedAsync(desk);

        var page = desk.Window.GetVisualDescendants().OfType<PluginsView>().Single();
        Click(desk.Window, ButtonWith(page, BrowseText));
        store = await DialogAsync<PluginStoreDialog>(desk.Window);
        store.UpdateLayout();
        Assert.StartsWith("下載中…", StatusOf(store), StringComparison.Ordinal);

        _releases.Hold.SetResult();
        _releases.Hold = null;
        await StoreUntil(store, () => StatusOf(store) == Ready, "關掉再打開之後沒有裝好");
    });

    [Fact]
    public Task Store_KeepsTheFocus() => HeadlessApp.RunAsync(async () =>
    {
        await using var desk = await OpenAsync(new PluginFolder());
        _releases.Publish(5, Demo(5, "0.2.0", PluginFile("0.2.0")));
        var window = desk.Window;
        var page = ShowPage(window);
        await CheckedAsync(desk);
        TabTo(window, ButtonWith(page, BrowseText));
        Press(window, PhysicalKey.Enter);
        var store = await DialogAsync<PluginStoreDialog>(window);
        await StoreUntil(store, () => Focused(store) == StoreRow(store, "示範插件"), "打開時焦點不在選到的那一列");

        Press(store, PhysicalKey.Tab);
        Assert.Equal(ButtonWith(store, "安裝"), Focused(store));
        Press(store, PhysicalKey.Enter);
        await StoreUntil(store, () => StatusOf(store) == Ready && Focused(store) == StoreRow(store, "示範插件"), "裝好之後焦點不見了");
        Press(store, PhysicalKey.Tab);
        Assert.Equal(ButtonWith(StoreBar(store), "重新啟動"), Focused(store));

        store.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await ClosedAsync(desk);
        page.UpdateLayout();
        await HeadlessApp.Until(() => Focused(window) == ButtonWith(page, BrowseText), "關掉之後焦點不在「查看可安裝插件」");
        Assert.Contains(":focus-visible", ButtonWith(page, BrowseText).Classes);
    });

    // 「再試一次」按下去就不見，插件列出來之後焦點要有地方去
    [Fact]
    public Task Store_KeepsTheFocus_AfterRetrying() => HeadlessApp.RunAsync(async () =>
    {
        _releases.Fail(PluginReleases.IndexAddress(FakeReleases.Source), HttpStatusCode.ServiceUnavailable);
        await using var desk = await OpenAsync();
        var store = await OpenStoreAsync(desk);
        await StoreUntil(store, () => HasButton(store, "再試一次") && Focused(store) == ButtonWith(store, "再試一次"), "抓不到時焦點不在「再試一次」");

        Press(store, PhysicalKey.Enter);
        await StoreUntil(store, () => HasButton(store, "再試一次") && Focused(store) == ButtonWith(store, "再試一次"), "又失敗之後焦點不見了");
        _releases.Publish(6, Named("alpha", "Alpha"));
        Press(store, PhysicalKey.Enter);

        await StoreUntil(store, () => StoreNames(store).Count == 1 && Focused(store) == StoreRow(store, "Alpha"), "列出插件之後焦點不見了");
    });

    // 按「查看可安裝插件」，等到插件索引抓好、小視窗的內容換好
    private async Task<PluginStoreDialog> OpenStoreAsync(Desk desk)
    {
        var page = ShowPage(desk.Window);
        await CheckedAsync(desk);
        Click(desk.Window, ButtonWith(page, BrowseText));
        var store = await DialogAsync<PluginStoreDialog>(desk.Window);
        Dispatcher.UIThread.RunJobs();
        store.UpdateLayout();
        return store;
    }

    private static async Task ClosedAsync(Desk desk)
    {
        await HeadlessApp.Until(() => desk.Window.OwnedWindows.Count == 0, "小視窗沒有關起來");
        desk.Window.UpdateLayout();
    }

    private static async Task PublishedAsync(Desk desk, PluginStoreDialog store)
    {
        await desk.Services.Updates.CheckAsync(byUser: false);
        Dispatcher.UIThread.RunJobs();
        store.UpdateLayout();
    }

    private static Task StoreUntil(PluginStoreDialog store, Func<bool> isDone, string because) => HeadlessApp.Until(
        () =>
        {
            store.UpdateLayout();
            return isDone();
        },
        because);

    private static List<RadioButton> StoreRows(PluginStoreDialog store) =>
        [.. store.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible)];

    private static List<string> StoreNames(PluginStoreDialog store) => [.. StoreRows(store).Select(r => Texts(r)[0])];

    private static RadioButton StoreRow(PluginStoreDialog store, string name) => Assert.Single(StoreRows(store), r => Texts(r)[0] == name);

    // 左邊名稱下面的小字，沒有的話是 null
    private static string? LabelOf(PluginStoreDialog store, string name) => Texts(StoreRow(store, name)).ElementAtOrDefault(1);

    // 右邊的字，由上到下，不含左邊的清單和下面那一條
    private static List<string> StoreTexts(PluginStoreDialog store) => Texts(store.FindControl<Control>("Detail")!);

    // 說明下面的字
    private static string? StatusOf(PluginStoreDialog store) =>
        store.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Name == "Status" && t.IsEffectivelyVisible)?.Text;

    private static TextBlock TextOf(Visual root, string text) =>
        Assert.Single(root.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == text);

    private static Control StoreBar(PluginStoreDialog store) => store.FindControl<Control>("PendingInstalls")!;

    private static JsonObject WithPreview(JsonObject plugin, (string Title, string Body)[] samples, string[] setup)
    {
        plugin["samples"] = new JsonArray([.. samples.Select(s => new JsonObject { ["title"] = s.Title, ["body"] = s.Body })]);
        plugin["setup"] = new JsonArray([.. setup.Select(s => JsonValue.Create(s))]);
        return plugin;
    }

    // 每一段都寫到主程式收的最長
    private static JsonObject Longest(string id)
    {
        var plugin = Named(id, id + new string('名', 50 - id.Length));
        plugin["description"] = new string('說', 300);
        return WithPreview(
            plugin,
            [.. Enumerable.Repeat((new string('題', PluginPreview.MaxTitleLength), new string('文', PluginPreview.MaxBodyLength)), PluginPreview.MaxSamples)],
            [.. Enumerable.Repeat(new string('備', PluginPreview.MaxSetupLength), PluginPreview.MaxSetup)]);
    }

    // 五個官方插件大概的樣子，給人看圖用
    private JsonObject[] Realistic(long serial)
    {
        var gitHub = WithPreview(
            Named("github", "GitHub"),
            [("alice 請你 review web#128", "登入逾時後回到原本的頁面"), ("bob 在 web#131 提到你", "匯出報表 @carol 檔名加上日期可以嗎？"), ("web 的 Actions 失敗", "CI（分支 main）")],
            ["classic token，權限勾 notifications", "要看私人 repo 的內容，再勾 repo", "在 GitHub 的 Settings → Notifications 選「On GitHub」"]);
        gitHub["description"] = "有人請你 review、提到你、在你參與的 issue 或 PR 留言，或 Actions 失敗時跳通知。";
        gitHub["icon"] = "M6 3a2 2 0 1 0 0 4a2 2 0 1 0 0-4zM6 7v10M6 17a2 2 0 1 0 0 4a2 2 0 1 0 0-4zM18 3a2 2 0 1 0 0 4a2 2 0 1 0 0-4zM18 7v2a4 4 0 0 1-4 4H6";
        gitHub["accentColor"] = "#8250DF";
        var jira = Named("jira", "Jira");
        jira["icon"] = "M4 4h16v16H4zM8 12l3 3 5-6";
        jira["accentColor"] = "#0052CC";
        return [gitHub, jira, Named("mattermost", "Mattermost"), Demo(serial, "0.2.0", PluginFile("0.2.0"))];
    }
}
