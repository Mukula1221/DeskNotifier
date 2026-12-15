using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.UI;
using DeskKit.Updates;
using DeskNotifier.App.Updates;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 「設定」畫面最下面的「版本」區塊，和主視窗上方說主程式有新版的橫條。主程式更新的狀態變了就跟著變。只能在畫面執行緒上使用。
/// </summary>
public sealed partial class HostUpdateViewModel : ObservableObject, IDisposable
{
    private static readonly string[] Shown =
    [
        nameof(StatusText), nameof(ButtonText), nameof(CanPress), nameof(ButtonTip), nameof(ShowsProgress), nameof(Progress),
        nameof(Notes), nameof(HasNotes), nameof(ShowsAutoDownload), nameof(BannerText), nameof(BannerButtonText),
    ];

    private readonly AppServices _services;
    private HostUpdateLook _look;
    private (string Text, string? Button, HostAction Action)? _banner;
    private IReadOnlyList<string> _notes = [];
    private int _isQueued;
    private bool _isDisposed;

    internal HostUpdateViewModel(AppServices services, SettingOption autoDownload)
    {
        _services = services;
        AutoDownload = autoDownload;
        CurrentText = $"目前版本 {PluginManager.HostVersion.ToString(3)}";
        _look = Look();
        _banner = Banner();
        _notes = NotesOf(_look);

        if (services.HostUpdates is { } updates) updates.Changed += OnChanged;
        services.Settings.Changed += OnChanged;
    }

    /// <summary>第一行，例如「目前版本 0.5.0」。</summary>
    public string CurrentText { get; }

    /// <summary>第二行，例如「下載 0.5.1… 18 / 47 MB」。沒有的話是 null。</summary>
    public string? StatusText => _look.Line;

    /// <summary>右邊的按鈕，例如「檢查更新」。沒有按鈕是 null。</summary>
    public string? ButtonText => _look.Button;

    /// <summary>按鈕能按。</summary>
    public bool CanPress => _look.CanPress;

    /// <summary>按鈕不能按的原因，例如「正在檢查」。能按時是 null。</summary>
    public string? ButtonTip => _look.ButtonTip;

    /// <summary>顯示進度條。</summary>
    public bool ShowsProgress => _look.ShowsProgress;

    /// <summary>下載的進度，0 到 100。</summary>
    public double Progress => _look.Progress;

    /// <summary>新版的說明，一行一件事，前面加「·」。</summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>有新版的說明。</summary>
    public bool HasNotes => _notes.Count > 0;

    /// <summary>顯示「自動下載新版」。不是安裝版時不顯示。</summary>
    public bool ShowsAutoDownload => _look.ShowsAutoDownload;

    /// <summary>「自動下載新版」。</summary>
    public SettingOption AutoDownload { get; }

    /// <summary>主視窗上方橫條的字，不顯示橫條時是 null。</summary>
    public string? BannerText => _banner?.Text;

    /// <summary>主視窗上方橫條的按鈕，沒有按鈕是 null。</summary>
    public string? BannerButtonText => _banner?.Button;

    /// <summary>要把「版本」區塊捲進畫面，例如在「插件」畫面按了「更新主程式」。</summary>
    public event Action? ShowRequested;

    /// <summary>不再跟著主程式更新的狀態和設定更新。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        if (_services.HostUpdates is { } updates) updates.Changed -= OnChanged;
        _services.Settings.Changed -= OnChanged;
    }

    /// <summary>觸發 <see cref="ShowRequested"/>。</summary>
    internal void RequestShow() => ShowRequested?.Invoke();

    /// <summary>
    /// 「版本」區塊的按鈕。「檢查更新」找到新版時，先問要不要下載並更新，答應了才下載。
    /// 其他按鈕不問：「下載並更新」「再試一次」是看到新版之後自己按的。
    /// </summary>
    /// <param name="confirm">打開確認視窗，按了「下載並更新」是 true。</param>
    internal async Task PressAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        if (!CanPress) return;
        if (_look.Action != HostAction.Check)
        {
            Run(_look.Action);
            return;
        }

        if (_services.HostUpdates is not { } updates) return;

        // 失敗不丟例外，原因會在第二行
        await updates.CheckAsync(byUser: true);
        var status = updates.Status;
        if (_isDisposed || status.Job != HostJobStage.None || HostUpdateLook.ForSection(status).Action != HostAction.Download) return;
        if (await confirm(HostUpdateLook.AskToDownload(status.Latest!, status.Notes))) updates.Download();
    }

    /// <summary>主視窗上方橫條的按鈕。</summary>
    [RelayCommand]
    private void PressBanner()
    {
        if (_banner is { } banner) Run(banner.Action);
    }

    private void Run(HostAction action)
    {
        switch (action)
        {
            case HostAction.Download:
                _services.HostUpdates?.Download();
                break;
            case HostAction.RestartAndUpdate:
                _services.RequestHostUpdate();
                break;
            case HostAction.OpenDownloadPage:
                _services.OpenHostDownloadPage();
                break;
        }
    }

    private HostUpdateLook Look() => HostUpdateLook.ForSection(_services.HostUpdates?.Status);

    private (string Text, string? Button, HostAction Action)? Banner() =>
        HostUpdateLook.ForBanner(_services.HostUpdates?.Status, _services.Settings.Current.AutoDownloadHostUpdates);

    private static IReadOnlyList<string> NotesOf(HostUpdateLook look) => [.. look.Notes.Select(note => $"· {note}")];

    // 可能在背景執行緒觸發，下載中最多 100 毫秒一次。一連串的變化只排一次
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _isQueued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _isQueued, 0);
            if (!_isDisposed) Refresh();
        });
    }

    private void Refresh()
    {
        _look = Look();
        _banner = Banner();
        if (!_notes.SequenceEqual(NotesOf(_look))) _notes = NotesOf(_look);
        foreach (var name in Shown) OnPropertyChanged(name);
    }
}
