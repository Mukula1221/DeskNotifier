using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskKit.Core.Storage;
using DeskKit.UI.Look;
using DeskNotifier.Core;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;

namespace DeskNotifier.App.ViewModels;

/// <summary>清單裡的一段，例如「今天」或「示範插件」。</summary>
/// <param name="Title">段落的名稱。</param>
/// <param name="Items">這一段的通知，新的在前。</param>
public sealed record NotificationGroup(string Title, IReadOnlyList<NotificationItemViewModel> Items);

/// <summary>
/// 「通知」畫面：還沒看的通知，依時間或依來源分段，新的在上面。通知中心變了就跟著變，「5 分鐘前」這類文字在畫面看得到時每分鐘更新。
/// 只能在畫面執行緒上使用。
/// </summary>
public sealed class NotificationsViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);

    private readonly NotificationCenter _center;
    private readonly PluginManager _plugins;
    private readonly JsonStore<AppSettings> _settings;
    private readonly TimeProvider _time;
    private readonly Dictionary<PluginEntry, PluginLook> _looks = new(ReferenceEqualityComparer.Instance);

    private IReadOnlyList<UnseenItem> _shown = [];
    private IReadOnlyList<NotificationGroup> _groups = [];
    private IReadOnlyList<PluginEntry> _knownPlugins = [];
    private PaletteColors _palette = DeskKit.UI.Look.Palette.Get(dark: false, DeskKit.Core.Look.AccentColor.Teal);
    private PluginLook? _unknownPlugin;
    private bool _groupBySource;
    private DateTime _builtOn;
    private ITimer? _ticker;
    private bool _isShown;
    private bool _isDisposed;

    /// <param name="center">還沒看的通知。</param>
    /// <param name="plugins">插件的名稱、圖示和代表色從這裡讀。</param>
    /// <param name="settings">依時間或依來源排列。</param>
    /// <param name="time">「5 分鐘前」這類文字用這個時間。</param>
    public NotificationsViewModel(NotificationCenter center, PluginManager plugins, JsonStore<AppSettings> settings, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);

        _center = center;
        _plugins = plugins;
        _settings = settings;
        _time = time;
        MarkAllSeenCommand = new RelayCommand(() => _center.MarkAllSeen(_shown));

        center.Changed += OnCenterChanged;
        plugins.Changed += OnPluginsChanged;
        settings.Changed += OnSettingsChanged;

        _groupBySource = settings.Current.GroupBySource;
        Refresh();
    }

    /// <summary>清單，每一段至少有一則。</summary>
    public IReadOnlyList<NotificationGroup> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    /// <summary>畫面的標題，例如「4 則還沒看」，沒有的話是「都看完了」。</summary>
    public string Heading => _shown.Count == 0 ? "都看完了" : $"{_shown.Count} 則還沒看";

    /// <summary>有還沒看的通知。</summary>
    public bool HasItems => _shown.Count > 0;

    /// <summary>「全部看過了」。只拿掉畫面上看得到的，按下去的瞬間剛到的要留著。</summary>
    public IRelayCommand MarkAllSeenCommand { get; }

    /// <summary>視窗現在的顏色。插件的代表色和背景對比不夠時，圖示改用主題色。</summary>
    public PaletteColors Palette
    {
        get => _palette;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!SetProperty(ref _palette, value)) return;
            foreach (var item in _groups.SelectMany(g => g.Items)) item.IconBrush = IconBrush(item.Look.Color, value);
        }
    }

    /// <summary>畫面看得到。看不到的時候不更新時間，看得到時馬上更新一次。</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isDisposed || !SetProperty(ref _isShown, value)) return;

            _ticker?.Dispose();
            _ticker = null;
            if (!value) return;

            Refresh();
            _ticker = _time.CreateTimer(_ => Dispatcher.UIThread.Post(Tick), null, TickInterval, TickInterval);
        }
    }

    /// <summary>不再跟著通知中心、插件和設定更新，也不再更新時間。</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _center.Changed -= OnCenterChanged;
        _plugins.Changed -= OnPluginsChanged;
        _settings.Changed -= OnSettingsChanged;
        _ticker?.Dispose();
        _ticker = null;
    }

    // 圖示和文字一樣要看得清楚，所以也要 4.5。項目滑過、選到時底色會換成主題色的底色，三種都要夠
    private static IBrush IconBrush(Color? color, PaletteColors palette) =>
        new SolidColorBrush(
            color is { } c && new[] { palette.Background, palette.Card, palette.AccentBackground }.All(b => DeskKit.UI.Look.Palette.Contrast(c, b) >= 4.5)
                ? c
                : palette.Accent);

    // 換頁、新通知都會重建，鍵盤的焦點會回到視窗。只有時間變的時候原地更新，不然每分鐘都會打斷用鍵盤的人
    private void Refresh()
    {
        if (_isDisposed) return;

        var now = _time.GetLocalNow();
        var plugins = _plugins.Plugins;
        _knownPlugins = plugins;
        var byConnection = new Dictionary<string, PluginEntry>();
        foreach (var plugin in plugins) byConnection.TryAdd(plugin.ConnectionId, plugin);

        _shown = _center.Unseen;
        var items = _shown
            .OrderByDescending(i => i.Item.Time)
            .Select(i => new NotificationItemViewModel(i, LookOf(byConnection.GetValueOrDefault(i.ConnectionId)), _center, now))
            .ToList();
        foreach (var item in items) item.IconBrush = IconBrush(item.Look.Color, _palette);

        // GroupBy 照第一次出現的順序分段，段落裡也維持原本的順序，所以新的在上面
        Groups = _groupBySource
            ? [.. items.GroupBy(i => i.ConnectionId).Select(g => new NotificationGroup(NameOf(g.Key, byConnection), [.. g]))]
            : [.. items.GroupBy(i => RelativeTime.Day(i.Time, now)).Select(g => new NotificationGroup(g.Key, [.. g]))];
        _builtOn = now.Date;
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(HasItems));
    }

    private static string NameOf(string connectionId, Dictionary<string, PluginEntry> plugins) =>
        plugins.TryGetValue(connectionId, out var plugin) ? plugin.Info.Name : connectionId;

    private PluginLook LookOf(PluginEntry? plugin)
    {
        // 插件移除或還沒載入，但是清單裡還有它的通知
        if (plugin is null) return _unknownPlugin ??= PluginLook.Of(null, null);
        if (!_looks.TryGetValue(plugin, out var look)) _looks[plugin] = look = PluginLook.Of(plugin.Info.Icon, plugin.Info.AccentColor);
        return look;
    }

    private void Tick()
    {
        if (_isDisposed || !_isShown) return;

        var now = _time.GetLocalNow();
        if (now.Date != _builtOn)
        {
            // 過了午夜，「今天」要變成「昨天」
            Refresh();
            return;
        }

        foreach (var item in _groups.SelectMany(g => g.Items)) item.ShowTime(now);
    }

    // 下面三個事件可能在任何執行緒上觸發。用 Post 不用 Invoke，關閉時等插件停下來才不會互相等
    private void OnCenterChanged() => Dispatcher.UIThread.Post(Refresh);

    private void OnPluginsChanged() => Dispatcher.UIThread.Post(() =>
    {
        // 插件的狀態常常變，只有換了一批插件時才重建，名稱和圖示才會變
        if (!_isDisposed && !_plugins.Plugins.SequenceEqual(_knownPlugins, ReferenceEqualityComparer.Instance)) Refresh();
    });

    private void OnSettingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_isDisposed || _settings.Current.GroupBySource == _groupBySource) return;
        _groupBySource = _settings.Current.GroupBySource;
        Refresh();
    });
}

/// <summary>插件的圖示和代表色。讀不懂的話用鈴鐺和主題色，插件的說明裡有這樣承諾。</summary>
/// <param name="Icon">圖示。</param>
/// <param name="Color">代表色，讀不懂是 null。</param>
public sealed partial record PluginLook(Geometry Icon, Color? Color)
{
    // 插件給的，太長的話每次畫都很慢。一般 24x24 的圖示不到 1,000 個字
    private const int MaxIconLength = 10_000;

    /// <summary>讀插件的圖示和代表色。要在 Avalonia 啟動之後呼叫，圖示要靠它畫。</summary>
    /// <param name="icon">24x24 的 SVG path。</param>
    /// <param name="color"><c>#RRGGBB</c>。</param>
    public static PluginLook Of(string? icon, string? color) =>
        new(ParseIcon(icon) ?? Geometry.Parse(Tray.Bell), color is not null && ColorFormat().IsMatch(color) ? Avalonia.Media.Color.Parse(color) : null);

    private static Geometry? ParseIcon(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon) || icon.Length > MaxIconLength) return null;
        try
        {
            return Geometry.Parse(icon);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException)
        {
            return null;
        }
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorFormat();
}

/// <summary>清單裡的一則通知。</summary>
public sealed class NotificationItemViewModel : ObservableObject
{
    private readonly NotificationCenter _center;
    private string _timeText;
    private IBrush? _iconBrush;

    internal NotificationItemViewModel(UnseenItem unseen, PluginLook look, NotificationCenter center, DateTimeOffset now)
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
        MarkSeenCommand = new RelayCommand(() => _center.MarkSeen(ConnectionId, ItemId));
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
