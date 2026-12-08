using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace DeskNotifier.InstallerSpike;

/// <summary>
/// 實驗 E1、E2 用的自訂來源：不讀 vpk 產生的 releases.win.json，自己從檔名組清單、自己算雜湊，
/// 和正式版從主程式索引組清單的做法一樣。
/// </summary>
/// <param name="hashMode">
/// both：SHA1 和大寫 SHA256。upper：只給大寫 SHA256。lower：只給小寫 SHA256。
/// wrong：給錯的 SHA256。sha1lower：只給小寫 SHA1。後面加 -nodelta 就不放 delta，單獨寫 nodelta 等於 upper-nodelta。
/// </param>
internal sealed partial class FolderSource(string folder, string hashMode, string? onlyFull = null, bool slow = false) : IUpdateSource
{
    internal int? ExitAfterDownloadMs { get; init; }

    internal Action? ExitAt { get; set; }

    [GeneratedRegex(@"^(?<id>.+)-(?<version>\d+\.\d+\.\d+)-(?<type>full|delta)\.nupkg$")]
    private static partial Regex PackageName();

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        var noDelta = hashMode.EndsWith("nodelta", StringComparison.Ordinal);
        var mode = hashMode.Replace("-nodelta", "", StringComparison.Ordinal);
        var assets = new List<VelopackAsset>();
        foreach (var file in Directory.GetFiles(folder, "*.nupkg"))
        {
            var name = PackageName().Match(Path.GetFileName(file));
            if (!name.Success)
                continue;
            var isFull = name.Groups["type"].Value == "full";
            if (onlyFull is not null && (!isFull || name.Groups["version"].Value != onlyFull))
                continue;
            if (!isFull && noDelta)
                continue;

            var bytes = await File.ReadAllBytesAsync(file);
            var sha1 = Convert.ToHexString(SHA1.HashData(bytes));
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            assets.Add(new VelopackAsset
            {
                PackageId = name.Groups["id"].Value,
                Version = SemanticVersion.Parse(name.Groups["version"].Value),
                Type = isFull ? VelopackAssetType.Full : VelopackAssetType.Delta,
                FileName = Path.GetFileName(file),
                Size = bytes.LongLength,
                SHA1 = mode switch { "both" => sha1, "sha1lower" => sha1.ToLowerInvariant(), _ => "" },
                SHA256 = mode switch
                {
                    "lower" => sha256.ToLowerInvariant(),
                    "wrong" => new string('0', 64),
                    "sha1lower" => "",
                    _ => sha256,
                },
            });
        }
        SpikeLog.Write("feed", string.Join(" ", assets.Select(a => $"{a.FileName}({a.Type})")));
        return new VelopackAssetFeed { Assets = [.. assets] };
    }

    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
    {
        SpikeLog.Write("download", releaseEntry.FileName);
        var from = Path.Combine(folder, releaseEntry.FileName);
        if (!slow)
        {
            File.Copy(from, localFile, overwrite: true);
            progress(100);
        }
        else
        {
            // 放慢才來得及在下載途中結束程式
            await using var input = File.OpenRead(from);
            await using var output = File.Create(localFile);
            var buffer = new byte[256 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer, cancelToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancelToken);
                var percent = (int)(input.Position * 100 / input.Length);
                progress(percent);
                if (percent >= 50)
                    ExitAt?.Invoke();
                await Task.Delay(20, cancelToken);
            }
        }

        // 下載完之後 Velopack 才開始用 delta 組回完整版，過一段時間結束程式，就會停在組到一半
        if (ExitAfterDownloadMs is { } ms)
            _ = Task.Delay(ms, CancellationToken.None).ContinueWith(_ => ExitAt?.Invoke(), TaskScheduler.Default);
    }
}
