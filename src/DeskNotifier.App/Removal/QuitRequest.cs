using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using DeskNotifier.App.Updates;
using Microsoft.Win32.SafeHandles;

namespace DeskNotifier.App.Removal;

/// <summary>
/// 移除程式之前，請開著的那一份存檔並結束。直接強制結束的話，還沒寫進硬碟的通知會不見。
/// Windows 用具名的 event，macOS 用 SIGTERM。
/// </summary>
internal static class QuitRequest
{
    private static readonly TimeSpan AskEvery = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LongestKill = TimeSpan.FromSeconds(5);

    /// <summary>主程式啟動後呼叫。有人要它結束時呼叫 <paramref name="quit"/>，只呼叫一次，在別的執行緒上。</summary>
    /// <param name="instanceName">這一份的名稱，看 <see cref="AppFolders.InstanceName"/>。安裝版和免安裝版一樣。</param>
    /// <param name="root">這一份裝在哪裡，<see cref="RemovalPlace.Root"/>。</param>
    /// <param name="quit">開始結束程式。</param>
    /// <returns>Dispose 之後不再聽。</returns>
    internal static IDisposable Listen(string instanceName, string root, Action quit)
    {
        var asked = 0;
        void Quit()
        {
            if (Interlocked.Exchange(ref asked, 1) == 0) quit();
        }

        if (OperatingSystem.IsWindows()) return new Listener([Open(ForInstance(instanceName)), Open(ForRoot(root))], Quit);
        return PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            // 不取消的話，系統會馬上結束程式，來不及存檔
            context.Cancel = true;
            Quit();
        });
    }

    /// <summary>請用這個名稱的那一份結束，不管裝在哪裡。不等。macOS 沒辦法只用名稱找，什麼都不做。</summary>
    /// <param name="instanceName">同 <see cref="Listen"/>。</param>
    internal static void Ask(string instanceName)
    {
        if (OperatingSystem.IsWindows()) Set(ForInstance(instanceName));
    }

    /// <summary>請這個資料夾裡的程式結束，等它們真的結束。時間到了還沒結束的就強制結束。</summary>
    /// <param name="root">同 <see cref="Listen"/>。</param>
    /// <param name="longest">最久等多久才強制結束。</param>
    /// <returns>都結束了。還有關不掉的是 false，這時候不能刪檔案。</returns>
    internal static bool CloseAll(string root, TimeSpan longest)
    {
        var running = ProcessesIn(root);
        try
        {
            var watch = Stopwatch.StartNew();
            while (running.Exists(p => !HasExited(p)) && watch.Elapsed < longest)
            {
                // 同一個資料夾可能開著好幾份（換過資料資料夾的），一次 Set 只叫得到一份，所以一直請到都結束
                if (OperatingSystem.IsWindows()) Set(ForRoot(root));
                else foreach (var process in running) _ = SendSignal(process.Id, Terminate);
                running.Find(p => !HasExited(p))?.WaitForExit(AskEvery);
            }

            foreach (var process in running.Where(p => !HasExited(p))) Kill(process);
        }
        finally
        {
            foreach (var process in running) process.Dispose();
        }

        // 等的時候又有新的打開，例如插件執行程式重新啟動
        var left = ProcessesIn(root);
        foreach (var process in left)
        {
            Kill(process);
            process.Dispose();
        }

        return left.Count == 0 || ProcessesIn(root).Count == 0;
    }

    private static List<Process> ProcessesIn(string root)
    {
        var found = new List<Process>();
        foreach (var process in Process.GetProcesses())
        {
            if (process.Id != Environment.ProcessId && PathOf(process) is { } path && InstallPlace.IsInsideOrSame(path, root)) found.Add(process);
            else process.Dispose();
        }

        return found;
    }

    // Process.MainModule 在 Windows 會列出每個程式的所有 DLL，全部看一次要好幾秒，所以直接問執行檔在哪裡
    private static string? PathOf(Process process)
    {
        if (!OperatingSystem.IsWindows()) return OtherCopy.PathOf(process);
        using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
        var path = new char[MaxPath];
        var length = path.Length;
        return !handle.IsInvalid && QueryFullProcessImageName(handle, 0, path, ref length) ? new string(path, 0, length) : null;
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return true;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(LongestKill);
        }
        // 剛好自己結束了，或是別的帳號的程式。還在的話，CloseAll 最後會再看一次
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or AggregateException)
        {
        }
    }

    // 名稱不能有反斜線，長度也有上限，所以用 hash
    private static string ForInstance(string instanceName) => NameFor("instance", instanceName);

    private static string ForRoot(string root) => NameFor("root", AppFolders.Comparable(root));

    private static string NameFor(string kind, string value) => $"DeskNotifier.Quit.{kind}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))}";

    // 預設的 NamedWaitHandleOptions 是只在這次登入、只給這個使用者
    [SupportedOSPlatform("windows")]
    private static EventWaitHandle Open(string name) => new(false, EventResetMode.AutoReset, name, new NamedWaitHandleOptions(), out _);

    [SupportedOSPlatform("windows")]
    private static void Set(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, new NamedWaitHandleOptions(), out var handle)) return;
        using (handle) handle.Set();
    }

    private const int Terminate = 15;
    private const uint QueryLimitedInformation = 0x1000;
    private const int MaxPath = 32768;

    [DllImport("kernel32", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] path, ref int length);

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int SendSignal(int processId, int signal);

    private sealed class Listener(EventWaitHandle[] handles, Action quit) : IDisposable
    {
        private readonly RegisteredWaitHandle[] _waits =
            [.. handles.Select(handle => ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => quit(), null, Timeout.Infinite, executeOnlyOnce: true))];

        public void Dispose()
        {
            foreach (var wait in _waits) wait.Unregister(null);
            foreach (var handle in handles) handle.Dispose();
        }
    }
}
