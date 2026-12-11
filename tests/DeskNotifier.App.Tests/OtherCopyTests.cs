using DeskNotifier.App.Updates;

namespace DeskNotifier.App.Tests;

// 從解壓縮版搬過來時，舊的那一份可能還開著
public sealed class OtherCopyTests
{
    private const string Root = @"C:\Users\someone\AppData\Local\DeskNotifierApp";

    [Fact]
    public void ACopyElsewhere_IsOutside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.True(OtherCopy.IsOutside(@"D:\Tools\DeskNotifier-0.4.0\DeskNotifier.exe", Root));
        Assert.True(OtherCopy.IsOutside($@"{Root}2\current\DeskNotifier.exe", Root));
    }

    [Fact]
    public void OurOwnCopy_IsNotOutside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "路徑是 Windows 的寫法");
        Assert.False(OtherCopy.IsOutside($@"{Root}\current\DeskNotifier.exe", Root));
        Assert.False(OtherCopy.IsOutside($@"{Root.ToUpperInvariant()}\CURRENT\DeskNotifier.exe", Root));
    }

    // 別的帳號的程式讀不到路徑，不能說它是舊的那一份
    [Fact]
    public void UnknownPath_IsNotOutside()
    {
        Assert.False(OtherCopy.IsOutside(null, Root));
    }
}
