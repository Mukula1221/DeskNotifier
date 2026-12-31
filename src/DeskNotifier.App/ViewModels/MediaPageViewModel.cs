using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskKit.Core.Text;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

/// <summary>可以放大看的一個檔案。</summary>
/// <param name="Reference">插件的代號。1.9.0 以前收到的附件沒有，只看得到檔名和大小。</param>
/// <param name="Name">檔名，不知道是空字串。</param>
/// <param name="Kind">圖片或影片。都不是就是 null，只顯示檔案的資訊。</param>
/// <param name="Size">多大，不知道是 null。</param>
/// <param name="Checksum">服務給的雜湊碼。</param>
internal sealed record MediaItem(string? Reference, string Name, ContentMediaKind? Kind, long? Size, ContentChecksum? Checksum = null);

/// <summary>放大的畫面裡的一頁：一張圖片、一部影片，或不能直接看的檔案的資訊。只能在畫面執行緒上使用。</summary>
public sealed class MediaPageViewModel : ObservableObject, IDisposable
{
    private const string Reading = "讀取中…";

    private readonly MediaItem _item;
    private readonly string _connectionId;
    private readonly IMediaSource _source;
    private readonly FileDownload? _download;
    private CancellationTokenSource? _stop;
    private RichImage? _image;
    private ReadOnlyMemory<byte>? _video;
    private string? _progress;
    private string? _problem;
    private string _extension = "";

    internal MediaPageViewModel(MediaItem item, string connectionId, IMediaSource source)
    {
        (_item, _connectionId, _source) = (item, connectionId, source);
        if (item.Reference is { } reference) _download = source.DownloadOf(connectionId, reference, item.Size, item.Checksum);
        if (_download is not null) _download.PropertyChanged += OnDownloadChanged;
        Checksums = ChecksumRow.Of(item.Checksum);
    }

    /// <summary>檔名。不知道的話是「圖片」「影片」「檔案」。</summary>
    public string Name => _item.Name.Length > 0 ? _item.Name : _item.Kind switch { ContentMediaKind.Video => "影片", ContentMediaKind.Image => "圖片", _ => "檔案" };

    /// <summary>例如「32 KB」。不知道是 null。</summary>
    public string? Size => SizeText.Describe(_item.Size);

    /// <summary>不能直接看的檔案，只顯示檔名、大小和雜湊碼。</summary>
    public bool IsFile => _item.Kind is null;

    /// <summary>寫在檔案圖示上的種類，例如「XLSX」。沒有副檔名是空字串。</summary>
    public string FileType => FileKinds.ExtensionOf(_item.Name).TrimStart('.').ToUpperInvariant();

    /// <summary>下載好的圖片。還沒好、不能顯示，或不是圖片的話是 null。</summary>
    public RichImage? Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    /// <summary>下載好的影片，整個檔案。播放元件還要準備一下，好了呼叫 <see cref="VideoIsReady"/>。</summary>
    public ReadOnlyMemory<byte>? Video
    {
        get => _video;
        private set
        {
            _video = value;
            OnPropertyChanged();
        }
    }

    /// <summary>還在讀取，要顯示轉圈的圖示。</summary>
    public bool IsLoading => _progress is not null;

    /// <summary>「讀取中…」「讀取中 42%」。沒有在讀取是 null。</summary>
    public string? Progress
    {
        get => _progress;
        private set
        {
            if (SetProperty(ref _progress, value)) OnPropertyChanged(nameof(IsLoading));
        }
    }

    /// <summary>為什麼看不到。沒問題是 null。</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>服務給的雜湊碼，沒有是空的。</summary>
    public IReadOnlyList<ChecksumRow> Checksums { get; }

    /// <summary>可以存檔。</summary>
    public bool CanDownload => _download is not null;

    /// <summary>正在存檔，同一個按鈕變成取消。</summary>
    public bool IsDownloading => _download?.IsRunning == true;

    public string DownloadTip => IsDownloading ? "取消下載" : "下載";

    /// <summary>存檔的進度，或失敗的原因。沒有是 null。</summary>
    public string? DownloadStatus => _download?.Status;

    /// <summary><see cref="DownloadStatus"/> 是失敗的原因，或要使用者注意的事。</summary>
    public bool DownloadIsProblem => _download?.IsProblem == true;

    internal bool IsImage => _item.Kind == ContentMediaKind.Image;

    public void Dispose()
    {
        Unload();
        if (_download is not null) _download.PropertyChanged -= OnDownloadChanged;
    }

    /// <summary>開始讀取。已經讀好、正在讀，或不用讀的話什麼都不做。上次讀不到的會再試一次。</summary>
    internal async Task LoadAsync()
    {
        if (_stop is not null || Image is not null || Video is not null || _item.Kind is null || _item.Reference is not { } reference) return;

        using var stop = _stop = new CancellationTokenSource();
        (Problem, Progress) = (null, Reading);
        try
        {
            if (IsImage) await LoadImageAsync(reference, stop.Token);
            else await LoadVideoAsync(reference, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // 換到別頁，或關掉了
        }
        catch (Exception ex)
        {
            Trace.TraceError($"放大的圖片或影片讀不到：{ex}");
            Fail(CannotShow);
        }
        finally
        {
            if (_stop == stop) _stop = null;
        }
    }

    /// <summary>離開這一頁，影片還沒讀完就停下來。讀好的留著，回來時馬上看得到。</summary>
    internal void Pause()
    {
        // 轉圈的圖示不拿掉，滑出去的時候才不會突然變空的
        if (IsImage || Video is not null) return;
        _stop?.Cancel();
        _stop = null;
    }

    /// <summary>放掉讀好的內容，解開的圖片一張可能有 30 MB。</summary>
    internal void Unload()
    {
        _stop?.Cancel();
        _stop = null;
        (Image, Video, Progress) = (null, null, null);
    }

    /// <summary>播放元件開始準備。切走再切回來的影片不用再下載，但是元件要重新準備。</summary>
    internal void VideoIsPreparing() => Progress = Reading;

    /// <summary>播放元件準備好了。</summary>
    internal void VideoIsReady() => Progress = null;

    /// <summary>播放元件說這部影片播不了。</summary>
    internal void CannotPlay()
    {
        Video = null;
        Fail("這部影片在這裡播不了，請下載之後再看");
    }

    /// <summary>請使用者選存在哪裡，選了就開始。正在下載的話取消。</summary>
    internal async Task DownloadAsync()
    {
        if (_download is not { } download) return;
        if (download.IsRunning)
        {
            download.Cancel();
            return;
        }

        // 影片多半是 mp4，不知道檔名時只能猜
        var extension = _extension.Length > 0 ? _extension : _item.Kind == ContentMediaKind.Video ? "mp4" : "";
        if (await _source.PickSavePathAsync(FileKinds.Suggest(_item.Name, Name, extension)) is { } path) await download.SaveAsync(path);
    }

    private string CannotShow => $"這{(IsImage ? "張圖片" : "部影片")}沒有辦法顯示，可能已經刪掉了，或連不到伺服器";

    private void Fail(string problem) => (Progress, Problem) = (null, problem);

    private async Task LoadImageAsync(string reference, CancellationToken ct)
    {
        var loaded = _source.Images.Find(_connectionId, reference) ?? await _source.Images.LoadAsync(_connectionId, reference, ct);
        ct.ThrowIfCancellationRequested();
        var pixels = loaded is null ? null : await Task.Run(loaded.Pixels.Unpack, ct);
        ct.ThrowIfCancellationRequested();
        if (pixels is null)
        {
            Fail(CannotShow);
            return;
        }

        _extension = loaded!.Extension;
        (Progress, Image) = (null, new RichImage(Name, loaded.Pixels.Width, loaded.Pixels.Height, pixels));
    }

    private async Task LoadVideoAsync(string reference, CancellationToken ct)
    {
        // 進度是從背景送過來的，下載完之後才輪到的不能蓋掉後面的字
        var isLoading = true;
        using var file = new VideoMemory(received => Dispatcher.UIThread.Post(() =>
        {
            if (isLoading && !ct.IsCancellationRequested)
                Progress = _item.Size is > 0 and var size ? $"讀取中 {Math.Min(99, received * 100 / size)}%" : $"讀取中 {SizeText.Describe(received)}";
        }));
        if (_item.Size is > 0 and <= MediaLimits.MaxVideoBytes) file.Capacity = (int)_item.Size;
        string? problem;
        try
        {
            problem = await _source.LoadFileAsync(_connectionId, reference, file, ct);
        }
        catch (IOException) when (file.IsFull)
        {
            problem = "影片太大，請下載之後再看";
        }
        finally
        {
            isLoading = false;
        }

        ct.ThrowIfCancellationRequested();
        if (problem is not null)
        {
            Fail(problem);
            return;
        }

        Video = file.GetBuffer().AsMemory(0, (int)file.Length);
    }

    private void OnDownloadChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(DownloadTip));
        OnPropertyChanged(nameof(DownloadStatus));
        OnPropertyChanged(nameof(DownloadIsProblem));
    }

    /// <summary>播放用的影片只放在記憶體，超過上限就不收了。</summary>
    private sealed class VideoMemory(Action<long> report) : MemoryStream
    {
        private long _reportedAt;

        public bool IsFull { get; private set; }

        // 其他的寫法 MemoryStream 都會轉到這一個
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > MediaLimits.MaxVideoBytes)
            {
                IsFull = true;
                throw new IOException("影片太大。");
            }

            base.Write(buffer, offset, count);
            if (Environment.TickCount64 - _reportedAt < 100) return;
            _reportedAt = Environment.TickCount64;
            report(Length);
        }
    }
}
