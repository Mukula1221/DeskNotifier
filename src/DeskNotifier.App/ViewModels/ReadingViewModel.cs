using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Text;
using DeskKit.UI;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.App.ViewModels;

/// <summary>
/// 閱讀畫面：一則通知的標題、完整內文和附件，上面一列是返回和這一則的按鈕。
/// 用連線和 Id 認那一則，不抓住清單上的 <see cref="NotificationItemViewModel"/>，清單重排時那個物件可能被換掉。只能在畫面執行緒上使用，
/// 關掉要 <see cref="Dispose"/>，還在下載的圖片才會停。
/// </summary>
public sealed class ReadingViewModel : NotificationStateViewModel, IDisposable
{
    private readonly NotificationCenter _center;
    private readonly NotificationsViewModel _list;
    private string _sourceName = "";
    private string _timeText = "";
    private string? _agoText;
    private IReadOnlyList<RichBlock>? _blocks;
    private IReadOnlyList<AttachmentViewModel> _attachments = [];
    private bool _attachmentsTruncated;
    private bool _isTruncated;
    private MediaViewerViewModel? _viewer;

    // 清單上緊鄰的那兩則，沒有是 null。清單重排時重新找
    private NotificationItemViewModel? _previous;
    private NotificationItemViewModel? _next;

    // 放大時照這個順序左右切換。內文的和附件的分開，附件清單的第一個放大後才會是第一頁
    private IReadOnlyList<MediaItem> _inText = [];
    private IReadOnlyList<MediaItem> _attached = [];
    private readonly CancellationTokenSource _closed = new();
    private bool _isRendering;
    private bool _needsRender;

    /// <param name="step">從上一則往下換過來的是 1，往上的是 -1，從清單或系統通知打開的是 0。</param>
    internal ReadingViewModel(StoredItem stored, NotificationItemViewModel? shown, PluginLook look, NotificationCenter center, NotificationsViewModel list, int step = 0)
    {
        _center = center;
        _list = list;
        ConnectionId = stored.ConnectionId;
        ItemId = stored.Item.Id;
        Title = stored.Item.Title;
        Body = stored.Item.Body;
        Look = look;
        OpenedFrom = shown;
        Step = step;
        CanOpenInBrowser = NotificationCenter.SafeAddress(stored.Item.OpenUri) is not null;

        BackCommand = new RelayCommand(list.CloseReading);
        PreviousCommand = new RelayCommand(() => list.OpenNeighbor(this, -1), () => _previous is not null);
        NextCommand = new RelayCommand(() => list.OpenNeighbor(this, +1), () => _next is not null);
        OpenInBrowserCommand = new RelayCommand(() => center.Open(ConnectionId, ItemId));
        ToggleReadCommand = new RelayCommand(ToggleRead);
        ToggleStarCommand = new RelayCommand(() => _list.SetStarred(ConnectionId, ItemId, !IsStarred));
        DeleteCommand = new RelayCommand(() => list.DeleteReading(this));
        RestoreCommand = new RelayCommand(() =>
        {
            center.Restore(ConnectionId, ItemId);
            list.CloseReading();
        });
    }

    /// <summary>哪一組連線的。</summary>
    public string ConnectionId { get; }

    /// <summary>通知的 Id。</summary>
    public string ItemId { get; }

    /// <summary>標題。</summary>
    public string Title { get; }

    /// <summary>清單上那一行預覽，最多兩行，每行太長的截掉。</summary>
    public string Body { get; }

    /// <summary>哪個插件的，例如「GitLab」。使用者改過名稱的是改過的。插件已經移除的是連線的識別碼。</summary>
    public string SourceName
    {
        get => _sourceName;
        private set => SetProperty(ref _sourceName, value);
    }

    /// <summary>完整的日期時間，例如「今天 14:02」。</summary>
    public string TimeText
    {
        get => _timeText;
        private set => SetProperty(ref _timeText, value);
    }

    /// <summary>不到一天的，日期時間後面再寫「18 分鐘前」。超過一天的是 null。</summary>
    public string? AgoText
    {
        get => _agoText;
        private set => SetProperty(ref _agoText, value);
    }

    /// <summary>插件的圖示。</summary>
    public Geometry Icon => Look.Icon;

    /// <summary>圖示的顏色和後面的淡底，和清單那一列一樣。</summary>
    public PluginTint Tint => _list.TintOf(Look);

    /// <summary>通知的網址可以用瀏覽器打開。打不開的話不顯示「打開網頁」。</summary>
    public bool CanOpenInBrowser { get; }

    /// <summary>有「稍後提醒」按鈕。回收桶的沒有。</summary>
    public bool ShowsSnooze => !IsInTrash;

    /// <summary>現在的外觀，打開確認視窗時用。</summary>
    public DeskKit.Core.Look.Appearance Appearance => _list.Appearance;

    /// <summary>內文的段落。還在讀檔的時候是 null，畫面先空著。</summary>
    public IReadOnlyList<RichBlock>? Blocks
    {
        get => _blocks;
        private set => SetProperty(ref _blocks, value);
    }

    /// <summary>附件，沒有是空的。</summary>
    public IReadOnlyList<AttachmentViewModel> Attachments
    {
        get => _attachments;
        private set
        {
            foreach (var old in _attachments) old.Detach();
            if (!SetProperty(ref _attachments, value)) return;
            OnPropertyChanged(nameof(HasAttachments));
            OnPropertyChanged(nameof(AttachmentsTitle));
        }
    }

    /// <summary>有附件，要顯示附件那一塊和上面的分隔線。</summary>
    public bool HasAttachments => _attachments.Count > 0;

    /// <summary>「附件（3）」。</summary>
    public string AttachmentsTitle => $"附件（{_attachments.Count}）";

    /// <summary>插件給的附件太多，最後一行要顯示 <see cref="AttachmentsTruncatedText"/>。</summary>
    public bool AttachmentsTruncated
    {
        get => _attachmentsTruncated;
        private set => SetProperty(ref _attachmentsTruncated, value);
    }

    public string AttachmentsTruncatedText { get; } = $"只列出前 {ContentCleaner.MaxAttachments} 個附件";

    /// <summary>內文不完整，最後寫「內容太長，只顯示開頭」。</summary>
    public bool IsTruncated
    {
        get => _isTruncated;
        private set => SetProperty(ref _isTruncated, value);
    }

    /// <summary>放大的圖片和影片，沒有放大是 null。</summary>
    public MediaViewerViewModel? Viewer
    {
        get => _viewer;
        private set
        {
            var old = _viewer;
            if (SetProperty(ref _viewer, value)) old?.Dispose();
        }
    }

    /// <summary>「← 返回」、Esc、Alt+←、滑鼠側鍵「上一頁」。</summary>
    public IRelayCommand BackCommand { get; }

    /// <summary>「上一則」、Alt+↑：打開清單上在上面的那一則。沒有的話不能按。</summary>
    public IRelayCommand PreviousCommand { get; }

    /// <summary>「下一則」、Alt+↓：打開清單上在下面的那一則。沒有的話不能按。</summary>
    public IRelayCommand NextCommand { get; }

    /// <summary>上一則還沒看過，箭頭上要有圓點。</summary>
    public bool PreviousIsUnread => _previous is { IsRead: false };

    /// <summary>下一則還沒看過，箭頭上要有圓點。</summary>
    public bool NextIsUnread => _next is { IsRead: false };

    /// <summary>報讀程式念的名稱，看不到圓點的人也要知道是未讀的。</summary>
    public string PreviousName => PreviousIsUnread ? "上一則，未讀" : "上一則";

    /// <summary>報讀程式念的名稱，看不到圓點的人也要知道是未讀的。</summary>
    public string NextName => NextIsUnread ? "下一則，未讀" : "下一則";

    /// <summary>「打開網頁」。</summary>
    public IRelayCommand OpenInBrowserCommand { get; }

    /// <summary>「標成已讀」「標成未讀」，留在閱讀畫面。</summary>
    public override IRelayCommand ToggleReadCommand { get; }

    public override IRelayCommand ToggleStarCommand { get; }

    /// <summary>「刪除」：移到回收桶，回到清單。</summary>
    public override IRelayCommand DeleteCommand { get; }

    /// <summary>「移回收件夾」，回到清單。</summary>
    public override IRelayCommand RestoreCommand { get; }

    /// <summary>從清單點開的那一列，回到清單時焦點放回去。從系統通知打開的是 null。</summary>
    internal NotificationItemViewModel? OpenedFrom { get; }

    /// <summary>從上一則按「下一則」過來的是 1，按「上一則」過來的是 -1，從清單或系統通知打開的是 0。</summary>
    internal int Step { get; }

    internal PluginLook Look { get; }

    /// <summary>「永久刪除」：問過才刪，刪了就回到清單。</summary>
    /// <param name="confirm">顯示確認視窗，使用者按「刪除」時回傳 true。</param>
    /// <returns>刪了就是 true。</returns>
    public Task<bool> DeleteForeverAsync(Func<ConfirmViewModel, Task<bool>> confirm) => _list.DeleteReadingForeverAsync(this, confirm);

    /// <summary>「稍後提醒」選單的選項，照現在的時間和「通知規則」的上下班時間算。</summary>
    public IReadOnlyList<SnoozeChoice> SnoozeChoices() => _list.SnoozeChoices();

    /// <summary>選了「稍後提醒」的一項：設定提醒，回到清單，顯示「復原」。</summary>
    /// <param name="choice">選的那一項。</param>
    public void Snooze(SnoozeChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);

        _list.SnoozeReading(this, choice.At);
    }

    /// <summary>「自訂…」小視窗的輸入，指定時間一開始是明天的上班整點。</summary>
    public CustomSnoozeViewModel CustomSnooze() => _list.CustomSnooze();

    /// <summary>「自訂…」設好的時間：和選單的選項一樣，這一則收起來，回到清單。</summary>
    public void SnoozeUntil(DateTimeOffset at) => _list.SnoozeReading(this, at);

    /// <summary>「取消提醒」：回到收件夾，已讀或未讀照設定提醒之前的，回到清單。</summary>
    public void CancelSnooze() => _list.CancelSnoozeReading(this);

    /// <summary>按了內文的連結：要先問的用 <paramref name="confirm"/> 問，按了「打開」才開。不是 http 或 https 的不開。</summary>
    /// <param name="link">按的連結。</param>
    /// <param name="confirm">顯示確認視窗，使用者按「打開」時回傳 true。</param>
    /// <returns>開了就是 true。</returns>
    public Task<bool> OpenLinkAsync(RichLink link, Func<ConfirmViewModel, Task<bool>> confirm) => _list.OpenLinkAsync(link, confirm);

    /// <summary>放大內文的圖片或影片，左右切換只在內文裡。</summary>
    /// <param name="reference">按的那一個的代號。</param>
    public void OpenMedia(string? reference)
    {
        for (var i = 0; i < _inText.Count; i++)
        {
            if (_inText[i].Reference == reference)
            {
                Open(_inText, i);
                return;
            }
        }
    }

    private void Open(IReadOnlyList<MediaItem> items, int index) => Viewer = new MediaViewerViewModel(items, index, ConnectionId, _list, () => Viewer = null);

    /// <summary>關掉這一則：還在下載的圖片停下來，放大的也關掉。正在存檔的附件會繼續。</summary>
    public void Dispose()
    {
        _closed.Cancel();
        Viewer = null;
        foreach (var attachment in _attachments) attachment.Detach();
    }

    // 背景讀檔、轉成段落，回到畫面執行緒才交給畫面。關掉了就不交。圖片之後才下載，先顯示文字
    internal void Load(Func<bool> isStillShown)
    {
        var (connectionId, itemId, body) = (ConnectionId, ItemId, Body);
        _ = Task.Run(() =>
        {
            StoredContent? content;
            Dictionary<string, ShownMedia> media = [];
            IReadOnlyList<RichBlock> blocks;
            try
            {
                content = _center.LoadContent(connectionId, itemId);
                foreach (var m in content?.Media ?? [])
                {
                    var known = m.Kind == ContentMediaKind.Image ? Source.Images.Find(connectionId, m.Reference)?.Pixels : null;
                    media[m.Address] = new ShownMedia(m, known, IsLoading: m.Kind == ContentMediaKind.Image && known is null);
                }

                blocks = content is null ? ContentBlocks.OfPreview(body) : ContentBlocks.Of(content, media);
            }
            catch (Exception ex)
            {
                // 內文讀不出來就當成沒有內文，不能讓使用者連預覽都看不到。背景執行緒上丟出去程式會結束
                Trace.TraceError($"閱讀畫面讀不到內文：{ex}");
                content = null;
                blocks = ContentBlocks.OfPreview(body);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (!isStillShown()) return;
                _inText = content is null ? [] : [.. content.Media.DistinctBy(m => m.Reference)
                    .Select(m => new MediaItem(m.Reference, m.Name, m.Kind, content.Attachments.FirstOrDefault(a => a.Reference == m.Reference)?.Size))];
                _attached = content is null ? [] : [.. content.Attachments.Select(a => new MediaItem(a.Reference, a.Name, a.Reference is null ? null : FileKinds.Of(a.Name), a.Size, a.Checksum))];
                Blocks = blocks;
                Attachments = content is null ? [] : [.. content.Attachments.Select(ToAttachment)];
                AttachmentsTruncated = content?.AttachmentsTruncated ?? false;
                IsTruncated = content?.IsTruncated ?? false;
                if (content is null) return;
                foreach (var waiting in media.Values.Where(m => m.IsLoading).ToList()) LoadImage(content, media, waiting);
            });
        });
    }

    private IMediaSource Source => _list;

    private AttachmentViewModel ToAttachment(ContentAttachment attachment, int index)
    {
        if (attachment.Reference is not { } reference) return new AttachmentViewModel(attachment, null, () => Task.CompletedTask, () => Open(_attached, index));

        var download = Source.DownloadOf(ConnectionId, reference, attachment.Size, attachment.Checksum);
        return new AttachmentViewModel(attachment, download, SaveAsync, () => Open(_attached, index));

        async Task SaveAsync()
        {
            if (await Source.PickSavePathAsync(FileKinds.Suggest(attachment.Name, "附件")) is { } path) await download.SaveAsync(path);
        }
    }

    private async void LoadImage(StoredContent content, Dictionary<string, ShownMedia> media, ShownMedia waiting)
    {
        LoadedImage? image = null;
        try
        {
            image = await Source.Images.LoadAsync(ConnectionId, waiting.Media.Reference, _closed.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // 少了一張圖片，文字還是看得懂
            Trace.TraceError($"閱讀畫面下載不到圖片：{ex}");
        }

        media[waiting.Media.Address] = waiting with { Pixels = image?.Pixels, IsLoading = false };
        await RenderAsync(content, media);
    }

    // 好幾張接連下載好時併成一次畫，畫面才不會一直重排
    private async Task RenderAsync(StoredContent content, Dictionary<string, ShownMedia> media)
    {
        _needsRender = true;
        if (_isRendering) return;
        _isRendering = true;
        try
        {
            while (_needsRender && !_closed.IsCancellationRequested)
            {
                _needsRender = false;
                var now = new Dictionary<string, ShownMedia>(media);
                var blocks = await Task.Run(() => ContentBlocks.Of(content, now));
                if (!_closed.IsCancellationRequested) Blocks = blocks;
            }
        }
        catch (Exception ex)
        {
            // 文字已經顯示了。這裡往外丟的話，沒有人接，程式會結束
            Trace.TraceError($"閱讀畫面換不上圖片：{ex}");
        }
        finally
        {
            _isRendering = false;
        }
    }

    internal void Update(StoredItem stored, string sourceName, DateTimeOffset now)
    {
        var wasInTrash = IsInTrash;
        ShowState(stored, stored.IsRead);
        if (IsInTrash != wasInTrash) OnPropertyChanged(nameof(ShowsSnooze));

        SourceName = sourceName;
        var time = stored.Item.Time;
        TimeText = RelativeTime.Full(time, now);

        // 昨天的會寫成「昨天 17:20」，和日期時間一樣，不用再寫一次
        var ago = RelativeTime.Describe(time, now);
        AgoText = now - time < TimeSpan.FromDays(1) && ago != TimeText ? ago : null;
        ShowNeighbors();
    }

    private void ShowNeighbors()
    {
        (_previous, _next) = (_list.NeighborOf(this, -1), _list.NeighborOf(this, +1));
        foreach (var name in (string[])[nameof(PreviousIsUnread), nameof(NextIsUnread), nameof(PreviousName), nameof(NextName)]) OnPropertyChanged(name);
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    /// <summary>換了外觀，圖示的顏色跟著換。</summary>
    internal void ShowTint() => OnPropertyChanged(nameof(Tint));

    private void ToggleRead()
    {
        _list.KeepShown(ConnectionId, ItemId);
        if (IsRead) _center.MarkUnread(ConnectionId, ItemId);
        else _center.MarkRead(ConnectionId, ItemId);
    }
}
