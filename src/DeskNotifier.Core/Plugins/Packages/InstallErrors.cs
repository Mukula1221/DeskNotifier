namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>把寫插件資料夾時的硬碟錯誤換成給使用者看的原因。</summary>
public static class InstallErrors
{
    // Win32 的錯誤碼包成 HRESULT
    // 防毒軟體抓著檔案時換資料夾名稱，Windows 回的是存取被拒，不是共用違規
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private const int DiskFull = unchecked((int)0x80070070);
    private const int HandleDiskFull = unchecked((int)0x80070027);

    /// <summary>認得的錯誤回傳原因，例如「磁碟空間不夠」，可以直接接在「：」後面顯示。</summary>
    /// <param name="error">寫插件資料夾時丟的例外。</param>
    /// <returns>給使用者看的原因。認不得的是 null，要記到 log。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public static string? Reason(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        return error switch
        {
            UnauthorizedAccessException or IOException { HResult: AccessDenied } => "沒有權限寫入插件資料夾，或檔案被其他程式使用中",
            IOException { HResult: SharingViolation or LockViolation } => "檔案被其他程式使用中，可能是防毒軟體",
            IOException { HResult: DiskFull or HandleDiskFull } => "磁碟空間不夠",
            _ => null,
        };
    }
}
