using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using DeskKit.Core.Storage;
using DeskNotifier.Core.Plugins.Remote;

namespace DeskNotifier.App.Plugins;

/// <summary>兩種插件啟動器共用的部分：插件執行程式的檔名、參數和記憶體上限，等它連上通道，以及沙箱的名稱和錯誤。</summary>
internal static class PluginHostConnection
{
    /// <summary>兩種插件啟動器寫進 log 的來源。</summary>
    public const string LogSource = "插件沙箱";

    /// <summary>一支插件執行程式最多用多少記憶體。</summary>
    public const long MemoryLimit = 512L * 1024 * 1024;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>插件執行程式的檔名，和主程式放在同一個資料夾。</summary>
    public static string ProgramName => OperatingSystem.IsWindows() ? "DeskNotifier.PluginHost.exe" : "DeskNotifier.PluginHost";

    /// <summary>每開一支插件執行程式就用一個新的通道名稱。Windows 用，macOS 的名稱由沙箱決定。</summary>
    public static string NewPipeName() => $"DN.{Guid.NewGuid():N}";

    /// <summary>一個插件的沙箱用的短名稱：插件鍵的 SHA-256 前 16 個小寫十六進位字，插件鍵有什麼字都可以。改了的話，開過的沙箱會找不到。</summary>
    public static string ShortName(string pluginKey) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pluginKey)))[..16];

    /// <summary>把沙箱開不起來的原因寫進 log，換成呼叫的人看得懂的例外。</summary>
    public static PluginSandboxException Failed(FileLog log, PluginHostRequest request, SandboxProblem problem, Exception error)
    {
        log.Write(SourceOf(request), error);
        return new PluginSandboxException(problem, error);
    }

    /// <summary>一個插件的沙箱寫進 log 的來源。</summary>
    public static string SourceOf(PluginHostRequest request) => $"{LogSource} {request.PluginKey}";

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
