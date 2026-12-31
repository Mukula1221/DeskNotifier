using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary><see cref="MediaView"/> 裡的一頁。切換時舊的滑出去、新的滑進來，所以同時會有兩個。用完要 Dispose。</summary>
internal sealed partial class MediaSlide : UserControl, IDisposable
{
    // 播放元件準備好之前放在看不到的地方。藏起來的話，元件不會開始準備
    private static readonly Thickness OutOfSight = new(-20_000, 0, 20_000, 0);

    private readonly MediaPageViewModel _page;
    private readonly Func<IVideoPlayer>? _createPlayer;
    private readonly TaskCompletionSource _arrived = new();
    private IVideoPlayer? _player;
    private CancellationTokenSource _playing = new();

    public MediaSlide(MediaPageViewModel page, Func<IVideoPlayer>? createPlayer)
    {
        (_page, _createPlayer) = (page, createPlayer);
        InitializeComponent();
        DataContext = page;
        page.PropertyChanged += OnPageChanged;
        ShowImage(isNew: true);
        ShowVideo();
    }

    // 只給 XAML 的預覽工具用
    public MediaSlide() => throw new NotSupportedException();

    /// <summary>焦點在影片裡時按了 Esc。</summary>
    public event Action? EscapePressed;

    /// <summary>滑進來的動畫跑完了，影片這時候才能出現。</summary>
    public void Arrive() => _arrived.TrySetResult();

    /// <summary>要離開了：影片停下來，之後那一頁怎麼變都不跟，滑出去時樣子才不會變。</summary>
    public void Leave()
    {
        _page.PropertyChanged -= OnPageChanged;
        StopVideo();
    }

    public void Dispose()
    {
        Leave();
        (Shown.Source as IDisposable)?.Dispose();
        (FirstFrame.Source as IDisposable)?.Dispose();
        (Shown.Source, FirstFrame.Source) = (null, null);
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MediaPageViewModel.Image)) ShowImage(isNew: false);
        else if (e.PropertyName == nameof(MediaPageViewModel.Video)) ShowVideo();
    }

    private void ShowImage(bool isNew)
    {
        var old = Shown.Source as IDisposable;
        Shown.Source = _page.Image is { } image ? RichImageBitmap.Create(image) : null;
        old?.Dispose();

        // 一開始就有圖片的跟著整頁滑進來，不用再淡入
        if (!isNew && Shown.Source is not null) Entrance.Play(Shown, EntranceKind.Fade);
    }

    private async void ShowVideo()
    {
        StopVideo();
        if (_page.Video is not { } video || _createPlayer is null) return;

        _page.VideoIsPreparing();
        var ct = _playing.Token;
        var player = _player = _createPlayer();
        player.EscapePressed += OnEscape;
        try
        {
            // 等放進視窗才開始，播放元件要有視窗才建得起來
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Loaded);
            ct.ThrowIfCancellationRequested();
            Player.Margin = OutOfSight;
            Player.Content = player.View;
            var ready = await player.LoadAsync(video, BackgroundColor(), ct);
            await _arrived.Task.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (ready is null)
            {
                _page.CannotPlay();
                return;
            }

            if (ready.FirstFrame is { } frame)
            {
                FirstFrame.Source = RichImageBitmap.Create(frame);
                Entrance.Play(FirstFrame, EntranceKind.Fade);
            }

            _page.VideoIsReady();
            Player.Margin = default;
            player.Play();
        }
        catch (OperationCanceledException)
        {
            // 換到別頁，或關掉了
        }
    }

    private void StopVideo()
    {
        _playing.Cancel();
        _playing = new CancellationTokenSource();
        if (_player is not { } player) return;
        _player = null;
        player.EscapePressed -= OnEscape;
        Player.Content = null;
        player.Dispose();
    }

    private void OnEscape() => EscapePressed?.Invoke();

    private Color BackgroundColor() =>
        this.TryFindResource("DeskKitBackgroundBrush", ActualThemeVariant, out var brush) && brush is ISolidColorBrush solid ? solid.Color : Colors.Black;
}
