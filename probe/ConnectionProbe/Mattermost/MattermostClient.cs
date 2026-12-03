using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DeskNotifier.Probe.Mattermost;

public sealed class MattermostClient(HttpClient http, Func<ClientWebSocket> createSocket) : IMattermostClient
{
    private Uri? _server;
    private string? _token;

    private Uri Server => _server ?? throw new InvalidOperationException("要先呼叫 FindServerAsync");

    // 不跟著轉址，不然密碼會被送到使用者沒輸入過的網址
    public static HttpClient CreateHttpClient() =>
        new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public static ClientWebSocket CreateSocket()
    {
        // VPN 斷掉時連線不會馬上出錯，要靠定時確認才發現得了
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
        return socket;
    }

    public async Task<Uri> FindServerAsync(Uri address, CancellationToken ct)
    {
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("只接受 https 網址");
        }

        // 使用者通常貼瀏覽器的網址，後面會多一段團隊名稱，所以從最長的路徑往回試
        var isRedirected = false;
        var segments = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var count = segments.Length; count >= 0; count--)
        {
            var path = string.Concat(segments.Take(count).Select(s => s + "/"));
            var candidate = new Uri($"{address.GetLeftPart(UriPartial.Authority)}/{path}");
            using var response = await http.GetAsync(new Uri(candidate, "api/v4/system/ping"), ct);
            isRedirected |= (int)response.StatusCode is >= 300 and < 400;
            if (await IsMattermostAsync(response, ct))
            {
                _server = candidate;
                return candidate;
            }
        }

        throw new InvalidDataException(isRedirected
            ? "這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址"
            : "這個網址找不到 Mattermost");
    }

    public async Task<MattermostUser> SignInAsync(string account, string password, CancellationToken ct)
    {
        var body = new { login_id = account, password };
        using var response = await http.PostAsJsonAsync(new Uri(Server, "api/v4/users/login"), body, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new MattermostSignInException("登入被拒絕：帳號或密碼錯誤");
        }

        if (!response.IsSuccessStatusCode || !response.Headers.TryGetValues("Token", out var tokens))
        {
            throw new MattermostSignInException($"登入沒有成功（HTTP {(int)response.StatusCode}）");
        }

        _token = tokens.Single();
        var user = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return new MattermostUser(user.GetProperty("id").GetString()!, user.GetProperty("roles").GetString()!);
    }

    public async Task<bool> CanCreateAccessTokenAsync(MattermostUser user, CancellationToken ct)
    {
        var config = await GetAsync("api/v4/config/client?format=old", ct);
        var isEnabled = config.TryGetProperty("EnableUserAccessTokens", out var value) && value.GetString() == "true";
        var roles = user.Roles.Split(' ');
        return isEnabled && (roles.Contains("system_user_access_token") || roles.Contains("system_admin"));
    }

    public async Task<string> GetStatusAsync(CancellationToken ct) =>
        (await GetAsync("api/v4/users/me/status", ct)).GetProperty("status").GetString()!;

    public async Task<int> GetUnreadCountAsync(string channelId, CancellationToken ct) =>
        (await GetAsync($"api/v4/users/me/channels/{channelId}/unread", ct)).GetProperty("msg_count").GetInt32();

    public async IAsyncEnumerable<string> ListenAsync([EnumeratorCancellation] CancellationToken ct)
    {
        using var socket = createSocket();

        var address = new UriBuilder(new Uri(Server, "api/v4/websocket")) { Scheme = Uri.UriSchemeWss }.Uri;
        await socket.ConnectAsync(address, ct);

        var challenge = new { seq = 1, action = "authentication_challenge", data = new { token = _token } };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(challenge);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);

        await foreach (var message in WebSocketText.ReadAsync(socket, ct))
        {
            yield return message;
        }
    }

    public async Task SignOutAsync(CancellationToken ct)
    {
        using var request = CreateRequest(HttpMethod.Post, "api/v4/users/logout");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        _token = null;
    }

    public ValueTask DisposeAsync()
    {
        http.Dispose();
        return ValueTask.CompletedTask;
    }

    private static async Task<bool> IsMattermostAsync(HttpResponseMessage response, CancellationToken ct)
    {
        // 路徑不對時，Mattermost 也會回 200，但內容是網頁
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return false;
        }

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("status", out var status)
            && status.ValueEquals("OK");
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        using var request = CreateRequest(HttpMethod.Get, path);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(Server, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }
}
