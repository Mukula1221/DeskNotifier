using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.Core.Look;
using DeskKit.Core.Storage;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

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
    private readonly QueuedUpdate _refresh;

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
    private bool _isAddingConnection;
    private string? _installProblem;
    private string? _pendingInstalls;
    private IReadOnlyList<PluginOffer> _offers = [];
    private PaletteColors _palette;
    private PluginTints _tints;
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
        _palette = DeskKit.UI.Look.Palette.Get(dark: false, DeskKit.Core.Look.AccentColor.Teal);
        _tints = new PluginTints(_palette);
        _refresh = new QueuedUpdate(Refresh);
        _plugins.Changed += _refresh.Request;
        services.Installer.Changed += OnInstallsChanged;
        _updates.Changed += _refresh.Request;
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

    /// <summary>視窗現在的顏色。插件的圖示照這個調到看得清楚。</summary>
    public PaletteColors Palette
    {
        get => _palette;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _palette, value)) return;
            _tints = new PluginTints(value);
            foreach (var item in Items.Concat(Available)) item.ShowTint();
            Detail?.ShowTint();
            (Shown as AvailablePluginViewModel)?.ShowTint();
        }
    }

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

        _plugins.Changed -= _refresh.Request;
        _services.Installer.Changed -= OnInstallsChanged;
        _updates.Changed -= _refresh.Request;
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

    internal PluginTint TintOf(PluginLook look) => _tints.Of(look);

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

    // 排隊在背景執行緒上做完，事件也在那裡觸發
    private void OnInstallsChanged() => Dispatcher.UIThread.Post(ShowInstalls);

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
