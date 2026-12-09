# 前提驗證的測試程式

這裡的程式只用來確認 Desk Notifier 做不做得成，不是正式產品。

## ConnectionProbe：連線測試

測三件事：

1. 電腦會不會擋下沒有簽章的程式和插件檔。
2. 你的帳號能不能用 IMAP 收信，收信後信件是不是還保持未讀。
3. 你的帳號能不能登入 Mattermost 並即時收到訊息，收到後是不是還保持未讀。

密碼輸入時不會顯示，只用在這次測試，不會存檔。登入失敗只會試一次。報告不含帳號、密碼、網址，可以直接複製給別人看。

### 在自己的電腦測（Windows）

1. 打開 `artifacts/probe-win`，執行 `ConnectionProbe.exe`。
2. 問到「要測信箱嗎？」時輸入 `y`，再填信箱網址、帳號、密碼。
3. 出現「請從別的信箱寄一封信給自己」時照做，先不要打開信箱網頁。最多等 5 分鐘。
4. 問到「要測 Mattermost 嗎？」時輸入 `y`，再填網址、帳號、密碼。
5. 問到「現在有人可以私訊你嗎？」時，有人幫忙就輸入 `y`，沒有就輸入 `n`。然後照畫面的說明，請對方私訊你，或在網頁上傳一則訊息給自己。最多等 5 分鐘。
6. 用滑鼠選取最後的測試報告，按右鍵複製，再按 Enter 關閉。

途中要停止，按 Ctrl+C。程式會先登出，再印出目前的報告。

### 請同事測（Windows）

只測第 1 項，不需要任何帳號密碼。

1. 把 `ConnectionProbe.exe` 放到公司的雲端硬碟，讓同事用瀏覽器下載。不要用信件寄，很多信箱會擋執行檔。也不要用隨身碟複製，因為 Windows 只檢查下載來的檔案，用隨身碟測不出真實情況。
2. 同事執行後，如果出現「Windows 已保護您的電腦」，按「其他資訊」，再按「仍要執行」。沒有「仍要執行」可以按的話，記下來。
3. 問到要不要測信箱和 Mattermost 時，都輸入 `n`。
4. 複製測試報告，並記下過程中出現過哪些警告。程式完全打不開的話，拍下或記下畫面上的訊息。

### 在 Mac 上測（Apple 晶片）

1. 把 `artifacts/probe-mac/ConnectionProbe` 複製到 Mac，例如放在「下載項目」。
2. 打開「終端機」，執行：

   ```bash
   cd ~/Downloads
   chmod +x ConnectionProbe
   ./ConnectionProbe --machine-only
   ```

3. 如果系統擋下來，到「系統設定 > 隱私權與安全性」，在下方按「強制打開」，再執行一次。
4. 複製測試報告，並記下系統擋了幾次、怎麼放行。

## ShellTrial：常駐圖示、系統通知、介面樣張

### Windows

打開 `artifacts/shell-win`，執行 `ShellTrial.exe`，會出現「Desk Notifier 測試」視窗。右下角也會多一個綠色鈴鐺，Windows 通常會把它收進「^」裡面。用視窗上的按鈕，或在圖示上按右鍵，逐項確認：

1. 「跳一則通知」會跳出通知，也會留在通知中心。
2. 「更新同一則通知」會改掉原本那則，不會多一則。
3. 「收回通知」後，通知中心裡也不見了。
4. 再跳一則，點下去會打開瀏覽器，視窗上也會顯示收到了。
5. 通知收進通知中心後再點，也會打開瀏覽器。
6. 「切換成異常圖示」會變成橘色驚嘆號，看得出差別。

### Mac（Apple 晶片）

1. 把 `artifacts/shell-mac` 資料夾和 `probe/make-mac-app.sh` 複製到 Mac 的「下載項目」。
2. 打開「終端機」，執行：

   ```bash
   cd ~/Downloads
   bash make-mac-app.sh shell-mac
   open "Desk Notifier Trial.app"
   ```

3. 如果系統擋下來，到「系統設定 > 隱私權與安全性」，在下方按「強制打開」，再執行一次 `open` 那行。
4. 圖示在上方選單列，按一下就出現選單。第一次跳通知時，系統會問允不允許，請按允許。
5. 照 Windows 的項目逐項確認，並記下系統擋了幾次、怎麼放行。

### 介面樣張

在 ShellTrial 的視窗按「打開介面樣張」。上方可以切換風格、明暗、主題色、排列。內容是假資料，按一則通知代表「看過了」，會從清單消失。「插件」和「設定」只是擺樣子，還沒有畫面。

想知道的是：預設要用哪一種、字的大小和間距舒不舒服、哪裡要調整。

## InstallerSpike：安裝檔實驗

子專案 4 動手前，用一支小程式試 Velopack 的安裝、換版本和解除安裝。在目前登入的 Windows 帳號跑，跑完腳本會清掉留下的東西。步驟在 [docs/stage4-installer-probe.md](../docs/stage4-installer-probe.md)。

## SandboxProbe：插件沙箱實驗

插件改成獨立程序之前，確認 Windows 的沙箱 AppContainer 能不能擋住惡意插件。結果在 [docs/plugin-sandbox-probe.md](../docs/plugin-sandbox-probe.md)。

程式要放在可以改權限的資料夾，實驗會替那個資料夾加上 AppContainer 的讀取權限。所以先打包到暫存區，不要直接在 repo 裡跑。在 `desk-notifier` 資料夾執行：

```powershell
dotnet publish probe/SandboxProbe -c Release -r win-x64 --self-contained -o $env:TEMP\sandbox-probe\app
```

```powershell
& $env:TEMP\sandbox-probe\app\SandboxProbe.exe --plugin ..\desk-notifier-plugins\artifacts\Mail2000-0.3.1.dnplugin --target 主機:port
```

- `--plugin` 和 `--target` 可以給好幾個，也可以都不給。
- `--target` 測 TCP 連不連得上，報告只寫「目標 1」，不寫主機名稱。
- 報告印在畫面上。跑完會刪掉測試用的 AppContainer、測試密碼和測試機碼。`%TEMP%\sandbox-probe` 資料夾要自己刪。

## 跑測試

`ConnectionProbe.Tests` 和 `ShellTrial.Tests` 不在 `DeskNotifier.slnx` 裡，平常跑全部測試時不會跑到。改到這裡的程式時，在 `desk-notifier` 資料夾單獨跑：

```bash
dotnet test --project probe/ConnectionProbe.Tests/ConnectionProbe.Tests.csproj
dotnet test --project probe/ShellTrial.Tests/ShellTrial.Tests.csproj
```

## 重新打包

在 `desk-notifier` 資料夾執行：

```bash
dotnet publish probe/ConnectionProbe -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o artifacts/probe-win
dotnet publish probe/ConnectionProbe -c Release -r osx-arm64 --self-contained -p:PublishSingleFile=true -o artifacts/probe-mac
dotnet publish probe/ShellTrial -c Release -r win-x64 --self-contained -o artifacts/shell-win
dotnet publish probe/ShellTrial -c Release -r osx-arm64 --self-contained -o artifacts/shell-mac
```
