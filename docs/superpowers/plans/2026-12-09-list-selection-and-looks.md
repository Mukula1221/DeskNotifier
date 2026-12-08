# 批次刪除、下拉選單、主題色、常駐圖示選單 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 通知清單可以勾選好幾則一起處理；下拉選單的字靠左；主題色沒有重複的藍；常駐圖示的選單跟著主程式的外觀。

**Architecture:** DeskKit 改共用的部分（表單下拉選單、紫色、選單樣式、常駐圖示選單套外觀）。主程式改設定畫面、常駐圖示、通知中心的批次方法、通知清單的勾選。

**Tech Stack:** .NET 10、Avalonia 12.2.1、xUnit v3、Avalonia.Headless。

**Spec:** `docs/superpowers/specs/2026-12-09-list-selection-and-looks-design.md`

## Global Constraints

- 分支：deskkit、desk-notifier 都在 `feature/list-selection-and-looks`，做完快轉合回 `main`。
- 主程式版本維持 0.5.0，CHANGELOG 寫在 0.5.0 底下。
- 畫面文字照設計文件，不加說明文字。
- 不碰使用者真的 `DeskNotifier` 登記，測試只用暫存資料夾。

## Review Focus

1. 勾選之後改搜尋：看不到的那幾則不能被刪。
2. 確認視窗開著時，插件說某一則在來源被刪掉：只刪還在回收桶的。
3. 兩千則全選刪除：只寫一次檔案、只通知畫面一次。
4. 復原批次刪除：只移回這一批，不動回收桶裡其他的。
5. 常駐圖示選單以外的視窗（確認視窗、主視窗）不能被選單的外觀處理動到。

---

### Task 1: 下拉選單的字靠左（deskkit）

**Files:** Modify `deskkit/src/DeskKit.UI/Forms/FormView.axaml`；Test `deskkit/tests/DeskKit.UI.Tests/FormViewTests.cs`

- [ ] 測試 `Choice_InAWideForm_ShowsTheSelectedTextOnTheLeft`：表單放在 1400 寬的視窗，選一個選項，收起來的選單裡那段字的左邊離選單左邊不超過 40；字很長時只有一行（高度和一行字一樣）。
- [ ] 跑測試，看到失敗（字在中間）。
- [ ] `ChoiceBox` 加 `SelectionBoxItemTemplate`：`TextBlock` 一行、`TextTrimming="CharacterEllipsis"`、不限寬度。`ItemTemplate` 的 `TextBlock` 加 `HorizontalAlignment="Left"`。
- [ ] 跑 deskkit 全部測試，commit。

### Task 2: DeskKit 加紫色（deskkit）

**Files:** Modify `deskkit/src/DeskKit.Core/Look/Appearance.cs`、`deskkit/src/DeskKit.UI/Look/Palette.cs`、`deskkit/CHANGELOG.md`；Test `deskkit/tests/DeskKit.UI.Tests/PaletteTests.cs`

- [ ] `Colors_AreTheOnesInTheDesign` 加兩筆：淺色 `Purple` → `... #744DA9 #F3EEFB`，深色 → `... #C5A3F5 #2E1A47`。`EveryCombination_IsReadable`、`Ok_IsVisibleAsAnIcon`、`Problem_DoesNotLookLikeAnotherColor` 自動涵蓋新的列舉值。
- [ ] 跑測試，看到編譯失敗（沒有 `Purple`）。
- [ ] `AccentColor` 加 `Purple`（放在最後，舊的數值不變），`Palette.Get` 加兩組顏色。
- [ ] 跑 deskkit 全部測試，CHANGELOG 加一行，commit。

### Task 3: 選單樣式和常駐圖示選單套外觀（deskkit）

**Files:** Modify `deskkit/src/DeskKit.UI/Look/Styles.axaml`；Create `deskkit/src/DeskKit.UI/Look/TrayMenuLook.cs`；Modify `deskkit/src/DeskKit.UI/README.md`、`deskkit/CHANGELOG.md`；Test `deskkit/tests/DeskKit.UI.Tests/TrayMenuLookTests.cs`

**Interfaces:**
- Produces: `public static class TrayMenuLook { public static IDisposable Follow(Func<Appearance> appearance); }`。回傳的物件 Dispose 後不再處理。

- [ ] 測試：
  - `Follow_GivesAMenuWindowTheCurrentLook`：開一個內容是 `MenuFlyoutPresenter` 的無框視窗，打開後視窗有 `deskkit` class，`RequestedThemeVariant` 照外觀，資源裡有 `DeskKitCardBrush`。
  - `Follow_LeavesOtherWindowsAlone`：內容不是選單的視窗、已經有 `deskkit` 的視窗都不動。
  - `Follow_Dispose_Stops`。
  - `Menu_LooksLikeWindows11`：deskkit 視窗裡的 `MenuFlyoutPresenter` 底色是卡片色、圓角 8、四周 4；`MenuItem` 圓角 4、左右內距 12；滑鼠移過去的底色是 `DeskKitSubtleHoverBrush`。
- [ ] 跑測試，看到失敗。
- [ ] 先用測試印出 Fluent `MenuItem` 樣板裡的名稱，再寫 `:is(Window).deskkit MenuFlyoutPresenter`、`MenuItem`、`Separator` 的樣式。
- [ ] 寫 `TrayMenuLook.Follow`：`Window.WindowOpenedEvent` 的 class handler，條件是視窗沒有 `deskkit`、`Content` 是 `MenuFlyoutPresenter`，就 `new LookManager(window).Apply(appearance())`。
- [ ] 跑 deskkit 全部測試，README、CHANGELOG 補說明，commit。

### Task 4: 設定畫面的主題色（desk-notifier）

**Files:** Modify `src/DeskNotifier.App/ViewModels/SettingsViewModel.cs`、`src/DeskNotifier.App/Views/SettingsView.axaml`；Test `tests/DeskNotifier.App.Tests/SettingsViewTests.cs`

- [ ] 測試：選項文字改成 `["卡片", …, "跟著 Windows", "綠", "紫", "橘", …]`（規格改了，跟著改預期）。新測試 `Accent_Purple_IsSaved`、`Accent_FollowWindows_IsAChipWithADot`（「跟著 Windows」是 `chip`，裡面的圓點用 `DeskKitSwatchSystemBrush`）、`Accent_OldBlue_SelectsNothing`。
- [ ] 跑測試，看到失敗。
- [ ] `Accents` 改成 跟著 Windows、綠、紫、橘。畫面上「跟著 Windows」用 `RadioButton.chip`，內容是圓點加文字。
- [ ] 跑 App 測試，commit。

### Task 5: 常駐圖示的選單（desk-notifier）

**Files:** Modify `src/DeskNotifier.App/Tray.cs`、`src/DeskNotifier.App/App.axaml.cs`；Test `tests/DeskNotifier.App.Tests/TrayTests.cs`

**Interfaces:**
- Consumes: `TrayMenuLook.Follow`（Task 3）。
- Produces: `Tray.UseColors(Color text, Color accent)`：重畫三個圖示。

- [ ] 測試：選單是「打開」、分隔線、「結束」；有新版時是「打開」「重新啟動並更新到 0.5.1」、分隔線、「結束」；每一項都有圖示；`UseColors` 之後圖示換新。
- [ ] 跑測試，看到失敗。
- [ ] `Tray` 加分隔線、圖示（16 顯示、32 像素畫），`UseColors`。`App` 啟動時呼叫 `TrayMenuLook.Follow(() => 設定裡的外觀)`，外觀或 Windows 主題色變了就 `UseColors`。
- [ ] 跑 App 測試，commit。

### Task 6: 通知中心的批次方法（desk-notifier Core）

**Files:** Modify `src/DeskNotifier.Core/Notifications/NotificationStore.cs`、`NotificationCenter.cs`；Test `tests/DeskNotifier.Core.Tests/NotificationStoreTests.cs`、`NotificationCenterTests.cs`

**Interfaces:**
- Produces:
  - `NotificationStore.MoveToTrash(IReadOnlyCollection<StoredItem> items)` → `int`（移了幾則）。
  - `NotificationStore.Restore(IReadOnlyCollection<StoredItem> items)` → `int`。
  - `NotificationCenter.MoveToTrash(IReadOnlyCollection<StoredItem> items)` → `IReadOnlyList<StoredItem>`（真的移進去的，給「復原」用）。
  - `NotificationCenter.Restore(IReadOnlyCollection<StoredItem> items)` → `int`。
  - 永久刪除沿用 `NotificationCenter.EmptyTrash(IReadOnlyCollection<StoredItem>)`。

- [ ] 測試：一次移好幾則只寫一次檔、只觸發一次 `Changed`；已經在回收桶、找不到的略過；移進去的系統通知收回；`Restore` 只移回傳進去的那幾則，已讀未讀不變；回收桶滿了時這一批不會被自己擠掉。
- [ ] 跑測試，看到編譯失敗。
- [ ] 實作，和單則的 `MoveToTrash`、`Restore` 同一套規則（`TidyAt` 保留這一批）。
- [ ] 跑 Core 測試，commit。

### Task 7: 通知清單的勾選（desk-notifier App）

**Files:** Modify `src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`、`NotificationItemViewModel.cs`、`src/DeskNotifier.App/Views/NotificationsView.axaml`、`NotificationsView.axaml.cs`；Test `tests/DeskNotifier.App.Tests/NotificationsViewTests.Selection.cs`

**Interfaces:**
- `NotificationItemViewModel.IsSelected`（`bool`，可以設）。
- `NotificationsViewModel`：`SelectedCount`、`HasSelection`、`SelectionText`（「已選 3 則」）、`AllSelected`（`bool?`）、`Select(item, bool, bool extend)`、`SelectAll()`、`ClearSelection()`、`DeleteSelected()`、`RestoreSelected()`、`DeleteSelectedForeverAsync(confirm)`；事件 `MovedToTrash` 改成給一批（`IReadOnlyList<NotificationItemViewModel>`）。

- [ ] 測試（Headless，真的點畫面）：
  - `Select_ShowsTheBar_AndEveryCheckbox`、`SelectAll_SelectsOnlyWhatIsShown`、`ShiftClick_SelectsTheRange`。
  - `DeleteSelected_MovesThemToTrash_AndUndoBringsThemBack`、`DeleteSelected_CtrlZ`。
  - `Search_DropsHiddenSelection_SoTheyAreNotDeleted`、`ChangingPlace_ClearsSelection`、`VanishedItem_LeavesTheSelection`。
  - `Trash_RestoreSelected`、`Trash_DeleteSelectedForever_AsksWithTheCount`（取消、確認兩種）、`Trash_DeleteForever_OnlyWhatWasAsked`。
  - `Keyboard_CtrlA_Esc_Delete`、`Keyboard_TabReachesTheCheckbox`、`FocusAfterDeleteSelected_GoesToTheNextItem`。
  - `Checkbox_HasAName`：報讀程式念「選取」。
- [ ] 跑測試，看到失敗。
- [ ] 實作畫面和 ViewModel。
- [ ] 跑 App 全部測試，commit。

### Task 8: 文件、全測、打包、合併

**Files:** Modify `CHANGELOG.md`；Create `docs/list-selection-and-looks-acceptance.md`

- [ ] CHANGELOG 0.5.0 加四行。驗收文件寫可以在這台電腦用 `artifacts\app-win-0.5.0` 測的步驟。
- [ ] deskkit、desk-notifier 全部測試，0 失敗。
- [ ] 重新打包 `artifacts\app-win-0.5.0` 和 `artifacts\installer-0.5.0`。
- [ ] 兩個 repo 快轉合回 `main`，刪掉 `feature/list-selection-and-looks`。
