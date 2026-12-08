using System.Runtime.ExceptionServices;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Updates;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace DeskNotifier.App.Updates;

/// <summary>
/// 用 Velopack 準備和換上主程式的新版。整個程式共用一個 <see cref="UpdateManager"/>，
/// 它的更新來源要等 <see cref="Connect"/> 接上 <see cref="HostUpdates"/> 才能用。
/// </summary>
internal sealed class VelopackHost : IHostInstaller
{
    private readonly IVelopackLocator _locator;
    private readonly LateSource _source = new();
    private readonly UpdateManager _manager;

    /// <summary>用 Velopack 找到的這一份程式。</summary>
    /// <param name="locator">這一份程式裝在哪裡、套件放哪裡。平常是 <c>VelopackApp.Run()</c> 設好的 <see cref="VelopackLocator.Current"/>。</param>
    public VelopackHost(IVelopackLocator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        _locator = locator;
        _manager = new UpdateManager(_source, new UpdateOptions(), locator);
    }

    /// <summary>用 <c>Setup.exe</c> 裝的，或從 <c>Portable.zip</c> 解開的。從 <c>bin</c> 執行的開發版是 false。</summary>
    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>從 <c>Portable.zip</c> 解開的。</summary>
    public bool IsPortable => _manager.IsPortable;

    /// <summary>安裝資料夾，例如 <c>%LOCALAPPDATA%\DeskNotifierApp</c>。開發版是 null。</summary>
    public string? RootAppDir => _locator.RootAppDir;

    public Version? Pending => ToVersion(_manager.UpdatePendingRestart?.Version);

    public Version? LatestLocalFull => ToVersion(_locator.GetLatestLocalFullPackage()?.Version);

    /// <summary>Velopack 的版本只取前三段，和主程式索引的版本比較。</summary>
    internal static Version? ToVersion(SemanticVersion? version) =>
        version is null ? null : new Version(version.Major, version.Minor, version.Patch);

    /// <summary>接上主程式更新，之後 Velopack 才拿得到清單和檔案。呼叫一次。</summary>
    /// <param name="updates">主程式更新的檢查和下載工作。</param>
    public void Connect(HostUpdates updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        _source.Inner = new HostUpdateSource(() => updates.Index, updates.Downloads, updates.DownloadProgress);
    }

    public async Task PrepareAsync(Version target, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(target);
        try
        {
            // CheckForUpdatesAsync 不收取消，清單是從記憶體裡的索引組的，很快
            var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            var found = ToVersion(info?.TargetFullRelease.Version);
            if (info is null || found != target)
                throw new HostInstallException(HostInstallFailure.Prepare, $"Velopack 找到的新版是 {found?.ToString() ?? "沒有"}，要準備的是 {target}");

            await _manager.DownloadUpdatesAsync(info, null, cancel).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ExceptionDispatchInfo.Throw(Translate(ex));
        }
    }

    /// <summary>
    /// 開 Velopack 的 Update.exe，等這個程式結束後換上準備好的新版，再用 <paramref name="restartArgs"/> 啟動新版。
    /// 換的時候不跳任何視窗。呼叫完要馬上結束程式。
    /// </summary>
    /// <param name="target">要換上的版本，一定要是 <see cref="Pending"/>。</param>
    /// <param name="restartArgs">新版啟動時帶的參數。</param>
    /// <exception cref="HostInstallException">準備好的不是 <paramref name="target"/>。</exception>
    public void Apply(Version target, string[] restartArgs)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(restartArgs);

        var pending = _manager.UpdatePendingRestart;
        if (pending is null || ToVersion(pending.Version) != target)
            throw new HostInstallException(HostInstallFailure.Prepare, $"準備好的新版是 {ToVersion(pending?.Version)?.ToString() ?? "沒有"}，要換的是 {target}");

        _manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true, restartArgs);
    }

    /// <summary>
    /// 把 Velopack 的例外換成 <see cref="UpdateErrors.HostReason"/> 認得的：雜湊不對是 <see cref="HostInstallFailure.Tampered"/>，
    /// 網路、硬碟和取消照原樣，其他的都是 <see cref="HostInstallFailure.Prepare"/>。Velopack 會把我們丟的例外包起來，所以往裡面找。
    /// </summary>
    internal static Exception Translate(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        for (var inner = error; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case HostInstallException or DownloadException or OperationCanceledException or IOException or UnauthorizedAccessException:
                    return inner;
                case ChecksumFailedException:
                    return new HostInstallException(HostInstallFailure.Tampered, "Velopack 比對雜湊不對", inner);
            }
        }

        return new HostInstallException(HostInstallFailure.Prepare, "Velopack 準備不了新版", error);
    }

    // UpdateManager 建立時就要給來源，但來源要用的 HostUpdates 要等 AppServices 建立後才有
    private sealed class LateSource : IUpdateSource
    {
        private IUpdateSource? _inner;

        public IUpdateSource? Inner
        {
            get => Volatile.Read(ref _inner);
            set => Volatile.Write(ref _inner, value);
        }

        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            Connected.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease);

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default) =>
            Connected.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);

        private IUpdateSource Connected => Inner ?? throw new InvalidOperationException("主程式更新還沒接上 Velopack");
    }
}
