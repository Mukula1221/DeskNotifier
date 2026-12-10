# 小問題修正、勾選後加星號和稍後提醒 實作計畫

**Goal:** 修掉會影響使用者的延後小問題，清單的勾選列可以一次加星號、一次稍後提醒。

**Architecture:** Mattermost 插件的三個修正在 `desk-notifier-plugins`，發 0.3.2。主程式的合併通知修正和勾選列功能在 `desk-notifier`，發 0.15.0。稍後提醒選單從閱讀畫面抽成共用的 `SnoozeMenu`，閱讀畫面和勾選列都用它。

**Tech Stack:** .NET 10、Avalonia 12、xUnit v3。

**Spec:** 星號照 `docs/superpowers/specs/2026-12-11-star-design.md`。勾選列的行為照這份計畫的「規則」。

## 規則

- 勾選列的按鈕順序和每一則右邊、閱讀畫面一樣：星號、已讀未讀、稍後提醒、刪除，最後是「取消選取」。
- 「加星號」：勾選的有一則沒星號就寫「加星號」，全部都有就寫「移除星號」。回收桶沒有這顆。按了之後勾選留著，和「標成已讀」一樣。在「已加星號」移除星號的先留在清單上，離開再回來才不見。
- 「稍後提醒」：只在收件夾（所有通知、各插件、已加星號）顯示。選單和閱讀畫面一樣，但沒有「取消提醒」。選了之後勾選的移到「稍後提醒」，勾選清掉，焦點移到下一則，訊息列寫「會在 明天 09:00 提醒」（一則）或「3 則會在 明天 09:00 提醒」（多則），按「復原」全部回到原本的樣子。
- 合併通知被讀掉或收回後 10 秒內再來一則，跳那一則本身，不跳「有 1 則新通知」。

### Task 1: Mattermost 插件三個修正（desk-notifier-plugins）

- 網址前面直接接中文（「請看https://example.com/@ming」）也當成網址，網址裡的 @ming 不算提到你。`MentionDetector.AutoLink` 的 `\b` 改成 `(?<![A-Za-z0-9])`。
- 主機送來沒有識別碼的刪除事件時不處理，不然所有不是回覆的通知都會被收回。`MattermostRunner.HandleDeleted`。
- `TokenCache.Remove` 只在存的 token 和要移除的一樣時才移除，舊的執行晚一步登出時不會清掉新登入的 token。
- 測試：`MentionDetectorTests`、`MattermostRunnerTests`。版本 0.3.2，CHANGELOG 寫一段。

### Task 2: 合併通知只剩一則時跳那一則本身（desk-notifier）

- `NotificationCenter.Toasts.cs` 的 `Appear`：合併中但合併的只剩這一則時，改跳這一則，結束合併。
- 測試：`NotificationCenterTests` 加一個「合併通知讀完後 10 秒內再來一則」。

### Task 3: 勾選列加星號

- `NotificationsViewModel`：`StarSelectedText`、`StarSelected()`，跟著 `MarkSelectedText` 一起通知改變。
- `NotificationsView.axaml`：勾選列第一顆，回收桶不顯示。
- 測試：`NotificationsViewTests.Star.cs`。

### Task 4: 勾選列稍後提醒

- 新增 `Views/SnoozeMenu.cs`：放五個選項位置和「自訂…」，打開時重算。閱讀畫面改用它。
- `NotificationsViewModel`：`SnoozeSelected(DateTimeOffset at)`，`Snoozed` 事件和 `UndoSnooze` 改成一次多則。
- `NotificationsView`：勾選列的「稍後提醒」按鈕和選單、自訂小視窗、訊息列。
- 測試：`NotificationsViewTests.Snooze.cs`。

### Task 5: 文件和版本

- 主程式 0.15.0：CHANGELOG、`docs/selection-star-snooze-acceptance.md`。
- 全部測試、合回 main、打包。
