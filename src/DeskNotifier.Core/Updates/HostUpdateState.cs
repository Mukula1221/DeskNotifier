namespace DeskNotifier.Core.Updates;

/// <summary>主程式的下載工作：抓到新版後記下，準備好或不再需要才拿掉。</summary>
/// <param name="Version">要下載的版本。每次做之前照驗過的主程式索引更新。</param>
/// <param name="Failures">自動再試遇到一般失敗的次數，到 3 就停止自動再試。</param>
/// <param name="Problem">上次失敗的原因，沒有失敗過是 null。</param>
public sealed record HostJob(Version Version, int Failures, string? Problem);

/// <summary>換版本的紀錄：換之前記下目標版本，下次啟動看有沒有換成功。</summary>
/// <param name="Target">要換到的版本。</param>
/// <param name="Failures">換到這一版失敗的次數，到 3 就不再自動換。</param>
/// <param name="Problem">上次失敗的原因，沒有失敗過是 null。</param>
/// <param name="InProgress">已經交給 Velopack 換，還沒看到結果。</param>
public sealed record HostApply(Version Target, int Failures, string? Problem, bool InProgress);

/// <summary><c>{資料資料夾}/host-update.json</c> 的內容。</summary>
public sealed record HostUpdateState
{
    /// <summary>還沒檢查過，第一次啟動時用這個。</summary>
    public static HostUpdateState Empty { get; } = new();

    /// <summary>看過最大的 serial，和插件索引的分開記。比這個小的主程式索引不用。</summary>
    public long HighestSerial { get; init; }

    /// <summary>上次開始抓主程式索引的時間，不管成功或失敗。</summary>
    public DateTimeOffset? LastCheckAttempt { get; init; }

    /// <summary>上次成功抓到而且驗過的時間。</summary>
    public DateTimeOffset? LastCheckSuccess { get; init; }

    /// <summary>還沒做完的下載工作，最多一筆。</summary>
    public HostJob? Job { get; init; }

    /// <summary>換版本的紀錄，沒有在換也沒有失敗過的話是 null。</summary>
    public HostApply? Apply { get; init; }

    /// <summary>上一次啟動的主程式版本，三段。和目前的不一樣就是新版第一次啟動。</summary>
    public string? LastRunVersion { get; init; }
}
