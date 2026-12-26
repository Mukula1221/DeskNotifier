# 閱讀內文驗收項目

這一版加上「閱讀畫面」。在「通知」畫面點一則通知，或點 Windows 跳出來的系統通知，清單換成那一則的完整內文：Mattermost 的訊息照格式顯示粗體、清單、程式碼、連結、表格，Mail2000 的信顯示成文字和連結，有附件就列出檔名和大小。要回網頁才按右上角的「打開網頁」。

內文在插件送通知時一起帶來，加密存在電腦上，所以沒網路、沒連 VPN 也看得到。閱讀畫面不載入圖片，也不會把訊息或信標成已讀。

這份驗收用真的 Mattermost 和 Mail2000，需要同事幫忙傳訊息和寄信。照下面的步驟操作一遍，每一項填「通過」或「不通過」。

更新日期：2026-12-08。

文件裡的網址一律寫 `https://chat.example.com` 和 `https://mail.example.com`，驗收時換成你們公司真的網址。

## 打包和啟動

主程式和兩個插件都要用 `feature/message-content` 重新打包。主程式是 0.3.0，兩個插件的檔名都是 `-0.3.0.dnplugin`。兩個插件都要 0.3.0 以上的主程式，裝到舊版主程式會被擋下來。先關掉正在跑的 Desk Notifier 再打包。

需要 .NET 10 SDK，`desk-notifier`、`deskkit`、`desk-notifier-plugins` 放在同一層，三個 repo 都切到 `feature/message-content`。打開 PowerShell，先在 `desk-notifier` 的根目錄打包主程式：

```powershell
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
```

再到 `desk-notifier-plugins` 的根目錄打包兩個插件：

```powershell
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mattermost/Mattermost.csproj --output artifacts
```

```powershell
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mail2000/Mail2000.csproj --output artifacts
```

兩行指令做出 `artifacts/Mattermost-0.3.0.dnplugin` 和 `artifacts/Mail2000-0.3.0.dnplugin`。回到 `desk-notifier` 的根目錄啟動，每次重開也用這一行：

```powershell
.\artifacts\app-win\DeskNotifier.exe
```

- 用預設的資料夾 `%LOCALAPPDATA%\DeskNotifier`，點舊通知重新啟動才會是同一份。
- 已經裝了舊版插件的，一樣從「插件」畫面的「從檔案安裝…」裝新版，確認視窗會寫「要把「Mattermost」換成 0.3.0 嗎？」，原本的設定保留。裝完按畫面上方的「重新啟動」。
- 舊版插件送的通知沒有完整內文，閱讀畫面只顯示通知上那一行字。這一項不算不通過，只要用新版插件收到的通知測。

## 事前準備

- 一個真的 Mattermost 帳號，和一個願意幫忙傳訊息的同事（下面叫「同事」）。
- 一個真的 Mail2000 信箱，和另一個能寄信給它的信箱（下面叫「別的信箱」）。
- 兩個插件都啟用：「插件」畫面選插件，填好設定，按「儲存」，再按右上角的「…」點「啟用」。Mail2000 的「信箱網址」要填，第 5 項會用到。
- 要測的時候，Mattermost 和信箱的網頁都先關掉，不然會被當成正在看而不跳，或信被你自己點成已讀。
- log 在 `%LOCALAPPDATA%\DeskNotifier\logs`，每天一個檔。不通過時要把裡面的幾行貼回來，貼之前先把帳號、主旨、寄件人、網址遮掉。

## 驗收項目

1. **Mattermost 的格式**
   - 做：請同事私訊你下面這段（整段貼上，Mattermost 會照 Markdown 顯示），再到「通知」畫面點那一則。

     ````
     **粗體** *斜體* ~~刪除線~~ `程式碼`

     - 第一項
     - 第二項

     > 引言

     ```
     var x = 1;
     ```

     | 欄 | 值 |
     |---|---|
     | 甲 | 1 |

     [說明](https://www.example.com) ![圖](https://www.example.com/a.png)
     ````

   - 預期：粗體、斜體、刪除線、程式碼、清單、引言、程式碼區塊、表格都照格式顯示。「說明」是可以點的連結。圖片不載入，顯示成「圖片：圖」的連結。回到 Mattermost 網頁看，那一則仍是未讀。
   - 結果：

2. **Mattermost 的檔案**
   - 做：請同事私訊你一個檔案（例如一張截圖或一個 Excel 檔）。點那一則。
   - 預期：閱讀畫面下方的「附件」列出檔名和大小，大小和 Mattermost 網頁上寫的差不多。
   - 結果：

3. **只有 HTML 的信**
   - 做：從別的信箱轉寄一封電子報（有圖片和連結的那種）到 Mail2000。等通知跳出來，點那一則。
   - 預期：看得到電子報的文字。連結的網址跟在文字後面一起顯示，網址可以點。沒有圖片，也沒有出現程式碼一類的亂碼。回到信箱網頁看，那封信仍是未讀。
   - 結果：

4. **有附件的信**
   - 做：從別的信箱寄一封有兩個附件的信（例如一個 Word 檔、一個 PDF）。點那一則。
   - 預期：「附件」列出兩個檔名。大小和信箱網頁上寫的差不多（插件用估算的，差個幾 % 算通過）。信裡內嵌的圖片（簽名檔的 logo 一類）不算附件，不會列出來。
   - 結果：

5. **很長的信**
   - 做：從別的信箱寄一封很長的純文字信（超過 2 萬字，例如貼上一份長的文字檔內容）。點那一則，捲到最下面。
   - 預期：最後一行是「內容太長，只顯示開頭」。按右上角的「打開網頁」，瀏覽器打開 Mail2000 的「信箱網址」。
   - 結果：

6. **點系統通知**
   - 做：請同事再私訊你一句話，系統通知跳出來時直接點它。到「設定」打開「通知不顯示內容」，再請同事私訊一句，再點一次系統通知。最後把「通知不顯示內容」關回來。
   - 預期：兩次都打開 Desk Notifier 的閱讀畫面，顯示的是那一則，不會開瀏覽器。第二次的系統通知上沒有訊息內容，但閱讀畫面一樣看得到。
   - 結果：

7. **返回和鍵盤**
   - 做：「通知」清單有十幾則以上時，捲到中間，點一則，按左上角的「返回」。再只用鍵盤做一次：用 Tab 和方向鍵移到一則，按 Enter 打開，按 Esc 返回。另外試 Alt+←，和滑鼠側邊的「上一頁」鍵。
   - 預期：回到清單原本的捲動位置。用鍵盤打開的，回來時焦點框在剛才那一則上。Alt+← 和滑鼠側鍵也會返回。
   - 結果：

8. **要先確認的連結**
   - 做：請同事私訊你 `http://www.example.com`，再私訊 `[www.example.com](https://www.example.org)` 和 `[請到 www.example.com 登入](https://www.example.org)`。打開三則，分別點裡面的連結。
   - 預期：第一則跳出「要打開沒有加密的網址嗎？」。第二、三則跳出「要打開這個連結嗎？」，說明寫「連結上寫的是 www.example.com，實際會打開 www.example.org。」。三個都按「取消」不會開，按「打開」才開。`https` 而且文字沒有寫別的網站的連結（例如第 1 項的「說明」），點了直接開。
   - 結果：

9. **沒網路也看得到**
   - 做：拔掉網路線或關掉 Wi-Fi（Mail2000 也可以只斷 VPN）。打開之前收到的一則 Mattermost 訊息和一封信。
   - 預期：內文和附件清單照樣看得到。插件的狀態會變成連不上，這是正常的。測完接回網路。
   - 結果：

10. **刪除後內文也刪掉**
    - 做：打開檔案總管，到 `%LOCALAPPDATA%\DeskNotifier\contents`，每個連線一個資料夾。記下 Mattermost 那個資料夾裡有幾個檔。到「回收桶」永久刪除一則 Mattermost 的通知，再看一次檔案數。最後到「插件」畫面移除 Mail2000，重新啟動後再看 `contents`。
    - 預期：永久刪除後，Mattermost 資料夾的檔案少一個。移除 Mail2000 後，Mail2000 那個資料夾不見了。驗完再把 Mail2000 裝回去。
    - 結果：

11. **在來源刪掉的訊息**
    - 做：請同事私訊你一句話。你打開那一則的閱讀畫面，停在那裡。請同事在 Mattermost 刪掉那則訊息。
    - 預期：閱讀畫面自動回到清單。「通知」清單和「回收桶」都找不到那一則。
    - 結果：

12. **內文不會外洩到其他檔案**
    - 做：用第 1 項訊息裡的「第一項」和第 4 項的附件檔名，在 `%LOCALAPPDATA%\DeskNotifier` 的 log、`settings.json`、匯出的設定檔裡搜尋。PowerShell 可以這樣搜（把字換掉）：

      ```powershell
      Get-ChildItem "$env:LOCALAPPDATA\DeskNotifier" -Recurse -File -Include *.log,*.json | Select-String -SimpleMatch '第一項'
      ```

    - 預期：找不到。內文只存在 `contents` 底下的加密檔裡，用記事本打開是亂碼。
    - 結果：

13. **螢幕報讀**
    - 做：按 Ctrl+Win+Enter 打開 Windows 朗讀程式。用鍵盤打開一則通知，用 Tab 走過閱讀畫面。
    - 預期：念得出「返回」、標題、內文和附件的檔名。測完再按一次 Ctrl+Win+Enter 關掉。
    - 結果：

14. **各種外觀都看得清楚**
    - 做：到「設定」的外觀，色彩換「淺色」「深色」，強調色換「綠」「藍」「橘」，每一種組合都打開第 1 項那一則。
    - 預期：文字、連結、程式碼、表格框線都看得清楚，沒有哪一塊和背景糊在一起。
    - 結果：

15. **開久了也正常**
    - 做：兩個插件開著 30 分鐘以上，期間照常收訊息和信。打開當天的 log。
    - 預期：log 裡沒有「資料太大」。Mail2000 的「登入信箱」只出現在一開始和斷線重連時，不會每一輪都出現。
    - 結果：

## 這一版沒有的

- 閱讀畫面不能回覆、不能轉寄，也不能下載附件。要做這些，按「打開網頁」到網頁上做。
- 圖片一律不載入，只顯示替代文字。
- 同事在 Mattermost 編輯過的訊息，閱讀畫面顯示的還是收到當下的內容。
- 很長的內容只存開頭，最多 2 萬字。Mail2000 一封最多抓 256 KB，一次來超過 20 封時每封只抓 32 KB。

## 驗收完要清掉的東西

驗收完要清的東西和 `docs/stage3-mattermost-acceptance.md` 最後一節一樣，照那一節做。`contents` 資料夾在 `%LOCALAPPDATA%\DeskNotifier` 裡面，會跟著一起刪掉。
