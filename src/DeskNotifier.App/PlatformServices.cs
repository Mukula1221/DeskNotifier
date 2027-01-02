using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using DeskKit.Core.Secrets;
using DeskKit.Core.SignIn;
using DeskKit.Core.Storage;
using DeskKit.Core.Toasts;
using DeskKit.Platform;
using DeskKit.Updates;
using DeskNotifier.App.Plugins;
using DeskNotifier.App.Views;
using DeskNotifier.Core.Plugins.Remote;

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

    /// <summary>macOS 開機啟動的名稱，也是設定檔的檔名。</summary>
    internal static string MacStartupLabel(string instanceName) => $"io.github.mukula1221.{instanceName}";

    /// <summary>用預設的瀏覽器打開網址。丟例外的話，<see cref="AppServices"/> 記到 log 並讓使用者看得到。</summary>
    public Action<Uri> OpenBrowser { get; init; } = OpenInDefaultBrowser;

    /// <summary>下載插件更新送出請求的 handler，測試時換掉網路用。null 的話用系統的 proxy 設定連網路。交給 <see cref="AppServices"/> 後由它 Dispose。</summary>
    public HttpMessageHandler? Network { get; init; }

    /// <summary>建立用瀏覽器登入某個服務的元件，測試時換掉換通行碼的網站用。null 就是用系統的網路。</summary>
    internal Func<SignInService, BrowserSignIn>? SignIn { get; init; }

    /// <summary>建立播影片的元件，參數是元件放自己檔案的資料夾。</summary>
    internal Func<string, IVideoPlayer> CreateVideoPlayer { get; init; } = folder => new WebVideoPlayer(folder);

    /// <summary>準備主程式新版的元件。null 代表這一份不更新主程式，例如從 <c>bin</c> 執行的開發版或帶 <c>--data-folder</c> 的那一份。</summary>
    public IHostInstaller? HostInstaller { get; init; }

    /// <summary>打開移除視窗。null 代表這一份不能移除，例如從 <c>bin</c> 執行的開發版。</summary>
    public Action? OpenRemoval { get; init; }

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
        var log = folders.OpenLog(TimeProvider.System);
        var launcher = new SandboxedPluginLauncher(folders.InstanceName, AppContext.BaseDirectory, folders.Data, log, TimeProvider.System);
        return new PlatformServices(secrets, toasts, startup, wake, launcher) { Log = log };
    }

    /// <summary>macOS 的系統功能。名稱都用 <see cref="AppFolders.InstanceName"/>，開機啟動帶著換過的資料夾。</summary>
    /// <inheritdoc cref="ForWindows" />
    [SupportedOSPlatform("macos")]
    internal static PlatformServices ForMac(AppFolders folders, IToastService toasts, string executablePath, out Exception? wakeProblem)
    {
        var startup = new MacStartup(MacStartupLabel(folders.InstanceName), executablePath, folders.StartupArgumentList, MacBundleId);
        var secrets = new MacSecretStore(folders.InstanceName);
        var wake = StartListening(out wakeProblem);
        var log = folders.OpenLog(TimeProvider.System);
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
