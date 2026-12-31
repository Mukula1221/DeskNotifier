using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>一行一個雜湊碼，旁邊的按鈕複製整串。附件清單和放大的畫面都用。</summary>
internal sealed partial class ChecksumList : UserControl
{
    /// <summary><see cref="Rows"/> 的屬性。</summary>
    public static readonly StyledProperty<IReadOnlyList<ChecksumRow>?> RowsProperty = AvaloniaProperty.Register<ChecksumList, IReadOnlyList<ChecksumRow>?>(nameof(Rows));

    private static readonly TimeSpan CopiedTime = TimeSpan.FromSeconds(1.5);

    public ChecksumList() => InitializeComponent();

    /// <summary>要列的雜湊碼。</summary>
    public IReadOnlyList<ChecksumRow>? Rows
    {
        get => GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    // 複製好之後圖示換成勾勾一下，看得出有複製到
    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChecksumRow checksum } button || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        await clipboard.SetTextAsync(checksum.Value);
        button.Classes.Add("copied");
        DispatcherTimer.RunOnce(() => button.Classes.Remove("copied"), CopiedTime);
    }
}
