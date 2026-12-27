using DeskNotifier.App.Updates;

namespace DeskNotifier.App.Tests;

public sealed class SystemTextTests
{
    // 照著說明找不到東西的話，使用者會以為程式壞了
    [Fact]
    public void Mac_DoesNotMentionPlacesThatOnlyWindowsHas()
    {
        var text = string.Join('\n', SystemText.Mac.SecretPlace, SystemText.Mac.Tray, SystemText.Mac.QuitFromTray, SystemText.Mac.UndoKeys);

        Assert.All(["Windows", "工作列", "右下角", "右鍵", "認證管理員", "^", "Ctrl"], word => Assert.DoesNotContain(word, text));
        Assert.All(["鑰匙圈", "選單列", "「允許」", "⌘Z"], word => Assert.Contains(word, text));
    }

    [Fact]
    public void ThisSystem_UsesItsOwnText()
    {
        Assert.Same(OperatingSystem.IsMacOS() ? SystemText.Mac : SystemText.Windows, SystemText.Current);
        Assert.Contains(SystemText.Current.QuitFromTray, OtherCopy.Problem);
    }
}
