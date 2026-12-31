namespace DeskNotifier.PluginSdk;

/// <summary>內文裡是圖片還是影片。</summary>
/// <remarks>以後只會加新的值。主程式看不懂的值，維持連結。</remarks>
public enum ContentMediaKind
{
    /// <summary>圖片：PNG、JPEG、GIF、WebP。會動的只顯示第一格。</summary>
    Image = 0,

    /// <summary>影片。使用者按了播放才下載，能不能播看使用者的系統。</summary>
    Video = 1,
}

/// <summary>內文裡可以直接顯示的一張圖片或一部影片。物件不可變，可以從多個 thread 讀取。</summary>
/// <remarks>
/// 只放上傳到這個服務的檔案。別的網站的不要放，去抓的話，對方會知道使用者的 IP 和時間。
/// </remarks>
/// <param name="Address">
/// 內文的 Markdown 裡寫的網址，<c>![替代文字](網址)</c>，影片也這樣寫。要一模一樣，主程式才對得起來。
/// 沒有顯示時，使用者可以點這個網址。
/// </param>
/// <param name="Reference">
/// 插件自己認這個檔案的代號，最多 4,096 字，主程式原樣交給 <see cref="INotifierPlugin.LoadFileAsync"/>。
/// 會加密存在使用者的電腦上，不要放密碼和 token。
/// </param>
/// <param name="Name">檔名，使用者下載時當成建議的名稱。不知道就填空字串。</param>
/// <param name="Kind">圖片還是影片。</param>
public sealed record ContentMedia(string Address, string Reference, string Name, ContentMediaKind Kind)
{
    /// <summary>只有種類。網址、代號和檔名都是訊息的內容，不列出來。</summary>
    public override string ToString() => $"ContentMedia（{Kind}）";
}

/// <summary>服務提供的雜湊碼，讓使用者確認下載的檔案沒有被換掉。</summary>
/// <param name="Algorithm">演算法的名稱。<c>MD5</c>、<c>SHA-1</c>、<c>SHA-256</c>、<c>SHA-384</c>、<c>SHA-512</c> 主程式下載完會比對，別的只顯示。</param>
/// <param name="Value">整個檔案的雜湊碼，十六進位。</param>
public sealed record ContentChecksum(string Algorithm, string Value);
