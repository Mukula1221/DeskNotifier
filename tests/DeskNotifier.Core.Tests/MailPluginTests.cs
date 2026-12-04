using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Mail;

namespace DeskNotifier.Core.Tests;

/// <summary>docs/writing-plugins.md 裡重複使用連線的例子，真的只登入一次，也真的會關掉。</summary>
public class MailPluginTests
{
    [Theory]
    [InlineData("https://mail.example.com", 993)]
    [InlineData("https://mail.example.com:1993", 1993)]
    public async Task OneRun_SignsInOnce_AndClosesTheConnection(string server, int port)
    {
        var mailboxes = new List<FakeMailbox>();
        var time = new WaitingTimeProvider();
        var plugin = new MailPlugin(() => Add(mailboxes, new FakeMailbox()), time);
        using var stop = new CancellationTokenSource();

        var run = plugin.RunAsync(new RecordingContext(Values(server)), stop.Token);
        await time.WhenWaitingAsync();
        time.Advance(TimeSpan.FromMinutes(1));
        await time.WhenWaitingAsync();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        var mailbox = Assert.Single(mailboxes);
        Assert.Equal([$"登入 mail.example.com:{port}", "查詢", "查詢", "關閉"], mailbox.Calls);
    }

    [Fact]
    public async Task FailedSignIn_ClosesTheConnection()
    {
        var mailbox = new FakeMailbox { Error = new PluginSignInException("帳號或密碼錯誤") };
        var plugin = new MailPlugin(() => mailbox, new WaitingTimeProvider());

        await Assert.ThrowsAsync<PluginSignInException>(
            () => plugin.RunAsync(new RecordingContext(Values("https://mail.example.com")), TestContext.Current.CancellationToken));

        Assert.Equal(["登入 mail.example.com:993", "關閉"], mailbox.Calls);
    }

    private static FieldValues Values(string server) =>
        new(new Dictionary<string, string> { ["server"] = server, ["account"] = "ming" }, _ => "fake-password");

    private static FakeMailbox Add(List<FakeMailbox> mailboxes, FakeMailbox mailbox)
    {
        mailboxes.Add(mailbox);
        return mailbox;
    }

    private sealed class FakeMailbox : IMailbox
    {
        public List<string> Calls { get; } = [];

        public Exception? Error { get; init; }

        public Task SignInAsync(string host, int port, string account, string? password, CancellationToken ct)
        {
            Calls.Add($"登入 {host}:{port}");
            return Error is null ? Task.CompletedTask : Task.FromException(Error);
        }

        public Task<PollResult> FindNewMailAsync(string? checkpoint, CancellationToken ct)
        {
            Calls.Add("查詢");
            return Task.FromResult(new PollResult("10", []));
        }

        public void Dispose() => Calls.Add("關閉");
    }
}
