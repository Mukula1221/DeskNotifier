using DeskKit.Updates;

namespace DeskNotifier.App.Updates;

/// <summary>哪一份程式要自己更新主程式。</summary>
internal static class HostUpdatePolicy
{
    /// <summary>看哪一份主程式索引。兩個系統的安裝檔不一樣，各有一份。</summary>
    internal static HostSystem ThisSystem { get; } = OperatingSystem.IsMacOS() ? HostSystem.MacOS : HostSystem.Windows;

    /// <summary>
    /// 安裝版或 portable 版，而且用預設的資料資料夾。帶 <c>--data-folder</c> 試用的那一份不更新，
    /// 不然它換版本會連平常那一份一起換。<c>--host-releases</c> 不影響。
    /// </summary>
    /// <param name="isInstalled">Velopack 認得這一份，包含 portable 版。</param>
    /// <param name="folders">程式的資料夾。</param>
    internal static bool IsEnabled(bool isInstalled, AppFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return isInstalled && folders.IsDefaultData;
    }
}
