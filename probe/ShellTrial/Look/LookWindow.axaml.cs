using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;

namespace DeskNotifier.Trial.Look;

public partial class LookWindow : Window
{
    private static readonly LookOptions Defaults = new(LookStyle.Cards, ColorMode.System, AccentColor.Teal, GroupBySource: false);

    private readonly List<(RadioButton Chip, Func<LookOptions, bool> IsCurrent)> _chips = [];
    private List<SampleNotification> _unseen = [.. SampleNotifications.Create()];

    public LookWindow()
    {
        InitializeComponent();
        AddChoices(StyleChoices, o => o.Style, (o, v) => o with { Style = v },
            (LookStyle.Cards, "卡片"), (LookStyle.Lines, "簡潔"), (LookStyle.Compact, "緊湊"));
        AddChoices(ModeChoices, o => o.Mode, (o, v) => o with { Mode = v },
            (ColorMode.System, "跟著系統"), (ColorMode.Light, "淺色"), (ColorMode.Dark, "深色"));
        AddChoices(AccentChoices, o => o.Accent, (o, v) => o with { Accent = v },
            (AccentColor.Teal, "綠"), (AccentColor.Blue, "藍"), (AccentColor.Coral, "橘"));
        AddChoices(GroupChoices, o => o.GroupBySource, (o, v) => o with { GroupBySource = v },
            (false, "依時間"), (true, "依來源"));

        ActualThemeVariantChanged += (_, _) => ApplyColors();
        Apply(Defaults);
    }

    public LookOptions Options { get; private set; } = Defaults;

    public PaletteColors Colors { get; private set; } = Palette.Get(dark: false, AccentColor.Teal);

    public IReadOnlyList<SampleGroup> Groups { get; private set; } = [];

    public void Apply(LookOptions options)
    {
        Options = options;
        RequestedThemeVariant = options.Mode switch
        {
            ColorMode.Light => ThemeVariant.Light,
            ColorMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        foreach (var style in Enum.GetValues<LookStyle>())
        {
            Classes.Set(style.ToString().ToLowerInvariant(), style == options.Style);
        }

        foreach (var (chip, isCurrent) in _chips)
        {
            chip.IsChecked = isCurrent(options);
        }

        ApplyColors();
        ShowNotifications();
    }

    private void ApplyColors()
    {
        Colors = Palette.Get(ActualThemeVariant == ThemeVariant.Dark, Options.Accent);
        SetBrush("BackgroundBrush", Colors.Background);
        SetBrush("PanelBrush", Colors.Panel);
        SetBrush("CardBrush", Colors.Card);
        SetBrush("TextBrush", Colors.Text);
        SetBrush("SubtleBrush", Colors.Subtle);
        SetBrush("LineBrush", Colors.Line);
        SetBrush("AccentBrush", Colors.Accent);
        SetBrush("AccentBackgroundBrush", Colors.AccentBackground);
    }

    private void SetBrush(string key, Color color) => Resources[key] = new SolidColorBrush(color);

    private void ShowNotifications()
    {
        Groups =
        [
            .. _unseen.GroupBy(n => Options.GroupBySource ? n.Source : n.Day)
                .Select(g => new SampleGroup(g.Key, [.. g])),
        ];
        GroupList.ItemsSource = Groups;
        Heading.Text = _unseen.Count > 0 ? $"{_unseen.Count} 則還沒看" : "都看完了";
        SeenButton.Content = _unseen.Count > 0 ? "全部看過了" : "放回範例通知";
    }

    private void OnSeenButtonClick(object? sender, RoutedEventArgs e)
    {
        _unseen = _unseen.Count > 0 ? [] : [.. SampleNotifications.Create()];
        ShowNotifications();
    }

    private void OnItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SampleNotification item })
        {
            _unseen.Remove(item);
            ShowNotifications();
        }
    }

    private void AddChoices<T>(
        Panel panel, Func<LookOptions, T> read, Func<LookOptions, T, LookOptions> change, params (T Value, string Text)[] choices)
    {
        foreach (var (value, text) in choices)
        {
            var chip = new RadioButton
            {
                Content = text,
                GroupName = panel.Name,
                Theme = (ControlTheme)Resources["Chip"]!,
            };
            chip.IsCheckedChanged += (_, _) =>
            {
                // Apply 也會改 IsChecked，值沒變就不再呼叫，不然會一直互相觸發
                if (chip.IsChecked == true && !Equals(read(Options), value))
                {
                    Apply(change(Options, value));
                }
            };
            panel.Children.Add(chip);
            _chips.Add((chip, options => Equals(read(options), value)));
        }
    }
}
