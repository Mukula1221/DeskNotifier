namespace DeskNotifier.PluginSdk;

/// <summary>插件的介紹，顯示在「插件」畫面和通知上。物件不可變，可以從多個執行緒讀取。</summary>
/// <remarks>以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數，舊的插件才不用重新編譯。</remarks>
/// <param name="Id">
/// 插件的識別碼，例如 <c>mail</c>。只能有小寫英文、數字和 <c>-</c>，開頭不能是 <c>-</c>，最長 64 個字，不合就不會載入，因為會變成檔名。
/// 使用者的設定、密碼和「上次看到哪裡」都跟著識別碼，所以發布之後不能改，也不能和別的插件一樣。
/// </param>
/// <param name="Name">給使用者看的名稱，例如 <c>信箱</c>。</param>
/// <param name="Description">一句話說明會通知什麼。</param>
/// <param name="Version">插件的版本。</param>
/// <param name="MinimumHostVersion">
/// 最低需要哪一版的主程式，用到新版才有的功能時要調高。主程式比較舊的話，會說「需要更新主程式」，不會執行插件。
/// 主程式要先建立插件才讀得到這個值。如果插件在建構式、<see cref="INotifierPlugin.Info"/> 或 <see cref="INotifierPlugin.Fields"/> 就用到舊版沒有的型別或成員，
/// 舊版主程式連插件都載入不了，只能說「可能要更新主程式」。從 GitHub 安裝或更新時，插件索引另外寫了這個版本，下載之前就會檢查。
/// </param>
/// <param name="Icon">
/// 圖示，是 24x24 的 SVG path，也就是 SVG 檔裡 <c>d="…"</c> 的內容，例如 <c>M4 4h16v12H7l-3 4z</c>。
/// 主程式用 <paramref name="AccentColor"/> 上色。讀不懂的話，主程式會改用一般的圖示。
/// </param>
/// <param name="AccentColor">代表色，格式是 <c>#RRGGBB</c>。讀不懂的話，主程式會改用一般的顏色。</param>
public sealed record PluginInfo(
    string Id, string Name, string Description, Version Version, Version MinimumHostVersion, string Icon, string AccentColor);
