using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.Tests;

// 「重新整理」
public sealed partial class NotificationsViewTests
{
    private static Button RefreshButton(MainWindow window) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RefreshButton");

    private static string? RefreshProblem(MainWindow window) =>
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RefreshProblem") is { IsEffectivelyVisible: true } button ? Texts(button).Single() : null;

    private static bool IsSpinning(MainWindow window) => RefreshButton(window).GetVisualDescendants().OfType<Views.Spinner>().Single().IsEffectivelyVisible;

    // 「信箱」和「聊天」都連上了，會處理「重新整理」
    private async Task<(Desk Desk, FakeRun Mail, FakeRun Chat)> OpenTwoConnectedAsync()
    {
        var (mail, chat) = (new FakePlugin { Info = Mail }, new FakePlugin { Info = Mail with { Id = "chat", Name = "聊天" } });
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        folder.Add("Chat", () => chat);
        var desk = Open(folder, seenWelcome: true);
        var runs = new List<FakeRun>();
        foreach (var (id, plugin) in new[] { ("mail", mail), ("chat", chat) })
        {
            await desk.Services.Plugins.SetEnabledAsync(id, true);
            var run = await plugin.NextRunAsync();
            _ = run.Context.RefreshRequests;
            run.Context.ReportConnected();
            run.Context.CatchUpFinished();
            runs.Add(run);
        }

        await HeadlessApp.Until(() => desk.Services.Plugins.Plugins.All(p => p.State.Condition == PluginCondition.Ok), "兩個插件沒有都連上");
        return (desk, runs[0], runs[1]);
    }

    private static async Task AskedAsync(FakeRun run)
    {
        await HeadlessApp.Until(() => run.Context.RefreshRequests.TryPeek(out _), "插件沒有收到「重新整理」");
        Assert.True(run.Context.RefreshRequests.TryRead(out _));
    }

    private NotificationItem NewMail(string id) =>
        new(id, $"寄件人 {id}", "新的信", _time.GetUtcNow(), new Uri($"https://mail.example.com/{id}"), new NotificationKind("封", "新信"), IsCatchUp: false);

    [Fact]
    public Task Refresh_ChecksEveryPlugin_AndShowsWhatIsNew() => HeadlessApp.RunAsync(async () =>
    {
        var (desk, mail, chat) = await OpenTwoConnectedAsync();
        await using var closing = desk;
        var window = desk.Window;

        Click(window, RefreshButton(window));
        await AskedAsync(mail);
        await AskedAsync(chat);
        Assert.True(IsSpinning(window));

        // 正在檢查時再按沒有作用，焦點也不會跑掉
        Click(window, RefreshButton(window));
        Assert.Same(RefreshButton(window), Focused(window));
        chat.Context.RefreshFinished();
        mail.Context.Publish(NewMail("1"));
        mail.Context.RefreshFinished();

        await HeadlessApp.Until(() => !IsSpinning(window) && Titles(window).SequenceEqual(["寄件人 1"]), "檢查完，新的信沒有出現");
        Assert.Null(ListOf(desk).RefreshText);
        Assert.Null(RefreshProblem(window));
        Assert.False(mail.Context.RefreshRequests.TryRead(out _));
    });

    [Fact]
    public Task Refresh_WithNothingNew_SaysSo_ForAWhile() => HeadlessApp.RunAsync(async () =>
    {
        var (desk, mail, chat) = await OpenTwoConnectedAsync();
        await using var closing = desk;
        var window = desk.Window;
        Click(window, NavRow(window, "信箱"));

        // 在一個插件只檢查那一個
        if (OperatingSystem.IsMacOS()) Press(window, PhysicalKey.R, RawInputModifiers.Meta);
        else Press(window, PhysicalKey.F5);
        await AskedAsync(mail);
        mail.Context.RefreshFinished();
        await HeadlessApp.Until(() => Texts(window).Contains("沒有新通知"), "沒有說沒有新的");
        Assert.False(chat.Context.RefreshRequests.TryRead(out _));

        // 換地方就不留著
        Click(window, NavRow(window, "聊天"));
        Assert.DoesNotContain("沒有新通知", Texts(window));
        Click(window, NavRow(window, "回收桶"));
        Assert.False(RefreshButton(window).IsEffectivelyVisible);

        // 剛檢查過，不會再問插件
        Click(window, NavRow(window, "信箱"));
        Click(window, RefreshButton(window));
        await HeadlessApp.Until(() => Texts(window).Contains("沒有新通知"), "剛檢查過，沒有馬上說沒有新的");
        Assert.False(mail.Context.RefreshRequests.TryRead(out _));
        _time.Advance(TimeSpan.FromSeconds(4));
        await HeadlessApp.Until(() => !Texts(window).Contains("沒有新通知"), "過了 4 秒還在");
    });

    [Fact]
    public Task Refresh_ThatCannotCheck_SaysWhy_AndOpensTheSettings() => HeadlessApp.RunAsync(async () =>
    {
        var (desk, mail, chat) = await OpenTwoConnectedAsync();
        await using var closing = desk;
        var window = desk.Window;

        Click(window, RefreshButton(window));
        await AskedAsync(mail);
        await AskedAsync(chat);
        chat.Context.RefreshFinished();
        mail.Fail(new PluginSignInException("密碼過期"));
        await HeadlessApp.Until(() => RefreshProblem(window) == "信箱 沒有檢查：需要重新登入", "沒有說信箱為什麼沒有檢查");
        Assert.DoesNotContain("沒有新通知", Texts(window));

        Click(window, window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RefreshProblem"));
        Assert.True(window.ViewModel.ShowsPlugins);
        Assert.Equal("信箱", window.ViewModel.Plugins.Selected?.Name);

        // 停用之後不用再講，全部一起檢查時也不提
        await desk.Services.Plugins.SetEnabledAsync("mail", false);
        window.ViewModel.ShowList();
        await HeadlessApp.Until(() => RefreshProblem(window) is null, "停用之後還在講");
        _time.Advance(TimeSpan.FromSeconds(5));
        Click(window, RefreshButton(window));
        await AskedAsync(chat);
        chat.Context.RefreshFinished();
        await HeadlessApp.Until(() => Texts(window).Contains("沒有新通知"), "沒有說沒有新的");
        Assert.Null(RefreshProblem(window));

        // 只看這一個插件時要講
        Click(window, NavRow(window, "信箱"));
        Click(window, RefreshButton(window));
        await HeadlessApp.Until(() => RefreshProblem(window) == "信箱 沒有檢查：已停用", "沒有說信箱停用了");
    });

    [Fact]
    public Task Refresh_FromTheNavMenu_ShowsThatPlace() => HeadlessApp.RunAsync(async () =>
    {
        var (desk, mail, chat) = await OpenTwoConnectedAsync();
        await using var closing = desk;
        var window = desk.Window;
        window.ViewModel.NewGroup([NavItem(window, "聊天"), NavItem(window, "信箱")]);
        window.UpdateLayout();
        Click(window, NavRow(window, "設定"));

        ChooseNav(window, "新群組", "重新整理");
        Assert.True(window.ViewModel.ShowsNotifications);
        Assert.Equal("新群組", ListOf(desk).Heading);
        await AskedAsync(mail);
        await AskedAsync(chat);
        mail.Context.RefreshFinished();
        chat.Context.RefreshFinished();
        await HeadlessApp.Until(() => Texts(window).Contains("沒有新通知"), "沒有說沒有新的");
    });
}
