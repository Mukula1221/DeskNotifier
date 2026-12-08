# 安裝檔和自動更新驗收項目

這一版（主程式 0.5.0）讓同事用安裝檔安裝 Desk Notifier，之後主程式自己更新。也有解壓縮就能用的 portable 版。主程式靠「主程式索引」知道有沒有新版。主程式索引是維護者發布的一份清單，寫著最新版的版本號、更新套件的下載位置和 SHA-256，有維護者的簽章，主程式驗過才用。

畫面上看得到的改變：

- 「設定」畫面最下面多了「版本」區塊：目前的版本、「檢查更新」、下載進度和「自動下載新版」。
- 新版下載好之後，主視窗上方出現「新版 0.5.1 已經下載好，重新啟動後更新」和「重新啟動並更新」，右下角常駐圖示的選單多一項「重新啟動並更新到 0.5.1」。
- 「插件」畫面的「需要更新主程式才能安裝」旁邊多了「更新主程式」。
- 開始功能表有「Desk Notifier」，「設定 > 應用程式 > 安裝的應用程式」可以解除安裝。

**驗收全部在另一台電腦做**，下面叫它「驗收的電腦」。驗收的電腦要是 Windows 11，沒裝過 Desk Notifier，也沒裝 .NET，用一般使用者權限登入。不要在平常用的電腦裝安裝版：安裝版一定裝在 `%LOCALAPPDATA%\DeskNotifierApp`，會和平常那一份搶同一個資料夾，也會讀寫同一份設定和通知。寫「維護者的電腦」的步驟（發布、打包）在平常用的電腦做。

照下面的步驟操作一遍，每一項填「通過」或「不通過」。這份清單的步驟都還沒有實際跑過，標【未驗證】的是特別沒把握的做法，做不出來時記下來回報。

更新日期：2026-12-08。

## 上線前

在維護者的電腦做，只做一次。做完之後，同事才下載得到正式版。

1. **金鑰。** 還沒有的話，照[插件更新驗收項目](stage5-plugin-updates-acceptance.md#上線前)「上線前」第 1、2 步產生金鑰，把公鑰貼進 `src/DeskNotifier.Core/Updates/SigningKeys.cs`。主程式和插件用同一把。
2. **不能出現在程式裡的字。** 照 [CONTRIBUTING.md](../CONTRIBUTING.md)「只做一次的準備」第 2 步建 `D:\keys\forbidden-words.txt`。
3. **分支。** `deskkit` 和 `desk-notifier` 本機都還沒有 `main` 分支。各自把要發布的內容合併好，改名成 `main`，推上 `Mukula1221` 底下。兩個 repo 都要是公開的。主程式抓主程式索引的網址寫死成 `https://github.com/Mukula1221/desk-notifier/releases`，在 `src/DeskNotifier.Core/Updates/HostReleases.cs`。
4. **先到同事的電腦試。** 主設計第 14 節第 1 步：把沒有程式碼簽章的程式拿到一位同事的電腦打開，確認公司的防護軟體不會擋。可以用下面「準備測試環境」做出來的測試版安裝檔。被擋下來的話先不要發布。
5. **第一次發布。** 把 `CHANGELOG.md` 0.5.0 的日期改成發布那天，照 [CONTRIBUTING.md](../CONTRIBUTING.md)「每一版」發布，發布指令最後加 `--first`。`check-published` 印出「v0.5.0 發布好了：…」才算完成。

## 準備測試環境

正式的 Releases 不能隨便發布、故意弄壞，所以另外開一個測試用的 repo。除了第 1、2、20、21、29、30 項，其他項目都用測試環境。

### 維護者的電腦

1. 在 GitHub 開一個公開的 repo，叫 `desk-notifier-test`。不要勾「Add a README」，要是空的。
2. 在 `desk-notifier` 的根目錄做一份測試用的複本，放在和 `deskkit` 同一層，推到測試 repo。`--no-tags` 讓複本不帶正式版的標籤，不然發布指令會說標籤已經存在：

   ```powershell
   git clone --no-tags https://github.com/Mukula1221/desk-notifier.git ..\desk-notifier-test
   ```

   ```powershell
   git -C ..\desk-notifier-test remote set-url origin https://github.com/Mukula1221/desk-notifier-test.git
   ```

   ```powershell
   git -C ..\desk-notifier-test push -u origin main
   ```

   下面說的「測試複本」都是 `desk-notifier-test` 這個資料夾，指令都在它的根目錄執行。測試複本的改動不要推回 `desk-notifier`。

3. **對測試 repo 發布。** 在測試複本執行。第一次加 `--first`，之後拿掉：

   ```powershell
   dotnet run --project src/DeskNotifier.Release -- host-release --key D:\keys\desk-notifier-signing.pem --forbidden D:\keys\forbidden-words.txt --output artifacts\releases --host-releases https://github.com/Mukula1221/desk-notifier-test/releases --first
   ```

   照印出來的指令做，`gh` 的指令會自動用 `Mukula1221/desk-notifier-test`。測試環境不用等 Actions 跑完，`gh run watch` 那一行可以跳過，第 29 項除外。每次發布都會跑全部的測試，要幾分鐘。

4. **做出新版。** 下面寫「測試 repo 發布 0.5.1」時，在測試複本做這幾步：
   1. 把 `Directory.Build.props` 的 `<Version>` 改成 `0.5.1`。
   2. 在 `CHANGELOG.md` 最上面加一段：

      ```markdown
      ## 0.5.1 - 2026-12-20

      - 驗收用的新版 0.5.1。
      ```

   3. commit 並推上去：

      ```powershell
      git commit -am "驗收用 0.5.1"
      ```

      ```powershell
      git push origin main
      ```

   4. 跑第 3 步的發布指令，拿掉 `--first`，照印出來的指令做。

   版本號照下面項目的順序一直往上加。某一項重做時多發布了幾版，後面的版本號跟著往後推。

5. **換掉 Release 上的檔案。** 有幾項要把 Release 上的檔案改壞，做完再換回來。改壞的檔案放在 `tampered` 資料夾，不要蓋掉 `artifacts\releases` 裡原本的檔案。換回來時，用同一個指令上傳 `artifacts\releases\v0.5.x` 裡原本的檔案：

   ```powershell
   gh release upload v0.5.7 tampered\host-index.json --repo Mukula1221/desk-notifier-test --clobber
   ```

### 驗收的電腦

- **安裝檔**：用瀏覽器從 `https://github.com/Mukula1221/desk-notifier-test/releases` 下載。
- **用測試環境打開**：`Setup.exe` 裝好後自己打開的那一次，抓的是正式的 Releases。所以裝好後先從常駐圖示按「結束」，再用下面的指令打開：

  ```powershell
  Start-Process "$env:LOCALAPPDATA\DeskNotifierApp\current\DeskNotifier.exe" -ArgumentList '--host-releases', 'https://github.com/Mukula1221/desk-notifier-test/releases'
  ```

  「開機時自動啟動」有勾的話，開機啟動也會帶這個參數。按「重新啟動並更新」換好的新版也會帶。從開始功能表打開的不帶，會去抓正式的 Releases，測試時不要從開始功能表打開。portable 版把路徑換成 portable 資料夾裡的 `current\DeskNotifier.exe`。下面寫「用測試環境打開」都是指這個指令。

- **log**：在 `%LOCALAPPDATA%\DeskNotifier\logs`，每天一個檔。不通過時把相關的幾行貼回來，貼之前先把帳號、網址遮掉。
- **看登記**：下面這段印出開機啟動和點通知時叫起程式的登記，好幾項會用到：

  ```powershell
  $clsid = (Get-ItemProperty 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier' -ErrorAction SilentlyContinue).CustomActivator
  "通知的名稱：$(Test-Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier')"
  "點通知叫起的程式：$clsid $(if ($clsid) { (Get-ItemProperty "HKCU:\Software\Classes\CLSID\$clsid\LocalServer32" -ErrorAction SilentlyContinue).'(default)' })"
  "開機啟動：$((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).DeskNotifier)"
  "工作管理員的開關：$(if ((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -ErrorAction SilentlyContinue).DeskNotifier) { '有' } else { '沒有' })"
  ```

  「點通知叫起的程式」那一行的 `{…}` 是登記的編號。解除安裝或移除之前先記下來，之後用 `Test-Path "HKCU:\Software\Classes\CLSID\{…}"` 確認刪掉了，印出 `False` 就是沒有了。

### 順序

1. 正式環境：第 1、2、20、21 項。
2. 測試環境，安裝版：第 3 項開始照編號做到第 19 項，中間穿插第 22-2 項。接著第 23 到 26、31 項。第 37 項和第 6、33 項一起做。
3. 第 22、22-1 項。
4. portable 版：第 32 到 35 項，最後做第 36 項。
5. 維護者的電腦：第 22-3、27 到 30 項，可以和上面同時做。

## 驗收項目

1. **用安裝檔安裝（正式環境）**
   - 做：在驗收的電腦，用瀏覽器打開 `https://github.com/Mukula1221/desk-notifier/releases/latest`，下載 `DeskNotifierApp-win-Setup.exe`，點兩下。Windows 擋下來時，照 README「Windows 擋下來的時候」的步驟。
   - 預期：照 README 的步驟過得去。沒有跳出要系統管理員權限的視窗。裝好後 Desk Notifier 自己打開。開始功能表有「Desk Notifier」，桌面沒有捷徑。「設定 > 應用程式 > 安裝的應用程式」有「Desk Notifier」。
   - 結果：

2. **裝在哪裡**
   - 做：第 1 項裝好後，在檔案總管打開 `%LOCALAPPDATA%`。再打開 Desk Notifier 的「設定」畫面，捲到最下面。
   - 預期：程式在 `DeskNotifierApp\current\DeskNotifier.exe`，`DeskNotifier` 資料夾裡有 `settings.json`。「版本」區塊寫「目前版本 0.5.0」。
   - 結果：

3. **從解壓縮版換成安裝版**
   - 做：
     1. 照第 20 項解除安裝正式版。
     2. 維護者的電腦在 `desk-notifier` 的根目錄打包解壓縮版，把 `artifacts\app-win` 整個資料夾複製到驗收的電腦，例如放在「文件」底下的 `dn-unzipped`：

        ```powershell
        dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
        ```

     3. 在驗收的電腦點 `dn-unzipped\DeskNotifier.exe`。「設定」畫面勾「開機時自動啟動」。在「插件」畫面裝一個插件、填好帳號密碼，等收到幾則通知。
     4. 從常駐圖示按「結束」，跑測試 repo 0.5.0 的 `DeskNotifierApp-win-Setup.exe`。
   - 預期：裝好後自己打開，設定、帳號、通知、插件都在，不用重新輸入密碼。跑「看登記」那段，「開機啟動」指到 `%LOCALAPPDATA%\DeskNotifierApp\current\DeskNotifier.exe`。
   - 結果：

4. **忘了先結束解壓縮版**
   - 做：從常駐圖示「結束」安裝版。點 `dn-unzipped\DeskNotifier.exe`，不要結束它。再從開始功能表打開 Desk Notifier。
   - 預期：出現「另一份 Desk Notifier 還開著。請在右下角的圖示按右鍵選「結束」，再打開一次 Desk Notifier。」照著做之後，打開的是安裝版：「版本」區塊寫「目前版本 0.5.0」，不是「這一份不是安裝版」。
   - 結果：

5. **點舊通知叫起安裝版**
   - 做：從工作管理員結束 DeskNotifier.exe。在 Windows 的通知中心點一則 Desk Notifier 的舊通知。在 PowerShell 執行 `Get-Process DeskNotifier | Select-Object Path`。
   - 預期：叫起來的是安裝版，路徑是 `%LOCALAPPDATA%\DeskNotifierApp\current\DeskNotifier.exe`。
   - 結果：

   從這裡開始，每次打開都「用測試環境打開」。`dn-unzipped` 留到第 23 項。

6. **看到新版、背景下載**
   - 做：從常駐圖示「結束」，用測試環境打開。測試 repo 發布 0.5.1。打開「設定」畫面最下面的「版本」區塊，按「檢查更新」。
   - 預期：幾秒內出現「下載 0.5.1… x / y MB」和進度條，接著是「新版 0.5.1 已經下載好，重新啟動後更新」。主視窗上方出現同一句和「重新啟動並更新」。常駐圖示的右鍵選單多一項「重新啟動並更新到 0.5.1」。過程沒有跳出任何視窗。log 裡沒有 SmartScreen 或系統擋下來的紀錄。
   - 結果：

7. **按「重新啟動並更新」**
   - 做：按「重新啟動並更新」。
   - 預期：幾秒後新版打開視窗，「版本」區塊寫「目前版本 0.5.1」。設定、通知、插件、密碼都在，打開一則有內文的通知看得到內文。`%LOCALAPPDATA%\DeskNotifier\backups\before-0.5.1` 裡有 `settings.json`、`plugins.json`、`notifications.dat`、`checkpoints` 和 `contents`。
   - 結果：

8. **開機時換上新版**
   - 做：確認「設定」畫面的「開機時自動啟動」有勾。測試 repo 發布 0.5.2，按「檢查更新」，等到「新版 0.5.2 已經下載好，重新啟動後更新」。這次不按「重新啟動並更新」，登出 Windows 再登入。
   - 預期：登入後沒有任何視窗，常駐圖示出現。打開「版本」區塊寫「目前版本 0.5.2」。`backups` 裡只有 `before-0.5.2`。
   - 結果：

9. **從常駐圖示換版本**
   - 做：測試 repo 發布 0.5.3，按「檢查更新」，等到下載好。在常駐圖示按右鍵，選「重新啟動並更新到 0.5.3」。
   - 預期：結果和第 7 項一樣，版本是 0.5.3，`backups` 裡只有 `before-0.5.3`。
   - 結果：

10. **關掉自動下載**
    - 做：取消勾選「版本」區塊的「自動下載新版」。測試 repo 發布 0.5.4，按「檢查更新」。看完預期的畫面後，按「下載並更新」，等下載好再按「重新啟動並更新」。最後把「自動下載新版」勾回來。
    - 預期：「版本」區塊只有「有新版 0.5.4」和「下載並更新」，主視窗上方是「有新版 0.5.4」和「下載並更新」。按之前，`%LOCALAPPDATA%\DeskNotifier\host-downloads` 和 `%LOCALAPPDATA%\DeskNotifierApp\packages` 裡沒有 0.5.4 的檔案。按了才開始下載。
    - 結果：

11. **下載到一半斷網**
    - 做：
      1. 從常駐圖示「結束」。
      2. 測試 repo 連續發布 0.5.5 和 0.5.6。驗收的電腦還在 0.5.4，0.5.6 的差異套件是從 0.5.5 算的用不上，所以主程式會下載完整的套件，約 50 MB。
      3. 用測試環境打開，按「檢查更新」。下載到一半拔掉網路線或關掉 Wi-Fi。網路太快來不及拔的話，換成比較慢的網路，例如手機分享的熱點。
      4. 等「版本」區塊出現預期的那句，再接回網路。
    - 預期：顯示「更新沒有完成：連不到 GitHub，請確認網路。之後會自動再試」。拔掉後可能馬上停，也可能等 30 秒沒有進度才停。接回網路後不用按任何按鈕就接著下載，log 看得到從中間接著抓。續傳沒有成功、從頭下載的話，記下來回報，不算這項不通過。
    - 結果：

12. **下載到一半結束程式**
    - 做：第 11 項接回網路、接著下載的時候，從工作管理員結束 DeskNotifier.exe。用測試環境打開，什麼都不按。來不及的話，再連續發布兩版做一次。
    - 預期：2 分鐘內自動接著下載完，過程沒有任何視窗。下載完按「重新啟動並更新」換上新版。
    - 結果：

22-2. **主程式的下載不會被插件的清理刪掉**
    - 做：和第 12 項一起做。結束程式之後、重新打開之前，看 `%LOCALAPPDATA%\DeskNotifier\host-downloads`。打開之後再看一次，也看 `%LOCALAPPDATA%\DeskNotifier\downloads`。
    - 預期：結束後 `host-downloads` 有一個 `.part` 結尾的檔案。重新打開後還在，2 分鐘後接著下載。`downloads` 裡沒有任何檔名有 `DeskNotifierApp` 的檔案。
    - 結果：

13. **更新套件被改過**
    - 做：
      1. 測試 repo 發布 0.5.7。照印出來的指令建好草稿之後、改成正式之前，把這一版的兩個套件各改掉一個 byte，蓋回 Release：

         ```powershell
         New-Item -ItemType Directory -Force tampered | Out-Null; foreach ($name in 'DeskNotifierApp-0.5.7-full.nupkg', 'DeskNotifierApp-0.5.7-delta.nupkg') { $b = [IO.File]::ReadAllBytes("$PWD\artifacts\releases\v0.5.7\$name"); $b[1000] = $b[1000] -bxor 1; [IO.File]::WriteAllBytes("$PWD\tampered\$name", $b) }
         ```

         ```powershell
         gh release upload v0.5.7 tampered\DeskNotifierApp-0.5.7-full.nupkg tampered\DeskNotifierApp-0.5.7-delta.nupkg --repo Mukula1221/desk-notifier-test --clobber
         ```

      2. 改成正式之後，在驗收的電腦按「檢查更新」。
      3. 觸發 3 次自動再試：重開程式 3 次、每次等 2 分鐘，或拔掉再接回網路 3 次。
      4. 把原本的兩個套件傳回 Release，按「再試一次」。
    - 預期：
      1. 第 2 步之後顯示「更新沒有完成：下載的更新檔不完整或被改過，沒有使用。之後會自動再試」。目前的版本照常用。
      2. 第 3 步的第 3 次失敗後，顯示「上次更新沒有完成：下載的更新檔不完整或被改過，沒有使用」和「再試一次」。之後網路恢復或重開程式，都不會自己再下載。
      3. 第 4 步下載成功，按「重新啟動並更新」換到 0.5.7。
    - 結果：

14. **主程式索引被改過**
    - 做：把 0.5.7 的 `host-index.json` 改掉一個 byte，蓋回測試 repo 的 Release。在驗收的電腦按「檢查更新」。做完把原本的檔案傳回去。

      ```powershell
      New-Item -ItemType Directory -Force tampered | Out-Null; $b = [IO.File]::ReadAllBytes("$PWD\artifacts\releases\v0.5.7\host-index.json"); $b[100] = $b[100] -bxor 1; [IO.File]::WriteAllBytes("$PWD\tampered\host-index.json", $b)
      ```

      ```powershell
      gh release upload v0.5.7 tampered\host-index.json --repo Mukula1221/desk-notifier-test --clobber
      ```

    - 預期：顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。目前的版本照常用。
    - 結果：

15. **不會退回舊的主程式索引**
    - 做：確認驗收的電腦按過「檢查更新」、看過 0.5.7。開一個新的 Release，把 0.5.3 的主程式索引傳上去，標成最新版。按「檢查更新」。做完刪掉這個 Release，把 0.5.7 標回最新版。

      ```powershell
      gh release create replay-old --repo Mukula1221/desk-notifier-test --title replay-old --notes 驗收用 --latest artifacts\releases\v0.5.3\host-index.json artifacts\releases\v0.5.3\host-index.json.sig
      ```

      ```powershell
      gh release delete replay-old --repo Mukula1221/desk-notifier-test --cleanup-tag --yes
      ```

      ```powershell
      gh release edit v0.5.7 --repo Mukula1221/desk-notifier-test --latest
      ```

    - 預期：「版本」區塊沒有出現舊的版本。log 有一行「抓到的主程式索引 serial 是 4，比看過的 8 小，繼續用存下來的那一份」，數字照實際發布的次數。
    - 結果：

16. **插件索引不會被當成主程式索引**
    - 做：從插件的測試 repo `desk-notifier-plugins-test`（插件更新驗收用的）下載最新的插件索引，改名成主程式索引，開一個新的 Release 傳上去，標成最新版。按「檢查更新」。做完照第 15 項刪掉這個 Release，把 0.5.7 標回最新版。插件的測試 repo 已經刪掉的話，照插件更新驗收「準備測試環境」重新發布一次。

      ```powershell
      gh release download --repo Mukula1221/desk-notifier-plugins-test --pattern 'plugin-index.json*' --dir plugin-index
      ```

      ```powershell
      Copy-Item plugin-index\plugin-index.json plugin-index\host-index.json; Copy-Item plugin-index\plugin-index.json.sig plugin-index\host-index.json.sig
      ```

      ```powershell
      gh release create plugin-index-test --repo Mukula1221/desk-notifier-test --title plugin-index-test --notes 驗收用 --latest plugin-index\host-index.json plugin-index\host-index.json.sig
      ```

    - 預期：顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。插件索引的 `tag` 是 `release-` 開頭，主程式在抓簽章之前就認出不是主程式索引。簽章對、只有 `source` 不一樣的情況，由自動測試 `HostIndexTests` 檢查。
    - 結果：

17. **看不懂的新格式**
    - 做：在測試複本用 PowerShell 7（`pwsh`）執行下面這段，把 0.5.7 的主程式索引改成 `format` 2 再簽一次，蓋回測試 repo 的 Release。指令會問金鑰的密碼。在驗收的電腦按「檢查更新」，再按畫面上的按鈕。做完把原本的兩個檔案傳回去。

      ```powershell
      $json = [IO.File]::ReadAllText("$PWD\artifacts\releases\v0.5.7\host-index.json") -replace '"format": 1,', '"format": 2,'
      $bytes = [Text.UTF8Encoding]::new($false).GetBytes($json)
      $key = [Security.Cryptography.ECDsa]::Create()
      $key.ImportFromEncryptedPem([IO.File]::ReadAllText('D:\keys\desk-notifier-signing.pem'), (Read-Host '金鑰的密碼' -MaskInput))
      $signature = [Convert]::ToBase64String($key.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation))
      New-Item -ItemType Directory -Force format2 | Out-Null
      [IO.File]::WriteAllBytes("$PWD\format2\host-index.json", $bytes)
      [IO.File]::WriteAllText("$PWD\format2\host-index.json.sig", $signature)
      gh release upload v0.5.7 format2\host-index.json format2\host-index.json.sig --repo Mukula1221/desk-notifier-test --clobber
      ```

      ```powershell
      gh release upload v0.5.7 artifacts\releases\v0.5.7\host-index.json artifacts\releases\v0.5.7\host-index.json.sig --repo Mukula1221/desk-notifier-test --clobber
      ```

    - 預期：「版本」區塊顯示「這一版沒辦法自動更新，請到 GitHub 下載新版」和「打開下載頁」。按了用瀏覽器打開測試 repo 的 Releases 頁面。
    - 結果：

18. **新版一直換不上去**【未驗證：沒有試過鎖住檔案能不能讓 Velopack 換不上去。換得上去的話，改成換版本時從工作管理員結束 `Update.exe`】
    - 做：
      1. 測試 repo 發布 0.5.8，按「檢查更新」，等到「新版 0.5.8 已經下載好」。從常駐圖示「結束」。
      2. 開一個 PowerShell 視窗，執行下面這行鎖住 `current` 裡的一個檔案，Velopack 就沒辦法換掉 `current`。視窗不要關：

         ```powershell
         $lock = [IO.File]::Open("$env:LOCALAPPDATA\DeskNotifierApp\current\DeskNotifier.dll", 'Open', 'Read', 'Read')
         ```

      3. 用測試環境打開。看到 0.5.7 的視窗或常駐圖示之後，從常駐圖示「結束」再打開，直到「版本」區塊出現預期的那句，再多打開 1 次。記下總共打開幾次。
      4. 在 PowerShell 視窗執行 `$lock.Close()`，按「再試一次」。
    - 預期：每一次都打得開程式，版本還是 0.5.7。換不上去 3 次之後，「版本」區塊顯示「上次更新沒有完成：新版換不上去，詳細內容在 log」和「再試一次」。之後再打開不會再試著換。第 4 步換到 0.5.8。
    - 結果：

19. **硬碟滿了、備份不了**【未驗證：沒有實際塞滿過硬碟】
    - 做：
      1. 測試 repo 發布 0.5.9，按「檢查更新」，等到「新版 0.5.9 已經下載好」。
      2. 在 `contents` 放一個 300 MB 的檔案讓備份變大，再把 C 槽塞到只剩 100 MB：

         ```powershell
         $big = [IO.File]::Create("$env:LOCALAPPDATA\DeskNotifier\contents\acceptance-fill.bin"); $big.SetLength(300MB); $big.Close()
         ```

         ```powershell
         $fill = [IO.File]::Create("$env:USERPROFILE\acceptance-disk-fill.bin"); $fill.SetLength((Get-PSDrive C).Free - 100MB); $fill.Close()
         ```

      3. 按「重新啟動並更新」。
      4. 看完結果馬上刪掉兩個檔案：

         ```powershell
         Remove-Item "$env:USERPROFILE\acceptance-disk-fill.bin", "$env:LOCALAPPDATA\DeskNotifier\contents\acceptance-fill.bin"
         ```

    - 預期：舊版重新打開，還是 0.5.8。「版本」區塊顯示「更新沒有完成：資料備份不了：」和原因，沒有換版本。`backups` 裡沒有 `.partial`。
    - 結果：

20. **解除安裝（正式環境）**
    - 做：先在「插件」畫面裝一個插件、填好帳號密碼。跑「看登記」那段，記下登記的編號。到「設定 > 應用程式 > 安裝的應用程式」解除安裝「Desk Notifier」，程式開著也沒關係。再跑一次「看登記」，用 `Test-Path` 看那個編號。登出 Windows 再登入。
    - 預期：`%LOCALAPPDATA%\DeskNotifierApp` 不見了，`%LOCALAPPDATA%\DeskNotifier` 整個還在。「控制台 > 認證管理員 > Windows 認證」還有 `DeskNotifier/` 開頭的項目。「看登記」四行都是空的、`False` 或「沒有」，`Test-Path` 印出 `False`。登入後沒有任何錯誤視窗。
    - 結果：

21. **重新安裝**
    - 做：第 20 項之後，再跑一次第 1 項下載的 `DeskNotifierApp-win-Setup.exe`。
    - 預期：設定、通知、插件都回來，插件不用重新輸入密碼就收得到通知。
    - 結果：

22. **裝在放資料的資料夾底下**
    - 做：
      1. 照第 20 項解除安裝。
      2. 記下資料資料夾現在有哪些檔案：

         ```powershell
         $before = Get-ChildItem "$env:LOCALAPPDATA\DeskNotifier" -Recurse -File | Select-Object -ExpandProperty FullName
         ```

      3. 在下載安裝檔的資料夾，用同一個 PowerShell 視窗執行：

         ```powershell
         .\DeskNotifierApp-win-Setup.exe --installto "$env:LOCALAPPDATA\DeskNotifier\x"
         ```

      4. 看完畫面後比對檔案。沒有輸出就是一樣：

         ```powershell
         Compare-Object $before (Get-ChildItem "$env:LOCALAPPDATA\DeskNotifier" -Recurse -File | Where-Object FullName -notlike "$env:LOCALAPPDATA\DeskNotifier\x\*" | Select-Object -ExpandProperty FullName)
         ```

      5. 到「安裝的應用程式」解除安裝這一份。
    - 預期：程式不啟動，顯示「Desk Notifier 裝的位置包含放資料的資料夾，解除安裝時會把資料一起刪掉。請解除安裝，再用預設的位置重新安裝。」比對沒有輸出。今天的 log 多了幾行不算。解除安裝後 `x` 不見了，資料資料夾的其他檔案都在。這一項只驗空的資料夾。指到已經有東西的資料夾不驗，那種情況程式擋不住。
    - 結果：

22-1. **README 沒有教 `--installto`**
    - 做：讀 README 的「安裝」一節。
    - 預期：只寫點兩下 `DeskNotifierApp-win-Setup.exe` 安裝，沒有 `--installto` 的用法，有「不要用 `--installto` 指定已經存在的資料夾，那個資料夾裡原本的東西會被刪掉。」實驗 E12 確認 Velopack 沒有限制 `--installto` 的參數，發布指令不用加。
    - 結果：

22-3. **最多資料時備份要多久**
    - 做：在維護者的電腦、`desk-notifier` 的根目錄跑下面的量測。量測自己做出 4000 個 90 KB 的內文檔和 25 MB 的通知檔，等於 4000 則、每則都有 20,000 字內文，再照換版本的做法備份一次。驗收的電腦沒裝 .NET SDK，跑不了。

      ```powershell
      dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*Measure_TheWorstCase*" --explicit only --output Detailed
      ```

    - 預期：印出「備份 4000 個 90 KB 的檔案加 25 MB 花了 n 秒」，把秒數寫在這裡。超過 15 秒就回報。開發時在這台電腦量過兩次，4.9 秒和 6.1 秒。
    - 結果：

23. **不是安裝版的那一份不更新**
    - 做：
      1. 從常駐圖示「結束」安裝版。點 `dn-unzipped\DeskNotifier.exe`，打開「版本」區塊，等 3 分鐘看 log。結束。
      2. 用 `--data-folder` 打開安裝版，打開「版本」區塊，等 3 分鐘看 `dn-accept\logs`：

         ```powershell
         Start-Process "$env:LOCALAPPDATA\DeskNotifierApp\current\DeskNotifier.exe" -ArgumentList '--data-folder', "$env:USERPROFILE\dn-accept", '--host-releases', 'https://github.com/Mukula1221/desk-notifier-test/releases'
         ```

      3. 結束之後刪掉 `dn-unzipped` 和 `dn-accept`。
    - 預期：兩次都顯示「這一份不是安裝版，不會自動更新」，沒有「檢查更新」和「自動下載新版」。log 裡沒有抓 `host-index.json` 的紀錄。
    - 結果：

24. **插件要新版主程式時可以直接去更新**
    - 做：
      1. 維護者在插件的測試複本（插件更新驗收「準備測試環境」第 2 點的 `desk-notifier-plugins-test`）做一個需要下一版主程式的插件。驗收的電腦現在是 0.5.9 的話，把 Mattermost 的 `MinimumHostVersion` 改成 `new Version(0, 5, 10)`，插件的版本號也加一。插件的發布指令會擋下需要新版主程式的插件，所以發布前暫時把 `desk-notifier` 的 `Directory.Build.props` 的 `<Version>` 改成 `0.5.10`，發布完改回來。發布照插件更新驗收「準備測試環境」第 3 點。
      2. 驗收的電腦從常駐圖示「結束」，帶兩個參數打開，打開「插件」畫面：

         ```powershell
         Start-Process "$env:LOCALAPPDATA\DeskNotifierApp\current\DeskNotifier.exe" -ArgumentList '--host-releases', 'https://github.com/Mukula1221/desk-notifier-test/releases', '--plugin-releases', 'https://github.com/Mukula1221/desk-notifier-plugins-test/releases'
         ```

      3. 測試 repo 發布 0.5.10。按 Mattermost 旁邊的「更新主程式」，接著按「檢查更新」，下載好按「重新啟動並更新」。
      4. 新版打開後，馬上打開「插件」畫面。
    - 預期：第 2 步看到「需要更新主程式才能安裝」，旁邊有「更新主程式」。按了換到「設定」畫面，看得到「版本」區塊。第 4 步不用等 2 分鐘，那個 Mattermost 就可以安裝或更新。
    - 結果：

25. **沒有網路時啟動**
    - 做：關掉 Wi-Fi 或拔掉網路線。從常駐圖示「結束」，用測試環境打開，等 3 分鐘。
    - 預期：打開的速度和有網路時一樣，沒有任何錯誤視窗。啟動後 2 分鐘內 log 沒有連 GitHub 的紀錄。
    - 結果：

26. **只用鍵盤**
    - 做：做第 9、10、13 項時，只用鍵盤（Tab、Shift+Tab、空白鍵、Enter）按「檢查更新」「下載並更新」「再試一次」「重新啟動並更新」、勾「自動下載新版」，以及主視窗上方橫條的按鈕。
    - 預期：每一個都按得到，按到哪一個看得出來。
    - 結果：

27. **對比**
    - 做：在維護者的電腦、`desk-notifier` 的根目錄跑自動測試。測試把「版本」區塊和主視窗上方的橫條，用 3 種風格、2 種明暗、4 種主題色各畫一次，量每一行字和進度條對底下顏色的對比。再到驗收的電腦切幾種外觀看一下。

      ```powershell
      dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj --filter-method "*Version_TextAndProgress_AreReadableInEveryLook*"
      ```

    - 預期：測試通過，對比都在 4.5 以上，不能按的按鈕除外。看起來沒有看不清楚的字。
    - 結果：

28. **發布指令會擋的情況**
    - 做：在測試複本做，每次做完把改動收掉：
      1. 建一個沒加進 git 的檔案 `untracked.txt`，跑發布指令。
      2. 不改版本號，直接跑發布指令。
      3. 只改 `<Version>`、不改 `CHANGELOG.md`，執行 `dotnet run --project src/DeskNotifier.Release -- check`。
      4. 在 repo 外面另外建一個 `forbidden` 檔，裡面寫一行 `DeskNotifier.Core`，`--forbidden` 改用這個檔，在可以發布的狀態跑發布指令。
      5. 用 `keygen` 另外產生一把金鑰 `D:\keys\other.pem`，`--key` 改用這把，在可以發布的狀態跑發布指令。
      6. 正常發布一版後，看完整套件：

         ```powershell
         Add-Type -AssemblyName System.IO.Compression.FileSystem; $zip = [IO.Compression.ZipFile]::OpenRead("$PWD\artifacts\releases\v0.5.1\DeskNotifierApp-0.5.1-full.nupkg"); $zip.Entries | Where-Object Name -like '*.pdb'; $zip.Dispose(); (Get-Item artifacts\releases\v0.5.1\DeskNotifierApp-0.5.1-full.nupkg).Length / 1MB
         ```

    - 預期：第 1 到 5 步都停下來，說明原因，`artifacts\releases` 裡沒有多出這一版的資料夾。第 4 步說是「--forbidden 第 1 行」的字。第 5 步在簽章之前停下來。第 6 步沒有列出任何 `.pdb`，最後的數字小於 60。
    - 結果：

29. **GitHub Actions**
    - 做：
      1. 上線前第 5 步推標籤之後，打開 `desk-notifier` 的 Actions 頁面，等 Release check 跑完。點進其中一台，打開「Set up job」看「GITHUB_TOKEN Permissions」。
      2. 測試 repo 發布某一版時，草稿建好、還沒改成正式之前，在驗收的電腦按「檢查更新」。
      3. 在測試複本打一個和版本號不一樣的標籤推上去。`deskkit …` 那一行從上一版的標籤抄：

         ```powershell
         git tag -l --format='%(contents)' v0.5.1
         ```

         ```powershell
         git tag -a v9.9.9 -m "deskkit <上一行印出的 commit>"
         ```

         ```powershell
         git push origin v9.9.9
         ```

         看完 Actions 的結果，刪掉這個標籤：

         ```powershell
         git push origin :refs/tags/v9.9.9
         ```

         ```powershell
         git tag -d v9.9.9
         ```

    - 預期：
      1. Windows 和 macOS 兩台都跑完、都通過。權限只有 `Contents: read` 和 `Metadata: read`。
      2. 草稿還沒改成正式時，驗收的電腦看不到新版。
      3. v9.9.9 在「檢查，標籤要跟版本號和 CHANGELOG.md 一樣」那一步失敗，兩台都是。
      4. 上線前第 5 步的 `check-published --host` 印出「v0.5.0 發布好了：…」。
    - 結果：

30. **公開的檔案裡沒有不能公開的東西**
    - 做：在維護者的電腦、`desk-notifier` 的根目錄執行下面幾段。第一段列出要找的字：這台電腦的帳號名稱、電腦名稱、私鑰的開頭，和 `forbidden-words.txt` 裡的字。第二段把 0.5.0 要上傳的檔案和裡面的壓縮檔解開。第三段在解開的檔案和 repo 裡找。

      ```powershell
      $words = @($env:USERNAME, $env:COMPUTERNAME, 'BEGIN ENCRYPTED PRIVATE KEY') + (Get-Content D:\keys\forbidden-words.txt | Where-Object { $_ -and -not $_.StartsWith('#') })
      ```

      ```powershell
      Add-Type -AssemblyName System.IO.Compression.FileSystem; $out = "$env:TEMP\dn-scan"; Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $out | Out-Null; Copy-Item artifacts\releases\v0.5.0\* $out; Get-ChildItem $out -File | Where-Object Extension -in '.nupkg', '.zip' | ForEach-Object { [IO.Compression.ZipFile]::ExtractToDirectory($_.FullName, "$out\$($_.BaseName)") }
      ```

      ```powershell
      foreach ($w in $words) { foreach ($e in 'utf8', 'unicode') { Get-ChildItem $out -Recurse -File | Select-String -Pattern $w -SimpleMatch -Encoding $e -List | Select-Object -ExpandProperty Path }; git grep -i -l -F -e $w }
      ```

      `Setup.exe` 裡包著壓縮過的完整套件，找不到裡面的字，靠解開的完整套件代替。找完刪掉 `$env:TEMP\dn-scan`。
    - 預期：解開的檔案都找不到。repo 裡只會找到三個提到私鑰開頭的檔案：`docs/stage5-plugin-updates-acceptance.md`、這份文件、`tests/DeskNotifier.Core.Tests/ReleaseCommandsTests.cs`，裡面都沒有真的私鑰。
    - 結果：

31. **匯出檔沒有「自動下載新版」**
    - 做：在「設定」畫面按「匯出設定」存成檔案，用記事本打開，搜尋 `AutoDownload` 和「自動下載」。
    - 預期：都找不到。
    - 結果：

32. **portable 版**
    - 做：照第 20 項解除安裝安裝版。用瀏覽器從測試 repo 最新的 Release 下載 `DeskNotifierApp-win-Portable.zip`，在檔案總管按右鍵「解壓縮全部」，解到新的資料夾 `%LOCALAPPDATA%\DeskNotifierPortable`。點裡面的 `Desk Notifier.exe`。打開後執行 `Get-Process DeskNotifier | Select-Object Path`。
    - 預期：Windows 擋下來時，照 README 的步驟過得去。程式打開。開始功能表和「安裝的應用程式」都沒有「Desk Notifier」。路徑是 `%LOCALAPPDATA%\DeskNotifierPortable\current\DeskNotifier.exe`，設定和通知還是在 `%LOCALAPPDATA%\DeskNotifier`。
    - 結果：

33. **portable 版更新**
    - 做：portable 版用測試環境打開（路徑換成 portable 資料夾的 `current\DeskNotifier.exe`）。照第 6 到 9 項各做一次，每次發布下一版。
    - 預期：結果和第 6 到 9 項一樣。`packages` 資料夾在 `%LOCALAPPDATA%\DeskNotifierPortable` 裡面。
    - 結果：

34. **安裝版和 portable 版同時在**
    - 做：
      1. portable 版開著，跑測試 repo 最新的 `DeskNotifierApp-win-Setup.exe`。
      2. 從常駐圖示「結束」。測試 repo 發布下一版，只用 portable 版更新。看安裝版的版本：

         ```powershell
         (Get-Item "$env:LOCALAPPDATA\DeskNotifierApp\current\DeskNotifier.exe").VersionInfo.ProductVersion
         ```

      3. 確認 portable 版的「開機時自動啟動」有勾。portable 版最後打開過一次之後，解除安裝安裝版。點 portable 資料夾的 `Desk Notifier.exe`，跑「看登記」那段。
    - 預期：第 1 步安裝版裝好後自己打開時，出現第 4 項那句「另一份 Desk Notifier 還開著…」。第 2 步安裝版的版本沒變。第 3 步 portable 版照樣打得開，「開機啟動」指到 portable 資料夾裡的程式。
    - 結果：

35. **照 README 移除 portable 版**
    - 做：跑「看登記」那段，記下登記的編號。照 README「移除 portable 版」的 4 步做。再跑一次「看登記」，用 `Test-Path` 看那個編號。
    - 預期：「看登記」四行都是空的、`False` 或「沒有」，`Test-Path` 印出 `False`。`%LOCALAPPDATA%\DeskNotifier` 和認證管理員的密碼還在。
    - 結果：

36. **啟動多花的時間**
    - 做：裝回安裝版，確認測試 repo 最新的就是目前的版本。從常駐圖示「結束」，在 PowerShell 跑下面這段，它會在背景打開再結束 Desk Notifier 20 次。跑完再跑第二段，列出 20 次的時間。

      ```powershell
      1..20 | ForEach-Object { $p = Start-Process "$env:LOCALAPPDATA\DeskNotifierApp\current\DeskNotifier.exe" -ArgumentList '--background', '--host-releases', 'https://github.com/Mukula1221/desk-notifier-test/releases' -PassThru; Start-Sleep -Seconds 10; Stop-Process -Id $p.Id }
      ```

      ```powershell
      Get-ChildItem "$env:LOCALAPPDATA\DeskNotifier\logs" -File | Get-Content | Select-String 'VelopackApp\.Run\(\) 花了 (\d+) 毫秒' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value } | Select-Object -Last 20 | Sort-Object
      ```

    - 預期：中位數（排好的第 10、11 個的平均）不超過 150 毫秒。把 20 個數字寫在這裡。
    - 結果：

37. **用差異套件更新**
    - 做：做第 6 項（安裝版第一次更新）和第 33 項的第二次更新時，看「版本」區塊的大小和 log。用 log 裡「準備 0.5.1」到「0.5.1 準備好了，下次啟動時換上去」的時間，當成組回完整版的時間。差異套件只有零點幾 MB，下載幾乎不花時間。
    - 預期：下載時「版本」區塊的大小是零點幾 MB，不是 50 MB 左右。log 看得到下載的是 `-delta.nupkg`，不是 `-full.nupkg`【未驗證：Velopack 寫進 log 的實際文字】。把組回完整版的秒數寫在這裡。
    - 結果：

## 這一版沒有的

- macOS 版。
- 程式碼簽章。第一次打開下載的檔案時，SmartScreen 會擋。
- 插件檔本身的簽章。
- 換回舊版。主程式只往新的版本換，換版本前備份資料。
- 解除安裝時問要不要一起刪資料。
- portable 版的「清除登記」按鈕，改用 README 的 PowerShell 指令。

## 驗收完要清掉的東西

- 驗收的電腦：解除安裝 Desk Notifier，照 README「全部刪乾淨」刪掉資料和密碼。刪掉 `%LOCALAPPDATA%\DeskNotifierPortable`、`dn-unzipped`、`dn-accept`，以及第 19 項的兩個檔案（如果還在）。
- 維護者的電腦：刪掉測試複本 `..\desk-notifier-test` 整個資料夾，`tampered`、`format2`、`plugin-index` 都在裡面。刪掉第 28 項的 `D:\keys\other.pem` 和另外建的 `forbidden` 檔。把 `desk-notifier` 的 `Directory.Build.props` 確認改回原本的版本號。
- GitHub 上的 `desk-notifier-test` 可以刪掉，或改成私人的。
