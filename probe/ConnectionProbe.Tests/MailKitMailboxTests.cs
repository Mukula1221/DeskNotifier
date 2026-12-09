using DeskNotifier.Probe.Mail;
using MailKit.Net.Imap;
using MailKit.Security;

namespace DeskNotifier.Probe.Tests;

public sealed class MailKitMailboxTests : IDisposable
{
    private readonly FakeImapServer _server = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task WrongPassword_IsSentOnlyOnce()
    {
        await using var mailbox = CreateMailbox();

        await Assert.ThrowsAsync<AuthenticationException>(() => mailbox.SignInAsync(Settings("wrong"), Ct));

        Assert.Equal(1, _server.SignInAttempts);
    }

    [Fact]
    public async Task ReadingTheInbox_NeverChangesIt()
    {
        await using var mailbox = CreateMailbox();
        await mailbox.SignInAsync(Settings("right"), Ct);

        var snapshot = await mailbox.ReadInboxAsync(Ct);
        await mailbox.ReadInboxAsync(Ct);
        var newMessages = await mailbox.ReadNewMessagesAsync(snapshot.NextUid, Ct);

        Assert.Equal(new InboxSnapshot(100, 1, false), snapshot);
        Assert.Equal(0, newMessages);
        Assert.Contains(_server.Commands, c => c.StartsWith("EXAMINE"));
        Assert.DoesNotContain(_server.Commands, c => c.StartsWith("SELECT") || c.Contains("STORE") || c.Contains("EXPUNGE"));
    }

    [Fact]
    public async Task UntrustedCertificate_IsRejected()
    {
        await using var mailbox = new MailKitMailbox(new ImapClient());

        var error = await Assert.ThrowsAsync<SslHandshakeException>(() => mailbox.SignInAsync(Settings("right"), Ct));

        Assert.Equal("主機的憑證有問題", ConnectionErrors.Describe(error));
        Assert.Equal(0, _server.SignInAttempts);
    }

    [Fact]
    public async Task ConnectionCutBeforeEncryption_IsNotCalledACertificateProblem()
    {
        using var server = new FakeImapServer(closesBeforeTls: true);
        await using var mailbox = CreateMailbox();

        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => mailbox.SignInAsync(new MailSettings("127.0.0.1", server.Port, "amy", "right"), Ct));

        Assert.Equal("連不到主機，請確認有沒有連上公司網路或 VPN", ConnectionErrors.Describe(error));
    }

    [Fact]
    public async Task InboxThatCannotBeOpened_IsReportedSeparatelyFromSignIn()
    {
        _server.RefusesInbox = true;
        var report = new ProbeReport();
        await using var mailbox = CreateMailbox();
        var wait = new WaitOptions(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(50));

        await new MailProbe(mailbox, new FakePrompt(), report, wait).RunAsync(Settings("right"), Ct);

        Assert.Equal(
            [("信箱登入", CheckOutcome.Passed), ("讀取收件匣", CheckOutcome.Failed)],
            report.Results.Select(r => (r.Name, r.Outcome)));
    }

    [Fact]
    public async Task SilentServer_EndsWithTimeout()
    {
        var client = NewClient();
        await using var mailbox = new MailKitMailbox(client);
        await mailbox.SignInAsync(Settings("right"), Ct);

        // 登入用一般的時限。登入也只給 500 毫秒的話，電腦忙的時候 TLS 交握就超過了，測不到主機不回應的情況
        client.Timeout = 500;
        _server.IsSilent = true;

        var error = await Assert.ThrowsAnyAsync<Exception>(() => mailbox.ReadInboxAsync(Ct));

        Assert.Equal("連不到主機，請確認有沒有連上公司網路或 VPN", ConnectionErrors.Describe(error));
    }

    private MailSettings Settings(string password) => new("127.0.0.1", _server.Port, "amy", password);

    private static MailKitMailbox CreateMailbox() => new(NewClient());

    // 假主機用的是臨時憑證，只有測試可以略過檢查
    private static ImapClient NewClient() => new()
    {
        ServerCertificateValidationCallback = (_, _, _, _) => true,
        Timeout = 5_000,
    };
}
