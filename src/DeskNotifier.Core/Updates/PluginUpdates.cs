using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskKit.Core.Storage;
using DeskKit.Core.Updates;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>
/// 從 GitHub Releases 檢查插件有沒有新版：抓插件索引、驗章、存在本機，決定什麼時候抓。
/// </summary>
/// <remarks>
/// <para>什麼時候抓：啟動後 2 分鐘才開始看，之後每小時看一次距離上次嘗試是不是超過一天；打開「插件」畫面時距離上次嘗試超過 10 分鐘；
/// 按「檢查更新」一定抓；電腦醒來或網路恢復時距離上次成功超過一天。</para>
/// <para>同一時間只抓一次。可以從多個執行緒呼叫，<see cref="Changed"/> 可能在背景執行緒觸發。</para>
/// </remarks>
public sealed partial class PluginUpdates : IDisposable
{
    /// <summary>記看過最大的 serial、檢查時間、下載工作的檔案名稱，放在資料資料夾。</summary>
    public const string StateFileName = "plugin-updates.json";

    private const string LogSource = "插件更新";

    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    private static readonly TimeSpan PageCheckEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IndexTimeout = TimeSpan.FromSeconds(30);

    private readonly string _indexPath;
    private readonly string _signaturePath;
    private readonly Uri _source;
    private readonly ReadOnlyMemory<byte>[] _keys;
    private readonly Version _hostVersion;
    private readonly Downloader _downloader;
    private readonly PluginInstaller _installer;
    private readonly PluginChangeLock _changeLock;
    private readonly FileLog _log;
    private readonly TimeProvider _time;
    private readonly JsonStore<PluginUpdateState> _store;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();

    private ITimer? _timer;
    private Task _checking = Task.CompletedTask;
    private bool _checkByUser;
    private PluginIndex? _index;
    private bool _isChecking;
    private string? _checkProblem;
    private bool _foundNothing;

    /// <summary>讀 <see cref="StateFileName"/>。壞掉的檔案改名留著，寫 log，用空的重新開始。</summary>
    /// <param name="dataFolder">資料資料夾，插件索引和 <see cref="StateFileName"/> 存在這裡。</param>
    /// <param name="source">抓插件的 Releases，平常是 <see cref="PluginReleases.Default"/>。</param>
    /// <param name="keys">信任的公鑰，平常是 <see cref="SigningKeys.Trusted"/>。</param>
    /// <param name="hostVersion">主程式的版本，比插件索引寫的 <c>minimumHostVersion</c> 舊就不下載。</param>
    /// <param name="downloader">下載用，由建立的人負責 Dispose。</param>
    /// <param name="installer">把下載的插件檔排進安裝。</param>
    /// <param name="changeLock">同一時間只有一件事在改已安裝的插件。</param>
    /// <param name="log">寫 log。</param>
    /// <param name="time">時間和 timer。</param>
    /// <exception cref="ArgumentNullException">有參數是 null。</exception>
    /// <exception cref="IOException">讀不了 <see cref="StateFileName"/>。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀 <see cref="StateFileName"/>。</exception>
    public PluginUpdates(
        string dataFolder,
        Uri source,
        IEnumerable<ReadOnlyMemory<byte>> keys,
        Version hostVersion,
        Downloader downloader,
        PluginInstaller installer,
        PluginChangeLock changeLock,
        FileLog log,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(dataFolder);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(hostVersion);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(changeLock);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(time);

        _indexPath = Path.Combine(dataFolder, PluginReleases.IndexFileName);
        _signaturePath = Path.Combine(dataFolder, PluginReleases.SignatureFileName);
        _source = source;
        _keys = [.. keys];
        _hostVersion = hostVersion;
        _downloader = downloader;
        _installer = installer;
        _changeLock = changeLock;
        _log = log;
        _time = time;

        _store = new JsonStore<PluginUpdateState>(Path.Combine(dataFolder, StateFileName), PluginUpdateState.Empty);
        if (_store.WasBroken) _log.Write(LogSource, $"{StateFileName} 壞掉了，改名留著，重新開始");

        // 啟動時 RecordLoadResults 在 Start 之前呼叫，要先知道插件索引裡有哪些插件
        _index = ReadSaved();

        // plugin-updates.json 壞掉或被刪掉時，靠存下來的插件索引保住防退版
        if (_index is not null && _index.Serial > State.HighestSerial) Save(state => state with { HighestSerial = _index.Serial });
    }

    /// <summary>檢查中、檢查結果或下載工作改變時觸發，可能在背景執行緒。</summary>
    public event Action? Changed;

    /// <summary>最後一次驗過簽章的插件索引。從來沒抓到過，或存下來的驗不過時是 null。檢查失敗時還是上一次的。</summary>
    public PluginIndex? Index
    {
        get
        {
            lock (_gate) return _index;
        }
    }

    /// <summary>正在抓插件索引。</summary>
    public bool IsChecking
    {
        get
        {
            lock (_gate) return _isChecking;
        }
    }

    /// <summary>最近一次檢查失敗的原因，接在「檢查更新失敗：」後面。最近一次成功是 null。</summary>
    public string? CheckProblem
    {
        get
        {
            lock (_gate) return _checkProblem;
        }
    }

    /// <summary>使用者按了「檢查更新」，檢查成功，而且沒有可以更新的插件。換到別的畫面時用 <see cref="ClearFoundNothing"/> 清掉。</summary>
    public bool FoundNothing
    {
        get
        {
            lock (_gate) return _foundNothing;
        }
    }

    /// <summary>存在 <see cref="StateFileName"/> 的內容。</summary>
    internal PluginUpdateState State => _store.Current;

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
        DeleteUnusedDownloads();

        var timer = _time.CreateTimer(_ => Look(), null, FirstLook, LookEvery);
        lock (_gate) _timer = timer;
    }

    /// <summary>抓插件索引。已經在抓的話不會再抓一次，等那一次的結果。</summary>
    /// <param name="byUser">使用者按了「檢查更新」。成功的話 <see cref="FoundNothing"/> 會是 true。</param>
    /// <returns>這次檢查做完時完成。失敗不丟例外，原因在 <see cref="CheckProblem"/>。</returns>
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

    /// <summary>打開「插件」畫面時呼叫。距離上次嘗試超過 10 分鐘就在背景抓，不擋畫面。</summary>
    public void PageOpened()
    {
        CountLaterTimesAsNow();
        if (Since(State.LastCheckAttempt) >= PageCheckEvery) _ = CheckAsync(byUser: false);
    }

    /// <summary>電腦醒來或網路恢復時呼叫。接著做還沒做完的下載工作，距離上次成功超過一天就在背景抓插件索引。</summary>
    public void CameBack()
    {
        CountLaterTimesAsNow();
        ResumeJobs();
        if (Since(State.LastCheckSuccess) >= CheckEvery) _ = CheckAsync(byUser: false);
    }

    /// <summary>拿掉「都是最新版」，換到別的畫面時呼叫。</summary>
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

    /// <summary>
    /// 和 <see cref="Dispose"/> 一樣停止計時、取消檢查和下載，再等背景的檢查和下載收尾。
    /// 取消之前已經下載完的，還會寫完插件索引或排好新版，所以要等，不然關好之後還在寫檔。
    /// </summary>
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
        ResumeJobsAfterStart();
        if (Since(State.LastCheckAttempt) >= CheckEvery) _ = CheckAsync(byUser: false);
    }

    private async Task CheckOnceAsync(DateTimeOffset attempt)
    {
        Save(state => state with { LastCheckAttempt = attempt });

        string? problem = null;
        var updates = 0;
        try
        {
            var json = await GetAsync(PluginReleases.IndexAddress(_source), PluginIndex.MaxBytes);
            var signature = await GetAsync(PluginReleases.SignatureAddress(_source, TagOf(json)), PluginIndex.MaxSignatureBytes);
            Accept(PluginIndex.Read(json, signature, _source, _keys), json, signature);
            Save(state => state with { LastCheckSuccess = _time.GetUtcNow() });
            updates = UpdateCount;
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _log.Write(LogSource, ex);
            problem = UpdateErrors.Reason(ex);
        }
        finally
        {
            lock (_gate) _isChecking = false;
        }

        lock (_gate)
        {
            _checkProblem = problem;
            _foundNothing = problem is null && _checkByUser && updates == 0;
        }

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
            // 插件索引和簽章都很小，太大就不是維護者發的
            throw new PluginIndexException(IndexProblem.BadSignature, $"下載的資料超過 {maxBytes} bytes");
        }
    }

    // 驗章之前就要知道 tag 才抓得到簽章，所以先看一眼。格式不對的不拿來組網址
    internal static string TagOf(byte[] json)
    {
        ReadOnlySpan<byte> content = json;
        if (content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];

        string? tag = null;
        try
        {
            using var document = JsonDocument.Parse(content.ToArray());
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("tag", out var value) && value.ValueKind == JsonValueKind.String)
            {
                tag = value.GetString();
            }
        }
        // 只剩一半的 surrogate 變不成 string
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new PluginIndexException(IndexProblem.BadSignature, "插件索引不是 JSON");
        }

        return tag is not null && TagPattern().IsMatch(tag) ? tag : throw new PluginIndexException(IndexProblem.BadSignature, "tag 的格式不對");
    }

    private void Accept(PluginIndex index, byte[] json, byte[] signature)
    {
        var highest = State.HighestSerial;
        if (index.Serial < highest)
        {
            _log.Write(LogSource, $"抓到的插件索引 serial 是 {index.Serial}，比看過的 {highest} 小，繼續用存下來的那一份");
            return;
        }

        var saved = ReadSavedBytes(_indexPath);
        var same = saved is not null && saved.AsSpan().SequenceEqual(json);
        if (index.Serial == highest && saved is not null && !same)
        {
            _log.Write(LogSource, $"抓到的插件索引 serial 是 {index.Serial}，和存下來的一樣但內容不一樣，繼續用存下來的那一份");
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

    private PluginIndex? ReadSaved()
    {
        try
        {
            var json = ReadSavedBytes(_indexPath);
            if (json is null) return null;

            var signature = ReadSavedBytes(_signaturePath);
            if (signature is null)
            {
                _log.Write(LogSource, "存下來的插件索引沒有簽章，當成沒有");
                return null;
            }

            return PluginIndex.Read(json, signature, _source, _keys);
        }
        catch (PluginIndexException ex)
        {
            _log.Write(LogSource, $"存下來的插件索引不能用，當成沒有：{ex.Message}");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return null;
        }
    }

    // 存下來的檔案可能被換成很大的檔案，最多讀到比上限多一個 byte，交給 PluginIndex.Read 判斷太大
    private static byte[]? ReadSavedBytes(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[PluginIndex.MaxBytes + 1];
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
    private void Save(Func<PluginUpdateState, PluginUpdateState> change)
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

    // 用 \z 不用 $：$ 會接受結尾多一個換行
    [GeneratedRegex(@"^release-[1-9][0-9]{0,17}\z")]
    private static partial Regex TagPattern();
}
