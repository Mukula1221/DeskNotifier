using DeskKit.Forms;

namespace DeskNotifier.PluginSdk;

/// <summary>
/// 一個服務的插件，例如信箱或團隊聊天。插件只負責連到服務、找出新內容。畫面、跳通知、合併、存設定和存密碼都由主程式做。
/// 只能定時查詢的服務，繼承 <see cref="PollingNotifierPlugin"/> 比較簡單。
/// </summary>
/// <remarks>
/// <para>
/// 插件的 DLL 裡要剛好有一個實作這個介面的公開類別，而且要有沒有參數的公開建構式。參數有預設值的建構式不算。
/// 主程式建立一個物件，用到程式結束。建構式可能在畫面的執行緒上執行，不要在裡面連線或等待。
/// </para>
/// <para>
/// 所有成員都可能從任何執行緒呼叫，也可能同時呼叫。使用者可以在 <see cref="RunAsync"/> 執行時按「測試連線」。
/// <see cref="RunAsync"/> 自己也可能同時有好幾個，例如上一個停不下來被放棄，或以後一個插件可以連兩台伺服器。
/// 所以每次執行的狀態要放在區域變數，不要放在插件物件的欄位。<c>HttpClient</c> 預設會記住的 cookie 也算，不關掉的話，兩個帳號會用到同一份登入狀態。
/// </para>
/// <para>
/// 插件給的文字，包含標題、名稱、選項和例外訊息，主程式都當成陌生人寫的，顯示前會拿掉控制字元和看不見的字元，太長就截斷。
/// 插件不用自己處理。
/// </para>
/// <para>
/// 約定是這個套件加上 <c>DeskKit.Forms</c> 的型別。有插件之後只能增加，不能改：介面只會加上有預設實作的成員，
/// record 只會加上有預設值的 init 屬性，舊的插件才不用重新編譯。
/// </para>
/// </remarks>
public interface INotifierPlugin
{
    /// <summary>插件的名稱、版本和圖示。</summary>
    /// <remarks>
    /// 主程式會隨時讀取，包含在畫面的執行緒上，所以要馬上回傳，而且每次都一樣。
    /// 不能丟例外，丟了的話主程式會把插件當成壞掉的，不會執行。
    /// </remarks>
    PluginInfo Info { get; }

    /// <summary>使用者要填的設定，主程式照順序產生設定畫面。沒有設定就回傳空的清單。</summary>
    /// <remarks>
    /// <para>和 <see cref="Info"/> 一樣，要馬上回傳，每次都一樣，不能丟例外。</para>
    /// <para>
    /// <see cref="SettingField.Key"/> 會存進設定檔，發布之後不要改名，不然使用者要重新設定。
    /// 密碼和 token 一定要用 <see cref="FieldKind.Secret"/>，其他種類的內容會寫進設定檔和匯出檔。
    /// 帳號要標 <see cref="SettingField.IsIdentity"/>：換了帳號，主程式才會忘掉舊密碼，匯出設定時也才拿得掉。
    /// </para>
    /// <para>
    /// <b>收到密碼或 token 的每一台伺服器，都要是 <see cref="FieldKind.Url"/> 欄位，不能用文字欄位。</b>
    /// 主程式把密碼綁在看得到的網址欄位（主機和 port）和帳號欄位上，其中一個變了就不會再拿出舊密碼。
    /// 用文字欄位填主機的話，別人改過的設定檔可以換掉主機，使用者匯入之後，舊密碼就會送到別人的伺服器。
    /// 不是 HTTP 的服務也一樣，請使用者填 <c>https://mail.example.com</c> 或 <c>https://imap.example.com:993</c>，
    /// 插件只用 <see cref="FieldValues.Url"/> 的 <see cref="Uri.Host"/> 和 <see cref="Uri.Port"/>。
    /// 使用者沒有寫 port 的時候 <see cref="Uri.IsDefaultPort"/> 是 true，要改用服務自己的 port，例如 IMAP 的 993。
    /// 位址固定寫在程式裡的服務，不需要這種欄位。
    /// </para>
    /// </remarks>
    IReadOnlyList<SettingField> Fields { get; }

    /// <summary>試著連線和登入。正常結束代表成功。</summary>
    /// <remarks>使用者按「測試連線」時呼叫。最多等 30 秒，時間到會取消 <paramref name="ct"/>，並告訴使用者等太久。</remarks>
    /// <param name="values">
    /// 畫面上的內容，可能還沒存，也可能還沒填完。內容不對時 <see cref="FieldValues.Url"/> 和 <see cref="FieldValues.List"/> 會丟例外，
    /// 不用特別處理。
    /// </param>
    /// <param name="ct">使用者關掉畫面或時間到時取消。取消後丟 <see cref="OperationCanceledException"/> 或正常結束都可以。</param>
    /// <returns>成功時完成的 task。</returns>
    /// <exception cref="PluginUnreachableException">連不到。主程式把原因顯示給使用者。</exception>
    /// <exception cref="PluginSignInException">登入失敗。主程式把原因顯示給使用者。</exception>
    /// <exception cref="Exception">其他例外都算插件壞了。使用者只看到「插件發生錯誤」，內容寫進 log。</exception>
    Task TestConnectionAsync(FieldValues values, CancellationToken ct);

    /// <summary>從服務取得選項，例如列出所有頻道。</summary>
    /// <remarks>
    /// 只會用 <see cref="SettingField.LoadsChoices"/> 是 true 的欄位來呼叫，沒有這種欄位的插件不會被呼叫。
    /// 時間限制和例外的處理與 <see cref="TestConnectionAsync"/> 相同。
    /// </remarks>
    /// <param name="fieldKey">哪一個欄位的選項，是 <see cref="Fields"/> 裡的 <see cref="SettingField.Key"/>。</param>
    /// <param name="values">畫面上的內容，可能還沒存，也可能還沒填完。</param>
    /// <param name="ct">使用者關掉畫面或時間到時取消。</param>
    /// <returns>
    /// 選項，順序就是畫面上的順序，最多 10,000 個。沒有選項就回傳空的清單，清單、選項和選項的內容都不能是 null。
    /// 使用者選的 <see cref="FieldChoice.Value"/> 和
    /// <see cref="FieldChoice.Label"/> 都會存進設定檔，所以不能有密碼。
    /// </returns>
    /// <exception cref="PluginUnreachableException">連不到。主程式把原因顯示給使用者。</exception>
    /// <exception cref="PluginSignInException">登入失敗。主程式把原因顯示給使用者。</exception>
    /// <exception cref="Exception">其他例外都算插件壞了。使用者只看到「插件發生錯誤」，內容寫進 log。</exception>
    Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct);

    /// <summary>
    /// 下載通知裡的一個檔案。使用者打開有圖片的通知、播影片，或按了下載時呼叫。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 可能和 <see cref="RunAsync"/> 同時執行，也可能同時有好幾個，不要共用不能同時使用的連線。程式重開之後也會用以前的代號呼叫，
    /// 所以只能靠 <paramref name="reference"/> 和 <paramref name="values"/> 找到檔案。
    /// </para>
    /// <para>
    /// 圖片要在 30 秒內下載完。其他檔案沒有時間限制，但是 30 秒沒有寫出新的資料就會取消。
    /// 邊下載邊寫，不要整個放在記憶體。主程式來不及收的時候，寫入會等。
    /// </para>
    /// <para>主程式 1.9.0 才會呼叫。沒有實作的話，圖片和附件都不能看。</para>
    /// </remarks>
    /// <param name="reference"><see cref="ContentMedia.Reference"/> 或 <see cref="ContentAttachment.Reference"/>，原樣交回來。</param>
    /// <param name="values">存好的設定。</param>
    /// <param name="destination">檔案寫到這裡。只能寫，不能移動位置，不要關掉。</param>
    /// <param name="ct">使用者關掉那則通知、取消下載，或時間到時取消。</param>
    /// <returns>寫完是 true。檔案不見了、沒有權限，或不認得代號是 false。</returns>
    /// <exception cref="PluginUnreachableException">連不到。主程式把原因顯示給使用者。</exception>
    /// <exception cref="PluginSignInException">登入失敗。主程式把原因顯示給使用者。</exception>
    /// <exception cref="Exception">其他例外都算插件壞了，內容寫進 log。</exception>
    Task<bool> LoadFileAsync(string reference, FieldValues values, Stream destination, CancellationToken ct) => Task.FromResult(false);

    /// <summary>連到服務，把新內容送給 <paramref name="context"/>，一直執行到 <paramref name="ct"/> 取消。</summary>
    /// <remarks>
    /// <para>每次執行要做的事，依照順序：</para>
    /// <list type="number">
    /// <item>連線和登入，成功後呼叫 <see cref="IPluginContext.ReportConnected"/>。</item>
    /// <item>
    /// 用 <see cref="IPluginContext.LoadCheckpoint"/> 找出上次看到哪裡，把之後漏掉的送出去，<see cref="NotificationItem.IsCatchUp"/> 填 true。
    /// 第一次沒有 checkpoint，從現在開始算，舊的內容不要送。
    /// </item>
    /// <item>
    /// 用 <see cref="IPluginContext.SaveCheckpoint"/> 記住看到哪裡。第一次沒有 checkpoint 時，沒有送任何東西也要存現在的位置。
    /// 不存的話，早上設定好、中午關機，關機期間的訊息就永遠不會通知，因為重開之後又是從那時候開始算。
    /// </item>
    /// <item>呼叫 <see cref="IPluginContext.CatchUpFinished"/>，沒有漏掉的也要。主程式等到這裡，才知道總共漏了幾則。</item>
    /// <item>之後有新內容就送出去，<see cref="NotificationItem.IsCatchUp"/> 填 false。</item>
    /// </list>
    /// <para>每次送完都要存 checkpoint，而且是先 <see cref="IPluginContext.Publish"/> 再 <see cref="IPluginContext.SaveCheckpoint"/>。</para>
    /// <para>
    /// 主程式在 thread pool 上呼叫。斷線時不要自己重試，丟 <see cref="PluginUnreachableException"/> 就好，主程式會再呼叫一次。
    /// 電腦從睡眠醒來時，主程式也會取消這一次，再重新呼叫。
    /// </para>
    /// </remarks>
    /// <param name="context">設定值，以及和主程式溝通的方法。每次執行都是新的，執行結束後就沒有作用。</param>
    /// <param name="ct">
    /// 要停止時取消。要在 10 秒內結束，丟 <see cref="OperationCanceledException"/> 或正常結束都可以。
    /// 超過 10 秒主程式就放棄這一次，之後送什麼都不理會。
    /// </param>
    /// <returns>停止後完成的 task。還沒取消就正常結束，算插件壞了。</returns>
    /// <exception cref="PluginUnreachableException">
    /// 連不到、斷線，或執行到一半登入過期。主程式顯示原因並自動重試，從 5 秒開始，越等越久，最長 5 分鐘，不限次數。
    /// 重試就是再呼叫一次這個方法，所以會重新登入。
    /// </exception>
    /// <exception cref="PluginSignInException">
    /// 用使用者填的帳號密碼或 token 登入時，服務說不對。主程式顯示原因，不會自動重試，因為一直試可能讓帳號被鎖住。
    /// </exception>
    /// <exception cref="Exception">其他例外都算插件壞了。內容寫進 log，再重試。連續 5 次就停止，等使用者處理。</exception>
    Task RunAsync(IPluginContext context, CancellationToken ct);
}
