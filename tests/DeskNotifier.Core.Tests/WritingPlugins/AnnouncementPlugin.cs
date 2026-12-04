using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace Announcements;

public sealed class AnnouncementPlugin : PollingNotifierPlugin
{
    private readonly HttpClient _http;

    // 主程式用這一個建立插件，一定要是公開的，而且沒有參數。
    // 不跟著轉址，token 才不會被送到別的伺服器
    public AnnouncementPlugin() : this(new HttpClientHandler { AllowAutoRedirect = false }, TimeProvider.System)
    {
    }

    // 測試用這一個，換成假的伺服器和假的時間。
    // 伺服器一直不回應，或回傳很大的內容，都不能拖垮主程式
    public AnnouncementPlugin(HttpMessageHandler server, TimeProvider time) : base(time) =>
        _http = new HttpClient(server) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1_000_000 };

    public override PluginInfo Info { get; } = new(
        "announcements", "公告", "公告網站有新公告時通知",
        Version: new(1, 0, 0), MinimumHostVersion: new(0, 1, 0), Icon: "M4 4h16v12H7l-3 4z", AccentColor: "#2E7D32");

    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "公告網站", FieldKind.Url) { IsRequired = true },
        new("token", "Token", FieldKind.Secret) { IsRequired = true, Help = "在公告網站的「個人設定」產生" },
    ];

    protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(1);

    protected override async Task<PollResult> PollAsync(FieldValues values, string? checkpoint, CancellationToken ct)
    {
        // checkpoint 是上次看到第幾則。第一次沒有，伺服器只會說現在是第幾則
        var server = values.Url("server");
        var query = checkpoint is null ? "" : $"?after={Uri.EscapeDataString(checkpoint)}";
        var reply = await AskAsync(new Uri(server, $"/api/announcements{query}"), values.Secret("token"), ct);

        return new PollResult($"{reply.Newest}",
        [
            .. reply.Items.Select(a => new NotificationItem(
                $"{a.Id}", a.Title, a.Text, a.Time, new Uri(server, $"/announcements/{a.Id}"), new NotificationKind("則", "公告"), IsCatchUp: false)),
        ]);
    }

    private async Task<Reply> AskAsync(Uri address, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new PluginSignInException("Token 不對或已經過期，請重新輸入");
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<Reply>(ct) ?? throw new InvalidDataException("公告網站的回應是空的");
        }
        catch (HttpRequestException e)
        {
            throw new PluginUnreachableException("連不到公告網站", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            // 不是主程式要停止，是超過 20 秒
            throw new PluginUnreachableException("公告網站太久沒有回應", e);
        }
    }

    private sealed record Reply(long Newest, IReadOnlyList<Announcement> Items);

    private sealed record Announcement(long Id, string Title, string Text, DateTimeOffset Time);
}
