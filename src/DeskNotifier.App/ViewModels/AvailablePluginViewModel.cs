using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面右欄：選到「可以安裝」裡的插件時顯示，有版本、說明和「安裝」。插件索引或下載的狀態變了就跟著變。只能在畫面執行緒上使用。
/// </summary>
public sealed partial class AvailablePluginViewModel : ObservableObject
{
    private readonly PluginsViewModel _page;
    private string _name = "";
    private PluginLook _plugin = PluginLook.Of(null, null);
    private string _versionText = "";
    private string _description = "";
    private OfferLook _look = new(null, null, null, false, null, false);

    internal AvailablePluginViewModel(PluginsViewModel page, PluginOffer offer)
    {
        _page = page;
        Id = offer.Latest.Id;
        Show(offer);
    }

    /// <summary>插件索引寫的名稱，整理過。</summary>
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>插件索引寫的圖示，讀不懂或沒寫的用鈴鐺。</summary>
    public Geometry Icon => _plugin.Icon;

    /// <summary>圖示的顏色和後面的淡底，跟著外觀變。</summary>
    public PluginTint Tint => _page.TintOf(_plugin);

    /// <summary>名稱下面那行小字，例如「版本 0.2.0」。</summary>
    public string VersionText
    {
        get => _versionText;
        private set => SetProperty(ref _versionText, value);
    }

    /// <summary>插件索引寫的說明，整理過。</summary>
    public string Description
    {
        get => _description;
        private set => SetProperty(ref _description, value);
    }

    /// <summary>「安裝」或「再試一次」。不顯示按鈕是 null。</summary>
    public string? ButtonText => _look.ButtonText;

    /// <summary>按鈕能按。</summary>
    public bool CanInstall => _look.CanPress;

    /// <summary>按鈕不能按的原因，例如「正在安裝」。能按時是 null。</summary>
    public string? ButtonTip => _look.ButtonTip;

    /// <summary>按鈕下面那行字，例如「下載中… 40%」。沒有的話是 null。</summary>
    public string? StatusText => _look.Text;

    /// <summary>「需要更新主程式才能安裝」旁邊的「更新主程式」，只有安裝版才有。</summary>
    public bool ShowsHostUpdate => _look.NeedsNewerHost && _page.CanUpdateHost;

    /// <summary><see cref="StatusText"/> 是失敗的原因。</summary>
    public bool StatusIsProblem => _look.IsProblem;

    /// <summary>插件識別碼。</summary>
    internal string Id { get; }

    /// <summary>插件索引或下載的狀態變了。</summary>
    internal void Show(PluginOffer offer)
    {
        var latest = offer.Latest;
        Name = latest.Name;
        _plugin = PluginLook.Of(latest.Icon, latest.AccentColor);
        OnPropertyChanged(nameof(Icon));
        ShowTint();
        VersionText = $"版本 {latest.Version}";
        Description = latest.Description;
        _look = OfferLook.Of(offer);
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(ButtonTip));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusIsProblem));
        OnPropertyChanged(nameof(ShowsHostUpdate));
    }

    /// <summary>換了外觀，圖示的顏色跟著換。</summary>
    internal void ShowTint() => OnPropertyChanged(nameof(Tint));

    /// <summary>「安裝」或「再試一次」：排進下載，不跳確認視窗。</summary>
    [RelayCommand]
    private void Install()
    {
        if (CanInstall) _page.Download(Id);
    }

    /// <summary>「更新主程式」：換到「設定」畫面的「版本」區塊。</summary>
    [RelayCommand]
    private void UpdateHost() => _page.ShowHostUpdate();
}
