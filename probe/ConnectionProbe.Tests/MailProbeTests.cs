using DeskNotifier.Probe.Mail;
using MailKit.Security;

namespace DeskNotifier.Probe.Tests;

public class MailProbeTests
{
    private readonly ProbeReport _report = new();

    [Fact]
    public async Task WrongPassword_TriesOnce_AndStops()
    {
        var mailbox = new FakeMailbox { SignInError = new AuthenticationException("x") };

        await Run(mailbox);

        Assert.Equal(1, mailbox.SignInCalls);
        Assert.Equal(0, mailbox.ReadInboxCalls);
        Assert.Equal(CheckOutcome.Failed, Outcome("信箱登入"));
    }

    [Fact]
    public async Task NewMail_IsFound_AndStaysUnread()
    {
        await Run(new FakeMailbox(new(100, 3, false), new(101, 4, false), new(101, 4, false)));

        Assert.Equal(CheckOutcome.Passed, Outcome("信箱登入"));
        Assert.Equal(CheckOutcome.Info, Outcome("信箱即時通知（IDLE）"));
        Assert.Equal(CheckOutcome.Passed, Outcome("收到新信"));
        Assert.Equal(CheckOutcome.Passed, Outcome("讀取後仍是未讀"));
    }

    [Fact]
    public async Task ReadingThatMarksMailAsRead_Fails()
    {
        await Run(new FakeMailbox(new(100, 3, false), new(101, 4, false), new(101, 3, false)));

        Assert.Equal(CheckOutcome.Failed, Outcome("讀取後仍是未讀"));
    }

    [Fact]
    public async Task NewMailThatCannotBeRead_DoesNotCountAsUnreadCheck()
    {
        var mailbox = new FakeMailbox(new(100, 3, false), new(101, 4, false), new(101, 4, false)) { NewMessageCount = 0 };

        await Run(mailbox);

        Assert.Equal(CheckOutcome.Failed, Outcome("讀取後仍是未讀"));
    }

    [Fact]
    public async Task NoNewMail_FailsAfterTimeout()
    {
        await Run(new FakeMailbox(new InboxSnapshot(100, 3, false)));

        Assert.Equal(CheckOutcome.Failed, Outcome("收到新信"));
    }

    [Fact]
    public async Task LostConnectionWhileWaiting_IsReportedOnThatStep()
    {
        var mailbox = new FakeMailbox(new InboxSnapshot(100, 3, false)) { FailReadInboxAfter = 2 };

        await Run(mailbox);

        Assert.Equal(CheckOutcome.Passed, Outcome("信箱登入"));
        Assert.Equal(CheckOutcome.Failed, Outcome("收到新信"));
    }

    [Fact]
    public async Task UnknownError_IsNotSwallowed()
    {
        var mailbox = new FakeMailbox { SignInError = new InvalidOperationException("bug") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(mailbox));
    }

    [Fact]
    public void OnlyNew_DropsTheOldLastMessage() =>
        Assert.Equal(new uint[] { 101, 102 }, MailKitMailbox.OnlyNew([99, 101, 102], fromUid: 100));

    [Fact]
    public void MailSettings_ToString_DoesNotShowPassword() =>
        Assert.DoesNotContain("s3cret", new MailSettings("mail.example.com", 993, "amy", "s3cret").ToString());

    private Task Run(FakeMailbox mailbox)
    {
        var wait = new WaitOptions(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(50));
        var settings = new MailSettings("mail.example.com", 993, "amy", "pw");
        return new MailProbe(mailbox, new FakePrompt(), _report, wait)
            .RunAsync(settings, TestContext.Current.CancellationToken);
    }

    private CheckOutcome Outcome(string name) => Assert.Single(_report.Results, r => r.Name == name).Outcome;

    private sealed class FakeMailbox(params InboxSnapshot[] snapshots) : IMailbox
    {
        public Exception? SignInError { get; init; }
        public int NewMessageCount { get; init; } = 1;
        public int FailReadInboxAfter { get; init; } = int.MaxValue;
        public int SignInCalls { get; private set; }
        public int ReadInboxCalls { get; private set; }

        public Task SignInAsync(MailSettings settings, CancellationToken ct)
        {
            SignInCalls++;
            return SignInError is null ? Task.CompletedTask : Task.FromException(SignInError);
        }

        public Task<InboxSnapshot> ReadInboxAsync(CancellationToken ct)
        {
            ReadInboxCalls++;
            if (ReadInboxCalls > FailReadInboxAfter)
            {
                return Task.FromException<InboxSnapshot>(new IOException("x"));
            }

            return Task.FromResult(snapshots[Math.Min(ReadInboxCalls, snapshots.Length) - 1]);
        }

        public Task<int> ReadNewMessagesAsync(uint fromUid, CancellationToken ct) => Task.FromResult(NewMessageCount);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
