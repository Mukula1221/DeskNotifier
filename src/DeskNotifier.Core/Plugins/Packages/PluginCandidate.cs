using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins.Packages;

/// <summary>一個插件資料夾和裡面的主檔名稱。</summary>
/// <param name="Path">插件資料夾的完整路徑。</param>
/// <param name="MainName">主檔名稱，主檔是 <c>{MainName}.dll</c>。</param>
public sealed record PluginFolder(string Path, string MainName)
{
    /// <summary>資料夾名稱，沒有整理過，顯示前要先經過 <see cref="PluginInspection.ShownFolder"/>。</summary>
    internal string Name => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));
}

/// <summary>啟動時要載入的一個插件。<see cref="First"/> 載入失敗時，有 <see cref="Fallback"/> 的話改載入它。</summary>
/// <param name="First">先試的那一份。有排隊的新版時是新版，不然是現在用的那一份。</param>
/// <param name="Fallback"><paramref name="First"/> 是排隊的新版時，現在用的那一份。沒有的話是 null。</param>
/// <param name="Id">插件的識別碼。手動放的資料夾還沒載入過時是 null。</param>
/// <param name="Name">載入失敗時顯示的名稱。從插件檔裝的是說明檔的名稱，手動放的資料夾是資料夾名稱。</param>
/// <param name="FirstVersion"><paramref name="First"/> 是排隊的新版時，新版的版本，寫進沒有裝上去的說明。不是新版的話是 null。</param>
/// <param name="FallbackVersion"><paramref name="Fallback"/> 的版本，沒有 <paramref name="Fallback"/> 的話是 null。</param>
public sealed record PluginCandidate(
    PluginFolder First, PluginFolder? Fallback, string? Id, string Name, Version? FirstVersion, Version? FallbackVersion);

/// <summary>一個 <see cref="PluginCandidate"/> 的載入結果。</summary>
/// <param name="Candidate">載入的是哪一個。</param>
/// <param name="FirstLoaded"><see cref="PluginCandidate.First"/> 有沒有載入。</param>
/// <param name="Problem">
/// 排隊的新版沒有裝上去時，給使用者看的說明，整理過。新版有裝上去，或 <see cref="PluginCandidate.First"/> 不是新版時是 null。
/// </param>
/// <param name="Loaded">載入好的那一份的介紹，名稱整理過。兩份都沒有載入時是 null。</param>
/// <param name="Reason">
/// <see cref="PluginCandidate.First"/> 沒有載入的短原因，例如「插件建立時出錯」，可以接在「：」後面。載入了，或認不得原因時是 null。
/// </param>
public sealed record CandidateResult(PluginCandidate Candidate, bool FirstLoaded, string? Problem, PluginInfo? Loaded = null, string? Reason = null);
