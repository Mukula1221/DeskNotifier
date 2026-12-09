using System.IO.Pipes;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginHost;

namespace DeskNotifier.Core.Tests;

/// <summary>在同一個程式裡跑插件執行程式的邏輯，不開沙箱。測試主程式這邊的行為用。</summary>
internal sealed class InProcessPluginLauncher : IPluginProcessLauncher
{
    private int _started;
    private int _kills;

    public int Started => Volatile.Read(ref _started);

    public int Kills => Volatile.Read(ref _kills);

    public async Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref _started);
        var name = $"DeskNotifierTest.{Guid.NewGuid():N}";
        var main = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024);
        var host = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var waiting = main.WaitForConnectionAsync(ct);
        await host.ConnectAsync(ct);
        await waiting;
        var stop = new CancellationTokenSource();
        var exited = Task.Run(() => HostSession.RunAsync(host, request.Folder, request.MainName, stop.Token), CancellationToken.None);
        return new Process(main, host, stop, exited, () => Interlocked.Increment(ref _kills));
    }

    public void ForgetExcept(IReadOnlyCollection<string> keepKeys)
    {
    }

    private sealed class Process(Stream main, Stream host, CancellationTokenSource stop, Task<int> exited, Action killed) : IPluginProcess
    {
        public Stream Stream => main;

        public Task<int> Exited => exited;

        public void Kill()
        {
            killed();
            stop.Cancel();
            host.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            await main.DisposeAsync();
            await exited;
            stop.Dispose();
        }
    }
}
