namespace DeskNotifier.Probe;

public static class InputAddress
{
    // 使用者常直接貼瀏覽器的網址，信箱連線只需要主機名稱
    public static string? MailHost(string input) => Web(input)?.Host;

    public static Uri? Web(string input)
    {
        var text = input.Trim();
        var withScheme = text.Contains("://") ? text : $"https://{text}";
        return Uri.TryCreate(withScheme, UriKind.Absolute, out var address) && address.Host.Length > 0 ? address : null;
    }
}
