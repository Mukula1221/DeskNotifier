using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>插件在畫面上的更新狀態。</summary>
public enum OfferState
{
    /// <summary>可以按「更新」或「安裝」。</summary>
    Available,

    /// <summary>新版需要比較新的主程式，不能下載。</summary>
    NeedsNewerHost,

    /// <summary>排隊等前一個插件做完。</summary>
    Waiting,

    /// <summary>下載中，進度在 <see cref="PluginOffer.Percent"/>。</summary>
    Downloading,

    /// <summary>比對雜湊、讀插件檔、解壓。</summary>
    Installing,

    /// <summary>上次失敗了，之後會自動再試。</summary>
    Failed,

    /// <summary>自動再試失敗 3 次，不再自動再試，只能按「再試一次」。</summary>
    StoppedRetrying,

    /// <summary>這一版裝好、重新啟動後載入失敗。</summary>
    LoadFailed,
}

/// <summary>插件索引裡可以更新或安裝的一個插件。</summary>
/// <param name="Latest">插件索引裡的最新版。</param>
/// <param name="Kind">更新已安裝的插件，還是新裝。</param>
/// <param name="Current">現在用的版本。新裝，或已安裝但還沒重新啟動的是 null。</param>
/// <param name="State">畫面要顯示的狀態。</param>
/// <param name="Problem">失敗或載入失敗的原因，畫面自己接「更新沒有完成：」這些字。沒有的話是 null。</param>
/// <param name="Percent">下載中的百分比，0 到 100。不是下載中的話是 null。</param>
public sealed record PluginOffer(IndexedPlugin Latest, JobKind Kind, Version? Current, OfferState State, string? Problem, int? Percent);

public sealed partial class PluginUpdates
{
    private const int MaxFailures = 3;
    private const string UnknownLoadFailure = "檔案壞了，詳細內容在 log";

    private static readonly TimeSpan FileTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(100);

    private readonly List<(string Id, bool ByUser)> _queue = [];
    private bool _working;
    private Task _work = Task.CompletedTask;
    private string? _runningId;
    private OfferState _runningState;
    private int? _percent;
    private CancellationTokenSource? _runningCancel;
    private long _lastProgress;
    private bool _resumedAfterStart;

    /// <summary>已安裝、現在可以按「更新」的插件數量，左側選單「插件」旁邊顯示這個數字。</summary>
    public int UpdateCount => Offers().Count(offer => offer is { Kind: JobKind.Update, State: OfferState.Available });

    /// <summary>最近一次開始的下載工作，測試用來等背景的工作做完。</summary>
    internal Task LastWork
    {
        get
        {
            lock (_gate) return _work;
        }
    }

    private string DownloadsFolder => Path.Combine(Path.GetDirectoryName(_indexPath)!, DataFiles.PluginDownloads);

    /// <summary>可以更新和可以安裝的插件，順序照插件索引。沒有插件索引時是空的。</summary>
    /// <remarks>
    /// 已安裝的照 <c>plugins.json</c> 算：手動放的資料夾、排定移除的、已經排了同版或更新版的、現在的版本不比插件索引舊的都不算。
    /// <c>plugins.json</c> 沒有這個識別碼的，算可以安裝。
    /// </remarks>
    public IReadOnlyList<PluginOffer> Offers()
    {
        var index = Index;
        if (index is null) return [];

        var installed = _installer.Installed;
        var state = State;
        var offers = new List<PluginOffer>();
        lock (_gate)
        {
            foreach (var latest in index.Plugins)
            {
                var record = installed.FirstOrDefault(p => p.Id == latest.Id);
                if (record is not null && !CanUpdate(record, latest.Version)) continue;

                var kind = record is null ? JobKind.Install : JobKind.Update;
                var (offerState, problem, percent) = StateOf(latest, state);
                offers.Add(new(latest, kind, record?.Current?.Version, offerState, problem, percent));
            }
        }

        return offers;
    }

    /// <summary>
    /// 使用者按了「更新」「安裝」或「再試一次」。記下下載工作，排進佇列，在背景一次做一個。
    /// 插件索引裡沒有、需要比較新的主程式、已經在做的，不做任何事。
    /// </summary>
    /// <param name="id">插件識別碼。</param>
    public void Download(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var offer = Offers().FirstOrDefault(o => o.Latest.Id == id);
        if (offer is null or { State: OfferState.NeedsNewerHost or OfferState.Waiting or OfferState.Downloading or OfferState.Installing }) return;

        var tag = Index!.Tag;
        Save(state => state with
        {
            // 再試一次就不再記得那一版載入失敗
            FailedVersions = [.. state.FailedVersions.Where(f => f.Id != id)],
            Jobs = state.Jobs.Any(j => j.Id == id)
                ? state.Jobs
                : [.. state.Jobs, new DownloadJob(id, offer.Kind, offer.Latest.Version, tag, offer.Latest.File, offer.Latest.Size, offer.Latest.Sha256, 0, null)],
        });

        if (State.Jobs.Any(j => j.Id == id)) Enqueue(id, byUser: true);
        else RaiseChanged();
    }

    /// <summary>
    /// 記下重新啟動後排隊的新版有沒有載入。程式啟動時在 <c>PluginInstaller.Commit</c> 之後呼叫。
    /// 插件索引裡有的插件，排隊的新版沒有載入就記下那一版，之後不再顯示「更新」或「安裝」；載入了同版或更新的版本就拿掉紀錄。
    /// </summary>
    /// <param name="results"><c>PluginManager.LoadAll</c> 的結果。</param>
    public void RecordLoadResults(IReadOnlyList<CandidateResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var indexed = Index?.Plugins.Select(p => p.Id).ToHashSet(StringComparer.Ordinal) ?? [];

        Save(state =>
        {
            var failed = state.FailedVersions.ToList();
            foreach (var result in results)
            {
                if (result.Candidate.Id is not { } id) continue;

                // FirstVersion 是 null 代表現在用的那一份載入失敗，不是排隊的新版
                if (!result.FirstLoaded && result.Candidate.FirstVersion is { } version && indexed.Contains(id))
                {
                    failed.RemoveAll(f => f.Id == id);
                    failed.Add(new FailedVersion(id, version, result.Reason ?? UnknownLoadFailure));
                }
                else if (result.Loaded is { } loaded)
                {
                    failed.RemoveAll(f => f.Id == id && loaded.Version >= f.Version);
                }
            }

            return state with { FailedVersions = failed };
        });

        RaiseChanged();
    }

    /// <summary>
    /// 使用者移除插件時呼叫，要在插件異動鎖裡面：拿掉下載工作和載入失敗的紀錄，刪掉下載的檔案。
    /// 正在下載的會停下來，之後不會 <c>Stage</c>。
    /// </summary>
    /// <param name="id">插件識別碼。</param>
    public void Forget(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var job = State.Jobs.FirstOrDefault(j => j.Id == id);

        CancellationTokenSource? running;
        lock (_gate)
        {
            _queue.RemoveAll(q => q.Id == id);
            running = _runningId == id ? _runningCancel : null;
        }

        Save(state => state with
        {
            Jobs = [.. state.Jobs.Where(j => j.Id != id)],
            FailedVersions = [.. state.FailedVersions.Where(f => f.Id != id)],
        });

        // 正在下載的話，檔案還開著，停下來之後由那邊刪
        if (running is not null) running.Cancel();
        else if (job is not null) DeleteDownloads(job.File);

        RaiseChanged();
    }

    // 自動接著做只在啟動後 2 分鐘和電腦醒來、網路恢復時，失敗 3 次的不再自動做
    private void ResumeJobs()
    {
        foreach (var job in State.Jobs.Where(j => j.Failures < MaxFailures)) Enqueue(job.Id, byUser: false);
    }

    private void ResumeJobsAfterStart()
    {
        lock (_gate)
        {
            if (_resumedAfterStart) return;
            _resumedAfterStart = true;
        }

        ResumeJobs();
    }

    private void Enqueue(string id, bool byUser)
    {
        lock (_gate)
        {
            if (_runningId == id || _queue.Any(q => q.Id == id)) return;
            _queue.Add((id, byUser));
            if (!_working)
            {
                _working = true;
                _work = Task.Run(WorkAsync);
            }
        }

        RaiseChanged();
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            (string Id, bool ByUser) next;
            CancellationTokenSource cancel;
            lock (_gate)
            {
                if (_queue.Count == 0 || _stopping.IsCancellationRequested)
                {
                    _working = false;
                    return;
                }

                next = _queue[0];
                _queue.RemoveAt(0);
                cancel = _runningCancel = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                _runningId = next.Id;
                _runningState = OfferState.Downloading;
                _percent = 0;
            }

            try
            {
                await RunJobAsync(next.Id, next.ByUser, cancel.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _runningId = null;
                    _runningCancel = null;
                    _percent = null;
                }

                cancel.Dispose();
                RaiseChanged();
            }
        }
    }

    private async Task RunJobAsync(string id, bool byUser, CancellationToken cancel)
    {
        // 照著本機存的工作做之前，先和驗過簽章的插件索引對一次
        var job = CurrentJob(id);
        if (job is null) return;
        RaiseChanged();

        var path = Path.Combine(DownloadsFolder, job.File);
        try
        {
            Directory.CreateDirectory(DownloadsFolder);
            await _downloader.DownloadFileAsync(
                PluginReleases.FileAddress(_source, job.Tag, job.File), path, job.Size, Convert.FromHexString(job.Sha256), FileTimeout,
                new Progress(this, job.Size), cancel).ConfigureAwait(false);

            SetRunning(OfferState.Installing);
            var package = PluginPackage.Read(await File.ReadAllBytesAsync(path, cancel).ConfigureAwait(false), _hostVersion);
            if (package.Manifest.Id != job.Id || package.Manifest.Version != job.Version)
                throw new DownloadException(DownloadFailure.HashMismatch, "插件檔說明檔的識別碼或版本和插件索引不一樣。");

            using (await _changeLock.EnterAsync(cancel).ConfigureAwait(false))
            {
                // 等鎖的時候使用者可能移除了插件，這時候 Stage 會把剛移除的插件裝回來
                if (!State.Jobs.Any(j => j.Id == id)) return;
                _installer.Stage(package);
                Save(state => state with { Jobs = [.. state.Jobs.Where(j => j.Id != id)] });
            }

            DeleteDownloads(job.File);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 程式關掉時工作留著，下次接著做。使用者移除插件時工作已經拿掉了，刪掉下載到一半的檔案
            if (!State.Jobs.Any(j => j.Id == id)) DeleteDownloads(job.File);
        }
        catch (Exception ex)
        {
            _log.Write(LogSource, ex);
            // 完整下載過的檔案已經驗過或不能用，留著的話下次會被當成下載好的
            DeleteFile(path);
            var counts = !byUser && !UpdateErrors.IsNetwork(ex);
            var reason = UpdateErrors.Reason(ex);
            Save(state => state with
            {
                Jobs = [.. state.Jobs.Select(j => j.Id == id ? j with { Failures = j.Failures + (counts ? 1 : 0), Problem = reason } : j)],
            });
        }
    }

    /// <summary>照插件索引更新工作。插件索引沒有這個插件、需要比較新的主程式，或已經排好同版或更新版時拿掉工作，回傳 null。</summary>
    private DownloadJob? CurrentJob(string id)
    {
        var job = State.Jobs.FirstOrDefault(j => j.Id == id);
        var index = Index;
        if (job is null || index is null) return null;

        var latest = index.Plugins.FirstOrDefault(p => p.Id == id);
        var record = _installer.Installed.FirstOrDefault(p => p.Id == id);
        if (latest is null || latest.MinimumHostVersion > _hostVersion || (record is not null && !CanUpdate(record, latest.Version)))
        {
            _log.Write(LogSource, $"拿掉 {id} 的下載工作：插件索引已經沒有可以下載的版本，或已經排好等重新啟動");
            Save(state => state with { Jobs = [.. state.Jobs.Where(j => j.Id != id)] });
            DeleteDownloads(job.File);
            return null;
        }

        // 按「更新」的意思是換成最新的。同一版雜湊不一樣時，下載到一半的是另一份檔案，不能接著寫
        if (latest.Sha256 != job.Sha256 || latest.File != job.File) DeleteDownloads(job.File);
        var current = job with { Version = latest.Version, Tag = index.Tag, File = latest.File, Size = latest.Size, Sha256 = latest.Sha256 };
        if (current != job) Save(state => state with { Jobs = [.. state.Jobs.Select(j => j.Id == id ? current : j)] });
        return current;
    }

    private (OfferState State, string? Problem, int? Percent) StateOf(IndexedPlugin latest, PluginUpdateState state)
    {
        var id = latest.Id;
        if (state.FailedVersions.FirstOrDefault(f => f.Id == id && f.Version == latest.Version) is { } failed)
            return (OfferState.LoadFailed, failed.Reason, null);
        if (_runningId == id) return (_runningState, null, _runningState == OfferState.Downloading ? _percent : null);
        if (_queue.Any(q => q.Id == id)) return (OfferState.Waiting, null, null);
        if (state.Jobs.FirstOrDefault(j => j.Id == id) is { } job)
        {
            if (job.Problem is null) return (OfferState.Waiting, null, null);
            return (job.Failures >= MaxFailures ? OfferState.StoppedRetrying : OfferState.Failed, job.Problem, null);
        }

        return latest.MinimumHostVersion > _hostVersion ? (OfferState.NeedsNewerHost, null, null) : (OfferState.Available, null, null);
    }

    // 只往新的版本換。手動放的開發用資料夾不換，排定移除的重新啟動後就沒了
    private static bool CanUpdate(InstalledPlugin record, Version latest)
    {
        if (record.IsRemoving) return false;
        if (record.Pending is { Version: { } pending }) return latest > pending;
        return record.Current is { Version: { } current } copy && PluginsDirectory.IsInstalledFolder(copy.Folder) && latest > current;
    }

    private void SetRunning(OfferState state)
    {
        lock (_gate)
        {
            _runningState = state;
            _percent = null;
        }

        RaiseChanged();
    }

    private void ReportProgress(long received, long size)
    {
        var percent = size > 0 ? (int)(received * 100 / size) : 100;
        lock (_gate)
        {
            if (_percent == percent) return;
            _percent = percent;
            // 插件檔下載很快，每收到一段就通知的話畫面會一直重畫
            if (percent < 100 && _time.GetElapsedTime(_lastProgress) < ProgressEvery) return;
            _lastProgress = _time.GetTimestamp();
        }

        RaiseChanged();
    }

    /// <summary>刪掉沒有下載工作對應的檔案，例如工作做完後刪不掉的、移除插件時刪不掉的。</summary>
    private void DeleteUnusedDownloads()
    {
        var used = State.Jobs.SelectMany(j => new[] { j.File, j.File + ".part", j.File + ".part.etag" }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(DownloadsFolder)) return;
            foreach (var file in Directory.EnumerateFiles(DownloadsFolder))
            {
                if (!used.Contains(Path.GetFileName(file))) DeleteFile(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
    }

    private void DeleteDownloads(string file)
    {
        var path = Path.Combine(DownloadsFolder, file);
        DeleteFile(path);
        DeleteFile(path + ".part");
        DeleteFile(path + ".part.etag");
    }

    // 刪不掉的留到下次啟動 DeleteUnusedDownloads 再刪
    private void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
    }

    private sealed class Progress(PluginUpdates updates, long size) : IProgress<long>
    {
        public void Report(long value) => updates.ReportProgress(value, size);
    }
}
