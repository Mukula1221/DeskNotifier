using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Core.Toasts;
using DeskKit.Platform;
using DeskNotifier.Core;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Transfer;

namespace DeskNotifier.App;

/// <summary>作業系統的功能。從外面傳進來，測試用假的，以後 macOS 換一組就好。</summary>
/// <param name="Secrets">存密碼和金鑰的地方。</param>
/// <param name="Toasts">跳系統通知的地方。</param>
/// <param name="Startup">開機啟動。</param>
/// <param name="Wake">電腦醒來或網路恢復時通知。<see cref="AppServices"/> 只訂閱，由建立的人負責 Dispose。</param>
public sealed record PlatformServices(ISecretStore Secrets, IToastService Toasts, IStartupRegistration Startup, IWakeMonitor Wake)
{
    /// <summary>用預設的瀏覽器打開網址。會丟例外的話，<see cref="AppServices"/> 記到 log 並讓使用者看得到。</summary>
    public Action<Uri> OpenBrowser { get; init; } = OpenInDefaultBrowser;

    private static void OpenInDefaultBrowser(Uri address)
    {
        // 交給作業系統決定用哪個瀏覽器。AbsoluteUri 已經把空白和引號編碼，不會被當成別的參數
        using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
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

    private readonly AppFolders _folders;
    private readonly PlatformServices _platform;
    private readonly TimeProvider _time;
    private readonly NotificationStore _store;
    private readonly object _gate = new();
    private ITimer? _saveTimer;
    private string? _toastProblem;
    private bool _isDisposed;

    /// <summary>讀取設定和通知清單，準備好插件管理。還不會載入插件，要呼叫 <see cref="Start"/>。</summary>
    /// <param name="folders">程式的資料夾。</param>
    /// <param name="platform">作業系統的功能。</param>
    /// <param name="time">所有的等待和時間都用這個。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="CannotStartException">
    /// 設定檔或通知清單讀不到，或金鑰存不進去。不能用預設值繼續，不然會蓋掉原本的設定，所以要說明原因後結束程式。檔案都沒有變。
    /// </exception>
    public AppServices(AppFolders folders, PlatformServices platform, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(time);

        _folders = folders;
        _platform = platform;
        _time = time;
        Log = new FileLog(Path.Combine(folders.Data, "logs"), time);

        var settingsFile = Path.Combine(folders.Data, "settings.json");
        Settings = Open(
            () =>
            {
                Directory.CreateDirectory(folders.Data);
                return new JsonStore<AppSettings>(settingsFile, AppSettings.Default);
            },
            reason => $"讀不到設定檔，所以沒有啟動。可能有別的程式正開著這個檔案，關掉之後再啟動一次。\n\n{settingsFile}\n\n{reason}");
        if (Settings.WasBroken) Log.Write(LogSource, "設定檔壞掉了，已經改名留著，從預設的設定開始");

        var storeFile = Path.Combine(folders.Data, "notifications.dat");
        _store = Open(
            () => new NotificationStore(storeFile, platform.Secrets, time),
            reason => $"讀不到通知清單，或加密用的金鑰存不進 Windows 認證管理員，所以沒有啟動。再啟動一次試試看。\n\n{storeFile}\n\n{reason}");
        if (_store.WasBroken) Log.Write(StoreLogSource, "通知清單壞掉了，或金鑰不見了，已經改名留著，從空的清單開始");

        // handler 丟例外的話會傳給插件，FileLog 不會丟例外
        _store.SaveFailed += error => Log.Write(StoreLogSource, error);

        Notifications = new NotificationCenter(_store, platform.Toasts, time);
        Notifications.Failed += OnNotificationsFailed;
        Notifications.OpenRequested += OpenInBrowser;
        Notifications.HideContent = Settings.Current.HideToastContent;
        Settings.Changed += () => Notifications.HideContent = Settings.Current.HideToastContent;

        Plugins = new PluginManager(Settings, platform.Secrets, Notifications, Log, folders.Data, time);
        Transfer = new SettingsTransfer(Settings, Plugins, platform.Secrets);
    }

    /// <summary>程式的設定。</summary>
    public JsonStore<AppSettings> Settings { get; }

    /// <summary>通知中心。</summary>
    public NotificationCenter Notifications { get; }

    /// <summary>插件管理。</summary>
    public PluginManager Plugins { get; }

    /// <summary>匯出和匯入設定。</summary>
    public SettingsTransfer Transfer { get; }

    /// <summary>程式的 log，放在資料夾裡的 logs。</summary>
    public FileLog Log { get; }

    /// <summary>系統通知不能用或跳不出來時的說明，沒有問題是 null。常駐圖示和視窗都要顯示，使用者才不會以為沒有新訊息。</summary>
    public string? ToastProblem
    {
        get
        {
            lock (_gate) return _toastProblem;
        }
    }

    /// <summary><see cref="ToastProblem"/> 變了。可能在任何執行緒上觸發，要更新畫面的話自己切換到畫面執行緒，而且不要同步等。</summary>
    public event Action? ToastProblemChanged;

    /// <summary>
    /// 系統通知跳不出來或不能用。接 <c>ToastService.Failed</c>，<c>IsAvailable</c> 是 false 時也呼叫。
    /// 記到 log，但是不記例外的訊息，因為裡面可能有通知的標題。
    /// </summary>
    /// <param name="error">發生的問題。</param>
    /// <exception cref="ArgumentNullException"><paramref name="error"/> 是 null。</exception>
    public void ReportToastProblem(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        Log.Write(LogSource, $"系統通知跳不出來。{WithoutMessages(error)}");
        ShowProblem("系統通知跳不出來，新訊息要打開視窗看");
    }

    /// <summary>
    /// 載入插件並啟動啟用的連線，開始處理電腦醒來和定時存檔。在畫面執行緒呼叫一次，因為插件的建構式可能會建立畫面物件。
    /// </summary>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="DisposeAsync"/>。</exception>
    public void Start()
    {
        lock (_gate) ObjectDisposedException.ThrowIf(_isDisposed, this);

        Plugins.LoadAll(_folders.Plugins);
        Plugins.StartEnabled();
        _platform.Wake.CameBack += Plugins.ReconnectAll;

        // 通知清單上次寫失敗的話，沒有新通知就不會再寫，所以定時補寫
        lock (_gate) _saveTimer = _time.CreateTimer(_ => _store.SavePending(), null, SaveInterval, SaveInterval);

        RefreshStartup();
    }

    /// <summary>
    /// 停止插件，最久等 10 秒，插件卡住也一樣。再收掉通知中心，把還沒存好的通知存進去。可以重複呼叫。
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

        _platform.Wake.CameBack -= Plugins.ReconnectAll;
        try
        {
            // PluginManager 自己最多等 10 秒，但是有別的呼叫正在等插件停下來的話，它要先等那一個，加起來會超過
            await Plugins.DisposeAsync().AsTask().WaitAsync(LongestClose, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Write(LogSource, "插件 10 秒內沒有停下來，不等了");
        }

        Notifications.Dispose();
        _store.SavePending();
    }

    /// <summary>用瀏覽器打開通知的網址。只開 https，其他的記到 log。</summary>
    internal void OpenInBrowser(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            // 網址可能帶著帳號或訊息的代號，所以只記種類
            Log.Write(LogSource, $"不是 https 的網址（{address.Scheme}），沒有打開");
            return;
        }

        _platform.OpenBrowser(address);
    }

    /// <summary>例外的型別、HResult 和呼叫堆疊，包含內層的例外，但是沒有訊息。訊息可能是外面來的文字，例如通知的標題。</summary>
    internal static string WithoutMessages(Exception error)
    {
        var text = new StringBuilder();
        for (Exception? current = error; current is not null; current = current.InnerException)
            text.Append($"{current.GetType().FullName}（0x{current.HResult:X8}）{Environment.NewLine}{current.StackTrace}{Environment.NewLine}");
        return text.ToString();
    }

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

    // 執行的可能是插件、timer 或畫面執行緒，所以這裡不能丟例外
    private void OnNotificationsFailed(Exception error)
    {
        Log.Write(LogSource, $"通知中心出錯。{WithoutMessages(error)}");
        ShowProblem("通知出了問題，可能漏掉新訊息，詳細內容在 log");
    }

    private void ShowProblem(string problem)
    {
        lock (_gate)
        {
            if (_toastProblem == problem) return;
            _toastProblem = problem;
        }

        ToastProblemChanged?.Invoke();
    }

    // 程式換了位置或換了資料夾參數，登記的就是舊的。只在開著時更新，Set(true) 會解除使用者在工作管理員的停用
    private void RefreshStartup()
    {
        try
        {
            if (_platform.Startup.IsEnabled) _platform.Startup.Set(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            Log.Write(LogSource, ex);
        }
    }
}
