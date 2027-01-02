using System.ComponentModel;
using System.Diagnostics;

namespace DeskNotifier.App.Updates;

/// <summary>
/// 安裝版或 portable 版拿不到 <c>SingleInstance</c> 時，看是不是舊的解壓縮版還開著。
/// 只看路徑，不結束對方：<c>SingleInstance</c> 不是安全機制，程式不替使用者關掉別的程式。
/// </summary>
internal static class OtherCopy
{
    /// <summary>舊的那一份還開著時給使用者看的說明。portable 版沒有開始功能表的捷徑，所以不寫「從開始功能表」。</summary>
    internal static string Problem => $"另一份 Desk Notifier 還開著。請{SystemText.Current.QuitFromTray}，再打開一次 Desk Notifier。";

    /// <summary>另一份程式的路徑不在 <paramref name="root"/> 裡面。讀不到路徑時不算。</summary>
    /// <param name="processPath">另一份程式的完整路徑，讀不到是 null。</param>
    /// <param name="root">這一份的安裝資料夾或 portable 資料夾。</param>
    internal static bool IsOutside(string? processPath, string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        return processPath is not null && !InstallPlace.IsInsideOrSame(processPath, root);
    }

    /// <summary>有和這一份同名、但不在 <paramref name="root"/> 裡面的程式在跑。</summary>
    /// <param name="root">這一份的安裝資料夾或 portable 資料夾。</param>
    /// <param name="processName">程式的名稱，沒有副檔名。沒給的話是這一支程式的。</param>
    internal static bool AnyOutside(string root, string? processName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);

        using var self = Process.GetCurrentProcess();
        var others = Process.GetProcessesByName(processName ?? self.ProcessName);
        try
        {
            return others.Any(other => other.Id != self.Id && IsOutside(PathOf(other), root));
        }
        finally
        {
            foreach (var other in others) other.Dispose();
        }
    }

    /// <summary>程式的執行檔在哪裡。讀不到時是 null，例如別的帳號的程式。</summary>
    internal static string? PathOf(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        // 別的帳號的程式不讓我們讀，或剛好結束了
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
