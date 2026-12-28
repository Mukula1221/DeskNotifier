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

    /// <summary>最後一次 <see cref="ForgetExcept"/> 要留下的沙箱。</summary>
    public IReadOnlyCollection<string>? Kept { get; private set; }

    public async Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref _started);
        var name = $"DNTest.{Guid.NewGuid():N}";
        var main = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024);
        var host = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var waiting = main.WaitForConnectionAsync(ct);
        await host.ConnectAsync(ct);
        await waiting;
        var stop = new CancellationTokenSource();
        var session = Task.Run(() => HostSession.RunAsync(host, request.Folder, request.MainName, stop.Token), CancellationToken.None);

        // 真的程式被結束時馬上就沒了，不會等裡面卡住的插件
        var killed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new Process(main, host, Task.WhenAny(session, killed.Task).Unwrap(), kill: () =>
        {
            Interlocked.Increment(ref _kills);
            stop.Cancel();
            killed.TrySetResult(-1);
        });
    }

    public void ForgetExcept(IReadOnlyCollection<string> keepKeys) => Kept = keepKeys;

    private sealed class Process(Stream main, Stream host, Task<int> exited, Action kill) : IPluginProcess
    {
        public Stream Stream => main;

        public Task<int> Exited => exited;

        public void Kill()
        {
            kill();
            host.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            await main.DisposeAsync();
            await exited;
        }
    }
}
