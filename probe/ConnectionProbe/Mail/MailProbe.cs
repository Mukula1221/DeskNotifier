using System.Diagnostics;

namespace DeskNotifier.Probe.Mail;

public sealed class MailProbe(IMailbox mailbox, IPrompt prompt, ProbeReport report, WaitOptions wait)
{
    public async Task RunAsync(MailSettings settings, CancellationToken ct)
    {
        var step = "信箱登入";
        try
        {
            await mailbox.SignInAsync(settings, ct);
            report.Add(step, CheckOutcome.Passed, "可以用 IMAP 登入");

            step = "讀取收件匣";
            var before = await mailbox.ReadInboxAsync(ct);
            report.Add(step, CheckOutcome.Passed, "可以用唯讀方式打開收件匣");
            report.Add("信箱即時通知（IDLE）", CheckOutcome.Info, before.SupportsIdle ? "支援" : "不支援，要用定時查詢");

            step = "收到新信";
            prompt.Say($"請從別的信箱寄一封信給自己，先不要打開信箱網頁。最多等 {wait.Timeout.TotalMinutes:0} 分鐘。");
            var arrived = await WaitForNewMailAsync(before.NextUid, ct);
            if (arrived is null)
            {
                report.Add(step, CheckOutcome.Failed, "時間內沒有等到新信");
                return;
            }

            report.Add(step, CheckOutcome.Passed, "查得到剛寄來的信");

            step = "讀取後仍是未讀";
            var readCount = await mailbox.ReadNewMessagesAsync(before.NextUid, ct);
            var after = await mailbox.ReadInboxAsync(ct);
            ReportUnreadState(step, readCount, arrived, after);
        }
        catch (NotSupportedException)
        {
            report.Add(step, CheckOutcome.Failed, "信箱主機缺少需要的功能，沒辦法判斷哪些是新信");
        }
        catch (Exception ex) when (ConnectionErrors.Describe(ex) is { } reason)
        {
            report.Add(step, CheckOutcome.Failed, reason);
        }
    }

    private void ReportUnreadState(string step, int readCount, InboxSnapshot arrived, InboxSnapshot after)
    {
        if (readCount == 0)
        {
            report.Add(step, CheckOutcome.Failed, "找不到剛收到的信，可能被信箱規則移走了，沒辦法確認");
        }
        else if (after.UnreadCount < arrived.UnreadCount)
        {
            report.Add(step, CheckOutcome.Failed, "讀取後未讀數量變少了");
        }
        else
        {
            report.Add(step, CheckOutcome.Passed, "讀取主旨和開頭後，未讀數量沒有變少");
        }
    }

    private async Task<InboxSnapshot?> WaitForNewMailAsync(uint knownNextUid, CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < wait.Timeout)
        {
            await Task.Delay(wait.PollInterval, ct);
            var snapshot = await mailbox.ReadInboxAsync(ct);
            if (snapshot.NextUid > knownNextUid)
            {
                return snapshot;
            }
        }

        return null;
    }
}
