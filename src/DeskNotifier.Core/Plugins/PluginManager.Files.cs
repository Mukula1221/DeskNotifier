using DeskKit.Forms;
using DeskNotifier.PluginProtocol;

namespace DeskNotifier.Core.Plugins;

public sealed partial class PluginManager
{
    private const string Gone = "這個插件已經移除";

    /// <summary>請插件下載通知裡的一張圖片，在沙箱裡解開。最多等 30 秒。在畫面執行緒上呼叫。</summary>
    /// <param name="connectionId">通知是哪一組連線的。停用的也可以。</param>
    /// <param name="reference">插件給的代號。</param>
    /// <param name="ct">使用者關掉那則通知時取消。</param>
    /// <returns>圖片。沒有的話 Problem 是給使用者看的原因。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    public async Task<(LoadedImage? Image, string? Problem)> LoadImageAsync(string connectionId, string reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var (call, problem) = PrepareStored(connectionId);
        if (call?.Entry.Plugin is not IImageLoader loader) return (null, problem ?? Gone);

        var (image, failure) = await PluginCall.RunAsync(
            async cancelled => await loader.LoadImageAsync(reference, await ReadyAsync(call, cancelled).ConfigureAwait(false), cancelled).ConfigureAwait(false),
            _time, _log, call.Entry.LogSource, ct).ConfigureAwait(false);
        return (image, failure ?? (image is null ? "檔案不見了，或不能顯示" : null));
    }

    /// <summary>請插件下載通知裡的一個檔案，邊下載邊寫。30 秒沒有新的資料就當成失敗。在畫面執行緒上呼叫。</summary>
    /// <param name="connectionId">通知是哪一組連線的。停用的也可以。</param>
    /// <param name="reference">插件給的代號。</param>
    /// <param name="destination">寫到哪裡，不會關掉。失敗或取消時可能已經寫了一部分。</param>
    /// <param name="ct">使用者取消下載時取消。</param>
    /// <returns>成功是 null，失敗是給使用者看的原因。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="IOException"><paramref name="destination"/> 寫不進去，丟的是寫入時的例外。</exception>
    public async Task<string?> LoadFileAsync(string connectionId, string reference, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(destination);
        var (call, problem) = PrepareStored(connectionId);
        if (call is null) return problem;

        using var stalled = new CancellationTokenSource(MediaLimits.StallTimeout, _time);
        await using var watched = new WatchedStream(destination, () => stalled.CancelAfter(MediaLimits.StallTimeout));
        var (found, failure) = await PluginCall.RunAsync(
            async cancelled => await call.Entry.Plugin.LoadFileAsync(reference, await ReadyAsync(call, cancelled).ConfigureAwait(false), watched, cancelled).ConfigureAwait(false),
            stalled.Token, _log, call.Entry.LogSource, ct).ConfigureAwait(false);
        if (watched.Problem is { } cannotWrite) throw cannotWrite;
        return failure ?? (found ? null : "檔案不見了，或沒有權限下載");
    }

    // 用存好的設定和密碼，畫面上正在改的不算
    private (CallToPlugin? Call, string? Problem) PrepareStored(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        if (_isDisposed || _plugins.FirstOrDefault(p => p.ConnectionId == connectionId) is not { } found || IsRemoving(found)) return (null, Gone);
        var call = PrepareCall(connectionId, found.Values, new Dictionary<string, string>(), skip: f => f.LoadsChoices);
        return call.Problem is null ? (call, null) : (null, call.Problem);
    }

    /// <summary>每寫一次就通知一次，並記住寫入失敗的原因。</summary>
    private sealed class WatchedStream(Stream inner, Action written) : Stream
    {
        public Exception? Problem { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            written();
            try
            {
                inner.Write(buffer);
            }
            catch (Exception ex)
            {
                Problem ??= ex;
                throw;
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
