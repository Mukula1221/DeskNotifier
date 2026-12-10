using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core.Tests;

// 2026-12-10 是星期四，台灣時間
public sealed class SnoozeTimesTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, Taipei);

    [Fact]
    public void Thursday_AllFive()
    {
        var choices = SnoozeTimes.Choices(At(10, 14, 20), 9, 18);

        Assert.Equal(["30 分鐘後", "1 小時後", "今天下班前", "明天上班時", "下週一上班時"], choices.Select(c => c.Name));
        Assert.Equal([At(10, 14, 50), At(10, 15, 20), At(10, 18), At(11, 9), At(14, 9)], choices.Select(c => c.At));
        Assert.Equal(["14:50", "15:20", "18:00", "週五 09:00", "12/14 09:00"], choices.Select(c => c.TimeText));
    }

    [Theory]
    [InlineData(18, 0)]
    [InlineData(19, 30)]
    public void AfterWorkEnd_NoTodayChoice(int hour, int minute)
    {
        var choices = SnoozeTimes.Choices(At(10, hour, minute), 9, 18);

        Assert.Equal(["30 分鐘後", "1 小時後", "明天上班時", "下週一上班時"], choices.Select(c => c.Name));
    }

    [Fact]
    public void SameStartAndEnd_NoTodayChoice() =>
        Assert.DoesNotContain(SnoozeTimes.Choices(At(10, 7), 9, 9), c => c.Name == "今天下班前");

    [Fact]
    public void Friday_TomorrowIsSaturday()
    {
        var tomorrow = SnoozeTimes.Choices(At(11, 10), 9, 18).Single(c => c.Name == "明天上班時");

        Assert.Equal((At(12, 9), "週六 09:00"), (tomorrow.At, tomorrow.TimeText));
    }

    [Fact]
    public void Monday_NextMondayIsAWeekLater() =>
        Assert.Equal(At(21, 9), SnoozeTimes.Choices(At(14, 10), 9, 18).Single(c => c.Name == "下週一上班時").At);

    [Fact]
    public void Sunday_NextMondayIsTomorrow()
    {
        var choices = SnoozeTimes.Choices(At(13, 10), 9, 18);

        Assert.Equal(At(14, 9), choices.Single(c => c.Name == "明天上班時").At);
        Assert.Equal(At(14, 9), choices.Single(c => c.Name == "下週一上班時").At);
        Assert.Equal("週一 09:00", choices.Single(c => c.Name == "下週一上班時").TimeText);
    }

    [Fact]
    public void BadHours_Use9And18()
    {
        var choices = SnoozeTimes.Choices(At(10, 14, 20), -1, 24);

        Assert.Equal(At(10, 18), choices.Single(c => c.Name == "今天下班前").At);
        Assert.Equal(At(11, 9), choices.Single(c => c.Name == "明天上班時").At);
    }

    [Fact]
    public void OtherWorkHours_AreUsed()
    {
        var choices = SnoozeTimes.Choices(At(10, 14, 20), 8, 17);

        Assert.Equal([At(10, 14, 50), At(10, 15, 20), At(10, 17), At(11, 8), At(14, 8)], choices.Select(c => c.At));
    }

    [Fact]
    public void ListText_And_Day()
    {
        var now = At(10, 14, 20);

        Assert.Equal(("今天 18:00", "今天"), (SnoozeTimes.ListText(At(10, 18), now), SnoozeTimes.Day(At(10, 18), now)));
        Assert.Equal(("明天 09:00", "明天"), (SnoozeTimes.ListText(At(11, 9), now), SnoozeTimes.Day(At(11, 9), now)));
        Assert.Equal(("12/14 09:00", "12/14"), (SnoozeTimes.ListText(At(14, 9), now), SnoozeTimes.Day(At(14, 9), now)));
    }

    [Fact]
    public void After_AddsDaysHoursMinutes() =>
        Assert.Equal(At(11, 16, 23), SnoozeTimes.After(At(10, 14, 20), 1, 2, 3));

    [Fact]
    public void On_UsesTheDayAndClock_InTheSameOffset() =>
        Assert.Equal(At(12, 14, 37), SnoozeTimes.On(At(10, 14, 20), new DateTime(2026, 12, 12, 23, 59, 0), 14, 37));

    // 日曆給的日期可能標成這台電腦的時間，時區和現在的時間不一樣時不能出錯
    [Fact]
    public void On_IgnoresTheKindOfTheDate() =>
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 14, 37, 0, TimeSpan.FromHours(-5)),
            SnoozeTimes.On(new DateTimeOffset(2026, 12, 10, 14, 20, 0, TimeSpan.FromHours(-5)), new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Local), 14, 37));

    [Fact]
    public void Problem_Past_Now_TooFar()
    {
        var now = At(10, 14, 20);

        Assert.Equal("這個時間已經過了", SnoozeTimes.Problem(At(10, 14, 19), now));
        Assert.Equal("這個時間已經過了", SnoozeTimes.Problem(now, now));
        Assert.Equal("最多一年內", SnoozeTimes.Problem(now + SnoozeTimes.MaxAhead + TimeSpan.FromMinutes(1), now));
        Assert.Null(SnoozeTimes.Problem(now + SnoozeTimes.MaxAhead, now));
        Assert.Null(SnoozeTimes.Problem(At(10, 14, 21), now));
        Assert.Equal(TimeSpan.FromDays(365), SnoozeTimes.MaxAhead);
    }

    // 通知檔存的時間可能是別的時區，畫面要照這台電腦的時間寫
    [Fact]
    public void ListText_UsesTheLocalOffset() =>
        Assert.Equal("明天 09:00", SnoozeTimes.ListText(new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero), At(10, 14, 20)));
}
