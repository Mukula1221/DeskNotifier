namespace DeskNotifier.App.Tests;

public class DownloadMarkTests
{
    // 格式和瀏覽器寫的一樣：旗標、十六進位的時間、哪個程式、編號
    [Fact]
    public void Quarantine_LooksLikeTheOneBrowsersWrite() => Assert.Equal(
        "0081;69566b80;Desk Notifier;0F8FAD5B-D9CB-469F-A165-70867728950E",
        DownloadMark.Quarantine(DateTimeOffset.FromUnixTimeSeconds(0x69566b80), new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")));
}
