using System.Threading.Channels;
using DeskKit.Forms;

namespace DeskNotifier.PluginSdk;

/// <summary>主程式給插件的東西：設定值、上次看到哪裡，以及把新內容送給主程式的方法。由主程式實作，插件只會用到。</summary>
/// <remarks>
/// <para>
/// 所有成員都可以從任何執行緒呼叫，也可以同時呼叫，會馬上返回。
/// 存檔失敗這類主程式自己的問題，由主程式記到 log，不會丟例外給插件。
/// </para>
/// <para>
/// 只屬於一次 <see cref="INotifierPlugin.RunAsync"/>。取消之後送的東西，主程式可能不理會，只有 <see cref="Log"/> 到執行結束前都有作用。
/// 那一次結束或被放棄之後，呼叫什麼都沒有作用，不會丟例外。
/// </para>
/// <para>
/// 以後只會加上有預設實作的成員。要自己寫假的來測試，用 <c>DeskNotifier.PluginSdk.Testing</c> 的 <c>RecordingContext</c>。
/// </para>
/// </remarks>
public interface IPluginContext
{
    /// <summary>
    /// 使用者存好的設定，已經通過欄位的檢查。這一次執行中不會變，使用者改了設定，主程式會停掉這一次再重新執行。
    /// 只有 <see cref="SettingField.SignIn"/> 欄位的通行碼會換：快失效時主程式換成新的，所以每次要登入時再讀一次，不要自己留著。
    /// </summary>
    FieldValues Values { get; }

    /// <summary>讀出上次存的「看到哪裡」。</summary>
    /// <returns>
    /// 最近一次 <see cref="SaveCheckpoint"/> 的內容，重開程式之後也還在。第一次執行，或使用者換了伺服器或帳號之後，是 null。
    /// 可能是舊版插件存的，看不懂的話當成 null 處理。
    /// </returns>
    string? LoadCheckpoint();

    /// <summary>
    /// 記住看到哪裡，下次從這裡繼續。一定要在 <see cref="Publish"/> 之後呼叫：先存的話，程式剛好在中間當掉，那幾則就永遠不會通知。
    /// 先送的話最多是再送一次，主程式會擋掉重複的。
    /// </summary>
    /// <param name="value">內容由插件決定，例如最後一則的編號。會存成沒有加密的檔案，所以不能有密碼、token 或信件的內容。</param>
    void SaveCheckpoint(string value);

    /// <summary>
    /// 連線和登入都成功後呼叫，主程式會把狀態改成「正常」。在這之前顯示「連線中」。
    /// 每次 <see cref="INotifierPlugin.RunAsync"/> 都要呼叫，呼叫過再呼叫沒有作用。
    /// </summary>
    void ReportConnected();

    /// <summary>送出一則新內容。要不要跳通知、要不要和別的合併，由主程式決定。</summary>
    /// <param name="item">新內容。<see cref="NotificationItem.Id"/> 以前收過的話，主程式不會再跳一次。</param>
    void Publish(NotificationItem item);

    /// <summary>
    /// 某一則在別的地方讀過了，例如手機或網頁。主程式還沒跳的話就不跳，也不放進清單。已經在清單的標成已讀，跳過的就收回。
    /// </summary>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。沒有送過的 Id 沒有作用，所以不用先記住送過哪些。</param>
    void MarkRead(string itemId);

    /// <summary>
    /// 某一則在來源刪掉了，例如傳的人刪掉訊息、信被刪掉或搬走。主程式還沒跳的話就不跳。
    /// 已經在清單的，收件夾和回收桶都會拿掉，跳過的就收回。
    /// </summary>
    /// <remarks>
    /// 主程式 0.2.0 才有，用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 0.2.0 以上。
    /// 預設實作呼叫 <see cref="MarkRead"/>，給自己實作 <see cref="IPluginContext"/> 的測試替身用。
    /// </remarks>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。沒有送過的 Id 沒有作用。</param>
    void MarkDeleted(string itemId) => MarkRead(itemId);

    /// <summary>
    /// 漏掉的都送完了。每次連上都要呼叫，沒有漏掉的也要。
    /// 主程式會等所有插件都補完，再合併成一則通知，例如「你不在時有 5 封新信、2 則私訊」。
    /// </summary>
    void CatchUpFinished();

    /// <summary>
    /// 使用者在主程式把這組連線的通知標成已讀或未讀，例如打開了通知、按了「全部標成已讀」。插件要讓來源跟著改的話，從這裡讀出來。
    /// 只有使用者在主程式做的才會送來，插件自己 <see cref="MarkRead"/> 的不會。狀態本來就一樣的也不會。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 主程式 0.16.0 才有，用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 0.16.0 以上。
    /// 呼叫 <see cref="ReportConnected"/> 之後才會開始送。還沒連上時的變動，主程式會留著，連上之後一起送。
    /// </para>
    /// <para>
    /// 這一次執行結束時，通道跟著結束。最多放 1000 則，不讀的話滿了會丟最舊的。
    /// 定時查詢的插件改寫 <see cref="PollingNotifierPlugin"/> 的 <c>SyncReadAsync</c> 就好，不用自己讀。
    /// </para>
    /// <para>預設實作是已經結束的空通道，給自己實作 <see cref="IPluginContext"/> 的測試替身用。</para>
    /// </remarks>
    ChannelReader<ReadChange> ReadChanges => NoReadChanges;

    /// <summary>
    /// 使用者在主程式把這組連線的通知移到回收桶，或從回收桶移回收件夾。插件要讓來源跟著刪掉或移回來的話，從這裡讀出來。
    /// 只有使用者按了「刪除」「復原」「移回收件夾」才會送來。滿 30 天自動移過去的、永久刪除的、插件自己 <see cref="MarkDeleted"/> 的都不會。
    /// </summary>
    /// <remarks>
    /// 主程式 1.8.0 才有，用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 1.8.0 以上。其他規則和 <see cref="ReadChanges"/> 一樣。
    /// 定時查詢的插件改寫 <see cref="PollingNotifierPlugin"/> 的 <c>SyncTrashAsync</c> 就好，不用自己讀。
    /// 這會動到使用者原本的資料，所以要加一個開關欄位，預設關閉。
    /// </remarks>
    ChannelReader<TrashChange> TrashChanges => NoTrashChanges;

    /// <summary>
    /// 使用者按了「重新整理」。插件收到後馬上檢查有沒有新的，送完再呼叫 <see cref="RefreshFinished"/>，畫面才知道檢查完了。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="INotifierPlugin.RunAsync"/> 一開始就要讀這個屬性，主程式才知道插件會處理。沒有讀過的，例如一直連著、有新的馬上送來的插件，當成已經檢查完了。
    /// </para>
    /// <para>
    /// 主程式 1.12.0 才有，用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 1.12.0 以上。
    /// 定時查詢的插件不用管，<see cref="PollingNotifierPlugin"/> 會處理。這一次執行結束時，通道跟著結束。
    /// </para>
    /// </remarks>
    ChannelReader<RefreshRequest> RefreshRequests => NoRefreshRequests;

    /// <summary>從 <see cref="RefreshRequests"/> 收到要求，而且檢查完、新的都送出去了。沒有收到要求時呼叫沒有作用。</summary>
    void RefreshFinished()
    {
    }

    private static readonly ChannelReader<ReadChange> NoReadChanges = EndedChannel<ReadChange>();

    private static readonly ChannelReader<TrashChange> NoTrashChanges = EndedChannel<TrashChange>();

    private static readonly ChannelReader<RefreshRequest> NoRefreshRequests = EndedChannel<RefreshRequest>();

    private static ChannelReader<T> EndedChannel<T>()
    {
        var channel = Channel.CreateUnbounded<T>();
        channel.Writer.Complete();
        return channel.Reader;
    }

    /// <summary>寫一行到主程式的 log，給找問題的人看，使用者平常看不到。</summary>
    /// <param name="message">
    /// 發生了什麼事，例如「斷線，伺服器回傳 503」。log 沒有加密，使用者也可能傳給別人，所以不能有密碼、token、信件主旨或訊息內容。
    /// 換行和控制字元會換成看得見的符號，太長會截斷。
    /// </param>
    void Log(string message);
}
