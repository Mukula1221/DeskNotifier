using System.Globalization;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

public sealed class RelativeTimeTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);
    private static readonly DateTimeOffset Now = At("2026-12-03T10:01:00");

    private static DateTimeOffset At(string time) => new(DateTime.Parse(time, CultureInfo.InvariantCulture), Taipei);

    [Theory]
    [InlineData("2026-12-03T10:00:30", "剛剛")]
    [InlineData("2026-12-03T09:56:00", "5 分鐘前")]
    [InlineData("2026-12-03T07:00:00", "3 小時前")]
    [InlineData("2026-12-02T17:20:00", "昨天 17:20")]
    [InlineData("2026-12-01T09:05:00", "12/1 09:05")]
    public void Describe_IsEasyToRead(string time, string expected) => Assert.Equal(expected, RelativeTime.Describe(At(time), Now));

    [Theory]
    [InlineData("2026-12-03T10:00:00", "1 分鐘前")]
    [InlineData("2026-12-03T09:01:01", "59 分鐘前")]
    [InlineData("2026-12-03T09:01:00", "1 小時前")]
    [InlineData("2026-12-03T00:00:00", "10 小時前")]
    [InlineData("2026-12-02T23:59:59", "昨天 23:59")]
    [InlineData("2026-12-02T00:00:00", "昨天 00:00")]
    [InlineData("2026-12-01T23:59:59", "12/1 23:59")]
    public void Describe_ChangesAtTheRightMoment(string time, string expected) => Assert.Equal(expected, RelativeTime.Describe(At(time), Now));

    // 剛過午夜，「昨天 23:50」要自己算一下才知道是 20 分鐘前
    [Fact]
    public void Describe_CountsMinutes_AcrossMidnight() =>
        Assert.Equal("20 分鐘前", RelativeTime.Describe(At("2026-12-02T23:50:00"), At("2026-12-03T00:10:00")));

    // 伺服器的時鐘比這台電腦快
    [Theory]
    [InlineData("2026-12-03T10:01:01")]
    [InlineData("2026-12-04T09:00:00")]
    [InlineData("2027-12-03T10:01:00")]
    public void Future_IsJustNow(string time)
    {
        Assert.Equal("剛剛", RelativeTime.Describe(At(time), Now));
        Assert.Equal("今天", RelativeTime.Day(At(time), Now));
    }

    [Theory]
    [InlineData("2026-12-03T10:01:00", "今天")]
    [InlineData("2026-12-03T00:00:00", "今天")]
    [InlineData("2026-12-02T23:59:59", "昨天")]
    [InlineData("2026-12-02T00:00:00", "昨天")]
    [InlineData("2026-12-01T23:59:59", "12/1")]
    [InlineData("2026-11-30T12:00:00", "11/30")]
    public void Day_IsEasyToRead(string time, string expected) => Assert.Equal(expected, RelativeTime.Day(At(time), Now));

    // 閱讀畫面寫的完整時間，不同年份才寫年
    [Theory]
    [InlineData("2026-12-03T10:00:30", "今天 10:00")]
    [InlineData("2026-12-02T17:20:00", "昨天 17:20")]
    [InlineData("2026-01-01T09:05:00", "1/1 09:05")]
    [InlineData("2025-12-31T09:05:00", "2025/12/31 09:05")]
    public void Full_IsEasyToRead(string time, string expected) => Assert.Equal(expected, RelativeTime.Full(At(time), Now));

    // 元旦那天，前一天雖然是去年，還是寫「昨天」
    [Theory]
    [InlineData("2026-12-31T17:20:00", "昨天 17:20")]
    [InlineData("2026-12-30T17:20:00", "2026/12/30 17:20")]
    public void Full_OnNewYearsDay_StillSaysYesterday(string time, string expected) =>
        Assert.Equal(expected, RelativeTime.Full(At(time), At("2027-01-01T10:00:00")));

    // 伺服器給的常常是 UTC。18:30 UTC 在台北已經是隔天 02:30
    [Fact]
    public void Times_AreShownInTheOffsetOfNow()
    {
        var utc = new DateTimeOffset(2026, 12, 1, 18, 30, 0, TimeSpan.Zero);

        Assert.Equal("昨天 02:30", RelativeTime.Describe(utc, Now));
        Assert.Equal("昨天", RelativeTime.Day(utc, Now));
    }

    // 泰國用佛曆，阿拉伯文的日期分隔和數字也不一樣
    [Theory]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    [InlineData("de-DE")]
    [InlineData("fi-FI")]
    public void Text_DoesNotDependOnTheCulture(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            Assert.Equal("12/1 09:05", RelativeTime.Describe(At("2026-12-01T09:05:00"), Now));
            Assert.Equal("昨天 17:20", RelativeTime.Describe(At("2026-12-02T17:20:00"), Now));
            Assert.Equal("5 分鐘前", RelativeTime.Describe(At("2026-12-03T09:56:00"), Now));
            Assert.Equal("12/1", RelativeTime.Day(At("2026-12-01T09:05:00"), Now));
            Assert.Equal("2025/12/1 09:05", RelativeTime.Full(At("2025-12-01T09:05:00"), Now));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // 插件可能給任何時間，換成當地時間不能超出範圍而丟例外
    [Theory]
    [InlineData(-8)]
    [InlineData(8)]
    public void ExtremeTimes_DoNotThrow(int offsetHours)
    {
        var now = Now.ToOffset(TimeSpan.FromHours(offsetHours));

        Assert.Equal("1/1", RelativeTime.Day(DateTimeOffset.MinValue, now));
        Assert.StartsWith("1/1 ", RelativeTime.Describe(DateTimeOffset.MinValue, now));
        Assert.Equal("剛剛", RelativeTime.Describe(DateTimeOffset.MaxValue, now));
        Assert.Equal("今天", RelativeTime.Day(DateTimeOffset.MaxValue, now));
    }
}
