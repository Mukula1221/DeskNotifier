using System.Globalization;

namespace DeskNotifier.Core.Notifications;

/// <summary>檔案大小給人看的寫法，例如附件清單上的「32 KB」「1.2 MB」。</summary>
public static class SizeText
{
    private const long Kilo = 1024;
    private const long Mega = 1024 * 1024;

    /// <summary>不到 1 KB 寫「1 KB」，不到 1 MB 寫整數 KB（無條件進位），1 MB 以上寫到小數一位。</summary>
    /// <param name="bytes">大小，單位是 byte。不知道是 null。</param>
    /// <returns>大小的文字。不知道或是負數就是 null。</returns>
    public static string? Describe(long? bytes) => bytes switch
    {
        null or < 0 => null,
        < Mega => string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (bytes.Value + Kilo - 1) / Kilo)} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes.Value / (double)Mega:0.0} MB"),
    };
}
