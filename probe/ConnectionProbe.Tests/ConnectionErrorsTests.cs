using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using MailKit.Net.Imap;
using MailKit.Security;
using TlsException = System.Security.Authentication.AuthenticationException;

namespace DeskNotifier.Probe.Tests;

public class ConnectionErrorsTests
{
    private const string Refused = "登入被拒絕：帳號或密碼錯誤，或管理員沒有開放";
    private const string BadCertificate = "主機的憑證有問題";
    private const string Unreachable = "連不到主機，請確認有沒有連上公司網路或 VPN";

    public static TheoryData<Exception, string?> Cases => new()
    {
        { new AuthenticationException("x"), Refused },
        { new SslHandshakeException("x", new TlsException("x")), BadCertificate },
        { new SslHandshakeException("x", new IOException("x")), Unreachable },
        { new SslHandshakeException("x", new TimeoutException("x")), Unreachable },
        { new ImapCommandException(ImapCommandResponse.No, "x"), "主機拒絕了這個要求" },
        { new TlsException("x"), BadCertificate },
        { new HttpRequestException("x", new TlsException("x")), BadCertificate },
        { new SocketException(), Unreachable },
        { new IOException("x"), Unreachable },
        { new TimeoutException("x"), Unreachable },
        { new HttpRequestException("x"), Unreachable },
        { new WebSocketException("x"), Unreachable },
        { new ImapProtocolException("disconnected"), Unreachable },
        { new TaskCanceledException("x", new TimeoutException("x")), Unreachable },
        { new HttpRequestException("x", null, HttpStatusCode.Forbidden), "主機拒絕了要求（HTTP 403）" },
        { new TaskCanceledException("使用者取消"), null },
        { new InvalidOperationException("x"), null },
    };

    [Theory]
    [MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
    public void Describe_ExplainsKnownErrorsOnly(Exception error, string? expected) =>
        Assert.Equal(expected, ConnectionErrors.Describe(error));
}
