using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace Mail;

// 換成真正的 IMAP 函式庫
public interface IMailbox : IDisposable
{
    Task SignInAsync(string host, int port, string account, string? password, CancellationToken ct);

    Task<PollResult> FindNewMailAsync(string? checkpoint, CancellationToken ct);
}

public sealed class MailPlugin(Func<IMailbox> createMailbox, TimeProvider time) : PollingNotifierPlugin(time)
{
    public override PluginInfo Info { get; } = new(
        "mail", "信箱", "收到新信時通知",
        Version: new(1, 0, 0), MinimumHostVersion: new(0, 1, 0), Icon: "M3 5h18v14H3z", AccentColor: "#1565C0");

    public override IReadOnlyList<SettingField> Fields { get; } =
    [
        // IMAP 不是網址，用 Url 欄位或標 IsHost 都可以，換了主機才不會把舊密碼送過去
        new("server", "信箱主機", FieldKind.Url) { IsRequired = true, Help = "例如 https://mail.example.com" },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true },
    ];

    protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(1);

    protected override async Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
    {
        // 第一輪才連線和登入，同一次執行的下一輪會拿到同一個 Session
        if (request.Session is not IMailbox mailbox)
        {
            mailbox = createMailbox();
            request.Session = mailbox; // 先放進去再登入，登入失敗也會關掉

            var server = request.Values.Url("server");
            var port = server.IsDefaultPort ? 993 : server.Port;
            await mailbox.SignInAsync(server.Host, port, request.Values.Text("account"), request.Values.Secret("password"), ct);
        }

        return await mailbox.FindNewMailAsync(request.Checkpoint, ct);
    }
}
