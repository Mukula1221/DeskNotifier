# 一個插件設定多組連線 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 同一個插件可以新增、移除好幾組連線，每組各自收通知。

**Architecture:** `PluginManager` 改成每組存起來的連線一個 `PluginEntry`，加上新增和移除一組連線的方法。匯入設定接受同一個插件的多組連線。「插件」畫面的「更多操作」選單加兩項。

**Tech Stack:** .NET 10、Avalonia 12、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-10-multiple-connections-design.md`

## Global Constraints

- 新連線的識別碼：`Guid.NewGuid().ToString("N")`，32 個小寫十六進位字。
- 新連線的名稱：「插件名稱 2」，已經有同名的就用下一個數字。
- 選單文字：「新增一組連線」、「移除這組連線…」。
- 確認視窗：標題「要移除「{名稱}」這組連線嗎？」，內文「這組連線的設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件和其他連線不受影響。」，按鈕「移除」。
- 版本 0.9.0。

## Review Focus

1. 移除預設的那組（識別碼等於插件識別碼），留下新增的那組：重新啟動後不能又多出預設的那組。
2. 設定檔裡有一組連線，插件沒有載入：不建 `PluginEntry`，也不能當掉。
3. 新增的連線還沒存就重新啟動：那一列還在，停用。
4. 移除一組連線時，另一組正在執行：不能被停掉，通知和密碼不能被刪。
5. 匯入的檔案裡有同一個插件的兩組連線，其中一組的識別碼和別的插件一樣：照現在的規則，換插件時當成新的設定。

---

### Task 1: `PluginManager` 的多組連線

**Files:**
- Modify: `src/DeskNotifier.Core/Plugins/PluginManager.cs`（載入、新增、移除、重新載入）
- Modify: `src/DeskNotifier.Core/AppSettings.cs`（`ConnectionId` 的說明）
- Test: `tests/DeskNotifier.Core.Tests/PluginManagerTests.cs`

**Interfaces:**
- Produces: `Task<string> AddConnectionAsync(string pluginId)` 回傳新連線的識別碼；`Task<bool> ForgetConnectionAsync(string connectionId)` 密碼全部刪掉是 true。

- [ ] **Step 1: 寫失敗的測試**
  - `AddConnectionAsync_AddsADisabledConnection_NamedAfterThePlugin`：識別碼符合 `^[0-9a-f]{32}$`；兩個 entry；新的叫「筆記 2」、停用；設定檔有這組，`IsEnabled` 是 false。
  - `AddConnectionAsync_PicksTheNextFreeName`：「筆記 2」「筆記 3」；移除「筆記 2」後再加一組是「筆記 2」。
  - `AddedConnections_RunSeparately_WithTheirOwnPasswords`：兩組都存密碼並啟用；各自送一則通知；通知的 `ConnectionId` 和密碼名稱各是各的。
  - `AddedConnection_IsLoadedAgain_AfterARestart`：新增後不存就重新建 `PluginManager`，還是兩組，新的停用。
  - `ForgetConnectionAsync_DeletesOnlyThatConnection`：另一組的執行沒被取消，設定、密碼、通知都還在。
  - `ForgetConnectionAsync_RefusesTheLastConnection`：丟 `InvalidOperationException`，什麼都沒變。
  - `ForgetConnectionAsync_DefaultConnection_DoesNotComeBack`：移除識別碼是 `note` 的那組，重新建 `PluginManager` 後只剩新增的那組。
  - `StoredConnectionOfAPluginNotLoaded_IsIgnored`。
  - `ReloadAsync_AddsConnectionsThatAppearedInTheSettings`：設定檔多一組啟用的連線，`ReloadAsync` 後多一個 entry 並開始執行。
  - `AddConnectionAsync_UnknownOrRemovingPlugin_Throws`：不認得是 `ArgumentException`，排定移除是 `InvalidOperationException`。
- [ ] **Step 2: 跑測試，確認失敗**：`dotnet test --project tests/DeskNotifier.Core.Tests`。Expected：編譯失敗，沒有 `AddConnectionAsync`。
- [ ] **Step 3: 實作**
  - `LoadAll` 和 `ReloadAsync` 共用 `EntriesFor(InspectedPlugin, problem)`：設定檔裡屬於這個插件的連線各一個 entry，沒有的話一個識別碼等於插件識別碼的 entry。
  - `AddConnectionAsync` 在 `_busy` 裡存設定再加 entry。`ForgetConnectionAsync` 照 `ForgetPluginAsync` 的順序：記成移除中、停下來、存設定、刪密碼、刪 checkpoint、忘掉通知，最後拿掉 entry。
- [ ] **Step 4: 跑測試，確認通過**：同上。Expected：全部通過。
- [ ] **Step 5: commit**

### Task 2: 匯入同一個插件的多組連線

**Files:**
- Modify: `src/DeskNotifier.Core/Transfer/SettingsTransfer.cs`（`Plan`）
- Test: `tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs`

- [ ] **Step 1: 寫失敗的測試** `Import_EveryConnectionOfAnInstalledPlugin`：檔案裡 `note` 和另一組 `note` 插件的連線，匯入後設定檔兩組都在，`PluginManager` 有兩個 entry。
- [ ] **Step 2: 跑測試，確認失敗**：第二組被當成沒有安裝。
- [ ] **Step 3: 實作**：找不到同一個識別碼的 entry 時，用同一個插件的任一個 entry 取欄位。
- [ ] **Step 4: 跑測試，確認通過**
- [ ] **Step 5: commit**

### Task 3: 「插件」畫面的選單

**Files:**
- Modify: `src/DeskNotifier.App/ViewModels/PluginActions.cs`（兩個新項目什麼時候能用）
- Modify: `src/DeskNotifier.App/ViewModels/PluginDetailViewModel.cs`、`PluginItemViewModel.cs`（選單的狀態）
- Modify: `src/DeskNotifier.App/ViewModels/PluginsViewModel.Actions.cs`（新增、移除一組連線）
- Modify: `src/DeskNotifier.App/Views/PluginsView.axaml`、`PluginsView.axaml.cs`（兩個選單項目）
- Test: `tests/DeskNotifier.App.Tests/PluginActionsTests.cs`、`tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `AddConnectionAsync`、`ForgetConnectionAsync`。

- [ ] **Step 1: 寫失敗的測試**
  - `PluginActionsTests`：「新增一組連線」的原因順序和「啟用」一樣，沒有載入時是「插件沒有載入，不能新增連線」。「移除這組連線…」排定移除、還沒裝好、正在儲存時不能用。
  - `PluginsViewTests.AddConnection_AddsARow_AndSelectsIt`：按「新增一組連線」，左欄多「筆記 2」並選到它，右欄是它的設定。
  - `PluginsViewTests.RemoveConnection_OnlyWithTwoOrMore`：只有一組時選單沒有「移除這組連線…」；兩組時有，確認後那一列消失，選到剩下的那組。按取消什麼都不變。
- [ ] **Step 2: 跑測試，確認失敗**
- [ ] **Step 3: 實作**：照 `RemoveAsync` 的寫法，先等存檔做完、整頁擋住，結果的訊息顯示在右欄標題下面。
- [ ] **Step 4: 跑測試，確認通過**：`dotnet test --project tests/DeskNotifier.App.Tests`
- [ ] **Step 5: commit**

### Task 4: 0.9.0

**Files:**
- Modify: `Directory.Build.props`（`Version` 0.9.0）、`CHANGELOG.md`、`docs/superpowers/plans/2026-12-09-roadmap.md`
- Create: `docs/multiple-connections-acceptance.md`

- [ ] **Step 1: 改版本號和文件**
- [ ] **Step 2: 跑全部測試和發布前檢查**：`dotnet test --solution DeskNotifier.slnx`、`dotnet run --project src/DeskNotifier.Release -- check --tag v0.9.0`。Expected：0 個失敗，檢查通過。
- [ ] **Step 3: commit，合回 main**
