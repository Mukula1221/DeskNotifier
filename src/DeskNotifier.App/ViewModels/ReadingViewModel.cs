using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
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
public sealed class ReadingViewModel : ObservableObject
{
    private readonly NotificationCenter _center;
    private readonly NotificationsViewModel _list;
    private bool _isRead;
    private bool _isInTrash;
    private bool _isSnoozed;
    private bool _isStarred;
    private IReadOnlyList<RichBlock>? _blocks;
    private IReadOnlyList<AttachmentRow> _attachments = [];
    private bool _attachmentsTruncated;
    private bool _isTruncated;

    internal ReadingViewModel(StoredItem stored, NotificationItemViewModel? shown, PluginLook look, IBrush? iconBrush, NotificationCenter center, NotificationsViewModel list, DateTimeOffset now)
    {
        _center = center;
        _list = list;
        ConnectionId = stored.ConnectionId;
        ItemId = stored.Item.Id;
        Title = stored.Item.Title;
        Body = stored.Item.Body;
        TimeText = RelativeTime.Full(stored.Item.Time, now);
        Icon = look.Icon;
        IconBrush = iconBrush;
        OpenedFrom = shown;
        CanOpenInBrowser = NotificationCenter.SafeAddress(stored.Item.OpenUri) is not null;
        _isRead = stored.IsRead;
        _isInTrash = stored.IsInTrash;
        _isSnoozed = stored.IsSnoozed;
        _isStarred = stored.IsStarred;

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

    /// <summary>清單上那一行預覽。標頭只顯示一行，太長的截掉。</summary>
    public string Body { get; }

    /// <summary>完整的日期時間，例如「今天 14:02」。</summary>
    public string TimeText { get; }

    /// <summary>插件的圖示。</summary>
    public Geometry Icon { get; }

    /// <summary>圖示的顏色，和清單那一列一樣。</summary>
    public IBrush? IconBrush { get; }

    /// <summary>通知的網址可以用瀏覽器打開。打不開的話不顯示「打開網頁」。</summary>
    public bool CanOpenInBrowser { get; }

    /// <summary>已讀。</summary>
    public bool IsRead
    {
        get => _isRead;
        private set
        {
            if (SetProperty(ref _isRead, value)) OnPropertyChanged(nameof(ReadToggleText));
        }
    }

    /// <summary>在回收桶。回收桶裡的按鈕是「移回收件夾」和「永久刪除」。</summary>
    public bool IsInTrash
    {
        get => _isInTrash;
        private set
        {
            if (!SetProperty(ref _isInTrash, value)) return;
            OnPropertyChanged(nameof(ShowsReadToggle));
            OnPropertyChanged(nameof(ShowsSnooze));
            OnPropertyChanged(nameof(ShowsStar));
        }
    }

    /// <summary>在等稍後提醒。「稍後提醒」的選單多一項「取消提醒」，沒有已讀未讀按鈕。</summary>
    public bool IsSnoozed
    {
        get => _isSnoozed;
        private set
        {
            if (SetProperty(ref _isSnoozed, value)) OnPropertyChanged(nameof(ShowsReadToggle));
        }
    }

    /// <summary>有已讀未讀按鈕。回收桶和稍後提醒的沒有。</summary>
    public bool ShowsReadToggle => !IsInTrash && !IsSnoozed;

    /// <summary>有星號。</summary>
    public bool IsStarred
    {
        get => _isStarred;
        private set
        {
            if (SetProperty(ref _isStarred, value)) OnPropertyChanged(nameof(StarText));
        }
    }

    /// <summary>星號按鈕的提示和螢幕報讀：「加星號」或「移除星號」。</summary>
    public string StarText => IsStarred ? "移除星號" : "加星號";

    /// <summary>有星號按鈕。回收桶的沒有。</summary>
    public bool ShowsStar => !IsInTrash;

    /// <summary>有「稍後提醒」按鈕。回收桶的沒有。</summary>
    public bool ShowsSnooze => !IsInTrash;

    /// <summary>現在的外觀，打開確認視窗時用。</summary>
    public DeskKit.Core.Look.Appearance Appearance => _list.Appearance;

    /// <summary>「標成已讀」或「標成未讀」。</summary>
    public string ReadToggleText => IsRead ? "標成未讀" : "標成已讀";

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
    public IRelayCommand ToggleReadCommand { get; }

    /// <summary>加星號或移除星號。</summary>
    public IRelayCommand ToggleStarCommand { get; }

    /// <summary>「刪除」：移到回收桶，回到清單。</summary>
    public IRelayCommand DeleteCommand { get; }

    /// <summary>「移回收件夾」，回到清單。</summary>
    public IRelayCommand RestoreCommand { get; }

    /// <summary>從清單點開的那一列，回到清單時焦點放回去。從系統通知打開的是 null。</summary>
    internal NotificationItemViewModel? OpenedFrom { get; }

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

    internal void Update(StoredItem stored)
    {
        IsRead = stored.IsRead;
        IsInTrash = stored.IsInTrash;
        IsSnoozed = stored.IsSnoozed;
        IsStarred = stored.IsStarred;
    }

    private void ToggleRead()
    {
        _list.KeepShown(ConnectionId, ItemId);
        if (IsRead) _center.MarkUnread(ConnectionId, ItemId);
        else _center.MarkRead(ConnectionId, ItemId);
    }
}
