namespace DeskNotifier.Core.Tests;

public sealed class WindowPlaceTests
{
    // 主要的螢幕 1920x1080，工作列 48 高。右邊還有一個放大 150% 的
    private static readonly ScreenArea Main = new(0, 0, 1920, 1032, 1, IsPrimary: true);
    private static readonly ScreenArea Right = new(1920, 0, 2880, 1728, 1.5, IsPrimary: false);

    [Fact]
    public void FirstTime_IsInTheMiddleOfTheMainScreen()
    {
        Assert.Equal(new WindowPlace(1100, 720, 410, 156), WindowPlace.Restore(AppSettings.Default, [Right, Main]));
    }

    [Fact]
    public void NextTime_IsWhereItWas()
    {
        Assert.Equal(new WindowPlace(900, 600, 300, 200), Restore(900, 600, 300, 200, Main, Right));
        Assert.Equal(new WindowPlace(900, 600, 2500, 200), Restore(900, 600, 2500, 200, Main, Right));

        // 一部分在螢幕外面，標題列還拖得到。Windows 的視窗靠左時，左邊是 -8
        Assert.Equal(new WindowPlace(900, 600, -8, 0), Restore(900, 600, -8, 0, Main));
        Assert.Equal(new WindowPlace(900, 600, 1750, 900), Restore(900, 600, 1750, 900, Main));
    }

    // 那個螢幕拔掉了，或標題列看不到，不然使用者找不到視窗
    [Theory]
    [InlineData(2500, 200)]
    [InlineData(1900, 200)]
    [InlineData(-850, 200)]
    [InlineData(300, -200)]
    [InlineData(300, 1020)]
    public void TitleOutOfReach_MovesToTheMiddle(int x, int y) =>
        Assert.Equal(new WindowPlace(900, 600, 510, 216), Restore(900, 600, x, y, Main));

    [Fact]
    public void ScreenTooSmall_ShrinksToNineTenths()
    {
        // 1366x768 的筆電放大 125%
        var laptop = new ScreenArea(0, 0, 1366, 720, 1.25, IsPrimary: true);

        Assert.Equal(new WindowPlace(983, 518, 68, 36), WindowPlace.Restore(AppSettings.Default, [laptop]));

        // 在大螢幕存的大小，換到小螢幕
        Assert.Equal(new WindowPlace(983, 518, 68, 36), Restore(1800, 1000, 0, 0, laptop));

        // 連最小的都放不下：對齊左上角
        Assert.Equal(new WindowPlace(736, 420, 0, 0), WindowPlace.Restore(AppSettings.Default, [new ScreenArea(0, 0, 640, 400, 1, IsPrimary: true)]));
    }

    // 設定檔可能被改過
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, -5)]
    public void BadSize_IsTheSmallest(double width, double height) =>
        Assert.Equal(new WindowPlace(736, 420, 300, 200), Restore(width, height, 300, 200, Main));

    [Fact]
    public void HugeNumbers_DoNotOverflow() =>
        Assert.Equal(new WindowPlace(1728, 928, 96, 52), Restore(1e300, 1e300, int.MaxValue, int.MaxValue, Main));

    [Fact]
    public void WithoutScreens_IsNull() => Assert.Null(WindowPlace.Restore(AppSettings.Default, []));

    private static WindowPlace? Restore(double width, double height, int x, int y, params ScreenArea[] screens) =>
        WindowPlace.Restore(AppSettings.Default with { WindowWidth = width, WindowHeight = height, WindowX = x, WindowY = y }, screens);
}
