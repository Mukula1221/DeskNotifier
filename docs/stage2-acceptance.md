# 第二階段驗收項目

這一版是 Windows 版的主程式：常駐圖示、系統通知，以及「通知」「插件」「設定」三個畫面。插件只有「示範插件」，送假的通知，不連到任何主機。照下面的步驟操作一遍，每一項填「通過」或「不通過」。

更新日期：2026-12-06。

## 打包和啟動

需要 .NET 10 SDK，`deskkit` 放在 repo 旁邊，和 README 寫的一樣。打開 PowerShell，在 repo 的根目錄打包主程式，再把示範插件打包成插件檔：

```powershell
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
dotnet run --project src/DeskNotifier.PluginPack -- samples/DemoPlugin/DemoPlugin.csproj --output artifacts/plugins
```

第二行做出 `artifacts/plugins/DemoPlugin-0.1.0.dnplugin`，第 2 項從「插件」畫面安裝它。

第 20 項要一個裝不上去的 0.2.0 插件檔。在同一個地方貼上這段，會做出 `artifacts/plugins/DemoPlugin-0.2.0-broken.dnplugin`，說明檔寫 0.2.0，主檔換成一段文字：

```powershell
Copy-Item artifacts/plugins/DemoPlugin-0.1.0.dnplugin artifacts/plugins/DemoPlugin-0.2.0-broken.dnplugin
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open((Resolve-Path artifacts/plugins/DemoPlugin-0.2.0-broken.dnplugin).Path, 'Update')
$entry = $zip.GetEntry('desk-notifier-plugin.json'); $reader = New-Object IO.StreamReader($entry.Open()); $json = $reader.ReadToEnd(); $reader.Dispose(); $entry.Delete()
$writer = New-Object IO.StreamWriter($zip.CreateEntry('desk-notifier-plugin.json').Open()); $writer.Write($json.Replace('"version": "0.1.0"', '"version": "0.2.0"')); $writer.Dispose()
$zip.GetEntry('DemoPlugin.dll').Delete(); $writer = New-Object IO.StreamWriter($zip.CreateEntry('DemoPlugin.dll').Open()); $writer.Write('not a real dll ' * 100); $writer.Dispose()
$zip.Dispose()
```

啟動，每次重開也用這一行：

```powershell
.\artifacts\app-win\DeskNotifier.exe
```

- 這次用預設的資料夾 `%LOCALAPPDATA%\DeskNotifier`。不加資料夾參數，開機啟動和點舊通知重新啟動的才會是同一份。
- 從檔案安裝的插件放在它底下的 `plugins`。每裝一次就放進一個新的資料夾，名稱是 32 個英文字母和數字。每個插件現在用哪個資料夾，記在 `%LOCALAPPDATA%\DeskNotifier\plugins.json`。
- 之前的版本會留下 `plugin-installs` 資料夾，這一版不會用到，可以自己刪掉。
- 這一版還沒有正式安裝。之前用預設資料夾試過的話，先照最後的「驗收完要清掉的東西」清一次，第 1 項才看得到第一次打開的說明。
- 打包結果有 236 個檔案，共 205 MB。電腦不用另外裝 .NET 就能用。

打包結果掃過一次，沒有這台電腦的 Windows 帳號、家目錄、repo 路徑和公司資訊。UTF-8 和 UTF-16 都找了，也找了短檔名和各種斜線的寫法。

## 常駐時的記憶體

只剩常駐圖示、示範插件啟用中（模擬狀況「正常，每 20 秒一則」）時：

| 量什麼 | 數字 |
|---|---|
| 工作管理員看到的記憶體（private working set） | 約 32 MB |
| working set | 約 117–119 MB |
| private bytes | 約 48–49 MB |

量法：用打包好的程式加 `--background`（只常駐，不打開視窗）啟動，資料夾換成暫存的。啟動後每 10 秒記一次，記了 2 分半，數字在 30 秒後就穩定了。量完時清單裡有 8 則通知。

這裡的記憶體數字是程式改名成 `DeskNotifier.exe` 之前量的。改名只換了檔名，之後沒有再量一次。上面的檔案數和大小是 2026-12-05 加上「從檔案安裝」之後重新量的。

## 驗收項目

第 3 項開始要先啟用示範插件。到「插件」畫面選「示範插件」，「帳號」和「密碼」隨便填，不要填真的，按「儲存」，再按右上角的「…」，點「啟用」。

「模擬狀況」每次改完都要按「儲存」，插件會用新的設定重新連線。通知的網址是 `demo.example.com`，瀏覽器打開後顯示找不到網站是正常的。

1. **第一次打開**
   - 做：用上面的指令第一次啟動。
   - 預期：出現主視窗，上面有說明，告訴你關掉視窗後圖示在右下角的工作列，可能收在「^」裡面。按「知道了」說明就不見。
   - 結果：

2. **從檔案安裝**
   - 做：到「插件」畫面按「從檔案安裝…」，選 `artifacts/plugins/DemoPlugin-0.1.0.dnplugin`。看完確認視窗按「安裝」，再按畫面上方的「重新啟動」。
   - 預期：確認視窗寫「要安裝「示範插件」嗎？」和「版本 0.1.0」，下面有插件沒有簽章的警告。按「安裝」後，畫面上方出現「重新啟動後才會裝好：示範插件 0.1.0」。按「重新啟動」後程式關掉再自己打開，「插件」畫面出現「示範插件」。
   - 結果：

3. **第一則通知**
   - 做：啟用示範插件，等 20 秒。
   - 預期：20 秒內跳出系統通知。點通知會打開瀏覽器，「通知」畫面的清單裡那一則不見了。
   - 結果：

4. **一次來很多則**
   - 做：「模擬狀況」改成「一次來 5 則」，按「儲存」。
   - 預期：最後只剩一則合併的通知「有 5 則新通知」，「通知」畫面的清單多了這 5 則。5 則幾乎同時到，前面幾則可能一閃就換成合併的那一則，來不及看到。
   - 結果：

5. **補漏**
   - 做：「模擬狀況」改成「每次連上都補 7 則漏掉的」，按「儲存」。
   - 預期：跳出「你不在時有 5 封新信、2 則私訊」。點這則通知會打開「通知」畫面。之後示範插件照樣每 20 秒送一封信，這是正常的。
   - 結果：

6. **連不上**
   - 做：「模擬狀況」改成「連不到主機」，按「儲存」。之後改回「正常，每 20 秒一則」，再按「儲存」。
   - 預期：常駐圖示變成橘色，插件的狀態是「連不上」。改回正常後，圖示變回綠色，狀態是「正常」。
   - 結果：

7. **登入失敗**
   - 做：「模擬狀況」改成「登入失敗」，按「儲存」，等 2 分鐘。登入失敗會馬上停下來，等 2 分鐘是要確認它沒有自己重試。
   - 預期：馬上跳出「示範插件 需要重新登入」，狀態是「需要重新登入」。等的這段時間沒有再跳通知，狀態也沒有變成「連線中」。點這則通知會打開「插件」畫面，選到示範插件。
   - 結果：

8. **插件一直出錯**
   - 做：「模擬狀況」改成「插件出錯」，按「儲存」，等大約 2 分鐘。插件會隔 5、15、30、60 秒重試，第 5 次失敗就停下來。
   - 預期：最後狀態是「出錯已停止」，並跳出「示範插件 出錯，已經停止」。按「插件」畫面右上角的「…」，「重新啟動」可以點。模擬狀況還是「插件出錯」的話，點了會重新試，大約 2 分鐘後再停下來。
   - 結果：

9. **外觀**
   - 做：「模擬狀況」改回「正常，每 20 秒一則」並儲存。到「設定」畫面，把「風格」（卡片、簡潔、緊湊）、「明暗」（跟著系統、淺色、深色）、「主題色」（綠、藍、橘）、「通知的排列」（依時間、依來源）都換一次。最後從常駐圖示的選單按「結束」，再用指令重開。
   - 預期：每一項換了馬上生效。重開後還是最後選的樣子。
   - 結果：

10. **關掉視窗**
    - 做：按視窗右上角的 X 關掉視窗，再用啟動指令開一次。
    - 預期：關掉後常駐圖示還在。再開一次，打開的是同一個視窗，不會多一個常駐圖示。
    - 結果：

11. **開機啟動**
    - 做：確認「設定」畫面的「開機時自動啟動」是開的。登出 Windows 再登入。
    - 預期：登入後常駐圖示自己出現，不會打開視窗。
    - 結果：

12. **匯出和匯入**
    - 做：「設定」畫面按「匯出設定」，存成檔案。改掉一些設定，例如「主題色」和示範插件的「模擬狀況」。再按「匯入設定」，選剛剛的檔案，在「要匯入這些設定嗎？」按「匯入」。
    - 預期：改掉的設定都變回匯出時的樣子。
    - 結果：

13. **睡眠後重新連線**
    - 做：讓電腦睡眠，過一分鐘再喚醒。
    - 預期：示範插件重新連線，狀態回到「正常」，之後照樣每 20 秒跳一則。
    - 結果：

14. **程式被強制結束後點通知**
    - 做：跳出通知後，打開工作管理員，在「詳細資料」找到 `DeskNotifier.exe` 並結束工作。再到 Windows 的通知中心點那則通知。
    - 預期：程式重新啟動，並打開那則的網頁或「通知」畫面。
    - 結果：

15. **改了網址要重新輸入密碼**
    - 做：到「插件」畫面，把示範插件的「Server 網址」改成 `https://other.example.com`。先不要填密碼，按「儲存」。
    - 預期：一改網址，「密碼」欄的「已儲存，要換才需要輸入」就不見了。不填密碼存不了，填了密碼才存得進去。
    - 結果：

16. **通知不顯示內容**
    - 做：「設定」畫面打開「通知不顯示內容」，等下一則通知。
    - 預期：通知只寫「示範插件」和「1 封新信」，看不到寄件人和內文。點了一樣打開網頁。
    - 結果：

17. **不是插件檔的檔案**
    - 做：隨便拿一個檔案，例如文字檔，把副檔名改成 `.dnplugin`。到「插件」畫面按「從檔案安裝…」選它。
    - 預期：按鈕下面顯示「這不是 Desk Notifier 的插件檔」，不會出現確認視窗。
    - 結果：

18. **再裝一次同一個插件檔**
    - 做：「插件」畫面按「從檔案安裝…」，再選一次 `artifacts/plugins/DemoPlugin-0.1.0.dnplugin`。
    - 預期：確認視窗寫「要把「示範插件」換成 0.1.0 嗎？」和「目前是 0.1.0」。按「取消」就什麼都不變。
    - 結果：

19. **換版本**
    - 做：再做一次第 18 項，這次按「安裝」，再按畫面上方的「重新啟動」。
    - 預期：重新啟動後，示範插件照樣啟用，填過的設定都在，「密碼」欄寫「已儲存，要換才需要輸入」。`%LOCALAPPDATA%\DeskNotifier\plugins` 裡只有一個資料夾。
    - 結果：

20. **新版裝不上去**
    - 做：「插件」畫面按「從檔案安裝…」，選 `artifacts/plugins/DemoPlugin-0.2.0-broken.dnplugin`，按「安裝」，再按畫面上方的「重新啟動」。看完右欄之後，從常駐圖示的選單按「結束」，再用啟動指令開一次。
    - 預期：確認視窗寫「要把「示範插件」換成 0.2.0 嗎？」和「目前是 0.1.0」。重新啟動後，右欄寫「示範插件 0.2.0 沒有裝上去：讀不了主檔「DemoPlugin.dll」，可能不是 .NET 函式庫、檔案壞了，或被別的程式鎖住。現在用的是 0.1.0，要更新請再從檔案安裝一次」，沒有英文訊息和路徑。示範插件照樣用 0.1.0 送通知，設定和密碼都在，`plugins` 裡只剩一個資料夾。再開一次之後，這段說明不見了，也不會再試 0.2.0。
    - 結果：

21. **改顯示名稱**
    - 做：「插件」畫面選示範插件，把「顯示名稱」改成「公司公告」，按「儲存」，等下一則通知。最後把「顯示名稱」清空，按「儲存」。
    - 預期：左欄、右欄的標題和左下角的狀態都換成「公司公告」。下一則通知的標題開頭是「公司公告：」。清空之後變回「示範插件」。
    - 結果：

22. **狀態圖示**
    - 做：看「插件」畫面左欄每個插件右邊的圖示，滑鼠移上去。照第 6、7 項把「模擬狀況」改成「連不到主機」和「登入失敗」，最後從右上角的「…」點「停用」。到「設定」把「主題色」換成橘色，再看一次。
    - 預期：正常是綠色的實心圓，停用和連線中是灰色的空心圓，連不上和需要重新登入是紅色的驚嘆號。沒有載入的插件是紅色的叉叉，照這份清單的步驟，做到這一項還不會出現。滑鼠移上去會顯示狀態，有原因時接在後面，例如「需要重新登入：…」。主題色換成橘色時，正常的圖示還是綠色。
    - 結果：

23. **反灰的項目有說明**
    - 做：「插件」畫面選示範插件，什麼都不改。滑鼠移到「儲存」和「放棄修改」上。再按右上角的「…」，滑鼠移到反灰的「重新啟動」上。
    - 預期：「儲存」顯示「改了設定才能儲存」，「放棄修改」顯示「改了設定才能放棄修改」，「重新啟動」顯示「插件出錯停止時才能重新啟動」。
    - 結果：

24. **移除插件**
    - 做：先在 PowerShell 貼上 `cmdkey /generic:DeskNotifier/connection/demo2/x /user:test /pass:test`，假裝有另一個識別碼是 `demo2` 的插件存了密碼。再到「插件」畫面選示範插件，按右上角的「…」，點「移除…」。先按「取消」，再點一次「移除…」，這次按「移除」。看完畫面之後，按畫面上方的「重新啟動」。重新啟動後，在 PowerShell 貼上 `cmdkey /list | Select-String 'DeskNotifier/connection/demo/'`，再貼上 `cmdkey /list | Select-String 'DeskNotifier/connection/demo2/'`。
    - 預期：確認視窗寫「要移除「示範插件」嗎？」和「設定、存起來的密碼和收到的通知都會一起刪除，刪除後救不回來。插件的檔案在重新啟動後刪除。」。按「取消」什麼都不變。按「移除」後，左欄的示範插件還在，狀態是「重新啟動後移除」，圖示是紅色的叉叉。「…」裡的三個項目都反灰，滑鼠移上去顯示「重新啟動後就會移除」。畫面上方出現「重新啟動後才會移除：示範插件」，「通知」畫面沒有示範插件的通知。重新啟動後，「插件」畫面寫「還沒有插件」，`%LOCALAPPDATA%\DeskNotifier\plugins` 裡是空的。PowerShell 查 `demo/` 的那一行沒有印出任何東西，查 `demo2/` 的那一行印出一筆，代表別的插件的密碼沒有被刪到。這一筆不用手動刪，「驗收完要清掉的東西」會一起清掉。
    - 結果：

25. **移除剛裝好的插件**
    - 做：「插件」畫面按「從檔案安裝…」，選 `artifacts/plugins/DemoPlugin-0.1.0.dnplugin`，按「安裝」。先不要重新啟動，在左欄選示範插件，按右上角的「…」，滑鼠移到反灰的項目上，再點「移除…」，按「移除」。
    - 預期：按「安裝」後，左欄出現示範插件，狀態是「重新啟動後才會裝好」，右欄寫「版本 0.1.0」。「…」裡的「啟用」和「重新啟動」反灰，滑鼠移上去顯示「重新啟動後才能使用」，「移除…」能點。確認視窗寫「要移除「示範插件」嗎？」和「插件還沒裝好，移除後不會安裝。」。按「移除」後，左欄的示範插件和畫面上方的提示都不見了，畫面寫「還沒有插件」，`plugins` 裡是空的。
    - 結果：

## 這一階段沒有的

- 真的信箱（Mail2000）和團隊聊天（Mattermost）插件，第三階段才做。
- 從 GitHub 安裝、更新、移除插件，驗證插件的簽章，安裝檔，第四階段才做。現在的插件從插件檔安裝，沒有簽章，所以這一版只給開發和驗收用，不發給別人。
- macOS 版。現在在 macOS 打開只會顯示「macOS 版還沒開放」。

## 驗收完要清掉的東西

這一版會在系統裡留下設定，名稱都是 `DeskNotifier`。先從常駐圖示的選單按「結束」，程式還開著的話，有些東西刪不掉，或會被程式寫回去。下面的指令都在 PowerShell 裡貼上，一次一段，順序照著做。

確認程式已經關了，這一行沒有印出任何東西才往下做：

```powershell
Get-Process DeskNotifier -ErrorAction SilentlyContinue
```

刪掉資料夾，裡面有設定、通知清單、log、`plugins.json` 和裝好的插件。之前的版本留下的 `plugin-installs` 也會一起刪掉：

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

最後刪掉打包結果 `artifacts/app-win` 和插件檔 `artifacts/plugins`。
