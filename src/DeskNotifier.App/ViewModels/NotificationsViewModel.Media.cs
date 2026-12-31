using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

// 閱讀畫面的圖片、影片和附件
public sealed partial class NotificationsViewModel : IMediaSource
{
    private readonly Dictionary<(string ConnectionId, string Reference), FileDownload> _downloads = [];

    /// <summary>請使用者選檔案要存在哪裡。視窗建好之後才有。</summary>
    internal ISavePicker? SavePicker { get; set; }

    MediaLoader IMediaSource.Images => _images;

    Task<string?> IMediaSource.LoadFileAsync(string connectionId, string reference, Stream destination, CancellationToken ct) =>
        _plugins.LoadFileAsync(connectionId, reference, destination, ct);

    FileDownload IMediaSource.DownloadOf(string connectionId, string reference, long? size, ContentChecksum? given)
    {
        if (_downloads.TryGetValue((connectionId, reference), out var known)) return known;
        return _downloads[(connectionId, reference)] = new FileDownload(size, given, (to, ct) => _plugins.LoadFileAsync(connectionId, reference, to, ct));
    }

    Task<string?> IMediaSource.PickSavePathAsync(string suggestedName) => SavePicker?.PickAsync(suggestedName) ?? Task.FromResult<string?>(null);

    private static MediaLoader NewImageLoader(PluginManager plugins) =>
        new(async (connectionId, reference, ct) => (await plugins.LoadImageAsync(connectionId, reference, ct)).Image);

    // 程式要結束了，還在下載的停下來，才不會留下殘缺的檔案
    private void CancelDownloads()
    {
        foreach (var download in _downloads.Values) download.Cancel();
    }
}
