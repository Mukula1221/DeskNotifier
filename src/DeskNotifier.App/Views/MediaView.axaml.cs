using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>圖片、影片和檔案放大，蓋住選單和內容，放在 <see cref="MainWindow"/>。有 <see cref="Viewer"/> 才看得到。</summary>
internal sealed partial class MediaView : UserControl
{
    /// <summary><see cref="Viewer"/> 的屬性。</summary>
    public static readonly StyledProperty<MediaViewerViewModel?> ViewerProperty = AvaloniaProperty.Register<MediaView, MediaViewerViewModel?>(nameof(Viewer));

    // 和 MediaView.axaml 的轉場一樣長
    private static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(280);

    // 關掉的動畫跑完之前，畫面上還是剛才那一個
    private MediaViewerViewModel? _shown;
    private MediaSlide? _slide;

    // 關掉之後焦點回到按下去的那一個
    private Control? _openedFrom;

    public MediaView()
    {
        InitializeComponent();
        IsVisible = false;
    }

    /// <summary>放大的圖片、影片和檔案，沒有放大是 null。</summary>
    public MediaViewerViewModel? Viewer
    {
        get => GetValue(ViewerProperty);
        set => SetValue(ViewerProperty, value);
    }

    /// <summary>建立播放影片的元件。</summary>
    public Func<IVideoPlayer>? CreatePlayer { get; set; }

    private bool HasMotion => TopLevel.GetTopLevel(this) is Window window && window.Classes.Contains("motion");

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ViewerProperty) return;
        if (Viewer is { } viewer) Open(viewer);
        else Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Viewer is not { } viewer) return;
        var command = e.Key switch { Key.Escape => viewer.CloseCommand, Key.Left => viewer.PreviousCommand, Key.Right => viewer.NextCommand, _ => null };
        if (command is null) return;
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var isBlank = e.Source is Visual pressed && !pressed.GetSelfAndVisualAncestors().TakeWhile(v => v != this).Any(v => v is Button || (v is Control control && control.Classes.Contains("content")));
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsXButton1Pressed || (buttons.IsLeftButtonPressed && isBlank)) Viewer?.CloseCommand.Execute(null);

        // 按圖片時焦點不能跑到後面的畫面
        e.Handled = true;
    }

    private void Open(MediaViewerViewModel viewer)
    {
        Leave();
        if (!IsVisible) _openedFrom = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        _shown = viewer;
        Root.DataContext = viewer;
        viewer.Switched += OnSwitched;
        IsVisible = true;
        _slide = AddSlide(viewer.Current);
        ArriveAfter(_slide, OpenTime);

        // 第一次打開時裡面的按鈕還沒建出來，焦點放不過去，Esc 就會變成回清單
        UpdateLayout();
        Root.Classes.Add("open");
        CloseButton.Focus();
    }

    private void Close()
    {
        if (!IsVisible) return;

        // 影片馬上停，聲音不能拖到動畫跑完
        _slide?.Leave();
        Root.Classes.Remove("open");

        // 換到別則時，原本那個已經不在畫面上了
        if (_openedFrom is { } from && from.IsAttachedToVisualTree() && from.IsEffectivelyVisible) from.Focus();
        _openedFrom = null;
        if (HasMotion) DispatcherTimer.RunOnce(Hide, OpenTime);
        else Hide();
    }

    private void Hide()
    {
        // 動畫跑到一半又打開了
        if (Viewer is not null) return;
        IsVisible = false;
        Leave();
    }

    // 放掉現在畫面上的那一個
    private void Leave()
    {
        if (_shown is { } shown) shown.Switched -= OnSwitched;
        (_shown, _slide) = (null, null);
        foreach (var slide in Stage.Children.OfType<MediaSlide>().ToList()) Remove(slide);
        Root.DataContext = null;
    }

    private MediaSlide AddSlide(MediaPageViewModel page)
    {
        var slide = new MediaSlide(page, CreatePlayer);
        slide.EscapePressed += OnEscape;
        Stage.Children.Add(slide);
        return slide;
    }

    private void Remove(MediaSlide slide)
    {
        slide.EscapePressed -= OnEscape;
        Stage.Children.Remove(slide);
        slide.Dispose();
    }

    // 舊的滑出去、新的從另一邊滑進來。連續按的時候，還在滑的從現在的位置繼續
    private void OnSwitched(bool isForward)
    {
        if (_shown is not { } viewer) return;
        var old = _slide;
        var next = _slide = AddSlide(viewer.Current);
        old?.Leave();
        KeepFocusInside(isForward);
        if (!HasMotion || Stage.Bounds.Width <= 0)
        {
            if (old is not null) Remove(old);
            next.Arrive();
            return;
        }

        var width = Stage.Bounds.Width * (isForward ? 1 : -1);
        next.RenderTransform = Shifted(width);
        next.Transitions = NewTransitions();
        next.RenderTransform = Shifted(0);
        ArriveAfter(next, SlideTime);
        if (old is null) return;
        old.RenderTransform ??= Shifted(0);
        old.Transitions ??= NewTransitions();
        old.RenderTransform = Shifted(-width);
        DispatcherTimer.RunOnce(() =>
        {
            // 可能已經整個關掉了
            if (Stage.Children.Contains(old)) Remove(old);
        }, SlideTime);
    }

    private void ArriveAfter(MediaSlide slide, TimeSpan time)
    {
        if (HasMotion) DispatcherTimer.RunOnce(slide.Arrive, time);
        else slide.Arrive();
    }

    private static Transitions NewTransitions() => [new TransformOperationsTransition { Property = RenderTransformProperty, Duration = SlideTime, Easing = new CubicEaseOut() }];

    private static TransformOperations Shifted(double x)
    {
        var builder = TransformOperations.CreateBuilder(1);
        builder.AppendTranslate(x, 0);
        return builder.Build();
    }

    // 到頭的時候，剛才按的按鈕不見了
    private void KeepFocusInside(bool isForward)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control { IsEffectivelyVisible: true }) return;
        var other = isForward ? PreviousButton : NextButton;
        (other.IsEffectivelyVisible ? other : CloseButton).Focus();
    }

    private void OnEscape() => Viewer?.CloseCommand.Execute(null);
}
