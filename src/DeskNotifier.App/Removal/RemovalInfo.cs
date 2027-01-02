using System.Runtime.Versioning;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.Core.Text;
using DeskKit.UI;
using DeskNotifier.App.Updates;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins.Packages;
using Microsoft.Win32;

namespace DeskNotifier.App.Removal;

/// <summary>移除視窗要顯示的東西。只讀，不會動到使用者的檔案。</summary>
/// <param name="Connections">每一組連線的名稱，整理過。</param>
/// <param name="Appearance">使用者選的外觀。</param>
internal sealed record RemovalInfo(IReadOnlyList<string> Connections, Appearance Appearance)
{
    private const int MaxNameLength = 100;

    /// <summary>讀設定檔和已安裝的插件紀錄。沒有或壞掉的話用空的和預設的。</summary>
    /// <param name="folders">要移除的那一份的資料夾。</param>
    internal static RemovalInfo Read(AppFolders folders)
    {
        var settings = ReadCopy(Path.Combine(folders.Data, DataFiles.Settings), AppSettings.Default);
        var plugins = ReadCopy(Path.Combine(folders.Data, DataFiles.InstalledPlugins), InstalledPlugins.Empty).Plugins;
        return new([.. settings.Connections.Select(c => NameOf(c, plugins))], settings.Appearance);
    }

    /// <summary>這台電腦的另一份 Desk Notifier 在哪裡，例如同時有安裝版和免安裝版。兩份共用同一份設定。沒有是 null。</summary>
    /// <param name="place">要移除的那一份。</param>
    /// <param name="instanceName">看 <see cref="AppFolders.InstanceName"/>。</param>
    /// <param name="places">登記的位置。</param>
    [SupportedOSPlatform("windows")]
    internal static string? FindOtherCopy(RemovalPlace place, string instanceName, UninstallHook.Places places)
    {
        string? toast = null;

        // 只看點通知會啟動哪一支，回傳 false 就不會刪
        ToastRegistration.Remove(instanceName, program =>
        {
            toast = program;
            return false;
        }, places.ClassesKey);

        using var installed = places.UninstallKey is null ? null : Registry.CurrentUser.OpenSubKey(places.UninstallKey);
        RemovalPlace?[] found =
        [
            .. new[] { UninstallHook.StartupProgram(places.RunKey, instanceName), toast }.Select(program => Path.GetDirectoryName(program) is { Length: > 0 } folder ? RemovalPlace.Find(folder) : null),
            installed?.GetValue("InstallLocation") is string { Length: > 0 } root ? RemovalPlace.At(root) : null,
        ];
        return found.FirstOrDefault(other => other is not null && !InstallPlace.IsInsideOrSame(other.Root, place.Root))?.Root;
    }

    private static string NameOf(ConnectionSettings connection, IReadOnlyList<InstalledPlugin> plugins)
    {
        var name = connection.DisplayName ?? plugins.FirstOrDefault(p => p?.Id == connection.PluginId)?.Current?.Name;
        return DisplayText.Clean(name ?? connection.PluginId, MaxNameLength) is { Length: > 0 } shown ? shown : connection.PluginId;
    }

    // JsonStore 遇到壞掉的檔案會改名，所以讀複製出來的那一份
    private static T ReadCopy<T>(string path, T defaultValue)
        where T : class
    {
        var folder = Directory.CreateTempSubdirectory("DeskNotifier-");
        try
        {
            var copy = Path.Combine(folder.FullName, Path.GetFileName(path));
            File.Copy(path, copy);
            return new JsonStore<T>(copy, defaultValue).Current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return defaultValue;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
