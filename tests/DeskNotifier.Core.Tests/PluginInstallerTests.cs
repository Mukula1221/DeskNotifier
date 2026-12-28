using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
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
        FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));
    }

    [Fact]
    public void Stage_PutsTheFilesInANewFolderUnderPlugins_AndQueuesThem()
    {
        var installer = Create();
        var changes = 0;
        installer.Changed += () => changes++;

        installer.Stage(Package("0.1.0"));

        var folder = Assert.Single(Directory.GetDirectories(PluginsFolder));
        var name = Path.GetFileName(folder);
        Assert.Matches("^[0-9a-f]{32}$", name);
        Assert.True(File.Exists(Path.Combine(folder, "DemoPlugin.dll")));
        Assert.True(File.Exists(Path.Combine(folder, PluginManifest.FileName)));
        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 1, 0), name, true)], installer.Pending);
        Assert.Equal(new InstalledPlugin("demo") { Pending = Copy(folder, "0.1.0") }, Assert.Single(PluginList().Current.Plugins));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Stage_SameIdAgain_ReplacesTheQueuedCopy_AndDeletesIt()
    {
        var installer = Create();
        installer.Stage(Package("0.2.0"));
        var first = Assert.Single(Directory.GetDirectories(PluginsFolder));

        installer.Stage(Package("0.3.0"));

        var second = Assert.Single(Directory.GetDirectories(PluginsFolder));
        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 3, 0), Path.GetFileName(second), true)], installer.Pending);
        Assert.NotEqual(first, second);
        Assert.Equal("0.3.0", File.ReadAllText(Path.Combine(second, "version.txt")));
        Assert.Equal(new InstalledPlugin("demo") { Pending = Copy(second, "0.3.0") }, Assert.Single(PluginList().Current.Plugins));
    }

    // 手動放的資料夾裝的插件，plugins.json 已經有一筆。新版排進同一筆，手動放的資料夾還是現在用的那一份
    [Fact]
    public void Stage_ManuallyPlacedPlugin_QueuesIntoItsOwnRecord()
    {
        InstallOldVersion();
        var installer = Create();
        var info = new PluginInfo("demo", "示範插件", "測試用", new Version(0, 1, 0), Host, "M4 4h16v12H7l-3 4z", "#7E57C2");
        installer.Commit([new CandidateResult(Assert.Single(installer.Prepare()), true, null, info)]);

        installer.Stage(Package("0.2.0"));

        var queued = Assert.Single(Directory.GetDirectories(PluginsFolder), f => f != Installed);
        Assert.Equal(
            new InstalledPlugin("demo") { Current = new PluginCopy("DemoPlugin", "DemoPlugin", "示範插件", new Version(0, 1, 0)), Pending = Copy(queued, "0.2.0") },
            Assert.Single(PluginList().Current.Plugins));
    }

    [Fact]
    public void Stage_LeavesNothing_WhenWritingFails()
    {
        // plugins 是檔案的話，裡面建不了資料夾
        File.WriteAllText(PluginsFolder, "不是資料夾");
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins([new InstalledPlugin("mail") { Current = new PluginCopy(NewFolderName(), "Mail", "信件", new Version(1, 0)) }]));
        var before = File.ReadAllText(PluginListPath);
        var installer = Create();

        var error = Assert.Throws<PluginInstallException>(() => installer.Stage(Package("0.1.0")));

        Assert.Equal("插件存不進去，詳細內容在 log", error.Message);
        Assert.IsAssignableFrom<IOException>(error.InnerException);
        Assert.Equal("不是資料夾", File.ReadAllText(PluginsFolder));
        Assert.Equal([DataFolder, LogFolder], Directory.GetDirectories(_root.FullName).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.GetDirectories(DataFolder));
        Assert.Equal(before, File.ReadAllText(PluginListPath));
        Assert.Empty(installer.Pending);
        Assert.Contains(error.InnerException!.GetType().Name, LogText);
    }

    // 解好了，plugins.json 卻存不進去：解好的資料夾也要拿掉，不然下次啟動前都是沒記錄的資料夾
    [Fact]
    public void Stage_LeavesNothing_WhenThePluginListCannotBeSaved()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins([]));
        var before = File.ReadAllText(PluginListPath);
        var installer = Create();

        PluginInstallException error;
        using (new FileStream(PluginListPath, FileMode.Open, FileAccess.Read, FileShare.None))
            error = Assert.Throws<PluginInstallException>(() => installer.Stage(Package("0.1.0")));

        // Windows 換掉開著的檔案時回的是拒絕存取，不是檔案使用中
        Assert.IsType<UnauthorizedAccessException>(error.InnerException);
        Assert.StartsWith("插件存不進去", error.Message);
        Assert.Empty(Directory.GetDirectories(PluginsFolder));
        Assert.Equal(before, File.ReadAllText(PluginListPath));
        Assert.Empty(installer.Pending);
    }

    // 解好的資料夾被別的程式開著，例如檔案總管或防毒軟體，改不了名
    [Fact]
    public void Stage_LockedFile_SaysWhyInChinese()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        var installer = new PluginInstaller(DataFolder, PluginsFolder, _log, (source, target) =>
        {
            using var held = Path.GetFileName(source).StartsWith(PluginsDirectory.StagePrefix, StringComparison.Ordinal) ? HeldFolder.Open(source) : null;
            FolderMove.Move(source, target);
        });

        var error = Assert.Throws<PluginInstallException>(() => installer.Stage(Package("0.1.0")));

        Assert.Equal("插件存不進去：檔案被其他程式使用中，可能是防毒軟體", error.Message);
        Assert.Equal(unchecked((int)0x80070020), error.InnerException!.HResult);
        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(installer.Pending);
    }

    // 原本排隊的那一份被防毒軟體開著，刪不掉。新版照樣排好，原本那一份下次啟動再刪
    [Fact]
    public void Stage_ReplacedQueuedCopyThatCannotBeDeleted_IsDeletedAtTheNextStart()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var installer = Create();
        installer.Stage(Package("0.2.0"));
        var first = Assert.Single(Directory.GetDirectories(PluginsFolder));

        using (new FileStream(Path.Combine(first, "version.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            installer.Stage(Package("0.3.0"));

        var second = Assert.Single(Directory.GetDirectories(PluginsFolder), f => f != first);
        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 3, 0), Path.GetFileName(second), true)], installer.Pending);
        Assert.True(Directory.Exists(first));

        Create().Prepare();

        Assert.False(Directory.Exists(first));
        Assert.Equal("0.3.0", File.ReadAllText(Path.Combine(Assert.Single(Directory.GetDirectories(PluginsFolder)), "version.txt")));
    }

    // 還沒呼叫 Prepare、plugins.json 又不見時，存進去的清單不能只有這次裝的，不然下次啟動會刪掉沒記到的插件
    [Fact]
    public void Stage_BeforePrepare_WithoutAPluginList_KeepsTheInstalledPlugins()
    {
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");

        Create().Stage(Package("0.1.0"));

        var queued = Assert.Single(Directory.GetDirectories(PluginsFolder), f => f != mail);
        Assert.Equal(
            [new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") }, new InstalledPlugin("demo") { Pending = Copy(queued, "0.1.0") }],
            PluginList().Current.Plugins);

        Assert.Equal(2, Create().Prepare().Count);
        Assert.True(Directory.Exists(mail));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void PrepareProblems_HasNoFolder()
    {
        InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        var installer = Create();

        using (DenyListing(PluginsFolder))
        {
            installer.Prepare();
        }

        var problem = Assert.Single(installer.PrepareProblems);
        Assert.Null(problem.Folder);
        Assert.Null(problem.Id);
    }

    // plugins.json 不見，放插件的資料夾也列不出來，重建不了。這時候存進去的清單會少了裝好的插件
    [Fact]
    [SupportedOSPlatform("windows")]
    public void Stage_WhenThePluginListCannotBeRebuilt_InstallsNothing()
    {
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        var installer = Create();

        PluginInstallException error;
        using (DenyListing(PluginsFolder))
        {
            Assert.Empty(installer.Prepare());
            Assert.NotEmpty(installer.PrepareProblems);
            error = Assert.Throws<PluginInstallException>(() => installer.Stage(Package("0.1.0")));
        }

        Assert.Equal("插件存不進去，詳細內容在 log", error.Message);
        Assert.False(File.Exists(PluginListPath));
        Assert.Equal([mail], Directory.GetDirectories(PluginsFolder));
        Assert.Empty(installer.Pending);
        Assert.Contains("還沒從插件資料夾重建好", LogText);
    }

    [Fact]
    public void Pending_IsReadBackByANewInstaller()
    {
        var installer = Create();
        installer.Stage(Package("0.2.0"));
        var folder = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder)));

        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 2, 0), folder, true)], installer.Pending);
        Assert.Equal(installer.Pending, Create().Pending);
    }

    // 第一次改名失敗、要等的時候才放開檔案，不靠計時。電腦很忙時放開晚到，測試也不會失敗
    [Fact]
    public void FolderMove_WaitsForABriefLock()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而改不了名");
        var source = Directory.CreateDirectory(Path.Combine(_root.FullName, "source"));
        var target = Path.Combine(_root.FullName, "target");
        var file = new FileStream(Path.Combine(source.FullName, "busy.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var waits = new List<TimeSpan>();

        try
        {
            FolderMove.Move(source.FullName, target, wait =>
            {
                waits.Add(wait);
                file.Dispose();
            });
        }
        finally
        {
            file.Dispose();
        }

        Assert.Equal([TimeSpan.FromMilliseconds(250)], waits);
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

    // 資料夾名稱和主檔名稱都和插件檔不同，識別碼一樣就是同一個插件
    [Fact]
    public void Check_SameIdAsInstalled_IsAReplace_WithItsVersion()
    {
        var folder = new PluginFolder();
        folder.AddDemoPlugin("DemoCopy");
        var manager = Load(folder.Path);
        var current = Assert.Single(manager.Plugins).Info.Version;

        var check = Create().Check(Package("0.2.0", "示範插件二"), manager.Plugins, manager.Broken);

        Assert.Equal(new InstallCheck(InstallKind.Replace, current), check);
    }

    [Fact]
    public void Check_SameNameDifferentId_IsNew()
    {
        var folder = new PluginFolder();
        folder.Add("DemoPlugin", () => new FakePlugin { Info = new FakePlugin().Info with { Id = "other", Name = "示範插件", MinimumHostVersion = Host } });
        var manager = Load(folder.Path);
        Assert.Equal("示範插件", Assert.Single(manager.Plugins).Info.Name);
        BrokenPlugin[] broken = [new("示範插件", "讀不了主檔"), new("DemoPlugin", "讀不了主檔")];

        var check = Create().Check(Package("0.1.0"), manager.Plugins, broken);

        Assert.Equal(new InstallCheck(InstallKind.New, null), check);
    }

    // 沒有載入的插件不在 installed 裡，要看 plugins.json。現在用的那一份不知道版本，或還沒有現在用的那一份時是 null
    [Fact]
    public void Check_SameIdAsAQueuedOrRecordedPlugin_IsAReplace()
    {
        var installer = Create();
        installer.Stage(Package("0.2.0"));

        Assert.Equal(new InstallCheck(InstallKind.Replace, null), installer.Check(Package("0.3.0"), [], []));

        PluginList().Update(_ => new InstalledPlugins(
            [new InstalledPlugin("demo") { Current = new PluginCopy(NewFolderName(), "DemoPlugin", "示範插件", new Version(0, 1, 0)) }]));

        Assert.Equal(new InstallCheck(InstallKind.Replace, new Version(0, 1, 0)), Create().Check(Package("0.3.0"), [], []));
    }

    // 開頭是 . 的資料夾不是安裝流程建的，不知道是什麼，不能刪，也不能當成插件載入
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

    // 開發時會直接換掉手動放的資料夾裡的檔案，所以每次啟動都要重新記下載入的是哪一版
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
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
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

    // 排隊的新版沒有載入，Commit 拿掉排隊。「插件」畫面要收到通知，拿掉「重新啟動後才會裝好」
    [Fact]
    public void Commit_DroppingAQueuedCopy_RaisesChangedOnce()
    {
        Create().Stage(Package("0.2.0"));
        var installer = Create();
        var changes = 0;
        installer.Changed += () => changes++;
        var candidate = Assert.Single(installer.Prepare());
        Assert.Equal(0, changes);

        installer.Commit([new CandidateResult(candidate, false, "示範插件 0.2.0 的檔案壞了，裝不上去，詳細內容在 log")]);

        Assert.Empty(installer.Pending);
        Assert.Equal(1, changes);
    }

    // 載入過的 DLL 被這個程式鎖住，資料夾要等下次啟動才刪
    [Fact]
    public void MarkRemoved_Installed_RecordsRemovalAndKeepsFolderUntilRestart()
    {
        var (installer, folder) = InstallAndRestart();
        var changes = 0;
        installer.Changed += () => changes++;
        Assert.True(installer.IsListReady);

        Assert.Equal(RemoveMark.Removed, installer.MarkRemoved(folder));

        Assert.True(Directory.Exists(Path.Combine(PluginsFolder, folder)));
        Assert.Equal([new PendingRemoval("demo", "示範插件")], installer.Removals);
        Assert.Empty(installer.Pending);
        Assert.Equal(1, changes);
        Assert.Equal(
            new InstalledPlugin("demo") { Name = "示範插件", IsRemoving = true, Discard = [folder] },
            Assert.Single(PluginList().Current.Plugins));
    }

    // 沒按「重新啟動」就關掉程式，下次啟動照樣刪
    [Fact]
    public void Prepare_AfterMarkRemoved_DeletesFolderAndRecord()
    {
        var (installer, folder) = InstallAndRestart();
        installer.MarkRemoved(folder);

        var next = Create();
        Assert.Equal([new PendingRemoval("demo", "示範插件")], next.Removals);

        Assert.Empty(next.Prepare());

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(PluginList().Current.Plugins);
        Assert.Empty(next.Removals);
    }

    [Fact]
    public void MarkRemoved_PendingOnly_DeletesNowAndReturnsInstallCancelled()
    {
        var installer = Create();
        installer.Stage(Package("0.1.0"));
        var folder = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder)));
        var changes = 0;
        installer.Changed += () => changes++;

        Assert.Equal(RemoveMark.InstallCancelled, installer.MarkRemoved(folder));

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(installer.Pending);
        Assert.Empty(installer.Removals);
        Assert.Empty(PluginList().Current.Plugins);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void MarkRemoved_WithPendingUpdate_DeletesPendingNowAndCurrentAtRestart()
    {
        var (installer, current) = InstallAndRestart("0.1.0");
        installer.Stage(Package("0.2.0"));
        var queued = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder), f => Path.GetFileName(f) != current));
        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 2, 0), queued, false)], installer.Pending);

        Assert.Equal(RemoveMark.Removed, installer.MarkRemoved(queued));

        Assert.Equal([Path.Combine(PluginsFolder, current)], Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(installer.Pending);
        Assert.Equal([new PendingRemoval("demo", "示範插件")], installer.Removals);

        Assert.Empty(Create().Prepare());

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(PluginList().Current.Plugins);
    }

    // 刪不掉的手動放的資料夾還在 plugins 裡，不能被當成新放的資料夾再記一次
    [Fact]
    public void MarkRemoved_ManualFolder_IsNotAddedBackByPrepare()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        InstallOldVersion();
        var installer = Create();
        Assert.Single(installer.Prepare());

        Assert.Equal(RemoveMark.Removed, installer.MarkRemoved("DemoPlugin"));
        Assert.Equal([new PendingRemoval(null, "DemoPlugin")], installer.Removals);

        var next = Create();
        using (HeldFolder.Open(Installed))
            Assert.Empty(next.Prepare());

        Assert.True(Directory.Exists(Installed));
        Assert.Equal(
            new InstalledPlugin(null) { Name = "DemoPlugin", IsRemoving = true, Discard = ["DemoPlugin"] },
            Assert.Single(PluginList().Current.Plugins));

        Assert.Empty(Create().Prepare());

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(PluginList().Current.Plugins);
    }

    // 開發時常把建置輸出的資料夾用 junction 接進 plugins，移除時不能刪到建置輸出
    [Fact]
    public void Prepare_RemovedManualJunction_DeletesOnlyTheLink()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "junction 只有 Windows 有。");
        var target = Directory.CreateDirectory(Path.Combine(_root.FullName, "build-output")).FullName;
        File.WriteAllBytes(Path.Combine(target, "DemoPlugin.dll"), DemoDll.Value);
        Directory.CreateDirectory(PluginsFolder);
        CreateJunction(Installed, target);
        var installer = Create();
        Assert.Single(installer.Prepare());
        installer.MarkRemoved("DemoPlugin");

        Assert.Empty(Create().Prepare());

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.True(File.Exists(Path.Combine(target, "DemoPlugin.dll")));
        Assert.Empty(PluginList().Current.Plugins);
    }

    // 排定移除後又裝同一個插件，新版載入失敗時不能退回被移除的那一份
    [Fact]
    public void Stage_AfterMarkRemoved_DoesNotFallBackToRemovedCopy()
    {
        var (installer, removed) = InstallAndRestart("0.1.0");
        installer.MarkRemoved(removed);

        installer.Stage(Package("0.2.0"));

        var queued = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder), f => Path.GetFileName(f) != removed));
        Assert.Equal([new PendingInstall("demo", "示範插件", new Version(0, 2, 0), queued, true)], installer.Pending);
        Assert.Empty(installer.Removals);

        var next = Create();
        var candidate = Assert.Single(next.Prepare());

        Assert.Null(candidate.Fallback);
        Assert.Equal(Path.Combine(PluginsFolder, queued), candidate.First.Path);
        Assert.False(Directory.Exists(Path.Combine(PluginsFolder, removed)));

        next.Commit([new CandidateResult(candidate, false, "示範插件 0.2.0 的檔案壞了，裝不上去，詳細內容在 log")]);

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(PluginList().Current.Plugins);
    }

    [Fact]
    public void Prepare_RemovedFolderStillLocked_KeepsRemovalAndDoesNotLoad()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為資料夾開著而改不了名、刪不掉");
        var (installer, folder) = InstallAndRestart();
        installer.MarkRemoved(folder);
        var path = Path.Combine(PluginsFolder, folder);

        var next = Create();
        using (HeldFolder.Open(path))
            Assert.Empty(next.Prepare());
        next.Commit([]);

        // Commit 拿掉這一筆的話，下次啟動資料夾變成沒有記錄，手動放的會被當成新的再載入
        Assert.True(Directory.Exists(path));
        Assert.Equal([new PendingRemoval("demo", "示範插件")], next.Removals);
        Assert.Equal(
            new InstalledPlugin("demo") { Name = "示範插件", IsRemoving = true, Discard = [folder] },
            Assert.Single(PluginList().Current.Plugins));

        var last = Create();
        Assert.Empty(last.Prepare());

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(last.Removals);
        Assert.Empty(PluginList().Current.Plugins);
    }

    [Fact]
    public void MarkRemoved_ListCannotBeSaved_ThrowsAndChangesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因為檔案開著而存不進去、刪不掉");
        var (installer, folder) = InstallAndRestart("0.1.0");
        installer.Stage(Package("0.2.0"));
        var before = File.ReadAllText(PluginListPath);
        var folders = Directory.GetFileSystemEntries(PluginsFolder).Order(StringComparer.Ordinal).ToList();
        var pending = installer.Pending;

        PluginInstallException error;
        using (new FileStream(PluginListPath, FileMode.Open, FileAccess.Read, FileShare.None))
            error = Assert.Throws<PluginInstallException>(() => installer.MarkRemoved(folder));

        Assert.Equal("沒辦法移除，已安裝的插件紀錄存不進去。可能有別的程式正開著這個檔案，關掉之後再試一次", error.Message);
        Assert.Equal(before, File.ReadAllText(PluginListPath));
        Assert.Equal(folders, Directory.GetFileSystemEntries(PluginsFolder).Order(StringComparer.Ordinal));
        Assert.Equal(pending, installer.Pending);
        Assert.Empty(installer.Removals);
    }

    // plugins.json 不見，放插件的資料夾也列不出來，重建不了。這時候存進去的清單會少了裝好的插件
    [Fact]
    [SupportedOSPlatform("windows")]
    public void MarkRemoved_ListNotReady_Throws()
    {
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        var installer = Create();

        PluginInstallException error;
        using (DenyListing(PluginsFolder))
        {
            Assert.False(installer.IsListReady);
            error = Assert.Throws<PluginInstallException>(() => installer.MarkRemoved(Path.GetFileName(mail)));
        }

        Assert.Equal("沒辦法移除，已安裝的插件紀錄存不進去。可能有別的程式正開著這個檔案，關掉之後再試一次", error.Message);
        Assert.True(Directory.Exists(mail));
        Assert.False(File.Exists(PluginListPath));
        Assert.Empty(installer.Removals);
        Assert.True(installer.IsListReady);
    }

    // 「插件」畫面的選單每次更新都會讀 IsListReady，不能每讀一次就記一筆 log。真的移除失敗時才記
    [Fact]
    [SupportedOSPlatform("windows")]
    public void IsListReady_WhenNotReady_DoesNotWriteTheLog()
    {
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        var installer = Create();

        using (DenyListing(PluginsFolder))
        {
            var before = LogText;
            for (var i = 0; i < 3; i++) Assert.False(installer.IsListReady);
            Assert.Equal(before, LogText);

            Assert.Throws<PluginInstallException>(() => installer.MarkRemoved(Path.GetFileName(mail)));
        }

        Assert.Contains(nameof(UnauthorizedAccessException), LogText);
    }

    [Fact]
    public void IsRecorded_CurrentQueuedAndDiscarded_AreRecordedWithoutWriting()
    {
        var (installer, current) = InstallAndRestart("0.1.0");
        installer.Stage(Package("0.2.0"));
        var queued = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder), f => Path.GetFileName(f) != current));
        var before = File.ReadAllText(PluginListPath);

        Assert.True(installer.IsRecorded(current));
        Assert.True(installer.IsRecorded(queued));
        Assert.True(installer.IsRecorded(queued.ToUpperInvariant()));
        Assert.False(installer.IsRecorded(NewFolderName()));
        Assert.Equal(before, File.ReadAllText(PluginListPath));

        // 排定移除後，現在用的那一份記在重新啟動時要刪的資料夾裡，排隊的那一份已經刪掉
        installer.MarkRemoved(current);

        Assert.True(installer.IsRecorded(current));
        Assert.False(installer.IsRecorded(queued));
    }

    // 新裝的插件載入失敗，Commit 拿掉那一筆。「插件」畫面沒有載入的那一列還指著那個資料夾
    [Fact]
    public void IsRecorded_FailedNewInstallDroppedByCommit_IsFalse()
    {
        Create().Stage(Package("0.1.0"));
        var folder = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder)));
        var installer = Create();
        var candidate = Assert.Single(installer.Prepare());
        Assert.True(installer.IsRecorded(folder));

        installer.Commit([new CandidateResult(candidate, false, "示範插件 0.1.0 的檔案壞了，裝不上去，詳細內容在 log")]);

        Assert.False(installer.IsRecorded(folder));
    }

    // plugins.json 不見、還沒重建好時，放插件的資料夾裡從插件檔裝的都會記進去。列不出來的話不知道，當成有記著
    [Fact]
    [SupportedOSPlatform("windows")]
    public void IsRecorded_BeforeRebuild_LooksAtThePluginsFolder()
    {
        var mail = Path.GetFileName(InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件"));
        var installer = Create();

        Assert.True(installer.IsRecorded(mail));
        Assert.False(installer.IsRecorded(NewFolderName()));

        using (DenyListing(PluginsFolder))
        {
            var before = LogText;
            Assert.True(installer.IsRecorded(NewFolderName()));
            Assert.Equal(before, LogText);
        }

        Assert.False(File.Exists(PluginListPath));
    }

    [Fact]
    public void MarkRemoved_UnknownFolder_Throws()
    {
        var (installer, _) = InstallAndRestart();
        var before = File.ReadAllText(PluginListPath);

        Assert.Throws<ArgumentException>(() => installer.MarkRemoved(NewFolderName()));

        Assert.Equal(before, File.ReadAllText(PluginListPath));
    }

    [Fact]
    public void OldPluginsJsonWithoutNewFields_LoadsAsNotRemoving()
    {
        var name = NewFolderName();
        var folder = InstalledFolder(name, "demo", "0.1.0");
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(PluginListPath, $$"""
            { "Plugins": [ { "Id": "demo", "Current": { "Folder": "{{name}}", "MainName": "DemoPlugin", "Name": "示範插件", "Version": "0.1.0" } } ] }
            """);
        var installer = Create();

        var plugin = Assert.Single(PluginList().Current.Plugins);
        Assert.False(plugin.IsRemoving);
        Assert.Empty(plugin.Discard);
        Assert.Null(plugin.Name);
        Assert.Empty(installer.Removals);

        var candidate = Assert.Single(installer.Prepare());

        Assert.Equal(Path.Combine(PluginsFolder, name), candidate.First.Path);
        Assert.True(Directory.Exists(folder));
    }

    // 排定移除後又裝了同一個插件，再移除排隊的那一份：被移除那一份還沒刪，紀錄要留著，下次啟動才刪得到
    [Fact]
    public void MarkRemoved_QueuedAfterRemoval_CancelsInstallAndKeepsRemoval()
    {
        var (installer, removed) = InstallAndRestart("0.1.0");
        installer.MarkRemoved(removed);
        installer.Stage(Package("0.2.0"));
        var queued = Path.GetFileName(Assert.Single(Directory.GetDirectories(PluginsFolder), f => Path.GetFileName(f) != removed));

        Assert.Equal(RemoveMark.InstallCancelled, installer.MarkRemoved(queued));

        Assert.Equal([Path.Combine(PluginsFolder, removed)], Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(installer.Pending);
        Assert.Equal([new PendingRemoval("demo", "示範插件")], installer.Removals);

        Assert.Empty(Create().Prepare());

        Assert.Empty(Directory.GetFileSystemEntries(PluginsFolder));
        Assert.Empty(PluginList().Current.Plugins);
    }

    // 被移除的插件重新啟動前還是載入著的，再裝一次不能說成「換掉 0.1.0」
    [Fact]
    public void Check_AfterMarkRemoved_IsNew()
    {
        var loaded = new PluginFolder();
        loaded.AddDemoPlugin("DemoCopy");
        var manager = Load(loaded.Path);
        var (installer, folder) = InstallAndRestart();
        Assert.Equal(InstallKind.Replace, installer.Check(Package("0.2.0"), manager.Plugins, manager.Broken).Kind);

        installer.MarkRemoved(folder);

        Assert.Equal(new InstallCheck(InstallKind.New, null), installer.Check(Package("0.2.0"), manager.Plugins, manager.Broken));

        installer.Stage(Package("0.2.0"));

        Assert.Equal(new InstallCheck(InstallKind.Replace, null), installer.Check(Package("0.3.0"), manager.Plugins, manager.Broken));
    }

    // plugins.json 可能被改過。要刪的資料夾不是 plugins 裡的資料夾的話，什麼都不刪，拿掉那一筆
    [Theory]
    [InlineData("..")]
    [InlineData("..\\outside")]
    [InlineData("C:outside")]
    public void Prepare_DiscardOutsideThePluginsFolder_DeletesNothing(string discard)
    {
        if (discard.Contains(':')) Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 的 : 是磁碟代號，其他系統是一般的資料夾名稱。");

        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "不是插件");
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins(
        [
            new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") },
            new InstalledPlugin("demo") { Name = "示範插件", IsRemoving = true, Discard = [discard] },
        ]));

        Assert.Single(Create().Prepare());

        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.True(Directory.Exists(mail));
        Assert.Equal([new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") }], PluginList().Current.Plugins);
        Assert.Contains("不能用", LogText);
    }

    // 平常會對照 plugins 裡真的有的資料夾。列不出來的時候沒得對照，記到外面去的還是不能載入
    [Theory]
    [InlineData("..")]
    [InlineData("..\\outside")]
    [SupportedOSPlatform("windows")]
    public void Prepare_RecordOutsideThePluginsFolder_IsNotLoaded_WhenTheFolderCannotBeListed(string folder)
    {
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins(
        [
            new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") },
            new InstalledPlugin("demo") { Current = new PluginCopy(folder, folder, "示範插件", null) },
        ]));
        using var denied = DenyListing(PluginsFolder);

        var candidate = Assert.Single(Create().Prepare());

        Assert.Equal("mail", candidate.Id);
        Assert.Contains("不能用", LogText);
    }

    // 要刪的資料夾同時是別的插件現在用的那一份時，不能刪
    [Fact]
    public void Prepare_DiscardOfAnotherPluginsFolder_KeepsIt()
    {
        var mail = InstalledFolder(NewFolderName(), "mail", "1.0.0", "信件");
        Directory.CreateDirectory(DataFolder);
        PluginList().Update(_ => new InstalledPlugins(
        [
            new InstalledPlugin("demo") { Name = "示範插件", IsRemoving = true, Discard = [Path.GetFileName(mail)] },
            new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") },
        ]));

        var candidate = Assert.Single(Create().Prepare());

        Assert.Equal("mail", candidate.Id);
        Assert.True(Directory.Exists(mail));
        Assert.Equal([new InstalledPlugin("mail") { Current = Copy(mail, "1.0.0", "信件") }], PluginList().Current.Plugins);
    }

    // 從插件檔裝好、重新啟動載入過的示範插件。回傳的 installer 是載入後的那一次啟動
    private (PluginInstaller Installer, string Folder) InstallAndRestart(string version = "0.1.0")
    {
        Create().Stage(Package(version));
        var installer = Create();
        var candidate = Assert.Single(installer.Prepare());
        var info = new PluginInfo("demo", "示範插件", "測試用", Version.Parse(version), Host, "M4 4h16v12H7l-3 4z", "#7E57C2");
        installer.Commit([new CandidateResult(candidate, true, null, info)]);
        return (installer, Path.GetFileName(candidate.First.Path));
    }

    private static void CreateJunction(string link, string target)
    {
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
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

    private static string NewFolderName() => Guid.NewGuid().ToString("N");

    // 手動放的示範插件 0.1.0，再放一個新版沒有的檔案
    private void InstallOldVersion()
    {
        Directory.CreateDirectory(Installed);
        File.WriteAllBytes(Path.Combine(Installed, "DemoPlugin.dll"), DemoDll.Value);
        File.WriteAllText(Path.Combine(Installed, "version.txt"), "0.1.0");
        File.WriteAllText(Path.Combine(Installed, "old.txt"), "舊版才有的檔案");
    }

    // 拿掉列出資料夾內容的權限，像防毒軟體或權限設定暫時擋住
    [SupportedOSPlatform("windows")]
    private static Undo DenyListing(string folder)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "用 Windows 的檔案權限擋住列出資料夾");
        var info = new DirectoryInfo(folder);
        var access = info.GetAccessControl();
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        access.AddAccessRule(deny);
        info.SetAccessControl(access);
        var undo = new Undo(() =>
        {
            access.RemoveAccessRule(deny);
            info.SetAccessControl(access);
        });

        try
        {
            Directory.GetDirectories(folder);
        }
        catch (UnauthorizedAccessException)
        {
            return undo;
        }

        undo.Dispose();
        Assert.Skip("這個程序不受檔案權限限制，例如從 Git Bash 啟動、開著備份權限的系統管理員。");
        return undo;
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
        var manager = new PluginManager(settings, new TestSecretStore(), center, _log, data, _time, new InProcessPluginLauncher());
        _managers.Add(manager);
        manager.LoadAll(PluginFolder.Candidates(pluginsFolder));
        return manager;
    }

    // version.txt 寫的是插件檔的版本，看得出資料夾裡是哪一版
    internal static PluginPackage Package(string version, string name = "示範插件") => PluginPackage.Read(PackageBytes(version, name: name), Host);

    internal static byte[] PackageBytes(string version, string id = "demo", string name = "示範插件")
    {
        var manifest = new PluginManifest("DemoPlugin", id, name, Version.Parse(version), Host);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, PluginManifest.FileName, Encoding.UTF8.GetBytes(manifest.ToJson()));
            Add(zip, "DemoPlugin.dll", DemoDll.Value);
            Add(zip, "version.txt", Encoding.UTF8.GetBytes(version));
        }

        return stream.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        // 預設是現在的時間，固定下來，同一版每次打包的 SHA-256 才會一樣
        entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var data = entry.Open();
        data.Write(content);
    }

    private sealed class Undo(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
