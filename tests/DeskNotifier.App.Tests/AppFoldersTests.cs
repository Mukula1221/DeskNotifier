using DeskNotifier.App.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.Tests;

public sealed class AppFoldersTests
{
    private static readonly string Trial = Path.Combine(Path.GetTempPath(), "desk-notifier-trial");

    [Fact]
    public void HostReleases_DefaultsToTheMainRepository()
    {
        Assert.Equal(DeskNotifierReleases.Host, AppFolders.FromArguments([]).HostReleases);
        Assert.Equal("--background", AppFolders.FromArguments([]).StartupArguments);
    }

    [Fact]
    public void HostReleases_CanBeSwapped_AndIsKeptForStartingWithWindows()
    {
        var test = AppFolders.FromArguments(["--host-releases", "https://github.com/someone/desk-notifier-test/releases"]);

        Assert.Equal(new Uri("https://github.com/someone/desk-notifier-test/releases"), test.HostReleases);
        Assert.Equal("--background --host-releases \"https://github.com/someone/desk-notifier-test/releases\"", test.StartupArguments);
        Assert.Equal(PluginReleases.Default, test.PluginReleases);
    }

    // macOS 的開機啟動一項一個寫進設定檔，加了引號的話，引號會變成路徑的一部分
    [Fact]
    public void StartupArgumentList_IsTheSameWithoutQuotes()
    {
        var spaced = Trial + " 2";
        var folders = AppFolders.FromArguments(["--data-folder", spaced, "--plugin-folder", Trial, "--plugin-releases", "https://github.com/someone/plugins/releases"]);

        Assert.Equal(
            ["--background", "--data-folder", spaced, "--plugin-folder", Trial, "--plugin-releases", "https://github.com/someone/plugins/releases"],
            folders.StartupArgumentList);
        Assert.Equal(folders, AppFolders.FromArguments([.. folders.StartupArgumentList]));
        Assert.Equal(["--background"], AppFolders.FromArguments([]).StartupArgumentList);
    }

    [Theory]
    [InlineData("http://github.com/someone/test/releases")]
    [InlineData("https://user:secret@github.com/someone/test/releases")]
    [InlineData("file:///C:/releases")]
    [InlineData("releases")]
    public void HostReleases_OnlyTakesHttps(string address)
    {
        var error = Assert.Throws<ArgumentException>(() => AppFolders.FromArguments(["--host-releases", address]));

        Assert.Equal("啟動參數 --host-releases 後面要接 https 的網址。", error.Message);
    }

    [Fact]
    public void HostReleases_WithoutAnAddress_IsExplained()
    {
        Assert.Equal("啟動參數 --host-releases 後面要接 https 的網址。", Assert.Throws<ArgumentException>(() => AppFolders.FromArguments(["--host-releases"])).Message);
    }

    [Fact]
    public void IsDefaultData_OnlyForTheUsualFolder()
    {
        Assert.True(AppFolders.FromArguments([]).IsDefaultData);
        // Windows 和 macOS 的路徑平常不分大小寫，換個寫法還是同一個資料夾
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), AppFolders.FromArguments(["--data-folder", AppFolders.FromArguments([]).Data.ToUpperInvariant()]).IsDefaultData);
        Assert.True(AppFolders.FromArguments(["--host-releases", "https://github.com/someone/test/releases"]).IsDefaultData);
        Assert.False(AppFolders.FromArguments(["--data-folder", Trial]).IsDefaultData);
    }

    [Theory]
    [InlineData(false, new string[0], false)]
    [InlineData(true, new[] { "--data-folder", "TRIAL" }, false)]
    [InlineData(true, new[] { "--host-releases", "https://github.com/someone/test/releases" }, true)]
    [InlineData(true, new string[0], true)]
    [InlineData(true, new[] { "--background" }, true)]
    public void HostUpdates_OnlyForAnInstalledCopyWithTheUsualFolder(bool isInstalled, string[] args, bool enabled)
    {
        var folders = AppFolders.FromArguments([.. args.Select(a => a == "TRIAL" ? Trial : a)]);

        Assert.Equal(enabled, HostUpdatePolicy.IsEnabled(isInstalled, folders));
    }
}
