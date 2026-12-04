namespace DeskNotifier.PluginSdk;

/// <summary>
/// 連不到服務，或連線中斷。等一下再試可能就好了，所以主程式會自動重試。
/// 逾時、找不到主機、伺服器回傳 5xx 都用這個。執行到一半登入過期也是：下一次執行會重新登入，通常就好了。
/// </summary>
/// <param name="reason">
/// 給使用者看的原因，用白話寫，最好加上可以怎麼做，例如「連不到主機，請確認有沒有連上 VPN」。
/// 會顯示在畫面上，也會寫進 log，所以不能有密碼或 token。
/// </param>
/// <param name="inner">原本的例外，只寫進 log，給找問題的人看。一樣不能有密碼或 token。</param>
public sealed class PluginUnreachableException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>
/// 服務不接受帳號、密碼或 token。再試也沒用，還可能讓帳號被鎖住，所以主程式不會自動重試，會請使用者重新輸入。
/// 只在用使用者填的帳號密碼或 token 登入，服務明確說不對的時候才用。
/// 登入之後拿到的 session 或短期 token 過期不算，丟 <see cref="PluginUnreachableException"/>。不確定是不是密碼的問題，也用那一個。
/// </summary>
/// <param name="reason">
/// 給使用者看的原因，用白話寫，例如「帳號或密碼錯誤」。會顯示在畫面上，也會寫進 log，所以不能有密碼或 token。
/// </param>
/// <param name="inner">原本的例外，只寫進 log，給找問題的人看。一樣不能有密碼或 token。</param>
public sealed class PluginSignInException(string reason, Exception? inner = null) : Exception(reason, inner);
