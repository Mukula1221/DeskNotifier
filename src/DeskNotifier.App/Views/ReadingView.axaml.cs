using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.Views;

/// <summary>閱讀畫面，<c>DataContext</c> 是 <see cref="ReadingViewModel"/>。放在 <see cref="NotificationsView"/> 裡，和清單疊在同一個位置。</summary>
internal sealed partial class ReadingView : UserControl
{
    // SnoozeTimes.Choices 最多五項
    private const int SnoozeSlots = 5;

    private readonly List<MenuItem> _snoozeItems = [];
    private readonly Separator _customSnoozeLine = new();
    private readonly MenuItem _customSnoozeItem = new() { Header = "自訂…" };
    private readonly Separator _cancelSnoozeLine = new();
    private readonly MenuItem _cancelSnoozeItem = new() { Header = "取消提醒" };

    public ReadingView()
    {
        InitializeComponent();

        // 滑鼠側鍵「上一頁」。Tunnel 才不會被內文的文字選取先拿走
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);

        // 選單第一次打開之後再加的項目不會出現在選單上，所以先把位置都放好，打開時只換文字和顯示與否
        var menu = (MenuFlyout)SnoozeButton.Flyout!;
        for (var i = 0; i < SnoozeSlots; i++)
        {
            var item = new MenuItem();
            item.Click += OnSnoozeChoiceClick;
            _snoozeItems.Add(item);
            menu.Items.Add(item);
        }
        _customSnoozeItem.Click += OnCustomSnoozeClick;
        menu.Items.Add(_customSnoozeLine);
        menu.Items.Add(_customSnoozeItem);
        _cancelSnoozeItem.Click += OnCancelSnoozeClick;
        menu.Items.Add(_cancelSnoozeLine);
        menu.Items.Add(_cancelSnoozeItem);
        menu.Opening += OnSnoozeMenuOpening;
    }

    /// <summary>焦點放在標頭，螢幕報讀程式念標題。用滑鼠打開的不顯示外框。</summary>
    public void FocusHeader(NavigationMethod method) => Header.Focus(method);

    protected override void OnDataContextChanged(EventArgs e)
    {
        // 換一則從最上面開始看
        Scroll.Offset = default;
        base.OnDataContextChanged(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (DataContext is ReadingViewModel reading
            && ((e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) || (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt)))
        {
            reading.BackCommand.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    // 開著畫面過了一段時間，「1 小時後」和「今天下班前」會變，所以每次打開都重算
    private void OnSnoozeMenuOpening(object? sender, EventArgs e)
    {
        if (DataContext is not ReadingViewModel reading) return;

        var choices = reading.SnoozeChoices();
        for (var i = 0; i < _snoozeItems.Count; i++)
        {
            var item = _snoozeItems[i];
            var choice = i < choices.Count ? choices[i] : null;
            item.IsVisible = choice is not null;
            item.Tag = choice;
            if (choice is null) continue;

            item.Header = ChoiceHeader(choice);
            AutomationProperties.SetName(item, $"{choice.Name} {choice.TimeText}");
        }

        _cancelSnoozeLine.IsVisible = _cancelSnoozeItem.IsVisible = reading.IsSnoozed;
    }

    // 左邊是名稱，右邊用淡一點的字寫時間
    private static Grid ChoiceHeader(SnoozeChoice choice)
    {
        var time = new TextBlock { Text = choice.TimeText, Margin = new Thickness(24, 0, 0, 0) };
        time.Classes.Add("caption");
        Grid.SetColumn(time, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new TextBlock { Text = choice.Name }, time } };
    }

    private void OnSnoozeChoiceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: SnoozeChoice choice } && DataContext is ReadingViewModel reading) reading.Snooze(choice);
    }

    private void OnCancelSnoozeClick(object? sender, RoutedEventArgs e) => (DataContext as ReadingViewModel)?.CancelSnooze();

    private async void OnCustomSnoozeClick(object? sender, RoutedEventArgs e)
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

    private async void OnDeleteForeverClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not ReadingViewModel reading || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = button.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;
        var deleted = await reading.DeleteForeverAsync(question => new ConfirmDialog(question, reading.Appearance).ShowDialog<bool>(owner));

        // 取消的話留在閱讀畫面，用鍵盤的人回到「永久刪除」
        if (!deleted && button.IsEffectivelyVisible) button.Focus(method);
    }
}
