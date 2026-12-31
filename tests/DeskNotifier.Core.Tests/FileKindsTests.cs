using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Tests;

public class FileKindsTests
{
    [Theory]
    [InlineData("a.PNG", ContentMediaKind.Image)]
    [InlineData("照片.jpeg", ContentMediaKind.Image)]
    [InlineData("操作.mp4", ContentMediaKind.Video)]
    [InlineData("a.png.exe", null)]
    [InlineData("a.svg", null)]
    [InlineData(".png", null)]
    [InlineData("", null)]
    public void Kind_ComesFromTheExtension(string name, ContentMediaKind? expected) => Assert.Equal(expected, FileKinds.Of(name));

    [Theory]
    [InlineData("報表.xlsx", "", "報表.xlsx")]
    [InlineData("..\\..\\Startup\\a.exe", "", ".._.._Startup_a.exe")]
    [InlineData("C:/a?.txt", "", "C__a_.txt")]
    [InlineData("a.exe. ", "", "a.exe")]
    [InlineData("", "png", "圖片.png")]
    [InlineData("///", "", "圖片")]
    [InlineData("截圖", "webp", "截圖.webp")]
    [InlineData("截圖.png", "webp", "截圖.png")]
    [InlineData("3.5 版", "png", "3.5 版.png")]
    public void SuggestedName_IsSafe(string name, string extension, string expected) => Assert.Equal(expected, FileKinds.Suggest(name, "圖片", extension));
}
