namespace DeskNotifier.Core.Notifications;

/// <summary>
/// 決定一則通知要不要跳系統通知。通知照樣進清單，所有插件共用同一份。
/// </summary>
/// <remarks>
/// 依序看：標題有 <see cref="AlwaysFrom"/> 的名字就跳；打開 <see cref="QuietOutsideWorkHours"/> 而且是週末或下班時間就不跳；
/// 有 <see cref="MutedWords"/> 的字就不跳；<see cref="OnlyWithWords"/> 有填但都沒有就不跳；其他都跳。
/// 比對不分大小寫，有這段字就算。設定檔可能被改過，詞是 null 或空的當作沒有，小時不對（<see cref="IsHour"/>）當作整天上班。
/// </remarks>
public sealed record ToastRules
{
    /// <summary>一格最多幾個詞。</summary>
    public const int MaxWords = 50;

    /// <summary>一個詞最多幾個字。</summary>
    public const int MaxWordLength = 50;

    /// <summary>上班時間預設從幾點開始。</summary>
    public const int DefaultWorkStartHour = 9;

    /// <summary>上班時間預設到幾點結束。</summary>
    public const int DefaultWorkEndHour = 18;

    private static readonly char[] Separators = ['、', ',', '，', ';', '；', '\n', '\r'];

    /// <summary>什麼規則都沒有，每一則都跳。</summary>
    public static ToastRules None { get; } = new();

    /// <summary>週末和上班時間以外不跳通知。</summary>
    public bool QuietOutsideWorkHours { get; init; }

    /// <summary>上班時間從幾點開始，0～23。和 <see cref="WorkEndHour"/> 一樣代表平日整天，比它晚代表跨夜。</summary>
    public int WorkStartHour { get; init; } = DefaultWorkStartHour;

    /// <summary>上班時間到幾點結束，0～23，這個整點已經下班。</summary>
    public int WorkEndHour { get; init; } = DefaultWorkEndHour;

    /// <summary>有填的話，標題或內文有其中一個詞才跳。</summary>
    public IReadOnlyList<string> OnlyWithWords { get; init; } = [];

    /// <summary>標題或內文有其中一個詞就不跳。</summary>
    public IReadOnlyList<string> MutedWords { get; init; } = [];

    /// <summary>標題有其中一個名字就跳，不管下班時間和關鍵字。</summary>
    public IReadOnlyList<string> AlwaysFrom { get; init; } = [];

    /// <summary>是不是一天裡的整點，0～23。設定檔可能被改過，拿 <see cref="WorkStartHour"/> 和 <see cref="WorkEndHour"/> 來用之前要先看。</summary>
    public static bool IsHour(int hour) => hour is >= 0 and <= 23;

    /// <summary>這則通知要不要跳系統通知。</summary>
    /// <param name="title">通知的標題，例如寄件人。</param>
    /// <param name="body">通知的內文。</param>
    /// <param name="localNow">這台電腦的現在時間。</param>
    public bool Allows(string title, string body, DateTimeOffset localNow)
    {
        if (HasAny(AlwaysFrom, title)) return true;
        if (QuietOutsideWorkHours && !IsWorkTime(localNow)) return false;
        if (HasAny(MutedWords, title) || HasAny(MutedWords, body)) return false;
        return !Usable(OnlyWithWords).Any() || HasAny(OnlyWithWords, title) || HasAny(OnlyWithWords, body);
    }

    /// <summary>
    /// 把使用者打的字拆成詞：用頓號、逗號、分號或換行隔開，去掉前後空白和重複的（不分大小寫）。
    /// 最多 <see cref="MaxWords"/> 個，每個最多 <see cref="MaxWordLength"/> 字，多的不要。
    /// </summary>
    public static IReadOnlyList<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. text.Split(Separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(Shorten)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxWords)];
    }

    // 不能切在代理字組中間，不然會留下半個字
    private static string Shorten(string word)
    {
        if (word.Length <= MaxWordLength) return word;
        var end = char.IsHighSurrogate(word[MaxWordLength - 1]) ? MaxWordLength - 1 : MaxWordLength;
        return word[..end];
    }

    private static IEnumerable<string> Usable(IReadOnlyList<string> words) => words.Where(w => !string.IsNullOrEmpty(w));

    private static bool HasAny(IReadOnlyList<string> words, string text) =>
        Usable(words).Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private bool IsWorkTime(DateTimeOffset localNow)
    {
        if (localNow.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;

        var (start, end, hour) = (WorkStartHour, WorkEndHour, localNow.Hour);
        if (!IsHour(start) || !IsHour(end) || start == end) return true;
        return start < end ? hour >= start && hour < end : hour >= start || hour < end;
    }
}
