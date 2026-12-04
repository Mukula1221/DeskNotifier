using System.Net;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Announcements.Tests;

public class AnnouncementPluginTests
{
    private static readonly FieldValues Values = new(
        new Dictionary<string, string> { ["server"] = "https://news.example.com" }, readSecret: _ => "fake-token");

    [Fact]
    public async Task Plugin_KeepsTheContract()
    {
        var plugin = new AnnouncementPlugin(new FakeServer(), new FakeTimeProvider());

        PluginContractChecks.CheckDescription(plugin);
        await PluginContractChecks.CheckStopsQuicklyAsync(plugin, Values, limit: TimeSpan.FromSeconds(10));
        await PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, Values, secrets: ["fake-token"]);
    }

    [Fact]
    public async Task SilentServer_DoesNotHoldUpStopping()
    {
        // 忘了把 CancellationToken 傳給連線的呼叫，只有這個測試找得到。
        // 伺服器一直不回應，等 1 秒就取消
        var plugin = new AnnouncementPlugin(new FakeServer { IsSilent = true }, new FakeTimeProvider());

        await PluginContractChecks.CheckStopsQuicklyAsync(
            plugin, Values, limit: TimeSpan.FromSeconds(10), patience: TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task MissedAnnouncement_IsSent()
    {
        var plugin = new AnnouncementPlugin(new FakeServer(), new FakeTimeProvider());

        // 上次看到第 41 則，所以第 42 則是漏掉的
        var context = new RecordingContext(Values, checkpoint: "41");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);
        await context.WaitForAsync(calls => calls.Contains("CatchUpFinished"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        PluginContractChecks.CheckCalls(context);
        Assert.Equal(["LoadCheckpoint", "ReportConnected", "Publish 42", "SaveCheckpoint 42", "CatchUpFinished"], context.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, typeof(PluginSignInException))]
    [InlineData(HttpStatusCode.NotFound, typeof(PluginUnreachableException))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(PluginUnreachableException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(PluginUnreachableException))]
    [InlineData(HttpStatusCode.BadRequest, typeof(HttpRequestException))]
    public async Task Problems_AreExplained_WithoutTheToken(HttpStatusCode status, Type expected)
    {
        var plugin = new AnnouncementPlugin(new FakeServer { Status = status }, new FakeTimeProvider());

        var error = await Record.ExceptionAsync(() => plugin.TestConnectionAsync(Values, CancellationToken.None));

        Assert.IsType(expected, error);
        await PluginContractChecks.CheckNeverLogsSecretsAsync(plugin, Values, secrets: ["fake-token"]);
    }

    // 每次問都多一則新的。第一次沒有說看到哪裡，就說現在是第 41 則
    private sealed class FakeServer : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public bool IsSilent { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (IsSilent) await Task.Delay(Timeout.Infinite, ct);

            var query = request.RequestUri!.Query;
            var newest = query == "" ? 41 : int.Parse(query["?after=".Length..]) + 1;
            var items = query == ""
                ? "[]"
                : $$"""[{ "id": {{newest}}, "title": "停電通知", "text": "週五下午停電", "time": "2026-12-03T10:00:00+08:00" }]""";
            return new HttpResponseMessage(Status) { Content = new StringContent($$"""{ "newest": {{newest}}, "items": {{items}} }""") };
        }
    }
}
