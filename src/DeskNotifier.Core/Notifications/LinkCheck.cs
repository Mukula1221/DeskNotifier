using DeskKit.Core.Text;

namespace DeskNotifier.Core.Notifications;

/// <summary>內文的連結按下去之前要不要先問。</summary>
/// <param name="Target">要打開的網址。</param>
/// <param name="Title">確認視窗的標題。不用問就是 null。</param>
/// <param name="Details">確認視窗的說明。不用問就是 null。</param>
public sealed record LinkDecision(Uri Target, string? Title, string? Details)
{
    /// <summary>要先跳確認視窗。</summary>
    public bool NeedsConfirmation => Title is not null;
}

/// <summary>
/// 判斷內文的連結能不能打開、要不要先問。<c>http</c> 一律先問，顯示的文字像網址但主機不一樣也要先問。
/// </summary>
public static class LinkCheck
{
    private const string Unencrypted = "這個網址沒有加密，傳送的內容可能被別人看到或改掉。";

    /// <summary>判斷一個連結。</summary>
    /// <param name="text">連結上顯示的文字。</param>
    /// <param name="target">連結真正的網址。</param>
    /// <returns>怎麼打開。不是 <c>https</c> 或 <c>http</c>、有帳號密碼的網址不能打開，回傳 null。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public static LinkDecision? Check(string text, Uri target)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(target);

        if (!RichLinks.TryCreate(target.OriginalString, out var link)) return null;

        var realHost = link.IdnHost;
        var shownHost = ShownHost(text.Trim());
        var isDifferent = shownHost is not null && !SameHost(shownHost, realHost);
        var isPlain = link.Scheme == Uri.UriSchemeHttp;

        if (isDifferent)
            return new LinkDecision(link, "要打開這個連結嗎？", $"連結上寫的是 {shownHost}，實際會打開 {realHost}。" + (isPlain ? Unencrypted : ""));
        if (isPlain)
            return new LinkDecision(link, "要打開沒有加密的網址嗎？", $"會打開 {realHost}。{Unencrypted}");
        return new LinkDecision(link, null, null);
    }

    // 文字是完整的網址，或長得像主機名稱（bank.example、bank.example/login），回傳它的主機。不像網址是 null
    private static string? ShownHost(string text)
    {
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return null;

        if (Uri.TryCreate(text, UriKind.Absolute, out var full))
            return full.Scheme is "http" or "https" && full.Host.Length > 0 ? full.IdnHost : null;

        var host = text.Split('/', '?', '#')[0];
        var labels = host.Split('.');
        if (labels.Length < 2 || labels.Any(l => l.Length == 0 || !l.All(c => char.IsLetterOrDigit(c) || c == '-'))) return null;

        // 最後一段要有字母，1.5 這種數字不算
        if (!labels[^1].Any(char.IsLetter)) return null;
        return Uri.TryCreate("https://" + host, UriKind.Absolute, out var guessed) ? guessed.IdnHost : null;
    }

    private static bool SameHost(string shown, string real) =>
        string.Equals(WithoutWww(shown), WithoutWww(real), StringComparison.OrdinalIgnoreCase);

    private static string WithoutWww(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
}
