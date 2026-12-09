using System.ComponentModel;
using System.Runtime.ExceptionServices;
using DeskKit.Core.Plugins;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Core.Work;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>沒有載入的插件。</summary>
/// <param name="Name">插件的名稱，整理過，可以直接顯示。從插件檔裝的是說明檔的名稱，手動放的資料夾是資料夾名稱。</param>
/// <param name="Problem">給使用者看的原因，整理過，可以直接顯示。</param>
/// <param name="Folder"><c>plugins</c> 裡之後還記在 <c>plugins.json</c> 的那一份的資料夾名稱，移除時靠它找到要刪的資料夾。排隊的新版和舊版都載入失敗時，是舊版那一份，因為排隊的新版會被拿掉。null 代表不是插件，例如讀不了放插件的資料夾。</param>
/// <param name="Id">插件的識別碼，可能是 null：資料夾裡的說明檔讀不了，或手動放的資料夾還沒載入過。</param>
public sealed record BrokenPlugin(string Name, string Problem, string? Folder = null, string? Id = null);

/// <summary>
/// 從資料夾載入插件，保管每組連線的設定和密碼，並負責啟用、停用、測試連線和重新啟動。
/// </summary>
/// <remarks>
/// <para>
/// 密碼存在 <see cref="ISecretStore"/>，名稱由 <see cref="SecretNames"/> 決定，換了伺服器或帳號就找不到舊的。
/// 設定檔、log、例外訊息和回傳的問題裡都沒有密碼。
/// </para>
/// <para>
/// 這一階段一個插件只有一組連線，連線的識別碼等於插件的識別碼。設定檔裡沒有載入的插件的連線不會動到，除非用 <see cref="ForgetPluginAsync"/> 忘掉那個插件。
/// </para>
/// <para>
/// <see cref="ForgetPluginAsync"/> 忘掉的插件，重新啟動前還在 <see cref="Plugins"/> 裡，狀態是 <see cref="PluginCondition.Removing"/>，
/// <see cref="StartEnabled"/>、<see cref="ReloadAsync"/> 都不會再啟動它。
/// </para>
/// <para>所有成員都可以從多個執行緒呼叫。改設定和啟停的呼叫一個接一個做。</para>
/// </remarks>
public sealed class PluginManager : IAsyncDisposable
{
    private const string LogSource = "插件管理";
    private const string NoPassword = "還沒輸入密碼";
    private const string RemovingMessage = "重新啟動後就會移除";

    /// <summary>現在的主程式版本。插件的 <c>MinimumHostVersion</c> 和插件檔的說明檔都和它比較。</summary>
    public static Version HostVersion { get; } = typeof(PluginManager).Assembly.GetName().Version ?? new Version(0, 0);

    private readonly JsonStore<AppSettings> _settings;
    private readonly ISecretStore _secrets;
    private readonly NotificationCenter _center;
    private readonly FileLog _log;
    private readonly string _folder;
    private readonly TimeProvider _time;
    private readonly StatusAlerts _alerts;
    private readonly IPluginProcessLauncher _launcher;

    // 改設定、啟動和停止要一個接一個，不然停到一半的插件可能又被別人啟動
    private readonly SemaphoreSlim _busy = new(1, 1);

    // 最近一次「載入清單」的結果，存檔時從這裡找選項的名稱
    private readonly object _choicesGate = new();
    private readonly Dictionary<(string ConnectionId, string FieldKey), IReadOnlyList<FieldChoice>> _loadedChoices = [];

    private volatile IReadOnlyList<PluginEntry> _plugins = [];
    private volatile IReadOnlyList<BrokenPlugin> _broken = [];

    // 排定移除的連線。插件重新啟動前還載入著，不能再啟動。只在 _busy 裡面換成新的一份，測試連線不拿 _busy 也會讀
    private volatile IReadOnlySet<string> _removing = new HashSet<string>(StringComparer.Ordinal);

    private bool _isLoaded;
    private volatile bool _isDisposed;

    /// <summary>準備好管理插件，還沒有載入任何插件，要呼叫 <see cref="LoadAll"/>。</summary>
    /// <param name="settings">程式的設定，連線的設定存在裡面。</param>
    /// <param name="secrets">存密碼的地方。</param>
    /// <param name="center">插件送來的通知交給這裡。</param>
    /// <param name="log">記錄插件的錯誤。</param>
    /// <param name="dataFolder">程式的資料夾，checkpoint 放在裡面。</param>
    /// <param name="time">重試、停止和測試連線的時限都用這個時間。</param>
    /// <param name="launcher">開插件執行程式。每個插件在自己的插件執行程式裡載入和執行。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 是空字串。</exception>
    public PluginManager(
        JsonStore<AppSettings> settings, ISecretStore secrets, NotificationCenter center, FileLog log, string dataFolder, TimeProvider time,
        IPluginProcessLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(launcher);

        _settings = settings;
        _secrets = secrets;
        _center = center;
        _log = log;
        _folder = dataFolder;
        _time = time;
        _launcher = launcher;
        _alerts = new StatusAlerts(center, () => settings.Current.AlertWhenDisconnected, time);
    }

    /// <summary>
    /// <see cref="Plugins"/>、<see cref="Broken"/>、或某個插件的設定或狀態變了。可能在背景執行緒上觸發，要更新畫面的話自己切換到畫面執行緒，而且不要同步等。
    /// handler 丟的例外記到 log。
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// 載入好的插件，依 <see cref="PluginEntry.DisplayName"/> 照目前的語系排序，名稱一樣的依識別碼排。
    /// 顯示名稱改了，順序跟著變的話，換成新的一份清單。
    /// </summary>
    public IReadOnlyList<PluginEntry> Plugins => _plugins;

    /// <summary>沒有載入的插件和原因，依名稱排序。</summary>
    public IReadOnlyList<BrokenPlugin> Broken => _broken;

    /// <summary>
    /// 照順序載入插件。每個插件先載入 <see cref="PluginCandidate.First"/>，失敗的話有 <see cref="PluginCandidate.Fallback"/> 就改載入它，
    /// 這時候 <see cref="PluginEntry.InstallProblem"/> 寫出新版為什麼沒有裝上去。
    /// 載入失敗包含 DeskKit 載入不了、插件不能用（例如識別碼格式不對、和別的插件重複、需要更新主程式），以及資料夾裡的說明檔讀不了或識別碼和插件不同。
    /// 兩份都載入不了的放進 <see cref="Broken"/>，名稱用 <see cref="PluginCandidate.Name"/>，原因先寫新版為什麼沒有裝上去，再寫舊版的原因。
    /// <see cref="BrokenPlugin.Folder"/> 是 <see cref="PluginCandidate.First"/> 的資料夾名稱，<see cref="BrokenPlugin.Id"/> 是 <see cref="PluginCandidate.Id"/>。
    /// 從插件檔裝的資料夾，原因裡不寫資料夾名稱。也不寫 .NET 的英文訊息，只寫進 log，插件自己丟的訊息照樣寫。主檔名稱 DeskKit 不收的（例如 macOS 上有「:」）也算載入失敗。
    /// 還不會啟動，要呼叫 <see cref="StartEnabled"/>。
    /// </summary>
    /// <remarks>每個插件在自己的插件執行程式裡載入，全部一起開，再依序等它們送出介紹。舊版要用到時才開。</remarks>
    /// <param name="candidates">要載入的插件，<see cref="PluginInstaller.Prepare"/> 的結果。識別碼重複的留前面的。</param>
    /// <param name="notInstalled">
    /// 也要放進 <see cref="Broken"/> 的插件，例如 <see cref="PluginInstaller.PrepareProblems"/>。名稱和原因要整理過。
    /// </param>
    /// <returns>每個插件一筆，順序和 <paramref name="candidates"/> 一樣，交給 <see cref="PluginInstaller.Commit"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="candidates"/> 是 null。</exception>
    /// <exception cref="InvalidOperationException">已經呼叫過一次。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public IReadOnlyList<CandidateResult> LoadAll(IReadOnlyList<PluginCandidate> candidates, IReadOnlyList<BrokenPlugin>? notInstalled = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        _busy.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isLoaded) throw new InvalidOperationException("LoadAll 只能呼叫一次，載入過的插件不能卸載。");
            _isLoaded = true;

            var usable = new List<InspectedPlugin>();
            var installProblems = new List<string?>();
            var broken = new List<BrokenPlugin>();
            var results = new List<CandidateResult>();
            // 每個插件在自己的插件執行程式裡載入，要等它送出介紹。先全部開起來再一個一個等，總共等的時間才不會一個加一個
            var launches = candidates.Select(c => Start(c, c.First)).ToList();
            foreach (var (candidate, launch) in candidates.Zip(launches))
            {
                var name = PluginInspection.ShownFolder(candidate.Name);
                var firstName = Path.GetFileName(Path.TrimEndingDirectorySeparator(candidate.First.Path));
                var first = Load(launch, usable);
                if (first.Plugin is { } loaded)
                {
                    usable.Add(loaded);
                    installProblems.Add(null);
                    results.Add(new(candidate, true, null, loaded.Info));
                    continue;
                }

                var version = candidate.FirstVersion;
                var hasOld = candidate.Fallback is not null;
                var problem = version is null ? null : NotInstalled(name, version, first.Reason, hasOld, candidate.FallbackVersion);
                if (candidate.Fallback is { } fallbackFolder)
                {
                    var fallback = Load(Start(candidate, fallbackFolder), usable);
                    if (fallback.Plugin is { } old)
                    {
                        usable.Add(old);
                        installProblems.Add(problem);
                        results.Add(new(candidate, false, problem, old.Info, first.Reason));
                        continue;
                    }

                    // 舊版也沒有載入，不能說「現在用的是…」。先講新版被丟掉了，使用者才知道要再裝一次。裝過舊版，所以是「要更新」
                    var oldProblem = Shown(fallback.Problem, fallbackFolder);
                    // Commit 會拿掉排隊的新版，之後 plugins.json 還記著的是舊版，所以 Folder 要帶舊版的名稱，移除才找得到紀錄
                    var oldName = Path.GetFileName(Path.TrimEndingDirectorySeparator(fallbackFolder.Path));
                    broken.Add(new(name, version is null ? oldProblem : $"{NotInstalled(name, version, first.Reason, true, null).TrimEnd('。')}。{oldProblem}", oldName, candidate.Id));
                }
                else
                {
                    broken.Add(new(name, problem ?? Shown(first.Problem, candidate.First), firstName, candidate.Id));
                }

                results.Add(new(candidate, false, problem, Reason: first.Reason));
            }

            _plugins = Sorted(usable.Select((p, i) => new PluginEntry(p.Info.Id, p, StoredConnection(p.Info.Id, p.Info.Id), _secrets, _log, installProblems[i])));
            _broken = WithNotInstalled(broken, notInstalled);
            return results;
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>插件的沙箱用的名稱：插件的識別碼。手動放的資料夾還不知道識別碼，用資料夾名稱。</summary>
    /// <param name="candidate">要載入的插件。</param>
    public static string SandboxKey(PluginCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return candidate.Id ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(candidate.First.Path));
    }

    /// <summary>
    /// 啟動所有啟用的連線，程式啟動時在 <see cref="LoadAll"/> 之後呼叫一次。正在執行的不動。
    /// 先替所有會啟動的連線告訴通知中心要補漏，再開始連線，補漏的通知才會合併成一則。
    /// 還沒輸入密碼的不會執行，狀態是需要重新登入。
    /// </summary>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public void StartEnabled()
    {
        _busy.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            StartAll(_plugins.Where(e => e.Connection?.IsEnabled == true && e.Runner is null));
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 啟用或停用一組連線，存進設定檔。停用會保留設定和密碼。
    /// 啟用時，沒有在執行或執行失敗停下來的（需要重新登入、出錯已停止）會重新啟動；正在執行的不動。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="isEnabled">要不要啟用。</param>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="IOException">設定檔存不進去，什麼都沒有變。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限寫設定檔，什麼都沒有變。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task SetEnabledAsync(string connectionId, bool isEnabled)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var entry = Find(connectionId);
            var updated = (entry.Connection ?? NewConnection(entry)) with { IsEnabled = isEnabled };
            _settings.Update(s => s with { Connections = Replace(s.Connections, updated) });
            entry.Apply(updated);

            if (!isEnabled)
            {
                await StopAsync(entry).ConfigureAwait(false);
            }
            else if (entry.State.Condition is PluginCondition.Disabled or PluginCondition.SignInNeeded or PluginCondition.Stopped)
            {
                await StopAsync(entry).ConfigureAwait(false);
                StartAll([entry]);
            }
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 檢查並存好一組連線的設定。先存密碼，再存設定，最後刪掉舊伺服器或舊帳號的密碼。
    /// 正在執行的會用新的設定重新開始。換了伺服器或帳號的話，從現在開始算：忘掉 checkpoint 和收過的通知。
    /// 欄位都沒改、也沒輸入密碼，只改了 <paramref name="displayName"/> 的話，只存名稱：不檢查欄位，也不重新開始。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="values">畫面上的值，不含密碼。沒有給的欄位用預設值，插件沒有的欄位不存。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的沿用存過的，看不到的欄位不存。</param>
    /// <param name="displayName">
    /// 使用者取的名稱，整理過再存，最長 50 字。null 代表不改。空字串、只有空白、整理完是空的，或跟插件自己的名稱一樣，都代表恢復成插件自己的名稱。
    /// </param>
    /// <returns>
    /// 空的清單代表存好了。有問題的話照欄位列出，什麼都沒有變。
    /// 存檔失敗也回傳問題，<see cref="FieldProblem.FieldKey"/> 是空字串，這時候設定還是舊的。
    /// </returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<IReadOnlyList<FieldProblem>> SaveAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(secrets);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return await SaveLockedAsync(Find(connectionId), values, secrets, displayName).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>用畫面上還沒存的值測試連線，什麼都不存。最多等 30 秒，插件不理會取消也一樣。</summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="values">畫面上的值，不含密碼。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的用存過的，換了伺服器或帳號就沒有。</param>
    /// <param name="ct">使用者離開畫面時取消。</param>
    /// <returns>成功是 null，失敗是給使用者看的原因。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="InvalidOperationException">插件已經排定移除。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<string?> TestAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        var (entry, fieldValues, problem) = PrepareCall(connectionId, values, secrets, skip: _ => false);
        if (problem is not null) return problem;

        var (_, failure) = await PluginCall.RunAsync<bool>(
            async cancelled =>
            {
                await entry.Plugin.TestConnectionAsync(fieldValues!, cancelled).ConfigureAwait(false);
                return true;
            },
            _time, _log, $"插件 {entry.ConnectionId}", ct).ConfigureAwait(false);
        return failure;
    }

    /// <summary>
    /// 用畫面上還沒存的值，向插件要 <see cref="SettingField.LoadsChoices"/> 欄位的選項，名稱整理過。最多等 30 秒。
    /// 結果會記住，存檔時用來存選到的選項名稱。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="fieldKey">哪一個欄位。</param>
    /// <param name="values">畫面上的值，不含密碼。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的用存過的，換了伺服器或帳號就沒有。</param>
    /// <param name="ct">使用者離開畫面時取消。</param>
    /// <returns>選項，順序照插件給的。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線，或 <paramref name="fieldKey"/> 不是要載入選項的欄位。</exception>
    /// <exception cref="InvalidOperationException">
    /// 載入失敗，或插件已經排定移除。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(
        string connectionId, string fieldKey, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        var field = Find(connectionId).PluginFields.FirstOrDefault(f => f.Key == fieldKey && f.LoadsChoices);
        if (field is null) throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

        // 要載入選項的欄位還沒選是正常的
        var (entry, fieldValues, problem) = PrepareCall(connectionId, values, secrets, skip: f => f.LoadsChoices);
        if (problem is not null) throw new InvalidOperationException(problem);

        var source = $"插件 {entry.ConnectionId}";
        var (loaded, failure) = await PluginCall.RunAsync(
            cancelled => entry.Plugin.LoadChoicesAsync(fieldKey, fieldValues!, cancelled), _time, _log, source, ct).ConfigureAwait(false);
        if (failure is not null) throw new InvalidOperationException(failure);

        if (loaded is null || loaded.Any(c => c?.Value is null || c.Label is null))
        {
            _log.Write(source, $"欄位 {fieldKey} 的選項清單有 null");
            throw new InvalidOperationException(PluginCall.Crashed);
        }

        IReadOnlyList<FieldChoice> cleaned = [.. loaded.Select(c => c with { Label = DisplayText.Clean(c.Label, PluginEntry.MaxChoiceLength) })];
        lock (_choicesGate) _loadedChoices[(entry.ConnectionId, fieldKey)] = cleaned;
        return cleaned;
    }

    /// <summary>
    /// 電腦醒來或網路恢復時呼叫。正在執行或等重試的連線都重新連線，並補上漏掉的，補漏的通知合併成一則。
    /// 需要重新登入、出錯已停止、停用的不動。
    /// </summary>
    public void ReconnectAll()
    {
        if (_isDisposed) return;

        var active = _plugins.Select(e => (Entry: e, Runner: e.Runner))
            .Where(p => p.Runner?.State.Condition is PluginCondition.Connecting or PluginCondition.Ok or PluginCondition.Unreachable)
            .ToList();

        // Reconnect 返回時新的一次已經開始了，所以要先全部登記，最快補完的那一組才不會自己先跳
        foreach (var (entry, _) in active) _center.CatchUpStarted(entry.ConnectionId, entry.DisplayName);
        foreach (var (entry, runner) in active)
        {
            // 剛好停下來的不會再補，不告訴通知中心的話，別的連線要白等 30 秒
            if (!runner!.Reconnect()) _center.CatchUpFinished(entry.ConnectionId);
        }
    }

    /// <summary>
    /// 設定被匯入改掉之後呼叫，照新的設定重新啟動所有連線。換了伺服器或帳號的連線，從現在開始算。舊的密碼要由呼叫的人刪掉。
    /// </summary>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task ReloadAsync()
    {
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            await Task.WhenAll(_plugins.Select(StopAsync)).ConfigureAwait(false);

            // 排定移除的設定已經刪掉了，匯入的設定檔裡還有它的連線也不套用
            foreach (var entry in _plugins.Where(e => !IsRemoving(e)))
            {
                var before = entry.Binding(entry.Values);
                entry.Apply(StoredConnection(entry.ConnectionId, entry.Info.Id));
                if (entry.Binding(entry.Values) == before) continue;

                try
                {
                    PluginContext.ForgetCheckpoint(_folder, entry.ConnectionId);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 接著舊的位置補，最多多送一些舊帳號的通知，不能因此不啟動
                    _log.Write($"插件 {entry.ConnectionId}", ex);
                }

                _center.ForgetConnection(entry.ConnectionId);
            }

            SortAgain();
            StartAll(_plugins.Where(e => e.Connection?.IsEnabled == true));
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 忘掉一個插件：停掉它所有連線的 runner，等到真的停下來，再刪掉設定、密碼和通知。
    /// 載入好的插件之後顯示「重新啟動後移除」，不會再啟動，也不能再啟用、儲存、測試或載入清單。
    /// 要先用 <see cref="PluginInstaller.MarkRemoved"/> 把插件記成排定移除，見 <see cref="PluginRemover"/>。
    /// </summary>
    /// <remarks>
    /// 要忘掉的連線是設定檔裡屬於這個插件的連線，加上和插件識別碼一樣的連線：沒有載入的插件可能存過密碼，但設定檔裡沒有它的連線。
    /// 密碼刪掉 <c>connection/{connectionId}/</c> 開頭的全部項目，不會刪到識別碼開頭一樣的別的插件。
    /// </remarks>
    /// <param name="pluginId">插件的識別碼。沒有載入的插件也可以，這時候只刪設定、密碼和通知。</param>
    /// <returns>密碼全部刪掉是 true。有密碼刪不掉的話記到 log，其他照樣刪完，回傳 false。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pluginId"/> 是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="pluginId"/> 是空字串。</exception>
    /// <exception cref="IOException">
    /// 設定檔存不進去，設定檔裡還留著這個插件的連線。其他都已經做完：插件停下來、顯示重新啟動後移除，密碼和通知已經刪了，刪不掉的密碼記在 log。
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// 沒有權限寫設定檔，設定檔裡還留著這個插件的連線。其他都已經做完：插件停下來、顯示重新啟動後移除，密碼和通知已經刪了，刪不掉的密碼記在 log。
    /// </exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<bool> ForgetPluginAsync(string pluginId)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginId);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var entries = _plugins.Where(e => e.Info.Id == pluginId).ToList();
            _removing = new HashSet<string>(_removing.Concat(entries.Select(e => e.ConnectionId)), StringComparer.Ordinal);

            // 要等舊的執行真的停下來，不然通知中心忘掉之後，它又送通知進來
            await Task.WhenAll(entries.Select(StopAsync)).ConfigureAwait(false);

            var connectionIds = _settings.Current.Connections.Where(c => c.PluginId == pluginId).Select(c => c.ConnectionId)
                .Concat(entries.Select(e => e.ConnectionId))
                .Append(pluginId)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            ExceptionDispatchInfo? notSaved = null;
            if (_settings.Current.Connections.Any(c => c.PluginId == pluginId))
            {
                try
                {
                    _settings.Update(s => s with { Connections = [.. s.Connections.Where(c => c.PluginId != pluginId)] });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 已經排定移除，再按一次移除找不到這個資料夾。這裡停下來的話，密碼和通知就沒有路可以清
                    notSaved = ExceptionDispatchInfo.Capture(ex);
                }
            }

            // 匯出設定時看 Connection，沒有清掉的話會匯出已經刪掉的設定
            foreach (var entry in entries) entry.Apply(null);

            var allDeleted = true;
            foreach (var connectionId in connectionIds)
            {
                try
                {
                    _secrets.DeleteStartingWith(SecretPrefix(connectionId));
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // ArgumentException：設定檔被改過的話，識別碼可能有 * 這種密碼庫不收的字元
                    _log.Write($"插件 {pluginId}", ex);
                    allDeleted = false;
                }
            }

            foreach (var connectionId in connectionIds) _center.ForgetConnection(connectionId);
            notSaved?.Throw();
            return allDeleted;
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>停止所有插件，最久等 10 秒。之後不能再呼叫其他方法。可以重複呼叫。</summary>
    /// <returns>停止完成時完成的 task。</returns>
    public async ValueTask DisposeAsync()
    {
        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isDisposed) return;
            _isDisposed = true;

            // 先關掉提醒，關程式時停下來的插件不用跳通知
            _alerts.Dispose();
            await Task.WhenAll(_plugins.Select(e => e.Runner).OfType<PluginRunner>().Select(r => r.DisposeAsync().AsTask())).ConfigureAwait(false);

            // 插件都停了才關插件執行程式，停止中的插件才收得到取消
            await Task.WhenAll(_plugins.Select(e => e.Plugin).OfType<IAsyncDisposable>().Select(p => p.DisposeAsync().AsTask())).ConfigureAwait(false);
        }
        finally
        {
            _busy.Release();
        }
    }

    // 從插件檔裝的插件，資料夾裡有插件檔的說明檔，插件本身的識別碼要和它一樣。讀不了說明檔的當作載入失敗，也不開插件執行程式
    private Launch Start(PluginCandidate candidate, PluginFolder folder)
    {
        string? manifestId;
        try
        {
            manifestId = PluginManifest.ReadFrom(folder.Path)?.Id;
        }
        catch (Exception ex) when (ex is PluginPackageException or IOException or UnauthorizedAccessException)
        {
            return new(folder, null, ex, null);
        }

        var request = new PluginHostRequest(SandboxKey(candidate), folder.Path, folder.MainName);

        // 在 thread pool 上開。LoadAll 在畫面執行緒同步等結果，啟動器的程式不能等著回到畫面執行緒
        return new(folder, manifestId, null, Task.Run(() => RemotePlugin.LoadAsync(_launcher, request, _time, CancellationToken.None)));
    }

    private Attempt Load(Launch launch, IReadOnlyList<InspectedPlugin> usable)
    {
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(launch.Folder.Path));
        if (launch.ManifestError is { } unreadableManifest)
        {
            var error = new InvalidOperationException($"插件資料夾「{PluginInspection.ShownFolder(folderName)}」沒有載入：讀不了說明檔，詳細內容在 log。", unreadableManifest);
            var (_, unreadable) = PluginInspection.InspectOne(new(folderName, null, error), HostVersion, _log, usable, null);
            return new(null, unreadable!, InstallErrors.Reason(unreadableManifest));
        }

        LoadedPlugin<INotifierPlugin> loaded;
        try
        {
            loaded = launch.Loading!.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // 開插件執行程式時發生沒料到的錯誤。只算這個插件沒有載入，其他插件照樣載入，原因由 InspectOne 寫進 log
            loaded = new(folderName, null, new PluginSandboxException(SandboxProblem.HostFailed, ex));
        }

        var (inspected, problem) = PluginInspection.InspectOne(loaded, HostVersion, _log, usable, launch.ManifestId);
        if (problem is null) return new(inspected, "", null);

        // 不能用的插件之後不會再呼叫，馬上關掉它的插件執行程式。在 thread pool 上等，理由和 Start 一樣
        if (loaded.Plugin is IAsyncDisposable unusable) Task.Run(() => unusable.DisposeAsync().AsTask()).GetAwaiter().GetResult();

        // DeskKit 接在中文原因後面的 .NET 訊息是英文，還有完整路徑，只留在 log。插件自己丟的訊息照樣顯示
        // 手動放的資料夾是開發者在用，原因照舊
        if (PluginInstaller.IsInstalledFolder(folderName) && loaded.Error is PluginLoadException { ThrownByPlugin: false } failed)
            problem = PluginInspection.LoadProblem(failed.Reason, failed);
        // 後面會接「。」，插件的訊息常用半形句點結尾
        return new(null, problem, WithoutFolder(problem).TrimEnd('。', '.', ' '));
    }

    // 從插件檔裝的資料夾名稱是 32 個亂碼，使用者看不懂，拿掉。手動放的資料夾名稱對開發者有意義，留著
    private static string Shown(string problem, PluginFolder folder) =>
        PluginInstaller.IsInstalledFolder(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Path))) ? WithoutFolder(problem) : problem;

    // DeskKit 的原因開頭是「插件資料夾「{資料夾名稱}」沒有載入：」
    private static string WithoutFolder(string problem)
    {
        const string Start = "插件資料夾「";
        const string End = "」沒有載入：";
        var end = problem.StartsWith(Start, StringComparison.Ordinal) ? problem.IndexOf(End, StringComparison.Ordinal) : -1;
        return end < 0 ? problem : problem[(end + End.Length)..];
    }

    // reason 是 null 代表認不得原因。不知道舊版的版本時，不寫「現在用的是…」
    private static string NotInstalled(string name, Version version, string? reason, bool hasOld, Version? oldVersion)
    {
        var current = hasOld && oldVersion is not null ? $"現在用的是 {oldVersion}" : null;
        if (reason is null)
        {
            return current is null
                ? $"{name} {version} 的檔案壞了，裝不上去，詳細內容在 log"
                : $"{name} {version} 的檔案壞了，裝不上去，詳細內容在 log。{current}";
        }

        if (!hasOld) return $"{name} {version} 沒有裝上去：{reason}。要安裝請再從檔案安裝一次";
        return current is null
            ? $"{name} {version} 沒有裝上去：{reason}。要更新請再從檔案安裝一次"
            : $"{name} {version} 沒有裝上去：{reason}。{current}，要更新請再從檔案安裝一次";
    }

    // 併進來的照名稱排序
    private static List<BrokenPlugin> WithNotInstalled(IReadOnlyList<BrokenPlugin> broken, IReadOnlyList<BrokenPlugin>? notInstalled) =>
        [.. broken.Concat(notInstalled ?? []).OrderBy(b => b.Name, StringComparer.Ordinal)];

    private static IReadOnlyList<ConnectionSettings> Replace(IReadOnlyList<ConnectionSettings> connections, ConnectionSettings updated) =>
        connections.Any(c => c.ConnectionId == updated.ConnectionId)
            ? [.. connections.Select(c => c.ConnectionId == updated.ConnectionId ? updated : c)]
            : [.. connections, updated];

    private static ConnectionSettings NewConnection(PluginEntry entry) => new(entry.ConnectionId, entry.Info.Id, false, entry.Values);

    private static List<PluginEntry> Sorted(IEnumerable<PluginEntry> entries) =>
        [.. entries.OrderBy(e => e.DisplayName, StringComparer.CurrentCulture).ThenBy(e => e.ConnectionId, StringComparer.Ordinal)];

    // 補上預設值，拿掉密碼和插件沒有的欄位
    private static Dictionary<string, string> Complete(IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values) =>
        fields.Where(f => f.Kind != FieldKind.Secret).ToDictionary(f => f.Key, f => values.GetValueOrDefault(f.Key) ?? f.Default);

    private static bool SameValues(IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> other) =>
        values.Count == other.Count && values.All(v => other.TryGetValue(v.Key, out var value) && value == v.Value);

    // 看不到的密碼欄位不算，使用者在畫面上也看不到
    private static Dictionary<string, string> Typed(
        IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets) =>
        fields.Where(f => f.Kind == FieldKind.Secret && f.IsVisible(values))
            .Select(f => (f.Key, Secret: secrets.GetValueOrDefault(f.Key)))
            .Where(s => !string.IsNullOrEmpty(s.Secret))
            .ToDictionary(s => s.Key, s => s.Secret!);

    private static FieldProblem SaveProblem(string reason) => new("", $"沒有全部存好。{reason}");

    // 和 SecretNames.ForConnection 的格式一樣。結尾的「/」不能少，不然 demo 會刪到 demo2 的密碼
    private static string SecretPrefix(string connectionId) => $"connection/{connectionId}/";

    private PluginEntry Find(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        var entry = _plugins.FirstOrDefault(e => e.ConnectionId == connectionId)
            ?? throw new ArgumentException($"沒有連線 {connectionId}。", nameof(connectionId));
        return IsRemoving(entry) ? throw new InvalidOperationException(RemovingMessage) : entry;
    }

    private bool IsRemoving(PluginEntry entry) => _removing.Contains(entry.ConnectionId);

    // 別的插件的連線剛好用了這個識別碼的話，當作還沒設定過
    private ConnectionSettings? StoredConnection(string connectionId, string pluginId) =>
        _settings.Current.Connections.FirstOrDefault(c => c.ConnectionId == connectionId && c.PluginId == pluginId);

    // 密碼：這次輸入的優先，沒有的話用存過的。看不到的欄位不給
    private Dictionary<string, string> ReadSecrets(PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> typed)
    {
        var result = new Dictionary<string, string>();
        foreach (var field in entry.PluginFields.Where(f => f.Kind == FieldKind.Secret && f.IsVisible(values)))
        {
            if ((typed.GetValueOrDefault(field.Key) ?? entry.ReadSecret(field.Key, values)) is { } secret) result[field.Key] = secret;
        }

        return result;
    }

    private (PluginEntry Entry, FieldValues? Values, string? Problem) PrepareCall(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, Func<SettingField, bool> skip)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(secrets);

        var entry = Find(connectionId);
        var complete = Complete(entry.PluginFields, values);
        var found = ReadSecrets(entry, complete, Typed(entry.PluginFields, complete, secrets));

        // 不完整的設定不交給插件，插件讀網址時會丟例外，使用者看到的只會是「插件發生錯誤」
        var problem = FormRules.Check(entry.PluginFields, complete, found.ContainsKey)
            .FirstOrDefault(p => !skip(entry.PluginFields.First(f => f.Key == p.FieldKey)));
        if (problem is not null)
        {
            var label = entry.Fields.First(f => f.Key == problem.FieldKey).Label;
            return (entry, null, $"{label}：{problem.Message}");
        }

        return (entry, new FieldValues(complete, key => found.GetValueOrDefault(key)), null);
    }

    private async Task<IReadOnlyList<FieldProblem>> SaveLockedAsync(
        PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, string? displayName)
    {
        var fields = entry.PluginFields;
        var newValues = Complete(fields, values);
        var typed = Typed(fields, newValues, secrets);
        var replacesAnotherPlugin = _settings.Current.Connections.Any(c => c.ConnectionId == entry.ConnectionId && c.PluginId != entry.Info.Id);

        // 插件還沒設定好也能改名稱。正在執行的不用為了改名稱斷線重連，下一則通知就會用新的名稱
        if (displayName is not null && typed.Count == 0 && !replacesAnotherPlugin && SameValues(newValues, entry.Values))
            return SaveNameLocked(entry, displayName);

        var problems = FormRules.Check(fields, newValues, key => typed.ContainsKey(key) || entry.HasSecret(key, newValues));
        if (problems.Count > 0) return problems;

        var names = typed.ToDictionary(t => t.Key, t => entry.SecretName(t.Key, newValues));
        if (names.Values.Any(name => name is null)) return [SaveProblem("看不出密碼是哪一台伺服器的，請檢查網址。")];

        // 先存密碼：密碼不能存的話，設定還沒動到，使用者改好再存就好
        if (WriteSecrets(entry, typed, names!) is { } secretProblem) return [secretProblem];

        var oldValues = entry.Values;
        var isAnotherAccount = replacesAnotherPlugin || entry.Binding(oldValues) != entry.Binding(newValues);

        // 要等舊的執行真的停下來，checkpoint 和收過的通知才不會又被它寫回去
        await StopAsync(entry).ConfigureAwait(false);
        if (isAnotherAccount)
        {
            try
            {
                PluginContext.ForgetCheckpoint(_folder, entry.ConnectionId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write($"插件 {entry.ConnectionId}", ex);
                StartAgain(entry);
                return [SaveProblem("「上次看到哪裡」的紀錄刪不掉，可能有別的程式正開著，請再按一次儲存。")];
            }
        }

        var connection = entry.Connection ?? NewConnection(entry);
        var updated = connection with
        {
            Values = newValues,
            KnownChoices = KnownChoices(entry, newValues),
            DisplayName = displayName is null ? connection.DisplayName : entry.StoredName(displayName),
        };
        try
        {
            _settings.Update(s => s with { Connections = Replace(s.Connections, updated) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            StartAgain(entry);
            return [SaveProblem(SettingsMessages.NotSaved)];
        }

        entry.Apply(updated);
        SortAgain();
        if (isAnotherAccount) _center.ForgetConnection(entry.ConnectionId);

        // 要等設定存好才能刪，不然存不成功的時候，舊的設定會少了密碼
        DeleteOldSecrets(entry, oldValues, newValues);
        StartAgain(entry);
        return [];
    }

    private IReadOnlyList<FieldProblem> SaveNameLocked(PluginEntry entry, string displayName)
    {
        var updated = (entry.Connection ?? NewConnection(entry)) with { DisplayName = entry.StoredName(displayName) };
        try
        {
            _settings.Update(s => s with { Connections = Replace(s.Connections, updated) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return [SaveProblem(SettingsMessages.NotSaved)];
        }

        entry.Apply(updated);
        SortAgain();
        return [];
    }

    private FieldProblem? WriteSecrets(PluginEntry entry, Dictionary<string, string> typed, Dictionary<string, string> names)
    {
        try
        {
            foreach (var (key, secret) in typed) _secrets.Write(names[key], secret);
            return null;
        }
        catch (ArgumentException)
        {
            // 訊息可能有密碼，不顯示也不記
            return SaveProblem("密碼太長，或有不能存的字元。");
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            _log.Write($"插件 {entry.ConnectionId}", ex);
            return SaveProblem("密碼存不進去，詳細內容在 log。");
        }
    }

    private void DeleteOldSecrets(PluginEntry entry, IReadOnlyDictionary<string, string> oldValues, IReadOnlyDictionary<string, string> newValues)
    {
        foreach (var field in entry.PluginFields.Where(f => f.Kind == FieldKind.Secret))
        {
            var oldName = entry.SecretName(field.Key, oldValues);
            if (oldName is null || oldName == entry.SecretName(field.Key, newValues)) continue;

            try
            {
                _secrets.Delete(oldName);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
            {
                // 設定已經存好了。舊密碼留在密碼庫，但不會再被拿出來
                _log.Write($"插件 {entry.ConnectionId}", ex);
            }
        }
    }

    // 只存現在選的，加上它們的上層，下次還沒載入清單就看得到層次。被選的選項底下的子項不存
    // 名稱從最近一次載入的清單找，沒有的話用畫面上已經有的。兩邊都整理過，設定檔被改過也不會原樣存回去
    private Dictionary<string, IReadOnlyList<FieldChoice>> KnownChoices(PluginEntry entry, IReadOnlyDictionary<string, string> values)
    {
        var known = new Dictionary<string, IReadOnlyList<FieldChoice>>();
        foreach (var field in entry.PluginFields.Where(f => f.LoadsChoices && f.Kind is FieldKind.Choice or FieldKind.MultiChoice))
        {
            IReadOnlyList<FieldChoice> loaded;
            lock (_choicesGate) loaded = _loadedChoices.GetValueOrDefault((entry.ConnectionId, field.Key)) ?? [];
            var shown = entry.Fields.Single(f => f.Key == field.Key).Choices;

            FieldChoice? Find(string value) => loaded.FirstOrDefault(c => c.Value == value) ?? shown.FirstOrDefault(c => c.Value == value);
            var selected = Selected(field, values).Select(Find).OfType<FieldChoice>();
            var names = WithAncestors(selected, Find);
            if (names.Count > 0) known[field.Key] = names;
        }

        return known;
    }

    // 下次打開設定畫面不一定重新載入選項，上層不跟著存的話，選到的項目就排不出層次。
    // 上層只是用來排版，不會變成勾選。設定檔可能被改成循環，所以看過的值不再走第二次。
    internal static List<FieldChoice> WithAncestors(IEnumerable<FieldChoice> selected, Func<string, FieldChoice?> find)
    {
        var result = selected.DistinctBy(c => c.Value).ToList();
        var seen = result.Select(c => c.Value).ToHashSet();
        foreach (var choice in result.ToList())
        {
            var parent = choice.Parent;
            while (parent is not null && seen.Add(parent) && find(parent) is { } ancestor)
            {
                result.Add(ancestor);
                parent = ancestor.Parent;
            }
        }

        return result;
    }

    internal static IReadOnlyList<string> Selected(SettingField field, IReadOnlyDictionary<string, string> values)
    {
        var value = values.GetValueOrDefault(field.Key) ?? "";
        if (field.Kind == FieldKind.Choice) return value.Length > 0 ? [value] : [];

        try
        {
            return [.. new FieldValues(values, _ => null).List(field.Key).Distinct()];
        }
        catch (System.Text.Json.JsonException)
        {
            // 看不到的欄位不會被檢查，裡面可能是讀不出來的舊值
            return [];
        }
    }

    // 只能在 _busy 裡面呼叫。順序沒變就留著同一份清單，畫面看到同一份才不會重建左欄，鍵盤的焦點才會留著
    private void SortAgain()
    {
        var sorted = Sorted(_plugins);
        if (!sorted.SequenceEqual(_plugins)) _plugins = sorted;
    }

    // 啟用的才啟動。存檔失敗時用舊的設定恢復執行
    private void StartAgain(PluginEntry entry)
    {
        if (entry.Connection?.IsEnabled == true) StartAll([entry]);
    }

    // 只能在 _busy 裡面呼叫，而且這些連線都沒有在執行
    private void StartAll(IEnumerable<PluginEntry> entries)
    {
        var starting = new List<(PluginEntry Entry, PluginRunner Runner)>();
        foreach (var entry in entries.Where(e => !IsRemoving(e)))
        {
            if (FindStartProblem(entry) is { } problem)
            {
                entry.ShowState(problem);
                _alerts.Update(entry.ConnectionId, entry.DisplayName, problem);
                continue;
            }

            var values = entry.Values;
            var runner = new PluginRunner(entry.Plugin, signal => CreateContext(entry, values, signal), _log, _time);
            runner.StateChanged += changed => OnStateChanged(entry, changed);
            entry.Runner = runner;
            starting.Add((entry, runner));
        }

        // 先全部登記再開始。不然最快的那一組補完時，通知中心還不知道有別的連線要等，會各跳一則
        foreach (var (entry, _) in starting) _center.CatchUpStarted(entry.ConnectionId, entry.DisplayName);
        foreach (var (_, runner) in starting) runner.Start();
    }

    private PluginState? FindStartProblem(PluginEntry entry)
    {
        var values = entry.Values;
        var problems = FormRules.Check(entry.PluginFields, values, key => entry.HasSecret(key, values));
        if (problems.Count == 0) return null;

        var secretKeys = entry.PluginFields.Where(f => f.Kind == FieldKind.Secret).Select(f => f.Key).ToHashSet();
        return problems.All(p => secretKeys.Contains(p.FieldKey))
            ? new PluginState(PluginCondition.SignInNeeded, NoPassword)
            : new PluginState(PluginCondition.Stopped, "設定還沒填好");
    }

    // 每次執行都重新讀密碼，執行期間密碼被刪掉的話，不會把空的密碼交給插件
    private PluginContext CreateContext(PluginEntry entry, IReadOnlyDictionary<string, string> values, IWorkSignal signal)
    {
        var secrets = ReadSecrets(entry, values, new Dictionary<string, string>());
        if (FormRules.Check(entry.PluginFields, values, secrets.ContainsKey).Any(p => entry.PluginFields.Any(f => f.Key == p.FieldKey && f.Kind == FieldKind.Secret)))
            throw new PluginSignInException(NoPassword);

        return new PluginContext(entry.ConnectionId, () => entry.DisplayName, new FieldValues(values, key => secrets.GetValueOrDefault(key)), _folder, _center, _log, signal);
    }

    // 停掉之後才送來的舊狀態不算，不然會蓋掉新的
    private void OnStateChanged(PluginEntry entry, PluginRunner runner)
    {
        if (!ReferenceEquals(entry.Runner, runner)) return;

        _alerts.Update(entry.ConnectionId, entry.DisplayName, runner.State);
        RaiseChanged();
    }

    // 只能在 _busy 裡面呼叫
    private async Task StopAsync(PluginEntry entry)
    {
        var runner = entry.Runner;
        entry.Runner = null;
        entry.ShowState(new PluginState(IsRemoving(entry) ? PluginCondition.Removing : PluginCondition.Disabled));
        if (runner is not null) await runner.DisposeAsync().ConfigureAwait(false);
        _alerts.Update(entry.ConnectionId, entry.DisplayName, entry.State);
    }

    // 每個 handler 分開呼叫，一個壞掉時其他的還是收得到
    private void RaiseChanged()
    {
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                _log.Write(LogSource, ex);
            }
        }
    }

    /// <summary>載入一份插件資料夾的結果。</summary>
    /// <param name="Plugin">能用的插件，載入失敗時是 null。</param>
    /// <param name="Problem">載入失敗時給使用者看的原因，整理過。</param>
    /// <param name="Reason">接在「沒有裝上去：」後面的原因，整理過。認不得原因的話是 null，這時候要請使用者看 log。</param>
    private sealed record Attempt(InspectedPlugin? Plugin, string Problem, string? Reason);

    // 開插件執行程式的那一份，或讀不了說明檔的原因
    private sealed record Launch(PluginFolder Folder, string? ManifestId, Exception? ManifestError, Task<LoadedPlugin<INotifierPlugin>>? Loading);
}
