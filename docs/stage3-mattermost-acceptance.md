# 第三階段驗收項目：Mattermost 插件

這一版加上 Mattermost 插件。插件登入你的 Mattermost 帳號，沒開網頁時，同事私訊你、提到你、回覆你追蹤的討論串，都會在 5 秒內跳出系統通知，點下去打開那則訊息。插件只讀，不會回覆、不會標已讀。

這份驗收用真的 Mattermost，需要同事幫忙傳訊息。照下面的步驟操作一遍，每一項填「通過」或「不通過」。

更新日期：2026-12-07。

文件裡的網址一律寫 `https://chat.example.com`，驗收時換成你們公司真的網址。

## 打包和啟動

需要 .NET 10 SDK，`desk-notifier`、`deskkit`、`desk-notifier-plugins` 放在同一層。打開 PowerShell，先在 `desk-notifier` 的根目錄打包主程式：

```powershell
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
```

再到 `desk-notifier-plugins` 的根目錄打包插件：

```powershell
dotnet run --project ../desk-notifier/src/DeskNotifier.PluginPack -- src/Mattermost/Mattermost.csproj --output artifacts
```

第二段做出 `artifacts/Mattermost-0.1.0.dnplugin`。回到 `desk-notifier` 的根目錄啟動，每次重開也用這一行：

```powershell
.\artifacts\app-win\DeskNotifier.exe
```

- 用預設的資料夾 `%LOCALAPPDATA%\DeskNotifier`，開機啟動和點舊通知重新啟動才會是同一份。
- 之前驗收第二階段留下的東西沒清的話，先照最後的「驗收完要清掉的東西」清一次。
- 插件從「插件」畫面的「從檔案安裝…」裝，選 `desk-notifier-plugins/artifacts/Mattermost-0.1.0.dnplugin`，按「安裝」，再按畫面上方的「重新啟動」。

## 事前準備

- 一個真的 Mattermost 帳號，和一個願意幫忙傳訊息的同事（下面叫「同事」）。
- 一個你和同事都在的一般頻道（下面叫「測試頻道」），可以隨便發言。
- 兩台以上的裝置或兩個瀏覽器會比較方便：一個開 Mattermost 網頁，一個放工具。
- 第 4 項開始要先啟用插件：「插件」畫面選「Mattermost」，填好設定，按「儲存」，再按右上角的「…」點「啟用」。
- 要看的通知有兩處：系統通知，和工具「通知」畫面的清單。
- 要測的時候，網頁都先關掉或切到別的頻道，不然會被當成「正在看」而不跳。

## 驗收項目

1. **安裝並測試連線**
   - 做：安裝插件後，到「插件」畫面選「Mattermost」。「伺服器網址」填 `https://chat.example.com`，填「帳號」和「密碼」，按「測試連線」。再把「伺服器網址」換成瀏覽器網址列的網址（帶團隊名稱，例如 `https://chat.example.com/myteam/channels/town-square`），再按一次「測試連線」。
   - 預期：兩次都顯示「連線成功」。「帳號」欄下面有一行說明：「工具開著時，Mattermost 不會把你當成離線。手機推播設成只有離線時才推，就會收不到。」
   - 結果：

2. **密碼打錯**
   - 做：「密碼」故意打錯，按「測試連線」。
   - 預期：顯示「帳號或密碼錯誤」。按一次只登入一次，不會自己重試。
   - 結果：

3. **頻道清單**
   - 做：填回正確的密碼，點「這些頻道的每則訊息都通知」。
   - 預期：列出你加入的頻道，用頻道的顯示名稱，不含私訊和群組私訊。可以一個都不選。先選「測試頻道」，按「儲存」並啟用插件。
   - 結果：

4. **私訊**
   - 做：關掉 Mattermost 網頁。請同事私訊你一句話。
   - 預期：5 秒內跳出通知，標題是「Mattermost：{同事} 私訊你」，內文是那句話的開頭。點通知，瀏覽器打開那則私訊。回到網頁看，那一則仍是未讀，沒有被插件標成已讀。
   - 結果：

5. **各種會跳的訊息**
   - 做：請同事依序做下面四件事，每件之間隔幾秒。第四件之前，先到你自己的網頁追蹤一個討論串（在討論串旁按「追蹤」，或你自己在裡面回覆過）。
     1. 在測試頻道發一則 `@你的帳號 你好`。
     2. 在測試頻道發一則 `@channel 開會了`。
     3. 在你追蹤的討論串裡回覆一則。
     4. 另外選一個頻道，你在插件的「這些頻道的每則訊息都通知」選它，請同事直接在頻道發言。
   - 預期：各跳一次，共四則，標題和「通知」清單裡的種類如下：
     1. 「Mattermost：{同事} 在 {頻道} 提到你」，種類「提到你」。
     2. 「Mattermost：{同事} 在 {頻道} 提到你」，種類「提到你」。
     3. 「Mattermost：{同事} 在 {頻道} 回覆討論串」，種類「討論串回覆」。
     4. 「Mattermost：{同事} 在 {頻道}」，種類「頻道訊息」。
     {頻道} 是頻道的顯示名稱，不是網址裡的名稱。
   - 結果：

6. **不該跳的**
   - 做：請同事做兩件事。(a) 在一個你沒有指定的一般頻道，發一則沒有 @你 的訊息。(b) 到網頁把一個頻道設成「靜音」（頻道名稱旁的選單，「靜音頻道」），而且那個頻道沒有在插件的「這些頻道的每則訊息都通知」裡。請同事在那個頻道 @你。
   - 預期：兩件都沒有通知，「通知」清單也沒有新增。
   - 結果：

7. **正在看的對話不跳**
   - 做：在網頁打開和同事的私訊對話，停在那裡。請同事再傳一則。
   - 預期：沒有系統通知，「通知」清單也沒有這一則。
   - 結果：

8. **在網頁看過就收回**
   - 做：關掉網頁。請同事在測試頻道 @你，等通知跳出來、「通知」清單出現這一則（先不要點）。到網頁打開測試頻道。
   - 預期：「通知」清單裡那一則在幾秒內不見。
   - 結果：

9. **睡眠期間補漏**
   - 做：讓電腦睡眠。請同事在睡眠期間私訊你 2 則。喚醒電腦。
   - 預期：喚醒後，「通知」清單補進這 2 則，系統通知寫「你不在時有 2 則私訊」之類的合併文字。到網頁看，這 2 則仍是未讀，插件沒有把訊息標成已讀。點「通知」清單裡的一則，打開的是那一則訊息。
   - 結果：

10. **斷網再接回**
    - 做：拔掉網路線或關 Wi-Fi，2 分鐘內看常駐圖示。接回網路，等幾十秒。斷網的期間請同事私訊你 1 則。
    - 預期：斷網後 2 分鐘內，圖示變成橘色，插件狀態是「連不上」。接回後自動恢復，狀態回到「正常」，並補上斷網期間漏掉的那一則。
    - 結果：

11. **改密碼後重新啟動**
    - 做：先到網頁把你的密碼改掉（改完記得之後要用新密碼）。從常駐圖示的選單按「結束」，再重新啟動工具。重啟後等 2 分鐘。
    - 預期：只試一次登入就停下來。跳出「Mattermost 需要重新登入」，狀態是「需要重新登入」，等的這段時間沒有再試。點通知打開「插件」畫面，選到 Mattermost。重新輸入新密碼、儲存之後恢復「正常」。
    - 結果：

12. **登入中的裝置不會一直增加**
    - 做：在網頁開「設定 > 安全性 > 登入中的裝置」，記下有幾筆。工具正常執行時，從常駐圖示的選單按「結束」再重新啟動，連做 3 次。再看一次「登入中的裝置」。讓電腦睡眠一次再喚醒，再看一次。
    - 預期：筆數沒有一直增加。工具結束時會登出，重啟後多一筆新的，舊的那筆已經不在，所以前後筆數一樣。睡眠喚醒後也一樣。
    - 結果：

13. **收合回覆開著時的討論串**
    - 做：先確認「設定 > 顯示 > 收合回覆討論串」是開的（Mattermost 主機也要開著這個功能）。你追蹤一個討論串。關掉網頁，請同事在這個討論串回覆。等通知跳出來。再在網頁只打開那個頻道，不要點開討論串。看「通知」清單。再點開那個討論串，看「通知」清單。
    - 預期：同事回覆時跳出「回覆討論串」通知。只打開頻道、沒點開討論串時，那一則還在「通知」清單。點開討論串後，那一則在幾秒內不見。
    - 結果：

14. **同事刪掉討論串的第一則**
    - 做：你追蹤一個同事開的討論串。請同事在這個討論串回覆 2 則，等通知跳出來，先不要看。請同事刪掉這個討論串的第一則。
    - 預期：這個討論串裡的回覆通知都從「通知」清單不見，不是只有被刪掉的那一則。
    - 結果：

15. **被加進頻道**
    - 做：請同事新建一個頻道，把你加進去。
    - 預期：跳出「Mattermost：{同事} 在 {頻道} 提到你」，內文是系統訊息的文字，例如寫你被加進頻道。
    - 結果：

16. **靜音頻道又指定每則都通知**
    - 做：把「測試頻道」在網頁設成靜音，同時在插件的「這些頻道的每則訊息都通知」選它，按「儲存」。你追蹤一個在這個頻道的討論串。請同事做三件事：(a) 直接在頻道發言。(b) 在你追蹤的討論串回覆。(c) 在頻道發一則 @你，但不是討論串回覆。
    - 預期：三件都跳。(a) 「{同事} 在 {頻道}」，種類「頻道訊息」。(b) 「{同事} 在 {頻道} 回覆討論串」。(c) 「{同事} 在 {頻道}」，種類「頻道訊息」，不是「提到你」，因為靜音頻道照指定頻道算。
    - 結果：

17. **討論串清單的「全部標成已讀」**
    - 做：關掉網頁。請同事在你追蹤的討論串回覆，並私訊你，讓「通知」清單有這兩種通知。到網頁的「討論串」清單，按「全部標成已讀」。
    - 預期：那個團隊的討論串回覆通知，和私訊裡的討論串回覆通知，都從「通知」清單不見。
    - 結果：

18. **離開狀態下的 @here**
    - 做：在網頁超過 5 分鐘沒操作，讓狀態變成「離開」（頭像旁變黃色的時鐘）。請同事在測試頻道發 `@here 有人在嗎`。
    - 預期：照樣跳出「{同事} 在 {頻道} 提到你」。
    - 結果：

19. **工具的登入被主機登出**
    - 做：工具正常執行時，到網頁「設定 > 安全性 > 登入中的裝置」，把工具那一筆登出。請同事私訊你。
    - 預期：工具自動重新登入一次，不會要求重新輸入密碼，圖示和插件狀態沒有變成「需要重新登入」。這則私訊照樣跳。「登入中的裝置」多出一筆新的。
    - 結果：

20. **選做：整合程式和外掛的訊息**
    - 說明：需要你有權限建立 incoming webhook，或有外掛的權限，沒有就在結果欄寫「略過」。
    - 做：
      1. 用你的帳號建一個 incoming webhook，發一則訊息到你指定的頻道。
      2. 用整合程式（或 webhook）只發一張附件卡片，不帶文字，卡片有 `fallback` 文字。再發一張沒有 `fallback`、`pretext`、`text` 的卡片。
      3. 用外掛送一則帶 `force_notification` 的訊息到一個靜音頻道，這個頻道沒有在插件的指定頻道裡。
   - 預期：
     1. 照樣跳。
     2. 第一張的通知內文是卡片的 `fallback` 文字，第二張的內文是「傳了一則訊息」。
     3. 照樣跳。在結果欄記下主機給的 `force_notification` 值是 `true` 還是字串 `"true"`。
   - 結果：

## 這一階段沒有的

- 回覆訊息、標成已讀、按表情符號。插件只讀，不改 Mattermost 上的任何東西。
- 插件連續出錯 5 次就停下來，這是主程式的行為，用真的 Mattermost 做不出插件出錯，由第二階段驗收第 8 項涵蓋。
- Mail2000 插件、從 GitHub 安裝和更新插件、macOS 版，之後的階段才做。

## 驗收完要清掉的東西

這一版會在系統裡留下設定，名稱都是 `DeskNotifier`。先從常駐圖示的選單按「結束」，程式還開著的話，有些東西刪不掉，或會被程式寫回去。下面的指令都在 PowerShell 裡貼上，一次一段，順序照著做。

先到 Mattermost 網頁，確認「設定 > 安全性 > 登入中的裝置」沒有留下工具的登入。正常結束時工具會自己登出，有留下的就在網頁登出。

確認程式已經關了，這一行沒有印出任何東西才往下做：

```powershell
Get-Process DeskNotifier -ErrorAction SilentlyContinue
```

刪掉資料夾，裡面有設定、通知清單、log、`plugins.json` 和裝好的插件：

```powershell
Remove-Item -Path "$env:LOCALAPPDATA\DeskNotifier" -Recurse -Force -ErrorAction SilentlyContinue
```

刪掉 Windows 認證管理員裡的密碼和清單的金鑰，名稱都是 `DeskNotifier/` 開頭：

```powershell
cmdkey /list | Select-String 'target=(DeskNotifier/.*)$' | ForEach-Object { cmdkey "/delete:$($_.Matches[0].Groups[1].Value)" }
```

刪掉開機啟動：

```powershell
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'DeskNotifier' -ErrorAction SilentlyContinue
```

刪掉工作管理員「啟動應用程式」記下的開關：

```powershell
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name 'DeskNotifier' -ErrorAction SilentlyContinue
```

刪掉點通知時用來叫起程式的登記。要在下一段之前做，因為登記的位置寫在下一段要刪的地方：

```powershell
$clsid = (Get-ItemProperty -Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier' -ErrorAction SilentlyContinue).CustomActivator; if ($clsid) { Remove-Item -Path "HKCU:\Software\Classes\CLSID\$clsid" -Recurse -ErrorAction SilentlyContinue }
```

刪掉系統通知認得這支程式的名稱：

```powershell
Remove-Item -Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier' -Recurse -ErrorAction SilentlyContinue
```

刪掉 Windows「通知」設定裡這支程式的開關：

```powershell
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\DeskNotifier' -Recurse -ErrorAction SilentlyContinue
```

最後刪掉 `desk-notifier/artifacts/app-win` 和 `desk-notifier-plugins/artifacts`。驗收時建的測試頻道、incoming webhook，和第 11 項改過的密碼，也記得處理。
