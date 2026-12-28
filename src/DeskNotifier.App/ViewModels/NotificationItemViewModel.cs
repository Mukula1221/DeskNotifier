using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

/// <summary>清單裡的一則通知。按鈕交給 <see cref="NotificationsViewModel"/> 處理。</summary>
public sealed class NotificationItemViewModel : ObservableObject
{
    private DateTimeOffset _time;
    private string _timeText = "";
    private IBrush? _iconBrush;
    private bool _isRead;
    private bool _isInTrash;
    private bool _isSnoozed;
    private bool _isStarred;
    private bool _isSelected;

    internal NotificationItemViewModel(StoredItem stored, PluginLook look, NotificationsViewModel list, DateTimeOffset now)
    {
        ConnectionId = stored.ConnectionId;
        ItemId = stored.Item.Id;
        Title = stored.Item.Title;
        Body = stored.Item.Body;
        Look = look;
        Update(stored, now);
        OpenCommand = new RelayCommand(() => list.Open(this));
        ToggleReadCommand = new RelayCommand(() => list.ToggleRead(this));
        ToggleStarCommand = new RelayCommand(() => list.ToggleStar(this));
        DeleteCommand = new RelayCommand(() => list.Delete(this));
        RestoreCommand = new RelayCommand(() => list.Restore(this));
        CancelSnoozeCommand = new RelayCommand(() => list.CancelSnooze(this));
    }

    /// <summary>哪一組連線的。</summary>
    public string ConnectionId { get; }

    /// <summary>通知的識別碼。</summary>
    public string ItemId { get; }

    /// <summary>標題，通知中心整理過。</summary>
    public string Title { get; }

    /// <summary>內文，通知中心整理過，最多 2 行。</summary>
    public string Body { get; }

    /// <summary>清單那一行顯示的內文，換行換成空白。</summary>
    public string BodyLine => Body.Replace('\n', ' ');

    /// <summary>清單照這個時間排。一般是插件說的時間，稍後提醒到時間的是提醒的時間，等稍後提醒的是要提醒的時間。</summary>
    public DateTimeOffset Time
    {
        get => _time;
        private set => SetProperty(ref _time, value);
    }

    /// <summary>例如「5 分鐘前」。等稍後提醒的是要提醒的時間，例如「明天 09:00」。</summary>
    public string TimeText
    {
        get => _timeText;
        private set
        {
            if (SetProperty(ref _timeText, value)) OnPropertyChanged(nameof(ItemName));
        }
    }

    /// <summary>插件的圖示。</summary>
    public Geometry Icon => Look.Icon;

    /// <summary>圖示的顏色，跟著外觀變。</summary>
    public IBrush? IconBrush
    {
        get => _iconBrush;
        internal set => SetProperty(ref _iconBrush, value);
    }

    /// <summary>讀過了。通知中心變了才會跟著變，按下按鈕的當下還不會變。等稍後提醒的看設定提醒之前是不是已讀。</summary>
    public bool IsRead
    {
        get => _isRead;
        private set
        {
            if (!SetProperty(ref _isRead, value)) return;
            OnPropertyChanged(nameof(ReadToggleText));
            OnPropertyChanged(nameof(ItemName));
        }
    }

    /// <summary>在回收桶裡。</summary>
    public bool IsInTrash
    {
        get => _isInTrash;
        private set
        {
            if (!SetProperty(ref _isInTrash, value)) return;
            OnPropertyChanged(nameof(ShowsReadToggle));
            OnPropertyChanged(nameof(ShowsStar));
        }
    }

    /// <summary>在等稍後提醒。</summary>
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

    /// <summary>勾選了。由 <see cref="NotificationsViewModel"/> 決定，勾選框按下去要交給 <see cref="NotificationsViewModel.Select"/>。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>螢幕報讀程式念的整則名稱。畫面上靠粗體分已讀未讀，報讀程式看不到，所以未讀的前面加「未讀」。</summary>
    public string ItemName => string.Join("，", new[] { IsRead ? null : "未讀", Title, BodyLine, TimeText }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>已讀未讀按鈕的名稱，滑鼠移上去和螢幕報讀程式都用這個。</summary>
    public string ReadToggleText => IsRead ? "標成未讀" : "標成已讀";

    /// <summary>打開閱讀畫面，並標成已讀，留在原本的地方。等稍後提醒的不標。</summary>
    public IRelayCommand OpenCommand { get; }

    /// <summary>標成已讀或標成未讀。</summary>
    public IRelayCommand ToggleReadCommand { get; }

    /// <summary>加星號或移除星號。</summary>
    public IRelayCommand ToggleStarCommand { get; }

    /// <summary>收件夾：移到回收桶。</summary>
    public IRelayCommand DeleteCommand { get; }

    /// <summary>回收桶：移回收件夾，已讀或未讀不變。</summary>
    public IRelayCommand RestoreCommand { get; }

    /// <summary>稍後提醒：取消提醒，回到收件夾，已讀或未讀照設定提醒之前的。</summary>
    public IRelayCommand CancelSnoozeCommand { get; }

    internal PluginLook Look { get; }

    internal void Update(StoredItem stored, DateTimeOffset now)
    {
        IsRead = stored.WasRead ?? stored.IsRead;
        IsInTrash = stored.IsInTrash;
        IsSnoozed = stored.IsSnoozed;
        IsStarred = stored.IsStarred;
        Time = TimeOf(stored);
        TimeText = stored.IsSnoozed ? SnoozeTimes.ListText(Time, now) : RelativeTime.Describe(Time, now);
    }

    /// <summary>清單照這個時間排，和 <see cref="Time"/> 一樣。</summary>
    internal static DateTimeOffset TimeOf(StoredItem stored) => stored.RemindAt ?? stored.RemindedAt ?? stored.Item.Time;
}
