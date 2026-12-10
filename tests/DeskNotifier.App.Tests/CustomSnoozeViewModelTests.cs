using DeskNotifier.App.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.App.Tests;

// 2026-12-10 是星期四，現在 14:20
public sealed class CustomSnoozeViewModelTests
{
    private readonly FakeTimeProvider _time = new(At(10, 14, 20));

    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private CustomSnoozeViewModel Open(int workStartHour = 9) => new(_time, workStartHour);

    [Fact]
    public void StartsAt30Minutes()
    {
        var choice = Open();

        Assert.True(choice.UsesDuration);
        Assert.False(choice.UsesTime);
        Assert.Equal((0m, 0m, 30m), (choice.Days, choice.Hours, choice.Minutes));
        Assert.Equal("會在 今天 14:50 提醒", choice.Preview);
        Assert.False(choice.HasProblem);
        Assert.True(choice.CanConfirm);
        Assert.Equal(new DateTime(2026, 12, 11), choice.Date);
        Assert.Equal(new DateTime(2026, 12, 10), choice.FirstDate);
        Assert.Equal(new DateTime(2026, 12, 10).AddDays(365), choice.LastDate);
        Assert.Equal(("09", "00"), (choice.Hour, choice.Minute));
        Assert.Equal([.. Enumerable.Range(0, 24).Select(h => $"{h:00}")], choice.HourChoices);
        Assert.Equal([.. Enumerable.Range(0, 60).Select(m => $"{m:00}")], choice.MinuteChoices);
    }

    [Fact]
    public void Time_StartsAtTheWorkStartHour() => Assert.Equal("08", Open(workStartHour: 8).Hour);

    [Fact]
    public void Time_BadWorkStartHour_Uses9() => Assert.Equal("09", Open(workStartHour: 24).Hour);

    [Fact]
    public void Duration_AllZero_NeedsOneMinute()
    {
        var choice = Open();

        choice.Minutes = 0;

        Assert.Equal("至少要 1 分鐘", choice.Preview);
        Assert.True(choice.HasProblem);
        Assert.False(choice.CanConfirm);
        Assert.Null(choice.Confirm());
    }

    [Fact]
    public void Duration_Empty_CountsAsZero()
    {
        var choice = Open();

        choice.Minutes = null;
        choice.Hours = 2;

        Assert.Equal("會在 今天 16:20 提醒", choice.Preview);
        Assert.Equal(At(10, 16, 20), choice.Confirm());
    }

    // 數字框照 FormatString 把 1.5 顯示成 2，存的值要先去掉小數，畫面和算出來的時間才一樣
    [Fact]
    public void Duration_Decimals_AreDropped()
    {
        var choice = Open();

        choice.Days = 1.5m;
        choice.Hours = 2.9m;
        choice.Minutes = 1.5m;

        Assert.Equal([1m, 2m, 1m], [choice.Days, choice.Hours, choice.Minutes]);
        Assert.Equal(At(11, 16, 21), choice.Confirm());
    }

    [Fact]
    public void Duration_DaysHoursMinutes()
    {
        var choice = Open();

        choice.Days = 2;
        choice.Hours = 1;
        choice.Minutes = 5;

        Assert.Equal("會在 12/12 15:25 提醒", choice.Preview);
        Assert.Equal(At(12, 15, 25), choice.Confirm());
    }

    [Fact]
    public void Duration_OverAYear()
    {
        var choice = Open();

        choice.Days = 365;
        choice.Hours = 1;

        Assert.Equal("最多一年內", choice.Preview);
        Assert.False(choice.CanConfirm);
        Assert.Null(choice.Confirm());
    }

    [Fact]
    public void Time_Past()
    {
        var choice = Open();

        choice.UsesTime = true;
        choice.Date = new DateTime(2026, 12, 10);
        choice.Hour = "08";

        Assert.False(choice.UsesDuration);
        Assert.Equal("這個時間已經過了", choice.Preview);
        Assert.False(choice.CanConfirm);
    }

    [Fact]
    public void Time_NoDate()
    {
        var choice = Open();

        choice.UsesTime = true;
        choice.Date = null;

        Assert.Equal("還沒選日期", choice.Preview);
        Assert.False(choice.CanConfirm);
        Assert.Null(choice.Confirm());
    }

    [Fact]
    public void Time_Picked()
    {
        var choice = Open();

        choice.UsesTime = true;
        choice.Date = new DateTime(2026, 12, 12);
        choice.Hour = "14";
        choice.Minute = "37";

        Assert.Equal("會在 12/12 14:37 提醒", choice.Preview);
        Assert.Equal(At(12, 14, 37), choice.Confirm());
    }

    // 換回「多久之後」時，預覽要跟著換回來
    [Fact]
    public void SwitchingBack_UsesTheDurationAgain()
    {
        var choice = Open();

        choice.UsesTime = true;
        choice.Date = null;
        choice.UsesDuration = true;

        Assert.Equal("會在 今天 14:50 提醒", choice.Preview);
        Assert.True(choice.CanConfirm);
    }

    [Fact]
    public void Inputs_TellWhichOneChanged()
    {
        var choice = Open();
        List<string?> changed = [];
        choice.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        choice.Days = 1;
        choice.Hours = 1;
        choice.Minutes = 1;
        choice.Date = new DateTime(2026, 12, 12);
        choice.Hour = "10";
        choice.Minute = "10";

        Assert.Equal(["Days", "Hours", "Minutes", "Date", "Hour", "Minute"], changed.Where(n => n is "Days" or "Hours" or "Minutes" or "Date" or "Hour" or "Minute"));
        Assert.DoesNotContain("SetAndRefresh", changed);
    }

    // 小視窗開著時時間過了，按下去那一刻才發現設不了
    [Fact]
    public void Confirm_UsesTheTimeWhenPressed()
    {
        var choice = Open();
        choice.UsesTime = true;
        choice.Date = new DateTime(2026, 12, 10);
        choice.Hour = "14";
        choice.Minute = "22";
        Assert.True(choice.CanConfirm);

        _time.Advance(TimeSpan.FromMinutes(5));

        Assert.Null(choice.Confirm());
        Assert.Equal("這個時間已經過了", choice.Preview);
        Assert.False(choice.CanConfirm);
    }
}
