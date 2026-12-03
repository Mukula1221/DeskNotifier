using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using DeskNotifier.Probe.Mattermost;

namespace DeskNotifier.Probe.Tests;

public class MattermostClientTests
{
    private const string Ok = """{"status":"OK"}""";

    private readonly FakeHttpHandler _handler = new();
    private readonly MattermostClient _client;

    public MattermostClientTests() =>
        _client = new MattermostClient(new HttpClient(_handler), () => new ClientWebSocket());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FindServer_AddressWithTeamName_UsesRoot()
    {
        _handler.Json("/api/v4/system/ping", Ok);

        Assert.Equal(new Uri("https://chat.example.com/"), await _client.FindServerAsync(new Uri("https://chat.example.com/team-a"), Ct));
    }

    [Fact]
    public async Task FindServer_ServerInSubfolder_KeepsSubfolder()
    {
        _handler.Json("/mattermost/api/v4/system/ping", Ok);

        Assert.Equal(new Uri("https://example.com/mattermost/"), await _client.FindServerAsync(new Uri("https://example.com/mattermost/team-a"), Ct));
    }

    [Fact]
    public async Task FindServer_NotMattermost_IsExplained() =>
        await Assert.ThrowsAsync<InvalidDataException>(() => _client.FindServerAsync(new Uri("https://example.com/a/b"), Ct));

    [Fact]
    public async Task FindServer_Redirect_AsksForTheFinalAddress()
    {
        _handler.Json("/api/v4/system/ping", "{}", HttpStatusCode.PermanentRedirect);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _client.FindServerAsync(new Uri("https://old.example.com"), Ct));

        Assert.Contains("轉到別的地方", error.Message);
    }

    [Fact]
    public async Task HttpClient_DoesNotFollowRedirects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = RedirectOnceAsync(listener);
        using var http = MattermostClient.CreateHttpClient();

        using var response = await http.PostAsync($"http://127.0.0.1:{port}/", new StringContent("password"), Ct);

        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        await server;
    }

    [Fact]
    public async Task FindServer_RejectsHttp()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _client.FindServerAsync(new Uri("http://chat.example.com"), Ct));

        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task SignIn_Refused_TriesOnce()
    {
        await FindServer();
        _handler.Json("/api/v4/users/login", "{}", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<MattermostSignInException>(() => _client.SignInAsync("amy", "bad", Ct));

        Assert.Equal(1, _handler.CountOf("/api/v4/users/login"));
    }

    [Fact]
    public async Task AfterSignIn_RequestsCarryToken()
    {
        await FindServer();
        var user = await SignIn("system_user");
        _handler.Json("/api/v4/users/me/status", """{"status":"away"}""");

        Assert.Equal("away", await _client.GetStatusAsync(Ct));
        Assert.Equal(new MattermostUser("me1", "system_user"), user);
        Assert.Equal("Bearer t0ken", _handler.Requests[^1].Headers.Authorization!.ToString());
    }

    [Theory]
    [InlineData("true", "system_user system_user_access_token", true)]
    [InlineData("true", "system_user system_admin", true)]
    [InlineData("true", "system_user", false)]
    [InlineData("false", "system_user system_user_access_token", false)]
    public async Task CanCreateAccessToken(string serverSetting, string roles, bool expected)
    {
        await FindServer();
        var user = await SignIn(roles);
        _handler.Json("/api/v4/config/client", $$"""{"EnableUserAccessTokens":"{{serverSetting}}"}""");

        Assert.Equal(expected, await _client.CanCreateAccessTokenAsync(user, Ct));
    }

    [Fact]
    public async Task UnreadCount_IsReadFromThatChannel()
    {
        await FindServer();
        await SignIn("system_user");
        _handler.Json("/api/v4/users/me/channels/c1/unread", """{"msg_count":3,"mention_count":1}""");

        Assert.Equal(3, await _client.GetUnreadCountAsync("c1", Ct));
    }

    private static async Task RedirectOnceAsync(TcpListener listener)
    {
        using var tcp = await listener.AcceptTcpClientAsync(Ct);
        var buffer = new byte[4096];
        _ = await tcp.GetStream().ReadAsync(buffer, Ct);
        await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            "HTTP/1.1 308 Permanent Redirect\r\nLocation: https://elsewhere.invalid/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), Ct);
    }

    private async Task FindServer()
    {
        _handler.Json("/api/v4/system/ping", Ok);
        await _client.FindServerAsync(new Uri("https://chat.example.com"), Ct);
    }

    private async Task<MattermostUser> SignIn(string roles)
    {
        _handler.Json("/api/v4/users/login", $$"""{"id":"me1","roles":"{{roles}}"}""", token: "t0ken");
        return await _client.SignInAsync("amy", "ok", Ct);
    }
}
