using DeskKit.Core.Look;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.Core;

/// <summary>一組連線的設定，例如一台聊天伺服器和一個帳號。</summary>
/// <remarks>
/// 存在 <see cref="AppSettings.Connections"/> 清單裡，<c>JsonStore</c> 不會替清單裡的項目補預設值。
/// 以後要加欄位，一定要像 <see cref="KnownChoices"/> 這樣寫預設值，不然舊的設定檔讀得進來，卻再也存不了。
/// </remarks>
/// <param name="ConnectionId">連線的識別碼。密碼、通知和「上次看到哪裡」都用它來分。插件的第一組和 <paramref name="PluginId"/> 一樣，之後新增的是 32 個小寫十六進位字。</param>
/// <param name="PluginId">用哪個插件。</param>
/// <param name="IsEnabled">使用者有沒有啟用。</param>
/// <param name="Values">欄位 key 對到使用者填的值。不含密碼，密碼在 <c>ISecretStore</c>，名稱看 <see cref="SecretNames"/>。</param>
public sealed record ConnectionSettings(string ConnectionId, string PluginId, bool IsEnabled, IReadOnlyDictionary<string, string> Values)
{
    /// <summary>
    /// 欄位 key 對到選過的選項。<see cref="Values"/> 裡只有代號，重開設定畫面時要靠這裡才看得到頻道的名稱。只存選到的。
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<FieldChoice>> KnownChoices { get; init; } = new Dictionary<string, IReadOnlyList<FieldChoice>>();

    /// <summary>
    /// 使用者取的名稱，存之前整理過，最長 50 字。沒有改過是 null，畫面用插件自己的名稱。舊的設定檔沒有這個欄位，讀出來也是 null。
    /// 設定檔可能被改過，顯示前要再整理一次，看 <see cref="Plugins.PluginEntry.DisplayName"/>。
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>這組連線的通知不跳系統通知，照樣進清單。舊的設定檔沒有這個欄位，讀出來是 false。跟著設定一起匯出匯入。</summary>
    public bool MuteToasts { get; init; }

    /// <summary>刻意不列出填的值，不小心寫進 log 才不會洩漏網址和帳號。</summary>
    public override string ToString() => $"ConnectionSettings（{ConnectionId}，{Values.Count} 個欄位）";
}

/// <summary>程式的設定，用 <c>JsonStore</c> 存成檔案。沒有密碼。</summary>
/// <param name="Appearance">畫面的外觀。</param>
/// <param name="GroupBySource">「通知」畫面依來源排列。false 是依時間。</param>
/// <param name="StartWithSystem">開機時自動啟動。</param>
/// <param name="AlertWhenDisconnected">斷線超過 10 分鐘時通知我。</param>
/// <param name="HideToastContent">系統通知不顯示內容，只寫哪個插件有哪一種新內容。</param>
/// <param name="HasSeenWelcome">第一次執行的說明看過了。</param>
/// <param name="Connections">每一組連線的設定。</param>
public sealed record AppSettings(
    Appearance Appearance, bool GroupBySource, bool StartWithSystem, bool AlertWhenDisconnected, bool HideToastContent, bool HasSeenWelcome,
    IReadOnlyList<ConnectionSettings> Connections)
{
    /// <summary>第一次執行時的設定。舊的設定檔缺少的欄位也用這裡的值。</summary>
    public static AppSettings Default { get; } = new(
        Appearance.Default, GroupBySource: false, StartWithSystem: true, AlertWhenDisconnected: true, HideToastContent: false, HasSeenWelcome: false,
        Connections: []);

    /// <summary>每一組連線的設定，沒有 null。</summary>
    // JsonStore 不檢查清單裡的 null。設定檔被改過而有 null 的話，用到連線的地方都會丟例外，程式打不開
    public IReadOnlyList<ConnectionSettings> Connections { get; init; } = [.. Connections.OfType<ConnectionSettings>()];

    /// <summary>左側欄的群組。舊的設定檔沒有，是空的。可能被改過，要用 <see cref="NavLayout.Of"/> 整理。跟著設定一起匯出匯入。</summary>
    public IReadOnlyList<NavGroup> NavGroups { get; init; } = [];

    /// <summary>左側欄的插件和群組由上到下的識別碼，沒有寫到的排在最後面。其他和 <see cref="NavGroups"/> 一樣。</summary>
    public IReadOnlyList<string> NavOrder { get; init; } = [];

    /// <summary>左側欄展開時的寬度。只記在這台電腦，不在設定的匯出匯入裡。</summary>
    public double SideNavWidth { get; init; } = 224;

    /// <summary>左側欄收成只剩圖示。只記在這台電腦，不在設定的匯出匯入裡。</summary>
    public bool IsSideNavCollapsed { get; init; }

    /// <summary>主視窗的寬，不是最大化時的。這裡以下都只記在這台電腦，打開時用 <see cref="WindowPlace.Restore"/> 調到螢幕放得下。</summary>
    public double WindowWidth { get; init; } = 1100;

    /// <summary>主視窗的高。</summary>
    public double WindowHeight { get; init; } = 720;

    /// <summary>主視窗的左邊在哪裡，實際的點。還沒打開過是 null。</summary>
    public int? WindowX { get; init; }

    /// <summary>主視窗的上面在哪裡。</summary>
    public int? WindowY { get; init; }

    /// <summary>上次關掉時是最大化。</summary>
    public bool IsWindowMaximized { get; init; }

    /// <summary>「自動下載新版」：有主程式的新版就在背景下載，預設打開。只記在這台電腦，不在設定的匯出匯入裡。</summary>
    public bool AutoDownloadHostUpdates { get; init; } = true;

    /// <summary>開發者選項「允許從檔案安裝沒有簽章的插件」，預設關。只記在這台電腦，不在設定的匯出匯入裡。</summary>
    public bool AllowUnsignedPluginFiles { get; init; }

    /// <summary>通知規則：哪些通知要跳系統通知。舊的設定檔沒有這一項，用 <see cref="ToastRules.None"/>。跟著設定一起匯出匯入。</summary>
    public ToastRules ToastRules { get; init; } = ToastRules.None;

    /// <summary>只有連線的數量，原因和 <see cref="ConnectionSettings.ToString"/> 一樣。</summary>
    public override string ToString() => $"AppSettings（{Connections.Count} 組連線）";
}
