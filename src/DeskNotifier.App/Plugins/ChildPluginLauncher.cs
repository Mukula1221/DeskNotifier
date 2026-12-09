using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using DeskNotifier.Core.Plugins.Remote;

namespace DeskNotifier.App.Plugins;

/// <summary>
/// 把插件執行程式當成一般的子程式開，不加沙箱。macOS 用：插件和主程式分開執行，插件當掉或卡住不會拖垮主程式，但擋不住惡意插件。
/// </summary>
/// <param name="appFolder">主程式的資料夾，裡面有插件執行程式。</param>
/// <param name="time">等插件執行程式連上的時限用這個時間。</param>
internal sealed class ChildPluginLauncher(string appFolder, TimeProvider time) : IPluginProcessLauncher
{
    // 只准同一個使用者的程式連，同一台電腦的其他使用者連不進來
    private const PipeOptions Options = PipeOptions.FirstPipeInstance | PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    public async Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pipeName = PluginHostConnection.NewPipeName();
        NamedPipeServerStream pipe;
        try
        {
            pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        }
        catch (IOException ex)
        {
            throw new PluginSandboxException(SandboxProblem.HostFailed, ex);
        }

        Process process;
        try
        {
            var start = new ProcessStartInfo(Path.Combine(appFolder, PluginHostConnection.ProgramName)) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in PluginHostConnection.Arguments(pipeName, request)) start.ArgumentList.Add(argument);
            process = Process.Start(start) ?? throw new InvalidOperationException("Process.Start 回傳 null。");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw new PluginSandboxException(SandboxProblem.HostFailed, ex);
        }

        var host = new HostProcess(pipe, process);
        try
        {
            await PluginHostConnection.WaitAsync(pipe, host.Exited, time, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return host;
    }

    // 沒有沙箱，沒有東西要刪
    public void ForgetExcept(IReadOnlyCollection<string> keepKeys) => ArgumentNullException.ThrowIfNull(keepKeys);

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
            // 程式正在結束時 Windows 會丟例外。等得到它結束就是要的結果，等不到才往上拋
            catch (Exception ex) when (ex is Win32Exception or AggregateException && _process.WaitForExit(KillPatience))
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            // 程式還在結束的話，它的檔案還開著，插件資料夾刪不掉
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
