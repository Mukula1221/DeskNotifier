using System.Threading.Channels;
using DeskNotifier.PluginProtocol;

namespace DeskNotifier.PluginHost;

/// <summary>把插件下載的檔案送給主程式：圖片在這裡解開，只送像素。其他的切成一段一段原樣送。</summary>
internal sealed class FileSending(ChannelWriter<HostMessage> outbox) : IDisposable
{
    // 一張大圖解開要 200 MB，同時解好幾張會超過沙箱的記憶體上限
    private readonly SemaphoreSlim _decoding = new(1);

    // 還沒送出去的段落有上限，主程式收得慢的時候，插件寫入要等，檔案才不會整個堆在記憶體
    private readonly SemaphoreSlim _room = new(MediaLimits.MaxWaitingChunks);

    public void Dispose()
    {
        _decoding.Dispose();
        _room.Dispose();
    }

    /// <summary>一個 <see cref="FileChunk"/> 真的送出去了，可以再放一段。</summary>
    public void ChunkSent() => _room.Release();

    /// <param name="load">請插件把檔案寫到給的資料流。</param>
    /// <returns>送了就是 true。檔案不見了、太大，或不是看得懂的圖檔是 false。</returns>
    public async Task<bool> SendImageAsync(long requestId, Func<Stream, Task<bool>> load, CancellationToken ct)
    {
        using var file = new LimitedStream(MediaLimits.MaxImageBytes);
        try
        {
            if (!await load(file).WaitAsync(ct).ConfigureAwait(false)) return false;
        }
        catch (Exception) when (file.IsFull)
        {
            return false;
        }

        await _decoding.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ImageDecoder.Decode(file.Written) is not { } image) return false;
            outbox.TryWrite(new ImageLoaded(requestId, image.Pixels, image.Extension));
            return true;
        }
        finally
        {
            _decoding.Release();
        }
    }

    /// <param name="load">請插件把檔案寫到給的資料流。</param>
    /// <returns>送完就是 true。檔案不見了是 false。</returns>
    public async Task<bool> SendFileAsync(long requestId, Func<Stream, Task<bool>> load, CancellationToken ct)
    {
        await using var chunks = new ChunkStream(requestId, outbox, _room, ct);
        if (!await load(chunks).WaitAsync(ct).ConfigureAwait(false)) return false;
        await chunks.FinishAsync().ConfigureAwait(false);
        return true;
    }

    /// <summary>放在記憶體裡的檔案，超過上限就不收了。</summary>
    private sealed class LimitedStream(int limit) : MemoryStream
    {
        public bool IsFull { get; private set; }

        public ReadOnlySpan<byte> Written => GetBuffer().AsSpan(0, (int)Length);

        // 其他的寫法 MemoryStream 都會轉到這一個
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > limit)
            {
                IsFull = true;
                throw new IOException("檔案太大。");
            }

            base.Write(buffer, offset, count);
        }
    }

    /// <summary>寫進來的資料湊滿一段就送出去。</summary>
    private sealed class ChunkStream(long requestId, ChannelWriter<HostMessage> outbox, SemaphoreSlim room, CancellationToken stop) : Stream
    {
        private byte[] _chunk = new byte[MediaLimits.ChunkBytes];
        private int _used;
        private bool _isFinished;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => !_isFinished;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public async Task FinishAsync()
        {
            if (_used > 0) await SendAsync(stop).ConfigureAwait(false);
            _isFinished = true;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_isFinished, this);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, cancellationToken);
            while (buffer.Length > 0)
            {
                var part = Math.Min(buffer.Length, _chunk.Length - _used);
                buffer.Span[..part].CopyTo(_chunk.AsSpan(_used));
                (buffer, _used) = (buffer[part..], _used + part);
                if (_used == _chunk.Length) await SendAsync(both.Token).ConfigureAwait(false);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        // 有的函式庫只會同步寫入，例如 MailKit 解開附件的時候
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _isFinished = true;
            base.Dispose(disposing);
        }

        private async Task SendAsync(CancellationToken ct)
        {
            await room.WaitAsync(ct).ConfigureAwait(false);
            outbox.TryWrite(new FileChunk(requestId, _used == _chunk.Length ? _chunk : _chunk[.._used]));
            (_chunk, _used) = (new byte[MediaLimits.ChunkBytes], 0);
        }
    }
}
