using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;
using DeskNotifier.Core;

namespace DeskNotifier.App.Views;

// 在左側選單的插件或群組上按右鍵、選單鍵、Shift+F10 或用手指長按的選單
internal sealed partial class MainWindow
{
    private void OnNavMenuRequested(object? sender, SideNavMenuRequest request)
    {
        // 每次打開都重做一份，「移到群組」底下有哪些群組每次都不一樣
        var menu = new MenuFlyout();
        if (request.Items.Count > 1) AddPickedItems(menu, request.Items);
        else if (request.Item.IsGroup) AddGroupItems(menu, request.Item);
        else if (ViewModel.PluginOf(request.Item) is { } plugin) AddPluginItems(menu, request.Item, plugin);
        else return;

        menu.Placement = request.AtPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        menu.ShowAt(request.Row, showAtPointer: request.AtPointer);
    }

    // 按 Ctrl 或 Shift 選起來好幾個插件
    private void AddPickedItems(MenuFlyout menu, IReadOnlyList<SideNavItem> items)
    {
        Add(menu.Items, "組成群組", "AddIcon", () => MakeGroup(items));
        var others = ViewModel.NavGroups.Where(group => items.Any(item => ViewModel.GroupOf(item) != group)).ToList();
        if (others.Count > 0) AddGroups(Add(menu.Items, "移到群組", "FolderIcon", run: null), items, others);
    }

    private void AddPluginItems(MenuFlyout menu, SideNavItem item, PluginItemViewModel plugin)
    {
        if (plugin.Entry is not null) AddRefresh(menu, item);
        if (ViewModel.WebsiteOf(item) is not null) Add(menu.Items, "打開網頁", "OpenIcon", () => ViewModel.OpenWebsite(item));
        AddMarkAllRead(menu, item);
        if (plugin.Entry is { } entry)
        {
            Add(menu.Items, entry.MutesToasts ? "恢復跳通知" : "不跳通知", plugin.MuteIcon, async () => await ViewModel.ToggleMuteAsync(item))
                .IsEnabled = plugin.MuteState.IsEnabled;
        }

        // 還不知道連線的插件沒有識別碼可以記，不能搬
        if (item.CanDrag)
        {
            menu.Items.Add(new Separator());
            var home = ViewModel.GroupOf(item);
            var groups = Add(menu.Items, "移到群組", "FolderIcon", run: null);
            AddGroups(groups, [item], ViewModel.NavGroups.Where(g => g != home));
            if (groups.Items.Count > 0) groups.Items.Add(new Separator());
            Add(groups.Items, "新群組…", "AddIcon", () => MakeGroup([item]));
            if (home is not null) Add(menu.Items, "移出群組", "RestoreIcon", () => ViewModel.TakeOutOfGroup(item));
            AddShifts(menu, item);
        }

        menu.Items.Add(new Separator());
        Add(menu.Items, "插件設定", "GearIcon", () => ViewModel.ShowPlugin(plugin));
    }

    private void AddGroupItems(MenuFlyout menu, SideNavItem group)
    {
        AddRefresh(menu, group);
        AddMarkAllRead(menu, group);
        menu.Items.Add(new Separator());
        if (!ViewModel.IsSideNavCollapsed)
            Add(menu.Items, group.IsExpanded ? "收合" : "展開", group.IsExpanded ? "UpIcon" : "DownIcon", () => group.IsExpanded = !group.IsExpanded);
        Add(menu.Items, "改名", "RenameIcon", () => Nav.Rename(group, NavLayout.MaxNameLength));
        AddShifts(menu, group);
        menu.Items.Add(new Separator());
        Add(menu.Items, "解散群組", "CloseIcon", () => ViewModel.Dissolve(group));
    }

    // 「移到群組」底下的每一個群組
    private void AddGroups(MenuItem menu, IReadOnlyList<SideNavItem> items, IEnumerable<SideNavItem> groups)
    {
        foreach (var group in groups)
        {
            // 名稱是使用者取的。直接給字串的話，「_」會變成快速鍵的底線
            Add(menu.Items, "", "FolderIcon", () =>
            {
                ViewModel.AddToGroup(items, group);
                Nav.ClearPicked();
            }).Header = new TextBlock { Text = group.Text };
        }
    }

    private void AddRefresh(MenuFlyout menu, SideNavItem item) => Add(menu.Items, "重新整理", "RefreshIcon", () => ViewModel.Refresh(item));

    private void AddMarkAllRead(MenuFlyout menu, SideNavItem item) =>
        Add(menu.Items, "全部標成已讀", "MarkAllIcon", () => ViewModel.MarkAllRead(item)).IsEnabled = item.Count > 0;

    private void AddShifts(MenuFlyout menu, SideNavItem item)
    {
        Add(menu.Items, "上移", "MoveUpIcon", () => ViewModel.Shift(item, -1)).IsEnabled = ViewModel.CanShift(item, -1);
        Add(menu.Items, "下移", "MoveDownIcon", () => ViewModel.Shift(item, 1)).IsEnabled = ViewModel.CanShift(item, 1);
    }

    private MenuItem Add(ItemCollection target, string text, string icon, Action? run) => Add(target, text, NavIcon(icon), run);

    // run 是 null 的那一項只打開下一層
    private static MenuItem Add(ItemCollection target, string text, Geometry icon, Action? run)
    {
        var item = new MenuItem { Header = text, Icon = new LineIcon { Data = icon } };

        // 選單關掉時會把焦點放回原本那一列。等放回去之後再做，不然改名的輸入框馬上失去焦點就結束了
        if (run is not null) item.Click += (_, _) => Dispatcher.UIThread.Post(run, DispatcherPriority.Input);
        target.Add(item);
        return item;
    }

    // 組好之後直接打名稱。沒有打就是「新群組」
    private void MakeGroup(IReadOnlyList<SideNavItem> items)
    {
        var group = ViewModel.NewGroup(items);
        Nav.ClearPicked();
        if (group is not null) Nav.Rename(group, NavLayout.MaxNameLength);
    }
}
