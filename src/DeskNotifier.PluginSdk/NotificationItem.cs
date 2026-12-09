namespace DeskNotifier.PluginSdk;

/// <summary>
/// 內容的種類，主程式合併通知時用來計數。例如 <c>new("封", "新信")</c>，合併時會變成「5 封新信」。
/// 兩個值都一樣才算同一種。
/// </summary>
/// <remarks>以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數。</remarks>
/// <param name="Unit">量詞，例如 <c>封</c>、<c>則</c>。最多 10 字，超過就截斷。</param>
/// <param name="Name">名稱，例如 <c>新信</c>、<c>私訊</c>。最多 30 字，超過就截斷。</param>
public sealed record NotificationKind(string Unit, string Name);

/// <summary>一則新內容，例如一封信或一則訊息。物件不可變，可以從多個執行緒讀取。</summary>
/// <remarks>
/// <para>
/// 這裡不會檢查內容，主程式收到後才處理：標題和內文拿掉控制字元和看不見的字元，換行變成空白，標題最多 200 字，內文最多 1000 字，超過就截斷。
/// 標題和內文只當成純文字，HTML 和 Markdown 會原樣顯示。使用者點開這一則時看到的完整內文放在 <see cref="Content"/>。
/// </para>
/// <para>以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數，舊的插件才不用重新編譯。</para>
/// </remarks>
/// <param name="Id">
/// 這則內容的識別碼，通常就是服務自己的編號。在同一個帳號裡不能重複，同一則內容每次都要一樣，重開程式之後也是。
/// 主程式記得收過的 Id，同一則送兩次只會跳一次。空的 Id 沒辦法分辨，主程式不會收。
/// </param>
/// <param name="Title">標題，例如寄件人或頻道名稱。沒有看得見的字的話，主程式會改用種類的名稱。</param>
/// <param name="Body">內文，例如信的主旨或訊息的開頭。可以是空的。最多 2 行：系統通知和閱讀畫面的標頭分兩行顯示，清單上接成一行。空的行會拿掉，超過的行接在第二行後面。</param>
/// <param name="Time">內容的時間，例如寄出的時間，不是收到通知的時間。</param>
/// <param name="OpenUri">
/// 使用者點下去要開的網址。只接受完整的 <c>https</c> 網址，而且不能有帳號或密碼（例如 <c>https://ming:1234@example.com</c>）。
/// 不合的話，主程式不會打開，只會叫出通知清單。網址會存進通知清單，也會留在瀏覽器的紀錄裡，所以不要放 token。
/// </param>
/// <param name="Kind">種類，合併時用來計數。</param>
/// <param name="IsCatchUp">
/// true 代表使用者不在的時候漏掉的，主程式會等到 <see cref="IPluginContext.CatchUpFinished"/> 再合併成一則。false 代表剛剛才發生，馬上跳。
/// </param>
public sealed record NotificationItem(
    string Id, string Title, string Body, DateTimeOffset Time, Uri OpenUri, NotificationKind Kind, bool IsCatchUp)
{
    /// <summary>
    /// 先等這麼久再跳，預設是 0，馬上跳。這段時間內呼叫 <see cref="IPluginContext.MarkRead"/> 或 <see cref="IPluginContext.MarkDeleted"/>，就不會跳，也不會放進清單。
    /// 給知道使用者讀到哪裡的服務用：使用者正在網頁上聊天的話，訊息很快就會變成已讀，不需要通知。
    /// </summary>
    /// <remarks>負的當作 0，超過 1 分鐘當作 1 分鐘。<see cref="IsCatchUp"/> 是 true 的不會等，因為本來就要等補漏完成才跳。</remarks>
    public TimeSpan HoldFor { get; init; }

    /// <summary>
    /// 完整內文，使用者點開這一則時顯示在閱讀畫面。預設是 null，閱讀畫面改顯示 <see cref="Body"/>。
    /// </summary>
    /// <remarks>
    /// <para>主程式 0.3.0 才有，用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 0.3.0 以上。</para>
    /// <para>
    /// 只在 <see cref="INotifierPlugin.RunAsync"/> 或 <see cref="PollingNotifierPlugin.PollAsync"/> 裡設定。
    /// 在建構式、<see cref="INotifierPlugin.Info"/> 或 <see cref="INotifierPlugin.Fields"/> 用到的話，舊主程式會載入不了插件。
    /// </para>
    /// <para>系統通知和清單那一行仍然用 <see cref="Title"/> 和 <see cref="Body"/>，不會用到這裡。</para>
    /// </remarks>
    public MessageContent? Content { get; init; }

    /// <summary>只有 <see cref="Id"/>。刻意不列出標題、內文和網址，不小心寫進 log 才不會洩漏信件和訊息。</summary>
    public override string ToString() => $"NotificationItem（{Id}）";
}
