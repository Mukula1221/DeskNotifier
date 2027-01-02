using System.Runtime.Versioning;
using DeskKit.Core.Storage;
using DeskNotifier.App.Removal;
using DeskNotifier.App.Updates;
using Microsoft.Win32;

namespace DeskNotifier.App.Tests;

// 會寫進這台電腦的 registry，所以都放在亂數名稱的測試位置底下，做完整個刪掉
[SupportedOSPlatform("windows")]
public sealed class UninstallEntryTests : IDisposable
{
    private readonly string _testKey = $@"Software\DeskKitTests-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-entry-");
    private readonly FileLog _log;

    public UninstallEntryTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS 沒有另外的移除程式");
        _log = new FileLog(Path.Combine(_root.FullName, "logs"), TimeProvider.System);
    }

    private string App => Path.Combine(_root.FullName, "app");

    private string Ours => $"\"{Path.Combine(App, "current", "Uninstall.exe")}\"";

    private string Original => $"\"{Path.Combine(App, "Update.exe")}\" --uninstall";

    private UninstallHook.Places Places => new($@"{_testKey}\Run", $@"{_testKey}\Approved", $@"{_testKey}\Classes") { UninstallKey = $@"{_testKey}\Uninstall\App" };

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);
        _root.Delete(recursive: true);
    }

    // 安裝工具每次更新都會寫回原本的，所以每次啟動都要換
    [Fact]
    public void Installed_ReplacesTheCommand_EveryTimeItIsChangedBack()
    {
        var place = Install(isPortable: false);
        for (var update = 0; update < 2; update++)
        {
            Register(App);
            UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);
            Assert.Equal((Ours, $"{Original} --silent"), Registered());
        }

        UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);
        Assert.Equal(Ours, Registered().Command);
    }

    [Fact]
    public void Installed_LeavesAnotherCopyAlone()
    {
        var place = Install(isPortable: false);
        Register(Path.Combine(_root.FullName, "app2"));

        UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);

        Assert.Equal(Original, Registered().Command);
    }

    // 換成不存在的程式的話，使用者就不能解除安裝了
    [Fact]
    public void Installed_WithoutTheUninstaller_KeepsTheOriginal()
    {
        var place = Install(isPortable: false);
        File.Delete(Path.Combine(App, "current", "Uninstall.exe"));
        Register(App);

        UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);

        Assert.Equal(Original, Registered().Command);
    }

    [Fact]
    public void Installed_WithoutAnEntry_DoesNotCreateOne()
    {
        UninstallEntry.Ensure(Install(isPortable: false), Places, usesDefaultData: true, _log);

        Assert.Null(Registry.CurrentUser.OpenSubKey(_testKey));
    }

    [Fact]
    public void Portable_PutsTheUninstallerOutside_AndKeepsItUpToDate()
    {
        var place = Install(isPortable: true);
        var outside = Path.Combine(App, "Uninstall.exe");

        UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);
        Assert.Equal("新的", File.ReadAllText(outside));

        File.WriteAllText(outside, "舊的");
        UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);
        Assert.Equal("新的", File.ReadAllText(outside));
    }

    // 直接點兩下不會帶 --data-folder，移除的會是平常那一份的設定，例如從試用版刪到真的設定
    [Fact]
    public void Portable_WithItsOwnDataFolder_HasNoUninstallerOutside()
    {
        var place = Install(isPortable: true);

        UninstallEntry.Ensure(place, Places, usesDefaultData: false, _log);

        Assert.False(File.Exists(Path.Combine(App, "Uninstall.exe")));
    }

    // 放不進去只是少一個方便的入口，不能讓程式打不開
    [Fact]
    public void Portable_WhenItCannotBeWritten_OnlyWritesTheLog()
    {
        var place = Install(isPortable: true);
        Directory.CreateDirectory(Path.Combine(App, "Uninstall.exe"));

        UninstallEntry.Ensure(place, Places, usesDefaultData: true, _log);

        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_root.FullName, "logs")));
    }

    [Theory]
    [InlineData("startup")]
    [InlineData("toast")]
    [InlineData("installed")]
    [InlineData("nothing")]
    [InlineData("itself")]
    public void OtherCopy_IsFoundWhereverItIsRegistered(string where)
    {
        var place = Install(isPortable: true);
        var other = Path.Combine(_root.FullName, "app2");
        Create(other, "current/DeskNotifier.exe", "Update.exe");
        var program = Path.Combine(where == "itself" ? App : other, "current", "DeskNotifier.exe");
        if (where is "startup" or "itself") Set(Places.RunKey, "DeskNotifier", $"\"{program}\" --background");
        if (where == "installed") Set(Places.UninstallKey!, "InstallLocation", other);
        if (where == "toast")
        {
            Set($@"{Places.ClassesKey}\AppUserModelId\DeskNotifier", "CustomActivator", "{6F2A1C3B-8D4E-4F5A-9B0C-1D2E3F405164}");
            Set($@"{Places.ClassesKey}\CLSID\{{6F2A1C3B-8D4E-4F5A-9B0C-1D2E3F405164}}\LocalServer32", "", program);
        }

        Assert.Equal(where is "nothing" or "itself" ? null : other, RemovalInfo.FindOtherCopy(place, "DeskNotifier", Places));

        // 只看，不會刪掉另一份的登記
        if (where != "toast") return;
        using var toast = Registry.CurrentUser.OpenSubKey($@"{Places.ClassesKey}\AppUserModelId\DeskNotifier");
        Assert.NotNull(toast);
    }

    private RemovalPlace Install(bool isPortable)
    {
        Create(App, "current/DeskNotifier.exe", "current/Uninstall.exe", "Update.exe");
        Directory.CreateDirectory(Path.Combine(App, "current", "portable"));
        File.WriteAllText(Path.Combine(App, "current", "portable", "Uninstall.exe"), "新的");
        if (isPortable) Create(App, ".portable");
        return RemovalPlace.At(App)!;
    }

    private void Register(string root)
    {
        Set(Places.UninstallKey!, "InstallLocation", root);
        Set(Places.UninstallKey!, "UninstallString", Original);
        Set(Places.UninstallKey!, "QuietUninstallString", $"{Original} --silent");
    }

    private (string? Command, string? Quiet) Registered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Places.UninstallKey!);
        return (key?.GetValue("UninstallString") as string, key?.GetValue("QuietUninstallString") as string);
    }

    private static void Set(string key, string name, string value)
    {
        using var opened = Registry.CurrentUser.CreateSubKey(key);
        opened.SetValue(name, value);
    }

    private static void Create(string folder, params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
    }
}
