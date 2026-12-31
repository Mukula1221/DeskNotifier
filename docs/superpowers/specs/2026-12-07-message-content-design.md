# 閱讀內文：在 Desk Notifier 裡看信和訊息的內容

- 日期：2026-12-07。子專案 2「閱讀內文」的設計，主程式升到 0.3.0。
- 依據：研究報告 `2026-12-07-message-content.md`（同一個資料夾）。使用者在報告第 11 節照建議決定了 9 題，這份文件照那 9 題寫，不再重新討論。
- 前提：子專案 1「收件夾回收桶」（`feature/inbox-and-trash`）已經併進來。這份文件用到的東西都是子專案 1 做的：「所有通知」和「回收桶」畫面、左側選單、底部訊息列 `MessageBar`、確認視窗 `ConfirmDialog`、通知檔第 2 版、插件的 `MarkDeleted`（主程式 0.2.0）。
- 子專案順序：1 收件夾回收桶 → **2 閱讀內文（這份，主程式 0.3.0）** → 3 插件更新與可以安裝（主程式 0.4.0）→ 4 安裝檔與主程式自我更新。
- 狀態：使用者 2026-12-07 同意定案。開子專案 2 的分支時搬進 `docs/superpowers/specs/` 並 commit，再寫實作計畫。

標記和其他設計文件一樣：

- 【已決定】使用者明講的，出處是研究報告第 11 節。
- 【提案】寫這份文件時決定的，使用者可以改。第 20 節列出全部。
- 【主控決定】負責協調的 agent 看過實作前的檢查結果後決定的，不是使用者決定的，使用者可以改。第 20 節列出全部。
- 【未驗證】還沒實際測過或沒找到官方說法，動手時要先測。第 21 節列出全部。
- 【估算】自己算的數字，沒有量過。

這份文件會跟著 repo 公開，所以例子一律用 `example.com` 和編出來的人名、資料。

---

## 1. 為什麼做

現在「所有通知」畫面每一則只有兩行：標題（寄件人，或「誰 在 哪個頻道」）和一行預覽（Mail2000 是主旨，Mattermost 是訊息開頭）。點一則就用瀏覽器打開網頁。

使用者想直接在 Desk Notifier 裡看 Mail2000 的信和 Mattermost 的訊息內容。理由有三個：

- Mail2000 找不到直接連到某封信的網址，點下去只開到信箱首頁，還要自己找那封信。
- Mail2000 在公司外面要先連 VPN 才打得開網頁，Desk Notifier 已經收到的信卻看不到內容。
- 看一眼內容就知道要不要處理，不用每次開瀏覽器。

使用者另外要求「程式要優雅、安全、快」，並要有一個每個插件都用同一種寫法的內文介面。

## 2. 目標

1. 在「所有通知」、單一插件或「回收桶」點一則通知，清單換成閱讀畫面，看得到完整內文。按「返回」回到清單原本的位置。【已決定】
2. 點 Windows 跳出來的系統通知，打開 Desk Notifier 的閱讀畫面，不開網頁。【已決定】
3. Mattermost 的訊息照 Markdown 顯示粗體、清單、引言、程式碼、連結、表格。Mail2000 的信顯示成文字和連結。【已決定】
4. 附件列出名稱和大小。
5. 內文在插件送通知時一起帶來，加密存在電腦上。沒網路、沒連 VPN、插件停用時也看得到。【已決定】
6. 插件介面只加一個有預設值的屬性。舊插件不用改、不用重新編譯。
7. 安全來自「畫不出危險的東西」：閱讀畫面沒有任何會連網或跑程式的元件。
8. 清單、標成已讀、刪除、存檔的速度和現在一樣。

## 3. 不做

- **打開時才向插件要最新內文**（`IMessageContentSource`）。介面寫在第 8.3 節，這次不放進 SDK，也不實作。【已決定】
- **內嵌瀏覽器**（WebView）顯示 HTML 信的原本排版。要看排版就按「打開網頁」。【已決定】
- **Mattermost 訊息被編輯後更新內文。** 閱讀畫面顯示收到時的版本。【已決定】
- **打開附件。** 可以下載和看圖片，見 [圖片、影片和附件](2026-12-31-comment-images-design.md)。不會直接打開其他檔案。
- **顯示信裡的圖片。** 網路上的圖片、信裡內嵌的圖片（`cid:`）都不顯示。GitLab、GitHub、Jira、Mattermost 上傳的圖片會顯示，見 [圖片、影片和附件](2026-12-31-comment-images-design.md)。
- **搜尋內文。** 搜尋框照舊只找標題和一行預覽。內文在另外的檔案裡，搜尋要讀幾千個檔，會拖慢搜尋。【提案】
- **清單那一行的 Markdown。** 清單的預覽照舊顯示原文，例如 Mattermost 的 `**測試**` 還是看得到星號。
- **Mattermost 的表情符號、`@名字`、`~頻道` 換成圖或連結。** 照原文顯示。【提案】
- **回覆、轉寄。** 主設計第 2 節「工具只讀取」不變。

## 4. 不能變成的樣子

- **打開一則通知就連網。** 不載入任何圖片、CSS、字型，也不向插件或伺服器要任何東西。留言裡上傳到那個服務的圖片例外，打開時會請插件去下載，只有那個服務知道。打開信不能讓寄件人知道你看了。
- **內文出現在 log、checkpoint、設定檔、匯出檔、例外訊息。** 連附件的檔名也不行。
- **內文存成沒加密的檔案。** 也不能塞進 `notifications.dat` 讓整份通知檔變大。
- **清單變慢、存檔變慢。** 啟動、換地方、捲動、標成已讀、刪除的時間和現在一樣。
- **永久刪除或換帳號之後，內文還留在電腦上。**
- **連結騙人。** 顯示「https://bank.example」，按下去卻打開別的網站，使用者事先看不出來。
- **舊插件壞掉，或新插件在舊主程式上畫出沒檢查過的東西。**
- **Mail2000 的信因為抓內文變成已讀。**

## 5. 限制

### 5.1 插件介面只能增加

照 `INotifierPlugin.cs`、`NotificationItem.cs` 開頭的說明和主設計第 10 節：

- record 只加有預設值的 `init` 屬性，不改位置參數。
- 介面只加有預設實作的成員。
- 用到新東西的插件，`MinimumHostVersion` 要調高。這次是 **0.3.0**。主程式的 `Directory.Build.props` 從 0.2.0 改成 0.3.0。
- 新型別只能在 `RunAsync` 或 `PollAsync` 裡用到。插件在建構式、`Info`、`Fields` 就用到的話，舊主程式連插件都載入不了，只能說「可能要更新主程式」（`PluginInfo.cs` 的說明）。

### 5.2 DeskKit 的規則

照 `deskkit/CONTRIBUTING.md` 和主設計第 10 節：

- DeskKit 不能出現通知、信件、訊息、插件、Mattermost、Mail2000 這些概念。
- `DeskKit.Core`、`DeskKit.Forms` 不裝第三方套件。`DeskKit.UI` 只能用 Avalonia 和 `CommunityToolkit.Mvvm`。
- 時間一律透過 `TimeProvider`。
- 公開的類別和方法都要有 XML 註解：做什麼、什麼時候丟例外、能不能從多個 thread 呼叫。
- 每個新類別要有 README 的用法說明和自動測試。

### 5.3 公開的 repo

三個 repo 都會公開。程式、測試、文件、測試資料都不能有公司名稱、內部主機、帳號、真的信件或訊息。測試資料一律手寫、用 `example.com`。

### 5.4 效能

- 收件夾設計第 13 節：畫面不能卡住，「標成已讀」從按下到畫面變化不超過 100 ms。
- 收件夾設計第 13 節的順序：新通知寫進檔案之後，`Publish` 才返回，插件才存 checkpoint。
- 子專案 1 Task 7c 的清單只建看得到的列，2000 則換地方中位數約 65 到 94 ms（`.superpowers/sdd/2026-12-07-inbox-and-trash/progress.md`）。這次不能讓這個數字變差。

## 6. 考慮過的做法

研究報告第 3、4、6、7 節比較過，使用者都選了建議的那一個。這裡只留結論和理由。

### 6.1 內文什麼時候拿

| 做法 | 結果 |
|---|---|
| 甲. 送通知時一起帶，加密存起來（**採用**）【已決定】 | 沒網路、插件停用都看得到，打開只要讀一個小檔。 |
| 乙. 打開時才向插件要 | Mail2000 每打開一封就要重新登入，沒連 VPN 就看不到。 |
| 丙. 甲加上「載入完整內容」 | 介面先寫進第 8.3 節，這次不做。 |

### 6.2 內文存在哪裡

| 做法 | 結果 |
|---|---|
| 塞進 `notifications.dat` | 每次標成已讀都要重寫整份檔。平均每則 3,000 字時一次存檔約 300 ms，超過 100 ms 的上限【估算，研究報告第 3.2 節】。 |
| 一則一個加密檔（**採用**） | 啟動、標成已讀、刪除只動 `notifications.dat`，大小和現在一樣。 |

### 6.3 怎麼畫

| 做法 | 結果 |
|---|---|
| 內嵌瀏覽器（`Avalonia.Controls.WebView`） | 關不關得掉 JavaScript、擋不擋得掉遠端要求都沒查到，還多一個約 100 MB 的瀏覽器程序【估算】。 |
| HTML 或 Markdown 的第三方畫面套件 | 官方的要授權金鑰，其他的會不會自己抓圖片沒查到。 |
| 轉成一組固定的區塊，用 Avalonia 內建的文字元件畫（**採用**）【已決定】 | 白名單以外的東西都變成文字，沒有元件能連網或跑程式。 |

### 6.4 閱讀畫面放哪裡

| 做法 | 結果 |
|---|---|
| 點了換成閱讀畫面，「返回」回清單，像 Gmail（**採用**）【已決定】 | 視窗縮到最小也放得下，內容區還有 512 寬（選單 224、視窗最小 736）。 |
| 清單右邊一塊閱讀窗格，像 Outlook | 扣掉左側選單只剩 464 寬，左右分割放不下。 |
| 在清單裡展開那一則 | 清單只建看得到的列，展開後高度一直變，捲動和焦點會亂。 |

---

## 7. 使用者看到的

### 7.1 從清單到閱讀畫面

「所有通知」畫面（和現在一樣）：

```
┌────────────┬──────────────────────────────────────────────────────────┐
│▾ 所有通知 2│ 所有通知  2 則未讀    [只看未讀] [搜尋]  全部標成已讀    │
│  Mattermost│ 今天                                                     │
│  Mail2000 1│ ● [圖示] 陳小華 私訊你                  2 分鐘前  ✉ 🗑   │
│  回收桶    │          測試環境好了，**今天下班前**看一下，帳號和網…   │
│ ────────── │ ● [圖示] 王小明                         1 小時前  ✉ 🗑   │
│  插件      │          [專案A] 週報                                    │
│  設定      │                                                          │
└────────────┴──────────────────────────────────────────────────────────┘
```

點「王小明」那一則，清單那一塊換成閱讀畫面，左側選單不變：

```
┌────────────┬──────────────────────────────────────────────────────────┐
│▾ 所有通知 1│ [← 返回]                      ☆  ✉  ⏰  🗑  [打開網頁] │
│  Mattermost│                                                          │
│  Mail2000  │ 王小明                                                   │  ← 標題 20，和「所有通知」一樣大
│  回收桶    │ [專案A] 週報                                             │
│ ────────── │ [圖示] Mail2000 · 今天 14:02 · 18 分鐘前                 │
│  插件      │ ──────────────────────────────────────────────────────── │
│  設定      │ 各位好，                                                 │
│            │                                                          │
│            │ 本週進度如下：                                           │
│            │ - 登入改版：測試中                                       │
│            │ - 報表匯出：等客戶確認                                   │
│            │                                                          │
│            │ 驗收清單 (https://example.com/checklist)                 │
│            │ ──────────────────────────────────────────────────────── │
│            │ 週報.xlsx  32 KB                                         │
│            │ 會議紀錄.docx  1.2 MB                                    │
└────────────┴──────────────────────────────────────────────────────────┘
```

點「陳小華 私訊你」那一則（Mattermost，Markdown）：

```
│ [← 返回]                      ☆  ✉  ⏰  🗑  [打開網頁] │
│                                                          │
│ 陳小華 私訊你                                            │
│ 測試環境好了，**今天下班前**看一下，帳號和網址如下…      │  ← 最多兩行
│ [圖示] Mattermost · 今天 15:40                           │
│ ──────────────────────────────────────────────────────── │
│ 測試環境好了，今天下班前看一下，帳號和網址如下：         │  ← 「今天下班前」是粗體
│ • 帳號：tester01                                         │
│ • 網址：https://test.example.com                         │  ← 網址可以點
```

### 7.2 閱讀畫面的每一塊

**上面一列**

- 左邊是「← 返回」，用 `Button.flat`。旁邊是「上一則」「下一則」，見 [上一則、下一則](2027-01-01-next-notification-design.md)。
- 右邊依序是星號、「標成已讀／標成未讀」、「稍後提醒」、「刪除」四個圖示按鈕，和「打開網頁」（`Button.primary`）。圖示按鈕和清單每一列右邊的長得一樣，滑鼠移上去的文字也一樣。
- 通知的網址打不開時（主程式的網址檢查不通過，例如插件給了 `http` 網址），不顯示「打開網頁」。【提案】

**標頭**

- 標題：20，和畫面的大標題一樣大。排不下時換行，最多六行。
- 標題下面：通知的 `Body`，最多兩行，每一行太長的用「…」截掉。清單那一列把兩行接成一行。【使用者 2026-12-09 決定】
  - Mail2000 第一行是主旨，第二行是信件內文的開頭。
  - Mattermost 在這裡只看得到訊息開頭，完整訊息在內文那一塊。這樣同一段文字不會在標頭和內文各出現一次全文。
- 最後一行：插件的小圖示和名稱，接著是完整的日期時間，用 `TextBlock.caption`。格式是「今天 14:02」「昨天 17:20」「12/1 09:05」，不同年份寫「2025/12/1 09:05」。前半段沿用 `RelativeTime.Day`。不到一天的後面再加「18 分鐘前」。【提案】
- 沒有內文的通知（舊插件、這次之前收到的通知），標題下面照樣最多兩行。內文那一塊顯示 `Body` 的全文，可以換行。【主控決定】
- 標頭下面一條分隔線，顏色用 `DeskKitLineBrush`。

**內文**

- Markdown 和純文字的畫法見第 10 節。
- 文字可以選取和複製（`SelectableTextBlock`）。一次只能選一段，跨段落的選取不支援。【提案】
- 字型、顏色沿用現在的文字樣式，跟著淺色深色和主題色走。字 15，行高 25，一行最寬 720。
- 沒有內文時，內文那一塊顯示 `Body` 的全文（最多 1000 字），可以換行。下面不另外加說明。
- 內文被截斷時（插件說只抓了開頭，或主程式截到 20,000 字），最後一段是「內容太長，只顯示開頭」，旁邊接一個「打開網頁」（`Button.flat.accent`）。網址打不開時只有那句話。
- 只有附件清單被截掉、文字完整時，不顯示「內容太長，只顯示開頭」。附件清單的寫法見下面「附件」。【主控決定】
- 內文檔讀不出來時（檔案被改過、金鑰不見），當成沒有內文。【提案】

**附件**

- 內文下面一條分隔線，接著一行一個附件：檔名，空兩格，大小。大小用 `TextBlock.caption`。
- 大小的寫法：不到 1 KB 寫「1 KB」，不到 1 MB 寫整數 KB（無條件進位），1 MB 以上寫到小數一位，例如「1.2 MB」。插件不知道大小時只寫檔名。【提案】
- 附件的圖示、標題、下載和雜湊碼，見 [圖片、影片和附件](2026-12-31-comment-images-design.md)。螢幕報讀程式念得到這一塊叫「附件」（`AutomationProperties.Name`）。
- 插件給的附件超過 50 個時，附件清單最後一行寫「只列出前 50 個附件」，用 `TextBlock.caption`。【主控決定】
- 沒有附件就不顯示這一塊和分隔線。

**捲動**

- 上面一列固定不動。標頭、內文、附件一起捲動。
- 內文的表格太寬時，表格自己左右捲動，不讓整個畫面變寬。

### 7.3 每個按鈕做什麼

| 動作 | 在收件夾打開時 | 在回收桶打開時 |
|---|---|---|
| 打開閱讀畫面 | 標成已讀。 | 標成已讀，留在回收桶。 |
| 「打開網頁」 | 用瀏覽器打開網頁，和現在點清單一則的效果一樣。 | 一樣。 |
| 「標成未讀」「標成已讀」 | 留在閱讀畫面，圖示跟著換。 | 不顯示，和清單一樣。 |
| 「刪除」 | 移到回收桶，回到清單，下方出現「已移到回收桶　復原」。 | 不顯示。 |
| 「移回收件夾」 | 不顯示。 | 移回收件夾，回到清單。 |
| 「永久刪除」 | 不顯示。 | 先跳現在的確認視窗。確認後回到清單，取消就留在閱讀畫面。 |
| 「← 返回」、Esc、Alt+←、滑鼠側鍵「上一頁」 | 回到清單。 | 回到清單。 |
| 「上一則」、Alt+↑，「下一則」、Alt+↓ | 打開清單上緊鄰的那一則，標成已讀。 | 打開緊鄰的那一則，留在回收桶。 |

- 回收桶裡打開時，右上角換成「移回收件夾」「永久刪除」兩個圖示按鈕，和回收桶清單每一列一樣。「打開網頁」照樣有。
- 打開「只看未讀」時從清單點開的那一則，回到清單時還在清單上。沿用子專案 1 的 `_kept` 規則：在這個畫面自己標成已讀的先留著。
- 看的時候那一則被永久刪除了（例如同事在 Mattermost 刪掉訊息，插件呼叫 `MarkDeleted`），閱讀畫面自動回到清單，不另外顯示說明。收件夾設計第 8 節決定「在來源刪掉的訊息，Desk Notifier 裡也不能再看到」。【提案】
- 看的時候那一則被 30 天規則移到回收桶，右上角的按鈕跟著換成回收桶的。
- 看的時候有新通知進來，清單在背後更新，閱讀畫面不動。
- 在閱讀畫面點左側選單的任何一列（包含目前那一列），關掉閱讀畫面，顯示那個地方的清單。【提案】
  - 現在再點一次已經選取的那一列，什麼事都不會發生。DeskKit 的左側選單 `SideNav` 只重設選取（`deskkit/src/DeskKit.UI/SideNav.cs` 第 304 行）。`MainViewModel.SelectedNav`（主視窗記住選了哪一列）收到一樣的值就直接返回（`MainViewModel.cs` 第 107 行）。
  - 所以 `SideNav` 要加一個公開事件：使用者點了某一列就觸發，連點已經選取的那一列也觸發。閱讀畫面靠這個事件關掉。見第 11 節。【主控決定】
- 換到「插件」或「設定」畫面再回來，閱讀畫面還在。【提案】

### 7.4 回到清單

- 捲動位置回到打開之前的位置。按過「上一則」「下一則」的，捲到看得到最後看的那一則。
- 鍵盤焦點回到最後看的那一則的整則按鈕。用滑鼠打開的，回來時不顯示焦點外框。用鍵盤打開的才顯示。沿用 `NotificationsView` 現在的 `FocusOn(item, method)`。
- 那一則已經不在清單上（被刪掉、被搜尋或「只看未讀」篩掉），焦點放在原本位置的下一則。清單是空的就放在標題，和子專案 1 刪除最後一則時一樣。
- 打開「只看未讀」時，從清單點開的那一則和從系統通知打開的那一則都在 `_kept` 裡，回到清單時都還在清單上（第 7.3、7.5 節）。
- 清單在閱讀畫面打開時藏起來（`IsVisible`），不拿掉，所以清單的 ViewModel、捲動位置、畫面物件都留著。【未驗證】Avalonia 的 `ScrollViewer` 藏起來再出現時，`Offset` 會不會被重設。實作時先測。會被重設的話，打開時記下 `Offset`，回來排版完再設回去。

### 7.5 系統通知

| 點了哪一種 | 現在 | 這次以後 |
|---|---|---|
| 一則的系統通知 | 用瀏覽器打開網頁，標成已讀。 | 打開視窗，換到通知畫面，打開那一則的閱讀畫面，標成已讀。【已決定】 |
| 合併的系統通知，例如「你不在時有 5 封新信」 | 打開清單。 | 不變。 |
| 斷線、需要重新登入的系統通知 | 打開「插件」畫面。 | 不變。 |
| 一則的系統通知，但那一則已經不在了 | 打開清單。 | 不變。 |

- 從系統通知打開的那一則，標成已讀後也加進 `_kept`，和在畫面上自己標成已讀的一樣。所以打開「只看未讀」時，那一則還留在目前的清單上，返回時看得到。【主控決定】
- 那一則在目前的清單上看得到時，留在目前的地方（例如 Mail2000），返回時回到那裡。
- 看不到時（例如現在在「回收桶」，或有搜尋把它篩掉），先換到「所有通知」再打開。換地方會照子專案 1 的規則清掉搜尋。【提案】
- 換到「所有通知」時，搜尋清掉，但「只看未讀」照舊。那一則靠 `_kept` 留在清單上。【主控決定】
  - 【未驗證】子專案 1 的 `NotificationsViewModel.Show`（換地方）會不會清掉 `_kept`。會的話，順序要改成先換地方、再把那一則加進 `_kept`。
- 設定的「通知不顯示內容」打開時，系統通知只寫「Mail2000／1 封新信」。點下去一樣打開閱讀畫面，看得到內文。主設計第 6 節寫「標題和內文要打開程式才看得到」，打開閱讀畫面就是打開程式。【已決定，研究報告第 3.3 節】

### 7.6 連結

內文裡可以點的只有 `https` 和 `http` 的連結。按下去由主程式決定要不要先問：

| 連結的情況 | 按下去 |
|---|---|
| `https`，文字裡沒有寫網站，例如「點這裡」 | 直接用瀏覽器打開。 |
| `https`，文字裡寫的網站和真正的主機一樣 | 直接打開。 |
| `https`，文字裡寫的網站有一個和真正的主機不一樣 | 先跳確認視窗，寫出那個網站和真正的主機。〔使用者定 12/26〕夾在句子裡的也算 |
| `http` | 一律先跳確認視窗，說明網址沒有加密。【已決定】 |
| 網址裡有帳號密碼，例如 `https://chat.example.com@evil.example/` | 不是連結，當文字顯示。 |
| `mailto:`、`file:`、`javascript:`、相對網址和其他種類 | 不是連結，當文字顯示。 |

- 滑鼠移上去，tooltip 顯示真正的網址。主機名稱有非英文字母時，tooltip 和確認視窗都顯示 punycode（`xn--…`），避免長得很像的假網域。tooltip 最多 300 字，超過的用「…」截掉。【提案】
- 「文字裡寫的網站」照下面的規則找，前後夾著別的字也算，例如「登入 bank.example」和「請登入bank.example看看」。〔Claude 定〕規則比「合法的網址」窄，因為每個都問的話，使用者會養成看都不看就按「打開」的習慣。
  - `http://`、`https://` 或 `www.` 開頭的都算。網址裡帶著帳號的（`https://bank.example@evil.example`）一定先問。
  - 沒有寫開頭的，最後一段是常見的結尾才算，例如 `com`、`org`、`tw`，清單在 `LinkCheck.cs`。所以檔名 `report.pdf`、程式裡的名稱 `Program.cs` 和版本號 `1.5` 不算，少見的結尾（`bank.photography`）也不算。
  - 沒有寫開頭的，結尾的前一段要有兩個字以上，而且有字母。「1.IT 公告」不算。
  - 大寫的 `.NET` 不算，`ASP.NET` 是產品名稱。
  - email 不算。網址後面的路徑和參數裡的名稱也不算。
  - 中文的網站名稱（`例子.example`）整段文字就是網址時才算。夾在句子裡分不出從哪個字開始。
- 比較主機時不分大小寫，開頭的 `www.` 不算。【提案】
- 判斷的程式放在 `DeskNotifier.Core`，有自動測試。畫面元件只回報「按了哪個網址、顯示的文字是什麼」，自己不開網頁。
- 確認視窗用現在的 `ConfirmDialog`（`ConfirmViewModel(title, details, confirmText)`），「打開」按鈕不是預設按鈕，按 Esc 等於取消。文字見第 7.8 節。
- 現在的 `AppServices.OpenInBrowser` 只開 `https`，留給「打開網頁」用。內文的連結另外走一個只收 `https` 和 `http` 的方法，帳號密碼的檢查和 `NotificationCenter.SafeAddress` 一樣。【提案】
- 按連結不改這一則的已讀狀態。

### 7.7 鍵盤和螢幕報讀

- 清單上停在一則按 Enter，打開閱讀畫面。這和現在按 Enter 開網頁的位置一樣。
- 打開閱讀畫面後，焦點放在標頭。標頭是一個可以拿焦點的框，沿用「所有通知」標題 `HeadingFrame` 的做法：焦點在上面時顯示主題色外框。螢幕報讀程式念的名稱是標題。【提案】
- Tab 的順序：標頭 → 內文裡的每個連結（照出現順序）→ 「內容太長」旁邊的「打開網頁」→ 回到上面一列的「← 返回」、圖示按鈕和「打開網頁」。Shift+Tab 反過來。【提案】
- 連結不管最後用第 16 節試做通過的做法，還是第 21 節的備案，Tab 順序、Enter 打開連結、螢幕報讀念得到連結這三件事都要成立。
- Esc、Alt+←、滑鼠側鍵「上一頁」回到清單。焦點在確認視窗時不算。
- 閱讀畫面打開時，`NotificationsView` 掛在整個視窗上的 Tab 處理（`OnTabKeyDown`）和方向鍵處理（`OnArrowKeyDown`）不能動到閱讀畫面。
  - `OnArrowKeyDown` 只在焦點落在清單裡時處理。
  - `OnTabKeyDown` 除了焦點在清單裡，還有一種情況會接手：焦點在清單外面，而下一個停留點在清單裡面（`NotificationsView.axaml.cs` 第 207 到 214 行）。
  - 清單藏起來後，裡面沒有任何停留點，所以兩個都攔不到閱讀畫面的按鍵。實作時加測試釘住。
- 【未驗證】Windows 朗讀程式念不念得出 `SelectableTextBlock` 的文字，以及文字裡的連結（不管用哪一種做法）。動手時先用朗讀程式測。念不出來的話，每一段另外設 `AutomationProperties.Name`。

### 7.8 畫面上的文字

每一個新出現的字串都列在這裡，實作照抄：

| 地方 | 文字 |
|---|---|
| 上面一列左邊的按鈕 | 「返回」，前面畫一個向左的箭頭圖示。螢幕報讀念「返回」。 |
| 上面一列右邊的按鈕 | 「打開網頁」 |
| 圖示按鈕 | 「標成已讀」「標成未讀」「刪除」（和清單一樣） |
| 回收桶的圖示按鈕 | 「移回收件夾」「永久刪除」（和清單一樣） |
| 內文最後 | 「內容太長，只顯示開頭」 |
| Markdown 的圖片 | 抓好的直接顯示，見 [圖片、影片和附件](2026-12-31-comment-images-design.md)。其他的寫「圖片：{替代文字}」，沒有替代文字就寫「圖片」 |
| 附件那一塊的螢幕報讀名稱 | 「附件」 |
| 附件超過 50 個時，附件清單最後一行 | 「只列出前 50 個附件」 |
| 刪除後的訊息列 | 「已移到回收桶」「復原」（和清單一樣） |
| `http` 連結的確認：標題 | 「要打開沒有加密的網址嗎？」 |
| `http` 連結的確認：說明 | 「會打開 {主機}。這個網址沒有加密，傳送的內容可能被別人看到或改掉。」 |
| 主機不一樣的確認：標題 | 「要打開這個連結嗎？」 |
| 主機不一樣的確認：說明 | 「連結上寫的是 {顯示的主機}，實際會打開 {真正的主機}。」 |
| 兩種都有：標題 | 「要打開這個連結嗎？」 |
| 兩種都有：說明 | 「連結上寫的是 {顯示的主機}，實際會打開 {真正的主機}。這個網址沒有加密，傳送的內容可能被別人看到或改掉。」 |
| 確認視窗的按鈕 | 「打開」「取消」 |
| 永久刪除的確認 | 沿用現在的「要永久刪除這則通知嗎？」「刪除後找不回來。」「刪除」 |

---

## 8. 插件介面

### 8.1 新的型別

放在 `DeskNotifier.PluginSdk`，新檔 `MessageContent.cs`。XML 註解照下面寫（`PluginSdk` 開了 `GenerateDocumentationFile`，沒註解會編譯失敗）。

```csharp
namespace DeskNotifier.PluginSdk;

/// <summary>內文的格式。主程式依格式決定怎麼顯示。</summary>
/// <remarks>
/// 以後只會加新的值，不會改舊的值。主程式看不懂的值，一律當成 <see cref="PlainText"/> 顯示，
/// 所以新插件在舊主程式上最差也是看到原文。
/// </remarks>
public enum ContentFormat
{
    /// <summary>純文字。換行照原樣顯示，<c>https</c> 和 <c>http</c> 開頭的網址會變成可以點的連結。</summary>
    PlainText = 0,

    /// <summary>
    /// Markdown，例如 Mattermost 的訊息。主程式只顯示一部分語法：段落、標題、粗體、斜體、刪除線、清單、引言、程式碼、連結、表格。
    /// 圖片不載入，改成一個連結。HTML 標籤原樣當文字顯示。
    /// </summary>
    Markdown = 1,
}

/// <summary>一則內容的完整內文，顯示在閱讀畫面。物件不可變，可以從多個 thread 讀取。</summary>
/// <remarks>
/// <para>
/// 主程式收到後才整理：拿掉控制字元、改變文字方向的字元和看不見的字元，連續三行以上的空行併成一行，
/// <see cref="Text"/> 最多 20,000 字，超過就截斷，並當成 <see cref="IsTruncated"/>。
/// 附件最多 50 個，超過的不顯示，閱讀畫面在附件清單最後寫「只列出前 50 個附件」，不影響 <see cref="IsTruncated"/>。
/// </para>
/// <para>
/// 內文會加密存在使用者的電腦上，不會寫進 log。不要放密碼、token，也不要放插件自己產生的除錯資訊。
/// 插件自己也不要把內文寫進 <see cref="IPluginContext.Log"/>。
/// </para>
/// <para>以後要增加內容，只會加上有預設值的 init 屬性，不會改這裡的參數。</para>
/// </remarks>
/// <param name="Text">內文。HTML 的信要先轉成純文字或 Markdown，主程式不收 HTML。</param>
/// <param name="Format">內文的格式。</param>
public sealed record MessageContent(string Text, ContentFormat Format)
{
    /// <summary>附件的名稱和大小，只顯示，不下載。預設是空的。</summary>
    public IReadOnlyList<ContentAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// 插件只抓了開頭，原文比 <see cref="Text"/> 長。只管文字，和附件無關。預設是 false。
    /// 是 true 時，閱讀畫面在內文最後寫「內容太長，只顯示開頭」，旁邊放「打開網頁」。
    /// </summary>
    public bool IsTruncated { get; init; }

    /// <summary>只有格式、字數和附件數。刻意不列出內文和檔名，不小心寫進 log 才不會洩漏。</summary>
    public override string ToString() => $"MessageContent（{Format}，{Text?.Length ?? 0} 字，{Attachments?.Count ?? 0} 個附件）";
}

/// <summary>一個附件的名稱和大小。物件不可變，可以從多個 thread 讀取。</summary>
/// <param name="Name">檔名，例如 <c>報價單.pdf</c>。主程式會拿掉控制字元和改變文字方向的字元，最多 200 字。</param>
/// <param name="Size">大小，單位是 byte。不知道就填 null。</param>
public sealed record ContentAttachment(string Name, long? Size)
{
    /// <summary>只有大小。刻意不列出檔名，檔名也是信件的內容。</summary>
    public override string ToString() => $"ContentAttachment（{Size?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "大小不明"} bytes）";
}
```

`NotificationItem` 加一個屬性，放在 `HoldFor` 後面：

```csharp
/// <summary>
/// 完整內文，使用者點開這一則時顯示在閱讀畫面。預設是 null，閱讀畫面改顯示 <see cref="Body"/>。
/// </summary>
/// <remarks>
/// <para>主程式 0.3.0 才有，用到的插件 <see cref="PluginInfo.MinimumHostVersion"/> 要 0.3.0 以上。</para>
/// <para>
/// 只在 <see cref="INotifierPlugin.RunAsync"/> 或 <see cref="PollingNotifierPlugin.PollAsync"/> 裡設定。
/// 在建構式、<see cref="INotifierPlugin.Info"/> 或 <see cref="INotifierPlugin.Fields"/> 用到的話，舊主程式會載入不了插件。
/// </para>
/// <para>系統通知和清單那一行仍然用 <see cref="Title"/> 和 <see cref="Body"/>，不會用到這裡。</para>
/// </remarks>
public MessageContent? Content { get; init; }
```

- `NotificationItem` 的 `ToString` 不變，只有 Id。
- `NotificationItem` 開頭 remarks 的「內容只當成純文字，HTML 和 Markdown 會原樣顯示」改成「標題和內文只當成純文字……完整內文看 `Content`」。
- 寫法和 `HoldFor` 一樣是 `init` 屬性，不加新的 `Publish` 多載。`PollingNotifierPlugin.Send` 用 `item with { IsCatchUp = … }` 複製，`Content` 會跟著帶過去，`PollingNotifierPlugin` 不用改。【已查證】`PollingNotifierPlugin.cs` 第 169 行。

插件的寫法，用 Mattermost 當例子：

```csharp
return new NotificationItem(post.Id, title, BodyOf(post), time, openUri, kind, isCatchUp)
{
    HoldFor = isCatchUp ? TimeSpan.Zero : Hold,
    Content = new MessageContent(text, ContentFormat.Markdown)
    {
        Attachments = [.. post.Files.Select(f => new ContentAttachment(f.Name, f.Size))],
    },
};
```

### 8.2 相容性

| 情況 | 結果 |
|---|---|
| 舊插件（沒有 `Content`）在 0.3.0 主程式 | 照常跑。閱讀畫面顯示一行預覽和「打開網頁」。 |
| 新插件（`MinimumHostVersion` 0.3.0）在 0.2.0 主程式 | 主程式說「需要更新主程式」，不執行插件。 |
| 新插件送了主程式看不懂的 `ContentFormat`（例如以後的 2） | 當成 `PlainText` 存、當成 `PlainText` 畫。 |
| 0.3.0 主程式讀 0.2.0 存的 `notifications.dat` | 格式沒變，照讀。舊通知沒有內文檔，閱讀畫面顯示一行預覽。 |
| 0.2.0 主程式讀 0.3.0 存的資料 | `notifications.dat` 裡沒有 `Content` 欄位（第 9.2 節），照讀。`contents` 資料夾不理它。 |
| `PluginSdk.Testing` 的 `RecordingContext` | 不用改，`Content` 跟著 item 一起記錄。 |

### 8.3 之後才做的：打開時向插件要內文

這次**不做**，也不放進 `PluginSdk`。寫在這裡，之後真的遇到「常常被截斷」或「要看編輯後的版本」時照這個加。加的時候照「只能增加」的規則，第 8.1 節不用改。【已決定】

```csharp
namespace DeskNotifier.PluginSdk;

/// <summary>
/// 插件可以另外實作這個介面，讓主程式在使用者點開時，向服務拿最新、最完整的內文。
/// 沒有實作的插件，閱讀畫面只顯示送通知時給的 <see cref="NotificationItem.Content"/>。
/// </summary>
/// <remarks>
/// <para>和 <see cref="INotifierPlugin"/> 寫在同一個類別上。主程式哪一版開始呼叫，做的時候再定。</para>
/// <para>
/// 主程式只在插件啟用時呼叫，最多等 15 秒，時間到就取消 <c>ct</c>，畫面改顯示存起來的內文。
/// 可能和 <see cref="INotifierPlugin.RunAsync"/> 同時跑，狀態不要放在插件物件的欄位。
/// </para>
/// </remarks>
public interface IMessageContentSource
{
    /// <summary>向服務拿一則內容的內文。</summary>
    /// <param name="request">要哪一則、設定值、長度上限。</param>
    /// <param name="ct">使用者離開閱讀畫面或時間到時取消。</param>
    /// <returns>內文。服務上找不到這一則（被刪掉、被搬走）時回傳 null。</returns>
    /// <exception cref="PluginUnreachableException">連不到。主程式改顯示存起來的內文，並寫出原因。</exception>
    /// <exception cref="PluginSignInException">登入失敗。主程式改顯示存起來的內文，並寫出原因。</exception>
    Task<MessageContent?> LoadContentAsync(ContentRequest request, CancellationToken ct);
}

/// <summary>向插件要一則內文時給的東西。以後只會加成員，所以是類別。</summary>
public sealed class ContentRequest
{
    /// <summary>使用者存好的設定。</summary>
    public required FieldValues Values { get; init; }

    /// <summary>要哪一則，就是送通知時的 <see cref="NotificationItem.Id"/>。</summary>
    public required string ItemId { get; init; }

    /// <summary>主程式最多收幾個字，超過的插件不用抓。</summary>
    public int MaxLength { get; init; } = 20_000;
}
```

- 例外的處理沿用 `PluginCall`（「測試連線」用的那一支），不另外寫。
- 打開時才連網，違反第 4 節「打開一則通知就連網」。真的要做時，要先讓使用者知道「按了才會連線」，例如做成一個按鈕「載入完整內容」，不能打開就自動連。【提案】
- Mail2000 每打開一封就要登入一次，可能不適合實作。

### 8.4 插件的自動檢查

`DeskNotifier.PluginSdk.Testing` 的 `PluginContractChecks.CheckCalls` 多檢查三件事【提案】：

1. 有 `Content` 的通知，`Content.Text` 和 `Content.Attachments` 不是 null，`Attachments` 裡沒有 null。
2. log 的每一行都不包含任何一則 `Content.Text` 的前 20 個字（內文不到 20 字就跳過這一則），也不包含任何附件檔名。
3. `MessageContent.ToString()` 和 `ContentAttachment.ToString()` 不包含內文和檔名（SDK 自己的測試）。

---

## 9. 主程式收到內文之後

### 9.1 整理和上限

整理在 `NotificationCenter.Publish` 裡做，和現在整理標題、內文的 `Clean` 放在一起。插件給什麼都要經過這一步，插件繞不過去。

| 項目 | 規則 |
|---|---|
| `Content` 是 null | 沒有內文，照現在的流程。 |
| `Content.Text` 是 null | 當成沒有內文。通知照收。 |
| `Content.Format` | 只認 `PlainText` 和 `Markdown`，其他值改成 `PlainText`。 |
| 換行 | `\r\n`、`\r`、U+2028、U+2029、U+0085 都換成 `\n`。 |
| 控制字元 | 拿掉，只留 `\n` 和 tab。 |
| 改變文字方向的字元、看不見的字元 | 拿掉，規則和 `DisplayText.Clean` 一樣。 |
| 空白 | 保留。Markdown 的縮排和程式碼要靠空白，所以不併。 |
| 每行結尾的空白 | 拿掉。 |
| 空行 | 連續三行以上的空行併成一行。 |
| 長度 | 最多 20,000 個 UTF-16 單位，不切斷 emoji 和組合字元。超過就截斷，`IsTruncated` 設成 true。【已決定】 |
| 附件數量 | 最多 50 個，超過的丟掉，並記下「附件被截掉」，`IsTruncated` 不動。 |
| 附件裡的 null | 跳過。 |
| 附件檔名 | `DisplayText.Clean(name, 200)`。整理完是空的就寫「（沒有檔名）」。【提案】 |
| 附件大小 | 負數當成 null。 |
| 整理完 | 文字是空的而且沒有附件，就當成沒有內文。 |

- 「附件被截掉」另外存一個旗標（第 9.2 節的 `attachmentsTruncated`），不從數量推算。存下來的清單剛好 50 個時，數量分不出原本就是 50 個還是被截掉。【主控決定，用旗標是我選的】
  - 旗標只存在內文檔，不加進 SDK。插件這次沒有「附件清單不完整」的情況：Mattermost 和 Mail2000 給的都是完整清單。
- 內文有問題不能擋掉通知。上面任何一步出狀況，都是「這一則沒有內文」，通知照樣進收件夾、照樣跳。
- 整理多行文字的部分放進 DeskKit（第 11 節），因為任何程式顯示外面來的多行文字都要。

### 9.2 存在哪裡、怎麼存

```
%LOCALAPPDATA%\DeskNotifier\
  notifications.dat          ← 不變，還是第 2 版，只有標題和一行預覽
  contents\
    mattermost\              ← 連線的 Id（只有小寫英文、數字和 -）
      3f9a…e1.dat            ← 插件給的 Id 的 SHA-256（小寫 16 進位）
    mail2000\
      7b02…c4.dat
```

- **一則一個檔。** 啟動只讀 `notifications.dat`，內文檔一個都不讀。標成已讀、刪除只改 `notifications.dat`。
- **加密。** 用 DeskKit 的 `EncryptedFile`（AES-GCM），寫檔走 `AtomicFile`，寫到一半當機舊檔還在。
- **金鑰。** 沿用通知檔的 `store-key`（Windows 認證管理員），用不同的 `purpose` 分開。不另外加一把金鑰，認證管理員裡不多一筆。【提案】
- **檔案不能拿來換。** `purpose` 是 `content|{連線 Id}|{檔名}`。把 A 則的檔案改名成 B 則的檔名，解密會失敗，主程式當成沒有內文。
- **檔名不能被插件操控。** 檔名是 Id 的 SHA-256，Id 裡有 `../` 也沒用。資料夾名稱是連線 Id，主程式本來就檢查過格式（主設計第 9 節）。
- **內容格式。** 解密後是 UTF-8 的 JSON，帶自己的版本號：

  ```json
  {
    "v": 1,
    "format": "markdown",
    "text": "測試環境好了，**今天下班前**看一下",
    "truncated": false,
    "attachmentsTruncated": false,
    "attachments": [ { "name": "週報.xlsx", "size": 32768 } ]
  }
  ```

  - `format` 只寫 `plain` 或 `markdown`。存的是整理好的結果，讀出來不用再整理一次。
  - `v` 比程式認得的大，或欄位不對，當成沒有內文。
  - 檔案最大約 90 KB（20,000 個中文字約 60 KB，加 50 個附件名稱）【估算】。
- **`notifications.dat` 不放 `Content`。** `NotificationStore` 把整個 `NotificationItem` 序列化，所以要做兩件事【提案】：
  1. `NotificationCenter` 交給 `NotificationStore.Add` 的 item 一律是 `item with { Content = null }`。
  2. `NotificationStore` 的 `JsonSerializerOptions` 加一個 `JsonTypeInfo` modifier，序列化 `NotificationItem` 時拿掉 `Content` 這個屬性，連 `"Content": null` 都不寫。這樣檔案內容和 0.2.0 一模一樣，`MaxEntryBytes`（20 KB）的計算也不受影響。

### 9.3 什麼時候寫

收件夾設計第 13 節的規則：新通知寫進 `notifications.dat` 之後，`Publish` 才返回，插件才存 checkpoint。內文檔也在 `Publish` 返回之前寫好，而且寫在 `NotificationStore.Add` **之前**。

```
插件              NotificationCenter                    ContentStore        NotificationStore
 │ Publish(item)        │                                     │                    │
 ├─────────────────────>│ 整理標題、預覽、內文                │                    │
 │                      │ ┌─ 拿 _contentGate ─────────────────┼────────────────────┤
 │                      │ │ 收過這個 Id 嗎？ ──────────────────┼──────── Knows ────>│
 │                      │ │ 沒收過、有內文：寫內文檔 ────────> │ Write（寫完才返回）│
 │                      │ │ Add(item with { Content = null }) ┼──────────────────>│ 寫 notifications.dat
 │                      │ │ Add 回 false 或丟例外：刪剛寫的檔 >│ Delete             │
 │                      │ └─ 放開 _contentGate ───────────────┼────────────────────┤
 │                      │ 決定跳不跳、觸發 Changed             │                    │
 │<─────────────────────┤ 返回                                │                    │
 │ SaveCheckpoint       │                                     │                    │
```

- **為什麼先寫內文。** 反過來的話，當在「已經 Add、還沒寫內文」中間，重開後那一則在清單裡卻沒有內文。插件沒存 checkpoint，會重送，但 `Add` 認得那個 Id，回傳 false，內文就永遠補不上。先寫內文的話，當在中間只會留下一個孤兒檔，下次啟動清掉（第 9.5 節），插件重送時整則重來。
- **為什麼要先問「收過嗎」。** 使用者永久刪除的那一則，插件補漏時可能再送一次。`Add` 會擋掉，但內文檔不能先被寫回去。
- **`_contentGate`。** `NotificationCenter` 新加一把只給內文用的鎖，包住「問收過嗎 → 寫內文檔 → Add」。刪內文檔的背景工作也拿同一把鎖（第 9.4 節）。這樣刪除不會刪掉剛寫、還沒 Add 的檔。【提案】
  - 這把鎖和現在的 `_gate` 不一樣。拿著 `_contentGate` 時不能拿 `_gate`，也不能觸發事件。`ChangeList` 的 `change` 拿鎖，`Decide` 在鎖外面，和現在一樣。
  - `Add` 寫檔失敗時會在呼叫的 thread 上觸發 `SaveFailed`。現在的 handler 只寫 log 和更新問題清單，不會等畫面 thread，所以拿著 `_contentGate` 呼叫是安全的。【已查證】`AppServices.cs` 第 151 到 155 行。
- **寫不進去。** 內文檔寫不進去（`IOException`、`UnauthorizedAccessException`），通知照樣 `Add`，只是沒有內文。log 寫一行「內文檔寫不進去（{例外型別}）」，不寫 Id 和內容。
- **`NotificationStore` 要多一個方法**：問某個連線是否收過某個 Id（在收過的清單裡，或還在收件夾、回收桶裡）。和 `Add` 判斷重複的規則一樣。

### 9.4 什麼時候刪

| 什麼時候 | 內文檔 |
|---|---|
| 收件夾超過 30 天或超過 2000 則，移到回收桶 | 留著。移回收件夾還看得到。 |
| 回收桶超過 30 天或超過 2000 則，永久刪除 | 刪掉。 |
| 使用者按「永久刪除」「清空回收桶」 | 刪掉。 |
| 插件說「在來源刪掉了」（`MarkDeleted`） | 刪掉。 |
| 還在等 `HoldFor` 時就被讀掉，整則刪除 | 刪掉。 |
| 移除插件、換帳號或 server（`ForgetConnection`） | 整個連線的資料夾刪掉，寫完才返回。 |
| 下次啟動時發現的孤兒檔 | 刪掉（第 9.5 節）。 |

做法【提案】：

- **不在每個刪除的地方各自刪檔。** `NotificationStore` 永久刪除一則的路徑有好幾條（`Remove`、`EmptyTrash`、`TidyAt`、`MarkReadAt`）。`NotificationCenter.FollowTheList` 本來就會比對清單，找出「不見的那幾則」（現在呼叫 `Forget(entry)` 的地方）。在那裡把不見的 `(連線, Id)` 記下來，出了 `_gate` 之後交給 `ContentStore` 刪。
- **在背景刪。** 一次「清空回收桶」可能刪 2000 個檔，不能卡住畫面 thread。`ContentStore` 有一個背景工作，一批最多 100 個檔，每批拿一次 `_contentGate`。拿到鎖後再確認一次那幾則真的不在清單裡，才刪。
  - 例子：使用者永久刪除 A（連線 mail2000、Id `1:42:INBOX`），刪檔排進背景。背景還沒輪到時，使用者換了帳號，新帳號剛好也有一封 `1:42:INBOX`，內文檔寫好、Add 也成功。背景輪到時再確認一次，發現 `1:42:INBOX` 在清單裡，就不刪。
- **`ForgetConnection` 不走背景。** 拿 `_contentGate`，在同一把鎖裡呼叫 `NotificationStore.ForgetConnection` 和刪掉整個資料夾，做完才返回。子專案 1 決定換帳號時「寫完才返回」，理由是舊帳號的資料當機後不能回來（`progress.md` Task 7b 的裁定），內文也照這個規則。
- **刪不掉。** 檔案被別的程式開著時刪不掉。log 寫「N 個內文檔刪不掉，下次啟動再刪」，不重試。下次啟動的清理會再刪。
- 【未驗證】和收件夾設計第 14 節一樣：檔案刪掉後，磁碟上可能還留著舊的區塊。檔案是加密的，金鑰在認證管理員，擋不住的部分和現在一樣。

### 9.5 當機和啟動時的清理

| 當在哪裡 | 重開後 |
|---|---|
| 寫內文檔寫到一半 | `AtomicFile` 保證舊檔還在或沒有檔。暫存檔由啟動清理刪掉。 |
| 內文檔寫好、`notifications.dat` 還沒寫 | 留下一個孤兒檔，啟動清理刪掉。插件沒存 checkpoint，會重送，整則重來。 |
| `notifications.dat` 寫好、插件還沒存 checkpoint | 和現在一樣，插件重送時被當成重複擋掉。內文已經在了。 |
| 永久刪除寫進 `notifications.dat`，背景還沒刪內文檔 | 留下一個孤兒檔，啟動清理刪掉。 |
| `ForgetConnection` 做到一半 | 子專案 1 的規則：`notifications.dat` 寫完才刪資料夾。當在中間的話，下次啟動的清理找不到那個連線的通知，整個資料夾刪掉。 |

啟動清理【提案】：

- `NotificationCenter` 建好後排一次背景工作，拿 `_contentGate`，對照 `NotificationStore.Items`：
  - 清單裡完全沒有通知的連線，整個資料夾刪掉。
  - 連線資料夾裡，檔名不是清單裡任何一則 Id 的 SHA-256 的檔案，刪掉。`AtomicFile` 留下的暫存檔也算。
  - `contents` 底下不是資料夾的東西，刪掉。
- 拿著 `_contentGate` 做，所以插件已經開始送通知也不會刪錯。清理時插件的 `Publish` 會等一下，4000 個檔大約幾十 ms【估算】。
- 通知檔壞掉、金鑰不見時，`NotificationStore` 從空的清單開始，啟動清理會把所有內文檔刪掉。舊的內文用新金鑰也解不開，留著沒有用。

### 9.6 和其他功能的關係

- **「通知不顯示內容」**：只管系統通知，和現在一樣。內文照樣存、閱讀畫面照樣顯示。【已決定】
- **匯出設定**：不包含內文，和現在不包含通知清單一樣。
- **換帳號、移除插件**：內文跟著通知一起刪（第 9.4 節）。
- **log**：只記動作、數量和例外型別，不記 Id、內文、檔名。
- **電腦上多了什麼**：每則幾 KB，全部最多 4000 則。一般情況約 20 MB，最壞約 360 MB【估算：4000 × 90 KB】。跟著通知的 30 天規則一起清。【已決定】

---

## 10. 怎麼畫出來

### 10.1 區塊模型

內文先轉成一組固定的區塊，再由畫面元件畫出來。區塊只有下面這幾種，畫面元件只認得這幾種：

| 區塊 | 內容 |
|---|---|
| 段落 | 一串文字片段。 |
| 標題 | 一串文字片段。 |
| 清單 | 有沒有編號、從幾號開始、每一項是一組區塊。 |
| 引言 | 一組區塊。 |
| 程式碼 | 一段原樣顯示的文字。 |
| 表格 | 每一列每一格是一串文字片段，第一列是不是標題列。 |
| 分隔線 | 沒有內容。 |

文字片段只有三種：

| 片段 | 內容 |
|---|---|
| 文字 | 字串，加上粗體、斜體、刪除線、行內程式碼的組合。 |
| 連結 | 顯示的字串和目標網址。目標一定是完整的 `https` 或 `http` 網址。 |
| 換行 | 沒有內容。 |

上限【提案】：

- 清單和引言最多疊 8 層，更深的內容放在第 8 層。Markdig 預設最多 128 層（第 10.2 節），8 層以上在 464 寬的畫面上已經看不清楚，也避免畫面元件疊太深。
- 一則最多 2,000 個區塊，超過的部分合成最後一段文字。
- 表格最多 20 欄、200 列，超過的表格整個改成程式碼區塊顯示原文。
- 一則最多 500 個連結，超過的當成文字。
- 一個網址最長 2,000 字，超過的當成文字。

### 10.2 Markdown（Mattermost）

用 Markdig 解析成語法樹，只把白名單上的節點轉成區塊。

- 套件：`Markdig` 1.6.0，BSD-2-Clause，net10.0 和 net8.0 沒有其他相依，總下載約 9750 萬。【已查證】[NuGet：Markdig](https://www.nuget.org/packages/Markdig)，查詢時最新版就是 1.6.0。
- BSD-2-Clause 要求散布執行檔時附上授權文字。子專案 4 做安裝檔時，要把 Markdig 的授權放進安裝檔的第三方授權說明。【提案】
- pipeline：
  - `DisableHtml()`：HTML 區塊和行內 HTML 都不解析，原樣當文字。【已查證】[Markdig 文件：Disable HTML parsing](https://github.com/xoofx/markdig/blob/main/site/docs/extensions/other.md)
  - 巢狀深度用預設的 `MaximumNestingDepth` 128 層，不調高。官方說明只有可信任的內容才調高。【已查證】[Markdig 文件：Nesting depth limit](https://github.com/xoofx/markdig/blob/main/site/docs/advanced/pipeline.md)
  - 加表格（pipe table）、刪除線（emphasis extras 的 strikethrough）、自動連結（autolinks）三個擴充。【未驗證】1.6.0 裡這三個擴充的方法名稱，動手時查。
  - 不用 `UseAdvancedExtensions()`，只開上面列的。
- Markdig 只負責解析，不會連網。官方提醒「Markdig 不是 HTML 淨化器」，那句話講的是轉成 HTML 的情況。這裡不轉 HTML，白名單外的節點全部變文字，所以不受影響。

| Markdown | 轉成 |
|---|---|
| 段落 | 段落。 |
| 標題 `#` 到 `######` | 標題，一律用 `TextBlock.title` 的字重，不放大字。【提案】 |
| `**粗體**`、`*斜體*`、`~~刪除線~~` | 文字片段的樣式。 |
| `` `程式碼` `` | 行內程式碼樣式。 |
| ```` ``` ```` 或縮排的程式碼區塊 | 程式碼區塊。語言標記忽略，不上色。 |
| 有編號、沒編號的清單 | 清單。 |
| `>` 引言 | 引言。 |
| 表格 | 表格。 |
| `---` | 分隔線。 |
| `[文字](https://…)`、`<https://…>`、裸網址 | 連結，條件見第 7.6 節。不合條件的只留文字。裸網址從哪裡開始、到哪裡結束，和純文字的內文同一套規則，所以「網址：https://…，再說下去」只有網址是連結。 |
| `![替代文字](網址)` | 連結「圖片：替代文字」，條件同上。不合條件的只留「圖片：替代文字」文字。 |
| 換行（soft line break） | 換行。Mattermost 網頁版把單一換行顯示成換行，這裡照著做。【提案】【未驗證：網頁版的實際行為】 |
| HTML 標籤、HTML 區塊 | 原樣當文字。 |
| HTML entity，例如 `&amp;` | Markdig 解碼後的文字。 |
| `:smile:`、`@名字`、`~頻道` | 原樣當文字。 |
| 沒有配對的 `[`、`![` | 原樣當文字，例如「list[0」。 |
| 其他所有節點 | 取出裡面的文字，當成段落或文字片段。 |

例子：

| 原文 | 畫面上 |
|---|---|
| `<script>alert(1)</script>` | 原樣顯示這串字。 |
| `![logo](https://tracker.example/p.gif)` | 連結「圖片：logo」，不載入圖片。按下去照第 7.6 節的規則打開網址。 |
| `[https://bank.example](https://evil.example)` | 顯示「https://bank.example」。滑鼠移上去看到 `https://evil.example`。按下去先跳「連結上寫的是 bank.example，實際會打開 evil.example。」 |
| `[看這裡](javascript:alert(1))` | 文字「看這裡」，不能點。 |

### 10.3 純文字（Mail2000，以及看不懂的格式）

- 空行分段。段落裡的單一換行是換行。
- `https://` 和 `http://` 開頭的網址變成連結。網址遇到空白、`<>"'`、全形標點（，。、；：！？「」（））就結束。結尾的 `.,;:!?` 和沒有成對的 `)]}` 不算進網址。【提案】
- 其他東西都是文字。Mail2000 的 HTML 信在插件裡已經轉成「文字 (網址)」，括號裡的網址會變成連結。

### 10.4 畫面元件 `RichTextView`

- 放在 `DeskKit.UI`。輸入是第 10.1 節的區塊，輸出是畫面。
- 每個段落、標題、表格的一格各是一個 `SelectableTextBlock`，樣式用 `Run`、`Bold`、`Italic`、`Span`。全部是 Avalonia 內建的。【已查證，研究報告第 4.2 節】
- 連結用 `InlineUIContainer` 放一個按鈕，跟著文字一起換行。按鈕沿用 `Button.flat.accent` 的顏色和焦點外框，只把內距改成 0，寫在 DeskKit 的 `Styles.axaml`，不另外做一種外觀。【提案】
  - 【未驗證】`InlineUIContainer` 放在 `SelectableTextBlock` 裡能不能用 Tab 走到、能不能跟著文字換行。第 1 步一開始先試做（第 16 節），不通過就照第 21 節的備案做。【主控決定】
- 連結按下去觸發一個事件，帶「目標網址」和「顯示的文字」。`RichTextView` 自己不開網頁。
- 程式碼區塊和行內程式碼用等寬字型（Windows 用 Cascadia Mono，沒有就用 Consolas，macOS 用 Menlo），區塊底色用 `DeskKitCardBrush`，框線用 `DeskKitLineBrush`。程式碼會換行，不左右捲動。【提案】
- 清單每層縮排 20。沒編號的項目前面是「•」，有編號的是「1.」「2.」。
- 引言左邊一條 3 寬的直線，顏色用 `DeskKitLineBrush`，文字用次要文字顏色。
- 表格用 `Grid`，格線用 `DeskKitLineBrush`，標題列用粗體。表格比畫面寬時，外面包一層只能左右捲的 `ScrollViewer`。
- 所有顏色都是 DeskKit 現有的 `DynamicResource`，跟著淺色深色和主題色變。

### 10.5 打開時的流程

```
使用者點一則（畫面 thread）
  │ NotificationsViewModel：標成已讀，建立 ReadingViewModel，清單藏起來
  │ 標頭和上面一列馬上顯示，內文那一塊先空著
  │
  ├─> 背景 thread：NotificationCenter.LoadContent(連線, Id)
  │     ContentStore 讀檔、解密、讀 JSON
  │     Markdown 用 Markdig 轉成區塊，純文字用 DeskKit 轉成區塊
  │
  └─< 回到畫面 thread：使用者還在看同一則，才交給 RichTextView 畫出來
```

- 打開時不連網、不呼叫插件。
- 內文那一塊在讀檔的時候先空著，不顯示「載入中」。【提案】
- 讀檔、解析在背景 thread，建畫面物件在畫面 thread。
- 目標【提案】：一般長度（2,000 字以內）從點下去到內文出現 100 ms 以內。20,000 字 300 ms 以內。【未驗證】`SelectableTextBlock` 排 20,000 個中文字要多久，動手時量。超過目標的話，分批建畫面物件，先建第一個畫面看得到的部分。

---

## 11. 程式放在哪裡

判斷標準照主設計第 10 節：另一個跟通知無關的桌面程式，會不會想直接拿去用。

| 放哪裡 | 做什麼 | 為什麼放這裡 |
|---|---|---|
| `DeskKit.Core.Text` | 多行文字的整理：保留換行和空白，其他規則和 `DisplayText.Clean` 一樣，回傳有沒有截斷。 | 任何程式顯示外面來的多行文字都要。 |
| `DeskKit.Core.Text` | 第 10.1 節的區塊和片段，全部是不可變的 record。 | 純資料，別的程式畫說明文件、版本紀錄也用得到。 |
| `DeskKit.Core.Text` | 純文字轉成區塊，包含網址變連結（第 10.3 節）。 | 和區塊模型放在一起，不用第三方套件。 |
| `DeskKit.Core.Storage` | 一個資料夾的加密小檔：用字串當名稱寫、讀、刪、全部刪、刪掉不在名單上的。檔名是名稱的 SHA-256，`purpose` 綁名稱。 | 別的程式存私人草稿、附件也用得到。 |
| `DeskKit.UI` | `RichTextView`：把區塊畫出來，連結按下去觸發事件。 | 任何 Avalonia 程式都能用，外觀跟著 DeskKit 的配色。 |
| `DeskKit.UI` | `SideNav` 加一個公開事件：使用者點了某一列就觸發，連點已經選取的那一列也觸發。 | 別的程式也會要「再點一次目前那一列就回到最上層」。 |
| `DeskNotifier.PluginSdk` | 第 8.1 節的型別。 | 插件和主程式的約定。 |
| `DeskNotifier.Core` | 內文的整理（第 9.1 節）。 | 上限是 Desk Notifier 的決定。 |
| `DeskNotifier.Core` | `ContentStore`：內文檔的位置、JSON 格式、背景刪除、啟動清理。 | 和通知的生命週期綁在一起。 |
| `DeskNotifier.Core` | Markdown 轉成區塊（Markdig）。 | 白名單是 Desk Notifier 的安全決定，Markdig 是第三方套件，不能進 DeskKit。 |
| `DeskNotifier.Core` | 連結要不要先確認（第 7.6 節）。 | 純邏輯，放這裡才能寫單元測試。 |
| `DeskNotifier.App` | 閱讀畫面、確認視窗的文字、打開連結。 | 畫面。 |

- DeskKit 新東西的名稱和介面由實作的人決定。條件：不能出現通知、信件、訊息、插件的字眼，要有 XML 註解、README 範例和測試，和收件夾設計第 12 節一樣。
- `SideNav` 的新事件也照這個條件：XML 註解寫清楚什麼時候觸發（滑鼠點、鍵盤 Enter 或空白鍵、點已經選取的那一列都算），加測試、README 範例和 CHANGELOG。用鍵盤方向鍵移動選取算不算「點了」，由實作的人決定，寫進 XML 註解。【主控決定】
- `MainViewModel` 接 `SideNav` 的新事件，閱讀畫面開著時就關掉。`SelectedNav` 收到一樣的值直接返回的寫法不用改。
- `DeskNotifier.Core` 現在沒有任何套件。這次要加 `Markdig`，所以 `tests/Architecture.Tests/DependencyTests.cs` 的表格要改成 `["DeskNotifier.Core"] = new(["DeskNotifier.PluginSdk", "DeskKit.Core"], ["Markdig"])`。版本寫進 `Directory.Packages.props`，寫死 `1.6.0`。【提案】
- 為什麼 Markdig 放 `DeskNotifier.Core` 不放 `DeskNotifier.App`：轉換是安全規則，要在不開畫面的單元測試裡測，`DeskNotifier.Core.Tests` 就能測。
- `NotificationCenter` 要改的地方：
  - 建構式多收一個 `ContentStore`。
  - `Publish`：整理內文、拿 `_contentGate`、寫內文檔、`Add`（第 9.3 節）。
  - `FollowTheList`：記下不見的那幾則，交給 `ContentStore` 背景刪除（第 9.4 節）。
  - `ForgetConnection`：拿 `_contentGate` 刪整個資料夾。
  - 新方法 `LoadContent(connectionId, itemId)`：回傳整理好的 `MessageContent`，沒有就是 null。任何 thread 都可以呼叫。
  - 新事件 `ReadRequested(connectionId, itemId)`：使用者點了一則的系統通知，那一則已經標成已讀。點的那一則不在清單裡時照舊觸發 `ListRequested`。
  - `OnClicked`：一則的系統通知改成「標成已讀 + `ReadRequested`」，不再觸發 `OpenRequested`。
  - `Open(connectionId, itemId)` 不變，留給「打開網頁」。
  - `SafeAddress` 改成公開的靜態方法，畫面用它決定要不要顯示「打開網頁」。
- `App.axaml.cs` 接 `ReadRequested`：`Dispatcher.UIThread.Post` 到畫面 thread，打開視窗，呼叫 `MainViewModel` 新的「打開某一則」。
- `NotificationsViewModel`：
  - 清單點一則（`OpenCommand`）改成 `MarkRead` 加打開閱讀畫面，不再呼叫 `Open`。`Keep` 的處理不變。
  - 新的閱讀畫面 ViewModel 用（連線, Id）認那一則，不抓住清單上的那個 `NotificationItemViewModel`，因為清單重排時那個物件可能被換掉。通知中心 `Changed` 時重新查那一則的狀態，查不到就關掉閱讀畫面。
- 閱讀畫面是 `NotificationsView` 裡的另一塊，和清單疊在同一個位置，一次只顯示一個。用不用獨立的 `UserControl` 由實作的人決定。

---

## 12. Mattermost 插件要改的

### 12.1 送內文

- `Content.Text` 用 Markdown，內容依序是：
  1. 訊息本身（`post.message`）。
  2. 整合程式的附件卡片（`props.attachments`），每張卡片空一行接在後面：`pretext`、`title`（粗體）、`text`、每個欄位寫成「**欄位名稱**：值」。最多 20 張卡片。【提案】
- 卡片現在只解析 `fallback`、`pretext`、`text` 和欄位的值（`Models.cs` 的 `PostAttachment`）。要多解析卡片的 `title` 和欄位的 `title`。
- `Content.Attachments`：訊息的檔案，名稱和大小。要從 post 的 `metadata.files` 解析。【未驗證】Mattermost 11.9.1 的 post 回應，以及 WebSocket `posted` 事件裡的 post，有沒有 `metadata.files`、欄位名稱是不是 `name` 和 `size`。動手時先用假資料對照官方 API 文件，驗收時用真的訊息確認。拿不到 `metadata.files` 時，`Attachments` 是空的，現在的 `file_ids` 判斷照舊決定預覽寫不寫「傳了檔案」。
- 訊息和卡片都沒有文字、也沒有檔案名稱時，不設 `Content`。閱讀畫面顯示預覽「傳了一則訊息」或「傳了檔案」。
- `IsTruncated` 不設。Mattermost 一則最長 16,383 字，放得進 20,000 字。卡片多到超過的話，主程式會截斷並自己設成 true。
- 標題、預覽、`HoldFor`、網址都不變（第 5 節的表）。
- 訊息被編輯：不更新內文。【已決定】
- 訊息被刪除：子專案 1 已經改成呼叫 `MarkDeleted`，內文檔會跟著刪（第 9.4 節）。
- `Version` 和 `MinimumHostVersion` 都改成 `new Version(0, 3, 0)`。

### 12.2 補上大小上限

研究報告第 1.5 節找到兩個沒有上限的地方。這次要開始信任訊息全文，一起補。主設計第 9 節要求「每個要求都有時間和大小上限」，`docs/writing-plugins.md` 第 462 行也這樣寫。

| 地方 | 現在 | 改成 |
|---|---|---|
| REST 的回應（`MattermostApi.ConnectAsync` 建的 `HttpClient`） | 沒設，.NET 預設 2 GB。【已查證】[Microsoft Learn：MaxResponseContentBufferSize](https://learn.microsoft.com/dotnet/api/system.net.http.httpclient.maxresponsecontentbuffersize) | `MaxResponseContentBufferSize` 設 16 MB。【提案】 |
| WebSocket 一則訊息（`WebSocketEventStream.ReadAsync`） | 一直寫進 `MemoryStream`，直到訊息結束。 | 一則最多 4 MB。【提案】 |

- 為什麼 REST 是 16 MB：補漏時一頁最多 200 則訊息，每則最多約 50 KB（16,383 個中文字），最壞約 10 MB【估算】。研究報告舉例的 4 MB 可能讓補漏卡住。
- REST 超過上限：`HttpClient` 丟例外。`MattermostErrors` 要把這種例外翻成「Mattermost 回傳的資料太大」，丟 `PluginUnreachableException`。【提案】
- WebSocket 超過上限：關掉連線，丟 `PluginUnreachableException`，原因寫「即時連線收到太大的資料」。主程式照現在的規則重新連線，重新連線時的補漏會用 REST 拿到那則訊息。不丟掉那則訊息就繼續讀，是因為那則可能就是要跳的通知。【提案】
- 驗收時看 log，正常使用不能出現這兩種原因。

### 12.3 Mattermost 的測試

- 一般訊息、只有檔案、只有卡片、訊息加卡片、沒有文字也沒有檔案，各自的 `Content`。
- `metadata.files` 有和沒有時的 `Attachments`。
- 卡片的 `title` 和欄位 `title` 的組法。
- REST 回應超過 16 MB 時丟 `PluginUnreachableException`，原因是中文。
- WebSocket 一則超過 4 MB 時斷線重連，記憶體沒有一直漲（測試裡用假的 socket 送 5 MB）。
- `PluginContractChecks` 的新檢查（第 8.4 節）。
- `Info` 的版本是 0.3.0。

---

## 13. Mail2000 插件要改的

### 13.1 清單和系統通知不變

Mail2000 插件設計第 2 節「通知內文只放主旨」照舊成立：系統通知和清單那一行還是只有寄件人和主旨。只有點進閱讀畫面才看得到信的內文。【已決定】

### 13.2 什麼時候抓內文

```
每一輪
  │
  ├─ 列出資料夾、問每個資料夾的位置                  ← 不變
  ├─ 抓新信的信封、收到時間、已讀狀態（ENVELOPE）    ← 不變，清單和系統通知只用到這些
  ├─ MailRules 判斷哪些要跳                          ← 不變
  │
  ├─ 只對「要跳的信」，每個資料夾一次：               ← 新的
  │     FETCH 這幾封的 BODYSTRUCTURE
  │     每封選一個文字段落，抓前 N KB（BODY.PEEK[段落]<0.N>）
  │
  └─ 回傳 PollResult                                ← 不變，內文跟著 item 一起送
```

- 被規則擋掉的信（已讀、刪掉、自己寄的、搬來的舊信、重複的）不抓內文。
- 抓內文在 `PollAsync` 裡、回傳 `PollResult` 之前，所以「先 Publish 再存 checkpoint」的順序不變。
- 資料夾照舊用唯讀打開（`EXAMINE`），抓段落用 `BODY.PEEK`，不會把信標成已讀。兩層保險。`BODY.PEEK` 不設 `\Seen` 是 IMAP 標準的規定，見 [RFC 9051 第 6.4.5 節](https://www.rfc-editor.org/rfc/rfc9051#section-6.4.5)。這次沒有重新打開 RFC 核對原文。
- `IMailServer` 多一個方法：給資料夾和一組 UID，回傳每封的內文（文字、是不是 HTML、有沒有截斷、附件清單）。`ImapMailServer` 實作，假主機也要實作。

### 13.3 選哪個段落、怎麼轉

- 用 MailKit 的 `MessageSummaryItems.BodyStructure` 拿到每封信的結構。`TextBody` 是 `text/plain` 的段落，`HtmlBody` 是 `text/html` 的段落，`Attachments` 是附件。【已查證】[MailKit：MessageSummary 的 TextBody、HtmlBody、Attachments](https://deepwiki.com/jstedfast/MailKit/4-message-representation)
- 有 `text/html` 就用 `text/html`，沒有才用 `text/plain`。Gmail 和電子報的純文字版本是程式自動轉出來的，粗體變成 `*字*`，連結變成一長串網址。【已決定】2026-12-17
- 抓段落的前 N KB，用段落自己的 `Content-Transfer-Encoding`（base64、quoted-printable）解碼，再用段落的 charset 轉成文字。charset 看不懂時用 UTF-8，壞掉的字變成 U+FFFD。【未驗證】MailKit 5.0.0 抓「某段落的前 N bytes」的方法名稱和參數（可能是 `GetStreamAsync` 一類），以及 MimeKit 解碼和轉 charset 的做法。動手時查 5.0.0 的 API。
- HTML 轉成 Markdown，閱讀畫面顯示粗體、清單、表格和連結。做法和規則看插件 repo 的 `docs/superpowers/plans/2026-12-17-mail2000-html-markdown.md`。【已決定】2026-12-17
- 轉 Markdown 失敗（巢狀超過 256 層）時，照下面的做法用 MimeKit 的 `HtmlToText`：
  - `OutputLinkUrls = true`：連結輸出成「文字 (網址)」，閱讀畫面會把網址變成可以點的連結。【未驗證】MimeKit 5.0.0 有沒有這個屬性。
  - `OutputImageAltText = true`：圖片輸出替代文字，不載入圖片。【未驗證】MimeKit 5.0.0 有沒有這個屬性。
  - script、style、隱藏元素不輸出，**不會去抓外部資源**。【已查證】[MimeKit README：HtmlToText](https://github.com/jstedfast/mimekit/blob/master/README.md)
  - 對陌生輸入的上限：`MaxInputLength` 預設 16,777,216 字、`MaxElementDepth` 預設 4096 層，超過丟 `FormatException`。插件把 `MaxInputLength` 設成 262,144。【未驗證】這幾個屬性是最新版 README 寫的，MimeKit 5.0.0 有沒有不確定。沒有的話不設，因為輸入本來就只有前 256 KB（第 13.4 節），真正擋住大小的是抓的上限。
  - `FormatException` 和其他轉換錯誤：這封信不設 `Content`，log 寫「N 封信的內文轉不出來」，不寫主旨。
- 第 3 步一開始先用 Context7 或 MimeKit 5.0.0 套件的文件，確認 `OutputLinkUrls`、`OutputImageAltText`、`MaxInputLength`、`MaxElementDepth` 有沒有。【主控決定】
- 備案：`OutputLinkUrls` 或 `OutputImageAltText` 沒有的話，插件自己用 MimeKit 的 `HtmlTokenizer` 寫一個轉換。【主控決定】
  - 只讀 token，不連網，不建 DOM。
  - script、style 和裡面的文字不輸出。`hidden` 屬性或 `display:none` 的元素不輸出。
  - 一般文字照原樣輸出，但先把 Markdown 的特殊符號用 `\` 跳脫。
  - 連結輸出成 `[文字](網址)`，圖片輸出成替代文字。
  - `Content.Format` 用 `Markdown`，主程式的 Markdown 轉換會把它變成區塊模型裡的段落和連結。
  - 為什麼輸出 Markdown 而不是直接輸出區塊：插件只能用 SDK，碰不到主程式的區塊模型。Markdown 是 SDK 已經有的格式。【提案】
  - 好處是連結保留顯示文字，第 7.6 節「文字和網址的主機不一樣」的確認也對信件有效。
  - 巢狀深度和輸入長度自己設上限：深度 256 層，輸入就是抓到的那 256 KB。
- 用 `HtmlToText` 時，`Content.Format` 一律 `PlainText`。HTML 轉出來的標題會長得像「# 標題」，照原文顯示。
- `IsTruncated`：段落的大小（BODYSTRUCTURE 的 octets）比抓的 bytes 多，就是 true。
- 附件：`Attachments` 的檔名和大小。base64 的段落，大小用 octets × 3 ÷ 4 估算。【提案】信裡內嵌的圖片不算附件。【未驗證】MailKit 的 `Attachments` 會不會列出 inline 的圖片，用真的信確認。
- 沒有文字段落也沒有附件的信，不設 `Content`。
- `MessageContent.Text` 傳給主程式前，插件自己不用整理，主程式會整理。

### 13.4 上限、時間和主機的負擔

| 項目 | 上限 | 為什麼 |
|---|---|---|
| 一輪要跳的信 20 封以內 | 每封最多抓 256 KB。 | 一般的信文字段落遠小於這個數。 |
| 一輪要跳的信超過 20 封（通常是補漏） | 每封最多抓 32 KB。 | 補漏時一個資料夾最多 200 封，每封 256 KB 會到 50 MB【估算】。 |
| 一輪的內文合計 | 最多 16 MB，超過後面的信不設 `Content`。 | 很多資料夾同時補漏時也有上限。 |

- 為什麼用「一輪幾封」分，不用「是不是補漏」：`PollAsync` 不知道這一輪是不是補漏，`IsCatchUp` 由 `PollingNotifierPlugin` 事後蓋上去（`MailNotifications.cs` 的註解）。用封數判斷不用改 SDK。【提案】
- 多花的時間【估算】：每個有新信的資料夾多一次 BODYSTRUCTURE，每封要跳的信多一次段落抓取。一般一輪 1 到 3 封新信，多 2 到 4 次來回，約 0.1 到 0.5 秒。補漏 200 封時多約 200 次來回，約 10 到 20 秒，還在 1 分鐘的查詢間隔內。
- 主機的負擔：不多登入。每封要跳的信只抓一次，被規則擋掉的不抓。一天 50 封信約多 50 次小的讀取。
- 中途斷線：和現在一樣整輪失敗，丟 `PluginUnreachableException`，checkpoint 不存，下一輪重來。
- 某一封的段落抓不到（主機回錯誤）：那一封不設 `Content`，其他照常。log 寫「N 封信的內文讀不到」。
- `Version` 和 `MinimumHostVersion` 都改成 `new Version(0, 3, 0)`。

### 13.5 Mail2000 的測試

- 假 IMAP 主機（`FakeImapServer` 的做法）準備：純文字信、只有 HTML 的信、兩種都有的信、有附件的信、內嵌圖片的信、big5 的信、base64 和 quoted-printable 的信、超過 256 KB 的信。
- 兩種都有時用 `text/html`。
- HTML 裡的 script、style、`<img src="https://tracker.example/p.gif">` 不出現在 `Content.Text`，假主機和插件都沒有對外連線。
- 用第 13.3 節的備案時：連結變成 `[文字](網址)`，一般文字裡的 `*`、`[`、`#` 被跳脫，隱藏元素不輸出，超過 256 層的巢狀不會讓插件當掉。
- 超過上限時 `IsTruncated` 是 true，抓的 bytes 不超過上限。
- 一輪 21 封時每封只抓 32 KB。一輪合計超過 16 MB 時後面的信沒有 `Content`。
- 被規則擋掉的信不送抓內文的指令。
- 假主機收到的指令裡沒有 `SELECT`、`STORE`，抓段落一律是 `BODY.PEEK`。
- log 裡沒有主旨、寄件人、內文、附件檔名。
- `PluginContractChecks` 的新檢查（第 8.4 節）。
- `Info` 的版本是 0.3.0。

---

## 14. 效能

| 動作 | 這次多做什麼 | 目標 |
|---|---|---|
| 啟動 | 背景清理內文資料夾，不讀內文檔。 | 開視窗的時間和現在一樣。 |
| 新通知（`Publish`） | 多寫一個加密小檔，幾 ms【估算】。 | `Publish` 多的時間不超過 10 ms。 |
| 清單換地方、捲動、搜尋 | 沒有。清單的列不放內文。 | 和子專案 1 量的一樣。 |
| 標成已讀、刪除、清空回收桶 | 背景刪檔，畫面 thread 不動檔案。 | 按下到畫面變化不超過 100 ms，和現在一樣。 |
| 打開閱讀畫面 | 讀一個檔、解析、建畫面物件。 | 2,000 字以內 100 ms，20,000 字 300 ms。【提案】 |
| `notifications.dat` 存檔 | 沒有。檔案大小不變。 | 和現在一樣。 |
| 記憶體 | 只有正在看的那一則的畫面物件，關掉閱讀畫面就放掉。 | 幾百 KB【估算】。 |

實作時要量的：

- 4000 則、每則 20,000 字的內文都存在時，啟動到視窗出現的時間，和沒有內文時比。
- 打開一則 20,000 個中文字的 Markdown，從按下到內文出現的時間。Release、5 次取中位數，和子專案 1 Task 7c 的量法一樣。
- 「清空回收桶」2000 則時，按下到畫面變化的時間。

## 15. 安全

| 攻擊 | 防護 | 擋不住的 |
|---|---|---|
| 信裡放 script | 閱讀畫面沒有能跑 script 的元件。Markdown 的 HTML 當文字，HTML 信在插件裡轉成文字。 | |
| 追蹤圖片、遠端 CSS、字型 | 不載入任何外部資源，別的網站的圖片只是連結。打開時只連使用者自己的服務。 | 使用者自己按連結。 |
| 連結文字和網址不一樣 | tooltip 顯示真正的網址。文字裡寫的網站和真正的主機不一樣時先確認。 | 使用者沒看清楚就按「打開」。文字裡沒有寫網站時（例如「點這裡」）直接打開，要自己看 tooltip。 |
| 長得很像的假網域 | tooltip 和確認視窗顯示 punycode。 | 純英文字母的相似網域，例如 `examp1e.com`。 |
| `http` 連結被竊聽或竄改 | 先確認，說明沒有加密。 | 使用者按了「打開」。 |
| `javascript:`、`file:`、帶帳號密碼的網址 | 不是連結，當文字。 | |
| 改變文字方向的字元，例如 `photo‮gpj.exe` | 文字和附件檔名都先整理掉。 | |
| 超大的內文 | 插件只抓開頭，主程式截到 20,000 字，Mattermost 補上回應大小上限。 | |
| 很深的巢狀 | Markdig 128 層，區塊模型 8 層，`HtmlToText` 4096 層。 | |
| 插件給的 Id 裡有 `../` | 檔名是 Id 的 SHA-256。 | |
| 把一則的內文檔換成另一則的 | `purpose` 綁連線和檔名，解不開就當沒有內文。 | 同一則換回舊版的檔，和 `EncryptedFile` 的限制一樣。 |
| 有人拿到電腦上的檔案 | 內文檔加密，金鑰在認證管理員。 | 同一個 Windows 帳號底下的惡意程式，和主設計第 9 節一樣。 |
| 內文跑進 log | `MessageContent`、`ContentAttachment` 的 `ToString` 不列內容。主程式和插件的 log 只記數量和例外型別。`PluginContractChecks` 檢查。 | |
| 惡意插件 | 和現在一樣，靠主設計第 9 節的簽章。 | 已經裝了的惡意插件。 |

- 套件：Markdig 沒有其他相依。`NuGetAudit` 照現在的設定，有已知漏洞就編譯失敗。
- 完成後照主設計第 9 節，請安全檢查的 agent 看一次這個子專案的改動。【提案】

---

## 16. 做的順序

三步，每一步都能單獨驗收。

分支：三個 repo 各開 `feature/message-content`。【主控決定】

- 起點是子專案 1（`feature/inbox-and-trash`）併進去的那個分支。desk-notifier 和 deskkit 沒有 `main`。
- 現在的情況是：desk-notifier 併進 `feature/stage2-main-app`，deskkit 併進 `feature/initial-libraries`，desk-notifier-plugins 併進 `main`。
- 子專案 1 做完時，由使用者確認實際併進哪個分支。
- 實作計畫要寫下三個 repo 各從哪一個 commit 開分支。

### 第 1 步：主程式和純文字

先試做連結（spike），再做範圍裡的事。【主控決定】

- 試做的內容：一個 `SelectableTextBlock`，裡面的文字夾著兩個用 `InlineUIContainer` 放的連結按鈕，放進 headless 測試和實際的視窗各跑一次。
- 通過的條件，四項都要成立：
  1. 從前面的按鈕按 Tab，依序停在第一個、第二個連結，Shift+Tab 反過來。
  2. 視窗變窄時，連結跟著文字換到下一行，不會跑到段落外面或蓋住文字。
  3. 焦點在連結上時按 Enter 或空白鍵，觸發連結的事件。
  4. 段落其他地方的文字照樣能用滑鼠選取和複製。
- 不通過就照第 21 節的備案，先試備案甲，甲也不通過才用備案乙。結果寫進第 1 步的進度紀錄。

範圍：

1. DeskKit：多行文字整理、區塊模型、純文字轉區塊、加密小檔資料夾、`RichTextView`（先只畫段落、換行、連結，連結用試做通過的做法）、`SideNav` 的「點了某一列」事件（第 11 節）。
2. `PluginSdk`：第 8.1 節的型別。主程式升到 0.3.0。
3. `DeskNotifier.Core`：內文整理、`ContentStore`、`NotificationStore` 的「收過嗎」和拿掉 `Content` 欄位、`NotificationCenter` 的寫入、刪除、啟動清理、`LoadContent`、`ReadRequested`、連結判斷。
4. `DeskNotifier.App`：閱讀畫面、清單點一則改成打開閱讀畫面、系統通知打開閱讀畫面、連結的確認視窗、打開 `http` 連結。
5. `samples/DemoPlugin`：送純文字內文和附件，內容用編出來的資料。
6. `docs/writing-plugins.md`：加「完整內文」一節。

驗收：

- 示範插件送一則有網址和附件的純文字內文。點開看得到內文、附件、可以點的網址。
- 按「返回」回到原本的捲動位置和那一則。
- 點系統通知打開閱讀畫面。
- 永久刪除後，`contents` 資料夾裡那一則的檔案不見了。
- 舊通知打開時顯示一行預覽和「打開網頁」。

### 第 2 步：Mattermost 和 Markdown

範圍：

1. `DeskNotifier.Core`：Markdig、Markdown 轉區塊。`Architecture.Tests` 的表格加 Markdig。
2. DeskKit：`RichTextView` 補上標題、清單、引言、程式碼、表格、分隔線。
3. Mattermost 插件：送 Markdown 內文和檔案名稱、補兩個大小上限、升到 0.3.0。

驗收：同事私訊一段有粗體、清單、程式碼、連結、圖片、表格的訊息，畫面照第 10.2 節，圖片沒載入。

### 第 3 步：Mail2000

先確認 MimeKit 5.0.0 的 `HtmlToText` 有沒有第 13.3 節要的屬性，沒有就用第 13.3 節的備案。【主控決定】

範圍：Mail2000 插件抓內文段落、HTML 轉文字、附件名稱、升到 0.3.0。

驗收：收一封 HTML 電子報、一封純文字信、一封有附件的信。閱讀畫面看得到內容，網頁上仍是未讀。

## 17. 自動測試

DeskKit：

- 多行整理：每一條第 9.1 節的規則，包含 20,000 字截斷不切斷 emoji、回報有沒有截斷。
- 純文字轉區塊：分段、換行、網址的結尾規則、全形標點、`javascript:` 不是連結、帶帳號密碼的網址不是連結、500 個連結的上限。
- 加密小檔資料夾：寫讀刪、檔名是 SHA-256、改名換檔讀不出來、名稱裡有 `../`、刪掉不在名單上的和暫存檔。
- `RichTextView`：每一種區塊畫得出來、連結按下去觸發事件而且不開網頁、tooltip 是 punycode、Tab 走得到連結、淺色深色的截圖（`artifacts/looks`）。
- 連結的測試不綁做法：不管最後用 `InlineUIContainer` 還是備案，都要測 Tab 順序、Enter 觸發事件、跟著文字換行、其他文字能選取。
- `SideNav`：滑鼠點、鍵盤選一列都觸發新事件。點已經選取的那一列也觸發。選取不變時 `SelectedItem` 不重複通知。

主程式：

- `MessageContent`、`ContentAttachment` 的 `ToString` 沒有內文和檔名。
- 內文整理：第 9.1 節每一條，包含 `Text` 是 null、看不懂的 `Format`。
- 附件：剛好 50 個時「附件被截掉」是 false。51 個時是 true，而且 `IsTruncated` 還是 false。
- 寫入順序：內文檔在 `notifications.dat` 之前寫好。收過的 Id 不寫內文檔。`Add` 丟 `ArgumentException` 時剛寫的內文檔被刪掉。
- `notifications.dat` 裡沒有 `Content` 欄位。0.2.0 存的檔讀得進來。
- 第 9.4 節表格的每一列：內文檔有沒有被刪。
- 背景刪除不會刪掉同一個 Id 剛寫的新檔（第 9.4 節的例子，用測試控制背景工作的時間）。
- `ForgetConnection` 返回時資料夾已經不在。
- 啟動清理：孤兒檔、沒有通知的連線資料夾、暫存檔被刪，清單裡的留著。通知檔壞掉時全部刪掉。
- 內文檔被改過、`v` 太新、JSON 壞掉時，`LoadContent` 回傳 null。
- Markdown：第 10.2 節表格的每一列和每個例子，8 層以上的引言，2,000 個區塊，21 欄的表格。
- 連結判斷：第 7.6 節表格的每一列，`www.` 和大小寫，punycode。
- 系統通知：點一則觸發 `ReadRequested`、不觸發 `OpenRequested`、標成已讀。點合併的照舊觸發 `ListRequested`。
- 「通知不顯示內容」打開時，內文照樣存，`LoadContent` 照樣拿得到。

畫面（`DeskNotifier.App.Tests`，headless）：

- 清單點一則、按 Enter 打開閱讀畫面，那一則變成已讀。
- 「返回」、Esc、Alt+← 回到清單，焦點在那一則，捲動位置不變。
- 那一則被篩掉或刪掉時，焦點的去處。
- 第 7.3 節表格每一列。
- 回收桶裡打開時的按鈕。
- 看的時候那一則被 `MarkDeleted` 刪掉，自動回到清單。
- 網址打不開時沒有「打開網頁」。
- 系統通知打開閱讀畫面，那一則不在目前清單時換到「所有通知」。
- 打開「只看未讀」時從系統通知打開一則：那一則進了 `_kept`，返回後還在清單上。需要換到「所有通知」時，搜尋被清掉，那一則還在清單上。
- 在閱讀畫面點左側選單目前那一列，閱讀畫面關掉。
- 標頭第二行只有一行，太長的有「…」。沒有內文時，內文那一塊是預覽全文。
- 附件 51 個時，附件清單最後是「只列出前 50 個附件」，沒有「內容太長，只顯示開頭」。
- 閱讀畫面打開時，`OnTabKeyDown`、`OnArrowKeyDown` 不攔閱讀畫面裡的按鍵。
- 連結的確認視窗：按取消不開，按打開才開。
- 第 14 節要量的三個數字，寫成 Explicit 的量測測試。

## 18. 使用者驗收

用真的 Mattermost 和 Mail2000，結果寫進新的驗收文件 `docs/stage4-message-content-acceptance.md`，格式照 `docs/stage3-mattermost-acceptance.md`。【提案】

1. 同事私訊一段有粗體、清單、程式碼、連結、表格、圖片的 Mattermost 訊息。點開後格式照預期，圖片沒有載入，網頁上仍是未讀。
2. 同事傳一個檔案。閱讀畫面列出檔名和大小。
3. 收一封只有 HTML 的電子報。閱讀畫面看得到文字和連結，沒有圖片。網頁上仍是未讀。
4. 收一封有兩個附件的信。附件的名稱和大小對。
5. 收一封很長的信。最後一段是「內容太長，只顯示開頭」，旁邊的「打開網頁」打得開信箱。
6. 點系統通知，打開的是那一則的閱讀畫面。打開「通知不顯示內容」後再測一次，一樣看得到內文。
7. 按「返回」，回到原本的捲動位置和那一則。只用鍵盤做一次：Enter 打開、Esc 返回。
8. 內文裡的 `http` 連結先跳確認。顯示文字和網址主機不一樣的連結先跳確認。
9. 拔掉網路，或 Mail2000 沒連 VPN，打開已經收到的信，內文照樣看得到。
10. 永久刪除一則，`%LOCALAPPDATA%\DeskNotifier\contents` 裡那個連線的檔案少一個。移除插件後，那個連線的資料夾不見了。
11. 同事在 Mattermost 刪掉一則訊息，正在看那一則的閱讀畫面自動回到清單，回收桶也找不到。
12. 在 log、設定檔、匯出檔裡搜尋測試訊息的一段字和附件檔名，找不到。
13. 用 Windows 朗讀程式打開一則，念得出標題和內文。
14. 每一種外觀組合裡，閱讀畫面的文字、連結、程式碼對比至少 4.5。
15. Mattermost 和 Mail2000 開著 30 分鐘，log 裡沒有「資料太大」的原因，Mail2000 的登入次數和以前一樣。

## 19. 其他文件要跟著改的地方

這份文件同意後再改，這次不動。

主設計 `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`：

| 行 | 現在寫的 | 改成 |
|---|---|---|
| 40 | 第一版不做「看完整內容。點通知會用瀏覽器打開網頁版。」 | 拿掉「看完整內容」和後面那句，改寫「看完整內容改看閱讀內文的設計」。回信、回訊息仍然不做。 |
| 168 | 「點通知會用預設瀏覽器打開網頁版，並把這則標成看過。」 | 點通知打開 Desk Notifier 的閱讀畫面，標成已讀。閱讀畫面的「打開網頁」才開網頁。底下兩行 Mattermost、Mail2000 開什麼網址的說明，改成「打開網頁」打開什麼。 |
| 242 | 「通知不顯示內容」的說明 | 補一句：閱讀畫面不受影響。 |
| 323 | 「通知帶著惡意連結｜只打開 `https` 網址」 | 分成兩列：通知的網址照舊只開 `https`。內文裡的連結 `https` 直接開，`http` 和文字不符的先確認。 |
| 342 | 「『通知』清單會把寄件人和主旨或訊息開頭存在本機」 | 補一句：完整內文一則一個加密檔，存在 `contents` 資料夾，跟著通知一起刪。 |
| 381 | `DeskKit.UI` 那一列 | 加上「把一組固定的文字區塊畫出來」。`DeskKit.Core` 那一列加上多行文字整理、文字區塊、加密小檔資料夾。 |
| 383 | 「留在主程式的」 | 加上 Markdown 的白名單和內文的保存規則。 |
| 442 | 插件告訴主程式「一則新內容：……」 | 加上「可以附上完整內文：純文字或 Markdown、附件名稱和大小」。 |
| 第 15 節 | 怎樣算完成 | 加一條：打開一則通知不會連網，內文不會出現在 log。 |

Mattermost 插件設計 `docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md`：

| 行 | 現在寫的 | 改成 |
|---|---|---|
| 7 | 「點下去用瀏覽器打開那則訊息」 | 點下去在 Desk Notifier 裡看那則訊息。 |
| 92 | 「內文是訊息的開頭」 | 補一句：完整訊息、卡片和檔案名稱放在 `Content`，格式是 Markdown（閱讀內文設計第 12 節）。 |
| 100–104 | 「點通知打開什麼」 | 標題改成「在瀏覽器打開什麼」，網址規則不變。 |
| 131 | 「訊息被編輯不再跳一次。」 | 補一句：閱讀畫面也不更新，顯示收到時的版本。 |
| 第 8 節 | 連線 | 加 REST 回應 16 MB、WebSocket 一則 4 MB 的上限和超過時的處理。 |
| 217 | 版本 `0.1.0` | 子專案 1 改成 0.2.0，這次改成 0.3.0。 |
| 第 11 節 | 測試和驗收 | 加第 12.3 節的測試。 |

Mail2000 插件設計 `docs/superpowers/specs/2026-12-07-mail2000-plugin-design.md`：

| 行 | 現在寫的 | 改成 |
|---|---|---|
| 7 | 「點下去用瀏覽器打開信箱」 | 點下去在 Desk Notifier 裡看那封信。 |
| 22 | 不做「通知內文放信件開頭的幾行字。內文只放主旨」 | 保留，補一句：系統通知和清單照舊只放主旨，閱讀畫面看得到信的內文（閱讀內文設計第 13 節）。 |
| 34 | 不能變成「密碼、信件主旨、寄件人出現在 checkpoint 或 log」 | 加上「信件內文、附件檔名」。 |
| 147 | 「點下去｜打開使用者填的『信箱網址』」 | 點下去打開閱讀畫面。「打開網頁」打開使用者填的「信箱網址」。 |
| 225 | 「讀信只讀標頭……不下載內文。」 | 要跳通知的信，另外抓 BODYSTRUCTURE 和一個文字段落的開頭，用 `BODY.PEEK`。其他信照舊只讀標頭。 |
| 第 8 節「補漏」 | 每個資料夾最多 200 封 | 加上第 13.4 節的內文上限。 |
| 259 | 版本 `0.1.0` | 子專案 1 改成 0.2.0，這次改成 0.3.0。 |
| 第 11 節 | 測試 | 加第 13.5 節的測試。 |

收件夾設計 `docs/superpowers/specs/2026-12-07-inbox-and-trash-design.md`：

| 行 | 現在寫的 | 改成 |
|---|---|---|
| 137 | 「點整則：用瀏覽器打開網頁，並標成已讀，留在收件夾。」 | 點整則打開閱讀畫面，標成已讀。 |
| 177 | 回收桶「點整則：打開網頁並標成已讀，留在回收桶。」 | 點整則打開閱讀畫面，標成已讀，留在回收桶。 |

其他：

- `docs/writing-plugins.md` 第 467 行「標題和內文不用自己處理……」後面加「完整內文」一節：`Content` 怎麼設、`MinimumHostVersion` 0.3.0、只在 `RunAsync`／`PollAsync` 裡用、不要寫進 log、HTML 要自己先轉成文字。
- `PluginSdk` 的 `NotificationItem` remarks（第 8.1 節）。
- `docs/superpowers/specs/2026-12-07-plugin-updates-design.md`（子專案 3，現在在 `.superpowers/research/`）不用改，已經寫好以 0.3.0 為前提。

## 20. 我自己決定的事

使用者沒有決定、寫這份文件時定的。看文件時請特別確認：

1. 搜尋框不找內文，只找標題和預覽。
2. Mattermost 的表情符號、`@名字`、`~頻道` 照原文顯示。
3. 通知網址打不開時，不顯示「打開網頁」。
4. 標頭的完整時間格式：「今天 14:02」，不同年份「2025/12/1 09:05」。
5. 標頭第二行一律只顯示一行預覽，太長的用「…」截掉。沒有內文時，預覽全文放在內文那一塊。（原本寫「沒有內文時標頭不顯示預覽那一行」，已改成主控決定 3。）
6. 一次只能選取一段文字，不支援跨段落選取。
7. 內文檔讀不出來時當成沒有內文，不顯示錯誤。
8. 附件大小的寫法（1 KB、32 KB、1.2 MB），附件那一塊沒有標題和圖示。
9. 看的時候那一則被永久刪除，自動回到清單，不顯示說明。
10. 在閱讀畫面點左側選單任何一列就關掉閱讀畫面。換到「插件」「設定」再回來，閱讀畫面還在。
11. 系統通知的那一則不在目前清單時，換到「所有通知」，搜尋會被清掉。
12. 滑鼠側鍵「上一頁」也能返回。
13. tooltip 最多 300 字。網址、確認視窗的主機用 punycode。
14. 「文字裡寫的網站」怎麼找（第 7.6 節），開頭的 `www.` 不算差異。
15. 內文的連結另外走一個收 `http` 的打開方法，原本只收 `https` 的留給「打開網頁」。
16. 打開閱讀畫面時焦點在標頭，Tab 的順序是標頭、內文連結、上面一列。
17. 確認視窗的文字（第 7.8 節）。
18. 內文的空白不併，每行結尾的空白拿掉，附件沒有檔名寫「（沒有檔名）」。
19. 內文檔和通知檔共用 `store-key`，用 `purpose` 分開。
20. `notifications.dat` 用 `JsonTypeInfo` modifier 拿掉 `Content` 欄位，檔案和 0.2.0 一模一樣。
21. 內文檔在 `Add` 之前寫，用一把新的 `_contentGate` 包住「收過嗎 → 寫檔 → Add」。
22. 刪內文檔走背景，一批 100 個，刪之前在鎖裡再確認一次。`ForgetConnection` 不走背景。
23. 刪不掉的檔不重試，下次啟動清理。
24. 啟動清理在背景，拿 `_contentGate` 做，不改啟動順序。
25. 區塊模型的上限：8 層、2,000 個區塊、20 欄 200 列、500 個連結、網址 2,000 字。
26. 標題不放大字，只用粗體。
27. 單一換行顯示成換行，跟 Mattermost 網頁版一樣。
28. 純文字網址的結尾規則和全形標點。
29. 連結按鈕沿用 `Button.flat.accent`，內距改成 0。程式碼用等寬字型、會換行。
30. 內文讀檔時先空著，不顯示「載入中」。
31. 打開閱讀畫面的時間目標：2,000 字 100 ms、20,000 字 300 ms。
32. Markdig 放 `DeskNotifier.Core`，`Architecture.Tests` 的表格跟著改，版本寫死 1.6.0。
33. 子專案 4 的安裝檔要附 Markdig 的授權文字。
34. Mattermost 卡片的組法、最多 20 張。
35. Mattermost REST 回應上限 16 MB（研究報告舉例是 4 MB），WebSocket 一則 4 MB（研究報告舉例是 1 MB），超過時斷線重連。
36. Mail2000 用「一輪幾封」決定抓 256 KB 還是 32 KB，一輪合計最多 16 MB。
37. Mail2000 附件大小用 octets × 3 ÷ 4 估算。
38. `PluginContractChecks` 多三項檢查（第 8.4 節）。
39. 驗收文件叫 `docs/stage4-message-content-acceptance.md`。分支的起點改成主控決定 1。
40. 完成後請安全檢查的 agent 看一次。
41. 第 8.3 節的 `IMessageContentSource` 真的要做時，要做成使用者按了才連線。
42. 「附件被截掉」用內文檔裡的 `attachmentsTruncated` 旗標記，不從數量推算，也不加進 SDK。
43. MimeKit 的備案轉換輸出跳脫過的 Markdown，`Content.Format` 用 `Markdown`，因為插件碰不到主程式的區塊模型。

主控決定（負責協調的 agent 決定的，不是使用者）：

1. 三個 repo 的 `feature/message-content` 從子專案 1 併進去的分支開：現在是 desk-notifier `feature/stage2-main-app`、deskkit `feature/initial-libraries`、desk-notifier-plugins `main`。使用者在子專案 1 做完時確認，實作計畫寫下起點 commit。
2. 第 1 步先試做 `SelectableTextBlock` 裡的 `InlineUIContainer` 連結。不通過先用備案甲（自己判斷連結 `Run` 的點擊位置，每段一份連結清單給鍵盤用），甲也不通過才用備案乙（有連結的段落改用不能選取的 `TextBlock`）。
3. 標頭第二行一律只顯示一行預覽，用「…」截掉。Mail2000 在這裡看到主旨，Mattermost 只看到訊息開頭。
4. 從系統通知打開的那一則加進 `_kept`。換到「所有通知」時搜尋照樣清掉，那一則靠 `_kept` 留在清單上。
5. MimeKit 5.0.0 的 `OutputLinkUrls`、`OutputImageAltText` 標成未驗證，第 3 步一開始先查。沒有就用 `HtmlTokenizer` 自己寫轉換。
6. 附件超過 50 個時，附件清單最後寫「只列出前 50 個附件」。「內容太長，只顯示開頭」只在文字被截掉時出現。
7. DeskKit 的 `SideNav` 加一個「點了某一列」的公開事件，點已經選取的那一列也觸發，附 XML 註解、測試、README 和 CHANGELOG。

## 21. 還沒查證、動手前要先確認的

- 【未驗證】Avalonia 的 `ScrollViewer` 藏起來再出現時，捲動位置會不會被重設（第 7.4 節）。
- 【未驗證】Windows 朗讀程式念不念得出 `SelectableTextBlock` 的文字和裡面的連結按鈕（第 7.7 節）。
- 【未驗證】`InlineUIContainer` 放在 `SelectableTextBlock` 裡，Tab 走不走得到、會不會跟著文字換行（第 10.4 節）。第 1 步一開始先試做，通過條件寫在第 16 節。不通過時照下面的順序改：【主控決定】
  - 備案甲：保留 `SelectableTextBlock`，連結用一般的 `Run` 畫。滑鼠點擊時自己判斷點到哪個連結的 `Run`。鍵盤用每段一份連結清單：Tab 依序停在每個連結上，停住時畫出焦點外框，Enter 觸發連結事件，螢幕報讀念得到連結文字。
  - 備案乙：甲也做不到，才讓有連結的段落改用不能選取的 `TextBlock`，裡面放連結按鈕。沒有連結的段落照樣用 `SelectableTextBlock`。這時有連結的段落不能選取文字，要寫進驗收文件。
- 【未驗證】子專案 1 的 `NotificationsViewModel.Show` 換地方時會不會清掉 `_kept`（第 7.5 節）。
- 【未驗證】`SelectableTextBlock` 排 20,000 個中文字要多久（第 10.5 節）。
- 【未驗證】Markdig 1.6.0 的表格、刪除線、自動連結擴充的方法名稱（第 10.2 節）。
- 【未驗證】Mattermost 網頁版是不是把單一換行顯示成換行（第 10.2 節）。
- 【未驗證】Mattermost 11.9.1 的 post 回應和 `posted` 事件裡有沒有 `metadata.files`，欄位名稱（第 12.1 節）。
- 【未驗證】MailKit 5.0.0 抓「某段落前 N bytes」的方法和參數，MimeKit 解碼和轉 charset 的做法（第 13.3 節）。
- 【未驗證】MimeKit 5.0.0 的 `HtmlToText` 有沒有 `OutputLinkUrls`、`OutputImageAltText`、`MaxInputLength`、`MaxElementDepth`。查到的是最新版 README。第 3 步一開始先查，前兩個沒有就用第 13.3 節的 `HtmlTokenizer` 備案。【主控決定】
- 【未驗證】MailKit 的 `Attachments` 會不會列出 inline 圖片（第 13.3 節）。
- 【未驗證】Mail2000 主機回的 `BODYSTRUCTURE` 對 HTML 信、附件、內嵌圖片的描述標不標準，要用真的信測（研究報告第 9 節）。
- 【未驗證】檔案刪掉後磁碟上可能留著舊的區塊（第 9.4 節）。
- 【估算】第 9、13、14 節的檔案大小、時間、來回次數都是推算的，沒有量過。

## 22. 查過的資料

- [NuGet：Markdig](https://www.nuget.org/packages/Markdig)：最新版 1.6.0、BSD-2-Clause、net10.0 沒有相依。
- [Markdig 文件：Disable HTML parsing](https://github.com/xoofx/markdig/blob/main/site/docs/extensions/other.md)
- [Markdig 文件：Nesting depth limit](https://github.com/xoofx/markdig/blob/main/site/docs/advanced/pipeline.md)
- [MimeKit README：HtmlToText](https://github.com/jstedfast/mimekit/blob/master/README.md)
- [MailKit：MessageSummary 的 TextBody、HtmlBody、Attachments](https://deepwiki.com/jstedfast/MailKit/4-message-representation)
- [IMAP RFC 9051 第 6.4.5 節：BODY.PEEK](https://www.rfc-editor.org/rfc/rfc9051#section-6.4.5)
- [Microsoft Learn：HttpClient.MaxResponseContentBufferSize](https://learn.microsoft.com/dotnet/api/system.net.http.httpclient.maxresponsecontentbuffersize)
- 研究報告第 10 節列的其他資料。
