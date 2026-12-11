using System.IO.Pipes;
using DeskNotifier.Core.Plugins.Remote;

namespace DeskNotifier.App.Plugins;

/// <summary>兩種插件啟動器共用的部分：插件執行程式的檔名和參數，以及等它連上通道。</summary>
internal static class PluginHostConnection
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>插件執行程式的檔名，和主程式放在同一個資料夾。</summary>
    public static string ProgramName => OperatingSystem.IsWindows() ? "DeskNotifier.PluginHost.exe" : "DeskNotifier.PluginHost";

    // macOS 的通道是暫存資料夾裡的 socket 檔，完整路徑最多 103 字，名稱要短
    /// <summary>每開一支插件執行程式就用一個新的通道名稱。</summary>
    public static string NewPipeName() => $"DN.{Guid.NewGuid():N}";

    /// <summary>插件執行程式的參數。</summary>
    public static string[] Arguments(string pipeName, PluginHostRequest request) =>
        ["--pipe", pipeName, "--folder", request.Folder, "--main", request.MainName];

    /// <summary>等插件執行程式連上通道。</summary>
    /// <param name="exited">插件執行程式結束時完成。還沒連上就結束的話不用等滿時限。</param>
    /// <exception cref="PluginSandboxException">還沒連上就結束了、10 秒內沒連上，或通道出錯。原因在 <see cref="Exception.InnerException"/>。</exception>
    public static async Task WaitAsync(NamedPipeServerStream pipe, Task<int> exited, TimeProvider time, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(Patience, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var connecting = pipe.WaitForConnectionAsync(both.Token);
        if (await Task.WhenAny(connecting, exited).ConfigureAwait(false) != connecting)
        {
            // 這裡自己取消的，等它結束就好，結果不用看
            await both.CancelAsync().ConfigureAwait(false);
            await connecting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw new PluginSandboxException(SandboxProblem.HostFailed, new IOException($"插件執行程式還沒連上就結束了，結束代碼 {exited.Result}。"));
        }

        try
        {
            await connecting.ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new PluginSandboxException(SandboxProblem.HostFailed, new TimeoutException($"插件執行程式 {Patience.TotalSeconds:0} 秒內沒有連上。", ex));
        }
        catch (IOException ex)
        {
            throw new PluginSandboxException(SandboxProblem.HostFailed, ex);
        }
    }
}
