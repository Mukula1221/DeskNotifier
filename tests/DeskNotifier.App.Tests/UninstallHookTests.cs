using System.Runtime.Versioning;
using DeskKit.Platform.Sandbox;
using DeskNotifier.App.Plugins;
using DeskNotifier.App.Updates;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32;

namespace DeskNotifier.App.Tests;

// 會寫進這台電腦的 registry，所以都放在亂數名稱的測試位置底下，做完整個刪掉
[SupportedOSPlatform("windows")]
public sealed class UninstallHookTests : IDisposable
{
    private const string Name = "DeskNotifier";
    private const string Clsid = "{6F2A1C3B-8D4E-4F5A-9B0C-1D2E3F405162}";
    private const string Portable = @"D:\Tools\DeskNotifier\DeskNotifier.exe";

    private readonly string _testKey = $@"Software\DeskKitTests-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-uninstall-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    private readonly List<string> _containers = [];

    private string InstallRoot => Path.Combine(_root.FullName, "DeskNotifierApp");

    private string Installed => Path.Combine(InstallRoot, "current", "DeskNotifier.exe");

    private string DataFolder => Path.Combine(_root.FullName, "DeskNotifier");

    private UninstallHook.Places Places => new($@"{_testKey}\Run", $@"{_testKey}\Approved", $@"{_testKey}\Classes");

    public void Dispose()
    {
        if (OperatingSystem.IsWindows()) Registry.CurrentUser.DeleteSubKeyTree(_testKey, throwOnMissingSubKey: false);
        if (OperatingSystem.IsWindows()) foreach (var name in _containers) AppContainerSandbox.Delete(name);
        _root.Delete(recursive: true);
    }

    [Fact]
    public void Run_DeletesPluginSandboxes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        var name = SandboxedPluginLauncher.ContainerName($"DeskNotifierTest-{Guid.NewGuid():N}"[..25], "demo");
        _containers.Add(name);
        var sid = AppContainerSandbox.CreateOrOpen(name, "測試", []).Sid;
        Directory.CreateDirectory(DataFolder);
        new SandboxRecords(DataFolder).Add(name, "demo");

        UninstallHook.Run(InstallRoot, Name, DataFolder, Places, _time);

        Assert.False(SandboxedPluginLauncherTests.IsRegistered(sid));
    }

    [Fact]
    public void Run_ClearsAllFour_WhenTheyPointIntoTheInstallFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Installed, toast: Installed);

        UninstallHook.Run(InstallRoot, Name, DataFolder, Places, _time);

        Assert.Equal(new Left(false, false, false, false), LeftIn(Places));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Run_KeepsWhatPointsOutside_LikeAPortableCopy(bool startupIsOurs, bool toastIsOurs)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: startupIsOurs ? Installed : Portable, toast: toastIsOurs ? Installed : Portable);

        UninstallHook.Run(InstallRoot, Name, DataFolder, Places, _time);

        Assert.Equal(new Left(!startupIsOurs, !startupIsOurs, !toastIsOurs, !toastIsOurs), LeftIn(Places));
    }

    [Fact]
    public void Run_KeepsTheName_WhenItHasNoServerToCheck()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Installed, toast: Installed);
        Registry.CurrentUser.DeleteSubKeyTree($@"{Places.ClassesKey}\CLSID\{Clsid}");

        UninstallHook.Run(InstallRoot, Name, DataFolder, Places, _time);

        Assert.Equal(new Left(false, false, true, false), LeftIn(Places));
    }

    [Fact]
    public void Run_WithoutStartup_StillClearsTheTaskManagerSwitch()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Installed, toast: Installed);
        using (var run = Registry.CurrentUser.OpenSubKey(Places.RunKey, writable: true)) run!.DeleteValue(Name);

        UninstallHook.Run(InstallRoot, Name, DataFolder, Places, _time);

        Assert.Equal(new Left(false, false, false, false), LeftIn(Places));
    }

    // 名稱超過 255 個字的位置 Windows 不收，拿來當刪不掉的那一處，不用改 registry 的權限
    [Fact]
    public void Run_WhenStartupCannotBeRead_StillClearsTheToast()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Installed, toast: Installed);
        var broken = Places with { RunKey = $@"{_testKey}\{new string('r', 300)}" };

        UninstallHook.Run(InstallRoot, Name, DataFolder, broken, _time);

        Assert.Equal(new Left(true, true, false, false), LeftIn(Places));
    }

    [Fact]
    public void Run_WhenTheSwitchCannotBeCleared_StillClearsTheRest()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Installed, toast: Installed);
        var broken = Places with { ApprovedKey = $@"{_testKey}\{new string('a', 300)}" };

        UninstallHook.Run(InstallRoot, Name, DataFolder, broken, _time);

        Assert.Equal(new Left(false, true, false, false), LeftIn(Places));
    }

    [Fact]
    public void Run_WhenTheToastCannotBeCleared_StillClearsStartup()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Installed, toast: Installed);
        var broken = Places with { ClassesKey = $@"{_testKey}\{new string('c', 300)}" };

        UninstallHook.Run(InstallRoot, Name, DataFolder, broken, _time);

        Assert.Equal(new Left(false, false, true, true), LeftIn(Places));
    }

    [Fact]
    public void Run_WithNothingRegistered_DoesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");

        UninstallHook.Run(InstallRoot, Name, DataFolder, Places, _time);

        Assert.Equal(new Left(false, false, false, false), LeftIn(Places));
        Assert.Null(Registry.CurrentUser.OpenSubKey(_testKey));
    }

    // 使用者可能自己刪掉了資料資料夾。建立的話，解除安裝後反而多一個空的資料夾
    [Fact]
    public void Run_WithoutTheDataFolder_DoesNotCreateIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Register(Places, startup: Portable, toast: Installed);
        var broken = Places with { ClassesKey = $@"{_testKey}\{new string('c', 300)}" };

        UninstallHook.Run(InstallRoot, Name, DataFolder, broken, _time);

        Assert.False(Directory.Exists(DataFolder));
    }

    [Fact]
    public void Run_WritesWhatItKeptAndWhatFailed_IntoTheDataFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "解除安裝只有 Windows 版");
        Directory.CreateDirectory(DataFolder);
        Register(Places, startup: Portable, toast: Installed);
        var broken = Places with { ClassesKey = $@"{_testKey}\{new string('c', 300)}" };

        UninstallHook.Run(InstallRoot, Name, DataFolder, broken, _time);

        var log = File.ReadAllText(Path.Combine(DataFolder, "logs", "2026-12-20.log"));
        Assert.Contains(Portable, log);
        Assert.Contains(nameof(ArgumentException), log);
    }

    private static void Register(UninstallHook.Places places, string startup, string toast)
    {
        using (var run = Registry.CurrentUser.CreateSubKey(places.RunKey))
            run.SetValue(Name, $"\"{startup}\" --background");
        using (var approved = Registry.CurrentUser.CreateSubKey(places.ApprovedKey))
            approved.SetValue(Name, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        using (var name = Registry.CurrentUser.CreateSubKey($@"{places.ClassesKey}\AppUserModelId\{Name}"))
            name.SetValue("CustomActivator", Clsid);
        using (var server = Registry.CurrentUser.CreateSubKey($@"{places.ClassesKey}\CLSID\{Clsid}\LocalServer32"))
            server.SetValue("", toast);
    }

    private static Left LeftIn(UninstallHook.Places places)
    {
        using var run = Registry.CurrentUser.OpenSubKey(places.RunKey);
        using var approved = Registry.CurrentUser.OpenSubKey(places.ApprovedKey);
        using var name = Registry.CurrentUser.OpenSubKey($@"{places.ClassesKey}\AppUserModelId\{Name}");
        using var server = Registry.CurrentUser.OpenSubKey($@"{places.ClassesKey}\CLSID\{Clsid}");
        return new Left(run?.GetValue(Name) is not null, approved?.GetValue(Name) is not null, name is not null, server is not null);
    }

    private sealed record Left(bool Startup, bool Switch, bool Name, bool Server);
}
