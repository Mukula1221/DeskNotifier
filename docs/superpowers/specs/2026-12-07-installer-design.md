# 安裝檔與主程式自我更新

- 日期：2026-12-07。接在[研究報告](2026-12-07-installer-and-self-update.md)後面，照最後一節「使用者的決定」的 11 條寫成設計。
- 範圍：子專案 4。主程式升到 0.5.0。
- 子專案的順序：1 收件夾回收桶 → 2 閱讀內文（主程式 0.3.0）→ 3 插件更新與可以安裝（主程式 0.4.0）→ 4 安裝檔與主程式自我更新（這份，主程式 0.5.0）。研究報告寫的「子專案 2」是現在的子專案 3，「子專案 3」是這份，標籤的例子 `v0.4.0` 要看成 `v0.5.0`。
- 前提：子專案 1、2、3 都已經併進來。這份設計直接用子專案 3 做好的下載元件、驗章、內建公鑰清單、檢查排程、3 次規則和發布指令，只寫主程式更新不一樣的地方。子專案 3 的設計在 [2026-12-07-plugin-updates-design.md](2026-12-07-plugin-updates-design.md)，下面簡稱「插件更新設計」。
- 計畫的時機：這個子專案的實作計畫，等子專案 3「插件更新與可以安裝」併進 `main` 之後才寫。那時候類別名稱和介面都是真的程式，計畫照真的程式寫。文中提到子專案 3 的名稱（例如「插件異動鎖」、`plugin-updates.json` 的欄位、下載元件的介面）都是暫定的，以子專案 3 實際做出來的為準。【主控決定】
- 狀態：使用者 2026-12-07 同意定案。子專案 3 併進來之後，開子專案 4 的分支時搬進 `docs/superpowers/specs/` 並 commit，再寫實作計畫。

文中的標記和主設計文件一樣，多一種【主控決定】：

- 【已決定】使用者明講的。「決定 3」是研究報告最後一節「使用者的決定」第 3 條。
- 【主控決定】負責協調的 agent 看過實作檢查後決定的，不是使用者決定的。第 28 節另外列出來，請一起確認。
- 【提案】設計時補上的，使用者可以改。第 28 節另外列出這次我自己決定的事。
- 【未驗證】還沒實際查證或測過。第 6.2 節的實驗或第 29 節寫了怎麼確認。

文中用到的幾個詞，只出現在程式和文件裡，畫面上不出現：

- **主程式索引**：放在 `desk-notifier` 的 GitHub Releases、說明最新主程式版本的檔案 `host-index.json`。規則照插件更新設計第 10 節的插件索引。
- **安裝版**：用 `Setup.exe` 裝好的那一份，程式在 `%LOCALAPPDATA%\DeskNotifierApp`。
- **portable 版**：把 Release 上的 `DeskNotifierApp-win-Portable.zip` 解壓縮到自己選的資料夾，點裡面的 `Desk Notifier.exe`。Velopack 一樣會替它換版本（第 8.4 節）。
- **解壓縮版**：現在的做法，把 `artifacts/app-win` 資料夾複製過去直接點 `DeskNotifier.exe`。沒有 Velopack，不會自動更新。
- **資料資料夾**：`%LOCALAPPDATA%\DeskNotifier`，放設定、通知、插件、log。由 `AppFolders.cs`（決定程式的資料夾在哪裡）決定。
- **安裝資料夾**：`%LOCALAPPDATA%\DeskNotifierApp`，放程式本身。由 Velopack 管。

## 1. 為什麼要做

- 現在同事要用 Desk Notifier，得拿到維護者給的 `app-win` 資料夾。236 個檔、205 MB，自己找地方放，點 `DeskNotifier.exe`。
- 維護者發一版新的主程式，要再傳一次整個資料夾。同事要先從常駐圖示按「結束」，換掉資料夾，再打開。
- 插件更新設計做完之後，插件會出現「需要更新主程式才能安裝」。同事沒有簡單的方法更新主程式。
- 主設計第 11 節要求「主程式安裝檔放在 GitHub Releases，不用另外裝 .NET，不需要系統管理員」，現在還沒做到。

## 2. 目標

1. 同事從 GitHub Releases 下載一個 `Setup.exe`，點兩下就裝好。不需要系統管理員，不需要 .NET。開始功能表出現「Desk Notifier」。【已決定，決定 2】
   - 不想安裝的人，下載 `Portable.zip` 解壓縮到自己選的資料夾，點裡面的 `Desk Notifier.exe` 就能用。portable 版一樣會自動更新（第 8.4 節）。【已決定，使用者 2026-12-08】
2. 主程式有新版時，背景自動下載。下次開機，或使用者按「重新啟動並更新」時換成新版。【已決定，決定 3】
3. 設定裡可以改成「有新版只提示，按了才下載」。【已決定，決定 3】
4. 有新版的提示只出現在三個地方：「設定」畫面的「版本」區塊、主視窗上方的橫條、常駐圖示選單的一項。不發系統通知。【已決定，決定 4】
5. 下載的更新檔一定要對得上維護者簽過章的主程式索引，對不上就不換。【已決定，決定 1】
6. 換版本之前，先備份一份資料檔。【已決定，決定 5】
7. 解除安裝時保留設定、通知、插件和密碼，只清掉開機啟動和系統通知的登記。【已決定，決定 9】
8. 現在用解壓縮版的人（目前只有維護者），裝了安裝版之後設定、帳號、通知、插件都還在。【提案】
9. 維護者用一個指令完成打包、簽章、產生主程式索引。版本號、標籤、`CHANGELOG.md`、GitHub Actions 檢查都照 PasswordKeeperExtension。打包和簽章在維護者電腦，先發草稿，Actions 過了再改正式。【已決定，決定 7、8】

## 3. 不做

- **退回上一版。** 出問題就發修好的新版。原因：收件夾子專案把通知檔升到第 2 版，舊版主程式讀到新格式會停在「請更新 Desk Notifier」，退版等於讓程式打不開（研究報告第 5.4 節）。【已決定，決定 5】
- **自動還原備份。** 備份只給「出事時手動救資料」用，README 寫怎麼還原。【提案】
- **測試版頻道。** 只有正式版。維護者驗收用測試 repo 加 `--host-releases`。【已決定，決定 10】
- **程式裡的「這一版有什麼新功能」畫面。** 版本紀錄只寫在 `CHANGELOG.md` 和 Release 說明。下載前在「版本」區塊顯示這一版改了什麼，更新後不另外跳。【已決定，決定 8】
- **Windows 程式碼簽章（Authenticode）。** 第一版不簽，README 說明 SmartScreen 怎麼過。發布第一版後再申請 SignPath Foundation。【已決定，決定 6】
- **全電腦安裝（Program Files、MSI）。** 【已決定，決定 2】
- **macOS 的安裝檔和自我更新。** 寫在[macOS 版的設計](2026-12-27-macos-design.md#安裝更新和發布)，這份只寫 Windows 的。
- **「跳過這一版」。** 研究報告第 3 節查到幾乎沒有程式做。要不想更新，改成「只提示」。【提案】
- **取消下載的按鈕。** 背景下載不擋任何操作，取消沒有好處。【提案】

## 4. 不能變成的樣子

做出來就算能用，有下面任何一條也算失敗：

- **我們的程式刪掉使用者的資料。** 主程式、解除安裝 hook、發布指令做的任何一件事，都不能動到 `%LOCALAPPDATA%\DeskNotifier` 和 Windows 認證管理員裡的密碼。照 README 點兩下 `Setup.exe` 安裝、自動更新、解除安裝、重新安裝，都不會刪到資料。
  - 例外，擋不住：使用者自己用 `Setup.exe --installto` 指到一個已經有東西的資料夾，Velopack 的安裝程式會把那個資料夾整個換掉，這時候我們的程式還沒跑（第 8.3 節）。所以文件一律不提 `--installto` 的用法，只在 README 警告。【主控決定】
- **換到一半，程式打不開。** 換版本中途關機、當機、被防毒軟體擋，下次打開不是舊版就是新版，不能兩個都打不開。真的打不開時，重新跑一次 `Setup.exe` 就好，資料都在。
- **搶焦點。** Desk Notifier 整天常駐。檢查、下載、失敗、背景換版本，都不能跳出視窗、確認框或系統通知。換版本用 Velopack 的 `silent` 模式，不顯示進度視窗。
- **使用者正在用的時候突然關掉。** 換版本只在兩個時候：使用者自己按「重新啟動並更新」，或程式本來就要啟動的時候（開機、從開始功能表打開、按「重新啟動」）。
- **裝了不是維護者發的東西。** GitHub 帳號被盜、檔案被換掉、拿舊的合法主程式索引來騙，都不能讓主程式換上去。
- **拖慢啟動。** 啟動時不等網路。沒有新版時，啟動多花的時間不超過 150 毫秒。【已決定，使用者 2026-12-08：E10 量到 139 到 145 毫秒，上限從 100 毫秒放寬，實作後用真的 Desk Notifier 再量】
- **一直重試。** 檔案壞了或換版本一直失敗時，不能每次開機都再試一次。
- **用掉同公司其他人的 GitHub 額度。** 不呼叫 GitHub REST API（主設計第 4 節）。

## 5. 限制

- **安全**：主程式讀得到所有密碼。下載的東西只信維護者私鑰的簽章，GitHub 只負責搬檔案（主設計第 9 節、插件更新設計第 5 節）。
- **公開的 repo**：程式、文件、主程式索引、Release 說明、`CHANGELOG.md` 都不能有公司名稱、內部主機和帳號。範例一律用 `example.com` 和 `OWNER`。
- **第三方套件**：Velopack 只放進 `DeskNotifier.App`（畫面和啟動）。`DeskKit.Core` 照 DeskKit 的規定不能有套件，`DeskNotifier.Core`（通知和插件的規則）也不加，這樣主程式索引的檢查不綁 Velopack。
- **不需要系統管理員**：主設計第 11 節。
- **私鑰不進 GitHub Actions**：主設計第 9 節。所以簽章一定在維護者電腦。
- **效能**：啟動流程 `AppServices.Start`（程式啟動時整理插件資料夾、載入插件、記下結果）不加網路動作。
- **時間**：計時一律透過 `TimeProvider`，測試才能控制。

## 6. 考慮過的做法，和動手前要先過的實驗

### 6.1 做法

| 做法 | 取捨 |
|---|---|
| A. Velopack 負責安裝和換版本，找新版、驗章、下載沿用插件更新設計，用自訂來源 `IUpdateSource` 接起來（**採用**，決定 1） | 最難寫對的「換掉正在跑的程式」交給成熟的工具。安全模型和插件一樣，只有一把私鑰、一套驗章程式。代價是多一個第三方套件，維護者電腦要裝 `vpk` |
| B. Inno Setup 安裝檔，主程式下載新的安裝檔來跑 | 每次整包約 50 MB。原地覆蓋，斷電可能壞掉。下載的是一個會被啟動的程式，驗章錯一步就是遠端跑任意程式 |
| C. 全部自己寫：zip 加一支小更新程式 | 退版最簡單。但安裝、解除安裝、捷徑、「應用程式與功能」、小啟動檔自己的更新全部要自己寫和測 |
| D. 不做安裝檔，繼續給 zip，只做「有新版」提示 | 沒解決第 1 節的問題 |

為什麼 A 的驗章不靠 Velopack：Velopack 文件只寫了檢查大小和雜湊，沒寫會用開發者自己的公鑰驗章（研究報告第 2.1 節）。雜湊是從同一個 GitHub Release 抓來的，帳號被盜時擋不住。所以「檔案是維護者發的」完全靠主程式索引的簽章，Velopack 只負責把驗過的檔案換上去。

### 6.2 動手前的實驗

正式做之前，先寫一支最小的測試程式跑一次。測試程式用自己的 `packId`（例如 `DeskNotifierSpike`）和自己的資料資料夾，不碰 `%LOCALAPPDATA%\DeskNotifier`，不碰真的開機啟動和通知登記。在 Windows 沙箱或另一個 Windows 帳號裡跑。

| 編號 | 要確認的事 | 怎麼做 | 過關的條件 |
|---|---|---|---|
| E1 | 自訂來源接得起來 | 打兩版（1.0.0、1.0.1）。`IUpdateSource` 的 `GetReleaseFeed` 回傳自己組的 full 和 delta，`DownloadReleaseEntry` 從本機資料夾複製檔案，不連網路 | `CheckForUpdatesAsync`、`DownloadUpdatesAsync` 成功，`UpdatePendingRestart` 是 1.0.1 |
| E2 | Velopack 對雜湊的要求 | 同 E1，分四次：SHA1 和大寫的 SHA256 都給、只給大寫的 SHA256（SHA1 空字串）、給小寫的 SHA256、故意給錯的 SHA256 | 預期的答案（照 Velopack `develop` 的原始碼，見第 10.2 節）：只給大寫的 SHA256 就夠。小寫的 SHA256 會被當成不對。SHA1 只在 SHA256 是空的時候才比，不分大小寫。給錯的 SHA256 時丟 `ChecksumFailedException`，沒有換版本 |
| E3 | 背景換版本、參數保留 | 程式開著時呼叫 `WaitExitThenApplyUpdates(silent: true, restart: true, restartArgs: ["--background", "--x", "a b"])`，再自己結束 | 沒有任何視窗，新版啟動時拿到的參數一模一樣。記下從結束到新版啟動花幾秒 |
| E4 | 安裝和解除安裝的位置 | `Setup.exe` 安裝。在「資料資料夾」放一個標記檔。解除安裝 | 程式裝在 `%LOCALAPPDATA%\{packId}`。解除安裝後安裝資料夾不見，資料資料夾和標記檔都在 |
| E5 | 解除安裝 hook 清 registry | `OnBeforeUninstallFastCallback` 裡刪掉測試用的 `Run` 值和通知登記 | 解除安裝後 registry 裡找不到這兩處。hook 不到 30 秒，沒有任何視窗 |
| E6 | 換到一半中斷 | 換版本時，在不同的時間點從工作管理員結束 `Update.exe`，至少 20 次 | 每一次都能從開始功能表打開，開起來的是舊版或新版 |
| E7 | 通知登記的路徑 | 先從解壓縮的位置啟動一次，再從安裝版啟動。看 `HKCU\Software\Classes\CLSID\{...}` 記的 exe 路徑 | 知道 `Avalonia.Labs.Notifications` 會不會每次啟動都改寫路徑（決定第 14.3 節用哪個做法） |
| E8 | 打包排除 `.pdb`、大小 | 用真的 Desk Notifier 0.5.0 跑 `vpk pack` | 套件裡沒有 `.pdb`。full 套件不超過 60 MB |
| E9 | delta 多大、怎麼產生 | 改一行字打 0.5.1，`vpk pack` 前把 0.5.0 的 full 套件放進輸出資料夾 | 有產生 delta。記下大小，以及 `vpk` 需要上一版的哪些檔案 |
| E10 | 啟動多花的時間 | 量 `VelopackApp.Build().Run()` 加讀 `UpdatePendingRestart` 的時間，20 次取中位數 | 不超過 50 毫秒 |
| E11 | 下載資料夾的 DLL | 在 `Setup.exe` 旁邊放一個 0 位元組、名稱是 `version.dll` 的檔案，再用 `Setup.exe` 安裝。`Setup.exe` 載入這個檔案的話會失敗，裝不起來 | 裝得起來，代表沒有載入 `Setup.exe` 旁邊的 DLL |
| E12 | 能不能關掉或限制 `--installto` | 查 `vpk pack` 和 `Setup.exe` 當時版本的所有參數。有看起來相關的，打一個測試安裝檔，用 `--installto` 指到一個放了標記檔的資料夾 | 有辦法關掉、或限制成只能裝到空的資料夾：發布指令一定加上，標記檔還在。沒有辦法：照第 8.3 節，只在 README 警告【主控決定】 |
| P1 | portable 版解壓縮後就能用 | 把 `Portable.zip` 解壓縮到一個新資料夾，點裡面的小啟動檔 | 開得起來，`IsPortable` 是 true。開始功能表、「應用程式與功能」、registry 都沒有多東西 |
| P2 | portable 版背景換版本、參數保留 | 同 E3，換 portable 資料夾裡的那一份 | 和 E3 一樣。`packages` 放在 portable 資料夾裡 |
| P3 | portable 版換到一半中斷 | 同 E6，從 portable 資料夾的小啟動檔打開 | 和 E6 一樣 |
| P4 | 安裝版和 portable 版同時存在 | portable 版是 1.0.1 時用 `Setup.exe` 裝 1.0.0。portable 版換一次版本，再解除安裝安裝版 | 安裝版還是 1.0.0，開始功能表的捷徑指到安裝版。解除安裝後 portable 版照樣打得開 |
| P5 | portable 版刪掉資料夾後留下什麼 | portable 版寫入開機啟動和通知登記，再刪掉整個資料夾 | 只記錄，決定第 15.1 節 README 要寫什麼 |

- P1 到 P5 是決定同時提供 portable 版（2026-12-08）之後加的。
- E1 到 E12、P1 到 P5 在 2026-12-08 都跑過。使用者沒有系統管理員權限，開不了 Windows 沙箱，實際在使用者自己的帳號跑，跑完清掉留下的東西。結果寫在 `docs/stage4-installer-probe.md`。
- E10 沒過。使用者 2026-12-08 決定接受，第 4 節的上限改成 150 毫秒，實作後用真的 Desk Notifier 再量（第 25 節第 36 條）。
- E12 是【主控決定】加的，結果只決定發布指令多不多加一個參數，不擋動手。
- E1、E3、E4、E6 是必要條件。任何一個不過就停下來，回報使用者。退路是研究報告的方案 C（zip 加自己寫的小更新程式）。【已決定，決定 1 的「試不過再改」】
- E2 的結果和預期不一樣（例如一定要 SHA1）：主程式索引的 `sha1` 照樣轉交。照預期的話，`sha1` 欄位拿掉。不影響安全，因為 SHA256 照樣由主程式自己比。
- E5 不過：解除安裝不清 registry，README 寫手動清的 PowerShell 指令。只能抄 `docs/stage2-acceptance.md` 第 217 到 238 行（開機啟動、工作管理員的開關、點通知的登記、`AppUserModelId`）。第 244 行刪的是 Windows「通知」設定裡的開關，第 15 節決定保留，不能抄。第 211 行開始那段刪的是認證管理員裡的密碼，也不能抄。
- E7 看結果選第 14.3 節的做法。
- E8 的 `.pdb`：`vpk pack` 的 `--exclude` 預設就是 `.*\.pdb`（[vpk pack 說明](https://github.com/velopack/velopack.docs/blob/master/docs/reference/cli/content/vpk-windows.mdx)、[Packaging Overview](https://github.com/velopack/velopack.docs/blob/master/docs/packaging/overview.mdx)）。實驗只確認一次。
- E11 不過：README 寫「把 `Setup.exe` 存到一個空的資料夾再點」，並向 Velopack 回報。不擋發布。
- 實驗程式和結果放在 `desk-notifier/probe`（現有放驗證小程式的資料夾），結果寫進 `docs/stage4-installer-probe.md`。

## 7. 整體怎麼運作

先講一個完整的例子。維護者修好「通知」畫面搜尋的一個問題，發 0.5.1：

1. 維護者把 `Directory.Build.props` 的 `<Version>` 從 `0.5.0` 改成 `0.5.1`，在 `CHANGELOG.md` 最上面加 `## 0.5.1 - 2026-12-20` 和一行「修正搜尋有時候找不到剛收到的通知」。
2. 維護者跑 `host-release`。指令打包、產生 `Setup.exe`、`Portable.zip`、full 和 delta 套件、主程式索引，用私鑰簽章，印出要跑的 git 和 `gh` 指令。
3. 維護者打標籤 `v0.5.1`、推上去，用印出來的指令建一個 Release 草稿。GitHub Actions 跑檢查和測試。
4. Actions 過了，維護者把草稿改成正式。
5. 同事的 Desk Notifier 當天檢查一次，抓到新的主程式索引，驗過簽章，發現 0.5.1。背景下載 delta 套件，約 3 MB【估計】。
6. 下載好之後，「設定」的「版本」區塊寫「新版 0.5.1 已經下載好，重新啟動後更新」。主視窗上方出現同一句和「重新啟動並更新」。常駐圖示選單多一項「重新啟動並更新到 0.5.1」。
7. 同事沒理它。隔天早上開機，Desk Notifier 開機啟動時先備份資料檔，把程式換成 0.5.1，幾秒後常駐圖示出現。整個過程沒有視窗。

### 檢查和下載

```
主程式(背景)              GitHub(desk-notifier)            資料資料夾                 Velopack
  | 啟動後2分鐘、每天、醒來    |                               |                          |
  |-- GET latest/download/host-index.json ---->|              |                          |
  |-- GET download/v0.5.1/host-index.json.sig ->|              |                          |
  | 驗章，檢查 source、serial、tag、version                   |                          |
  | 存索引，更新 host-update.json --------------------------->|                          |
  | 比目前版本新、自動下載開著：記下載工作 ------------------->|                          |
  |-- CheckForUpdatesAsync(自訂來源) ---------------------------------------------------->|
  |<-- GetReleaseFeed：照存好的索引回傳 full、delta，不連網路 ------------------------------|
  |-- DownloadUpdatesAsync -------------------------------------------------------------->|
  |<-- DownloadReleaseEntry(delta) -------------------------------------------------------|
  |-- GET download/v0.5.1/DeskNotifierApp-0.5.1-delta.nupkg -->|  寫 host-downloads/*.part|
  | 比對大小和 SHA-256，改名，複製到 Velopack 給的路徑 -------------------------------------->|
  |<-- Velopack 自己再比一次雜湊，組回完整版，UpdatePendingRestart = 0.5.1 -----------------|
  | 拿掉下載工作，通知畫面「已經下載好」                                                    |
```

### 換版本

```
使用者/Windows            Program.Main(舊版)                  資料資料夾           Update.exe
  | 按「重新啟動並更新」       |                                   |                     |
  |------------------------->| 照「結束」的流程關掉畫面和插件      |                     |
  |                          | 放掉 SingleInstance                |                     |
  |                          | 備份資料檔 ------------------------>| backups/before-0.5.1|
  |                          | WaitExitThenApplyUpdates(silent) ------------------------>|
  |                          | 結束                                                     |
  |                          |                                   |  換掉 current，啟動新版
  |<-------------------------------------------------- 新版開起來，打開視窗 ----------|

  | 開機（--background）     |                                   |                     |
  |------------------------->| 拿到 SingleInstance，發現有下載好的新版                    |
  |                          | 備份資料檔 ------------------------>|                     |
  |                          | WaitExitThenApplyUpdates(silent, 原本的參數) -------------->|
  |                          | 結束（還沒建立畫面）                                       |
  |                          |                                   |  換掉 current，用 --background 啟動新版
```

## 8. 資料夾

### 8.1 packId

- `packId` 是 `DeskNotifierApp`。【已決定，決定 2】
- 原因：Velopack 裝在 `%LocalAppData%\{packId}`，解除安裝時刪掉整個資料夾，安裝時也會整個取代（[Uninstalling](https://docs.velopack.io/integrating/uninstalling)、[Overview](https://docs.velopack.io/integrating/overview)）。取 `DeskNotifier` 的話，就是現在的資料資料夾，解除安裝會刪掉設定、通知和插件。
- 「應用程式與功能」和捷徑顯示的名稱用 `--packTitle "Desk Notifier"`，使用者看不到 `DeskNotifierApp`。
- `packId` 以後不能改。改了 Velopack 會當成另一個程式，舊的那一份不會更新。發布指令把 `DeskNotifierApp` 寫死，不收參數。

### 8.2 兩個資料夾

```
%LOCALAPPDATA%\
  DeskNotifier\                      ← 資料資料夾，現有的，位置不變，我們的程式安裝和更新時都不碰
    settings.json                     設定，加一個「自動下載新版」
    notifications.dat                 通知清單（加密）
    contents\                         子專案 2「閱讀內文」加的：每則通知的內文，一則一個加密檔
    plugins.json                      已安裝的插件紀錄
    checkpoints\                      每組連線「上次看到哪裡」
    plugins\                          插件
    logs\
    downloads\                        插件更新設計加的。只放插件檔，主程式的更新檔不放這裡
    plugin-index.json(.sig)           插件更新設計加的
    plugin-updates.json               插件更新設計加的
    host-index.json(.sig)             這次加：最後一份驗過簽章的主程式索引
    host-update.json                  這次加：看過最大的 serial、下載工作、換版本的紀錄
    host-downloads\                   這次加：下載中和下載好、還沒交給 Velopack 的主程式更新檔
    backups\before-0.5.1\             這次加：換到 0.5.1 之前的資料檔，只留一份
  DeskNotifierApp\                   ← 安裝資料夾，Velopack 管，解除安裝時整個刪掉
    DeskNotifier.exe                  Velopack 的小啟動檔，開始功能表的捷徑指它
    Update.exe                        Velopack 換版本的程式
    current\DeskNotifier.exe          真正的主程式
    packages\                         下載好的更新套件
```

- 資料資料夾的位置和 `AppFolders.InstanceName` 的規則都不變。認證管理員裡的密碼名稱照 `InstanceName`，所以裝了安裝版之後密碼還在。
- 程式不在 `current` 裡存任何東西。Velopack 更新時只換 `current`，放在裡面的東西會不見（[Overview](https://docs.velopack.io/integrating/overview)）。現在的程式也沒有寫進程式資料夾的東西。
- 安裝資料夾在 `%LOCALAPPDATA%`，只有同一個 Windows 帳號寫得進去。這符合 `deskkit/SECURITY.md` 第 49 行「程式不能裝在別人能寫入的資料夾」。
- 主程式的更新檔放自己的 `host-downloads\`，不放插件用的 `downloads\`。插件更新設計第 13 節規定：啟動時刪掉 `downloads\` 裡沒有插件下載工作對應的檔案。主程式的檔案放進去會被那條規則刪掉。插件更新設計已經同意，不改它，主程式自己另開一個資料夾。插件的清理只看 `downloads\`，永遠不碰 `host-downloads\`。【主控決定】

### 8.3 `--installto` 和裝錯位置

`Setup.exe --installto <資料夾>` 可以換安裝位置（[Windows Overview](https://docs.velopack.io/packaging/operating-systems/windows)、[Setup.exe 說明](https://github.com/velopack/velopack.docs/blob/master/docs/reference/cli/content/setup-windows.mdx)）。

**指到已經有東西的資料夾，資料會在我們的程式跑之前被刪掉。** 協調者讀了 Velopack `develop` 分支的安裝程式（`src/bins/src/commands/install.rs`）：目標資料夾不是空的時候，安裝程式會問要不要覆蓋或修復，結束那個資料夾裡正在跑的程式，把資料夾改名移開，裝完後刪掉。所以有人跑 `Setup.exe --installto %LOCALAPPDATA%\DeskNotifier`，設定、通知、插件在 Desk Notifier 第一次啟動之前就沒了。我們的程式擋不住，當成已知的風險：【主控決定】

- 文件、Release 說明、程式的任何訊息都不提 `--installto` 的用法。
- README 只寫「點兩下 `Setup.exe` 安裝」，另外加一句警告：「不要用 `--installto` 指定已經存在的資料夾，那個資料夾裡原本的東西會被刪掉。」
- E12 查 `vpk pack` 或 `Setup.exe` 有沒有辦法關掉或限制 `--installto`。有的話，發布指令一定加上。

**指到空的資料夾或新的子資料夾**，例如 `%LOCALAPPDATA%\DeskNotifier\app`。安裝本身不會刪到資料，但之後解除安裝會刪掉整個安裝資料夾。這種情況由主程式擋：【提案】

- 安裝版每次啟動，在建立任何資料檔之前，檢查兩件事：資料資料夾不在安裝資料夾裡面，安裝資料夾也不在資料資料夾裡面。
- 不合格就不啟動，用現有的 `App.StartProblem`（只顯示原因、關掉就結束的視窗）顯示：「Desk Notifier 裝的位置包含放資料的資料夾，解除安裝時會把資料一起刪掉。請解除安裝，再用預設的位置重新安裝。」
- 安裝資料夾在資料資料夾裡面時，解除安裝只刪安裝資料夾那一層，資料資料夾的其他檔案還在。資料資料夾在安裝資料夾裡面的情況，只會發生在指到已經有東西的資料夾，那是上面講的擋不住的情況。

### 8.4 portable 版

【已決定，使用者 2026-12-08：安裝版和 portable 版都提供】

`DeskNotifierApp-win-Portable.zip` 解壓縮後的樣子（`docs/stage4-installer-probe.md` 的 P1）：

```
<使用者選的資料夾>\                  ← portable 資料夾
  .portable                           Velopack 用來認出 portable 版的空檔
  Desk Notifier.exe                   Velopack 的小啟動檔，名稱是 --packTitle
  Update.exe                          Velopack 換版本的程式
  current\DeskNotifier.exe            真正的主程式
  packages\                           下載好的更新套件，第一次更新時才建立
```

- 解壓縮和打開都不會建立開始功能表捷徑，也不會出現在「安裝的應用程式」（P1）。
- 程式裡 `UpdateManager.IsInstalled` 和 `IsPortable` 都是 true（P1）。自動更新的規則和安裝版一樣（第 10.3 節）。背景換版本、換到一半中斷都和安裝版一樣過關（P2、P3）。
- portable 版第一次更新一定下載 full 套件（約 50 MB）。`Portable.zip` 裡沒有 full 套件，`packages` 是空的，Velopack 沒有底可以組 delta。第一次更新後 `packages` 留著新版的 full 套件，之後就和安裝版一樣用 delta（2026-12-08 實測）。安裝版裝好時 `packages` 裡就有 full 套件，第一次更新就能用 delta（依 E2 的 log 和 Velopack 原始碼的註解，驗收第 25 節第 37 條確認）。
- 資料資料夾照舊是 `%LOCALAPPDATA%\DeskNotifier`，不放進 portable 資料夾。【已決定，使用者 2026-12-08】原因有兩個：
  - 安裝版、portable 版、現在的解壓縮版讀同一份資料，換來換去都不用重新設定。
  - 密碼存在 Windows 認證管理員，帶著 portable 資料夾換到別台電腦也帶不走密碼。
- 同一台電腦同時有安裝版和 portable 版：兩邊的程式檔互不影響，各自換版本，解除安裝安裝版也不會動到 portable 資料夾（P4）。兩邊讀同一個資料資料夾、用同一個 `InstanceName`，所以同時只會開著一份。開機啟動和點通知叫起的，是最後一次打開的那一份（第 14.2 節、E7）。
- 放的位置：README 寫「解壓縮到自己的使用者資料夾裡，例如 `%LOCALAPPDATA%` 或「文件」底下，不要放在共用資料夾、網路磁碟或隨身碟」。原因是 `deskkit/SECURITY.md`「裝在別人能寫入的資料夾的程式」那一條：別人能換掉程式檔，或在旁邊放會被載入的 DLL。程式不檢查資料夾的權限。【已決定，使用者 2026-12-08】
- portable 資料夾沒有寫入權限時，更新會怎樣【未驗證】。Velopack 的 log 會記「Root directory ... writable: true, Using root packages directory」，看起來寫不進去時會改放別的地方，沒有測。
- 移除：沒有解除安裝，刪掉整個 portable 資料夾。解除安裝 hook 不會跑，開機啟動和通知登記會留著（第 15.1 節）。

## 9. 主程式索引的格式

欄位規則沿用插件更新設計第 10 節，下面只寫不一樣的地方。macOS 有自己的一份 `host-index-macos.json`，看[macOS 版的設計](2026-12-27-macos-design.md#安裝更新和發布)。主程式寫死三個網址的樣子：

```text
主程式索引：https://github.com/OWNER/desk-notifier/releases/latest/download/host-index.json
簽章：      https://github.com/OWNER/desk-notifier/releases/download/{tag}/host-index.json.sig
套件：      https://github.com/OWNER/desk-notifier/releases/download/{tag}/{file}
```

- `desk-notifier` 會公開，這是使用者既定的規則，同事才能不登入就下載安裝檔和更新。【主控決定】
- `OWNER` 等 repo 推上 GitHub 時填，和插件更新設計第 10 節一樣。第 12.1 節「打開下載頁」的網址和發布指令印出來的 `--repo` 也一起填。

`host-index.json`，以發布 0.5.1 為例：

```json
{
  "format": 1,
  "source": "https://github.com/OWNER/desk-notifier/releases",
  "serial": 2,
  "tag": "v0.5.1",
  "published": "2026-12-20T08:00:00Z",
  "version": "0.5.1",
  "notes": ["修正搜尋有時候找不到剛收到的通知"],
  "packages": [
    { "kind": "full", "file": "DeskNotifierApp-0.5.1-full.nupkg", "size": 47219000, "sha256": "…", "sha1": "…" },
    { "kind": "delta", "from": "0.5.0", "file": "DeskNotifierApp-0.5.1-delta.nupkg", "size": 3120000, "sha256": "…", "sha1": "…" }
  ],
  "setup": { "file": "DeskNotifierApp-win-Setup.exe", "size": 52000000, "sha256": "…" },
  "portable": { "file": "DeskNotifierApp-win-Portable.zip", "size": 49500000, "sha256": "…" }
}
```

（數字是示意。檔名照 `vpk` 產生的，E8 確認後再定。）

| 欄位 | 意思 | 主程式怎麼檢查 |
|---|---|---|
| `format` | 格式版本，現在是 1 | 不是 1 就不用，顯示第 12.5 節的「格式比較新」 |
| `source` | 這份索引是給哪個 Releases 用的 | 要和主程式自己組網址用的一模一樣。插件索引的 `source` 是 `desk-notifier-plugins`，所以兩份不能互相冒充 |
| `serial` | 主程式發布的流水號，每次加一 | 正整數。比記住的最大值小就不用，只寫 log。和插件索引的 `serial` 各算各的 |
| `tag` | 這次 Release 的標籤 | 一定要等於 `v` 加 `version` |
| `published` | 發布時間 | 只給人看 |
| `version` | 主程式版本 | 三段的版本號 |
| `notes` | 這一版改了什麼，一行一件事 | 可以沒有。最多 20 行，每行經過 `DisplayText.Clean`（拿掉控制字元和改變文字方向的字元，限制長度），最長 200 字 |
| `packages` | 更新套件，一個 full，最多一個 delta | `kind` 只能是 `full` 或 `delta`。一定要有 full |
| `from` | delta 是從哪一版改過來的 | 只有 delta 有。三段的版本號 |
| `file` | Release 裡的檔名 | 只能有英文、數字、`.`、`_`、`-`，以 `.nupkg` 結尾，最長 100 字 |
| `size` | byte 數 | 1 byte 到 300 MB |
| `sha256` | SHA-256 | 64 個小寫十六進位字 |
| `sha1` | SHA-1，只轉交給 Velopack | 40 個小寫十六進位字。主程式自己不靠它驗證。Velopack 只在 SHA256 是空的時候才用它，E2 照預期的話就拿掉 |
| `setup` | 第一次安裝用的 `Setup.exe` | 主程式不下載。讓 README 和 Release 說明有一個簽過章的 SHA-256 可以對 |
| `portable` | portable 版的 `Portable.zip` | 和 `setup` 一樣，主程式不下載，只給人對 SHA-256。【已決定，使用者 2026-12-08】 |

- 主程式記住看過最大的 `serial`。`version` 比目前的主程式新才算有新版。兩個都只往上走，擋得住拿舊的合法索引騙主程式（研究報告第 4.3 節）。
- 索引只放 `tag` 和檔名，主程式自己組網址。就算索引被換掉，主程式也只去同一個 repo 的 Releases 抓。
- 整份最大 64 KB。簽章檔最大 1 KB。簽章格式、演算法、公鑰清單、換鑰都和插件索引一樣（插件更新設計第 11 節）。
- 認不得的欄位略過。要改既有欄位的意思才升 `format`。升了之後舊版主程式全部收不到自動更新，只能手動下載 `Setup.exe`，所以發布指令預設不准升。
- 共同的檢查（`format`、`source`、`serial`、`tag`、檔名、大小、雜湊的格式）和插件索引抽成同一個小元件，放 `DeskNotifier.Core`。兩份索引各自加自己的欄位。研究報告第 8.5 節。

## 10. 接上 Velopack

### 10.1 啟動時

`Program.Main` 第一行加 Velopack，照官方規定只呼叫一次（[Overview](https://docs.velopack.io/integrating/overview)）：

```csharp
VelopackApp.Build()
    .SetAutoApplyOnStartup(false)
    .OnBeforeUninstallFastCallback(_ => Uninstall.CleanUp())
    .Run();
```

- `SetAutoApplyOnStartup(false)`：關掉 Velopack 自己的「下次啟動自動換」。改由 `Program.Main` 自己決定（第 11.4 節），原因有三個：
  - 要先拿到 `SingleInstance`，確定沒有另一份在跑才換。`Update.exe` 會結束 `current` 裡所有的程式（[Windows Overview](https://docs.velopack.io/packaging/operating-systems/windows)），另一份開著時直接換會把它關掉。
  - 要先備份資料檔。
  - 要確定換完後重開時帶原本的參數，例如開機啟動的 `--background`。
- 安裝、更新、解除安裝時，Velopack 會帶特殊參數叫起程式，`Run()` 跑完 hook 就結束程式，不會往下走到畫面（[Hooks](https://github.com/velopack/velopack.docs/blob/master/docs/integrating/hooks.mdx)）：
  - 安裝：`--veloapp-install`，30 秒內要結束。
  - 換版本前：用舊版帶 `--veloapp-obsolete` 叫一次，15 秒內要結束。
  - 換版本後：用新版帶 `--veloapp-updated` 叫一次，15 秒內要結束。
  - 解除安裝：`--veloapp-uninstall`，30 秒內要結束。
  - 我們只接解除安裝的 hook。另外三種沒有要做的事，`Run()` 自己處理完就結束。這幾次叫起來都不會碰到 `SingleInstance`、畫面和資料檔，因為 `Run()` 在 `Main` 第一行，在那之前就結束了。
- Velopack 的 log 接到現有的 `FileLog`（寫 log 的元件），來源寫「更新」。【提案】

### 10.2 自訂來源

`DeskNotifier.App` 加一個 `IUpdateSource` 的實作，下面叫「主程式更新來源」。兩個方法（[IUpdateSource](https://docs.velopack.io/reference/cs/Velopack.Sources/IUpdateSource)），現在的版本兩個方法收的 logger 型別都是 `IVelopackLogger`：

- **`GetReleaseFeed`**：不連網路。讀資料資料夾裡已經驗過簽章的 `host-index.json`，轉成 Velopack 的 `VelopackAsset` 清單。
  - `PackageId` 是 `DeskNotifierApp`，`Version`、`FileName`、`Size` 照索引填。
  - `SHA256` 要轉成大寫再交給 Velopack。索引裡照第 9 節存小寫。原因：協調者讀了 Velopack `develop` 的原始碼，Velopack 自己算雜湊時用 `BitConverter.ToString(...).Replace("-", "")`，出來是大寫（`IoUtil.CalculateFileSHA1AndSHA256Async`），比對時用 `StringComparison.Ordinal`，分大小寫（`UpdateManager.VerifyPackageChecksumAsync`）。直接交小寫的值，每一個套件都會被當成不對。
  - `SHA1` 在 Velopack 裡只在 `SHA256` 是空的時候才比，不分大小寫。我們一定給 `SHA256`，所以 `SHA1` 可以不給，E2 確認。
  - full 一定放。delta 只在 `from` 等於「`packages` 裡最新的 full 版本」時才放。原因：Velopack 組 delta 時，拿 `packages` 裡最新的 full 套件當底（原始碼裡的 `latestLocalFull`），而且要求 delta 的版本等於最新版。`DownloadUpdatesAsync` 最後會呼叫 `CleanPackagesExcept`，只留最新的套件。2026-12-08 實測確認：`packages` 裡有上一版的 full 套件時用 delta，沒有時只下載 full（`docs/stage4-installer-probe.md` 的 E1）。
  - 例子：正在跑 0.5.0，0.5.1 已經下載好、還沒換，`packages` 裡最新的 full 是 0.5.1。這時候抓到 0.5.2，delta 是從 0.5.1 來的，`from` 等於 0.5.1，就放 delta，下載幾 MB 就好。如果 delta 是從 0.5.0 來的，或 `packages` 裡沒有 full，就只放 full。
  - 讀 `packages` 裡最新的 full 版本用 Velopack 給的方式（例如 `UpdateManager` 的 locator），不自己掃檔名。名稱等動手時照當時的 API。
  - 沒有驗過的索引時回傳空的清單。
- **`DownloadReleaseEntry`**：照 `FileName` 找索引裡的那一筆，用插件更新設計第 12 節的下載元件下載到 `host-downloads/{file}.part`，續傳、比大小和 SHA-256 都在這裡做。對了改名成 `host-downloads/{file}`，再複製到 Velopack 給的 `localFile`。
  - 索引裡找不到那個檔名就丟例外，不下載。
  - 下載的進度回報給畫面（第 12.1 節），同時換算成 0–100 交給 Velopack 的 `progress`。
- Velopack 拿到檔案後自己再比一次雜湊，比的值也是從簽過章的索引來的。
- `host-downloads\` 的清理只由主程式更新自己做：啟動時刪掉 `host-downloads\` 裡沒有對應下載工作（記在 `host-update.json`）的檔案，包含 `.part`。插件的清理不碰這個資料夾，主程式更新的清理也不碰 `downloads\`。【主控決定】

`UpdateManager` 建立一次，整個程式共用，用上面的來源。`IsInstalled` 是 false（例如解壓縮版、從 `bin` 跑的）時，主程式更新的功能全部不開，「版本」區塊顯示第 12.1 節的「不是安裝版」。

### 10.3 哪一份會更新

- 只有「安裝版或 portable 版，而且用預設資料資料夾」的那一份會檢查、下載、換版本。兩種都是 `IsInstalled` 為 true，程式不用分開處理（第 8.4 節）。
- 帶 `--data-folder` 的那一份不檢查也不換，「版本」區塊顯示「這一份不是安裝版，不會自動更新」。原因：同一個安裝資料夾同時開了兩份時，換版本會把另一份關掉。
- 帶 `--host-releases`（第 18.6 節）時例外：驗收要在用預設資料資料夾的環境測，所以這個參數只換網址，不影響上面的規則。

## 11. 什麼時候檢查、下載、換版本

### 11.1 檢查

照插件更新設計第 9 節的排程，同一個時間點兩份索引一起抓：

| 時機 | 做什麼 |
|---|---|
| 程式啟動 | 不馬上抓。啟動後 2 分鐘才看要不要抓 |
| 每天一次 | 距離上次嘗試超過 24 小時就抓 |
| 電腦醒來或網路恢復 | 距離上次成功超過 24 小時就抓 |
| 「版本」區塊按「檢查更新」 | 一定抓主程式索引，不抓插件索引 |
| 新版第一次啟動 | 啟動完成後馬上在背景抓一次插件索引，不等 2 分鐘。之前「需要更新主程式才能安裝」的插件，這時候就能裝了（研究報告第 5.5 節）【提案】 |

- 主程式索引上次嘗試和成功的時間存在 `host-update.json`，和插件索引分開記。兩份失敗互不影響。
- 「打開『插件』畫面時 10 分鐘內抓過就不再抓」只管插件索引。打開「設定」畫面不另外抓。【提案】
- 怎麼知道是「新版第一次啟動」：`host-update.json` 記上一次啟動的主程式版本，和目前的不一樣就是。

### 11.2 自動下載

「設定」的「版本」區塊有一個勾選「自動下載新版」，預設打開。【已決定，決定 3】

| 「自動下載新版」 | 抓到新版時 |
|---|---|
| 打開 | 馬上記一筆下載工作，背景下載。使用者按「檢查更新」抓到的新版例外，先問過，見 12.1 節 |
| 關掉 | 只在三個地方提示有新版。按「下載並更新」才記下載工作 |

- 下載工作只有一筆。工作的格式和存法照插件更新設計第 13、14 節，存在 `host-update.json`。
- 已經有下載工作，又抓到更新的版本：改成下載最新的，丟掉舊的 `.part`。
- 已經下載好 0.5.1、等著換，又抓到 0.5.2：「自動下載新版」打開時接著下載 0.5.2，下載好之前畫面照樣寫 0.5.1 已經下載好。關掉時「版本」區塊改成「有新版 0.5.2」和「下載並更新」，已經下載好的 0.5.1 照樣會在下次啟動換上。
- 下載中把「自動下載新版」關掉：這一次照樣下載完。只影響之後抓到的新版。【提案】
- 「自動下載新版」存在 `settings.json`，不在匯出匯入裡，和「所有通知」收合的狀態一樣只記在這台電腦。【提案】

下載工作一次做這幾步：

1. 拿目前存的、驗過的主程式索引對一次。版本不比目前的新就丟掉工作。
2. `UpdatePendingRestart` 已經是同版或更新的版本：丟掉工作。
3. 呼叫 `CheckForUpdatesAsync` 和 `DownloadUpdatesAsync`。下載在 `DownloadReleaseEntry` 裡做（第 10.2 節）。
4. 成功：刪掉 `host-downloads` 裡的檔案，拿掉工作，通知畫面。

### 11.3 失敗和重試

照插件更新設計第 13 節「連續失敗 3 次」的規則，一字不改：

- 網路失敗（連不上、30 秒沒有進度、整次逾時）不算次數。
- 一般失敗（HTTP 錯誤、大小或雜湊不對、Velopack 丟例外、寫不進硬碟）只有自動再試時算次數，到 3 次停止自動再試，等使用者按「再試一次」。
- 自動再試的時機是啟動後 2 分鐘、電腦醒來、網路恢復。
- 主程式的套件比插件大，逾時不一樣：整次 30 分鐘，30 秒沒收到資料就停。續傳之後重新計時。【提案】
- 「自動下載新版」打開時，自動建立的工作也算「使用者按的」第一次嘗試，第一次的一般失敗不算次數。

### 11.4 換版本

兩條路，都在 `Program.Main` 裡、畫面和插件都已經關掉（或還沒建立）的時候做：

**A. 使用者按「重新啟動並更新」**（「版本」區塊、主視窗上方橫條、常駐圖示選單三個地方同一個動作）

1. `ExitChoice`（記住關掉後要做什麼）加第三種狀態「更新」。和現有的「重新啟動」「結束」一樣，誰先按誰算。
2. 走「結束」的流程：`AppServices.DisposeAsync` 存好通知、停插件（最多 10 秒）、收掉常駐圖示。
3. `Program.Main` 放掉 `SingleInstance` 之後，在現在 `StartAgain` 的位置做第 13 節的備份。
4. 呼叫 `WaitExitThenApplyUpdates(pending, silent: true, restart: true, restartArgs: RestartArguments(args))`。方法的樣子是 `WaitExitThenApplyUpdates(VelopackAsset? toApply, bool silent = false, bool restart = true, string[]? restartArgs = null)`，參數用名稱傳，不靠順序。`RestartArguments` 是現有的函式，會拿掉 `--background` 和 `-Embedding`，所以新版會打開視窗。
5. 結束。官方文件寫 60 秒內沒結束的程式會被強制結束，我們這時候已經關好了（[Overview](https://docs.velopack.io/integrating/overview)、[UpdateManager](https://docs.velopack.io/reference/cs/Velopack/UpdateManager)）。

**B. 下次啟動時**

1. `Program.Main` 拿到 `SingleInstance` 之後、建立畫面之前，看 `UpdatePendingRestart`。
2. 有下載好的新版，而且這次不是點舊通知叫起來的（沒有 `-Embedding`），就照 A 的第 3–5 步：備份、`WaitExitThenApplyUpdates`、結束。`restartArgs` 用這次原本的參數（拿掉 `--after` 和它的值），所以開機啟動換完還是 `--background`，不開視窗。
3. 點舊通知叫起來的那一次不換，照常處理點擊。下一次啟動再換。原因：換版本會丟掉那次點擊。

補充：

- 插件「重新啟動」也是一次啟動，有下載好的新版時一樣會換。這不算意外，因為下載好的版本本來就排定下次啟動換。【提案】
- 「自動下載新版」關掉時，下載好的版本也是使用者按「下載並更新」才有的，所以下次啟動照換。
- 換版本前在 `host-update.json` 記下「正在換到 0.5.1」。下次啟動時：
  - 目前的版本是 0.5.1：換成功，清掉紀錄。
  - 還是舊版：Velopack 沒換成功。算一次一般失敗，照第 11.3 節的 3 次規則。到 3 次就不再自動換，「版本」區塊顯示「上次更新沒有完成：新版換不上去，詳細內容在 log」和「再試一次」。按「再試一次」等於按「重新啟動並更新」。這條擋的是「每次開機都換一次、每次都失敗」。【提案】
- 換版本時沒有任何視窗，從關掉到新版出現大約幾秒【未驗證，E3 量】。從開始功能表打開、剛好遇到換版本時，使用者會多等這幾秒才看到視窗。
- 換版本只往新的版本換。Velopack 啟動時也只會往前換（[Overview](https://docs.velopack.io/integrating/overview)）。

## 12. 畫面

### 12.1 「設定」畫面的「版本」區塊

放在「設定」畫面「匯出和匯入設定」後面。最下面是插件沙箱加的「開發者」，見[插件獨立程序與沙箱的設計](2026-12-09-plugin-sandbox-design.md)。標題和現有的「匯出和匯入設定」同一個樣式（`TextBlock.subheading`）。【提案】

```
┌────────────────────────────────────────────────┐
│ 匯出和匯入設定                                  │
│ ……                                             │
│                                                │
│ 版本                                           │
│ 目前版本 0.5.0                                 │
│ 下載 0.5.1… 18 / 47 MB                         │
│ ▓▓▓▓▓▓▓▓░░░░░░░░░░░░                           │
│ ────────────────────────────────────────────── │
│ •  修正搜尋有時候找不到剛收到的通知             │
│ ────────────────────────────────────────────── │
│ 自動下載新版                             開 ◯─ │
└────────────────────────────────────────────────┘
```

- 第一行一定是「目前版本 0.5.0」，版本讀組件版本，只取三段。
- 按鈕在「目前版本」的右邊，狀態寫在「目前版本」下面。按鈕和「匯出設定」一樣，用沒有加 class 的 `Button`。下面的表每一列是一種狀態，「第二行」指的是狀態那一行。【使用者 2026-12-15 決定】
- 有新版時，狀態下面列出這一版的 `notes`，一條一件事，自己一段，前面一個灰色的圓點。沒寫就不顯示。版面看[新版的說明](2026-12-30-clearer-buttons-design.md)第 3 節。
- 最後一列是「自動下載新版」，用和「開機時自動啟動」一樣的開關。
- 進度條用 Avalonia Fluent 主題內建的 `ProgressBar`，不另外做樣式。主程式套件幾十 MB，慢的網路要幾分鐘，所以和插件不一樣，多一條進度條（研究報告第 5.2 節）。【提案】
- 進度最多每 100 毫秒更新一次（插件更新設計第 19 節）。

| 狀態 | 第二行的字 | 按鈕 |
|---|---|---|
| 沒有新版，沒按過「檢查更新」 | 不顯示 | 檢查更新 |
| 檢查中 | 檢查中… | 檢查更新，反灰，滑鼠移上去是「正在檢查」 |
| 按了「檢查更新」，沒有新版 | 已經是最新版 | 檢查更新 |
| 有新版，「自動下載新版」關著 | 有新版 0.5.1 | 下載並更新 |
| 等待下載 | 等待下載 0.5.1… | 沒有 |
| 下載中 | 下載 0.5.1… 18 / 47 MB，加進度條 | 沒有 |
| 交給 Velopack 組回完整版 | 準備 0.5.1… | 沒有 |
| 下載好 | 新版 0.5.1 已經下載好，重新啟動後更新 | 重新啟動並更新 |
| 失敗，還會自動再試 | 更新沒有完成：（原因）。之後會自動再試 | 再試一次 |
| 自動再試失敗 3 次，或按「再試一次」又失敗 | 上次更新沒有完成：（原因） | 再試一次 |
| 最近一次檢查失敗 | 檢查更新失敗：（原因） | 檢查更新 |
| 主程式索引的格式比較新 | 這一版沒辦法自動更新，請到 GitHub 下載新版 | 打開下載頁 |
| 不是安裝版，或帶了 `--data-folder` | 這一份不是安裝版，不會自動更新 | 沒有，「自動下載新版」也不顯示 |

- 「已經是最新版」換到別的畫面再回來就消失，和插件的「都是最新版」一樣。
- 「檢查更新失敗」在下一次檢查成功後消失。背景每天一次的檢查成功時不顯示任何字。
- 「打開下載頁」用預設的瀏覽器打開 `https://github.com/OWNER/desk-notifier/releases/latest`，走現有的 `OpenBrowser`（只開 `https` 網址）。
- 「下載並更新」「再試一次」不跳確認視窗，理由和插件的「更新」一樣：索引有維護者的簽章。
- 按「檢查更新」找到新版時，用確認視窗問「有新版 0.5.1，要下載並更新嗎？」，下面寫「下載好之後重新啟動就會更新。」和這一版的 `notes`，排法和「版本」區塊一樣，按鈕是「下載並更新」和「取消」。「自動下載新版」打開也一樣先問，只有背景的檢查會自己下載。按「取消」之後，第二行是「有新版 0.5.1」，按鈕是「下載並更新」。已經在下載、已經下載好、格式比較新的，都不問。【使用者 2026-12-15 決定】
- 這個確認視窗最高 560，說明很長時只捲說明，標題和按鈕一直看得到。〔Claude 定 12/29〕和「匯入設定」的視窗一樣。1.3.0 以前沒有上限：1.3.0 的說明在視窗裡有 39 行，1920×1080、縮放 125% 的螢幕放不下，最後幾行被切掉，按鈕貼著工作列〔查過：用 1.2.2 的程式開真的視窗量的〕。
- 「重新啟動並更新」不跳確認視窗。按了就關掉、換版本、重開，和插件的「重新啟動」一樣。
- 下載好之後又有失敗（例如 0.5.2 下載失敗），第二行寫失敗的那一句，按鈕是「再試一次」。主視窗上方的橫條和常駐圖示選單照樣寫 0.5.1 已經下載好。

### 12.2 主視窗上方的橫條

放在主視窗上方，現有「知道了」那兩條橫條的下面，用同一個 `Border.notice` 樣式。每一頁都看得到。【已決定位置，決定 4。文字是提案】

```
┌──────────────────────────────────────────────────────────────┐
│ 新版 0.5.1 已經下載好，重新啟動後更新        [重新啟動並更新] │
└──────────────────────────────────────────────────────────────┘
```

什麼時候出現：

| 情況 | 橫條 |
|---|---|
| 下載好，等重新啟動 | 新版 0.5.1 已經下載好，重新啟動後更新 ［重新啟動並更新］ |
| 「自動下載新版」關著，有新版還沒下載 | 有新版 0.5.1 ［下載並更新］ |
| 「自動下載新版」關著，按了「下載並更新」之後 | 和「版本」區塊第二行同一句和同一個按鈕，沒有進度條 |
| 「自動下載新版」打開，正在下載或失敗 | 不顯示 |
| 其他 | 不顯示 |

- 沒有「知道了」。橫條在重新啟動之前一直在，和插件畫面的「重新啟動後才會裝好」一樣。
- 自動下載打開時，下載中和失敗只在「版本」區塊看得到。使用者沒要求下載，不用一直看到下載的過程。
- 插件畫面上方的「重新啟動後才會裝好：…［重新啟動］」照舊。兩條同時出現時，按哪一個都會重新啟動，也都會換主程式（第 11.4 節）。

### 12.3 常駐圖示選單

下載好、等重新啟動時，選單多一項，放在「結束」上面：

```
打開
重新啟動並更新到 0.5.1
結束
```

- 只有「下載好」這一種狀態才出現。有新版但還沒下載時不出現，不從常駐圖示開始下載。【提案】
- 常駐圖示的圖案、數字和滑鼠移上去的說明都不變。主程式更新不算「要處理的異常」。
- `Tray.cs`（常駐圖示）現在的選單是建立時固定的兩項，要改成可以加減一項。

### 12.4 「插件」畫面的「需要更新主程式」

插件更新設計第 8.3、8.4 節的「需要更新主程式才能安裝」旁邊加一個按鈕「更新主程式」，`Button.flat.accent`。按了換到「設定」畫面，捲到「版本」區塊。【提案】

- 不是安裝版的那一份不顯示按鈕。
- 換到「設定」畫面要用 `MainViewModel` 現有的換頁方式，再把「版本」區塊捲進畫面。

### 12.5 錯誤訊息

「原因」接在「檢查更新失敗：」「更新沒有完成：」「上次更新沒有完成：」後面。網路、憑證、proxy、HTTP、轉址、簽章的那幾句照插件更新設計第 8.5 節，下面只列不一樣的：

| 發生什麼事 | 原因的文字 |
|---|---|
| 主程式索引不存在（HTTP 404） | GitHub 上找不到主程式的更新資料 |
| 套件大小或 SHA-256 不對，或 Velopack 丟 `ChecksumFailedException` | 下載的更新檔不完整或被改過，沒有使用 |
| Velopack 組回完整版失敗，其他 Velopack 的例外 | 更新檔準備不起來，詳細內容在 log |
| 寫不進硬碟（下載、複製到 Velopack） | 照現有的 `InstallErrors`（把硬碟錯誤翻成白話的元件），例如「磁碟空間不夠」 |
| 備份失敗（第 13 節） | 資料備份不了：（`InstallErrors` 的說法） |
| 換版本後還是舊版（第 11.4 節） | 新版換不上去，詳細內容在 log |

- 「主程式索引的格式比較新」不接在「檢查更新失敗：」後面，整句是「這一版沒辦法自動更新，請到 GitHub 下載新版」，見第 12.1 節。
- log 記網址、狀態碼、大小、雜湊比對結果、Velopack 的例外類型，不記下載的內容。

## 13. 換版本前備份資料

【已決定要備份，決定 5。內容是提案】

- **什麼時候**：第 11.4 節 A 和 B 的「備份」那一步。這時候畫面和插件都已經關掉或還沒開，檔案不會寫到一半。
- **備份什麼**：資料資料夾裡的 `settings.json`、`plugins.json`、`notifications.dat`，以及整個 `checkpoints` 和 `contents` 資料夾。這幾個是「舊版讀不懂新格式」時會出事的檔案。
  - `contents` 是子專案 2「閱讀內文」加的，每則通知的內文一個加密檔，檔案裡有自己的格式版本 `"v": 1`（閱讀內文設計第 9.2 節）。以後內文格式升版，舊的內文也要救得回來，所以一起備份。【主控決定】
- **不備份**：`plugins`（插件本身，主程式更新不會動）、`logs`、`downloads`、`host-downloads`、兩份索引和 `*-updates.json`（重新抓就有）。密碼在認證管理員，不受影響。
- **放哪裡**：`backups/before-0.5.1/`，資料夾名稱是要換到的版本。資料夾裡的結構和資料資料夾一樣，例如 `backups/before-0.5.1/contents/mattermost/3f9a…e1.dat`。
- **怎麼寫**：先複製到 `backups/.partial/`，全部複製完才改名成 `before-0.5.1`。複製到一半當機，下次啟動刪掉 `.partial`。
- **留幾份**：一份。新的改名成功後才刪舊的。
- **失敗時**：不換版本。原因寫進 `host-update.json`，下次打開「版本」區塊看得到「更新沒有完成：資料備份不了：磁碟空間不夠」。算一次一般失敗。程式照常用舊版啟動。路徑 A（按「重新啟動並更新」）時，用 `StartAgain` 重新打開舊版，視窗照樣出現。
- `notifications.dat` 和 `contents` 裡的檔案都是加密的，金鑰在認證管理員。備份用同一把金鑰。內文檔的加密綁著「連線 Id 和檔名」，所以還原時要放回原本的資料夾、用原本的檔名，複製回去就讀得到。

**大小和時間**【估計，沒實測】：

| 項目 | 最壞的情況 | 一般的情況 | 怎麼估的 |
|---|---|---|---|
| `notifications.dat` | 約 25 MB | 約 6 MB | 收件夾設計第 9 節實測：2000 則、每則 1000 字是 12.3 MB，兩邊都滿是 4000 則，乘兩倍。一般情況照同一節寫的約 6 MB |
| `contents` | 約 360 MB，4000 個檔 | 約 8 MB，4000 個檔 | 最壞：4000 則都有內文，每則都是 20,000 字的上限。閱讀內文設計第 9.2 節估一個檔最大約 90 KB，4000 × 90 KB。一般：假設每則內文平均 2 KB，這個平均是猜的 |
| 其他三樣 | 1 MB 以內 | 1 MB 以內 | 設定、插件紀錄、checkpoint 都是小的文字檔 |
| 複製的時間 | 約 10 秒 | 約 2 到 5 秒 | 檔案數比大小影響大。SSD 上複製一個小檔假設 0.5 到 1 毫秒，防毒軟體掃描會再慢。360 MB 用 200 MB/s 算約 2 秒 |
| 硬碟最多同時用掉 | 約 770 MB | 約 30 MB | 新的備份寫好、舊的還沒刪的那一刻，兩份同時在 |

- 開機時換版本，開機啟動會多等這段複製的時間才換。使用者看不到視窗，只是常駐圖示晚幾秒出現。
- 動手時在「4000 則、每則 20,000 字」的資料上量一次。複製超過 15 秒的話，回報使用者，再決定要不要只備份 `contents` 以外的檔案。

README 寫怎麼手動還原：

1. 從常駐圖示按「結束」。
2. 把 `%LOCALAPPDATA%\DeskNotifier\backups\before-0.5.1` 裡的所有東西，包含 `contents` 和 `checkpoints` 兩個資料夾，複製回 `%LOCALAPPDATA%\DeskNotifier`，遇到同名的檔案選「取代」。
3. 從開始功能表打開 Desk Notifier。

- 還原只有在新版把資料弄壞時才需要。還原的是舊版存的資料，要搭配新版用，不能拿來退回舊版。
- 備份之後才收到的通知，還原後會不見。插件下次會從 checkpoint 補收，補得回來多少看插件。

## 14. 從解壓縮版搬到安裝版或 portable 版

現在只有維護者用解壓縮版。README 寫的步驟：

1. 從常駐圖示按「結束」。
2. 換成安裝版：跑 `Setup.exe`。裝好後 Velopack 自動打開 Desk Notifier（[Windows Overview](https://docs.velopack.io/packaging/operating-systems/windows)）。換成 portable 版：把 `Portable.zip` 解壓縮到新的資料夾，點裡面的 `Desk Notifier.exe`。
3. 新的那一份讀同一個資料資料夾。設定、帳號、通知、插件、密碼都在。
4. 自己刪掉舊的解壓縮資料夾。

portable 版不要直接解壓縮蓋掉舊的解壓縮資料夾。舊資料夾最上層的 `DeskNotifier.exe` 是真正的主程式，蓋上去之後兩種檔案混在一起。【已決定，使用者 2026-12-08】

### 14.1 忘了先結束舊的那一份

- 舊的解壓縮版還開著時，安裝版拿不到 `SingleInstance`（`InstanceName` 一樣是 `DeskNotifier`）。現在的行為是把視窗交給舊的那一份就結束，使用者看到的還是舊版，不知道為什麼。
- 改成：安裝版或 portable 版拿不到 `SingleInstance` 時，看有沒有同名的 `DeskNotifier.exe` 在跑、而且路徑不在自己的資料夾（安裝資料夾或 portable 資料夾）裡。有的話，用 `App.StartProblem` 顯示：「另一份 Desk Notifier 還開著。請在右下角的圖示按右鍵選「結束」，再打開一次 Desk Notifier。」portable 版沒有開始功能表的捷徑，所以不寫「從開始功能表」。同一台電腦同時有安裝版和 portable 版時也會出現這句。【已決定，使用者 2026-12-08】
- 這是使用者自己點的啟動，顯示視窗不算搶焦點。
- 拿不到 `SingleInstance` 的那一刻，舊的那一份已經收到「再啟動一次」，會把自己的視窗叫出來。兩個視窗同時出現，看得懂就好，不另外處理。
- 只看路徑，不結束對方。`SingleInstance` 不是安全機制（`SingleInstance.cs` 的說明），程式不替使用者關掉別的程式。

### 14.2 開機啟動

- 不用改程式。`AppServices.StartWithWindows`（每次啟動時把開機啟動改成目前的 exe 路徑）只要開機啟動是開著的，就改寫成 `Environment.ProcessPath`，也就是 `%LOCALAPPDATA%\DeskNotifierApp\current\DeskNotifier.exe`。
- Velopack 更新只換 `current` 裡面的檔案，路徑不變。
- 不指向安裝資料夾最上層的小啟動檔。小啟動檔會不會把參數原樣轉給 `current` 裡的程式，文件沒寫【未驗證】。直接指 `current` 少一個未知數。
- portable 版一樣指 `current` 裡的程式，例如 `D:\Tools\Desk Notifier\current\DeskNotifier.exe`。使用者把 portable 資料夾搬到別的地方，下次打開時改寫成新的路徑。搬走之後、還沒打開之前登入 Windows，開機啟動會找不到程式。Windows 會不會跳錯誤視窗【未驗證】。

### 14.3 系統通知的登記

- 通知用的名稱 `AppUserModelId` 是 `InstanceName`，搬過來還是 `DeskNotifier`，Windows「通知」設定裡的開關照舊。
- 點通知叫起程式的登記（`HKCU\Software\Classes\CLSID\{...}`）記著 exe 路徑。E7 確認 `Avalonia.Labs.Notifications` 每次啟動都改寫成目前的路徑，刪掉後再啟動也會重新登記，CLSID 不變。
- 所以不用做事：安裝版或 portable 版第一次打開，登記就指到新的那一份。portable 資料夾搬走後也一樣。

## 15. 解除安裝

【已決定，決定 9】

使用者從「設定 > 應用程式 > 安裝的應用程式」解除安裝「Desk Notifier」。Velopack 先叫起程式跑解除安裝 hook，再刪捷徑和整個 `%LOCALAPPDATA%\DeskNotifierApp`（[Uninstalling](https://docs.velopack.io/integrating/uninstalling)）。

hook 做的事，名稱都用 `DeskNotifier`（預設資料資料夾的 `InstanceName`）：

| 清掉 | 位置 | 為什麼 |
|---|---|---|
| 開機啟動 | `HKCU\...\CurrentVersion\Run` 的 `DeskNotifier` | 不清的話，每次登入 Windows 都去啟動一個不存在的程式 |
| 工作管理員的啟動開關 | `HKCU\...\Explorer\StartupApproved\Run` 的 `DeskNotifier` | 和上一列一起清，用 `WindowsStartup.Set(false)` 現有的做法 |
| 點通知叫起程式的登記 | `HKCU\Software\Classes\CLSID\{…}`，從 `AppUserModelId\DeskNotifier` 的 `CustomActivator` 找 | 不清的話，點舊通知會試著啟動一個不存在的程式 |
| 通知認得這支程式的名稱 | `HKCU\Software\Classes\AppUserModelId\DeskNotifier` | 同上 |

留著不動的：

- 資料資料夾 `%LOCALAPPDATA%\DeskNotifier` 整個留著。重新安裝時不用重填帳號。
- 認證管理員裡的密碼和通知檔的金鑰。
- Windows「通知」設定裡 Desk Notifier 的開關（`Notifications\Settings\DeskNotifier`）。那是 Windows 自己記的使用者偏好，重新安裝時沿用。【提案】
- 帶 `--data-folder` 的測試那一份的登記（名稱是 `DeskNotifier-xxxxxxxx`）。不是安裝版建立的。

限制：

- hook 要在 30 秒內做完，不能有畫面（[VelopackApp](https://docs.velopack.io/reference/cs/Velopack/VelopackApp)、[Hooks](https://github.com/velopack/velopack.docs/blob/master/docs/integrating/hooks.mdx)）。所以不做「要不要一起刪資料」的詢問。
- hook 裡任何一步失敗只寫 log，接著做下一步，不丟例外。解除安裝不能因為 registry 少一個值就停下來。
- hook 寫的 log 放資料資料夾的 `logs`。資料資料夾不存在時不建立，直接跳過 log。
- 解除安裝時程式還開著：Velopack 會先結束程式（E4）。新通知收到時就寫檔，寫失敗的每 1 分鐘補寫一次（`AppServices` 的 `SaveInterval`），被直接結束時最多少掉還沒寫成功的那幾則。
- 同一台電腦還有 portable 版時，四處登記是兩邊共用的（名稱都是 `DeskNotifier`）。hook 只清指向安裝資料夾的那幾處：開機啟動的路徑、`LocalServer32` 的路徑在 `%LOCALAPPDATA%\DeskNotifierApp` 底下才清，指向別的地方就留著。不這樣做的話，解除安裝安裝版會順便關掉 portable 版的開機啟動，而且 portable 版下次打開也不會自己開回來（`StartWithWindows` 只在開機啟動原本開著時改寫）。`AppUserModelId\DeskNotifier` 只在 `CLSID` 有清時一起清。【已決定，使用者 2026-12-08】

### 15.1 portable 版的移除

portable 版沒有解除安裝。使用者刪掉整個 portable 資料夾，解除安裝 hook 不會跑。P5 實測刪掉後還留著：

| 留著的 | 位置 | 會怎樣 |
|---|---|---|
| 開機啟動 | `HKCU\...\CurrentVersion\Run` 的 `DeskNotifier` | 每次登入 Windows 都去啟動一個不存在的程式。會不會跳錯誤視窗【未驗證】 |
| 工作管理員的啟動開關 | `HKCU\...\Explorer\StartupApproved\Run` 的 `DeskNotifier` | 工作管理員的「啟動應用程式」留著一列 |
| 點通知叫起程式的登記 | `HKCU\Software\Classes\CLSID\{…}` | 點舊通知沒反應 |
| 通知認得這支程式的名稱 | `HKCU\Software\Classes\AppUserModelId\DeskNotifier` | 同上 |
| 資料資料夾 | `%LOCALAPPDATA%\DeskNotifier` | 照第 15 節的規則本來就留著 |
| Velopack 的 log | `%LOCALAPPDATA%\velopack\velopack_DeskNotifierApp.log` | 安裝版解除安裝後也留著，不處理 |

README 的「portable 版怎麼移除」寫兩步：先在「設定」畫面關掉「開機時自動啟動」，再刪掉資料夾。另外附一段 PowerShell 指令清掉通知登記，範圍和第 15 節 hook 清的一樣。程式不另外做「清除登記」的按鈕。【已決定，使用者 2026-12-08】

- README 寫怎麼全部刪乾淨：刪掉 `%LOCALAPPDATA%\DeskNotifier`，再到認證管理員刪掉名稱以 `DeskNotifier` 開頭的項目。
- 清 registry 的程式：開機啟動用 `DeskKit.Platform` 現有的 `WindowsStartup`。通知登記的清除抽進 DeskKit（第 22 節）。

## 16. 打包

- `dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained`，和現在一樣不做 single file、不做 trim。
- `vpk pack` 的參數：

```text
dotnet vpk pack --packId DeskNotifierApp --packVersion 0.5.1 --packDir <publish 的資料夾>
                --runtime win-x64
                --packTitle "Desk Notifier" --mainExe DeskNotifier.exe
                --shortcuts StartMenuRoot --outputDir <輸出資料夾>
                --releaseNotes <這一版的 notes>
```

- `--runtime win-x64`：沒給的話，`vpk` 會警告並預設打成 x86。Desk Notifier 是 64 位元的程式（第 6.2 節 E8 打包時發現）。
- `--shortcuts StartMenuRoot`：只在開始功能表放捷徑，不放桌面。Desk Notifier 開機自己啟動，桌面捷徑用不太到。預設是桌面加開始功能表（[Shortcuts](https://docs.velopack.io/integrating/shortcuts)）。【提案】
- 不加 `--noPortable`：`vpk pack` 同時產生 `DeskNotifierApp-win-Setup.exe` 和 `DeskNotifierApp-win-Portable.zip`，兩個都放上 Release（第 8.4 節）。【已決定，使用者 2026-12-08：安裝版和 portable 版都提供】
- `.pdb`：`vpk pack` 預設排除 `.*\.pdb`，不用另外寫（第 6.2 節 E8）。我們自己的組件本來就不產生 `.pdb`（`Directory.Build.props` 的 `DebugType`）。
- 大小目標：full 套件不超過 50 MB，安裝後 `current` 不超過 115 MB，只改幾行字的 delta 不超過 10 MB【估計，E9 量】。發布指令檢查 full 套件超過 60 MB 或裡面有 `.pdb` 就停下來，擋住以後不小心多打包東西。
- Velopack 的 NuGet 套件和 `vpk` 工具用同一個版本，這是 Velopack 唯一正式支援的組合（[從 Squirrel 搬過來](https://docs.velopack.io/migrating/squirrel)）。套件版本寫死在 `Directory.Packages.props`。`vpk` 用 .NET 本機工具的清單 `.config/dotnet-tools.json` 寫死版本，`dotnet tool restore` 照清單安裝，`dotnet vpk` 執行清單上的那一版（[本機工具](https://learn.microsoft.com/dotnet/core/tools/local-tools-how-to-use)）。動手時用當時最新的正式版，不用被標成棄用的 1.2.158（研究報告第 2.1 節）。【提案】
- 發布指令直接讀這兩個檔，比對 Velopack 套件和 `vpk` 的版本號，不一樣就停。`vpk` 1.2.161 沒有 `--version` 參數。`dotnet tool list` 印出來的表頭會跟著系統語言變，不拿來解析。
- `vpk pack` 自己也會讀 publish 資料夾裡 `Velopack.dll` 的版本，和自己不一樣時印警告，打包照樣完成。發布指令不另外處理這個警告【未驗證：訊息是從 `vpk` 1.2.161 的程式檔讀到的，沒實際打過版本不同的套件】。
- Velopack 帶進來的其他套件照現有的規則：版本寫死、`NuGetAudit` 有漏洞就編譯失敗。動手時列出 Velopack 依賴哪些套件，寫進第 21 節的安全檢查【未驗證：沒查依賴清單】。

## 17. 版本號和版本紀錄

照 PasswordKeeperExtension 的 `CONTRIBUTING.md`「版本號」一節。【已決定，決定 7、8】

- **語意化版本**：
  - 只修問題：加第三碼，例如 0.5.0 → 0.5.1。
  - 加功能或改畫面：加第二碼，例如 0.5.1 → 0.6.0。
  - 舊資料或舊設定不能直接沿用：加第一碼。1.0.0 之前改成加第二碼，並寫進那一版的「要注意」。例如通知檔格式升版，舊版主程式讀不懂。
- **版本號只寫一個地方**：`desk-notifier/Directory.Build.props` 的 `<Version>`。主程式、`PluginSdk`、發布指令都讀它。
- **版本紀錄只寫一個地方**：新加的 `desk-notifier/CHANGELOG.md`。主程式索引的 `notes`、Release 說明、`vpk` 的 `--releaseNotes` 都由發布指令從這裡抄。
- **格式**照 PasswordKeeperExtension 的 `CHANGELOG.md`：

```markdown
# 版本紀錄

版本號照[語意化版本](https://semver.org/lang/zh-TW/)：只修問題加第三碼，加功能加第二碼，舊資料或舊設定不能直接沿用時加第一碼（1.0.0 之前加第二碼）。

## 0.5.1 - 2026-12-20

- 修正搜尋有時候找不到剛收到的通知。

## 0.5.0 - 2026-12-18

- 可以用安裝檔安裝，之後自己更新。
- 解除安裝時保留設定、通知、插件和密碼。

### 要注意

- 用解壓縮版的人，先從常駐圖示按「結束」，再跑安裝檔。
```

- 每一版一個 `## 版本 - YYYY-MM-DD`，底下每行一件事，用使用者看得懂的話寫。「### 要注意」可以沒有。
- 最上面一版的條列，在更新的視窗裡最多 23 行，一行算 30 個字，`check` 會擋。〔Claude 定 12/29〕1.3.0 以前的視窗不能捲，太長的話，還沒更新的人按「檢查更新」會看不到按鈕。1920×1080、縮放 150% 的螢幕剛好放得下 23 行〔查過：讓 1.2.2 的視窗以為縮放是 150%，量到 1001 像素，螢幕扣掉工作列是 1008〕。
- `notes` 只抄 `##` 底下的條列，不抄「要注意」。「要注意」只放 Release 說明。
- 新的版本在前面。0.5.0 是第一個用 Release 發的主程式版本，`CHANGELOG.md` 從 0.5.0 開始寫，之前的版本不補。【提案】
- 標籤是 `v` 加版本號，例如 `v0.5.1`。打在 `main` 上。

## 18. 發布流程

### 18.1 和 PasswordKeeperExtension 對照

| 做法 | PasswordKeeperExtension | Desk Notifier |
|---|---|---|
| 版本號規則 | `CONTRIBUTING.md`「版本號」 | 照抄，第 17 節 |
| 版本號寫在哪 | `manifest.json` | `Directory.Build.props` |
| 版本紀錄的來源 | `src/options/changelog.js`，再產生 `CHANGELOG.md` | 直接寫 `CHANGELOG.md`。程式裡沒有版本紀錄的畫面，不需要另一份 |
| 一致性檢查 | `tools/check.js`：版本是 X.Y.Z、最上面一版等於版本號、新的在前、日期格式、加 `--tag` 時標籤等於 `v` 加版本號 | 發布指令的 `check` 子指令做同樣的檢查 |
| Release 說明 | `tools/release-notes.js` 從版本紀錄產生 | 發布指令產生 `release-notes.md` |
| 標籤 | 在 `main` 打 `v1.14.0` | 一樣 |
| 推標籤後 | Actions 檢查 → e2e → 打包並 `gh release create --verify-tag` | Actions 只跑檢查和測試。打包、簽章、建 Release 草稿在維護者電腦 |
| Actions 權限 | 只有最後的 release 工作能寫入，Actions 版本釘死在 commit SHA | 全部只有讀取權限，Actions 版本釘死在 commit SHA |
| 測試沒過 | 刪標籤、修好、重推 | 刪草稿和標籤、修好、重跑發布指令 |

參考的檔案：PasswordKeeperExtension 的 `CONTRIBUTING.md`（「版本號」「發布新版」）、`.github/workflows/release.yml`、`tools/check.js`、`tools/release-notes.js`、`CHANGELOG.md`。Actions 的寫法另外參考 `deskkit/.github/workflows/ci.yml`（Windows 和 macOS 兩台都跑、`persist-credentials: false`、確認 SDK 版本）。

唯一的差別是打包和簽章在維護者電腦。原因是私鑰不能進 Actions。

### 18.2 發布指令

發布指令是插件更新設計第 16 節的那一支，這次改名成 `DeskNotifier.Release`（第 23 節），加兩個子指令、擴充一個：

| 子指令 | 做什麼 | 要不要私鑰 |
|---|---|---|
| `check [--tag v0.5.1]` | 第 17 節的一致性檢查。Actions 也跑這個 | 不用 |
| `host-release` | 打包、簽章、產生主程式索引和 Release 說明 | 要 |
| `check-published --host --expect v0.5.1` | 用主程式的方式抓 `latest/download/host-index.json`、驗章、確認每個檔案下載得到而且 SHA-256 對 | 不用 |

`keygen`、插件的 `release`、插件的 `check-published` 照插件更新設計，不變。主程式和插件用同一把私鑰。

### 18.3 `host-release` 依序做什麼

```text
dotnet run --project src/DeskNotifier.Release -- host-release --key D:\keys\desk-notifier-signing.pem --forbidden D:\keys\forbidden-words.txt --output artifacts\releases --publish
```

維護者平常雙擊 `release.bat` 選主程式，或跑 `./release.ps1 host`。`release.ps1` 記住金鑰和 `--forbidden` 檔案的位置，一律加 `--publish`。PATH 裡的 `dotnet` 找不到 `global.json` 指定的 SDK 時，改用使用者資料夾裡的（`%LOCALAPPDATA%\Microsoft\dotnet` 或 `~/.dotnet`，微軟安裝腳本的預設位置）。〔使用者定 12/27〕雙擊就能跑，SDK 自己找。任何一步失敗就停，不留下半成品（輸出寫到暫時資料夾，最後才改名）：

1. **檢查 git**：`desk-notifier` 在 `main`、沒有沒 commit 的改動、和 `origin/main` 一樣。標籤 `v{版本}` 本機和遠端都還不存在。旁邊的 `../deskkit` 也沒有沒 commit 的改動，而且目前的 commit 已經在 `deskkit` 的 `origin/main` 上。加 `--publish` 時，接著確認 `gh` 登入了，不用等測試跑完才發現。
2. **檢查版本**：跑 `check`。
3. **抓目前發布的主程式索引**：從 `latest/download/` 抓索引和簽章，用內建公鑰清單驗章。新版本號一定要比它大。第一次發布、還沒有任何 Release 時加 `--first`，`serial` 從 1 開始。
4. **確認工具**：`.config/dotnet-tools.json` 裡 `vpk` 的版本等於 `Directory.Packages.props` 裡 Velopack 套件的版本（第 16 節）。`dotnet tool restore` 等打完密碼才跑。
5. **問維護者**：加 `--publish` 時問要不要改成正式版，再問密碼、讀金鑰，確認公鑰在內建清單裡（插件更新設計第 16 節第 1、2 步）。
6. **編譯和測試**：`dotnet test` 整個 solution，過了再 `dotnet publish`。
7. **掃描打包結果**：在 publish 的每個檔案裡找下面的字串，找到就停：這台電腦的 Windows 帳號名稱、家目錄路徑、電腦名稱，以及 `--forbidden` 檔案裡每一行（公司名稱、內部主機）。`--forbidden` 的檔案放在任何 repo 外面，規則和金鑰檔一樣（在 git repo 裡就拒絕）。這是 stage 2 task-11 做過的手動掃描，改成自動。【提案】
8. **準備上一版**：不是 `--first` 的話，照上一份主程式索引的 `tag` 和檔名下載上一版的 full 套件，用索引的 SHA-256 驗過，放進 `vpk` 的輸出資料夾，讓 `vpk` 算 delta。`vpk` 還需要哪些上一版的檔案，E9 確認【未驗證】。
9. **`vpk pack`**：第 16 節的參數。檢查大小和 `.pdb`。`Setup.exe` 和 `Portable.zip` 少一個就停。
10. **產生主程式索引**：`serial` 是上一份加一，`tag` 是 `v{版本}`，`notes` 從 `CHANGELOG.md` 抄。每個檔案的 `size` 和 `sha256` 由指令自己算，`sha1` 從 `vpk` 產生的 `releases.win.json` 抄，再自己算一次比對。
11. **簽章**：用私鑰簽，再用 `DeskNotifier.Core` 內建的公鑰清單、走主程式同一段程式驗一次。
12. **Release 說明** `release-notes.md`：這一版的條列、「要注意」、`Setup.exe` 和 `Portable.zip` 的 SHA-256、第一次安裝遇到 SmartScreen 怎麼辦（連到 README 的那一段）。
13. **寫出檔案**到 `artifacts/releases/v{版本}/`：`host-index.json`、`host-index.json.sig`、`Setup.exe`、`Portable.zip`、full 和 delta 套件、`release-notes.md`。`vpk` 產生的 `releases.win.json` 和 `assets.win.json` 不上傳，主程式不用。
14. **上傳**：先刪掉暫時資料夾，再照下面的順序執行。沒加 `--publish` 時只印出這些指令，由維護者自己執行：

```text
git tag -a v0.5.1 -m "deskkit 3f2a9c1e…"
git push origin v0.5.1
gh release create v0.5.1 --repo OWNER/desk-notifier --verify-tag --draft --title "v0.5.1" --notes-file artifacts\releases\v0.5.1\release-notes.md artifacts\releases\v0.5.1\host-index.json artifacts\releases\v0.5.1\host-index.json.sig artifacts\releases\v0.5.1\DeskNotifierApp-win-Setup.exe artifacts\releases\v0.5.1\DeskNotifierApp-win-Portable.zip artifacts\releases\v0.5.1\DeskNotifierApp-0.5.1-full.nupkg artifacts\releases\v0.5.1\DeskNotifierApp-0.5.1-delta.nupkg
gh run watch --repo OWNER/desk-notifier
gh release edit v0.5.1 --repo OWNER/desk-notifier --draft=false --latest
dotnet run --project src/DeskNotifier.Release -- check-published --host --expect v0.5.1
```

- 加 `--publish` 時，`gh run watch` 換成自己查：推標籤之前先記下 `release-check.yml` 已經有的 run，推完每 10 秒查一次新出現、而且是這個 commit 的 run，5 分鐘沒出現就停。找到之後每 30 秒查一次，最多 1 小時。沒過的每一項都一個步驟也沒跑時，是 GitHub 沒有電腦可以跑，等 15 分鐘就取消了〔查過〕2026-12-27 發布 1.1.3 的紀錄。這時重跑那幾項，不當成測試沒過〔使用者定 12/27〕。最多重跑 3 次，再不行就停下來，印出之後接著做的兩行〔Claude 定〕最久多等 45 分鐘。有一項真的失敗，或有人自己取消，就不重跑。刪標籤重推時同一個 commit 已經有上一次的結果，所以要排除推標籤之前就有的 run。
- 推標籤失敗時，隔 5 秒再推一次，最多推 4 次，還是不行才停下來。〔使用者定 12/29〕失敗時自己多試幾次。〔Claude 定〕5 秒和 4 次。git 推的時候會開 Git 附的 `sh.exe` 拿登入資料，它偶爾一打開就當掉〔查過〕2026-12-29 發布 1.3.1 停在這裡，同一個指令再跑一次就過了。
- 要維護者回答的都在編譯之前問完，最後一個是金鑰的密碼，之後不用守著〔使用者定 12/30〕。
  - 先做幾秒內查得出來的檢查：版本號、git、`gh` 登入、目前發布的版本、工具的版本。有問題就停，不用打密碼〔Claude 定：打完密碼就離開的話，回來才看到一開始就停了〕。
  - 問 Release check 過了要不要改成正式版，寫明版本和有沒有 macOS。預設是不要，打 `y` 才會改。
  - 問金鑰的密碼，當場讀金鑰。打錯可以再打，最多 3 次〔Claude 定〕。
- Release check 過了之後，照一開始的回答改成正式。回答不要的話草稿和標籤留著，印出改成正式和刪掉的指令，不算失敗。
- 改成正式後的 `check-published` 失敗時，每 30 秒再試一次，最多等 5 分鐘。GitHub 的「最新版」網址要過一會才換成新的 Release：2026-12-26 發布插件時，過了 20 秒還是舊的，約 3 分鐘後已經換好。〔使用者定 12/26〕等待時間拉長。〔Claude 定〕30 秒和 5 分鐘，比實際遇到的多留一點。
- 推標籤之後任何一步失敗，都印出第 19.2 節的處理方法和要跑的指令。
- 標籤用 annotated tag，訊息寫 `deskkit` 的 commit。Actions 讀這一行，checkout 同一個 `deskkit` commit 來編譯和測試，和維護者打包的是同一份程式。【提案】
- `--verify-tag`：標籤不存在時失敗，不會讓 `gh` 自己從預設分支建一個（PasswordKeeperExtension `release.yml` 的註解）。
- `--draft`：草稿不會出現在 `latest/download/`，同事在改成正式之前看不到新版。
- 改成正式時加 `--latest`，明確標成「最新版」（插件更新設計第 16 節的說明和來源）。

### 18.4 GitHub Actions

新加 `desk-notifier/.github/workflows/release-check.yml`：

- 觸發：推 `v*.*.*` 標籤。
- 權限：`contents: read`。沒有任何寫入權限，不打包、不簽章、不碰 Release。
- 同一個標籤一次只跑一個，後來的停掉前面的（照 PasswordKeeperExtension `release.yml` 的 `concurrency`）。
- 兩台都跑：`windows-latest` 和 `macos-latest`（照 `deskkit/.github/workflows/ci.yml` 的 matrix、`fail-fast: false`）。
- 步驟：
  1. checkout `desk-notifier`，`persist-credentials: false`。
  2. 從標籤的訊息讀出 `deskkit` 的 commit，checkout 公開的 `deskkit` 到旁邊的 `../deskkit`。`Directory.Build.targets` 的 `FindDeskKit` 要求這個位置。
  3. `setup-dotnet` 10.0.x，確認 SDK 版本。
  4. `dotnet run --project src/DeskNotifier.Release -- check --tag "$GITHUB_REF_NAME"`。
  5. `dotnet build`、`dotnet test`。
- 每個 action 都釘死在 commit SHA，後面註解版本號，照 `deskkit` 和 PasswordKeeperExtension。
- 平常 push 跑的 CI 不在這次範圍。

### 18.5 從頭到尾

1. 在分支上改程式，改 `<Version>`，在 `CHANGELOG.md` 加這一版。
2. 合併到 `main`，推上去。
3. 在 `main` 上跑 `host-release`。
4. 照印出來的指令打標籤、推標籤、建草稿。
5. 等 Actions 兩台都過。
6. 把草稿改成正式。
7. 跑 `check-published --host --expect v0.5.1`。
8. 在自己的安裝版按「檢查更新」，看到新版。

`desk-notifier/CONTRIBUTING.md`（新加）寫「版本號」「發布新版」兩節，內容照上面，格式照 PasswordKeeperExtension 的同名兩節。

### 18.6 驗收用的測試來源

照插件更新設計第 16 節的 `--plugin-releases`，加 `--host-releases <https 網址>`：【已決定，決定 10】

- 只收 `https`。主程式索引的 `source` 要等於這個網址，所以測試 repo 簽的索引拿到正式的主程式上不會被接受。
- 公鑰還是內建的。
- 帶了這個參數的那一份，開機啟動、重新啟動、換版本後重開都帶同一個參數，不然換完版本就跑回正式的網址。
- 發布指令的 `host-release` 和 `check-published` 也有同名的參數，對測試 repo 發布。
- 驗收的環境用另一台沒裝過 Desk Notifier 的電腦，不在平常用的電腦裝測試的安裝版。原因：`packId` 一樣，會和平常的安裝版搶同一個安裝資料夾，也會讀寫同一個資料資料夾。使用者沒有系統管理員權限，開不了 Windows 沙箱，也建不了另一個 Windows 帳號。【已決定，使用者 2026-12-08】

## 19. 每一步中斷會怎樣

### 19.1 同事的電腦

| 中斷的時間點 | 留下什麼 | 下次怎麼處理 |
|---|---|---|
| 抓主程式索引中 | 什麼都沒有 | 照排程下次再抓 |
| 抓到索引、還沒驗完 | 什麼都沒有。驗過才寫檔 | 照排程下次再抓 |
| 下載中（關程式、斷網、當機、斷電） | `host-downloads/*.part` 和下載工作 | 啟動後 2 分鐘、醒來、網路恢復時用 `Range` 接著下載 |
| 下載完、還沒改名 | 完整的 `.part` | 重新比對，對了繼續 |
| 改名完、還沒複製給 Velopack | `host-downloads/{file}` | 重新比對 SHA-256，對了直接複製 |
| Velopack 正在組回完整版 | `packages` 裡的半成品和鎖 | Velopack 重來一次。檔案都在本機，幾秒【未驗證：鎖會不會殘留】 |
| 下載好，等重新啟動 | `packages` 裡的新版 | 下次啟動照第 11.4 節 B 換 |
| 備份中 | `backups/.partial` | 下次啟動刪掉，重新備份 |
| 備份完，`Update.exe` 還沒開始 | 新的備份、還沒換的新版 | 下次啟動重新備份，再換 |
| `Update.exe` 正在換 `current` | 不確定 | E6、P3 確認開得起來。真的開不起來時，重新跑 `Setup.exe`，portable 版重新解壓縮 `Portable.zip` 到新的資料夾，資料都在 |
| 換好，新版還沒啟動 | 換好的新版 | 使用者下次打開就是新版 |
| 新版開起來就當掉 | 新版 | 不退版。維護者發修好的版本，同事重新跑新的 `Setup.exe`，或解壓縮新的 `Portable.zip` |

- 啟動時刪掉 `host-downloads` 裡沒有下載工作對應的檔案，規則和插件更新設計第 13 節一樣，但資料夾和下載工作各管各的。插件的那條規則只清 `downloads`，不碰 `host-downloads`（第 8.2 節）。【主控決定】
- 續傳在真的 GitHub 上能不能用，和插件更新設計一起驗【未驗證】。不能用的話，斷線就從頭下載，功能還是對的，只是慢。

### 19.2 維護者發布

| 中斷的時間點 | 留下什麼 | 怎麼處理 |
|---|---|---|
| `host-release` 任何一步失敗 | 暫時資料夾 | 刪掉，修好再跑。什麼都還沒公開 |
| 標籤推了 4 次還是推不上去 | 本機的標籤、簽好的檔案 | 照印出來的刪掉，再重跑。檔案都簽好了，所以也可以照第 18.3 節的指令接著推標籤、建草稿、等檢查、改成正式，不用重新打包，也不用再輸入密碼〔查過〕2026-12-29 發布 1.3.1 這樣做過 |
| 標籤推上去、還沒建草稿 | 遠端的標籤 | 照印出來的指令建草稿。要重來就刪標籤：`git push origin :refs/tags/v0.5.1` 和 `git tag -d v0.5.1` |
| 草稿建好、上傳到一半 | 檔案不齊的草稿 | `gh release upload v0.5.1 <缺的檔案>`。草稿看不到，不影響同事 |
| Actions 沒過 | 草稿和標籤 | `gh release delete v0.5.1 --cleanup-tag`，修好、重跑 `host-release`。`serial` 照目前正式的那一份算，所以和上一次一樣 |
| GitHub 沒有電腦可以跑，重跑 3 次還是一樣 | 草稿和標籤 | 不用刪，也不用重新打包。晚一點照印出來的兩行做：重跑那一項，過了再改成正式 |
| 維護者一開始回答不要改成正式 | 草稿和標籤 | 要發布就跑 `gh release edit v0.5.1 --draft=false --latest`。不發布就照上一列刪掉 |
| 改成正式後 `check-published` 等了 5 分鐘還是失敗 | 正式的 Release | 過幾分鐘照印出來的指令再確認一次，多半是 GitHub 的「最新版」網址還沒換過去。檔案真的有問題時，同事會遇到下載失敗，照 3 次規則停下來。這時不能補檔案：repo 開了 immutable releases，正式版的檔案不能換〔查過〕[gh release create](https://cli.github.com/manual/gh_release_create)。修好後發 0.5.2，和下一列一樣〔Claude 定〕 |
| 正式版有嚴重問題 | 已經有人換上 | 不刪 Release，也不退版。修好後發 0.5.2 |

## 20. 效能

| 項目 | 影響 | 目標或估計 |
|---|---|---|
| 啟動 | `VelopackApp.Build().Run()` 和讀 `UpdatePendingRestart` | E10 量到中位數 139 到 145 毫秒，幾乎都花在 `VelopackApp.Run()`。第 4 節的上限是 150 毫秒，第 25 節第 36 條用真的程式再量 |
| 啟動 | 讀 `host-index.json` 並驗章 | 不在啟動流程裡做，第一次檢查時才讀 |
| 檢查 | 一天一次，主程式索引加簽章幾 KB，和插件索引同一個時間點 | |
| 下載 | 只改幾行字的 delta 約 0.1 MB（E9）。full 約 49.5 MB，10 Mbps 約 40 秒【估計】。portable 版第一次更新一定下載 full（第 8.4 節） | 串流寫檔，不整份進記憶體 |
| 用 delta 組回完整版 | Velopack 在背景組，不擋操作 | 實驗程式約 5 秒，真的 Desk Notifier 還沒量【未驗證】 |
| 雜湊 | 邊下載邊算 | |
| 複製給 Velopack | 同一顆硬碟複製幾十 MB | 不到 1 秒【估計】 |
| 備份 | 一般約 15 MB、最壞約 390 MB，主要是 `contents` 的 4000 個小檔 | 一般 2 到 5 秒，最壞約 10 秒【估計，算法在第 13 節】 |
| 硬碟，備份 | 新舊兩份同時在的那一刻 | 一般約 30 MB，最壞約 770 MB【估計】 |
| 換版本 | 關掉到新版開起來 | 幾秒（E3 量） |
| 硬碟，平常 | `current` 約 110 MB 加 `packages` 裡最新的 full 約 47 MB | 約 160 MB |
| 硬碟，下載中 | 再加 `host-downloads` 的套件，換好後刪掉 | 最多約 210 MB |
| 畫面 | 進度用事件通知，切到畫面的 thread 更新，最多每 100 毫秒一次 | |

## 21. 安全

| 攻擊方式 | 怎麼擋 | 擋不住的部分 |
|---|---|---|
| 換掉 Release 裡的套件 | SHA-256 寫在簽過章的主程式索引裡，主程式和 Velopack 都比 | |
| 換掉主程式索引 | 內建公鑰驗章，私鑰不在 GitHub | 私鑰被偷 |
| 拿舊的合法索引騙主程式裝回舊版 | `serial` 和 `version` 只往上走，Velopack 也只往前換 | 這台電腦從來沒看過新的索引 |
| 拿插件索引或測試 repo 的索引冒充 | `source` 要和主程式組網址用的一樣 | |
| 刪掉 Release 或一直不發新版 | 不擋 | 大家停在目前的版本 |
| 換掉 `Setup.exe` 或 `Portable.zip` 騙新同事第一次安裝 | Release 說明和 README 附上簽過章的索引裡的 SHA-256 | 第一次下載的安裝檔沒有保護，主設計第 9 節寫明的已知限制 |
| 別人改掉 portable 資料夾裡的程式 | README 提醒解壓縮到只有自己能寫入的資料夾（第 8.4 節） | 使用者解壓縮到共用資料夾。`desk-notifier/SECURITY.md` 本來就把「裝在別人能寫入的資料夾」列在不防的範圍 |
| 改 repo 原始碼，等維護者打包時一起簽出去 | 維護者打包前看過 `main` 上每個 commit。Actions 在同一份程式跑測試 | 維護者沒看出來 |
| 回傳超大的檔案 | 照索引的 `size` 卡上限，索引 64 KB | |
| 索引裡的檔名想寫到別的資料夾 | 檔名只能有英文、數字、`.`、`_`、`-` | |
| 索引的 `notes` 想弄壞畫面 | `DisplayText.Clean`，當純文字顯示 | |
| `Setup.exe` 在「下載」資料夾載入旁邊的假 DLL | E11 確認。不過就在 README 寫「存到空的資料夾再點」 | E11 沒過時，使用者沒照 README 做 |
| 解除安裝刪到資料 | `packId` 不是 `DeskNotifier`。第 8.3 節擋住裝到資料資料夾底下的空資料夾 | |
| `Setup.exe --installto` 指到已經有東西的資料夾 | 文件不提用法，README 警告。E12 找得到限制的參數就用上 | Velopack 的安裝程式在我們的程式跑之前就換掉那個資料夾，擋不住【主控決定】 |
| 公司資訊或維護者帳號出現在公開的 exe | 發布指令第 7 步掃描 | `--forbidden` 清單沒列到的字 |
| SmartScreen、Smart App Control、公司防護軟體擋下沒簽章的程式 | README 說明 SmartScreen。發布第一版前照主設計第 14 節第 1 步到同事電腦試 | Smart App Control 開著的電腦裝不起來，要等程式碼簽章 |

- 程式自己下載的更新檔不是瀏覽器下載的，不帶「來自網路」的標記，換版本時應該不會跳 SmartScreen【未驗證】。第 25 節第 6 條驗。
- 這次做完後，請安全檢查的 agent 看一次主程式索引的檢查、自訂來源、解除安裝 hook 和發布指令。

## 22. 抽進 DeskKit 的部分

判斷標準照主設計第 10 節：另一個跟通知無關的桌面程式，會不會想直接拿去用。

| 放哪裡 | 做什麼 | 為什麼值得抽 |
|---|---|---|
| `DeskKit.UI` | 解除系統通知的登記：給 `AppUserModelId`，刪掉 `HKCU\Software\Classes\AppUserModelId\{名稱}` 和它的 `CustomActivator` 指的 `CLSID` | 用 `DeskKit.UI` 系統通知的程式，解除安裝時都要清。現在只有 `docs/stage2-acceptance.md` 裡的手動指令。放在負責系統通知的 `DeskKit.UI` 旁邊，知道登記寫在哪裡的元件和清掉的元件在一起 |

- 名稱和介面由實作的人決定。條件照 DeskKit 的規定：不能出現 Desk Notifier 的概念、要有 XML 說明、README 用法、`CHANGELOG.md`、測試（測試用可以換掉的 registry 位置，照 `WindowsStartup` 的做法）。
- 下載元件和驗章已經在插件更新設計抽進 `DeskKit.Core`，這次直接用。

不抽的：

- Velopack 的接法、主程式索引、換版本的時機、備份、畫面：只有 Desk Notifier 這樣做，留在 `DeskNotifier.Core` 和 `DeskNotifier.App`。
- Velopack 不進 DeskKit。`DeskKit.Core` 不能有套件，`DeskKit.UI` 加了會強迫每個用 DeskKit 的程式都帶 Velopack。

## 23. `DeskNotifier.PluginPack` 改名

【已決定，決定 11：等插件更新子專案做完再改】

- 子專案 3 併進 `main` 之後，子專案 4 的第一個工作就是改名，單獨一個 commit，不夾別的改動。
- 改成 `DeskNotifier.Release`：資料夾 `src/DeskNotifier.Release`、專案檔、namespace、`DeskNotifier.slnx` 裡的專案、測試專案的參考。
- 同一個 commit 改所有寫到舊名稱的文件和指令範例：`docs/writing-plugins.md`、`desk-notifier-plugins/README.md`、插件更新設計第 16 節的指令範例、`README.md`。插件更新設計是已經同意的文件，這裡只改指令裡的專案路徑，不改內容。
- 舊名稱不留轉接的空殼。只有維護者在用，改了就照新名稱跑。
- 子指令和參數名稱不變。插件的 `release`、`check-published` 照舊。

## 24. 主設計要改的地方

這份文件同意後再改。下面只列出要改的地方，這次沒有動主設計 `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`。行號是 2026-12-07 讀到的版本。插件更新設計第 21 節列的改動先做，行號可能跟著移動。

| 行 | 現在寫的 | 要改成 |
|---|---|---|
| 101 | 主程式 repo 也公開，同事才能不登入就下載安裝檔。【提案，需要使用者確認】 | 拿掉「需要使用者確認」，改成已定案：`desk-notifier` 公開，這是使用者既定的規則。補一句：自動更新也靠公開的 Releases |
| 197 | 安裝後第一次執行要打開視窗… | 補一句：`Setup.exe` 裝好後會自動打開程式 |
| 346 | 主程式更新用同一把私鑰簽章，驗證通過才安裝。第一次手動下載的安裝檔保護不到，這是已知的限制。【提案】 | 改成【已決定】，寫明用簽過章的主程式索引記每個套件的 SHA-256，細節看這份文件第 9、21 節 |
| 354 | `desk-notifier` 主程式原始碼、安裝檔 | 「安裝檔」改成「安裝檔、更新套件、主程式索引」 |
| 357 | 下載清單和插件檔，驗證簽章 | 補上「主程式索引和更新套件」 |
| 361 | 插件管理：安裝、更新、載入、重新啟動 | 下面加一行「主程式更新：檢查、下載、交給 Velopack 換版本」 |
| 381 | `DeskKit.UI` 負責「三種風格…系統通知、常駐圖示」 | 補上「解除系統通知的登記」 |
| 383 | 留在主程式的：合併通知和補漏的規則… | 補上「主程式更新的規則」 |
| 464 | 主程式安裝檔放在 `desk-notifier` 的 GitHub Releases，Windows 和 macOS 各一份… | Windows 用 Velopack 產生的 `Setup.exe`，每個帳號自己裝在 `%LOCALAPPDATA%\DeskNotifierApp`。macOS 之後再做 |
| 465 | 主程式每天檢查一次有沒有新版。有新版時顯示在畫面上，使用者按了才更新。【提案】 | 改成【已決定】：背景自動下載，下次啟動或按「重新啟動並更新」時換，設定裡可以改成只提示。不退版 |
| 467 | 維護者用一個指令完成打包、簽章、產生清單… | 補上主程式的 `host-release`、先發草稿、Actions 過了再改正式，看這份文件第 18 節 |
| 468 | 第一版不購買 Windows 程式碼簽章憑證… 【提案】 | Windows 的部分改成【已決定】，補上「發布第一版後申請 SignPath Foundation」 |
| 484 | 用哪個密碼保管和安裝檔的套件 | 安裝檔的套件定為 Velopack |
| 510 | 6. 安裝檔和 README | 改成「6. 安裝檔與主程式自我更新（這份文件），README 一起寫」 |
| 514 | 第 15 節第 1 條：用一般使用者權限裝得起來 | 不用改。Windows 部分這次做到，macOS 部分還沒有 |
| 532 後 | 第 15 節最後 | 加一條：「主程式有新版時，同事不用做任何事，下次開機就換好。設定、通知、插件、密碼都在」 |

其他文件：

- `2026-12-07-inbox-and-trash-design.md` 第 11 節「『主程式自我更新』換版失敗、退回舊版時會遇到同樣情況，在那份設計處理」：補上「主程式自我更新決定不退版，換版本前備份資料檔」。
- 插件更新設計第 18 節「子專案 4 先規劃好名稱」：補上「定為 `DeskNotifierApp`」。第 18 節「需要更新主程式才能安裝」：補上第 12.4 節的按鈕。
- `desk-notifier/README.md`：安裝（只寫點兩下 `Setup.exe`，加上第 8.3 節 `--installto` 的警告）、portable 版（解壓縮到只有自己能寫入的資料夾、不要蓋掉舊的解壓縮資料夾，第 8.4、14 節）、SmartScreen、從解壓縮版搬過來、解除安裝、portable 版怎麼移除（第 15.1 節）、全部刪乾淨、手動還原備份（第 13 節的三步，包含 `contents` 和 `checkpoints`）。
- `desk-notifier/SECURITY.md`：補上主程式索引、第一次安裝的已知限制、解除安裝留下什麼。
- `desk-notifier/CONTRIBUTING.md`（新加）：第 18.5 節。
- `desk-notifier/CHANGELOG.md`（新加）：第 17 節。

## 25. 怎樣算完成

用兩個環境驗：

- 正式：`desk-notifier` 公開後的真的 Releases。
- 測試：一個公開的測試 repo，配 `--host-releases`。在另一台沒裝過 Desk Notifier 的電腦裝（第 18.6 節）。

發布前提：主設計第 14 節第 1 步「拿沒有程式碼簽章的程式到同事電腦試」做過，沒被公司防護軟體擋下來。

1. 在一台沒裝過 Desk Notifier、沒裝 .NET 的 Windows，用一般使用者權限，從瀏覽器下載 `Setup.exe` 並跑起來。SmartScreen 照 README 的步驟過得去。裝好後程式自動打開，開始功能表有「Desk Notifier」，桌面沒有捷徑，「應用程式與功能」有「Desk Notifier」。
2. 第 1 條裝好後，程式在 `%LOCALAPPDATA%\DeskNotifierApp\current`，資料在 `%LOCALAPPDATA%\DeskNotifier`。
3. 用解壓縮版設好一個插件、收過幾則通知，從常駐圖示「結束」，跑 `Setup.exe`。打開後設定、帳號、通知、插件都在，不用重新輸入密碼。開機啟動指到安裝版。
4. 第 3 條改成不先「結束」解壓縮版。安裝版出現「舊的 Desk Notifier 還開著…」。照著做之後打開的是安裝版。
5. 第 3 條之後，從工作管理員結束程式，點一則舊通知。叫起來的是安裝版。
6. 測試 repo 發布 0.5.1。按「版本」區塊的「檢查更新」，跳出「有新版 0.5.1，要下載並更新嗎？」，按「下載並更新」後幾秒內看到下載進度，接著「新版 0.5.1 已經下載好，重新啟動後更新」。主視窗上方出現同一句和「重新啟動並更新」，常駐圖示選單多一項「重新啟動並更新到 0.5.1」。除了問要不要下載的那一個，過程沒有跳出其他視窗。log 裡沒有 SmartScreen 或系統的攔截紀錄。
7. 按「重新啟動並更新」。幾秒後新版打開視窗，「目前版本 0.5.1」。設定、通知、插件、密碼都在，打開一則有內文的通知看得到內文。`backups\before-0.5.1` 有 `settings.json`、`plugins.json`、`notifications.dat`、`checkpoints` 和 `contents`。
8. 測試 repo 發布 0.5.2。這次不按任何按鈕，登出再登入 Windows。登入後沒有任何視窗，常駐圖示出現，打開「版本」區塊是「目前版本 0.5.2」。`backups` 裡只有 `before-0.5.2`。
9. 用常駐圖示選單的「重新啟動並更新到 …」換一次，結果和第 7 條一樣。
10. 關掉「自動下載新版」，發布 0.5.3。只看到「有新版 0.5.3」和「下載並更新」，`host-downloads` 和 `packages` 裡沒有 0.5.3。主視窗上方有「有新版 0.5.3 ［下載並更新］」。按了才開始下載。
11. 測試 repo 放一個 50 MB 的 full 套件（沒有 delta）。下載到一半拔網路線，顯示「更新沒有完成：連不到 GitHub，請確認網路。之後會自動再試」。接回網路後不用按按鈕就接著下載，log 看得到從中間接著抓（續傳沒有成功的話，記下來回報，不算這條失敗）。
12. 下載到一半從工作管理員結束程式。重新打開，2 分鐘內自動接著下載完，沒有任何視窗。
13. 測試 repo 把套件改掉一個 byte。顯示「更新沒有完成：下載的更新檔不完整或被改過，沒有使用。之後會自動再試」。觸發 3 次自動再試後變成「上次更新沒有完成：…」和「再試一次」，之後不再自己下載。目前的版本照常用。
14. 測試 repo 把主程式索引改掉一個 byte。按「檢查更新」顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。
15. 測試 repo 先發布 `serial` 6，再發布一份重新簽過、`serial` 4 的舊版本。主程式不會出現舊版本，log 有一筆記錄。
16. 用發布指令替插件的測試 repo 簽一份插件索引，改名成 `host-index.json` 連同簽章放進主程式的測試 repo。按「檢查更新」顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。這條驗的是 `source`。
17. 測試 repo 發布 `format` 2 的主程式索引。「版本」區塊顯示「這一版沒辦法自動更新，請到 GitHub 下載新版」和「打開下載頁」，按了用瀏覽器打開 Releases 頁。
18. 讓 `Update.exe` 換不上去（例如換版本時從工作管理員結束 `Update.exe`），連續 3 次開機。第 3 次之後顯示「上次更新沒有完成：新版換不上去，詳細內容在 log」，之後開機不再試著換。每一次都打得開程式。
19. 把資料資料夾所在的硬碟塞滿到備份放不下。按「重新啟動並更新」後舊版重新打開，顯示「更新沒有完成：資料備份不了：…」，沒有換版本。
20. 從「應用程式與功能」解除安裝。`%LOCALAPPDATA%\DeskNotifierApp` 不見，`%LOCALAPPDATA%\DeskNotifier` 整個還在，認證管理員的密碼還在。registry 的 `Run`、`StartupApproved\Run`、`AppUserModelId\DeskNotifier` 和它指的 `CLSID` 都沒有了。登出再登入沒有錯誤。
21. 第 20 條之後重新跑 `Setup.exe`。設定、通知、插件、密碼都回來。
22. 在驗收用的另一台電腦，`Setup.exe --installto %LOCALAPPDATA%\DeskNotifier\x` 裝到資料資料夾底下一個空的子資料夾。程式不啟動，顯示第 8.3 節那句，資料資料夾裡原本的檔案都在、沒有新檔案。這條只驗空資料夾的情況。指到已經有東西的資料夾不驗，那是第 8.3 節講的擋不住的情況。
22-1. README 只寫點兩下 `Setup.exe` 安裝，沒有 `--installto` 的用法，有第 8.3 節那句警告。E12 找到限制 `--installto` 的參數時，發布指令產生的安裝檔有加上。【主控決定】
22-2. 主程式下載更新檔下載到一半時重開程式。`host-downloads` 裡的 `.part` 沒有被插件的啟動清理刪掉，2 分鐘後接著下載。`downloads` 裡沒有任何主程式的檔案。【主控決定】
22-3. 在通知 4000 則、每則都有 20,000 字內文的資料上，量一次換版本前備份的時間，寫進驗收紀錄。超過 15 秒時回報使用者（第 13 節）。
23. 解壓縮版和帶 `--data-folder` 的安裝版，「版本」區塊都顯示「這一份不是安裝版，不會自動更新」，log 沒有抓主程式索引的紀錄。
24. 插件畫面出現「需要更新主程式才能安裝」時，旁邊有「更新主程式」。按了換到「設定」畫面，看得到「版本」區塊。主程式換到新版後第一次啟動，不用等 2 分鐘就能裝那個插件。
25. 拔掉網路啟動程式。啟動速度和有網路時一樣，沒有任何錯誤視窗。啟動後 2 分鐘內 log 沒有任何連 GitHub 的紀錄。
26. 只用鍵盤可以完成：「檢查更新」「下載並更新」「再試一次」「重新啟動並更新」、勾「自動下載新版」、主視窗橫條的按鈕。
27. 每一種外觀組合裡，新加的文字、進度條對比至少 4.5，不能按的按鈕除外。
28. 發布指令：在有沒 commit 改動的 repo 拒絕。版本沒變大時拒絕。`CHANGELOG.md` 最上面一版和 `<Version>` 不一樣時拒絕。`--forbidden` 裡的字出現在打包結果時拒絕。金鑰的公鑰不在內建清單時什麼都不簽。full 套件裡沒有 `.pdb`，大小在 60 MB 以內。
29. 推標籤後 Actions 兩台都跑完，沒有任何寫入權限。標籤和 `<Version>` 不一樣時 Actions 失敗。草稿在改成正式之前，主程式抓不到新版。`check-published --host` 在改成正式後回報成功。
30. 在 `desk-notifier` repo、`host-index.json`、Release 說明、`Setup.exe`、`Portable.zip` 和套件裡搜尋，找不到私鑰、公司網址、帳號和維護者的 Windows 帳號名稱。
31. 「設定」畫面的匯出檔裡沒有「自動下載新版」。
32. 從瀏覽器下載 `Portable.zip`，解壓縮到一個新資料夾，點 `Desk Notifier.exe`。SmartScreen 照 README 的步驟過得去。程式打開，開始功能表和「應用程式與功能」都沒有「Desk Notifier」。程式在 portable 資料夾的 `current`，資料在 `%LOCALAPPDATA%\DeskNotifier`。
33. 第 32 條的 portable 版照第 6 到 9 條換到新版，結果一樣。`packages` 在 portable 資料夾裡。
34. 同一台電腦同時有安裝版和 portable 版。一份開著時打開另一份，出現第 14.1 節那句。portable 版換到新版後，安裝版的版本不變。解除安裝安裝版後，portable 版照樣打得開，開機啟動還指到 portable 版。
35. 照 README 移除 portable 版：關掉「開機時自動啟動」、刪掉資料夾、跑 README 的 PowerShell 指令。registry 的 `Run`、`StartupApproved\Run`、`AppUserModelId\DeskNotifier` 和它指的 `CLSID` 都沒有了，`%LOCALAPPDATA%\DeskNotifier` 和認證管理員的密碼還在。
36. 沒有新版時，用真的 Desk Notifier 開 20 次，量 `VelopackApp.Build().Run()` 加讀 `UpdatePendingRestart` 的時間。中位數不超過 150 毫秒（第 4 節），寫進驗收紀錄。
37. 安裝版第一次更新、portable 版第二次更新起，log 看得到 Velopack 下載 delta，不是 full 套件。量一次用 delta 組回完整版要多久，寫進驗收紀錄。

## 26. 自動測試要涵蓋

- **主程式索引**：第 9 節的表每個欄位各一個不合格的例子。`tag` 不等於 `v` 加 `version` 拒絕。沒有 full 拒絕。兩個 delta 拒絕。`format` 2 回報「格式比較新」。`serial` 變小不用、一樣但內容不同不用。插件索引拿來當主程式索引拒絕（`source`）。存檔後重開重新驗章。
- **共同的索引檢查**：抽出來之後，插件索引原本的測試全部照樣過。
- **自訂來源**：
  - `GetReleaseFeed` 不連網路（假的 `HttpMessageHandler` 收到任何請求就失敗）。
  - delta 的 `from` 等於 `packages` 裡最新的 full 版本才放 delta。第 10.2 節的例子（跑 0.5.0、0.5.1 已經下載好、抓到從 0.5.1 來的 0.5.2）放 delta。delta 從 0.5.0 來、或 `packages` 裡沒有 full 時只放 full。沒有驗過的索引回傳空的。
  - 交給 Velopack 的 `SHA256` 是大寫，索引裡存的照樣是小寫。
  - 啟動清理只刪 `host-downloads` 裡沒有下載工作對應的檔案，不碰 `downloads`。插件的啟動清理跑完後，`host-downloads` 裡的檔案都還在。
  - `DownloadReleaseEntry` 找不到檔名時丟例外、不下載。雜湊不對時不複製到 `localFile`。已經有完整的 `host-downloads/{file}` 時不連網路。
- **哪一份會更新**：不是安裝版、帶 `--data-folder`、帶 `--host-releases`、正常的安裝版、portable 版，五種情況各一個。
- **下載工作**：第 11.2 節的四個步驟、新版本取代舊工作、已經下載好同版或更新版時丟掉工作。「自動下載新版」開和關兩種情況。下載中關掉開關，這次照樣下完。
- **3 次規則**：沿用插件更新設計第 23 節的測試，換成主程式的工作。換版本失敗也算次數。
- **換版本的時機**（`Program` 裡的判斷寫成可以單獨測的函式）：
  - 有下載好的新版、拿到 `SingleInstance`：先備份再換，參數照原本的，拿掉 `--after`。
  - 帶 `-Embedding`：不換。
  - 沒拿到 `SingleInstance`：不換。
  - 按「重新啟動並更新」：參數用 `RestartArguments`。
  - `ExitChoice` 三種狀態誰先按誰算。
  - 「正在換到 0.5.1」的紀錄：下次啟動是 0.5.1 清掉，還是舊版算一次失敗，3 次後不再自動換。
- **備份**：`settings.json`、`plugins.json`、`notifications.dat`、`checkpoints`、`contents` 五樣都複製到，`contents` 底下每個連線的資料夾和檔名都和原本一樣。從備份複製回去之後，內文檔用原本的金鑰解得開。`.partial` 留在那裡時下次刪掉。只留一份。複製失敗時不換版本、留下原因、舊的備份還在。沒有 `contents` 資料夾（還沒收過有內文的通知）時照樣成功。
- **安裝位置的檢查**（第 8.3 節）：資料資料夾在安裝資料夾裡、安裝資料夾在資料資料夾裡、兩個一樣、互不包含，四種。路徑大小寫不同也要認得是同一個。
- **舊的那一份還開著**（第 14.1 節）：路徑在自己的資料夾（安裝資料夾或 portable 資料夾）外面時顯示說明，在裡面時照現在的行為。
- **解除安裝 hook**：用可以換掉的 registry 位置。四個位置都清掉。其中一個不存在或刪不掉時，其他照樣清、不丟例外。資料資料夾不存在時不建立。`Run` 和 `LocalServer32` 指到安裝資料夾外面（例如 portable 版）時不清，這時 `AppUserModelId` 也不清。
- **DeskKit 的解除通知登記**：照 DeskKit 的測試規則，用測試用的 registry 位置。
- **畫面**：第 12.1、12.2 節兩張表每一種狀態的文字和按鈕。常駐圖示選單只在「下載好」時多一項。「更新主程式」按鈕只在安裝版出現。
- **設定**：「自動下載新版」預設打開。舊的 `settings.json` 沒有這個欄位時當成打開。匯出時不包含。
- **發布指令**：`check` 的每一條規則各一個不合格的例子（照 PasswordKeeperExtension `tools/check.js` 的規則）。`notes` 只抄條列、不抄「要注意」。掃描找到禁用字串時停下來、什麼都不寫。`.config/dotnet-tools.json` 的 `vpk` 版本和 `Directory.Packages.props` 的 Velopack 版本不同時停下來。full 套件裡有 `.pdb` 或超過 60 MB 時停下來。`Setup.exe` 或 `Portable.zip` 沒產生時停下來。簽完用內建公鑰清單驗得過。

## 27. 留給實作的人決定

- 新類別的名稱、放在哪個資料夾、介面怎麼切。條件：Velopack 只在 `DeskNotifier.App`，索引的檢查在 `DeskNotifier.Core`。
- `host-update.json` 的欄位名稱和型別。
- 「自動下載新版」在 `settings.json` 的欄位名稱。
- 「版本」區塊裡狀態、`notes`、勾選的間距，照「設定」畫面現有的 `Spacing`。
- 常駐圖示選單怎麼加減一項。
- `--forbidden` 檔案的格式細節（例如 `#` 開頭是註解）。
- Actions 怎麼從 annotated tag 讀出 `deskkit` 的 commit。
- 測試怎麼切。第 26 節列的都要有。

## 28. 我自己決定的事

使用者沒有明講、這份設計替使用者決定的事，看的時候請特別確認：

1. 動手前的實驗列 12 項（後來加上 portable 版的 P1 到 P5），E1、E3、E4、E6 是必要條件，不過就停下來回報，退路是方案 C。
2. 關掉 Velopack 的「下次啟動自動換」，改在 `Program.Main` 拿到 `SingleInstance` 之後自己換，換之前先備份。
3. 點舊通知叫起來的那一次不換版本。
4. 插件的「重新啟動」遇到下載好的主程式新版，也一起換。
5. 換版本後還是舊版，算一次失敗，3 次後不再自動換。
6. 只有「安裝版或 portable 版、預設資料資料夾」那一份會更新。帶 `--data-folder` 的不檢查也不換。
7. 安裝版檢查安裝資料夾和資料資料夾互不包含，不合格就不啟動。這只擋得住裝到空資料夾的情況，指到已經有東西的資料夾看下面主控決定第 1 條。
8. 主程式索引多一個 `sha1` 欄位轉交給 Velopack。照協調者讀的原始碼，Velopack 只在 SHA256 是空的時候才用 SHA1，E2 照預期的話就拿掉。
9. delta 只放「從上一版來的」一個，`from` 等於 `packages` 裡最新的 full 版本才用，不然下載 full。原本寫「等於目前的主程式版本」，協調者讀了原始碼後更正，見第 10.2 節。
10. 主程式套件的逾時：整次 30 分鐘，30 秒沒資料就停。
11. 「自動下載新版」的字和位置：放在「版本」區塊最下面，預設打開，不在匯出匯入裡。下載中關掉，這一次照樣下完。
12. 「版本」區塊放在「設定」畫面「匯出和匯入設定」後面、「開發者」前面（使用者 2026-12-09 決定「開發者」放最下面），用 Fluent 內建的 `ProgressBar`。
13. 第 12.1 節所有狀態的文字和按鈕，包含「已經是最新版」「準備 0.5.1…」「打開下載頁」。
14. 主視窗橫條在「自動下載新版」打開時，只在「下載好」時出現。下載中和失敗只在「版本」區塊顯示。橫條沒有「知道了」。
15. 常駐圖示選單只在「下載好」時多一項，有新版但還沒下載時不出現。
16. 插件畫面「需要更新主程式才能安裝」旁邊的按鈕叫「更新主程式」，按了換到「版本」區塊。
17. 主程式新版第一次啟動時，馬上在背景抓一次插件索引。
18. 打開「設定」畫面不另外抓主程式索引。
19. 不做「跳過這一版」和「取消下載」。
20. 備份 `settings.json`、`plugins.json`、`notifications.dat`、`checkpoints`，加上主控決定第 2 條的 `contents`。先寫 `.partial` 再改名。備份失敗就不換版本。備份超過 15 秒時回報使用者。
21. 從解壓縮版搬過來時，舊的那一份還開著，安裝版或 portable 版顯示第 14.1 節那句說明，不替使用者結束舊的。
22. 開機啟動指 `current\DeskNotifier.exe`，不指小啟動檔，沿用現有的程式不改。
23. 通知登記的路徑看 E7 結果，不會自己改寫的話，安裝版第一次啟動先刪掉舊的登記。
24. 解除安裝不清 Windows「通知」設定裡的開關，保留使用者的偏好。
25. 解除系統通知登記的元件抽進 `DeskKit.UI`。
26. 捷徑只放開始功能表，不放桌面。
27. full 套件 60 MB 當打包的上限，發布指令檢查。
28. Velopack 套件和 `vpk` 寫死同一個版本，發布指令檢查。
29. `CHANGELOG.md` 從 0.5.0 開始寫，之前的版本不補。`notes` 只抄條列，「要注意」只放 Release 說明。
30. 1.0.0 之前「舊資料不能沿用」加第二碼。
31. 版本紀錄只寫 `CHANGELOG.md`，不像 PasswordKeeperExtension 另外有一份程式裡的版本紀錄。
32. 一致性檢查做成發布指令的 `check` 子指令，Actions 也跑它。
33. 發布指令先跑完整的測試才打包，並自動掃描帳號名稱、家目錄、電腦名稱和 `--forbidden` 清單。
34. annotated tag 的訊息記 `deskkit` 的 commit，Actions 用同一個 commit 編譯和測試。
35. Actions 檔名是 `release-check.yml`，Windows 和 macOS 都跑，沒有寫入權限。平常 push 的 CI 不在這次範圍。
36. 發布出錯時的處理方式（第 19.2 節），包含「改成正式後檔案有問題就發下一個版本，不補檔案」。
37. `vpk` 產生的 `releases.win.json`、`assets.win.json` 不上傳。
38. `--host-releases` 的那一份，開機啟動和換版本後都帶同一個參數。驗收在另一台沒裝過 Desk Notifier 的電腦做（使用者 2026-12-08 決定）。
39. 新加 `desk-notifier/CONTRIBUTING.md` 放發布流程。
40. 改名 `DeskNotifier.Release` 是子專案 4 的第一個工作，單獨一個 commit，不留舊名稱的轉接。
41. Velopack 的 log 接到現有的 `FileLog`，來源寫「更新」。
42. E12 的結果不擋動手，只決定發布指令多不多加一個參數。
43. portable 版的資料資料夾照舊是 `%LOCALAPPDATA%\DeskNotifier`，不放進 portable 資料夾（第 8.4 節）。【已決定，使用者 2026-12-08】
44. 同一台電腦有安裝版和 portable 版時，解除安裝 hook 只清指到安裝資料夾的開機啟動和通知登記（第 15 節）。【已決定，使用者 2026-12-08】
45. portable 版的移除只寫在 README：關掉開機啟動、刪資料夾、跑一段 PowerShell 清通知登記。程式不做「清除登記」的按鈕（第 15.1 節）。【已決定，使用者 2026-12-08】
46. README 提醒 portable 版要解壓縮到只有自己能寫入的資料夾，不要直接蓋掉舊的解壓縮資料夾（第 8.4、14 節）。【已決定，使用者 2026-12-08】
47. 主程式索引加 `portable` 欄位，記 `Portable.zip` 的 SHA-256，給 README 和 Release 說明對（第 9 節）。【已決定，使用者 2026-12-08】

下面五條是【主控決定】，協調者看過實作檢查後決定的，不是使用者決定的，也請一起確認：

1. `Setup.exe --installto` 指到已經有東西的資料夾時，Velopack 會在我們的程式跑之前換掉那個資料夾，當成已知的風險。文件一律不提 `--installto` 的用法，README 只寫點兩下安裝並加一句警告。第 8.3 節的啟動檢查保留，擋裝到空資料夾的情況。加 E12，找得到限制的參數就用上。第 4 節的「不能變成的樣子」改成「我們的程式刪掉資料」，並寫明這個例外。（第 4、6.2、8.3、21、25 節）
2. 換版本前的備份加上 `contents` 資料夾，也就是子專案 2「閱讀內文」的內文檔。（第 8.2、13、20、25、26 節）
3. 主程式的更新檔放自己的 `host-downloads` 資料夾，有自己的下載工作和清理。不改已經同意的插件更新設計，插件的清理永遠不碰 `host-downloads`。（第 8.2、10.2、11.2、19.1、26 節）
4. 這個子專案的實作計畫，等子專案 3 併進 `main` 之後才寫。文中子專案 3 的名稱都是暫定的。（開頭的前提）
5. `desk-notifier` 會公開，這是使用者既定的規則，不再是要問使用者的事。`OWNER` 等 repo 推上 GitHub 時填。主設計第 101 行照樣要改。（第 9、24 節）

## 29. 還沒驗證的事

E1 到 E12、P1 到 P5 在 2026-12-08 跑過，結果寫在 `docs/stage4-installer-probe.md`。下表靠這些實驗確認的列留著對照，表最後幾列是實驗後新發現、還沒驗的。

| 事情 | 怎麼確認 |
|---|---|
| 自訂來源能不能完全取代 Velopack 的下載 | E1 |
| Velopack 一定要 SHA1 嗎、會不會比 SHA256。協調者讀原始碼的預期：SHA256 要大寫、分大小寫比，SHA1 只在 SHA256 是空的時候比，不分大小寫 | E2 |
| `WaitExitThenApplyUpdates` 的 `restartArgs` 會不會原樣傳給新版、換版本要幾秒。參數型別已經確認是 `string[]?`，方法是 `WaitExitThenApplyUpdates(VelopackAsset? toApply, bool silent = false, bool restart = true, string[]? restartArgs = null)`，不用再查 | E3 |
| 解除安裝只刪安裝資料夾 | E4 |
| 解除安裝時程式還開著，Velopack 會不會先結束程式 | E4 加開著程式再解除安裝 |
| 解除安裝 hook 能不能清 registry、會不會超過 30 秒 | E5 |
| `Update.exe` 換到一半中斷，程式還開得起來 | E6 |
| `Avalonia.Labs.Notifications` 會不會每次啟動改寫通知登記的路徑、刪掉後會不會重新登記 | E7 |
| `.pdb` 確實被排除、full 套件多大 | E8 |
| delta 多大、`vpk` 算 delta 需要上一版的哪些檔案 | E9 |
| 啟動多花多少時間 | E10 |
| `Setup.exe` 會不會載入旁邊的 DLL | E11 |
| `vpk pack` 或 `Setup.exe` 能不能關掉或限制 `--installto` | E12 |
| 換版本前備份 4000 則、每則 20,000 字內文要多久 | 第 25 節第 22-3 條 |
| Velopack 小啟動檔會不會轉交參數 | 這次不靠它（第 14.2 節），不用驗 |
| Velopack 組回完整版時中斷，鎖會不會殘留 | E1 的程式在 `DownloadUpdatesAsync` 中途結束，再跑一次。2026-12-08 驗過：留下 `.partial`，再跑一次照樣用 delta 換好 |
| Velopack 的 log 檔放哪裡、怎麼接到 `FileLog` | E1 順便看 |
| `releases/download` 轉址後的主機支不支援 `Range` 和 `If-Range` | 和插件更新設計一起，在真的 GitHub 上下載一個 50 MB 的 Release 檔，中途斷線再接 |
| 程式自己下載的更新檔不會觸發 SmartScreen | 第 25 節第 6 條 |
| 草稿 Release 不會出現在 `latest/download/`，改成正式後馬上出現 | 第 25 節第 29 條，在測試 repo 先做一次 |
| `gh release create --draft` 之後 `gh release edit --draft=false --latest` 會不會讓 `latest/download/` 穩定指到新的 Release | 同上 |
| Velopack 依賴哪些套件、有沒有已知漏洞 | 加套件後看 `dotnet list package --include-transitive` 和 `NuGetAudit` 的結果 |
| Smart App Control 開著的電腦裝不裝得起來 | 主設計第 14 節第 1 步，找一台開著的電腦試 |
| SignPath Foundation 的條件（第三方套件授權、是不是一定要在 CI 打包） | 發布第一版之後申請時確認 |
| 每個版本第一次解開到新資料夾要 10 到 13 秒，之後 1 到 3 秒。是不是防毒軟體在掃新檔案 | 實作後用真的套件，在同事電腦量「重新啟動並更新」到新版打開要多久 |
| portable 資料夾沒有寫入權限時，更新會怎樣 | 把 portable 資料夾設成唯讀，再換一次版本 |
| portable 資料夾搬走後、還沒打開前登入 Windows，開機啟動找不到程式時會不會跳錯誤視窗 | 實作後試一次 |
| 從瀏覽器下載的 `Portable.zip` 解壓縮後，SmartScreen 會不會擋 `Desk Notifier.exe` | 第 25 節第 32 條 |

## 來源

- Velopack：[Integrating Overview](https://docs.velopack.io/integrating/overview)、[Windows Overview](https://docs.velopack.io/packaging/operating-systems/windows)、[Uninstalling](https://docs.velopack.io/integrating/uninstalling)、[Shortcuts](https://docs.velopack.io/integrating/shortcuts)、[UpdateManager](https://docs.velopack.io/reference/cs/Velopack/UpdateManager)、[IUpdateSource](https://docs.velopack.io/reference/cs/Velopack.Sources/IUpdateSource)、[VelopackApp](https://docs.velopack.io/reference/cs/Velopack/VelopackApp)、[VelopackAsset](https://docs.velopack.io/reference/cs/Velopack/VelopackAsset)、[Hooks](https://github.com/velopack/velopack.docs/blob/master/docs/integrating/hooks.mdx)、[vpk pack（Windows）說明](https://github.com/velopack/velopack.docs/blob/master/docs/reference/cli/content/vpk-windows.mdx)、[Packaging Overview](https://github.com/velopack/velopack.docs/blob/master/docs/packaging/overview.mdx)、[Setup.exe 說明](https://github.com/velopack/velopack.docs/blob/master/docs/reference/cli/content/setup-windows.mdx)、[Distributing Overview（releases.win.json 的格式）](https://github.com/velopack/velopack.docs/blob/master/docs/distributing/overview.mdx)
- GitHub CLI：[gh release create](https://cli.github.com/manual/gh_release_create)
- 其他來源看[研究報告](2026-12-07-installer-and-self-update.md)最後的「來源」。
