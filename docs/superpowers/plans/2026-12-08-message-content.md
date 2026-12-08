# 閱讀內文：實作計畫

日期：2026-12-08。設計在 `docs/superpowers/specs/2026-12-07-message-content-design.md`（下面叫「設計」），照第 16 節分三步。

使用者 2026-12-08 說「沒有遇到真的非得要我確認的部分就不要停下來」，設計第 20 節的提案和主控決定照寫的做，不再逐題問。

## 分支

| repo | 分支 | 起點 |
|---|---|---|
| deskkit | `feature/message-content` | `feature/modern-look`（外觀第一批） |
| desk-notifier | `feature/message-content` | `feature/modern-look` 21a296e |
| desk-notifier-plugins | `feature/message-content` | `main` e1a9ba5 |

外觀第一批還沒合回原本的分支，所以從外觀的分支開。閱讀畫面直接用外觀第一批的圓角、滑鼠移過的底色和 `Entrance`（換頁動畫）。

## 第 1 步：主程式和純文字

### Task 1：試做連結（設計第 16 節）

- DeskKit.UI 的測試裡建一個 `SelectableTextBlock`，文字中間夾兩個 `InlineUIContainer` 連結按鈕。
- 驗四件事：Tab 順序、窄的時候換行、Enter 觸發、其他文字能選取。
- 不通過就照設計第 21 節的備案甲、乙。結果寫在這份計畫最後面。

### Task 2：DeskKit.Core

- `DeskKit.Core.Text.MultilineText.Clean`：設計第 9.1 節的多行整理，回傳文字和有沒有截斷。
- `DeskKit.Core.Text.RichText`：區塊和片段的 record（第 10.1 節）。
- `DeskKit.Core.Text.PlainTextBlocks.Parse`：純文字轉區塊，網址變連結（第 10.3 節）、上限（第 10.1 節）。
- `DeskKit.Core.Storage.EncryptedFolder`：一個資料夾的加密小檔，名稱的 SHA-256 當檔名，`purpose` 綁名稱。寫、讀、刪、全部刪、刪掉不在名單上的。

### Task 3：DeskKit.UI

- `RichTextView`：畫段落、換行、連結（先做這三種，其他第 2 步補）。連結事件帶網址和顯示文字。tooltip 顯示 punycode 網址，最多 300 字。
- `SideNav.ItemInvoked`：點了某一列就觸發，點已選取的那一列也觸發。

### Task 4：PluginSdk 和整理

- `MessageContent`、`ContentAttachment`、`ContentFormat`、`NotificationItem.Content`（第 8.1 節）。
- 版本 0.3.0（`Directory.Build.props`）。
- `DeskNotifier.Core`：`ContentCleaner`（第 9.1 節），內文檔的 JSON 讀寫。

### Task 5：ContentStore 和 NotificationCenter

- `NotificationStore`：`HasReceived`（收過嗎）、`notifications.dat` 不寫 `Content`。
- `ContentStore`：寫、讀、背景刪除（一批 100、鎖裡再確認）、`ForgetConnection`、啟動清理。
- `NotificationCenter`：`_contentGate`、`Publish` 先寫內文再 `Add`、`FollowTheList` 交出不見的、`LoadContent`、`ReadRequested`、`SafeAddress` 公開。
- 連結判斷 `LinkCheck`（第 7.6 節）。

### Task 6：閱讀畫面

- `ReadingViewModel`、`NotificationsView` 裡疊一塊閱讀畫面。
- 清單點一則改成打開閱讀畫面。返回、Esc、Alt+←、滑鼠側鍵。焦點、捲動位置。
- 系統通知打開閱讀畫面、`_kept`。
- 連結確認視窗、打開 `http`。
- 左側選單點任何一列關掉閱讀畫面。

### Task 7：示範插件和文件

- `samples/DemoPlugin` 送純文字內文和附件。
- `docs/writing-plugins.md` 加「完整內文」。
- 設計第 19 節列的其他文件。

## 第 2 步：Markdown 和 Mattermost

- `DeskNotifier.Core`：Markdig 1.6.0、`MarkdownBlocks`（第 10.2 節），`Architecture.Tests` 表格。
- `RichTextView` 補標題、清單、引言、程式碼、表格、分隔線。
- Mattermost 插件：`Content`、卡片、`metadata.files`、REST 16 MB、WebSocket 4 MB、0.3.0。

## 第 3 步：Mail2000

- 先查 MimeKit 5.0.0 的 `HtmlToText`，沒有要的屬性就用 `HtmlTokenizer` 備案。
- `IMailServer` 加抓內文、`ImapMailServer` 實作、上限（第 13.4 節）、0.3.0。

## 驗證

- 三個 repo 全測。
- 重新產生 `artifacts/looks` 截圖，加閱讀畫面。
- 用另一個資料夾啟動開發版，示範插件送一則，點開、返回、點系統通知。
- 驗收文件 `docs/stage4-message-content-acceptance.md`（設計第 18 節）。

## 結果

- Task 1 試做：`InlineUIContainer` 的連結 Tab、Enter、換行都過，但同一段的文字用滑鼠拖曳選不起來（同樣的段落拿掉連結按鈕就選得起來），複製出來的文字在連結的位置是 U+FFFC。照設計第 21 節改用備案甲：連結用 `Run` 畫，自己判斷點到哪個連結，鍵盤在段落裡一個一個連結走，焦點外框自己畫。
- Task 5：「先確認收過、再寫內文檔、再加進清單」放在 `ContentStore.Add` 裡，`NotificationCenter` 只呼叫它。順序和設計第 9 節一樣。
- Task 6：系統通知點一則改成發 `ReadRequested`，不再打開瀏覽器。左側選單點「插件」「設定」不關閱讀畫面，點通知的地方（連同已經選到的那一列）才關。
- Task 6：在閱讀畫面刪掉一則，清單要等通知中心的事件才拿掉那一則。回到清單放焦點的工作排在 `Background`，才不會放回要拿掉的那一則。
- Task 7：示範插件送內文，所以 `MinimumHostVersion` 改成 0.3.0。`PluginPackerTests` 打包用的主程式版本跟著改成 0.3.0。插件版本留在 0.1.0，安裝和更新的測試拿它當舊版。
- Task 7：設計第 19 節裡 Mattermost 和 Mail2000 設計文件要改的地方，在第 2、3 步改插件時一起改。
- 第 2 步：Mattermost 插件的版本在「通知內容」三選一（e1a9ba5，還沒發布）就已經是 0.3.0，這次只把 `MinimumHostVersion` 改成 0.3.0，版本不再往上加。
- 第 2 步：Markdown 超過 2000 個區塊時，在每個清單項目之前就檢查上限，剩下的原文從那一項的位置開始併進最後一段。
- 第 3 步：MimeKit 5.0.0 的 `HtmlToText` 有 `OutputLinkUrls`、`OutputImageAltText`、`MaxInputLength`、`MaxElementDepth`，不用 `HtmlTokenizer` 備案，`Content.Format` 一律 `PlainText`。
- 第 3 步：MailKit 的 `Attachments` 只列 disposition 是 attachment 的段落，內嵌圖片不算附件。大 5 碼要先登記 `CodePagesEncodingProvider`。
- 第 3 步：一輪 16 MB 的上限用「已經抓的 + 這一封最多會抓的」判斷，超過就不抓，所以實際抓到的合計不會超過 16 MB。
- 驗證：三個 repo 全測，deskkit 1110（7 略過）、desk-notifier 1322（8 略過）、plugins 434，0 失敗。`artifacts/looks` 加了 `rich-text-*`（deskkit，每一種外觀組合都檢查對比）和 `reading-*`（desk-notifier）。
- 驗證：真的視窗用 `--data-folder` 啟動開發版，使用者幫忙裝好示範插件。點開、返回、點系統通知要使用者在視窗上操作，結果還沒回來。
