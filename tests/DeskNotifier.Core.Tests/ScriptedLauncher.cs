using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using DeskKit.Core.Messaging;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginProtocol;

namespace DeskNotifier.Core.Tests;

/// <summary>由測試扮演插件執行程式：可以送任何內容、不回答、自己結束。</summary>
internal sealed class ScriptedLauncher : IPluginProcessLauncher, IAsyncDisposable
{
    private readonly ConcurrentQueue<ScriptedHost> _ready = new();
    private readonly ConcurrentBag<ScriptedHost> _all = [];
    private int _started;

    public int Started => Volatile.Read(ref _started);

    public int Kills => _all.Sum(h => h.Kills);

    /// <summary>不是 null 的話，開插件執行程式時丟這個例外。</summary>
    public Exception? StartError { get; set; }

    /// <summary>準備好下一次要開的插件執行程式。開的時候不用等，測試的計時才準。</summary>
    public async Task<ScriptedHost> AddHostAsync()
    {
        var host = await ScriptedHost.CreateAsync();
        _all.Add(host);
        _ready.Enqueue(host);
        return host;
    }

    public Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)
    {
        Interlocked.Increment(ref _started);
        if (StartError is { } error) return Task.FromException<IPluginProcess>(error);
        return _ready.TryDequeue(out var host)
            ? Task.FromResult<IPluginProcess>(host)
            : Task.FromException<IPluginProcess>(new InvalidOperationException("測試沒有準備插件執行程式。"));
    }

    public void ForgetExcept(IReadOnlyCollection<string> keepKeys)
    {
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _all) await host.DisposeAsync();
    }
}

internal sealed class ScriptedHost : IPluginProcess
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly Stream _main;
    private readonly Stream _host;
    private readonly MessageChannel _channel;
    private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _kills;

    private ScriptedHost(Stream main, Stream host)
    {
        _main = main;
        _host = host;
        _channel = new MessageChannel(host, Protocol.MaxMessageBytes);
    }

    public Stream Stream => _main;

    public Task<int> Exited => _exited.Task;

    public int Kills => Volatile.Read(ref _kills);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ScriptedHost> CreateAsync()
    {
        var name = $"DeskNotifierTest.{Guid.NewGuid():N}";
        var main = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024);
        var host = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var waiting = main.WaitForConnectionAsync(Ct);
        await host.ConnectAsync(Ct);
        await waiting;
        return new ScriptedHost(main, host);
    }

    public Task SendAsync(HostMessage message) => _channel.SendAsync(Protocol.Write(message), Ct);

    /// <summary>不經過 <see cref="MessageChannel"/>，直接寫進資料流，不 flush。用來送主程式讀到就會結束插件執行程式的訊息，flush 時資料流可能已經關了。</summary>
    public async Task SendRawAsync(byte[] bytes)
    {
        await _host.WriteAsync(bytes, Ct);
    }

    /// <summary>送主程式讀到就會結束插件執行程式的訊息：加上長度，用 <see cref="SendRawAsync"/> 一次寫完。</summary>
    public Task SendLastAsync(HostMessage message) => SendLastAsync(Protocol.Write(message));

    /// <inheritdoc cref="SendLastAsync(HostMessage)"/>
    public Task SendLastAsync(byte[] message)
    {
        var framed = new byte[4 + message.Length];
        BinaryPrimitives.WriteInt32LittleEndian(framed, message.Length);
        message.CopyTo(framed, 4);
        return SendRawAsync(framed);
    }

    public async Task<T> NextAsync<T>() where T : MainMessage
    {
        var bytes = await _channel.ReceiveAsync(Ct).WaitAsync(Patience, Ct);
        Assert.NotNull(bytes);
        return Assert.IsType<T>(Protocol.ReadMain(bytes));
    }

    /// <summary>主程式關掉了連線的話回傳 true。</summary>
    public async Task<bool> IsClosedByMainAsync()
    {
        try
        {
            return await _channel.ReceiveAsync(Ct).WaitAsync(Patience, Ct) is null;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>插件執行程式自己結束，先有結束代碼，再斷線，和真的程式一樣。</summary>
    public void Exit(int code)
    {
        _exited.TrySetResult(code);
        _host.Dispose();
    }

    public void Kill()
    {
        Interlocked.Increment(ref _kills);
        Exit(1);
    }

    public async ValueTask DisposeAsync()
    {
        await _main.DisposeAsync();
        await _channel.DisposeAsync();
        _exited.TrySetResult(1);
    }
}
