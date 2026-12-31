using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>閱讀畫面，<c>DataContext</c> 是 <see cref="ReadingViewModel"/>。放在 <see cref="NotificationsView"/> 裡，和清單疊在同一個位置。</summary>
internal sealed partial class ReadingView : UserControl
{
    private readonly Separator _cancelSnoozeLine = new();
    private readonly MenuItem _cancelSnoozeItem = new() { Header = "取消提醒" };

    public ReadingView()
    {
        InitializeComponent();

        // 滑鼠側鍵「上一頁」。Tunnel 才不會被內文的文字選取先拿走
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);

        var menu = (MenuFlyout)SnoozeButton.Flyout!;
        SnoozeMenu.Fill(menu, () => (DataContext as ReadingViewModel)?.SnoozeChoices(), choice => (DataContext as ReadingViewModel)?.Snooze(choice), CustomSnooze);
        _cancelSnoozeItem.Click += OnCancelSnoozeClick;
        menu.Items.Add(_cancelSnoozeLine);
        menu.Items.Add(_cancelSnoozeItem);
        menu.Opening += OnSnoozeMenuOpening;
    }

    /// <summary>焦點放在標頭，螢幕報讀程式念標題。用滑鼠打開的不顯示外框。</summary>
    public void FocusHeader(NavigationMethod method) => Header.Focus(method);

    /// <summary>換到上一則或下一則之後：焦點在箭頭上的留著，可以一直按。箭頭不能按了，或焦點在別的地方，就放在標頭。</summary>
    public void KeepFocus(NavigationMethod method)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button { IsEffectivelyEnabled: true } focused && (focused == Previous || focused == Next)) return;
        FocusHeader(method);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        // 換一則從最上面開始看
        Scroll.Offset = default;
        base.OnDataContextChanged(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var command = DataContext is not ReadingViewModel reading ? null : (e.Key, e.KeyModifiers) switch
        {
            (Key.Escape, KeyModifiers.None) or (Key.Left, KeyModifiers.Alt) => reading.BackCommand,
            (Key.Up, KeyModifiers.Alt) => reading.PreviousCommand,
            (Key.Down, KeyModifiers.Alt) => reading.NextCommand,
            _ => null,
        };
        if (command is not null)
        {
            if (command.CanExecute(null)) command.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void OnSnoozeMenuOpening(object? sender, EventArgs e)
    {
        if (DataContext is ReadingViewModel reading) _cancelSnoozeLine.IsVisible = _cancelSnoozeItem.IsVisible = reading.IsSnoozed;
    }

    private void OnCancelSnoozeClick(object? sender, RoutedEventArgs e) => (DataContext as ReadingViewModel)?.CancelSnooze();

    private async void CustomSnooze()
    {
        if (DataContext is not ReadingViewModel reading || TopLevel.GetTopLevel(this) is not Window owner) return;

        var at = await new SnoozeDialog(reading.CustomSnooze(), reading.Appearance).ShowDialog<DateTimeOffset?>(owner);
        if (at is { } when) reading.SnoozeUntil(when);
        else SnoozeButton.Focus();
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsXButton1Pressed || DataContext is not ReadingViewModel reading) return;
        reading.BackCommand.Execute(null);
        e.Handled = true;
    }

    private async void OnLinkInvoked(object? sender, RichLinkEventArgs e)
    {
        if (DataContext is not ReadingViewModel reading || TopLevel.GetTopLevel(this) is not Window owner) return;
        await reading.OpenLinkAsync(e.Link, question => new ConfirmDialog(question, reading.Appearance).ShowDialog<bool>(owner));
    }

    private void OnImageInvoked(object? sender, RichImageEventArgs e)
    {
        if (DataContext is ReadingViewModel reading) reading.OpenMedia(e.Image.Key);
    }

    private void OnVideoInvoked(object? sender, RichVideoEventArgs e)
    {
        if (DataContext is ReadingViewModel reading) reading.OpenMedia(e.Video.Key);
    }

    private async void OnDeleteForeverClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not ReadingViewModel reading || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(button);
        var deleted = await reading.DeleteForeverAsync(question => new ConfirmDialog(question, reading.Appearance).ShowDialog<bool>(owner));

        // 取消的話留在閱讀畫面，用鍵盤的人回到「永久刪除」
        if (!deleted && button.IsEffectivelyVisible) button.Focus(method);
    }
}
