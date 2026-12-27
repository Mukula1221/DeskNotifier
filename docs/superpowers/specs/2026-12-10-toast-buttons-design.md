# Windows 通知上的按鈕 設計

## 要做什麼

一則信或一則訊息跳出來的 Windows 系統通知，下面加兩個按鈕：

| 按鈕 | 按了之後 |
|---|---|
| 打開網頁 | 用瀏覽器打開那一則，並標成已讀。和閱讀畫面的「打開網頁」一樣。 |
| 標成已讀 | 只把 Desk Notifier 清單裡那一則標成已讀，不打開任何視窗。 |

- 按鈕的字最多五個中文字。0.12.0 加了第三顆按鈕「1 小時後提醒」之後，每顆按鈕只剩三分之一寬，原本的「在瀏覽器打開」六個字被擠成兩行。使用者 2026-12-10 決定改叫「打開網頁」，閱讀畫面一起改。「1 小時後提醒」連數字和空格是七個字，也會擠成兩行，0.16.1 改叫「稍後提醒」，和閱讀畫面的按鈕同名。
- 網址不能安全打開時（不是 `https`，或網址裡有帳號密碼），不顯示「打開網頁」。
- 「標成已讀」預設不會改信箱或聊天室本身的狀態。連線打開「已讀狀態同步」才會，見 `2026-12-11-read-sync-design.md`。
- 點通知本身照舊打開閱讀畫面。
- 下面這幾種通知不加按鈕，點下去照舊打開清單或設定：合併的「有 3 則新通知」、「你不在時有…」、斷線或需要登入。
- 「隱藏通知內容」打開時，通知只寫「1 封新信」，按鈕照樣有。按鈕的文字不帶內容。

## deskkit 0.2.0

### DeskKit.Core

- 新增 `ToastButton(string Id, string Text)`。`Id` 是程式自己認的名稱，`Text` 是按鈕上的字。
- `Toast` 加 `Buttons`，用 `init` 設定，預設沒有按鈕。設定時複製一份，之後改原本的清單不影響通知。設成 null 丟 `ArgumentNullException`。
- 比較兩則 `Toast` 時，按鈕也照順序比。不然兩則一樣的通知會因為清單是不同的物件而不相等。
- `IToastService` 加 `event Action<string, string>? ButtonClicked`，參數是 `Toast.Id` 和 `ToastButton.Id`。
  - 觸發之前要先收掉那則通知，和 `Clicked` 一樣。
  - 不能顯示按鈕的實作照樣跳通知，只是沒有按鈕，也不觸發 `ButtonClicked`。
- 自己實作 `IToastService` 的程式要加上 `ButtonClicked`，所以是不相容的改動，版本升到 0.2.0。

### DeskKit.UI 的 `ToastService`

- 最多 5 個按鈕，超過丟 `ArgumentException`。5 是 Windows 的上限。
- 按鈕是 null、`Id` 或 `Text` 是 null，丟 `ArgumentNullException`。`Id` 是空字串、`Text` 只有空白，丟 `ArgumentException`。
- 按鈕的文字和標題一樣先整理：一行，最多 40 字，避開 `ms-resource:` 開頭。
- Windows 和 macOS 都顯示按鈕，macOS 要把滑鼠移到通知上才看得到。其他系統照樣跳通知，但是沒有按鈕。
- 同一個 `Id` 再跳一次時，按鈕換成新的。新的那則沒有按鈕的話，原本的按鈕拿掉。
- 使用者按了按鈕：先收掉那則通知，再在畫面執行緒觸發 `ButtonClicked`。
- 程式重新啟動之後，按上次留下的通知上的按鈕，也會觸發 `ButtonClicked`。`Id` 超過 200 字的例外，和 `Clicked` 一樣。

Avalonia.Labs.Notifications 12.2.0 的行為，2026-12-10 用套件真正的程式呼叫過：

- 按鈕放在通知 XML 的 `<actions>`，文字會跳脫成 XML。
- 按下按鈕時，`NotificationCompleted` 的 `IsActivated` 是 false，`ActionTag` 是按鈕的 `Id`。
- 點整則通知時，`IsActivated` 是 true，`ActionTag` 是 null。
- 按鈕的 `Id` 會先編碼再放進通知，有 `;`、`=`、`%` 也能原樣拿回來。

### 發布

照 `CONTRIBUTING.md` 的「發布前的檢查」打包、掃描，在本機打 tag `v0.2.0`，不 push。

## desk-notifier 0.8.0

- `NotificationCenter` 跳單則的通知時加按鈕，並訂閱 `ButtonClicked`：
  - `open`：和清單上的「打開網頁」走同一段程式。那一則已經不在清單的話，打開通知清單。
  - `read`：標成已讀，留在收件夾。那一則已經不在清單的話，不做任何事。
  - 其他的按鈕 `Id` 不做任何事。
- `ToastWatch` 把 `ButtonClicked` 轉給真的 `ToastService`。
- 改用 deskkit 0.2.0：`Directory.Build.props` 的 `DeskKitVersion`，以及 README 要 checkout 的 tag。
- 新增驗收文件 `docs/toast-buttons-acceptance.md`。自動測試跳不出真的通知，按鈕要在真的 Windows 上按過。
