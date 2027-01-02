using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using System.Xml.Linq;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Updates;
using DeskNotifier.App.Removal;
using DeskNotifier.App.Updates;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Tests;
using DeskNotifier.Core.Updates;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32;
using PluginFolder = DeskNotifier.Core.Tests.PluginFolder;

namespace DeskNotifier.App.Tests;

public sealed class AppServicesTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly PluginInfo Demo = new(
        "demo", "示範插件", "測試用", new Version(0, 1, 0), new Version(0, 1, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-app-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeToastService _toasts = new();
    private readonly FakeStartup _startup = new();
    private readonly FakeWakeMonitor _wake = new();
    private readonly InProcessPluginLauncher _launcher = new();
    private readonly ConcurrentQueue<Uri> _opened = new();
    private readonly List<AppServices> _services = [];

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private string Data => Path.Combine(_root.FullName, "data");

    private string NotificationsFile => Path.Combine(Data, "notifications.dat");

    // 讀的時候 FileLog 可能正在寫，所以要允許別人同時寫
    private string LogText => !Directory.Exists(Path.Combine(Data, "logs")) ? "" : string.Join('\n', Directory.GetFiles(Path.Combine(Data, "logs"), "*.log").Select(file =>
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }));

    public async ValueTask DisposeAsync()
    {
        foreach (var services in _services) await services.DisposeAsync().AsTask().WaitAsync(Patience);
        FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));
    }

    [Fact]
    public async Task WholeFlow_FromPluginToToastToReadingToBrowser()
    {
        var services = Create();
        var read = new System.Collections.Concurrent.ConcurrentQueue<string>();
        services.Notifications.ReadRequested += (connectionId, itemId) => read.Enqueue($"{connectionId} {itemId}");
        services.Start();

        await EnableDemoAsync(services, "burst");
        await Eventually.Until(() => services.Notifications.UnreadCount == 5, "示範插件的 5 則沒有進清單");
        Assert.Contains("show item|demo|demo-1", _toasts.Calls);

        _toasts.Click("item|demo|demo-1");

        await Eventually.Until(() => !read.IsEmpty, "點了通知沒有要打開閱讀畫面");
        Assert.Equal(["demo demo-1"], read);
        Assert.Equal(4, services.Notifications.UnreadCount);
        Assert.Empty(_opened);

        // 閱讀畫面的「打開網頁」
        services.Notifications.Open("demo", "demo-1");
        await Eventually.Until(() => !_opened.IsEmpty, "打開網頁沒有打開瀏覽器");
        Assert.Equal([new Uri("https://demo.example.com/messages/1")], _opened);
    }

    [Fact]
    public async Task MutedConnection_StaysInTheList_WithoutToasts()
    {
        var services = Create();
        services.Start();
        await services.Plugins.SetToastsMutedAsync("demo", true);
        Assert.Equal(["demo"], services.Notifications.MutedConnections);

        await EnableDemoAsync(services, "burst");
        await Eventually.Until(() => services.Notifications.UnreadCount == 5, "示範插件的 5 則沒有進清單");
        Assert.DoesNotContain(_toasts.Calls, call => call.StartsWith("show ", StringComparison.Ordinal));

        await services.Plugins.SetToastsMutedAsync("demo", false);
        Assert.Empty(services.Notifications.MutedConnections);
    }

    [Fact]
    public async Task Snoozed_IsRemindedAfterStart()
    {
        var services = Create();
        services.Start();
        await EnableDemoAsync(services, "burst");
        await Eventually.Until(() => services.Notifications.UnreadCount == 5, "示範插件的 5 則沒有進清單");
        var first = services.Notifications.Inbox.Single(i => i.Item.Id == "demo-1");

        services.Notifications.Snooze([first], _time.GetUtcNow() + TimeSpan.FromHours(1));
        Assert.Equal(4, services.Notifications.UnreadCount);
        _time.Advance(TimeSpan.FromHours(1));

        await Eventually.Until(() => services.Notifications.UnreadCount == 5, "稍後提醒到時間沒有回到收件夾");
        Assert.Equal(2, _toasts.Calls.Count(c => c == "show item|demo|demo-1"));
    }

    // 使用者只啟用一次，之後每次打開程式都要自己連上
    [Fact]
    public async Task Start_ConnectsThePluginsThatWereEnabled()
    {
        var secrets = new MemorySecretStore();
        var first = Create(secrets);
        first.Start();
        await EnableDemoAsync(first, "normal");
        await first.DisposeAsync();

        var second = Create(secrets);
        second.Start();

        await Eventually.Until(() => PluginStateOfDemo(second) == PluginCondition.Ok, "重新打開之後，已啟用的插件沒有自己連上");
    }

    // 電腦睡眠時時間照走，計時器沒有。醒來要馬上看有沒有到時間的，不等計時器
    [Fact]
    public async Task ComingBack_ShowsTheRemindersThatWereDue()
    {
        var services = Create();
        services.Start();
        services.Notifications.Publish("demo", Demo.Name, Mail("1", "第一則"));
        services.Notifications.Snooze([services.Notifications.Inbox.Single()], _time.GetUtcNow() + TimeSpan.FromHours(1));
        _time.AdjustTime(_time.GetUtcNow() + TimeSpan.FromHours(2));
        Assert.Empty(services.Notifications.Inbox);

        _wake.ComeBack();

        await Eventually.Until(() => services.Notifications.Inbox.Count == 1, "醒來之後，睡眠時到時間的提醒沒有回到收件夾");
    }

    [Fact]
    public async Task ComingBack_ReconnectsAllPlugins()
    {
        var services = Create();
        services.Start();
        await EnableDemoAsync(services, "catch-up");
        await Eventually.Until(() => services.Notifications.UnreadCount == 7 && CatchUpToasts() == 1, "第一次連上沒有補上漏掉的");
        Assert.Equal(PluginCondition.Ok, PluginStateOfDemo(services));

        _wake.ComeBack();

        // 示範插件每次連上都會補 7 則，所以多了 7 則就是重新連線過，而且補漏的通知又跳了一次
        await Eventually.Until(() => services.Notifications.UnreadCount == 14 && CatchUpToasts() == 2, "醒來之後沒有重新連線並補上漏掉的");
    }

    [Fact]
    public void AnotherDataFolder_HasItsOwnInstanceName()
    {
        var normal = AppFolders.FromArguments([]);
        var trial = Path.Combine(_root.FullName, "trial");
        var other = AppFolders.FromArguments(["--data-folder", trial]);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskNotifier"), normal.Data);
        Assert.Equal(Path.Combine(normal.Data, "plugins"), normal.Plugins);
        Assert.Equal("DeskNotifier", normal.InstanceName);

        Assert.Equal(trial, other.Data);
        Assert.Equal(Path.Combine(trial, "plugins"), other.Plugins);
        Assert.Matches("^DeskNotifier-[0-9a-f]{8}$", other.InstanceName);
        Assert.NotEqual(other.InstanceName, AppFolders.FromArguments(["--data-folder", trial + "2"]).InstanceName);

        // 參數可以換位置，只換插件的資料夾還是同一份資料，要用同一個名稱，才不會兩個一起改同一份設定
        var plugins = Path.Combine(_root.FullName, "plugins");
        var swapped = AppFolders.FromArguments(["--plugin-folder", plugins, "--data-folder", trial]);
        Assert.Equal(new AppFolders(trial, plugins), swapped);
        Assert.Equal(other.InstanceName, swapped.InstanceName);
        Assert.Equal("DeskNotifier", AppFolders.FromArguments(["--plugin-folder", plugins]).InstanceName);

        // 同一個資料夾換成大寫，在 Windows 和 macOS 上還是同一份資料
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), other.InstanceName == AppFolders.FromArguments(["--data-folder", trial.ToUpperInvariant() + Path.DirectorySeparatorChar]).InstanceName);
        Assert.Equal("DeskNotifier", AppFolders.FromArguments(["--data-folder", normal.Data]).InstanceName);
    }

    [Fact]
    public void AnotherDataFolder_IsAlsoUsedWhenStartingWithWindows()
    {
        var trial = Path.Combine(_root.FullName, "有 空白");
        var plugins = Path.Combine(_root.FullName, "plugins");

        Assert.Equal("--background", AppFolders.FromArguments([]).StartupArguments);
        Assert.Equal($"--background --data-folder \"{trial}\"", AppFolders.FromArguments(["--data-folder", trial]).StartupArguments);
        Assert.Equal(
            $"--background --data-folder \"{trial}\" --plugin-folder \"{plugins}\"",
            AppFolders.FromArguments(["--data-folder", trial, "--plugin-folder", plugins]).StartupArguments);
    }

    [Fact]
    public void PluginReleases_CanBeSwapped_ButOnlyForHttps()
    {
        Assert.Equal(PluginReleases.Default, AppFolders.FromArguments([]).PluginReleases);
        var test = AppFolders.FromArguments(["--plugin-releases", "https://github.com/someone/test-plugins/releases"]);
        Assert.Equal(new Uri("https://github.com/someone/test-plugins/releases"), test.PluginReleases);
        Assert.Equal($"--background --plugin-releases \"https://github.com/someone/test-plugins/releases\"", test.StartupArguments);

        foreach (var address in new[] { "http://github.com/someone/test-plugins/releases", "github.com/someone", "https://someone:secret@github.com/x" })
        {
            var error = Assert.Throws<ArgumentException>(() => AppFolders.FromArguments(["--plugin-releases", address]));
            Assert.Equal("啟動參數 --plugin-releases 後面要接 https 的網址。", error.Message);
        }

        Assert.Equal("啟動參數 --plugin-releases 後面要接 https 的網址。", Assert.Throws<ArgumentException>(() => AppFolders.FromArguments(["--plugin-releases"])).Message);
    }

    // 開機啟動時大家同時上網，晚一點再檢查插件更新
    [Fact]
    public async Task PluginUpdates_AreNotCheckedInTheFirstTwoMinutes()
    {
        var network = new FakeReleases();
        var services = Create(network: network);
        services.Start();

        _time.Advance(TimeSpan.FromSeconds(119));
        Assert.Empty(network.Requests);

        _time.Advance(TimeSpan.FromSeconds(1));
        await Eventually.Until(() => network.Requests.Count > 0, "啟動 2 分鐘後沒有檢查插件更新");
        Assert.Equal(PluginReleases.IndexAddress(PluginReleases.Default), network.Requests[0]);
        Assert.Equal($"DeskNotifier/{PluginManager.HostVersion.ToString(3)}", network.UserAgents[0]);
    }

    // 開發版、帶 --data-folder 的那一份不更新主程式，連紀錄檔都不建立
    [Fact]
    public void HostUpdates_AreOff_WithoutAnInstaller()
    {
        var services = Create();
        services.Start();

        Assert.Null(services.HostUpdates);
        Assert.False(File.Exists(Path.Combine(Data, HostUpdates.StateFileName)));
    }

    [Fact]
    public void HostUpdates_AreOn_WithAnInstaller()
    {
        var services = Create(host: new FakeHostInstaller());
        services.Start();

        Assert.NotNull(services.HostUpdates);
        Assert.True(File.Exists(Path.Combine(Data, HostUpdates.StateFileName)));
    }

    // 換了新版可能要配新版的插件，所以不等 2 分鐘
    [Fact]
    public async Task FirstStartOfANewVersion_ChecksPluginsAtOnce()
    {
        var network = new FakeReleases();
        var services = Create(network: network, host: new FakeHostInstaller());
        services.Start();

        await Eventually.Until(() => network.Requests.Count > 0, "新版第一次啟動沒有馬上抓插件索引");
        Assert.Equal(PluginReleases.IndexAddress(PluginReleases.Default), network.Requests[0]);
    }

    [Fact]
    public async Task HostUpdates_LookForANewVersion_TwoMinutesAfterStart()
    {
        var network = new FakeReleases();
        Create(network: network, host: new FakeHostInstaller()).Start();
        var index = HostReleases.IndexAddress(DeskNotifierReleases.Host, HostUpdatePolicy.ThisSystem);
        Assert.DoesNotContain(index, network.Requests);

        _time.Advance(TimeSpan.FromMinutes(2));

        await Eventually.Until(() => network.Requests.Contains(index), "啟動兩分鐘後沒有檢查主程式的新版");
    }

    // 不等的話，程式關好之後背景還在寫檔
    [Fact]
    public async Task Closing_WaitsForTheUpdateCheckInProgress()
    {
        var network = new FakeReleases { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), HoldIgnoresCancel = true };
        var services = Create(network: network);
        services.Start();
        var checking = services.Updates.CheckAsync(byUser: true);
        await Eventually.Until(() => network.Requests.Count > 0);

        var closing = services.DisposeAsync().AsTask();
        await Task.WhenAny(closing, Task.Delay(TimeSpan.FromMilliseconds(200), TestToken));
        Assert.False(closing.IsCompleted);

        network.Hold.SetResult();
        await closing.WaitAsync(Patience, TestToken);
        Assert.True(checking.IsCompleted);
    }

    [Fact]
    public async Task CameBack_ChecksTheHostIndex()
    {
        var network = new FakeReleases();
        var services = Create(network: network, host: new FakeHostInstaller());
        services.Start();

        _wake.ComeBack();

        await Eventually.Until(() => network.Requests.Contains(HostReleases.IndexAddress(DeskNotifierReleases.Host, HostUpdatePolicy.ThisSystem)), "電腦醒來後沒有抓主程式索引");
    }

    // 有主程式更新的話，第一次啟動就會抓一次插件索引，看不出是不是醒來抓的，所以這裡不給
    [Fact]
    public async Task CameBack_ChecksThePluginIndex()
    {
        var network = new FakeReleases();
        Create(network: network).Start();
        Assert.Empty(network.Requests);

        _wake.ComeBack();

        await Eventually.Until(() => network.Requests.Contains(PluginReleases.IndexAddress(PluginReleases.Default)), "電腦醒來後沒有抓插件索引");
    }

    [Theory]
    [InlineData("--data-folder")]
    [InlineData("--plugin-folder")]
    public void FolderArgument_WithoutAFolder_IsExplained(string argument)
    {
        var error = Assert.Throws<ArgumentException>(() => AppFolders.FromArguments([argument]));

        // 訊息直接顯示給使用者，不能帶著 .NET 加上的「(Parameter 'args')」
        Assert.Equal($"啟動參數 {argument} 後面要接資料夾。", error.Message);
    }

    [Fact]
    public void FolderArgument_ThatIsNotAPath_IsExplained()
    {
        var error = Assert.Throws<ArgumentException>(() => AppFolders.FromArguments(["--data-folder", "C:\\a\0b"]));

        Assert.Equal("啟動參數 --data-folder 的資料夾不正確：C:\\a\0b", error.Message);
    }

    [Theory]
    [InlineData("--background")]
    [InlineData("-Embedding")]
    public void SomeStarts_DoNotOpenTheWindow(string argument)
    {
        Assert.True(Program.OpensWindow([]));
        Assert.False(Program.OpensWindow([argument]));
        Assert.False(Program.OpensWindow(["--data-folder", _root.FullName, argument]));

        // 不能當成錯誤的參數
        Assert.Equal(AppFolders.FromArguments([]), AppFolders.FromArguments([argument]));
    }

    // 程式被強制結束後點舊的通知，Windows 只帶 -Embedding 啟動。資料夾不一樣的那一份留下的通知，會叫起平常那一份。
    // 平常那一份從來沒用過的話，這不是使用者要的，什麼都不能建立：設定、金鑰、開機啟動、常駐圖示
    [Fact]
    public void ClickBeforeTheFirstStart_IsIgnored()
    {
        var folders = new AppFolders(Data, PluginFolder.WithDemoPlugin);

        Assert.True(Program.IsClickBeforeFirstStart(["-Embedding"], folders));
        Assert.True(Program.IsClickBeforeFirstStart(["-embedding"], folders));
        Assert.False(Program.IsClickBeforeFirstStart([], folders));
        Assert.False(Program.IsClickBeforeFirstStart(["--background"], folders));
        Assert.False(Directory.Exists(Data));

        // 用過一次之後，點舊的通知就要打開
        Create().Start();
        Assert.False(Program.IsClickBeforeFirstStart(["-Embedding"], folders));
    }

    // 使用者按了「重新啟動」，就是要看到程式，所以不能照開機啟動那樣只常駐
    [Theory]
    [InlineData(new[] { "-Embedding" }, new string[0])]
    [InlineData(new[] { "--background" }, new string[0])]
    [InlineData(new[] { "--data-folder", "D:\\x" }, new[] { "--data-folder", "D:\\x" })]
    [InlineData(new[] { "--background", "--data-folder", "D:\\有 空白", "-embedding", "--plugin-folder", "D:\\p" }, new[] { "--data-folder", "D:\\有 空白", "--plugin-folder", "D:\\p" })]
    [InlineData(new[] { "--after", "1234", "--data-folder", "D:\\x" }, new[] { "--data-folder", "D:\\x" })]
    [InlineData(new[] { "--data-folder", "D:\\x", "--after" }, new[] { "--data-folder", "D:\\x" })]
    public void RestartArguments_OpenTheWindow_AndKeepTheFolders(string[] args, string[] expected)
    {
        var restart = Program.RestartArguments(args);

        Assert.Equal(expected, restart);
        Assert.True(Program.OpensWindow(restart));
        Assert.Equal(AppFolders.FromArguments(args), AppFolders.FromArguments(restart));
    }

    // 新的一份要等這一份結束才換插件，不然插件的 DLL 還鎖著。--after 只給下一份用，不能寫進開機啟動
    [Fact]
    public void Restart_TellsTheNewRunToWaitForThisOne()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        const string executable = @"C:\DeskNotifierTest\DeskNotifier.exe";

        var start = Program.RestartStart(executable, ["--background", "--after", "1", "--data-folder", "D:\\x"]);

        Assert.Equal(executable, start.FileName);
        Assert.False(start.UseShellExecute);
        Assert.Equal(["--data-folder", "D:\\x", "--after", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)], start.ArgumentList);
        Assert.Equal("--background --data-folder \"D:\\x\"", AppFolders.FromArguments([.. start.ArgumentList]).StartupArguments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreviousRun_IsWaitedFor_AtMost10Seconds(bool endsInTime)
    {
        var folders = new AppFolders(Data, PluginFolder.WithDemoPlugin);
        var waits = new List<(int Id, TimeSpan Longest)>();

        Program.WaitForPreviousRun(["--data-folder", Data, "--after", "1234"], folders, (id, longest) =>
        {
            waits.Add((id, longest));
            return endsInTime;
        });

        Assert.Equal([(1234, TimeSpan.FromSeconds(10))], waits);
        if (endsInTime) Assert.Equal("", LogText);
        else Assert.Contains("10 秒內沒有結束", LogText);
    }

    // 參數是使用者也打得出來的，不對的值就當作沒有，只會等，不會對別的程式做任何事
    // value 是 null 的話 --after 後面沒有值
    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData(" 12")]
    [InlineData("99999999999")]
    public void PreviousRunArgument_ThatIsNotAProcess_IsIgnored(string? value)
    {
        var folders = new AppFolders(Data, PluginFolder.WithDemoPlugin);
        var waited = false;

        Program.WaitForPreviousRun(value is null ? ["--after"] : ["--after", value], folders, (_, _) => waited = true);
        Program.WaitForPreviousRun([], folders, (_, _) => waited = true);
        Program.WaitForPreviousRun(["--after", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)], folders, (_, _) => waited = true);

        Assert.False(waited);
        Assert.Equal("", LogText);
    }

    [Fact]
    public void WaitForExit_ReturnsWhenTheProcessIsGone_OrAfterTheTimeout()
    {
        // 活大約一秒的子程序
        var sleep = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") : new ProcessStartInfo("sleep", "1");
        sleep.UseShellExecute = false;
        sleep.CreateNoWindow = true;
        using var child = Process.Start(sleep)!;
        Assert.True(Program.WaitForExit(child.Id, Patience));
        Assert.True(child.HasExited);

        // 結束了的程序找不到，不用等
        var watch = Stopwatch.StartNew();
        Assert.True(Program.WaitForExit(child.Id, Patience));
        Assert.True(watch.Elapsed < Patience);

        // 測試程式自己不會結束，等到時限就放棄
        watch.Restart();
        Assert.False(Program.WaitForExit(Environment.ProcessId, TimeSpan.FromMilliseconds(200)));
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(150));
    }

    // 這時候舊的已經關好了，丟例外只會讓 Windows 跳出程式當掉的視窗
    [Fact]
    public void RestartThatCannotStart_IsLogged()
    {
        var folders = new AppFolders(Data, PluginFolder.WithDemoPlugin);

        Program.StartAgain(Path.Combine(_root.FullName, "不存在.exe"), ["--background"], folders);
        Program.StartAgain(null, [], folders);

        Assert.Equal(2, LogText.Split("重新啟動失敗").Length - 1);
        Assert.Contains(nameof(System.ComponentModel.Win32Exception), LogText);
        Assert.Contains(nameof(InvalidOperationException), LogText);
    }

    // 使用者按了「安裝」之後，沒按「重新啟動」，而是從常駐圖示按「結束」再打開，新版一樣要裝好
    [Fact]
    public async Task Start_AppliesPendingInstalls_BeforeLoadingPlugins()
    {
        var folder = new PluginFolder();
        var first = Create(plugins: folder.Path);
        first.Start();
        QueueDemoPlugin(first);
        Assert.Empty(first.Plugins.Plugins);
        await first.DisposeAsync();

        var second = Create(plugins: folder.Path);
        second.Start();

        Assert.Equal("demo", Assert.Single(second.Plugins.Plugins).Info.Id);
        Assert.Empty(second.Plugins.Broken);
        Assert.Empty(second.Installer.Pending);
    }

    // 從檔案裝了新版，下次啟動就換成新版，舊版的資料夾刪掉
    [Fact]
    public async Task InstallThenRestart_LoadsTheNewVersion()
    {
        var folder = new PluginFolder();
        var old = InstalledDemo(folder, "0.1.0");
        WritePlugins(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0") });
        var first = Create(plugins: folder.Path);
        first.Start();
        Assert.Equal(old, Assert.Single(first.Plugins.Plugins).FolderName);

        QueueDemoPlugin(first, "0.2.0");
        var queued = Assert.Single(Subfolders(folder), name => name != old);
        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 2, 0), queued, false)], first.Installer.Pending);
        await first.DisposeAsync();

        var second = Create(plugins: folder.Path);
        second.Start();

        var next = Assert.Single(Subfolders(folder), name => name != old);
        var demo = Assert.Single(second.Plugins.Plugins);
        Assert.Equal(next, demo.FolderName);
        Assert.Null(demo.InstallProblem);
        Assert.Empty(second.Plugins.Broken);
        Assert.Empty(second.Installer.Pending);
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(next, "0.2.0") }, Assert.Single(ReadPlugins().Plugins));
        Assert.Equal([next], Subfolders(folder));
    }

    [Fact]
    public void Start_LoadsTheQueuedVersion_AndDeletesTheOldFolder()
    {
        var folder = new PluginFolder();
        var old = NewFolderName();
        folder.AddDemoPlugin(folder: old);
        var next = NewFolderName();
        folder.Add("DemoPlugin", () => new FakePlugin { Info = Demo with { Version = new Version(0, 2, 0) } }, next);
        WritePlugins(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0"), Pending = Copy(next, "0.2.0") });

        var services = Create(plugins: folder.Path);
        services.Start();

        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(new Version(0, 2, 0), demo.Info.Version);
        Assert.Null(demo.InstallProblem);
        Assert.Empty(services.Plugins.Broken);
        Assert.Equal([next], AllSubfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(next, "0.2.0") }, Assert.Single(ReadPlugins().Plugins));
    }

    // 新版壞了就繼續用舊版，而且只試一次。使用者要更新得再從檔案安裝一次
    [Fact]
    public async Task Start_FallsBackToTheOldVersion_WhenTheNewOneThrows()
    {
        var folder = new PluginFolder();
        var old = NewFolderName();
        folder.AddDemoPlugin(folder: old);
        WritePlugins(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0") });
        var secrets = new MemorySecretStore();
        var first = Create(secrets, plugins: folder.Path);
        first.Start();
        await EnableDemoAsync(first, "normal");
        await first.DisposeAsync();

        var tries = 0;
        var next = NewFolderName();
        folder.Add("DemoPlugin", () =>
        {
            Interlocked.Increment(ref tries);
            throw new InvalidOperationException("新版的建構式壞了");
        }, next);
        WritePlugins(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0"), Pending = Copy(next, "0.2.0") });

        var second = Create(secrets, plugins: folder.Path);
        second.Start();

        var demo = Assert.Single(second.Plugins.Plugins);
        Assert.Equal(new Version(0, 1, 0), demo.Info.Version);
        Assert.Equal("tester", demo.Values["account"]);
        Assert.True(demo.HasSecret("password", demo.Values));
        Assert.Matches("^示範插件 0\\.2\\.0 沒有裝上去：.*新版的建構式壞了.*。現在用的是 0\\.1\\.0，要更新請再從檔案安裝一次$", demo.InstallProblem);
        Assert.DoesNotContain(next, demo.InstallProblem);
        Assert.Empty(second.Plugins.Broken);
        Assert.Equal([old], Subfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0") }, Assert.Single(ReadPlugins().Plugins));
        await second.DisposeAsync();

        var third = Create(secrets, plugins: folder.Path);
        third.Start();

        Assert.Null(Assert.Single(third.Plugins.Plugins).InstallProblem);
        Assert.Equal(1, Volatile.Read(ref tries));
    }

    // 說明檔寫的是示範插件，DLL 裡卻是別的插件。使用者按「安裝」時看到的是示範插件，不能換成別的
    [Fact]
    public void Start_FallsBackToTheOldVersion_WhenTheIdsDiffer()
    {
        var folder = new PluginFolder();
        var old = NewFolderName();
        folder.AddDemoPlugin(folder: old);
        var next = NewFolderName();
        folder.Add("DemoPlugin", () => new FakePlugin { Info = Demo with { Id = "mail", Version = new Version(0, 2, 0) } }, next);
        File.WriteAllText(
            Path.Combine(folder.Path, next, PluginManifest.FileName),
            new PluginManifest("DemoPlugin", "demo", "示範插件", new Version(0, 2, 0), new Version(0, 1, 0)).ToJson());
        WritePlugins(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0"), Pending = Copy(next, "0.2.0") });

        var services = Create(plugins: folder.Path);
        services.Start();

        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(("demo", new Version(0, 1, 0)), (demo.Info.Id, demo.Info.Version));
        Assert.Equal("示範插件 0.2.0 沒有裝上去：插件檔寫的識別碼和插件本身不同。現在用的是 0.1.0，要更新請再從檔案安裝一次", demo.InstallProblem);
        Assert.Empty(services.Plugins.Broken);
        Assert.Equal([old], Subfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0") }, Assert.Single(ReadPlugins().Plugins));
    }

    [Fact]
    public void Start_NewPluginThatDoesNotLoad_IsBroken_WithItsName()
    {
        var folder = new PluginFolder();
        var next = NewFolderName();
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("建構式壞了"), next);
        WritePlugins(new InstalledPlugin("demo") { Pending = Copy(next, "0.2.0") });

        var services = Create(plugins: folder.Path);
        services.Start();

        Assert.Empty(services.Plugins.Plugins);
        var broken = Assert.Single(services.Plugins.Broken);
        Assert.Equal("示範插件", broken.Name);
        Assert.Matches("^示範插件 0\\.2\\.0 沒有裝上去：.*建構式壞了.*。要安裝請再從檔案安裝一次$", broken.Problem);
        Assert.Empty(Subfolders(folder));
        Assert.Empty(ReadPlugins().Plugins);
    }

    // 安裝到一半程式被結束，留下的資料夾要清掉。使用者自己放的資料夾不能動
    [Fact]
    public void Start_DeletesLeftovers_ButNotFoldersItDidNotCreate()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("MyPlugin");
        var unpacking = Directory.CreateDirectory(Path.Combine(folder.Path, ".stage-x"));
        File.WriteAllText(Path.Combine(unpacking.FullName, "DemoPlugin.dll"), "解到一半");
        folder.AddDemoPlugin(folder: NewFolderName());
        WritePlugins();

        var services = Create(plugins: folder.Path);
        services.Start();

        Assert.Equal(["MyPlugin"], AllSubfolders(folder));
        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(("demo", "MyPlugin"), (demo.Info.Id, demo.FolderName));
        Assert.Empty(services.Plugins.Broken);
        Assert.Equal(
            new InstalledPlugin("demo") { Current = new PluginCopy("MyPlugin", "MyPlugin", "示範插件", new Version(0, 1, 0)) },
            Assert.Single(ReadPlugins().Plugins));
    }

    // 開發時手動放的資料夾，從檔案裝了同一個插件的新版之後，和其他舊版一樣刪掉
    [Fact]
    public void Start_ManuallyPlacedFolder_IsReplacedByAQueuedVersion()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        var next = NewFolderName();
        folder.Add("DemoPlugin", () => new FakePlugin { Info = Demo with { Version = new Version(0, 2, 0) } }, next);
        WritePlugins(new InstalledPlugin("demo")
        {
            Current = new PluginCopy("DemoPlugin", "DemoPlugin", "示範插件", new Version(0, 1, 0)),
            Pending = Copy(next, "0.2.0"),
        });

        var services = Create(plugins: folder.Path);
        services.Start();

        Assert.Equal(new Version(0, 2, 0), Assert.Single(services.Plugins.Plugins).Info.Version);
        Assert.Equal([next], AllSubfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(next, "0.2.0") }, Assert.Single(ReadPlugins().Plugins));
    }

    // 防毒軟體鎖著舊版，刪不掉。舊版已經不在 plugins.json，下次啟動不能又被當成插件載入
    [Fact]
    public async Task Start_OldFolderThatCannotBeDeleted_IsNotLoadedNextTime()
    {
        var folder = new PluginFolder();
        var old = NewFolderName();
        folder.AddDemoPlugin(folder: old);
        var next = NewFolderName();
        folder.Add("DemoPlugin", () => new FakePlugin { Info = Demo with { Version = new Version(0, 2, 0) } }, next);
        WritePlugins(new InstalledPlugin("demo") { Current = Copy(old, "0.1.0"), Pending = Copy(next, "0.2.0") });

        var first = Create(plugins: folder.Path);
        using (new FileStream(Path.Combine(folder.Path, old, "DemoPlugin.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            first.Start();

        Assert.Equal(new Version(0, 2, 0), Assert.Single(first.Plugins.Plugins).Info.Version);
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(next, "0.2.0") }, Assert.Single(ReadPlugins().Plugins));
        await first.DisposeAsync();

        var second = Create(plugins: folder.Path);
        second.Start();

        Assert.Equal(new Version(0, 2, 0), Assert.Single(second.Plugins.Plugins).Info.Version);
        Assert.Empty(second.Plugins.Broken);
        Assert.Equal([next], AllSubfolders(folder));
    }

    // 移除的插件下次啟動就不在了，它的沙箱要跟著刪掉
    [Fact]
    public void Start_KeepsOnlyTheSandboxesOfThePluginsItLoads()
    {
        var folder = new PluginFolder();
        folder.Add("Alpha", () => new FakePlugin { Info = Demo with { Id = "alpha" } });
        folder.Add("Beta", () => new FakePlugin { Info = Demo with { Id = "beta" } });

        Create(plugins: folder.Path).Start();

        Assert.Equal(["Alpha", "Beta"], _launcher.Kept?.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Start_RecordPointingToAMissingFolder_IsDropped()
    {
        var folder = new PluginFolder();
        var current = NewFolderName();
        folder.AddDemoPlugin(folder: current);
        WritePlugins(
            new InstalledPlugin("mail") { Current = new PluginCopy(NewFolderName(), "Mail", "信件", new Version(1, 0)) },
            new InstalledPlugin("demo") { Current = Copy(current, "0.1.0"), Pending = Copy(NewFolderName(), "0.2.0") });

        var services = Create(plugins: folder.Path);
        services.Start();

        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(new Version(0, 1, 0), demo.Info.Version);
        Assert.Null(demo.InstallProblem);
        Assert.Empty(services.Plugins.Broken);
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(current, "0.1.0") }, Assert.Single(ReadPlugins().Plugins));
    }

    // plugins.json 存到一半停電、變成壞掉的檔案時，從插件檔裝的插件不能被當成沒記錄的資料夾刪掉
    [Fact]
    public void Start_BrokenPluginList_KeepsAndLoadsTheInstalledPlugin()
    {
        var folder = new PluginFolder();
        var installed = InstalledDemo(folder, "0.1.0");
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "plugins.json"), """{ "Plugins": [""");

        var services = Create(plugins: folder.Path);
        services.Start();

        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(("demo", installed), (demo.Info.Id, demo.FolderName));
        Assert.Empty(services.Plugins.Broken);
        Assert.Equal([installed], AllSubfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(installed, "0.1.0") }, Assert.Single(ReadPlugins().Plugins));
    }

    // 使用者刪掉 plugins.json，或資料資料夾被重設
    [Fact]
    public void Start_MissingPluginList_KeepsAndLoadsTheInstalledPlugin()
    {
        var folder = new PluginFolder();
        var installed = InstalledDemo(folder, "0.1.0");

        var services = Create(plugins: folder.Path);
        services.Start();

        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(("demo", installed), (demo.Info.Id, demo.FolderName));
        Assert.Empty(services.Plugins.Broken);
        Assert.Equal([installed], AllSubfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(installed, "0.1.0") }, Assert.Single(ReadPlugins().Plugins));
    }

    // 換版本到一半 plugins.json 不見了：新的當成排隊的新版先試，載入了就刪掉舊的
    [Fact]
    public void Start_MissingPluginList_WithTwoCopies_LoadsTheNewerOne()
    {
        var folder = new PluginFolder();
        var old = InstalledDemo(folder, "0.2.0");
        var next = NewFolderName();
        folder.Add("DemoPlugin", () => new FakePlugin { Info = Demo with { Version = new Version(0, 3, 0) } }, next);
        File.WriteAllText(
            Path.Combine(folder.Path, next, PluginManifest.FileName),
            new PluginManifest("DemoPlugin", "demo", "示範插件", new Version(0, 3, 0), new Version(0, 1, 0)).ToJson());

        var services = Create(plugins: folder.Path);
        services.Start();

        var demo = Assert.Single(services.Plugins.Plugins);
        Assert.Equal(new Version(0, 3, 0), demo.Info.Version);
        Assert.Null(demo.InstallProblem);
        Assert.Equal([next], AllSubfolders(folder));
        Assert.Equal(new InstalledPlugin("demo") { Current = Copy(next, "0.3.0") }, Assert.Single(ReadPlugins().Plugins));
        Assert.False(Directory.Exists(Path.Combine(folder.Path, old)));
    }

    // 防毒軟體擋住、或 plugins 不是資料夾時，左欄的插件都不見了，要讓使用者知道原因
    [Fact]
    public void Start_PluginsFolderThatCannotBeListed_IsShown()
    {
        var plugins = Path.Combine(_root.FullName, "plugins");
        File.WriteAllText(plugins, "不是資料夾");

        var services = Create(plugins: plugins);
        services.Start();

        Assert.Empty(services.Plugins.Plugins);
        Assert.Equal(new BrokenPlugin("plugins", "讀不了放插件的資料夾，詳細內容在 log。"), Assert.Single(services.Plugins.Broken));
    }

    // plugins.json 讀不到的話不能當成沒有插件，不然從檔案裝的插件會被當成沒記錄的資料夾刪掉
    [Fact]
    public void UnreadablePluginList_IsExplained()
    {
        Directory.CreateDirectory(Data);
        var file = Path.Combine(Data, "plugins.json");
        File.WriteAllText(file, """{ "Plugins": [] }""");

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = Assert.Throws<CannotStartException>(() => Create());

            Assert.StartsWith("讀不到已安裝的插件紀錄，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。\n\n", error.Message);
            Assert.DoesNotContain("設定檔", error.Message);
            Assert.Contains(file, error.Message);
        }

        Assert.False(File.Exists(NotificationsFile));
    }

    // 關程式要走「結束」的流程，由 App 處理，AppServices 只負責通知
    [Fact]
    public void RequestRestart_RaisesTheEvent()
    {
        var services = Create();
        var raised = 0;
        services.RestartRequested += () => raised++;

        services.RequestRestart();

        Assert.Equal(1, raised);
    }

    [Fact]
    public void UnreadableSettings_AreExplained_AndNotOverwritten()
    {
        Directory.CreateDirectory(Data);
        var file = Path.Combine(Data, "settings.json");
        const string content = """{ "HideToastContent": true }""";
        File.WriteAllText(file, content);

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = Assert.Throws<CannotStartException>(() => Create());

            Assert.Contains("讀不到設定檔", error.Message);
            Assert.Contains(file, error.Message);
        }

        Assert.Equal(content, File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(Data));
    }

    [Fact]
    public void KeyThatCannotBeSaved_IsExplained()
    {
        var error = Assert.Throws<CannotStartException>(() => Create(secrets: new ForgetfulSecretStore()));

        Assert.Contains("金鑰", error.Message);
        Assert.False(File.Exists(NotificationsFile));
    }

    [Fact]
    public async Task Closing_TakesAtMost10Seconds_EvenIfAPluginHangs()
    {
        var first = HangingPlugin("hangs");
        var second = HangingPlugin("hangs-too");
        var folder = new PluginFolder();
        folder.Add("Hangs", () => first);
        folder.Add("HangsToo", () => second);
        var services = Create(plugins: folder.Path);
        services.Start();
        await services.Plugins.SetEnabledAsync("hangs", true);
        await services.Plugins.SetEnabledAsync("hangs-too", true);
        var firstRun = await first.NextRunAsync();
        var secondRun = await second.NextRunAsync();

        // 使用者停用一個卡住的插件，等不到它停下來就按「結束」。插件管理要先等停用做完，才會開始停別的
        var disabling = services.Plugins.SetEnabledAsync("hangs", false);
        await Eventually.Until(() => firstRun.Token.IsCancellationRequested, "停用沒有要求插件停下來");
        _time.Advance(TimeSpan.FromSeconds(5));

        var closing = services.DisposeAsync().AsTask();
        _time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestToken);
        Assert.False(closing.IsCompleted, "插件還有時間停下來，不該這麼快就放棄");
        _time.Advance(TimeSpan.FromSeconds(0.1));

        await closing.WaitAsync(Patience, TestToken);
        await Eventually.Until(() => secondRun.Token.IsCancellationRequested, "關閉時沒有要求插件停下來");
        await disabling.WaitAsync(Patience, TestToken);
    }

    [Fact]
    public async Task HideToastContent_FollowsTheSettings()
    {
        var services = Create();
        Assert.False(services.Notifications.HideContent);

        services.Settings.Update(s => s with { HideToastContent = true });
        Assert.True(services.Notifications.HideContent);

        await services.DisposeAsync();
        Assert.True(Create().Notifications.HideContent);
    }

    // 例外訊息可能是外面來的文字，例如系統通知把標題放進訊息裡
    [Fact]
    public async Task ProblemInTheNotificationCenter_IsLoggedWithoutContent_AndShown()
    {
        var services = Create();
        services.Start();
        var changes = 0;
        services.ToastProblemChanged += () => Interlocked.Increment(ref changes);
        _toasts.BeforeCall = _ => throw new InvalidOperationException("跳不出來：機密標題");

        services.Notifications.Publish("demo", Demo.Name, Mail("1", "機密標題"));

        await Eventually.Until(() => services.ToastProblem is not null, "通知中心出錯，使用者看不出來");
        Assert.Equal(1, Volatile.Read(ref changes));
        Assert.Contains(nameof(InvalidOperationException), LogText);
        Assert.DoesNotContain("機密", LogText);
    }

    [Fact]
    public void ToastThatDoesNotShow_IsLoggedWithoutText_AndShownUntilOneShows()
    {
        var services = Create();
        var changes = 0;
        services.ToastProblemChanged += () => changes++;
        Assert.Null(services.ToastProblem);

        services.ReportToast(ToastCall.Show, new InvalidOperationException("系統拒絕：機密標題"));
        services.ReportToast(ToastCall.Show, new InvalidOperationException("又一次"));

        Assert.Equal("系統通知跳不出來", services.ToastProblem);
        Assert.Equal(1, changes);
        Assert.Contains(nameof(InvalidOperationException), LogText);
        Assert.DoesNotContain("機密", LogText);

        // 收回成功不代表跳得出來
        services.ReportToast(ToastCall.Withdraw, null);
        Assert.Equal("系統通知跳不出來", services.ToastProblem);

        services.ReportToast(ToastCall.Show, null);
        Assert.Null(services.ToastProblem);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void ToastThatCannotBeWithdrawn_SaysSo_UntilOneIsWithdrawn()
    {
        var services = Create();

        services.ReportToast(ToastCall.Withdraw, new InvalidOperationException("收不回來"));
        services.ReportToast(ToastCall.Show, new InvalidOperationException("跳不出來"));

        Assert.Equal("系統通知跳不出來\n有通知收不回來，要到通知中心清掉", services.ToastProblem);

        services.ReportToast(ToastCall.Show, null);
        Assert.Equal("有通知收不回來，要到通知中心清掉", services.ToastProblem);

        services.ReportToast(ToastCall.Withdraw, null);
        Assert.Null(services.ToastProblem);
    }

    [Fact]
    public void ToastsThatCannotBeUsed_StayAProblem()
    {
        var services = Create();

        services.ReportToastsUnavailable();
        services.ReportToast(ToastCall.Show, null);

        Assert.Equal("系統通知不能用", services.ToastProblem);
    }

    [Fact]
    public void BrowserThatDoesNotOpen_SaysSo_UntilItOpens()
    {
        var fails = true;
        var services = Create(browser: address =>
        {
            if (fails) throw new InvalidOperationException($"打不開 {address}");
            _opened.Enqueue(address);
        });

        services.OpenInBrowser(new Uri("https://demo.example.com/messages/secret-id"));

        Assert.Equal("瀏覽器打不開，詳細內容在 log", services.ToastProblem);
        Assert.Contains(nameof(InvalidOperationException), LogText);
        Assert.DoesNotContain("secret-id", LogText);

        fails = false;
        services.OpenInBrowser(new Uri("https://demo.example.com/messages/2"));
        Assert.Null(services.ToastProblem);
    }

    [Fact]
    public async Task UnsavedNotifications_AreLogged_AndSavedEveryMinute_AndBeforeClosing()
    {
        var secrets = new MemorySecretStore();
        var services = Create(secrets);
        services.Start();

        Directory.CreateDirectory(NotificationsFile);
        services.Notifications.Publish("demo", Demo.Name, Mail("1", "第一則"));
        Assert.Contains("通知清單", LogText);
        Assert.DoesNotContain("第一則", LogText);

        Directory.Delete(NotificationsFile);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(new NotificationStore(NotificationsFile, secrets, _time).Items);

        FileRetry.WhenNobodyHoldsTheFile(() => File.Delete(NotificationsFile));
        Directory.CreateDirectory(NotificationsFile);
        services.Notifications.Publish("demo", Demo.Name, Mail("2", "第二則"));
        Directory.Delete(NotificationsFile);
        await services.DisposeAsync();

        Assert.Equal(2, new NotificationStore(NotificationsFile, secrets, _time).Items.Count);
    }

    // 一直存不進去的話，重開程式後清單會不見，看過的也可能再跳一次，所以要讓使用者看得到
    [Fact]
    public void UnsavedNotifications_AreShown_UntilTheNextSave()
    {
        var services = Create();
        services.Start();
        var changes = 0;
        services.ToastProblemChanged += () => Interlocked.Increment(ref changes);

        Directory.CreateDirectory(NotificationsFile);
        services.Notifications.Publish("demo", Demo.Name, Mail("1", "第一則"));
        services.Notifications.Publish("demo", Demo.Name, Mail("2", "第二則"));

        Assert.Equal("通知清單存不進去，詳細內容在 log", services.ToastProblem);
        Assert.Equal(1, Volatile.Read(ref changes));

        Directory.Delete(NotificationsFile);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(services.ToastProblem);
        Assert.Equal(2, Volatile.Read(ref changes));
    }

    // 程式換了位置，或換了資料夾參數，開機啟動要跟著改。使用者在工作管理員停用的不能打開
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartingWithWindows_GetsTheCurrentArguments_OnlyWhenEnabled(bool isEnabled)
    {
        // 不是第一次執行
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{}");
        _startup.IsEnabled = isEnabled;

        Create().Start();

        bool[] expected = isEnabled ? [true] : [];
        Assert.Equal(expected, _startup.Sets);
    }

    // 設定檔被改過，連線清單裡混了 null。只略過那幾筆，程式照樣打得開，其他連線的設定還在
    [Fact]
    public void Start_WithNullConnections_SkipsThem()
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "settings.json"), """
            {
              "Connections": [
                null,
                { "ConnectionId": "demo", "PluginId": "demo", "IsEnabled": false, "Values": { "server": "https://demo.example.com" }, "MuteToasts": true },
                null
              ]
            }
            """);

        var services = Create();
        services.Start();

        Assert.False(services.Settings.WasBroken);
        Assert.Equal(["demo"], services.Notifications.MutedConnections);
        Assert.Equal("https://demo.example.com", Assert.Single(services.Plugins.Plugins, p => p.ConnectionId == "demo").Values["server"]);
    }

    // macOS 的 CI 也看 log 有沒有這一句，才知道更新之後讀不讀得到原本的通知
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BrokenNotificationList_IsLogged(bool isBroken)
    {
        if (isBroken)
        {
            Directory.CreateDirectory(Data);
            File.WriteAllText(NotificationsFile, "壞掉的內容");
        }

        Create();

        Assert.Equal(isBroken, LogText.Contains("通知清單壞掉", StringComparison.Ordinal));
    }

    // 規格寫「開機時自動啟動，預設開啟」。只有第一次執行時打開，之後使用者在工作管理員停用就不能再打開
    // 「移除並保留設定」之後裝回來：開機啟動的登記移除時刪掉了，原本有開的要恢復，而且只恢復一次
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterReinstalling_StartsWithTheSystem_OnlyIfItDidBefore(bool didBefore)
    {
        var first = Create();
        first.Start();
        await first.DisposeAsync();
        _startup.IsEnabled = false;
        var steps = Path.Combine(Data, ManualSteps.FileName);
        await File.WriteAllTextAsync(steps, "已經移除", TestContext.Current.CancellationToken);
        if (didBefore) await File.WriteAllTextAsync(Path.Combine(Data, "restore-startup"), "", TestContext.Current.CancellationToken);

        var reinstalled = Create();
        reinstalled.Start();
        await reinstalled.DisposeAsync();

        Assert.Equal(didBefore, _startup.IsEnabled);
        Assert.False(File.Exists(steps), "裝回來了，還留著「已經移除」的說明");

        _startup.IsEnabled = false;
        var next = Create();
        next.Start();
        await next.DisposeAsync();
        Assert.False(_startup.IsEnabled);
    }

    [Fact]
    public async Task FirstStart_StartsWithWindows_UntilTheUserTurnsItOff()
    {
        var first = Create();
        first.Start();

        Assert.Equal([true], _startup.Sets);
        Assert.True(File.Exists(Path.Combine(Data, "settings.json")));
        await first.DisposeAsync();

        _startup.IsEnabled = false;
        Create().Start();

        Assert.Equal([true], _startup.Sets);
        Assert.False(_startup.IsEnabled);
    }

    // 開機啟動的指令要帶著換過的資料夾，不然開機時啟動的是平常那一份。會寫進這台電腦的 registry，所以名稱是亂數，做完就刪掉
    [Fact]
    [SupportedOSPlatform("windows")]
    public void WindowsPlatform_StartsWithWindows_WithTheFolderArguments()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "開機啟動只有 Windows 版");
        var folders = AppFolders.FromArguments(["--data-folder", Path.Combine(_root.FullName, Guid.NewGuid().ToString("N"))]);
        const string executable = @"C:\DeskNotifierTest\DeskNotifier.exe";

        var platform = PlatformServices.ForWindows(folders, _toasts, executable, out var wakeProblem);
        try
        {
            Assert.Null(wakeProblem);
            platform.Startup.Set(true);

            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            Assert.Equal($"\"{executable}\" {folders.StartupArguments}", run?.GetValue(folders.InstanceName));
            Assert.Contains("--data-folder", folders.StartupArguments);
        }
        finally
        {
            platform.Startup.Set(false);
            platform.Wake.Dispose();
        }
    }

    // 使用者按了不允許的話，通知都不會出現，不說的話會以為沒有新訊息
    [Fact]
    public void ToastPermission_IsAProblem_UntilTheUserAllowsIt()
    {
        var services = Create();
        services.Start();

        // 使用者每次回到視窗都會看一次，log 只記一筆
        for (var i = 0; i < 3; i++) services.ReportToastPermission(allowed: false);
        Assert.Contains("沒有允許跳通知", services.ToastProblem, StringComparison.Ordinal);
        Assert.Single(LogText.Split('\n'), line => line.Contains("沒有允許跳通知", StringComparison.Ordinal));

        services.ReportToastPermission(allowed: true);
        Assert.Null(services.ToastProblem);
    }

    // 和上面一樣，換成 macOS 的登入項目。會寫進這個使用者的 LaunchAgents，名稱跟著資料夾是亂數，做完就刪掉
    [Fact]
    [SupportedOSPlatform("macos")]
    public void MacPlatform_StartsAtLogin_WithTheFolderArguments()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "登入項目只有 macOS 版");
        var folders = AppFolders.FromArguments(["--data-folder", Path.Combine(_root.FullName, Guid.NewGuid().ToString("N"))]);
        const string executable = "/Applications/Desk Notifier Test.app/Contents/MacOS/DeskNotifier";

        var platform = PlatformServices.ForMac(folders, _toasts, executable, out var wakeProblem);
        try
        {
            Assert.Null(wakeProblem);
            platform.Startup.Set(true);

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var agent = XDocument.Load(Path.Combine(home, "Library", "LaunchAgents", $"io.github.mukula1221.{folders.InstanceName}.plist"));
            Assert.Equal([executable, .. folders.StartupArgumentList], agent.Descendants("array").Single().Elements("string").Select(e => e.Value));
            Assert.Contains("--data-folder", folders.StartupArgumentList);
        }
        finally
        {
            platform.Startup.Set(false);
            platform.Wake.Dispose();
        }
    }

    [Fact]
    public async Task Closing_SavesTheNotificationsBeforeWaitingForPlugins()
    {
        var secrets = new MemorySecretStore();
        var plugin = HangingPlugin("hangs");
        var folder = new PluginFolder();
        folder.Add("Hangs", () => plugin);
        var services = Create(secrets, plugins: folder.Path);
        services.Start();
        await services.Plugins.SetEnabledAsync("hangs", true);
        await plugin.NextRunAsync();

        Directory.CreateDirectory(NotificationsFile);
        services.Notifications.Publish("demo", Demo.Name, Mail("1", "第一則"));
        Directory.Delete(NotificationsFile);

        // 登出時 Windows 可能等不到 10 秒就結束程式
        var closing = services.DisposeAsync().AsTask();
        Assert.False(closing.IsCompleted);
        Assert.Single(new NotificationStore(NotificationsFile, secrets, _time).Items);

        _time.Advance(TimeSpan.FromSeconds(10));
        await closing.WaitAsync(Patience, TestToken);
    }

    // 插件停下來之前可能又送了通知。剛好存不進去的話，關好之前要再存一次
    [Fact]
    public async Task Closing_SavesWhatArrivesWhileThePluginsAreStopping()
    {
        var secrets = new MemorySecretStore();
        var plugin = HangingPlugin("hangs");
        var folder = new PluginFolder();
        folder.Add("Hangs", () => plugin);
        var services = Create(secrets, plugins: folder.Path);
        services.Start();
        await services.Plugins.SetEnabledAsync("hangs", true);
        var run = await plugin.NextRunAsync();
        var closing = services.DisposeAsync().AsTask();
        await Eventually.Until(() => run.Token.IsCancellationRequested);

        Directory.CreateDirectory(NotificationsFile);
        run.Context.Publish(Mail("1", "第一則"));
        await Eventually.Until(() => services.Notifications.Inbox.Count == 1);
        Directory.Delete(NotificationsFile);
        _time.Advance(TimeSpan.FromSeconds(10));
        await closing.WaitAsync(Patience, TestToken);

        Assert.Single(new NotificationStore(NotificationsFile, secrets, _time).Items);
    }

    [Fact]
    public void OnlyHttpsAddresses_AreOpened()
    {
        var services = Create();

        services.OpenInBrowser(new Uri("http://demo.example.com/messages/1"));
        services.OpenInBrowser(new Uri("file:///C:/Windows/notepad.exe"));
        services.OpenInBrowser(new Uri("https://demo.example.com/messages/2"));

        Assert.Equal([new Uri("https://demo.example.com/messages/2")], _opened);
        Assert.Contains("https", LogText);
    }

    private AppServices Create(ISecretStore? secrets = null, string? plugins = null, Action<Uri>? browser = null, FakeReleases? network = null, IHostInstaller? host = null)
    {
        // 測試不能連到真的 GitHub
        var platform = new PlatformServices(secrets ?? new MemorySecretStore(), _toasts, _startup, _wake, _launcher)
        {
            OpenBrowser = browser ?? _opened.Enqueue,
            Network = network ?? new FakeReleases(),
            HostInstaller = host,
        };
        var services = new AppServices(new AppFolders(Data, plugins ?? PluginFolder.WithDemoPlugin), platform, _time);
        _services.Add(services);
        return services;
    }

    private static async Task EnableDemoAsync(AppServices services, string scenario)
    {
        var values = new Dictionary<string, string>
        {
            ["server"] = "https://demo.example.com", ["login"] = "password", ["account"] = "tester", ["scenario"] = scenario,
        };
        Assert.Empty(await services.Plugins.SaveAsync("demo", values, new Dictionary<string, string> { ["password"] = "not-a-real-password" }));
        await services.Plugins.SetEnabledAsync("demo", true);
    }

    // 像使用者在「插件」畫面選了示範插件的插件檔，按了「安裝」
    private static void QueueDemoPlugin(AppServices services, string version = "0.1.0")
    {
        var manifest = new PluginManifest("DemoPlugin", "demo", "示範插件", Version.Parse(version), new Version(0, 1, 0));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry(PluginManifest.FileName).Open()) entry.Write(Encoding.UTF8.GetBytes(manifest.ToJson()));
            foreach (var file in Directory.GetFiles(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin")))
                zip.CreateEntryFromFile(file, Path.GetFileName(file));
        }

        services.Installer.Stage(PluginPackage.Read(stream.ToArray(), PluginManager.HostVersion));
    }

    // 從插件檔裝的插件的資料夾名稱
    private static string NewFolderName() => Guid.NewGuid().ToString("N");

    // 從插件檔裝的示範插件：資料夾名稱是亂數，裡面留著插件檔的說明檔
    private static string InstalledDemo(PluginFolder folder, string version)
    {
        var name = NewFolderName();
        folder.AddDemoPlugin(folder: name);
        File.WriteAllText(
            Path.Combine(folder.Path, name, PluginManifest.FileName),
            new PluginManifest("DemoPlugin", "demo", "示範插件", Version.Parse(version), new Version(0, 1, 0)).ToJson());
        return name;
    }

    // 示範插件的一份，主檔是 DemoPlugin.dll
    private static PluginCopy Copy(string folder, string version) => new(folder, "DemoPlugin", "示範插件", Version.Parse(version));

    // 測試裡的「排隊」直接寫 plugins.json，不經過 Stage
    private void WritePlugins(params InstalledPlugin[] plugins)
    {
        Directory.CreateDirectory(Data);
        PluginList().Update(_ => new InstalledPlugins(plugins));
    }

    private InstalledPlugins ReadPlugins() => PluginList().Current;

    private JsonStore<InstalledPlugins> PluginList() => new(Path.Combine(Data, "plugins.json"), InstalledPlugins.Empty);

    // 載入失敗的新版 DLL 被這個測試程式鎖住，要等程式結束才刪得掉，先改成開頭是 . 的名稱。這裡只列出不是 . 開頭的
    private static string[] Subfolders(PluginFolder folder) => [.. AllSubfolders(folder).Where(name => !name.StartsWith('.'))];

    private static string[] AllSubfolders(PluginFolder folder) =>
        [.. Directory.GetDirectories(folder.Path).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];

    private static PluginCondition PluginStateOfDemo(AppServices services) =>
        services.Plugins.Plugins.Single(p => p.ConnectionId == "demo").State.Condition;

    private int CatchUpToasts() => _toasts.Calls.Count(c => c == "show catch-up");

    private static FakePlugin HangingPlugin(string id) => new()
    {
        Info = new PluginInfo(id, "卡住的插件", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v12H7l-3 4z", "#7E57C2"),
        IgnoresCancellation = true,
    };

    private NotificationItem Mail(string id, string title) =>
        new(id, title, "內文", _time.GetUtcNow(), new Uri($"https://demo.example.com/messages/{id}"), new NotificationKind("封", "新信"), IsCatchUp: false);

    // 寫進去的東西讀不回來，像 Windows 認證管理員同時被別的程式寫入時漏掉
    private sealed class ForgetfulSecretStore : ISecretStore
    {
        public string? Read(string name) => null;

        public void Write(string name, string value)
        {
        }

        public void Delete(string name)
        {
        }

        public void DeleteStartingWith(string prefix)
        {
        }
    }
}
