using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Tests;

public sealed class InstallErrorsTests
{
    [Theory]
    [InlineData(0x80070020u, "檔案被其他程式使用中，可能是防毒軟體")]
    [InlineData(0x80070021u, "檔案被其他程式使用中，可能是防毒軟體")]
    [InlineData(0x80070070u, "磁碟空間不夠")]
    [InlineData(0x80070027u, "磁碟空間不夠")]
    public void KnownDiskErrors_HaveAReason(uint hresult, string reason)
    {
        Assert.Equal(reason, InstallErrors.Reason(new IOException("英文的系統訊息", unchecked((int)hresult))));
    }

    [Fact]
    public void NoPermission_HasAReason()
    {
        Assert.Equal("沒有權限寫入插件資料夾，或檔案被其他程式使用中", InstallErrors.Reason(new UnauthorizedAccessException("英文的系統訊息")));
    }

    // 防毒軟體在換資料夾名稱時抓著檔案，丟出來的是 IOException 加上存取被拒的 HRESULT
    [Fact]
    public void AccessDeniedIOException_HasTheSameReasonAsNoPermission()
    {
        Assert.Equal(
            "沒有權限寫入插件資料夾，或檔案被其他程式使用中",
            InstallErrors.Reason(new IOException("英文的系統訊息", unchecked((int)0x80070005))));
    }

    // 認不得的要記到 log，不能隨便猜一個原因給使用者
    [Fact]
    public void OtherErrors_HaveNoReason()
    {
        Assert.Null(InstallErrors.Reason(new IOException("英文的系統訊息")));
        Assert.Null(InstallErrors.Reason(new FileNotFoundException("英文的系統訊息")));
        Assert.Null(InstallErrors.Reason(new InvalidOperationException("英文的系統訊息", new UnauthorizedAccessException())));
        Assert.Null(InstallErrors.Reason(new PluginPackageException(PluginPackage.NotAPlugin)));
    }
}
