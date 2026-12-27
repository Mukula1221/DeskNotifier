# macOS 版的設計

Desk Notifier 的 macOS 版和 Windows 版用同一套程式，只有作業系統的功能各寫一份。這份寫 macOS 那一份怎麼做、為什麼。其他的看[主設計](2026-12-03-desk-notifier-design.md)。

「GitHub 的 Mac」是 GitHub Actions 提供的 macOS 主機。使用者和維護者都沒有 Mac，所以標〔查過〕的都是在 GitHub 的 Mac（macOS 15.8 和 26.7，2026-12-27）上試的，沒有在真人用的 Mac 上試過。

## Claude 自己補的決定

使用者沒有針對這幾條講過，之後要改直接改：

- 〔Claude 定〕macOS 版和 Windows 版放在同一個 Release，檔案說明標「macOS 試用版」。另外開一個試用的 Release 的話，`latest/download` 抓不到主程式索引，試用版收不到更新。
- 〔Claude 定〕只在視窗打開時出現在 Dock 和 ⌘Tab，平常只有選單列的圖示。常駐程式的慣例，例如 1Password、Tailscale。代價是圖示被瀏海擋住時，要再打開一次程式才看得到視窗。
- 〔Claude 定〕選單列的圖示是黑白的，未讀數寫在旁邊，出問題時換成三角形的驚嘆號。選單列的圖示照慣例只有一個顏色，由系統照深淺填上，所以不能像 Windows 用橘色提醒。
- 〔Claude 定〕選單列圖示的選單不放小圖示。選單跟著系統的深淺，不跟著設定裡的外觀，自己畫的圖示顏色會對不上。
- 〔Claude 定〕更新一律下載整包，約 50 MB，不做差異套件。
- 〔Claude 定〕插件只能用 IPv4，原因在[插件沙箱](#插件沙箱)。
- 〔Claude 定〕密碼用系統內建的 `security` 指令存，同一個使用者的其他程式也讀得到，原因在[密碼](#密碼)。
- 〔Claude 定〕只用臨時簽章，不另外產生憑證，原因在[簽章](#簽章)。
- 〔Claude 定〕bundle identifier 是 `io.github.mukula1221.DeskNotifier`。發布之後不能改，改了 macOS 會當成另一支程式。
- 〔Claude 定・使用者看過 12/27〕更新用的套件維持 Velopack 取的 `osx`，例如 `DeskNotifierApp-1.2.0-osx-full.nupkg`。只有程式會抓，使用者不用認得。
- 〔沒查〕macOS 14。GitHub 的 Mac 只有 15 和 26。
- 〔沒查〕真人用的 Mac 上，睡眠醒來、多個螢幕、專注模式、公司管理的 Mac 會怎樣。

## 使用者決定的

- 〔使用者定 12/27〕先發試用版，下載的地方寫明還沒有在真的 Mac 上測過。有 Mac 的同事照清單測過，才改成正式版。
- 〔使用者定 12/27〕先不加入 Apple 的開發者方案。第一次打開會被 macOS 擋下來，README 寫怎麼放行。
- 〔使用者定 12/27〕給人下載的安裝檔和 zip，檔名寫 `macOS`，例如 `DeskNotifierApp-macOS-Setup.pkg`。
- 〔使用者定 12/27〕每天檢查 .NET 的安全更新時，macOS 版也要查。只發布 Windows 版的話，macOS 版會留在更早的那一份。

## 兩個系統各自的做法

| 功能 | Windows | macOS |
|---|---|---|
| 存密碼 | 認證管理員 | 登入鑰匙圈（`MacSecretStore`） |
| 開機啟動 | 登錄檔的 `Run` | `~/Library/LaunchAgents` 的設定檔（`MacStartup`） |
| 只開一份 | 有名稱的 event | 鎖住的檔案，加上叫醒對方用的 socket（`SingleInstance`） |
| 電腦醒來 | Windows 的喚醒通知 | 每 30 秒看一次時間，隔太久就是睡過了（`WakeMonitor`） |
| 系統通知 | `Avalonia.Labs.Notifications` | 自己呼叫 `UNUserNotificationCenter`（`WithToasts`） |
| 插件沙箱 | AppContainer（`AppContainerSandbox`） | `sandbox-exec`（`SeatbeltSandbox`） |
| 安裝檔 | `Setup.exe` | `.pkg` |

都在 DeskKit，主程式在 `PlatformServices.ForWindows` 和 `ForMac` 選。

## 密碼

登入鑰匙圈會記得每一筆密碼是哪個程式存的。〔查過〕沒有 Apple 發的憑證時，每一版都算不同的程式，用同一張自己產生的憑證簽也一樣。程式更新之後讀每一筆密碼，macOS 都會跳視窗，要使用者輸入登入的密碼。

所以密碼交給系統內建的 `security` 指令存，〔查過〕GitHub CLI 也是這樣做。程式更新之後照樣讀得到，不會問使用者。代價是同一個使用者執行的其他程式也讀得到，和 Windows 的認證管理員一樣。〔查過〕插件關在沙箱裡，執行不了 `security`，也讀不到鑰匙圈。

〔沒查〕公司的防毒軟體會不會把執行 `security` 當成可疑的動作。

密碼從標準輸入交給 `security`，不放在參數裡，因為參數在程式清單裡看得到。

## 簽章

只用臨時簽章（ad-hoc），不用憑證。〔查過〕在 macOS 15.8 和 26.7 上更新到下一版，使用者允許過的通知還是允許的，密碼也讀得到，所以自己產生憑證沒有好處，還要多保管一把私鑰。

- 簽章只看得出檔案有沒有被改過，看不出是誰做的。更新的來源看主程式索引的簽章。
- 打開 hardened runtime，只多開兩項：.NET 要的 JIT，和載入自己帶的函式庫。其他放寬的都不開，同一個帳號的其他程式才不能把程式碼塞進來。
- `.dll`、`.json` 放在 `Contents/Resources/app`，`Contents/MacOS` 只留啟動程式和一個連結。〔查過〕放在 `MacOS` 的話，它們的簽章記在檔案的附加屬性上，Velopack 更新時不會保留，更新之後整個程式的簽章就壞了。

## 系統通知

〔查過〕`Avalonia.Labs.Notifications` 12.2.0 在 macOS 收不回已經跳出來的通知，沒有按鈕和聲音，使用者按了不允許也不會說。所以 macOS 改用自己的，接在 `ToastService` 底下，整理文字、按鈕、收回的規則和 Windows 共用。

- 第一次啟動就問使用者能不能跳通知。沒有允許的話，選單列的圖示和主視窗會說，請使用者到系統設定打開。使用者回到主視窗時再看一次。
- 使用者還沒回答時不能再問一次。〔查過〕macOS 會馬上回答第二次「沒有允許」。
- 〔查過〕程式在最前面時，macOS 顯示通知之前會先問程式，回答得太慢就只收進通知中心，不跳出來。Avalonia 啟動時一定會把程式切到最前面，所以在背景啟動、或最後一個視窗關掉時，要把最前面還給使用者原本在用的程式（`MacFocus`）。這樣 macOS 不用問就直接跳出來，也不會搶走使用者正在打字的視窗。
- 主視窗開在最前面時還是會被問。.NET 第一次執行一段程式要先編譯，剛好會太慢，所以啟動時先跑過一次。macOS 是在畫面執行緒上問的，所以也要等畫面執行緒忙完才送通知。這時候偶爾還是不會跳，但是清單上看得到。
- 程式結束時收回全部的通知，和 Windows 一樣。

macOS 會把沒有視窗的程式放慢（App Nap），計時器會晚響。啟動時跟系統說「正在做事，但是可以睡眠」，檢查新信才會準時。

## 開機啟動

登出、重新開機、關機時，macOS 會請程式結束。〔查過〕Avalonia 12.2.2 的 `app.mm` 會看是不是這三種，是的話直接回答可以結束，不會擋住登出。平常的「結束」會先回答取消，再自己關掉，所以 AppleScript 會看到「User canceled」，不是錯誤。

登入項目的設定檔要寫 `AbandonProcessGroup`。〔查過〕沒寫的話，程式結束時 macOS 會把它開的程式一起關掉，「重新啟動」和換上新版都會停在一半。

〔查過〕第一次登記和每次換成新版之後，macOS 會跳一則「DeskNotifier」可以在背景執行的通知，程式關不掉。

## 插件沙箱

每個插件在自己的程式裡執行，用系統內建的 `sandbox-exec` 關起來，規則從「全部不准」開始，只開放需要的：

- 讀：主程式的資料夾、那個插件的資料夾、系統的函式庫。
- 寫：插件自己的資料夾，在 `plugin-sandboxes` 底下，移除插件時一起刪掉。
- 網路：IPv4 的對外連線，加上和主程式溝通的那一條通道。

〔查過〕讀使用者的檔案、列資料夾、讀鑰匙圈、剪貼簿、截圖、操作或打開別的程式、連別的程式的 socket、連這台電腦自己的 port，都擋得住。.NET 在裡面啟動不到 0.1 秒，連得到 https。

只開放 IPv4 是因為〔查過〕`::ffff:127.0.0.1` 這種 IPv6 的寫法連得回這台電腦，`localhost` 的規則認不出來。.NET 會自動改用 IPv4。

和 Windows 不一樣的地方：

- 〔查過〕擋不住插件連公司內部的主機。`sandbox-exec` 的規則只分得出「這台電腦」和「其他」。
- `sandbox-exec` 被 Apple 標成不建議使用。〔查過〕macOS 26.7 還有。哪天拿掉了，插件不會啟動，並顯示「這台電腦不允許建立沙箱」，不會改成不關沙箱。

## 安裝、更新和發布

- 只支援 macOS 14 以上、Apple 晶片。
- 〔查過〕Velopack 只能在 Mac 上打包 macOS 版，所以合併到 `main` 時由 GitHub Actions 的 `package-macos.yml` 打包，並產生來源證明。
- 發布時加 `--macos`，發布指令把打包好的檔案抓回維護者的電腦，驗來源證明，檢查內容，用維護者的金鑰簽主程式索引，再和 Windows 版一起上傳。金鑰不會放到 GitHub。
- macOS 看自己的主程式索引 `host-index-macos.json`。索引裡寫著 `"system": "macos"`，不一樣就不採用：兩份用同一把金鑰簽，把 Windows 的索引送給 macOS 的主程式，簽章也是對的。
- 兩份索引用同一個 `serial`，隔幾版才發一次 macOS 版也不會倒退。
- 只發布 Windows 版時，把上一份 macOS 的索引原封不動帶到新的 Release。主程式是到最新的 Release 找索引，沒有帶過去的話，Mac 上檢查更新會說找不到。
- 從「下載」直接打開 zip 解開的程式時，macOS 會搬到一個隨機的唯讀位置執行。這時候只請使用者先拖到「應用程式」，不登記開機啟動。

## 怎麼測

沒有 Mac，所以分三層：

1. **自動測試**：DeskKit 和主程式的測試在 GitHub 的 Mac 上跑，密碼、開機啟動、只開一份、沙箱都是真的。
2. **自動試用**：在 GitHub 的 Mac 上裝好程式，照使用者會做的事走一遍，每一步檢查並截圖。每次推程式都跑，用的是 macOS 26。〔查過〕macOS 15 的通知中心放不下時，會把比較舊的通知收成「2 more notifications」，自動試用不會展開，在 macOS 15 上「通知中心找得到」那一項會沒過。
   - `packaging/macos/try.sh`：第一次打開、通知、選單列、每個畫面、換成新版。
   - `packaging/macos/try-update.sh`：程式從假的下載網站更新自己。登入時啟動的那一份按「重新啟動並更新」，再試一次下載好、下次登入時換上。
3. **真人測**：睡眠醒來、第一次被 macOS 擋下來、接上公司的信箱和 Mattermost，要有 Mac 的同事照[驗收項目](../../macos-acceptance.md)做。
