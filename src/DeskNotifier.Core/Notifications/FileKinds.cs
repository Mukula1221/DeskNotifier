using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>從檔名看附件能不能直接看，和存檔時建議的檔名。</summary>
public static class FileKinds
{
    // 這些是瀏覽器播得出來的。能不能播還要看裡面的編碼
    private static readonly string[] Videos = [".mp4", ".m4v", ".mov", ".webm", ".ogv"];
    private static readonly string[] Images = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    // 在一種系統下載的檔案可能拿到另一種系統用，所以不管現在是哪一種系統，都照比較嚴格的規則
    private const string NotAllowed = "\"<>|:*?\\/";

    /// <summary>圖片或影片。都不是就是 null。</summary>
    /// <param name="fileName">檔名。</param>
    public static ContentMediaKind? Of(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var extension = ExtensionOf(fileName);
        return Images.Contains(extension) ? ContentMediaKind.Image : Videos.Contains(extension) ? ContentMediaKind.Video : null;
    }

    /// <summary>存檔時建議的檔名。檔名是別人取的，拿掉路徑和不能用的字。</summary>
    /// <param name="fileName">整理過的檔名，可以是空的。</param>
    /// <param name="fallback">檔名是空的時候用的，例如「圖片」。</param>
    /// <param name="extension">檔名沒有副檔名時補上，不含點。不知道是空字串。</param>
    public static string Suggest(string fileName, string fallback, string extension = "")
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(extension);

        // 結尾的點和空白，有的系統會自己拿掉，存出來的副檔名就和看到的不一樣
        var name = string.Concat(fileName.Select(c => c < ' ' || NotAllowed.Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
        if (name.Trim('_', '.').Length == 0) name = fallback;
        return extension.Length > 0 && ExtensionOf(name).Length == 0 ? $"{name}.{extension}" : name;
    }

    /// <summary>小寫的副檔名，有點，例如 <c>.xlsx</c>。沒有或看起來不像副檔名是空字串。</summary>
    /// <param name="fileName">檔名。</param>
    public static string ExtensionOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var dot = fileName.LastIndexOf('.');
        return dot > 0 && fileName.Length - dot is > 1 and <= 6 && fileName.AsSpan(dot + 1).IndexOfAnyExcept(Letters) < 0 ? fileName[dot..].ToLowerInvariant() : "";
    }

    private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
}
