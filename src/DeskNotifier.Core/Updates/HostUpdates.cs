using DeskKit.Core.Storage;
using DeskKit.Core.Updates;

namespace DeskNotifier.Core.Updates;

/// <summary>
/// 從 GitHub Releases 檢查主程式有沒有新版：抓主程式索引、驗章、存在本機，有新版就交給 <see cref="IHostInstaller"/> 準備好，下次啟動換上去。
/// </summary>
/// <remarks>
/// <para>什麼時候抓和 <see cref="PluginUpdates"/> 一樣：啟動後 2 分鐘才開始看，之後每小時看一次距離上次嘗試是不是超過一天；
/// 按「檢查更新」一定抓；電腦醒來或網路恢復時距離上次成功超過一天。時間和插件索引分開記，兩邊的失敗互不影響。</para>
/// <para>同一時間只抓一次、只做一筆下載工作。可以從多個執行緒呼叫，<see cref="Changed"/> 可能在背景執行緒觸發。</para>
/// </remarks>
public sealed partial class HostUpdates : IDisposable
{
    /// <summary>記看過最大的 serial、檢查時間、下載工作、換版本的紀錄，放在資料資料夾。</summary>
    public const string StateFileName = "host-update.json";

    private const string LogSource = "主程式更新";

    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    private static readonly TimeSpan IndexTimeout = TimeSpan.FromSeconds(30);

    private readonly string _indexPath;
    private readonly string _signaturePath;
    private readonly Uri _source;
    private readonly ReadOnlyMemory<byte>[] _keys;
    private readonly Version _current;
    private readonly Downloader _downloader;
    private readonly IHostInstaller _installer;
    private readonly Func<bool> _autoDownload;
    private readonly FileLog _log;
    private readonly TimeProvider _time;
    private readonly JsonStore<HostUpdateState> _store;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();

    private ITimer? _timer;
    private Task _checking = Task.CompletedTask;
    private bool _checkByUser;
    private HostIndex? _index;
    private bool _isChecking;
    private string? _checkProblem;
    private bool _foundNothing;
    private bool _newerFormat;

    /// <summary>讀 <see cref="StateFileName"/> 和存下來的主程式索引。壞掉的檔案改名留著，寫 log，用空的重新開始。</summary>
    /// <param name="dataFolder">資料資料夾，主程式索引、<see cref="StateFileName"/> 和 <c>host-downloads</c> 都在這裡。</param>
    /// <param name="source">抓主程式更新的 Releases，平常是 <see cref="HostReleases.Default"/>。</param>
    /// <param name="keys">信任的公鑰，平常是 <see cref="SigningKeys.Trusted"/>。</param>
    /// <param name="current">目前的主程式版本，只看前三段。</param>
    /// <param name="downloader">下載用，由建立的人負責 Dispose。</param>
    /// <param name="installer">把新版準備好的元件。</param>
    /// <param name="autoDownload">「自動下載新版」有沒有打開，每次抓到新版時問一次。</param>
    /// <param name="log">寫 log。</param>
    /// <param name="time">時間和 timer。</param>
    /// <exception cref="ArgumentNullException">有參數是 null。</exception>
    /// <exception cref="IOException">讀不了 <see cref="StateFileName"/>。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀 <see cref="StateFileName"/>。</exception>
    public HostUpdates(
        string dataFolder,
        Uri source,
        IEnumerable<ReadOnlyMemory<byte>> keys,
        Version current,
        Downloader downloader,
        IHostInstaller installer,
        Func<bool> autoDownload,
        FileLog log,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(dataFolder);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(autoDownload);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(time);

        _indexPath = Path.Combine(dataFolder, HostReleases.IndexFileName);
        _signaturePath = Path.Combine(dataFolder, HostReleases.SignatureFileName);
        _source = source;
        _keys = [.. keys];
        _current = new Version(current.Major, current.Minor, Math.Max(current.Build, 0));
        _downloader = downloader;
        _installer = installer;
        _autoDownload = autoDownload;
        _log = log;
        _time = time;
        Downloads = new HostDownloads(dataFolder, source, downloader, log);
        DownloadProgress = new ProgressReporter(this);

        _store = new JsonStore<HostUpdateState>(Path.Combine(dataFolder, StateFileName), HostUpdateState.Empty);
        if (_store.WasBroken) _log.Write(LogSource, $"{StateFileName} 壞掉了，改名留著，重新開始");

        _index = ReadSaved();

        // host-update.json 壞掉或被刪掉時，靠存下來的主程式索引保住防退版
        if (_index is not null && _index.Serial > State.HighestSerial) Save(state => state with { HighestSerial = _index.Serial });

        var running = _current.ToString();
        IsFirstStartOfNewVersion = State.LastRunVersion != running;
        if (IsFirstStartOfNewVersion) Save(state => state with { LastRunVersion = running });
    }

    /// <summary>檢查中、檢查結果、下載工作或進度改變時觸發，可能在背景執行緒。</summary>
    public event Action? Changed;

    /// <summary>最後一次驗過簽章的主程式索引。從來沒抓到過，或存下來的驗不過時是 null。</summary>
    public HostIndex? Index
    {
        get
        {
            lock (_gate) return _index;
        }
    }

    /// <summary>主程式的更新檔下載到哪裡。</summary>
    public HostDownloads Downloads { get; }

    /// <summary>交給 <see cref="HostDownloads.FetchAsync"/> 的進度，畫面的進度條從這裡來。</summary>
    public IProgress<HostFileProgress> DownloadProgress { get; }

    /// <summary>這一版第一次啟動，包含第一次安裝。建立的時候就記下目前的版本，所以只有這一次是 true。</summary>
    public bool IsFirstStartOfNewVersion { get; }

    /// <summary>存在 <see cref="StateFileName"/> 的內容。</summary>
    internal HostUpdateState State => _store.Current;

    /// <summary>最近一次開始的檢查，測試用來等背景的檢查做完。</summary>
    internal Task LastCheck
    {
        get
        {
            lock (_gate) return _checking;
        }
    }

    /// <summary>刪掉沒有下載工作對應的下載檔，開始計時。2 分鐘後接著做上次沒做完的下載工作。只呼叫一次。</summary>
    public void Start()
    {
        CountLaterTimesAsNow();
        Downloads.DeleteUnused(State.Job is null ? null : Index);

        var timer = _time.CreateTimer(_ => Look(), null, FirstLook, LookEvery);
        lock (_gate) _timer = timer;
    }

    /// <summary>抓主程式索引。已經在抓的話不會再抓一次，等那一次的結果。</summary>
    /// <param name="byUser">使用者按了「檢查更新」。成功而且沒有新版的話，<see cref="HostUpdateStatus.FoundNothing"/> 會是 true。</param>
    /// <returns>這次檢查做完時完成。失敗不丟例外，原因在 <see cref="HostUpdateStatus.CheckProblem"/>。</returns>
    public Task CheckAsync(bool byUser)
    {
        Task checking;
        lock (_gate)
        {
            if (!_checking.IsCompleted)
            {
                _checkByUser |= byUser;
                return _checking;
            }

            _checkByUser = byUser;
            _isChecking = true;
            var attempt = _time.GetUtcNow();
            checking = _checking = Task.Run(() => CheckOnceAsync(attempt));
        }

        RaiseChanged();
        return checking;
    }

    /// <summary>電腦醒來或網路恢復時呼叫。接著做還沒做完的下載工作，距離上次成功超過一天就在背景抓主程式索引。</summary>
    public void CameBack()
    {
        CountLaterTimesAsNow();
        ResumeJob();
        if (Since(State.LastCheckSuccess) >= CheckEvery) _ = CheckAsync(byUser: false);
    }

    /// <summary>拿掉「已經是最新版」，換到別的畫面時呼叫。</summary>
    public void ClearFoundNothing()
    {
        lock (_gate)
        {
            if (!_foundNothing) return;
            _foundNothing = false;
        }

        RaiseChanged();
    }

    /// <summary>停止計時，取消正在進行的下載。下載工作留著，下次啟動接著做。</summary>
    public void Dispose()
    {
        ITimer? timer;
        lock (_gate)
        {
            timer = _timer;
            _timer = null;
        }

        timer?.Dispose();
        _stopping.Cancel();
    }

    /// <summary>和 <see cref="Dispose"/> 一樣停止計時、取消檢查和下載，再等背景的檢查和下載收尾，關好之後才不會還在寫檔。</summary>
    /// <returns>背景的檢查和下載都做完時完成。</returns>
    public async Task StopAsync()
    {
        Dispose();
        Task checking;
        Task work;
        lock (_gate)
        {
            checking = _checking;
            work = _work;
        }

        await Task.WhenAll(checking, work).ConfigureAwait(false);
    }

    private void Look()
    {
        CountLaterTimesAsNow();
        ResumeJobAfterStart();
        if (Since(State.LastCheckAttempt) >= CheckEvery) _ = CheckAsync(byUser: false);
    }

    private async Task CheckOnceAsync(DateTimeOffset attempt)
    {
        Save(state => state with { LastCheckAttempt = attempt });

        string? problem = null;
        var newerFormat = false;
        try
        {
            var json = await GetAsync(HostReleases.IndexAddress(_source), HostIndex.MaxBytes);
            var signature = await GetAsync(HostReleases.SignatureAddress(_source, HostReleases.TagOf(json)), HostIndex.MaxSignatureBytes);
            Accept(HostIndex.Read(json, signature, _source, _keys), json, signature);
            Save(state => state with { LastCheckSuccess = _time.GetUtcNow() });
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            lock (_gate) _isChecking = false;
            return;
        }
        catch (HostIndexException ex) when (ex.Problem == IndexProblem.NewerFormat)
        {
            // 簽章對，只是這一版看不懂。這一版沒辦法自動更新，只能請使用者自己下載
            _log.Write(LogSource, ex.Message);
            newerFormat = true;
            Save(state => state with { LastCheckSuccess = _time.GetUtcNow() });
        }
        catch (Exception ex)
        {
            _log.Write(LogSource, ex);
            problem = UpdateErrors.HostReason(ex);
        }

        var hasNewer = Index is { } index && index.Version > _current;
        lock (_gate)
        {
            _isChecking = false;
            _checkProblem = problem;
            if (problem is null) _newerFormat = newerFormat;
            _foundNothing = problem is null && !newerFormat && _checkByUser && !hasNewer;
        }

        if (problem is null && !newerFormat) StartJobIfNewer();
        RaiseChanged();
    }

    private async Task<byte[]> GetAsync(Uri address, int maxBytes)
    {
        try
        {
            return await _downloader.GetBytesAsync(address, maxBytes, IndexTimeout, _stopping.Token);
        }
        catch (DownloadException ex) when (ex.Failure == DownloadFailure.TooLarge)
        {
            // 主程式索引和簽章都很小，太大就不是維護者發的
            throw new HostIndexException(IndexProblem.BadSignature, $"下載的資料超過 {maxBytes} bytes");
        }
    }

    private void Accept(HostIndex index, byte[] json, byte[] signature)
    {
        var highest = State.HighestSerial;
        if (index.Serial < highest)
        {
            _log.Write(LogSource, $"抓到的主程式索引 serial 是 {index.Serial}，比看過的 {highest} 小，繼續用存下來的那一份");
            return;
        }

        var saved = ReadSavedBytes(_indexPath);
        var same = saved is not null && saved.AsSpan().SequenceEqual(json);
        if (index.Serial == highest && saved is not null && !same)
        {
            _log.Write(LogSource, $"抓到的主程式索引 serial 是 {index.Serial}，和存下來的一樣但內容不一樣，繼續用存下來的那一份");
            return;
        }

        if (!same)
        {
            AtomicFile.Write(_indexPath, json);
            AtomicFile.Write(_signaturePath, signature);
        }

        Save(state => state with { HighestSerial = Math.Max(state.HighestSerial, index.Serial) });
        lock (_gate) _index = index;
    }

    private HostIndex? ReadSaved()
    {
        try
        {
            var json = ReadSavedBytes(_indexPath);
            if (json is null) return null;

            var signature = ReadSavedBytes(_signaturePath);
            if (signature is null)
            {
                _log.Write(LogSource, "存下來的主程式索引沒有簽章，當成沒有");
                return null;
            }

            return HostIndex.Read(json, signature, _source, _keys);
        }
        catch (HostIndexException ex)
        {
            _log.Write(LogSource, $"存下來的主程式索引不能用，當成沒有：{ex.Message}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return null;
        }
    }

    // 存下來的檔案可能被換成很大的檔案，最多讀到比上限多一個 byte，交給 HostIndex.Read 判斷太大
    private static byte[]? ReadSavedBytes(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[HostIndex.MaxBytes + 1];
            var count = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return buffer[..count];
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private void CountLaterTimesAsNow()
    {
        var now = _time.GetUtcNow();
        var state = State;
        if (!(state.LastCheckAttempt > now || state.LastCheckSuccess > now)) return;

        // 電腦時間往回調了。不改的話，要等時間追上存的那個時間才會再檢查
        Save(current => current with
        {
            LastCheckAttempt = current.LastCheckAttempt > now ? now : current.LastCheckAttempt,
            LastCheckSuccess = current.LastCheckSuccess > now ? now : current.LastCheckSuccess,
        });
    }

    private TimeSpan Since(DateTimeOffset? time) => time is { } at ? _time.GetUtcNow() - at : TimeSpan.MaxValue;

    // 檢查時間和最大 serial 存不進去不影響這次檢查，下次還是會再檢查
    private void Save(Func<HostUpdateState, HostUpdateState> change)
    {
        try
        {
            _store.Update(change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
        }
    }

    private void RaiseChanged() => Changed?.Invoke();
}
