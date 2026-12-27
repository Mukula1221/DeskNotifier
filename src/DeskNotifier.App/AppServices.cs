using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.Core.Toasts;
using DeskKit.Core.Updates;
using DeskKit.Platform;
using DeskKit.Updates;
using DeskNotifier.App.Plugins;
using DeskNotifier.App.Updates;
using DeskNotifier.Core;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.Core.Transfer;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App;

/// <summary>作業系統的功能。從外面傳進來，測試用假的。</summary>
/// <param name="Secrets">存密碼和金鑰的地方。</param>
/// <param name="Toasts">跳系統通知的地方。</param>
/// <param name="Startup">開機啟動。</param>
/// <param name="Wake">電腦醒來或網路恢復時通知。<see cref="AppServices"/> 只訂閱，由建立的人負責 Dispose。</param>
/// <param name="PluginLauncher">開插件執行程式，把它關進沙箱。插件一定在插件執行程式裡跑，沒有在主程式裡跑的選項。</param>
public sealed record PlatformServices(
    ISecretStore Secrets, IToastService Toasts, IStartupRegistration Startup, IWakeMonitor Wake, IPluginProcessLauncher PluginLauncher)
{
    /// <summary>
    /// macOS 認這支程式用的名稱（bundle identifier），和打包用的 Info.plist 一樣。發布之後不能改，改了 macOS 會當成另一支程式，要重新問能不能跳通知。
    /// </summary>
    internal const string MacBundleId = "io.github.mukula1221.DeskNotifier";

    /// <summary>用預設的瀏覽器打開網址。丟例外的話，<see cref="AppServices"/> 記到 log 並讓使用者看得到。</summary>
    public Action<Uri> OpenBrowser { get; init; } = OpenInDefaultBrowser;

    /// <summary>下載插件更新送出請求的 handler，測試時換掉網路用。null 的話用系統的 proxy 設定連網路。交給 <see cref="AppServices"/> 後由它 Dispose。</summary>
    public HttpMessageHandler? Network { get; init; }

    /// <summary>準備主程式新版的元件。null 代表這一份不更新主程式，例如從 <c>bin</c> 執行的開發版或帶 <c>--data-folder</c> 的那一份。</summary>
    public IHostInstaller? HostInstaller { get; init; }

    /// <summary>程式的 log。null 的話 <see cref="AppServices"/> 自己建一份。同一個資料夾有兩個 <see cref="FileLog"/> 同時寫的話，其中一筆會寫不進去，所以系統功能要寫 log 時共用這一份。</summary>
    public FileLog? Log { get; init; }

    /// <summary>現在這個系統的功能。</summary>
    /// <inheritdoc cref="ForWindows" />
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    internal static PlatformServices ForThisSystem(AppFolders folders, IToastService toasts, string executablePath, out Exception? wakeProblem) =>
        OperatingSystem.IsWindows() ? ForWindows(folders, toasts, executablePath, out wakeProblem)
        : OperatingSystem.IsMacOS() ? ForMac(folders, toasts, executablePath, out wakeProblem)
        : throw new PlatformNotSupportedException(App.NotSupported);

    /// <summary>Windows 的系統功能。名稱都用 <see cref="AppFolders.InstanceName"/>，開機啟動帶著換過的資料夾。</summary>
    /// <param name="folders">程式的資料夾。</param>
    /// <param name="toasts">跳系統通知的地方。</param>
    /// <param name="executablePath">開機時要啟動的程式，完整路徑。</param>
    /// <param name="wakeProblem">
    /// 沒辦法知道電腦醒來或網路恢復的原因，沒問題是 null。這時候 <see cref="Wake"/> 不會通知，插件靠自己的重試，程式照樣可以用。
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="executablePath"/> 不是完整路徑，或有不能用的字元。</exception>
    [SupportedOSPlatform("windows")]
    internal static PlatformServices ForWindows(AppFolders folders, IToastService toasts, string executablePath, out Exception? wakeProblem)
    {
        // 先建立會檢查參數的，丟例外時才不用收掉已經開始聽的 WakeMonitor
        var startup = new WindowsStartup(folders.InstanceName, executablePath, folders.StartupArguments);
        var secrets = new WindowsSecretStore(folders.InstanceName);
        var wake = StartListening(out wakeProblem);
        var log = LogIn(folders);
        var launcher = new SandboxedPluginLauncher(folders.InstanceName, AppContext.BaseDirectory, folders.Data, log, TimeProvider.System);
        return new PlatformServices(secrets, toasts, startup, wake, launcher) { Log = log };
    }

    /// <summary>macOS 的系統功能。名稱都用 <see cref="AppFolders.InstanceName"/>，開機啟動帶著換過的資料夾。</summary>
    /// <inheritdoc cref="ForWindows" />
    [SupportedOSPlatform("macos")]
    internal static PlatformServices ForMac(AppFolders folders, IToastService toasts, string executablePath, out Exception? wakeProblem)
    {
        var startup = new MacStartup($"io.github.mukula1221.{folders.InstanceName}", executablePath, folders.StartupArgumentList, MacBundleId);
        var secrets = new MacSecretStore(folders.InstanceName);
        var wake = StartListening(out wakeProblem);
        var log = LogIn(folders);
        var launcher = new MacPluginLauncher(AppContext.BaseDirectory, folders.Data, log, TimeProvider.System);
        return new PlatformServices(secrets, toasts, startup, wake, launcher) { Log = log };
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    private static IWakeMonitor StartListening(out Exception? problem)
    {
        try
        {
            problem = null;
            return new WakeMonitor(TimeProvider.System);
        }
        catch (NetworkInformationException ex)
        {
            problem = ex;
            return new NoWakeMonitor();
        }
    }

    private static FileLog LogIn(AppFolders folders) => new(Path.Combine(folders.Data, "logs"), TimeProvider.System);

    private static void OpenInDefaultBrowser(Uri address)
    {
        // 交給作業系統決定用哪個瀏覽器。AbsoluteUri 已經把空白和引號編碼，不會被當成別的參數
        using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
    }

    private sealed class NoWakeMonitor : IWakeMonitor
    {
        public event Action? CameBack
        {
            add { }
            remove { }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>程式不能啟動。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。</summary>
public sealed class CannotStartException(string message, Exception innerException) : Exception(message, innerException);

/// <summary>
/// 主程式不含畫面的部分：讀設定和通知清單，把插件、通知中心、匯出匯入接在一起，並處理電腦醒來、存檔失敗和關閉。
/// </summary>
/// <remarks>
/// 錯誤記到 <see cref="Log"/>，不記通知的標題和內文。通知可能因此漏掉的問題放在 <see cref="ToastProblem"/>，常駐圖示和視窗都要顯示。
/// </remarks>
public sealed class AppServices : IAsyncDisposable
{
    private const string LogSource = "主程式";
    private const string StoreLogSource = "通知清單";

    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestClose = TimeSpan.FromSeconds(10);

    // 只帶版本，不帶任何個人資料
    private static readonly string UserAgent = $"DeskNotifier/{PluginManager.HostVersion.ToString(3)}";

    private readonly AppFolders _folders;
    private readonly PlatformServices _platform;
    private readonly TimeProvider _time;
    private readonly NotificationStore _store;
    private readonly bool _isFirstStart;
    private readonly object _gate = new();

    // 同時可能有好幾種問題，照這裡的順序顯示
    private readonly SortedDictionary<Problem, string> _problems = [];
    private ITimer? _saveTimer;
    private bool _isDisposed;

    /// <summary>讀取設定和通知清單，準備好插件管理。還不會載入插件，要呼叫 <see cref="Start"/>。</summary>
    /// <param name="folders">程式的資料夾。</param>
    /// <param name="platform">作業系統的功能。</param>
    /// <param name="time">所有的等待和時間都用這個。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="CannotStartException">
    /// 設定檔、plugins.json 或通知清單讀不到，或金鑰存不進去。不能用預設值繼續，不然會蓋掉原本的設定，所以要說明原因後結束程式。檔案都沒有變。
    /// </exception>
    public AppServices(AppFolders folders, PlatformServices platform, TimeProvider time)
        : this(folders, platform, time, SigningKeys.Trusted)
    {
    }

    /// <summary>測試用：換掉信任的簽章公鑰，才能驗測試自己簽的插件索引。</summary>
    internal AppServices(AppFolders folders, PlatformServices platform, TimeProvider time, IEnumerable<ReadOnlyMemory<byte>> signingKeys)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(time);

        _folders = folders;
        _platform = platform;
        _time = time;
        Log = platform.Log ?? new FileLog(Path.Combine(folders.Data, "logs"), time);

        var settingsFile = SettingsFile(folders);
        _isFirstStart = !File.Exists(settingsFile);
        Settings = Open(
            () =>
            {
                Directory.CreateDirectory(folders.Data);
                return new JsonStore<AppSettings>(settingsFile, AppSettings.Default);
            },
            reason => $"讀不到設定檔，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。\n\n{settingsFile}\n\n{reason}");
        if (Settings.WasBroken) Log.Write(LogSource, "設定檔壞掉了，已經改名留著，從預設的設定開始");

        // 在通知清單之前，讀不到的話什麼檔案都還沒建立
        var pluginList = Path.Combine(folders.Data, "plugins.json");
        Installer = Open(
            () => new PluginInstaller(folders.Data, folders.Plugins, Log),
            reason => $"讀不到已安裝的插件紀錄，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。\n\n{pluginList}\n\n{reason}");

        var storeFile = Path.Combine(folders.Data, "notifications.dat");
        _store = Open(
            () => new NotificationStore(storeFile, platform.Secrets, time),
            reason => $"讀不到通知清單，或加密用的金鑰存不進{SystemText.Current.SecretPlace}，所以沒有啟動。再啟動一次試試看。\n\n{storeFile}\n\n{reason}");
        if (_store.WasBroken) Log.Write(StoreLogSource, "通知清單壞掉了，或金鑰不見了，已經改名留著，從空的清單開始");

        // 插件、timer、關程式和背景存檔的執行緒都可能觸發。FileLog 和 ShowProblem 不會丟例外，在哪個執行緒呼叫都可以
        _store.SaveFailed += error =>
        {
            Log.Write(StoreLogSource, error);
            ShowProblem(Problem.NotSaved, "通知清單存不進去，詳細內容在 log");
        };
        _store.Saved += () => Solve(Problem.NotSaved);

        // 金鑰和通知清單是同一把，通知清單讀得到的話這裡也拿得到
        var contents = Open(
            () => new ContentStore(Path.Combine(folders.Data, "contents"), platform.Secrets, _store, Log),
            reason => $"加密用的金鑰存不進{SystemText.Current.SecretPlace}，所以沒有啟動。再啟動一次試試看。\n\n{reason}");
        Notifications = new NotificationCenter(_store, platform.Toasts, time, contents);
        Notifications.Failed += OnNotificationsFailed;
        Notifications.OpenRequested += OpenInBrowser;
        Notifications.HideContent = Settings.Current.HideToastContent;
        Settings.Changed += () => Notifications.HideContent = Settings.Current.HideToastContent;

        // 設定檔被改壞的話可能是 null
        Notifications.Rules = Settings.Current.ToastRules ?? ToastRules.None;
        Settings.Changed += () => Notifications.Rules = Settings.Current.ToastRules ?? ToastRules.None;
        Notifications.MutedConnections = MutedConnections(Settings.Current);
        Settings.Changed += () => Notifications.MutedConnections = MutedConnections(Settings.Current);

        Plugins = new PluginManager(Settings, platform.Secrets, Notifications, Log, folders.Data, time, platform.PluginLauncher);
        Downloader = new Downloader(time, UserAgent, platform.Network);
        var updatesFile = Path.Combine(folders.Data, PluginUpdates.StateFileName);
        Updates = Open(
            () => new PluginUpdates(folders.Data, folders.PluginReleases, signingKeys, PluginManager.HostVersion, Downloader, Installer, ChangeLock, Log, time),
            reason => $"讀不到插件更新的紀錄，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。\n\n{updatesFile}\n\n{reason}");

        if (platform.HostInstaller is { } hostInstaller)
        {
            var hostFile = Path.Combine(folders.Data, HostUpdates.StateFileName);
            HostUpdates = Open(
                () => new HostUpdates(folders.Data, folders.HostReleases, HostUpdatePolicy.ThisSystem, signingKeys, PluginManager.HostVersion, Downloader, hostInstaller, () => Settings.Current.AutoDownloadHostUpdates, Log, time),
                reason => $"讀不到主程式更新的紀錄，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。\n\n{hostFile}\n\n{reason}");
        }

        // 移除時拿掉那個插件的下載工作，不然下載好之後會把剛移除的插件裝回來
        Remover = new PluginRemover(Installer, Plugins, Log, ChangeLock) { Removing = Updates.Forget };
        Transfer = new SettingsTransfer(Settings, Plugins, platform.Secrets, ChangeLock);
    }

    // 數字小的排在前面。通知不能用最嚴重，使用者完全收不到
    private enum Problem
    {
        Unavailable,
        NotAllowed,
        NotShown,
        CenterFailed,
        NotSaved,
        NotWithdrawn,
        BrowserFailed,
    }

    /// <summary>從檔案安裝、移除、匯入設定、下載好的插件都要先拿到這個，同一時間只做一件。</summary>
    public PluginChangeLock ChangeLock { get; } = new();

    /// <summary>程式的設定。</summary>
    public JsonStore<AppSettings> Settings { get; }

    /// <summary>通知中心。</summary>
    public NotificationCenter Notifications { get; }

    /// <summary>插件管理。</summary>
    public PluginManager Plugins { get; }

    /// <summary>從插件檔安裝插件。按「安裝」只會排隊，<see cref="Start"/> 載入插件之前才換上去。</summary>
    public PluginInstaller Installer { get; }

    /// <summary>移除插件。設定、密碼和通知當場刪，插件的檔案 <see cref="Start"/> 載入插件之前才刪。</summary>
    public PluginRemover Remover { get; }

    /// <summary>匯出和匯入設定。</summary>
    public SettingsTransfer Transfer { get; }

    /// <summary>檢查插件有沒有新版，下載和安裝新版。</summary>
    public PluginUpdates Updates { get; }

    /// <summary>檢查主程式有沒有新版，下載新版。這一份不更新主程式時是 null，看 <see cref="PlatformServices.HostInstaller"/>。</summary>
    public HostUpdates? HostUpdates { get; }

    /// <summary>下載插件和主程式的更新，整個程式共用一個。</summary>
    internal Downloader Downloader { get; }

    /// <summary>程式的 log，放在資料夾裡的 logs。</summary>
    public FileLog Log { get; }

    /// <summary>開機啟動。使用者可以在程式外面改，要顯示時每次重新讀。</summary>
    public IStartupRegistration Startup => _platform.Startup;

    /// <summary>
    /// <see cref="Start"/> 打開或更新開機啟動時失敗了，原因記在 log。使用者之後在「設定」畫面自己設定成功，就變回 false。
    /// </summary>
    public bool StartupFailed { get; internal set; }

    /// <summary>啟動時通知清單壞掉了，或金鑰不見了。舊檔已經改名留著，清單是空的。設定檔壞掉的話看 <see cref="Settings"/> 的 <c>WasBroken</c>。</summary>
    public bool NotificationsWereBroken => _store.WasBroken;

    /// <summary>
    /// 系統通知、通知中心、通知清單或瀏覽器出了什麼問題，一行一種，沒有問題是 null。常駐圖示和視窗都要顯示，使用者才不會以為沒有新訊息。
    /// 同一種呼叫下一次成功時，那一行就拿掉。
    /// </summary>
    public string? ToastProblem
    {
        get
        {
            lock (_gate) return _problems.Count == 0 ? null : string.Join('\n', _problems.Values);
        }
    }

    /// <summary><see cref="ToastProblem"/> 變了。可能在任何執行緒上觸發，要更新畫面的話自己切換到畫面執行緒，而且不要同步等。</summary>
    public event Action? ToastProblemChanged;

    /// <summary>使用者要重新啟動程式，例如裝好插件之後。在呼叫 <see cref="RequestRestart"/> 的執行緒上觸發。</summary>
    public event Action? RestartRequested;

    /// <summary>觸發 <see cref="RestartRequested"/>。只負責通知，關掉程式和啟動新的一份由畫面那一層做。</summary>
    public void RequestRestart() => RestartRequested?.Invoke();

    /// <summary>使用者按了「重新啟動並更新」。在呼叫 <see cref="RequestHostUpdate"/> 的執行緒上觸發。</summary>
    public event Action? HostUpdateRequested;

    /// <summary>觸發 <see cref="HostUpdateRequested"/>。只負責通知，關掉程式、備份和換版本由畫面那一層和 <c>Program</c> 做。</summary>
    public void RequestHostUpdate() => HostUpdateRequested?.Invoke();

    /// <summary>「打開下載頁」：用瀏覽器打開主程式最新版的 GitHub Releases 頁面。</summary>
    public void OpenHostDownloadPage() => OpenInBrowser(HostReleases.DownloadPage(_folders.HostReleases));

    /// <summary>
    /// 一次系統通知的呼叫做完了。失敗的話記到 log，但是不記例外的訊息，因為裡面可能有通知的標題。
    /// 成功的話拿掉同一種呼叫之前的問題。接 <see cref="ToastWatch"/>。
    /// </summary>
    /// <param name="call">哪一種呼叫。</param>
    /// <param name="error">失敗的原因，成功是 null。</param>
    public void ReportToast(ToastCall call, Exception? error)
    {
        var problem = call == ToastCall.Show ? Problem.NotShown : Problem.NotWithdrawn;
        if (error is null)
        {
            Solve(problem);
            return;
        }

        Log.Write(LogSource, $"系統通知{(call == ToastCall.Show ? "跳不出來" : "收不回來")}。{ErrorText.WithoutMessages(error)}");
        ShowProblem(problem, call == ToastCall.Show ? "系統通知跳不出來" : "有通知收不回來，要到通知中心清掉");
    }

    /// <summary>系統通知不能用，例如作業系統不支援。<c>ToastService.IsAvailable</c> 是 false 時呼叫，之後不會恢復。</summary>
    public void ReportToastsUnavailable()
    {
        Log.Write(LogSource, "系統通知不能用");
        ShowProblem(Problem.Unavailable, "系統通知不能用");
    }

    /// <summary>
    /// 使用者有沒有在系統設定允許這支程式跳通知，macOS 才會問。沒有允許的話，通知都不會出現，只看得到清單，所以要讓使用者知道。
    /// </summary>
    /// <param name="allowed">有允許是 true，會拿掉之前的問題。</param>
    public void ReportToastPermission(bool allowed)
    {
        if (allowed)
        {
            Solve(Problem.NotAllowed);
            return;
        }

        // 使用者每次回到視窗都會看一次，log 只記第一次
        if (ShowProblem(Problem.NotAllowed, "系統設定沒有允許跳通知，請到系統設定的「通知」打開"))
            Log.Write(LogSource, "系統設定沒有允許跳通知");
    }

    /// <summary>
    /// 整理放插件的資料夾，再載入插件並啟動啟用的連線，開始處理電腦醒來和定時存檔。第一次執行時打開開機啟動。
    /// 有排隊的新版時先試新版，載入失敗時改用舊版，下次啟動不再試。列不出放插件的資料夾時，原因放進插件管理的 <c>Broken</c>。
    /// 在畫面執行緒呼叫一次。
    /// </summary>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public void Start()
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_isDisposed, this);

        var candidates = Installer.Prepare();
        var results = Plugins.LoadAll(candidates, Installer.PrepareProblems);
        Installer.Commit(results);

        // 移除的插件下次啟動就不在清單上，這時才刪掉它的沙箱
        _platform.PluginLauncher.ForgetExcept([.. results.Select(r => PluginManager.SandboxKey(r.Candidate))]);
        Updates.RecordLoadResults(results);
        Updates.Start();
        HostUpdates?.Start();

        // 換了新版的主程式可能要配新版的插件，不等平常的 2 分鐘。在背景抓，不拖慢啟動
        if (HostUpdates?.IsFirstStartOfNewVersion == true) _ = Updates.CheckAsync(byUser: false);
        Plugins.StartEnabled();

        // 插件開始連線之後才知道名稱，啟動時就到時間的提醒標題才有來源
        Notifications.StartReminders();
        _platform.Wake.CameBack += OnCameBack;

        // 通知清單上次寫失敗的話，沒有新通知就不會再寫，所以定時補寫
        lock (_gate) _saveTimer = _time.CreateTimer(_ => SavePending(), null, SaveInterval, SaveInterval);

        StartWithWindows();
    }

    /// <summary>
    /// 先把還沒存好的通知存進去，等插件和主程式更新的背景檢查和下載收尾，再停止插件。兩邊各最久等 10 秒，卡住也一樣。最後收掉通知中心，再存一次。可以重複呼叫。
    /// 不會等畫面執行緒，所以可以在畫面執行緒上同步等。
    /// </summary>
    /// <returns>關好時完成的 task。</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _saveTimer?.Dispose();
        }

        _platform.Wake.CameBack -= OnCameBack;
        Updates.Dispose();
        HostUpdates?.Dispose();

        // 登出或關機時，Windows 可能等不到插件停下來就結束程式
        _store.SavePending();
        await StopUpdatesAsync().ConfigureAwait(false);
        try
        {
            // PluginManager 自己最多等 10 秒，但是有別的呼叫正在等插件停下來的話，它要先等那一個，加起來會超過
            await Plugins.DisposeAsync().AsTask().WaitAsync(LongestClose, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Write(LogSource, "插件 10 秒內沒有停下來，不等了");
        }
        finally
        {
            try
            {
                Notifications.Dispose();
            }
            finally
            {
                // 插件停下來之前可能又送了通知
                _store.SavePending();
            }
        }
    }

    // 取消之前已經下載完的還會寫檔，等它寫完，不然關好之後還在寫
    private async Task StopUpdatesAsync()
    {
        try
        {
            await Task.WhenAll(Updates.StopAsync(), HostUpdates?.StopAsync() ?? Task.CompletedTask).WaitAsync(LongestClose, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Write(LogSource, "插件或主程式的更新 10 秒內沒有停下來，不等了");
        }
        catch (Exception ex)
        {
            Log.Write(LogSource, ex);
        }
        finally
        {
            Downloader.Dispose();
        }
    }

    /// <summary>
    /// 用瀏覽器打開內文裡的連結，呼叫的人已經問過使用者。只開 http 和 https，而且不能有帳號密碼，其他的記到 log。
    /// 打不開的話記到 log，並放進 <see cref="ToastProblem"/>。
    /// </summary>
    internal void OpenLink(Uri address)
    {
        if (!RichLinks.TryCreate(address.OriginalString, out var link))
        {
            Log.Write(LogSource, $"內文的連結不能打開（{address.Scheme}），沒有打開");
            return;
        }

        Browse(link);
    }

    /// <summary>用瀏覽器打開通知的網址。只開 https，其他的記到 log。打不開的話記到 log，並放進 <see cref="ToastProblem"/>。</summary>
    internal void OpenInBrowser(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            // 網址可能帶著帳號或訊息的代號，所以只記種類
            Log.Write(LogSource, $"不是 https 的網址（{address.Scheme}），沒有打開");
            return;
        }

        Browse(address);
    }

    private void Browse(Uri address)
    {
        try
        {
            _platform.OpenBrowser(address);
        }
        catch (Exception ex)
        {
            // 執行的是通知中心的事件。丟回去的話會被當成通知中心出錯，使用者看到的說明就不對
            Log.Write(LogSource, $"瀏覽器打不開。{ErrorText.WithoutMessages(ex)}");
            ShowProblem(Problem.BrowserFailed, "瀏覽器打不開，詳細內容在 log");
            return;
        }

        Solve(Problem.BrowserFailed);
    }

    /// <summary>設定檔的位置。沒有這個檔案代表這個資料夾從來沒有啟動過。</summary>
    internal static string SettingsFile(AppFolders folders) => Path.Combine(folders.Data, "settings.json");

    private static IReadOnlyCollection<string> MutedConnections(AppSettings settings) =>
        [.. settings.Connections.Where(c => c.MuteToasts).Select(c => c.ConnectionId)];

    private static T Open<T>(Func<T> open, Func<string, string> explain)
    {
        try
        {
            return open();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or CryptographicException or Win32Exception or SecurityException)
        {
            throw new CannotStartException(explain(ex.Message), ex);
        }
    }

    // 在 thread pool 上執行，丟出去的例外會讓程式結束
    private void OnCameBack()
    {
        try
        {
            Plugins.ReconnectAll();
        }
        catch (Exception ex)
        {
            Log.Write(LogSource, $"電腦醒來後重新連線失敗。{ErrorText.WithoutMessages(ex)}");
        }

        Updates.CameBack();
        HostUpdates?.CameBack();

        // 倒數不算睡眠的時間，不馬上看的話，睡眠時到時間的要再等最多 1 分鐘
        Notifications.StartReminders();
    }

    // 在 timer 的執行緒上執行，丟出去的例外會讓程式結束
    private void SavePending()
    {
        try
        {
            _store.SavePending();
        }
        catch (Exception ex)
        {
            Log.Write(StoreLogSource, $"補存通知清單失敗。{ErrorText.WithoutMessages(ex)}");
        }
    }

    // 執行的可能是插件、timer 或畫面執行緒，所以這裡不能丟例外
    private void OnNotificationsFailed(Exception error)
    {
        Log.Write(LogSource, $"通知中心出錯。{ErrorText.WithoutMessages(error)}");
        ShowProblem(Problem.CenterFailed, "通知中心出錯，可能漏掉新訊息");
    }

    // 已經在顯示一樣的，回傳 false
    private bool ShowProblem(Problem problem, string text)
    {
        lock (_gate)
        {
            if (_problems.TryGetValue(problem, out var shown) && shown == text) return false;
            _problems[problem] = text;
        }

        ToastProblemChanged?.Invoke();
        return true;
    }

    private void Solve(Problem problem)
    {
        lock (_gate)
        {
            if (!_problems.Remove(problem)) return;
        }

        ToastProblemChanged?.Invoke();
    }

    private void StartWithWindows()
    {
        try
        {
            if (_isFirstStart)
            {
                // 存下設定檔，下次啟動才知道不是第一次，不然使用者在工作管理員停用之後，每次啟動都會被打開
                Settings.Update(s => s);
                if (Settings.Current.StartWithSystem) _platform.Startup.Set(true);
            }
            else if (_platform.Startup.IsEnabled)
            {
                // 程式換了位置或換了資料夾參數，登記的就是舊的。只在開著時更新，Set(true) 會解除使用者在工作管理員的停用
                _platform.Startup.Set(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            Log.Write(LogSource, ex);
            StartupFailed = true;
        }
    }
}
