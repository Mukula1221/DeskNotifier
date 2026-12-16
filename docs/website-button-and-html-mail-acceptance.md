# 「打開網頁」按鈕和 HTML 信驗收項目

這一版有兩項修改：

- 左邊選單點 Mail2000 或 Mattermost 時，標題那一行、搜尋框左邊多一個「打開網頁」。按下去用瀏覽器打開那組連線設定裡的網址：Mail2000 是「信箱網址」，Mattermost 是「伺服器網址」。
- 只有 HTML 的 Mail2000 信，閱讀畫面顯示粗體、清單、表格和連結。之前只有一整片純文字。同時有純文字版本的信，照舊顯示純文字版本。

自動測試涵蓋：哪些頁面有按鈕、按下去打開哪個網址、改了設定網址跟著變；HTML 每種標籤轉成什麼、排版用的表格攤平、隱藏的文字不顯示、Markdown 符號照原樣顯示、標籤巢狀太深時改顯示純文字。下面要用真的信箱和 Mattermost 確認。每一項填「通過」或「不通過」。

更新日期：2026-12-17。

## 打包和啟動

維護者的電腦已經打包好兩樣東西：

- `desk-notifier\artifacts\installer-1.1.0\DeskNotifierApp-win-Setup.exe`：主程式 1.1.0 的安裝檔。同一個資料夾的 `DeskNotifierApp-win-Portable.zip` 是解壓縮版。
- `desk-notifier-plugins\artifacts\Mail2000-1.1.0.dnplugin`：Mail2000 插件 1.1.0，沒有簽章。

要重新打包的話，需要 .NET 10 SDK，`desk-notifier`、`deskkit`、`desk-notifier-plugins` 放在同一層。`desk-notifier` 切到 `feature/plugin-page-website`，`desk-notifier-plugins` 切到 `feature/mail2000-html-markdown`。在 `desk-notifier` 的根目錄打包主程式：

```powershell
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win-1.1.0 --nologo
```

```powershell
dotnet vpk pack --packId DeskNotifierApp --packVersion 1.1.0 --packDir artifacts/app-win-1.1.0 --runtime win-x64 --packTitle "Desk Notifier" --mainExe DeskNotifier.exe --shortcuts StartMenuRoot --outputDir artifacts/installer-1.1.0
```

再到 `desk-notifier-plugins` 的根目錄打包 Mail2000 插件：

```powershell
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mail2000/Mail2000.csproj --output artifacts
```

在驗收的電腦換成這一版：

1. 從常駐圖示的選單按「結束」。
2. 之前用安裝檔裝的：先到 Windows「設定 → 應用程式」解除安裝 Desk Notifier，再點新的 `DeskNotifierApp-win-Setup.exe`。解除安裝會保留設定、通知、插件和密碼。之前用解壓縮版的：把舊的資料夾整個換成新的解壓縮版，再點裡面的 `DeskNotifier.exe`。
3. 到「設定」最下面的「版本」，確認寫「目前版本 1.1.0」。
4. 到「插件」畫面按「從檔案安裝…」，選 `Mail2000-1.1.0.dnplugin`。確認視窗會寫「要把「Mail2000」換成 1.1.0 嗎？」，下面有「這個插件沒有簽章」的警告，這個檔本來就沒簽章，按「安裝」。原本的設定保留。裝完按畫面上方的「重新啟動」。

## 事前準備

- Mail2000 和 Mattermost 插件已經裝好、啟用，連線正常。
- 第 3、4 項要一封「只有 HTML」的信。Outlook、Gmail 和大部分信件程式寄的信同時有純文字和 HTML 兩個版本，插件會用純文字版本，看不出這次的修改。用下面的指令寄一封給自己最準。

先在 PowerShell 貼上這段，設定信件內容：

```powershell
$html = @'
<p>測試<b>「粗體」</b>，<i>斜體</i>，<s>刪除線</s>。</p>
<ul><li>第一項</li><li>第二項</li></ul>
<table border="1"><tr><th>欄位</th><th>內容</th></tr><tr><td>狀態</td><td>已完成</td></tr></table>
<p>請看<a href="https://example.com/">說明文件</a>，或直接開https://example.com/docs</p>
<p><img src="https://example.com/logo.png" alt="公司標誌"></p>
<div style="display:none">這行不應該出現</div>
'@
```

再執行下面這行寄出。`<SMTP 主機>` 換成公司寄信用的主機，兩個 `<你的信箱>` 換成自己的信箱，會跳出視窗要你輸入帳號密碼。寄不出去的話，請 IT 確認寄信主機和 port，或改用公司內部系統寄來的通知信（簽核、公告這類系統常常只寄 HTML）。

```powershell
Send-MailMessage -SmtpServer <SMTP 主機> -Port 587 -UseSsl -Credential (Get-Credential) -From <你的信箱> -To <你的信箱> -Subject "Desk Notifier HTML 測試" -Body $html -BodyAsHtml -Encoding utf8
```

## 驗收項目

1. **Mail2000 的「打開網頁」**
   - 做：左邊選單點 Mail2000，按搜尋框左邊的「打開網頁」。
   - 預期：瀏覽器打開 Mail2000 插件設定裡的「信箱網址」。
   - 結果：

2. **Mattermost 的「打開網頁」，其他頁面沒有**
   - 做：左邊選單點 Mattermost，按「打開網頁」。再依序點「所有通知」「稍後提醒」「已加星號」「回收桶」。
   - 預期：瀏覽器打開 Mattermost 插件設定裡的「伺服器網址」。「所有通知」「稍後提醒」「已加星號」「回收桶」的標題那一行都沒有「打開網頁」，只有搜尋框。
   - 結果：

3. **只有 HTML 的信**
   - 做：照「事前準備」寄一封測試信給自己。等通知跳出來，點那一則。
   - 預期：
     - 第一行的「粗體」兩個字是粗體，括號「」不是粗體。「斜體」是斜體，「刪除線」有刪除線。
     - 「第一項」「第二項」是清單，前面有項目符號。
     - 「欄位／內容」「狀態／已完成」是一個兩欄的表格。
     - 「說明文件」和 `https://example.com/docs` 都可以點，點了打開瀏覽器。
     - 看得到「公司標誌」四個字，沒有圖片。
     - 沒有出現「這行不應該出現」。
     - 整封信沒有出現 `**`、`[`、`]`、`|` 這類符號。
   - 結果：

4. **清單那一行和桌面通知**
   - 做：看第 3 項那封信在通知清單的那一行，和跳出來的桌面通知。
   - 預期：都是純文字，例如「測試「粗體」，斜體，刪除線。」，沒有 `**`、`[`、`]` 這類符號。回到信箱網頁看，那封信仍是未讀。
   - 結果：

5. **同時有純文字版本的信照舊**
   - 做：從 Outlook 或 Gmail 寄一封有粗體字的信給自己。點那一則。
   - 預期：和 1.0 一樣顯示純文字版本，沒有粗體。Gmail 的純文字版本會在粗體字前後加 `*`，例如 `*重要*`，這樣也算通過。
   - 結果：
