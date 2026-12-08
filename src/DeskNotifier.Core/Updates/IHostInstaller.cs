namespace DeskNotifier.Core.Updates;

/// <summary>把主程式新版準備好、等下次啟動換上去的元件。App 用 Velopack 實作，<c>DeskNotifier.Core</c> 不認識 Velopack。</summary>
public interface IHostInstaller
{
    /// <summary>已經準備好、等重新啟動換上去的版本，沒有的話是 null。</summary>
    Version? Pending { get; }

    /// <summary>本機最新的完整版套件的版本，差異版要拿它當底。沒有的話是 null。</summary>
    Version? LatestLocalFull { get; }

    /// <summary>找新版並下載、準備好。下載會回頭呼叫 <see cref="HostDownloads.FetchAsync"/>。</summary>
    /// <param name="target">主程式索引裡的版本。</param>
    /// <param name="cancel">取消。</param>
    /// <exception cref="HostInstallException">新版準備不起來。</exception>
    /// <exception cref="DeskKit.Core.Updates.DownloadException">下載失敗。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> 取消了。</exception>
    Task PrepareAsync(Version target, CancellationToken cancel);
}
