using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

/// <summary>清單裡的一則通知。按鈕交給 <see cref="NotificationsViewModel"/> 處理。</summary>
public sealed class NotificationItemViewModel : NotificationStateViewModel
{
    private readonly Uri _address;
    private DateTimeOffset _time;
    private string _timeText = "";
    private PluginTint? _tint;
    private bool? _canOpenInBrowser;
    private bool _isSelected;
    private bool _isFirst;
    private bool _isLast;

    internal NotificationItemViewModel(StoredItem stored, PluginLook look, NotificationsViewModel list, DateTimeOffset now)
    {
        ConnectionId = stored.ConnectionId;
        ItemId = stored.Item.Id;
        Title = stored.Item.Title;
        Body = stored.Item.Body;
        Look = look;
        _address = stored.Item.OpenUri;
        Update(stored, now);
        OpenCommand = new RelayCommand(() => list.Open(this));
        OpenInBrowserCommand = new RelayCommand(() => list.OpenInBrowser(this));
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

    /// <summary>圖示的顏色：插件自己的，調到看得清楚。插件沒有給的是主題色。跟著外觀變。</summary>
    public IBrush? IconBrush => _tint?.Icon;

    /// <summary>圖示後面的淡底，和 <see cref="IconBrush"/> 同一個顏色。只有「卡片」風格畫出來。</summary>
    public IBrush? TileBrush => _tint?.Tile;

    /// <summary>這一段的第一則。「卡片」風格一段是一張卡片，第一則上面兩個角是圓的。</summary>
    public bool IsFirst
    {
        get => _isFirst;
        internal set => SetProperty(ref _isFirst, value);
    }

    /// <summary>這一段的最後一則。「卡片」風格下面兩個角是圓的，底下不畫分隔線。</summary>
    public bool IsLast
    {
        get => _isLast;
        internal set => SetProperty(ref _isLast, value);
    }

    /// <summary>勾選了。由 <see cref="NotificationsViewModel"/> 決定，勾選框按下去要交給 <see cref="NotificationsViewModel.Select"/>。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>螢幕報讀程式念的整則名稱。畫面上靠粗體分已讀未讀，報讀程式看不到，所以未讀的前面加「未讀」。</summary>
    public string ItemName => string.Join("，", new[] { IsRead ? null : "未讀", Title, BodyLine, TimeText }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>有「打開網頁」按鈕。網址不能安全打開的沒有，回收桶的也沒有。</summary>
    public bool ShowsOpenInBrowser => !IsInTrash && CanOpenInBrowser;

    /// <summary>通知的網址可以用瀏覽器打開。畫面用到才檢查，清單有上千則時不用每一則都算。</summary>
    internal bool CanOpenInBrowser => _canOpenInBrowser ??= NotificationCenter.SafeAddress(_address) is not null;

    /// <summary>打開閱讀畫面，並標成已讀，留在原本的地方。等稍後提醒的不標。</summary>
    public IRelayCommand OpenCommand { get; }

    /// <summary>用瀏覽器打開網頁，並標成已讀。等稍後提醒的，提醒一起取消。</summary>
    public IRelayCommand OpenInBrowserCommand { get; }

    public override IRelayCommand ToggleReadCommand { get; }

    public override IRelayCommand ToggleStarCommand { get; }

    public override IRelayCommand DeleteCommand { get; }

    /// <summary>回收桶：移回收件夾，已讀或未讀不變。</summary>
    public IRelayCommand RestoreCommand { get; }

    /// <summary>稍後提醒：取消提醒，回到收件夾，已讀或未讀照設定提醒之前的。</summary>
    public IRelayCommand CancelSnoozeCommand { get; }

    internal PluginLook Look { get; }

    internal void Update(StoredItem stored, DateTimeOffset now)
    {
        // 等稍後提醒的看設定提醒之前是不是已讀
        var (wasRead, wasInTrash) = (IsRead, IsInTrash);
        ShowState(stored, stored.WasRead ?? stored.IsRead);
        if (IsRead != wasRead) OnPropertyChanged(nameof(ItemName));
        if (IsInTrash != wasInTrash) OnPropertyChanged(nameof(ShowsOpenInBrowser));
        Time = TimeOf(stored);
        TimeText = stored.IsSnoozed ? SnoozeTimes.ListText(Time, now) : RelativeTime.Describe(Time, now);
    }

    /// <summary>換外觀，或換了插件的顏色。</summary>
    internal void UseTint(PluginTint tint)
    {
        if (ReferenceEquals(_tint, tint)) return;
        _tint = tint;
        OnPropertyChanged(nameof(IconBrush));
        OnPropertyChanged(nameof(TileBrush));
    }

    /// <summary>清單照這個時間排，和 <see cref="Time"/> 一樣。</summary>
    internal static DateTimeOffset TimeOf(StoredItem stored) => stored.RemindAt ?? stored.RemindedAt ?? stored.Item.Time;
}
