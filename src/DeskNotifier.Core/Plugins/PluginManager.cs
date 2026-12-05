using System.ComponentModel;
using DeskKit.Core.Plugins;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Core.Work;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>沒有載入的插件。</summary>
/// <param name="FolderName">插件資料夾的名稱，整理過，可以直接顯示。</param>
/// <param name="Problem">給使用者看的原因，整理過，可以直接顯示。</param>
public sealed record BrokenPlugin(string FolderName, string Problem);

/// <summary>
/// 從資料夾載入插件，保管每組連線的設定和密碼，並負責啟用、停用、測試連線和重新啟動。
/// </summary>
/// <remarks>
/// <para>
/// 密碼存在 <see cref="ISecretStore"/>，名稱由 <see cref="SecretNames"/> 決定，換了伺服器或帳號就找不到舊的。
/// 設定檔、log、例外訊息和回傳的問題裡都沒有密碼。
/// </para>
/// <para>
/// 這一階段一個插件只有一組連線，連線的識別碼等於插件的識別碼。設定檔裡沒有載入的插件的連線不會動到。
/// </para>
/// <para>所有成員都可以從多個執行緒呼叫。改設定和啟停的呼叫一個接一個做。</para>
/// </remarks>
public sealed class PluginManager : IAsyncDisposable
{
    private const string LogSource = "插件管理";
    private const string NoPassword = "還沒輸入密碼";

    /// <summary>現在的主程式版本。插件的 <c>MinimumHostVersion</c> 和插件檔的說明檔都和它比較。</summary>
    public static Version HostVersion { get; } = typeof(PluginManager).Assembly.GetName().Version ?? new Version(0, 0);

    private readonly JsonStore<AppSettings> _settings;
    private readonly ISecretStore _secrets;
    private readonly NotificationCenter _center;
    private readonly FileLog _log;
    private readonly string _folder;
    private readonly TimeProvider _time;
    private readonly StatusAlerts _alerts;

    // 改設定、啟動和停止要一個接一個，不然停到一半的插件可能又被別人啟動
    private readonly SemaphoreSlim _busy = new(1, 1);

    // 最近一次「載入清單」的結果，存檔時從這裡找選項的名稱
    private readonly object _choicesGate = new();
    private readonly Dictionary<(string ConnectionId, string FieldKey), IReadOnlyList<FieldChoice>> _loadedChoices = [];

    private volatile IReadOnlyList<PluginEntry> _plugins = [];
    private volatile IReadOnlyList<BrokenPlugin> _broken = [];
    private bool _isLoaded;
    private volatile bool _isDisposed;

    /// <summary>準備好管理插件，還沒有載入任何插件，要呼叫 <see cref="LoadAll"/>。</summary>
    /// <param name="settings">程式的設定，連線的設定存在裡面。</param>
    /// <param name="secrets">存密碼的地方。</param>
    /// <param name="center">插件送來的通知交給這裡。</param>
    /// <param name="log">記錄插件的錯誤。</param>
    /// <param name="dataFolder">程式的資料夾，checkpoint 放在裡面。</param>
    /// <param name="time">重試、停止和測試連線的時限都用這個時間。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="dataFolder"/> 是空字串。</exception>
    public PluginManager(
        JsonStore<AppSettings> settings, ISecretStore secrets, NotificationCenter center, FileLog log, string dataFolder, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentNullException.ThrowIfNull(time);

        _settings = settings;
        _secrets = secrets;
        _center = center;
        _log = log;
        _folder = dataFolder;
        _time = time;
        _alerts = new StatusAlerts(center, () => settings.Current.AlertWhenDisconnected, time);
    }

    /// <summary>
    /// <see cref="Plugins"/>、<see cref="Broken"/>、或某個插件的設定或狀態變了。可能在背景執行緒上觸發，要更新畫面的話自己切換到畫面執行緒，而且不要同步等。
    /// handler 丟的例外記到 log。
    /// </summary>
    public event Action? Changed;

    /// <summary>載入好的插件，依資料夾名稱排序。</summary>
    public IReadOnlyList<PluginEntry> Plugins => _plugins;

    /// <summary>沒有載入的插件和原因，依資料夾名稱排序。</summary>
    public IReadOnlyList<BrokenPlugin> Broken => _broken;

    /// <summary>
    /// 載入資料夾裡的插件，每個子資料夾一個。不能用的放進 <see cref="Broken"/>，例如識別碼格式不對、和別的插件重複、需要更新主程式，
    /// 或是從插件檔裝的插件，識別碼和插件檔寫的不同。
    /// 還不會啟動，要呼叫 <see cref="StartEnabled"/>。資料夾讀不到時，原因也放在 <see cref="Broken"/>。
    /// </summary>
    /// <remarks>會執行插件的建構式，插件會建立畫面物件的話要在畫面執行緒呼叫。</remarks>
    /// <param name="pluginsFolder">放插件的資料夾，不存在的話沒有插件。</param>
    /// <param name="notInstalled">
    /// 也要放進 <see cref="Broken"/> 的插件，例如 <see cref="PluginInstaller.ApplyPending"/> 換不上去的新版。資料夾名稱和原因要整理過。
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="pluginsFolder"/> 是 null 或空字串。</exception>
    /// <exception cref="InvalidOperationException">已經呼叫過一次。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public void LoadAll(string pluginsFolder, IReadOnlyList<BrokenPlugin>? notInstalled = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginsFolder);

        _busy.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isLoaded) throw new InvalidOperationException("LoadAll 只能呼叫一次，載入過的插件不能卸載。");
            _isLoaded = true;

            IReadOnlyList<LoadedPlugin<INotifierPlugin>> loaded;
            try
            {
                // 約定是 PluginSdk 加上 DeskKit.Forms 的型別，插件要用主程式的這兩份
                loaded = new PluginLoader<INotifierPlugin>(typeof(FieldValues).Assembly).LoadAll(pluginsFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, ex);
                _broken = WithNotInstalled(
                    [new BrokenPlugin(DisplayText.Clean(Path.GetFileName(Path.TrimEndingDirectorySeparator(pluginsFolder)), 100), "讀不了放插件的資料夾，詳細內容在 log。")],
                    notInstalled);
                return;
            }

            var (checkedLoaded, manifestIds) = ReadManifests(pluginsFolder, loaded);
            var (usable, broken) = PluginInspection.Inspect(checkedLoaded, HostVersion, _log, manifestIds);
            _plugins = usable.Select(p => new PluginEntry(p.Info.Id, p, StoredConnection(p.Info.Id, p.Info.Id), _secrets, _log)).ToList();
            _broken = WithNotInstalled(broken, notInstalled);
        }
        finally
        {
            _busy.Release();
            RaiseChanged();
        }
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
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="values">畫面上的值，不含密碼。沒有給的欄位用預設值，插件沒有的欄位不存。</param>
    /// <param name="secrets">使用者這次有輸入的密碼。沒有輸入的沿用存過的，看不到的欄位不存。</param>
    /// <returns>
    /// 空的清單代表存好了。有問題的話照欄位列出，什麼都沒有變。
    /// 存檔失敗也回傳問題，<see cref="FieldProblem.FieldKey"/> 是空字串，這時候設定還是舊的。
    /// </returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">沒有這組連線。</exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public async Task<IReadOnlyList<FieldProblem>> SaveAsync(
        string connectionId, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(secrets);

        await _busy.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return await SaveLockedAsync(Find(connectionId), values, secrets).ConfigureAwait(false);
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
    /// <exception cref="InvalidOperationException">載入失敗，<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。</exception>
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

        IReadOnlyList<FieldChoice> cleaned = [.. loaded.Select(c => new FieldChoice(c.Value, DisplayText.Clean(c.Label, PluginEntry.MaxChoiceLength)))];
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
        foreach (var (entry, _) in active) _center.CatchUpStarted(entry.ConnectionId, entry.Info);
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

            foreach (var entry in _plugins)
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

            StartAll(_plugins.Where(e => e.Connection?.IsEnabled == true));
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
        }
        finally
        {
            _busy.Release();
        }
    }

    // 從插件檔裝的插件，資料夾裡有插件檔的說明檔。讀不了說明檔的，當作載入失敗
    private static (List<LoadedPlugin<INotifierPlugin>> Loaded, Dictionary<string, string> ManifestIds) ReadManifests(
        string pluginsFolder, IReadOnlyList<LoadedPlugin<INotifierPlugin>> loaded)
    {
        var result = new List<LoadedPlugin<INotifierPlugin>>();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var plugin in loaded)
        {
            // 開頭是 . 的是安裝插件時的暫時資料夾，刪不掉時會留著。插件檔的資料夾名稱不能以 . 開頭
            // DeskKit 的 PluginLoader 不會略過，裡面有同名的主檔就會載入並執行建構式，這裡只是不列出
            if (plugin.FolderName.StartsWith('.')) continue;

            if (plugin.Plugin is null)
            {
                result.Add(plugin);
                continue;
            }

            try
            {
                if (PluginManifest.ReadFrom(Path.Combine(pluginsFolder, plugin.FolderName)) is { } manifest) ids[plugin.FolderName] = manifest.Id;
                result.Add(plugin);
            }
            catch (Exception ex) when (ex is PluginPackageException or IOException or UnauthorizedAccessException)
            {
                var error = new InvalidOperationException($"插件資料夾「{DisplayText.Clean(plugin.FolderName, 100)}」沒有載入：讀不了說明檔，詳細內容在 log。", ex);
                result.Add(plugin with { Plugin = null, Error = error });
            }
        }

        return (result, ids);
    }

    // PluginLoader 依資料夾名稱 Ordinal 排序，併進來的也照同樣的順序
    private static List<BrokenPlugin> WithNotInstalled(IReadOnlyList<BrokenPlugin> broken, IReadOnlyList<BrokenPlugin>? notInstalled) =>
        [.. broken.Concat(notInstalled ?? []).OrderBy(b => b.FolderName, StringComparer.Ordinal)];

    private static IReadOnlyList<ConnectionSettings> Replace(IReadOnlyList<ConnectionSettings> connections, ConnectionSettings updated) =>
        connections.Any(c => c.ConnectionId == updated.ConnectionId)
            ? [.. connections.Select(c => c.ConnectionId == updated.ConnectionId ? updated : c)]
            : [.. connections, updated];

    private static ConnectionSettings NewConnection(PluginEntry entry) => new(entry.ConnectionId, entry.Info.Id, false, entry.Values);

    // 補上預設值，拿掉密碼和插件沒有的欄位
    private static Dictionary<string, string> Complete(IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values) =>
        fields.Where(f => f.Kind != FieldKind.Secret).ToDictionary(f => f.Key, f => values.GetValueOrDefault(f.Key) ?? f.Default);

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
        return _plugins.FirstOrDefault(e => e.ConnectionId == connectionId)
            ?? throw new ArgumentException($"沒有連線 {connectionId}。", nameof(connectionId));
    }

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
        PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> secrets)
    {
        var fields = entry.PluginFields;
        var newValues = Complete(fields, values);
        var typed = Typed(fields, newValues, secrets);
        var problems = FormRules.Check(fields, newValues, key => typed.ContainsKey(key) || entry.HasSecret(key, newValues));
        if (problems.Count > 0) return problems;

        var names = typed.ToDictionary(t => t.Key, t => entry.SecretName(t.Key, newValues));
        if (names.Values.Any(name => name is null)) return [SaveProblem("看不出密碼是哪一台伺服器的，請檢查網址。")];

        // 先存密碼：密碼不能存的話，設定還沒動到，使用者改好再存就好
        if (WriteSecrets(entry, typed, names!) is { } secretProblem) return [secretProblem];

        var oldValues = entry.Values;
        var replacesAnotherPlugin = _settings.Current.Connections.Any(c => c.ConnectionId == entry.ConnectionId && c.PluginId != entry.Info.Id);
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

        var updated = (entry.Connection ?? NewConnection(entry)) with { Values = newValues, KnownChoices = KnownChoices(entry, newValues) };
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
        if (isAnotherAccount) _center.ForgetConnection(entry.ConnectionId);

        // 要等設定存好才能刪，不然存不成功的時候，舊的設定會少了密碼
        DeleteOldSecrets(entry, oldValues, newValues);
        StartAgain(entry);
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

    // 只存現在選的。名稱從最近一次載入的清單找，沒有的話用畫面上已經有的。兩邊都整理過，設定檔被改過也不會原樣存回去
    private Dictionary<string, IReadOnlyList<FieldChoice>> KnownChoices(PluginEntry entry, IReadOnlyDictionary<string, string> values)
    {
        var known = new Dictionary<string, IReadOnlyList<FieldChoice>>();
        foreach (var field in entry.PluginFields.Where(f => f.LoadsChoices && f.Kind is FieldKind.Choice or FieldKind.MultiChoice))
        {
            IReadOnlyList<FieldChoice> loaded;
            lock (_choicesGate) loaded = _loadedChoices.GetValueOrDefault((entry.ConnectionId, field.Key)) ?? [];
            var shown = entry.Fields.Single(f => f.Key == field.Key).Choices;

            var names = Selected(field, values)
                .Select(value => loaded.FirstOrDefault(c => c.Value == value) ?? shown.FirstOrDefault(c => c.Value == value))
                .OfType<FieldChoice>()
                .ToList();
            if (names.Count > 0) known[field.Key] = names;
        }

        return known;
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

    // 啟用的才啟動。存檔失敗時用舊的設定恢復執行
    private void StartAgain(PluginEntry entry)
    {
        if (entry.Connection?.IsEnabled == true) StartAll([entry]);
    }

    // 只能在 _busy 裡面呼叫，而且這些連線都沒有在執行
    private void StartAll(IEnumerable<PluginEntry> entries)
    {
        var starting = new List<(PluginEntry Entry, PluginRunner Runner)>();
        foreach (var entry in entries)
        {
            if (FindStartProblem(entry) is { } problem)
            {
                entry.ShowState(problem);
                _alerts.Update(entry.ConnectionId, entry.Info, problem);
                continue;
            }

            var values = entry.Values;
            var runner = new PluginRunner(entry.Plugin, signal => CreateContext(entry, values, signal), _log, _time);
            runner.StateChanged += changed => OnStateChanged(entry, changed);
            entry.Runner = runner;
            starting.Add((entry, runner));
        }

        // 先全部登記再開始。不然最快的那一組補完時，通知中心還不知道有別的連線要等，會各跳一則
        foreach (var (entry, _) in starting) _center.CatchUpStarted(entry.ConnectionId, entry.Info);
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

        return new PluginContext(entry.ConnectionId, entry.Info, new FieldValues(values, key => secrets.GetValueOrDefault(key)), _folder, _center, _log, signal);
    }

    // 停掉之後才送來的舊狀態不算，不然會蓋掉新的
    private void OnStateChanged(PluginEntry entry, PluginRunner runner)
    {
        if (!ReferenceEquals(entry.Runner, runner)) return;

        _alerts.Update(entry.ConnectionId, entry.Info, runner.State);
        RaiseChanged();
    }

    // 只能在 _busy 裡面呼叫
    private async Task StopAsync(PluginEntry entry)
    {
        var runner = entry.Runner;
        entry.Runner = null;
        entry.ShowState(new PluginState(PluginCondition.Disabled));
        if (runner is not null) await runner.DisposeAsync().ConfigureAwait(false);
        _alerts.Update(entry.ConnectionId, entry.Info, entry.State);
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
}
