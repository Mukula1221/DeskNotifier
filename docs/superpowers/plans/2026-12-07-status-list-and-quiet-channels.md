# 拿掉左下角狀態清單、Mattermost 頻道改成預設通知 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 主視窗左側選單下方不再列出每個插件的狀態。Mattermost 插件的頻道設定反過來：沒勾的頻道和之後加入的頻道，每則訊息都通知。

**Architecture:** 狀態清單只在主視窗的版面和 `MainViewModel` 裡，整段拿掉。插件的狀態仍看得到：「插件」畫面左欄每個插件的圖示，和右下角的常駐圖示。Mattermost 換一個新的設定欄位，存在新的 key。判斷規則從「頻道有勾才每則都跳」改成「頻道沒勾就每則都跳」。靜音頻道一律不跳，拿掉「靜音但有指定就跳」的例外。

**Tech Stack:** C#/.NET 10、Avalonia、xunit.v3。

**Spec:** 使用者 2026-12-07 的決定（下面「Global Constraints」第一段）。要跟著改的設計文件：
- `desk-notifier/docs/superpowers/specs/2026-12-03-desk-notifier-design.md` 第 212 行
- `desk-notifier/docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md` 第 2、5、6 節

## Global Constraints

- 使用者 2026-12-07 決定：
  - 拿掉主視窗左側選單下方的插件狀態清單。
  - Mattermost 的頻道設定沿用勾選清單，意思反過來。勾的頻道才不每則通知。沒勾的頻道、之後新加入的頻道，每則訊息都通知。
  - 不新做 radio button 元件。
  - 靜音頻道照樣不跳。
  - Mail2000 不改。它的「不用跳通知的資料夾」本來就是新資料夾預設會跳。
- Mattermost 的新欄位：key 是 `quietChannels`，標題是「這些頻道不用每則都通知」，`FieldKind.MultiChoice`，`LoadsChoices = true`，不必填，沒有 Help。
- 舊的 `channels` 欄位整個拿掉。存著的舊值不讀、不搬。舊值是「要通知的頻道」，搬過來會變成相反的意思。
- 畫面和通知的文字照本計畫寫，一字不改。
- 分支：
  - `desk-notifier`：`feature/stage2-main-app`（Task 1、Task 3）。
  - `desk-notifier-plugins`：從 `main` 開 `feature/mattermost-quiet-channels`（Task 2）。不要開在 `feature/mail2000-plugin` 上。
- git 一律用 `git -c safe.directory=*`。commit 只 add 列出的檔案，訊息結尾加 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。作者應該是 `Mukula1221`，不是的話停下來回報。不 push。
- 跑測試：`desk-notifier` 用 `dotnet test DeskNotifier.slnx`，`desk-notifier-plugins` 用 `dotnet test DeskNotifier.Plugins.slnx`。改到哪個 repo，那個 repo 全部要過。
- 不碰 `desk-notifier/artifacts/app-win`、正在跑的 Desk Notifier、`%LOCALAPPDATA%\DeskNotifier`、Windows 認證管理員，不連真的 Mattermost。
- 程式碼註解和文件用繁體中文，照 CLAUDE.md：只寫「為什麼」、反直覺的處理、陷阱。一則註解講一件事。

## Review Focus

1. 使用者的設定檔還存著舊的 `channels` 值：新版不讀，所有頻道照「沒勾」處理。設定畫面打開、存檔都不出錯（Task 2）。
2. 靜音頻道裡帶 `force_notification` 的訊息：照網頁版的規則照樣跳，和沒靜音的頻道一樣判斷（Task 2）。
3. 私訊和群組私訊：不在頻道清單裡，照舊歸成「私訊」「群組訊息」，不會因為規則反過來而變成「頻道訊息」（Task 2）。
4. 沒勾的頻道裡，你沒追蹤的討論串有新回覆：不跳。「每則都通知」只算直接發在頻道裡的訊息（Task 2）。
5. 移除狀態清單後，插件狀態改變不再觸發主視窗任何更新：`MainViewModel` 不再訂閱 `Plugins.Changed`，Dispose 也不留取消訂閱的殘骸（Task 1）。

---

### Task 1: 拿掉主視窗左下角的狀態清單

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.App/Views/MainWindow.axaml:51-64`（主視窗版面，拿掉 `StatusList`）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/MainViewModel.cs`（主視窗的資料：拿掉 `PluginStatus`、`Statuses`、`ReadStatuses`、`OnPluginsChanged` 和它的訂閱、取消訂閱）
- Modify: `desk-notifier/docs/superpowers/specs/2026-12-03-desk-notifier-design.md:212`
- Modify: `desk-notifier/docs/stage2-acceptance.md` 第 21 項
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`、`PluginsViewTests.cs`

**Interfaces:**
- Produces: `MainViewModel` 不再有 `Statuses` 屬性，`PluginStatus` record 刪掉。`StatusKind`、`StatusKinds` 留著，「插件」畫面左欄的圖示還在用。

- [ ] **Step 1: 改測試**
  - `NotificationsViewTests.Window_HasThreePages_AndPluginStatus` 改名成 `Window_HasThreePages_AndNoStatusList`。原本對狀態清單的斷言，改成主視窗裡找不到名叫 `StatusList` 的控制項，左側選單也沒有「示範插件 正常」這類文字。
  - `PluginsViewTests` 第 1789 行等 `window.ViewModel.Statuses` 的地方，改成等「插件」畫面左欄的名稱和狀態：`PluginsViewModel.Items` 每一列的 `StatusText`，或直接用同一個測試前面已經在等的 `PluginNames(page)`。斷言照樣是兩個插件都換成新名稱、狀態是「已停用」。
- [ ] **Step 2: 跑 `dotnet test DeskNotifier.slnx --filter "FullyQualifiedName~Window_HasThreePages_AndNoStatusList"`，確認失敗（還找得到 `StatusList`）**
- [ ] **Step 3: 拿掉 `MainWindow.axaml` 的 `StatusList` 和 `MainViewModel` 裡只為它存在的程式**
  - `MainViewModel` 的 summary 拿掉「插件的狀態」。
  - 拿掉之後，`DeskNotifier.App` 裡沒有人用的 using、style 一起拿掉。`Path.status` 的 style 「插件」畫面還在用，不要刪。
- [ ] **Step 4: 改文件**
  - 總設計第 212 行改成：「插件的狀態看「插件」畫面左欄每個插件的圖示，滑鼠移上去顯示具體狀況。右下角的常駐圖示在有插件要處理時會變樣子。」
  - 第二階段驗收第 21 項的「預期」：拿掉「和左下角的狀態」。
- [ ] **Step 5: 跑 `dotnet test DeskNotifier.slnx`，全部通過**
- [ ] **Step 6: Commit**

```bash
git add src/DeskNotifier.App/Views/MainWindow.axaml src/DeskNotifier.App/ViewModels/MainViewModel.cs tests/DeskNotifier.App.Tests/NotificationsViewTests.cs tests/DeskNotifier.App.Tests/PluginsViewTests.cs docs/superpowers/specs/2026-12-03-desk-notifier-design.md docs/stage2-acceptance.md
git commit -m "feat: 拿掉主視窗左下角的插件狀態清單"
```

---

### Task 2: Mattermost 沒勾的頻道每則都通知

**Files:**
- Modify: `desk-notifier-plugins/src/Mattermost/MattermostPlugin.cs:48,58`（設定欄位和「載入清單」）
- Modify: `desk-notifier-plugins/src/Mattermost/MattermostRunner.cs:43,58,476`（讀設定、傳給判斷規則）
- Modify: `desk-notifier-plugins/src/Mattermost/Rules/MessageClassifier.cs`（判斷一則訊息要不要跳）
- Test: `desk-notifier-plugins/tests/Mattermost.Tests/MattermostPluginTests.cs`、`MattermostRunnerTests.cs`、`Rules/MessageClassifierTests.cs`

**Interfaces:**
- Produces:
  - `MessageFacts` 的 `IReadOnlySet<string> WatchedChannelIds` 改名成 `IReadOnlySet<string> QuietChannelIds`，意思是「勾了不用每則通知的頻道」。
  - `MessageCategory.WatchedChannel` 名稱不改，通知種類照舊是 `("則", "頻道訊息")`。
  - 欄位 key `quietChannels`，`LoadChoicesAsync` 只接受 `quietChannels`，其他丟 `ArgumentException`。

`MessageClassifier.Classify` 改後的規則（取代第 37–43 行和第 50 行）：

1. 自己發的、系統訊息：照舊。
2. 靜音頻道，而且不是 `ForceNotification`：一律 `null`。包含私訊、提到你、討論串回覆、把你加進頻道。
3. 其他照舊：加進頻道 → `Mention`；私訊 → `Direct`；群組 → `Group`；提到你 → `Mention`；追蹤的討論串回覆 → `ThreadReply`。
4. 不是回覆，而且頻道不在 `QuietChannelIds` → `WatchedChannel`。
5. 其餘 `null`。

- [ ] **Step 1: 改測試**
  - `MessageClassifierTests`：
    - `UnquietChannel_EveryPostNotifies`：一般頻道、沒勾、沒有 @你、不是回覆 → `WatchedChannel`。
    - `QuietChannel_PostWithoutMention_IsSkipped`：勾了 → `null`。
    - `QuietChannel_Mention_StillNotifies`：勾了、@你 → `Mention`。
    - `MutedChannel_NothingNotifies`：靜音、沒勾。直接發言、追蹤的討論串回覆、@你、把你加進頻道，四種都是 `null`。
    - `MutedChannel_ForceNotification_IsJudgedLikeUnmuted`：靜音、`ForceNotification`、沒勾、沒有 @你 → `WatchedChannel`。
    - `UnquietChannel_ReplyInThreadYouDontFollow_IsSkipped`：沒勾、回覆、沒追蹤 → `null`。
    - `DirectAndGroup_StayDirectAndGroup`：私訊、群組，沒有 @你 → `Direct`、`Group`。
    - 原本「靜音但指定就跳」的測試（對應舊設計第 6 節第 3 條的例外）刪掉。
  - `MattermostPluginTests`：欄位清單的斷言改成 `quietChannels`、「這些頻道不用每則都通知」。`LoadChoices` 用 `quietChannels`，別的 key 丟 `ArgumentException`。
  - `MattermostRunnerTests`：
    - `OldChannelsValue_IsIgnored`：設定只有舊的 `channels` = 某頻道，另一個頻道發的一般訊息照樣跳。
    - 原本靠 `channels` 指定頻道的測試，改用 `quietChannels` 的反向寫法。
- [ ] **Step 2: 跑 `dotnet test DeskNotifier.Plugins.slnx --filter "FullyQualifiedName~Mattermost"`，確認新測試失敗**
- [ ] **Step 3: 實作**
  - 欄位照 Global Constraints。
  - `MattermostRunner` 讀 `context.Values.List("quietChannels")`。
  - `MessageClassifier` 照上面的規則。`MessageFacts` 的 param 說明改成「設定欄位『這些頻道不用每則都通知』」。
- [ ] **Step 4: 跑 `dotnet test DeskNotifier.Plugins.slnx`，全部通過**
- [ ] **Step 5: 重新打包 Mattermost 插件，照 README 的指令，`artifacts` 裡有新的 `Mattermost-0.1.0.dnplugin`**
- [ ] **Step 6: Commit**

```bash
git add src/Mattermost/MattermostPlugin.cs src/Mattermost/MattermostRunner.cs src/Mattermost/Rules/MessageClassifier.cs tests/Mattermost.Tests/MattermostPluginTests.cs tests/Mattermost.Tests/MattermostRunnerTests.cs tests/Mattermost.Tests/Rules/MessageClassifierTests.cs
git commit -m "feat: Mattermost 沒勾的頻道每則都通知，新加入的頻道不用設定"
```

---

### Task 3: Mattermost 設計文件和驗收文件跟著改

**Files:**
- Modify: `desk-notifier/docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md`
- Modify: `desk-notifier/docs/stage3-mattermost-acceptance.md`

**Interfaces:**
- Consumes: Task 2 的欄位名稱和判斷規則。

- [ ] **Step 1: 改設計文件**
  - 第 14 行「使用者指定的頻道，每則新訊息都跳」改成「使用者加入的頻道，每則新訊息都跳。使用者勾成『不用每則都通知』的除外」。
  - 第 74 行欄位表：「這些頻道不用每則都通知」，key `quietChannels`，說明「從主機列出使用者加入的頻道，不含私訊和群組私訊。勾的頻道只跳提到你和追蹤的討論串。沒勾的、之後新加入的，每則訊息都跳。可以不選」。
  - 第 90 行通知內容表：「指定頻道」改成「沒勾的頻道」。
  - 第 114 行第 3 條：拿掉「在插件裡指定了那個頻道才跳」和最後的「例外：…」那句。改成靜音的頻道、私訊、群組私訊一律不跳，帶 `force_notification` 的除外。
  - 第 118 行第 7 條：「指定頻道的『每則都通知』」改成「沒勾的頻道的『每則都通知』」。
  - 文件開頭「日期：…」那段後面加一句：「2026-12-07 使用者決定頻道設定改成預設通知，欄位改成『這些頻道不用每則都通知』，靜音頻道一律不跳」。
- [ ] **Step 2: 改驗收文件**
  - 第 3 項（第 59 行）：點的欄位改成「這些頻道不用每則都通知」。
  - 第 5 項（第 73 行）第 4 小項：改成「另外選一個你沒勾的頻道，請同事直接在頻道發言 → 跳，種類『頻道訊息』。再把這個頻道勾進『這些頻道不用每則都通知』，按『儲存』，請同事再發一則沒有 @你 的 → 不跳」。
  - 第 6 項（第 83 行）：(a) 改成「在你勾進『這些頻道不用每則都通知』的頻道」。(b) 拿掉「那個頻道不能在插件的…裡」。
  - 第 16 項（第 132–134 行）：標題改成「靜音頻道都不跳」。做：「測試頻道」在網頁設成靜音，插件裡不要勾它。你追蹤一個在這個頻道的討論串。請同事 (a) 直接在頻道發言 (b) 在討論串回覆 (c) 在頻道 @你。做完取消靜音，不然會影響第 18 項。預期：三件都不跳。
  - 第 18 項（第 144 行）：「也不在插件的指定頻道裡」改成「而且已經勾進『這些頻道不用每則都通知』」，因為要驗的是 @here，不能被「每則都通知」蓋掉。做完把勾拿掉。
  - 第 20 項（第 156–158 行）：「你指定的頻道」改成「你沒勾的頻道」。第 3 小項「這個頻道沒有在插件的指定頻道裡」拿掉。
  - 前面「事前準備」或其他項目提到「指定頻道」的地方，照同一個意思改。
  - 寫法照使用者的規則：句子短，一句一事，畫面名稱照畫面上的寫。
- [ ] **Step 3: 在 `desk-notifier` 用 `git grep -n "每則訊息都通知\|指定頻道\|指定的頻道" -- docs` 確認只剩歷史紀錄性質的地方（例如 `.superpowers` 以外的計畫檔不改）**
- [ ] **Step 4: Commit**

```bash
git add docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md docs/stage3-mattermost-acceptance.md
git commit -m "docs: Mattermost 頻道改成預設通知，設計和驗收文件跟著改"
```
