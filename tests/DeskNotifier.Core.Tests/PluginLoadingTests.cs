using DeskNotifier.Core.Plugins;

namespace DeskNotifier.Core.Tests;

public sealed class PluginLoadingTests
{
    [Fact]
    public void NotInstalled_NoOldVersion_AsksToInstallAgain()
    {
        var message = PluginLoading.NotInstalled("Mail2000", new Version(0, 3, 1), "需要更新主程式", hasOld: false, oldVersion: null);

        Assert.Equal("Mail2000 0.3.1 沒有裝上去：需要更新主程式。要安裝請再從檔案安裝一次", message);
    }

    [Fact]
    public void NotInstalled_UnknownReason_WithOldVersion_SaysWhichIsUsed()
    {
        var message = PluginLoading.NotInstalled("Mail2000", new Version(0, 3, 1), reason: null, hasOld: true, new Version(0, 3, 0));

        Assert.Equal("Mail2000 0.3.1 的檔案壞了，裝不上去，詳細內容在 log。現在用的是 0.3.0", message);
    }
}
