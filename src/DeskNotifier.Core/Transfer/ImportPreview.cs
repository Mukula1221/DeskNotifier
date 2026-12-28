namespace DeskNotifier.Core.Transfer;

/// <summary>匯入檔裡的一組連線，匯入之前給使用者確認。</summary>
/// <param name="PluginId">用哪個插件。</param>
/// <param name="Name">
/// 插件的名稱，整理過，可以直接顯示。有安裝的是匯入之後的顯示名稱：檔案裡有顯示名稱就用檔案的，沒有的話用這台電腦現在的。沒有安裝的插件用檔案裡寫的名稱，沒有寫的話用識別碼。
/// </param>
/// <param name="IsInstalled">
/// 這台電腦有沒有這個插件，而且插件會執行這組連線。false 的話會略過，不會存進設定。識別碼已經是別的插件的連線或識別碼的，也是 false。
/// </param>
/// <param name="ReplacesSettings">會蓋掉這台電腦現有的連線設定。</param>
/// <param name="NeedsSignIn">匯入之後要重新輸入密碼，例如換了伺服器或帳號，或這台電腦還沒存過密碼。</param>
/// <param name="ChangesAddress">會蓋掉現有的設定，而且網址和現在的不一樣。還沒有設定過的連線是 false。</param>
/// <param name="Addresses">這組連線會連到的網址，整理過，主機名稱用實際連線的寫法，看起來像別的字母的主機也分得出來。</param>
public sealed record ImportedPlugin(
    string PluginId, string Name, bool IsInstalled, bool ReplacesSettings, bool NeedsSignIn, bool ChangesAddress, IReadOnlyList<string> Addresses);

/// <summary>匯入檔的內容，照檔案裡的順序。</summary>
/// <param name="Plugins">檔案裡的每一組連線。</param>
public sealed record ImportPreview(IReadOnlyList<ImportedPlugin> Plugins);

/// <summary>匯入檔不能用，什麼都沒有改。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。</summary>
/// <param name="message">給使用者看的原因。檔案裡的文字只能放檢查過格式的識別碼，其他的可能藏了改變文字方向的字元，網址裡可能有密碼。</param>
public sealed class ImportException(string message) : Exception(message);
