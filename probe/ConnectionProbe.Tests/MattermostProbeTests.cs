using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using DeskNotifier.Probe.Mattermost;

namespace DeskNotifier.Probe.Tests;

public class MattermostProbeTests
{
    private const string Hello = """{"event":"hello","data":{}}""";
    private static readonly string MyOwnDirect = Posted("c-own", "D", sender: "me1");
    private static readonly string ChannelChat = Posted("c-team", "O", sender: "bob");
    private static readonly string DirectFromBob = Posted("c-direct", "D", sender: "bob");

    private readonly ProbeReport _report = new();

    [Fact]
    public async Task OnlyMessagesForMe_Count()
    {
        var client = new FakeClient(Hello, MyOwnDirect, ChannelChat, DirectFromBob);

        await Run(client);

        Assert.Equal(CheckOutcome.Passed, Outcome("Mattermost 登入"));
        Assert.Equal(CheckOutcome.Passed, Outcome("收到即時訊息"));
        Assert.Equal("c-direct", client.UnreadAskedFor);
        Assert.Equal(CheckOutcome.Passed, Outcome("訊息仍是未讀"));
        Assert.Equal(1, client.SignOutCalls);
    }

    [Fact]
    public async Task TestingAlone_MyOwnMessage_ProvesDelivery()
    {
        var client = new FakeClient(Hello, ChannelChat, MyOwnDirect);

        await Run(client, hasHelper: false);

        Assert.Equal(CheckOutcome.Passed, Outcome("收到即時訊息"));
        Assert.Equal(CheckOutcome.Info, Outcome("訊息仍是未讀"));
        Assert.Null(client.UnreadAskedFor);
        Assert.Equal(1, client.SignOutCalls);
    }

    [Fact]
    public async Task TestingAlone_MessageFromSomeoneElse_IsStillCheckedFully()
    {
        var client = new FakeClient(Hello, DirectFromBob);

        await Run(client, hasHelper: false);

        Assert.Equal(CheckOutcome.Passed, Outcome("收到即時訊息"));
        Assert.Equal(CheckOutcome.Passed, Outcome("訊息仍是未讀"));
    }

    [Fact]
    public async Task OnlineStatus_IsComparedBeforeAndAfterConnecting()
    {
        await Run(new FakeClient(Hello, DirectFromBob));

        Assert.Equal("連線前 offline，連線後 online", Result("上線狀態的變化").Detail);
    }

    [Fact]
    public async Task MessageAlreadyRead_Fails()
    {
        await Run(new FakeClient(Hello, DirectFromBob) { UnreadCount = 0 });

        Assert.Equal(CheckOutcome.Failed, Outcome("訊息仍是未讀"));
    }

    [Fact]
    public async Task NoMessageForMe_FailsAfterTimeout()
    {
        var client = new FakeClient(Hello, MyOwnDirect);

        await Run(client);

        Assert.Equal(CheckOutcome.Failed, Outcome("收到即時訊息"));
        Assert.Equal(1, client.SignOutCalls);
    }

    [Fact]
    public async Task ServerClosesConnection_Fails()
    {
        var client = new FakeClient(Hello) { EndsAfterEvents = true };

        await Run(client);

        Assert.Equal(CheckOutcome.Failed, Outcome("收到即時訊息"));
        Assert.Equal(1, client.SignOutCalls);
    }

    [Fact]
    public async Task LostConnection_StillSignsOut()
    {
        var client = new FakeClient(Hello) { ListenError = new WebSocketException("x") };

        await Run(client);

        Assert.Equal(CheckOutcome.Failed, Outcome("收到即時訊息"));
        Assert.Equal(1, client.SignOutCalls);
    }

    [Fact]
    public async Task FailedSignOut_IsReported_AndKeepsEarlierResults()
    {
        await Run(new FakeClient(Hello, DirectFromBob) { SignOutError = new HttpRequestException("x") });

        Assert.Equal(CheckOutcome.Passed, Outcome("收到即時訊息"));
        Assert.Equal(CheckOutcome.Failed, Outcome("Mattermost 登出"));
    }

    [Fact]
    public async Task RefusedSignIn_DoesNotSignOut()
    {
        var client = new FakeClient { SignInError = new MattermostSignInException("登入被拒絕") };

        await Run(client);

        Assert.Equal(CheckOutcome.Failed, Outcome("Mattermost 登入"));
        Assert.Equal(0, client.SignOutCalls);
    }

    [Fact]
    public async Task WrongAddress_IsReportedAsSignInFailure()
    {
        await Run(new FakeClient { FindServerError = new InvalidDataException("這個網址找不到 Mattermost") });

        Assert.Equal("這個網址找不到 Mattermost", Result("Mattermost 登入").Detail);
    }

    [Fact]
    public void MattermostSettings_ToString_DoesNotShowPassword() =>
        Assert.DoesNotContain("s3cret", new MattermostSettings(new Uri("https://chat.example.com"), "amy", "s3cret").ToString());

    private static string Posted(string channelId, string channelType, string sender) =>
        $$$"""{"event":"posted","data":{"channel_type":"{{{channelType}}}","post":"{\"user_id\":\"{{{sender}}}\",\"channel_id\":\"{{{channelId}}}\"}"}}""";

    private Task Run(FakeClient client, bool hasHelper = true)
    {
        var wait = new WaitOptions(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(200));
        var settings = new MattermostSettings(new Uri("https://chat.example.com"), "amy", "pw");
        return new MattermostProbe(client, new FakePrompt(), _report, wait)
            .RunAsync(settings, hasHelper, TestContext.Current.CancellationToken);
    }

    private CheckResult Result(string name) => Assert.Single(_report.Results, r => r.Name == name);

    private CheckOutcome Outcome(string name) => Result(name).Outcome;

    private sealed class FakeClient(params string[] events) : IMattermostClient
    {
        private bool _connected;

        public Exception? FindServerError { get; init; }
        public Exception? SignInError { get; init; }
        public Exception? ListenError { get; init; }
        public Exception? SignOutError { get; init; }
        public bool EndsAfterEvents { get; init; }
        public int UnreadCount { get; init; } = 1;
        public string? UnreadAskedFor { get; private set; }
        public int SignOutCalls { get; private set; }

        public Task<Uri> FindServerAsync(Uri address, CancellationToken ct) =>
            FindServerError is null ? Task.FromResult(address) : Task.FromException<Uri>(FindServerError);

        public Task<MattermostUser> SignInAsync(string account, string password, CancellationToken ct) =>
            SignInError is null
                ? Task.FromResult(new MattermostUser("me1", "system_user"))
                : Task.FromException<MattermostUser>(SignInError);

        public Task<bool> CanCreateAccessTokenAsync(MattermostUser user, CancellationToken ct) => Task.FromResult(false);

        public Task<string> GetStatusAsync(CancellationToken ct) => Task.FromResult(_connected ? "online" : "offline");

        public Task<int> GetUnreadCountAsync(string channelId, CancellationToken ct)
        {
            UnreadAskedFor = channelId;
            return Task.FromResult(UnreadCount);
        }

        public async IAsyncEnumerable<string> ListenAsync([EnumeratorCancellation] CancellationToken ct)
        {
            _connected = true;
            foreach (var item in events)
            {
                yield return item;
            }

            if (ListenError is not null)
            {
                throw ListenError;
            }

            if (!EndsAfterEvents)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
        }

        public Task SignOutAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            SignOutCalls++;
            return SignOutError is null ? Task.CompletedTask : Task.FromException(SignOutError);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
