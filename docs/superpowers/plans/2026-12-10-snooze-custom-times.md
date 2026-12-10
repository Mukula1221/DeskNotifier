# 稍後提醒的更多選項和自訂時間 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 閱讀畫面的稍後提醒選單多「30 分鐘後」和「自訂…」，「自訂…」打開小視窗設多久之後或指定時間。

**Architecture:** 時間的算法放 Core 的 `SnoozeTimes`（純函式，可測）。小視窗的輸入和檢查放 App 的 `CustomSnoozeViewModel`，現在時間從 `TimeProvider` 拿。小視窗 `SnoozeDialog` 照 `ImportDialog` 的樣子，用 `ShowDialog<DateTimeOffset?>` 打開。設好之後走原本的 `NotificationsViewModel.SnoozeReading`。

**Tech Stack:** .NET 10、Avalonia 12.2.1（`NumericUpDown`、`CalendarDatePicker`、`ComboBox`）、CommunityToolkit.Mvvm、xUnit v3、Avalonia.Headless、FakeTimeProvider。

**Spec:** `docs/superpowers/specs/2026-12-10-snooze-custom-times-design.md`

## Global Constraints

- 畫面文字照設計文件一字不差：「30 分鐘後」「自訂…」「稍後提醒」「什麼時候提醒？」「多久之後」「指定時間」「天」「小時」「分鐘」「設定提醒」「取消」「至少要 1 分鐘」「這個時間已經過了」「最多一年內」「還沒選日期」。
- 畫面文字不寫 Windows。
- 預設 0 天 0 小時 30 分鐘；天 0～365、小時 0～23、分鐘 0～59；時 00～23、分 00～59 每一分鐘；日期今天到一年後；一開始的指定時間是明天的上班整點、分 00。
- 最遠 365 天（`SnoozeTimes.MaxAhead`）。
- 時區用現在時間的 offset，和 `SnoozeTimes.Choices` 一樣。
- Windows 通知的「1 小時後提醒」不改。
- 檔案用 LF。註解只寫為什麼。

## Review Focus

1. 小視窗開著時時間過了：按「設定提醒」要用按下去那一刻重算，設不了就不關、寫原因。（Task 3 的測試）
2. 數字框清空（`Value` 是 null）當 0。（Task 3 的 ViewModel 測試）
3. 沒選的那一列不能改。（Task 3 的畫面測試）
4. Enter 只在按鈕能按時設定，Esc 取消。（Task 3 的畫面測試）
5. 日期的寫法不受電腦語系影響，固定 `yyyy/M/d`。（Task 3 截圖）

---

### Task 1: `SnoozeTimes` 多「30 分鐘後」和自訂時間的算法

**Files:**
- Modify: `src/DeskNotifier.Core/Notifications/SnoozeTimes.cs`
- Test: `tests/DeskNotifier.Core.Tests/SnoozeTimesTests.cs`

**Interfaces:**
- Produces:
  - `public static readonly TimeSpan MaxAhead` = 365 天
  - `public static DateTimeOffset After(DateTimeOffset localNow, int days, int hours, int minutes)`
  - `public static DateTimeOffset On(DateTimeOffset localNow, DateTime date, int hour, int minute)`：`date.Date` 加時分，offset 用 `localNow.Offset`
  - `public static string? Problem(DateTimeOffset at, DateTimeOffset localNow)`：不比現在晚是「這個時間已經過了」，晚超過 `MaxAhead` 是「最多一年內」，其他 null

- [ ] **Step 1: 改既有測試的預期、寫新測試**
  - `Thursday_AllFour` 改名 `Thursday_AllFive`：名稱 `["30 分鐘後", "1 小時後", "今天下班前", "明天上班時", "下週一上班時"]`，時間 `[At(10,14,50), At(10,15,20), At(10,18), At(11,9), At(14,9)]`，文字 `["14:50", "15:20", "18:00", "週五 09:00", "12/14 09:00"]`。
  - `AfterWorkEnd_NoTodayChoice` 預期 `["30 分鐘後", "1 小時後", "明天上班時", "下週一上班時"]`。
  - `After_AddsDaysHoursMinutes`：`After(At(10,14,20), 1, 2, 3) == At(11,16,23)`。
  - `On_UsesTheDayAndClock_InTheSameOffset`：`On(At(10,14,20), new DateTime(2026,12,12), 14, 37) == At(12,14,37)`。
  - `Problem_Past_Now_TooFar`：`Problem(At(10,14,19), At(10,14,20)) == "這個時間已經過了"`、`Problem(At(10,14,20), At(10,14,20)) == "這個時間已經過了"`、`Problem(At(10,14,20) + MaxAhead + 1 分鐘, At(10,14,20)) == "最多一年內"`、`Problem(At(10,14,20) + MaxAhead, At(10,14,20)) == null`、`Problem(At(10,14,21), At(10,14,20)) == null`。
- [ ] **Step 2: 跑測試看失敗** `dotnet test tests/DeskNotifier.Core.Tests --nologo --filter SnoozeTimesTests` 預期：編譯失敗（`After`、`On`、`Problem`、`MaxAhead` 不存在）。
- [ ] **Step 3: 實作**，`Choices` 最前面加 `Choice("30 分鐘後", localNow + 30 分鐘, localNow)`，摘要註解跟著改。
- [ ] **Step 4: 跑測試看通過**，同上指令，預期全部通過。
- [ ] **Step 5: Commit** `git add src/DeskNotifier.Core/Notifications/SnoozeTimes.cs tests/DeskNotifier.Core.Tests/SnoozeTimesTests.cs`，訊息 `feat: 稍後提醒多「30 分鐘後」，加上自訂時間的算法`。

### Task 2: 閱讀畫面的選單多「30 分鐘後」和「自訂…」

**Files:**
- Modify: `src/DeskNotifier.App/Views/ReadingView.axaml.cs`
- Test: `tests/DeskNotifier.App.Tests/NotificationsViewTests.Snooze.cs`

**Interfaces:**
- Consumes: Task 1 的 `Choices`（最多五項）。
- Produces: 選單項目 `MenuItem`，`Header` 是 `"自訂…"`，前面一條 `Separator`，排在「取消提醒」那條線前面；按了先什麼都不做（Task 3 接上）。

- [ ] **Step 1: 改測試預期**：`Reading_SnoozeMenu_ListsTheChoicesWithTheirTimes` 兩個預期清單前面加 `"30 分鐘後 10:30"`、最後加 `"自訂…"`。`Reading_FromSnoozed_HasCancel_AndNoReadToggle` 若有比對整個選單，也照設計加「30 分鐘後」「自訂…」，「取消提醒」在最後。
- [ ] **Step 2: 跑測試看失敗** `tests/DeskNotifier.App.Tests/bin/Debug/net10.0/DeskNotifier.App.Tests.exe -class DeskNotifier.App.Tests.NotificationsViewTests -method "*Snooze*"`（先 build），預期選單比對失敗。
- [ ] **Step 3: 實作**：`SnoozeSlots` 改 5、註解改「最多五項」；建構時在「取消提醒」那條線前面加 `_customSnoozeLine`、`_customSnoozeItem`。
- [ ] **Step 4: 跑測試看通過**，同上，預期全部通過；看 `artifacts/looks/reading-snooze-menu.png`。
- [ ] **Step 5: Commit** `git add src/DeskNotifier.App/Views/ReadingView.axaml.cs tests/DeskNotifier.App.Tests/NotificationsViewTests.Snooze.cs`，訊息 `feat: 稍後提醒選單多「30 分鐘後」和「自訂…」`。

### Task 3: 「自訂」小視窗

**Files:**
- Create: `src/DeskNotifier.App/ViewModels/CustomSnoozeViewModel.cs`
- Create: `src/DeskNotifier.App/Views/SnoozeDialog.axaml`、`SnoozeDialog.axaml.cs`
- Modify: `src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`、`ReadingViewModel.cs`、`src/DeskNotifier.App/Views/ReadingView.axaml.cs`
- Test: `tests/DeskNotifier.App.Tests/CustomSnoozeViewModelTests.cs`（新）、`tests/DeskNotifier.App.Tests/NotificationsViewTests.Snooze.cs`

**Interfaces:**
- Consumes: Task 1 的 `After`、`On`、`Problem`、`ListText`；Task 2 的 `_customSnoozeItem`。
- Produces:
  - `internal sealed partial class CustomSnoozeViewModel : ObservableObject`，建構子 `(TimeProvider time, int workStartHour)`：
    - `bool UsesDuration`（預設 true）、`bool UsesTime`（相反）
    - `decimal? Days`、`Hours`、`Minutes`（預設 0、0、30）
    - `DateTime? Date`（預設明天）、`DateTime FirstDate`（今天）、`DateTime LastDate`（今天加 365 天）
    - `IReadOnlyList<string> HourChoices`（"00"～"23"）、`MinuteChoices`（"00"～"59"）、`string Hour`（上班整點，不在 0～23 時 "09"）、`string Minute`（"00"）
    - `string Preview`（「會在 今天 14:50 提醒」或原因）、`bool HasProblem`、`bool CanConfirm`
    - `DateTimeOffset? Confirm()`：用現在時間重算，設得了回傳時間，設不了更新 `Preview` 回傳 null
  - `NotificationsViewModel.CustomSnooze()` 回傳 `new CustomSnoozeViewModel(_time, 通知規則的上班整點)`
  - `ReadingViewModel.CustomSnooze()`、`ReadingViewModel.SnoozeUntil(DateTimeOffset at)`
  - `SnoozeDialog(CustomSnoozeViewModel choice, Appearance look)`，`ShowDialog<DateTimeOffset?>`：設定提醒 `Close(at)`，取消 `Close(null)`

- [ ] **Step 1: ViewModel 測試**（`CustomSnoozeViewModelTests`，FakeTimeProvider 設 2026-12-10 14:20 +08:00）：
  - `StartsAt30Minutes`：`Days/Hours/Minutes == 0/0/30`、`Preview == "會在 今天 14:50 提醒"`、`CanConfirm`、`Date == 2026-12-11`、`Hour == "09"`、`Minute == "00"`、`MinuteChoices` 是 60 項 "00"～"59"、`HourChoices` 是 24 項。
  - `Duration_AllZero_NeedsOneMinute`：三個都 0 → `Preview == "至少要 1 分鐘"`、`HasProblem`、`!CanConfirm`、`Confirm() == null`。
  - `Duration_Empty_CountsAsZero`：`Minutes = null`、`Hours = 2` → `Confirm() == 16:20`。
  - `Duration_OverAYear`：`Days = 365, Hours = 1` → 「最多一年內」。
  - `Time_Past`：`UsesTime = true`、`Date = 今天`、`Hour = "08"` → 「這個時間已經過了」。
  - `Time_NoDate`：`UsesTime = true`、`Date = null` → 「還沒選日期」。
  - `Time_Picked`：`UsesTime = true`、`Date = 12/12`、`Hour = "14"`、`Minute = "37"` → `Preview == "會在 12/12 14:37 提醒"`、`Confirm() == 2026-12-12 14:37 +08:00`。
  - `Confirm_UsesTheTimeWhenPressed`：`UsesTime`、今天 14:22 → 時間前進 5 分鐘 → `Confirm() == null`、`Preview == "這個時間已經過了"`。
- [ ] **Step 2: 畫面測試**（`NotificationsViewTests.Snooze.cs`，現在 10:00）：
  - `Reading_CustomSnooze_Duration_Snoozes`：選單按「自訂…」→ 出現 `SnoozeDialog`；天 1、小時 2 → 按「設定提醒」→ 小視窗關掉、那一則的 `RemindAt` 是現在加 1 天 2 小時、清單上方寫「會在 明天 12:00 提醒」。
  - `Reading_CustomSnooze_Time_Snoozes`：選「指定時間」、日期後天、14:37 → 按 Enter → `RemindAt` 對。
  - `Reading_CustomSnooze_OtherRowIsLocked`：一開始指定時間那一列的日期、時、分 `IsEffectivelyEnabled == false`；選了之後換多久之後那三個數字框不能改。
  - `Reading_CustomSnooze_Problem_DisablesTheButton`：分鐘改 0 → 那一行「至少要 1 分鐘」、「設定提醒」不能按、按 Enter 小視窗還開著。
  - `Reading_CustomSnooze_Cancel_ChangesNothing`：按 Esc → 小視窗關掉、還在閱讀畫面、那一則沒有 `RemindAt`。
  - `CustomSnooze_EveryLook_IsDrawn`：各外觀的淺色、深色存 `snooze-dialog-{style}-{mode}.png`，日期顯示 `2026/12/7` 這種寫法。
- [ ] **Step 3: 跑測試看失敗**（先 build），預期編譯失敗（類別不存在）。
- [ ] **Step 4: 實作** ViewModel、小視窗、`ReadingView` 的「自訂…」接上：按了用 `TopLevel` 的 `Window` 當 owner 打開；回傳時間就 `SnoozeUntil`，取消就把焦點放回時鐘按鈕。`CalendarDatePicker` 用 `SelectedDateFormat="Custom"`、`CustomDateFormatString="yyyy/M/d"`。原因那一行有原因時用 `DeskKitProblemBrush` 的顏色，和「匯入設定」的 `TextBlock.problem` 一樣。
- [ ] **Step 5: 跑測試看通過**，`-class DeskNotifier.App.Tests.CustomSnoozeViewModelTests` 和 `-class DeskNotifier.App.Tests.NotificationsViewTests -method "*Snooze*"`，預期全部通過；看截圖。
- [ ] **Step 6: Commit** 列出上面的檔案，訊息 `feat: 稍後提醒的「自訂…」，可以設多久之後或指定時間`。

### Task 4: 文件、版本、全部測試

**Files:**
- Modify: `CHANGELOG.md`、`Directory.Build.props`（0.13.0）、`docs/superpowers/specs/2026-12-10-snooze-design.md`（「不做」拿掉「自己選日期和時間」，選單的圖加「30 分鐘後」「自訂…」並指向新的設計文件）
- Create: `docs/snooze-custom-acceptance.md`

- [ ] **Step 1:** 寫版本紀錄、驗收步驟（選單、多久之後、指定時間、設不了的四種、取消）、改舊設計文件。
- [ ] **Step 2:** 跑全部測試 `dotnet test DeskNotifier.slnx --nologo`，預期 0 失敗。
- [ ] **Step 3: Commit** 列出文件，訊息 `docs: 0.13.0 版本紀錄、自訂稍後提醒的驗收步驟`。
