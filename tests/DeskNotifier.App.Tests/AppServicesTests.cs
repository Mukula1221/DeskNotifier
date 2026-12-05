using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using DeskKit.Core.Secrets;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32;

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
        WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));
    }

    [Fact]
    public async Task WholeFlow_FromPluginToToastToBrowser()
    {
        var services = Create();
        services.Start();

        await EnableDemoAsync(services, "burst");
        await Until(() => services.Notifications.Unseen.Count == 5, "示範插件的 5 則沒有進清單");
        Assert.Contains("show item|demo|demo-1", _toasts.Calls);

        _toasts.Click("item|demo|demo-1");

        await Until(() => !_opened.IsEmpty, "點了通知沒有打開瀏覽器");
        Assert.Equal([new Uri("https://demo.example.com/messages/1")], _opened);
        Assert.Equal(4, services.Notifications.Unseen.Count);
    }

    [Fact]
    public async Task ComingBack_ReconnectsAllPlugins()
    {
        var services = Create();
        services.Start();
        await EnableDemoAsync(services, "catch-up");
        await Until(() => services.Notifications.Unseen.Count == 7 && CatchUpToasts() == 1, "第一次連上沒有補上漏掉的");
        Assert.Equal(PluginCondition.Ok, PluginStateOfDemo(services));

        _wake.ComeBack();

        // 示範插件每次連上都會補 7 則，所以多了 7 則就是重新連線過，而且補漏的通知又跳了一次
        await Until(() => services.Notifications.Unseen.Count == 14 && CatchUpToasts() == 2, "醒來之後沒有重新連線並補上漏掉的");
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

        // 同一個資料夾的不同寫法，Windows 上是同一份資料
        Assert.Equal(other.InstanceName, AppFolders.FromArguments(["--data-folder", trial.ToUpperInvariant() + Path.DirectorySeparatorChar]).InstanceName);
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
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true })!;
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

    // 舊版被防毒軟體開著，換不掉。舊版照常載入，「插件」畫面看得到新版為什麼沒裝上去
    [Fact]
    public async Task InstallThatCannotBeApplied_IsListedAsBroken()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        var oldFile = Path.Combine(folder.Path, "DemoPlugin", "old.txt");
        File.WriteAllText(oldFile, "舊版才有的檔案");

        // 不呼叫 Start，不然載入的 DLL 會鎖住資料夾，就不是在測防毒軟體了
        var first = Create(plugins: folder.Path);
        QueueDemoPlugin(first);
        await first.DisposeAsync();

        // 「插件」畫面收到 Changed 才會重讀清單，第一次通知時就要看得到
        var second = Create(plugins: folder.Path);
        var seen = new ConcurrentQueue<IReadOnlyList<BrokenPlugin>>();
        second.Plugins.Changed += () => seen.Enqueue(second.Plugins.Broken);
        using (new FileStream(oldFile, FileMode.Open, FileAccess.Read, FileShare.None))
            second.Start();

        BrokenPlugin[] expected = [new BrokenPlugin("DemoPlugin", "新版裝不上去，下次啟動會再試，詳細內容在 log")];
        Assert.Equal(expected, second.Plugins.Broken);
        Assert.True(seen.TryPeek(out var firstSeen), "載入插件後沒有通知");
        Assert.Equal(expected, firstSeen);
        Assert.Equal("demo", Assert.Single(second.Plugins.Plugins).Info.Id);
        Assert.True(File.Exists(oldFile));
        Assert.Equal(["DemoPlugin"], second.Installer.Pending.Select(p => p.FolderName));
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
        await Until(() => firstRun.Token.IsCancellationRequested, "停用沒有要求插件停下來");
        _time.Advance(TimeSpan.FromSeconds(5));

        var closing = services.DisposeAsync().AsTask();
        _time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestToken);
        Assert.False(closing.IsCompleted, "插件還有時間停下來，不該這麼快就放棄");
        _time.Advance(TimeSpan.FromSeconds(0.1));

        await closing.WaitAsync(Patience, TestToken);
        await Until(() => secondRun.Token.IsCancellationRequested, "關閉時沒有要求插件停下來");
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

        services.Notifications.Publish("demo", Demo, Mail("1", "機密標題"));

        await Until(() => services.ToastProblem is not null, "通知中心出錯，使用者看不出來");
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
        services.Notifications.Publish("demo", Demo, Mail("1", "第一則"));
        Assert.Contains("通知清單", LogText);
        Assert.DoesNotContain("第一則", LogText);

        Directory.Delete(NotificationsFile);
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(new NotificationStore(NotificationsFile, secrets, _time).Items);

        WhenNobodyHoldsTheFile(() => File.Delete(NotificationsFile));
        Directory.CreateDirectory(NotificationsFile);
        services.Notifications.Publish("demo", Demo, Mail("2", "第二則"));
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
        services.Notifications.Publish("demo", Demo, Mail("1", "第一則"));
        services.Notifications.Publish("demo", Demo, Mail("2", "第二則"));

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

    // 規格寫「開機時自動啟動，預設開啟」。只有第一次執行時打開，之後使用者在工作管理員停用就不能再打開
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
        services.Notifications.Publish("demo", Demo, Mail("1", "第一則"));
        Directory.Delete(NotificationsFile);

        // 登出時 Windows 可能等不到 10 秒就結束程式
        var closing = services.DisposeAsync().AsTask();
        Assert.False(closing.IsCompleted);
        Assert.Single(new NotificationStore(NotificationsFile, secrets, _time).Items);

        _time.Advance(TimeSpan.FromSeconds(10));
        await closing.WaitAsync(Patience, TestToken);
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

    private AppServices Create(ISecretStore? secrets = null, string? plugins = null, Action<Uri>? browser = null)
    {
        var platform = new PlatformServices(secrets ?? new MemorySecretStore(), _toasts, _startup, _wake) { OpenBrowser = browser ?? _opened.Enqueue };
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
    private static void QueueDemoPlugin(AppServices services)
    {
        var manifest = new PluginManifest("DemoPlugin", "demo", "示範插件", new Version(0, 1, 0), new Version(0, 1, 0));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry(PluginManifest.FileName).Open()) entry.Write(Encoding.UTF8.GetBytes(manifest.ToJson()));
            foreach (var file in Directory.GetFiles(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin")))
                zip.CreateEntryFromFile(file, Path.GetFileName(file));
        }

        services.Installer.Stage(PluginPackage.Read(stream.ToArray(), PluginManager.HostVersion));
    }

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

    private static async Task Until(Func<bool> condition, string because)
    {
        var giveUp = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < giveUp, because);
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestToken);
        }
    }

    // 防毒軟體還在掃剛寫好的檔案時，不能刪，會丟例外。等掃完再做一次
    private static void WhenNobodyHoldsTheFile(Action act)
    {
        var giveUp = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
        while (true)
        {
            try
            {
                act();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Environment.TickCount64 < giveUp)
            {
                Thread.Sleep(20);
            }
        }
    }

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
    }
}
