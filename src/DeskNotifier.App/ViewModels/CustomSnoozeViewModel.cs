using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

/// <summary>稍後提醒「自訂…」小視窗的輸入：多久之後，或指定日期和時間。預覽和能不能設都用現在時間算。</summary>
public sealed class CustomSnoozeViewModel : ObservableObject
{
    private static readonly string[] HourTexts = [.. Enumerable.Range(0, 24).Select(hour => $"{hour:00}")];
    private static readonly string[] MinuteTexts = [.. Enumerable.Range(0, 60).Select(minute => $"{minute:00}")];

    private readonly TimeProvider _time;
    private bool _usesDuration = true;
    private decimal? _days = 0;
    private decimal? _hours = 0;
    private decimal? _minutes = 30;
    private DateTime? _date;
    private string _hour;
    private string _minute = "00";
    private string _preview = "";
    private bool _hasProblem;

    /// <param name="time">現在時間。</param>
    /// <param name="workStartHour">「通知規則」的上班整點，指定時間一開始是明天的這個整點。不在 0～23 時用 <see cref="ToastRules.DefaultWorkStartHour"/>。</param>
    public CustomSnoozeViewModel(TimeProvider time, int workStartHour)
    {
        _time = time;
        var today = time.GetLocalNow().Date;
        FirstDate = today;
        LastDate = today + SnoozeTimes.MaxAhead;
        _date = today.AddDays(1);
        _hour = HourTexts[ToastRules.IsHour(workStartHour) ? workStartHour : ToastRules.DefaultWorkStartHour];
        Refresh();
    }

    /// <summary>選了「多久之後」。</summary>
    public bool UsesDuration
    {
        get => _usesDuration;
        set
        {
            if (!SetProperty(ref _usesDuration, value)) return;
            OnPropertyChanged(nameof(UsesTime));
            Refresh();
        }
    }

    /// <summary>選了「指定時間」。</summary>
    public bool UsesTime
    {
        get => !UsesDuration;
        set => UsesDuration = !value;
    }

    /// <summary>多久之後的天數。數字框清空時是 null，當作 0。</summary>
    public decimal? Days
    {
        get => _days;
        set => SetWhole(ref _days, value);
    }

    /// <summary>多久之後的小時。</summary>
    public decimal? Hours
    {
        get => _hours;
        set => SetWhole(ref _hours, value);
    }

    /// <summary>多久之後的分鐘。</summary>
    public decimal? Minutes
    {
        get => _minutes;
        set => SetWhole(ref _minutes, value);
    }

    /// <summary>指定時間的日期。日曆清掉時是 null。</summary>
    public DateTime? Date
    {
        get => _date;
        set => SetAndRefresh(ref _date, value);
    }

    /// <summary>日曆能選的第一天：今天。</summary>
    public DateTime FirstDate { get; }

    /// <summary>日曆能選的最後一天：一年後。</summary>
    public DateTime LastDate { get; }

    /// <summary>時的選項，"00"～"23"。</summary>
    public IReadOnlyList<string> HourChoices => HourTexts;

    /// <summary>分的選項，"00"～"59" 每一分鐘。</summary>
    public IReadOnlyList<string> MinuteChoices => MinuteTexts;

    /// <summary>指定時間的時，例如 "09"。</summary>
    public string Hour
    {
        get => _hour;
        // 下拉選單換項目時可能先給 null，留著原本的
        set => SetAndRefresh(ref _hour, value ?? _hour);
    }

    /// <summary>指定時間的分，例如 "05"。</summary>
    public string Minute
    {
        get => _minute;
        set => SetAndRefresh(ref _minute, value ?? _minute);
    }

    /// <summary>小視窗下面那一行：「會在 今天 14:50 提醒」，設不了時是原因。</summary>
    public string Preview
    {
        get => _preview;
        private set => SetProperty(ref _preview, value);
    }

    /// <summary>現在的輸入設不了，<see cref="Preview"/> 寫的是原因。</summary>
    public bool HasProblem
    {
        get => _hasProblem;
        private set
        {
            if (SetProperty(ref _hasProblem, value)) OnPropertyChanged(nameof(CanConfirm));
        }
    }

    /// <summary>「設定提醒」能按。</summary>
    public bool CanConfirm => !HasProblem;

    /// <summary>按了「設定提醒」：用按下去這一刻的時間重算。設得了回傳提醒時間，設不了更新原因、回傳 null。</summary>
    public DateTimeOffset? Confirm() => Refresh();

    private void SetWhole(ref decimal? field, decimal? value, [CallerMemberName] string? propertyName = null) =>
        SetAndRefresh(ref field, value is { } typed ? decimal.Truncate(typed) : null, propertyName);

    private void SetAndRefresh<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName)) Refresh();
    }

    private DateTimeOffset? Refresh()
    {
        var now = _time.GetLocalNow();
        var (at, problem) = Evaluate(now);
        HasProblem = problem is not null;
        Preview = problem ?? SnoozeTimes.RemindText(at, now);
        return problem is null ? at : null;
    }

    private (DateTimeOffset At, string? Problem) Evaluate(DateTimeOffset now)
    {
        if (UsesDuration)
        {
            var days = Whole(Days, SnoozeTimes.MaxAhead.Days);
            var hours = Whole(Hours, 23);
            var minutes = Whole(Minutes, 59);
            if (days + hours + minutes == 0) return (now, "至少要 1 分鐘");

            var later = SnoozeTimes.After(now, days, hours, minutes);
            return (later, SnoozeTimes.Problem(later, now));
        }

        if (Date is not { } date) return (now, "還沒選日期");
        var at = SnoozeTimes.On(now, date, int.Parse(Hour, CultureInfo.InvariantCulture), int.Parse(Minute, CultureInfo.InvariantCulture));
        return (at, SnoozeTimes.Problem(at, now));
    }

    // 數字框會擋住範圍外的數字，這裡再擋一次，打了小數也只算整數
    private static int Whole(decimal? value, int max) => (int)Math.Clamp(Math.Truncate(value ?? 0), 0, max);
}
