using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DeskNotifier.Core;

namespace DeskNotifier.App.Views;

// 記住上次的大小、位置和有沒有最大化
internal sealed partial class MainWindow
{
    // 不是最大化、也不是縮到最小時的樣子
    private WindowPlace? _normalPlace;
    private bool _isNotingPlace;

    private void RestorePlace(AppSettings settings)
    {
        List<ScreenArea> screens = [.. Screens.All.Select(s => new ScreenArea(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height, s.Scaling, s.IsPrimary))];
        if (WindowPlace.Restore(settings, screens) is { } place)
        {
            // 先放到那個螢幕，大小才會照那個螢幕的放大倍數
            Position = new PixelPoint(place.X, place.Y);
            (Width, Height) = (place.Width, place.Height);
            _normalPlace = place;
        }

        if (settings.IsWindowMaximized) WindowState = WindowState.Maximized;
        PositionChanged += (_, _) => NotePlace();
    }

    // 最大化時先收到新的大小，之後 WindowState 才變，所以等排隊的事都做完再看
    private void NotePlace()
    {
        if (_isNotingPlace) return;
        _isNotingPlace = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isNotingPlace = false;
            if (IsVisible && WindowState == WindowState.Normal) _normalPlace = new WindowPlace(ClientSize.Width, ClientSize.Height, Position.X, Position.Y);
        }, DispatcherPriority.Background);
    }

    private void SavePlace()
    {
        // 剛改完大小就關掉的話，NotePlace 還沒做
        if (WindowState == WindowState.Normal) _normalPlace = new WindowPlace(ClientSize.Width, ClientSize.Height, Position.X, Position.Y);
        if (_normalPlace is { } place) ViewModel.SaveWindowPlace(place, WindowState == WindowState.Maximized);
    }
}
