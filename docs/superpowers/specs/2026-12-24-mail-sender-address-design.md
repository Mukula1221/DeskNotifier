# Mail2000 通知固定顯示寄件人 email 設計

2026-12-24。改的是 Mail2000 插件通知的標題，和主程式閱讀畫面標題的排版。標題會出現在三個地方：Windows 系統通知、「通知」畫面的清單、點進去的閱讀畫面。

## Claude 自己補的決定

- 〔Claude 定〕email 接在名稱後面，寫成「王小明 <wang@example.com>」。一般信箱軟體都這樣寫，而且只改插件就做得到。
- 〔Claude 定〕名稱太長時截短名稱，不截 email。不然釣魚信可以把名稱取得很長，把 email 擠到看不見。
- 〔Claude 定〕email 超過 60 個字時省略中間，留開頭和最後 40 個字。網域的最後面才看得出是誰的網站。
- 〔Claude 定〕網域有英文以外的字時，顯示 `xn--` 開頭的編碼。有些外文字母和英文長得一樣，照原樣顯示看不出是假的。
- 〔Claude 定〕名稱裡的 `<` `>` 拿掉。這樣標題裡用 `<>` 包起來的只會是真正的 email。
- 〔Claude 定〕信裡沒有 email 時寫「（沒有 email）」，和「（沒有主旨）」同一種寫法。
- 〔Claude 定〕閱讀畫面的標題排不下時換行，最多六行。原本視窗縮小時右邊直接切掉，看不到網域的結尾。1.3.0 把標題的字放大，三行放不下 200 字的標題，所以從三行加到六行。
- 〔Claude 定〕插件版本改成 1.2.0，主程式改成 1.1.1。兩個可以分開發布，插件 1.2.0 搭配主程式 1.1.0 也能用。
- 〔沒查〕Windows 通知一行實際放得下幾個字，是用字寬估的。這台不能跳真的通知，要在裝了 Desk Notifier 的電腦看。

## 目的

〔使用者定 12/24〕Mail2000 的通知除了寄件人名稱，固定要顯示 email，因為要靠 email 判斷是不是釣魚信。

## 考慮過的做法

| 做法 | 結果 |
|---|---|
| 標題放「名稱 <email>」 | 採用〔Claude 定〕。微軟文件寫標題最多兩行〔查過：[App notification content](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-content)〕，內文照舊是主旨一行、信件開頭一行 |
| email 在內文自己一行 | 不採用〔Claude 定〕。主程式的內文最多兩行〔查過：`NotificationCenter.Toasts.cs`、`ToastService.cs`〕，要擠掉信件開頭，或是主程式、DeskKit 一起改版 |

## 規則

| 信裡的寄件人 | 標題 |
|---|---|
| 名稱「王小明」，email `wang@example.com` | `王小明 <wang@example.com>` |
| 只有 email，或名稱和 email 一樣 | `wang@example.com` |
| 名稱「總經理 <boss@example.com>」，email `evil@bad.example` | `總經理 boss@example.com <evil@bad.example>` |
| email 的網域是 `аpple.com`，第一個字是俄文字母 | `Apple <service@xn--pple-43d.com>` |
| 只有名稱，沒有 email | `王小明（沒有 email）` |
| 都沒有 | 空白，主程式會改顯示「新信」，和原本一樣 |

- 名稱和 email 合計最多 70 個半形字寬，中文字算兩個。名稱至少留 10 個字寬。

## 連帶的影響

- 「通知規則」會比對標題〔查過：`ToastRules.cs`〕，所以「一定要跳的人」可以填 email 或網域。「有這些字就不跳」「有這些字才跳」也會比對到 email，例如「有這些字就不跳」填 `news`，`newsletter@…` 寄來的信就不跳。
- 已經在清單裡的舊通知不會補上 email，標題是收到當下存的〔查過：`NotificationStore.cs`〕。
- 打開「設定」的「通知不顯示內容」時，系統通知照舊只寫「1 封新信」，看不到寄件人和 email〔查過：`NotificationCenter.Toasts.cs`〕。

## 已知限制

- 寄件人的 email 本身也能假冒。這裡只顯示信上寫的 email，不檢查是不是真的從那裡寄出。
- 「通知」畫面的清單標題只有一行，排不下時結尾是「…」。長的 email 要點進閱讀畫面看完整的。視窗是預設寬度 860 時，「王小明 <wang@example.com>」這種長度排得下〔查過：畫出來看過〕。
- 系統通知的標題連同「Mail2000：」最多 100 個字〔查過：`ToastService.cs`〕。連線名稱自己改成很長時，email 的結尾可能被截掉。
