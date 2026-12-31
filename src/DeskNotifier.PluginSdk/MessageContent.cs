namespace DeskNotifier.PluginSdk;

/// <summary>內文的格式。主程式依格式決定怎麼顯示。</summary>
/// <remarks>
/// 以後只會加新的值，不會改舊的值。主程式看不懂的值，一律當成 <see cref="PlainText"/> 顯示，
/// 所以新插件在舊主程式上最差也是看到原文。
/// </remarks>
public enum ContentFormat
{
    /// <summary>純文字。換行照原樣顯示，<c>https</c> 和 <c>http</c> 開頭的網址會變成可以點的連結。</summary>
    PlainText = 0,

    /// <summary>
    /// Markdown，例如 Mattermost 的訊息。主程式只顯示一部分語法：段落、標題、粗體、斜體、刪除線、清單、引言、程式碼、連結、表格。
    /// 圖片改成一個連結，在 <see cref="MessageContent.Media"/> 裡的才會顯示。HTML 標籤原樣當文字顯示。
    /// </summary>
    Markdown = 1,
}

/// <summary>一則內容的完整內文，顯示在閱讀畫面。物件不可變，可以從多個 thread 讀取。</summary>
/// <remarks>
/// <para>
/// 主程式收到後才整理：拿掉控制字元、改變文字方向的字元和看不見的字元，連續三行以上的空行併成一行，
/// <see cref="Text"/> 最多 20,000 字，超過就截斷，並當成 <see cref="IsTruncated"/>。
/// 附件最多 50 個，超過的不顯示，閱讀畫面在附件清單最後寫「只列出前 50 個附件」，不影響 <see cref="IsTruncated"/>。
/// </para>
/// <para>
/// 內文會加密存在使用者的電腦上，不會寫進 log。不要放密碼、token，也不要放插件自己產生的除錯資訊。
/// 插件自己也不要把內文寫進 <see cref="IPluginContext.Log"/>。
/// </para>
/// <para>以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數。</para>
/// </remarks>
/// <param name="Text">內文。HTML 的信要先轉成純文字或 Markdown，主程式不收 HTML。</param>
/// <param name="Format">內文的格式。</param>
public sealed record MessageContent(string Text, ContentFormat Format)
{
    /// <summary>附件。預設是空的。</summary>
    public IReadOnlyList<ContentAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// 插件只抓了開頭，原文比 <see cref="Text"/> 長。只管文字，和附件無關。預設是 false。
    /// 是 true 時，閱讀畫面在內文最後寫「內容太長，只顯示開頭」，旁邊放「打開網頁」。
    /// </summary>
    public bool IsTruncated { get; init; }

    /// <summary>
    /// 內文裡可以直接顯示的圖片和影片，只有 <see cref="ContentFormat.Markdown"/> 有用。預設是空的，圖片和影片顯示成連結。
    /// 一則最多 10 個，後面的維持連結。
    /// </summary>
    /// <remarks>主程式 1.9.0 才有。使用者打開這則通知時，主程式才呼叫 <see cref="INotifierPlugin.LoadFileAsync"/> 去抓。</remarks>
    public IReadOnlyList<ContentMedia> Media { get; init; } = [];

    /// <summary>只有格式、字數和附件數。刻意不列出內文和檔名，不小心寫進 log 才不會洩漏。</summary>
    public override string ToString() => $"MessageContent（{Format}，{Text?.Length ?? 0} 字，{Attachments?.Count ?? 0} 個附件）";
}

/// <summary>一個附件的名稱和大小。物件不可變，可以從多個 thread 讀取。</summary>
/// <param name="Name">檔名，例如 <c>報價單.pdf</c>。主程式會拿掉控制字元和改變文字方向的字元，最多 200 字。</param>
/// <param name="Size">大小，單位是 byte。不知道就填 null。</param>
public sealed record ContentAttachment(string Name, long? Size)
{
    /// <summary>
    /// 插件自己認這個檔案的代號，規則和 <see cref="ContentMedia.Reference"/> 一樣。給了的話使用者可以下載，
    /// 檔名是圖片或影片的還可以直接看。預設是 null，只列出名稱和大小。
    /// </summary>
    /// <remarks>主程式 1.9.0 才有。</remarks>
    public string? Reference { get; init; }

    /// <summary>服務提供的雜湊碼。沒有提供就是 null，不要自己下載檔案來算。</summary>
    /// <remarks>主程式 1.9.0 才有。</remarks>
    public ContentChecksum? Checksum { get; init; }

    /// <summary>只有大小。刻意不列出檔名，檔名也是信件的內容。</summary>
    public override string ToString() =>
        Size is { } size ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ContentAttachment（{size} bytes）") : "ContentAttachment（大小不明）";
}
