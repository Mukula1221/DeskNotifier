using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.UI;
using DeskNotifier.Core;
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
        _statusText = entry.State.Text;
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
        StatusText = state.Text;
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
        RemoveState = PluginActions.Remove(context);
    }
}

/// <summary>
/// 「插件」畫面：左欄是已安裝和可以安裝的插件、「從檔案安裝…」和「檢查更新」，右欄是選到的插件的設定或「安裝」，上方是等著重新啟動才會裝好或移除的插件。
/// 插件的狀態、插件索引和下載的狀態變了就跟著變。只能在畫面執行緒上使用。
/// </summary>
/// <remarks>
/// 匯入設定會換掉連線的設定，不能和這一頁的存檔、安裝同時做。匯入前先用 <see cref="WaitUntilIdleAsync"/> 等 <see cref="IsBusy"/> 變成 false，
/// 再把 <see cref="IsBlocked"/> 設成 true，匯入完設回 false，表單會換成新的設定。「從檔案安裝…」和「移除…」也照這個做法。
/// </remarks>
public sealed partial class PluginsViewModel : ObservableObject, IDisposable
{
    private const string LogSource = "畫面";

    private readonly AppServices _services;
    private readonly PluginManager _plugins;
    private readonly JsonStore<AppSettings> _settings;
    private readonly FileLog _log;
    private readonly IFilePicker _files;
    private readonly PluginUpdates _updates;

    private IReadOnlyList<PluginEntry> _knownPlugins = [];
    private IReadOnlyList<BrokenPlugin> _knownBroken = [];
    private IReadOnlyList<PendingInstall> _knownInstalls = [];
    private IReadOnlyList<PendingRemoval> _knownLeftovers = [];
    private IReadOnlyList<PendingRemoval> _removals = [];
    private readonly HashSet<string> _removedFolders = new(StringComparer.OrdinalIgnoreCase);
    private PluginItemViewModel? _selected;
    private object? _shown;
    private PluginItemViewModel? _pending;
    private bool _asksBeforeRestart;
    private bool _isPageShown;
    private bool _isWindowShown;
    private bool _isBlocked;
    private AppSettings? _blockedSettings;
    private int _working;
    private bool _isInstalling;
    private bool _isRemoving;
    private string? _installProblem;
    private string? _pendingInstalls;
    private IReadOnlyList<PluginOffer> _offers = [];
    private bool _isChecking;
    private string? _checkText;
    private bool _isDisposed;

    /// <param name="services">插件、設定、log 和安裝插件檔都從這裡拿，重新啟動也是請它做。</param>
    /// <param name="files">「從檔案安裝…」選插件檔。</param>
    public PluginsViewModel(AppServices services, IFilePicker files)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(files);

        _services = services;
        _plugins = services.Plugins;
        _settings = services.Settings;
        _log = services.Log;
        _files = files;
        _updates = services.Updates;
        _plugins.Changed += OnPluginsChanged;
        services.Installer.Changed += OnInstallsChanged;
        _updates.Changed += OnUpdatesChanged;
        _settings.Changed += OnSettingsChanged;
        Refresh();
        _pendingInstalls = DescribePending();
    }

    /// <summary>
    /// 左欄的插件，載入好的在前面，依顯示名稱排序，接著是沒有載入的、剛從檔案安裝還沒重新啟動的、上次啟動資料夾刪不掉的。
    /// 插件的狀態變了只更新文字，不會換掉項目，鍵盤的焦點才會留著。改了顯示名稱、順序跟著變，或排進、取消安裝的話，整份重建。
    /// </summary>
    public ObservableCollection<PluginItemViewModel> Items { get; } = [];

    /// <summary>
    /// 左欄「可以安裝」的插件：插件索引裡有、「已安裝」任何一列都沒有這個識別碼的，依名稱排序。從來沒抓到插件索引時是空的。
    /// 插件索引或下載的狀態變了只更新內容，有插件加進來、拿掉或順序變了才整份重建。
    /// </summary>
    public ObservableCollection<PluginItemViewModel> Available { get; } = [];

    /// <summary>「可以安裝」有任何一個，標題才顯示。</summary>
    public bool HasAvailable => Available.Count > 0;

    /// <summary>「已安裝」有任何一個，標題才顯示。</summary>
    public bool HasInstalled => Items.Count > 0;

    /// <summary>有任何插件，包含沒有載入的和「可以安裝」的。都沒有時顯示「還沒有插件」。</summary>
    public bool HasPlugins => Items.Count > 0 || Available.Count > 0;

    /// <summary>正在抓插件索引，「檢查更新」不能按。</summary>
    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value)) OnPropertyChanged(nameof(CheckTip));
        }
    }

    /// <summary>「檢查更新」不能按的原因，能按時是 null。</summary>
    public string? CheckTip => _isChecking ? "正在檢查" : null;

    /// <summary>
    /// 「檢查更新」下面的小字：「檢查中…」、按了之後沒有新版的「都是最新版」，或最近一次失敗的「檢查更新失敗：（原因）」。其他時候是 null。
    /// </summary>
    public string? CheckText
    {
        get => _checkText;
        private set => SetProperty(ref _checkText, value);
    }

    /// <summary>左欄選到的插件。</summary>
    public PluginItemViewModel? Selected => _selected;

    /// <summary>右欄的內容：載入好的插件是 <see cref="PluginDetailViewModel"/>，沒有載入的是 <see cref="PluginItemViewModel"/>。</summary>
    public object? Shown
    {
        get => _shown;
        private set
        {
            if (SetProperty(ref _shown, value)) OnPropertyChanged(nameof(Detail));
        }
    }

    /// <summary>選到的插件的設定，沒有載入的插件是 null。</summary>
    public PluginDetailViewModel? Detail => _shown as PluginDetailViewModel;

    /// <summary>使用者改了還沒存就要換到別的插件，或要重新啟動，正在問要不要放棄修改。</summary>
    public bool AsksToDiscard => _pending is not null || _asksBeforeRestart;

    /// <summary>現在的外觀，打開安裝的確認視窗時用。</summary>
    public Appearance Appearance => _settings.Current.Appearance;

    /// <summary>「從檔案安裝…」沒有裝的原因，例如「這不是 Desk Notifier 的插件檔」。沒有問題是 null，下一次按的時候清掉。</summary>
    public string? InstallProblem
    {
        get => _installProblem;
        private set => SetProperty(ref _installProblem, value);
    }

    /// <summary>「從檔案安裝…」不能按的原因，能按時是 null。安裝和匯入設定時整頁擋住，按鈕跟著不能按。</summary>
    public string? InstallTip => _isBlocked ? "正在安裝，完成後才能操作" : null;

    /// <summary>看得到「從檔案安裝…」：要在「設定」打開開發者選項「允許從檔案安裝沒有簽章的插件」。</summary>
    public bool CanInstallFromFile => _settings.Current.AllowUnsignedPluginFiles;

    /// <summary>
    /// 排隊中的安裝和移除，例如「重新啟動後才會裝好：A 0.1.0。重新啟動後才會移除：示範插件」。只有一種時只寫那一句。沒有的話是 null。
    /// </summary>
    public string? PendingInstalls
    {
        get => _pendingInstalls;
        private set => SetProperty(ref _pendingInstalls, value);
    }

    /// <summary>
    /// 存檔、啟用、停用、從檔案安裝或移除正在進行，結束時變回 false 並觸發 <c>PropertyChanged</c>。匯入設定要等這個變成 false 才能開始。
    /// </summary>
    public bool IsBusy => _working > 0;

    /// <summary>
    /// true 的時候整頁都不能操作，匯入設定時用。設回 false 時，設定在這段時間存過的話，表單換成存好的設定，還沒存的修改和輸入過的密碼都會清掉。
    /// 設定沒有變的話，例如匯入失敗，還沒存的修改留著。
    /// </summary>
    public bool IsBlocked
    {
        get => _isBlocked;
        set
        {
            if (!SetProperty(ref _isBlocked, value)) return;
            OnPropertyChanged(nameof(InstallTip));
            if (value)
            {
                _blockedSettings = _settings.Current;
                Detail?.CancelTest();
                return;
            }

            // JsonStore 每次存檔都換一個新物件。同一個物件代表什麼都沒有匯入，使用者打到一半的不能清掉
            if (ReferenceEquals(_settings.Current, _blockedSettings)) return;

            // 還沒存的修改已經換成匯入的設定，不用再問要不要放棄
            SetPending(null);
            Detail?.Reload();
        }
    }

    /// <summary>主視窗現在在「插件」這一頁。打開時距離上次檢查夠久就在背景檢查更新。離開時取消正在測試的連線，拿掉「都是最新版」。</summary>
    public bool IsPageShown
    {
        get => _isPageShown;
        set
        {
            if (!SetProperty(ref _isPageShown, value)) return;
            if (value)
            {
                _updates.PageOpened();
                return;
            }

            Detail?.CancelTest();
            _updates.ClearFoundNothing();
        }
    }

    /// <summary>主視窗看得到。按 X 只是收起來，所以收起來時要清掉輸入到一半的密碼，並取消正在測試的連線。</summary>
    public bool IsWindowShown
    {
        get => _isWindowShown;
        set
        {
            if (!SetProperty(ref _isWindowShown, value) || value) return;
            Detail?.CancelTest();
            Detail?.ForgetTypedSecrets();
        }
    }

    /// <summary>不再跟著插件更新，取消正在測試的連線，清掉輸入過的密碼。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _plugins.Changed -= OnPluginsChanged;
        _services.Installer.Changed -= OnInstallsChanged;
        _updates.Changed -= OnUpdatesChanged;
        _settings.Changed -= OnSettingsChanged;
        Detail?.Dispose();
    }

    /// <summary>「放棄修改」：換到剛才要換的插件，或重新啟動。</summary>
    public void DiscardChanges()
    {
        if (_asksBeforeRestart)
        {
            SetPending(null);
            Detail?.Discard();
            _services.RequestRestart();
            return;
        }

        if (_pending is { } pending) Show(pending);
    }

    /// <summary>「繼續編輯」：留在原本的插件，不重新啟動。</summary>
    public void KeepEditing() => SetPending(null);

    /// <summary>
    /// 「從檔案安裝…」：請使用者選插件檔，檢查過再用 <paramref name="confirm"/> 問，按了「安裝」才排進去，重新啟動後裝好。
    /// 不能裝的原因放在 <see cref="InstallProblem"/>。和匯入設定一樣，先等存檔做完，讀檔、檢查和排隊的時候再整頁擋住，
    /// 這段時間也算在 <see cref="IsBusy"/> 裡，匯入設定會等它裝好。
    /// 沒打開開發者選項（<see cref="CanInstallFromFile"/> 是 false）時什麼都不做。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「安裝」時回傳 true。</param>
    public async Task InstallAsync(Func<InstallViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (_isInstalling || _isBlocked || !CanInstallFromFile) return;

        _isInstalling = true;
        InstallProblem = null;
        try
        {
            // 存檔做完前就擋住的話，解開時表單會換成存好的設定，存檔的結果訊息就不見了
            await WaitUntilIdleAsync();

            // 匯入不算在 IsBusy 裡，等的時候匯入可能已經擋住整頁，這次就不做
            if (_isBlocked) return;

            WorkStarted();
            IsBlocked = true;
            try
            {
                InstallProblem = await InstallFileAsync(confirm);
            }
            finally
            {
                IsBlocked = false;
                WorkEnded();
            }

            ShowInstalls();
        }
        finally
        {
            _isInstalling = false;
        }
    }

    /// <summary>
    /// 「移除…」：用 <paramref name="confirm"/> 問過，按了「移除」才移除左欄選到的插件。設定、密碼和通知馬上刪掉，插件的檔案重新啟動後才刪。
    /// 剛從檔案安裝、還沒重新啟動的，等於取消安裝，那一列從左欄消失，改選左欄第一個。
    /// 有還沒存的修改時不問要不要放棄，直接丟掉，因為設定本來就要刪。和「從檔案安裝…」一樣，先等存檔做完，移除時整頁擋住，
    /// 這段時間也算在 <see cref="IsBusy"/> 裡。結果的訊息顯示在右欄標題下面。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「移除」時回傳 true。</param>
    public async Task RemoveAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        if (_isRemoving || _isBlocked || _selected is not { RemoveTarget: { } target } item) return;
        if (Shown is not IPluginMenu { RemoveState.IsEnabled: true }) return;

        _isRemoving = true;
        try
        {
            if (!await confirm(ConfirmViewModel.ForRemovingPlugin(item.Name, item.Install is not null))) return;

            await WaitUntilIdleAsync();

            // 等的時候匯入可能已經擋住整頁，或使用者換到了別的插件
            if (_isBlocked || !ReferenceEquals(_selected, item)) return;

            ShowRemoveProblem(null);
            WorkStarted();
            IsBlocked = true;
            (bool IsMarked, string? Problem) result;
            try
            {
                result = await RemoveFolderAsync(target.Folder, target.Id);
            }
            finally
            {
                IsBlocked = false;
                WorkEnded();
            }

            // 再按一次移除會找不到這個資料夾。排定移除後又裝了同一個插件時，plugins.json 不再記成排定移除，靠這份才知道這一列已經移除了
            if (result.IsMarked) _removedFolders.Add(target.Folder);
            ShowInstalls();

            // 取消安裝的話，那一列已經不見了，改選了別的插件
            if (!ReferenceEquals(_selected, item)) return;
            if (result.IsMarked) Detail?.Reload();
            ShowRemoveProblem(result.Problem);
        }
        finally
        {
            _isRemoving = false;
        }
    }

    /// <summary>「重新啟動」：排隊中的安裝要重新啟動才會裝好。目前的插件有還沒存的修改時，先問要不要放棄。</summary>
    public void Restart()
    {
        if (_isBlocked) return;
        if (Detail?.HasChanges == true)
        {
            SetPending(null, asksBeforeRestart: true);
            return;
        }

        _services.RequestRestart();
    }

    /// <summary>「更新」「安裝」或「再試一次」：排進下載，在背景一次做一個。匯入設定或安裝時整頁擋住，這時候不做。</summary>
    internal void Download(string id)
    {
        if (!_isBlocked) _updates.Download(id);
    }

    /// <summary>主程式會自己更新，「需要更新主程式」旁邊放「更新主程式」。不是安裝版時是 false。</summary>
    internal bool CanUpdateHost => _services.HostUpdates is not null;

    /// <summary>按了「更新主程式」，要換到「設定」畫面的「版本」區塊。</summary>
    internal event Action? HostUpdateRequested;

    /// <summary>觸發 <see cref="HostUpdateRequested"/>。這一頁還沒存的修改留著，換回來時還在。</summary>
    internal void ShowHostUpdate()
    {
        if (!_isBlocked) HostUpdateRequested?.Invoke();
    }

    /// <summary>「檢查更新」：馬上抓一次插件索引，不管上次什麼時候抓過。</summary>
    [RelayCommand]
    private Task CheckAsync() => _updates.CheckAsync(byUser: true);

    /// <summary>換到 <paramref name="item"/>。目前的插件有還沒存的修改時，先問要不要放棄。</summary>
    internal void Select(PluginItemViewModel item)
    {
        if (ReferenceEquals(item, _selected) || _isBlocked) return;

        // 左欄的選項已經自己勾起來了，PluginsView 會把它改回 IsSelected
        if (Detail?.HasChanges == true)
        {
            SetPending(item);
            return;
        }

        Show(item);
    }

    /// <summary>換到這組連線的插件，和在左欄點它一樣。不認得的連線不換。</summary>
    internal void SelectConnection(string connectionId)
    {
        if (Items.FirstOrDefault(i => i.Entry?.ConnectionId == connectionId) is { } item) Select(item);
    }

    /// <summary><c>plugins.json</c> 讀得到，「移除…」才知道要刪哪個資料夾。</summary>
    internal bool IsListReady => _services.Installer.IsListReady;

    /// <summary>這個沒有載入的插件已經排定移除。</summary>
    internal bool IsMarkedRemoved(BrokenPlugin broken) =>
        broken.Folder is { } folder && (_removedFolders.Contains(folder) || _removals.Any(r => IsSame(r, broken)));

    /// <summary>存檔、啟用、停用、從檔案安裝或移除開始了，結束時要呼叫 <see cref="WorkEnded"/>。</summary>
    internal void WorkStarted()
    {
        if (_working++ == 0) OnPropertyChanged(nameof(IsBusy));
    }

    internal void WorkEnded()
    {
        if (--_working == 0) OnPropertyChanged(nameof(IsBusy));
    }

    /// <summary>等到 <see cref="IsBusy"/> 是 false。回來之後到下一個 await 之前，不會有新的存檔開始，可以接著設定 <see cref="IsBlocked"/>。</summary>
    internal async Task WaitUntilIdleAsync()
    {
        // await 之後的程式不在 PropertyChanged 裡面接著跑，存檔的程式才能先做完。
        // 晚一點跑的話中間可能又開始新的存檔，所以迴圈再檢查一次。最後一次檢查到擋住之間沒有 await，不會再有新的存檔開始
        while (IsBusy)
        {
            var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(IsBusy) && !IsBusy) idle.TrySetResult();
            }

            PropertyChanged += OnChanged;
            try
            {
                if (IsBusy) await idle.Task;
            }
            finally
            {
                PropertyChanged -= OnChanged;
            }
        }
    }

    private void Show(PluginItemViewModel? item)
    {
        Detail?.Dispose();
        _selected = item;
        SetPending(null);
        Shown = item switch
        {
            { Entry: { } entry } => new PluginDetailViewModel(entry, _plugins, _settings, _log, this),
            { Offer: { } offer } => new AvailablePluginViewModel(this, offer),
            _ => item,
        };
        Detail?.ShowUpdate(UpdateOf(_offers, item?.PluginId));
        ShowSelection();
    }

    private void SetPending(PluginItemViewModel? item, bool asksBeforeRestart = false)
    {
        if (ReferenceEquals(_pending, item) && _asksBeforeRestart == asksBeforeRestart) return;
        _pending = item;
        _asksBeforeRestart = asksBeforeRestart;
        OnPropertyChanged(nameof(AsksToDiscard));
    }

    /// <returns>沒有裝的原因，可以直接顯示。裝好、取消了都是 null。</returns>
    private async Task<string?> InstallFileAsync(Func<InstallViewModel, Task<bool>> confirm)
    {
        byte[]? bytes;
        try
        {
            bytes = await _files.ReadBytesAsync();
        }
        catch (InvalidDataException)
        {
            // 選擇器只在檔案超過 100 MB 時丟這個。和插件檔解開太大用同一句話，使用者才看得出是同一件事
            return PluginPackage.TooLarge;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, ex);
            return SettingsMessages.FileNotRead;
        }

        if (bytes is null) return null;

        InstallViewModel question;
        try
        {
            var package = PluginPackage.Read(bytes, PluginManager.HostVersion);
            question = new InstallViewModel(package, _services.Installer.Check(package, _plugins.Plugins, _plugins.Broken));
        }
        catch (PluginPackageException ex)
        {
            return ex.Message;
        }

        if (!await confirm(question)) return null;

        try
        {
            // 插件檔最大 100 MB，解壓不能卡住畫面
            using (await _services.ChangeLock.EnterAsync())
                await Task.Run(() => _services.Installer.Stage(question.Package));
            return null;
        }
        catch (PluginPackageException ex)
        {
            return ex.Message;
        }
        catch (InvalidDataException ex)
        {
            // 壓縮的資料壞了，檢查時只讀目錄看不出來
            _log.Write(LogSource, ex);
            return PluginPackage.NotAPlugin;
        }
        catch (PluginInstallException ex)
        {
            // Stage 已經記到 log 了
            return ex.Message;
        }
    }

    /// <returns>排定移除了是 true，沒有變或取消安裝是 false。另外回傳要顯示的訊息，沒有的話是 null。</returns>
    private async Task<(bool IsMarked, string? Problem)> RemoveFolderAsync(string folder, string? pluginId)
    {
        try
        {
            // 取消安裝時要刪掉排隊的資料夾，插件檔解開最大 100 MB，不能卡住畫面
            var result = await Task.Run(() => _services.Remover.RemoveAsync(folder, pluginId));
            return result switch
            {
                RemoveResult.SecretsLeft => (true, "插件已經排定移除，但有些密碼刪不掉，詳細內容在 log"),
                RemoveResult.InstallCancelled => (false, null),
                _ => (true, null),
            };
        }
        catch (PluginInstallException ex)
        {
            // PluginInstaller 已經記到 log 了
            return (false, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // PluginRemover 已經記到 log 了。這時候插件已經排定移除，密碼和通知也刪了，只是設定檔裡還留著它的連線
            return (true, "插件已經排定移除，但設定存不進去，詳細內容在 log");
        }
    }

    private void ShowRemoveProblem(string? problem)
    {
        if (Detail is { } detail) detail.ShowProblem(problem);
        else if (_selected is { } item) item.RemoveProblem = problem;
    }

    // PendingRemoval 沒有資料夾名稱，用識別碼對。手動放的資料夾沒載入過就沒有識別碼，這時候兩邊的名稱都是整理過的資料夾名稱
    private static bool IsSame(PendingRemoval removal, BrokenPlugin broken) =>
        broken.Id is not null ? removal.Id == broken.Id : removal.Id is null && removal.Name == broken.Name;

    private string? DescribePending()
    {
        var installer = _services.Installer;
        var installs = installer.Pending;
        var removals = installer.Removals;
        string?[] parts =
        [
            installs.Count == 0 ? null : $"重新啟動後才會裝好：{string.Join('、', installs.Select(p => $"{p.Name} {p.Version}"))}",
            removals.Count == 0 ? null : $"重新啟動後才會移除：{string.Join('、', removals.Select(r => r.Name))}",
        ];
        return parts.Any(p => p is not null) ? string.Join('。', parts.OfType<string>()) : null;
    }

    private void ShowSelection()
    {
        foreach (var item in Items.Concat(Available)) item.ShowSelection();
    }

    private void Refresh()
    {
        if (_isDisposed) return;

        var plugins = _plugins.Plugins;
        var broken = _plugins.Broken;
        _removals = _services.Installer.Removals;
        IReadOnlyList<PendingInstall> installs = [.. _services.Installer.Pending.Where(p => p.IsNew)];

        // 載入好的和沒有載入的已經在左欄了，這裡只剩上次啟動資料夾刪不掉、這次沒有載入的
        IReadOnlyList<PendingRemoval> leftovers =
            [.. _removals.Where(r => !plugins.Any(e => e.Info.Id == r.Id) && !broken.Any(b => b.Folder is not null && IsSame(r, b)))];
        var selected = _selected;
        var changed = false;
        if (!ReferenceEquals(plugins, _knownPlugins) || !ReferenceEquals(broken, _knownBroken)
            || !installs.SequenceEqual(_knownInstalls) || !leftovers.SequenceEqual(_knownLeftovers))
        {
            // 插件只在啟動時載入一次，只有改了顯示名稱、順序跟著變，或排進、取消安裝時才換清單。換了的話整份重建，選到的插件還在就留著
            _knownPlugins = plugins;
            _knownBroken = broken;
            _knownInstalls = installs;
            _knownLeftovers = leftovers;
            Items.Clear();
            foreach (var entry in plugins) Items.Add(new PluginItemViewModel(this, entry));
            foreach (var problem in broken) Items.Add(new PluginItemViewModel(this, problem));
            foreach (var install in installs) Items.Add(new PluginItemViewModel(this, install));
            foreach (var removal in leftovers) Items.Add(new PluginItemViewModel(this, removal));
            OnPropertyChanged(nameof(HasInstalled));
            OnPropertyChanged(nameof(HasPlugins));
            changed = true;
        }

        _offers = _updates.Offers();
        changed |= RefreshAvailable();
        if (changed) KeepSelection(selected);

        foreach (var item in Items)
        {
            item.Refresh();
            item.ShowUpdate(UpdateOf(_offers, item.PluginId));
        }

        Detail?.Refresh();
        Detail?.ShowUpdate(UpdateOf(_offers, Detail.PluginId));
        if (Shown is AvailablePluginViewModel available && _offers.FirstOrDefault(o => o.Latest.Id == available.Id) is { } offer) available.Show(offer);

        IsChecking = _updates.IsChecking;
        CheckText = IsChecking ? "檢查中…"
            : _updates.CheckProblem is { } reason ? $"檢查更新失敗：{reason}"
            : _updates.FoundNothing ? "都是最新版"
            : null;
    }

    /// <returns>整份重建了是 true。</returns>
    private bool RefreshAvailable()
    {
        var installed = Items.Select(i => i.PluginId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        List<PluginOffer> offers =
        [
            .. _offers.Where(o => o.Kind == JobKind.Install && !installed.Contains(o.Latest.Id))
                .OrderBy(o => o.Latest.Name, StringComparer.CurrentCulture).ThenBy(o => o.Latest.Id, StringComparer.Ordinal),
        ];
        if (offers.Select(o => o.Latest.Id).SequenceEqual(Available.Select(i => i.PluginId)))
        {
            for (var i = 0; i < offers.Count; i++) Available[i].ShowOffer(offers[i]);
            return false;
        }

        Available.Clear();
        foreach (var offer in offers) Available.Add(new PluginItemViewModel(this, offer));
        OnPropertyChanged(nameof(HasAvailable));
        OnPropertyChanged(nameof(HasPlugins));
        return true;
    }

    // 選到的插件還在就留著。從「可以安裝」排好的插件，改選「已安裝」新多的那一列，和從檔案安裝一樣
    private void KeepSelection(PluginItemViewModel? selected)
    {
        var keep = Items.Concat(Available).FirstOrDefault(i => i.IsSameAs(selected));
        if (keep is not null)
        {
            _selected = keep;
            ShowSelection();
            return;
        }

        var installed = selected?.Offer is { } offer ? Items.FirstOrDefault(i => i.Install?.Id == offer.Latest.Id) : null;
        Show(installed ?? Items.FirstOrDefault() ?? Available.FirstOrDefault());
    }

    private static PluginOffer? UpdateOf(IReadOnlyList<PluginOffer> offers, string? id) =>
        id is null ? null : offers.FirstOrDefault(o => o.Kind == JobKind.Update && o.Latest.Id == id);

    // 可能在任何執行緒上觸發。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    private void OnPluginsChanged() => Dispatcher.UIThread.Post(Refresh);

    // 排隊在背景執行緒上做完，事件也在那裡觸發
    private void OnInstallsChanged() => Dispatcher.UIThread.Post(ShowInstalls);

    // 檢查和下載在背景執行緒上做，事件也在那裡觸發
    private void OnUpdatesChanged() => Dispatcher.UIThread.Post(Refresh);

    // 匯入設定時在背景執行緒上觸發
    private void OnSettingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_isDisposed) OnPropertyChanged(nameof(CanInstallFromFile));
    });

    // 從檔案安裝和移除做完時也直接呼叫一次，不等事件排進畫面執行緒：回到畫面時清單已經換好，焦點才找得到還在的按鈕。
    // 排進安裝或移除時會把 plugins.json 重建好，「移除…」可能從不能用變成能用，所以每一列都要重算
    private void ShowInstalls()
    {
        if (_isDisposed) return;
        PendingInstalls = DescribePending();
        Refresh();
    }
}
