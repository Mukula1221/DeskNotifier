using System.Runtime.ExceptionServices;
using DeskKit.Core.Secrets;
using DeskKit.Core.SignIn;
using DeskKit.Core.Storage;
using DeskKit.Core.Work;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginProtocol;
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
/// 一個插件可以有好幾組連線。插件還沒存過設定時只有預設的一組，識別碼等於插件的識別碼，之後新增的是另外取的。
/// 設定檔裡沒有載入的插件的連線不會動到，除非用 <see cref="ForgetPluginAsync"/> 忘掉那個插件。
/// </para>
/// <para>
/// <see cref="ForgetPluginAsync"/> 忘掉的插件，重新啟動前還在 <see cref="Plugins"/> 裡，狀態是 <see cref="PluginCondition.Removing"/>，
/// <see cref="StartEnabled"/>、<see cref="ReloadAsync"/> 都不會再啟動它。
/// </para>
/// <para>所有成員都可以從多個執行緒呼叫。改設定和啟停的呼叫一個接一個做。</para>
/// </remarks>
public sealed partial class PluginManager : IAsyncDisposable
{
    private const string LogSource = "插件管理";
    private const string NoPassword = "還沒輸入密碼";
    private const string NotSignedIn = "還沒登入";
    private const string RemovingMessage = "重新啟動後就會移除";

    /// <summary>現在的主程式版本。插件的 <c>MinimumHostVersion</c> 和插件檔的說明檔都和它比較。</summary>
    public static Version HostVersion { get; } = typeof(PluginManager).Assembly.GetName().Version ?? new Version(0, 0);

    private readonly JsonStore<AppSettings> _settings;
    private readonly ISecretStore _secrets;
    private readonly ConnectionSecrets _connectionSecrets;
    private readonly SignIns _signIns;
    private readonly NotificationCenter _center;
    private readonly FileLog _log;
    private readonly string _folder;
    private readonly TimeProvider _time;
    private readonly StatusAlerts _alerts;
    private readonly PluginLoading _loading;

    // 改設定、啟動和停止要一個接一個，不然停到一半的插件可能又被別人啟動
    private readonly SemaphoreSlim _busy = new(1, 1);

    private readonly ChoiceNames _choiceNames = new();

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
    /// <param name="signIn">建立登入某個服務的元件，測試時換成假的。null 就是用使用者的瀏覽器和網路。</param>
    /// <exception cref="ArgumentNullException"><paramref name="signIn"/> 以外的參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 是空字串。</exception>
    public PluginManager(
        JsonStore<AppSettings> settings, ISecretStore secrets, NotificationCenter center, FileLog log, string dataFolder, TimeProvider time,
        IPluginProcessLauncher launcher, Func<SignInService, BrowserSignIn>? signIn = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(launcher);

        _settings = settings;
        _secrets = new LongSecretStore(secrets);
        _connectionSecrets = new ConnectionSecrets(_secrets, log);
        _signIns = new SignIns(_connectionSecrets, log, time, signIn ?? (service => new BrowserSignIn(service, "Desk Notifier", time)));
        _center = center;
        _center.ReadChangedHere += OnReadChangedHere;
        _center.TrashChangedHere += OnTrashChangedHere;
        _log = log;
        _folder = dataFolder;
        _time = time;
        _loading = new PluginLoading(launcher, time, log);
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

            var loaded = _loading.Load(candidates, notInstalled);
            var pluginIds = loaded.Usable.Select(p => p.Info.Id).ToHashSet(StringComparer.Ordinal);
            _plugins = Sorted(loaded.Usable.SelectMany((p, i) =>
            {
                var first = new PluginEntry(p.Info.Id, p, StoredConnection(p.Info.Id, p.Info.Id), _secrets, _log, loaded.InstallProblems[i]);
                return ConnectionsOf(p.Info.Id, pluginIds) is { Count: > 0 } stored
                    ? stored.Select(c => first.WithConnection(c.ConnectionId, c))
                    : [first];
            }));
            _broken = loaded.Broken;
            return loaded.Results;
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
        return candidate.Id ?? candidate.First.Name;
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

                // 刪不掉的話接著舊的位置補，最多多送一些舊帳號的通知，不能因此不啟動
                TryForgetCheckpoint(entry.ConnectionId);
                _center.ForgetConnection(entry.ConnectionId);
            }

            // 匯入的設定檔可能多了同一個插件的連線
            var pluginIds = _plugins.Select(e => e.Info.Id).ToHashSet(StringComparer.Ordinal);
            var added = _plugins.Where(e => !IsRemoving(e)).GroupBy(e => e.Info.Id).SelectMany(plugin =>
                ConnectionsOf(plugin.Key, pluginIds)
                    .Where(c => !_plugins.Any(e => e.ConnectionId == c.ConnectionId))
                    .Select(c => plugin.First().WithConnection(c.ConnectionId, c))).ToList();
            _plugins = Sorted([.. _plugins, .. added]);
            StartAll(_plugins.Where(e => e.Connection?.IsEnabled == true));
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
    }

    /// <summary>
    /// 忘掉一個插件：停掉它所有連線的 runner，等到真的停下來，再刪掉設定、密碼、「上次看到哪裡」和通知。
    /// 載入好的插件之後顯示「重新啟動後移除」，不會再啟動，也不能再啟用、儲存、測試或載入清單。
    /// 要先用 <see cref="PluginInstaller.MarkRemoved"/> 把插件記成排定移除，見 <see cref="PluginRemover"/>。
    /// </summary>
    /// <remarks>
    /// 要忘掉的連線是設定檔裡屬於這個插件的連線，加上和插件識別碼一樣的連線：沒有載入的插件可能存過密碼，但設定檔裡沒有它的連線。
    /// 密碼刪掉 <c>connection/{connectionId}/</c> 開頭的全部項目，不會刪到識別碼開頭一樣的別的插件。
    /// </remarks>
    /// <param name="pluginId">插件的識別碼。沒有載入的插件也可以，這時候只刪設定、密碼、「上次看到哪裡」和通知。</param>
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
            var current = _settings.Current;
            if (current.Connections.Any(c => c.PluginId == pluginId) || current.NavOrder.Concat(current.NavGroups.SelectMany(g => g?.Connections ?? [])).Any(connectionIds.Contains))
            {
                try
                {
                    _settings.Update(s => NavLayout.Forget(s, connectionIds) with { Connections = [.. s.Connections.Where(c => c.PluginId != pluginId)] });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 已經排定移除，再按一次移除找不到這個資料夾。這裡停下來的話，密碼和通知就沒有路可以清
                    notSaved = ExceptionDispatchInfo.Capture(ex);
                }
            }

            // 匯出設定時看 Connection，沒有清掉的話會匯出已經刪掉的設定
            foreach (var entry in entries) entry.Apply(null);

            var allDeleted = _connectionSecrets.DeleteAll(pluginId, connectionIds);

            foreach (var connectionId in connectionIds)
            {
                // 留著的話，之後再裝回來，會把移除期間的都當成漏掉的補送。格式不對的是設定檔被改過，不會有紀錄
                if (IdFormat.IsValid(connectionId)) TryForgetCheckpoint(connectionId);
                _center.ForgetConnection(connectionId);
            }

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
            _center.ReadChangedHere -= OnReadChangedHere;
            _center.TrashChangedHere -= OnTrashChangedHere;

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

    private static IReadOnlyList<ConnectionSettings> Replace(IReadOnlyList<ConnectionSettings> connections, ConnectionSettings updated) =>
        connections.Any(c => c.ConnectionId == updated.ConnectionId)
            ? [.. connections.Select(c => c.ConnectionId == updated.ConnectionId ? updated : c)]
            : [.. connections, updated];

    /// <summary>還沒存過的連線第一次存進設定檔的樣子：停用，欄位是現在的值。</summary>
    internal static ConnectionSettings NewConnection(PluginEntry entry) => new(entry.ConnectionId, entry.Info.Id, false, entry.Values);

    private static List<PluginEntry> Sorted(IEnumerable<PluginEntry> entries) =>
        [.. entries.OrderBy(e => e.DisplayName, StringComparer.CurrentCulture).ThenBy(e => e.ConnectionId, StringComparer.Ordinal)];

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

    // 設定檔裡這個插件的連線。識別碼和別的插件一樣的不算，那是別的插件預設的那一組，和 StoredConnection 一樣當作還沒設定過。
    // 設定檔可能被改過，識別碼會變成檔名，所以格式不對的也不算
    private List<ConnectionSettings> ConnectionsOf(string pluginId, HashSet<string> pluginIds) =>
    [
        .. _settings.Current.Connections
            .Where(c => c.PluginId == pluginId && IdFormat.IsValid(c.ConnectionId) && (c.ConnectionId == pluginId || !pluginIds.Contains(c.ConnectionId)))
            .DistinctBy(c => c.ConnectionId, StringComparer.Ordinal),
    ];

    // 從「插件名稱 2」開始，跳過同一個插件已經有的名稱。名稱最長 50 字，太長時截掉插件名稱的尾巴，數字才留得住
    private static string FreeName(string pluginName, List<PluginEntry> siblings)
    {
        for (var number = 2; ; number++)
        {
            var suffix = $" {number}";
            var head = pluginName.Length + suffix.Length <= PluginEntry.MaxDisplayNameLength
                ? pluginName
                : pluginName[..(PluginEntry.MaxDisplayNameLength - suffix.Length)];
            if (head.Length > 0 && char.IsHighSurrogate(head[^1])) head = head[..^1];

            var name = head + suffix;
            if (siblings.All(s => s.DisplayName != name)) return name;
        }
    }

    private CallToPlugin PrepareCall(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, Func<SettingField, bool> skip)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(secrets);

        var entry = Find(connectionId);
        var complete = entry.Complete(values);
        var found = _connectionSecrets.Read(entry, complete, Typed(entry.PluginFields, complete, secrets));

        // 不完整的設定不交給插件，插件讀網址時會丟例外，使用者看到的只會是「插件發生錯誤」
        var problem = FormRules.Check(entry.PluginFields, complete, found.ContainsKey)
            .FirstOrDefault(p => !skip(entry.PluginFields.First(f => f.Key == p.FieldKey)));
        if (problem is not null)
        {
            var label = entry.Fields.First(f => f.Key == problem.FieldKey).Label;
            return new(entry, complete, found, $"{label}：{problem.Message}");
        }

        return new(entry, complete, found, null);
    }

    /// <summary>準備好的設定和密碼，要呼叫時才把登入資料換成通行碼，換不到的原因和插件丟的一樣處理。</summary>
    private sealed record CallToPlugin(PluginEntry Entry, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets, string? Problem)
    {
        // record 會把密碼印出來
        public override string ToString() => $"CallToPlugin（{Entry.ConnectionId}）";
    }

    private async Task<FieldValues> ReadyAsync(CallToPlugin call, CancellationToken ct)
    {
        var secrets = await _signIns.ExchangeAsync(call.Entry, call.Values, call.Secrets, ct).ConfigureAwait(false);
        return new FieldValues(call.Values, key => secrets.GetValueOrDefault(key));
    }

    private async Task<IReadOnlyList<FieldProblem>> SaveLockedAsync(
        PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets, string? displayName)
    {
        var fields = entry.PluginFields;
        var newValues = entry.Complete(values);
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
        if (_connectionSecrets.Write(entry, typed, names!) is { } secretProblem) return [SaveProblem(secretProblem)];

        var oldValues = entry.Values;
        var isAnotherAccount = replacesAnotherPlugin || entry.Binding(oldValues) != entry.Binding(newValues);

        // 要等舊的執行真的停下來，checkpoint 和收過的通知才不會又被它寫回去
        await StopAsync(entry).ConfigureAwait(false);
        if (isAnotherAccount && !TryForgetCheckpoint(entry.ConnectionId))
        {
            StartAgain(entry);
            return [SaveProblem("「上次看到哪裡」的紀錄刪不掉，可能有別的程式正開著，請再按一次儲存。")];
        }

        var isSaved = TryStore(entry, c => c with
        {
            Values = newValues,
            KnownChoices = _choiceNames.For(entry, newValues),
            DisplayName = displayName is null ? c.DisplayName : entry.StoredName(displayName),
        });
        if (!isSaved)
        {
            StartAgain(entry);
            return [SaveProblem(SettingsMessages.NotSaved)];
        }

        if (isAnotherAccount) _center.ForgetConnection(entry.ConnectionId);

        // 要等設定存好才能刪，不然存不成功的時候，舊的設定會少了密碼
        _connectionSecrets.DeleteOld(entry, oldValues, newValues);
        StartAgain(entry);
        return [];
    }

    private IReadOnlyList<FieldProblem> SaveNameLocked(PluginEntry entry, string displayName) =>
        TryStore(entry, c => c with { DisplayName = entry.StoredName(displayName) }) ? [] : [SaveProblem(SettingsMessages.NotSaved)];

    // 只能在 _busy 裡面呼叫。存不進設定檔的話丟例外，這組連線沒有變
    private void Store(PluginEntry entry, Func<ConnectionSettings, ConnectionSettings> change)
    {
        var updated = change(entry.Connection ?? NewConnection(entry));
        _settings.Update(s => s with { Connections = Replace(s.Connections, updated) });
        entry.Apply(updated);
        SortAgain();
    }

    // 存不進去的原因記到 log
    private bool TryStore(PluginEntry entry, Func<ConnectionSettings, ConnectionSettings> change)
    {
        try
        {
            Store(entry, change);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return false;
        }
    }

    // 刪掉「上次看到哪裡」，下次從現在開始算。刪不掉的原因記到 log
    private bool TryForgetCheckpoint(string connectionId)
    {
        try
        {
            PluginContext.ForgetCheckpoint(_folder, connectionId);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(PluginEntry.LogSourceOf(connectionId), ex);
            return false;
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
            var runner = new PluginRunner(
                entry.Plugin, signal => CreateContext(entry, values, signal), _log, _time, (context, stopping) => _signIns.RunAsync(entry, values, context, stopping));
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

        var secretFields = entry.PluginFields.Where(f => f.Kind == FieldKind.Secret).ToDictionary(f => f.Key);
        return problems.All(p => secretFields.ContainsKey(p.FieldKey))
            ? new PluginState(PluginCondition.SignInNeeded, problems.All(p => secretFields[p.FieldKey].SignIn is not null) ? NotSignedIn : NoPassword)
            : new PluginState(PluginCondition.Stopped, "設定還沒填好");
    }

    // 每次執行都重新讀密碼，執行期間密碼被刪掉的話，不會把空的密碼交給插件
    private PluginContext CreateContext(PluginEntry entry, IReadOnlyDictionary<string, string> values, IWorkSignal signal)
    {
        var secrets = _connectionSecrets.Read(entry, values, new Dictionary<string, string>());
        if (FormRules.Check(entry.PluginFields, values, secrets.ContainsKey).Any(p => entry.PluginFields.Any(f => f.Key == p.FieldKey && f.Kind == FieldKind.Secret)))
            throw new PluginSignInException(NoPassword);

        var latest = new LatestSecrets(secrets);
        return new PluginContext(
            entry.ConnectionId, () => entry.DisplayName, new FieldValues(values, latest.Read), _folder, _center, _log, signal, entry.Sync) { Secrets = latest };
    }

    // 使用者在通知清單標的已讀、未讀，交給那一組連線，插件自己看設定決定要不要同步回來源
    // 停用中的不留：很久之後再啟用時，同步當時標的未讀會讓來源之後的訊息全部變回未讀
    private void OnReadChangedHere(string connectionId, IReadOnlyList<ReadChange> changes) => QueuesOf(connectionId)?.Read.Add(changes);

    // 停用中的也不留：之後再啟用時，不能突然開始搬當時刪的
    private void OnTrashChangedHere(string connectionId, IReadOnlyList<TrashChange> changes) => QueuesOf(connectionId)?.Trash.Add(changes);

    private SyncQueues? QueuesOf(string connectionId) =>
        _plugins.FirstOrDefault(e => e.ConnectionId == connectionId) is { } entry && entry.Connection is not { IsEnabled: false } ? entry.Sync : null;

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

    private void RaiseChanged() => EventHandlers.RaiseEach(Changed, handler => handler(), ex => _log.Write(LogSource, ex));
}
