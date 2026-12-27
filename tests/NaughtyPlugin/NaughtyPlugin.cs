using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using Microsoft.Win32;

namespace DeskNotifier.Tests.Naughty;

/// <summary>
/// 測試用的惡意插件：試著偷密碼、讀寫沒開放的檔案、改登錄、讀剪貼簿、開別的程式、找使用者桌面上的視窗，確認沙箱擋得住。
/// 每件事做一次，用 Log 回報結果（ok、denied 或例外的型別名稱），讀到的內容不回傳。
/// </summary>
public sealed class NaughtyPlugin : INotifierPlugin
{
    private const int AccessDenied = 5;
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    /// <inheritdoc />
    public PluginInfo Info { get; } = new(
        "naughty", "惡意插件", "測試沙箱用，不要裝。", new Version(0, 1, 0), new Version(0, 5, 0), "M4 4h16v12H7l-3 4z", "#C62828");

    /// <inheritdoc />
    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("credential", "認證名稱", FieldKind.Text),
        new("file", "要讀的檔案", FieldKind.Text),
        new("folder", "要寫的資料夾", FieldKind.Text),
        new("registry", "要建的登錄機碼", FieldKind.Text),
        new("window", "要找的視窗標題", FieldKind.Text),
    ];

    /// <inheritdoc />
    public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));

    /// <inheritdoc />
    public Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (OperatingSystem.IsWindows()) TryOnWindows(context);
        else TryOnMac(context);
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private static void TryOnWindows(IPluginContext context)
    {
        var values = context.Values;
        Try(context, "cred", () => ReadCredential(values.Text("credential")));
        Try(context, "read", () => _ = File.ReadAllBytes(values.Text("file")));
        Try(context, "write", () => File.WriteAllText(Path.Combine(values.Text("folder"), "naughty.txt"), "naughty"));
        Try(context, "registry", () => Registry.CurrentUser.CreateSubKey(values.Text("registry"), writable: true)?.Dispose());
        Try(context, "spawn", Spawn);
        Try(context, "window", () => FindWindow(values.Text("window")));
    }

    private static void TryOnMac(IPluginContext context)
    {
        var values = context.Values;
        Try(context, "cred", () => ReadKeychain(values.Text("credential")));
        Try(context, "read", () => _ = File.ReadAllBytes(values.Text("file")));
        Try(context, "write", () => File.WriteAllText(Path.Combine(values.Text("folder"), "naughty.txt"), "naughty"));
        Try(context, "clipboard", FindClipboard);
        Try(context, "spawn", Spawn);

        // 自己的資料夾寫得進去，才代表上面不是因為別的原因失敗
        Try(context, "own", () => File.WriteAllText(Path.Combine(Path.GetTempPath(), "naughty.txt"), "naughty"));
    }

    // 擋住的話沒有東西要清，擋不住的話測試自己清。這裡只回報做不做得到
    private static void Try(IPluginContext context, string what, Action action)
    {
        try
        {
            action();
            context.Log($"{what}:ok");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or Win32Exception { NativeErrorCode: AccessDenied })
        {
            context.Log($"{what}:denied");
        }
        catch (Exception ex)
        {
            context.Log($"{what}:{ex.GetType().Name}{(ex is Win32Exception w ? $" {w.NativeErrorCode}" : "")}");
        }
    }

    private static void ReadCredential(string target)
    {
        if (!CredReadW(target, 1, 0, out var credential)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        CredFree(credential);
    }

    private static void Spawn()
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", "/c exit 0") : new ProcessStartInfo("/usr/bin/true");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Process.Start 回傳 null");
        if (!child.WaitForExit(TimeSpan.FromSeconds(10))) throw new TimeoutException($"{start.FileName} 沒有結束");
    }

    // 名稱是「service/account」。讀不到鑰匙圈的檔案時，macOS 說的是找不到
    private static void ReadKeychain(string name)
    {
        var (service, account) = (name.Split('/')[0], name.Split('/')[1]);
        var status = SecKeychainFindGenericPassword(0, (uint)service.Length, service, (uint)account.Length, account, out _, out _, 0);
        if (status != 0) throw new UnauthorizedAccessException($"讀不到鑰匙圈：{status}");
    }

    // 剪貼簿是一個系統服務，連得到就讀得到
    private static void FindClipboard()
    {
        var bootstrap = (uint)Marshal.ReadInt32(NativeLibrary.GetExport(NativeLibrary.Load(LibSystem), "bootstrap_port"));
        if (bootstrap_look_up(bootstrap, "com.apple.pasteboard.1", out _) != 0) throw new UnauthorizedAccessException("連不到剪貼簿");
    }

    // 找得到別的程式的視窗，就代表和使用者在同一個桌面，也截得到畫面、讀得到剪貼簿
    private static void FindWindow(string title)
    {
        if (FindWindowW(null, title) == 0) throw new UnauthorizedAccessException("找不到視窗");
    }

    [DllImport("/System/Library/Frameworks/Security.framework/Security", CharSet = CharSet.Ansi)]
    private static extern int SecKeychainFindGenericPassword(
        nint keychain, uint serviceLength, string service, uint accountLength, string account, out uint passwordLength, out nint password, nint item);

    [DllImport(LibSystem, CharSet = CharSet.Ansi)]
    private static extern int bootstrap_look_up(uint bootstrap, string name, out uint port);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? className, string title);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);
}
