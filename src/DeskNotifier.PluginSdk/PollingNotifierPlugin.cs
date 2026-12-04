using DeskKit.Forms;

namespace DeskNotifier.PluginSdk;

/// <summary>一次查詢的結果。</summary>
/// <remarks>以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數。</remarks>
/// <param name="Checkpoint">
/// 看到哪裡了，下次查詢時會原樣交給 <see cref="PollingNotifierPlugin.PollAsync"/>。
/// 沒有新內容時回傳和這次一樣的。會存成沒有加密的檔案，所以不能有密碼或 token。
/// </param>
/// <param name="Items">
/// 上次之後的新內容，舊的在前面。沒有就是空的。
/// <see cref="NotificationItem.IsCatchUp"/> 由 <see cref="PollingNotifierPlugin"/> 決定，這裡填什麼都會被蓋掉。
/// </param>
public sealed record PollResult(string Checkpoint, IReadOnlyList<NotificationItem> Items)
{
    /// <summary>已經在別的地方讀過的 <see cref="NotificationItem.Id"/>，預設是空的。不確定主程式有沒有跳過也可以放，沒有送過的會忽略。</summary>
    public IReadOnlyList<string> ReadElsewhere { get; init; } = [];
}

/// <summary>
/// 只能定時查詢的服務用的基底類別，大部分服務都是這一種。
/// 只要寫多久查一次（<see cref="GetInterval"/>），以及從上次到現在有哪些新的（<see cref="PollAsync"/>）。
/// 等待、補漏、存 checkpoint 和停止都由這裡處理。
/// </summary>
/// <remarks>
/// <para>
/// 每次 <see cref="RunAsync"/> 的第一輪算補漏，第一次查詢成功才回報已連上。每一輪的順序固定：
/// 送出新內容、標記已讀，checkpoint 有變才存。第一輪最後回報補漏完成，沒有漏掉的也會。
/// </para>
/// <para>
/// 沒有存過 checkpoint 的時候（使用者剛設定好，或換了帳號），第一輪只記住位置，
/// 不會送出 <see cref="PollResult.Items"/>，免得以前沒讀的舊內容一次全部跳出來。
/// </para>
/// <para>這個類別不會在物件裡存狀態，所以可以同時執行好幾個 <see cref="RunAsync"/>。繼承的類別也不要存。</para>
/// </remarks>
public abstract class PollingNotifierPlugin : INotifierPlugin
{
    private static readonly TimeSpan ShortestInterval = TimeSpan.FromSeconds(10);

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

    /// <summary>試著連線和登入。預設是查詢一次，checkpoint 給 null，結果不會送出去。</summary>
    /// <remarks>服務有更簡單的做法時才需要改寫，例如「我是誰」這種 API。例外怎麼處理，看 <see cref="INotifierPlugin.TestConnectionAsync"/>。</remarks>
    /// <param name="values">畫面上的內容，可能還沒存，也可能還沒填完。</param>
    /// <param name="ct">使用者關掉畫面或時間到時取消。</param>
    /// <returns>成功時完成的 task。</returns>
    public virtual Task TestConnectionAsync(FieldValues values, CancellationToken ct) => PollAsync(values, null, ct);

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

    /// <summary>一直查詢到 <paramref name="ct"/> 取消。順序和規則寫在 <see cref="PollingNotifierPlugin"/> 的說明。</summary>
    /// <remarks>
    /// 等待下一次查詢時取消，會馬上結束。正在查詢時取消，要等 <see cref="PollAsync"/> 結束，所以那裡一定要理會它收到的 token。
    /// 取消之後才查到的結果不會送出去，下次會再查到。
    /// </remarks>
    /// <param name="context">設定值，以及和主程式溝通的方法。</param>
    /// <param name="ct">要停止時取消。</param>
    /// <returns>不會正常完成，取消時以 <see cref="OperationCanceledException"/> 結束。</returns>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> 取消了。</exception>
    /// <exception cref="Exception"><see cref="GetInterval"/> 和 <see cref="PollAsync"/> 丟的例外原樣往外丟，由主程式決定要不要重試。</exception>
    public async Task RunAsync(IPluginContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var interval = GetInterval(context.Values);
        if (interval < ShortestInterval) interval = ShortestInterval;

        var checkpoint = context.LoadCheckpoint();
        for (var isCatchUp = true; ; isCatchUp = false)
        {
            var result = await PollAsync(context.Values, checkpoint, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (isCatchUp) context.ReportConnected();
            if (checkpoint is not null) Send(context, result, isCatchUp);
            if (result.Checkpoint != checkpoint) context.SaveCheckpoint(result.Checkpoint);
            if (isCatchUp) context.CatchUpFinished();

            checkpoint = result.Checkpoint;
            await Task.Delay(interval, _time, ct).ConfigureAwait(false);
        }
    }

    /// <summary>多久查一次。每次 <see cref="RunAsync"/> 開始時問一次，使用者改了設定會重新執行，所以會再問。</summary>
    /// <param name="values">使用者存好的設定。</param>
    /// <returns>
    /// 上一次查完到下一次開始的時間，建議 1 分鐘以上。
    /// 小於 10 秒（包含 0 和負的）一律當成 10 秒，寫錯的插件才不會一直打別人的伺服器。
    /// </returns>
    protected abstract TimeSpan GetInterval(FieldValues values);

    /// <summary>從上次到現在，有哪些新的。</summary>
    /// <remarks>
    /// 在 thread pool 上呼叫，同一次 <see cref="RunAsync"/> 裡不會同時呼叫兩次。
    /// 但是測試連線和其他的 <see cref="RunAsync"/> 可能同時在呼叫，所以不要在物件裡存狀態。
    /// </remarks>
    /// <param name="values">使用者的設定。測試連線時是畫面上還沒存的內容。</param>
    /// <param name="checkpoint">
    /// 上次回傳的 <see cref="PollResult.Checkpoint"/>，重開程式之後也還在。第一次是 null，這時只要回傳現在的位置，不要回傳舊的內容。
    /// 可能是舊版插件存的，看不懂的話當成 null 處理。
    /// </param>
    /// <param name="ct">要停止時取消。每個連線的呼叫都要傳進去，不然停不下來。</param>
    /// <returns>新內容，以及看到哪裡。</returns>
    /// <exception cref="PluginUnreachableException">連不到。主程式會自動重試。</exception>
    /// <exception cref="PluginSignInException">登入失敗。主程式不會自動重試，會請使用者重新輸入。</exception>
    protected abstract Task<PollResult> PollAsync(FieldValues values, string? checkpoint, CancellationToken ct);

    private static void Send(IPluginContext context, PollResult result, bool isCatchUp)
    {
        foreach (var item in result.Items) context.Publish(item with { IsCatchUp = isCatchUp });
        foreach (var id in result.ReadElsewhere) context.MarkRead(id);
    }
}
