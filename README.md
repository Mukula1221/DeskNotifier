# Desk Notifier

Desk Notifier 是常駐在桌面右下角（macOS 是畫面上方的選單列）的小程式，把 GitHub、GitLab、Jira、Mail2000、Mattermost 和電子郵件的新內容變成系統通知，並收在同一份清單。不用一直開著網頁，也不會漏掉。

![所有通知：五個服務的通知依時間排在一起，滑鼠停的那一則右邊有五顆按鈕，左側選單的插件分成「工作」和「開發」兩組](docs/images/notifications.png)

- 每個服務是一個插件，要用哪些自己選。
- 電腦關機、睡眠或斷網的時候漏掉的，恢復後會補上，合併成一則通知。
- 密碼和 token 存在作業系統的密碼庫，不會寫進設定檔和 log。

Windows 11 是正式版，從 [Releases](https://github.com/Mukula1221/DeskNotifier/releases/latest) 下載。macOS 是試用版，還沒有在真的 Mac 上測過，看 [macOS 試用版](#macos-試用版)。

[功能](#功能)　·　[支援的服務](#支援的服務)　·　[安裝](#安裝)　·　[第一次使用](#第一次使用)　·　[換電腦](#換到另一台電腦)　·　[更新](#更新)　·　[移除](#移除)　·　[編譯和測試](#編譯和測試)

## 功能

圖裡的人名、網址和內容都是假的。

### 不用打開網頁就能看內容

點系統通知，或點清單上的一則，會打開內文，並標成已讀。「返回」旁邊的箭頭可以直接看上一則、下一則，還沒看過的有圓點。要回覆時再按「打開網頁」，用瀏覽器打開那封信、那則訊息或那張單。

留言裡的截圖直接顯示，按了可以放大和左右切換，影片可以播放。附件可以下載。圖片和影片打開時才下載，不會存在電腦上。

![閱讀畫面：標題、內文、程式碼和附件，左上角有上一則、下一則的箭頭，右上角有「打開網頁」](docs/images/reading.png)

在 Windows 上，單獨一則的系統通知有「打開網頁」「標成已讀」「稍後提醒」三顆按鈕，不用打開 Desk Notifier 就能處理。

### 插件自己排，分成群組

左側選單的插件可以自己排順序、分群組。

- 按住 Ctrl 一個一個點，或按住 Shift 選一整段，再按右鍵選「組成群組」，直接打名稱。macOS 用 ⌘ 代替 Ctrl。
- 拖動插件或群組換順序，像瀏覽器的分頁。拖到展開的群組裡就是放進去。
- 點群組的名稱，看裡面全部插件的通知。點左邊的箭頭收合。
- 在插件或群組上按右鍵，可以移到群組、改名、解散、全部標成已讀。
- 按左上角的按鈕，左側選單收成只剩圖示。拖右邊可以改寬度。

![收成只剩圖示的左側選單：點了資料夾圖示，小視窗列出這個群組的三個插件和未讀數](docs/images/groups.png)

不想等下一次自動檢查，按標題旁的「重新整理」或 F5。

### 現在沒空，晚點再提醒

按時鐘選一個時間，那一則會先收到「稍後提醒」，時間到再跳一次通知。系統通知上的「稍後提醒」是 1 小時後。

![按了一則通知的時鐘：30 分鐘後、1 小時後、今天下班前、明天上班時、下週一上班時、自訂](docs/images/snooze.png)

### 一次處理很多則

勾選通知，下面會出現一條選取列，可以一起加星號、標成已讀、稍後提醒或刪除。

- 按住 Shift 再勾另一則，會勾起中間的每一則。
- 按錯了，按「復原」或 Ctrl+Z。
- 刪除的通知先放在回收桶，可以還原。放超過 30 天會自動刪除。

![勾了三則通知，清單下面的選取列寫著「已選 3 則」](docs/images/selection.png)

### 決定什麼時候跳、哪些要跳

「設定」的「通知規則」可以讓下班時間和週末不跳通知，或只在出現某些字時才跳。沒有跳的一樣收進清單。

![設定畫面的通知規則：下班時間和週末不跳、上班時間、有這些字才跳、有這些字就不跳、一定要跳的人](docs/images/rules.png)

- 只想安靜一下，在常駐圖示按右鍵，選「暫停通知 1 小時」。
- 只想關掉一個服務，在「插件」畫面右上角的「…」選「不跳通知」。
- 怕旁邊的人看到內容，打開「設定」的「通知不顯示內容」。

### 換成順眼的樣子

「設定」的「外觀」有卡片、簡潔、緊湊三種風格，可以搭配淺色、深色和三種主題色。明暗和主題色也可以跟著系統。

![設定畫面的外觀和一般：風格、明暗、主題色、通知的排列、開機時自動啟動](docs/images/settings.png)

| 簡潔 | 緊湊，深色 |
|---|---|
| ![簡潔風格：每一則用細線隔開](docs/images/look-lines.png) | ![緊湊風格加深色：一則一行，一次看得到比較多](docs/images/look-compact-dark.png) |

## 支援的服務

| 插件 | 什麼時候跳通知 | 用什麼登入 |
|---|---|---|
| GitHub | 有人請你 review、提到你、在你參與的 issue 或 PR 留言，或 Actions 失敗 | Token |
| GitLab | 有人請你 review、提到你、在你參與的 issue 或 MR 留言，或 pipeline 失敗 | Token |
| Jira | 有單指派給你、有人提到你，或你的單有新留言、改狀態 | 帳號密碼或 Token |
| Mail2000 | 收件夾和你自己建的資料夾有新信 | 帳號密碼 |
| Mattermost | 有人私訊你、提到你、回覆你追蹤的討論串，或在你的頻道發新訊息 | 帳號密碼 |
| 電子郵件 | Gmail、Outlook、iCloud、Yahoo 和其他支援 IMAP 的信箱有新信 | 應用程式密碼、帳號密碼，Outlook 用瀏覽器登入 |

插件的原始碼在 [DeskNotifierPlugins](https://github.com/Mukula1221/DeskNotifierPlugins)。想接別的服務，可以自己寫一個插件，看 [docs/writing-plugins.md](docs/writing-plugins.md)。

## 安裝

這一節和下面幾節寫的是 Windows。有兩種：

- **安裝版**：跑安裝檔，裝好後開始功能表有「Desk Notifier」。大部分人用這個。
- **portable 版**：解壓縮就能用，不會出現在開始功能表和「安裝的應用程式」。寫在下一節。

兩種都不需要系統管理員權限，也不用另外裝 .NET，之後都會自己更新。

安裝版的步驟：

1. 到 [Releases](https://github.com/Mukula1221/DeskNotifier/releases/latest) 下載 `DeskNotifierApp-win-Setup.exe`。
2. 點兩下 `DeskNotifierApp-win-Setup.exe`。Windows 擋下來的話，看[Windows 擋下來的時候](#windows-擋下來的時候)。
3. 裝好後 Desk Notifier 會自己打開。之後從開始功能表打開，桌面不會有捷徑。

程式裝在 `%LOCALAPPDATA%\DeskNotifierApp`，設定、通知和插件放在 `%LOCALAPPDATA%\DeskNotifier`。兩個都在自己的 Windows 帳號底下，同一台電腦的其他帳號要各自安裝。

**不要用 `--installto` 指定已經存在的資料夾，那個資料夾裡原本的東西會被刪掉。**

想確認下載的檔案沒被換掉，比對 Release 說明裡的 SHA-256。在下載的資料夾執行：

```powershell
Get-FileHash .\DeskNotifierApp-win-Setup.exe -Algorithm SHA256
```

## portable 版

1. 到 [Releases](https://github.com/Mukula1221/DeskNotifier/releases/latest) 下載 `DeskNotifierApp-win-Portable.zip`。
2. 解壓縮到一個新的資料夾，放在自己的使用者資料夾裡，例如 `%LOCALAPPDATA%` 或「文件」底下。不要放在共用資料夾、網路磁碟或隨身碟：別人寫得進去的話，可以換掉裡面的程式。
3. 點資料夾裡的 `Desk Notifier.exe`。Windows 擋下來的話，看[Windows 擋下來的時候](#windows-擋下來的時候)。

- 設定、通知和插件一樣放在 `%LOCALAPPDATA%\DeskNotifier`，不在 portable 資料夾裡。密碼存在 Windows 的認證管理員，所以把 portable 資料夾複製到別台電腦，設定和密碼都不會跟著過去。
- 第一次更新會下載完整的新版，約 50 MB。之後只下載改過的部分。
- 不要解壓縮到舊的解壓縮版資料夾上面。舊資料夾最上層的 `DeskNotifier.exe` 是舊的主程式，蓋上去之後兩種檔案會混在一起。舊的解壓縮版怎麼換過來，看[從解壓縮版換過來](#從解壓縮版換過來)。
- 安裝版和 portable 版可以同時裝在同一台電腦，但是同時只能開一份。兩份讀同一份設定和通知。

## Windows 擋下來的時候

Desk Notifier 還沒有程式碼簽章，第一次打開時 Windows 可能顯示「Windows 已保護您的電腦」。這是 Windows 的 SmartScreen，對沒簽章、下載的人還不多的程式都會這樣。

1. 按畫面上的「其他資訊」。
2. 確認「應用程式」那一行是 `DeskNotifierApp-win-Setup.exe` 或 `Desk Notifier.exe`。
3. 按「仍要執行」。

- 電腦開著「智慧型應用程式控制」(Smart App Control) 的話，沒簽章的程式完全不能執行，也沒有「仍要執行」。要等程式有簽章才能用。
- 公司的防毒或防護軟體擋下來時，找公司的 IT。不要自己關掉防護。

## macOS 試用版

macOS 版還沒有在真的 Mac 上測過，只在 GitHub 的 Mac 上自動裝起來、照步驟點過一遍，所以先當試用版。要 macOS 14 以上、Apple 晶片（M1 以後）的 Mac。

1. 到 [Releases](https://github.com/Mukula1221/DeskNotifier/releases/latest) 下載結尾是 `Setup.pkg` 的檔案。最新的一版沒有這個檔的話，說明裡會寫要到哪一版下載。
2. 點兩下打開。macOS 會擋下來，照[macOS 擋下來的時候](#macos-擋下來的時候)做。
3. 照畫面安裝。問要裝在哪裡時選「只為我安裝」，之後更新就不用輸入電腦的密碼。
4. 裝好後 Desk Notifier 會自己打開，圖示在畫面上方的選單列。右上角問能不能跳通知時，按「允許」。

- 第一次打開和每次更新之後，macOS 會跳一則「DeskNotifier」可以在背景執行的通知，那是「開機時自動啟動」，不用處理。
- 平常只有選單列的圖示，視窗打開時才會出現在 Dock。圖示被瀏海或其他圖示擋住時，從「應用程式」再打開一次 Desk Notifier，視窗就會出來。
- 按了「不允許」，或沒有按到就消失的話，到「系統設定 > 通知 > Desk Notifier」打開。
- 設定、通知和插件放在 `~/Library/Application Support/DeskNotifier`，密碼存在鑰匙圈。
- 也可以下載 portable 版，說明的表格裡寫著「macOS 試用版，解壓縮就能用」。解開後把「Desk Notifier」拖到「應用程式」再打開。留在「下載」資料夾的話，程式會請你先移過去。

移除的方法看[移除](#移除)。

## macOS 擋下來的時候

Desk Notifier 沒有加入 Apple 的開發者方案，所以第一次打開安裝檔時，macOS 會說沒辦法確認有沒有惡意軟體。

1. 按「完成」，不要按「丟到垃圾桶」。
2. 打開「系統設定 > 隱私權與安全性」，往下捲到「安全性」，找到剛才下載的 `.pkg`，按「強制打開」。
3. 再按一次「強制打開」，輸入電腦的密碼。

公司管理的 Mac 可能不給按。這時候找公司的 IT，不要自己關掉防護。

## 第一次使用

Desk Notifier 剛裝好時沒有任何插件，要先裝一個。

1. 在常駐圖示按右鍵，選「打開」，到「插件」畫面。
2. 按「查看可安裝插件」，點要用的服務。右邊看得到通知的樣子和要準備的東西。按「安裝」，裝好後按「重新啟動」。
3. 回到「插件」畫面，填網址、帳號和密碼，或是 token。按「測試連線」，確認連得上。
4. 按「儲存並啟用」。名稱下面出現「正常」就好了，之後有新內容會跳通知。

![可安裝插件的小視窗：左邊是插件的清單，右邊是 GitHub 的說明、通知的樣子和要準備的東西](docs/images/plugin-store.png)

![插件畫面：左邊是已安裝的插件，右邊是 Mail2000 的設定，分成「連線」和「通知」兩張卡片](docs/images/plugins.png)

同一個服務有兩個帳號時，在右上角的「…」選「新增一組連線」。

## 換到另一台電腦

1. 在舊電腦的「設定」畫面按「匯出設定」，存成一個檔案。檔案裡有公司網址和帳號，沒有密碼和通知。要給同事用的話，先取消「包含我的帳號」。
2. 在新電腦裝好 Desk Notifier，到「設定」畫面按「匯入設定」，選那個檔案。
3. 視窗列出每組連線會連到哪裡，以及還沒安裝的插件。不想裝的關掉開關，按「安裝並匯入」。

   ![匯入設定的視窗：已經安裝的寫會怎麼改，還沒安裝的有「安裝」的開關](docs/images/import.png)

4. Desk Notifier 裝好插件、重新啟動一次，再接著匯入。匯入完點「還要輸入密碼」後面的名稱，到那個插件輸入密碼。

自己寫的、或從檔案安裝的插件不在官方清單裡，匯入時會略過。先在新電腦裝好再匯入，就會用檔案裡的設定。

## 更新

主程式每天檢查一次有沒有新版，有新版就在背景下載，下次啟動時換上。換的時候不跳出任何視窗。

- 「設定」畫面最下面的「版本」區塊看得到目前的版本，也可以按「檢查更新」。找到新版時會先問你要不要下載並更新。
- 新版下載好之後，「版本」區塊、主視窗上方和常駐圖示的選單都會出現「重新啟動並更新」。按了馬上換，不想等下次開機就按這個。
- 不想自動下載，關掉「版本」區塊的「自動下載新版」。有新版時只會顯示「有新版」，按「下載並更新」才下載。
- 換版本之前，程式會先備份設定和通知，放在 `%LOCALAPPDATA%\DeskNotifier\backups`（macOS 是 `~/Library/Application Support/DeskNotifier/backups`）。新版把資料弄壞時，看[更新之後資料不見或打不開](#更新之後資料不見或打不開)。
- 不會換回舊版。

## 從解壓縮版換過來

以前自己編譯、用解壓縮資料夾跑 Desk Notifier 的人，照這幾步換成安裝版或 portable 版：

1. 在右下角的常駐圖示按右鍵，選「結束」。
2. 換成安裝版：跑 `DeskNotifierApp-win-Setup.exe`，裝好後會自己打開。換成 portable 版：把 `DeskNotifierApp-win-Portable.zip` 解壓縮到新的資料夾，點裡面的 `Desk Notifier.exe`。
3. 新的那一份讀同一份資料。設定、帳號、通知、插件、密碼都在，不用重新設定。點通知叫起的程式會改成新的那一份，開機啟動有開的話也會。
4. 自己刪掉舊的解壓縮資料夾。

忘了第 1 步的話，會看到「另一份 Desk Notifier 還開著。請在右下角的圖示按右鍵選「結束」，再打開一次 Desk Notifier。」照著做就好。

## 移除

打開移除視窗，選一個：

![移除視窗：移除並保留設定、完整移除](docs/images/uninstall.png)

- **移除並保留設定**：設定、帳號、密碼和通知都留著，重新安裝後直接能用。原本有開「開機時自動啟動」的話也會恢復。
- **完整移除**：設定、帳號、密碼、通知和插件全部刪除，刪除後救不回來。會先列出要刪掉哪幾組連線，再問一次。

從哪裡打開：

| 版本 | 從哪裡打開 |
|---|---|
| Windows 安裝版 | Windows 的「設定 > 應用程式 > 安裝的應用程式」，找到「Desk Notifier」按「解除安裝」 |
| Windows portable 版 | portable 資料夾裡的 `Uninstall.exe` |
| macOS | Desk Notifier 的「設定」畫面最下面，「移除 Desk Notifier」旁邊的「移除…」 |

- 前兩種也可以從「設定」畫面最下面打開。Desk Notifier 開著沒關係，移除時會先存檔再結束。
- `Uninstall.exe` 在第一次打開 1.13.0 之後才會出現在 portable 資料夾。資料夾裡有你自己放的檔案時，只刪程式的檔案，資料夾會留著。
- 剛裝好或剛更新完、還沒打開過 Desk Notifier 就按「解除安裝」的話，不會出現移除視窗，程式直接移除，設定和密碼留著。
- 同一台電腦的安裝版和 portable 版共用同一份設定。只移除一份時選「移除並保留設定」，另一份才能繼續用。
- 用瀏覽器登入過的服務，例如 Outlook，可以到那個服務的帳號設定收回 Desk Notifier 的權限。

### 手動移除

移除視窗打不開，或選了「移除並保留設定」之後想把留下來的也刪掉，照這裡做。先刪程式，再決定要不要刪設定和密碼。

**刪程式：Windows 安裝版**

1. 在右下角的常駐圖示按右鍵，選「結束」。
2. 在 PowerShell 執行：

   ```powershell
   & "$env:LOCALAPPDATA\DeskNotifierApp\Update.exe" --uninstall
   ```

**刪程式：Windows portable 版**

1. 打開 Desk Notifier，到「設定」畫面關掉「開機時自動啟動」。
2. 在右下角的常駐圖示按右鍵，選「結束」。
3. 刪掉整個 portable 資料夾。
4. 在 PowerShell 執行下面這段，清掉開機啟動和點通知時叫起程式的登記：

   ```powershell
   Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'DeskNotifier' -ErrorAction SilentlyContinue
   Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name 'DeskNotifier' -ErrorAction SilentlyContinue
   $clsid = (Get-ItemProperty -Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier' -ErrorAction SilentlyContinue).CustomActivator; if ($clsid) { Remove-Item -Path "HKCU:\Software\Classes\CLSID\$clsid" -Recurse -ErrorAction SilentlyContinue }
   Remove-Item -Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier' -Recurse -ErrorAction SilentlyContinue
   ```

   第 3 行要在第 4 行前面跑，因為登記的位置寫在第 4 行要刪的地方。同一台電腦還裝著安裝版的話，跳過第 1 步和第 4 步，刪掉資料夾之後打開安裝版一次。

**刪程式：macOS**

1. 到「設定」畫面關掉「開機時自動啟動」，再按選單列的圖示，選「結束」。
2. 把「應用程式」裡的「Desk Notifier」丟到垃圾桶。

**刪設定、通知、插件和密碼**

刪了就救不回來，帳號和密碼要重新設定。還想留著設定的話，到這裡就好。

Windows 在 PowerShell 執行：

```powershell
Remove-Item -LiteralPath "$env:LOCALAPPDATA\DeskNotifier" -Recurse -Force
cmdkey /list | Select-String 'target=(DeskNotifier/.*)$' | ForEach-Object { cmdkey "/delete:$($_.Matches[0].Groups[1].Value)" }
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\DeskNotifier' -Recurse -ErrorAction SilentlyContinue
Remove-Item -Path "$env:LOCALAPPDATA\velopack\velopack_DeskNotifierApp.log" -ErrorAction SilentlyContinue
```

第 1 行刪設定、通知、插件和 log，第 2 行刪認證管理員裡的密碼，第 3 行刪 Windows「通知」設定裡的開關，第 4 行刪安裝程式的 log。

macOS 在「終端機」執行：

```bash
rm -rf ~/Library/"Application Support"/DeskNotifier ~/Library/Caches/velopack/DeskNotifierApp ~/Library/Logs/velopack_DeskNotifierApp.log
rm -f ~/Library/Receipts/io.github.mukula1221.DeskNotifier.* ~/Library/Preferences/io.github.mukula1221.DeskNotifier.plist
while security delete-generic-password -s DeskNotifier >/dev/null 2>&1; do :; done
```

## 更新之後資料不見或打不開

每次換版本之前，程式會把設定、插件紀錄、通知和內文備份到 `%LOCALAPPDATA%\DeskNotifier\backups\before-版本號`，只留最近的一份。新版把資料弄壞時，照這幾步還原：

1. 在右下角的常駐圖示按右鍵，選「結束」。
2. 把 `%LOCALAPPDATA%\DeskNotifier\backups\before-0.5.1` 裡的所有東西，包含 `contents` 和 `checkpoints` 兩個資料夾，複製回 `%LOCALAPPDATA%\DeskNotifier`，遇到同名的檔案選「取代」。`0.5.1` 換成資料夾實際的名稱。
3. 從開始功能表打開 Desk Notifier。portable 版點 portable 資料夾裡的 `Desk Notifier.exe`。

- 還原的是舊版存的資料，搭配新版用。不能拿來退回舊版。
- 備份之後才收到的通知，還原後會不見。插件下次會從上次看到的地方補收，補得回來多少看插件。

## 編譯和測試

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。`global.json` 指定用 10.0，只裝 .NET 11 的不行。

共用的函式庫在另一個 repo，叫做 [DeskKit](https://github.com/Mukula1221/DeskKit)。兩個資料夾要放在同一層，名稱也要一樣：

```text
任何資料夾/
  deskkit/
  desk-notifier/
```

GitHub 上的名稱和資料夾名稱不一樣，下載時要指定資料夾：

```bash
git clone https://github.com/Mukula1221/DeskKit.git deskkit
git clone https://github.com/Mukula1221/DeskNotifier.git desk-notifier
```

少了 `deskkit`，或那邊的版本太舊，編譯會馬上停下來，並說明要怎麼做。**不要改成從 nuget.org 安裝**，DeskKit 還沒有發布，那裡如果有同名的套件，不是我們放的。

這一版用 DeskKit 0.11.0，寫在 `Directory.Build.props` 的 `DeskKitVersion`。`deskkit` 要 checkout 同一版的 tag：

```bash
git -C ../deskkit checkout v0.11.0
```

發布前的檢查 `check` 會比對兩邊的版本號，不一樣就不能發布。

```bash
dotnet build DeskNotifier.slnx
dotnet test --solution DeskNotifier.slnx
```

主程式的畫面測試分成 `DeskNotifier.App.Tests`、`DeskNotifier.App.Notifications.Tests`、`DeskNotifier.App.Keyboard.Tests` 和 `DeskNotifier.App.Plugins.Tests`，`dotnet test` 會同時跑。一個專案裡的畫面測試只能一個一個跑，新的測試太多時再分一個專案，共用的設定在 `tests/AppTests.props`。只改一個地方時，可以先跑那一個專案：

```bash
dotnet test --project tests/DeskNotifier.App.Plugins.Tests
```

編譯時不會送 Avalonia 的匿名統計。[Avalonia](https://avaloniaui.net/) 是畫視窗的函式庫，原本每次編譯都會送。

## 資料夾

| 資料夾 | 內容 |
|---|---|
| `src/DeskNotifier.App` | 主程式的執行檔：啟動、常駐圖示、畫面和自動更新 |
| `src/DeskNotifier.Core` | 主程式不含畫面的部分：設定、通知清單、執行插件、匯出和匯入、檢查和下載更新 |
| `src/DeskNotifier.PluginHost` | 插件執行程式：每個插件在自己的一支裡面跑，關在沙箱裡 |
| `src/DeskNotifier.PluginProtocol` | 主程式和插件執行程式之間傳的訊息 |
| `src/DeskNotifier.PluginSdk` | 主程式和插件之間的約定，以及寫插件用的基底類別 |
| `src/DeskNotifier.PluginSdk.Testing` | 檢查插件有沒有遵守約定的工具 |
| `src/DeskNotifier.Release` | 發布指令：打包插件、產生金鑰、發布主程式和插件 |
| `packaging/macos` | 打包 macOS 版的腳本，和在 Mac 上自動試用的腳本 |
| `packaging/windows` | 在 Windows 上裝起來再移除的試用腳本 |
| `samples/DemoPlugin` | 示範插件，送假的通知，不連到任何主機 |
| `tests` | 測試。`Architecture.Tests` 檢查專案之間的依賴和安全相關的編譯設定 |
| `docs` | 文件 |
| `probe` | 開工前的試驗程式，用來確認連得到信箱和聊天、跳得出系統通知。不是正式的程式，也不會發布，說明在 [probe/README.md](probe/README.md) |

## 文件

- [docs/writing-plugins.md](docs/writing-plugins.md)：第一次寫插件看這份。
- [SECURITY.md](SECURITY.md)：怎麼回報漏洞、擋得住什麼、擋不住什麼。
- [CONTRIBUTING.md](CONTRIBUTING.md)：版本號怎麼取、怎麼發布新版。
- [CHANGELOG.md](CHANGELOG.md)：每一版改了什麼。
- [設計文件](docs/superpowers/specs/2026-12-03-desk-notifier-design.md)：要解決什麼問題、畫面長什麼樣子、為什麼這樣設計。
- [安裝檔和自動更新的設計](docs/superpowers/specs/2026-12-07-installer-design.md)：安裝、更新、解除安裝怎麼運作。
- [移除視窗的設計](docs/superpowers/specs/2027-01-02-uninstall-design.md)：兩個選項各刪什麼，照什麼順序刪。
- [匯入設定時安裝插件的設計](docs/superpowers/specs/2027-01-02-import-plugins-design.md)：匯入前要確認什麼，為什麼網址要再看一次。
- [主程式的計畫](docs/superpowers/plans/2026-12-03-stage2-main-app.md)：接下來要做什麼，分成哪些步驟。
- [開工前的試驗結果](docs/stage1-results.md)。
- [第二階段驗收項目](docs/stage2-acceptance.md)：怎麼打包、啟動，以及要一項一項確認的操作。
- [安裝檔驗收項目](docs/stage6-installer-acceptance.md)：安裝、更新、解除安裝要一項一項確認的操作。
- [匯入和移除的驗收項目](docs/import-and-uninstall-acceptance.md)：換電腦匯入設定，和兩種移除。

授權是 [MIT](LICENSE)。
