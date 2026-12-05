using Avalonia.Controls;

namespace DeskNotifier.App.Views;

/// <summary>「通知」畫面，<c>DataContext</c> 是 <see cref="ViewModels.NotificationsViewModel"/>。</summary>
internal sealed partial class NotificationsView : UserControl
{
    public NotificationsView() => InitializeComponent();
}
