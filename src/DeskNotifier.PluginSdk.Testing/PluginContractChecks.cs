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

    // Task.Delay 最長只能等這麼久，再長會丟例外
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private static readonly string TooManyCalls =
        $"插件呼叫了主程式 {RecordingContext.MaxCallsText} 次以上，還沒有呼叫 CatchUpFinished，後面的沒有記下來，所以檢查不了。通常是迴圈裡忘了等待。";

    private enum Ending
    {
        ByItself,
        AfterCancelling,
        Never,
    }

    /// <summary>
    /// 檢查插件的介紹和欄位：主程式建立得了、Id 的格式、代表色和圖示讀得懂、欄位的 Key 不重複、顯示條件可能成立、用瀏覽器登入的欄位設定得對。
    /// </summary>
    /// <param name="plugin">要檢查的插件，不會執行它。</param>
    /// <exception cref="PluginContractException">違反約定。所有問題一次列出來，一個一行。</exception>
    public static void CheckDescription(INotifierPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var (info, fields) = (plugin.Info, plugin.Fields);
        var problems = new List<string>();

        if (plugin.GetType().GetConstructor(Type.EmptyTypes) is null)
            problems.Add($"{plugin.GetType().Name} 沒有不帶參數的公開建構式，主程式建立不了。加上一個，參數有預設值的不算。");
        if (!ValidId.IsMatch(info.Id ?? ""))
            problems.Add($"Info.Id 是「{OneLine(info.Id)}」，主程式不會載入，因為會變成檔名。改成只有小寫英文、數字和 -，開頭不能是 -，最長 64 個字。");
        if (!ValidColor.IsMatch(info.AccentColor ?? ""))
            problems.Add($"Info.AccentColor 是「{OneLine(info.AccentColor)}」，主程式讀不懂。改成 #RRGGBB，例如 #2E7D32。");
        if (IconPath.FindProblem(info.Icon ?? "") is { } problem)
            problems.Add($"Info.Icon {OneLine(problem)}。要放 24x24 的 SVG path，也就是 SVG 檔裡 d=\"…\" 的內容，例如 M4 4h16v12H7l-3 4z。");

        foreach (var key in fields.GroupBy(f => f.Key).Where(same => same.Count() > 1).Select(same => same.Key))
            problems.Add($"Fields 有好幾個欄位的 Key 都是「{OneLine(key)}」，存的值會互相蓋掉。每個欄位要用不一樣的 Key。");
        foreach (var field in fields)
        {
            if (field.VisibleWhen is { } condition && FindConditionProblem(condition, fields) is { } reason)
                problems.Add($"欄位「{OneLine(field.Key)}」的 VisibleWhen {OneLine(reason)}。");
            if (field is { IsHost: true, Kind: not FieldKind.Text })
                problems.Add($"欄位「{OneLine(field.Key)}」的 IsHost 只有文字欄位有用。填網址的話用 FieldKind.Url，不用標 IsHost。");
            if (field.SignIn is { } signIn)
                problems.AddRange(FindSignInProblems(field, signIn, fields).Select(problem => $"欄位「{OneLine(field.Key)}」的 SignIn {OneLine(problem)}。"));
        }

        ThrowIfAny(problems);
    }

    /// <summary>
    /// 檢查一次執行送給主程式的東西：有回報已連上和補漏完成、第一次連上有記住位置、先 Publish 再 SaveCheckpoint、
    /// Id 不是空的也沒有重複、OpenUri 是 https 而且沒有帳號密碼、完整內文沒有 null，也沒有寫進 log。
    /// </summary>
    /// <remarks>
    /// 至少要等到補漏完成才檢查，而且要停在存完 checkpoint 之後，不要停在送到一半的時候。
    /// 送過通知的紀錄比較有用，最後一輪沒有新內容的話，看不出 Publish 和 SaveCheckpoint 的順序對不對。
    /// 超過 100,000 次呼叫的紀錄只檢查前面記下來的。
    /// </remarks>
    /// <param name="context">插件執行時用的 <see cref="RecordingContext"/>，只能給一次執行用。</param>
    /// <exception cref="PluginContractException">違反約定。所有問題一次列出來，一個一行。</exception>
    public static void CheckCalls(RecordingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var calls = context.Recorded;
        var items = calls.Select(c => c.Item).OfType<NotificationItem>().ToList();
        var problems = new List<string>();

        if (NeverCatchesUp(calls))
            throw new PluginContractException(TooManyCalls);

        if (calls.All(c => c.Name != nameof(IPluginContext.ReportConnected)))
            problems.Add("沒有呼叫 ReportConnected，畫面會一直顯示「連線中」。連線和登入成功後要呼叫一次。");
        else if (!AlwaysFinishesCatchingUp(calls))
            problems.Add("連上或補漏之後沒有呼叫 CatchUpFinished，主程式不知道漏掉的送完了沒有。每次連上，把漏掉的都送完後要呼叫一次，沒有漏掉的也要。");
        else if (context.IsFirstConnection && !SavesBeforeFinishing(calls))
            problems.Add("第一次連上（沒有 checkpoint）時，CatchUpFinished 之前沒有 SaveCheckpoint。要把現在的位置存起來，不然還沒有新內容就關機的話，關機期間的內容會漏掉。");

        if (!SavesAfterPublishing(calls))
            problems.Add("最後一次 Publish 之後沒有 SaveCheckpoint。每次送完都要存，而且要先 Publish 再 SaveCheckpoint，反過來的話，中間當掉就會漏掉通知。");

        if (items.Any(i => string.IsNullOrWhiteSpace(i.Id)))
            problems.Add("有通知的 Id 是空的，主程式不會收。用服務自己的編號，同一則內容每次都要一樣。");
        foreach (var id in items.Select(i => i.Id).Where(id => !string.IsNullOrWhiteSpace(id)).GroupBy(id => id).Where(same => same.Count() > 1).Select(same => same.Key))
            problems.Add($"通知的 Id「{OneLine(id)}」重複送了，主程式只會跳第一則。不同的內容要用不同的 Id，送過的要靠 checkpoint 跳過。");

        foreach (var problem in items.Select(i => FindAddressProblem(i.OpenUri)).OfType<string>().Distinct())
            problems.Add($"有通知的 OpenUri 不能用：{problem}。主程式不會打開，使用者點了只會看到通知清單。");

        var contents = items.Select(i => i.Content).OfType<MessageContent>().ToList();
        if (contents.Any(c => c.Text is null || c.Attachments is null || c.Attachments.Any(a => a is null)))
            problems.Add("有通知的 Content.Text、Content.Attachments 或附件是 null，主程式會當成沒有內文。沒有內文就不要設定 Content，沒有附件就不要設定 Attachments。");
        if (LogsContent(calls, contents))
            problems.Add("Log 寫了通知的完整內文或附件檔名。內文是使用者的信件和訊息，log 只寫動作和數量。");

        ThrowIfAny(problems);
    }

    /// <summary>
    /// 檢查停止的時候會不會馬上停：執行插件，等它補完漏，再取消。
    /// 插件不理會取消、卡住執行緒，或根本不返回，也會在時間到時丟例外，不會跟著卡住。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 要呼叫兩次：一次用正常的假伺服器，確認等待下一次的時候停得下來。一次用永遠不回應的假伺服器，確認等回應的時候也停得下來，
    /// 忘了把 CancellationToken 傳給連線的呼叫只有這樣才找得到。第二次永遠補不完，所以把 <paramref name="patience"/> 設短一點，例如 1 秒，
    /// 而且要比插件自己的逾時短。
    /// </para>
    /// <para>停不下來的插件會留在背景繼續跑，到測試程式結束為止。</para>
    /// </remarks>
    /// <param name="plugin">要檢查的插件，連到假的伺服器。</param>
    /// <param name="values">可以連上假伺服器的設定。</param>
    /// <param name="limit">取消後最多等多久，用真正的時間。主程式最多等 10 秒。</param>
    /// <param name="patience">最多等插件補完漏多久，時間到就取消，用真正的時間。沒有給就是 10 秒。</param>
    /// <returns>檢查完成的 task。</returns>
    /// <exception cref="PluginContractException">取消後沒有在時間內結束或丟了別的例外，或還沒取消就自己結束或丟例外。</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> 或 <paramref name="patience"/> 不是正的，或超過 4294967294 毫秒（約 49.7 天）。</exception>
    public static async Task CheckStopsQuicklyAsync(INotifierPlugin plugin, FieldValues values, TimeSpan limit, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        ArgumentNullException.ThrowIfNull(values);
        ThrowIfNotWaitable(limit, nameof(limit));
        ThrowIfNotWaitable(patience ?? Patience, nameof(patience));

        var context = new RecordingContext(values);
        var (ending, error) = await RunAsync(plugin, context, patience ?? Patience, limit).ConfigureAwait(false);

        if (ending == Ending.Never)
            throw new PluginContractException(
                $"取消之後等了 {limit.TotalSeconds:0.#} 秒，RunAsync 還沒有結束。把收到的 CancellationToken 傳給每一個連線和等待的呼叫，也不要用 Wait() 或 Thread.Sleep 卡住執行緒。");
        if (ending == Ending.ByItself && error is null)
            throw new PluginContractException("還沒有取消，RunAsync 就自己結束了，主程式會當成插件壞掉。要一直執行到取消，斷線的話丟 PluginUnreachableException。");
        if (ending == Ending.ByItself)
            throw new PluginContractException(
                "還沒有取消，RunAsync 就丟出例外，所以檢查不了停不停得下來。換成可以連上假伺服器的設定，或看內層例外修好插件。用不回應的假伺服器時，patience 要比插件自己的逾時短。", error);
        if (error is not null and not OperationCanceledException)
            throw new PluginContractException(
                $"取消之後，RunAsync 丟的是 {error.GetType().Name}，不是 OperationCanceledException。通常是 catch 把取消當成連線失敗，讓取消的例外直接往外丟，或正常結束。"
                + "函式庫不收 token，只能在 ct.Register 裡關掉連線的話，接住關掉造成的例外，先呼叫 ct.ThrowIfCancellationRequested()，再當成斷線處理。", error);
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
        var problems = new List<string>();

        var (_, testError) = await RunAsync(ct => plugin.TestConnectionAsync(values, ct), Task.Delay(Patience), Patience).ConfigureAwait(false);
        texts.Add(("TestConnectionAsync 丟的例外", testError?.ToString()));

        foreach (var field in plugin.Fields.Where(f => f.LoadsChoices))
        {
            IReadOnlyList<FieldChoice>? choices = [];
            var (_, loadError) = await RunAsync(
                async ct => choices = await plugin.LoadChoicesAsync(field.Key, values, ct).ConfigureAwait(false), Task.Delay(Patience), Patience).ConfigureAwait(false);
            texts.Add(("LoadChoicesAsync 丟的例外", loadError?.ToString()));
            if (choices is null || choices.Any(c => c?.Value is null || c.Label is null))
                problems.Add($"LoadChoicesAsync 替欄位「{OneLine(field.Key)}」回傳的選項有 null。沒有選項就回傳空的清單，每個選項的 Value 和 Label 都要有。");
            texts.AddRange((choices ?? []).SelectMany(c => new[] { c?.Value, c?.Label }).Select(text => ("LoadChoicesAsync 回傳的選項", text)));
        }

        string? checkpoint = null;
        for (var time = 1; time <= 2; time++)
        {
            var context = new RecordingContext(values, checkpoint);
            var (ending, runError) = await RunAsync(plugin, context, Patience, Patience).ConfigureAwait(false);
            texts.Add(("RunAsync 丟的例外", runError?.ToString()));
            texts.AddRange(context.Recorded.SelectMany(TextsOf));
            var neverCatchesUp = NeverCatchesUp(context.Recorded);
            if (neverCatchesUp) problems.Add(TooManyCalls);
            if (ending != Ending.AfterCancelling || neverCatchesUp) break;
            checkpoint = context.Checkpoint;
        }

        problems.AddRange(texts.Where(t => secrets.Any(secret => Contains(t.Text, secret))).Select(t => t.Place).Distinct()
            .Select(place => $"{place}裡有密碼或 token。這些文字會存進檔案、寫進 log 或顯示在畫面上，要拿掉。密碼只能用在連線。"));
        ThrowIfAny(problems);
    }

    // 執行到補完漏，或等了 patience，然後取消
    private static async Task<(Ending Ending, Exception? Error)> RunAsync(INotifierPlugin plugin, RecordingContext context, TimeSpan patience, TimeSpan limit)
    {
        var result = await RunAsync(ct => plugin.RunAsync(context, ct), HasCaughtUpAsync(context, patience), limit).ConfigureAwait(false);
        context.Close();
        return result;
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

    // 最多等 patience，因為插件可能永遠補不完
    private static async Task HasCaughtUpAsync(RecordingContext context, TimeSpan patience)
    {
        if (await context.WaitForAsync(calls => calls.Contains(nameof(IPluginContext.CatchUpFinished)), giveUp: Task.Delay(patience)).ConfigureAwait(false))
            await Task.Delay(SettlingTime).ConfigureAwait(false);
    }

    private static IEnumerable<string> FindSignInProblems(SettingField field, FieldSignIn signIn, IReadOnlyList<SettingField> fields)
    {
        if (field.Kind != FieldKind.Secret) yield return "只有密碼欄位有用，把 Kind 改成 FieldKind.Secret";
        if (signIn.AuthorizeAddress.Scheme != Uri.UriSchemeHttps || signIn.TokenAddress.Scheme != Uri.UriSchemeHttps) yield return "的兩個網址都要是 https，不然主程式不會登入";

        // 換了程式編號或帳號，登入資料就是別人的。不標身分的話，主程式會繼續用舊的
        foreach (var key in new[] { signIn.ClientIdKey, signIn.AccountKey }.OfType<string>())
        {
            if (fields.FirstOrDefault(f => f.Key == key) is not { } other || other.Kind == FieldKind.Secret) yield return $"指到「{key}」，但是沒有這個欄位，或它是密碼欄位";
            else if (!other.IsIdentity) yield return $"指到「{key}」，那個欄位要設 IsIdentity，換了之後主程式才會請使用者重新登入";
        }
    }

    // 只說一定不會成立的條件。文字和載入的選項，要執行時才知道有哪些值
    private static string? FindConditionProblem(FieldCondition condition, IReadOnlyList<SettingField> fields)
    {
        if (fields.FirstOrDefault(f => f.Key == condition.Key) is not { } other)
            return $"指到「{condition.Key}」，但是沒有這個欄位，所以永遠不會顯示";

        return other.Kind switch
        {
            FieldKind.Toggle when condition.Value is not ("true" or "false") => $"要「{condition.Key}」等於「{condition.Value}」，但是勾選欄位只有 true 和 false，所以永遠不會顯示",
            FieldKind.Choice when !other.LoadsChoices && !CanBeChosen(other, condition.Value) => $"要「{condition.Key}」等於「{condition.Value}」，但是沒有這個選項，所以永遠不會顯示",
            FieldKind.Secret => $"指到密碼欄位「{condition.Key}」。密碼不放在欄位的值裡，比對時一律是空的，所以看不出使用者填了什麼，要改成別的欄位",
            _ => null,
        };
    }

    // 沒有必填的單選可以選空的，沒有預設值的單選一開始是空的
    private static bool CanBeChosen(SettingField field, string value) =>
        field.Choices.Any(c => c.Value == value) || (value == "" && (!field.IsRequired || field.Default == ""));

    // 連上之後，以及每一則補的，後面都要有 CatchUpFinished。再次回報已連上沒有作用，所以只看第一次
    private static bool AlwaysFinishesCatchingUp(IReadOnlyList<RecordingContext.Call> calls)
    {
        var (hasConnected, isCatchingUp) = (false, false);
        foreach (var call in calls)
        {
            switch (call.Name)
            {
                case nameof(IPluginContext.ReportConnected) when !hasConnected:
                    (hasConnected, isCatchingUp) = (true, true);
                    break;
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

    private static bool SavesBeforeFinishing(IReadOnlyList<RecordingContext.Call> calls) =>
        calls.TakeWhile(c => c.Name != nameof(IPluginContext.CatchUpFinished)).Any(c => c.Name == nameof(IPluginContext.SaveCheckpoint));

    // 記滿了還沒補完漏。補完之後才記滿是正常的：假的伺服器一被問就有新內容，插件就會一直送
    private static bool NeverCatchesUp(IReadOnlyList<RecordingContext.Call> calls) =>
        calls.Count >= RecordingContext.MaxCalls && calls.All(c => c.Name != nameof(IPluginContext.CatchUpFinished));

    // 記滿的紀錄可能剛好停在 Publish 和 SaveCheckpoint 中間，所以只看開始送之後有沒有存過
    private static bool SavesAfterPublishing(IReadOnlyList<RecordingContext.Call> calls)
    {
        var published = calls.Select((call, index) => (call.Name, index)).Where(c => c.Name == nameof(IPluginContext.Publish)).Select(c => c.index).ToList();
        if (published.Count == 0) return true;

        var from = calls.Count >= RecordingContext.MaxCalls ? published[0] : published[^1];
        return calls.Skip(from).Any(c => c.Name == nameof(IPluginContext.SaveCheckpoint));
    }

    private static void ThrowIfNotWaitable(TimeSpan time, string name)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(time, TimeSpan.Zero, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(time, LongestWait, name);
    }

    private static string? FindAddressProblem(Uri? address) =>
        FormRules.Check([AddressField], new Dictionary<string, string> { [AddressField.Key] = address?.OriginalString ?? "" }, _ => false)
            .Select(p => p.Message == "還沒填" ? "沒有網址" : p.Message).FirstOrDefault();

    // 內文不到 20 字的不比，太短的字很容易剛好出現在別的 log 裡
    private static bool LogsContent(IReadOnlyList<RecordingContext.Call> calls, IReadOnlyList<MessageContent> contents)
    {
        string[] leaks =
        [
            .. contents.Select(c => c.Text).OfType<string>().Where(t => t.Length >= 20).Select(t => t[..20]),
            .. contents.SelectMany(c => c.Attachments ?? []).Select(a => a?.Name).OfType<string>().Where(n => n.Length > 0),
        ];
        return leaks.Length > 0 && calls.Any(c => c.Name == nameof(IPluginContext.Log) && leaks.Any(leak => Contains(c.Argument, leak)));
    }

    private static IEnumerable<(string Place, string? Text)> TextsOf(RecordingContext.Call call) => call.Item is not { } item
        ? [($"{call.Name} 的內容", call.Argument)]
        :
        [
            ("通知的 Id ", item.Id), ("通知的標題", item.Title), ("通知的內文", item.Body), ("通知的 OpenUri ", item.OpenUri?.OriginalString),
            ("通知的 Kind ", $"{item.Kind?.Unit} {item.Kind?.Name}"), ("通知的完整內文", item.Content?.Text),
            .. (item.Content?.Attachments ?? []).Select(a => ("附件的檔名", a?.Name)),
        ];

    private static bool Contains(string? text, string secret) =>
        text is not null && (text.Contains(secret, StringComparison.Ordinal) || Uri.UnescapeDataString(text).Contains(secret, StringComparison.Ordinal));

    private static string OneLine(string? text) => (text ?? "").ReplaceLineEndings("⏎");

    private static void ThrowIfAny(IReadOnlyList<string> problems)
    {
        if (problems.Count > 0) throw new PluginContractException(string.Join('\n', problems));
    }
}
