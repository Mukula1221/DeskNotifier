# Windows 通知上的按鈕 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 單則的系統通知加「在瀏覽器打開」和「標成已讀」兩個按鈕。deskkit 升 0.2.0，desk-notifier 升 0.8.0。

**Architecture:** deskkit 的 `Toast` 帶按鈕清單，`ToastService` 把按鈕交給 Avalonia.Labs.Notifications，使用者按了就觸發 `ButtonClicked`。desk-notifier 的 `NotificationCenter` 決定哪些通知有按鈕，按鈕的動作沿用清單上已經有的「打開」和「標成已讀」。

**Tech Stack:** .NET 10、Avalonia 12.2.1、Avalonia.Labs.Notifications 12.2.0、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-10-toast-buttons-design.md`

## Global Constraints

- 兩個 repo 都在 `feature/toast-buttons` 分支，列出檔案再 commit，不用 `git add -A`，不 push。
- commit 身分 `Mukula1221 <Mukula1221@users.noreply.github.com>`，結尾 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。
- 按鈕的 `Id`：`open` 和 `read`。文字：「在瀏覽器打開」和「標成已讀」。
- 按鈕最多 5 個，文字最多 40 字。
- 不建立 U+202E 之類的檔名。測試建的暫存資料夾要刪掉。

## Review Focus

1. 同一個 `Id` 先跳有按鈕的、再跳沒按鈕的：舊的按鈕要拿掉。
2. 沒有按鈕的通知不能呼叫 `SetActions`，XML 才會和以前一模一樣。
3. 使用者把通知滑掉（`IsActivated` 是 false，沒有 `ActionTag`）：不能當成按了按鈕。
4. 重新啟動之後按舊通知的「標成已讀」，那一則已經被刪掉：什麼都不做，不打開清單。
5. `Toast` 的相等：兩則一樣的通知，按鈕清單是不同物件時也要相等，`GetHashCode` 也要一樣。

---

### Task 1: deskkit 的按鈕

**Files:**
- Modify: `deskkit/src/DeskKit.Core/Toasts/IToastService.cs`
- Modify: `deskkit/src/DeskKit.UI/ToastService.cs`
- Create: `deskkit/tests/DeskKit.Core.Tests/ToastTests.cs`
- Modify: `deskkit/tests/DeskKit.UI.Tests/ToastServiceTests.cs`（假的系統通知要記下 `SetActions`，並能按按鈕）
- Modify: `deskkit/tests/DeskKit.UI.Tests/ToastXmlTests.cs`

**Interfaces:**
- Produces: `public sealed record ToastButton(string Id, string Text)`；`Toast.Buttons`（`IReadOnlyList<ToastButton>`，init）；`IToastService.ButtonClicked`（`event Action<string, string>?`，參數是通知的 `Id` 和按鈕的 `Id`）；`internal ToastService(INativeNotificationManager? system, bool showsButtons = true)`。

- [ ] **Step 1: 寫失敗的測試**
  - `ToastTests.Buttons_AreCopied_AndCompared`：改原本的清單不影響 `Buttons`；按鈕一樣但清單物件不同的兩則 `Equals` 是 true、`GetHashCode` 一樣；順序不同就不相等；`Buttons = null!` 丟 `ArgumentNullException`。
  - `ToastServiceTests.Buttons_AreShownInOrder_WithCleanedText`：兩個按鈕照順序交給 `SetActions`，文字有換行和 U+202E 的整理成一行，41 字的變成 39 字加「…」，`ms-resource:` 開頭的前面多 U+200B。
  - `ToastServiceTests.SameId_WithoutButtons_RemovesTheButtons`：有按鈕的再跳一次沒有按鈕的，`SetActions` 收到空的；從來沒有按鈕的通知不呼叫 `SetActions`。
  - `ToastServiceTests.ButtonClicked_IsRaisedOnTheUiThread_AfterTheToastIsClosed`：在別的執行緒按按鈕，`ButtonClicked` 在畫面執行緒收到 `("a", "read")`，觸發時已經 close；`Clicked` 沒有觸發；滑掉通知（沒有 `ActionTag`）什麼都不觸發。
  - `ToastServiceTests.ButtonOnAToastFromThePreviousRun_StillHasItsId`：新的 `ToastService` 收到上次的通知的按鈕，`Id` 對得上。
  - `ToastServiceTests.Buttons_AreLeftOut_WhereTheSystemCannotShowThem`：`showsButtons: false` 時照樣跳通知，不呼叫 `SetActions`。
  - `ToastServiceTests.InvalidButtons_AreRejected`：6 個按鈕、null 按鈕、null 或空的 `Id`、null 或空白的 `Text`，`new ToastService()` 和有假系統通知的都丟例外。
  - `ToastXmlTests.Buttons_BecomeActions_AndTheirTextStaysText`：按鈕文字 `a"<b>&` 和 `打開` 是兩個 `<action>` 的 `content`，屬性只有 `content` 和 `arguments`，`arguments` 不含 `http:`。

- [ ] **Step 2: 跑測試，確認失敗**

  Run: `dotnet build tests/DeskKit.Core.Tests tests/DeskKit.UI.Tests`
  Expected: 編譯失敗，找不到 `ToastButton`、`Buttons`、`ButtonClicked`。

- [ ] **Step 3: 實作**
  - `Toast`：`Buttons` 存 `ReadOnlyCollection<ToastButton>`，init 時複製；自己寫 `Equals(Toast?)` 和 `GetHashCode()`，按鈕照順序比。
  - `ToastService.Show`：先檢查按鈕，整理文字（`Clean(text, 40)`），只有 `showsButtons` 時才放按鈕。新的有按鈕，或原本的有按鈕，才呼叫 `SetActions`。
  - `ToastService.OnCompleted`：`IsActivated` 是 true 觸發 `Clicked`；`IsActivated` 是 false 而且有 `ActionTag` 才觸發 `ButtonClicked`。兩種都先 close 再觸發。
  - 公開的建構子傳 `OperatingSystem.IsWindows()`。

- [ ] **Step 4: 跑測試，確認通過**

  Run: `dotnet test --project tests/DeskKit.Core.Tests` 和 `dotnet test --project tests/DeskKit.UI.Tests`
  Expected: 全部通過。

### Task 2: deskkit 0.2.0

**Files:**
- Modify: `deskkit/src/Directory.Build.props`（版本 0.2.0）
- Modify: `deskkit/samples/DeskKitSample/DeskKitSample.csproj`（DeskKit 套件版本 0.2.0）
- Modify: `deskkit/README.md`（版本號）
- Modify: `deskkit/src/DeskKit.UI/README.md`（「系統通知」加按鈕）
- Modify: `deskkit/CHANGELOG.md`（0.2.0）

- [ ] **Step 1: 改版本號和文件**
- [ ] **Step 2: 跑 deskkit 全部測試**

  Run: `dotnet test`
  Expected: 0 個失敗。

- [ ] **Step 3: 發布前的檢查**：刪掉 `artifacts/packages`，照 README 打包，跑 `dotnet test --project tests/Architecture.Tests --explicit on --filter-method "*PackedPackages*"`，再 `dotnet build samples/DeskKitSample`。
  Expected: 掃描通過，範例編譯成功。
- [ ] **Step 4: commit，合回 main，打本機 tag `v0.2.0`**

### Task 3: desk-notifier 的按鈕

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationCenter.cs`（訂閱、處理按鈕）
- Modify: `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationCenter.Toasts.cs`（單則通知加按鈕）
- Modify: `desk-notifier/src/DeskNotifier.App/ToastWatch.cs`（轉接 `ButtonClicked`）
- Modify: `desk-notifier/tests/DeskNotifier.Core.Tests/FakeToastService.cs`（`ButtonClicked` 和 `ClickButton`）
- Modify: `desk-notifier/tests/DeskNotifier.Core.Tests/NotificationCenterTests.cs`
- Modify: `desk-notifier/tests/DeskNotifier.App.Tests/ToastWatchTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `ToastButton`、`Toast.Buttons`、`IToastService.ButtonClicked`。

- [ ] **Step 1: 寫失敗的測試**
  - `ItemToast_HasButtons_ToOpenAndMarkRead`：一封信的通知，按鈕是 `[open 在瀏覽器打開, read 標成已讀]`。
  - `ItemWithAnUnsafeAddress_HasOnlyTheMarkReadButton`：網址是 `http://` 的只有 `read`。
  - `MergedCatchUpAndStatusToasts_HaveNoButtons`。
  - `OpenButton_OpensTheItemInTheBrowser`：`_opened` 是那一則的網址，標成已讀，沒有打開閱讀畫面。
  - `ReadButton_MarksItRead_WithoutOpeningAnything`：已讀、還在收件夾，沒有打開任何東西，別則的通知還在。
  - `ButtonsOnAGoneItem_OrUnknownButtons`：不在清單的 `read` 不做事，`open` 打開清單；不認得的按鈕不做事。
  - `ButtonOnAToastFromThePreviousRun_StillWorks`：重新啟動之後按 `read`，那一則變成已讀。
  - `ToastWatchTests.ButtonClicks_AreForwarded`。
  - 原本比對單則通知的 8 個 `Assert.Equal(new Toast(...))` 改用 `ItemToast(...)`，期待值加上兩個按鈕。行為本來就改了，不是為了讓測試通過。

- [ ] **Step 2: 跑測試，確認失敗**

  Run: `dotnet test --project tests/DeskNotifier.Core.Tests`
  Expected: 新的測試失敗，通知沒有按鈕、按按鈕沒有反應。

- [ ] **Step 3: 實作**：`ShowItem` 用 `with { Buttons = ... }` 加按鈕；`OnButtonClicked` 找到那一則，`open` 呼叫既有的 `Open(StoredItem?)`，`read` 呼叫既有的 `MarkRead`；`Dispose` 取消訂閱。
- [ ] **Step 4: 跑測試，確認通過**

  Run: `dotnet test --project tests/DeskNotifier.Core.Tests` 和 `dotnet test --project tests/DeskNotifier.App.Tests`
  Expected: 全部通過。

### Task 4: desk-notifier 0.8.0

**Files:**
- Modify: `desk-notifier/Directory.Build.props`（`Version` 0.8.0、`DeskKitVersion` 0.2.0）
- Modify: `desk-notifier/README.md`（checkout `v0.2.0`）
- Modify: `desk-notifier/CHANGELOG.md`（0.8.0）
- Create: `desk-notifier/docs/toast-buttons-acceptance.md`
- Modify: `desk-notifier/docs/superpowers/plans/2026-12-09-roadmap.md`

- [ ] **Step 1: 改版本號和文件**
- [ ] **Step 2: 跑 desk-notifier 全部測試**

  Run: `dotnet test`
  Expected: 0 個失敗。

- [ ] **Step 3: commit，合回 main**
