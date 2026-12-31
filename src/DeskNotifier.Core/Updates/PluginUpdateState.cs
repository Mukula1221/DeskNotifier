namespace DeskNotifier.Core.Updates;

/// <summary>下載工作是更新已安裝的插件，還是新裝。</summary>
public enum JobKind
{
    /// <summary>更新已安裝的插件。</summary>
    Update,

    /// <summary>從「可安裝插件」小視窗新裝。</summary>
    Install,
}

/// <summary>使用者按了「更新」或「安裝」之後記下的一筆下載工作，做完或使用者移除插件才拿掉。</summary>
/// <param name="Id">插件識別碼。</param>
/// <param name="Kind">更新還是新裝。</param>
/// <param name="Version">要下載的版本。</param>
/// <param name="Tag">插件檔所在的 Release。</param>
/// <param name="File">Release 裡的檔名。</param>
/// <param name="Size">插件檔的 byte 數。</param>
/// <param name="Sha256">插件檔的 SHA-256，64 個小寫十六進位字。</param>
/// <param name="Failures">自動再試遇到一般失敗的次數，到 3 就停止自動再試。</param>
/// <param name="Problem">上次失敗的原因，沒有失敗過是 null。</param>
/// <remarks>大小、SHA-256、tag 從簽過的插件索引抄來，但存在本機的檔案可能被改過，每次接著做之前都要再和插件索引對一次。</remarks>
public sealed record DownloadJob(string Id, JobKind Kind, Version Version, string Tag, string File, long Size, string Sha256, int Failures, string? Problem);

/// <summary>重新啟動後載入失敗的版本。插件索引出現更新的版本之前，這一版不再顯示「更新」或「安裝」。</summary>
/// <param name="Id">插件識別碼。</param>
/// <param name="Version">載入失敗的版本。</param>
/// <param name="Reason">短的原因，例如「插件建立時出錯」。</param>
public sealed record FailedVersion(string Id, Version Version, string Reason);

/// <summary><c>{資料資料夾}/plugin-updates.json</c> 的內容。</summary>
public sealed record PluginUpdateState
{
    /// <summary>還沒檢查過，第一次啟動時用這個。</summary>
    public static PluginUpdateState Empty { get; } = new();

    /// <summary>看過最大的 serial。比這個小的插件索引不用，擋住拿舊的插件索引裝回舊版。</summary>
    public long HighestSerial { get; init; }

    /// <summary>上次開始抓插件索引的時間，不管成功或失敗。</summary>
    public DateTimeOffset? LastCheckAttempt { get; init; }

    /// <summary>上次成功抓到而且驗過的時間。</summary>
    public DateTimeOffset? LastCheckSuccess { get; init; }

    /// <summary>使用者按過「更新」或「安裝」、還沒做完的工作，照按的順序。</summary>
    public IReadOnlyList<DownloadJob> Jobs { get; init; } = [];

    /// <summary>重新啟動後載入失敗的版本。</summary>
    public IReadOnlyList<FailedVersion> FailedVersions { get; init; } = [];
}
