using System.Globalization;

namespace DeskNotifier.Core.Notifications;

/// <summary>
/// 把時間寫成容易讀的樣子，例如「5 分鐘前」。時間都先換成 <c>now</c> 的時區，比 <c>now</c> 晚的當成現在，因為伺服器的時鐘可能比較快。
/// 不管 Windows 的地區設定是什麼，結果都一樣。可以從多個執行緒呼叫。
/// </summary>
public static class RelativeTime
{
    /// <summary>剛剛、5 分鐘前、3 小時前、昨天 17:20、12/1 09:05。</summary>
    /// <param name="time">要描述的時間。任何值都可以。</param>
    /// <param name="now">現在，時區是使用者的時區。</param>
    /// <returns>
    /// 不到 1 分鐘是「剛剛」，不到 1 小時寫分鐘，剛過午夜也一樣。同一天寫小時，其他的寫日期和時間。
    /// </returns>
    public static string Describe(DateTimeOffset time, DateTimeOffset now)
    {
        var ago = now - time;
        if (ago < TimeSpan.FromMinutes(1)) return "剛剛";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} 分鐘前";

        var local = ToLocal(time, now);
        return local.Date == now.Date
            ? $"{(int)ago.TotalHours} 小時前"
            : string.Create(CultureInfo.InvariantCulture, $"{Day(time, now)} {local:HH:mm}");
    }

    /// <summary>今天、昨天、12/1。</summary>
    /// <param name="time">要描述的時間。任何值都可以。</param>
    /// <param name="now">現在，時區是使用者的時區。</param>
    /// <returns>哪一天。</returns>
    public static string Day(DateTimeOffset time, DateTimeOffset now)
    {
        var local = ToLocal(time, now);
        return (now.Date - local.Date).Days switch
        {
            <= 0 => "今天",
            1 => "昨天",
            _ => local.ToString("M/d", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>完整的日期時間：今天 14:02、昨天 17:20、12/1 09:05，不同年份寫 2025/12/1 09:05。</summary>
    /// <param name="time">要描述的時間。任何值都可以。</param>
    /// <param name="now">現在，時區是使用者的時區。</param>
    /// <returns>哪一天加上幾點幾分。</returns>
    public static string Full(DateTimeOffset time, DateTimeOffset now)
    {
        var local = ToLocal(time, now);
        var day = local.Year != now.Year && (now.Date - local.Date).Days > 1 ? local.ToString("yyyy/M/d", CultureInfo.InvariantCulture) : Day(time, now);
        return string.Create(CultureInfo.InvariantCulture, $"{day} {local:HH:mm}");
    }

    // 不用 ToOffset：插件給的時間可能是西元 1 年 1 月 1 日，換成西邊的時區會超出範圍而丟例外
    private static DateTime ToLocal(DateTimeOffset time, DateTimeOffset now) =>
        time >= now ? now.DateTime : new DateTime(Math.Max(0, time.UtcTicks + now.Offset.Ticks));
}
