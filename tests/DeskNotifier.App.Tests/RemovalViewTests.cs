using Avalonia.Controls;
using Avalonia.VisualTree;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.UI;
using DeskNotifier.App.Removal;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.App.Tests;

// 移除視窗，照 docs/superpowers/specs/2027-01-02-uninstall-design.md
public sealed class RemovalViewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly List<bool> _runs = [];
    private RemovalResult _result = new(true, [], []);
    private TaskCompletionSource? _hold;

    private AppFolders Folders => new(_root.FullName, Path.Combine(_root.FullName, "plugins"));

    private string StepsFile => Path.Combine(_root.FullName, "手動移除的步驟.txt");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public Task KeepData_IsChosenFirst_AndShowsTheStepsAfterwards() => HeadlessApp.RunAsync(async () =>
    {
        var window = Open();
        Assert.Equal("移除 Desk Notifier", window.Title);
        Assert.Equal([true, false], Options(window).Select(o => o.IsChecked == true));
        Assert.Equal(
            ["移除", "取消", "移除並保留設定", "設定、帳號、密碼和通知都留著，重新安裝後可以直接用。", "完整移除", "設定、帳號、密碼、通知和插件全部刪除，刪除後救不回來。"],
            Texts(window));

        Click(window, ButtonWith(window, "移除"));
        await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "沒有說移除好了");

        Assert.Equal([true], _runs);
        Assert.Contains("設定和密碼還留在這台電腦。之後想全部刪掉，照下面的步驟做。", Texts(window));
        var steps = ManualSteps.For(Folders, "Toasts");
        Assert.Equal(steps.Select(s => s.Command), window.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text));
        Assert.Equal(ManualSteps.ToText(steps), File.ReadAllText(StepsFile));
        Assert.Contains(StepsFile, string.Concat(Texts(window)), StringComparison.Ordinal);

        Click(window, ButtonWith(window, "關閉"));
        Assert.False(window.IsVisible);
    });

    [Fact]
    public Task RemoveAll_AsksAgain_WithTheConnections() => HeadlessApp.RunAsync(async () =>
    {
        var window = Open(connections: ["GitLab", "公司信箱"], otherCopy: @"D:\Tools\DeskNotifier");
        Click(window, Options(window)[1]);
        Click(window, ButtonWith(window, "移除"));
        var question = await QuestionAsync(window);

        Assert.Equal(
            ["要全部刪除嗎？", "下面 2 組連線的設定、密碼和收到的通知都會刪除，刪除後救不回來。\n\n另一份 Desk Notifier 也會失去這些設定：D:\\Tools\\DeskNotifier", "GitLab", "公司信箱"],
            Texts(question).Where(t => t is not "全部刪除" and not "取消" and not "•"));
        Click(question, ButtonWith(question, "取消"));
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 0, "沒有關掉");
        Assert.Empty(_runs);
        Assert.True(HasButton(window, "移除"));

        Click(window, ButtonWith(window, "移除"));
        question = await QuestionAsync(window);
        Click(question, ButtonWith(question, "全部刪除"));
        await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "沒有說移除好了");
        Assert.Equal([false], _runs);
        Assert.Empty(window.GetVisualDescendants().OfType<TextBox>());
        Assert.False(File.Exists(StepsFile));
    });

    [Fact]
    public Task Removing_CannotBeClosed() => HeadlessApp.RunAsync(async () =>
    {
        _hold = new TaskCompletionSource();
        var window = Open();
        Click(window, ButtonWith(window, "移除"));
        Assert.Contains("正在移除…", Texts(window));
        Assert.False(HasButton(window, "取消"));

        window.Close();
        Assert.True(window.IsVisible);

        _hold.SetResult();
        await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "沒有說移除好了");
        window.Close();
        Assert.False(window.IsVisible);
    });

    [Fact]
    public Task CannotClose_SaysSo_AndCanTryAgain() => HeadlessApp.RunAsync(async () =>
    {
        _result = new(false, [], []);
        var window = Open();
        Click(window, ButtonWith(window, "移除"));
        await HeadlessApp.Until(() => Texts(window).Contains($"Desk Notifier 關不掉，什麼都沒有刪除。請{SystemText.Current.QuitFromTray}，再試一次。"), "沒有說關不掉");

        _result = new(true, [], []);
        Click(window, ButtonWith(window, "移除"));
        await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "再試一次沒有移除");
    });

    [Fact]
    public Task Failures_AreListed_AndCanBeTriedAgain() => HeadlessApp.RunAsync(async () =>
    {
        _result = new(true, [new("設定和通知", @"C:\data"), new("密碼", "Windows 認證管理員")], [@"D:\Tools\DeskNotifier", @"D:\data"]);
        var window = Open();
        Click(window, Options(window)[1]);
        Click(window, ButtonWith(window, "移除"));
        var question = await QuestionAsync(window);
        Assert.Contains("設定、密碼和收到的通知都會刪除，刪除後救不回來。", Texts(question));
        Click(question, ButtonWith(question, "全部刪除"));
        await HeadlessApp.Until(() => Texts(window).Contains("有東西沒有刪掉"), "沒有說刪不掉");

        Assert.Contains(@"設定和通知：C:\data", Texts(window));
        Assert.Contains("密碼：Windows 認證管理員", Texts(window));
        Assert.Contains("資料夾裡有你自己的檔案，所以留著：D:\\Tools\\DeskNotifier、D:\\data", Texts(window));
        HeadlessApp.SaveLook(window, "removal-failed.png");

        _result = new(true, [], []);
        Click(window, ButtonWith(window, "再試一次"));
        await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "再試一次沒有移除");
        Assert.Equal([false, false], _runs);
    });

    // 做完之後視窗會變高。螢幕小的時候，下面的「關閉」不能跑到螢幕外面
    [Fact]
    public Task Done_StaysOnTheScreen() => HeadlessApp.RunAsync(async () =>
    {
        var window = Open();
        var screen = window.Screens.ScreenFromWindow(window)!.WorkingArea;
        window.Position = new(100, screen.Bottom - (int)window.Bounds.Height - 10);

        Click(window, ButtonWith(window, "移除"));
        await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "沒有說移除好了");

        await HeadlessApp.Until(() => window.Position.Y + window.Bounds.Height <= screen.Bottom, $"視窗超出螢幕：{window.Position.Y} + {window.Bounds.Height} > {screen.Bottom}");
        Assert.True(window.Position.Y >= screen.Y);
    });

    [Fact]
    public Task EveryLook_IsWhole() => HeadlessApp.RunAsync(async () =>
    {
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            foreach (var mode in new[] { ColorMode.Light, ColorMode.Dark })
            {
                var look = new Appearance(style, mode, AccentColor.Blue);
                var window = Open(look: look);
                HeadlessApp.SaveLook(window, $"removal-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(window, look);
                Click(window, ButtonWith(window, "移除"));
                await HeadlessApp.Until(() => Texts(window).Contains("已移除 Desk Notifier"), "沒有說移除好了");
                window.UpdateLayout();
                HeadlessApp.SaveLook(window, $"removal-done-{style}-{mode}.png".ToLowerInvariant());
                ExpectTextIsWhole(window, look);
                window.Close();
            }
        }
    });

    // 名稱：使用者改過的，沒有的話是插件的名稱。壞掉的設定檔也要能移除，而且不能動到它
    [Fact]
    public void Info_ReadsNamesAndLook_WithoutChangingTheFiles()
    {
        new JsonStore<AppSettings>(Path.Combine(_root.FullName, "settings.json"), AppSettings.Default).Update(s => s with
        {
            Appearance = new(LookStyle.Compact, ColorMode.Dark, AccentColor.Purple),
            Connections = [new("a", "mail", true, new Dictionary<string, string>()) { DisplayName = "公司信箱" }, new("b", "gitlab", true, new Dictionary<string, string>()), new("c", "gone", true, new Dictionary<string, string>())],
        });
        new JsonStore<InstalledPlugins>(Path.Combine(_root.FullName, "plugins.json"), InstalledPlugins.Empty).Update(_ => new([new("gitlab") { Current = new("x", "GitLab", "GitLab", new Version(1, 0)) }]));

        var info = RemovalInfo.Read(Folders);
        Assert.Equal(["公司信箱", "GitLab", "gone"], info.Connections);
        Assert.Equal(new Appearance(LookStyle.Compact, ColorMode.Dark, AccentColor.Purple), info.Appearance);

        File.WriteAllText(Path.Combine(_root.FullName, "settings.json"), "{");
        info = RemovalInfo.Read(Folders);
        Assert.Empty(info.Connections);
        Assert.Equal(Appearance.Default, info.Appearance);
        Assert.Equal(["plugins.json", "settings.json"], Directory.GetFiles(_root.FullName).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Empty(RemovalInfo.Read(new AppFolders(Path.Combine(_root.FullName, "沒有"), "")).Connections);
    }

    private static List<RadioButton> Options(Window window) => [.. window.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible)];

    private static async Task<ConfirmDialog> QuestionAsync(Window window)
    {
        await HeadlessApp.Until(() => window.OwnedWindows.Count == 1, "沒有再問一次");
        var question = Assert.IsType<ConfirmDialog>(window.OwnedWindows[0]);
        question.UpdateLayout();
        return question;
    }

    private RemovalWindow Open(IReadOnlyList<string>? connections = null, string? otherCopy = null, Appearance? look = null)
    {
        var window = new RemovalWindow(new RemovalViewModel(RunAsync, connections ?? [], otherCopy, ManualSteps.For(Folders, "Toasts"), StepsFile), look ?? Appearance.Default);
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private async Task<RemovalResult> RunAsync(bool keepData)
    {
        _runs.Add(keepData);
        if (_hold is { } hold) await hold.Task;
        return _result;
    }
}
