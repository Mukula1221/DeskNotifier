using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「插件」畫面左欄的一個插件，例如「示範插件／正常」。沒有載入的插件也在清單裡，狀態是「沒有載入」。
/// 剛從檔案安裝、還沒重新啟動的是「重新啟動後才會裝好」。排定移除、上次啟動資料夾刪不掉的是「重新啟動後移除」。
/// </summary>
public sealed class PluginItemViewModel : ObservableObject, IPluginMenu
{
    private const string NotLoadedText = "沒有載入";

    private static readonly string RemovingText = new PluginState(PluginCondition.Removing).Text;

    private readonly PluginsViewModel _page;
    private string _name;
    private StatusKind _statusKind;
    private string _statusText;
    private bool _isRemoving;
    private string? _removeProblem;
    private ActionState _toggleState = new(true, null);
    private ActionState _restartState = new(true, null);
    private ActionState _addConnectionState = new(true, null);
    private ActionState _muteState = new(true, null);
    private ActionState _removeConnectionState = new(true, null);
    private ActionState _removeState = new(true, null);
    private bool _hasUpdate;
    private string? _updateTip;
    private UpdateBarViewModel? _updateBar;

    internal PluginItemViewModel(PluginsViewModel page, PluginEntry entry)
    {
        _page = page;
        Entry = entry;
        _name = entry.DisplayName;
        Icon = PluginLook.Of(entry.Info.Icon, entry.Info.AccentColor).Icon;
        _statusKind = StatusKinds.Of(entry.State);
        _statusText = StatusKinds.TextOf(entry);
        RefreshActions();
    }

    internal PluginItemViewModel(PluginsViewModel page, BrokenPlugin broken)
    {
        _page = page;
        Broken = broken;
        _name = broken.Name;
        Problem = broken.Problem;
        Icon = PluginLook.Of(null, null).Icon;
        _statusKind = StatusKind.NotLoaded;
        _isRemoving = page.IsMarkedRemoved(broken);
        _statusText = _isRemoving ? RemovingText : NotLoadedText;
        RefreshActions();
    }

    internal PluginItemViewModel(PluginsViewModel page, PendingInstall install)
    {
        _page = page;
        Install = install;
        _name = install.Name;
        Version = $"版本 {install.Version}";
        Icon = PluginLook.Of(null, null).Icon;
        _statusKind = StatusKind.NotLoaded;
        _statusText = "重新啟動後才會裝好";
        RefreshActions();
    }

    internal PluginItemViewModel(PluginsViewModel page, PendingRemoval removal)
    {
        _page = page;
        Removal = removal;
        _name = removal.Name;
        Problem = "插件的檔案還刪不掉，下次啟動再刪。";
        Icon = PluginLook.Of(null, null).Icon;
        _statusKind = StatusKind.NotLoaded;
        _isRemoving = true;
        _statusText = RemovingText;
        RefreshActions();
    }

    internal PluginItemViewModel(PluginsViewModel page, PluginOffer offer)
    {
        _page = page;
        Offer = offer;
        _name = offer.Latest.Name;
        Icon = PluginLook.Of(offer.Latest.Icon, offer.Latest.AccentColor).Icon;
        _statusKind = StatusKind.NotLoaded;
        _statusText = "";
        RefreshActions();
    }

    /// <summary>
    /// 插件的名稱，整理過。載入好的是顯示名稱。沒有載入的從插件檔裝的是說明檔的名稱，手動放的資料夾是資料夾名稱。
    /// </summary>
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>插件的圖示，讀不懂或沒有載入的用鈴鐺。</summary>
    public Geometry Icon { get; }

    /// <summary>左欄的狀態圖示畫哪一種。</summary>
    public StatusKind StatusKind
    {
        get => _statusKind;
        private set => SetProperty(ref _statusKind, value);
    }

    /// <summary>狀態圖示的 tooltip 和報讀名稱，例如「正常」「需要重新登入：帳號或密碼錯誤」「沒有載入」。</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>沒有載入的原因，整理過。載入好的和剛從檔案安裝的是 null。</summary>
    public string? Problem { get; }

    /// <summary>剛從檔案安裝、還沒重新啟動的版本，例如「版本 0.1.0」。其他的是 null。</summary>
    public string? Version { get; }

    /// <summary>移除失敗的原因，或移除時密碼刪不掉這類要讓使用者知道的事，顯示在標題下面。沒有的話是 null。</summary>
    public string? RemoveProblem
    {
        get => _removeProblem;
        internal set => SetProperty(ref _removeProblem, value);
    }

    /// <summary>現在可以按「更新」，左欄狀態圖示左邊顯示主題色的向上箭頭。需要比較新的主程式、正在下載、失敗過的都不算。</summary>
    public bool HasUpdate
    {
        get => _hasUpdate;
        private set => SetProperty(ref _hasUpdate, value);
    }

    /// <summary>箭頭的 tooltip 和報讀名稱，例如「有新版 0.2.0」。沒有箭頭時是 null。</summary>
    public string? UpdateTip
    {
        get => _updateTip;
        private set => SetProperty(ref _updateTip, value);
    }

    /// <summary>沒有載入、剛排好還沒重新啟動的插件有新版時，右欄的橫條。沒有新版是 null。載入好的插件用 <see cref="PluginDetailViewModel.UpdateBar"/>。</summary>
    public UpdateBarViewModel? UpdateBar
    {
        get => _updateBar;
        private set => SetProperty(ref _updateBar, value);
    }

    /// <summary>右欄顯示這一個的時候，插件都沒有載入，第一個項目一定是「啟用」。</summary>
    public string EnableText => "啟用";

    /// <inheritdoc />
    public ActionState ToggleState
    {
        get => _toggleState;
        private set => SetProperty(ref _toggleState, value);
    }

    /// <inheritdoc />
    public ActionState RestartState
    {
        get => _restartState;
        private set => SetProperty(ref _restartState, value);
    }

    /// <inheritdoc />
    public ActionState AddConnectionState
    {
        get => _addConnectionState;
        private set => SetProperty(ref _addConnectionState, value);
    }

    /// <summary>右欄顯示這一個的時候，插件都沒有載入，只會有一組連線。</summary>
    public bool ShowsRemoveConnection => false;

    /// <inheritdoc />
    public string MuteText => "不跳 Windows 通知";

    /// <summary>載入好的插件右欄顯示的是 <see cref="PluginDetailViewModel"/>，這裡沒有這一項。</summary>
    public bool ShowsMute => false;

    /// <summary>藏起來的項目也照其他項目算，選單的每一項才有一樣的原因。</summary>
    public ActionState MuteState
    {
        get => _muteState;
        private set => SetProperty(ref _muteState, value);
    }

    /// <inheritdoc />
    public ActionState RemoveConnectionState
    {
        get => _removeConnectionState;
        private set => SetProperty(ref _removeConnectionState, value);
    }

    /// <inheritdoc />
    public ActionState RemoveState
    {
        get => _removeState;
        private set => SetProperty(ref _removeState, value);
    }

    /// <summary>右欄現在顯示這一個。設成 true 就換過去，有還沒存的修改時會先問。給左欄的選項綁定。</summary>
    public bool IsSelected
    {
        get => ReferenceEquals(_page.Selected, this);
        set
        {
            if (value) _page.Select(this);
        }
    }

    internal PluginEntry? Entry { get; }

    internal BrokenPlugin? Broken { get; }

    internal PendingInstall? Install { get; }

    internal PendingRemoval? Removal { get; }

    /// <summary>「可以安裝」裡的那一列：插件索引裡有、這台電腦沒有的插件。其他的是 null。</summary>
    internal PluginOffer? Offer { get; private set; }

    /// <summary>插件識別碼。手動放的資料夾沒載入過、上次啟動資料夾刪不掉的是 null。</summary>
    internal string? PluginId => Entry?.Info.Id ?? Broken?.Id ?? Install?.Id ?? Offer?.Latest.Id;

    // 沒有載入的插件沒有連線，借用插件 Id：連線 Id 現在和插件 Id 一樣（看 ConnectionSettings.ConnectionId）
    /// <summary>這個插件的通知存在哪一組連線，左側選單用來算未讀和篩選清單。不知道的話是 null，例如手動放的資料夾沒載入過。</summary>
    internal string? ConnectionId => Entry?.ConnectionId ?? Broken?.Id ?? Install?.Id;

    /// <summary>上次啟動資料夾刪不掉的那一列。插件已經移除了，通知也刪了。</summary>
    internal bool IsLeftover => Removal is not null;

    /// <summary>「移除…」要交給 <see cref="PluginRemover.RemoveAsync"/> 的資料夾和識別碼。「讀不了放插件的資料夾」那一列和上次啟動資料夾刪不掉的那一列是 null。</summary>
    internal (string Folder, string? Id)? RemoveTarget =>
        Entry is { } entry ? (entry.FolderName, entry.Info.Id)
        : Broken is { Folder: { } folder } broken ? (folder, broken.Id)
        : Install is { } install ? (install.Folder, install.Id)
        : null;

    /// <summary>左欄重建時，用來找回原本選到的那一個。</summary>
    internal bool IsSameAs(PluginItemViewModel? other) =>
        other is not null
        && ((Entry is not null && Entry == other.Entry)
            || (Broken is not null && Broken == other.Broken)
            || (Install is not null && Install == other.Install)
            || (Removal is not null && Removal == other.Removal)
            || (Offer is not null && Offer.Latest.Id == other.Offer?.Latest.Id));

    /// <summary>已安裝的插件：插件索引有可以更新的版本是 <paramref name="update"/>，沒有是 null。</summary>
    internal void ShowUpdate(PluginOffer? update)
    {
        var tip = update is { State: OfferState.Available } ? $"有新版 {update.Latest.Version}" : null;
        HasUpdate = tip is not null;
        UpdateTip = tip;
        UpdateBar = UpdateBarViewModel.Show(UpdateBar, _page, update);
    }

    /// <summary>「可以安裝」的那一列：插件索引或下載的狀態變了。</summary>
    internal void ShowOffer(PluginOffer offer)
    {
        Offer = offer;
        Name = offer.Latest.Name;
    }

    internal void Refresh()
    {
        if (Broken is not null)
        {
            _isRemoving = _page.IsMarkedRemoved(Broken);
            StatusText = _isRemoving ? RemovingText : NotLoadedText;
        }

        RefreshActions();
        if (Entry is null) return;
        var state = Entry.State;
        Name = Entry.DisplayName;
        StatusKind = StatusKinds.Of(state);
        StatusText = StatusKinds.TextOf(Entry);
    }

    internal void ShowSelection() => OnPropertyChanged(nameof(IsSelected));

    // 載入好的插件右欄顯示的是 PluginDetailViewModel，這裡只看狀態，不知道那邊是不是正在儲存
    internal void RefreshActions()
    {
        var condition = Entry?.State.Condition;
        var context = new PluginActionContext(
            IsLoaded: Entry is not null, IsRemoving: condition == PluginCondition.Removing || _isRemoving, IsPendingInstall: Install is not null,
            IsPlugin: RemoveTarget is not null || Removal is not null, IsListReady: _page.IsListReady, IsBusy: false, condition);
        ToggleState = PluginActions.Toggle(context);
        RestartState = PluginActions.Restart(context);
        AddConnectionState = PluginActions.AddConnection(context);
        MuteState = PluginActions.MuteToasts(context);
        RemoveConnectionState = PluginActions.RemoveConnection(context);
        RemoveState = PluginActions.Remove(context);
    }
}
