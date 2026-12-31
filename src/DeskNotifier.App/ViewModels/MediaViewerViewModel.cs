using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

/// <summary>放大的圖片、影片和檔案，可以左右切換、下載。只能在畫面執行緒上使用，關掉要 <see cref="Dispose"/>。</summary>
public sealed class MediaViewerViewModel : ObservableObject, IDisposable
{
    private readonly IReadOnlyList<MediaPageViewModel> _pages;
    private int _index;
    private bool _isDisposed;

    internal MediaViewerViewModel(IReadOnlyList<MediaItem> items, int index, string connectionId, IMediaSource source, Action close)
    {
        _pages = [.. items.Select(i => new MediaPageViewModel(i, connectionId, source))];
        _index = index;
        PreviousCommand = new RelayCommand(() => Go(-1), () => CanGoBack);
        NextCommand = new RelayCommand(() => Go(+1), () => CanGoForward);
        CloseCommand = new RelayCommand(close);
        DownloadCommand = new AsyncRelayCommand(() => Current.DownloadAsync(), AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadAround();
    }

    /// <summary>換成另一頁了。參數是 true 代表往後。</summary>
    public event Action<bool>? Switched;

    /// <summary>現在這一頁。</summary>
    public MediaPageViewModel Current => _pages[_index];

    /// <summary>「2 / 3」。只有一個是 null。</summary>
    public string? Position => _pages.Count > 1 ? $"{_index + 1} / {_pages.Count}" : null;

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index < _pages.Count - 1;

    public IRelayCommand PreviousCommand { get; }

    public IRelayCommand NextCommand { get; }

    public IRelayCommand CloseCommand { get; }

    public IAsyncRelayCommand DownloadCommand { get; }

    /// <summary>下一頁是圖片，但是還沒先讀好。測試用。</summary>
    internal bool NextImageIsMissing => CanGoForward && _pages[_index + 1] is { IsImage: true, Image: null };

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        foreach (var page in _pages) page.Dispose();
    }

    private void Go(int step)
    {
        var next = _index + step;
        if (next < 0 || next >= _pages.Count) return;

        Current.Pause();
        _index = next;
        LoadAround();
        foreach (var name in (string[])[nameof(Current), nameof(Position), nameof(CanGoBack), nameof(CanGoForward)]) OnPropertyChanged(name);
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        Switched?.Invoke(step > 0);
    }

    // 前後兩張圖片先讀好，切過去就看得到。影片要很多流量，切到才讀。更遠的放掉
    private async void LoadAround()
    {
        var index = _index;
        for (var i = 0; i < _pages.Count; i++)
        {
            if (Math.Abs(i - index) > 1) _pages[i].Unload();
        }

        await _pages[index].LoadAsync();
        foreach (var i in (int[])[index + 1, index - 1])
        {
            if (_isDisposed || _index != index) return;
            if (i >= 0 && i < _pages.Count && _pages[i].IsImage) await _pages[i].LoadAsync();
        }
    }
}

/// <summary>圖片、影片和附件從哪裡來、存到哪裡。</summary>
internal interface IMediaSource
{
    /// <summary>下載過的圖片留在這裡。</summary>
    MediaLoader Images { get; }

    /// <summary>下載一個檔案，寫到給的資料流。成功是 null，失敗是給使用者看的原因。</summary>
    Task<string?> LoadFileAsync(string connectionId, string reference, Stream destination, CancellationToken ct);

    /// <summary>同一個檔案每次都給同一個，離開再回來才看得到進度。</summary>
    /// <param name="given">附上的雜湊碼，下載完比對。沒有是 null。</param>
    FileDownload DownloadOf(string connectionId, string reference, long? size, ContentChecksum? given);

    /// <summary>請使用者選存在哪裡。取消是 null。</summary>
    Task<string?> PickSavePathAsync(string suggestedName);
}
