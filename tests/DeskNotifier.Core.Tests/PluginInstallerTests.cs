using System.IO.Compression;
using System.Text;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class PluginInstallerTests : IAsyncDisposable
{
    private const string NotApplied = "新版裝不上去，下次啟動會再試，詳細內容在 log";
    private const string Damaged = "新版的檔案壞了，裝不上去，詳細內容在 log";
    private const string NewerFormat = "這個插件檔來自比較新的版本，請先更新程式";

    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly Version Host = new(0, 1, 0);

    private static readonly Lazy<byte[]> DemoDll =
        new(() => File.ReadAllBytes(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin", "DemoPlugin.dll")));

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
    private readonly List<PluginManager> _managers = [];
    private readonly List<NotificationCenter> _centers = [];
    private readonly FileLog _log;

    public PluginInstallerTests() => _log = new FileLog(LogFolder, _time);

    private string DataFolder => Path.Combine(_root.FullName, "data");

    private string PluginsFolder => Path.Combine(_root.FullName, "plugins");

    private string InstallsFolder => Path.Combine(DataFolder, "plugin-installs");

    private string LogFolder => Path.Combine(_root.FullName, "logs");

    private string Installed => Path.Combine(PluginsFolder, "DemoPlugin");

    private string PluginListPath => Path.Combine(DataFolder, "plugins.json");

    private string LogText => !Directory.Exists(LogFolder) ? "" : string.Join('\n', Directory.GetFiles(LogFolder, "*.log").Select(file =>
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }));

    public async ValueTask DisposeAsync()
    {
        foreach (var manager in _managers) await manager.DisposeAsync().AsTask().WaitAsync(Patience);
        foreach (var center in _centers) center.Dispose();
        NotificationStoreTests.WhenNobodyHoldsTheFile(() =>
        {
            _root.Delete(recursive: true);
            return true;
        });
    }

    [Fact]
    public void Stage_ThenApply_PutsThePluginIntoThePluginsFolder()
    {
        var installer = Create();
        var changes = 0;
        installer.Changed += () => changes++;

        installer.Stage(Package("0.1.0"));

        Assert.Equal([new PendingInstall("DemoPlugin", "示範插件", new Version(0, 1, 0))], installer.Pending);
        Assert.False(Directory.Exists(Installed));
        Assert.Equal(1, changes);

        Assert.Empty(installer.ApplyPending());

        Assert.True(File.Exists(Path.Combine(Installed, "DemoPlugin.dll")));
        Assert.True(File.Exists(Path.Combine(Installed, PluginManifest.FileName)));
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.Empty(installer.Pending);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Pending_IsKept_AfterRestart()
    {
        Create().Stage(Package("0.2.0"));

        Assert.Equal([new PendingInstall("DemoPlugin", "示範插件", new Version(0, 2, 0))], Create().Pending);
    }

    [Fact]
    public void StagingTheSameFolderAgain_ReplacesTheQueuedOne()
    {
        var installer = Create();
        installer.Stage(Package("0.1.0", extra: [("only-in-0.1.txt", "x")]));

        installer.Stage(Package("0.2.0"));

        var expected = new PendingInstall("DemoPlugin", "示範插件", new Version(0, 2, 0));
        Assert.Equal([expected], installer.Pending);
        Assert.Equal([expected], Create().Pending);
        Assert.Equal([Path.Combine(InstallsFolder, "DemoPlugin")], Directory.GetFileSystemEntries(InstallsFolder));
        Assert.False(File.Exists(Path.Combine(InstallsFolder, "DemoPlugin", "only-in-0.1.txt")));
    }

    [Fact]
    public void Apply_ReplacesTheOldVersion_AndKeepsNoOldFiles()
    {
        InstallOldVersion();

        var installer = Create();
        installer.Stage(Package("0.2.0"));
        Assert.Empty(installer.ApplyPending());

        Assert.Equal("0.2.0", VersionOnDisk());
        Assert.False(File.Exists(Path.Combine(Installed, "old.txt")));
        Assert.Equal([Installed], Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
    }

    [Fact]
    public void Apply_WhenTheOldFolderIsLocked_KeepsTheOldVersion()
    {
        InstallOldVersion();
        var installer = Create();
        installer.Stage(Package("0.2.0"));
        var expected = new PendingInstall("DemoPlugin", "示範插件", new Version(0, 2, 0));

        // 像防毒軟體開著舊版的檔案
        using (new FileStream(Path.Combine(Installed, "old.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal([new BrokenPlugin("DemoPlugin", NotApplied)], installer.ApplyPending());

            Assert.Equal("0.1.0", VersionOnDisk());
            Assert.True(File.Exists(Path.Combine(Installed, "DemoPlugin.dll")));
            Assert.Equal([expected], installer.Pending);
            Assert.Equal([expected], Create().Pending);
            Assert.Equal([Installed], Directory.GetFileSystemEntries(PluginsFolder));
            Assert.Contains("DemoPlugin", LogText);
        }

        // 下次啟動再試一次就換得上去
        Assert.Empty(Create().ApplyPending());
        Assert.Equal("0.2.0", VersionOnDisk());
    }

    [Fact]
    public void Apply_WhenTheNewVersionCannotMoveIn_PutsTheOldVersionBack()
    {
        InstallOldVersion();
        var installer = Create();
        installer.Stage(Package("0.2.0"));

        // 像防毒軟體開著剛寫好的新版檔案
        using (LockQueuedFile())
        {
            Assert.Equal([new BrokenPlugin("DemoPlugin", NotApplied)], installer.ApplyPending());

            Assert.Equal("0.1.0", VersionOnDisk());
            Assert.True(File.Exists(Path.Combine(Installed, "old.txt")));
            Assert.Equal([Installed], Directory.GetFileSystemEntries(PluginsFolder));
            Assert.Equal([Path.Combine(InstallsFolder, "DemoPlugin")], Directory.GetFileSystemEntries(InstallsFolder));
        }

        Assert.Empty(Create().ApplyPending());
        Assert.Equal("0.2.0", VersionOnDisk());
    }

    [Fact]
    public void Apply_RestoresTheOldVersion_LeftAsideBeforeACrash()
    {
        InstallOldVersion();
        Create().Stage(Package("0.2.0"));

        // 舊版改名放到旁邊之後、新版搬進去之前，程式當掉了
        Directory.Move(Installed, Path.Combine(InstallsFolder, $".old-DemoPlugin-{Guid.NewGuid():N}"));

        // 這次新版還是搬不進去，舊版一定要回到原位
        using (LockQueuedFile())
        {
            Assert.Equal([new BrokenPlugin("DemoPlugin", NotApplied)], Create().ApplyPending());

            Assert.Equal("0.1.0", VersionOnDisk());
            Assert.True(File.Exists(Path.Combine(Installed, "old.txt")));
            Assert.Equal([Path.Combine(InstallsFolder, "DemoPlugin")], Directory.GetFileSystemEntries(InstallsFolder));
        }

        Assert.Empty(Create().ApplyPending());
        Assert.Equal("0.2.0", VersionOnDisk());
    }

    [Fact]
    public void Apply_DeletesTheOldVersionLeftAside_WhenTheInstallIsComplete()
    {
        InstallOldVersion();
        var aside = Directory.CreateDirectory(Path.Combine(InstallsFolder, $".old-DemoPlugin-{Guid.NewGuid():N}"));
        File.WriteAllText(Path.Combine(aside.FullName, "DemoPlugin.dll"), "更舊的版本");
        File.WriteAllText(Path.Combine(aside.FullName, "version.txt"), "0.0.1");

        Assert.Empty(Create().ApplyPending());

        Assert.Equal("0.1.0", VersionOnDisk());
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
    }

    [Fact]
    public void UnreadableQueuedInstall_IsReported_AndNotApplied()
    {
        QueueFolder("NoManifest", null);
        QueueFolder("Mismatch", new PluginManifest("Other", "other", "別的插件", new(0, 1, 0), Host).ToJson());
        QueueFolder("Newer", """{ "format": 2 }""");
        QueueFolder("Locked", new PluginManifest("Locked", "locked", "鎖住的插件", new(0, 1, 0), Host).ToJson());

        IReadOnlyList<BrokenPlugin> broken;
        using (new FileStream(Path.Combine(InstallsFolder, "Locked", PluginManifest.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var installer = Create();
            Assert.Empty(installer.Pending);
            broken = installer.ApplyPending();
        }

        Assert.Equal(
            [new BrokenPlugin("Locked", NotApplied), new BrokenPlugin("Mismatch", Damaged), new BrokenPlugin("Newer", NewerFormat), new BrokenPlugin("NoManifest", Damaged)],
            broken);
        Assert.False(Directory.Exists(PluginsFolder));
        Assert.Equal(4, Directory.GetDirectories(InstallsFolder).Length);
        Assert.Contains("Mismatch", LogText);
        Assert.Contains("NoManifest", LogText);
    }

    [Fact]
    public void Check_SameIdAsAQueuedInstallInAnotherFolder_IsRejected()
    {
        var installer = Create();
        installer.Stage(Package("0.1.0", "示範插件二", folder: "DemoCopy"));

        var error = Assert.Throws<PluginPackageException>(() => installer.Check(Package("0.1.0"), [], []));

        Assert.Equal("已經裝了識別碼相同的插件「示範插件二」，沒有安裝", error.Message);
        Assert.Equal(InstallKind.New, Create().Check(Package("0.1.0", folder: "DemoCopy"), [], []).Kind);
    }

    [Fact]
    public async Task FolderMove_WaitsForABriefLock()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root.FullName, "source"));
        var target = Path.Combine(_root.FullName, "target");
        var file = new FileStream(Path.Combine(source.FullName, "busy.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var release = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
            await file.DisposeAsync();
        }, TestContext.Current.CancellationToken);

        try
        {
            FolderMove.Move(source.FullName, target);
        }
        finally
        {
            await release.WaitAsync(Patience, TestContext.Current.CancellationToken);
        }

        Assert.True(File.Exists(Path.Combine(target, "busy.txt")));
        Assert.False(Directory.Exists(source.FullName));
    }

    [Fact]
    public void Check_NewPlugin_IsNew()
    {
        var folder = new PluginFolder();
        folder.Add("Other", () => new FakePlugin { Info = new FakePlugin().Info with { Id = "other" } });
        var manager = Load(folder.Path);

        var check = Create().Check(Package("0.1.0"), manager.Plugins, manager.Broken);

        Assert.Equal(new InstallCheck(InstallKind.New, null), check);
    }

    [Fact]
    public void Check_SameFolder_IsReplace_WithTheCurrentVersion()
    {
        var manager = Load(PluginFolder.WithDemoPlugin);
        var current = Assert.Single(manager.Plugins).Info.Version;

        var check = Create().Check(Package("0.2.0"), manager.Plugins, manager.Broken);

        Assert.Equal(new InstallCheck(InstallKind.Replace, current), check);
    }

    [Fact]
    public void Check_SameFolderAsABrokenPlugin_IsReplace()
    {
        var check = Create().Check(Package("0.2.0"), [], [new BrokenPlugin("DemoPlugin", "讀不了主檔")]);

        Assert.Equal(new InstallCheck(InstallKind.Replace, null), check);
    }

    [Fact]
    public void Check_SameIdInAnotherFolder_IsRejected()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoCopy");
        var manager = Load(folder.Path);

        var error = Assert.Throws<PluginPackageException>(() => Create().Check(Package("0.1.0", "示範插件二"), manager.Plugins, manager.Broken));

        Assert.Equal("已經裝了識別碼相同的插件「示範插件」，沒有安裝", error.Message);
    }

    [Fact]
    public void Stage_ThatFails_LeavesNothingBehind()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(InstallsFolder, "不是資料夾");
        var installer = Create();

        Assert.ThrowsAny<IOException>(() => installer.Stage(Package("0.1.0")));

        Assert.Equal("不是資料夾", File.ReadAllText(InstallsFolder));
        Assert.Equal([InstallsFolder], Directory.GetFileSystemEntries(DataFolder));
        Assert.False(Directory.Exists(PluginsFolder));
        Assert.Empty(installer.Pending);
    }

    [Fact]
    public void Apply_RemovesTemporaryFoldersLeftByACrash()
    {
        var unfinished = Directory.CreateDirectory(Path.Combine(InstallsFolder, ".DemoPlugin-0123456789abcdef"));
        File.WriteAllText(Path.Combine(unfinished.FullName, "DemoPlugin.dll"), "解到一半");
        Directory.CreateDirectory(Path.Combine(InstallsFolder, ".old-DemoPlugin-0123456789abcdef"));
        var installer = Create();

        Assert.Empty(installer.Pending);
        Assert.Empty(installer.ApplyPending());

        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.False(Directory.Exists(PluginsFolder));
    }

    [Fact]
    public void Apply_WhenThePluginsFolderIsOnAnotherDrive_CopiesTheNewVersion()
    {
        var installer = new PluginInstaller(DataFolder, PluginsFolder, _log, sameVolume: (_, _) => false);
        installer.Stage(Package("0.1.0"));
        Assert.Empty(installer.ApplyPending());
        File.WriteAllText(Path.Combine(Installed, "old.txt"), "舊版才有的檔案");

        installer.Stage(Package("0.2.0"));
        Assert.Empty(installer.ApplyPending());

        Assert.Equal("0.2.0", VersionOnDisk());
        Assert.False(File.Exists(Path.Combine(Installed, "old.txt")));
        Assert.Equal([Installed], Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.Empty(installer.Pending);
    }

    [Fact]
    public void Apply_LeftoverStagingFolder_OfAFolderStartingWithOld_IsNotRestoredAsAnotherPlugin()
    {
        var installer = Create();
        installer.Stage(Package("0.1.0", folder: "old-foo", extra: [("foo.dll", "插件 foo 的主檔")]));

        // 解壓好、還沒改成排隊的名稱就當掉了
        Directory.Move(Path.Combine(InstallsFolder, "old-foo"), Path.Combine(InstallsFolder, PluginInstaller.TemporaryName(PluginInstaller.StagePrefix, "old-foo")));

        Assert.Empty(Create().ApplyPending());

        Assert.False(Directory.Exists(Path.Combine(PluginsFolder, "foo")));
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.DoesNotContain("放回去", LogText);
    }

    [Fact]
    public void Apply_PutsBackTheQueuedInstall_LeftAsideByAFailedStage()
    {
        Create().Stage(Package("0.1.0"));

        // 再排 0.2.0 時，0.1.0 改名到旁邊之後，新的搬不進來，舊的也改不回去
        Directory.Move(Path.Combine(InstallsFolder, "DemoPlugin"), Path.Combine(InstallsFolder, $".replaced-DemoPlugin-{Guid.NewGuid():N}"));

        var installer = Create();
        Assert.Equal([new PendingInstall("DemoPlugin", "示範插件", new Version(0, 1, 0))], installer.Pending);
        Assert.Empty(installer.ApplyPending());

        Assert.Equal("0.1.0", VersionOnDisk());
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.Contains("「DemoPlugin」原本排隊的那一份放回去了", LogText);
    }

    [Fact]
    public void Apply_KeepsTheReplacedQueuedInstall_WhenItCannotBePutBack()
    {
        Create().Stage(Package("0.1.0"));
        var aside = Path.Combine(InstallsFolder, $".replaced-DemoPlugin-{Guid.NewGuid():N}");
        Directory.Move(Path.Combine(InstallsFolder, "DemoPlugin"), aside);

        var installer = new PluginInstaller(DataFolder, PluginsFolder, _log, FolderMove.SameVolume, (source, target) =>
        {
            if (source == aside) throw new IOException("像防毒軟體鎖著");
            FolderMove.Move(source, target);
        });
        Assert.Empty(installer.Pending);
        Assert.Empty(installer.ApplyPending());

        // 這是 0.1.0 唯一的一份，下次啟動再放回去
        Assert.True(File.Exists(Path.Combine(aside, "DemoPlugin.dll")));
        Assert.Equal([new PendingInstall("DemoPlugin", "示範插件", new Version(0, 1, 0))], Create().Pending);
    }

    [Fact]
    public void Apply_DeletesTheReplacedQueuedInstall_WhenAnotherOneIsQueued()
    {
        var staging = Create();
        staging.Stage(Package("0.1.0"));
        Directory.Move(Path.Combine(InstallsFolder, "DemoPlugin"), Path.Combine(InstallsFolder, $".replaced-DemoPlugin-{Guid.NewGuid():N}"));
        staging.Stage(Package("0.2.0"));

        var installer = Create();
        Assert.Equal([new PendingInstall("DemoPlugin", "示範插件", new Version(0, 2, 0))], installer.Pending);
        Assert.Empty(installer.ApplyPending());

        Assert.Equal("0.2.0", VersionOnDisk());
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
    }

    [Fact]
    public void Apply_WhenThePluginsFolderIsAJunctionToAnotherDrive_CopiesTheNewVersion()
    {
        var installer = new PluginInstaller(DataFolder, PluginsFolder, _log, FolderMove.SameVolume, MoveAcrossJunction);
        installer.Stage(Package("0.1.0"));
        Assert.Empty(installer.ApplyPending());
        File.WriteAllText(Path.Combine(Installed, "old.txt"), "舊版才有的檔案");

        installer.Stage(Package("0.2.0"));
        Assert.Empty(installer.ApplyPending());

        Assert.Equal("0.2.0", VersionOnDisk());
        Assert.False(File.Exists(Path.Combine(Installed, "old.txt")));
        Assert.Equal([Installed], Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
    }

    [Fact]
    public void Apply_RestoresTheOldVersion_ThroughAJunctionToAnotherDrive()
    {
        LeaveOldVersionAside();

        Assert.Empty(new PluginInstaller(DataFolder, PluginsFolder, _log, FolderMove.SameVolume, MoveAcrossJunction).ApplyPending());

        Assert.Equal("0.0.1", VersionOnDisk());
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.Contains("放回去", LogText);
    }

    [Fact]
    public void Apply_RestoresTheOldVersion_WhenThePluginsFolderIsOnAnotherDrive()
    {
        LeaveOldVersionAside();

        Assert.Empty(new PluginInstaller(DataFolder, PluginsFolder, _log, sameVolume: (_, _) => false, MoveBetweenDrives).ApplyPending());

        Assert.Equal("0.0.1", VersionOnDisk());
        Assert.Empty(Directory.GetFileSystemEntries(InstallsFolder));
        Assert.Contains("放回去", LogText);
    }

    [Fact]
    public void Apply_KeepsBothCopies_WhenThePluginFolderHasNoMainFile()
    {
        var aside = LeaveOldVersionAside();
        Directory.CreateDirectory(Installed);
        File.WriteAllText(Path.Combine(Installed, "unknown.txt"), "不知道是什麼");

        Assert.Empty(Create().ApplyPending());

        // 不知道 plugins 裡那一份是什麼，不能蓋掉，舊版也不能刪
        Assert.Equal([Path.Combine(Installed, "unknown.txt")], Directory.GetFileSystemEntries(Installed));
        Assert.True(File.Exists(Path.Combine(aside, "DemoPlugin.dll")));
        Assert.Contains("資料夾不完整", LogText);
    }

    // ApplyPending 換版本時放到旁邊的資料夾，可能是唯一完整的一份，不能刪，也不能當成插件載入
    [Fact]
    public void Prepare_SkipsOtherFoldersStartingWithADot_AndKeepsThem()
    {
        InstallOldVersion();
        var aside = Directory.CreateDirectory(Path.Combine(PluginsFolder, $".old-DemoPlugin-{Guid.NewGuid():N}")).FullName;
        File.WriteAllBytes(Path.Combine(aside, "DemoPlugin.dll"), DemoDll.Value);
        var copy = Directory.CreateDirectory(Path.Combine(PluginsFolder, $".new-DemoPlugin-{Guid.NewGuid():N}")).FullName;

        var candidate = Assert.Single(Create().Prepare());

        Assert.Equal(new PluginCandidate(new Plugins.Packages.PluginFolder(Installed, "DemoPlugin"), null, null, "DemoPlugin", null, null), candidate);
        Assert.True(Directory.Exists(aside));
        Assert.True(Directory.Exists(copy));
        Assert.Equal([new InstalledPlugin(null) { Current = new PluginCopy("DemoPlugin", "DemoPlugin", "DemoPlugin", null) }], PluginList().Current.Plugins);
    }

    // 手動放的資料夾被排隊的新版換掉時，plugins.json 裡同一筆的 Current 就是它，不能再記一次
    [Fact]
    public void Prepare_ManuallyPlacedFolderWithAQueuedVersion_IsTheFallback()
    {
        InstallOldVersion();
        var next = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(PluginsFolder, next));
        var entry = new InstalledPlugin("demo")
        {
            Current = new PluginCopy("DemoPlugin", "DemoPlugin", "示範插件", new Version(0, 1, 0)),
            Pending = new PluginCopy(next, "DemoPlugin", "示範插件", new Version(0, 2, 0)),
        };
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins([entry]));

        var candidate = Assert.Single(Create().Prepare());

        Assert.Equal(
            new PluginCandidate(
                new Plugins.Packages.PluginFolder(Path.Combine(PluginsFolder, next), "DemoPlugin"), new Plugins.Packages.PluginFolder(Installed, "DemoPlugin"), "demo", "示範插件", new(0, 2, 0), new(0, 1, 0)),
            candidate);
        Assert.Equal([entry], PluginList().Current.Plugins);
    }

    // ApplyPending 在同一個資料夾裡換版本，所以每次啟動都要重新記下載入的是哪一版
    [Fact]
    public void Commit_UpdatesTheManuallyPlacedFolder_EveryStart_OnlyWhenItChanged()
    {
        InstallOldVersion();
        var installer = Create();
        var candidate = Assert.Single(installer.Prepare());
        var info = new PluginInfo("demo", "示範插件", "測試用", new Version(0, 1, 0), Host, "M4 4h16v12H7l-3 4z", "#7E57C2");

        installer.Commit([new CandidateResult(candidate, true, null, info)]);

        var updated = new InstalledPlugin("demo") { Current = new PluginCopy("DemoPlugin", "DemoPlugin", "示範插件", new Version(0, 1, 0)) };
        Assert.Equal([updated], PluginList().Current.Plugins);
        Assert.Contains("\"0.1.0\"", File.ReadAllText(PluginListPath));

        installer = Create();
        installer.Commit([new CandidateResult(Assert.Single(installer.Prepare()), true, null, info with { Version = new Version(0, 2, 0) })]);

        Assert.Equal(new Version(0, 2, 0), Assert.Single(PluginList().Current.Plugins).Current!.Version);

        var unchanged = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(PluginListPath, unchanged);
        installer = Create();
        installer.Commit([new CandidateResult(Assert.Single(installer.Prepare()), true, null, info with { Version = new Version(0, 2, 0) })]);

        Assert.Equal(unchanged, File.GetLastWriteTimeUtc(PluginListPath));
    }

    // 別人寫的插件不一定照約定給版本。沒有給的話記成 null，換版失敗時才不會寫「現在用的是 0.1.0」這種舊的版本
    [Fact]
    public void Commit_ManuallyPlacedPluginWithoutAVersion_IsRecordedWithoutOne()
    {
        InstallOldVersion();
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins(
            [new InstalledPlugin("demo") { Current = new PluginCopy("DemoPlugin", "DemoPlugin", "示範插件", new Version(0, 1, 0)) }]));
        var installer = Create();
        var info = new PluginInfo("demo", "示範插件", "測試用", null!, Host, "M4 4h16v12H7l-3 4z", "#7E57C2");

        installer.Commit([new CandidateResult(Assert.Single(installer.Prepare()), true, null, info)]);

        Assert.Null(Assert.Single(PluginList().Current.Plugins).Current!.Version);
    }

    // plugins.json 一個識別碼只能有一筆，手動放的資料夾裝的插件已經從檔案裝過的話，不記它的識別碼
    [Fact]
    public void Commit_DoesNotGiveTheManuallyPlacedFolderAnIdThatIsTaken()
    {
        InstallOldVersion();
        var installed = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(PluginsFolder, installed));
        var entry = new InstalledPlugin("demo") { Current = new PluginCopy(installed, "DemoPlugin", "示範插件", new Version(0, 2, 0)) };
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins([entry]));
        var installer = Create();
        var manual = installer.Prepare()[1];
        var info = new PluginInfo("demo", "示範插件", "測試用", new Version(0, 1, 0), Host, "M4 4h16v12H7l-3 4z", "#7E57C2");

        installer.Commit([new CandidateResult(manual, true, null, info)]);

        Assert.Equal(
            [entry, new InstalledPlugin(null) { Current = new PluginCopy("DemoPlugin", "DemoPlugin", "示範插件", new Version(0, 1, 0)) }],
            PluginList().Current.Plugins);
    }

    // plugins.json 可能被改過。指到 plugins 外面的紀錄不能拿來載入，Commit 也不能刪到外面的資料夾
    [Theory]
    [InlineData("..", "DemoPlugin")]
    [InlineData("..\\outside", "outside")]
    [InlineData("C:outside", "C:outside")]
    [InlineData("0123456789abcdef0123456789abcdef", "..\\..\\DemoPlugin")]
    public void Prepare_DropsRecordsThatPointOutsideThePluginsFolder(string folder, string mainName)
    {
        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "不是插件");
        Directory.CreateDirectory(Path.Combine(PluginsFolder, "0123456789abcdef0123456789abcdef"));
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins([new InstalledPlugin("demo") { Current = new PluginCopy(folder, mainName, "示範插件", new Version(0, 1, 0)) }]));

        var installer = Create();
        Assert.Empty(installer.Prepare());
        installer.Commit([]);

        Assert.Empty(PluginList().Current.Plugins);
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.Contains("不能用", LogText);
    }

    // plugins.json 不見的話，從插件檔裝的資料夾不能當成沒記錄的刪掉，要從說明檔重建
    [Fact]
    public void Prepare_RebuildsThePluginList_FromTheManifests_WhenItIsMissing()
    {
        var old = InstalledFolder("10000000000000000000000000000000", "demo", "0.2.0");
        var next = InstalledFolder("20000000000000000000000000000000", "demo", "0.3.0");
        var sameVersion = InstalledFolder("30000000000000000000000000000000", "demo", "0.3.0");
        var oldest = InstalledFolder("40000000000000000000000000000000", "demo", "0.1.0");
        var mail = InstalledFolder("50000000000000000000000000000000", "mail", "1.0.0", "信件");
        var noManifest = Directory.CreateDirectory(Path.Combine(PluginsFolder, "60000000000000000000000000000000")).FullName;
        var brokenManifest = Directory.CreateDirectory(Path.Combine(PluginsFolder, "70000000000000000000000000000000")).FullName;
        File.WriteAllText(Path.Combine(brokenManifest, PluginManifest.FileName), "{ 這不是 JSON");

        var candidates = Create().Prepare();

        Assert.Equal(
            [
                new PluginCandidate(new(next, "DemoPlugin"), new(old, "DemoPlugin"), "demo", "示範插件", new(0, 3, 0), new(0, 2, 0)),
                new PluginCandidate(new(mail, "DemoPlugin"), null, "mail", "信件", null, null),
            ],
            candidates);
        Assert.Equal(
            [
                new InstalledPlugin("demo") { Current = Copy(old, "0.2.0"), Pending = Copy(next, "0.3.0") },
                new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") },
            ],
            PluginList().Current.Plugins);
        Assert.Equal([old, next, mail], Directory.GetDirectories(PluginsFolder).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(sameVersion));
        Assert.False(Directory.Exists(oldest));
        Assert.False(Directory.Exists(noManifest));
        Assert.False(Directory.Exists(brokenManifest));
        Assert.Contains("重建 plugins.json", LogText);
    }

    // 只有 plugins.json 不見或壞掉時才重建。有記錄的話，沒記錄的資料夾是安裝到一半留下的
    [Fact]
    public void Prepare_DoesNotRebuild_WhenThePluginListIsReadable()
    {
        var installed = InstalledFolder("10000000000000000000000000000000", "demo", "0.2.0");
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins([]));

        Assert.Empty(Create().Prepare());

        Assert.False(Directory.Exists(installed));
    }

    // Prepare 存不進去時，plugins.json 讀出來的還是整理前、有 null 的清單
    [Fact]
    public void Commit_SkipsEmptyRecords_WhenThePluginListCannotBeSaved()
    {
        InstallOldVersion();
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(PluginListPath, """{ "Plugins": [ null ] }""");
        var installer = Create();
        var info = new PluginInfo("demo", "示範插件", "測試用", new Version(0, 1, 0), Host, "M4 4h16v12H7l-3 4z", "#7E57C2");

        using (new FileStream(PluginListPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var candidate = Assert.Single(installer.Prepare());
            installer.Commit([new CandidateResult(candidate, true, null, info)]);
        }

        // 確定兩次都存不進去，測到的是這個情況
        Assert.Equal("""{ "Plugins": [ null ] }""", File.ReadAllText(PluginListPath));
    }

    // 從插件檔裝的資料夾：名稱是 32 個十六進位字，裡面有主檔和說明檔
    private string InstalledFolder(string name, string id, string version, string pluginName = "示範插件")
    {
        var folder = Directory.CreateDirectory(Path.Combine(PluginsFolder, name)).FullName;
        File.WriteAllBytes(Path.Combine(folder, "DemoPlugin.dll"), DemoDll.Value);
        File.WriteAllText(
            Path.Combine(folder, PluginManifest.FileName),
            new PluginManifest("DemoPlugin", id, pluginName, Version.Parse(version), new Version(0, 1, 0)).ToJson());
        return folder;
    }

    private static PluginCopy Copy(string folder, string version, string name = "示範插件") =>
        new(Path.GetFileName(folder), "DemoPlugin", name, Version.Parse(version));

    // 換版本時放到旁邊的舊版 0.0.1，plugins 裡還沒有這個插件
    private string LeaveOldVersionAside()
    {
        var aside = Directory.CreateDirectory(Path.Combine(InstallsFolder, $".old-DemoPlugin-{Guid.NewGuid():N}")).FullName;
        File.WriteAllBytes(Path.Combine(aside, "DemoPlugin.dll"), DemoDll.Value);
        File.WriteAllText(Path.Combine(aside, "version.txt"), "0.0.1");
        return aside;
    }

    // plugins 是指到別顆硬碟的 junction：路徑的磁碟機代號一樣，搬進搬出 plugins 時 Windows 卻回 ERROR_NOT_SAME_DEVICE
    private void MoveAcrossJunction(string source, string target) =>
        MoveWithinOneDrive(source, target, new IOException("系統無法將檔案移到不同的磁碟機。", unchecked((int)0x80070011)));

    // plugins 在另一顆硬碟：Directory.Move 看到磁碟機代號不同就丟 IOException
    private void MoveBetweenDrives(string source, string target) =>
        MoveWithinOneDrive(source, target, new IOException("來源和目的地的磁碟機不同，不能搬。"));

    private void MoveWithinOneDrive(string source, string target, IOException acrossDrives)
    {
        if (IsInPlugins(source) != IsInPlugins(target)) throw acrossDrives;
        FolderMove.Move(source, target);

        bool IsInPlugins(string path) => Path.GetFullPath(path).StartsWith(PluginsFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    // 裝好 0.1.0，再放一個新版沒有的檔案
    private void InstallOldVersion()
    {
        var installer = Create();
        installer.Stage(Package("0.1.0"));
        Assert.Empty(installer.ApplyPending());
        File.WriteAllText(Path.Combine(Installed, "old.txt"), "舊版才有的檔案");
    }

    private string VersionOnDisk() => File.ReadAllText(Path.Combine(Installed, "version.txt"));

    private FileStream LockQueuedFile() =>
        new(Path.Combine(InstallsFolder, "DemoPlugin", "version.txt"), FileMode.Open, FileAccess.Read, FileShare.None);

    // 放一個不是 Stage 建立的排隊資料夾。manifest 是 null 的話沒有說明檔
    private void QueueFolder(string name, string? manifest)
    {
        var folder = Directory.CreateDirectory(Path.Combine(InstallsFolder, name)).FullName;
        File.WriteAllBytes(Path.Combine(folder, $"{name}.dll"), DemoDll.Value);
        if (manifest is not null) File.WriteAllText(Path.Combine(folder, PluginManifest.FileName), manifest);
    }

    // 每呼叫一次就是重開一次程式
    private PluginInstaller Create() => new(DataFolder, PluginsFolder, _log);

    private JsonStore<InstalledPlugins> PluginList() => new(PluginListPath, InstalledPlugins.Empty);

    // 「插件」畫面拿到的已安裝清單和沒有載入的清單，都來自 PluginManager
    private PluginManager Load(string pluginsFolder)
    {
        var data = Directory.CreateDirectory(Path.Combine(_root.FullName, $"manager-{Guid.NewGuid():N}")).FullName;
        var store = new NotificationStore(Path.Combine(data, "notifications.dat"), new MemorySecretStore(), _time);
        var center = new NotificationCenter(store, new FakeToastService(), _time);
        _centers.Add(center);

        var settings = new JsonStore<AppSettings>(Path.Combine(data, "settings.json"), AppSettings.Default);
        var manager = new PluginManager(settings, new TestSecretStore(), center, _log, data, _time);
        _managers.Add(manager);
        manager.LoadAll(PluginFolder.Candidates(pluginsFolder));
        return manager;
    }

    // version.txt 寫的是插件檔的版本，看得出資料夾裡是哪一版
    private static PluginPackage Package(
        string version, string name = "示範插件", string folder = "DemoPlugin", (string Name, string Text)[]? extra = null)
    {
        var manifest = new PluginManifest(folder, "demo", name, Version.Parse(version), Host);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, PluginManifest.FileName, Encoding.UTF8.GetBytes(manifest.ToJson()));
            Add(zip, $"{folder}.dll", DemoDll.Value);
            Add(zip, "version.txt", Encoding.UTF8.GetBytes(version));
            foreach (var (entry, text) in extra ?? []) Add(zip, entry, Encoding.UTF8.GetBytes(text));
        }

        return PluginPackage.Read(stream.ToArray(), Host);
    }

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        using var data = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        data.Write(content);
    }
}
