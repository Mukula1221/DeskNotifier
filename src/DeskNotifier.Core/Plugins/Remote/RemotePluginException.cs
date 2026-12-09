using DeskNotifier.PluginProtocol;

namespace DeskNotifier.Core.Plugins.Remote;

/// <summary>插件在插件執行程式裡丟了例外，或插件執行程式出了問題。</summary>
public sealed class RemotePluginException : Exception
{
    private readonly string? _details;

    /// <summary>從插件執行程式送來的錯誤建立。</summary>
    public RemotePluginException(RemoteError error)
        : base((error ?? throw new ArgumentNullException(nameof(error))).Message)
    {
        TypeName = error.TypeName;
        UsesNewerContract = error.UsesNewerContract;
        _details = error.Details;
    }

    internal RemotePluginException(string message, Exception? inner = null, string? details = null, bool usesNewerContract = false)
        : base(message, inner)
    {
        TypeName = typeof(RemotePluginException).FullName!;
        UsesNewerContract = usesNewerContract;
        _details = details;
    }

    /// <summary>插件丟的例外的型別名稱。</summary>
    public string TypeName { get; }

    /// <summary>插件用到這一版主程式沒有的型別或成員。</summary>
    public bool UsesNewerContract { get; }

    // 主程式這邊的呼叫堆疊沒有用，log 要看到的是插件執行程式那邊的完整內容
    public override string ToString() => _details ?? base.ToString();
}
