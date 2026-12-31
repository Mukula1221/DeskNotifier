using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace DeskNotifier.App;

/// <summary>
/// 在下載的檔案加上「來自網際網路」的記號，和瀏覽器下載的一樣。打開執行檔或有巨集的文件時，作業系統會先檢查。
/// </summary>
internal static class DownloadMark
{
    // 路徑寫死，不會載入到別人放的同名檔案
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    /// <param name="path">完整路徑。加不上去的話不丟例外，檔案本身沒問題。</param>
    public static void Add(string path)
    {
        if (OperatingSystem.IsWindows()) AddZone(path);
        else if (OperatingSystem.IsMacOS()) AddQuarantine(path);
    }

    /// <summary>macOS 的 <c>com.apple.quarantine</c>：旗標、十六進位的時間、哪個程式下載的、編號。</summary>
    internal static string Quarantine(DateTimeOffset at, Guid id) =>
        string.Create(CultureInfo.InvariantCulture, $"0081;{at.ToUnixTimeSeconds():x8};Desk Notifier;{id.ToString().ToUpperInvariant()}");

    private static void AddZone(string path)
    {
        try
        {
            File.WriteAllText($"{path}:Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 隨身碟常用的檔案系統放不了這個記號
            Trace.TraceWarning($"下載的檔案沒有加上「來自網際網路」的記號：{ex.GetType().Name}");
        }
    }

    [SupportedOSPlatform("macos")]
    private static void AddQuarantine(string path)
    {
        var value = Encoding.UTF8.GetBytes(Quarantine(DateTimeOffset.UtcNow, Guid.NewGuid()));
        if (SetAttribute(path, "com.apple.quarantine", value, (nuint)value.Length, 0, 0) != 0)
            Trace.TraceWarning($"下載的檔案沒有加上「來自網際網路」的記號：errno {Marshal.GetLastPInvokeError()}");
    }

    [DllImport(LibSystem, EntryPoint = "setxattr", ExactSpelling = true, SetLastError = true)]
    private static extern int SetAttribute(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[] value, nuint size, uint position, int options);
}
