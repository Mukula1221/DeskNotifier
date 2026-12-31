namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 下載通知裡的圖片。看過的留在記憶體，回上一則時不用再等，不會寫到電腦上，程式關掉就沒了。可以從任何執行緒呼叫，<c>load</c> 在呼叫 <see cref="LoadAsync"/> 的那個上面執行。
/// </summary>
/// <param name="load">真正去下載：連線、代號。沒有的話是 null。</param>
/// <param name="maxCachedBytes">最多留多少，超過丟掉最久沒看的。</param>
public sealed class MediaLoader(Func<string, string, CancellationToken, Task<LoadedImage?>> load, long maxCachedBytes = MediaLoader.MaxCachedBytes)
{
    /// <summary>記憶體裡最多留多少。全螢幕的截圖一張約 0.3 MB。</summary>
    public const long MaxCachedBytes = 64L * 1024 * 1024;

    // 一則有好幾張時同時下載幾張
    private const int MaxAtOnce = 3;

    private readonly SemaphoreSlim _room = new(MaxAtOnce);

    // 最後面的是最近看的
    private readonly LinkedList<((string ConnectionId, string Reference) Key, LoadedImage Image)> _recent = [];

    /// <summary>已經下載過的圖片。沒有的話是 null，要呼叫 <see cref="LoadAsync"/>。</summary>
    public LoadedImage? Find(string connectionId, string reference)
    {
        lock (_recent)
        {
            for (var node = _recent.First; node is not null; node = node.Next)
            {
                if (node.Value.Key != (connectionId, reference)) continue;
                _recent.Remove(node);
                _recent.AddLast(node);
                return node.Value.Image;
            }

            return null;
        }
    }

    /// <summary>下載一張圖片，看過的直接給。抓不到的不會記住，下次會再試。</summary>
    /// <returns>抓不到是 null。</returns>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    public async Task<LoadedImage?> LoadAsync(string connectionId, string reference, CancellationToken ct)
    {
        await _room.WaitAsync(ct);
        try
        {
            if (Find(connectionId, reference) is { } known) return known;
            if (await load(connectionId, reference, ct) is not { } image) return null;

            Remember((connectionId, reference), image);
            return image;
        }
        finally
        {
            _room.Release();
        }
    }

    private void Remember((string ConnectionId, string Reference) key, LoadedImage image)
    {
        lock (_recent)
        {
            _recent.AddLast((key, image));
            var total = _recent.Sum(r => (long)r.Image.Pixels.Packed.Length);
            while (total > maxCachedBytes && _recent.Count > 1)
            {
                total -= _recent.First!.Value.Image.Pixels.Packed.Length;
                _recent.RemoveFirst();
            }
        }
    }
}
