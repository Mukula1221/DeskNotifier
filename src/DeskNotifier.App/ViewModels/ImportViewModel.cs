using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Transfer;
using DeskNotifier.Core.Updates;

namespace DeskNotifier.App.ViewModels;

/// <summary>使用者在匯入的預覽決定了什麼。</summary>
public enum ImportAnswer
{
    /// <summary>取消，或關掉視窗。</summary>
    Cancel,

    /// <summary>馬上匯入。</summary>
    Import,

    /// <summary>缺的插件裝好了，重新啟動之後再匯入。</summary>
    RestartThenImport,
}

/// <summary>
/// 匯入預覽的一列，例如「示範插件／會蓋掉現在的設定／網址會改變」。有安裝的插件一組連線一列，
/// 沒有安裝的插件一個一列，因為要不要裝是整個插件一起決定的。
/// </summary>
public sealed class ImportRow : ObservableObject
{
    private readonly string _nameInFile;
    private readonly int _connections;
    private MissingPlugin? _missing;
    private bool _isWanted = true;
    private bool _wasStarted;
    private bool _isBusy;

    internal ImportRow(ImportedPlugin plugin)
    {
        _nameInFile = plugin.Name;
        Addresses = plugin.Addresses;
        ChangesAddress = plugin.ChangesAddress;
        Status = !plugin.IsInstalled ? "沒有安裝，會略過"
            : (plugin.ReplacesSettings ? "會蓋掉現在的設定" : "會用檔案裡的設定") + (plugin.NeedsSignIn ? "，要重新輸入密碼" : "");
    }

    internal ImportRow(IReadOnlyList<ImportedPlugin> connections, MissingPlugin missing)
    {
        _connections = connections.Count;
        _nameInFile = connections[0].Name;
        Addresses = [.. connections.SelectMany(c => c.Addresses).Distinct()];
        Status = "";
        Show(missing, isBusy: false);
    }

    /// <summary>插件的名稱，整理過。要安裝的用官方清單上的，因為檔案可能被改過，寫的名稱和裝起來的不一樣。</summary>
    public string Name => _missing?.Name ?? _nameInFile;

    /// <summary>會連到的網址，照預覽給的樣子顯示，看起來像別的字母的主機才分得出來。</summary>
    public IReadOnlyList<string> Addresses { get; }

    /// <summary>網址和現在的不一樣，要特別標出來。</summary>
    public bool ChangesAddress { get; }

    /// <summary>匯入後會怎麼樣，或現在裝到哪裡，例如「會蓋掉現在的設定，要重新輸入密碼」「下載中… 40%」。</summary>
    public string Status { get; private set; }

    /// <summary><see cref="Status"/> 是沒有裝成功的原因。</summary>
    public bool StatusIsProblem => _missing?.State == MissingState.Failed && _isWanted;

    /// <summary>可以選要不要安裝。</summary>
    public bool HasSwitch => _missing?.State switch
    {
        MissingState.CanInstall or MissingState.Waiting or MissingState.Downloading or MissingState.Installing or MissingState.Failed => true,

        // 打開視窗之前就下載好的，關掉開關也一樣會裝
        MissingState.Ready => _wasStarted,
        _ => false,
    };

    /// <summary>現在可以按開關。下載時不行。</summary>
    public bool CanSwitch => !_isBusy;

    /// <summary>開關的名稱，給報讀軟體念。</summary>
    public string SwitchName => $"安裝 {Name}";

    /// <summary>開關打開，匯入前要先裝。</summary>
    public bool IsWanted
    {
        get => _isWanted;
        set
        {
            if (_isWanted == value || _isBusy) return;
            _isWanted = value;
            Refresh();
            Switched?.Invoke();
        }
    }

    internal event Action? Switched;

    internal string? MissingId => _missing?.Id;

    internal MissingState? State => _missing?.State;

    /// <summary>匯入前要裝好這個插件。</summary>
    internal bool NeedsInstall => State == MissingState.Ready ? !_wasStarted || _isWanted : HasSwitch && _isWanted;

    internal void MarkStarted() => _wasStarted = true;

    internal void Show(MissingPlugin missing, bool isBusy)
    {
        _missing = missing;
        _isBusy = isBusy;
        Refresh();
    }

    private void Refresh()
    {
        Status = HasSwitch && !_isWanted ? "不安裝，會略過" : _missing!.State switch
        {
            MissingState.Reading => "讀取中…",
            MissingState.Unreadable => "讀不到官方插件清單，會略過",
            MissingState.NotOfficial => "不是官方插件，會略過",
            MissingState.NeedsNewerHost => "要先更新 Desk Notifier，會略過",
            MissingState.Unusable => "插件不能用，會略過",
            MissingState.CanInstall when _connections > 1 => $"還沒安裝，有 {_connections} 組連線",
            MissingState.CanInstall => "還沒安裝",
            MissingState.Waiting => "等待中…",
            MissingState.Downloading => $"下載中… {_missing.Percent ?? 0}%",
            MissingState.Installing => "安裝中…",
            MissingState.Ready => "已下載",
            _ => $"安裝沒有完成：{_missing.Problem}",
        };

        // 空字串代表全部的屬性都可能變了
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// 匯入設定的預覽：匯入前列出每組連線會怎麼樣，使用者確認後才套用。缺的官方插件可以挑要裝哪些，在這裡下載好。
/// 只能在畫面執行緒上使用。
/// </summary>
public sealed partial class ImportViewModel : ObservableObject, IDisposable
{
    private readonly MissingPlugins? _missing;
    private readonly QueuedUpdate _update;
    private bool _isInstalling;
    private bool _isDisposed;

    /// <param name="preview">檢查過的匯入檔。</param>
    /// <param name="missing">安裝缺的插件。null 的話不能安裝，沒有安裝的都略過。</param>
    public ImportViewModel(ImportPreview preview, MissingPlugins? missing)
    {
        ArgumentNullException.ThrowIfNull(preview);
        _missing = missing;
        _update = new QueuedUpdate(Update);

        var rows = new List<ImportRow>();
        foreach (var plugin in preview.Plugins)
        {
            if (plugin.IsInstalled || missing is null)
            {
                rows.Add(new ImportRow(plugin));
            }
            else if (rows.All(r => r.MissingId != plugin.PluginId))
            {
                var row = new ImportRow([.. preview.Plugins.Where(p => !p.IsInstalled && p.PluginId == plugin.PluginId)], missing.Find(plugin.PluginId));
                row.Switched += RefreshButtons;
                rows.Add(row);
            }
        }

        Rows = rows;
        if (missing is null || rows.All(r => r.MissingId is null)) return;
        missing.Changed += _update.Request;
        _ = missing.ReadAsync();
        Update();
    }

    /// <summary>檔案裡的每一組連線和缺的每個插件，照檔案裡的順序。</summary>
    public IReadOnlyList<ImportRow> Rows { get; }

    /// <summary>主要的按鈕：「匯入」「安裝並匯入」「安裝中…」或「再試一次」。</summary>
    public string ButtonText => _isInstalling ? "安裝中…" : Rows.Any(r => r.NeedsInstall && r.State == MissingState.Failed) ? "再試一次" : NeedsRestart ? "安裝並匯入" : "匯入";

    /// <summary>主要的按鈕可以按。還不知道缺的插件能不能裝的時候不行。</summary>
    public bool CanPress => !_isInstalling && Rows.All(r => r.State != MissingState.Reading);

    /// <summary>要先裝插件，裝好會重新啟動一次。</summary>
    public bool NeedsRestart => Rows.Any(r => r.NeedsInstall);

    /// <summary>讀不到官方插件清單，可以再讀一次。</summary>
    public bool CanReadAgain => Rows.Any(r => r.State == MissingState.Unreadable);

    /// <summary>決定好了，要關掉視窗。</summary>
    internal event Action<ImportAnswer>? Answered;

    /// <summary>決定要裝的插件。沒有在裡面的不能自己裝起來。</summary>
    internal IReadOnlyList<string> Wanted => [.. Rows.Where(r => r.NeedsInstall).Select(r => r.MissingId!)];

    /// <summary>不再更新畫面。</summary>
    public void Dispose()
    {
        _isDisposed = true;
        if (_missing is not null) _missing.Changed -= _update.Request;
    }

    [RelayCommand]
    private void Press()
    {
        if (!CanPress) return;
        if (!NeedsRestart)
        {
            Answered?.Invoke(ImportAnswer.Import);
            return;
        }

        List<ImportRow> rest = [.. Rows.Where(r => r.NeedsInstall && r.State != MissingState.Ready)];
        foreach (var row in rest) row.MarkStarted();
        _isInstalling = true;
        _missing!.Install([.. rest.Select(r => r.MissingId!)]);
        Update();
    }

    [RelayCommand]
    private async Task ReadAgainAsync()
    {
        if (_missing is not null) await _missing.ReadAsync();
    }

    private void Update()
    {
        // 排進畫面執行緒之後，視窗可能已經關了
        if (_isDisposed || _missing is null) return;
        foreach (var row in Rows.Where(r => r.MissingId is not null)) row.Show(_missing.Find(row.MissingId!), _isInstalling);

        if (_isInstalling && !Rows.Any(r => r.NeedsInstall && r.State is MissingState.Waiting or MissingState.Downloading or MissingState.Installing))
        {
            _isInstalling = false;
            if (NeedsRestart && Rows.All(r => !r.NeedsInstall || r.State == MissingState.Ready))
            {
                Answered?.Invoke(ImportAnswer.RestartThenImport);
                return;
            }

            foreach (var row in Rows.Where(r => r.MissingId is not null)) row.Show(_missing.Find(row.MissingId!), isBusy: false);
        }

        RefreshButtons();
    }

    // 空字串代表全部的屬性都可能變了
    private void RefreshButtons() => OnPropertyChanged(string.Empty);
}
