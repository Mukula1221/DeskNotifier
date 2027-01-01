using System.Collections.Concurrent;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class PluginManagerTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // 改變文字方向的字元，可以讓 photo‮gpj.exe 看起來像 photoexe.jpg
    private const string Bidi = "‮";

    // 寬度是 0 的空白。真的建在硬碟上的檔名用這個，不用 Bidi：防毒和資安軟體會把含 Bidi 的檔名當成偽裝副檔名的攻擊
    private const char Invisible = '​';

    private static readonly SettingField[] NoteFields = [new("note", "備註", FieldKind.Text)];

    private static readonly SettingField[] NoteWithPasswordFields = [new("note", "備註", FieldKind.Text), new("password", "密碼", FieldKind.Secret)];

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero));
    private readonly FakeToastService _toasts = new();
    private readonly TestSecretStore _secrets = new();
    private readonly List<PluginManager> _managers = [];
    private readonly FileLog _log;
    private readonly NotificationCenter _center;
    private JsonStore<AppSettings> _settings;

    public PluginManagerTests()
    {
        _log = new FileLog(LogFolder, _time);
        var store = new NotificationStore(Path.Combine(_data.FullName, "notifications.dat"), new MemorySecretStore(), _time, NotificationStoreTests.RunNow);
        _center = new NotificationCenter(store, _toasts, _time);
        _settings = OpenSettings();
    }

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private string SettingsPath => Path.Combine(_data.FullName, "settings.json");

    private string LogFolder => Path.Combine(_data.FullName, "logs");

    private string CheckpointFolder => Path.Combine(_data.FullName, "checkpoints");

    private string DemoCheckpoint => Path.Combine(CheckpointFolder, "demo.txt");

    // 讀的時候 FileLog 可能正在寫，所以要允許別人同時寫
    private string LogText => !Directory.Exists(LogFolder) ? "" : string.Join('\n', Directory.GetFiles(LogFolder, "*.log").Select(file =>
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }));

    public async ValueTask DisposeAsync()
    {
        foreach (var manager in _managers) await manager.DisposeAsync().AsTask().WaitAsync(Patience);
        _center.Dispose();
        FileRetry.WhenNobodyHoldsTheFile(() => _data.Delete(recursive: true));
    }

    [Fact]
    public async Task LoadAll_StartsAllHostsBeforeWaiting()
    {
        await using var launcher = new ScriptedLauncher();
        var hosts = await AddHostsAsync(launcher, "First", "Second", "Third");
        var manager = Create(launcher);

        // 一個一個等介紹的話，第一個沒送介紹之前，第二個不會開起來
        var loading = Task.Run(() => manager.LoadAll(PluginFolder.Candidates(hosts.Folder)), TestToken);
        await Eventually.Until(() => launcher.Started == 3);
        for (var i = 0; i < hosts.Hosts.Length; i++) await hosts.Hosts[i].SendAsync(new Loaded(Info($"fake-{i}"), []));

        await loading.WaitAsync(Patience, TestToken);
        Assert.Equal(3, manager.Plugins.Count);
        Assert.Empty(manager.Broken);
    }

    [Fact]
    public async Task LoadAll_SandboxNotAllowed_IsBroken_WithText()
    {
        await using var launcher = new ScriptedLauncher { StartError = new PluginSandboxException(SandboxProblem.NotAllowed) };
        var folder = new PluginFolder();
        Directory.CreateDirectory(Path.Combine(folder.Path, "Mail"));
        var manager = Create(launcher);

        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Equal("這台電腦不允許建立沙箱，插件沒有啟動。", Assert.Single(manager.Broken).Problem);
    }

    [Fact]
    public async Task Dispose_ClosesAllHosts()
    {
        await using var launcher = new ScriptedLauncher();
        var hosts = await AddHostsAsync(launcher, "First", "Second");
        var manager = Create(launcher);
        var loading = Task.Run(() => manager.LoadAll(PluginFolder.Candidates(hosts.Folder)), TestToken);
        await Eventually.Until(() => launcher.Started == 2);
        for (var i = 0; i < hosts.Hosts.Length; i++) await hosts.Hosts[i].SendAsync(new Loaded(Info($"fake-{i}"), []));
        await loading.WaitAsync(Patience, TestToken);

        await manager.DisposeAsync().AsTask().WaitAsync(Patience, TestToken);

        Assert.All(hosts.Hosts, host => Assert.True(host.Exited.IsCompleted));
    }

    // 直接關掉連線的話，插件收不到取消，沒有機會好好結束
    [Fact]
    public async Task Dispose_AsksTheRunningPluginToStop_BeforeClosingItsHost()
    {
        await using var launcher = new ScriptedLauncher();
        var hosts = await AddHostsAsync(launcher, "Note");
        var host = Assert.Single(hosts.Hosts);
        var manager = Create(launcher);
        var loading = Task.Run(() => manager.LoadAll(PluginFolder.Candidates(hosts.Folder)), TestToken);
        await host.SendAsync(new Loaded(Info("note"), []));
        await loading.WaitAsync(Patience, TestToken);
        await manager.SetEnabledAsync("note", true);
        var run = await host.NextAsync<RunRequest>();

        var closing = manager.DisposeAsync().AsTask();

        Assert.Equal(run.Id, (await host.NextAsync<CancelRequest>()).Id);
        await host.SendAsync(new Done(run.Id, null, null));
        await closing.WaitAsync(Patience, TestToken);
    }

    [Fact]
    public void LoadsTheDemoPlugin_FromItsFolder()
    {
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(PluginFolder.WithDemoPlugin));

        var demo = Assert.Single(manager.Plugins);
        Assert.Empty(manager.Broken);
        Assert.Equal("demo", demo.ConnectionId);
        Assert.Equal("示範插件", demo.Plugin.Info.Name);
        Assert.Equal("示範插件", demo.Info.Name);
        Assert.NotEqual(typeof(Samples.DemoPlugin), demo.Plugin.GetType());
        Assert.Equal(new PluginState(PluginCondition.Disabled), demo.State);

        // 沒有設定過的用欄位的預設值，密碼不在裡面
        Assert.Equal("https://demo.example.com", demo.Values["server"]);
        Assert.Equal("normal", demo.Values["scenario"]);
        Assert.False(demo.Values.ContainsKey("password"));
        Assert.Equal(demo.Plugin.Fields.Select(f => f.Key), demo.Fields.Select(f => f.Key));
    }

    [Fact]
    public void BrokenPlugin_IsListedWithAReason()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        var notADll = Directory.CreateDirectory(Path.Combine(folder.Path, "NotADll"));
        File.WriteAllText(Path.Combine(notADll.FullName, "NotADll.dll"), "這不是 DLL");
        folder.Add("Throws", () => new ThrowingPlugin(new InvalidOperationException("Fields 壞了 detail-42")));
        folder.Add("BadFields", () => new FakePlugin { Info = Info("bad-fields"), Fields = [new("a", "甲", FieldKind.Text), new("a", "乙", FieldKind.Text)] });

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal(["demo"], manager.Plugins.Select(p => p.ConnectionId));
        Assert.Equal(["BadFields", "NotADll", "Throws"], manager.Broken.Select(b => b.Name));
        Assert.Contains("沒有載入", Problem(manager, "NotADll"));
        Assert.Contains("插件發生錯誤，詳細內容在 log", Problem(manager, "Throws"));
        Assert.DoesNotContain("detail-42", Problem(manager, "Throws"));
        Assert.Contains("detail-42", LogText);
        Assert.Contains("欄位", Problem(manager, "BadFields"));
    }

    private static readonly Dictionary<string, (SettingField? Field, string Problem)> BrokenFields = new()
    {
        ["欄位是 null"] = (null, "有欄位缺少內容"),
        ["key 是空的"] = (new("", "備註", FieldKind.Text), "有欄位缺少內容"),
        ["名稱是 null"] = (new("note", null!, FieldKind.Text), "有欄位缺少內容"),
        ["預設值是 null"] = (new("note", "備註", FieldKind.Text) { Default = null! }, "有欄位缺少內容"),
        ["步驟是 null"] = (new("token", "Token", FieldKind.Secret) { Steps = null! }, "有欄位缺少內容"),
        ["瀏覽器登入沒有網址"] = (new("signIn", "登入", FieldKind.Secret) { SignIn = new(null!, new("https://login.example.com/token"), ["mail"], "client") }, "用瀏覽器登入的欄位設定不對"),
        ["瀏覽器登入不是 https"] = (new("signIn", "登入", FieldKind.Secret) { SignIn = new(new("http://login.example.com/"), new("https://login.example.com/token"), ["mail"], "client") }, "用瀏覽器登入的欄位設定不對"),
        ["瀏覽器登入沒有權限清單"] = (new("signIn", "登入", FieldKind.Secret) { SignIn = new(new("https://login.example.com/"), new("https://login.example.com/token"), null!, "client") }, "用瀏覽器登入的欄位設定不對"),
        ["瀏覽器登入沒有程式編號欄位"] = (new("signIn", "登入", FieldKind.Secret) { SignIn = new(new("https://login.example.com/"), new("https://login.example.com/token"), ["mail"], null!) }, "用瀏覽器登入的欄位設定不對"),
        ["選項清單是 null"] = (new("room", "聊天室", FieldKind.Choice) { Choices = null! }, "有欄位缺少內容"),
        ["選項是 null"] = (new("room", "聊天室", FieldKind.Choice) { Choices = [null!] }, "有選項缺少內容"),
        ["選項的值是 null"] = (new("room", "聊天室", FieldKind.Choice) { Choices = [new(null!, "甲")] }, "有選項缺少內容"),
        ["選項的名稱是 null"] = (new("room", "聊天室", FieldKind.Choice) { Choices = [new("a", null!)] }, "有選項缺少內容"),
        ["顯示條件沒有 key"] = (new("note", "備註", FieldKind.Text) { VisibleWhen = new(null!, "a") }, "顯示條件缺少內容"),
        ["顯示條件沒有值"] = (new("note", "備註", FieldKind.Text) { VisibleWhen = new("room", null!) }, "顯示條件缺少內容"),
    };

    public static TheoryData<string> BrokenFieldNames => [.. BrokenFields.Keys];

    // 主程式拿欄位算密碼的名稱和檢查表單，寫壞的插件要在載入時就擋下來，不能等到那時候才出錯
    [Theory]
    [MemberData(nameof(BrokenFieldNames))]
    public void FieldWithMissingContent_IsExplained(string name)
    {
        var (field, problem) = BrokenFields[name];
        var folder = new PluginFolder();
        folder.Add("Bad", () => new FakePlugin { Info = Info("bad"), Fields = [field!] });

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Contains(problem, Problem(manager, "Bad"));
    }

    [Fact]
    public void LoadAll_BrokenCandidate_CarriesFolderAndId()
    {
        var folder = new PluginFolder();
        folder.Add("Throws", () => new ThrowingPlugin(new InvalidOperationException("壞了")));
        var path = Path.Combine(folder.Path, "Throws");
        var candidate = new PluginCandidate(new Plugins.Packages.PluginFolder(path + Path.DirectorySeparatorChar, "Throws"), null, "throws-id", "Throws", null, null);

        var manager = Create();
        manager.LoadAll([candidate]);

        var broken = Assert.Single(manager.Broken);
        Assert.Equal("Throws", broken.Folder);
        Assert.Equal("throws-id", broken.Id);
    }

    [Fact]
    public void RemovingState_TextIsRestartToRemove()
    {
        var state = new PluginState(PluginCondition.Removing);

        Assert.Equal("重新啟動後移除", state.Text);
        Assert.False(state.NeedsAttention);
    }

    [Fact]
    public void PluginForANewerHost_IsExplained()
    {
        var folder = new PluginFolder();
        folder.Add("Newer", () => new FakePlugin { Info = Info("newer") with { MinimumHostVersion = new Version(999, 0) } });

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Contains("需要更新主程式", Problem(manager, "Newer"));
    }

    [Fact]
    public void ManifestWithAnotherId_IsNotLoaded()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        WriteManifest(folder, "DemoPlugin", new PluginManifest("DemoPlugin", "other", "示範插件", new(0, 1, 0), new(0, 1, 0)).ToJson());

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Equal("插件檔寫的識別碼和插件本身不同", Problem(manager, "DemoPlugin"));
    }

    [Fact]
    public void FolderWithoutManifest_StillLoads()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal("demo", Assert.Single(manager.Plugins).ConnectionId);
        Assert.Empty(manager.Broken);
    }

    [Fact]
    public void UnreadableManifest_IsListedWithAReason()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin();
        WriteManifest(folder, "DemoPlugin", "{ 這不是 JSON");

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Equal("插件資料夾「DemoPlugin」沒有載入：讀不了說明檔，詳細內容在 log。", Problem(manager, "DemoPlugin"));
        Assert.Contains("這不是 Desk Notifier 的插件檔", LogText);
    }

    [Fact]
    public void UnreadableManifest_CleansTheFolderNameInTheReason()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin($"Demo{Invisible}Plugin");
        WriteManifest(folder, $"Demo{Invisible}Plugin", "{ 這不是 JSON");

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal("插件資料夾「DemoPlugin」沒有載入：讀不了說明檔，詳細內容在 log。", Assert.Single(manager.Broken).Problem);

        // FileLog 把寬度是 0 的空白原樣寫進檔案，出現的話代表名稱沒有先整理。比字元，依文化比較的話它在哪裡都「找得到」
        Assert.Contains("讀不了說明檔", LogText);
        Assert.DoesNotContain(Invisible, LogText);
    }

    // 認不得的原因不猜，請使用者看 log
    [Fact]
    public void NewVersionWithAnUnreadableManifest_FallsBack_AndPointsToTheLog()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "old");
        folder.AddDemoPlugin("DemoPlugin", "new");
        WriteManifest(folder, "new", "{ 這不是 JSON");

        var manager = Create();
        var results = manager.LoadAll([NewVersion(folder)]);

        Assert.Equal("old", Assert.Single(manager.Plugins).FolderName);
        Assert.Equal("示範插件 0.2.0 的檔案壞了，裝不上去，詳細內容在 log。現在用的是 0.1.0", Demo(manager).InstallProblem);
        Assert.Equal([new CandidateResult(NewVersion(folder), false, Demo(manager).InstallProblem, Demo(manager).Info)], results);
        Assert.Contains("這不是 Desk Notifier 的插件檔", LogText);
    }

    // 防毒軟體開著新版的檔案，使用者看得懂的原因直接寫出來
    [Fact]
    public void NewVersionThatIsLocked_FallsBack_WithTheReason()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        IReadOnlyList<CandidateResult> results;
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "old");
        folder.AddDemoPlugin("DemoPlugin", "new");
        WriteManifest(folder, "new", new PluginManifest("DemoPlugin", "demo", "示範插件", new(0, 2, 0), new(0, 1, 0)).ToJson());

        var manager = Create();
        using (new FileStream(Path.Combine(folder.Path, "new", PluginManifest.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
            results = manager.LoadAll([NewVersion(folder)]);

        Assert.Equal("old", Assert.Single(manager.Plugins).FolderName);
        Assert.Equal(
            "示範插件 0.2.0 沒有裝上去：檔案被其他程式使用中，可能是防毒軟體。現在用的是 0.1.0，要更新請再從檔案安裝一次",
            Demo(manager).InstallProblem);
        // 插件更新要接在「0.2.0 裝不上去：」後面，所以另外給短的原因
        Assert.Equal("檔案被其他程式使用中，可能是防毒軟體", Assert.Single(results).Reason);
    }

    [Fact]
    public void NewVersionThatLoads_IsUsed()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "old");
        folder.AddDemoPlugin("DemoPlugin", "new");

        var manager = Create();
        var results = manager.LoadAll([NewVersion(folder)]);

        Assert.Equal("new", Assert.Single(manager.Plugins).FolderName);
        Assert.Null(Demo(manager).InstallProblem);
        Assert.Equal([new CandidateResult(NewVersion(folder), true, null, Demo(manager).Info)], results);
    }

    // 兩份都載入不了的話，列在沒有載入的清單。先寫新版沒有裝上去，使用者才知道要再裝一次，再寫舊版的原因
    [Fact]
    public void BothVersionsThatDoNotLoad_AreBroken_WithBothProblems()
    {
        var folder = new PluginFolder();
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("舊版壞了"), "old");
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("新版壞了"), "new");

        var manager = Create();
        var result = Assert.Single(manager.LoadAll([NewVersion(folder)]));

        Assert.Empty(manager.Plugins);
        var broken = Assert.Single(manager.Broken);
        Assert.Equal("示範插件", broken.Name);
        Assert.Matches("^示範插件 0\\.2\\.0 沒有裝上去：[^「]*新版壞了.*。要更新請再從檔案安裝一次。插件資料夾「old」沒有載入：.*舊版壞了", broken.Problem);
        Assert.False(result.FirstLoaded);
        Assert.Null(result.Loaded);
        Assert.StartsWith("示範插件 0.2.0 沒有裝上去：", result.Problem);
        Assert.Contains("新版壞了", result.Reason);
    }

    // .NET 的訊息是英文，還有完整路徑和 32 個亂碼的資料夾名稱，只寫進 log。畫面上只講 DeskKit 的中文原因
    [Fact]
    public void NewVersionWithABrokenFile_FallsBack_WithOnlyTheChineseReason()
    {
        var folder = new PluginFolder();
        var (old, next) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        folder.AddDemoPlugin("DemoPlugin", old);
        folder.AddDemoPlugin("DemoPlugin", next);
        File.WriteAllText(Path.Combine(folder.Path, next, "DemoPlugin.dll"), "這不是 DLL");

        var manager = Create();
        manager.LoadAll([NewVersion(folder, next, old)]);

        Assert.Equal(old, Assert.Single(manager.Plugins).FolderName);
        Assert.Equal(
            "示範插件 0.2.0 沒有裝上去：讀不了主檔「DemoPlugin.dll」，可能不是 .NET 函式庫、檔案壞了，或被別的程式鎖住。現在用的是 0.1.0，要更新請再從檔案安裝一次",
            Demo(manager).InstallProblem);
        AssertPlainReason(Demo(manager).InstallProblem!, old, next);
        Assert.Contains(nameof(BadImageFormatException), LogText);
        Assert.Contains(Path.Combine(folder.Path, next, "DemoPlugin.dll"), LogText);
    }

    // 新舊版都壞了，新版那句不能讀起來像沒裝過
    [Fact]
    public void BothVersionsWithBrokenFiles_AreBroken_WithOnlyTheChineseReasons()
    {
        var folder = new PluginFolder();
        var (old, next) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        folder.AddDemoPlugin("DemoPlugin", old);
        folder.AddDemoPlugin("DemoPlugin", next);
        File.WriteAllText(Path.Combine(folder.Path, old, "DemoPlugin.dll"), "這不是 DLL");
        File.WriteAllText(Path.Combine(folder.Path, next, "DemoPlugin.dll"), "這不是 DLL");

        var manager = Create();
        manager.LoadAll([NewVersion(folder, next, old)]);

        Assert.Empty(manager.Plugins);
        var broken = Assert.Single(manager.Broken);
        Assert.Equal(
            "示範插件 0.2.0 沒有裝上去：讀不了主檔「DemoPlugin.dll」，可能不是 .NET 函式庫、檔案壞了，或被別的程式鎖住。要更新請再從檔案安裝一次。"
            + "讀不了主檔「DemoPlugin.dll」，可能不是 .NET 函式庫、檔案壞了，或被別的程式鎖住。",
            broken.Problem);
        AssertPlainReason(broken.Problem, old, next);
    }

    // 插件自己丟的訊息照樣顯示。結尾是半形句點的話，不能變成「.。」
    [Fact]
    public void NewVersionThatThrows_KeepsThePluginsMessage_WithoutADoubledPeriod()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "old");
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("Broken constructor."), "new");

        var manager = Create();
        manager.LoadAll([NewVersion(folder)]);

        Assert.Equal(
            "示範插件 0.2.0 沒有裝上去：建立 DemoPlugin.Plugin 的時候丟出例外：Broken constructor。現在用的是 0.1.0，要更新請再從檔案安裝一次",
            Demo(manager).InstallProblem);
    }

    // 兩份都載入失敗時，Commit 之後 plugins.json 還記著的是舊版，那一列的資料夾要指到舊版，移除才找得到紀錄
    [Fact]
    public void NewAndOldVersionBothThrow_BrokenFolderIsTheOldCopy()
    {
        var folder = new PluginFolder();
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("舊版壞了"), "old");
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("新版壞了"), "new");

        var manager = Create();
        manager.LoadAll([NewVersion(folder)]);

        var broken = Assert.Single(manager.Broken);
        Assert.Equal(("old", "demo"), (broken.Folder, broken.Id));
    }

    // 不知道舊版是哪一版的話（手動放的插件沒有寫版本），不寫「現在用的是…」
    [Fact]
    public void NewVersionThatIsLocked_FallsBack_WithoutTheOldVersion_WhenItIsUnknown()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "old");
        folder.AddDemoPlugin("DemoPlugin", "new");
        WriteManifest(folder, "new", new PluginManifest("DemoPlugin", "demo", "示範插件", new(0, 2, 0), new(0, 1, 0)).ToJson());

        var manager = Create();
        using (new FileStream(Path.Combine(folder.Path, "new", PluginManifest.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
            manager.LoadAll([NewVersion(folder) with { FallbackVersion = null }]);

        Assert.Equal("old", Assert.Single(manager.Plugins).FolderName);
        Assert.Equal("示範插件 0.2.0 沒有裝上去：檔案被其他程式使用中，可能是防毒軟體。要更新請再從檔案安裝一次", Demo(manager).InstallProblem);
    }

    [Fact]
    public void NewVersionWithAnUnreadableManifest_FallsBack_WithoutTheOldVersion_WhenItIsUnknown()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "old");
        folder.AddDemoPlugin("DemoPlugin", "new");
        WriteManifest(folder, "new", "{ 這不是 JSON");

        var manager = Create();
        manager.LoadAll([NewVersion(folder) with { FallbackVersion = null }]);

        Assert.Equal("old", Assert.Single(manager.Plugins).FolderName);
        Assert.Equal("示範插件 0.2.0 的檔案壞了，裝不上去，詳細內容在 log", Demo(manager).InstallProblem);
    }

    // 從插件檔裝的資料夾名稱是 32 個亂碼，使用者看不懂，原因裡不寫
    [Fact]
    public void InstalledFolderThatDoesNotLoad_IsBroken_WithoutTheFolderName()
    {
        var folder = new PluginFolder();
        var installed = Guid.NewGuid().ToString("N");
        folder.Add("DemoPlugin", () => throw new InvalidOperationException("建構式壞了"), installed);

        var manager = Create();
        manager.LoadAll([new PluginCandidate(new(Path.Combine(folder.Path, installed), "DemoPlugin"), null, "demo", "示範插件", null, null)]);

        var broken = Assert.Single(manager.Broken);
        Assert.Equal("示範插件", broken.Name);
        Assert.Contains("建構式壞了", broken.Problem);
        Assert.DoesNotContain(installed, broken.Problem);
        Assert.DoesNotContain("插件資料夾「", broken.Problem);
    }

    // macOS 的資料夾名稱可以有「:」，DeskKit 不收這種主檔名稱。只有這個插件載入失敗，其他的照樣載入
    [Fact]
    public void MainNameThatDeskKitRejects_IsBroken_AndOthersStillLoad()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoPlugin", "bad");
        folder.AddDemoPlugin("DemoPlugin", "good");

        var manager = Create();
        manager.LoadAll(
        [
            new PluginCandidate(new(Path.Combine(folder.Path, "bad"), "a:DemoPlugin"), null, null, "bad", null, null),
            new PluginCandidate(new(Path.Combine(folder.Path, "good"), "DemoPlugin"), null, null, "good", null, null),
        ]);

        Assert.Equal("good", Assert.Single(manager.Plugins).FolderName);
        Assert.Equal("插件資料夾「bad」沒有載入：主檔名稱只能是檔名，不能有路徑。", Problem(manager, "bad"));
    }

    [Fact]
    public void Entry_KnowsItsFolderName()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("MyDemo");
        WriteManifest(folder, "MyDemo", new PluginManifest("MyDemo", "demo", "示範插件", new(0, 1, 0), new(0, 1, 0)).ToJson());

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal("MyDemo", Assert.Single(manager.Plugins).FolderName);
        Assert.Empty(manager.Broken);
    }

    [Fact]
    public void PluginUsingANewerContract_MentionsUpdatingTheHost()
    {
        var folder = new PluginFolder();
        folder.Add("NewMethod", () => throw new MissingMethodException("IPluginContext", "ShowProgress"));
        folder.Add("NewType", () => new ThrowingPlugin(new TypeLoadException("找不到 DeskNotifier.PluginSdk.ProgressReport")));
        folder.Add("OldContract", () => new ThrowingPlugin(new InvalidOperationException("一般的錯誤")));

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Contains("可能要更新主程式", Problem(manager, "NewMethod"));
        Assert.Contains("可能要更新主程式", Problem(manager, "NewType"));
        Assert.DoesNotContain("更新主程式", Problem(manager, "OldContract"));
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("A")]
    [InlineData("")]
    public void PluginWithABadId_IsNotLoaded(string id)
    {
        var folder = new PluginFolder();
        folder.Add("Bad", () => new FakePlugin { Info = Info(id) });

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Empty(manager.Plugins);
        Assert.Contains("插件的識別碼格式不對", Problem(manager, "Bad"));
    }

    [Fact]
    public void SameIdTwice_KeepsTheFirst()
    {
        var folder = new PluginFolder();
        folder.Add("First", () => new FakePlugin { Info = Info("same", "第一個") });
        folder.Add("Second", () => new FakePlugin { Info = Info("same", "第二個") });

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal("第一個", Assert.Single(manager.Plugins).Plugin.Info.Name);
        Assert.Contains("和另一個插件重複", Problem(manager, "Second"));
    }

    [Fact]
    public async Task Save_StoresSecretsOutsideTheSettingsFile()
    {
        var manager = LoadDemo();

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw")));

        var file = File.ReadAllText(SettingsPath);
        Assert.DoesNotContain("s3cret-pw", file);
        Assert.Contains("ming", file);
        var saved = Assert.Single(_settings.Current.Connections);
        Assert.Equal(("demo", "demo", false), (saved.ConnectionId, saved.PluginId, saved.IsEnabled));
        Assert.False(saved.Values.ContainsKey("password"));
        Assert.Equal("s3cret-pw", _secrets.Read(DemoSecretName(manager, DemoValues())!));

        var demo = Demo(manager);
        Assert.Equal("ming", demo.Values["account"]);
        Assert.True(demo.HasSecret("password", demo.Values));
        Assert.False(demo.HasSecret("token", demo.Values));
    }

    [Fact]
    public async Task Save_WithProblems_ChangesNothing()
    {
        var manager = LoadDemo();
        var before = Demo(manager).Values;

        var problems = await manager.SaveAsync("demo", DemoValues(server: "http://demo.example.com", account: ""), Password("s3cret-pw"));

        Assert.Equal(["server", "account"], problems.Select(p => p.FieldKey));
        Assert.Equal("還沒填", problems[1].Message);
        Assert.False(File.Exists(SettingsPath));
        Assert.Empty(_secrets.Names);
        Assert.Same(before, Demo(manager).Values);
    }

    [Fact]
    public async Task Save_KeepsTheOldPassword_WhenNothingWasTyped()
    {
        var manager = LoadDemo();
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw")));

        var changed = DemoValues();
        changed["direct"] = "false";
        Assert.Empty(await manager.SaveAsync("demo", changed, new Dictionary<string, string>()));

        Assert.Equal("false", _settings.Current.Connections.Single().Values["direct"]);
        Assert.Equal("s3cret-pw", _secrets.Read(DemoSecretName(manager, changed)!));
        Assert.True(Demo(manager).HasSecret("password", Demo(manager).Values));
    }

    [Fact]
    public void ReadChangedHere_GoesToThatConnection()
    {
        var manager = LoadDemo();
        _center.Publish("demo", "示範插件", new NotificationItem("demo-1", "標題", "內文", DateTimeOffset.UtcNow, new Uri("https://example.com/1"), new NotificationKind("demo", "示範"), false));
        _center.Publish("other", "別的", new NotificationItem("x-1", "標題", "內文", DateTimeOffset.UtcNow, new Uri("https://example.com/1"), new NotificationKind("demo", "示範"), false));

        _center.MarkAllRead(_center.Inbox);

        Assert.Equal([new ReadChange("demo-1", true)], Demo(manager).Sync.Read.Pending);
    }

    // 停用很久之後再啟用，不能把當時標的已讀、未讀同步出去，Mattermost 標成未讀會讓之後的訊息全部變回未讀
    [Fact]
    public async Task ReadChangedHere_WhileDisabled_IsNotKept()
    {
        var manager = LoadDemo();
        await manager.SetEnabledAsync("demo", false);
        _center.Publish("demo", "示範插件", new NotificationItem("demo-1", "標題", "內文", DateTimeOffset.UtcNow, new Uri("https://example.com/1"), new NotificationKind("demo", "示範"), false));

        _center.MarkAllRead(_center.Inbox);

        Assert.Empty(Demo(manager).Sync.Read.Pending);
    }

    [Fact]
    public async Task Disable_DropsReadChangesNotSentYet()
    {
        var manager = LoadDemo();
        _center.Publish("demo", "示範插件", new NotificationItem("demo-1", "標題", "內文", DateTimeOffset.UtcNow, new Uri("https://example.com/1"), new NotificationKind("demo", "示範"), false));
        _center.MarkAllRead(_center.Inbox);
        Assert.Single(Demo(manager).Sync.Read.Pending);

        await manager.SetEnabledAsync("demo", false);

        Assert.Empty(Demo(manager).Sync.Read.Pending);
    }

    [Fact]
    public async Task TrashChangedHere_GoesToThatConnection_AndIsDroppedWhenDisabled()
    {
        var manager = LoadDemo();
        void PublishDemo(string id) => _center.Publish("demo", "示範插件", new NotificationItem(id, "標題", "內文", DateTimeOffset.UtcNow, new Uri("https://example.com/1"), new NotificationKind("demo", "示範"), false));
        PublishDemo("demo-1");
        _center.Publish("other", "別的", new NotificationItem("x-1", "標題", "內文", DateTimeOffset.UtcNow, new Uri("https://example.com/1"), new NotificationKind("demo", "示範"), false));

        _center.MoveToTrash(_center.Inbox);
        Assert.Equal([new TrashChange("demo-1", true)], Demo(manager).Sync.Trash.Pending);

        await manager.SetEnabledAsync("demo", false);
        Assert.Empty(Demo(manager).Sync.Trash.Pending);

        // 停用中刪的不留，之後再啟用時不能突然開始搬
        PublishDemo("demo-2");
        _center.MoveToTrash("demo", "demo-2");
        Assert.Empty(Demo(manager).Sync.Trash.Pending);
    }

    [Fact]
    public async Task ChangingServerOrAccount_StartsFromNow()
    {
        var manager = LoadDemo();
        await StartDemoAsync(manager, "catch-up");
        await Eventually.Until(() => _center.UnreadCount == 7);
        _center.MarkAllRead(_center.Inbox);
        await Eventually.Until(() => DemoCheckpointText() == "7");

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(account: "hua", scenario: "catch-up"), Password("another-pw")));

        // checkpoint 不在了，所以從 1 開始編號；通知中心忘了舊的 Id，所以一樣的 Id 又出現在清單
        await Eventually.Until(() => _center.UnreadCount == 7);
        Assert.Equal(Enumerable.Range(1, 7).Select(n => $"demo-{n}").Order(), _center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id).Order());
    }

    // 紀錄還在的話，新的帳號會從舊的帳號看到的位置接著看，所以刪不掉就什麼都不存
    [Fact]
    public async Task ChangingAccount_CheckpointThatCannotBeDeleted_SaysWhy_AndKeepsRunning()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而刪不掉");
        var manager = LoadDemo();
        await StartDemoAsync(manager, "catch-up");
        await Eventually.Until(() => DemoCheckpointText() == "7");

        IReadOnlyList<FieldProblem> problems;
        using (new FileStream(DemoCheckpoint, FileMode.Open, FileAccess.Read, FileShare.Read))
            problems = await manager.SaveAsync("demo", DemoValues(account: "hua", scenario: "catch-up"), Password("another-pw"));

        Assert.Equal("沒有全部存好。「上次看到哪裡」的紀錄刪不掉，可能有別的程式正開著，請再按一次儲存。", Assert.Single(problems).Message);
        Assert.Equal("ming", Demo(manager).Values["account"]);
        await Eventually.Until(() => Demo(manager).State.Condition == PluginCondition.Ok);
    }

    [Fact]
    public async Task ChangingOtherFields_KeepsTheCheckpoint()
    {
        var manager = LoadDemo();
        await StartDemoAsync(manager, "catch-up");
        await Eventually.Until(() => _center.UnreadCount == 7);
        _center.MarkAllRead(_center.Inbox);

        var changed = DemoValues(scenario: "catch-up");
        changed["direct"] = "false";
        Assert.Empty(await manager.SaveAsync("demo", changed, new Dictionary<string, string>()));

        // 接著上次的位置，所以是 8 到 14，而且沒有忘記收過的 Id
        await Eventually.Until(() => _center.UnreadCount == 7);
        Assert.Equal(Enumerable.Range(8, 7).Select(n => $"demo-{n}").Order(), _center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id).Order());
        await Eventually.Until(() => DemoCheckpointText() == "14");
    }

    [Fact]
    public async Task Save_RestartsARunningPlugin()
    {
        var plugin = new FakePlugin { Info = Info("note"), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        Assert.Empty(await manager.SaveAsync("note", new Dictionary<string, string> { ["note"] = "a" }, new Dictionary<string, string>()));
        await manager.SetEnabledAsync("note", true);
        var first = await plugin.NextRunAsync();
        Assert.Equal("a", first.Context.Values.Text("note"));

        Assert.Empty(await manager.SaveAsync("note", new Dictionary<string, string> { ["note"] = "b" }, new Dictionary<string, string>()));

        var second = await plugin.NextRunAsync();
        Assert.Equal("b", second.Context.Values.Text("note"));
        Assert.True(first.Token.IsCancellationRequested);
        Assert.Equal(1, plugin.MostAtOnce);
    }

    [Fact]
    public async Task StartingSeveralConnections_GivesOneCatchUpToast()
    {
        // 慢的那一組要讀密碼才能開始，讀密碼的時候卡住，就是連得比較慢
        SettingField[] slowFields = [new("password", "密碼", FieldKind.Secret) { IsRequired = true }];
        var fast = new FakePlugin { Info = Info("fast", "快的") };
        var slow = new FakePlugin { Info = Info("slow", "慢的"), Fields = slowFields };
        var folder = new PluginFolder();
        folder.Add("Fast", () => fast);
        folder.Add("Slow", () => slow);
        var noValues = new Dictionary<string, string>();
        _secrets.Write(SecretNames.ForConnection("slow", "password", slowFields, noValues)!, "slow-pw");
        _settings.Update(s => s with { Connections = [new("fast", "fast", true, noValues), new("slow", "slow", true, noValues)] });
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        // StartEnabled 先讀一次，確認存過密碼才啟動
        _secrets.Hold("connection/slow/", allowedReads: 1);
        manager.StartEnabled();
        await CatchUpAsync(fast, "fast-1");
        Assert.Empty(_toasts.Visible);
        _time.Advance(TimeSpan.FromSeconds(5));
        _secrets.Release();
        await CatchUpAsync(slow, "slow-1");

        Assert.Equal("catch-up", Assert.Single(_toasts.Visible).Id);
        Assert.Equal(1, _toasts.ShownCount);

        // 電腦醒來，兩組都重新連線
        _secrets.Hold("connection/slow/");
        manager.ReconnectAll();
        await CatchUpAsync(fast, "fast-2");
        Assert.Equal(1, _toasts.ShownCount);
        _time.Advance(TimeSpan.FromSeconds(5));
        _secrets.Release();
        await CatchUpAsync(slow, "slow-2");

        Assert.Equal(2, _toasts.ShownCount);
        Assert.Equal("你不在時有 2 封新信", Assert.Single(_toasts.Visible).Body);
    }

    [Fact]
    public async Task Refresh_AsksEveryConnection_AndSaysWhichWereNotChecked()
    {
        var (mail, chat, off) = (new FakePlugin { Info = Info("mail", "信箱") }, new FakePlugin { Info = Info("chat", "聊天") }, new FakePlugin { Info = Info("off", "停用的") });
        var folder = new PluginFolder();
        folder.Add("Mail", () => mail);
        folder.Add("Chat", () => chat);
        folder.Add("Off", () => off);
        var noValues = new Dictionary<string, string>();
        _settings.Update(s => s with { Connections = [new("mail", "mail", true, noValues), new("chat", "chat", true, noValues), new("off", "off", false, noValues)] });
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        manager.StartEnabled();
        await CatchUpAsync(chat, "chat-1");
        var run = await mail.NextRunAsync();
        run.Context.ReportConnected();
        run.Context.CatchUpFinished();
        await Eventually.Until(() => manager.Plugins.Count(p => p.State.Condition == PluginCondition.Ok) == 2);
        var refreshes = run.Context.RefreshRequests;

        // 聊天沒有讀通道，不會處理，當成檢查過了
        var refreshing = manager.RefreshAsync();
        await refreshes.ReadAsync(TestToken).AsTask().WaitAsync(Patience, TestToken);
        Assert.False(refreshing.IsCompleted);

        // 還沒檢查完又按，不會再送一次
        var again = manager.RefreshAsync(["mail"]);
        run.Context.Publish(NewItem("mail-9"));
        run.Context.RefreshFinished();
        Assert.Equal(
            [("聊天", null), ("信箱", null), ("停用的", "已停用")],
            (await refreshing.WaitAsync(Patience, TestToken)).Select(r => (r.Plugin.DisplayName, r.Problem)).OrderBy(r => r.Problem).ThenByDescending(r => r.DisplayName == "聊天"));
        Assert.Null(Assert.Single(await again.WaitAsync(Patience, TestToken)).Problem);
        Assert.Contains(_center.Inbox, i => i.Item.Id == "mail-9");

        // 剛檢查完也不再送，過 5 秒才會
        Assert.Null(Assert.Single(await manager.RefreshAsync(["mail"]).WaitAsync(Patience, TestToken)).Problem);
        Assert.False(refreshes.TryRead(out _));
        _time.Advance(TimeSpan.FromSeconds(5));
        var late = manager.RefreshAsync(["mail"]);
        await refreshes.ReadAsync(TestToken).AsTask().WaitAsync(Patience, TestToken);

        // 一直不回答，1 分鐘就不等了
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("還沒有回應", Assert.Single(await late.WaitAsync(Patience, TestToken)).Problem);
        Assert.Empty(await manager.RefreshAsync(["沒有這一組"]));
    }

    // 剛才連不上，改好網址儲存之後馬上再按，要真的去檢查
    [Fact]
    public async Task Refresh_AfterSavingNewSettings_ChecksAgain()
    {
        var plugin = new FakePlugin { Info = Info("note"), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        Assert.Empty(await manager.SaveAsync("note", new Dictionary<string, string> { ["note"] = "a" }, new Dictionary<string, string>()));
        await manager.SetEnabledAsync("note", true);
        await CheckAsync();

        Assert.Empty(await manager.SaveAsync("note", new Dictionary<string, string> { ["note"] = "b" }, new Dictionary<string, string>()));
        await CheckAsync();

        // 每一次執行都要收到要求
        async Task CheckAsync()
        {
            var run = await plugin.NextRunAsync();
            var refreshes = run.Context.RefreshRequests;
            run.Context.ReportConnected();
            run.Context.CatchUpFinished();
            await Eventually.Until(() => manager.Plugins[0].State.Condition == PluginCondition.Ok);
            var refreshing = manager.RefreshAsync();
            await refreshes.ReadAsync(TestToken).AsTask().WaitAsync(Patience, TestToken);
            run.Context.RefreshFinished();
            Assert.Null(Assert.Single(await refreshing.WaitAsync(Patience, TestToken)).Problem);
        }
    }

    // 移除的連線再加回來是新的，不能跑進以前的群組
    [Fact]
    public async Task RemovedConnection_IsAlsoTakenOutOfTheSidebar()
    {
        var folder = new PluginFolder();
        folder.Add("Note", () => new FakePlugin { Info = Info("note"), Fields = NoteFields });
        folder.Add("Chat", () => new FakePlugin { Info = Info("chat") });
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        var second = await manager.AddConnectionAsync("note");
        _settings.Update(s => s with { NavGroups = [new("group:a", "工作", ["chat", second]), new("group:b", "只有一個", ["note"])], NavOrder = ["group:b", "group:a"] });

        await manager.ForgetConnectionAsync(second);
        Assert.Equal(["chat"], Assert.Single(_settings.Current.NavGroups, g => g.Id == "group:a").Connections);

        await manager.ForgetPluginAsync("note");
        Assert.Equal("group:a", Assert.Single(_settings.Current.NavGroups).Id);
        Assert.Equal(["group:a"], _settings.Current.NavOrder);
    }

    [Fact]
    public async Task EnabledPluginWithoutItsPassword_AsksToSignIn_WithoutRunning()
    {
        _settings.Update(s => s with { Connections = [new("demo", "demo", true, DemoValues())] });
        var manager = LoadDemo();

        manager.StartEnabled();

        Assert.Equal(new PluginState(PluginCondition.SignInNeeded, "還沒輸入密碼"), Demo(manager).State);
        Assert.Equal("示範插件 需要重新登入", Assert.Single(_toasts.Visible).Title);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestToken);
        Assert.False(File.Exists(DemoCheckpoint));
        Assert.Equal(PluginCondition.SignInNeeded, Demo(manager).State.Condition);
    }

    [Fact]
    public async Task DisabledPlugin_IsNotStarted_AfterRestart()
    {
        var plugin = new FakePlugin { Info = Info("note"), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var first = Create();
        first.LoadAll(PluginFolder.Candidates(folder.Path));
        Assert.Empty(await first.SaveAsync("note", new Dictionary<string, string> { ["note"] = "a" }, new Dictionary<string, string>()));
        await first.SetEnabledAsync("note", true);
        var run = await plugin.NextRunAsync();

        await first.SetEnabledAsync("note", false);
        Assert.True(run.Token.IsCancellationRequested);
        Assert.Equal(PluginCondition.Disabled, first.Plugins.Single().State.Condition);
        await first.DisposeAsync();

        _settings = OpenSettings();
        var second = Create();
        second.LoadAll(PluginFolder.Candidates(folder.Path));
        second.StartEnabled();

        Assert.False(_settings.Current.Connections.Single().IsEnabled);
        Assert.Equal(PluginCondition.Disabled, second.Plugins.Single().State.Condition);
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task Test_UsesUnsavedValues_AndSavesNothing()
    {
        var manager = LoadDemo();

        Assert.Null(await manager.TestAsync("demo", DemoValues(), Password("typed-pw"), TestToken));
        var reason = await manager.TestAsync("demo", DemoValues(scenario: "sign-in"), Password("typed-pw"), TestToken);

        Assert.Equal("帳號或密碼錯誤", reason);
        Assert.False(File.Exists(SettingsPath));
        Assert.Empty(_secrets.Names);
        Assert.Equal("normal", Demo(manager).Values["scenario"]);
    }

    [Fact]
    public async Task Test_ThatCrashes_ShowsAGeneralMessage()
    {
        var manager = LoadDemo();

        var reason = await manager.TestAsync("demo", DemoValues(scenario: "crash"), Password("typed-pw"), TestToken);

        Assert.Equal("插件發生錯誤，詳細內容在 log", reason);
        Assert.Contains("示範插件故意出錯", LogText);
        Assert.DoesNotContain("typed-pw", LogText);
    }

    [Fact]
    public async Task Test_ThatHangs_EndsAfter30Seconds()
    {
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plugin = new FakePlugin
        {
            Info = Info("hangs"),
            Test = (_, _) =>
            {
                called.TrySetResult();
                return hanging.Task;
            },
        };
        var folder = new PluginFolder();
        folder.Add("Hangs", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        var testing = manager.TestAsync("hangs", new Dictionary<string, string>(), new Dictionary<string, string>(), TestToken);
        await called.Task.WaitAsync(Patience, TestToken);
        _time.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestToken);
        Assert.False(testing.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("等太久沒有回應", await testing.WaitAsync(Patience, TestToken));

        // 一直卡著的話，關掉插件時會真的等它 10 秒
        hanging.SetResult();
    }

    // 例如插件用了同步的 HttpClient.Send。設定畫面在畫面執行緒上呼叫，卡住的話整個視窗都不會動
    [Theory]
    [InlineData("test")]
    [InlineData("choices")]
    public async Task PluginThatBlocks_EndsAfter30Seconds_WithoutBlockingTheCaller(string call)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Block()
        {
            called.TrySetResult();
            released.Task.Wait(TimeSpan.FromSeconds(10));
        }

        var plugin = new FakePlugin
        {
            Info = Info("blocks"),
            Fields = [new("room", "聊天室", FieldKind.Choice) { LoadsChoices = true }],
            Test = (_, _) =>
            {
                Block();
                return Task.CompletedTask;
            },
            Choices = (_, _, _) =>
            {
                Block();
                return Task.FromResult<IReadOnlyList<FieldChoice>>([]);
            },
        };
        var folder = new PluginFolder();
        folder.Add("Blocks", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        var noValues = new Dictionary<string, string>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var calling = call == "test"
            ? manager.TestAsync("blocks", noValues, noValues, TestToken)
            : ProblemOf(manager.LoadChoicesAsync("blocks", "room", noValues, noValues, TestToken));
        var returnedAfter = watch.Elapsed;
        try
        {
            Assert.True(returnedAfter < TimeSpan.FromSeconds(5), $"呼叫的執行緒被插件卡住 {returnedAfter}。");
            await called.Task.WaitAsync(Patience, TestToken);
            _time.Advance(TimeSpan.FromSeconds(29));
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestToken);
            Assert.False(calling.IsCompleted);
            _time.Advance(TimeSpan.FromSeconds(1));

            Assert.Equal("等太久沒有回應", await calling.WaitAsync(Patience, TestToken));
        }
        finally
        {
            released.TrySetResult();
        }
    }

    [Fact]
    public async Task TextsFromAPlugin_AreCleaned()
    {
        var plugin = new FakePlugin
        {
            Info = Info("tricky", name: $"假{Bidi}插件\n") with { Description = $"說{Bidi}明\r\n第二行" },
            Fields =
            [
                new("note", $"備{Bidi}註\n", FieldKind.Text) { Help = $"說\u0007明{Bidi}" },
                new("color", "顏色", FieldKind.Choice) { Choices = [new("red", $"紅{Bidi}色\t")] },
                new("room", "聊天室", FieldKind.Choice) { LoadsChoices = true },
            ],
            Test = (_, _) => throw new PluginSignInException($"帳號{Bidi}錯誤\n請重試"),
        };
        var folder = new PluginFolder();
        folder.Add("Tricky", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        var entry = Assert.Single(manager.Plugins);
        var values = new Dictionary<string, string> { ["note"] = "x", ["color"] = "red", ["room"] = "r1" };

        Assert.Equal("假插件", entry.Info.Name);
        Assert.Equal("說明 第二行", entry.Info.Description);
        Assert.Equal("tricky", entry.Info.Id);
        Assert.Equal(["備註", "顏色", "聊天室"], entry.Fields.Select(f => f.Label));
        Assert.Equal("說明", entry.Fields[0].Help);
        Assert.Equal([new FieldChoice("red", "紅色")], entry.Fields[1].Choices);

        Assert.Equal("帳號錯誤 請重試", await manager.TestAsync("tricky", values, Password("pw"), TestToken));

        plugin.Choices = (_, _, _) => throw new PluginUnreachableException($"連{Bidi}不到\n伺服器");
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.LoadChoicesAsync("tricky", "room", values, Password("pw"), TestToken));
        Assert.Equal("連不到 伺服器", failed.Message);

        plugin.Choices = (_, _, _) => Task.FromResult<IReadOnlyList<FieldChoice>>([new("r1", $"大{Bidi}廳\n")]);
        var loaded = await manager.LoadChoicesAsync("tricky", "room", values, Password("pw"), TestToken);
        Assert.Equal([new FieldChoice("r1", "大廳")], loaded);

        Assert.Empty(await manager.SaveAsync("tricky", values, Password("pw")));
        Assert.Equal([new FieldChoice("r1", "大廳")], _settings.Current.Connections.Single().KnownChoices["room"]);
    }

    [Fact]
    public async Task LoadFile_UsesTheSavedSettings_AndReportsProblems()
    {
        var plugin = new FakePlugin
        {
            Info = Info("files"), Fields = NoteWithPasswordFields,
            File = async (reference, values, to, ct) =>
            {
                if (reference == "gone") return false;
                if (reference == "offline") throw new PluginUnreachableException("連不到");
                if (reference == "broken") throw new InvalidOperationException("壞了");
                await to.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"{reference} {values.Text("note")} {values.Secret("password")}"), ct);
                return true;
            },
        };
        var manager = LoadOne("Files", plugin);
        await manager.SaveAsync("files", new Dictionary<string, string> { ["note"] = "備註" }, Password("pw"));
        using var file = new MemoryStream();

        // 停用的也可以下載以前的通知裡的檔案
        Assert.Null(await manager.LoadFileAsync("files", "a", file, TestToken));
        Assert.Equal("a 備註 pw", System.Text.Encoding.UTF8.GetString(file.ToArray()));
        Assert.Equal("檔案不見了，或沒有權限下載", await manager.LoadFileAsync("files", "gone", Stream.Null, TestToken));
        Assert.Equal("連不到", await manager.LoadFileAsync("files", "offline", Stream.Null, TestToken));
        Assert.Equal("插件發生錯誤，詳細內容在 log", await manager.LoadFileAsync("files", "broken", Stream.Null, TestToken));
        Assert.Equal("這個插件已經移除", await manager.LoadFileAsync("other", "a", Stream.Null, TestToken));
        Assert.Equal((null, "檔案不見了，或不能顯示"), await manager.LoadImageAsync("files", "a", TestToken));
        Assert.DoesNotContain("備註", LogText);
    }

    [Fact]
    public async Task LoadFile_GivesUp_WhenNothingComesFor30Seconds()
    {
        var more = new SemaphoreSlim(0);
        var plugin = new FakePlugin
        {
            Info = Info("files"),
            File = async (_, _, to, ct) =>
            {
                while (true)
                {
                    await to.WriteAsync(new byte[MediaLimits.ChunkBytes], ct);
                    await more.WaitAsync(ct);
                }
            },
        };
        var manager = LoadOne("Files", plugin);
        using var file = new MemoryStream();
        var loading = manager.LoadFileAsync("files", "a", file, TestToken);

        // 慢，但是一直有新的資料
        for (var i = 1; i <= 3; i++)
        {
            await Eventually.Until(() => file.Length == i * (long)MediaLimits.ChunkBytes);
            _time.Advance(TimeSpan.FromSeconds(29));
            more.Release();
        }

        await Eventually.Until(() => file.Length == 4L * MediaLimits.ChunkBytes);
        Assert.False(loading.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal("等太久沒有回應", await loading.WaitAsync(Patience, TestToken));
    }

    private static FakePlugin FoldersPlugin(params FieldChoice[] choices) => new()
    {
        Info = Info("tree"),
        Fields = [new("folders", "資料夾", FieldKind.MultiChoice) { LoadsChoices = true }],
        Choices = (_, _, _) => Task.FromResult<IReadOnlyList<FieldChoice>>(choices),
    };

    private PluginManager LoadTree(FakePlugin plugin)
    {
        var folder = new PluginFolder();
        folder.Add("Tree", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        return manager;
    }

    [Fact]
    public async Task LoadedChoices_KeepTheirParent()
    {
        var manager = LoadTree(FoldersPlugin(new FieldChoice("n", "公司"), new FieldChoice("n/b", "廠商B") { Parent = "n" }));
        var none = new Dictionary<string, string>();

        var loaded = await manager.LoadChoicesAsync("tree", "folders", none, none, TestToken);

        Assert.Equal([null, "n"], loaded.Select(c => c.Parent));
    }

    [Fact]
    public async Task Saving_KeepsSelectedChoicesAndTheirAncestors()
    {
        var manager = LoadTree(FoldersPlugin(
            new FieldChoice("p", "上層"),
            new FieldChoice("p/a", "中層") { Parent = "p" },
            new FieldChoice("p/a/x", "下層") { Parent = "p/a" },
            new FieldChoice("n", "別的")));
        var none = new Dictionary<string, string>();
        await manager.LoadChoicesAsync("tree", "folders", none, none, TestToken);

        Assert.Empty(await manager.SaveAsync("tree", new Dictionary<string, string> { ["folders"] = """["p/a/x"]""" }, none));

        var choices = Assert.Single(manager.Plugins).Fields.Single().Choices;
        Assert.Equivalent(
            new[] { new FieldChoice("p/a/x", "下層") { Parent = "p/a" }, new FieldChoice("p/a", "中層") { Parent = "p" }, new FieldChoice("p", "上層") },
            choices);
        Assert.Equivalent(choices, _settings.Current.Connections.Single().KnownChoices["folders"]);
    }

    [Fact]
    public async Task Saving_StopsAtACycleOrAMissingParent()
    {
        var manager = LoadTree(FoldersPlugin(
            new FieldChoice("a", "甲") { Parent = "b" },
            new FieldChoice("b", "乙") { Parent = "a" },
            new FieldChoice("c", "丙") { Parent = "gone" }));
        var none = new Dictionary<string, string>();
        await manager.LoadChoicesAsync("tree", "folders", none, none, TestToken);

        Assert.Empty(await manager.SaveAsync("tree", new Dictionary<string, string> { ["folders"] = """["a","c"]""" }, none));

        Assert.Equal(["a", "c", "b"], _settings.Current.Connections.Single().KnownChoices["folders"].Select(c => c.Value));
    }

    [Fact]
    public async Task Saving_WithoutLoading_KeepsTheParentsAlreadyKnown()
    {
        var stored = new ConnectionSettings("tree", "tree", false, new Dictionary<string, string> { ["folders"] = """["p/a"]""" })
        {
            KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>>
            {
                ["folders"] = [new("p/a", "中層") { Parent = "p" }, new("p", "上層")],
            },
        };
        _settings.Update(s => s with { Connections = [stored] });
        var manager = LoadTree(FoldersPlugin());

        Assert.Empty(await manager.SaveAsync("tree", new Dictionary<string, string> { ["folders"] = """["p/a"]""" }, new Dictionary<string, string>()));

        Assert.Equivalent(
            new[] { new FieldChoice("p/a", "中層") { Parent = "p" }, new FieldChoice("p", "上層") },
            _settings.Current.Connections.Single().KnownChoices["folders"]);
    }

    // 手寫的舊檔：選項還沒有 Parent
    [Fact]
    public void OldSettings_WithoutParent_StillLoad()
    {
        File.WriteAllText(SettingsPath, """
            {
              "Connections": [
                { "ConnectionId": "tree", "PluginId": "tree", "IsEnabled": false, "Values": { "folders": "[\"p\"]" },
                  "KnownChoices": { "folders": [ { "Value": "p", "Label": "上層" } ] } }
              ]
            }
            """);
        _settings = OpenSettings();
        Assert.False(_settings.WasBroken);

        var manager = LoadTree(FoldersPlugin());

        var shown = Assert.Single(Assert.Single(manager.Plugins).Fields.Single().Choices);
        Assert.Equal(("p", null), (shown.Value, shown.Parent));
    }

    // 設定檔可能被手改或被匯入的檔案換掉
    [Fact]
    public async Task NamesOfChosenOptions_FromTheSettingsFile_AreCleaned()
    {
        var stored = new ConnectionSettings("tricky", "tricky", false, new Dictionary<string, string> { ["room"] = "r9" })
        {
            KnownChoices = new Dictionary<string, IReadOnlyList<FieldChoice>> { ["room"] = [new("r9", $"假{Bidi}名\n")] },
        };
        _settings.Update(s => s with { Connections = [stored] });
        var folder = new PluginFolder();
        folder.Add("Tricky", () => new FakePlugin { Info = Info("tricky"), Fields = [new("room", "聊天室", FieldKind.Choice) { LoadsChoices = true }] });
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal([new FieldChoice("r9", "假名")], Assert.Single(manager.Plugins).Fields.Single().Choices);

        Assert.Empty(await manager.SaveAsync("tricky", new Dictionary<string, string> { ["room"] = "r9" }, new Dictionary<string, string>()));
        Assert.Equal([new FieldChoice("r9", "假名")], _settings.Current.Connections.Single().KnownChoices["room"]);
    }

    [Fact]
    public void ReasonsForBrokenPlugins_AreCleaned()
    {
        var folder = new PluginFolder();
        folder.Add("BadId", () => new FakePlugin { Info = Info($"x{Bidi}\nid") });
        folder.Add("Constructor", () => throw new InvalidOperationException($"建構{Bidi}失敗\n第二行"));
        var odd = Directory.CreateDirectory(Path.Combine(folder.Path, $"怪{Invisible}名"));
        File.WriteAllText(Path.Combine(odd.FullName, $"怪{Invisible}名.dll"), "這不是 DLL");

        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal(["BadId", "Constructor", "怪名"], manager.Broken.Select(b => b.Name).Order(StringComparer.Ordinal));
        Assert.Contains("「x id」", Problem(manager, "BadId"));
        Assert.Contains("建構失敗 第二行", Problem(manager, "Constructor"));
        Assert.All(manager.Broken, b => Assert.DoesNotMatch(@"[\p{Cc}‪-‮⁦-⁩​]", b.Name + b.Problem));
    }

    // 寫成 null 的話，JsonStore 會把設定檔當成壞掉。整個欄位不見才會讀成 null
    [Fact]
    public async Task ConnectionWithoutValues_InTheSettingsFile_UsesTheDefaults()
    {
        _settings.Update(s => s with { Connections = [new("demo", "demo", true, new Dictionary<string, string>())] });
        var file = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        var connection = Property(file, "Connections").AsArray().Single()!.AsObject();
        connection.Remove(Name(connection, "Values"));
        File.WriteAllText(SettingsPath, file.ToJsonString());
        _settings = OpenSettings();
        Assert.Null(_settings.Current.Connections.Single().Values);

        var manager = LoadDemo();
        manager.StartEnabled();

        Assert.Equal("https://demo.example.com", Demo(manager).Values["server"]);
        Assert.Equal(new PluginState(PluginCondition.Stopped, "設定還沒填好"), Demo(manager).State);
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw")));
        Assert.Equal("ming", _settings.Current.Connections.Single().Values["account"]);

        static string Name(System.Text.Json.Nodes.JsonObject json, string name) =>
            json.Select(p => p.Key).Single(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));

        static System.Text.Json.Nodes.JsonNode Property(System.Text.Json.Nodes.JsonObject json, string name) => json[Name(json, name)]!;
    }

    [Fact]
    public async Task UnsavedServer_NeverGetsTheOldPassword()
    {
        var received = new ConcurrentQueue<string?>();
        var plugin = new FakePlugin
        {
            Info = Info("chat"),
            Fields =
            [
                new("server", "伺服器", FieldKind.Url) { IsRequired = true },
                new("password", "密碼", FieldKind.Secret),
                new("room", "聊天室", FieldKind.Choice) { LoadsChoices = true },
            ],
            Test = (values, _) =>
            {
                received.Enqueue(values.Secret("password"));
                return Task.CompletedTask;
            },
            Choices = (_, values, _) =>
            {
                received.Enqueue(values.Secret("password"));
                return Task.FromResult<IReadOnlyList<FieldChoice>>([new("r1", "大廳")]);
            },
        };
        var folder = new PluginFolder();
        folder.Add("Chat", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        var saved = new Dictionary<string, string> { ["server"] = "https://chat.example.com", ["room"] = "" };
        Assert.Empty(await manager.SaveAsync("chat", saved, new Dictionary<string, string> { ["password"] = "old-pw" }));
        var moved = new Dictionary<string, string> { ["server"] = "https://evil.example.com", ["room"] = "" };
        var none = new Dictionary<string, string>();

        Assert.Null(await manager.TestAsync("chat", moved, none, TestToken));
        await manager.LoadChoicesAsync("chat", "room", moved, none, TestToken);
        Assert.Null(await manager.TestAsync("chat", saved, none, TestToken));
        await manager.LoadChoicesAsync("chat", "room", saved, none, TestToken);

        Assert.Equal(new string?[] { null, null, "old-pw", "old-pw" }, received);
    }

    [Fact]
    public async Task ChangingTheServer_DeletesTheOldPassword()
    {
        var manager = LoadDemo();
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("old-pw")));
        var oldName = DemoSecretName(manager, DemoValues())!;

        var moved = DemoValues(server: "https://chat.example.com");
        Assert.Empty(await manager.SaveAsync("demo", moved, Password("new-pw")));

        Assert.Null(_secrets.Read(oldName));
        Assert.Equal([DemoSecretName(manager, moved)!], _secrets.Names);
        Assert.Equal("new-pw", _secrets.Read(DemoSecretName(manager, moved)!));
    }

    // 密碼庫出錯時要告訴使用者密碼沒有存好，不能說已儲存
    [Fact]
    public async Task PasswordThatCannotBeWritten_IsExplained()
    {
        var manager = LoadDemo();
        _secrets.FailsToWrite = _ => true;

        var problem = Assert.Single(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw")));

        Assert.Contains("密碼存不進去，詳細內容在 log", problem.Message);
        Assert.Contains("密碼庫寫不進去", LogText);
        Assert.DoesNotContain("s3cret-pw", LogText);
    }

    // 換了伺服器，舊密碼刪不掉。新的設定還是要存好，舊密碼之後不會再拿出來用
    [Fact]
    public async Task OldPasswordThatCannotBeDeleted_DoesNotStopTheSave()
    {
        var manager = LoadDemo();
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("old-pw")));
        _secrets.FailsToDelete = _ => true;

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(server: "https://new.example.com"), Password("new-pw")));

        Assert.Equal("https://new.example.com", Demo(manager).Values["server"]);
        Assert.Contains("密碼庫刪不掉這個密碼", LogText);
    }

    [Fact]
    public async Task SaveThatFails_IsExplained_AndKeepsTheOldSettings()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var manager = LoadDemo();
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("first-pw")));
        var file = File.ReadAllText(SettingsPath);
        var other = DemoValues(account: "hua");

        // 密碼太長
        _secrets.MaxLength = 10;
        var tooLong = Assert.Single(await manager.SaveAsync("demo", other, Password("a-very-long-password")));
        Assert.Equal("", tooLong.FieldKey);
        Assert.Contains("密碼太長", tooLong.Message);
        Assert.DoesNotContain("a-very-long-password", tooLong.Message);
        Assert.Equal(file, File.ReadAllText(SettingsPath));
        _secrets.MaxLength = int.MaxValue;

        // 設定檔被別的程式鎖住
        FieldProblem locked;
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = Assert.Single(await manager.SaveAsync("demo", other, Password("locked-pw")));
        }

        Assert.Equal("", locked.FieldKey);
        Assert.Contains("設定檔", locked.Message);
        Assert.DoesNotContain("locked-pw", locked.Message);
        Assert.Equal(file, File.ReadAllText(SettingsPath));
        Assert.Equal("ming", _settings.Current.Connections.Single().Values["account"]);
        Assert.Equal("ming", Demo(manager).Values["account"]);
        Assert.Equal("first-pw", _secrets.Read(DemoSecretName(manager, DemoValues())!));
    }

    [Fact]
    public async Task NamesOfChosenOptions_SurviveARestart()
    {
        var first = LoadDemo();
        var loaded = await first.LoadChoicesAsync("demo", "channels", DemoValues(), Password("s3cret-pw"), TestToken);
        Assert.Equal(["公告", "閒聊", "問題回報"], loaded.Select(c => c.Label));

        var values = DemoValues();
        values["channels"] = """["c1","c3"]""";
        Assert.Empty(await first.SaveAsync("demo", values, Password("s3cret-pw")));
        await first.DisposeAsync();

        _settings = OpenSettings();
        var second = LoadDemo();

        var channels = Demo(second).Fields.Single(f => f.Key == "channels");
        Assert.Equal([new FieldChoice("c1", "公告"), new FieldChoice("c3", "問題回報")], channels.Choices);
    }

    [Fact]
    public async Task SetToastsMutedAsync_SavesIt_WithoutRestarting_AndSavingTheFormKeepsIt()
    {
        var manager = LoadDemo();
        manager.StartEnabled();
        await StartDemoAsync(manager, "catch-up");
        await Eventually.Until(() => manager.Plugins.Single().State.Condition == PluginCondition.Ok);
        var state = manager.Plugins.Single().State;
        var changed = 0;
        manager.Changed += () => changed++;

        await manager.SetToastsMutedAsync("demo", true);

        Assert.True(_settings.Current.Connections.Single().MuteToasts);
        Assert.True(manager.Plugins.Single().MutesToasts);
        Assert.Equal(state, manager.Plugins.Single().State);
        Assert.Equal(1, changed);

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(account: "hua", scenario: "catch-up"), Password("s3cret-pw")));
        Assert.True(_settings.Current.Connections.Single().MuteToasts);

        await manager.SetToastsMutedAsync("demo", false);
        await manager.DisposeAsync();
        _settings = OpenSettings();
        Assert.False(_settings.Current.Connections.Single().MuteToasts);
    }

    // 還沒存過的連線也能先關掉，存起來的是停用的一組
    [Fact]
    public async Task SetToastsMutedAsync_NeverSaved_SavesADisabledConnection()
    {
        var manager = LoadDemo();

        await manager.SetToastsMutedAsync("demo", true);

        var connection = Assert.Single(_settings.Current.Connections);
        Assert.Equal(("demo", false, true), (connection.ConnectionId, connection.IsEnabled, connection.MuteToasts));
        await Assert.ThrowsAsync<ArgumentException>(() => manager.SetToastsMutedAsync("nobody", true));
    }

    [Fact]
    public async Task SettingsOfAMissingPlugin_AreKept()
    {
        var mail = new ConnectionSettings("mail", "mail", true, new Dictionary<string, string> { ["server"] = "https://mail.example.com" });
        _settings.Update(s => s with { Connections = [mail] });
        var manager = LoadDemo();
        manager.StartEnabled();

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw")));
        await manager.SetEnabledAsync("demo", true);
        await manager.ReloadAsync();

        Assert.Equal(["mail", "demo"], _settings.Current.Connections.Select(c => c.ConnectionId));
        Assert.Equal("https://mail.example.com", _settings.Current.Connections[0].Values["server"]);
    }

    [Fact]
    public async Task Reload_UsesTheNewSettings_AndStartsFromNow_ForAnotherAccount()
    {
        var manager = LoadDemo();
        await StartDemoAsync(manager, "catch-up");
        await Eventually.Until(() => _center.UnreadCount == 7);
        _center.MarkAllRead(_center.Inbox);

        // 像匯入設定檔一樣：設定直接被換掉，新帳號的密碼也準備好了
        var imported = DemoValues(account: "hua", scenario: "catch-up");
        _secrets.Write(DemoSecretName(manager, imported)!, "hua-pw");
        _settings.Update(s => s with { Connections = [new("demo", "demo", true, imported)] });
        await manager.ReloadAsync();

        Assert.Equal("hua", Demo(manager).Values["account"]);
        await Eventually.Until(() => _center.UnreadCount == 7);
        Assert.Equal(Enumerable.Range(1, 7).Select(n => $"demo-{n}").Order(), _center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id).Order());
    }

    [Fact]
    public async Task DisplayName_IsThePluginsName_UntilChanged()
    {
        var manager = LoadDemo();
        Assert.Equal("示範插件", Demo(manager).DisplayName);

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw")));
        Assert.Equal("示範插件", Demo(manager).DisplayName);
        Assert.Null(_settings.Current.Connections.Single().DisplayName);

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), new Dictionary<string, string>(), "公司的聊天室"));
        Assert.Equal("公司的聊天室", Demo(manager).DisplayName);
        Assert.Equal("公司的聊天室", _settings.Current.Connections.Single().DisplayName);
        Assert.Equal("示範插件", Demo(manager).Info.Name);

        // 沒有給顯示名稱就不改
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(account: "hua"), Password("another-pw")));
        Assert.Equal("公司的聊天室", Demo(manager).DisplayName);
    }

    [Fact]
    public async Task SaveAsync_StoresTheDisplayName_CleanedAndAtMost50()
    {
        var manager = LoadDemo();
        var typed = $"{Bidi}{new string('名', 60)}";

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw"), typed));

        var stored = _settings.Current.Connections.Single().DisplayName!;
        Assert.Equal($"{new string('名', 49)}…", stored);
        Assert.Equal(stored, Demo(manager).DisplayName);
        await manager.DisposeAsync();

        // 設定檔被改過，讀出來的也要整理
        _settings.Update(s => s with { Connections = [s.Connections[0] with { DisplayName = typed }] });
        _settings = OpenSettings();
        var second = LoadDemo();
        Assert.Equal(stored, Demo(second).DisplayName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u200B" + Bidi)]
    [InlineData("\u793A\u7BC4\u63D2\u4EF6")]
    [InlineData(" \u793A\u7BC4\u63D2\u4EF6 ")]
    public async Task SaveAsync_EmptyOrOwnDisplayName_GoesBackToThePluginsName(string typed)
    {
        var manager = LoadDemo();
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw"), "公司的聊天室"));

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), new Dictionary<string, string>(), typed));

        Assert.Equal("示範插件", Demo(manager).DisplayName);
        Assert.Null(_settings.Current.Connections.Single().DisplayName);
    }

    // 手寫的舊檔：連線還沒有 DisplayName
    [Fact]
    public async Task OldSettingsFile_WithoutDisplayName_StillLoadsAndSaves()
    {
        File.WriteAllText(SettingsPath, """
            {
              "Connections": [
                { "ConnectionId": "demo", "PluginId": "demo", "IsEnabled": false, "Values": { "account": "ming" } }
              ]
            }
            """);
        _settings = OpenSettings();
        Assert.False(_settings.WasBroken);
        Assert.Null(_settings.Current.Connections.Single().DisplayName);

        var manager = LoadDemo();
        Assert.Equal("示範插件", Demo(manager).DisplayName);
        Assert.Equal("ming", Demo(manager).Values["account"]);

        Assert.Empty(await manager.SaveAsync("demo", DemoValues(), Password("s3cret-pw"), "聊天室"));

        var again = OpenSettings();
        Assert.False(again.WasBroken);
        Assert.Equal("聊天室", again.Current.Connections.Single().DisplayName);
    }

    [Fact]
    public async Task Toast_UsesTheDisplayName()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        var values = new Dictionary<string, string> { ["note"] = "a" };
        Assert.Empty(await manager.SaveAsync("note", values, new Dictionary<string, string>()));
        await manager.SetEnabledAsync("note", true);
        var context = (await plugin.NextRunAsync()).Context;
        context.Publish(Note("1"));
        await Eventually.Until(() => _toasts.Visible.Any(t => t.Id == "item|note|1"));
        Assert.Equal("筆記：寄件人", _toasts.Visible.Single(t => t.Id == "item|note|1").Title);

        // 改名稱不會重新開始，同一次執行送的下一則就要用新的名稱
        Assert.Empty(await manager.SaveAsync("note", values, new Dictionary<string, string>(), "工作筆記"));
        context.Publish(Note("2"));

        await Eventually.Until(() => _toasts.Visible.Any(t => t.Id == "item|note|2"));
        Assert.StartsWith("工作筆記：", _toasts.Visible.Single(t => t.Id == "item|note|2").Title);

        static NotificationItem Note(string id) => new(
            id, "寄件人", "主旨", new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), new Uri("https://mail.example.com/1"),
            new NotificationKind("則", "筆記"), IsCatchUp: false);
    }

    // 示範插件的密碼是必填，還沒設定好也要能改名稱
    [Fact]
    public async Task SaveAsync_OnlyTheDisplayName_SavesEvenWhenRequiredFieldsAreEmpty()
    {
        var manager = LoadDemo();
        var defaults = Demo(manager).Values;

        Assert.Empty(await manager.SaveAsync("demo", defaults, new Dictionary<string, string>(), "公司的聊天室"));

        Assert.Equal("公司的聊天室", Demo(manager).DisplayName);
        var stored = _settings.Current.Connections.Single();
        Assert.Equal("公司的聊天室", stored.DisplayName);
        Assert.False(stored.IsEnabled);
        Assert.Equal(defaults, stored.Values);

        // 欄位有改的話照樣檢查，名稱也跟著不存
        Assert.NotEmpty(await manager.SaveAsync("demo", DemoValues(), new Dictionary<string, string>(), "別的名稱"));
        Assert.Equal("公司的聊天室", Demo(manager).DisplayName);
    }

    [Fact]
    public async Task SaveAsync_OnlyTheDisplayName_DoesNotRestartTheRunningPlugin()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        folder.Add("Other", () => new FakePlugin { Info = Info("other", "別的"), Fields = NoteFields });
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        var values = new Dictionary<string, string> { ["note"] = "a" };
        Assert.Empty(await manager.SaveAsync("note", values, new Dictionary<string, string>()));
        Assert.Empty(await manager.SaveAsync("other", values, new Dictionary<string, string>()));
        await manager.SetEnabledAsync("note", true);
        var run = await plugin.NextRunAsync();

        Assert.Empty(await manager.SaveAsync("note", values, new Dictionary<string, string>(), "工作筆記"));

        await plugin.ExpectNoNewRunAsync();
        Assert.Equal(1, plugin.Runs);
        Assert.False(run.Token.IsCancellationRequested);
        Assert.Equal("工作筆記", manager.Plugins.Single(p => p.ConnectionId == "note").DisplayName);
        Assert.Equal("工作筆記", _settings.Current.Connections.Single(c => c.ConnectionId == "note").DisplayName);
    }

    [Theory]
    [InlineData("nobody")] // 沒有這個欄位
    [InlineData("server")] // 有，但是不用載入選項
    public async Task LoadChoicesAsync_FieldWithNothingToLoad_Throws(string field)
    {
        var manager = LoadDemo();

        await Assert.ThrowsAsync<ArgumentException>(() => manager.LoadChoicesAsync("demo", field, DemoValues(), Password("pw"), TestToken));
    }

    [Fact]
    public async Task Plugins_AreSortedByDisplayName_ThenById()
    {
        // 資料夾的順序和預期的順序相反，才看得出有排序
        var folder = new PluginFolder();
        folder.Add("A", () => new FakePlugin { Info = Info("mail-b", "Mail") });
        folder.Add("B", () => new FakePlugin { Info = Info("mail-a", "Mail") });
        folder.Add("C", () => new FakePlugin { Info = Info("charlie", "Charlie") });
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        Assert.Equal(["charlie", "mail-a", "mail-b"], manager.Plugins.Select(p => p.ConnectionId));

        Assert.Empty(await manager.SaveAsync("mail-b", new Dictionary<string, string>(), new Dictionary<string, string>(), "Bravo"));

        Assert.Equal(["mail-b", "charlie", "mail-a"], manager.Plugins.Select(p => p.ConnectionId));
    }

    [Fact]
    public async Task ForgetPluginAsync_StopsAndDeletesSettingsSecretsAndNotifications()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var run = await StartWithPasswordAsync(manager, "note", plugin);
        run.Context.Publish(NewItem("1"));
        run.Context.Publish(NewItem("2"));
        await Eventually.Until(() => _center.UnreadCount == 2);
        Assert.Single(_secrets.Names);

        Assert.True(await manager.ForgetPluginAsync("note"));

        Assert.True(run.Token.IsCancellationRequested);
        Assert.Empty(_settings.Current.Connections);
        Assert.Empty(_secrets.Names);
        Assert.Equal(0, _center.UnreadCount);
        Assert.DoesNotContain(_toasts.Visible, t => t.Id.StartsWith("item|note|", StringComparison.Ordinal));
        Assert.Equal(new PluginState(PluginCondition.Removing), manager.Plugins.Single().State);
        await plugin.ExpectNoNewRunAsync();
    }

    // 留著的話，移除之後過幾天再裝回來，會把移除期間的都當成漏掉的補送
    [Fact]
    public async Task ForgetPluginAsync_ForgetsWhereEachConnectionLeftOff()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記") };
        // 識別碼格式不對的是設定檔被改過，不能因此移除不了
        _settings.Update(s => s with { Connections = [Stored("note", "note"), Stored("note-b", "note"), Stored("..\\note", "note"), Stored("other", "other")] });
        var manager = LoadOne("Note", plugin);
        foreach (var id in new[] { "note", "note-b", "other" }) WriteCheckpoint(id);

        Assert.True(await manager.ForgetPluginAsync("note"));

        Assert.Equal(["other.txt"], Directory.GetFiles(CheckpointFolder).Select(Path.GetFileName));

        static ConnectionSettings Stored(string id, string pluginId) => new(id, pluginId, false, new Dictionary<string, string>());
    }

    // 密碼名稱的開頭少了結尾的「/」的話，忘掉 demo 會連 demo2 的密碼一起刪
    [Fact]
    public async Task ForgetPluginAsync_DoesNotTouchPluginWithSimilarId()
    {
        var demo = new FakePlugin { Info = Info("demo", "甲"), Fields = NoteWithPasswordFields };
        var demo2 = new FakePlugin { Info = Info("demo2", "乙"), Fields = NoteWithPasswordFields };
        var folder = new PluginFolder();
        folder.Add("Demo", () => demo);
        folder.Add("Demo2", () => demo2);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        (await StartWithPasswordAsync(manager, "demo", demo)).Context.Publish(NewItem("1"));
        var run2 = await StartWithPasswordAsync(manager, "demo2", demo2);
        run2.Context.Publish(NewItem("1"));
        await Eventually.Until(() => _center.UnreadCount == 2);

        Assert.True(await manager.ForgetPluginAsync("demo"));

        Assert.Equal("demo2", Assert.Single(_settings.Current.Connections).ConnectionId);
        var secret = Assert.Single(_secrets.Names);
        Assert.StartsWith("connection/demo2/", secret);
        Assert.Equal("demo2-pw", _secrets.Read(secret));
        Assert.Equal("demo2", Assert.Single(_center.Inbox, i => !i.IsRead).ConnectionId);
        Assert.False(run2.Token.IsCancellationRequested);
        Assert.Equal(PluginCondition.Removing, manager.Plugins.Single(p => p.ConnectionId == "demo").State.Condition);
        Assert.NotEqual(PluginCondition.Removing, manager.Plugins.Single(p => p.ConnectionId == "demo2").State.Condition);
    }

    [Fact]
    public async Task ForgetPluginAsync_SecretDeleteFails_ReturnsFalseButDeletesTheRest()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var run = await StartWithPasswordAsync(manager, "note", plugin);
        run.Context.Publish(NewItem("1"));
        await Eventually.Until(() => _center.UnreadCount == 1);
        _secrets.FailsToDelete = name => name.StartsWith("connection/note/", StringComparison.Ordinal);

        Assert.False(await manager.ForgetPluginAsync("note"));

        Assert.True(run.Token.IsCancellationRequested);
        Assert.Empty(_settings.Current.Connections);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(PluginCondition.Removing, manager.Plugins.Single().State.Condition);
        Assert.Contains("密碼庫刪不掉這個密碼", LogText);
        Assert.DoesNotContain("note-pw", LogText);
    }

    // 已經排定移除，再按一次移除找不到資料夾，所以密碼和通知要先刪掉，最後才丟例外
    [Fact]
    public async Task ForgetPluginAsync_SettingsCannotBeSaved_StillDeletesSecretsAndNotificationsThenThrows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var run = await StartWithPasswordAsync(manager, "note", plugin);
        run.Context.Publish(NewItem("1"));
        await Eventually.Until(() => _center.UnreadCount == 1);
        var file = File.ReadAllText(SettingsPath);

        // 換掉被鎖住的檔案時，Windows 回報的是沒有權限，不是 IOException
        Exception? error;
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            error = await Record.ExceptionAsync(() => manager.ForgetPluginAsync("note"));

        Assert.True(error is IOException or UnauthorizedAccessException, $"例外不對：{error}");
        Assert.True(run.Token.IsCancellationRequested);
        Assert.Empty(_secrets.Names);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(new PluginState(PluginCondition.Removing), manager.Plugins.Single().State);
        Assert.Equal(file, File.ReadAllText(SettingsPath));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SetEnabledAsync("note", true));
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task SetEnabledAsync_AfterForget_Throws()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        await StartWithPasswordAsync(manager, "note", plugin);
        await manager.ForgetPluginAsync("note");
        var values = new Dictionary<string, string> { ["note"] = "b" };

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SetEnabledAsync("note", true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SaveAsync("note", values, Password("again-pw")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.TestAsync("note", values, Password("again-pw"), TestToken));

        Assert.Empty(_settings.Current.Connections);
        Assert.Empty(_secrets.Names);
        Assert.Equal(PluginCondition.Removing, manager.Plugins.Single().State.Condition);
        await plugin.ExpectNoNewRunAsync();
    }

    // 排定移除後匯入的設定檔裡還有這個插件的連線，重新載入設定也不能再啟動它
    [Fact]
    public async Task ReloadAsync_AfterForget_DoesNotStartItAgain()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        await StartWithPasswordAsync(manager, "note", plugin);
        await manager.ForgetPluginAsync("note");

        _settings.Update(s => s with { Connections = [new("note", "note", true, new Dictionary<string, string> { ["note"] = "a" })] });
        await manager.ReloadAsync();
        manager.StartEnabled();

        Assert.Equal(new PluginState(PluginCondition.Removing), manager.Plugins.Single().State);
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task AddConnectionAsync_AddsADisabledConnection_NamedAfterThePlugin()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);

        var id = await manager.AddConnectionAsync("note");

        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal(["note", id], manager.Plugins.Select(p => p.ConnectionId));
        var added = manager.Plugins.Single(p => p.ConnectionId == id);
        Assert.Equal("筆記 2", added.DisplayName);
        Assert.Equal("note", added.Info.Id);
        Assert.Equal(PluginCondition.Disabled, added.State.Condition);
        // 還沒存過的第一組也一起存，重新啟動後才不會不見
        Assert.Equal(
            [("note", "note", false, null), (id, "note", false, "筆記 2")],
            _settings.Current.Connections.Select(c => (c.ConnectionId, c.PluginId, c.IsEnabled, c.DisplayName)));
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task AddConnectionAsync_PicksTheNextFreeName()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);

        var second = await manager.AddConnectionAsync("note");
        await manager.AddConnectionAsync("note");
        await manager.ForgetConnectionAsync(second);
        await manager.AddConnectionAsync("note");

        Assert.Equal(["筆記", "筆記 2", "筆記 3"], manager.Plugins.Select(p => p.DisplayName));
    }

    [Fact]
    public async Task AddedConnections_RunSeparately_WithTheirOwnPasswords()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var id = await manager.AddConnectionAsync("note");

        var first = await StartWithPasswordAsync(manager, "note", plugin);
        var second = await StartWithPasswordAsync(manager, id, plugin);
        first.Context.Publish(NewItem("1"));
        second.Context.Publish(NewItem("1"));
        await Eventually.Until(() => _center.UnreadCount == 2);

        Assert.Equal("note-pw", first.Context.Values.Secret("password"));
        Assert.Equal($"{id}-pw", second.Context.Values.Secret("password"));
        Assert.Equal(new[] { "note", id }.Order(StringComparer.Ordinal), _center.Inbox.Select(i => i.ConnectionId).Order(StringComparer.Ordinal));
        Assert.False(first.Token.IsCancellationRequested);
        Assert.Equal(2, _secrets.Names.Count);
    }

    [Fact]
    public async Task AddedConnection_IsLoadedAgain_AfterARestart()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var first = Create();
        first.LoadAll(PluginFolder.Candidates(folder.Path));
        var id = await first.AddConnectionAsync("note");
        await first.DisposeAsync();

        _settings = OpenSettings();
        var second = Create();
        second.LoadAll(PluginFolder.Candidates(folder.Path));
        second.StartEnabled();

        Assert.Equal(["note", id], second.Plugins.Select(p => p.ConnectionId));
        Assert.Equal("筆記 2", second.Plugins[1].DisplayName);
        Assert.All(second.Plugins, p => Assert.Equal(PluginCondition.Disabled, p.State.Condition));
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task ForgetConnectionAsync_DeletesOnlyThatConnection()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var id = await manager.AddConnectionAsync("note");
        var first = await StartWithPasswordAsync(manager, "note", plugin);
        var second = await StartWithPasswordAsync(manager, id, plugin);
        first.Context.Publish(NewItem("1"));
        second.Context.Publish(NewItem("1"));
        await Eventually.Until(() => _center.UnreadCount == 2);

        Assert.True(await manager.ForgetConnectionAsync(id));

        Assert.True(second.Token.IsCancellationRequested);
        Assert.False(first.Token.IsCancellationRequested);
        Assert.Equal("note", Assert.Single(manager.Plugins).ConnectionId);
        Assert.Equal("note", Assert.Single(_settings.Current.Connections).ConnectionId);
        Assert.StartsWith("connection/note/", Assert.Single(_secrets.Names));
        Assert.Equal("note", Assert.Single(_center.Inbox).ConnectionId);
        Assert.DoesNotContain(_toasts.Visible, t => t.Id.StartsWith($"item|{id}|", StringComparison.Ordinal));
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task AddConnectionAsync_SettingsCannotBeSaved_ChangesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var run = await StartWithPasswordAsync(manager, "note", plugin);
        var file = File.ReadAllText(SettingsPath);

        // 換掉被鎖住的檔案時，Windows 回報的是沒有權限，不是 IOException
        Exception? error;
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            error = await Record.ExceptionAsync(() => manager.AddConnectionAsync("note"));

        Assert.True(error is IOException or UnauthorizedAccessException, $"例外不對：{error}");
        Assert.Equal(["note"], manager.Plugins.Select(p => p.ConnectionId));
        Assert.Equal(file, File.ReadAllText(SettingsPath));
        Assert.False(run.Token.IsCancellationRequested);
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task ForgetConnectionAsync_SettingsCannotBeSaved_RunsAgainAndKeepsEverything()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var id = await manager.AddConnectionAsync("note");
        await StartWithPasswordAsync(manager, "note", plugin);
        var run = await StartWithPasswordAsync(manager, id, plugin);
        run.Context.Publish(NewItem("1"));
        await Eventually.Until(() => _center.UnreadCount == 1);
        var file = File.ReadAllText(SettingsPath);

        Exception? error;
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            error = await Record.ExceptionAsync(() => manager.ForgetConnectionAsync(id));

        // 先停下來才存設定檔，存不進去就照原本的設定再跑一次
        Assert.True(error is IOException or UnauthorizedAccessException, $"例外不對：{error}");
        Assert.True(run.Token.IsCancellationRequested);
        var again = await plugin.NextRunAsync();
        Assert.Equal($"{id}-pw", again.Context.Values.Secret("password"));
        Assert.Equal(new[] { "note", id }.Order(StringComparer.Ordinal), manager.Plugins.Select(p => p.ConnectionId).Order(StringComparer.Ordinal));
        Assert.Equal(file, File.ReadAllText(SettingsPath));
        Assert.Equal(2, _secrets.Names.Count);
        Assert.Equal(1, _center.UnreadCount);
    }

    [Fact]
    public async Task ForgetConnectionAsync_RefusesTheLastConnection()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);
        var run = await StartWithPasswordAsync(manager, "note", plugin);

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.ForgetConnectionAsync("note"));

        Assert.False(run.Token.IsCancellationRequested);
        Assert.Single(_settings.Current.Connections);
        Assert.Single(_secrets.Names);
        Assert.Single(manager.Plugins);
    }

    [Fact]
    public async Task ForgetConnectionAsync_DefaultConnection_DoesNotComeBack()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var first = Create();
        first.LoadAll(PluginFolder.Candidates(folder.Path));
        await StartWithPasswordAsync(first, "note", plugin);
        var id = await first.AddConnectionAsync("note");

        await first.ForgetConnectionAsync("note");
        await first.DisposeAsync();
        _settings = OpenSettings();
        var second = Create();
        second.LoadAll(PluginFolder.Candidates(folder.Path));

        Assert.Equal(id, Assert.Single(second.Plugins).ConnectionId);
        Assert.Empty(_secrets.Names);
    }

    [Fact]
    public void StoredConnectionOfAPluginNotLoaded_IsIgnored()
    {
        _settings.Update(s => s with { Connections = [new("other", "missing", true, new Dictionary<string, string>())] });
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };

        var manager = LoadOne("Note", plugin);

        Assert.Equal("note", Assert.Single(manager.Plugins).ConnectionId);
    }

    [Fact]
    public async Task ReloadAsync_AddsConnectionsThatAppearedInTheSettings()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteFields };
        var manager = LoadOne("Note", plugin);
        manager.StartEnabled();

        _settings.Update(s => s with { Connections = [new("second", "note", true, new Dictionary<string, string> { ["note"] = "b" })] });
        await manager.ReloadAsync();

        Assert.Equal(["note", "second"], manager.Plugins.Select(p => p.ConnectionId));
        Assert.Equal("b", (await plugin.NextRunAsync()).Context.Values.Text("note"));
    }

    [Fact]
    public async Task AddConnectionAsync_UnknownOrRemovingPlugin_Throws()
    {
        var plugin = new FakePlugin { Info = Info("note", "筆記"), Fields = NoteWithPasswordFields };
        var manager = LoadOne("Note", plugin);

        await Assert.ThrowsAsync<ArgumentException>(() => manager.AddConnectionAsync("missing"));
        await manager.ForgetPluginAsync("note");
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.AddConnectionAsync("note"));
        Assert.Single(manager.Plugins);
        Assert.Empty(_settings.Current.Connections);
    }

    // 每個名稱一個空的插件資料夾，各配一支由測試扮演的插件執行程式
    private static async Task<(string Folder, ScriptedHost[] Hosts)> AddHostsAsync(ScriptedLauncher launcher, params string[] names)
    {
        var folder = new PluginFolder();
        var hosts = new List<ScriptedHost>();
        foreach (var name in names)
        {
            Directory.CreateDirectory(Path.Combine(folder.Path, name));
            hosts.Add(await launcher.AddHostAsync());
        }

        return (folder.Path, [.. hosts]);
    }

    private static PluginInfo Info(string id, string name = "測試插件") =>
        new(id, name, "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v12H7l-3 4z", "#7E57C2");

    private static Dictionary<string, string> DemoValues(string server = "https://demo.example.com", string account = "ming", string scenario = "normal") => new()
    {
        ["server"] = server,
        ["login"] = "password",
        ["account"] = account,
        ["direct"] = "true",
        ["channels"] = "",
        ["scenario"] = scenario,
    };

    private static Dictionary<string, string> Password(string password) => new() { ["password"] = password };

    private static NotificationItem NewItem(string id) => new(
        id, "寄件人", "主旨", new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), new Uri("https://mail.example.com/1"),
        new NotificationKind("則", "筆記"), IsCatchUp: false);

    // 存好備註和密碼「{connectionId}-pw」，啟用之後等到開始執行
    private static async Task<FakeRun> StartWithPasswordAsync(PluginManager manager, string connectionId, FakePlugin plugin)
    {
        Assert.Empty(await manager.SaveAsync(connectionId, new Dictionary<string, string> { ["note"] = "a" }, Password($"{connectionId}-pw")));
        await manager.SetEnabledAsync(connectionId, true);
        return await plugin.NextRunAsync();
    }

    private static PluginEntry Demo(PluginManager manager) => manager.Plugins.Single(p => p.ConnectionId == "demo");

    private static string? DemoSecretName(PluginManager manager, IReadOnlyDictionary<string, string> values) =>
        SecretNames.ForConnection("demo", "password", Demo(manager).Plugin.Fields, values);

    private static async Task<string?> ProblemOf(Task<IReadOnlyList<FieldChoice>> loading)
    {
        try
        {
            await loading;
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    private static string Problem(PluginManager manager, string name) => manager.Broken.Single(b => b.Name == name).Problem;

    // 拿掉 DeskKit 句子裡本來就有的英文以後，不能再有英文字母。也不能有路徑、資料夾名稱和「.。」
    private static void AssertPlainReason(string problem, params string[] folders)
    {
        Assert.DoesNotMatch("[A-Za-z]", problem.Replace("DemoPlugin.dll", "").Replace(".NET", ""));
        Assert.DoesNotContain('\\', problem);
        Assert.DoesNotContain('/', problem);
        Assert.All(folders, f => Assert.DoesNotContain(f, problem));
        Assert.DoesNotContain(".。", problem);
    }

    // 示範插件 0.1.0 在 old 資料夾，排隊的 0.2.0 在 new 資料夾
    private static PluginCandidate NewVersion(PluginFolder folder, string next = "new", string old = "old") => new(
        new Plugins.Packages.PluginFolder(Path.Combine(folder.Path, next), "DemoPlugin"),
        new Plugins.Packages.PluginFolder(Path.Combine(folder.Path, old), "DemoPlugin"),
        "demo",
        "示範插件",
        new Version(0, 2, 0),
        new Version(0, 1, 0));

    // 從插件檔裝的插件，資料夾裡留著插件檔的說明檔
    private static void WriteManifest(PluginFolder folder, string pluginFolder, string json) =>
        File.WriteAllText(Path.Combine(folder.Path, pluginFolder, PluginManifest.FileName), json);

    // 假插件的下一次執行送一則漏掉的信，然後說補完了
    // 插件的回報經過插件執行程式送到主程式，晚一點才會處理。回報照順序處理，最後送的記號出現在 log，前面的就都處理好了
    private async Task CatchUpAsync(FakePlugin plugin, string itemId)
    {
        var run = await plugin.NextRunAsync();
        run.Context.ReportConnected();
        run.Context.Publish(new NotificationItem(
            itemId, "寄件人", "主旨", new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), new Uri("https://mail.example.com/1"),
            new NotificationKind("封", "新信"), IsCatchUp: true));
        run.Context.CatchUpFinished();
        var marker = $"補完了 {itemId}";
        run.Context.Log(marker);
        await Eventually.Until(() => LogText.Contains(marker, StringComparison.Ordinal));
    }

    private async Task StartDemoAsync(PluginManager manager, string scenario)
    {
        Assert.Empty(await manager.SaveAsync("demo", DemoValues(scenario: scenario), Password("s3cret-pw")));
        await manager.SetEnabledAsync("demo", true);
    }

    private JsonStore<AppSettings> OpenSettings() => new(SettingsPath, AppSettings.Default);

    // 插件可能正在換掉檔案，這時候讀不到。開檔時允許別人換掉，插件才不會因為測試在讀而存不進去
    private void WriteCheckpoint(string connectionId)
    {
        Directory.CreateDirectory(CheckpointFolder);
        File.WriteAllText(Path.Combine(CheckpointFolder, connectionId + ".txt"), "7");
    }

    private string? DemoCheckpointText()
    {
        try
        {
            using var reader = new StreamReader(new FileStream(DemoCheckpoint, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private PluginManager Create(IPluginProcessLauncher? launcher = null)
    {
        var manager = new PluginManager(_settings, _secrets, _center, _log, _data.FullName, _time, launcher ?? new InProcessPluginLauncher());
        _managers.Add(manager);
        return manager;
    }

    private PluginManager LoadOne(string name, FakePlugin plugin)
    {
        var folder = new PluginFolder();
        folder.Add(name, () => plugin);
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(folder.Path));
        return manager;
    }

    private PluginManager LoadDemo()
    {
        var manager = Create();
        manager.LoadAll(PluginFolder.Candidates(PluginFolder.WithDemoPlugin));
        return manager;
    }

    // Info 和 Fields 一讀就丟例外，像是用到這一版主程式沒有的東西
    private sealed class ThrowingPlugin(Exception error) : INotifierPlugin
    {
        public PluginInfo Info => throw error;

        public IReadOnlyList<SettingField> Fields => throw error;

        public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => throw error;

        public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) => throw error;

        public Task RunAsync(IPluginContext context, CancellationToken ct) => throw error;
    }
}
