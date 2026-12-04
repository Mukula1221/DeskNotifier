using System.Text.RegularExpressions;
using DeskKit.Forms;

namespace DeskNotifier.PluginSdk.Testing;

/// <summary>
/// 檢查插件有沒有遵守約定。每個插件的測試都呼叫一次，用假的伺服器和假的密碼。違反約定就丟 <see cref="PluginContractException"/>。
/// 不依賴任何測試框架，用哪一種都可以。
/// </summary>
/// <remarks>可以從多個執行緒呼叫。等待用的是真正的時間，所以插件用假的時間也不會卡住。</remarks>
public static class PluginContractChecks
{
    // 等插件補完漏，以及要它停下來之後等多久。和主程式等插件停止的時間一樣
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    // 補完漏之後再等一下，插件才會進到「等下一次」的狀態。馬上取消的話，測不到等待的時候停不停得下來
    private static readonly TimeSpan SettlingTime = TimeSpan.FromMilliseconds(200);

    // 結尾用 \z，因為 $ 會放過最後的換行
    private static readonly Regex ValidId = new(@"^[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ValidColor = new(@"^#[0-9A-Fa-f]{6}\z", RegexOptions.CultureInvariant);

    // 借用 DeskKit 檢查網址的規則，主程式檢查設定時也是用那一份
    private static readonly SettingField AddressField = new("address", "", FieldKind.Url) { IsRequired = true };

    private enum Ending
    {
        ByItself,
        AfterCancelling,
        Never,
    }

    /// <summary>檢查插件的介紹和欄位：Id 的格式、代表色和圖示讀得懂、欄位的 Key 不重複、顯示條件指到存在的欄位。</summary>
    /// <param name="plugin">要檢查的插件，不會執行它。</param>
    /// <exception cref="PluginContractException">違反約定。所有問題一次列出來，一個一行。</exception>
    public static void CheckDescription(INotifierPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var (info, fields) = (plugin.Info, plugin.Fields);
        var problems = new List<string>();

        if (!ValidId.IsMatch(info.Id ?? ""))
            problems.Add($"Info.Id 是「{OneLine(info.Id)}」，主程式不會載入，因為會變成檔名。改成只有小寫英文、數字和 -，開頭不能是 -，最長 64 個字。");
        if (!ValidColor.IsMatch(info.AccentColor ?? ""))
            problems.Add($"Info.AccentColor 是「{OneLine(info.AccentColor)}」，主程式讀不懂。改成 #RRGGBB，例如 #2E7D32。");
        if (IconPath.FindProblem(info.Icon ?? "") is { } problem)
            problems.Add($"Info.Icon {OneLine(problem)}。要放 24x24 的 SVG path，也就是 SVG 檔裡 d=\"…\" 的內容，例如 M4 4h16v12H7l-3 4z。");

        foreach (var key in fields.GroupBy(f => f.Key).Where(same => same.Count() > 1).Select(same => same.Key))
            problems.Add($"Fields 有好幾個欄位的 Key 都是「{OneLine(key)}」，存的值會互相蓋掉。每個欄位要用不一樣的 Key。");
        foreach (var field in fields.Where(f => f.VisibleWhen is { } condition && fields.All(other => other.Key != condition.Key)))
            problems.Add($"欄位「{OneLine(field.Key)}」的 VisibleWhen 指到「{OneLine(field.VisibleWhen!.Key)}」，但是沒有這個欄位，所以永遠不會顯示。改成另一個欄位的 Key。");

        ThrowIfAny(problems);
    }

    /// <summary>
    /// 檢查插件送給主程式的東西：有回報已連上和補漏完成、先 Publish 再 SaveCheckpoint、Id 不是空的也沒有重複，
    /// OpenUri 是 https 而且沒有帳號密碼。
    /// </summary>
    /// <remarks>
    /// 至少要等到補漏完成才檢查，而且要停在存完 checkpoint 之後，不要停在送到一半的時候。
    /// 送過通知的紀錄比較有用，最後一輪沒有新內容的話，看不出 Publish 和 SaveCheckpoint 的順序對不對。
    /// </remarks>
    /// <param name="context">插件執行時用的 <see cref="RecordingContext"/>。</param>
    /// <exception cref="PluginContractException">違反約定。所有問題一次列出來，一個一行。</exception>
    public static void CheckCalls(RecordingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var calls = context.Recorded;
        var items = context.Items;
        var problems = new List<string>();

        if (calls.All(c => c.Name != nameof(IPluginContext.ReportConnected)))
            problems.Add("沒有呼叫 ReportConnected，畫面會一直顯示「連線中」。連線和登入成功後要呼叫一次。");
        else if (!AlwaysFinishesCatchingUp(calls))
            problems.Add("連上或補漏之後沒有呼叫 CatchUpFinished，主程式不知道漏掉的送完了沒有。每次連上，把漏掉的都送完後要呼叫一次，沒有漏掉的也要。");

        if (LastIndexOf(calls, nameof(IPluginContext.Publish)) > LastIndexOf(calls, nameof(IPluginContext.SaveCheckpoint)))
            problems.Add("最後一次 Publish 之後沒有 SaveCheckpoint。每次送完都要存，而且要先 Publish 再 SaveCheckpoint，反過來的話，中間當掉就會漏掉通知。");

        if (items.Any(i => string.IsNullOrWhiteSpace(i.Id)))
            problems.Add("有通知的 Id 是空的，主程式不會收。用服務自己的編號，同一則內容每次都要一樣。");
        foreach (var id in items.Select(i => i.Id).Where(id => !string.IsNullOrWhiteSpace(id)).GroupBy(id => id).Where(same => same.Count() > 1).Select(same => same.Key))
            problems.Add($"通知的 Id「{OneLine(id)}」重複送了，主程式只會跳第一則。不同的內容要用不同的 Id，送過的要靠 checkpoint 跳過。");

        foreach (var problem in items.Select(i => FindAddressProblem(i.OpenUri)).OfType<string>().Distinct())
            problems.Add($"有通知的 OpenUri 不能用：{problem}。主程式不會打開，使用者點了只會看到通知清單。");

        ThrowIfAny(problems);
    }

    /// <summary>
    /// 檢查停止的時候會不會馬上停：執行插件，等它補完漏，再取消。
    /// 插件不理會取消、卡住執行緒，或根本不返回，也會在時間到時丟例外，不會跟著卡住。
    /// </summary>
    /// <remarks>停不下來的插件會留在背景繼續跑，到測試程式結束為止。插件一直沒有補完漏的話，等 10 秒就取消。</remarks>
    /// <param name="plugin">要檢查的插件，連到假的伺服器。</param>
    /// <param name="values">可以連上假伺服器的設定。</param>
    /// <param name="limit">取消後最多等多久，用真正的時間。主程式最多等 10 秒。</param>
    /// <returns>檢查完成的 task。</returns>
    /// <exception cref="PluginContractException">取消後沒有在時間內結束，或還沒取消就自己結束或丟例外。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> 不是正的。</exception>
    public static async Task CheckStopsQuicklyAsync(INotifierPlugin plugin, FieldValues values, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);

        var context = new RecordingContext(values);
        var (ending, error) = await RunAsync(ct => plugin.RunAsync(context, ct), HasCaughtUpAsync(context, times: 1), limit).ConfigureAwait(false);

        if (ending == Ending.Never)
            throw new PluginContractException(
                $"取消之後等了 {limit.TotalSeconds:0.#} 秒，RunAsync 還沒有結束。把收到的 CancellationToken 傳給每一個連線和等待的呼叫，也不要用 Wait() 或 Thread.Sleep 卡住執行緒。");
        if (ending == Ending.ByItself && error is null)
            throw new PluginContractException("還沒有取消，RunAsync 就自己結束了，主程式會當成插件壞掉。要一直執行到取消，斷線的話丟 PluginUnreachableException。");
        if (ending == Ending.ByItself)
            throw new PluginContractException("還沒有取消，RunAsync 就丟出例外，所以檢查不了停不停得下來。換成可以連上假伺服器的設定，或看內層例外修好插件。", error);
    }

    /// <summary>
    /// 檢查密碼和 token 有沒有跑到不該去的地方：log、通知、已讀的 Id、checkpoint、選項，以及例外和內層例外的文字。
    /// 這些都會存進檔案、寫進 log 或顯示在畫面上。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 會測試連線一次、載入每個欄位的選項一次，再執行兩次，每次到補漏完成為止。第二次接著第一次存的 checkpoint，
    /// 因為插件第一次只記位置，第二次才會送東西。假的伺服器每次被問都有新內容的話，檢查到的最多。
    /// </para>
    /// <para>
    /// 登入失敗時也要檢查，錯誤訊息最容易寫出密碼，所以另外用會登入失敗的假伺服器再呼叫一次。
    /// 只找得到原樣和 URL 編碼過的密碼，找不到換成 base64 或 hash 的。補漏完成之後才送的不會檢查。
    /// </para>
    /// </remarks>
    /// <param name="plugin">要檢查的插件，連到假的伺服器。</param>
    /// <param name="values">設定，裡面的密碼要是假的。</param>
    /// <param name="secrets">不能出現的文字，例如 <paramref name="values"/> 裡的假密碼，以及假伺服器發的 token。不要太短，免得剛好和別的文字一樣。</param>
    /// <returns>檢查完成的 task。</returns>
    /// <exception cref="PluginContractException">找到密碼。訊息只寫在哪裡找到，不會再印出密碼，也不會附上插件的例外。</exception>
    /// <exception cref="ArgumentException"><paramref name="secrets"/> 是空的，或裡面有空字串。</exception>
    public static async Task CheckNeverLogsSecretsAsync(INotifierPlugin plugin, FieldValues values, IReadOnlyList<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(secrets);
        if (secrets.Count == 0 || secrets.Any(string.IsNullOrEmpty))
            throw new ArgumentException("要給至少一個不能出現的文字，而且不能是空的，不然檢查不出東西。", nameof(secrets));

        var texts = new List<(string Place, string? Text)>();

        var (_, testError) = await RunAsync(ct => plugin.TestConnectionAsync(values, ct), Task.Delay(Patience), Patience).ConfigureAwait(false);
        texts.Add(("TestConnectionAsync 丟的例外", testError?.ToString()));

        foreach (var field in plugin.Fields.Where(f => f.LoadsChoices))
        {
            IReadOnlyList<FieldChoice> choices = [];
            var (_, loadError) = await RunAsync(
                async ct => choices = await plugin.LoadChoicesAsync(field.Key, values, ct).ConfigureAwait(false), Task.Delay(Patience), Patience).ConfigureAwait(false);
            texts.Add(("LoadChoicesAsync 丟的例外", loadError?.ToString()));
            texts.AddRange(choices.SelectMany(c => new[] { c.Value, c.Label }).Select(text => ("LoadChoicesAsync 回傳的選項", (string?)text)));
        }

        var context = new RecordingContext(values);
        for (var time = 1; time <= 2; time++)
        {
            var (ending, runError) = await RunAsync(ct => plugin.RunAsync(context, ct), HasCaughtUpAsync(context, time), Patience).ConfigureAwait(false);
            texts.Add(("RunAsync 丟的例外", runError?.ToString()));
            if (ending != Ending.AfterCancelling) break;
        }

        texts.AddRange(context.Recorded.SelectMany(TextsOf));

        ThrowIfAny([
            .. texts.Where(t => secrets.Any(secret => Contains(t.Text, secret))).Select(t => t.Place).Distinct()
                .Select(place => $"{place}裡有密碼或 token。這些文字會存進檔案、寫進 log 或顯示在畫面上，要拿掉。密碼只能用在連線。"),
        ]);
    }

    // 執行到 enough 完成或自己結束，然後取消，最多再等 limit。
    // 一定要在別的執行緒上執行，而且不能一直等它，因為插件可能卡住執行緒，或永遠不返回
    private static async Task<(Ending Ending, Exception? Error)> RunAsync(Func<CancellationToken, Task> action, Task enough, TimeSpan limit)
    {
        var cancellation = new CancellationTokenSource();
        var run = Task.Run(() => action(cancellation.Token), CancellationToken.None);

        await Task.WhenAny(run, enough).ConfigureAwait(false);
        if (run.IsCompleted) return (Ending.ByItself, await ErrorOfAsync(run).ConfigureAwait(false));

        // 不能用 Cancel()：插件登記的 callback 會在這裡執行，卡住的話就回不來了
        _ = cancellation.CancelAsync();
        return await Task.WhenAny(run, Task.Delay(limit, CancellationToken.None)).ConfigureAwait(false) == run
            ? (Ending.AfterCancelling, await ErrorOfAsync(run).ConfigureAwait(false))
            : (Ending.Never, null);
    }

    private static async Task<Exception?> ErrorOfAsync(Task finished)
    {
        try
        {
            await finished.ConfigureAwait(false);
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    // 最多等 Patience，因為插件可能永遠補不完
    private static async Task HasCaughtUpAsync(RecordingContext context, int times)
    {
        if (await context.WaitForAsync(calls => calls.Count(c => c == nameof(IPluginContext.CatchUpFinished)) >= times, giveUp: Task.Delay(Patience)).ConfigureAwait(false))
            await Task.Delay(SettlingTime).ConfigureAwait(false);
    }

    // 每次連上，以及每一則補的，後面都要有 CatchUpFinished，而且要在下一次連上之前
    private static bool AlwaysFinishesCatchingUp(IReadOnlyList<RecordingContext.Call> calls)
    {
        var isCatchingUp = false;
        foreach (var call in calls)
        {
            switch (call.Name)
            {
                case nameof(IPluginContext.ReportConnected) when isCatchingUp:
                    return false;
                case nameof(IPluginContext.ReportConnected):
                case nameof(IPluginContext.Publish) when call.Item!.IsCatchUp:
                    isCatchingUp = true;
                    break;
                case nameof(IPluginContext.CatchUpFinished):
                    isCatchingUp = false;
                    break;
            }
        }

        return !isCatchingUp;
    }

    private static int LastIndexOf(IReadOnlyList<RecordingContext.Call> calls, string name) =>
        calls.Select((call, index) => call.Name == name ? index : -1).DefaultIfEmpty(-1).Max();

    private static string? FindAddressProblem(Uri? address) =>
        FormRules.Check([AddressField], new Dictionary<string, string> { [AddressField.Key] = address?.OriginalString ?? "" }, _ => false)
            .Select(p => p.Message == "必填" ? "沒有網址" : p.Message).FirstOrDefault();

    private static IEnumerable<(string Place, string? Text)> TextsOf(RecordingContext.Call call) => call.Item is not { } item
        ? [($"{call.Name} 的內容", call.Argument)]
        :
        [
            ("通知的 Id ", item.Id), ("通知的標題", item.Title), ("通知的內文", item.Body), ("通知的 OpenUri ", item.OpenUri?.OriginalString),
            ("通知的 Kind ", $"{item.Kind?.Unit} {item.Kind?.Name}"),
        ];

    private static bool Contains(string? text, string secret) =>
        text is not null && (text.Contains(secret, StringComparison.Ordinal) || Uri.UnescapeDataString(text).Contains(secret, StringComparison.Ordinal));

    private static string OneLine(string? text) => (text ?? "").ReplaceLineEndings("⏎");

    private static void ThrowIfAny(IReadOnlyList<string> problems)
    {
        if (problems.Count > 0) throw new PluginContractException(string.Join('\n', problems));
    }
}
