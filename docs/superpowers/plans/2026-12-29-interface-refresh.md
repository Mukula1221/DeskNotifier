# 介面改版實作計畫

用 `superpowers:executing-plans` 在主對話一個任務一個任務做，每個任務先寫會失敗的測試。

**目標：** 照 `docs/superpowers/specs/2026-12-29-interface-refresh-design.md` 改清單、閱讀畫面、插件畫面、右鍵選單和控制項。

**做法：** 共用的樣子放 DeskKit（輸入框、圓點選項、日期欄、選單、側邊選單的標籤、內文粗體、替外來顏色配色），Desk Notifier 的版面放主程式。兩個 repo 都在 `feature/interface-refresh`，從 `feature/smooth-look` 開。

## 全部任務都要守的

- 文字和圖示對比至少 4.5，輸入框的底線、焦點外框至少 3。
- 只用鍵盤做得到滑鼠做得到的事。
- 畫面上不寫 Windows。公開的 repo 不寫公司、帳號、本機路徑。
- 三種風格、明暗都要看過。`motion` 關掉時不動。

## 容易出錯的情況

每一條都有測試，寫在後面括號的任務裡。

1. 視窗最窄、標題很長時滑鼠移過去，字跑到按鈕底下（任務 5）。
2. 插件給的顏色很淺、很深或沒有給，圖示看不清楚（任務 3、5）。
3. 新通知進來或刪掉第一則，卡片的圓角留在錯的那一則（任務 5）。
4. 右鍵選單開著時那一則不見了，按下去動到別則（任務 9）。
5. 粗體字裡有 emoji 或英文，拆開之後顯示錯或複製出來的字變了（任務 1）。

## DeskKit

### 任務 1：內文的粗體

- 新增 `src/DeskKit.UI/EvenText.cs`：`internal static void Draw(DrawingContext context, TextLayout layout, Point origin, double scaling)`，每一段自己決定要不要當成圖形畫。`EvenTextBlock` 改用它。
- `LinkText.cs`：一段裡粗細不只一種時，把中文、日文、韓文的字拆成自己的 `Run`，照那一段的粗細指定找到的字型。有粗體時用 `EvenText` 畫。
- 測試 `LinkTextTests.cs`：粗體在開頭、中間、結尾時，每一段的墨水量和單獨畫那一段一樣。`SelectedText` 和原文一樣。連結的位置不變。

### 任務 2：輸入框、圓點選項、日期欄、選單

- `LookResources.cs`：輸入框和下拉選單的框改成「四周淡、底下深」的筆刷。加 `RadioButton*`、`CalendarDatePicker*`、`CalendarView*`、`MenuFlyoutPresenter*` 的顏色。
- `Styles.axaml`：`TextBox:focus-visible` 畫一整圈。沒有 class 的 `RadioButton` 焦點外框和 `CheckBox` 一樣。選單不能按的項目圖示變淡。
- `GalleryWindow.axaml` 加 `RadioButton`、`CalendarDatePicker`，原本檢查每種外觀的測試就會一起檢查。`InputControls_HaveAVisibleEdge` 改成看輸入框底下那條線，其他控制項照舊看左邊。

### 任務 3：替外來的顏色配色

- `Palette.cs`：`public static PaletteColors WithAccent(PaletteColors colors, Color accent)`，和系統主題色用同一套算法。
- 測試 `PaletteTests.cs`：黃、黑、白、五個插件的顏色，深淺色都在 4.5 以上。

### 任務 4：側邊選單的標籤

- `SideNavItem.cs`：`public bool HighlightsCount { get; init; }`。`SideNav.cs` 把數字包進 `Border.count`。`Styles.axaml` 的標籤樣式和線條粗細。
- 測試 `SideNavTests.cs`：標籤的底色、字色，沒有數字時不佔位置。

## Desk Notifier

### 任務 5：通知清單

- `NotificationItemViewModel`：`IsFirst`、`IsLast`、`TileBrush`、`CanOpenInBrowser`、`OpenInBrowserCommand`。
- 新增 `Views/LineIcon.cs`：24x24 的線條圖示，顏色跟著文字。`App.axaml` 加 `OpenIcon`、`SearchIcon`、`MarkAllIcon`。
- `NotificationsView.axaml`、`.axaml.cs`：照設計第 1 節。
- 測試 `NotificationsViewTests.Rows.cs`：設計「測試」的前三條，加上滑過、點過、鍵盤三種樣子。

### 任務 6：捲軸和左側選單的寬度

- `NotificationsView`、`SettingsView`、`PluginsView`、`ReadingView` 的捲軸位置。`MainWindow` 的 `NavPane` 寬度和 `MinWidth`，`AllNotificationsNav` 的 `HighlightsCount`。
- 測試：每個畫面的捲軸左邊都在卡片右邊的外面。原本量選單寬度的測試照舊。

### 任務 7：閱讀畫面和過渡

- `ReadingViewModel`：`SourceName`、`TimeText` 每分鐘更新。`ReadingView.axaml` 照設計第 4 節。
- `NotificationsView.axaml.cs`：打開和返回的過渡。
- 測試：標頭的順序和字級、一行最寬 720、打開和返回各動一次、從設定回來不動兩次。

### 任務 8：插件畫面

- `PluginItemViewModel`：`StatusLabel`、`IconBrush`、`TileBrush`。`PluginDetailViewModel`：`ShowsSave`、`ShowsDiscard`、圖示顏色。`PluginsView.axaml` 照設計第 5 節。
- 測試：狀態寫在名稱下面、有問題是錯誤色、沒改過沒有「儲存」。

### 任務 9：右鍵選單

- 新增 `Views/NotificationsView.Menu.cs`。`SnoozeMenu.Fill` 改成也能放進選單的下一層。
- 測試 `NotificationsViewTests.Menu.cs`：設計第 6 節的表每一列、勾選的幾則、鍵盤打開、開著時那一則不見。

### 任務 10：收尾

- 真的視窗逐項看，量捲動和切換的時間。
- 相關設計文件、README、CHANGELOG、驗收步驟、`docs/design` 的兩張圖。版本 0.9.0 和 1.3.0。
- 兩個 repo 全部測試、打包、範例、`DeskNotifier.Release -- check`。
