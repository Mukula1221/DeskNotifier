using System.Runtime.Versioning;
using DeskKit.Platform;
using DeskNotifier.App.Removal;
using DeskNotifier.App.Updates;
using DeskNotifier.Core;
using DeskNotifier.Core.Tests;
using Microsoft.Win32;

namespace DeskNotifier.App.Tests;

/// <summary>
/// 移除程式的每一步。位置全部是假的：資料夾在暫存資料夾，registry 在亂數名稱的測試位置底下，密碼庫是假的，
/// 不會動到這台電腦真的 Desk Notifier。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ProgramRemovalTests : IDisposable
{
    private const string Clsid = "{6F2A1C3B-8D4E-4F5A-9B0C-1D2E3F405163}";

    private readonly string _testKey = $@"Software\DeskKitTests-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-removal-");
    private readonly TestSecretStore _secrets = new();

    public ProgramRemovalTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS 用真的程式試，看 packaging/macos/try.sh");

    private string ProgramFolder => Path.Combine(_root.FullName, "程式");

    private string DataFolder => Path.Combine(_root.FullName, "資料");

    private string InstallerLog => Path.Combine(_root.FullName, "velopack", "velopack_DeskNotifierApp.log");

    // 系統替這個程式記的東西，例如 macOS 的偏好設定
    private string SystemFile => Path.Combine(_root.FullName, "Preferences", "app.plist");

    private AppFolders Folders => new(DataFolder, Path.Combine(DataFolder, "plugins"));

    private RemovalTargets Targets => new(
        new UninstallHook.Places($@"{_testKey}\Run", $@"{_testKey}\Approved", $@"{_testKey}\Classes"), $@"{_testKey}\ToastSettings", [InstallerLog], [SystemFile], null)
    {
        LongestClose = TimeSpan.FromMilliseconds(300), LongestRetry = TimeSpan.FromMilliseconds(300), LongestUninstall = TimeSpan.FromMilliseconds(500),
    };

    public void Dispose()
    {
        if (OperatingSystem.IsWindows()) Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);
        FileRetry.WhenNobodyHoldsTheFile(() => _root.Delete(recursive: true));
    }

    // 設計「兩個選項各刪什麼」那張表
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Run_RemovesWhatTheTableSays(bool isPortable, bool keepData)
    {
        var place = Install(isPortable ? RemovalKind.Portable : RemovalKind.Installed);
        using var removal = Create(place);

        var result = await removal.RunAsync(keepData);

        Assert.True(result.CouldClose);
        Assert.Empty(result.Failures);
        Assert.Empty(result.KeptFolders);
        Assert.False(Directory.Exists(place.Root), "程式還在");
        Assert.Equal(!keepData, removal.RemovedEverything);
        Assert.False(File.Exists(InstallerLog), "安裝工具的 log 還在");
        Assert.Equal((false, false, false, false), (Has("Run", Folders.InstanceName), Has("Approved", Folders.InstanceName), HasKey($@"Classes\AppUserModelId\{Folders.InstanceName}"), HasKey($@"Classes\CLSID\{Clsid}")));

        Assert.Equal(keepData, File.Exists(Path.Combine(DataFolder, "settings.json")));
        Assert.Equal(keepData, Directory.Exists(DataFolder));
        Assert.Equal(keepData, File.Exists(SystemFile));
        Assert.Equal(keepData, HasKey($@"ToastSettings\{Folders.InstanceName}"));
        Assert.Equal(keepData ? ["connection/demo/password@abc", "connection/mail/login@def", "connection/mail/login@def#1/0", "store-key"] : [], _secrets.Names.Order(StringComparer.Ordinal));
    }

    // 刪到一半的設定比沒刪更難處理，所以程式關不掉的話什麼都不刪
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_WhenTheProgramCannotBeClosed_DeletesNothing(bool keepData)
    {
        var place = Install(RemovalKind.Portable);
        using var removal = Create(place, closes: false);

        var result = await removal.RunAsync(keepData);

        Assert.False(result.CouldClose);
        AssertNothingDeleted(place);
    }

    // 安裝版和免安裝版共用同一份設定。另一份還開著時刪掉設定，它會再寫回來
    [Fact]
    public async Task Run_RemovingEverything_WhileAnotherCopyIsOpen_DeletesNothing()
    {
        var place = Install(RemovalKind.Portable);
        using var other = SingleInstance.TryStart(Folders.InstanceName, () => { });
        Assert.NotNull(other);
        using var removal = Create(place);

        Assert.False((await removal.RunAsync(keepData: false)).CouldClose);
        AssertNothingDeleted(place);

        // 只移除這一份的話，不影響另一份
        Assert.True((await removal.RunAsync(keepData: true)).CouldClose);
        Assert.False(Directory.Exists(place.Root));
        Assert.True(Directory.Exists(DataFolder));
    }

    // 移除到一半又打開 Desk Notifier 的話不能真的啟動，要把移除的視窗叫到前面
    [Fact]
    public async Task Run_KeepsTheProgramFromStarting()
    {
        var place = Install(RemovalKind.Portable);
        using var removal = Create(place);
        using var startedAgain = new ManualResetEventSlim();
        removal.StartedAgain += startedAgain.Set;
        await removal.RunAsync(keepData: false);

        Assert.Null(SingleInstance.TryStart(Folders.InstanceName, () => { }));
        Assert.True(startedAgain.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Run_WhenSomethingIsInUse_DoesTheRest_AndFinishesNextTime()
    {
        var place = Install(RemovalKind.Portable);
        _secrets.FailsToDelete = name => name.StartsWith("connection/", StringComparison.Ordinal);
        using var removal = Create(place);
        var held = new FileStream(Path.Combine(DataFolder, "notifications.dat"), FileMode.Open, FileAccess.Read, FileShare.None);

        var first = await removal.RunAsync(keepData: false);

        Assert.True(first.CouldClose);
        Assert.Equal([DataFolder, SystemText.Current.SecretPlace], first.Failures.Select(f => f.Where));
        Assert.False(Directory.Exists(place.Root));
        Assert.False(File.Exists(Path.Combine(DataFolder, "settings.json")));
        Assert.DoesNotContain("store-key", _secrets.Names);

        // 設定檔已經刪掉了，第二次還是要認得這是自己的資料夾
        held.Dispose();
        _secrets.FailsToDelete = _ => false;
        var second = await removal.RunAsync(keepData: false);

        Assert.Empty(second.Failures);
        Assert.False(Directory.Exists(DataFolder));
        Assert.Empty(_secrets.Names);
    }

    [Fact]
    public async Task Run_InstalledThatTheInstallerCannotRemove_IsListed()
    {
        var place = Install(RemovalKind.Installed);
        using var removal = new ProgramRemoval(place, Folders, Targets, _secrets, TimeProvider.System) { AnotherIsOpen = _ => false, CloseAll = (_, _) => true, Uninstall = (_, _) => { } };

        var result = await removal.RunAsync(keepData: true);

        Assert.Equal([place.Root], result.Failures.Select(f => f.Where));
    }

    // 資料夾裡的連結只刪連結本身，連到的地方可能是使用者別的資料
    [Fact]
    public async Task Run_NeverFollowsLinks()
    {
        var place = Install(RemovalKind.Portable);
        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "別的資料"));
        File.WriteAllText(Path.Combine(outside.FullName, "重要.txt"), "");
        Junction(Path.Combine(DataFolder, "logs", "link"), outside.FullName);
        Junction(Path.Combine(place.Root, "current", "link"), outside.FullName);
        using var removal = Create(place);

        Assert.Empty((await removal.RunAsync(keepData: false)).Failures);

        Assert.False(Directory.Exists(DataFolder));
        Assert.False(Directory.Exists(place.Root));
        Assert.True(File.Exists(Path.Combine(outside.FullName, "重要.txt")));
    }

    // 使用者把整個資料資料夾搬到別的硬碟再連回來：連到的地方不刪，要告訴使用者在哪裡
    [Fact]
    public async Task Run_WhenTheDataFolderIsALink_SaysWhereTheDataIs()
    {
        var place = Install(RemovalKind.Portable);
        var moved = Path.Combine(_root.FullName, "搬走的資料");
        FileRetry.WhenNobodyHoldsTheFile(() => Directory.Move(DataFolder, moved));
        Junction(DataFolder, moved);
        using var removal = Create(place);

        var result = await removal.RunAsync(keepData: false);

        Assert.Equal([moved], result.Failures.Select(f => f.Where));
        Assert.True(File.Exists(Path.Combine(moved, "settings.json")));
        Assert.False(Directory.Exists(DataFolder));
    }

    [Fact]
    public async Task Run_Portable_KeepsTheUsersOwnFiles()
    {
        var place = Install(RemovalKind.Portable);
        var mine = Path.Combine(place.Root, "我的筆記.txt");
        File.WriteAllText(mine, "");
        using var removal = Create(place);

        var result = await removal.RunAsync(keepData: false);

        Assert.Empty(result.Failures);
        Assert.Equal([place.Root], result.KeptFolders);
        Assert.Equal([mine], Directory.EnumerateFileSystemEntries(place.Root));
    }

    // 啟動參數可以指到放了別的檔案的資料夾
    [Fact]
    public async Task Run_DataFolderTheUserChose_KeepsTheUsersOwnFiles()
    {
        var place = Install(RemovalKind.Portable);
        string[] mine = ["settings.json.bak", "專案/報告.txt", "我的筆記.txt"];
        foreach (var file in mine) Create(DataFolder, file);
        using var removal = Create(place);

        var result = await removal.RunAsync(keepData: false);

        Assert.Empty(result.Failures);
        Assert.Equal([DataFolder], result.KeptFolders);
        Assert.Equal(mine.Order(StringComparer.Ordinal), Directory.EnumerateFiles(DataFolder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(DataFolder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Empty(_secrets.Names);
    }

    // 漏了一個的話，完整移除之後會留著，還會說成是使用者自己的檔案
    [Fact]
    public async Task Run_DataFolderTheUserChose_DeletesEverythingWeWrite()
    {
        var place = Install(RemovalKind.Portable);
        foreach (var file in new[]
        {
            "settings.broken.json", ".settings.json.3f9a0c12d4e5b6a7.tmp", "notifications.broken.dat", "checkpoints/demo.json", "video-player/EBWebView/x", "pending-import.json", "restore-startup", "手動移除的步驟.txt",
            "downloads/x.dnplugin", "plugin-index.json", "plugin-index.json.sig", "plugin-updates.json", "plugin-sandboxes.json", "plugin-sandboxes/a/x",
            "host-downloads/x.nupkg", "host-index.json", "host-index.json.sig", "host-index-macos.json", "host-index-macos.json.sig", "host-update.json",
        }) Create(DataFolder, file);
        using var removal = Create(place);

        var result = await removal.RunAsync(keepData: false);

        Assert.Empty(result.Failures);
        Assert.Empty(result.KeptFolders);
        Assert.False(Directory.Exists(DataFolder), string.Join('、', Directory.Exists(DataFolder) ? Directory.GetFileSystemEntries(DataFolder) : []));
    }

    // 加了新的資料檔，移除時也要認得
    [Fact]
    public void OwnData_KnowsEveryDataFile() =>
        Assert.All(typeof(DataFiles).GetFields().Select(f => (string)f.GetRawConstantValue()!), name => Assert.True(OwnData.Contains(name), name));

    // 啟動參數指到別的資料夾時，裡面不是這個程式的檔案就不能刪
    [Fact]
    public async Task Run_DataFolderWithoutOurFiles_IsNotDeleted()
    {
        var place = Install(RemovalKind.Portable);
        foreach (var file in new[] { "settings.json", "plugins.json" }) File.Delete(Path.Combine(DataFolder, file));
        using var removal = Create(place);

        var result = await removal.RunAsync(keepData: false);

        Assert.Equal([DataFolder], result.Failures.Select(f => f.Where));
        Assert.True(File.Exists(Path.Combine(DataFolder, "notifications.dat")));
    }

    [Fact]
    public async Task Run_ProgramFolderThatHoldsTheData_IsNotDeleted()
    {
        var place = Install(RemovalKind.Portable);
        var inside = Path.Combine(place.Root, "data");
        FileRetry.WhenNobodyHoldsTheFile(() => Directory.Move(DataFolder, inside));
        using var removal = new ProgramRemoval(place, new AppFolders(inside, Path.Combine(inside, "plugins")), Targets, _secrets, TimeProvider.System) { AnotherIsOpen = _ => false, CloseAll = (_, _) => true };

        var result = await removal.RunAsync(keepData: true);

        Assert.Equal([place.Root], result.Failures.Select(f => f.Where));
        Assert.True(File.Exists(Path.Combine(inside, "settings.json")));
        Assert.True(Directory.Exists(Path.Combine(place.Root, "current")));
    }

    // 程式正常結束時，通知套件會自己刪掉「點通知要啟動哪個程式」，只留下名稱，看不出是哪一份的。
    // 開著的另一份用的是別的名稱時（換過資料資料夾），不能因此留著這一份的
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public async Task Run_NotificationNameWithoutAProgram_StaysOnlyForAnotherCopy(bool hasAnother, bool unrelatedIsOpen, bool stays)
    {
        var place = Install(RemovalKind.Portable);
        Registry.CurrentUser.DeleteSubKeyTree($@"{_testKey}\Classes\CLSID\{Clsid}");
        if (hasAnother)
        {
            var other = Path.Combine(_root.FullName, "另一份");
            foreach (var file in new[] { "current/DeskNotifier.exe", "Update.exe" }) Create(other, file);
            Set("Run", Folders.InstanceName, $"\"{Path.Combine(other, "current", "DeskNotifier.exe")}\" --background");
        }

        using var removal = Create(place, anotherIsOpen: unrelatedIsOpen);
        Assert.Empty((await removal.RunAsync(keepData: true)).Failures);

        Assert.Equal(stays, HasKey($@"Classes\AppUserModelId\{Folders.InstanceName}"));
    }

    // 移除會刪掉開機啟動的登記。不記住的話，裝回來之後會變成關的，下次開機就收不到通知
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task Run_KeepingData_RemembersWhetherItStartedWithTheSystem(bool keepData, bool startedWithSystem, bool remembers)
    {
        var place = Install(RemovalKind.Portable);
        using var removal = Create(place, startsWithSystem: startedWithSystem);

        Assert.Empty((await removal.RunAsync(keepData)).Failures);
        Assert.Equal(remembers, File.Exists(Path.Combine(DataFolder, "restore-startup")));
    }

    // 兩份共用安裝工具的 log，開著的那一份會一直拿著，那不是沒刪乾淨
    [Fact]
    public async Task Run_WhileAnotherCopyIsOpen_LeavesTheSharedLog()
    {
        var place = Install(RemovalKind.Portable);
        using var held = new FileStream(InstallerLog, FileMode.Open, FileAccess.Read, FileShare.None);
        using var removal = Create(place, anotherIsOpen: true);

        Assert.Empty((await removal.RunAsync(keepData: true)).Failures);
        Assert.True(File.Exists(InstallerLog));
    }

    [Fact]
    public async Task Run_KeepsWhatBelongsToAnotherCopy()
    {
        var place = Install(RemovalKind.Portable, registeredProgram: Path.Combine(_root.FullName, "另一份", "current", "DeskNotifier.exe"));
        using var removal = Create(place);

        Assert.Empty((await removal.RunAsync(keepData: true)).Failures);

        Assert.Equal((true, true, true, true), (Has("Run", Folders.InstanceName), Has("Approved", Folders.InstanceName), HasKey($@"Classes\AppUserModelId\{Folders.InstanceName}"), HasKey($@"Classes\CLSID\{Clsid}")));
    }

    private ProgramRemoval Create(RemovalPlace place, bool closes = true, bool anotherIsOpen = false, bool startsWithSystem = false) => new(place, Folders, Targets, _secrets, TimeProvider.System)
    {
        CloseAll = (_, _) => closes, AnotherIsOpen = _ => anotherIsOpen, StartsWithSystem = () => startsWithSystem,

        // 安裝工具做的事：刪掉整個安裝資料夾
        Uninstall = (root, _) => Directory.Delete(root, recursive: true),
    };

    private RemovalPlace Install(RemovalKind kind, string? registeredProgram = null)
    {
        foreach (var file in new[] { "current/DeskNotifier.exe", "current/Uninstall.exe", "packages/app.nupkg", "Desk Notifier.exe", "Update.exe", "Uninstall.exe" }) Create(ProgramFolder, file);
        if (kind == RemovalKind.Portable) Create(ProgramFolder, ".portable");
        foreach (var file in new[] { "settings.json", "plugins.json", "notifications.dat", "contents/a.dat", "plugins/x/y.dll", "backups/before-1.0.0/settings.json", "logs/2027-01-02.log" }) Create(DataFolder, file);
        Create(_root.FullName, "velopack/velopack_DeskNotifierApp.log");
        Create(_root.FullName, "Preferences/app.plist");
        foreach (var name in new[] { "connection/demo/password@abc", "connection/mail/login@def", "connection/mail/login@def#1/0", "store-key" }) _secrets.Write(name, "x");

        var program = registeredProgram ?? Path.Combine(ProgramFolder, "current", "DeskNotifier.exe");
        Set("Run", Folders.InstanceName, $"\"{program}\" --background");
        Set("Approved", Folders.InstanceName, "x");
        Set($@"Classes\AppUserModelId\{Folders.InstanceName}", "CustomActivator", Clsid);
        Set($@"Classes\CLSID\{Clsid}\LocalServer32", "", program);
        Set($@"ToastSettings\{Folders.InstanceName}", "Enabled", "1");
        return RemovalPlace.At(ProgramFolder)!;
    }

    private void AssertNothingDeleted(RemovalPlace place)
    {
        Assert.Equal(place, RemovalPlace.At(place.Root));
        Assert.True(File.Exists(Path.Combine(DataFolder, "settings.json")));
        Assert.True(File.Exists(InstallerLog));
        Assert.Equal(4, _secrets.Names.Count);
        Assert.True(Has("Run", Folders.InstanceName));
        Assert.True(HasKey($@"ToastSettings\{Folders.InstanceName}"));
    }

    private static void Create(string folder, string file)
    {
        var path = Path.Combine(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    // 建立 junction 不用系統管理員權限，symbolic link 要
    private static void Junction(string link, string target)
    {
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
    }

    private void Set(string key, string name, string value)
    {
        using var opened = Registry.CurrentUser.CreateSubKey($@"{_testKey}\{key}");
        opened.SetValue(name, value);
    }

    private bool Has(string key, string name)
    {
        using var opened = Registry.CurrentUser.OpenSubKey($@"{_testKey}\{key}");
        return opened?.GetValue(name) is not null;
    }

    private bool HasKey(string key)
    {
        using var opened = Registry.CurrentUser.OpenSubKey($@"{_testKey}\{key}");
        return opened is not null;
    }
}
