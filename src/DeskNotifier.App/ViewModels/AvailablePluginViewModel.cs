using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「可安裝插件」小視窗裡的一個插件：左邊的一列，和選到時右邊的說明、通知的範例、要準備的東西和「安裝」。已經裝好的也在裡面，只是沒有「安裝」。
/// 只能在畫面執行緒上使用。
/// </summary>
public sealed partial class AvailablePluginViewModel : ObservableObject
{
    private const string Installed = "已安裝";

    private readonly PluginStoreViewModel _store;
    private IndexedPlugin _latest;
    private PluginLook _plugin;
    private OfferLook _look = Done(Installed);

    internal AvailablePluginViewModel(PluginStoreViewModel store, IndexedPlugin latest, IReadOnlyList<PluginItemViewModel> rows, PluginOffer? offer)
    {
        _store = store;
        _latest = latest;
        _plugin = PluginLook.Of(latest.Icon, latest.AccentColor);
        Show(latest, rows, offer);
    }

    /// <summary>插件索引寫的名稱，整理過。</summary>
    public string Name => _latest.Name;

    /// <summary>插件索引寫的圖示，讀不懂或沒寫的用鈴鐺。</summary>
    public Geometry Icon => _plugin.Icon;

    /// <summary>圖示的顏色和後面的淡底，跟著外觀變。</summary>
    public PluginTint Tint => _store.Page.TintOf(_plugin);

    /// <summary>名稱下面那行小字，例如「版本 0.2.0」。已經裝了的寫現在裝的那一版，不知道的話是 null。</summary>
    public string? VersionText { get; private set; }

    /// <summary>插件索引寫的說明，整理過。</summary>
    public string Description => _latest.Description;

    /// <summary>通知的範例，沒有的話是空的。</summary>
    public IReadOnlyList<PluginSample> Samples => _latest.Preview.Samples;

    /// <summary>安裝之前要準備的東西，沒有的話是空的。</summary>
    public IReadOnlyList<string> Setup => _latest.Preview.Setup;

    /// <summary>左邊名稱下面的小字：「已安裝」「重新啟動後裝好」或「重新啟動後移除」。還沒裝的是 null。</summary>
    public string? StatusLabel { get; private set; }

    /// <summary>左邊那一列的報讀名稱，例如「Jira，已安裝」。</summary>
    public string ItemName => StatusLabel is null ? Name : $"{Name}，{StatusLabel}";

    /// <summary>「安裝」或「再試一次」。不顯示按鈕是 null。</summary>
    public string? ButtonText => _look.ButtonText;

    /// <summary>按鈕能按。</summary>
    public bool CanInstall => _look.CanPress;

    /// <summary>按鈕不能按的原因，例如「正在安裝」。能按時是 null。</summary>
    public string? ButtonTip => _look.ButtonTip;

    /// <summary>說明下面那行字，例如「下載中… 40%」。沒有的話是 null。</summary>
    public string? StatusText => _look.Text;

    /// <summary><see cref="StatusText"/> 是失敗的原因。</summary>
    public bool StatusIsProblem => _look.IsProblem;

    /// <summary>「需要更新主程式才能安裝」旁邊的「更新主程式」，只有安裝版才有。</summary>
    public bool ShowsHostUpdate => _look.NeedsNewerHost && _store.Page.CanUpdateHost;

    /// <summary>右邊現在顯示這一個。給左邊的選項綁定。</summary>
    public bool IsSelected
    {
        get => ReferenceEquals(_store.Selected, this);
        set
        {
            if (value) _store.Select(this);
        }
    }

    /// <summary>插件識別碼。</summary>
    internal string Id => _latest.Id;

    /// <summary>插件索引、下載或安裝的狀態變了。</summary>
    /// <param name="latest">插件索引裡的這個插件。</param>
    /// <param name="rows">「插件」畫面左欄同一個插件的每一列，沒有裝是空的。</param>
    /// <param name="offer">可以安裝時才有。</param>
    internal void Show(IndexedPlugin latest, IReadOnlyList<PluginItemViewModel> rows, PluginOffer? offer)
    {
        if (!ReferenceEquals(_latest, latest))
        {
            _latest = latest;
            _plugin = PluginLook.Of(latest.Icon, latest.AccentColor);
        }

        // 排好安裝的比排定移除的優先：移除之後又裝了同一個插件時，重新啟動後是裝好的
        if ((rows.FirstOrDefault(r => r.Install is not null) ?? rows.FirstOrDefault(r => r.IsRemoving)) is { } waiting)
        {
            (VersionText, StatusLabel, _look) = (VersionOf(waiting), waiting.StatusLabel, Done(waiting.StatusText));
        }
        else if (rows.Count > 0 || offer is not { Kind: JobKind.Install })
        {
            (VersionText, StatusLabel, _look) = (rows.Count > 0 ? VersionOf(rows[0]) : null, Installed, Done(Installed));
        }
        else
        {
            (VersionText, StatusLabel, _look) = ($"版本 {latest.Version}", null, OfferLook.Of(offer));
        }

        // 空字串代表全部的屬性都可能變了
        OnPropertyChanged(string.Empty);
    }

    internal void ShowSelection() => OnPropertyChanged(nameof(IsSelected));

    /// <summary>換了外觀，圖示的顏色跟著換。</summary>
    internal void ShowTint() => OnPropertyChanged(nameof(Tint));

    private static OfferLook Done(string text) => new(text, null, null, false, null, false);

    private static string? VersionOf(PluginItemViewModel row) => row.Version ?? (row.Entry is { } entry ? $"版本 {entry.Info.Version}" : null);

    /// <summary>「安裝」或「再試一次」：排進下載，不跳確認視窗。</summary>
    [RelayCommand]
    private void Install()
    {
        if (CanInstall) _store.Page.Download(Id);
    }

    /// <summary>「更新主程式」：換到「設定」畫面的「版本」區塊。</summary>
    [RelayCommand]
    private void UpdateHost() => _store.Page.ShowHostUpdate();
}
