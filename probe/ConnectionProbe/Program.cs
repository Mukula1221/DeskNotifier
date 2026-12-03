using System.Net.WebSockets;
using System.Text;
using DeskNotifier.Probe;
using DeskNotifier.Probe.Mail;
using DeskNotifier.Probe.Mattermost;
using MailKit.Net.Imap;

Console.OutputEncoding = Encoding.UTF8;

var prompt = new ConsolePrompt();
var report = new ProbeReport();
var wait = new WaitOptions(PollInterval: TimeSpan.FromSeconds(15), Timeout: TimeSpan.FromMinutes(5));
using var cancel = new CancellationTokenSource();
var isTesting = false;

// 測試途中按 Ctrl+C 時先登出再結束，其他時候照常直接關閉
Console.CancelKeyPress += (_, e) =>
{
    if (isTesting)
    {
        e.Cancel = true;
        cancel.Cancel();
    }
};

prompt.Say("Desk Notifier 連線測試");
prompt.Say("帳號密碼只用在這次測試，不會存檔。");
prompt.Say("");

await RunAsync(() =>
{
    var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    PluginLoadProbe.Run(report, Path.Combine(appData, "DeskNotifierProbe"));
    return Task.CompletedTask;
});

if (!args.Contains("--machine-only"))
{
    if (AskYesNo("要測信箱嗎？"))
    {
        await TestMailAsync();
    }

    if (!cancel.IsCancellationRequested && AskYesNo("要測 Mattermost 嗎？"))
    {
        await TestMattermostAsync();
    }
}

prompt.Say("");
prompt.Say("===== 測試報告（不含帳號、密碼、網址，可以直接複製） =====");
prompt.Say(report.Render());
if (!Console.IsInputRedirected)
{
    prompt.Ask("按 Enter 關閉");
}

return report.AllPassed ? 0 : 1;

async Task TestMailAsync()
{
    var host = AskUntilValid("信箱網址或主機（例如 mail.example.com）", InputAddress.MailHost);
    var (account, password) = AskSignIn();
    report.Hide(host);

    await RunAsync(async () =>
    {
        await using var mailbox = new MailKitMailbox(new ImapClient { Timeout = 30_000 });
        await new MailProbe(mailbox, prompt, report, wait)
            .RunAsync(new MailSettings(host, 993, account, password), cancel.Token);
    });
}

async Task TestMattermostAsync()
{
    var address = AskUntilValid("Mattermost 網址（例如 https://chat.example.com）", InputAddress.Web);
    var (account, password) = AskSignIn();
    report.Hide(address.AbsoluteUri);
    report.Hide(address.Host);

    await RunAsync(async () =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        await using var client = new MattermostClient(http, () => new ClientWebSocket());
        await new MattermostProbe(client, prompt, report, wait)
            .RunAsync(new MattermostSettings(address, account, password), cancel.Token);
    });
}

async Task RunAsync(Func<Task> test)
{
    isTesting = true;
    try
    {
        await test();
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
    {
        report.Add("測試中斷", CheckOutcome.Failed, "使用者按了 Ctrl+C");
    }
    catch (Exception ex)
    {
        // 不印例外訊息，因為裡面可能有主機位址
        report.Add("程式錯誤", CheckOutcome.Failed, $"{ex.GetType().Name}{Environment.NewLine}{ex.StackTrace}");
    }
    finally
    {
        isTesting = false;
    }
}

(string Account, string Password) AskSignIn()
{
    var account = prompt.Ask("帳號");
    var password = prompt.AskSecret("密碼");
    report.Hide(account);
    report.Hide(password);
    return (account, password);
}

T AskUntilValid<T>(string label, Func<string, T?> parse) where T : class
{
    while (true)
    {
        if (parse(prompt.Ask(label)) is { } value)
        {
            return value;
        }

        prompt.Say("看不懂這個網址，請再輸入一次。");
    }
}

// 中文輸入法可能打出全形的 ｙ
bool AskYesNo(string question) =>
    prompt.Ask($"{question} (y/n)").Normalize(NormalizationForm.FormKC).Equals("y", StringComparison.OrdinalIgnoreCase);
