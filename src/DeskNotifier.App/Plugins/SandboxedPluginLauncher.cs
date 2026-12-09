using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using DeskKit.Core.Storage;
using DeskKit.Platform.Sandbox;
using DeskNotifier.Core.Plugins.Remote;

namespace DeskNotifier.App.Plugins;

/// <summary>
/// 在 Windows 上把插件執行程式關進 AppContainer：每個插件一個 AppContainer，只讀得到主程式和自己的資料夾，只能連外網。
/// 建過的 AppContainer 記在資料資料夾的 <c>plugin-sandboxes.json</c>。
/// </summary>
/// <param name="instanceName">這一份 Desk Notifier 的名稱。正式版和開發用的分開，AppContainer 才不會混在一起。</param>
/// <param name="appFolder">主程式的資料夾，裡面有 <c>DeskNotifier.PluginHost.exe</c>。</param>
/// <param name="dataFolder">資料資料夾，記錄檔放這裡。</param>
[SupportedOSPlatform("windows")]
internal sealed class SandboxedPluginLauncher(string instanceName, string appFolder, string dataFolder, FileLog log, TimeProvider time)
    : IPluginProcessLauncher
{
    private const string LogSource = "插件沙箱";
    private const string HostProgram = "DeskNotifier.PluginHost.exe";
    private const ulong MemoryLimit = 512UL * 1024 * 1024;
    private static readonly TimeSpan ConnectPatience = TimeSpan.FromSeconds(10);

    // 只能連外網。公司內部的主機要再加 PrivateNetwork，等公司的主機測過再決定
    private static readonly SandboxCapability[] Capabilities = [SandboxCapability.InternetClient];

    // Windows 會把 AppContainer 裡的 TEMP、TMP 換成它自己資料夾底下的 Temp，傳了也會被蓋掉，所以不傳
    private static readonly Dictionary<string, string> NoEnvironmentChanges = [];

    private readonly Lazy<SandboxRecords?> _records = new(() => OpenRecords(dataFolder, log));

    /// <summary>AppContainer 的名稱：<c>{instanceName}.Plugin.{SHA-256(插件鍵) 的前 16 個小寫十六進位字}</c>。</summary>
    internal static string ContainerName(string instanceName, string pluginKey) =>
        $"{instanceName}.Plugin.{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pluginKey)))[..16]}";

    /// <summary>刪掉記錄裡的每個 AppContainer。解除安裝時用，刪不掉的寫進 log。</summary>
    internal static void DeleteAll(string dataFolder, FileLog? log)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        if (!File.Exists(Path.Combine(dataFolder, SandboxRecords.FileName))) return;
        var records = new SandboxRecords(dataFolder);
        foreach (var name in records.Containers.Keys) Forget(records, name, log);
    }

    public async Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var source = $"{LogSource} {request.PluginKey}";
        var name = ContainerName(instanceName, request.PluginKey);

        // 先記再建，建到一半程式結束的話，下次啟動也找得到它
        Remember(name, request.PluginKey);
        AppContainerSandbox sandbox;
        try
        {
            sandbox = AppContainerSandbox.CreateOrOpen(name, $"Desk Notifier 插件 {request.PluginKey}", Capabilities);
        }
        catch (Win32Exception ex)
        {
            throw Failed(source, SandboxProblem.NotAllowed, ex);
        }

        // 主程式更新後換了資料夾，新資料夾還沒開放，所以每次開之前都檢查
        try
        {
            sandbox.AllowRead(appFolder);
            sandbox.AllowRead(request.Folder);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw Failed(source, SandboxProblem.FolderAccess, ex);
        }

        var pipeName = $"DeskNotifier.{Guid.NewGuid():N}";
        NamedPipeServerStream pipe;
        try
        {
            pipe = sandbox.CreatePipe(pipeName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Failed(source, SandboxProblem.HostFailed, ex);
        }

        SandboxedProcess process;
        try
        {
            process = sandbox.Start(
                Path.Combine(appFolder, HostProgram), ["--pipe", pipeName, "--folder", request.Folder, "--main", request.MainName],
                NoEnvironmentChanges, new SandboxLimits(MemoryLimit));
        }
        catch (Win32Exception ex)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw Failed(source, SandboxProblem.HostFailed, ex);
        }

        try
        {
            await WaitForConnectionAsync(pipe, process, source, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            process.Kill();
            process.Dispose();
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new HostProcess(pipe, process);
    }

    public void ForgetExcept(IReadOnlyCollection<string> keepKeys)
    {
        ArgumentNullException.ThrowIfNull(keepKeys);
        if (_records.Value is not { } records) return;
        var keep = keepKeys.ToHashSet(StringComparer.Ordinal);
        foreach (var (name, key) in records.Containers)
        {
            if (!keep.Contains(key)) Forget(records, name, log);
        }
    }

    private static SandboxRecords? OpenRecords(string dataFolder, FileLog log)
    {
        try
        {
            return new SandboxRecords(dataFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 插件照樣能執行，只是移除插件之後它的 AppContainer 會留著
            log.Write(LogSource, ex);
            return null;
        }
    }

    // 刪不掉的留在記錄裡，下次啟動再試
    private static void Forget(SandboxRecords records, string name, FileLog? log)
    {
        try
        {
            AppContainerSandbox.Delete(name);
            records.Remove(name);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            log?.Write(LogSource, ex);
        }
    }

    private void Remember(string name, string pluginKey)
    {
        try
        {
            _records.Value?.Add(name, pluginKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 插件照樣能執行，只是移除插件之後它的 AppContainer 會留著
            log.Write(LogSource, ex);
        }
    }

    private async Task WaitForConnectionAsync(NamedPipeServerStream pipe, SandboxedProcess process, string source, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(ConnectPatience, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var connecting = pipe.WaitForConnectionAsync(both.Token);
        if (await Task.WhenAny(connecting, process.Exited).ConfigureAwait(false) != connecting)
        {
            // 這裡自己取消的，等它結束就好，結果不用看
            await both.CancelAsync().ConfigureAwait(false);
            await connecting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw Failed(source, SandboxProblem.HostFailed, new IOException($"插件執行程式還沒連上就結束了，結束代碼 {process.Exited.Result}。"));
        }

        try
        {
            await connecting.ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw Failed(source, SandboxProblem.HostFailed, new TimeoutException($"插件執行程式 {ConnectPatience.TotalSeconds:0} 秒內沒有連上。", ex));
        }
        catch (IOException ex)
        {
            throw Failed(source, SandboxProblem.HostFailed, ex);
        }
    }

    private PluginSandboxException Failed(string source, SandboxProblem problem, Exception error)
    {
        log.Write(source, error);
        return new PluginSandboxException(problem, error);
    }

    private sealed class HostProcess(NamedPipeServerStream pipe, SandboxedProcess process) : IPluginProcess
    {
        public Stream Stream => pipe;

        public Task<int> Exited => process.Exited;

        public void Kill() => process.Kill();

        public async ValueTask DisposeAsync()
        {
            // 程式還在結束的話，它的檔案還開著，插件資料夾和主程式資料夾都刪不掉
            if (!process.Exited.IsCompleted) process.Kill();
            await process.Exited.ConfigureAwait(false);
            await pipe.DisposeAsync().ConfigureAwait(false);
            process.Dispose();
        }
    }
}
