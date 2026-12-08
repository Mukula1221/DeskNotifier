using System.Security.Cryptography;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;

namespace DeskNotifier.Core.Updates;

/// <summary>主程式更新檔下載到哪裡、收到多少。</summary>
/// <param name="File">Release 裡的檔名。</param>
/// <param name="Received">收到多少 bytes，包含續傳前已經有的。</param>
/// <param name="Size">整個檔案多大。</param>
public sealed record HostFileProgress(string File, long Received, long Size);

/// <summary>
/// 主程式的更新套件先下載到資料資料夾的 <c>host-downloads</c>，比對過大小和 SHA-256 再複製給 Velopack。
/// 只有主程式更新會清這個資料夾，插件的 <c>downloads</c> 由插件更新自己清。
/// </summary>
/// <param name="dataFolder">資料資料夾。</param>
/// <param name="source">主程式自己組網址用的 Releases。</param>
/// <param name="downloader">共用的下載元件。</param>
/// <param name="log">寫 log。</param>
public sealed class HostDownloads(string dataFolder, Uri source, Downloader downloader, FileLog log)
{
    /// <summary>資料資料夾裡放主程式更新檔的資料夾。</summary>
    public const string FolderName = "host-downloads";

    private const string LogSource = "主程式更新";
    private const string PartSuffix = ".part";
    private const string ETagSuffix = ".part.etag";

    // 主程式的套件比插件大，整次給 30 分鐘。30 秒沒收到資料就停是 Downloader 自己管
    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(30);

    /// <summary>放主程式更新檔的資料夾。</summary>
    public string Folder { get; } = Path.Combine(dataFolder, FolderName);

    /// <summary>交給 Velopack 的套件清單。</summary>
    /// <remarks>
    /// Velopack 組差異版時拿本機最新的完整版當底，所以差異版只在它的 <c>from</c> 等於本機最新的完整版時放。
    /// 例如正在跑 0.5.0、0.5.1 已經下載好，本機最新的完整版是 0.5.1，這時候從 0.5.1 來的差異版才用得上。
    /// </remarks>
    /// <param name="index">驗過簽章的主程式索引，沒有的話是 null。</param>
    /// <param name="latestLocalFull">Velopack 本機最新的完整版版本，沒有的話是 null。</param>
    public static IReadOnlyList<HostPackage> Offer(HostIndex? index, Version? latestLocalFull)
    {
        if (index is null) return [];
        return index.Delta is { } delta && latestLocalFull is not null && delta.From == latestLocalFull ? [index.Full, delta] : [index.Full];
    }

    /// <summary>
    /// 下載主程式索引裡的一個套件，比對過大小和 SHA-256 才複製到 <paramref name="localFile"/>。
    /// <c>host-downloads</c> 裡已經有完整的那個檔案時不連網路。
    /// </summary>
    /// <param name="index">驗過簽章的主程式索引。</param>
    /// <param name="file">Velopack 要的檔名，一定要是索引裡的套件。</param>
    /// <param name="localFile">Velopack 要的檔案放哪裡。</param>
    /// <param name="progress">收到多少，給畫面用。</param>
    /// <param name="cancel">取消。</param>
    /// <exception cref="InvalidOperationException">索引裡沒有 <paramref name="file"/>。</exception>
    /// <exception cref="DownloadException">下載失敗，或大小、雜湊不對。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> 取消了。</exception>
    /// <exception cref="IOException">寫不進硬碟。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫進硬碟。</exception>
    public async Task FetchAsync(HostIndex index, string file, string localFile, IProgress<HostFileProgress>? progress, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrEmpty(localFile);

        // Velopack 給的檔名不能直接拿來組網址或路徑，只認簽過章的索引裡寫的
        var package = index.Packages.SingleOrDefault(p => string.Equals(p.File, file, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"主程式索引裡沒有 {file}");

        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, package.File);
        var sha256 = Convert.FromHexString(package.Sha256);

        if (await IsCompleteAsync(path, package.Size, sha256, cancel))
        {
            log.Write(LogSource, $"{package.File} 已經下載好，不再下載");
            progress?.Report(new(package.File, package.Size, package.Size));
        }
        else
        {
            DeleteFile(path);
            var address = HostReleases.FileAddress(source, index.Tag, package.File);
            log.Write(LogSource, $"下載 {address}，{package.Size} bytes");
            await downloader.DownloadFileAsync(address, path, package.Size, sha256, FileTimeout, new Progress(package, progress), cancel);
        }

        File.Copy(path, localFile, overwrite: true);
    }

    /// <summary>刪掉 <c>host-downloads</c> 裡用不到的檔案。</summary>
    /// <param name="keepFor">還在下載的那一版的主程式索引，它的套件和下載到一半的檔案留著。null 的話全部刪掉。</param>
    public void DeleteUnused(HostIndex? keepFor)
    {
        var used = (keepFor?.Packages ?? [])
            .SelectMany(p => new[] { p.File, p.File + PartSuffix, p.File + ETagSuffix })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var path in Directory.EnumerateFiles(Folder))
            {
                if (!used.Contains(Path.GetFileName(path))) DeleteFile(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(LogSource, ex);
        }
    }

    /// <summary>刪掉 <c>host-downloads</c> 裡全部的檔案，例如 Velopack 已經準備好新版。</summary>
    public void DeleteAll() => DeleteUnused(null);

    private static async Task<bool> IsCompleteAsync(string path, long size, byte[] sha256, CancellationToken cancel)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != size) return false;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            return CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(stream, cancel), sha256);
        }
        // 讀不到就當成沒有，重新下載時寫不進去才算失敗
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // 刪不掉的留到下次啟動 DeleteUnused 再刪
    private void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(LogSource, ex);
        }
    }

    private sealed class Progress(HostPackage package, IProgress<HostFileProgress>? progress) : IProgress<long>
    {
        public void Report(long value) => progress?.Report(new(package.File, value, package.Size));
    }
}
