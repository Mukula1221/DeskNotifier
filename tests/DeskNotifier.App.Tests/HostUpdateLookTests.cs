using DeskNotifier.App.Updates;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.Tests;

// 設計第 12.1、12.2、12.3 節的表，一列一個測試
public sealed class HostUpdateLookTests
{
    private const long MB = 1024 * 1024;
    private const string Disk = "磁碟空間不夠";
    private static readonly Version Next = new(0, 5, 1);

    private static readonly HostUpdateStatus Nothing = new(
        new Version(0, 5, 0), null, null, [], HostJobStage.None, 0, 0, null, false, false, null, false, null);

    private static readonly HostUpdateStatus HasNext = Nothing with { Latest = Next, Notes = ["修正搜尋有時候找不到剛收到的通知"] };

    private static readonly HostUpdateStatus Downloading = HasNext with { Job = HostJobStage.Downloading, Received = 18 * MB + 300_000, Total = 47 * MB };

    private static readonly HostUpdateStatus Ready = HasNext with { Ready = Next };

    private static void AssertLook(HostUpdateLook look, string? line, string? button, HostAction action)
    {
        Assert.Equal(line, look.Line);
        Assert.Equal(button, look.Button);
        Assert.Equal(action, look.Action);
    }

    [Fact]
    public void Section_NotInstalled()
    {
        var look = HostUpdateLook.ForSection(null);

        AssertLook(look, "這一份不是安裝版，不會自動更新", null, HostAction.None);
        Assert.False(look.ShowsAutoDownload);
        Assert.False(look.ShowsProgress);
    }

    [Fact]
    public void Section_NothingYet()
    {
        var look = HostUpdateLook.ForSection(Nothing);

        AssertLook(look, null, "檢查更新", HostAction.Check);
        Assert.True(look.CanPress);
        Assert.True(look.ShowsAutoDownload);
        Assert.Empty(look.Notes);
    }

    [Fact]
    public void Section_Checking()
    {
        var look = HostUpdateLook.ForSection(Nothing with { Checking = true });

        AssertLook(look, "檢查中…", "檢查更新", HostAction.Check);
        Assert.False(look.CanPress);
        Assert.Equal("正在檢查", look.ButtonTip);
    }

    [Fact]
    public void Section_FoundNothing()
    {
        AssertLook(HostUpdateLook.ForSection(Nothing with { FoundNothing = true }), "已經是最新版", "檢查更新", HostAction.Check);
    }

    [Fact]
    public void Section_NewVersion_WithItsNotes()
    {
        var look = HostUpdateLook.ForSection(HasNext);

        AssertLook(look, "有新版 0.5.1", "下載並更新", HostAction.Download);
        Assert.True(look.CanPress);
        Assert.Equal(["修正搜尋有時候找不到剛收到的通知"], look.Notes);
    }

    [Fact]
    public void Section_Waiting()
    {
        AssertLook(HostUpdateLook.ForSection(HasNext with { Job = HostJobStage.Waiting }), "等待下載 0.5.1…", null, HostAction.None);
    }

    [Fact]
    public void Section_Downloading_ShowsWholeMegabytesAndProgress()
    {
        var look = HostUpdateLook.ForSection(Downloading);

        AssertLook(look, "下載 0.5.1… 18 / 47 MB", null, HostAction.None);
        Assert.True(look.ShowsProgress);
        Assert.Equal(100.0 * Downloading.Received / Downloading.Total, look.Progress, 3);
        Assert.Equal(["修正搜尋有時候找不到剛收到的通知"], look.Notes);
    }

    [Fact]
    public void Section_Preparing()
    {
        var look = HostUpdateLook.ForSection(HasNext with { Job = HostJobStage.Preparing });

        AssertLook(look, "準備 0.5.1…", null, HostAction.None);
        Assert.False(look.ShowsProgress);
    }

    [Fact]
    public void Section_Ready()
    {
        AssertLook(HostUpdateLook.ForSection(Ready), "新版 0.5.1 已經下載好，重新啟動後更新", "重新啟動並更新", HostAction.RestartAndUpdate);
    }

    [Fact]
    public void Section_FailedButRetrying()
    {
        AssertLook(
            HostUpdateLook.ForSection(HasNext with { Job = HostJobStage.Failed, Problem = Disk }),
            "更新沒有完成：磁碟空間不夠。之後會自動再試", "再試一次", HostAction.Download);
    }

    [Fact]
    public void Section_StoppedRetrying()
    {
        AssertLook(
            HostUpdateLook.ForSection(HasNext with { Job = HostJobStage.StoppedRetrying, Problem = Disk }),
            "上次更新沒有完成：磁碟空間不夠", "再試一次", HostAction.Download);
    }

    // 換版本失敗時，「再試一次」等於按「重新啟動並更新」
    [Fact]
    public void Section_ApplyFailed_RetriesByRestarting()
    {
        var once = Ready with { ApplyFailure = new HostApply(Next, 1, "資料備份不了：磁碟空間不夠", false) };
        var stopped = Ready with { ApplyFailure = new HostApply(Next, 3, HostApplyLog.NotApplied, false) };

        AssertLook(HostUpdateLook.ForSection(once), "更新沒有完成：資料備份不了：磁碟空間不夠。之後會自動再試", "再試一次", HostAction.RestartAndUpdate);
        AssertLook(HostUpdateLook.ForSection(stopped), "上次更新沒有完成：新版換不上去，詳細內容在 log", "再試一次", HostAction.RestartAndUpdate);
    }

    // 下載好 0.5.1 之後，0.5.2 下載失敗：區塊寫失敗，橫條和常駐圖示照樣寫 0.5.1 已經下載好
    [Fact]
    public void ReadyThenANewerDownloadFails()
    {
        var status = Ready with { Latest = new Version(0, 5, 2), Job = HostJobStage.Failed, Problem = Disk };

        AssertLook(HostUpdateLook.ForSection(status), "更新沒有完成：磁碟空間不夠。之後會自動再試", "再試一次", HostAction.Download);
        Assert.Equal(("新版 0.5.1 已經下載好，重新啟動後更新", "重新啟動並更新", HostAction.RestartAndUpdate), HostUpdateLook.ForBanner(status, autoDownload: true));
        Assert.Equal("重新啟動並更新到 0.5.1", HostUpdateLook.ForTray(status));
    }

    [Fact]
    public void Section_CheckFailed()
    {
        AssertLook(HostUpdateLook.ForSection(Nothing with { CheckProblem = "連不上 GitHub" }), "檢查更新失敗：連不上 GitHub", "檢查更新", HostAction.Check);
    }

    [Fact]
    public void Section_NewerFormat()
    {
        var look = HostUpdateLook.ForSection(Nothing with { NewerFormat = true });

        AssertLook(look, "這一版沒辦法自動更新，請到 GitHub 下載新版", "打開下載頁", HostAction.OpenDownloadPage);
        Assert.True(look.CanPress);
    }

    [Fact]
    public void Banner_Ready_EvenWithAutoDownload()
    {
        var expected = ("新版 0.5.1 已經下載好，重新啟動後更新", "重新啟動並更新", HostAction.RestartAndUpdate);

        Assert.Equal(expected, HostUpdateLook.ForBanner(Ready, autoDownload: true));
        Assert.Equal(expected, HostUpdateLook.ForBanner(Ready, autoDownload: false));
    }

    [Fact]
    public void Banner_NewVersion_OnlyWithoutAutoDownload()
    {
        Assert.Equal(("有新版 0.5.1", "下載並更新", HostAction.Download), HostUpdateLook.ForBanner(HasNext, autoDownload: false));
        Assert.Null(HostUpdateLook.ForBanner(HasNext, autoDownload: true));
    }

    // 使用者按了「下載並更新」之後，橫條和區塊第二行同一句、同一個按鈕，沒有進度條
    [Fact]
    public void Banner_AfterPressingDownload_FollowsTheSection()
    {
        var failed = HasNext with { Job = HostJobStage.Failed, Problem = Disk };

        Assert.Equal(("下載 0.5.1… 18 / 47 MB", null, HostAction.None), HostUpdateLook.ForBanner(Downloading, autoDownload: false));
        Assert.Equal(("更新沒有完成：磁碟空間不夠。之後會自動再試", "再試一次", HostAction.Download), HostUpdateLook.ForBanner(failed, autoDownload: false));
        Assert.Null(HostUpdateLook.ForBanner(Downloading, autoDownload: true));
        Assert.Null(HostUpdateLook.ForBanner(failed, autoDownload: true));
    }

    [Fact]
    public void Banner_NotForAnythingElse()
    {
        Assert.Null(HostUpdateLook.ForBanner(null, autoDownload: false));
        Assert.Null(HostUpdateLook.ForBanner(Nothing, autoDownload: false));
        Assert.Null(HostUpdateLook.ForBanner(Nothing with { FoundNothing = true }, autoDownload: false));
        Assert.Null(HostUpdateLook.ForBanner(Nothing with { CheckProblem = "連不上 GitHub" }, autoDownload: false));
        Assert.Null(HostUpdateLook.ForBanner(Nothing with { NewerFormat = true }, autoDownload: false));
    }

    // 有新版但還沒下載時不出現，不從常駐圖示開始下載
    [Fact]
    public void Tray_OnlyWhenReady()
    {
        Assert.Equal("重新啟動並更新到 0.5.1", HostUpdateLook.ForTray(Ready));
        Assert.Null(HostUpdateLook.ForTray(HasNext));
        Assert.Null(HostUpdateLook.ForTray(Downloading));
        Assert.Null(HostUpdateLook.ForTray(null));
    }
}
