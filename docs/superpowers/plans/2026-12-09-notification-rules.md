# 通知規則實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 關鍵字、一定要跳的人、下班時間決定跳不跳系統通知，常駐圖示可以暫停通知 1 小時。

**Architecture:** `ToastRules`（Core）判斷一則通知跳不跳。`NotificationCenter` 在要跳系統通知前問它，並管暫停。`AppSettings.ToastRules` 存規則，「設定」畫面編輯，常駐圖示選單控制暫停。

**Tech Stack:** .NET 10、Avalonia 12、xUnit v3、Microsoft.Extensions.Time.Testing。

**Spec:** `docs/superpowers/specs/2026-12-09-notification-rules-design.md`

## Global Constraints

- 通知照樣進清單，規則只管系統通知。
- 畫面文字照設計：「通知規則」「下班時間和週末不跳通知」「上班時間」「到」「有這些字才跳」「有這些字就不跳」「一定要跳的人」「暫停通知 1 小時」「恢復通知（暫停到 HH:mm）」。
- 「設定」畫面一改就存，沒有「儲存」按鈕。
- 註解用繁體中文，只寫為什麼、反直覺和陷阱。
- 版本 0.7.0。
- 分支 `feature/notification-rules`，從 `main` f76fc8e 切出。

## Review Focus

- 補漏時全部被規則擋掉：不能跳一則「你不在時有 0 …」。
- 很多則一起來時被擋掉的不能算進「有 N 則新通知」。
- 設定檔被改壞：小時不在 0～23、詞是 null 或超長，不能讓程式當掉。
- 使用者在輸入框打「緊急、」時，頓號不能被畫面吃掉。
- 匯入舊的匯出檔（沒有 `toastRules`）時，規則留著現在的。

---

### Task 1: ToastRules

**Files:**
- Create: `src/DeskNotifier.Core/Notifications/ToastRules.cs`
- Test: `tests/DeskNotifier.Core.Tests/ToastRulesTests.cs`

**Interfaces:**
- Produces（`public sealed record ToastRules`，init 屬性）：
  - `bool QuietOutsideWorkHours`（預設 false）、`int WorkStartHour`（9）、`int WorkEndHour`（18）
  - `IReadOnlyList<string> OnlyWithWords`、`MutedWords`、`AlwaysFrom`（預設空的）
  - `static ToastRules None { get; }`
  - `bool Allows(string title, string body, DateTimeOffset localNow)`
  - `static IReadOnlyList<string> Words(string text)`：用頓號、逗號（全形半形）、分號（全形半形）、換行拆開，去空白和重複（不分大小寫），最多 50 個，每個最多 50 字。

- [ ] **Step 1:** 寫 `ToastRulesTests`，時間用 2026-12-08（星期二）和 2026-12-12（星期六），時區 +08:00：
  - `None_AllowsEverything`
  - `MutedWord_InBody_Blocks`、`MutedWord_IgnoresCase`
  - `OnlyWithWords_NoMatch_Blocks`、`OnlyWithWords_MatchInTitle_Allows`
  - `QuietHours_Evening_Blocks`、`QuietHours_Weekend_Blocks`、`QuietHours_Off_AllowsEvening`
  - `QuietHours_Overnight_22To6`：22:00～06:00 上班，23:00 跳、12:00 不跳
  - `QuietHours_SameStartAndEnd_AllDayOnWeekdays`
  - `QuietHours_BrokenHours_TreatedAsAllDay`：小時是 -1 或 25 時當成整天上班，不丟例外
  - `AlwaysFrom_BeatsQuietHoursAndMutedWords`：星期六 11:00，標題「王小明 私訊你」，內文有靜音的字，還是跳
  - `AlwaysFrom_OnlyChecksTitle`：內文有「王小明」不算
  - `Words_SplitsAndCleans`：`" 緊急、當機,  緊急 ;\n故障；"` → `緊急, 當機, 故障`
  - `Words_LimitsCountAndLength`
  - `Allows_NullWordsFromABrokenFile_AreIgnored`：清單裡有 null 時不丟例外
- [ ] **Step 2:** 跑 `dotnet test --project tests/DeskNotifier.Core.Tests -- --filter-class DeskNotifier.Core.Tests.ToastRulesTests`。Expected：編譯失敗，找不到 `ToastRules`。
- [ ] **Step 3:** 實作 `ToastRules`，判斷順序照設計「規則怎麼判斷」。
- [ ] **Step 4:** 同一個指令。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 2: 設定檔和匯出匯入

**Files:**
- Modify: `src/DeskNotifier.Core/AppSettings.cs`、`src/DeskNotifier.Core/Transfer/SettingsTransfer.cs`
- Test: `tests/DeskNotifier.Core.Tests/AppSettingsTests.cs`、`tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `ToastRules`。
- Produces: `AppSettings.ToastRules { get; init; } = ToastRules.None`。匯出檔的 `"toastRules"`：`{ "quietOutsideWorkHours": bool, "workStartHour": int, "workEndHour": int, "onlyWithWords": [..], "mutedWords": [..], "alwaysFrom": [..] }`。

- [ ] **Step 1:** 寫測試：
  - `AppSettingsTests.ToastRules_SavedAndLoaded`、`AppSettingsTests.OldFile_HasNoToastRules`
  - `SettingsTransferTests.Export_HasToastRules`、`Import_ToastRules_Applied`、`Import_OldFileWithoutToastRules_KeepsCurrent`、`Import_BrokenToastRules_IsDamaged`（`"toastRules": 3` 丟 `ImportException`）
- [ ] **Step 2:** 跑這兩個測試類別。Expected：編譯失敗。
- [ ] **Step 3:** 加 `AppSettings.ToastRules`。匯出寫 `toastRules`，匯入有就讀（詞用 `ToastRules.Words` 的規則清過），沒有就留著現在的。
- [ ] **Step 4:** 跑這兩個測試類別。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 3: 通知中心套用規則和暫停

**Files:**
- Modify: `src/DeskNotifier.Core/Notifications/NotificationCenter.cs`
- Test: `tests/DeskNotifier.Core.Tests/NotificationCenterTests.Rules.cs`（`NotificationCenterTests` 改成 partial）

**Interfaces:**
- Consumes: Task 1 的 `ToastRules`。
- Produces：
  - `ToastRules Rules { get; set; }`：之後的通知照新的規則，已經跳的不收回。
  - `void Pause(TimeSpan length)`、`void Resume()`、`DateTimeOffset? PausedUntil { get; }`、`event Action? PauseChanged`（暫停、恢復、時間到都發）。

- [ ] **Step 1:** 寫測試：
  - `Rules_Muted_StaysInInboxWithoutToast`
  - `Rules_BurstCountsOnlyAllowed`：靜音的不算進「有 N 則新通知」
  - `Rules_CatchUp_CountsOnlyAllowed`、`Rules_CatchUp_AllBlocked_NoToast`
  - `Rules_HeldItem_CheckedWhenItAppears`：`HoldFor` 等到下班時間才出現的不跳
  - `Pause_BlocksItemsAndStatus`、`Pause_EndsByItself_RaisesPauseChanged`、`Resume_ShowsTheNextOne`
  - `Pause_DoesNotWithdrawShown`
- [ ] **Step 2:** 跑 `--filter-class DeskNotifier.Core.Tests.NotificationCenterTests`。Expected：編譯失敗。
- [ ] **Step 3:** 實作。`Appear` 開頭和 `Announce` 篩選時問 `Allows`，標題用插件名稱前綴前的 `Item.Title`。`ShowStatus` 在暫停中不跳。暫停用 `Later` 倒數。
- [ ] **Step 4:** 跑 `DeskNotifier.Core.Tests` 全部。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 4: 「設定」畫面的「通知規則」

**Files:**
- Modify: `src/DeskNotifier.App/AppServices.cs`、`src/DeskNotifier.App/ViewModels/SettingsViewModel.cs`、`src/DeskNotifier.App/Views/SettingsView.axaml`
- Test: `tests/DeskNotifier.App.Tests/SettingsViewTests.Rules.cs`

**Interfaces:**
- Consumes: Task 2 的 `AppSettings.ToastRules`、Task 3 的 `NotificationCenter.Rules`。
- Produces：`SettingsViewModel.QuietOutsideWorkHours`（`SettingOption`）、`WorkHours`（`IReadOnlyList<string>`）、`WorkStart`、`WorkEnd`（`string`）、`OnlyWithWordsText`、`MutedWordsText`、`AlwaysFromText`（`string`）。

- [ ] **Step 1:** 寫測試：
  - `Rules_HasRowsAndNoSaveButton`：有設計裡的五個標題，沒有「儲存」按鈕
  - `Rules_TypingSavesWords_AndKeepsTheText`：輸入框打「緊急、」，設定存成 `["緊急"]`，輸入框還是「緊急、」
  - `Rules_QuietHours_SwitchAndHoursSaved`：開關打開、選 08:00 到 17:00，設定檔對得上；關掉時下拉選單不能選
  - `Rules_AppliedToNotificationCenter`：存了之後 `Notifications.Rules` 一樣
  - `Rules_ImportChangesTheBoxes`：設定被匯入改掉時輸入框跟著變
  - 存一張畫面到 `artifacts/looks/settings-rules.png`
- [ ] **Step 2:** 跑 `--filter-class DeskNotifier.App.Tests.SettingsViewTests`。Expected：新的測試失敗。
- [ ] **Step 3:** 實作畫面和 view model，`AppServices` 在設定改變時更新 `Notifications.Rules`。
- [ ] **Step 4:** 跑 `DeskNotifier.App.Tests` 全部。Expected：全部通過。看存下來的畫面。
- [ ] **Step 5:** commit。

### Task 5: 常駐圖示「暫停通知 1 小時」

**Files:**
- Modify: `src/DeskNotifier.App/Tray.cs`、`src/DeskNotifier.App/App.axaml.cs`
- Test: `tests/DeskNotifier.App.Tests/TrayTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `Pause`、`Resume`、`PausedUntil`、`PauseChanged`。
- Produces：`Tray` 建構子多一個 `Action pause` 和 `Action resume`，`void ShowPause(DateTimeOffset? pausedUntil)`。

- [ ] **Step 1:** 寫測試：
  - `Menu_HasPauseUnderOpen`：選單是「打開」「暫停通知 1 小時」分隔線「結束」
  - `ShowPause_ChangesTheText`：`ShowPause(15:30)` 後是「恢復通知（暫停到 15:30）」，`ShowPause(null)` 換回來
  - `Pause_Click_CallsPause`、`Resume_Click_CallsResume`
- [ ] **Step 2:** 跑 `--filter-class DeskNotifier.App.Tests.TrayTests`。Expected：編譯失敗。
- [ ] **Step 3:** 實作。`App` 收到 `PauseChanged` 時切到畫面執行緒呼叫 `ShowPause`，時間用電腦的時區。
- [ ] **Step 4:** 跑 `DeskNotifier.App.Tests`。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 6: 版本、文件和全部測試

- [ ] **Step 1:** `Directory.Build.props` 改 0.7.0，`CHANGELOG.md` 加 0.7.0。
- [ ] **Step 2:** 寫 `docs/notification-rules-acceptance.md`（驗收步驟），路線文件階段 3 標成做完。
- [ ] **Step 3:** 跑 `dotnet test --solution DeskNotifier.slnx` 和 `dotnet run --project src/DeskNotifier.Release -- check --tag v0.7.0`。Expected：全部通過。
- [ ] **Step 4:** commit。
