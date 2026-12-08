using DeskNotifier.Core.Updates;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace DeskNotifier.App.Updates;

/// <summary>
/// 給 Velopack 的更新來源。清單從驗過簽章的主程式索引組，不連網路；下載交給 <see cref="HostDownloads"/>，
/// 所以 Velopack 只拿得到大小和 SHA-256 都比對過的檔案。
/// </summary>
/// <param name="index">目前驗過簽章的主程式索引，沒有的話回傳 null。</param>
/// <param name="downloads">下載主程式更新檔的地方。</param>
/// <param name="progress">收到多少，給畫面的進度條。</param>
internal sealed class HostUpdateSource(Func<HostIndex?> index, HostDownloads downloads, IProgress<HostFileProgress> progress) : IUpdateSource
{
    /// <summary>打包時 <c>vpk pack --packId</c> 用的名稱，改了已經安裝的那一份就找不到新版。</summary>
    public const string PackageId = "DeskNotifierApp";

    public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        var current = index();
        var offered = HostDownloads.Offer(current, VelopackHost.ToVersion(latestLocalRelease?.Version));
        var assets = offered.Select(package => new VelopackAsset
        {
            PackageId = PackageId,
            Version = SemanticVersion.Parse(current!.Version.ToString(3)),
            Type = package.Kind == HostPackageKind.Full ? VelopackAssetType.Full : VelopackAssetType.Delta,
            FileName = package.File,
            Size = package.Size,

            // 實驗 E2：Velopack 只比對大寫的 SHA256，沒有 SHA1 也可以。索引裡照樣存小寫
            SHA256 = package.Sha256.ToUpperInvariant(),
            SHA1 = "",
        });
        return Task.FromResult(new VelopackAssetFeed { Assets = [.. assets] });
    }

    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> percent, CancellationToken cancelToken = default)
    {
        ArgumentNullException.ThrowIfNull(releaseEntry);

        var current = index() ?? throw new InvalidOperationException("還沒有驗過簽章的主程式索引");
        await downloads.FetchAsync(current, releaseEntry.FileName, localFile, new BothProgress(progress, percent), cancelToken).ConfigureAwait(false);
    }

    private sealed class BothProgress(IProgress<HostFileProgress> progress, Action<int> percent) : IProgress<HostFileProgress>
    {
        public void Report(HostFileProgress value)
        {
            progress.Report(value);
            percent(value.Size <= 0 ? 100 : (int)Math.Clamp(value.Received * 100 / value.Size, 0, 100));
        }
    }
}
