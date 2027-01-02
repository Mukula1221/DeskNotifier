namespace DeskNotifier.Core.Transfer;

/// <summary>匯入檔裡的一組連線，匯入之前給使用者確認。</summary>
/// <param name="ConnectionId">連線的識別碼。</param>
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
/// <param name="Addresses">
/// 這組連線會連到的網址和主機，整理過，主機名稱用實際連線的寫法，看起來像別的字母的主機也分得出來。
/// 沒有安裝的插件看不出哪個欄位是網址，所以是每個欄位裡能匯入的網址，可能比實際會連的多。
/// 只寫主機的（標了 <see cref="DeskKit.Forms.SettingField.IsHost"/>）要裝好插件才知道，到時候由 <see cref="ImportPreview.AddressesNotIn"/> 找出來再問一次。
/// </param>
public sealed record ImportedPlugin(
    string ConnectionId, string PluginId, string Name, bool IsInstalled, bool ReplacesSettings, bool NeedsSignIn, bool ChangesAddress, IReadOnlyList<string> Addresses);

/// <summary>匯入檔的內容，照檔案裡的順序。</summary>
/// <param name="Plugins">檔案裡的每一組連線。</param>
public sealed record ImportPreview(IReadOnlyList<ImportedPlugin> Plugins)
{
    /// <summary>會連到、但是使用者還沒看過的網址。裝好插件之後才知道真正的網址欄位，用來決定要不要再確認一次。</summary>
    /// <param name="seen">使用者在預覽看過的網址，key 是連線的識別碼。</param>
    public IReadOnlyList<string> AddressesNotIn(IReadOnlyDictionary<string, IReadOnlyList<string>> seen)
    {
        ArgumentNullException.ThrowIfNull(seen);
        return [.. Plugins.SelectMany(p => p.Addresses.Except(seen.GetValueOrDefault(p.ConnectionId) ?? []))];
    }
}

/// <summary>匯入檔不能用，什麼都沒有改。<see cref="Exception.Message"/> 是給使用者看的原因，可以直接顯示。</summary>
/// <param name="message">給使用者看的原因。檔案裡的文字只能放檢查過格式的識別碼，其他的可能藏了改變文字方向的字元，網址裡可能有密碼。</param>
public sealed class ImportException(string message) : Exception(message);
