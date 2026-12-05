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

namespace DeskNotifier.App;

internal sealed partial class App : Application
{
    private const string Title = "Desk Notifier";

    private static readonly object StartGate = new();
    private static App? _running;
    private static bool _startedAgain;

    private AppServices? _services;
    private Tray? _tray;
    private Window? _window;
    private Window? _errorWindow;

    /// <summary>不能啟動的原因，由 <see cref="Program"/> 在畫面準備好之前設定。有的話只顯示原因，關掉視窗就結束。</summary>
    public static string? StartProblem { get; set; }

    /// <summary>程式的資料夾，由 <see cref="Program"/> 在畫面準備好之前設定。</summary>
    public static AppFolders? Folders { get; set; }

    /// <summary>啟動時要不要打開視窗，由 <see cref="Program"/> 在畫面準備好之前設定。</summary>
    public static bool OpensWindow { get; set; }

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

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += OnUnhandledException;
            if (StartProblem is null && Folders is not null && OperatingSystem.IsWindows())
                Start(desktop, Folders);
            else
                ShowProblemAndExit(desktop, StartProblem ?? "macOS 版還沒開放");
        }

        base.OnFrameworkInitializationCompleted();
    }

    [SupportedOSPlatform("windows")]
    private void Start(IClassicDesktopStyleApplicationLifetime desktop, AppFolders folders)
    {
        // 關掉視窗之後還要常駐，只有選「結束」才結束
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 要在 Avalonia 啟動之後建立，太早的話系統通知不能用
        var toasts = new ToastService();
        var wake = new WakeMonitor(TimeProvider.System);
        var startup = new WindowsStartup(folders.InstanceName, Environment.ProcessPath!, folders.StartupArguments);
        var platform = new PlatformServices(new WindowsSecretStore(folders.InstanceName), toasts, startup, wake);

        AppServices services;
        try
        {
            services = new AppServices(folders, platform, TimeProvider.System);
        }
        catch (CannotStartException error)
        {
            wake.Dispose();
            ShowProblemAndExit(desktop, error.Message);
            return;
        }

        _services = services;

        // 通知跳不出來的時候，使用者要從圖示看得出來，不然會以為沒有新訊息
        toasts.Failed += services.ReportToastProblem;
        if (!toasts.IsAvailable) services.ReportToastProblem(new PlatformNotSupportedException("系統通知不能用。"));

        var tray = _tray = new Tray(this, ShowWindow, () => desktop.Shutdown());
        services.Notifications.Changed += UpdateTrayLater;
        services.Plugins.Changed += UpdateTrayLater;
        services.ToastProblemChanged += UpdateTrayLater;
        services.Notifications.ListRequested += () => Dispatcher.UIThread.Post(ShowWindow);

        // 選了「結束」之後才會到這裡。插件和通知中心不會等畫面執行緒，所以在這裡同步等不會卡死，最久 10 秒左右
        desktop.Exit += (_, _) =>
        {
            _tray = null;
            tray.Dispose();
            services.DisposeAsync().AsTask().Wait();
            wake.Dispose();
        };

        services.Start();
        UpdateTray();

        bool startedAgain;
        lock (StartGate)
        {
            _running = this;
            startedAgain = _startedAgain;
        }

        if (OpensWindow || startedAgain) ShowWindow();
    }

    // 事件可能在背景執行緒觸發。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    private void UpdateTrayLater() => Dispatcher.UIThread.Post(UpdateTray);

    private void UpdateTray()
    {
        if (_services is not { } services || _tray is not { } tray) return;

        var plugins = services.Plugins.Plugins.Select(p => (p.Info.Name, p.State)).ToList();
        tray.Show(TrayPresenter.Describe(services.Notifications.Unseen.Count, plugins, services.ToastProblem));
    }

    private void ShowWindow()
    {
        // 主視窗在之後的步驟加上，先用空白的視窗，常駐圖示和通知才有地方可以打開
        if (_window is null)
        {
            var window = _window = new Window { Title = Title, Width = 480, Height = 360 };
            window.Closed += (_, _) => _window = null;
            window.Show();
        }

        BringToFront(_window);
    }

    private void ShowProblemAndExit(IClassicDesktopStyleApplicationLifetime desktop, string problem)
    {
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.MainWindow = _window = CreateMessage(problem);

        // 使用者再啟動一次時把說明叫到前面，不然只會看到程式打不開
        lock (StartGate) _running = this;
    }

    // 不能安靜地關掉，使用者會以為只是沒有新訊息
    private void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var details = $"畫面執行緒沒有處理的例外。{AppServices.WithoutMessages(e.Exception)}";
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
