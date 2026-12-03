using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DeskNotifier.Trial;

public sealed class StartWindow : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };

    public StartWindow(IReadOnlyList<(string Text, Action Run)> actions)
    {
        Title = "Desk Notifier 測試";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        FontSize = 14;
        FontFamily = new FontFamily("Microsoft JhengHei UI, PingFang TC");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var (text, run) in actions)
        {
            var button = new Button { Content = text };
            button.Click += (_, _) => run();
            buttons.Children.Add(button);
        }

        var iconPlace = OperatingSystem.IsMacOS()
            ? "圖示在螢幕上方的選單列。"
            : "圖示在螢幕右下角，Windows 通常會把它收進「^」裡面。想一直看到它，可以從「^」裡拖到工作列上。";
        Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = $"程式已經在執行。{iconPlace}", TextWrapping = TextWrapping.Wrap },
                buttons,
                _status,
                new TextBlock
                {
                    Text = "關掉這個視窗後，程式會繼續在背景執行。要完全關閉，請按「結束」。",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                },
            },
        };

        Closing += (_, e) =>
        {
            // 按視窗的 X 只是收起來，跟正式版一樣繼續常駐
            if (e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    public void ShowStatus(string text) => _status.Text = text;
}
