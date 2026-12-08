using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面右欄說明下面的橫條：已安裝的插件有新版，例如「有新版 0.2.0，現在是 0.1.0」和「更新」。
/// 載入好和沒有載入的插件都用這一份。只能在畫面執行緒上使用。
/// </summary>
public sealed partial class UpdateBarViewModel : ObservableObject
{
    private readonly PluginsViewModel _page;
    private readonly string _id;
    private OfferLook _look;

    private UpdateBarViewModel(PluginsViewModel page, PluginOffer offer)
    {
        _page = page;
        _id = offer.Latest.Id;
        _look = OfferLook.Of(offer);
        IsLoadFailed = offer.State == OfferState.LoadFailed;
    }

    /// <summary>第一行，例如「有新版 0.2.0，現在是 0.1.0」「下載中… 40%」。</summary>
    public string? Text => _look.Text;

    /// <summary>第二行，這一版改了什麼。沒寫或不是「有新版」時是 null。</summary>
    public string? Notes => _look.Notes;

    /// <summary>右邊的按鈕，「更新」或「再試一次」。沒有按鈕是 null。</summary>
    public string? ButtonText => _look.ButtonText;

    /// <summary>按鈕能按。</summary>
    public bool CanPress => _look.CanPress;

    /// <summary>按鈕不能按的原因，例如「正在更新」。能按時是 null。</summary>
    public string? ButtonTip => _look.ButtonTip;

    /// <summary>「需要更新主程式才能安裝」旁邊的「更新主程式」，只有安裝版才有。</summary>
    public bool ShowsHostUpdate => _look.NeedsNewerHost && _page.CanUpdateHost;

    /// <summary>新版裝好、重新啟動後載入失敗。右欄原本講同一件事的紅字要藏起來。</summary>
    internal bool IsLoadFailed { get; private set; }

    /// <summary>照 <paramref name="offer"/> 更新原本的橫條，沒有的話建一個新的。沒有新版時是 null。</summary>
    internal static UpdateBarViewModel? Show(UpdateBarViewModel? bar, PluginsViewModel page, PluginOffer? offer)
    {
        if (offer is null) return null;
        if (bar is null || bar._id != offer.Latest.Id) return new UpdateBarViewModel(page, offer);

        // 同一個橫條留著，鍵盤的焦點才不會因為換掉整塊而不見
        bar._look = OfferLook.Of(offer);
        bar.IsLoadFailed = offer.State == OfferState.LoadFailed;
        bar.OnPropertyChanged(nameof(Text));
        bar.OnPropertyChanged(nameof(Notes));
        bar.OnPropertyChanged(nameof(ButtonText));
        bar.OnPropertyChanged(nameof(CanPress));
        bar.OnPropertyChanged(nameof(ButtonTip));
        bar.OnPropertyChanged(nameof(ShowsHostUpdate));
        return bar;
    }

    /// <summary>「更新」或「再試一次」：排進下載，不跳確認視窗。</summary>
    [RelayCommand]
    private void Update()
    {
        if (CanPress) _page.Download(_id);
    }

    /// <summary>「更新主程式」：換到「設定」畫面的「版本」區塊。</summary>
    [RelayCommand]
    private void UpdateHost() => _page.ShowHostUpdate();
}
