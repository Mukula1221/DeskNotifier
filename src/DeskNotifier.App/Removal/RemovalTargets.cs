using DeskNotifier.App.Updates;

namespace DeskNotifier.App.Removal;

/// <summary>移除程式時，程式和資料以外的東西放在哪裡，和等多久。測試換成假的，才不會動到這台電腦真的登記。</summary>
/// <param name="Registry">開機啟動和通知的登記。macOS 是 null。</param>
/// <param name="ToastSettingsKey">系統「通知」設定裡每支程式的開關，在 HKCU 底下。macOS 不用。</param>
/// <param name="InstallerFiles">安裝工具留下的檔案和資料夾，例如 log。兩份 Desk Notifier 共用。</param>
/// <param name="SystemFiles">系統替這個程式記的檔案，完整移除才刪。</param>
/// <param name="StartupFile">開機啟動的設定檔。Windows 用 registry，是 null。</param>
internal sealed record RemovalTargets(UninstallHook.Places? Registry, string ToastSettingsKey, IReadOnlyList<string> InstallerFiles, IReadOnlyList<string> SystemFiles, string? StartupFile)
{
    /// <summary>請開著的程式結束後，最久等多久。程式自己收尾最久 20 秒。</summary>
    internal TimeSpan LongestClose { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>檔案剛好被防毒或剛結束的程式拿著時，最久再試多久。</summary>
    internal TimeSpan LongestRetry { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>安裝工具解除安裝最久等多久。</summary>
    internal TimeSpan LongestUninstall { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>這個系統真正的位置。</summary>
    /// <param name="instanceName">看 <see cref="AppFolders.InstanceName"/>。</param>
    internal static RemovalTargets ForThisSystem(string instanceName)
    {
        const string toasts = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (OperatingSystem.IsWindows()) return new(UninstallHook.Places.Windows, toasts, [Path.Combine(local, "velopack", $"velopack_{PackageId}.log")], [], null);

        var library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library");
        const string bundle = PlatformServices.MacBundleId;
        string[] installer =
        [
            Path.Combine(library, "Caches", "velopack", PackageId), Path.Combine(library, "Logs", $"velopack_{PackageId}.log"),

            // 用安裝檔裝、選「只為我安裝」時的安裝紀錄
            Path.Combine(library, "Receipts", $"{bundle}.plist"), Path.Combine(library, "Receipts", $"{bundle}.bom"),
        ];
        return new(null, toasts, installer, [Path.Combine(library, "Preferences", $"{bundle}.plist")], Path.Combine(library, "LaunchAgents", $"{PlatformServices.MacStartupLabel(instanceName)}.plist"));
    }

    private static string PackageId => Core.Updates.DeskNotifierReleases.PackageId;
}
