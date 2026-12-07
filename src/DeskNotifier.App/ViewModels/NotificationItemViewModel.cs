using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

/// <summary>清單裡的一則通知。</summary>
public sealed class NotificationItemViewModel : ObservableObject
{
    private readonly NotificationCenter _center;
    private string _timeText;
    private IBrush? _iconBrush;

    internal NotificationItemViewModel(StoredItem unseen, PluginLook look, NotificationCenter center, DateTimeOffset now)
    {
        _center = center;
        ConnectionId = unseen.ConnectionId;
        ItemId = unseen.Item.Id;
        Title = unseen.Item.Title;
        Body = unseen.Item.Body;
        Time = unseen.Item.Time;
        Look = look;
        _timeText = RelativeTime.Describe(Time, now);
        OpenCommand = new RelayCommand(() => _center.Open(ConnectionId, ItemId));
        MarkSeenCommand = new RelayCommand(() => _center.MarkRead(ConnectionId, ItemId));
    }

    /// <summary>哪一組連線的。</summary>
    public string ConnectionId { get; }

    /// <summary>通知的識別碼。</summary>
    public string ItemId { get; }

    /// <summary>標題，通知中心整理過。</summary>
    public string Title { get; }

    /// <summary>內文，通知中心整理過。</summary>
    public string Body { get; }

    /// <summary>插件說的時間。</summary>
    public DateTimeOffset Time { get; }

    /// <summary>例如「5 分鐘前」。</summary>
    public string TimeText
    {
        get => _timeText;
        private set => SetProperty(ref _timeText, value);
    }

    /// <summary>插件的圖示。</summary>
    public Geometry Icon => Look.Icon;

    /// <summary>圖示的顏色，跟著外觀變。</summary>
    public IBrush? IconBrush
    {
        get => _iconBrush;
        internal set => SetProperty(ref _iconBrush, value);
    }

    /// <summary>打開網頁，並從清單拿掉。</summary>
    public IRelayCommand OpenCommand { get; }

    /// <summary>「看過了」，只從清單拿掉。</summary>
    public IRelayCommand MarkSeenCommand { get; }

    internal PluginLook Look { get; }

    internal void ShowTime(DateTimeOffset now) => TimeText = RelativeTime.Describe(Time, now);
}
