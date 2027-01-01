using System.Diagnostics;
using System.Threading.Channels;
using DeskKit.Forms;

namespace DeskNotifier.PluginSdk;

/// <summary>一次查詢的結果。</summary>
/// <remarks>
/// 以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數。
/// 每個部分都不能是 null，清單裡也不能有 null，不然 <see cref="PollingNotifierPlugin"/> 會丟 <see cref="InvalidOperationException"/>。
/// </remarks>
/// <param name="Checkpoint">
/// 看到哪裡了，下次查詢時會原樣放在 <see cref="PollRequest.Checkpoint"/>。
/// 沒有新內容時回傳和這次一樣的，還沒有任何內容時也要回傳一個位置，例如 <c>0</c>。會存成沒有加密的檔案，所以不能有密碼或 token。
/// </param>
/// <param name="Items">
/// 上次之後的新內容，舊的在前面。沒有就是空的。
/// <see cref="NotificationItem.IsCatchUp"/> 由 <see cref="PollingNotifierPlugin"/> 決定，這裡填什麼都會被蓋掉。
/// </param>
public sealed record PollResult(string Checkpoint, IReadOnlyList<NotificationItem> Items)
{
    /// <summary>
    /// 已經在別的地方讀過的 <see cref="NotificationItem.Id"/>，預設是空的。不確定主程式有沒有跳過也可以放，沒有送過的會忽略。
    /// 要知道哪些變成已讀，可以把還沒讀的 Id 記在 <see cref="Checkpoint"/>，下一輪再問服務那幾則讀過了沒有。
    /// </summary>
    public IReadOnlyList<string> ReadElsewhere { get; init; } = [];

    /// <summary>
    /// 在來源刪掉了的 <see cref="NotificationItem.Id"/>，例如傳的人刪掉訊息、信被刪掉或搬走，預設是空的。
    /// 用法和 <see cref="ReadElsewhere"/> 一樣。分不出是讀過還是刪掉的，預設放 <see cref="ReadElsewhere"/>，因為刪掉的找不回來。
    /// 寧可少留、不要留下可能已經刪掉的內容時，才放這裡。
    /// </summary>
    public IReadOnlyList<string> DeletedElsewhere { get; init; } = [];
}

/// <summary>
/// 只能定時查詢的服務用的基底類別，大部分服務都是這一種。
/// 只要寫多久查一次（<see cref="GetInterval"/>），以及從上次到現在有哪些新的（<see cref="PollAsync"/>）。
/// 等待、補漏、存 checkpoint 和停止都由這裡處理。
/// </summary>
/// <remarks>
/// <para>
/// 每次 <see cref="RunAsync"/> 的第一輪算補漏，第一次查詢成功才回報已連上。每一輪的順序固定：
/// 送出新內容、標記已讀、標記在來源刪掉的，checkpoint 有變才存。第一輪最後回報補漏完成，沒有漏掉的也會。
/// </para>
/// <para>
/// 使用者按了「重新整理」就不等了，馬上查下一輪。正在查的話，查完再查一次。
/// </para>
/// <para>
/// 沒有存過 checkpoint 的時候（使用者剛設定好，或換了帳號），第一輪只記住位置，
/// 不會送出 <see cref="PollResult.Items"/>，免得以前沒讀的舊內容一次全部跳出來。
/// </para>
/// <para>
/// 這個類別不會在物件裡存狀態，所以可以同時執行好幾個 <see cref="RunAsync"/>。繼承的類別也不要存，
/// 想重複使用的連線放在 <see cref="PollRequest.Session"/>。
/// </para>
/// </remarks>
public abstract class PollingNotifierPlugin : INotifierPlugin
{
    private static readonly TimeSpan ShortestInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestInterval = TimeSpan.FromDays(1);

    private readonly TimeProvider _time;

    /// <summary>建立插件，不會開始查詢。</summary>
    /// <param name="time">
    /// 等待用的時間，測試時可以換成假的。沒有給就用系統時間。
    /// 繼承的類別另外要有一個沒有參數的公開建構式，主程式用那一個建立插件。
    /// </param>
    protected PollingNotifierPlugin(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public abstract PluginInfo Info { get; }

    /// <inheritdoc />
    public abstract IReadOnlyList<SettingField> Fields { get; }

    /// <summary>試著連線和登入。預設是查詢一次，<see cref="PollRequest.Checkpoint"/> 是 null，結果不會送出去。</summary>
    /// <remarks>服務有更簡單的做法時才需要改寫，例如「我是誰」這種 API。例外怎麼處理，看 <see cref="INotifierPlugin.TestConnectionAsync"/>。</remarks>
    /// <param name="values">畫面上的內容，可能還沒存，也可能還沒填完。</param>
    /// <param name="ct">使用者關掉畫面或時間到時取消。</param>
    /// <returns>成功時完成的 task。</returns>
    public virtual async Task TestConnectionAsync(FieldValues values, CancellationToken ct)
    {
        var session = new PollSession(TraceLog);
        try
        {
            ThrowIfIncomplete(await PollAsync(new PollRequest(values, null, session, TraceLog, _ => { }), ct).ConfigureAwait(false));
        }
        finally
        {
            session.End();
        }
    }

    /// <summary>從服務取得選項。有 <see cref="SettingField.LoadsChoices"/> 的欄位時一定要改寫，其他插件不用管。</summary>
    /// <remarks>例外怎麼處理，看 <see cref="INotifierPlugin.LoadChoicesAsync"/>。</remarks>
    /// <param name="fieldKey">哪一個欄位的選項。</param>
    /// <param name="values">畫面上的內容，可能還沒存，也可能還沒填完。</param>
    /// <param name="ct">使用者關掉畫面或時間到時取消。</param>
    /// <returns>選項，順序就是畫面上的順序。</returns>
    /// <exception cref="NotSupportedException">沒有改寫這個方法。</exception>
    public virtual Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
        Task.FromException<IReadOnlyList<FieldChoice>>(
            new NotSupportedException($"欄位 {fieldKey} 要載入選項，但是 {GetType().Name} 沒有改寫 {nameof(LoadChoicesAsync)}。"));

    /// <summary>下載通知裡的一個檔案。預設是沒有檔案可以下載。</summary>
    /// <remarks>要怎麼寫，看 <see cref="INotifierPlugin.LoadFileAsync"/>。不會拿到 <see cref="PollRequest.Session"/>，可能和查詢同時執行，要另外連線。</remarks>
    /// <param name="reference">插件自己的代號，原樣交回來。</param>
    /// <param name="values">存好的設定。</param>
    /// <param name="destination">檔案寫到這裡，邊下載邊寫。</param>
    /// <param name="ct">使用者關掉那則通知、取消下載，或時間到時取消。</param>
    /// <returns>寫完是 true。檔案不見了、沒有權限，或不認得代號是 false。</returns>
    public virtual Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct) => Task.FromResult(false);

    /// <summary>一直查詢到 <paramref name="ct"/> 取消。順序和規則寫在 <see cref="PollingNotifierPlugin"/> 的說明。</summary>
    /// <remarks>
    /// 等待下一次查詢時取消，會馬上結束。正在查詢時取消，要等 <see cref="PollAsync"/> 結束，所以那裡一定要理會它收到的 token。
    /// 取消之後才查到的結果不會送出去，下次會再查到。
    /// </remarks>
    /// <param name="context">設定值，以及和主程式溝通的方法。</param>
    /// <param name="ct">要停止時取消。</param>
    /// <returns>不會正常完成，取消時以 <see cref="OperationCanceledException"/> 結束。</returns>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="InvalidOperationException"><see cref="PollAsync"/> 回傳的東西裡有 null。</exception>
    /// <exception cref="Exception"><see cref="GetInterval"/> 和 <see cref="PollAsync"/> 丟的例外原樣往外丟，由主程式決定要不要重試。</exception>
    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var interval = GetInterval(context.Values);
        if (interval < ShortestInterval) interval = ShortestInterval;
        if (interval > LongestInterval) interval = LongestInterval;

        // 一開始就讀，主程式才知道這個插件會處理「重新整理」
        var refreshes = context.RefreshRequests;
        var checkpoint = context.LoadCheckpoint();
        var session = new PollSession(context.Log);
        try
        {
            for (bool isCatchUp = true, isRefresh = false; ; isCatchUp = false)
            {
                var saved = checkpoint;
                var request = new PollRequest(context.Values, checkpoint, session, context.Log, value =>
                {
                    saved = value;
                    context.SaveCheckpoint(value);
                });
                var result = await PollAsync(request, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                ThrowIfIncomplete(result);

                if (isCatchUp) context.ReportConnected();
                if (checkpoint is not null) Send(context, result, isCatchUp);
                if (result.Checkpoint != saved) context.SaveCheckpoint(result.Checkpoint);
                if (isCatchUp) context.CatchUpFinished();
                if (isRefresh) context.RefreshFinished();

                checkpoint = await WaitForNextPollAsync(context, refreshes, session, result.Checkpoint, interval, ct).ConfigureAwait(false);

                // 等的時候按了「重新整理」，接著這一輪就是。查詢途中才按的還在通道裡，查完會再查一次
                isRefresh = TakeAll(refreshes).Count > 0;
            }
        }
        finally
        {
            await HandOverTrashAsync(context, session).ConfigureAwait(false);
            session.End();
        }
    }

    /// <summary>多久查一次。每次 <see cref="RunAsync"/> 開始時問一次，使用者改了設定會重新執行，所以會再問。</summary>
    /// <param name="values">使用者存好的設定。</param>
    /// <returns>
    /// 上一次查完到下一次開始的時間，建議 1 分鐘以上。
    /// 小於 10 秒（包含 0 和負的）一律當成 10 秒，寫錯的插件才不會一直打別人的伺服器。超過 1 天當成 1 天。
    /// </returns>
    protected abstract TimeSpan GetInterval(FieldValues values);

    /// <summary>從上次到現在，有哪些新的。</summary>
    /// <remarks>
    /// 在 thread pool 上呼叫，同一次 <see cref="RunAsync"/> 裡不會同時呼叫兩次。
    /// 但是測試連線和其他的 <see cref="RunAsync"/> 可能同時在呼叫，所以不要在物件裡存狀態。
    /// </remarks>
    /// <param name="request">設定、上次看到哪裡，以及這次執行共用的連線。</param>
    /// <param name="ct">要停止時取消。每個連線的呼叫都要傳進去，不然停不下來。</param>
    /// <returns>新內容，以及看到哪裡。不能是 null。</returns>
    /// <exception cref="PluginUnreachableException">連不到，或登入過期。主程式會自動重試，重試時會重新登入。</exception>
    /// <exception cref="PluginSignInException">登入失敗。主程式不會自動重試，會請使用者重新輸入。</exception>
    protected abstract Task<PollResult> PollAsync(PollRequest request, CancellationToken ct);

    /// <summary>
    /// 使用者在主程式把通知標成已讀或未讀了，讓來源跟著改。兩輪查詢中間有變動就呼叫，查詢的時間不會因此提早或延後。
    /// 預設什麼都不做。
    /// </summary>
    /// <remarks>
    /// 和 <see cref="PollAsync"/> 一樣在 thread pool 上呼叫，同一次 <see cref="RunAsync"/> 裡不會和查詢同時呼叫。
    /// 丟出例外的話，主程式會寫進 log，這些變動就不再處理，查詢照常進行。用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 0.16.0 以上。
    /// </remarks>
    /// <param name="request">設定、上一輪查詢存的 checkpoint，以及查詢時放進 <see cref="PollRequest.Session"/> 的連線，可以沿用。</param>
    /// <param name="changes">這段時間的變動，照發生的順序。同一則可能出現兩次，以後面的為準。</param>
    /// <param name="ct">要停止時取消。</param>
    /// <returns>新的 checkpoint，沒有要改就回傳 <see cref="PollRequest.Checkpoint"/>。不能是 null。</returns>
    protected virtual Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
        Task.FromResult(request.Checkpoint!);

    /// <summary>
    /// 使用者在主程式把通知移到回收桶或移回收件夾了，讓來源跟著刪掉或移回來。時機和 <see cref="SyncReadAsync"/> 一樣，兩種都有的時候先處理已讀。
    /// 預設什麼都不做。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 這會動到使用者原本的資料，所以要加一個開關欄位，預設關閉。先用 <see cref="PollRequest.SaveCheckpoint"/> 記下要做什麼再動手，
    /// 做到一半斷線或程式被關掉，下次才接得下去。
    /// </para>
    /// <para>
    /// 這一次執行要結束了，例如查詢失敗，還有沒處理的話，會用已經取消的 <paramref name="ct"/> 呼叫，這時候只來得及記下來。
    /// </para>
    /// <para>其他規則和 <see cref="SyncReadAsync"/> 一樣。用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 1.8.0 以上。</para>
    /// </remarks>
    /// <param name="request">設定、最後存的 checkpoint，以及查詢時放進 <see cref="PollRequest.Session"/> 的連線，可以沿用。</param>
    /// <param name="changes">這段時間的變動，照發生的順序。同一則可能出現兩次，以後面的為準。</param>
    /// <param name="ct">要停止時取消。</param>
    /// <returns>新的 checkpoint，沒有要改就回傳 <see cref="PollRequest.Checkpoint"/>。不能是 null。</returns>
    protected virtual Task<string> SyncTrashAsync(PollRequest request, IReadOnlyList<TrashChange> changes, CancellationToken ct) =>
        Task.FromResult(request.Checkpoint!);

    // 等到下一輪的時間，或使用者按了「重新整理」。中間有變動就同步，下一輪的時間不變
    private async Task<string> WaitForNextPollAsync(
        IPluginContext context, ChannelReader<RefreshRequest> refreshes, PollSession session, string checkpoint, TimeSpan interval, CancellationToken ct)
    {
        var (reads, trash) = (context.ReadChanges, context.TrashChanges);
        var due = _time.GetUtcNow() + interval;
        while (true)
        {
            var left = due - _time.GetUtcNow();
            if (left <= TimeSpan.Zero) return checkpoint;
            if (reads.Completion.IsCompleted && trash.Completion.IsCompleted && refreshes.Completion.IsCompleted)
            {
                await Task.Delay(left, _time, ct).ConfigureAwait(false);
                return checkpoint;
            }

            if (!await WaitForChangesAsync(reads, trash, refreshes, left, ct).ConfigureAwait(false)) return checkpoint;

            if (TakeAll(reads) is { Count: > 0 } readChanges)
                checkpoint = await SyncAsync(context, session, checkpoint, nameof(SyncReadAsync), "已讀狀態", r => SyncReadAsync(r, readChanges, ct), ct).ConfigureAwait(false);
            if (TakeAll(trash) is { Count: > 0 } trashChanges)
                checkpoint = await SyncAsync(context, session, checkpoint, nameof(SyncTrashAsync), "刪除或復原", r => SyncTrashAsync(r, trashChanges, ct), ct).ConfigureAwait(false);
            if (refreshes.TryPeek(out _)) return checkpoint;
        }
    }

    /// <returns>時間到了是 false。有變動、按了「重新整理」，或其中一個通道結束了是 true。</returns>
    private async Task<bool> WaitForChangesAsync(
        ChannelReader<ReadChange> reads, ChannelReader<TrashChange> trash, ChannelReader<RefreshRequest> refreshes, TimeSpan left, CancellationToken ct)
    {
        // 查詢的時候就來了的，不用等
        if (reads.TryPeek(out _) || trash.TryPeek(out _) || refreshes.TryPeek(out _)) return true;

        using var timeUp = new CancellationTokenSource(left, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, timeUp.Token);

        // 已經結束的通道會馬上回傳，等的話會一直空轉
        List<Task> waits = [];
        if (!reads.Completion.IsCompleted) waits.Add(reads.WaitToReadAsync(either.Token).AsTask());
        if (!trash.Completion.IsCompleted) waits.Add(trash.WaitToReadAsync(either.Token).AsTask());
        if (!refreshes.Completion.IsCompleted) waits.Add(refreshes.WaitToReadAsync(either.Token).AsTask());
        await Task.WhenAny(waits).ConfigureAwait(false);

        // 時間剛好到、又剛好有變動的話，先處理變動
        var hasChanges = waits.Any(w => w.IsCompletedSuccessfully);
        await either.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(waits).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ct.ThrowIfCancellationRequested();
        return hasChanges;
    }

    private static List<T> TakeAll<T>(ChannelReader<T> reader)
    {
        var changes = new List<T>();
        while (reader.TryRead(out var change)) changes.Add(change);
        return changes;
    }

    private async Task<string> SyncAsync(
        IPluginContext context, PollSession session, string checkpoint, string method, string what, Func<PollRequest, Task<string>> sync, CancellationToken ct)
    {
        var saved = checkpoint;
        var request = new PollRequest(context.Values, checkpoint, session, context.Log, value =>
        {
            saved = value;
            context.SaveCheckpoint(value);
        });
        string? synced;
        try
        {
            synced = await sync(request).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // 同步失敗不能讓通知停掉，記下來就好（已讀同步的設計「流程」）
            context.Log($"{what}沒有同步到來源：{PollSession.Describe(e)}");
            return saved;
        }

        ct.ThrowIfCancellationRequested();
        if (synced is null) throw new InvalidOperationException($"{GetType().Name} 的 {method} 回傳的 checkpoint 不能是 null。");
        if (synced != saved) context.SaveCheckpoint(synced);
        return synced;
    }

    // 查詢失敗或要停止時，還沒處理的刪除和復原不能不見。已讀不用，漏掉的下次在網頁看過就好
    private async Task HandOverTrashAsync(IPluginContext context, PollSession session)
    {
        if (TakeAll(context.TrashChanges) is not { Count: > 0 } changes || context.LoadCheckpoint() is not { } checkpoint) return;
        try
        {
            var request = new PollRequest(context.Values, checkpoint, session, context.Log, context.SaveCheckpoint);
            var synced = await SyncTrashAsync(request, changes, new CancellationToken(canceled: true)).ConfigureAwait(false);
            if (synced is not null && synced != checkpoint) context.SaveCheckpoint(synced);
        }
        catch (OperationCanceledException)
        {
            // 本來就只來得及記下來
        }
        catch (Exception e)
        {
            // 這時候可能正在往外丟真正的原因，例如連不上，不能蓋掉
            context.Log($"刪除或復原沒有記下來：{PollSession.Describe(e)}");
        }
    }

    private static void Send(IPluginContext context, PollResult result, bool isCatchUp)
    {
        foreach (var item in result.Items) context.Publish(item with { IsCatchUp = isCatchUp });
        foreach (var id in result.ReadElsewhere) context.MarkRead(id);
        foreach (var id in result.DeletedElsewhere) context.MarkDeleted(id);
    }

    // 沒有 checkpoint 就永遠算第一次，畫面上一切正常，但是不會有任何通知，所以要明講
    private void ThrowIfIncomplete(PollResult? result)
    {
        var problem = result switch
        {
            null => "PollResult 不能是 null",
            { Checkpoint: null } => "Checkpoint 不能是 null",
            { Items: null } => "Items 不能是 null",
            { ReadElsewhere: null } => "ReadElsewhere 不能是 null",
            { DeletedElsewhere: null } => "DeletedElsewhere 不能是 null",
            _ when result.Items.Contains(null) => "Items 裡不能有 null",
            _ when result.ReadElsewhere.Contains(null) => "ReadElsewhere 裡不能有 null",
            _ when result.DeletedElsewhere.Contains(null) => "DeletedElsewhere 裡不能有 null",
            _ => null,
        };
        if (problem is not null) throw new InvalidOperationException($"{GetType().Name} 的 PollAsync 回傳的 {problem}。");
    }

    private void TraceLog(string message) => Trace.WriteLine($"{GetType().Name} 測試連線：{message}");
}
