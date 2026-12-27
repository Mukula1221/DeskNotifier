using DeskNotifier.App.Updates;

namespace DeskNotifier.App.Tests;

// 解除安裝會刪掉整個安裝資料夾，所以安裝資料夾和資料資料夾不能互相包含
public sealed class InstallPlaceTests
{
    private const string Local = @"C:\Users\someone\AppData\Local";

    [Fact]
    public void DataInsideTheInstallFolder_Overlaps()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.True(InstallPlace.Overlaps($@"{Local}\DeskNotifierApp", $@"{Local}\DeskNotifierApp\data"));
    }

    [Fact]
    public void InstallFolderInsideTheData_Overlaps()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.True(InstallPlace.Overlaps($@"{Local}\DeskNotifier\app", $@"{Local}\DeskNotifier"));
    }

    [Fact]
    public void TheSameFolder_Overlaps()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.True(InstallPlace.Overlaps($@"{Local}\DeskNotifier", $@"{Local}\DeskNotifier\"));
    }

    // DeskNotifierApp 的開頭是 DeskNotifier，但不在它裡面
    [Fact]
    public void SideBySide_DoesNotOverlap()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.False(InstallPlace.Overlaps($@"{Local}\DeskNotifierApp", $@"{Local}\DeskNotifier"));
        Assert.False(InstallPlace.Overlaps($@"{Local}\DeskNotifier", $@"{Local}\DeskNotifierApp"));
    }

    [Fact]
    public void DifferentCase_IsTheSameFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.True(InstallPlace.Overlaps($@"{Local}\DESKNOTIFIER\App", $@"{Local}\desknotifier"));
    }

    [Fact]
    public void RootOfADrive_ContainsEverythingOnIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.True(InstallPlace.Overlaps(@"D:\", @"D:\DeskNotifier"));
        Assert.False(InstallPlace.Overlaps(@"D:\", @"E:\DeskNotifier"));
    }

    [Theory]
    [InlineData("/private/var/folders/q2/p1t6/T/AppTranslocation/2F0D/d/Desk Notifier.app/Contents/MacOS/", true)]
    [InlineData("/Applications/Desk Notifier.app/Contents/MacOS/", false)]
    [InlineData("/Users/someone/Applications/Desk Notifier.app/Contents/MacOS/", false)]
    public void TemporaryCopyMadeByMacOS_IsRecognized(string folder, bool temporary) => Assert.Equal(temporary, InstallPlace.IsTemporaryCopy(folder));
}
