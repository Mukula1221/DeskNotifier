using System.Threading.Channels;

namespace DeskNotifier.PluginProtocol;

/// <summary>
/// 一次執行用的密碼。用瀏覽器登入的通行碼大約一小時失效，執行中換了新的，之後 <see cref="Read"/> 讀到的就是新的。可以從多個執行緒呼叫。
/// </summary>
/// <param name="secrets">欄位的 key 和密碼。</param>
public sealed class LatestSecrets(IReadOnlyDictionary<string, string> secrets)
{
    private readonly Channel<IReadOnlyDictionary<string, string>> _replaced =
        Channel.CreateBounded<IReadOnlyDictionary<string, string>>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    private volatile IReadOnlyDictionary<string, string> _current = secrets;

    /// <summary>換過的，只留最新的一份。主程式從這裡知道要交給插件執行程式。</summary>
    public ChannelReader<IReadOnlyDictionary<string, string>> Replaced => _replaced.Reader;

    /// <summary>現在的全部密碼。</summary>
    public IReadOnlyDictionary<string, string> Current => _current;

    /// <summary>讀出現在的密碼，沒有就是 null。</summary>
    public string? Read(string key) => _current.GetValueOrDefault(key);

    /// <summary>換成新的一份。</summary>
    public void Replace(IReadOnlyDictionary<string, string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        _current = secrets;
        _replaced.Writer.TryWrite(secrets);
    }
}
