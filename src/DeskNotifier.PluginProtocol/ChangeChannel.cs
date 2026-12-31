using System.Threading.Channels;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginProtocol;

/// <summary>主程式和插件執行程式放 <see cref="ReadChange"/>、<see cref="TrashChange"/> 的通道，兩邊用一樣的上限。</summary>
public static class ChangeChannel
{
    /// <summary>最多放幾則。舊的插件從來不讀，滿了就丟最舊的，才不會一直佔記憶體。</summary>
    public const int Capacity = 1000;

    public static Channel<T> Create<T>() =>
        Channel.CreateBounded<T>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest });
}
