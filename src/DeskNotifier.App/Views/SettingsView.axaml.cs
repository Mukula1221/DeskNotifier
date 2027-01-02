using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「設定」畫面，<c>DataContext</c> 是 <see cref="SettingsViewModel"/>。</summary>
internal sealed partial class SettingsView : UserControl
{
    private SettingsViewModel? _page;

    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Watch(DataContext as SettingsViewModel);
    }

    private void Watch(SettingsViewModel? page)
    {
        if (_page is not null)
        {
            _page.HostUpdate.ShowRequested -= ShowVersion;
            _page.TransferShowRequested -= ShowTransfer;
        }

        _page = page;
        if (page is null) return;
        page.HostUpdate.ShowRequested += ShowVersion;
        page.TransferShowRequested += ShowTransfer;
    }

    // 剛從別的畫面換過來時還沒排版，排好之後才捲得到
    private static void Show(Control section) => Dispatcher.UIThread.Post(() => section.BringIntoView(), DispatcherPriority.Loaded);

    private void ShowVersion() => Show(VersionSection);

    private void ShowTransfer() => Show(TransferSection);

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel page) await page.ExportAsync();
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel page || TopLevel.GetTopLevel(this) is not Window owner) return;
        await page.ImportAsync(preview => new ImportDialog(preview, page.Appearance).ShowDialog<ImportAnswer>(owner));
    }

    private void OnSignInClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel page && sender is Button { DataContext: SignInLink link }) page.RequestConnection(link.ConnectionId);
    }

    private async void OnVersionButtonClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel page || TopLevel.GetTopLevel(this) is not Window owner) return;
        await page.HostUpdate.PressAsync(question => new ConfirmDialog(question, page.Appearance).ShowDialog<bool>(owner));
    }

    private async void OnAllowPluginFilesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel page || sender is not ToggleSwitch toggle || TopLevel.GetTopLevel(this) is not Window owner) return;
        await page.SetAllowPluginFilesAsync(toggle.IsChecked == true, question => new ConfirmDialog(question, page.Appearance).ShowDialog<bool>(owner));
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e) => _page?.OpenRemoval();

    private void OnManualStepsClick(object? sender, RoutedEventArgs e) => _page?.OpenManualSteps();

    // 存不進去時 SettingOption 維持存好的值，但是選項已經自己勾起來了。綁定不會把同樣的值再送一次，所以要在這裡改回去。
    // 等勾選全部改完再改，不然同一組的其他選項會又被取消
    private void OnOptionChanged(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        foreach (var option in this.GetVisualDescendants().OfType<ToggleButton>())
        {
            if (option.DataContext is SettingOption setting && option.IsChecked != setting.IsSelected)
                option.SetCurrentValue(ToggleButton.IsCheckedProperty, setting.IsSelected);
        }
    });
}
