using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Text;
using DeskKit.UI;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

/// <summary>閱讀畫面上的一個附件：檔名和大小。</summary>
/// <param name="Name">檔名，整理過。</param>
/// <param name="Size">大小的文字，例如「32 KB」。不知道是 null。</param>
public sealed record AttachmentRow(string Name, string? Size);

/// <summary>
/// 閱讀畫面：一則通知的標題、完整內文和附件，上面一列是返回和這一則的按鈕。
/// 用連線和 Id 認那一則，不抓住清單上的 <see cref="NotificationItemViewModel"/>，清單重排時那個物件可能被換掉。只能在畫面執行緒上使用。
/// </summary>
public sealed class ReadingViewModel : NotificationStateViewModel
{
    private readonly NotificationCenter _center;
    private readonly NotificationsViewModel _list;
    private PluginTint? _tint;
    private string _sourceName = "";
    private string _timeText = "";
    private string? _agoText;
    private IReadOnlyList<RichBlock>? _blocks;
    private IReadOnlyList<AttachmentRow> _attachments = [];
    private bool _attachmentsTruncated;
    private bool _isTruncated;

    internal ReadingViewModel(StoredItem stored, NotificationItemViewModel? shown, PluginLook look, NotificationCenter center, NotificationsViewModel list)
    {
        _center = center;
        _list = list;
        ConnectionId = stored.ConnectionId;
        ItemId = stored.Item.Id;
        Title = stored.Item.Title;
        Body = stored.Item.Body;
        Look = look;
        OpenedFrom = shown;
        CanOpenInBrowser = NotificationCenter.SafeAddress(stored.Item.OpenUri) is not null;

        BackCommand = new RelayCommand(list.CloseReading);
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

    /// <summary>圖示的顏色，和清單那一列一樣。</summary>
    public IBrush? IconBrush => _tint?.Icon;

    /// <summary>圖示後面的淡底。</summary>
    public IBrush? TileBrush => _tint?.Tile;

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
    public IReadOnlyList<AttachmentRow> Attachments
    {
        get => _attachments;
        private set
        {
            if (SetProperty(ref _attachments, value)) OnPropertyChanged(nameof(HasAttachments));
        }
    }

    /// <summary>有附件，要顯示附件那一塊和上面的分隔線。</summary>
    public bool HasAttachments => _attachments.Count > 0;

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

    /// <summary>「← 返回」、Esc、Alt+←、滑鼠側鍵「上一頁」。</summary>
    public IRelayCommand BackCommand { get; }

    /// <summary>「打開網頁」。</summary>
    public IRelayCommand OpenInBrowserCommand { get; }

    /// <summary>「標成已讀」「標成未讀」，留在閱讀畫面。</summary>
    public override IRelayCommand ToggleReadCommand { get; }

    public override IRelayCommand ToggleStarCommand { get; }

    /// <summary>「刪除」：移到回收桶，回到清單。</summary>
    public override IRelayCommand DeleteCommand { get; }

    /// <summary>「移回收件夾」，回到清單。</summary>
    public IRelayCommand RestoreCommand { get; }

    /// <summary>從清單點開的那一列，回到清單時焦點放回去。從系統通知打開的是 null。</summary>
    internal NotificationItemViewModel? OpenedFrom { get; }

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

    // 背景讀檔、轉成段落，回到畫面執行緒才交給畫面。關掉了就不交
    internal void Load(Func<bool> isStillShown)
    {
        var (connectionId, itemId, body) = (ConnectionId, ItemId, Body);
        _ = Task.Run(() =>
        {
            StoredContent? content;
            IReadOnlyList<RichBlock> blocks;
            try
            {
                content = _center.LoadContent(connectionId, itemId);
                blocks = content is null ? ContentBlocks.OfPreview(body) : ContentBlocks.Of(content);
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
                Blocks = blocks;
                Attachments = content is null ? [] : [.. content.Attachments.Select(a => new AttachmentRow(a.Name, SizeText.Describe(a.Size)))];
                AttachmentsTruncated = content?.AttachmentsTruncated ?? false;
                IsTruncated = content?.IsTruncated ?? false;
            });
        });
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
    }

    internal void UseTint(PluginTint tint)
    {
        _tint = tint;
        OnPropertyChanged(nameof(IconBrush));
        OnPropertyChanged(nameof(TileBrush));
    }

    private void ToggleRead()
    {
        _list.KeepShown(ConnectionId, ItemId);
        if (IsRead) _center.MarkUnread(ConnectionId, ItemId);
        else _center.MarkRead(ConnectionId, ItemId);
    }
}
