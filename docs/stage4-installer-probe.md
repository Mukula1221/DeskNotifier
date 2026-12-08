# 安裝檔實驗

子專案 4 要用 Velopack 做安裝檔和主程式自我更新。Velopack 是一套工具，幫 .NET 桌面程式產生安裝檔 `Setup.exe`，以及負責換版本的 `Update.exe`。

動手前，設計（`.superpowers/research/2026-12-07-installer-design.md` 第 6.2 節）規定先用一支小程式跑 12 個實驗。E1、E3、E4、E6 是必要條件，任何一個沒過，就不用 Velopack，改走研究報告的方案 C。

使用者決定安裝版和 portable 版都提供之後，再加 P1 到 P5 驗 portable 版。portable 版是把 Release 上的 `Portable.zip` 解壓縮到自己選的資料夾，不用安裝，Velopack 一樣會替它換版本。

實驗用的小程式是 `probe/InstallerSpike`，名稱是 `DeskNotifierSpike`。它有自己的安裝資料夾和資料資料夾，不碰 Desk Notifier 的資料。

## 怎麼跑

在目前登入的 Windows 帳號跑，不需要系統管理員權限。Velopack 只裝到 `%LOCALAPPDATA%` 底下。

1. 在 `desk-notifier` 資料夾打包：

   ```powershell
   pwsh probe/InstallerSpike/build.ps1
   ```

   `build.ps1` 打包實驗程式 1.0.0、1.0.1，和真的 Desk Notifier 0.5.0、0.5.1。每一版都產生 `Setup.exe` 和 `Portable.zip`，1.0.0 的兩個檔另外留一份給實驗用。它也量 E8、E9 和 E12 的一部分，結果寫在 `artifacts\installer-probe\results\host-results.md`。

2. 跑實驗，全部跑完大約 20 分鐘：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File probe\InstallerSpike\sandbox\run-experiments.ps1 -Root <desk-notifier 的完整路徑>\artifacts\installer-probe
   ```

   - 加 `-Only E` 只跑 E 開頭的實驗，加 `-Only P` 只跑 portable 版的 P1 到 P5。
   - 結果寫在 `artifacts\installer-probe\results\run-results.md`，log 在同一層的 `logs`。
   - E7 會打開 Desk Notifier 三次，每次 20 秒後自己關掉。它用 `--data-folder` 換一個資料夾啟動，所以登記的名稱是 `DeskNotifier-` 加 8 碼，跟平常用的那一份分開。腳本只關掉實驗資料夾裡的程式，只刪自己登記的值。
   - 腳本最後會清掉實驗留下的東西：解除安裝實驗程式，刪掉開始功能表捷徑、測試用的 registry 值、資料資料夾、實驗資料夾（包含 portable 資料夾）、Velopack 為實驗程式寫的 log。

3. 讀完結果後刪掉整個 `artifacts\installer-probe`。

腳本不給 `-Root` 時，用 Windows 沙箱裡的路徑（`C:\probe`、`C:\results`），給沙箱用的設定檔是 `build.ps1` 產生的 `installer-probe.wsb`。

## 結果

2026-12-08 在使用者的電腦跑，Windows 11（10.0.26300），Velopack 和 `vpk` 1.2.161。

必要條件 E1、E3、E4、E6 都過了，可以用 Velopack。portable 版的 P1 到 P4 也都過了，portable 版換版本和安裝版一樣可靠。E10 沒過，使用者決定接受，設計的上限改成 150 毫秒。delta 用得到，第一次跑時沒用到是實驗步驟造成的（見 E1）。

| 編號 | 確認什麼 | 結果 |
|---|---|---|
| E1 | 自訂來源能不能取代 Velopack 自己的下載 | 過，`packages` 裡有上一版的 full 套件時會用 delta |
| E2 | Velopack 對雜湊的要求 | 和預期一樣 |
| E3 | 背景換版本時沒有視窗，參數原樣保留 | 過 |
| E4 | 裝在哪裡，解除安裝後資料資料夾還在 | 過 |
| E5 | 解除安裝 hook 清得掉 registry | 過 |
| E6 | 換到一半強制結束 `Update.exe`，還打得開 | 過，20 次都打得開 |
| E7 | 通知登記的路徑會不會跟著程式位置改 | 每次啟動都改寫 |
| E8 | 套件裡沒有 `.pdb`，不超過 60 MB | 過，49.5 MB |
| E9 | delta 多大，要上一版的哪些檔案 | 0.1 MB，只要上一版的 full 套件 |
| E10 | 啟動多花的時間不超過 50 毫秒 | 沒過，中位數 94 到 144 毫秒，使用者決定接受 |
| E11 | `Setup.exe` 不會載入同一個資料夾裡的 DLL | 過 |
| E12 | 能不能關掉或限制 `--installto` | 不能，而且會刪掉目標資料夾裡原本的檔案 |
| P1 | portable 版解壓縮後就能用 | 過 |
| P2 | portable 版背景換版本，參數原樣保留 | 過 |
| P3 | portable 版換到一半強制結束 `Update.exe`，還打得開 | 過，20 次都打得開 |
| P4 | 安裝版和 portable 版同時存在，互不影響 | 過 |
| P5 | 刪掉 portable 資料夾後留下什麼 | 開機啟動、通知登記、資料資料夾、Velopack 的 log 都留著 |

### E1 自訂來源

- `FolderSource` 給的清單有 1.0.0 full、1.0.1 delta、1.0.1 full。Velopack 從 1.0.0 換到 1.0.1 時，透過 `FolderSource` 的 `DownloadReleaseEntry` 下載，結果是「待換的版本 1.0.1」。
- 下載到一半結束程式：`packages` 裡留下 `DeskNotifierSpike-1.0.1-full.nupkg.partial`。再跑一次就正常下載完，鎖沒有殘留。
- 第一次跑時，清單裡有 1.0.1 的 delta，Velopack 還是下載 1.0.1 的 full 套件。原因是實驗步驟，不是 Velopack 的問題：
  - Velopack 組 delta 時，拿 `packages` 裡最新的 full 套件當底。`packages` 裡沒有 full 套件時，log 寫「There is no local/base package available for this update, so delta updates will be disabled.」，改下載 full（Velopack 1.2.161 `UpdateManager.cs` 的 `CreateDeltaUpdateStrategy`）。
  - 每次下載成功後，Velopack 刪掉 `packages` 裡其他套件，只留新版的 full 套件（同一個檔的 `CleanPackagesExcept`）。
  - 實驗為了重複測，每次都刪掉剛下載的 1.0.1 套件。E2 在 E1 之前跑，第一次下載成功時，Velopack 就把安裝時帶的 1.0.0 full 套件刪了，之後 `packages` 一直是空的。這一段是從原始碼和實驗順序推斷的，當時的 log 已經刪了，沒有逐行對過。
- 同一天另外用 portable 版重跑一次，不安裝：
  - `packages` 是空的：下載 1.0.1 的 full 套件，`deltas=0`。
  - 先把 1.0.0 的 full 套件放進 `packages`：下載 1.0.1 的 delta，`deltas=1`。Velopack 用 delta 組回 1.0.1 的 full 套件，花 5 秒，之後刪掉 1.0.0 的 full 套件和 delta。
- 正常使用時，安裝版裝好就有 full 套件，第一次更新就用 delta。依據是 E2 第一次跑時 log 寫的是「Unable to find any delta matching」，Velopack 要先找到 `packages` 裡的 full 套件才會走到這一句。Velopack 原始碼的註解也寫只有安裝檔會帶 full 套件。安裝版第一次更新實際用 delta，留到驗收第 37 條確認。portable 版的 `Portable.zip` 裡沒有 full 套件，第一次更新一定下載 full 套件（Desk Notifier 49.5 MB），之後才用 delta。
- 用 delta 組回完整版時結束程式：下載完 0.5 秒和 2 秒後各結束一次。`packages` 裡留下 `1.0.1-full.nupkg.partial`、delta 和 1.0.0 的 full 套件，`Update.exe` 也跟著結束。再跑一次，照樣用 delta 組好，結果是「待換的版本 1.0.1」，鎖沒有殘留。

### E2 雜湊

| 給的雜湊 | 結果 |
|---|---|
| SHA1 和大寫 SHA256 都給 | 成功 |
| 只給大寫 SHA256 | 成功 |
| 只給小寫 SHA256 | `ChecksumFailedException`，沒有待換的版本 |
| 給錯的 SHA256 | `ChecksumFailedException`，沒有待換的版本 |
| SHA256 空的，只給小寫 SHA1 | 成功 |

- SHA256 要大寫，而且分大小寫比對。只給大寫的 SHA256 就夠，主程式索引的 `sha1` 欄位可以拿掉（設計第 6.2 節的 E2 說明）。
- 比對失敗時，例外訊息會列出兩邊的雜湊和 `.partial` 檔的完整路徑。

### E3 背景換版本

- `WaitExitThenApplyUpdates(silent: true, restart: true, restartArgs: ["--background", "--x", "a b"])` 之後，新版 1.0.1 拿到的參數是 `[--background][--x][a b]`，含空白的參數也一樣。
- 從舊版結束到新版啟動 3.6 秒。
- 全程沒有出現視窗。

### E4 安裝位置

- 裝在 `%LOCALAPPDATA%\DeskNotifierSpike`，也就是 `%LOCALAPPDATA%\{packId}`。裡面有 `current`、`packages`、`Update.exe` 和一個小啟動檔 `Desk Notifier Spike.exe`。啟動檔的名稱是 `--packTitle`。
- 開始功能表捷徑是 `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Desk Notifier Spike.lnk`。
- 程式開著時解除安裝：Velopack 先結束程式，再刪掉安裝資料夾和捷徑，花 4.5 到 9.5 秒。資料資料夾和裡面的標記檔都還在。

### E5 解除安裝 hook

- `OnBeforeUninstallFastCallback` 裡刪掉四處 registry：開機啟動、工作管理員的啟動開關、點通知叫起程式的登記、通知認得程式的名稱。解除安裝後四處都找不到。
- hook 花 5 毫秒，沒有出現視窗。

### E6 換到一半中斷

- 完整換一次版本時，`Update.exe` 跑大約 3.5 秒。
- 在這 3.5 秒內平均挑 20 個時間點強制結束 `Update.exe`，之後從開始功能表打開。20 次都打得開，開起來的不是舊版就是新版。

### E7 通知登記的路徑

- 從資料夾 a 啟動，`LocalServer32` 記的是 a 的 `DeskNotifier.exe`。再從資料夾 b 啟動，改成 b。
- 刪掉登記後再啟動，又登記回來，CLSID 不變。
- `Avalonia.Labs.Notifications` 每次啟動都改寫路徑。設計第 14.3 節照「每次啟動自己會改」的做法。

### E8、E9 打包

- 真的 Desk Notifier 0.5.0：publish 資料夾 237 個檔案、206.3 MB。full 套件 49.5 MB，裡面沒有 `.pdb`。`Setup.exe` 56.6 MB，`Portable.zip` 49.5 MB。
- 只改版本號打 0.5.1，delta 0.1 MB。輸出資料夾裡只放 0.5.0 的 full 套件，`vpk` 就算得出 delta，不需要上一版的其他檔案。
- 打包要加 `--runtime win-x64`，不然 `vpk` 預設打成 x86。
- Velopack 1.2.161 在 `net10.0-windows` 沒有帶進其他套件，`dotnet list package --vulnerable` 沒有找到漏洞。

### E10 啟動多花的時間

- 量的是 `VelopackApp.Build().Run()`、建立 `UpdateManager`、讀 `UpdatePendingRestart` 三步加起來。
- 跑了兩次，每次 20 回。第一次中位數 94.75 毫秒，第二次 143.55 毫秒。
- 第二次有拆開量：`VelopackApp.Run()` 138.75 毫秒，建立 `UpdateManager` 1.1 毫秒，讀 `UpdatePendingRestart` 幾乎不花時間。時間都花在 `VelopackApp.Run()`。
- `VelopackApp.Run()` 為什麼要這麼久，沒有查。這台電腦的資安軟體會不會拖慢它，也沒有查。
- 使用者 2026-12-08 決定接受，設計第 4 節的上限改成 150 毫秒，實作後用真的 Desk Notifier 再量。

### E11 下載資料夾的 DLL

在 `Setup.exe` 旁邊放一個 0 位元組的 `version.dll` 再安裝，結束代碼 0，裝好了。`Setup.exe` 沒有載入旁邊的 DLL。

### E12 `--installto`

- `vpk pack` 和 `Setup.exe` 都沒有關掉或限制 `--installto` 的參數。`Setup.exe` 1.2.161 的參數只有 `--silent`、`--verbose`、`--log`、`--installto`、`--help`，以及 `--` 後面接給程式的參數。
- `Setup.exe --silent --installto <資料夾>` 裝到一個放了 `marker.txt` 的資料夾：結束代碼 0，`marker.txt` 被刪掉，資料夾裡只剩 Velopack 的檔案。照設計第 8.3 節，在 README 警告不要用 `--installto` 指到放了東西的資料夾。

### P1 portable 版解壓縮後就能用

- `Portable.zip` 解壓縮後，最上層有 `current`、`.portable`、`Update.exe` 和小啟動檔 `Desk Notifier Spike.exe`。`.portable` 是空檔，Velopack 靠它認出 portable 版。
- 程式裡 `UpdateManager.IsInstalled` 和 `IsPortable` 都是 true。點小啟動檔打開的是 1.0.0。
- 解壓縮和打開之後，電腦裡只多了實驗程式自己的資料資料夾和 Velopack 的 log。開始功能表、「應用程式與功能」、registry 都沒有多東西。

### P2 portable 版背景換版本

- 和 E3 同樣的做法，新版 1.0.1 拿到的參數是 `[--background][--x][a b]`，全程沒有視窗。
- 從舊版結束到新版啟動 3.7 秒。
- 新版在 portable 資料夾的 `current` 裡。下載的套件放在 portable 資料夾的 `packages`，不放在 `%LOCALAPPDATA%`。
- 下載的是 full 套件。portable 版第一次更新沒有底可以組 delta（見 E1）。

### P3 portable 版換到一半中斷

- 和 E6 同樣的做法，從 portable 資料夾的小啟動檔打開。
- 先完整換兩次，第二次 `Update.exe` 跑 3.5 秒。在這段時間裡平均挑 20 個時間點強制結束 `Update.exe`。16 次真的在它跑到一半時結束，另外 4 次它已經跑完。
- 20 次都打得開，開起來的不是舊版就是新版。

### P4 安裝版和 portable 版同時存在

- portable 版是 1.0.1 時，用 `Setup.exe` 裝 1.0.0。裝好後安裝版是 1.0.0，portable 版還是 1.0.1。
- portable 版換一次版本，安裝版的版本不變。開始功能表的捷徑指到安裝版的 `current`。
- 解除安裝安裝版之後，portable 版照樣打得開。

### P5 刪掉 portable 資料夾後留下什麼

portable 版寫入開機啟動和通知登記後，刪掉整個 portable 資料夾。下面這些都還在：

- 開機啟動（`Run`）和工作管理員的啟動開關（`StartupApproved\Run`）。
- 點通知叫起程式的登記（`CLSID`）和通知認得程式的名稱（`AppUserModelId`）。
- 資料資料夾。
- `%LOCALAPPDATA%\velopack` 裡的 log。portable 版的 Velopack log 也寫在這裡，不寫在 portable 資料夾。

portable 版沒有解除安裝，解除安裝 hook 不會跑。所以 README 要寫怎麼手動清（設計第 15.1 節）。

### 每個版本第一次解開比較慢

同一天第一次跑 portable 實驗時，每個版本第一次解開到新資料夾都很慢：P2 從舊版結束到新版啟動 19.7 秒，P3 完整換一次 `Update.exe` 跑 14.6 秒。同一個資料夾之後再換，都在 1 到 4 秒。懷疑是資安軟體掃描新解開的檔案【未驗證】。真的 Desk Notifier 比實驗程式大很多，換版本可能要更久。

### Velopack 的 log

- `Setup.exe` 寫 `%LOCALAPPDATA%\velopack\velopack.log`。這個檔所有用 Velopack 的程式共用。
- 程式裡的 Velopack 和 `Update.exe` 寫 `%LOCALAPPDATA%\velopack\velopack_{packId}.log`，安裝版和 portable 版都一樣。程式沒有安裝時，寫到共用的 `velopack.log`。
- 解除安裝後，兩個 log 都還在。

### 實驗留下的東西

E 和 P 的實驗跑完後，都比對過跑之前記下的狀態：開機啟動、工作管理員的啟動開關、通知認得程式的名稱、點通知叫起程式的登記、解除安裝清單、開始功能表捷徑、`%LOCALAPPDATA%` 底下的 Velopack 和實驗程式資料夾，都跟跑之前一樣。E1 的 delta 重跑只用到暫存資料夾、實驗程式的資料資料夾和 Velopack 的 log，跑完都刪了。
