using DeskNotifier.App.Removal;

namespace DeskNotifier.App.Tests;

public sealed class RemovalPlaceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Find_OnWindows_TellsInstalledFromPortable(bool isPortable)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "macOS 的資料夾不一樣");
        Create("current/DeskNotifier.exe", "Update.exe");
        if (isPortable) Create(".portable");

        var expected = new RemovalPlace(_root.FullName, isPortable ? RemovalKind.Portable : RemovalKind.Installed);
        Assert.Equal(expected, RemovalPlace.Find(Path.Combine(_root.FullName, "current") + Path.DirectorySeparatorChar));
        Assert.Equal(expected, RemovalPlace.At(_root.FullName));
    }

    // 開發時從 bin 執行，或使用者把 current 單獨搬出來用：刪哪裡都不對
    [Theory]
    [InlineData("current/DeskNotifier.exe")]
    [InlineData("Update.exe")]
    [InlineData("bin/DeskNotifier.exe", "Update.exe")]
    public void Find_AnythingElse_IsNull(params string[] files)
    {
        Create(files);

        Assert.Null(RemovalPlace.Find(Path.Combine(_root.FullName, "current")));
        Assert.Null(RemovalPlace.Find(Path.Combine(_root.FullName, "bin")));
        Assert.Null(RemovalPlace.At(_root.FullName));
    }

    [Fact]
    public void At_AFolderThatIsGone_IsNull() => Assert.Null(RemovalPlace.At(Path.Combine(_root.FullName, "沒有")));

    [Fact]
    public void Find_OnMac_IsTheWholeApp()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "只有 macOS 的程式是 .app");
        Create("Desk Notifier.app/Contents/MacOS/DeskNotifier", "Desk Notifier.app/Contents/Resources/app/DeskNotifier.dll");
        var app = Path.Combine(_root.FullName, "Desk Notifier.app");

        Assert.Equal(new RemovalPlace(app, RemovalKind.Mac), RemovalPlace.Find(Path.Combine(app, "Contents", "MacOS") + "/"));
        Assert.Equal(new RemovalPlace(app, RemovalKind.Mac), RemovalPlace.Find(Path.Combine(app, "Contents", "Resources", "app")));
        Assert.Equal(new RemovalPlace(app, RemovalKind.Mac), RemovalPlace.At(app));
        Assert.Null(RemovalPlace.Find(_root.FullName));
    }

    private void Create(params string[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(_root.FullName, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
    }
}
