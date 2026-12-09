using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginProtocol;

/// <summary>插件丟的例外屬於哪一種，主程式照這個決定狀態文字和要不要重試。</summary>
public enum ErrorKind
{
    /// <summary><see cref="PluginUnreachableException"/>：連不上服務。</summary>
    Unreachable,

    /// <summary><see cref="PluginSignInException"/>：登入失敗。</summary>
    SignIn,

    /// <summary>其他例外。</summary>
    Other,
}

/// <summary>插件在插件執行程式裡丟的例外。例外物件傳不過來，只傳主程式用得到的內容。</summary>
/// <param name="Kind">例外的種類。</param>
/// <param name="Message">例外的 <see cref="Exception.Message"/>。</param>
/// <param name="TypeName">例外的完整型別名稱，寫 log 用。</param>
/// <param name="Details">例外的 <see cref="Exception.ToString"/>，含呼叫堆疊，寫 log 用。</param>
/// <param name="UsesNewerContract">插件用到這一版主程式沒有的型別或成員。</param>
public sealed record RemoteError(ErrorKind Kind, string Message, string TypeName, string Details, bool UsesNewerContract)
{
    /// <summary>把例外換成可以傳的內容。讀例外的訊息時又丟例外的話，改用型別名稱，不會丟出去。</summary>
    public static RemoteError From(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var kind = error switch
        {
            PluginUnreachableException => ErrorKind.Unreachable,
            PluginSignInException => ErrorKind.SignIn,
            _ => ErrorKind.Other,
        };
        var typeName = error.GetType().FullName ?? error.GetType().Name;
        return new RemoteError(kind, TryRead(() => error.Message) ?? typeName, typeName, TryRead(error.ToString) ?? typeName, Protocol.UsesNewerContract(error));
    }

    // 插件的例外可以覆寫 Message 和 ToString，讀的時候可能又丟例外。插件執行程式要把錯誤送回主程式，不能在這裡停下來
    private static string? TryRead(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>插件載入不了的原因屬於哪一種。</summary>
public enum LoadErrorKind
{
    /// <summary>DeskKit 的 <c>PluginLoadException</c>：找不到檔案、型別不對、建構式丟例外這類。</summary>
    PluginLoad,

    /// <summary>插件說明檔寫的主程式名稱不對。</summary>
    BadMainName,

    /// <summary>其他例外。</summary>
    Other,
}

/// <summary>插件載入不了。主程式用這些內容重建原本的例外，狀態文字才會和插件在主程式裡載入時一樣。</summary>
/// <param name="Kind">原因的種類。</param>
/// <param name="FolderName">插件資料夾的名稱。</param>
/// <param name="Reason"><c>PluginLoadException</c> 的原因。</param>
/// <param name="Detail"><c>PluginLoadException</c> 的細節，沒有就是 null。</param>
/// <param name="ThrownByPlugin">是插件自己的程式碼丟的，不是載入的過程出錯。</param>
/// <param name="Message">例外的 <see cref="Exception.Message"/>。</param>
/// <param name="Details">例外的 <see cref="Exception.ToString"/>，寫 log 用。</param>
/// <param name="UsesNewerContract">插件用到這一版主程式沒有的型別或成員。</param>
public sealed record LoadError(
    LoadErrorKind Kind, string FolderName, string Reason, string? Detail, bool ThrownByPlugin, string Message, string Details, bool UsesNewerContract);
