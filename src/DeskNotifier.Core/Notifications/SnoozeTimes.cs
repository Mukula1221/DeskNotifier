using System.Globalization;

namespace DeskNotifier.Core.Notifications;

/// <summary>「稍後提醒」選單的一項。</summary>
/// <param name="Name">選項的名稱，例如「明天上班時」。</param>
/// <param name="At">提醒的時間，和算的時候的現在時間同一個時區。</param>
/// <param name="TimeText">選單右邊寫的時間，例如「週五 09:00」。</param>
public sealed record SnoozeChoice(string Name, DateTimeOffset At, string TimeText);

/// <summary>「稍後提醒」每個選項是幾點，以及提醒時間在畫面上怎麼寫。上下班的整點用通知規則的上班時間。</summary>
public static class SnoozeTimes
{
    private const int DefaultStartHour = 9;
    private const int DefaultEndHour = 18;

    private static readonly string[] WeekDays = ["日", "一", "二", "三", "四", "五", "六"];

    /// <summary>自訂的提醒時間最多比現在晚多久。</summary>
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(365);

    /// <summary>
    /// 照順序是「30 分鐘後」「1 小時後」「今天下班前」「明天上班時」「下週一上班時」。現在已經過了下班整點，或上班和下班是同一個整點，沒有「今天下班前」。
    /// 「明天上班時」照字面算，週末也算。「下週一上班時」是下一個星期一，今天是星期一也算下週。
    /// </summary>
    /// <param name="localNow">這台電腦的現在時間。</param>
    /// <param name="workStartHour">上班的整點，不在 0～23 時用 9。</param>
    /// <param name="workEndHour">下班的整點，不在 0～23 時用 18。</param>
    public static IReadOnlyList<SnoozeChoice> Choices(DateTimeOffset localNow, int workStartHour, int workEndHour)
    {
        var start = IsHour(workStartHour) ? workStartHour : DefaultStartHour;
        var end = IsHour(workEndHour) ? workEndHour : DefaultEndHour;
        var today = new DateTimeOffset(localNow.Date, localNow.Offset);

        List<SnoozeChoice> choices =
        [
            Choice("30 分鐘後", localNow + TimeSpan.FromMinutes(30), localNow),
            Choice("1 小時後", localNow + TimeSpan.FromHours(1), localNow),
        ];
        var workEnd = today.AddHours(end);
        if (start != end && localNow < workEnd) choices.Add(Choice("今天下班前", workEnd, localNow));
        choices.Add(Choice("明天上班時", today.AddDays(1).AddHours(start), localNow));

        var toMonday = ((int)DayOfWeek.Monday - (int)localNow.DayOfWeek + 7) % 7;
        choices.Add(Choice("下週一上班時", today.AddDays(toMonday == 0 ? 7 : toMonday).AddHours(start), localNow));
        return choices;
    }

    /// <summary>「自訂」的「多久之後」：現在加上幾天、幾小時、幾分鐘。</summary>
    public static DateTimeOffset After(DateTimeOffset localNow, int days, int hours, int minutes) =>
        localNow + new TimeSpan(days, hours, minutes, 0);

    /// <summary>「自訂」的「指定時間」：那一天的幾點幾分，秒是 0。時區和 <paramref name="localNow"/> 一樣。</summary>
    /// <param name="localNow">這台電腦的現在時間。</param>
    /// <param name="date">選的那一天，只看日期。</param>
    /// <param name="hour">0～23。</param>
    /// <param name="minute">0～59。</param>
    // 日曆給的日期可能標成 Local，時區和 localNow 不一樣時 DateTimeOffset 會丟例外，所以先拿掉標記
    public static DateTimeOffset On(DateTimeOffset localNow, DateTime date, int hour, int minute) =>
        new(DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified).AddHours(hour).AddMinutes(minute), localNow.Offset);

    /// <summary>自訂的時間設不了的原因：不比現在晚是「這個時間已經過了」，比現在晚超過 <see cref="MaxAhead"/> 是「最多一年內」。設得了是 null。</summary>
    public static string? Problem(DateTimeOffset at, DateTimeOffset localNow) =>
        at <= localNow ? "這個時間已經過了" : at - localNow > MaxAhead ? "最多一年內" : null;

    /// <summary>設好稍後提醒之後清單上方那一行，也是「自訂」小視窗的預覽：「會在 明天 09:00 提醒」。</summary>
    public static string RemindText(DateTimeOffset at, DateTimeOffset localNow) => $"會在 {ListText(at, localNow)} 提醒";

    /// <summary>清單上寫的提醒時間：「今天 18:00」「明天 09:00」「12/14 09:00」。</summary>
    public static string ListText(DateTimeOffset at, DateTimeOffset localNow) => $"{Day(at, localNow)} {Clock(at, localNow)}";

    /// <summary>提醒的那一天：「今天」「明天」「12/14」。比現在早的也寫「今天」。</summary>
    public static string Day(DateTimeOffset at, DateTimeOffset localNow) => DaysFrom(at, localNow) switch
    {
        <= 0 => "今天",
        1 => "明天",
        _ => Local(at, localNow).ToString("M/d", CultureInfo.InvariantCulture),
    };

    private static SnoozeChoice Choice(string name, DateTimeOffset at, DateTimeOffset localNow) => new(name, at, DaysFrom(at, localNow) switch
    {
        <= 0 => Clock(at, localNow),
        1 => $"週{WeekDays[(int)Local(at, localNow).DayOfWeek]} {Clock(at, localNow)}",
        _ => $"{Local(at, localNow).ToString("M/d", CultureInfo.InvariantCulture)} {Clock(at, localNow)}",
    });

    private static bool IsHour(int hour) => hour is >= 0 and <= 23;

    private static int DaysFrom(DateTimeOffset at, DateTimeOffset localNow) => (Local(at, localNow).Date - localNow.Date).Days;

    private static string Clock(DateTimeOffset at, DateTimeOffset localNow) => Local(at, localNow).ToString("HH:mm", CultureInfo.InvariantCulture);

    // 不用 ToOffset：通知檔被改過的話時間可能很極端，換時區會超出範圍而丟例外，和 RelativeTime 一樣
    private static DateTime Local(DateTimeOffset at, DateTimeOffset localNow) =>
        new(Math.Clamp(at.UtcTicks + localNow.Offset.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks));
}
