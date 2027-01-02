using System.Runtime.Versioning;
using System.Security;
using DeskKit.Core.Storage;
using DeskNotifier.App.Updates;
using Microsoft.Win32;

namespace DeskNotifier.App.Removal;

/// <summary>
/// 讓使用者找得到移除視窗。每次啟動都要做：Velopack 安裝和每次更新時，都會把系統「安裝的應用程式」的指令寫回它自己的，
/// 也不會更新免安裝版外層的檔案。
/// </summary>
internal static class UninstallEntry
{
    private const string LogSource = "移除程式";

    /// <summary>
    /// 安裝版：系統的「解除安裝」改成打開移除視窗。給管理軟體用的安靜解除安裝不改，那時候沒有人在看畫面。
    /// 免安裝版：把移除程式放到外層的資料夾。做不到只寫 log，使用者還是可以從「設定」畫面移除。
    /// </summary>
    /// <param name="place">現在這一份。</param>
    /// <param name="places">登記的位置。</param>
    /// <param name="usesDefaultData">用預設的資料資料夾。換過的話不放外層的移除程式：直接點兩下不會帶參數，刪到的會是平常那一份的設定。</param>
    /// <param name="log">寫 log。</param>
    [SupportedOSPlatform("windows")]
    internal static void Ensure(RemovalPlace place, UninstallHook.Places places, bool usesDefaultData, FileLog log)
    {
        try
        {
            if (place.Kind == RemovalKind.Installed) ReplaceCommand(place, places);
            else if (place.Kind == RemovalKind.Portable && usesDefaultData) PutOutside(place);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            log.Write(LogSource, ex);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReplaceCommand(RemovalPlace place, UninstallHook.Places places)
    {
        var program = Path.Combine(place.Root, "current", ProgramRemoval.UninstallerName);
        if (places.UninstallKey is null || !File.Exists(program)) return;

        // 沒有這一筆代表不是安裝工具裝的，不能自己加一筆
        using var key = Registry.CurrentUser.OpenSubKey(places.UninstallKey, writable: true);
        if (key?.GetValue("InstallLocation") is not string root || !InstallPlace.IsInsideOrSame(root, place.Root)) return;

        var command = $"\"{program}\"";
        if (key.GetValue("UninstallString") as string != command) key.SetValue("UninstallString", command);
    }

    private static void PutOutside(RemovalPlace place)
    {
        var source = Path.Combine(place.Root, "current", "portable", ProgramRemoval.UninstallerName);
        if (!File.Exists(source)) return;

        var outside = Path.Combine(place.Root, ProgramRemoval.UninstallerName);
        var content = File.ReadAllBytes(source);
        if (!File.Exists(outside) || !File.ReadAllBytes(outside).AsSpan().SequenceEqual(content)) AtomicFile.Write(outside, content);
    }
}
