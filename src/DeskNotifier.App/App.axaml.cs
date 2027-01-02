using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using DeskKit.Platform;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskKit.Updates;
using DeskNotifier.App.Removal;
using DeskNotifier.App.Updates;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;
using DeskNotifier.Core;

namespace DeskNotifier.App;

internal sealed partial class App : Application
{
    internal const string NotSupported = "Desk Notifier 只有 Windows 版和 macOS 版。";

    private const string Title = "Desk Notifier";

    private static readonly object StartGate = new();
    private static readonly ExitChoice Choice = new();
    private static App? _running;
    private static bool _startedAgain;

    private AppServices? _services;
    private Tray? _tray;
    private IDisposable? _trayLook;
    private Window? _window;
    private Window? _errorWindow;
    private Action? _windowActivated;

    /// <summary>不能啟動的原因，由 <see cref="Program"/> 在畫面準備好之前設定。有的話只顯示原因，關掉視窗就結束。</summary>
    public static string? StartProblem { get; set; }

    /// <summary>程式的資料夾，由 <see cref="Program"/> 在畫面準備好之前設定。</summary>
    public static AppFolders? Folders { get; set; }

    /// <summary>啟動時要不要打開視窗，由 <see cref="Program"/> 在畫面準備好之前設定。</summary>
    public static bool OpensWindow { get; set; }

    /// <summary>用 Velopack 更新主程式的元件，由 <see cref="Program"/> 在畫面準備好之前設定。這一份不更新主程式時是 null。</summary>
    internal static VelopackHost? Host { get; set; }

    /// <summary>打開移除視窗，不啟動主程式。看 <see cref="RemovalProgram"/>。</summary>
    internal static Func<Window>? Removal { get; set; }

    /// <summary>Velopack 的 log，由 <see cref="Program"/> 在畫面準備好之前設定。<see cref="AppServices"/> 建好後改用它的 log。</summary>
    internal static VelopackLog? UpdateLog { get; set; }

    /// <summary>使用者要重新啟動。程式關好、<see cref="Program"/> 放掉 <see cref="SingleInstance"/> 之後，才啟動新的一份。</summary>
    public static bool RestartRequested => Choice.Restarts;

    /// <summary>使用者按了「重新啟動並更新」。程式關好、<see cref="Program"/> 放掉 <see cref="SingleInstance"/> 之後，才備份和換版本。</summary>
    public static bool UpdateRequested => Choice.Updates;

    /// <summary>
    /// 「重新啟動並更新」：記下要更新，走「結束」的流程關掉程式。和「重新啟動」「結束」幾乎同時按的時候，先開始的那一個算數。
    /// 可以從任何執行緒呼叫。
    /// </summary>
    public static void RequestUpdate()
    {
        // 要馬上記下來：等 Post 排到時，使用者可能已經按了「結束」
        if (!Choice.TryUpdate()) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
        });
    }

    /// <summary>使用者又啟動一次時呼叫，在背景執行緒。這時候可能還在啟動，那就記下來，啟動完再打開視窗。</summary>
    public static void ShowWindowFromAnotherStart()
    {
        App? app;
        lock (StartGate)
        {
            _startedAgain = true;
            app = _running;
        }

        if (app is not null) Dispatcher.UIThread.Post(app.ShowWindow);
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // macOS 啟動時就要有選單，晚一點才放的話不會出現
        if (OperatingSystem.IsMacOS()) NativeMenu.SetMenu(this, MacMenu.ForApp(this, ShowSettings, Quit));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += OnUnhandledException;
            if (OperatingSystem.IsMacOS()) FollowWindowsOnMac(desktop);
            if (StartProblem is null && Removal is { } removal)
                ShowOnly(desktop, removal());
            else if (StartProblem is null && Folders is not null && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
                Start(desktop, Folders);
            else
                ShowProblemAndExit(desktop, StartProblem ?? NotSupported);
        }

        base.OnFrameworkInitializationCompleted();
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    private void Start(IClassicDesktopStyleApplicationLifetime desktop, AppFolders folders)
    {
        // 關掉視窗之後還要常駐，只有選「結束」才結束
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 這裡丟出去的例外不會到 Dispatcher 的 UnhandledException，程式會什麼都沒說就消失
        try
        {
            StartServices(desktop, folders);
        }
        catch (Exception error)
        {
            LogStartFailure(folders, error);
            _tray?.Dispose();
            _tray = null;
            _trayLook?.Dispose();
            _trayLook = null;
            ShowProblemAndExit(desktop, "發生沒有預期的錯誤，詳細內容在 log。");
        }
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("macos")]
    private void StartServices(IClassicDesktopStyleApplicationLifetime desktop, AppFolders folders)
    {
        AppServices? services = null;

        // 要在 Avalonia 啟動之後建立，太早的話系統通知不能用。跳通知和收回成功或失敗，常駐圖示都要跟著變
        var toasts = new ToastService();
        var watch = new ToastWatch(toasts, toasts.IsAvailable, action => Dispatcher.UIThread.Post(action), (call, error) => services?.ReportToast(call, error));
        toasts.Failed += watch.OnFailed;
        // 從 bin 執行的開發版是 null，不能移除
        var place = RemovalPlace.Find(AppContext.BaseDirectory);
        var platform = PlatformServices.ForThisSystem(folders, watch, Environment.ProcessPath!, out var wakeProblem) with
        {
            HostInstaller = Host, OpenRemoval = place is null ? null : () => RemovalProgram.Open(place, folders),
        };

        // 移除程式會請這一份存檔並結束，走跟「結束」一樣的流程
        var quitRequest = place is null ? null : QuitRequest.Listen(folders.InstanceName, place.Root, () => Dispatcher.UIThread.Post(() => desktop.Shutdown()));

        // 選了「結束」或說明視窗關掉之後才會到這裡。插件和通知中心不會等畫面執行緒，所以在這裡同步等不會卡死，最久 10 秒左右
        desktop.Exit += (_, _) =>
        {
            quitRequest?.Dispose();
            Choice.MarkExiting();
            Close(platform.Wake);
        };

        try
        {
            services = new AppServices(folders, platform, TimeProvider.System);
        }
        catch (CannotStartException error)
        {
            ShowProblemAndExit(desktop, error.Message);
            return;
        }

        _services = services;
        if (OperatingSystem.IsWindows() && place is not null) UninstallEntry.Ensure(place, UninstallHook.Places.Windows, folders.IsDefaultData, services.Log);

        // 同一個資料夾有兩個 FileLog 同時寫的話，其中一筆會寫不進去
        UpdateLog?.Share(services.Log);
        if (services.HostUpdates is { } hostUpdates) Host?.Connect(hostUpdates);

        AppDomain.CurrentDomain.UnhandledException += (_, e) => services.Log.Write(
            "程式", $"沒有處理的例外，程式要結束了。{(e.ExceptionObject is Exception error ? ErrorText.WithoutMessages(error) : e.ExceptionObject.GetType().FullName)}");

        // 插件本來就會定時重試，只是醒來後要等比較久才連上，所以照樣啟動
        if (wakeProblem is not null)
            services.Log.Write("主程式", $"沒辦法知道電腦醒來或網路恢復，靠插件自己重試。{ErrorText.WithoutMessages(wakeProblem)}");

        // 通知跳不出來的時候，使用者要從圖示看得出來，不然會以為沒有新訊息
        if (!toasts.IsAvailable) services.ReportToastsUnavailable();
        else if (OperatingSystem.IsMacOS()) WatchToastPermission(toasts, services);

        // 關掉視窗之後 macOS 會把計時器放慢，新信會晚很多才跳
        if (OperatingSystem.IsMacOS()) MacApp.KeepTimersOnTime("定時檢查新信和新訊息");

        _tray = new Tray(this, ShowWindow, () => desktop.Shutdown(), RequestUpdate, () => services.Notifications.Pause(TimeSpan.FromHours(1)), services.Notifications.Resume);

        // 右鍵選單是 Avalonia 自己開的視窗，要另外跟著設定裡的外觀。選單項目的圖示是點陣圖，外觀或 Windows 的主題色變了要重畫
        _trayLook = TrayMenuLook.Follow(() => services.Settings.Current.Appearance);
        var trayColors = new QueuedUpdate(UpdateTrayColors);
        services.Settings.Changed += trayColors.Request;
        ActualThemeVariantChanged += (_, _) => trayColors.Request();
        if (PlatformSettings is { } system) system.ColorValuesChanged += (_, _) => trayColors.Request();
        UpdateTrayColors();

        // 走跟「結束」一樣的流程，插件和通知清單才會好好收掉。事件可能不在畫面執行緒上觸發。
        // 要馬上記下來：等 Post 排到時，使用者可能已經按了「結束」
        services.RestartRequested += () =>
        {
            if (Choice.TryRestart()) Dispatcher.UIThread.Post(() => desktop.Shutdown());
        };
        var trayState = new QueuedUpdate(UpdateTray);
        services.Notifications.Changed += trayState.Request;
        services.Notifications.PauseChanged += trayState.Request;
        services.Plugins.Changed += trayState.Request;
        services.ToastProblemChanged += trayState.Request;
        services.HostUpdateRequested += RequestUpdate;
        if (services.HostUpdates is { } updates) updates.Changed += trayState.Request;
        services.Notifications.ListRequested += () => Dispatcher.UIThread.Post(() => ShowWindow(page => page.ShowListOnRequest()));
        services.Notifications.ReadRequested += (connectionId, itemId) => Dispatcher.UIThread.Post(() => ShowWindow(page => page.ShowItem(connectionId, itemId)));
        services.Notifications.StatusRequested += connectionId => Dispatcher.UIThread.Post(() => ShowWindow(page => page.ShowConnection(connectionId)));

        // 已經打開時再點一次程式的圖示，macOS 不會啟動第二份，只通知正在執行的這一份
        if (this.TryGetFeature<IActivatableLifetime>() is { } activation)
        {
            activation.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen) ShowWindow();
            };
        }

        services.Start();
        UpdateTray();

        bool startedAgain;
        lock (StartGate)
        {
            _running = this;
            startedAgain = _startedAgain;
        }

        // 匯入設定時裝了缺的插件，重新啟動之後接著匯入，結果要看得到
        if (OpensWindow || startedAgain || services.PendingImport is not null) ShowWindow();
        if (services.PendingImport is { } pending && _window is MainWindow main) main.ContinueImport(pending);
    }

    // 啟動時問使用者能不能跳通知。之後跳不出來，或使用者回到視窗時再看一次，他可能剛到系統設定改過
    private void WatchToastPermission(ToastService toasts, AppServices services)
    {
        async void Check() => services.ReportToastPermission(await toasts.RequestPermissionAsync());

        toasts.Failed += _ => Check();
        _windowActivated += Check;
        Check();
    }

    // 視窗打開時才出現在 Dock 和 ⌘Tab。都關掉之後只留選單列的圖示，換使用者原本在用的程式到最前面
    [SupportedOSPlatform("macos")]
    private void FollowWindowsOnMac(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var activation = this.TryGetFeature<IActivatableLifetime>();
        var focus = new MacFocus(() => desktop.Windows.Any(w => w.IsVisible), GiveBack, TimeProvider.System);
        if (activation is not null)
        {
            activation.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Background) focus.OnActivated();
            };
        }

        Visual.IsVisibleProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            var isShown = window.IsVisible || desktop.Windows.Any(w => w.IsVisible);
            if (!isShown) GiveBack();
            MacApp.ShowInDock(isShown);
        });

        void GiveBack() => activation?.TryEnterBackground();
    }

    private void ShowSettings()
    {
        // 不能啟動時只有說明視窗，沒有設定可以看
        if (_services is not null) ShowWindow(page => page.ShowSettings());
    }

    private void Quit()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }

    // 每一步都要做到，前面失敗也一樣，不然常駐圖示會留在工作列，或 WakeMonitor 一直留在記憶體裡
    private void Close(IWakeMonitor wake)
    {
        var tray = _tray;
        _tray = null;
        try
        {
            tray?.Dispose();
            _trayLook?.Dispose();
            _trayLook = null;
        }
        catch (Exception error)
        {
            LogClosingFailure(error);
        }
        finally
        {
            try
            {
                _services?.DisposeAsync().AsTask().Wait();
            }
            catch (Exception error)
            {
                LogClosingFailure(error);
            }
            finally
            {
                wake.Dispose();
            }
        }
    }

    // 已經在結束了，再開錯誤視窗只會讓使用者以為沒有關掉，所以只記 log
    private void LogClosingFailure(Exception error)
    {
        var details = $"關閉時出錯。{ErrorText.WithoutMessages(error)}";
        if (_services is { } services) services.Log.Write("主程式", details);
        else Trace.WriteLine(details);
    }

    private void LogStartFailure(AppFolders folders, Exception error)
    {
        // 還沒有 AppServices 的話自己開 log。一個資料夾只能有一個 FileLog，所以有的時候要用它的
        var log = _services?.Log ?? folders.OpenLog(TimeProvider.System);
        log.Write("主程式", $"啟動失敗。{ErrorText.WithoutMessages(error)}");
    }

    private void UpdateTray()
    {
        if (_services is not { } services || _tray is not { } tray) return;

        var plugins = services.Plugins.Plugins.Select(p => (p.DisplayName, p.State)).ToList();
        tray.Show(TrayPresenter.Describe(services.Notifications.UnreadCount, plugins, services.ToastProblem));
        tray.ShowUpdate(HostUpdateLook.ForTray(services.HostUpdates?.Status));
        tray.ShowPause(services.Notifications.PausedUntil?.ToLocalTime());
    }

    private void UpdateTrayColors()
    {
        if (_services is not { } services || _tray is not { } tray) return;

        var colors = TrayMenuLook.ColorsFor(services.Settings.Current.Appearance);
        tray.UseColors(colors.Text, colors.Accent);
    }

    private void ShowWindow() => ShowWindow(null);

    /// <param name="choosePage">換到哪一頁。null 的話停在上次那一頁。</param>
    private void ShowWindow(Action<MainViewModel>? choosePage)
    {
        // 主視窗關掉只是收起來，同一個視窗留到程式結束，位置和大小才會跟上次一樣
        if (_window is null)
        {
            if (_services is not { } services) return;
            var window = _window = new MainWindow(services, TimeProvider.System, effects: true);
            window.Closed += (_, _) => _window = null;
            window.Activated += (_, _) => _windowActivated?.Invoke();
        }

        // 不能啟動時 _window 是說明視窗，沒有頁可以換
        if (_window is MainWindow main) choosePage?.Invoke(main.ViewModel);
        _window.Show();
        BringToFront(_window);
    }

    private void ShowProblemAndExit(IClassicDesktopStyleApplicationLifetime desktop, string problem) => ShowOnly(desktop, CreateMessage(problem));

    // 只有這一個視窗，關掉就結束
    private void ShowOnly(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.MainWindow = _window = window;

        // 使用者再啟動一次時叫到前面，不然只會看到程式打不開
        lock (StartGate) _running = this;
    }

    // 不能安靜地關掉，使用者會以為只是沒有新訊息
    private void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var details = $"畫面執行緒沒有處理的例外。{ErrorText.WithoutMessages(e.Exception)}";
        if (_services is { } services) services.Log.Write("畫面", details);
        else Trace.WriteLine(details);

        e.Handled = true;
        if (_errorWindow is null)
        {
            var window = _errorWindow = CreateMessage("發生沒有預期的錯誤，詳細內容在 log。");
            window.Closed += (_, _) => _errorWindow = null;
            window.Show();
        }

        BringToFront(_errorWindow);
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private static Window CreateMessage(string text) => new()
    {
        Title = Title,
        Width = 520,
        SizeToContent = SizeToContent.Height,
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 20) },
    };
}
