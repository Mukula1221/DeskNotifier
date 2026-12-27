using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using DeskKit.Core.Storage;
using DeskKit.Platform.Sandbox;
using DeskNotifier.Core.Plugins.Remote;

namespace DeskNotifier.App.Plugins;

/// <summary>
/// 在 macOS 上把插件執行程式關進沙箱：只讀得到主程式和插件的資料夾，只寫得進自己的資料夾，讀不到使用者的檔案和鑰匙圈。
/// 每個插件自己的資料夾放在資料資料夾的 <c>plugin-sandboxes</c>。
/// </summary>
/// <param name="appFolder">主程式的資料夾，裡面有 <c>DeskNotifier.PluginHost</c>。</param>
/// <param name="dataFolder">資料資料夾。</param>
/// <param name="log">沙箱開不起來的原因寫在這裡。</param>
/// <param name="time">等插件執行程式連上的時限用這個時間。</param>
[SupportedOSPlatform("macos")]
internal sealed class MacPluginLauncher(string appFolder, string dataFolder, FileLog log, TimeProvider time) : IPluginProcessLauncher
{
    private const string LogSource = "插件沙箱";
    private const string Sandboxes = "plugin-sandboxes";
    private const long MemoryLimit = 512L * 1024 * 1024;

    private static readonly Dictionary<string, string> NoEnvironmentChanges = [];

    /// <summary>一個插件自己的資料夾。名稱是插件鍵的 SHA-256 前 16 個小寫十六進位字，插件鍵有什麼字都可以。</summary>
    internal static string FolderOf(string dataFolder, string pluginKey) =>
        Path.Combine(dataFolder, Sandboxes, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pluginKey)))[..16]);

    public async Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var source = $"{LogSource} {request.PluginKey}";
        SeatbeltSandbox sandbox;
        try
        {
            sandbox = new SeatbeltSandbox(FolderOf(dataFolder, request.PluginKey));
            sandbox.AllowRead(appFolder);
            sandbox.AllowRead(request.Folder);
            if (SharedRuntime() is { } runtime) sandbox.AllowRead(runtime);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw Failed(source, SandboxProblem.FolderAccess, ex);
        }

        NamedPipeServerStream pipe;
        string pipeName;
        try
        {
            pipe = sandbox.CreatePipe(out pipeName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw Failed(source, SandboxProblem.HostFailed, ex);
        }

        Process process;
        try
        {
            process = sandbox.Start(
                Path.Combine(appFolder, PluginHostConnection.ProgramName), PluginHostConnection.Arguments(pipeName, request), NoEnvironmentChanges, MemoryLimit);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);

            // Win32Exception 是 sandbox-exec 開不起來。這時候不能改成不關沙箱
            throw Failed(source, ex is Win32Exception ? SandboxProblem.NotAllowed : SandboxProblem.HostFailed, ex);
        }

        var host = new HostProcess(pipe, process);
        try
        {
            await PluginHostConnection.WaitAsync(pipe, host.Exited, time, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (ex is PluginSandboxException { InnerException: { } reason }) log.Write(source, reason);
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return host;
    }

    public void ForgetExcept(IReadOnlyCollection<string> keepKeys)
    {
        ArgumentNullException.ThrowIfNull(keepKeys);
        var keep = keepKeys.Select(key => FolderOf(dataFolder, key)).ToHashSet(StringComparer.Ordinal);
        try
        {
            var all = Path.Combine(dataFolder, Sandboxes);
            if (!Directory.Exists(all)) return;
            foreach (var folder in Directory.GetDirectories(all).Where(folder => !keep.Contains(folder))) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 插件照樣能用，只是移除的插件留下了自己的檔案。下次啟動再試
            log.Write(LogSource, ex);
        }
    }

    // 安裝版自己帶著 .NET，就在主程式的資料夾裡。開發時用電腦上的 .NET，整個 .NET 的資料夾都要開放，不然插件執行程式開不起來
    private string? SharedRuntime()
    {
        var runtime = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
        return string.Equals(runtime, Path.TrimEndingDirectorySeparator(appFolder), StringComparison.Ordinal) ? null : Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
    }

    private PluginSandboxException Failed(string source, SandboxProblem problem, Exception error)
    {
        log.Write(source, error);
        return new PluginSandboxException(problem, error);
    }

    private sealed class HostProcess : IPluginProcess
    {
        private static readonly TimeSpan KillPatience = TimeSpan.FromSeconds(5);

        private readonly NamedPipeServerStream _pipe;
        private readonly Process _process;

        public HostProcess(NamedPipeServerStream pipe, Process process)
        {
            _pipe = pipe;
            _process = process;
            Exited = ExitCodeAsync(process);
        }

        public Stream Stream => _pipe;

        public Task<int> Exited { get; }

        public void Kill()
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            // 程式正在結束時可能丟例外。等得到它結束就是要的結果，等不到才往上拋
            catch (Exception ex) when (ex is Win32Exception or AggregateException && _process.WaitForExit(KillPatience))
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!Exited.IsCompleted) Kill();
            await Exited.ConfigureAwait(false);
            await _pipe.DisposeAsync().ConfigureAwait(false);
            _process.Dispose();
        }

        private static async Task<int> ExitCodeAsync(Process process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
    }
}
