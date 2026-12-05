using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.Core.Storage;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>「插件」畫面左欄的一個插件，例如「示範插件／正常」。沒有載入的插件也在清單裡，狀態是「沒有載入」。</summary>
public sealed class PluginItemViewModel : ObservableObject
{
    private readonly PluginsViewModel _page;
    private string _status;

    internal PluginItemViewModel(PluginsViewModel page, PluginEntry entry)
    {
        _page = page;
        Entry = entry;
        Name = entry.Info.Name;
        Icon = PluginLook.Of(entry.Info.Icon, entry.Info.AccentColor).Icon;
        _status = entry.State.Label;
    }

    internal PluginItemViewModel(PluginsViewModel page, BrokenPlugin broken)
    {
        _page = page;
        Broken = broken;
        Name = broken.FolderName;
        Problem = broken.Problem;
        Icon = PluginLook.Of(null, null).Icon;
        _status = "沒有載入";
    }

    /// <summary>插件的名稱，沒有載入的是資料夾名稱。整理過。</summary>
    public string Name { get; }

    /// <summary>插件的圖示，讀不懂或沒有載入的用鈴鐺。</summary>
    public Geometry Icon { get; }

    /// <summary>狀態，和常駐圖示用同樣的字，例如「正常」「需要重新登入」。</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>沒有載入的原因，整理過。載入好的插件是 null。</summary>
    public string? Problem { get; }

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

    internal void Refresh()
    {
        if (Entry is not null) Status = Entry.State.Label;
    }

    internal void ShowSelection() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>
/// 「插件」畫面：左欄是插件清單，右欄是選到的插件的設定。插件的狀態變了就跟著變。只能在畫面執行緒上使用。
/// </summary>
/// <remarks>
/// 匯入設定會換掉連線的設定，不能和這一頁的存檔同時做。匯入前先等 <see cref="IsBusy"/> 變成 false，
/// 再把 <see cref="IsBlocked"/> 設成 true，匯入完設回 false，表單會換成新的設定。
/// </remarks>
public sealed class PluginsViewModel : ObservableObject, IDisposable
{
    private readonly PluginManager _plugins;
    private readonly JsonStore<AppSettings> _settings;
    private readonly FileLog _log;

    private IReadOnlyList<PluginEntry> _knownPlugins = [];
    private IReadOnlyList<BrokenPlugin> _knownBroken = [];
    private PluginItemViewModel? _selected;
    private object? _shown;
    private PluginItemViewModel? _pending;
    private bool _isPageShown;
    private bool _isWindowShown;
    private bool _isBlocked;
    private AppSettings? _blockedSettings;
    private int _working;
    private bool _isDisposed;

    /// <param name="plugins">插件和它們的狀態。</param>
    /// <param name="settings">連線有沒有啟用從這裡讀。</param>
    /// <param name="log">啟用、停用失敗時記在這裡。</param>
    public PluginsViewModel(PluginManager plugins, JsonStore<AppSettings> settings, FileLog log)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(log);

        _plugins = plugins;
        _settings = settings;
        _log = log;
        plugins.Changed += OnPluginsChanged;
        Refresh();
    }

    /// <summary>左欄的插件，載入好的在前面。插件的狀態變了只更新文字，不會換掉項目，鍵盤的焦點才會留著。</summary>
    public ObservableCollection<PluginItemViewModel> Items { get; } = [];

    /// <summary>有任何插件，包含沒有載入的。</summary>
    public bool HasPlugins => Items.Count > 0;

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

    /// <summary>使用者改了還沒存就要換到別的插件，正在問要不要放棄修改。</summary>
    public bool AsksToDiscard => _pending is not null;

    /// <summary>
    /// 存檔、啟用或停用正在進行，結束時變回 false 並觸發 <c>PropertyChanged</c>。匯入設定要等這個變成 false 才能開始。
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

    /// <summary>主視窗現在在「插件」這一頁。離開時取消正在測試的連線。</summary>
    public bool IsPageShown
    {
        get => _isPageShown;
        set
        {
            if (SetProperty(ref _isPageShown, value) && !value) Detail?.CancelTest();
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
        Detail?.Dispose();
    }

    /// <summary>「放棄修改」：換到剛才要換的插件。</summary>
    public void DiscardChanges()
    {
        if (_pending is { } pending) Show(pending);
    }

    /// <summary>「繼續編輯」：留在原本的插件。</summary>
    public void KeepEditing() => SetPending(null);

    /// <summary>換到 <paramref name="item"/>。目前的插件有還沒存的修改時，先問要不要放棄。</summary>
    internal void Select(PluginItemViewModel item)
    {
        if (ReferenceEquals(item, _selected) || _isBlocked) return;

        // 左欄的選項已經自己勾起來了，PluginsView 會把它改回 IsSelected
        if (Detail?.Form.HasChanges == true)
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

    /// <summary>存檔、啟用或停用開始了，結束時要呼叫 <see cref="WorkEnded"/>。</summary>
    internal void WorkStarted()
    {
        if (_working++ == 0) OnPropertyChanged(nameof(IsBusy));
    }

    internal void WorkEnded()
    {
        if (--_working == 0) OnPropertyChanged(nameof(IsBusy));
    }

    private void Show(PluginItemViewModel? item)
    {
        Detail?.Dispose();
        _selected = item;
        SetPending(null);
        Shown = item?.Entry is { } entry ? new PluginDetailViewModel(entry, _plugins, _settings, _log, this) : item;
        ShowSelection();
    }

    private void SetPending(PluginItemViewModel? item)
    {
        if (ReferenceEquals(_pending, item)) return;
        _pending = item;
        OnPropertyChanged(nameof(AsksToDiscard));
    }

    private void ShowSelection()
    {
        foreach (var item in Items) item.ShowSelection();
    }

    private void Refresh()
    {
        if (_isDisposed) return;

        var plugins = _plugins.Plugins;
        var broken = _plugins.Broken;
        if (!ReferenceEquals(plugins, _knownPlugins) || !ReferenceEquals(broken, _knownBroken))
        {
            // 插件只在啟動時載入一次，清單幾乎不會換。換了的話整份重建，選到的插件還在就留著
            _knownPlugins = plugins;
            _knownBroken = broken;
            var selectedEntry = _selected?.Entry;
            var selectedBroken = _selected?.Broken;
            Items.Clear();
            foreach (var entry in plugins) Items.Add(new PluginItemViewModel(this, entry));
            foreach (var problem in broken) Items.Add(new PluginItemViewModel(this, problem));
            OnPropertyChanged(nameof(HasPlugins));

            var keep = Items.FirstOrDefault(i => (i.Entry is not null && i.Entry == selectedEntry) || (i.Broken is not null && i.Broken == selectedBroken));
            if (keep is null) Show(Items.FirstOrDefault());
            else
            {
                _selected = keep;
                ShowSelection();
            }
        }

        foreach (var item in Items) item.Refresh();
        Detail?.Refresh();
    }

    // 可能在任何執行緒上觸發。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    private void OnPluginsChanged() => Dispatcher.UIThread.Post(Refresh);
}
