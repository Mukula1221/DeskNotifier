namespace DeskNotifier.App;

/// <summary>兩個系統叫法不一樣的畫面文字。其他文字不寫作業系統的名稱，兩個系統共用。</summary>
/// <param name="SecretPlace">存密碼和金鑰的地方。出錯時要寫出名稱，使用者才找得到。</param>
/// <param name="Tray">第一次執行的說明：關掉視窗後，程式在哪裡。</param>
/// <param name="QuitFromTray">從常駐圖示結束程式要怎麼按，接在「請」後面。</param>
/// <param name="UndoKeys">「復原」的快速鍵。</param>
/// <param name="RefreshKeys">「重新整理」的快速鍵，看 <see cref="Shortcuts.IsRefresh"/>。</param>
internal sealed record SystemText(string SecretPlace, string Tray, string QuitFromTray, string UndoKeys, string RefreshKeys)
{
    public static SystemText Windows { get; } = new(
        "Windows 認證管理員",
        "關掉視窗後，程式會在右下角的工作列繼續執行。圖示可能收在「^」裡面，把它拖到工作列上就會一直看得到。",
        "在右下角的圖示按右鍵選「結束」",
        "Ctrl+Z",
        "F5");

    public static SystemText Mac { get; } = new(
        "鑰匙圈",
        "右上角問能不能跳通知時，請按「允許」。關掉視窗後，程式會在畫面上方的選單列繼續執行。",
        "按上方選單列的圖示，選「結束」",
        "⌘Z",
        "⌘R");

    /// <summary>現在這個系統的文字。</summary>
    public static SystemText Current { get; } = OperatingSystem.IsMacOS() ? Mac : Windows;
}
