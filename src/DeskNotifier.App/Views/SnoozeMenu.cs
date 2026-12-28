using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.Views;

/// <summary>稍後提醒的選單：幾個時間選項，分隔線下面是「自訂…」。閱讀畫面的時鐘按鈕、清單選取列的「稍後提醒」和一則的右鍵選單共用。</summary>
internal static class SnoozeMenu
{
    // SnoozeTimes.Choices 最多五項
    private const int Slots = 5;

    /// <summary>把選項放進按鈕打開的選單，每次打開都重算。</summary>
    /// <param name="menu">要放選項的選單，可以接著再加別的項目。</param>
    /// <param name="choices">打開選單時的選項。回傳 null 就不更新。</param>
    /// <param name="chosen">選了其中一個時間。</param>
    /// <param name="custom">選了「自訂…」。</param>
    public static void Fill(MenuFlyout menu, Func<IReadOnlyList<SnoozeChoice>?> choices, Action<SnoozeChoice> chosen, Action custom)
    {
        var refresh = Fill(menu.Items, choices, chosen, custom);
        menu.Opening += (_, _) => refresh();
    }

    /// <summary>
    /// 把選項放進選單，或選單項目的下一層。選單第一次打開之後再加的項目不會出現在選單上，所以先把位置都放好，打開時只換文字和顯示與否。
    /// </summary>
    /// <returns>打開之前要呼叫。開著畫面過了一段時間，「1 小時後」和「今天下班前」會變，所以每次都要重算。</returns>
    public static Action Fill(ItemCollection target, Func<IReadOnlyList<SnoozeChoice>?> choices, Action<SnoozeChoice> chosen, Action custom)
    {
        List<MenuItem> items = [];
        for (var i = 0; i < Slots; i++)
        {
            var item = new MenuItem();
            item.Click += (_, _) =>
            {
                if (item.Tag is SnoozeChoice choice) chosen(choice);
            };
            items.Add(item);
            target.Add(item);
        }

        var customItem = new MenuItem { Header = "自訂…" };
        customItem.Click += (_, _) => custom();
        target.Add(new Separator());
        target.Add(customItem);
        return () =>
        {
            if (choices() is { } now) Show(items, now);
        };
    }

    private static void Show(List<MenuItem> items, IReadOnlyList<SnoozeChoice> choices)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var choice = i < choices.Count ? choices[i] : null;
            item.IsVisible = choice is not null;
            item.Tag = choice;
            if (choice is null) continue;

            item.Header = ChoiceHeader(choice);
            AutomationProperties.SetName(item, $"{choice.Name} {choice.TimeText}");
        }
    }

    // 左邊是名稱，右邊用淡一點的字寫時間
    private static Grid ChoiceHeader(SnoozeChoice choice)
    {
        var time = new TextBlock { Text = choice.TimeText, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        time.Classes.Add("caption");
        Grid.SetColumn(time, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new TextBlock { Text = choice.Name }, time } };
    }
}
