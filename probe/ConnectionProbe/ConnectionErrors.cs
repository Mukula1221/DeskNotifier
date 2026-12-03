using System.Net.Sockets;
using System.Net.WebSockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using TlsException = System.Security.Authentication.AuthenticationException;

namespace DeskNotifier.Probe;

public static class ConnectionErrors
{
    // 不認得的例外回傳 null，呼叫端要往上拋，才不會把程式的 bug 當成連線問題
    public static string? Describe(Exception ex) => ex switch
    {
        AuthenticationException => "登入被拒絕：帳號或密碼錯誤，或管理員沒有開放",
        // MailKit 把加密連線建立期間的所有失敗都包成 SslHandshakeException，要看裡面才知道是不是憑證
        TlsException or SslHandshakeException { InnerException: TlsException }
            or HttpRequestException { InnerException: TlsException } => "主機的憑證有問題",
        ImapCommandException => "主機拒絕了這個要求",
        HttpRequestException { StatusCode: { } status } => $"主機拒絕了要求（HTTP {(int)status}）",
        SocketException or IOException or TimeoutException or HttpRequestException or WebSocketException
            or SslHandshakeException or ProtocolException or TaskCanceledException { InnerException: TimeoutException }
            => "連不到主機，請確認有沒有連上公司網路或 VPN",
        _ => null,
    };
}
