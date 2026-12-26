using System.Collections.Frozen;
using System.Text.RegularExpressions;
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
/// 判斷內文的連結能不能打開、要不要先問。<c>http</c> 一律先問，文字裡寫的網站和真正打開的不一樣也要先問。
/// </summary>
/// <remarks>文字裡的哪些字算網站，規則在內文設計第 7.6 節。</remarks>
public static partial class LinkCheck
{
    private const string Unencrypted = "這個網址沒有加密，傳送的內容可能被別人看到或改掉。";

    // 真正會打開的網站寫在後面，前面太長會把它推到看不見的地方
    private const int MaxShownHost = 60;

    // 網站名稱裡的字，不含中日韓文字。「請登入bank.example看看」前後沒有空白，也要切得開
    private const string Letter = @"[^\W_\u3040-\u9FFF\uAC00-\uD7AF]";
    private const string LetterOrHyphen = $"(?:{Letter}|[_-])";

    // 只列常見的。合法的結尾全部列的話，DeskNotifier.App、user.id 這種程式裡的名稱也會被當成網站
    private static readonly FrozenSet<string> CommonEndings = FrozenSet.ToFrozenSet(
        [
            "com", "net", "org", "edu", "gov", "mil", "biz", "asia", "taipei", "bank",
            "tw", "cn", "hk", "mo", "jp", "kr", "sg", "my", "th", "vn", "ph", "au", "nz", "us", "ca", "uk", "eu", "de", "fr", "nl", "ch",
            "io", "ai", "co", "me", "tv", "cc", "ly", "gl", "gle", "be",
            "example", "local", "internal",
        ],
        StringComparer.OrdinalIgnoreCase);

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

        // TryCreate 收的網址，IdnHost 一定是 ASCII
        var realHost = link.IdnHost;
        var otherHost = ShownHosts(text).Find(host => !SameHost(host, realHost));
        var isPlain = link.Scheme == Uri.UriSchemeHttp;

        if (otherHost is not null)
            return new LinkDecision(link, "要打開這個連結嗎？", $"連結上寫的是 {DisplayText.Clean(otherHost, MaxShownHost)}，實際會打開 {realHost}。" + (isPlain ? Unencrypted : ""));
        if (isPlain)
            return new LinkDecision(link, "要打開沒有加密的網址嗎？", $"會打開 {realHost}。{Unencrypted}");
        return new LinkDecision(link, null, null);
    }

    // 文字裡寫的網站，照出現的順序
    private static List<string> ShownHosts(string text)
    {
        var hosts = new List<string>();
        foreach (Match match in ShownSites().Matches(text))
        {
            var (address, name) = (match.Groups["address"], match.Groups["name"]);
            if (address.Success) hosts.Add(HostOf(address.Value));
            else if (IsSite(name.Value)) hosts.Add(HostOf(name.Value));
        }

        // 中文的網站名稱在句子裡切不開，整段文字就是網址才認得出來
        if (hosts.Count == 0 && WholeHost(text.Trim()) is { } whole) hosts.Add(whole);
        return hosts;
    }

    // address 有寫 http:// 或 https://，name 沒有寫。name 前後有 @ 的是 email，不算。
    // 後面的路徑和參數一起收掉，裡面的字不是要打開的網站
    [GeneratedRegex(
        $@"(?:https?://(?<address>(?>(?:[.．:@%_-]*{Letter}+)+))|(?<!{LetterOrHyphen}|@)(?<name>(?>(?:{LetterOrHyphen}+[.．])+{Letter}+))(?!@))(?::[0-9]+)?(?:[/?#]\S*)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShownSites();

    private static bool IsSite(string name)
    {
        var labels = name.Split('.', '．');
        if (labels.Length < 2) return false;
        if (labels[0].Equals("www", StringComparison.OrdinalIgnoreCase)) return true;

        // 「1.IT 公告」「A.ai」是編號和縮寫，所以結尾的前一段要有兩個字以上，而且有字母。ASP.NET、Json.NET 是產品名稱
        var (beforeEnding, ending) = (labels[^2], labels[^1]);
        return CommonEndings.Contains(ending) && ending != "NET" && beforeEnding.Length >= 2 && beforeEnding.Any(char.IsLetter);
    }

    private static string? WholeHost(string text)
    {
        if (text.Any(char.IsWhiteSpace)) return null;

        if (Parse(text) is { } full)
            return full.Scheme is "http" or "https" && full.Host.Length > 0 ? HostOf(full) : null;

        var host = text.Split('/', '?', '#')[0];
        return IsSite(host) && host.All(c => char.IsLetterOrDigit(c) || c is '-' or '.') ? HostOf(host) : null;
    }

    private static Uri? Parse(string text)
    {
        try
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var address) ? address : null;
        }
        catch (IndexOutOfRangeException)
        {
            // .NET 的 bug：// 後面接一個改變文字方向的字元會丟例外，不是回傳 false
            return null;
        }
    }

    // 讀不懂的和帶著帳號的（bank.example@evil.example）照原樣回傳。真正的主機不會長這樣，所以會算成不一樣，先問過使用者
    private static string HostOf(string address) =>
        Parse("https://" + address.Replace('．', '.')) is { UserInfo.Length: 0 } parsed ? HostOf(parsed) : address;

    // 有的主機轉不成 xn-- 的寫法，讀 IdnHost 會丟例外，照原樣回傳。真正的主機一定是 ASCII，所以會算成不一樣，先問過使用者
    private static string HostOf(Uri address)
    {
        try
        {
            return address.IdnHost;
        }
        catch (UriFormatException)
        {
            return address.Host;
        }
    }

    private static bool SameHost(string shown, string real) =>
        string.Equals(WithoutWww(shown), WithoutWww(real), StringComparison.OrdinalIgnoreCase);

    private static string WithoutWww(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
}
