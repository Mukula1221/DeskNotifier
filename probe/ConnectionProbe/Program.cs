using System.Runtime.InteropServices;
using System.Text;
using DeskNotifier.Probe;
using DeskNotifier.Probe.Mail;
using DeskNotifier.Probe.Mattermost;
using MailKit.Net.Imap;

Console.OutputEncoding = Encoding.UTF8;

var prompt = new ConsolePrompt();
var questions = new Questions(prompt);
var report = new ProbeReport();
var wait = new WaitOptions(PollInterval: TimeSpan.FromSeconds(15), Timeout: TimeSpan.FromMinutes(5));
using var cancel = new CancellationTokenSource();
using var testFinished = new ManualResetEventSlim(initialState: true);
var isShowingReport = false;

Console.CancelKeyPress += (_, e) =>
{
    // 測試途中先登出再結束。顯示報告時不關閉，因為很多人會習慣按 Ctrl+C 複製
    var isTesting = !testFinished.IsSet;
    e.Cancel = isTesting || isShowingReport;
    if (isTesting)
    {
        cancel.Cancel();
    }
};

// 直接關掉視窗時，系統只給大約 5 秒，要在時間內登出
using var closeWindow = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ =>
{
    cancel.Cancel();
    testFinished.Wait(TimeSpan.FromSeconds(4));
});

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
    if (questions.YesNo("要測信箱嗎？"))
    {
        await TestMailAsync();
    }

    if (!cancel.IsCancellationRequested && questions.YesNo("要測 Mattermost 嗎？"))
    {
        await TestMattermostAsync();
    }
}

isShowingReport = true;
prompt.Say("");
prompt.Say("===== 測試報告（不含帳號、密碼、網址，可以直接複製） =====");
prompt.Say(report.Render());
prompt.WaitForEnter("用滑鼠選取上面的文字，按右鍵複製。複製完按 Enter 關閉");

return report.AllPassed ? 0 : 1;

async Task TestMailAsync()
{
    var host = questions.UntilValid("信箱網址或主機（例如 mail.example.com）", InputAddress.MailHost);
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
    var hasHelper = questions.YesNo("現在有人可以私訊你嗎？沒有的話輸入 n，可以改成傳給自己");
    var address = questions.UntilValid("Mattermost 網址（例如 https://chat.example.com）", InputAddress.Web);
    var (account, password) = AskSignIn();
    report.Hide(address.AbsoluteUri);
    report.Hide(address.Host);

    await RunAsync(async () =>
    {
        await using var client = new MattermostClient(MattermostClient.CreateHttpClient(), MattermostClient.CreateSocket);
        await new MattermostProbe(client, prompt, report, wait)
            .RunAsync(new MattermostSettings(address, account, password), hasHelper, cancel.Token);
    });
}

async Task RunAsync(Func<Task> test)
{
    testFinished.Reset();
    try
    {
        await test();
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
    {
        report.Add("測試中斷", CheckOutcome.Failed, "使用者停止了測試");
    }
    catch (Exception ex)
    {
        // 不印例外訊息，因為裡面可能有主機位址
        report.Add("程式錯誤", CheckOutcome.Failed, $"{ex.GetType().Name}{Environment.NewLine}{ex.StackTrace}");
    }
    finally
    {
        testFinished.Set();
    }
}

(string Account, string Password) AskSignIn()
{
    var (account, password) = questions.SignIn();
    report.Hide(account);
    report.Hide(password);
    return (account, password);
}
