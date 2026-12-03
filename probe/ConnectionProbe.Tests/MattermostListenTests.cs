using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeskNotifier.Probe.Mattermost;

namespace DeskNotifier.Probe.Tests;

// 用本機的假 Mattermost 確認即時連線的網址、登入訊息和收訊息
public sealed class MattermostListenTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _listener.Stop();

    [Fact]
    public async Task Listen_SignsInWithToken_AndReturnsEvents()
    {
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var server = ServeOneClientAsync(staysSilent: false);
        await using var client = await CreateSignedInClientAsync(port);

        var events = await client.ListenAsync(Ct).ToListAsync(Ct);

        var (requestLine, challenge) = await server;
        using var json = JsonDocument.Parse(challenge);
        Assert.Equal("GET /mattermost/api/v4/websocket HTTP/1.1", requestLine);
        Assert.Equal("authentication_challenge", json.RootElement.GetProperty("action").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("seq").GetInt32());
        Assert.Equal("t0ken", json.RootElement.GetProperty("data").GetProperty("token").GetString());
        Assert.Equal(["""{"event":"hello"}"""], events);
    }

    [Fact]
    public async Task ServerThatStopsAnswering_IsALostConnection()
    {
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var server = ServeOneClientAsync(staysSilent: true);
        await using var client = await CreateSignedInClientAsync(port);

        await Assert.ThrowsAsync<WebSocketException>(async () => await client.ListenAsync(Ct).ToListAsync(Ct));

        await server;
    }

    private static async Task<MattermostClient> CreateSignedInClientAsync(int port)
    {
        var handler = new FakeHttpHandler()
            .Json("/mattermost/api/v4/system/ping", """{"status":"OK"}""")
            .Json("/mattermost/api/v4/users/login", """{"id":"me1","roles":"system_user"}""", token: "t0ken");
        var client = new MattermostClient(new HttpClient(handler), () =>
        {
            var socket = new ClientWebSocket();
            socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            socket.Options.KeepAliveInterval = TimeSpan.FromMilliseconds(200);
            socket.Options.KeepAliveTimeout = TimeSpan.FromMilliseconds(200);
            return socket;
        });
        await client.FindServerAsync(new Uri($"https://127.0.0.1:{port}/mattermost"), Ct);
        await client.SignInAsync("amy", "ok", Ct);
        return client;
    }

    private async Task<(string RequestLine, string Challenge)> ServeOneClientAsync(bool staysSilent)
    {
        using var tcp = await _listener.AcceptTcpClientAsync(Ct);
        await using var tls = new SslStream(tcp.GetStream());
        using var certificate = TestCertificate.Create();
        await tls.AuthenticateAsServerAsync(certificate);

        var headers = await ReadHeadersAsync(tls);
        var key = headers.Single(h => h.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim();
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await tls.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), Ct);

        using var socket = WebSocket.CreateFromStream(tls, new WebSocketCreationOptions { IsServer = true });
        var buffer = new byte[4096];
        var received = await socket.ReceiveAsync(buffer, Ct);
        await socket.SendAsync(Encoding.UTF8.GetBytes("""{"event":"hello"}"""), WebSocketMessageType.Text, true, Ct);
        if (staysSilent)
        {
            // 不讀取就不會回應連線確認，跟 VPN 斷掉一樣
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            return (headers[0], "");
        }

        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, Ct);
        return (headers[0], Encoding.UTF8.GetString(buffer, 0, received.Count));
    }

    private static async Task<string[]> ReadHeadersAsync(Stream stream)
    {
        var text = new StringBuilder();
        var one = new byte[1];
        while (!text.ToString().EndsWith("\r\n\r\n"))
        {
            await stream.ReadExactlyAsync(one, Ct);
            text.Append((char)one[0]);
        }

        return text.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }
}
