namespace DeskNotifier.Core.Updates;

/// <summary>主程式下載工作在畫面上的狀態。</summary>
public enum HostJobStage
{
    /// <summary>沒有下載工作。</summary>
    None,

    /// <summary>記了下載工作，還沒開始。</summary>
    Waiting,

    /// <summary>下載中，進度在 <see cref="HostUpdateStatus.Received"/> 和 <see cref="HostUpdateStatus.Total"/>。</summary>
    Downloading,

    /// <summary>下載完了，等 Velopack 組回完整版、準備好。</summary>
    Preparing,

    /// <summary>上次失敗了，之後會自動再試。</summary>
    Failed,

    /// <summary>自動再試失敗 3 次，不再自動再試，只能按「再試一次」。</summary>
    StoppedRetrying,
}

/// <summary>「版本」區塊、主視窗上方的橫條和常駐圖示選單要顯示的狀態。</summary>
/// <param name="Current">目前的版本，三段。</param>
/// <param name="Ready">已經準備好、下次啟動換上去的版本，沒有的話是 null。</param>
/// <param name="Latest">驗過的主程式索引裡比目前新的版本，沒有的話是 null。</param>
/// <param name="Notes">有新版時那一版的說明，一行一件事。</param>
/// <param name="Job">下載工作的狀態。</param>
/// <param name="Received">下載中收到多少 bytes。</param>
/// <param name="Total">下載中的檔案多大。</param>
/// <param name="Problem">下載工作失敗的原因，畫面自己接「更新沒有完成：」這些字。</param>
/// <param name="Checking">正在抓主程式索引。</param>
/// <param name="FoundNothing">使用者按了「檢查更新」，成功而且沒有新版。</param>
/// <param name="CheckProblem">最近一次檢查失敗的原因，接在「檢查更新失敗：」後面。</param>
/// <param name="NewerFormat">主程式索引的格式比這一版新，這一版沒辦法自動更新。</param>
/// <param name="ApplyFailure">上次換版本或備份失敗的紀錄，沒有的話是 null。</param>
public sealed record HostUpdateStatus(
    Version Current,
    Version? Ready,
    Version? Latest,
    IReadOnlyList<string> Notes,
    HostJobStage Job,
    long Received,
    long Total,
    string? Problem,
    bool Checking,
    bool FoundNothing,
    string? CheckProblem,
    bool NewerFormat,
    HostApply? ApplyFailure);

public sealed partial class HostUpdates
{
    private const int MaxFailures = 3;

    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(100);

    private bool _working;
    private bool? _requested;
    private Task _work = Task.CompletedTask;
    private bool _running;
    private HostJobStage _runningStage;
    private long _received;
    private long _total;
    private long _lastProgress;
    private bool _resumedAfterStart;

    /// <summary>現在的狀態，每次讀都重新算。</summary>
    public HostUpdateStatus Status
    {
        get
        {
            var index = Index;
            var state = State;
            var pending = _installer.Pending;
            var latest = index is not null && index.Version > _current ? index.Version : null;
            var ready = pending is not null && pending > _current ? pending : null;
            var apply = state.Apply is { Problem: not null } failed ? failed : null;

            lock (_gate)
            {
                var (stage, problem) = StageOf(state);
                var showsProgress = stage is HostJobStage.Downloading or HostJobStage.Preparing;
                return new(
                    _current,
                    ready,
                    latest,
                    latest is not null ? index!.Notes : [],
                    stage,
                    showsProgress ? _received : 0,
                    showsProgress ? _total : 0,
                    problem,
                    _isChecking,
                    _foundNothing,
                    _checkProblem,
                    _newerFormat,
                    apply);
            }
        }
    }

    /// <summary>最近一次開始的下載工作，測試用來等背景的工作做完。</summary>
    internal Task LastWork
    {
        get
        {
            lock (_gate) return _work;
        }
    }

    /// <summary>
    /// 使用者按了「下載並更新」或「再試一次」。記下下載工作，在背景做。
    /// 沒有比目前新的版本、已經準備好同版或更新版、已經在做的，不做任何事。
    /// </summary>
    public void Download()
    {
        var index = Index;
        if (index is null || index.Version <= _current) return;
        if (_installer.Pending is { } pending && pending >= index.Version) return;
        lock (_gate)
        {
            if (_working) return;
        }

        Save(state => state.Job is { } job && job.Version == index.Version ? state : state with { Job = new HostJob(index.Version, 0, null) });
        Enqueue(byUser: true);
    }

    // 抓到新版時呼叫。已經有舊版本的工作就改成新版本，「自動下載新版」打開時才自己建工作
    private void StartJobIfNewer()
    {
        var index = Index;
        if (index is null || index.Version <= _current) return;
        if (_installer.Pending is { } pending && pending >= index.Version) return;

        var job = State.Job;
        if (job is not null && job.Version >= index.Version) return;
        if (job is null && !_autoDownload()) return;

        _log.Write(LogSource, $"記下載工作：{index.Version}");
        Save(state => state with { Job = new HostJob(index.Version, 0, null) });

        bool running;
        lock (_gate) running = _running;
        // 正在下載的檔案還開著，等那一次做完，成功時 DeleteAll 會一起清掉
        if (!running) Downloads.DeleteUnused(index);

        // 「自動下載新版」打開時自己建的工作，第一次嘗試也當成使用者按的
        Enqueue(byUser: true, afterCurrent: true);
    }

    // 自動接著做只在啟動後 2 分鐘和電腦醒來、網路恢復時，失敗 3 次的不再自動做
    private void ResumeJob()
    {
        if (State.Job is { Failures: < MaxFailures }) Enqueue(byUser: false);
    }

    private void ResumeJobAfterStart()
    {
        lock (_gate)
        {
            if (_resumedAfterStart) return;
            _resumedAfterStart = true;
        }

        ResumeJob();
    }

    /// <param name="byUser">使用者按的，一般失敗不算次數。</param>
    /// <param name="afterCurrent">正在做的話，做完再做一次。工作換成新版本時用。</param>
    private void Enqueue(bool byUser, bool afterCurrent = false)
    {
        lock (_gate)
        {
            if (_running && !afterCurrent) return;
            _requested = (_requested ?? false) || byUser;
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
            bool byUser;
            lock (_gate)
            {
                if (_requested is not { } next || _stopping.IsCancellationRequested)
                {
                    _requested = null;
                    _working = false;
                    return;
                }

                byUser = next;
                _requested = null;
                _running = true;
                _runningStage = HostJobStage.Downloading;
                _received = 0;
                _total = 0;
            }

            try
            {
                await RunJobAsync(byUser, _stopping.Token);
            }
            finally
            {
                lock (_gate) _running = false;
                RaiseChanged();
            }
        }
    }

    private async Task RunJobAsync(bool byUser, CancellationToken cancel)
    {
        // 照著本機存的工作做之前，先和驗過簽章的主程式索引對一次
        var job = CurrentJob();
        if (job is null) return;
        RaiseChanged();

        try
        {
            _log.Write(LogSource, $"準備 {job.Version}");
            await _installer.PrepareAsync(job.Version, cancel);
            Downloads.DeleteAll();
            Save(state => state.Job is { } saved && saved.Version <= job.Version ? state with { Job = null } : state);
            _log.Write(LogSource, $"{job.Version} 準備好了，下次啟動時換上去");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 程式關掉時工作留著，下次接著做
        }
        catch (Exception ex)
        {
            _log.Write(LogSource, ex);
            var counts = !byUser && !UpdateErrors.IsNetwork(ex);
            var reason = UpdateErrors.HostReason(ex);
            // 做的時候工作可能已經換成更新的版本，那一筆還沒開始做，不記這次的失敗
            Save(state => state.Job is { } saved && saved.Version == job.Version
                ? state with { Job = saved with { Failures = saved.Failures + (counts ? 1 : 0), Problem = reason } }
                : state);
        }
    }

    /// <summary>照主程式索引更新工作。沒有比目前新的版本，或已經準備好同版或更新版時拿掉工作，回傳 null。</summary>
    private HostJob? CurrentJob()
    {
        var job = State.Job;
        if (job is null) return null;

        var index = Index;
        if (index is null || index.Version <= _current)
        {
            _log.Write(LogSource, $"拿掉 {job.Version} 的下載工作：主程式索引沒有比目前新的版本");
            Drop();
            return null;
        }

        if (_installer.Pending is { } pending && pending >= index.Version)
        {
            _log.Write(LogSource, $"拿掉 {job.Version} 的下載工作：{pending} 已經準備好");
            Drop();
            return null;
        }

        if (job.Version == index.Version) return job;

        // 工作記的版本和主程式索引不一樣，就是要換成新的，下載到一半的是另一份檔案
        var current = new HostJob(index.Version, 0, null);
        Save(state => state with { Job = current });
        Downloads.DeleteUnused(index);
        return current;
    }

    private void Drop()
    {
        Save(state => state with { Job = null });
        Downloads.DeleteAll();
    }

    private (HostJobStage Stage, string? Problem) StageOf(HostUpdateState state)
    {
        if (_running) return (_runningStage, null);
        if (_working) return (HostJobStage.Waiting, null);
        if (state.Job is not { } job) return (HostJobStage.None, null);
        if (job.Problem is null) return (HostJobStage.Waiting, null);
        return (job.Failures >= MaxFailures ? HostJobStage.StoppedRetrying : HostJobStage.Failed, job.Problem);
    }

    private void ReportProgress(HostFileProgress value)
    {
        lock (_gate)
        {
            if (!_running) return;
            var stage = value.Received >= value.Size ? HostJobStage.Preparing : HostJobStage.Downloading;
            var stageChanged = stage != _runningStage;
            _runningStage = stage;
            _received = value.Received;
            _total = value.Size;

            // 幾十 MB 的檔案每收到一段就通知的話，畫面會一直重畫
            if (!stageChanged && _time.GetElapsedTime(_lastProgress) < ProgressEvery) return;
            _lastProgress = _time.GetTimestamp();
        }

        RaiseChanged();
    }

    private sealed class ProgressReporter(HostUpdates updates) : IProgress<HostFileProgress>
    {
        public void Report(HostFileProgress value)
        {
            ArgumentNullException.ThrowIfNull(value);
            updates.ReportProgress(value);
        }
    }
}
