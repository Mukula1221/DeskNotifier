using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class PluginRemoverTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly SettingField[] NoteFields = [new("note", "備註", FieldKind.Text), new("password", "密碼", FieldKind.Secret)];

    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
    private readonly TestSecretStore _secrets = new();
    private readonly List<PluginManager> _managers = [];
    private readonly FileLog _log;
    private readonly NotificationCenter _center;
    private readonly JsonStore<AppSettings> _settings;

    public PluginRemoverTests()
    {
        _log = new FileLog(LogFolder, _time);
        var store = new NotificationStore(Path.Combine(_data.FullName, "notifications.dat"), new MemorySecretStore(), _time, NotificationStoreTests.RunNow);
        _center = new NotificationCenter(store, new FakeToastService(), _time);
        _settings = new JsonStore<AppSettings>(Path.Combine(_data.FullName, "settings.json"), AppSettings.Default);
    }

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private string PluginListPath => Path.Combine(_data.FullName, "plugins.json");

    private string SettingsPath => Path.Combine(_data.FullName, "settings.json");

    private string LogFolder => Path.Combine(_data.FullName, "logs");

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
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            _data.Delete(recursive: true);
            return true;
        });
    }

    [Fact]
    public async Task RemoveAsync_ListCannotBeSaved_DeletesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var plugin = new FakePlugin { Info = Info(), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var (installer, manager) = Start(folder.Path);
        var run = await StartNoteAsync(manager, plugin);
        run.Context.Publish(NewItem("1"));
        run.Context.Publish(NewItem("2"));
        await WaitUntilAsync(() => _center.UnreadCount == 2);
        var remover = new PluginRemover(installer, manager, _log);

        using (new FileStream(PluginListPath, FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAsync<PluginInstallException>(() => remover.RemoveAsync("Note", "note"));

        Assert.Equal("note", Assert.Single(_settings.Current.Connections).ConnectionId);
        Assert.Equal("note-pw", _secrets.Read(Assert.Single(_secrets.Names)));
        Assert.Equal(2, _center.UnreadCount);
        Assert.False(run.Token.IsCancellationRequested);
        Assert.NotEqual(PluginCondition.Removing, manager.Plugins.Single().State.Condition);
        Assert.Empty(installer.Removals);
    }

    // 下載工作也在插件異動鎖裡面拿掉，不然移除之後還會被下載工作裝回來
    [Fact]
    public async Task RemoveAsync_WaitsForThePluginChangeLock_AndTellsWhichPluginIsRemoved()
    {
        var plugins = Directory.CreateDirectory(Path.Combine(_data.FullName, "plugins")).FullName;
        var (installer, manager) = Start(plugins);
        installer.Stage(PluginInstallerTests.Package("0.1.0"));
        var pending = Assert.Single(installer.Pending);
        var gate = new PluginChangeLock();
        var removing = new List<string>();
        var remover = new PluginRemover(installer, manager, _log, gate) { Removing = removing.Add };
        var held = await gate.EnterAsync(TestContext.Current.CancellationToken);

        var remove = remover.RemoveAsync(pending.Folder, pending.Id);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(remove.IsCompleted);
        Assert.Single(installer.Pending);
        Assert.Empty(removing);

        held.Dispose();
        Assert.Equal(RemoveResult.InstallCancelled, await remove);
        Assert.Equal(["demo"], removing);
    }

    // 只有排隊的新版：取消安裝就好，以前留下來的同一個識別碼的設定和密碼不動
    [Fact]
    public async Task RemoveAsync_PendingOnly_ReturnsInstallCancelledWithoutForgetting()
    {
        var plugins = Directory.CreateDirectory(Path.Combine(_data.FullName, "plugins")).FullName;
        var (installer, manager) = Start(plugins);
        installer.Stage(PluginInstallerTests.Package("0.1.0"));
        var pending = Assert.Single(installer.Pending);
        _settings.Update(s => s with { Connections = [new("demo", "demo", false, new Dictionary<string, string>())] });
        _secrets.Write("connection/demo/password@0", "old-pw");
        var remover = new PluginRemover(installer, manager, _log);

        Assert.Equal(RemoveResult.InstallCancelled, await remover.RemoveAsync(pending.Folder, pending.Id));

        Assert.Empty(installer.Pending);
        Assert.Empty(installer.Removals);
        Assert.False(Directory.Exists(Path.Combine(plugins, pending.Folder)));
        Assert.Equal("demo", Assert.Single(_settings.Current.Connections).ConnectionId);
        Assert.Equal("old-pw", _secrets.Read("connection/demo/password@0"));
    }

    // 上次啟動載入過、這次載入失敗的插件，不知道有哪些欄位，密碼照識別碼的開頭刪
    [Fact]
    public async Task RemoveAsync_BrokenPluginWithId_ForgetsItsSettings()
    {
        var plugin = new FakePlugin { Info = Info(), Fields = NoteFields };
        var created = 0;
        var folder = new PluginFolder();
        folder.Add("Note", () => Interlocked.Increment(ref created) == 1 ? plugin : throw new InvalidOperationException("這次載入失敗"));
        var (_, first) = Start(folder.Path);
        var run = await StartNoteAsync(first, plugin);
        run.Context.Publish(NewItem("1"));
        await WaitUntilAsync(() => _center.UnreadCount == 1);
        await first.DisposeAsync();

        var (installer, manager) = Start(folder.Path);
        Assert.Empty(manager.Plugins);
        var broken = Assert.Single(manager.Broken);
        Assert.Equal(("Note", "note"), (broken.Folder, broken.Id));
        var remover = new PluginRemover(installer, manager, _log);

        Assert.Equal(RemoveResult.Removed, await remover.RemoveAsync(broken.Folder!, broken.Id));

        Assert.Empty(_settings.Current.Connections);
        Assert.Empty(_secrets.Names);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal("note", Assert.Single(installer.Removals).Id);
    }

    // 新裝的插件載入失敗時，Commit 已經拿掉那一筆、刪掉資料夾，「插件」畫面那一列還指著那個資料夾
    [Fact]
    public async Task RemoveAsync_FolderNotRecorded_ForgetsSettingsWithoutThrowing()
    {
        var plugin = new FakePlugin { Info = Info(), Fields = NoteFields };
        var created = 0;
        var folder = new PluginFolder();
        folder.Add("Note", () => Interlocked.Increment(ref created) == 1 ? plugin : throw new InvalidOperationException("這次載入失敗"));
        var (_, first) = Start(folder.Path);
        var run = await StartNoteAsync(first, plugin);
        run.Context.Publish(NewItem("1"));
        await WaitUntilAsync(() => _center.UnreadCount == 1);
        await first.DisposeAsync();

        var (installer, manager) = Start(folder.Path);
        var gone = Guid.NewGuid().ToString("N");
        Assert.False(installer.IsRecorded(gone));
        var before = File.ReadAllText(PluginListPath);
        var remover = new PluginRemover(installer, manager, _log);

        Assert.Equal(RemoveResult.Removed, await remover.RemoveAsync(gone, "note"));

        Assert.Empty(_settings.Current.Connections);
        Assert.Empty(_secrets.Names);
        Assert.Equal(0, _center.UnreadCount);
        Assert.Empty(installer.Removals);
        Assert.Equal(before, File.ReadAllText(PluginListPath));
    }

    // 舊版和排隊的新版都載入失敗：Commit 拿掉排隊那一份，plugins.json 還記著舊版，所以那一列要指到舊版的資料夾，移除才記得到
    [Fact]
    public async Task RemoveAsync_OldAndPendingBothFailToLoad_IsGoneAfterTheNextStart()
    {
        var plugins = Directory.CreateDirectory(Path.Combine(_data.FullName, "plugins")).FullName;
        var info = new PluginInfo("demo", "示範插件", "測試用", new Version(0, 1, 0), new Version(0, 1, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");
        var setup = new PluginInstaller(_data.FullName, plugins, _log);
        setup.Stage(PluginInstallerTests.Package("0.1.0"));
        setup.Commit([new CandidateResult(Assert.Single(setup.Prepare()), true, null, info)]);
        setup.Stage(PluginInstallerTests.Package("0.2.0"));
        foreach (var dll in Directory.GetFiles(plugins, "DemoPlugin.dll", SearchOption.AllDirectories))
            File.WriteAllText(dll, "這不是組件");
        var (installer, manager) = Start(plugins);
        var broken = Assert.Single(manager.Broken);
        var remover = new PluginRemover(installer, manager, _log);

        Assert.Equal(RemoveResult.Removed, await remover.RemoveAsync(broken.Folder!, broken.Id));

        var restarted = new PluginInstaller(_data.FullName, plugins, _log);
        Assert.DoesNotContain(restarted.Prepare(), c => c.Id == "demo");
        Assert.Empty(Directory.GetDirectories(plugins));
        Assert.DoesNotContain("\"demo\"", File.ReadAllText(PluginListPath));
    }

    [Fact]
    public async Task RemoveAsync_SecretDeleteFails_ReturnsSecretsLeft()
    {
        var plugin = new FakePlugin { Info = Info(), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var (installer, manager) = Start(folder.Path);
        var run = await StartNoteAsync(manager, plugin);
        _secrets.FailsToDelete = _ => true;
        var remover = new PluginRemover(installer, manager, _log);

        Assert.Equal(RemoveResult.SecretsLeft, await remover.RemoveAsync("Note", "note"));

        Assert.True(run.Token.IsCancellationRequested);
        Assert.Empty(_settings.Current.Connections);
        Assert.Single(_secrets.Names);
        Assert.Equal(PluginCondition.Removing, manager.Plugins.Single().State.Condition);
        Assert.Equal("note", Assert.Single(installer.Removals).Id);
    }

    [Fact]
    public async Task RemoveAsync_SettingsCannotBeSaved_LogsAndThrows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var plugin = new FakePlugin { Info = Info(), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var (installer, manager) = Start(folder.Path);
        await StartNoteAsync(manager, plugin);
        var remover = new PluginRemover(installer, manager, _log);

        // 換掉被鎖住的檔案時，Windows 回報的是沒有權限，不是 IOException
        Exception? error;
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            error = await Record.ExceptionAsync(() => remover.RemoveAsync("Note", "note"));

        Assert.True(error is IOException or UnauthorizedAccessException, $"例外不對：{error}");
        Assert.Empty(_secrets.Names);
        Assert.Equal("note", Assert.Single(installer.Removals).Id);
        Assert.Contains("插件 note 已經排定移除，但設定檔存不進去", LogText);
        Assert.DoesNotContain("note-pw", LogText);
    }

    // 手動放的資料夾還沒載入過，不知道識別碼，只排定刪資料夾
    [Fact]
    public async Task RemoveAsync_WithoutId_OnlyMarksTheFolder()
    {
        var plugin = new FakePlugin { Info = Info(), Fields = NoteFields };
        var folder = new PluginFolder();
        folder.Add("Note", () => plugin);
        var (installer, manager) = Start(folder.Path);
        await StartNoteAsync(manager, plugin);
        var remover = new PluginRemover(installer, manager, _log);

        Assert.Equal(RemoveResult.Removed, await remover.RemoveAsync("Note", null));

        Assert.Single(_settings.Current.Connections);
        Assert.Single(_secrets.Names);
        Assert.Single(installer.Removals);
    }

    [Fact]
    public void Constructor_NullArgument_Throws()
    {
        var installer = new PluginInstaller(_data.FullName, Path.Combine(_data.FullName, "plugins"), _log);
        var manager = new PluginManager(_settings, _secrets, _center, _log, _data.FullName, _time, new InProcessPluginLauncher());
        _managers.Add(manager);

        Assert.Throws<ArgumentNullException>(() => new PluginRemover(null!, manager, _log));
        Assert.Throws<ArgumentNullException>(() => new PluginRemover(installer, null!, _log));
        Assert.Throws<ArgumentNullException>(() => new PluginRemover(installer, manager, null!));
    }

    private static PluginInfo Info() => new("note", "筆記", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v12H7l-3 4z", "#7E57C2");

    private static NotificationItem NewItem(string id) => new(
        id, "寄件人", "主旨", new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), new Uri("https://mail.example.com/1"),
        new NotificationKind("則", "筆記"), IsCatchUp: false);

    private static async Task<FakeRun> StartNoteAsync(PluginManager manager, FakePlugin plugin)
    {
        Assert.Empty(await manager.SaveAsync("note", new Dictionary<string, string> { ["note"] = "a" }, new Dictionary<string, string> { ["password"] = "note-pw" }));
        await manager.SetEnabledAsync("note", true);
        return await plugin.NextRunAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < Patience, "等不到預期的結果。");
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestToken);
        }
    }

    // 照 AppServices.Start 的順序整理插件資料夾、載入、更新插件清單。每呼叫一次就是重開一次程式
    private (PluginInstaller Installer, PluginManager Manager) Start(string pluginsFolder)
    {
        var installer = new PluginInstaller(_data.FullName, pluginsFolder, _log);
        var manager = new PluginManager(_settings, _secrets, _center, _log, _data.FullName, _time, new InProcessPluginLauncher());
        _managers.Add(manager);
        installer.Commit(manager.LoadAll(installer.Prepare(), installer.PrepareProblems));
        return (installer, manager);
    }
}
