using DeskKit.Updates;
using DeskNotifier.App.Plugins;
using DeskNotifier.Core;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.Removal;

/// <summary>認得出資料資料夾裡哪些是這個程式寫的。啟動參數可以把資料放到使用者選的資料夾，那裡可能還有別的檔案。</summary>
internal static class OwnData
{
    private static readonly string[] Names =
    [
        DataFiles.Settings, DataFiles.InstalledPlugins, DataFiles.Notifications, DataFiles.Contents, DataFiles.VideoPlayer, DataFiles.Checkpoints, DataFiles.Plugins,
        DataFiles.PluginDownloads, DataFiles.PendingImport, DataFiles.RestoreStartup, DataFiles.Logs, ManualSteps.FileName,
        PluginReleases.IndexFileName, PluginReleases.SignatureFileName, PluginUpdates.StateFileName, SandboxRecords.FileName, DataFiles.MacSandboxes,
        DataBackup.FolderName, HostDownloads.FolderName, HostUpdates.StateFileName,
        .. Enum.GetValues<HostSystem>().SelectMany(system => new[] { HostReleases.IndexFileName(system), HostReleases.SignatureFileName(system) }),
    ];

    /// <summary>這個檔案或資料夾是這個程式寫的。</summary>
    /// <param name="name">名稱，不含路徑。</param>
    internal static bool Contains(string name) => Names.Any(own => Is(name, own));

    // 壞掉的檔案改名成 settings.broken.json，寫到一半當機會留下 .settings.json.3f9a….tmp，看 DeskKit 的 BrokenFile 和 AtomicFile
    private static bool Is(string name, string own) =>
        name.Equals(own, StringComparison.OrdinalIgnoreCase)
        || name.Equals($"{Path.GetFileNameWithoutExtension(own)}.broken{Path.GetExtension(own)}", StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith($".{own}.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
}
