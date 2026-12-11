# 插件更新驗收項目

這一版讓「插件」畫面可以直接從 GitHub 更新和安裝插件。主程式會抓「插件索引」，就是維護者發布的一份清單，列出每個插件的最新版本、下載位置和這一版改了什麼。插件索引有維護者的簽章，主程式驗過才用。

畫面上看得到的改變：

- 已安裝的插件有新版時，左欄那一列出現向上的箭頭，左側選單的「插件」旁邊顯示可以更新的數量，右欄出現「有新版 0.3.1，現在是 0.3.0」和「更新」按鈕。
- 還沒裝的插件列在左欄的「可以安裝」，選到之後按「安裝」。
- 左欄下方「從檔案安裝…」底下多了「檢查更新」。
- 下載失敗會自己再試，試 3 次還不行就停下來，等使用者按「再試一次」。

主程式是 0.4.0，兩個插件是 0.3.0。照下面的步驟操作一遍，每一項填「通過」或「不通過」。

更新日期：2026-12-08。

## 上線前

這幾步只做一次。做完之後，主程式才收得到正式的插件索引。

1. **產生金鑰。** 在 `desk-notifier` 的根目錄執行，`D:\keys` 換成你要放金鑰的資料夾。資料夾不能在任何 git repo 裡。

   ```powershell
   dotnet run --project src/DeskNotifier.Release -- keygen --out D:\keys\desk-notifier-signing.pem
   ```

   指令會問兩次密碼，至少 12 個字。最後印出一行公鑰。金鑰檔和密碼要另外備份，例如抄一份放隨身碟收起來。弄丟就不能再發布插件。

2. **把公鑰貼進主程式。** 打開 `src/DeskNotifier.Core/Updates/SigningKeys.cs`，把印出來的公鑰貼進 `Keys`：

   ```csharp
   private static readonly string[] Keys = ["MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE…"];
   ```

   重新編譯、跑測試、commit。

3. **推上 GitHub。** `deskkit`、`desk-notifier`、`desk-notifier-plugins` 三個 repo 推上 `Mukula1221` 底下，GitHub 上的名稱是 `DeskKit`、`DeskNotifier`、`DeskNotifierPlugins`，`DeskNotifierPlugins` 要是公開的。主程式抓插件索引的網址寫死成 `https://github.com/Mukula1221/DeskNotifierPlugins/releases`，在 `src/DeskNotifier.Core/Updates/PluginReleases.cs`。

4. **第一次發布。** 在 `desk-notifier-plugins` 的根目錄執行：

   ```powershell
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- release --plugins . --key D:\keys\desk-notifier-signing.pem --output artifacts\releases --first
   ```

   指令會問金鑰的密碼，做完印出兩行指令：一行 `gh release create release-1 …` 上傳，一行 `check-published --expect 1` 確認。依序執行這兩行，`gh` 那一行在 `desk-notifier-plugins` 的根目錄執行，`check-published` 那一行在 `desk-notifier` 的根目錄執行。`check-published` 印出「release-1 發布好了：…」才算完成。

## 打包和啟動

先關掉正在跑的 Desk Notifier。在 `desk-notifier` 的根目錄打包主程式：

```powershell
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
```

驗收分成兩個環境：

- **正式**：上面發布的 `desk-notifier-plugins`。只有第 1、18、19 項用。
- **測試**：另外開的公開 repo，可以隨便發布、故意弄壞。其他項目都用測試環境。

用正式環境時這樣啟動：

```powershell
.\artifacts\app-win\DeskNotifier.exe --data-folder D:\dn-accept\official
```

用測試環境時這樣啟動。`--plugin-releases` 換掉插件索引的來源，`--data-folder` 讓測試的資料不會碰到平常用的那一份：

```powershell
.\artifacts\app-win\DeskNotifier.exe --data-folder D:\dn-accept\test --plugin-releases https://github.com/Mukula1221/DeskNotifierPluginsTest/releases
```

log 在 `--data-folder` 給的資料夾底下的 `logs`，每天一個檔。不通過時要把裡面的幾行貼回來，貼之前先把帳號、網址遮掉。

## 準備測試環境

1. 在 GitHub 開兩個公開的 repo：`desk-notifier-plugins-test` 和 `desk-notifier-plugins-test-b`。內容放一個 README 就好，Release 要打在 `main` 上。
2. 在 `desk-notifier-plugins` 開一份測試用的複本。複本要和 `desk-notifier`、`deskkit` 放在同一層，才編譯得起來：

   ```powershell
   git worktree add ..\desk-notifier-plugins-test
   ```

   下面說的「改複本」，都是改 `desk-notifier-plugins-test` 這個資料夾，不要 commit 回 `desk-notifier-plugins`。

3. 對測試 repo 發布，在 `desk-notifier-plugins` 的根目錄執行。第一次加 `--first`，之後拿掉：

   ```powershell
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- release --plugins ..\desk-notifier-plugins-test --key D:\keys\desk-notifier-signing.pem --output artifacts\test-releases --plugin-releases https://github.com/Mukula1221/DeskNotifierPluginsTest/releases --first
   ```

   印出來的 `gh release create` 指令會自動用 `Mukula1221/DeskNotifierPluginsTest`，照著執行。`check-published` 那一行要在 `desk-notifier` 的根目錄執行。

4. 改複本做出測試用的版本，下面的項目會用到：
   - **新版**：改 `.csproj` 的 `<Version>`，例如 `0.3.1`。同一個資料夾的 `CHANGELOG.md` 加一段 `## 0.3.1`，下一行寫說明。
   - **建構式會丟例外的版本**：在插件的建構式加一行，只在 Desk Notifier 裡面丟例外。打包時會建立插件來檢查，所以打包的程式裡不能丟：

     ```csharp
     if (Path.GetFileName(Environment.ProcessPath) == "DeskNotifier.exe") throw new InvalidOperationException("驗收用");
     ```

     【未驗證：沒有實際發布過這種版本】
   - **需要 9.0.0 主程式的版本**：把插件程式裡的 `MinimumHostVersion` 改成 `new Version(9, 0, 0)`。發布指令會擋下需要新版主程式的插件，所以發布前暫時把 `desk-notifier` 的 `Directory.Build.props` 裡的 `<Version>` 改成 `9.0.0`，發布完改回 `0.4.0`。【未驗證：沒有實際發布過這種版本】
   - **50 MB 的插件檔**：在複本的 Mattermost 資料夾放一個 50 MB 的亂數檔，`.csproj` 加上下面這段，讓它跟著打包進去。【未驗證：沒有確認打包會帶上這個檔】

     ```xml
     <ItemGroup>
       <None Include="big.bin" CopyToPublishDirectory="PreserveNewest" />
     </ItemGroup>
     ```

     亂數檔用 PowerShell 做：

     ```powershell
     $bytes = [byte[]]::new(50MB); [Random]::new().NextBytes($bytes); [IO.File]::WriteAllBytes("$PWD\..\desk-notifier-plugins-test\src\Mattermost\big.bin", $bytes)
     ```

   - **改掉一個 byte**：從測試 repo 的 Release 下載那個檔案，用 PowerShell 改掉一個 byte，再用 `gh release upload <tag> <檔案> --repo Mukula1221/DeskNotifierPluginsTest --clobber` 蓋回去：

     ```powershell
     $b = [IO.File]::ReadAllBytes("Mattermost-0.3.1.dnplugin"); $b[1000] = $b[1000] -bxor 1; [IO.File]::WriteAllBytes("$PWD\Mattermost-0.3.1.dnplugin", $b)
     ```

## 驗收項目

1. **不登入 GitHub 也能安裝（正式環境）**
   - 做：在一台沒裝過 Desk Notifier 的電腦，或用一個新的 `--data-folder`，不登入 GitHub，打開「插件」畫面。
   - 預期：「可以安裝」列出 Mail2000 和 Mattermost。選一個按「安裝」，畫面上方出現「重新啟動後才會裝好」。另一個也裝。按「重新啟動」後兩個插件都在「已安裝」，可以填設定。
   - 結果：

2. **看到新版**
   - 做：測試環境先裝好 Mattermost 0.3.0。複本把 Mattermost 改成 0.3.1，對測試 repo 發布。打開「插件」畫面。
   - 預期：幾秒內 Mattermost 那一列出現箭頭，左側選單「插件」顯示 1，右欄顯示「有新版 0.3.1，現在是 0.3.0」和 `CHANGELOG.md` 寫的說明。
   - 結果：

3. **更新**
   - 做：第 2 項做完後按「更新」，再按畫面上方的「重新啟動」。
   - 預期：先看到「下載中…」或「安裝中…」，接著畫面上方出現「重新啟動後才會裝好：Mattermost 0.3.1」，左側選單的數字消失。重新啟動後右欄是 0.3.1，設定和密碼都在，通知照常收。
   - 結果：

4. **結束再打開也會換新版**
   - 做：第 3 項改成不按「重新啟動」，從右下角常駐圖示按「結束」，再打開。
   - 預期：一樣載入新版。
   - 結果：

5. **下載到一半斷網**
   - 做：複本做出 50 MB 的 Mattermost 新版，對測試 repo 發布。按「更新」，下載到一半拔網路線。
   - 預期：右欄顯示「更新沒有完成：連不到 GitHub，請確認網路。之後會自動再試」。拔線後可能馬上停，也可能等 30 秒沒有進度才停，文字一樣，都算通過。接回網路，不用按任何按鈕就自動完成。
   - 結果：

6. **下載到一半結束程式**
   - 做：再發布一個 50 MB 的新版。按「更新」，下載到一半從工作管理員結束 DeskNotifier.exe。重新打開。
   - 預期：2 分鐘內自動完成，過程沒有跳出任何視窗。
   - 結果：

7. **插件檔被改過**
   - 做：發布一個新版，照「準備測試環境」第 4 點把 Release 上的插件檔改掉一個 byte。
   - 預期：
     1. 按「更新」，顯示「更新沒有完成：下載的插件檔不完整或被改過，沒有使用。之後會自動再試」，原本的版本照常運作。
     2. 觸發 3 次自動再試，例如重開程式 3 次、每次等 2 分鐘，或拔掉再接回網路 3 次。第 3 次失敗後，顯示「上次更新沒有完成：下載的插件檔不完整或被改過，沒有使用」和「再試一次」。
     3. 按「再試一次」，失敗後馬上又是同一句。
     4. 之後網路恢復或重開程式，都不會自己再下載。log 沒有新的下載紀錄。
     5. 把 Release 上的插件檔換回正確的，按「再試一次」，成功排好。
   - 結果：

8. **插件索引被改過**
   - 做：把測試 repo 最新 Release 的 `plugin-index.json` 改掉一個 byte 蓋回去。按「檢查更新」。
   - 預期：顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。左欄還是上次的「可以安裝」和「更新」。
   - 結果：

9. **不會退回舊的插件索引**
   - 做：對測試 repo 一直發布到 `release-6`，主程式按「檢查更新」。再開一個新的 Release，把 `release-4` 資料夾裡的 `plugin-index.json` 和 `plugin-index.json.sig` 傳上去，標成最新版。主程式再按「檢查更新」。
   - 預期：主程式不會出現 `release-4` 才有的舊版本。log 有一行「抓到的插件索引 serial 是 4，比看過的 6 小，繼續用存下來的那一份」。
   - 結果：

10. **新版裝不上去**
    - 做：發布建構式會丟例外的 Mattermost 新版。按「更新」、重新啟動。再重開一次。然後把例外拿掉，版本再加一，發布。
    - 預期：重新啟動後退回原本的版本，右欄顯示「0.3.x 裝不上去：…」和「再試一次」。再重開一次，還是沒有「更新」，左側選單沒有數字。發布下一版後出現「有新版 …」。
    - 結果：

    10-1. **還沒裝的插件裝不上去**
    - 做：在沒裝 Mail2000 的資料夾，發布建構式會丟例外的 Mail2000 新版。從「可以安裝」按「安裝」、重新啟動。再重開一次。然後把例外拿掉，版本再加一，發布。
    - 預期：第一次重新啟動後，「已安裝」裡 Mail2000 那一列是「沒有載入」。再重開一次，Mail2000 回到「可以安裝」，右欄顯示「0.3.x 裝不上去：…」，沒有「安裝」按鈕。發布下一版後出現「安裝」。
    - 結果：

    10-2. **等網路時移除插件**
    - 做：拔掉網路，在有新版的插件按「更新」，接著把那個插件移除。接回網路。
    - 預期：插件沒有被裝回來。`--data-folder` 底下的 `downloads` 資料夾裡沒有留下那個插件的檔案。
    - 結果：

11. **需要新版主程式**
    - 做：發布需要 9.0.0 主程式的 Mattermost 新版。
    - 預期：右欄顯示「有新版 …，需要更新主程式才能安裝」，沒有按鈕，左側選單不算這一個。
    - 結果：

12. **哪些插件會提示更新**
    - 做：
      - 從檔案安裝 Mattermost 0.3.0。
      - 另外一個資料夾，把 Mattermost 手動放進 `plugins` 資料夾，資料夾名稱取 `Mattermost-dev`。
      - 把從檔案裝的 Mattermost 停用。
      - 發布 Mattermost 新版。
    - 預期：從檔案裝的會提示更新，停用中的也會。手動放的開發用 Mattermost 不會。
    - 結果：

13. **沒網路時啟動**
    - 做：拔掉網路啟動程式，打開「插件」畫面，再按「檢查更新」。
    - 預期：啟動速度和有網路時一樣，沒有任何錯誤視窗。「插件」畫面看得到上次存的「可以安裝」。按了「檢查更新」才看到「檢查更新失敗：連不到 GitHub，請確認網路」。
    - 結果：

14. **啟動 2 分鐘內不連 GitHub**
    - 做：記下 `--data-folder` 底下 `plugin-updates.json` 的 `LastCheckAttempt`。啟動程式，不要打開「插件」畫面，等 1 分半。
    - 預期：`LastCheckAttempt` 沒有變。打開「插件」畫面才變（距離上次超過 10 分鐘時）。
    - 結果：

15. **別的地方簽的插件索引不收**
    - 做：用測試 repo A（`desk-notifier-plugins-test`）的網址發布一次。把產生的 `plugin-index.json` 和 `plugin-index.json.sig` 傳到 B（`desk-notifier-plugins-test-b`）的 Release。主程式的 `--plugin-releases` 改指到 B，按「檢查更新」。
    - 預期：顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。
    - 結果：

16. **只用鍵盤**
    - 做：只用鍵盤，在左欄選到「可以安裝」的插件、按「安裝」、按「更新」、按「再試一次」、按「檢查更新」。
    - 預期：每一個都做得到，焦點看得到在哪裡。
    - 結果：

17. **對比**
    - 做：在「設定」切換每一種風格、明暗和主題色，看「插件」畫面的箭頭、左側選單的數字、右欄的新版文字。
    - 預期：都看得清楚。不能按的按鈕除外。
    - 結果：

18. **發布指令（正式環境）**
    - 做：
      - `keygen --out` 指到任何 repo 裡面的路徑。
      - 用另一把沒貼進主程式的金鑰跑 `release`。
      - 把複本的 Mattermost 版本改小，對測試 repo 跑 `release`。
      - 兩個插件都沒改版，對正式 repo 跑 `release`，上傳，跑印出來的 `check-published`。
    - 預期：
      - `keygen` 不做，說「金鑰檔在 git repo 裡面，不小心 commit 就外流了」。
      - `release` 什麼都不簽就停，說「這把金鑰的公鑰不在主程式的公鑰清單裡，簽出去主程式不會接受」。
      - 版本變小時 `release` 停下來。
      - 版本沒變的插件，新 Release 裡的插件檔和上一個 Release 的 SHA-256 一樣（兩份 `plugin-index.json` 的 `sha256` 一樣）。
      - `check-published` 回報成功。
    - 結果：

19. **找不到機密資料**
    - 做：在三個 repo、`plugin-index.json`、`release-notes.md`、解開的插件檔裡搜尋私鑰（`BEGIN ENCRYPTED PRIVATE KEY`）、公司網址和帳號。
    - 預期：都找不到。
    - 結果：

20. **錯誤訊息的用詞**
    - 做：在「插件」畫面和 log 看過的錯誤訊息裡找「插件清單」。
    - 預期：找不到，本機的紀錄都叫「已安裝的插件紀錄」。
    - 結果：

## 這一版沒有的

- 插件檔本身沒有簽章。從檔案安裝的插件，主程式不驗證是誰做的，安裝前一樣會跳警告。
- 匯入設定時，不會自動下載還沒裝的插件。
- 主程式自己不會更新，要手動裝新版。

## 驗收完要清掉的東西

- 刪掉 `D:\dn-accept` 整個資料夾。
- 刪掉測試用的複本：在 `desk-notifier-plugins` 執行 `git worktree remove ..\desk-notifier-plugins-test --force`。
- GitHub 上的兩個測試 repo 可以刪掉，或改成私人的。
- 第 18 項用的另一把金鑰檔刪掉。
