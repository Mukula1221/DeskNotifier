namespace DeskNotifier.Probe.Mail;

public sealed record MailSettings(string Host, int Port, string Account, string Password)
{
    // record 預設的 ToString 會印出密碼
    public override string ToString() => nameof(MailSettings);
}

public sealed record InboxSnapshot(uint NextUid, int UnreadCount, bool SupportsIdle);

public interface IMailbox : IAsyncDisposable
{
    Task SignInAsync(MailSettings settings, CancellationToken ct);
    Task<InboxSnapshot> ReadInboxAsync(CancellationToken ct);
    Task<int> ReadNewMessagesAsync(uint fromUid, CancellationToken ct);
}
