using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;

namespace DeskNotifier.Probe.Mail;

public sealed class MailKitMailbox(ImapClient client) : IMailbox
{
    public static IReadOnlyList<uint> OnlyNew(IEnumerable<uint> uids, uint fromUid) =>
        [.. uids.Where(uid => uid >= fromUid)];

    public async Task SignInAsync(MailSettings settings, CancellationToken ct)
    {
        await client.ConnectAsync(settings.Host, settings.Port, SecureSocketOptions.SslOnConnect, ct);

        // MailKit 用 SASL 登入失敗後，會自動改用 LOGIN 再送一次密碼，可能讓帳號被鎖住。清掉 SASL 就只會送一次
        client.AuthenticationMechanisms.Clear();
        await client.AuthenticateAsync(settings.Account, settings.Password, ct);
    }

    public async Task<InboxSnapshot> ReadInboxAsync(CancellationToken ct)
    {
        // 重新開啟收件匣，伺服器才會回傳最新的 UIDNEXT
        if (client.Inbox.IsOpen)
        {
            await client.Inbox.CloseAsync(expunge: false, ct);
        }

        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
        var nextUid = client.Inbox.UidNext?.Id ?? throw new NotSupportedException("信箱主機沒有提供 UIDNEXT");
        var unread = await client.Inbox.SearchAsync(SearchQuery.NotSeen, ct);
        return new InboxSnapshot(nextUid, unread.Count, client.Capabilities.Contains(ImapCapability.Idle));
    }

    public async Task<int> ReadNewMessagesAsync(uint fromUid, CancellationToken ct)
    {
        const MessageSummaryItems items =
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.PreviewText;
        var range = new UniqueIdRange(new UniqueId(fromUid), UniqueId.MaxValue);
        var messages = await client.Inbox.FetchAsync(range, items, ct);

        // 沒有新信時，IMAP 的「N 以後」仍然會回傳最後一封舊信
        return OnlyNew(messages.Select(m => m.UniqueId.Id), fromUid).Count;
    }

    public async ValueTask DisposeAsync()
    {
        if (client.IsConnected)
        {
            await client.DisconnectAsync(quit: true);
        }

        client.Dispose();
    }
}
