using Avalonia.Media;

namespace DeskNotifier.Trial.Look;

public sealed record SampleNotification(string Source, string Title, string Preview, string Time, string Day, Geometry Icon);

public sealed record SampleGroup(string Name, IReadOnlyList<SampleNotification> Items);

public static class SampleNotifications
{
    private const string Chat = "M4 5h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1h-8l-5 4v-4H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z";
    private const string Mail = "M4 6h16a1 1 0 0 1 1 1v10a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1z M3.5 7l8.5 6.5l8.5-6.5";

    public static IReadOnlyList<SampleNotification> Create()
    {
        var chat = Geometry.Parse(Chat);
        var mail = Geometry.Parse(Mail);
        return
        [
            new("Mattermost", "同事 A", "測試環境好了，可以看了", "2 分鐘前", "今天", chat),
            new("Mail2000", "同事 B", "明天會議改到下午三點", "15 分鐘前", "今天", mail),
            new("Mattermost", "同事 C 在「專案公告」提到你", "這版的驗收清單麻煩看一下，有問題直接在這裡回我就好，我下午都在", "1 小時前", "今天", chat),
            new("Mail2000", "人事公告", "年底特休結算說明", "昨天 17:20", "昨天", mail),
            new("Mattermost", "同事 D", "謝謝，我晚點處理", "昨天 11:05", "昨天", chat),
        ];
    }
}
