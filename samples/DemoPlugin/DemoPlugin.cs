using System.Globalization;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Samples;

/// <summary>
/// 示範插件，送假的通知，不會連到任何主機。用來試主程式的每一種情況，也是直接實作 <see cref="INotifierPlugin"/> 的範例。
/// 只能定時查詢的服務不用這樣寫，繼承 <see cref="PollingNotifierPlugin"/> 就好，看 docs/writing-plugins.md。
/// </summary>
/// <param name="time">等待和通知的時間都用這個，測試時換成假的。</param>
public sealed class DemoPlugin(TimeProvider time) : INotifierPlugin
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    private static readonly NotificationKind Mail = new("封", "新信");
    private static readonly NotificationKind Chat = new("則", "私訊");

    private static readonly byte[] Notes = [.. "示範插件送的假會議紀錄。"u8];

    private static readonly (string Title, string Body)[] Mails =
    [
        ("小明", "明天的會議改到下午三點"),
        ("總務", "週五下午停電，請先存檔關機"),
        ("小華", "上個月的報表，請幫忙看第二頁"),
        ("圖書館", "你預約的書到了，保留到週日"),
        ("小美", "Re: 新版首頁的文字"),
    ];

    private static readonly (string Title, string Body)[] Chats =
    [
        ("小明", "中午要一起吃飯嗎？"),
        ("小美", "我把檔案放上去了，你再看一下"),
    ];

    /// <summary>主程式建立插件時不會給參數，所以一定要有這一個。</summary>
    public DemoPlugin() : this(TimeProvider.System)
    {
    }

    /// <inheritdoc />
    public PluginInfo Info { get; } = new(
        "demo", "示範插件", "送假的通知，用來試用 Desk Notifier。不會連到任何主機。",
        new Version(0, 1, 0), new Version(1, 9, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");

    /// <inheritdoc />
    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("server", "Server 網址", FieldKind.Url) { IsRequired = true, Default = "https://demo.example.com", Help = "不會真的連線，只會出現在通知的網址。" },
        new("login", "登入方式", FieldKind.Choice)
        {
            IsRequired = true, Default = "password", Choices = [new("password", "帳號密碼"), new("token", "個人 token")],
        },
        new("account", "帳號", FieldKind.Text) { IsRequired = true, IsIdentity = true, Help = "隨便填，不要填真的。", VisibleWhen = new("login", "password") },
        new("password", "密碼", FieldKind.Secret) { IsRequired = true, Help = "隨便填，不要填真的。", VisibleWhen = new("login", "password") },
        new("token", "Token", FieldKind.Secret) { IsRequired = true, Help = "隨便填，不要填真的。", VisibleWhen = new("login", "token") },
        new("direct", "私訊", FieldKind.Toggle) { Default = "true", Help = "只是示範欄位，不影響送出的通知。" },
        new("channels", "指定頻道", FieldKind.MultiChoice) { LoadsChoices = true, Help = "只是示範欄位，不影響送出的通知。" },
        new("scenario", "模擬狀況", FieldKind.Choice)
        {
            IsRequired = true,
            Default = "normal",
            Choices =
            [
                new("normal", "正常，每 20 秒一則"),
                new("burst", "一次來 5 則"),
                new("catch-up", "每次連上都補 7 則漏掉的"),
                new("unreachable", "連不到主機"),
                new("sign-in", "登入失敗"),
                new("crash", "插件出錯"),
            ],
        },
    ];

    /// <inheritdoc />
    public Task TestConnectionAsync(FieldValues values, CancellationToken ct) =>
        FindFailure(values) is { } failure ? Task.FromException(failure) : Task.CompletedTask;

    /// <inheritdoc />
    public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct)
    {
        if (fieldKey != "channels") throw new ArgumentException($"欄位 {fieldKey} 沒有選項可以載入。", nameof(fieldKey));
        return FindFailure(values) is { } failure
            ? Task.FromException<IReadOnlyList<FieldChoice>>(failure)
            : Task.FromResult<IReadOnlyList<FieldChoice>>([new("c1", "公告"), new("c2", "閒聊"), new("c3", "問題回報")]);
    }

    /// <inheritdoc />
    public async Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct)
    {
        if (FindFailure(values) is { } failure) throw failure;

        // 真的插件在這裡用使用者的登入去下載
        switch (reference)
        {
            case "chart":
                await using (var chart = typeof(DemoPlugin).Assembly.GetManifestResourceStream("chart.png")!) await chart.CopyToAsync(destination, ct);
                return true;
            case "notes":
                await destination.WriteAsync(Notes, ct);
                return true;
            default:
                return false;
        }
    }

    /// <inheritdoc />
    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        if (FindFailure(context.Values) is { } failure) throw failure;

        var server = context.Values.Url("server");
        var scenario = context.Values.Text("scenario");

        // checkpoint 是送到第幾則。主程式記得收過的 Id，所以重開之後要接著編號，從頭編的話會被當成送過的
        var isFirst = !int.TryParse(context.LoadCheckpoint(), NumberStyles.None, CultureInfo.InvariantCulture, out var sent);
        context.ReportConnected();

        if (scenario == "catch-up")
        {
            Send(Mail, Mails, 5, isCatchUp: true);
            Send(Chat, Chats, 2, isCatchUp: true);
        }

        // 第一次連上要記住位置，不然還沒送過東西就關機的話，重開之後不知道從哪裡開始補
        if (isFirst) SavePosition();
        context.CatchUpFinished();

        if (scenario == "burst")
        {
            Send(Mail, Mails, 5, isCatchUp: false);
            await Task.Delay(Timeout.InfiniteTimeSpan, time, ct);
        }

        while (true)
        {
            await Task.Delay(Interval, time, ct);
            Send(Mail, Mails, 1, isCatchUp: false);
        }

        void Send(NotificationKind kind, (string Title, string Body)[] texts, int count, bool isCatchUp)
        {
            for (var left = count; left > 0; left--)
            {
                sent++;
                var (title, body) = texts[sent % texts.Length];

                // 補的是以前的內容，每則隔 10 分鐘，畫面上才看得出先後
                var written = time.GetUtcNow() - (isCatchUp ? TimeSpan.FromMinutes(10) * left : TimeSpan.Zero);
                context.Publish(new NotificationItem($"demo-{sent}", title, body, written, new Uri(server, $"/messages/{sent}"), kind, isCatchUp)
                {
                    Content = ContentOf(body, kind == Mail && sent % 2 == 0),
                });
            }

            SavePosition();
        }

        void SavePosition() => context.SaveCheckpoint(sent.ToString(CultureInfo.InvariantCulture));

        // 連結也用使用者填的 Server 組出來，和真的插件一樣不放陌生的網址
        MessageContent ContentOf(string body, bool withAttachments)
        {
            var chart = new Uri(server, "/images/chart.png").AbsoluteUri;
            var text = $"{body}\n\n這是示範插件送的假內容。\n說明在 {new Uri(server, "/help")}";
            return withAttachments
                ? new MessageContent($"{text}\n\n上個月的數字：\n\n![長條圖]({chart})", ContentFormat.Markdown)
                {
                    // 代號是插件自己認檔案用的，使用者要看的時候原樣交給 LoadFileAsync
                    Attachments = [new ContentAttachment("會議紀錄.txt", Notes.Length) { Reference = "notes" }, new ContentAttachment("長條圖.png", null) { Reference = "chart" }],
                    Media = [new ContentMedia(chart, "chart", "長條圖.png", ContentMediaKind.Image)],
                }
                : new MessageContent(text, ContentFormat.Markdown);
        }
    }

    private static Exception? FindFailure(FieldValues values) => values.Text("scenario") switch
    {
        "unreachable" => new PluginUnreachableException("連不到主機，請確認有沒有連上公司網路或 VPN"),
        "sign-in" => new PluginSignInException("帳號或密碼錯誤"),
        "crash" => new InvalidOperationException("示範插件故意出錯"),
        _ => null,
    };
}
