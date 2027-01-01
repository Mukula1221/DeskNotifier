# 左側欄分群組、收合和重新整理 實作計畫

設計：[2027-01-02-sidebar-groups-design.md](../specs/2027-01-02-sidebar-groups-design.md)。兩個 repo 都在 `feature/side-nav-groups` 分支做，在主對話照順序執行，不推送。每個 Task 先寫會失敗的測試，做完跑那個專案的測試，再 commit。

做出來的東西：`deskkit` 的左側欄元件 `SideNav`（0.14.0）會分區塊、分群組、收合、拖拉。`desk-notifier`（1.12.0）用它組出新的左側欄，記住使用者的排法，並加上重新整理。

## 全部 Task 都要遵守

- 畫面文字照設計文件，不寫 Windows。顏色和間距用 DeskKit 現有的資源。
- 動畫只在視窗有 class `motion` 時跑。時間：寬度 250、群組收合 250、小視窗打開 167、關掉 83、讓位 167 毫秒。
- 寬度：收合 52、最窄 180、最寬 400、預設 224、拉到 130 以下變成收合。
- 舊的設定檔讀得進來，缺的項目用預設值。壞掉的內容略過，不能讓程式打不開。
- 每一種拖拉都有鍵盤做得到的方式。

## 容易漏掉的情況

- 排法裡有已經移除的連線、同一組連線出現兩次、群組是空的。
- 搬動時選到的那一列正好被搬走：右邊顯示的內容不能跳到別的地方。
- 小視窗開著時，群組的內容、數字或整個群組被改掉。
- 收合、展開的動畫跑到一半又按一次。
- 重新整理按到一半，連線斷了、插件停用或程式結束。

## DeskKit

### Task 1：區塊、群組、收合、寬度

檔案：`src/DeskKit.UI/SideNavItem.cs`、`SideNav.cs`（列和選取）、`SideNav.Row.cs`（一列）、`SideNav.Pane.cs`（收合和寬度）、`Look/Styles.axaml`。測試 `SideNavTests.cs`、`SideNavPaneTests.cs`。

- `SideNavItem`：加 `Area`（`SideNavArea.Top`／`Middle`／`Bottom`，預設 `Middle`）、`IsGroup`。拿掉 `StartsGroup`，區塊之間的線自己畫。`Children` 只有群組會畫。
- `SideNav`：加 `IsCollapsed`、`PaneWidth`、`WidthLimit`，都可以雙向綁定。自己管寬度，外面不用再設。
- 只有中間的區塊會捲動。群組後面接著不在群組裡的列時，中間畫一條線。
- `SideNav` 不再自己改 `SelectedItem`。選到的列看不到時，由它的群組顯示選取。
- 群組：點名稱是選取，點箭頭是收合。數字只在收合時顯示。

### Task 2：群組小視窗

檔案：`SideNav.Flyout.cs`。測試 `SideNavFlyoutTests.cs`。

- 左側欄收合時，點群組的圖示打開。第一列是群組，底下是每一列。選了就關掉，觸發 `ItemInvoked`。
- 點外面、Esc、← 、再點一次、視窗變大小、左側欄展開都會關掉。Esc 和 ← 把焦點放回圖示。
- 一次只有一個。內容跟著 `Children` 變，空了就關掉。

### Task 3：拖拉、改名、選單

檔案：`SideNav.Drag.cs`、`SideNav.Pick.cs`、`SideNav.Rename.cs`、`SideNav.Menu.cs`。測試 `SideNavDragTests.cs`、`SideNavPickTests.cs`。

- 事件 `Dropped`：`SideNavDrop(Items, Target, Place)`，`Place` 是 `Before`／`After`／`Into`（群組裡的最後）。元件不改資料，由程式決定。
- `PickedItems`、`ClearPicked`：按 Ctrl 或 Shift 選起來的插件。
- `Rename(item)`：名稱變成輸入框，改好觸發 `Renamed(item, text)`。左側欄收合時在小視窗裡改。
- `MenuRequested(item, items, control, atPointer)`：右鍵、選單鍵、觸控長按後放開。

## 主程式

### Task 4：排法的規則

檔案：`src/DeskNotifier.Core/NavLayout.cs`、`AppSettings.cs`。測試 `NavLayoutTests.cs`。

- `NavGroup(Id, Name, Connections) { IsCollapsed }`，`AppSettings.NavGroups`、`NavOrder`、`SideNavWidth`、`IsSideNavCollapsed`。
- `NavLayout.Of(settings, connectionIds)` 整理出要畫的順序，壞掉的內容在這裡略過。
- `Move`、`NewGroup`、`AddTo`、`TakeOut`、`Rename`、`Dissolve`、`Shift(±1)`，都回傳新的 `NavLayout`，不改原本的。

### Task 5：左側欄和記住設定

檔案：`MainViewModel.cs`、`MainWindow.axaml(.cs)`、`ListPlace.cs`、`NotificationsViewModel.cs`。

- 上面四列、中間是插件和群組、下面兩列。`ListPlace.Group(id, name, connectionIds)` 顯示一組的通知。
- 搬動之後選取和右邊的內容不變。

### Task 6：右鍵選單

檔案：`MainWindow.Menu.cs`。項目照設計文件的表格，名稱和「插件」畫面的「…」一樣。

### Task 7：重新整理

檔案：SDK 的 `IPluginContext.cs`、`PollingNotifierPlugin.cs`，協定的 `Messages.cs`，`HostContext.cs`、`HostSession.cs`、`RemotePlugin.Connection.cs`、`PluginContext.cs`、`PluginManager.Refresh.cs`，畫面 `RefreshViewModel.cs`、`NotificationsView.axaml`。

- `IPluginContext.RefreshRequests` 收到要求，查完呼叫 `RefreshFinished()`。沒有讀這個通道的插件（Mattermost）當成馬上查完。
- `PluginManager.RefreshAsync(connectionIds)` 回傳每一組的結果：查過了、連不上、沒有在執行。查完不到 5 秒的不再送。最多等 1 分鐘。

### Task 8：視窗大小和位置

檔案：`WindowPlace.cs`（Core，算位置）、`MainWindow.axaml.cs`。預設 1100×720，記住上次的大小、位置和最大化。螢幕不見了就放回主要螢幕的中間。

### Task 9：匯出匯入和文件

- 群組和順序跟著匯出匯入。舊的檔案沒有時，留著現在的。
- `CHANGELOG.md`、`README.md` 和截圖、`docs/writing-plugins.md`、驗收清單 `docs/sidebar-groups-acceptance.md`。DeskKit 的 `CHANGELOG.md`、`README.md`。

### Task 10：驗收

三個 repo 的完整測試。用真的視窗走一遍，拍各種大小、深淺色、三種樣式。看過整個分支的改動。打包試用版。
