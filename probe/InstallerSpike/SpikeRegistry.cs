using System.Diagnostics;
using Microsoft.Win32;

namespace DeskNotifier.InstallerSpike;

// E5：登記和正式版同樣四處的測試值，解除安裝 hook 再清掉。名稱用 DeskNotifierSpike，不碰正式版的 DeskNotifier
internal static class SpikeRegistry
{
    private const string Name = "DeskNotifierSpike";
    private const string Clsid = "{6B0C2F7E-5A41-4C1B-9E3D-2F8A7C1D4B90}";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApproved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppUserModelId = @"Software\Classes\AppUserModelId\" + Name;
    private const string ClsidKey = @"Software\Classes\CLSID\" + Clsid;

    internal static void Register()
    {
        var exe = Environment.ProcessPath!;
        using (var run = Registry.CurrentUser.CreateSubKey(Run))
            run.SetValue(Name, $"\"{exe}\" --background");
        using (var approved = Registry.CurrentUser.CreateSubKey(StartupApproved))
            approved.SetValue(Name, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        using (var aumid = Registry.CurrentUser.CreateSubKey(AppUserModelId))
            aumid.SetValue("CustomActivator", Clsid);
        using (var server = Registry.CurrentUser.CreateSubKey(ClsidKey + @"\LocalServer32"))
            server.SetValue("", $"\"{exe}\"");
    }

    // 照設計第 15 節：一步失敗只記下來，接著做下一步
    internal static void CleanUp()
    {
        var watch = Stopwatch.StartNew();
        Step("Run", () => DeleteValue(Run));
        Step("StartupApproved", () => DeleteValue(StartupApproved));
        Step("CLSID", () => Registry.CurrentUser.DeleteSubKeyTree(ClsidKey, throwOnMissingSubKey: false));
        Step("AppUserModelId", () => Registry.CurrentUser.DeleteSubKeyTree(AppUserModelId, throwOnMissingSubKey: false));
        SpikeLog.Write("uninstall-hook", $"ms={watch.Elapsed.TotalMilliseconds:F1}");
    }

    private static void DeleteValue(string key)
    {
        using var opened = Registry.CurrentUser.OpenSubKey(key, writable: true);
        opened?.DeleteValue(Name, throwOnMissingValue: false);
    }

    private static void Step(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SpikeLog.Write("uninstall-hook", $"{what} 清不掉：{e.GetType().Name}: {e.Message}");
        }
    }
}
