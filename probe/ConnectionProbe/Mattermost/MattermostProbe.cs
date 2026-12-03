namespace DeskNotifier.Probe.Mattermost;

public sealed class MattermostProbe(IMattermostClient client, IPrompt prompt, ProbeReport report, WaitOptions wait)
{
    private const string SignInStep = "Mattermost 登入";
    private const string ListenStep = "收到即時訊息";

    private string _step = SignInStep;

    public async Task RunAsync(MattermostSettings settings, CancellationToken ct)
    {
        MattermostUser user;
        try
        {
            await client.FindServerAsync(settings.Address, ct);
            user = await client.SignInAsync(settings.Account, settings.Password, ct);
        }
        catch (Exception ex) when (DescribeSignInError(ex) is { } reason)
        {
            report.Add(SignInStep, CheckOutcome.Failed, reason);
            return;
        }

        report.Add(SignInStep, CheckOutcome.Passed, "可以用帳號密碼登入");
        try
        {
            await CheckSignedInAsync(user, ct);
        }
        catch (Exception ex) when (ConnectionErrors.Describe(ex) is { } reason)
        {
            report.Add(_step, CheckOutcome.Failed, reason);
        }
        finally
        {
            await SignOutAsync();
        }
    }

    private async Task CheckSignedInAsync(MattermostUser user, CancellationToken ct)
    {
        _step = "可以建立個人 token";
        var canCreateToken = await client.CanCreateAccessTokenAsync(user, ct);
        report.Add(_step, CheckOutcome.Info, canCreateToken ? "可以" : "不行，要用帳號密碼登入");

        _step = "上線狀態的變化";
        var statusBefore = await client.GetStatusAsync(ct);

        _step = ListenStep;
        prompt.Say($"請先關掉 Mattermost 網頁，再請同事私訊你。最多等 {wait.Timeout.TotalMinutes:0} 分鐘。");
        var message = await WaitForMessageAsync(user, statusBefore, ct);
        if (message is null)
        {
            return;
        }

        report.Add(_step, CheckOutcome.Passed, "馬上收到了別人傳給我的訊息");

        _step = "訊息仍是未讀";
        var unread = await client.GetUnreadCountAsync(message.ChannelId, ct);
        report.Add(_step, unread > 0 ? CheckOutcome.Passed : CheckOutcome.Failed,
            unread > 0 ? "收到通知後，網頁上還是未讀" : "訊息變成已讀了。如果當時開著 Mattermost 網頁，請關掉再測一次");
    }

    private async Task<PostedMessage?> WaitForMessageAsync(MattermostUser user, string statusBefore, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait.Timeout);
        try
        {
            await foreach (var item in client.ListenAsync(timeout.Token))
            {
                if (PostedMessageParser.IsHello(item))
                {
                    var statusAfter = await client.GetStatusAsync(timeout.Token);
                    report.Add("上線狀態的變化", CheckOutcome.Info, $"連線前 {statusBefore}，連線後 {statusAfter}");
                }
                else if (PostedMessageParser.Parse(item, user.Id) is { } message && IsForMe(message, user.Id))
                {
                    return message;
                }
            }

            report.Add(ListenStep, CheckOutcome.Failed, "Mattermost 主機關閉了連線");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            report.Add(ListenStep, CheckOutcome.Failed, "時間內沒有等到別人傳給我的訊息");
        }

        return null;
    }

    private async Task SignOutAsync()
    {
        // 不沿用外面的 token，因為使用者中途取消時也要登出
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await client.SignOutAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException || ConnectionErrors.Describe(ex) is not null)
        {
            report.Add("Mattermost 登出", CheckOutcome.Failed,
                "沒有登出成功。請到 Mattermost 網頁的「個人資料 > 安全性」登出這個工作階段");
        }
    }

    private static bool IsForMe(PostedMessage message, string myUserId) =>
        message.SenderId != myUserId && (message.ChannelType is "D" or "G" || message.MentionsMe);

    private static string? DescribeSignInError(Exception ex) => ex switch
    {
        MattermostSignInException or InvalidDataException or ArgumentException => ex.Message,
        _ => ConnectionErrors.Describe(ex),
    };
}
