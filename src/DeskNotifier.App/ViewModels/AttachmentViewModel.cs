using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

/// <summary>附件下面的一行雜湊碼。</summary>
/// <param name="Algorithm">例如 <c>MD5</c>。</param>
/// <param name="Value">整串，複製的是這個。</param>
public sealed record ChecksumRow(string Algorithm, string Value)
{
    /// <summary>頭尾幾個字，例如「MD5 9e107d9d…19d6」。</summary>
    public string Short => Value.Length <= 16 ? $"{Algorithm} {Value}" : $"{Algorithm} {Value[..8]}…{Value[^4..]}";

    /// <summary>滑鼠移上去看到的整串。</summary>
    public string Full => $"{Algorithm} {Value}";

    /// <param name="given">服務給的，沒有是 null。</param>
    internal static IReadOnlyList<ChecksumRow> Of(ContentChecksum? given) => given is null ? [] : [new ChecksumRow(given.Algorithm, given.Value)];
}

/// <summary>閱讀畫面上的一個附件：檔名、大小、下載和雜湊碼。只能在畫面執行緒上使用。</summary>
public sealed class AttachmentViewModel : ObservableObject
{
    private readonly FileDownload? _download;

    /// <param name="attachment">附件，整理過。</param>
    /// <param name="download">沒有代號，不能下載的是 null。</param>
    /// <param name="save">按了下載：請使用者選存在哪裡，選了就開始。</param>
    /// <param name="open">按了檔名，放大看。</param>
    internal AttachmentViewModel(ContentAttachment attachment, FileDownload? download, Func<Task> save, Action open)
    {
        Name = attachment.Name;
        Size = SizeText.Describe(attachment.Size);
        Kind = FileKinds.Of(attachment.Name);
        Checksums = ChecksumRow.Of(attachment.Checksum);
        _download = download;
        OpenCommand = new RelayCommand(open);
        DownloadCommand = new AsyncRelayCommand(async () =>
        {
            if (IsDownloading) _download?.Cancel();
            else await save();
        }, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        if (download is not null) download.PropertyChanged += OnDownloadChanged;
    }

    /// <summary>檔名，整理過。</summary>
    public string Name { get; }

    /// <summary>大小的文字，例如「32 KB」。不知道是 null。</summary>
    public string? Size { get; }

    public bool IsImage => Kind == ContentMediaKind.Image;

    public bool IsVideo => Kind == ContentMediaKind.Video;

    public bool IsOther => Kind is null;

    /// <summary>可以下載。1.9.0 以前收到的、插件不支援的不行。</summary>
    public bool CanDownload => _download is not null;

    /// <summary>正在下載，同一個按鈕變成取消。</summary>
    public bool IsDownloading => _download?.IsRunning == true;

    /// <summary>「下載」或「取消下載」，加上檔名給報讀程式念。</summary>
    public string DownloadTip => IsDownloading ? "取消下載" : "下載";

    /// <summary>「下載中 42%」「已下載」「下載失敗：…」。沒有是 null。</summary>
    public string? Status => _download?.Status;

    /// <summary><see cref="Status"/> 是失敗的原因，或要使用者注意的事。</summary>
    public bool StatusIsProblem => _download?.IsProblem == true;

    /// <summary>服務給的雜湊碼，沒有是空的。</summary>
    public IReadOnlyList<ChecksumRow> Checksums { get; }

    /// <summary>按檔名放大看。不能直接看的顯示檔案的資訊。</summary>
    public IRelayCommand OpenCommand { get; }

    public IAsyncRelayCommand DownloadCommand { get; }

    private ContentMediaKind? Kind { get; }

    /// <summary>離開那一則了，不再跟著下載的進度。下載會繼續。</summary>
    internal void Detach()
    {
        if (_download is not null) _download.PropertyChanged -= OnDownloadChanged;
    }

    private void OnDownloadChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FileDownload.IsRunning):
                OnPropertyChanged(nameof(IsDownloading));
                OnPropertyChanged(nameof(DownloadTip));
                break;
            case nameof(FileDownload.Status):
                OnPropertyChanged(nameof(Status));
                break;
            case nameof(FileDownload.IsProblem):
                OnPropertyChanged(nameof(StatusIsProblem));
                break;
        }
    }
}
