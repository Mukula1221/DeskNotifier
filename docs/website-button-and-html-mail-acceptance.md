# 「打開網頁」按鈕和 HTML 信驗收項目

這一版有兩項修改：

- 左邊選單點 Mail2000 或 Mattermost 時，標題那一行、搜尋框左邊多一個「打開網頁」。按下去用瀏覽器打開那組連線設定裡的網址：Mail2000 是「信箱網址」，Mattermost 是「伺服器網址」。
- 有 HTML 版本的 Mail2000 信，閱讀畫面顯示粗體、清單、表格和連結。之前只有一整片純文字。信同時有純文字和 HTML 兩個版本時，改用 HTML 版本，因為 Gmail 和電子報的純文字版本是程式自動轉的，粗體變成 `*字*`，連結變成一長串網址。

自動測試涵蓋：哪些頁面有按鈕、按下去打開哪個網址、改了設定網址跟著變；兩個版本都有時挑 HTML、附加的 .html 檔不當成內文；HTML 每種標籤轉成什麼、排版用的表格攤平、隱藏的文字和追蹤用的圖片不顯示、Markdown 符號照原樣顯示、連結文字假冒別的網址時補上真正的網站、清單和引言超過 8 層放在第 8 層、內文太長時在段落之間截斷、標籤巢狀太深時改顯示純文字、Gmail 轉寄的電子報轉出來的樣子。下面要用真的信箱和 Mattermost 確認。每一項填「通過」或「不通過」。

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

已經收進清單的信不會重抓內文。換好插件之後，要測的信都要重新寄一次或轉寄一次。

## 事前準備

- Mail2000 和 Mattermost 插件已經裝好、啟用，連線正常。
- 一個 Gmail 信箱，第 3、5、6、7 項用它寄信到 Mail2000。

## 驗收項目

1. **Mail2000 的「打開網頁」**
   - 做：左邊選單點 Mail2000，按搜尋框左邊的「打開網頁」。
   - 預期：瀏覽器打開 Mail2000 插件設定裡的「信箱網址」。
   - 結果：

2. **Mattermost 的「打開網頁」，其他頁面沒有**
   - 做：左邊選單點 Mattermost，按「打開網頁」。再依序點「所有通知」「稍後提醒」「已加星號」「回收桶」。
   - 預期：瀏覽器打開 Mattermost 插件設定裡的「伺服器網址」。「所有通知」「稍後提醒」「已加星號」「回收桶」的標題那一行都沒有「打開網頁」，只有搜尋框。
   - 結果：

3. **Gmail 轉寄的電子報**
   - 做：在 Gmail 打開一封有圖片和按鈕的電子報（購物網站寄的那種），按「轉寄」寄到 Mail2000。等通知跳出來，點那一則。
   - 預期：
     - 最上面是轉寄時打的字，接著是「轉寄的郵件」和寄件者、日期、主旨。
     - 電子報裡的粗體字顯示成粗體，不是前後加 `*`。
     - 連結只顯示文字，例如「立即逛逛」，點了打開瀏覽器。畫面上沒有 `<https://...>` 這種一長串網址。
     - 圖片的位置顯示圖片的替代文字，或什麼都沒有，不會載入圖片。
     - 網頁排版用的表格攤平成一段一段，不會出現格線。
   - 結果：

4. **清單那一行和桌面通知**
   - 做：看第 3 項那封信在通知清單的那一行，和跳出來的桌面通知。
   - 預期：都是純文字，沒有 `**`、`[`、`]`、網址這類東西。回到信箱網頁看，那封信仍是未讀。
   - 結果：

5. **自己寫的 HTML 信**
   - 做：在 Gmail 寫一封信寄到 Mail2000：一行粗體字、一個項目符號清單（兩項）、一個連結（選取文字後按「插入連結」）。點那一則。
   - 預期：粗體、清單、連結都和 Gmail 上看到的一樣。連結只顯示文字，點了打開瀏覽器。
   - 結果：

6. **只有純文字的信照舊**
   - 做：在 Gmail 寫信時，按撰寫視窗右下角的「更多選項」（三個點），選「純文字模式」，寫兩三行字寄到 Mail2000。點那一則。
   - 預期：和 1.0 一樣，顯示寫的那幾行字。
   - 結果：

7. **連結文字假冒別的網址**
   - 做：在 Gmail 寫一封信寄到 Mail2000。按「插入連結」，「要顯示的文字」填 `https://www.google.com`，「網址」填 `https://example.com`。點那一則。
   - 預期：顯示「https://www.google.com（example.com）」，括號裡是點下去真正會打開的網站。滑鼠移到連結上，提示文字也是 `https://example.com/`。
   - 結果：
