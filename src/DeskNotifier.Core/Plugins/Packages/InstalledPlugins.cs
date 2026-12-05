namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>放在 <c>plugins</c> 裡的一份插件。</summary>
/// <remarks>存在 <see cref="InstalledPlugins"/> 的清單裡，<c>JsonStore</c> 不會替清單裡的項目補預設值。以後要加欄位，一定要寫預設值。</remarks>
/// <param name="Folder">資料夾名稱。從插件檔裝的是 32 個小寫十六進位字，手動放的是原本的名稱。</param>
/// <param name="MainName">主檔名稱，主檔是 <c>{MainName}.dll</c>。手動放的資料夾和 <paramref name="Folder"/> 一樣。</param>
/// <param name="Name">插件的名稱，沒有整理過，顯示前要先經過 <c>DisplayText.Clean</c>。手動放的資料夾還沒載入過的話是資料夾名稱。</param>
/// <param name="Version">插件的版本。從插件檔裝的一定有。手動放的資料夾還沒載入過，或插件沒有寫版本時是 null。</param>
public sealed record PluginCopy(string Folder, string MainName, string Name, Version? Version);

/// <summary><c>plugins.json</c> 裡的一個插件，一個識別碼一筆。</summary>
/// <remarks>存在 <see cref="InstalledPlugins"/> 的清單裡，<c>JsonStore</c> 不會替清單裡的項目補預設值。以後要加欄位，一定要寫預設值。</remarks>
/// <param name="Id">插件的識別碼。手動放的資料夾要載入過才知道，之前是 null。</param>
public sealed record InstalledPlugin(string? Id)
{
    /// <summary>現在用的那一份。新裝、還沒重新啟動時是 null。</summary>
    public PluginCopy? Current { get; init; }

    /// <summary>排隊的新版，下次啟動先試這一份。沒有的話是 null。</summary>
    public PluginCopy? Pending { get; init; }
}

/// <summary><c>{資料資料夾}/plugins.json</c> 的內容：<c>plugins</c> 裡哪些資料夾是哪個插件。</summary>
/// <param name="Plugins">每個插件一筆，順序就是載入的順序。</param>
public sealed record InstalledPlugins(IReadOnlyList<InstalledPlugin> Plugins)
{
    /// <summary>還沒有任何插件，第一次啟動時用這個。</summary>
    public static InstalledPlugins Empty { get; } = new([]);
}
