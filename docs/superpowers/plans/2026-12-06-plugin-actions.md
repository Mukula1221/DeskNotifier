# 插件的「…」選單和移除插件 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 「插件」畫面右欄的插件操作收進「…」選單，項目不隱藏、反灰時說明原因，並能移除插件（檔案、設定、密碼、通知一起刪）。

**Architecture:**
- 移除分兩段。
  - 按確認時，先把「排定移除」記進 `plugins.json`，再停插件，再刪設定、密碼、通知。
  - 程式下次啟動時，`PluginInstaller.Prepare` 刪掉插件的資料夾。
- 畫面上每個操作能不能用、反灰原因是什麼，由一個純函式 `PluginActions` 算出來。畫面只負責綁定。

**Tech Stack:** C# / .NET 10、Avalonia 12.2.1（`MenuFlyout`、`ToolTip.ShowOnDisabled`）、CommunityToolkit.Mvvm、xunit.v3、Avalonia.Headless。

**Spec:** `docs/superpowers/specs/2026-12-06-plugin-actions-design.md`（主設計文件是 `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`）

## Global Constraints

- 畫面文字一字不改，照設計文件寫。本計畫列出的文字也一樣。
- 不做熱插拔，插件的檔案重新啟動才刪。不做「取消移除」。
- 只刪 `plugins` 底下這個插件的資料夾。刪之前確認路徑在 `plugins` 底下。資料夾是連結（junction 或 symbolic link）時只刪連結本身。
- 移除一個插件，不能動到別的插件的設定、密碼、通知或資料夾。
- `InstalledPlugin` 新加的欄位一定要有預設值。原因寫在那個 record 的說明裡：`JsonStore` 不替清單裡的項目補預設值。讀到 null 的清單當成空的。
- 選單用 Avalonia 內建的 `MenuFlyout`。「…」按鈕用現有的 `Button.flat.accent` 樣式。不新增自訂選單元件。
- 反灰的說明用 `ToolTip.Tip` 加 `ToolTip.ShowOnDisabled="True"`。`MenuItem` 上做不到時，改成把原因放在項目文字下面的第二行小字（`caption` 樣式）。
- 程式碼註解和文件用繁體中文，照 CLAUDE.md 的註解規則寫：只寫「為什麼」、反直覺的處理、陷阱。
- git 一律用 `git -c safe.directory=*`。commit 只 add 列出的檔案，訊息結尾加 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。deskkit 的改動在 deskkit repo 另外 commit。
- 跑測試：desk-notifier 用 `dotnet test DeskNotifier.slnx`，deskkit 用 `dotnet test DeskKit.slnx`。兩邊原本全過：deskkit 918 個（7 個略過），desk-notifier 986 個（1 個略過）。

## Review Focus

1. 手動放的資料夾是 junction 時移除：只刪 junction，junction 指到的資料夾和裡面的檔案都還在（Task 2）。
2. 排定移除後，沒按「重新啟動」就直接關掉程式：下次啟動照樣刪掉資料夾，插件不會再出現（Task 2）。
3. 排定移除後、重新啟動前，又裝了同一個插件，結果新版載入失敗：不能退回被移除的那一份，被移除那份的資料夾照樣刪（Task 2）。
4. 兩個插件的連線識別碼一個是另一個的開頭，例如 `demo` 和 `demo2`：移除 `demo` 不能刪到 `demo2` 的密碼（Task 1、Task 4）。
5. `plugins.json` 存不進去時按移除：設定、密碼、通知、資料夾都沒有被刪（Task 4）。

---

### Task 1: 密碼保管加上「刪掉某個開頭的全部密碼」

**Files:**
- Modify: `deskkit/src/DeskKit.Core/Secrets/ISecretStore.cs`
- Modify: `deskkit/src/DeskKit.Core/Secrets/MemorySecretStore.cs`
- Modify: `deskkit/src/DeskKit.Platform/WindowsSecretStore.cs`
- Modify: `deskkit/src/DeskKit.Platform/CredentialApi.cs`（加上 `CredEnumerateW`）
- Modify: deskkit 測試裡實作 `ISecretStore` 的假物件：`tests/DeskKit.Core.Tests/EncryptedFileTests.cs`（`FaultyStore`）、`tests/DeskKit.UI.Tests/ReadmeExamples/SettingsWindowTests.cs`（`LimitedSecretStore`）
- Modify: `deskkit/CHANGELOG.md`
- Test: `deskkit/tests/DeskKit.Core.Tests/SecretStoreTests.cs`、`deskkit/tests/DeskKit.Platform.Tests/WindowsSecretStoreTests.cs`
- Modify（desk-notifier，另外 commit）：`tests/DeskNotifier.Core.Tests/TestSecretStore.cs`、`tests/DeskNotifier.Core.Tests/NotificationStoreTests.cs`（`ForgetfulSecretStore`）、`tests/DeskNotifier.App.Tests/AppServicesTests.cs`（`ForgetfulSecretStore`）

**Interfaces:**
- Produces: `void ISecretStore.DeleteStartingWith(string prefix)`。
  - 刪掉名稱以 `prefix` 開頭的全部密碼，沒有的話不做事。
  - `prefix` 是 null 時丟 `ArgumentNullException`。
  - `prefix` 是空字串、含 `*` 或 NUL 時丟 `ArgumentException`。空字串會刪光全部，`*` 是 Windows 的萬用字元。
  - `MemorySecretStore` 比對時區分大小寫。`WindowsSecretStore` 照 Windows 的規則不分大小寫，要寫進它的說明。

- [ ] **Step 1: 寫失敗的測試**（`SecretStoreTests` 用 `MemorySecretStore`，`WindowsSecretStoreTests` 照檔案裡現有的假 `ICredentialApi` 寫法）

```csharp
[Fact] public void DeleteStartingWith_DeletesOnlyMatchingNames()
// 存 connection/demo/password@x、connection/demo/token@y、connection/demo2/password@x
// DeleteStartingWith("connection/demo/") 之後，前兩個 Read 是 null，connection/demo2/password@x 還在
[Fact] public void DeleteStartingWith_NothingMatches_DoesNothing()
[Fact] public void DeleteStartingWith_EmptyOrWildcard_Throws()   // "", "a*", "a\0" 都是 ArgumentException
[Fact] public void DeleteStartingWith_Null_Throws()              // ArgumentNullException
```

  `WindowsSecretStoreTests` 再加三個：

```csharp
[Fact] public void DeleteStartingWith_EnumeratesWithAppNamePrefixAndDeletesEach()
// 假 API 收到的 filter 是 "{appName}/connection/demo/*"。列出的每個 target 都呼叫 Delete
[Fact] public void DeleteStartingWith_NotFound_DoesNothing()      // 列舉回 1168
[Fact] public void DeleteStartingWith_EnumerateFails_ThrowsWin32Exception()  // 訊息裡沒有密碼
```

- [ ] **Step 2: 執行測試，確認會失敗**

  Run: `dotnet test DeskKit.slnx`
  Expected: 編譯失敗，`ISecretStore` 沒有 `DeleteStartingWith`。

- [ ] **Step 3: 加上 `DeleteStartingWith`**

  - `ICredentialApi` 加 `int Enumerate(string filter, out string[] targets)`。
  - `CredentialApi` 用 `CredEnumerateW` 加 `CredFree` 實作。
  - `WindowsSecretStore` 在同一個 `Gate` 裡先列舉，再逐筆 `Delete`。列舉出來的 target 已經含 `{appName}/`，直接交給 `_windows.Delete`。
  - 所有假物件都補上這個方法。

- [ ] **Step 4: 執行測試，確認通過**

  Run: `dotnet test DeskKit.slnx`
  Expected: 全部通過，數量比原本多 7 個。

- [ ] **Step 5: 在 deskkit commit**

```bash
git -c safe.directory=* -C ../deskkit add src/DeskKit.Core/Secrets/ISecretStore.cs src/DeskKit.Core/Secrets/MemorySecretStore.cs src/DeskKit.Platform/WindowsSecretStore.cs src/DeskKit.Platform/CredentialApi.cs tests/DeskKit.Core.Tests/SecretStoreTests.cs tests/DeskKit.Core.Tests/EncryptedFileTests.cs tests/DeskKit.Platform.Tests/WindowsSecretStoreTests.cs tests/DeskKit.UI.Tests/ReadmeExamples/SettingsWindowTests.cs CHANGELOG.md
git -c safe.directory=* -C ../deskkit commit -m "feat: 密碼保管可以刪掉某個開頭的全部密碼"
```

- [ ] **Step 6: 補 desk-notifier 的假物件，執行 `dotnet test DeskNotifier.slnx` 全過後 commit**，訊息 `test: 測試用的密碼保管補上 DeleteStartingWith`

---

### Task 2: `plugins.json` 記錄排定移除，啟動時刪資料夾

**Files:**
- Modify: `src/DeskNotifier.Core/Plugins/Packages/InstalledPlugins.cs`
- Modify: `src/DeskNotifier.Core/Plugins/Packages/PluginInstaller.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginInstallerTests.cs`

**Interfaces:**
- Produces，`InstalledPlugin` 加兩個欄位，都要有預設值：
  - `public bool IsRemoving { get; init; }`：已經排定移除。
  - `public IReadOnlyList<string> Discard { get; init; } = [];`：下次啟動要刪的資料夾名稱。
- Produces，`public sealed record PendingInstall(string Id, string Name, Version Version, string Folder, bool IsNew)`：
  - `Folder` 是排隊那一份的資料夾名稱。
  - `IsNew` 代表沒有現在用的那一份。
- Produces，`public sealed record PendingRemoval(string? Id, string Name)`。`Name` 整理過，可以直接顯示。
- Produces，`PluginInstaller` 加這些成員：
  - `public IReadOnlyList<PendingRemoval> Removals { get; }`：`IsRemoving` 的那幾筆，順序照 `plugins.json`。
  - `public bool IsListReady { get; }`：`plugins.json` 已經重建好，而且列得出放插件的資料夾。false 時不能移除。
  - `public RemoveMark MarkRemoved(string folder)`。`folder` 是那一筆的現在用或排隊那一份的資料夾名稱。
- Produces，`public enum RemoveMark { Removed, InstallCancelled }`。
- 異動：`Changed` 事件在 `Removals` 變了的時候也要觸發。

`MarkRemoved` 的行為：

| 那一筆的狀態 | 結果 |
|---|---|
| 只有排隊的新版（`Current` 是 null） | 當場刪掉排隊的資料夾，拿掉那一筆，回傳 `InstallCancelled` |
| 有現在用的那一份 | 排隊的新版當場刪掉。現在用的那一份放進 `Discard`，`Current`、`Pending` 設成 null，`IsRemoving = true`，回傳 `Removed` |

- 先存 `plugins.json`，存進去才刪排隊的資料夾。
- 存不進去，或 `IsListReady` 是 false：丟 `PluginInstallException`，訊息「沒辦法移除，插件清單存不進去。可能有別的程式正開著這個檔案，關掉之後再試一次」，什麼都不變。
- 找不到 `folder`：丟 `ArgumentException`。

`Stage` 碰到 `IsRemoving` 的同一筆：設定 `Pending = 新的一份`，`IsRemoving = false`。`Discard` 留著。`Current` 還是 null，所以不會退回被移除的那一份。

`Prepare` 的改動：

- 先刪每一筆 `Discard` 裡的資料夾。刪掉的從 `Discard` 拿掉，刪不掉的記 log 後留著。
- 刪的方式和現有的 `Remove` 一樣，先改名成 `.stage-` 開頭再刪。連結只刪連結本身。
- `IsRemoving` 而且 `Discard` 空了：拿掉那一筆。
- `IsRemoving` 而且 `Discard` 沒空：不載入，留在 `Removals`。
- `Discard` 裡的名稱算「有記錄」，手動放的資料夾不會被當成新的再加回來。
- `Usable` 要擋掉 `Discard` 裡不是 `plugins` 底下的名稱，規則和 `Current.Folder` 一樣。
- `Commit` 的 `RemoveAll(p => p.Current is null && p.Pending is null)` 要保留 `IsRemoving` 或 `Discard` 不是空的那幾筆。

- [ ] **Step 1: 寫失敗的測試**（照 `PluginInstallerTests` 現有的暫存資料夾和 `HeldFolder` 寫法）

```csharp
[Fact] public void MarkRemoved_Installed_RecordsRemovalAndKeepsFolderUntilRestart()
// 裝好並 Commit 一個插件，MarkRemoved(資料夾) 回傳 Removed，資料夾還在，Removals 有一筆
[Fact] public void Prepare_AfterMarkRemoved_DeletesFolderAndRecord()
// 換一個新的 PluginInstaller（模擬沒按重新啟動就關掉程式），Prepare 回傳空的，資料夾不見，plugins.json 沒有那一筆
[Fact] public void MarkRemoved_PendingOnly_DeletesNowAndReturnsInstallCancelled()
[Fact] public void MarkRemoved_WithPendingUpdate_DeletesPendingNowAndCurrentAtRestart()
[Fact] public void MarkRemoved_ManualFolder_IsNotAddedBackByPrepare()
[Fact] public void Prepare_RemovedManualJunction_DeletesOnlyTheLink()
// 用 `cmd /c mklink /J` 建 junction，指到暫存資料夾外的資料夾（放一個檔案）。Prepare 之後 junction 不見，目標資料夾和檔案都在。
// 不是 Windows 時跳過
[Fact] public void Stage_AfterMarkRemoved_DoesNotFallBackToRemovedCopy()
// MarkRemoved 後 Stage 同一個識別碼。Prepare 的候選 Fallback 是 null，被移除那份的資料夾被刪掉
[Fact] public void Prepare_RemovedFolderStillLocked_KeepsRemovalAndDoesNotLoad()
// 用 HeldFolder 鎖住，Prepare 不回傳這一筆，Removals 還有它。解鎖後再 Prepare 就刪掉
[Fact] public void MarkRemoved_ListCannotBeSaved_ThrowsAndChangesNothing()
// plugins.json 被鎖住，丟 PluginInstallException，訊息完全等於計畫寫的那句，資料夾和紀錄都沒變
[Fact] public void MarkRemoved_ListNotReady_Throws()
[Fact] public void OldPluginsJsonWithoutNewFields_LoadsAsNotRemoving()
// 沒有 isRemoving / discard 的 JSON 讀進來，Discard 當成空的，照常載入
```

- [ ] **Step 2: 執行測試，確認會失敗**

  Run: `dotnet test DeskNotifier.slnx --filter FullyQualifiedName~PluginInstallerTests`
  Expected: 編譯失敗，找不到 `MarkRemoved`。

- [ ] **Step 3: 實作上面的 Interfaces 和行為表**

- [ ] **Step 4: 執行 `dotnet test DeskNotifier.slnx`，確認全部通過**

- [ ] **Step 5: Commit**，只 add 上面三個檔案，訊息 `feat: 插件可以排定移除，下次啟動刪掉資料夾`

---

### Task 3: 沒有載入的插件帶出資料夾和識別碼

**Files:**
- Modify: `src/DeskNotifier.Core/Plugins/PluginManager.cs`（`BrokenPlugin`、`LoadAll`）
- Modify: `src/DeskNotifier.Core/Plugins/Packages/PluginInstaller.cs`（`PrepareProblems`）
- Modify: `src/DeskNotifier.Core/Plugins/PluginState.cs`（新狀態）
- Modify: `src/DeskNotifier.App/ViewModels/StatusKind.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginManagerTests.cs`、`tests/DeskNotifier.Core.Tests/PluginInstallerTests.cs`

**Interfaces:**
- Consumes: Task 2 的 `PluginInstaller.Removals`。
- Produces，`public sealed record BrokenPlugin(string Name, string Problem, string? Folder = null, string? Id = null)`：
  - `Folder` 是 `plugins` 裡現在用或排隊那一份的資料夾名稱。
  - `Folder` 是 null 代表不是插件，例如「讀不了放插件的資料夾」。
- Produces，`PluginCondition.Removing`：
  - `PluginState.Text` 是「重新啟動後移除」。
  - `StatusKinds.Of` 對到 `StatusKind.NotLoaded`。
- `LoadAll` 放進 `Broken` 的每一筆都帶 `candidate.First` 的資料夾名稱和 `candidate.Id`。`PrepareProblems` 那一筆的 `Folder` 是 null。

- [ ] **Step 1: 寫失敗的測試**

```csharp
[Fact] public void LoadAll_BrokenCandidate_CarriesFolderAndId()
// 候選載入失敗，Broken[0].Folder 等於候選資料夾名稱，Id 等於候選的 Id
[Fact] public void PrepareProblems_HasNoFolder()
[Fact] public void RemovingState_TextAndStatusKind()   // Text == "重新啟動後移除"，StatusKind.NotLoaded
```

- [ ] **Step 2: 執行，確認失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 執行 `dotnet test DeskNotifier.slnx`，確認全部通過**
- [ ] **Step 5: Commit**，訊息 `feat: 沒有載入的插件記下資料夾和識別碼`

---

### Task 4: 移除流程：排定移除、停插件、刪設定、密碼、通知

**Files:**
- Modify: `src/DeskNotifier.Core/Plugins/PluginManager.cs`
- Create: `src/DeskNotifier.Core/Plugins/PluginRemover.cs`
- Modify: `src/DeskNotifier.App/AppServices.cs`（建立 `PluginRemover`）
- Test: `tests/DeskNotifier.Core.Tests/PluginManagerTests.cs`、`tests/DeskNotifier.Core.Tests/PluginRemoverTests.cs`

**Interfaces:**
- Consumes:
  - Task 1 的 `ISecretStore.DeleteStartingWith`。
  - Task 2 的 `PluginInstaller.MarkRemoved` 和 `RemoveMark`。
  - Task 3 的 `PluginCondition.Removing`。
- Produces，`Task<bool> PluginManager.ForgetPluginAsync(string pluginId)`：
  1. 停掉這個插件所有連線的 runner，等它真的停下來。
  2. 刪掉 `AppSettings.Connections` 裡 `PluginId == pluginId` 的每一筆。
  3. 每個連線識別碼呼叫 `DeleteStartingWith($"connection/{connectionId}/")`。識別碼後面一定要有 `/`。
  4. 每個連線識別碼呼叫 `NotificationCenter.ForgetConnection`。
  5. 載入好的 entry 狀態改成 `PluginCondition.Removing`，之後 `SetEnabledAsync`、`SaveAsync` 對它丟 `InvalidOperationException`。
  - 密碼有任何一筆刪不掉時，記 log、繼續做完，最後回傳 false。全部刪掉回傳 true。
  - 設定檔存不進去時，照 `SetEnabledAsync` 的寫法丟 `IOException` 或 `UnauthorizedAccessException`。
- Produces，`public sealed class PluginRemover(PluginInstaller installer, PluginManager plugins, FileLog log)`。
- Produces，`public Task<RemoveResult> RemoveAsync(string folder, string? pluginId)`：
  1. 先 `MarkRemoved(folder)`。丟 `PluginInstallException` 的話往上拋，其他都不做。
  2. 結果是 `InstallCancelled` 時直接回傳 `RemoveResult.InstallCancelled`。
  3. `pluginId` 不是 null 時呼叫 `ForgetPluginAsync`，回傳 false 的話回傳 `RemoveResult.SecretsLeft`。
  4. 其他情況回傳 `RemoveResult.Removed`。
- Produces，`public enum RemoveResult { Removed, SecretsLeft, InstallCancelled }`。
- `AppServices` 加 `public PluginRemover Remover { get; }`。

- [ ] **Step 1: 寫失敗的測試**

```csharp
// PluginManagerTests
[Fact] public async Task ForgetPluginAsync_StopsAndDeletesSettingsSecretsAndNotifications()
// 啟用中的假插件有設定、一個密碼、兩則通知。呼叫後 runner 停了，Connections 沒有它，密碼讀不到，通知清單沒有它，狀態是 Removing
[Fact] public async Task ForgetPluginAsync_DoesNotTouchPluginWithSimilarId()
// 兩個插件 demo 和 demo2，忘掉 demo 後，demo2 的設定、密碼、通知都在
[Fact] public async Task ForgetPluginAsync_SecretDeleteFails_ReturnsFalseButDeletesTheRest()
[Fact] public async Task SetEnabledAsync_AfterForget_Throws()
// PluginRemoverTests
[Fact] public async Task RemoveAsync_ListCannotBeSaved_DeletesNothing()
// plugins.json 被鎖住：丟 PluginInstallException，設定、密碼、通知都還在，插件還在執行
[Fact] public async Task RemoveAsync_PendingOnly_ReturnsInstallCancelledWithoutForgetting()
[Fact] public async Task RemoveAsync_BrokenPluginWithId_ForgetsItsSettings()
```

- [ ] **Step 2: 執行，確認失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 執行 `dotnet test DeskNotifier.slnx`，確認全部通過**
- [ ] **Step 5: Commit**，訊息 `feat: 移除插件時刪掉設定、密碼和通知`

---

### Task 5: 「…」選單和其他按鈕的反灰說明

**Files:**
- Create: `src/DeskNotifier.App/ViewModels/PluginActions.cs`
- Modify: `src/DeskNotifier.App/ViewModels/PluginDetailViewModel.cs`
- Modify: `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`（`PluginItemViewModel` 也要有選單狀態）
- Modify: `src/DeskNotifier.App/Views/PluginsView.axaml`、`PluginsView.axaml.cs`
- Test: `tests/DeskNotifier.App.Tests/PluginActionsTests.cs`、`tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes:
  - Task 2 的 `PluginInstaller.IsListReady`。
  - Task 3 的 `PluginCondition.Removing` 和 `BrokenPlugin.Folder`。
- Produces，`public sealed record ActionState(bool IsEnabled, string? Reason)`。`IsEnabled` 是 true 時 `Reason` 是 null。
- Produces，`public sealed record PluginActionContext(bool IsLoaded, bool IsRemoving, bool IsPendingInstall, bool IsPlugin, bool IsListReady, bool IsBusy, PluginCondition? Condition)`：
  - `IsPlugin` 是 false 代表「讀不了放插件的資料夾」那一列。
  - `IsBusy` 代表正在儲存或測試連線。
- Produces，`public static class PluginActions`，三個方法都回傳 `ActionState`：
  - `Toggle(PluginActionContext c)`
  - `Restart(PluginActionContext c)`
  - `Remove(PluginActionContext c)`

反灰原因照下表，由上往下取第一個符合的：

| 條件 | 啟用／停用 | 重新啟動 | 移除… |
|---|---|---|---|
| `IsRemoving` | 「重新啟動後就會移除」 | 「重新啟動後就會移除」 | 「重新啟動後就會移除」 |
| `IsPendingInstall` | 「重新啟動後才能使用」 | 「重新啟動後才能使用」 | （能用） |
| `!IsPlugin` 或 `!IsListReady` | — | — | 「讀不到插件清單，重新啟動後再試」 |
| `IsBusy` | 「正在儲存，完成後才能操作」 | 「正在儲存，完成後才能操作」 | 「正在儲存，完成後才能操作」 |
| `!IsLoaded` | 「插件沒有載入，不能啟用」 | 「插件出錯停止時才能重新啟動」 | （能用） |
| `Condition != Stopped` | （能用） | 「插件出錯停止時才能重新啟動」 | （能用） |

畫面的規則：

- 右欄上方原本的「重新啟動」「啟用／停用」兩顆按鈕拿掉。換成一顆 `Classes="flat accent"`、`Content="…"`、`ToolTip.Tip="更多操作"` 的按鈕，`Button.Flyout` 是 `MenuFlyout`。
- 選單項目依序是 `EnableText`（「啟用」或「停用」）、「重新啟動」、「移除…」。
- 載入好的插件（`PluginDetailViewModel`）和沒有載入的插件（`PluginItemViewModel`）的右欄都要有這顆按鈕。
- 「移除…」這個 task 只顯示和反灰。點下去的行為在 Task 6。
- 「儲存」「放棄修改」「測試連線」「從檔案安裝…」照設計文件「其他按鈕」那張表加上 `ToolTip.Tip` 和 `ToolTip.ShowOnDisabled="True"`。按鈕能按時 `ToolTip.Tip` 是 null。

- [ ] **Step 1: 先確認反灰的 `MenuItem` 會不會顯示 ToolTip**
  - 在 `PluginsViewTests` 寫一個 headless 測試：打開選單，滑鼠移到反灰的「重新啟動」上，等過 `ToolTip.ShowDelay`，檢查 `ToolTip.GetIsOpen(item)` 是 true。
  - 打不開的話改用 Global Constraints 寫的第二行小字。這個測試改成檢查小字的文字，並把結果寫進 report。
- [ ] **Step 2: 寫 `PluginActionsTests` 的失敗測試**，上表每一列各一個 `[Theory]` 或 `[Fact]`，斷言 `IsEnabled` 和 `Reason` 的完整文字
- [ ] **Step 3: 寫 `PluginsViewTests` 的失敗測試**

```csharp
[AvaloniaFact] public void DetailHeader_HasMoreButtonInsteadOfEnableAndRestart()
// 右上角沒有 Content 是「重新啟動」或「啟用」的 Button，有 Content 是「…」的 Button
[AvaloniaFact] public void MoreMenu_RunningPlugin_RestartIsDisabledWithReason()
// 選單三項都看得到。「重新啟動」IsEnabled 是 false，說明是「插件出錯停止時才能重新啟動」
[AvaloniaFact] public void MoreMenu_BrokenPlugin_ToggleDisabledRemoveEnabled()
[AvaloniaFact] public void MoreMenu_PrepareProblemRow_RemoveDisabledWithReason()
[AvaloniaFact] public void MoreMenu_Toggle_DisablesPlugin()        // 點「停用」的效果和原本的按鈕一樣
[AvaloniaFact] public void SaveButton_NoChanges_ShowsReason()      // ToolTip.Tip 是「改了設定才能儲存」，ShowOnDisabled 是 true
```

- [ ] **Step 4: 執行，確認失敗**
- [ ] **Step 5: 實作**。原本的 `OnEnableClick` 和 `OnRestartClick` 改由選單項目觸發。焦點回復照 `RunAsync` 的做法，退回「…」按鈕。
- [ ] **Step 6: 執行 `dotnet test DeskNotifier.slnx`，確認全部通過**。原本找「重新啟動」「啟用」按鈕的測試要改成走選單。改的是找按鈕的方式，斷言的行為不改。
- [ ] **Step 7: Commit**，訊息 `feat: 插件操作收進「…」選單，反灰時說明原因`

---

### Task 6: 移除的確認視窗、左欄排隊項目、上方提示、驗收文件

**Files:**
- Create: `src/DeskNotifier.App/ViewModels/RemoveViewModel.cs`
- Create: `src/DeskNotifier.App/Views/RemoveDialog.axaml`、`RemoveDialog.axaml.cs`（照 `InstallDialog` 的樣子和按鈕順序，「移除」不是預設按鈕）
- Modify: `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`、`PluginDetailViewModel.cs`
- Modify: `src/DeskNotifier.App/Views/PluginsView.axaml`、`PluginsView.axaml.cs`
- Modify: `docs/stage2-acceptance.md`
- Test: `tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Consumes:
  - Task 2 的 `PluginInstaller.Pending`（含 `Folder`、`IsNew`）和 `Removals`。
  - Task 4 的 `AppServices.Remover`、`RemoveResult`。
  - Task 5 的選單。
- Produces，`public Task PluginsViewModel.RemoveAsync(Func<RemoveViewModel, Task<bool>> confirm)`：移除左欄選到的插件。
- Produces，`public sealed class RemoveViewModel`：
  - `Title`：「要移除「{名稱}」嗎？」
  - `Details`：一般是「設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。」。剛裝好還沒重新啟動的是「插件還沒裝好，移除後不會安裝。」

行為：

- 確認後先 `WaitUntilIdleAsync`，再把 `IsBusy` 設起來，然後呼叫 `Remover.RemoveAsync(folder, id)`。
  - `folder` 和 `id` 的來源：載入好的插件用 `entry.FolderName`、`entry.Info.Id`。沒有載入的用 `BrokenPlugin.Folder`、`BrokenPlugin.Id`。排隊的新裝用 `PendingInstall.Folder`、`PendingInstall.Id`。
  - 有還沒存的修改時，不問要不要放棄，直接一起丟掉，因為設定本來就要刪。
- 結果顯示在右欄標題下面，樣式和 `Problem` 一樣：
  - `SecretsLeft`：「插件已經排定移除，但有些密碼刪不掉，詳細內容在 log」
  - `PluginInstallException`：顯示例外的 `Message`
  - `Removed`、`InstallCancelled`：不顯示訊息
- `InstallCancelled` 之後，那一列從左欄消失，選到左欄第一個。
- 左欄加上 `Pending` 裡 `IsNew` 的插件。狀態文字是「重新啟動後才會裝好」，圖示用 `StatusKind.NotLoaded`。右欄顯示名稱、版本和「…」選單。
- 排定移除的插件留在左欄，狀態文字是「重新啟動後移除」。啟動時資料夾刪不掉、還留在 `Removals` 的插件沒有被載入，也不在 `Broken` 裡，同樣要用這個狀態列在左欄，右欄問題文字是「插件的檔案還刪不掉，下次啟動再刪。」。
- 上方提示（`PendingInstalls`）的文字：
  - 只有安裝：「重新啟動後才會裝好：A 0.1.0」（不變）
  - 只有移除：「重新啟動後才會移除：示範插件」
  - 兩種都有：「重新啟動後才會裝好：A 0.1.0。重新啟動後才會移除：示範插件」
  - 有好幾個時用「、」分開，和現在一樣。
- `docs/stage2-acceptance.md` 的改動：
  - 在第 20 項後面加上移除的驗收項目：移除載入好的插件（重新啟動前後各看什麼）、移除剛裝好還沒重新啟動的、看反灰項目的說明。寫法照現有項目的「做：」「預期：」。
  - 文件裡提到「重新啟動」「停用」按鈕的步驟，改成從「…」選單點。
  - 更新日期。

- [ ] **Step 1: 寫失敗的測試**

```csharp
[AvaloniaFact] public async Task Remove_Confirmed_PluginShowsRemovingAndBannerUpdates()
// 確認視窗的 Title 和 Details 完全等於上面的文字。確認後左欄狀態是「重新啟動後移除」，上方提示是「重新啟動後才會移除：示範插件」，選單三項都反灰，原因是「重新啟動後就會移除」
[AvaloniaFact] public async Task Remove_Cancelled_ChangesNothing()
[AvaloniaFact] public async Task Remove_PendingNewInstall_DisappearsFromList()
// 先 Stage 一個新插件，左欄出現「重新啟動後才會裝好」那一列。移除後那一列消失，上方提示也沒有了
[AvaloniaFact] public async Task Remove_SecretsLeft_ShowsMessage()
[AvaloniaFact] public async Task Remove_ListCannotBeSaved_ShowsMessageAndKeepsPlugin()
[AvaloniaFact] public void Banner_InstallAndRemoval_JoinedWithPeriod()
[AvaloniaFact] public void RemoveDialog_RemoveIsNotDefaultButton()
```

- [ ] **Step 2: 執行，確認失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 執行 `dotnet test DeskNotifier.slnx`，確認全部通過**
- [ ] **Step 5: Commit**，訊息 `feat: 從「插件」畫面移除插件`
