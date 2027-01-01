# 收件夾和回收桶驗收項目

這一版改了「通知」畫面。以前看過的通知會從清單消失。現在看過的通知留在「收件夾」，標成已讀。刪除的通知先進「回收桶」，可以移回來，超過 30 天自動永久刪除。

左側選單也換了：「通知」改名「所有通知」，底下列出每個已安裝的插件，點一個插件只看那個插件的通知。「回收桶」獨立一項。選單和右下角常駐圖示的數字，現在是未讀的數量。

「插件」畫面也改了：插件還沒啟用時，主按鈕是「儲存並啟用」，填完設定按一次就開始收通知。

Mattermost 和 Mail2000 兩個插件多了一種回報：訊息或信在來源被刪掉時，Desk Notifier 也永久刪除，收件夾和回收桶都不留。

這份驗收用真的 Mattermost 和 Mail2000，需要同事幫忙傳訊息，也要能從別的信箱寄信。照下面的步驟操作一遍，每一項填「通過」或「不通過」。

更新日期：2026-12-08。

文件裡的網址一律寫 `https://chat.example.com`、`https://mail.example.com`，帳號一律寫 `me@example.com`，驗收時換成你們真的。

## 打包和啟動

這一版要重新打包三樣東西：主程式（0.2.0）、Mattermost 插件、Mail2000 插件。插件檔名是 `-0.2.0.dnplugin`。

先照「事前準備」第一條，用現在 `artifacts/app-win` 裡的舊版收通知。收完再打包，因為打包會蓋掉舊版。

1. 三個 repo 都切到 `feature/inbox-and-trash`：`deskkit`、`desk-notifier`、`desk-notifier-plugins`。放在同一層。
2. 先從常駐圖示的選單按「結束」，關掉正在跑的 Desk Notifier。
3. 需要 .NET 10 SDK。打開 PowerShell，在 `desk-notifier` 的根目錄打包主程式：

   ```powershell
   dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win
   ```

4. 到 `desk-notifier-plugins` 的根目錄，打包兩個插件：

   ```powershell
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mattermost/Mattermost.csproj --output artifacts
   dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mail2000/Mail2000.csproj --output artifacts
   ```

   做出 `artifacts/Mattermost-0.2.0.dnplugin` 和 `artifacts/Mail2000-0.2.0.dnplugin`。

5. 回到 `desk-notifier` 的根目錄啟動，每次重開也用這一行：

   ```powershell
   .\artifacts\app-win\DeskNotifier.exe
   ```

6. 插件從「插件」畫面的「從檔案安裝…」裝新的 `-0.2.0.dnplugin`，按「安裝」，再按畫面上方的「重新啟動」。舊版的插件會換成新版，設定還在。

- 用預設的資料夾 `%LOCALAPPDATA%\DeskNotifier`，開機啟動和點舊通知重新啟動才會是同一份。
- 舊版插件不會回報「來源刪掉了」，第 4、5 項會不通過。兩個插件都要換成 0.2.0。
- 第 11 項要第一個做。新版第一次啟動，就會把舊版存的通知檔轉成新格式，之後不能重來。

## 事前準備

- 先用舊版收幾則通知，不要看。這是第 11 項要用的。
  - 用現在 `artifacts/app-win` 裡的舊版，插件也是舊版。
  - 收到 3 則以上，Mattermost 和 Mail2000 各至少 1 則。
  - 不要點通知，不要按「看過了」，也不要開網頁。
  - 收完從常駐圖示的選單按「結束」，再重新打包。
- 準備一個可以傳 Mattermost 私訊的同事帳號（下面叫「同事」）。
- 準備一個可以寄信進 Mail2000 的信箱（下面叫「別的信箱」）。
- 一個真的 Mattermost 帳號。「伺服器網址」填 `https://chat.example.com`。
- 一個真的 Mail2000 信箱。「信箱網址」填 `https://mail.example.com`，帳號填 `me@example.com`。
- 在 Mail2000 網頁建好資料夾「報價單」，第 5 項要搬信進去。
- 要測的時候，Mattermost 和 Mail2000 的網頁先關掉或切到別的頁面，不然訊息和信會被當成「正在看」或被你自己點成已讀，就不跳通知了。
- 預設每 1 分鐘查一次 Mail2000。下面寫「2 分鐘內」，是留一輪的餘裕。
- 要看的畫面有三處：系統通知、「所有通知」畫面的清單，和左側選單的數字。

## 驗收項目

1. **標成已讀：數字立刻減少**
   - 做：「所有通知」畫面至少要有 4 則未讀。依序做：
     1. 按其中一則右邊的「標成已讀」。
     2. 點另一則的整列。
     3. 按清單上方的「全部標成已讀」。
   - 預期：每做一步，那幾則都留在收件夾，標題從粗體變成一般字重，左邊的綠點不見。左側選單「所有通知」和插件那一列的數字，還有右下角常駐圖示的提示（`{n} 則未讀`），都立刻減少。點整列時，瀏覽器會打開網頁。
   - 結果：

2. **在網頁看過就標成已讀**
   - 做：
     1. Mattermost：請同事私訊你一則，等通知跳出來，先不要點。到 Mattermost 網頁打開那個私訊對話。
     2. Mail2000：從別的信箱寄一封信，等通知跳出來，先不要點。到 Mail2000 網頁打開那封信。
   - 預期：Mattermost 那一則在 1 分鐘內變成已讀，沒有消失。Mail2000 那一則等下一次查詢（最多 2 分鐘）後變成已讀，沒有消失。數字跟著減少。
   - 結果：

3. **標成未讀**
   - 做：在已讀的那一則，按右邊的「標成未讀」。
   - 預期：標題變回粗體，左邊出現綠點。左側選單和常駐圖示的數字增加 1。
   - 結果：

4. **Mattermost 訊息在來源刪掉**
   - 做：請同事私訊你一則，等通知跳出來。再請同事把那一則訊息刪掉。看「所有通知」和「回收桶」。
   - 預期：那一則在收件夾和回收桶都找不到，系統通知也收掉了。
   - 結果：

5. **Mail2000 信在來源刪掉或搬走**
   - 做：從別的信箱連寄兩封信，主旨寫「驗收-刪除」和「驗收-搬走」，等兩則通知都跳出來，先不要點。到 Mail2000 網頁：
     1. 刪掉「驗收-刪除」。
     2. 把「驗收-搬走」搬到「報價單」。
     然後等 2 分鐘。
   - 預期：兩封在「所有通知」和「回收桶」都找不到。搬到「報價單」的那封不會再跳一次。
   - 結果：

6. **刪除後可以復原**
   - 做：在「所有通知」按某一則右邊的「刪除」。清單下方會出現一列。馬上按「復原」。再刪一次，這次等它自己消失。另外一則是已讀的，也刪一次再復原。
   - 預期：刪除後，清單下方出現「已移到回收桶」和按鈕「復原」，約 5 秒後消失。5 秒內按「復原」，通知回到收件夾，已讀或未讀照刪除前的樣子。滑鼠停在這一列上時，這一列不消失。
   - 結果：

7. **回收桶：看到、移回**
   - 做：按左側選單的「回收桶」。找剛刪的那一則，按「移回收件夾」。回「所有通知」看。
   - 預期：回收桶的標題是「回收桶」，沒有「未讀」的數字。刪除的通知在裡面，每則右邊有「移回收件夾」和「永久刪除」。移回去的通知出現在收件夾，已讀或未讀照原本。回收桶是空的時候寫「回收桶是空的」。
   - 結果：

8. **永久刪除和清空回收桶**
   - 做：先刪 3 則到回收桶。到「回收桶」：
     1. 按其中一則的「永久刪除」，在確認視窗按「取消」。
     2. 再按一次「永久刪除」，這次按「刪除」。
     3. 按上方的「清空回收桶」，在確認視窗按「取消」。
     4. 再按一次「清空回收桶」，這次按「刪除」。
   - 預期：
     1. 確認視窗標題是「要永久刪除這則通知嗎？」，說明是「刪除後找不回來。」，按鈕是「刪除」和「取消」，預設按鈕不是「刪除」。按「取消」後什麼都不變。
     2. 按「刪除」後，那一則不見。
     3. 清空的確認視窗標題是「要永久刪除回收桶裡的 {n} 則通知嗎？」，{n} 是回收桶現有的數量。按「取消」後什麼都不變。
     4. 按「刪除」後，回收桶變空。
   - 補充：永久刪除的通知，插件重送同一則也不會再出現。手動做不出重送，這一點由自動測試涵蓋。在 `desk-notifier` 的根目錄跑：

     ```powershell
     dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*NotAddedAgain*"
     ```

     預期全部通過。
   - 結果：

9. **超過 30 天自動清理**
   - 說明：這一項要改電腦時間，做完一定要調回來。
   - 做：
     1. 回收桶和收件夾各留幾則通知。記下數量。
     2. 從常駐圖示的選單按「結束」。
     3. 關掉 Windows 的「自動設定時間」，把日期往後調 31 天。
     4. 重新啟動 Desk Notifier，看收件夾和回收桶。
     5. 再結束，把日期再往後調 31 天（總共 62 天）。重新啟動，看回收桶。
     6. 把日期調回今天，並打開「自動設定時間」。
   - 預期：第 4 步，收件夾裡的通知都在回收桶裡，收件夾是空的。第 5 步，回收桶也空了。
   - 注意：日期調得太遠時，連到 Mattermost 和 Mail2000 的加密連線會因為憑證日期不對而失敗，插件狀態會是「連不上」。調回日期後會自己恢復。
   - 結果：

10. **數量上限**
    - 說明：要在真的畫面湊出 2000 則以上不切實際，改用自動測試涵蓋。在 `desk-notifier` 的根目錄跑：

      ```powershell
      dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*MoreThan2000InboxItems*"
      dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*Tidy_TrashOverTheLimit*"
      ```

    - 預期：兩段都通過。收件夾超過 2000 則時，最舊的移到回收桶。回收桶超過 2000 則時，最舊的永久刪除。
    - 結果：

11. **舊版存的通知檔，新版讀得懂**
    - 做：這一項要第一個做。用打包好的新版啟動，不要先做別的項目。看「所有通知」。
    - 預期：「事前準備」收的那幾則都在收件夾，全部是未讀（粗體、有綠點）。回收桶是空的。左側選單的數字等於那幾則。
    - 結果：

12. **左側選單：每個插件一列**
    - 做：
     1. 看左側選單。
     2. 到「插件」畫面，按 Mattermost 名稱旁邊的鉛筆，改成「聊天」，按「儲存」。把 Mail2000 停用。回選單看。
     3. 按「所有通知」左邊的箭頭，收合。從常駐圖示的選單按「結束」，再重新啟動。
    - 預期：
     1. 「所有通知」底下列出每個已安裝的插件，右邊顯示那個插件的未讀數，沒有未讀就不顯示。再下面是「回收桶」，一條線之後是「插件」和「設定」。
     2. 選單上那一列的名稱變成「聊天」。停用的 Mail2000 還在選單上。
     3. 重開後，「所有通知」還是收合的。展開後恢復。
    - 做完把名稱改回「Mattermost」，把 Mail2000 啟用。
    - 結果：

13. **只看單一插件**
    - 做：點選單上的 Mattermost。看標題和清單。按「全部標成已讀」。回「所有通知」看 Mail2000 的通知。
    - 預期：標題是插件的顯示名稱，旁邊寫「{n} 則未讀」或「都看完了」。清單只有那個插件的通知。「全部標成已讀」只影響那個插件，Mail2000 的未讀不變。
    - 結果：

14. **搜尋**
    - 做：在「所有通知」的搜尋框（浮水印是「搜尋」）打某一則通知標題裡的幾個字。停止打字後等一下。按 Esc。再打一串找不到的字。再換到「回收桶」看搜尋框。
    - 預期：停止打字約 0.2 秒後，清單只剩符合的通知，大小寫不分。按 Esc 或搜尋框裡的 ✕，搜尋清掉。找不到時顯示「找不到符合的通知」。換到別的地方，搜尋框是清空的。
    - 結果：

15. **只看未讀**
    - 做：按「只看未讀」。在畫面上按某一則的「標成已讀」。換到「回收桶」，再回「所有通知」。最後再按一次「只看未讀」。
    - 預期：打開後，已讀的不顯示。剛標成已讀的那一則先留在畫面上。換到別的地方再回來，那一則就不見。再按一次「只看未讀」，已讀的又都出現。
    - 結果：

16. **從回收桶移回來後，不會又被移走**
    - 說明：要等通知放超過 30 天，手動做不出來，改用自動測試涵蓋。在 `desk-notifier` 的根目錄跑：

      ```powershell
      dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*RestoredItem_IsNotMovedAgainByTheNextTidy*"
      dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*Restore_StartsTheThirtyDaysAgain_AndKeepsTheReadState*"
      ```

    - 預期：兩段都通過。第 9 項做完後，如果回收桶裡還有通知，按「移回收件夾」，那則通知留在收件夾，過 1 小時也不會又被移走。
    - 結果：

17. **移除插件**
    - 做：先確認 Mail2000 在收件夾和回收桶都有通知。到「插件」畫面選「Mail2000」，按右上角的「…」，點「移除整個插件…」，在確認視窗按「移除」。看「插件」畫面和左側選單。最後按「插件」畫面上方的「重新啟動」，再看一次。
    - 預期：確認視窗寫著設定、存起來的密碼和收到的通知都會一起刪除，插件的檔案在重新啟動後刪除。按「移除」之後，「所有通知」和「回收桶」馬上找不到 Mail2000 的通知。「插件」畫面左欄的 Mail2000 變成「重新啟動後移除」，上方出現「重新啟動後才會移除：Mail2000」和「重新啟動」按鈕，「…」選單的項目都不能按。重新啟動之前，左側選單的 Mail2000 那一列還在，點進去是「還沒有通知」。重新啟動之後，左側選單和「插件」畫面都不再列出 Mail2000，插件的檔案也在這時刪掉。
    - 結果：

18. **新裝的插件：儲存並啟用**
    - 做：從「插件」畫面的「從檔案安裝…」重新裝 `Mail2000-0.2.0.dnplugin`，按「重新啟動」。選「Mail2000」，填好設定，不要按右上角的「…」。看按鈕。先按「儲存並啟用」。
    - 預期：主按鈕是「儲存並啟用」，後面有一般按鈕「儲存」。按下去，按鈕下方依序出現「儲存中…」「啟用中…」，最後是「已儲存並啟用」。右欄上方的狀態變成「連線中」再變「正常」。「…」選單的項目變成「停用」。
    - 補充：沒有改任何設定時，主按鈕的文字是「啟用」。「已儲存，但沒有啟用：{原因}」這一種狀況，真的 Mail2000 做不出來，不用驗。
    - 結果：

19. **已啟用的插件只有「儲存」**
    - 做：選已啟用的 Mattermost。改一個設定，看按鈕。按「儲存」。
    - 預期：主按鈕是「儲存」，沒有「儲存並啟用」。存完用新設定重新連線，狀態先是「連線中」再回到「正常」。
    - 結果：

20. **只用鍵盤**
    - 做：不碰滑鼠，只用 Tab、方向鍵、Enter、空白鍵、Esc，依序完成：
      1. 在左側選單換到「回收桶」，再換回「所有通知」，收合再展開「所有通知」。
      2. 標成已讀，再標成未讀。
      3. 刪除一則，按 Ctrl+Z 復原。
      4. 再刪一則，到「回收桶」按「移回收件夾」。
      5. 到「插件」畫面，選一個還沒啟用的插件，按「儲存並啟用」。
    - 預期：每一步都做得到。鍵盤焦點的位置看得出來。標成已讀或刪除後，焦點不會跳到看不見的地方。
    - 結果：

21. **每一種外觀的對比**
    - 做：
      1. 在 `deskkit` 的根目錄跑：

         ```powershell
         dotnet test --project tests/DeskKit.UI.Tests --filter-class "*PaletteTests"
         ```

      2. 到「設定」，「風格」（卡片、簡潔、緊湊）、「明暗」（跟著系統、淺色、深色）、「主題色」（綠、藍、橘）都換一輪，每一種都看「所有通知」和「回收桶」。
    - 預期：測試通過，表示新加的文字和數字在每一種組合上的對比至少 4.5。畫面上，已讀的灰色標題、選單的數字、「已移到回收桶」那一列和「超過 30 天的通知會自動刪除」那一條，每一種都看得清楚。不能按的按鈕除外。
    - 結果：

22. **4000 則時，標成已讀夠快**
    - 做：這是 Explicit 的量測，要加參數才會跑。在 `desk-notifier` 的根目錄跑：

      ```powershell
      dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*MarkRead_With4000LongItems_TakesUnder100ms*" --explicit only
      dotnet test --project tests/DeskNotifier.App.Notifications.Tests/DeskNotifier.App.Notifications.Tests.csproj --filter-method "*MarkRead_With4000LongItems_UpdatesWithin100ms*" --explicit only --output Detailed
      ```

      第一段量資料層：收件夾和回收桶各 2000 則、每則 1000 字，連續標成已讀 10 次，看平均。第二段量畫面：同樣的資料，從按下「標成已讀」到畫面變化，看平均。第二段加 `--output Detailed`，才看得到「標成已讀到畫面變化平均 {n} ms」那一行。
    - 預期：兩段都通過，平均都不超過 100 ms。
    - 結果：

23. **通知檔裡找不到內容**
    - 做：從常駐圖示的選單按「結束」。把 `%LOCALAPPDATA%\DeskNotifier\notifications.dat` 複製到桌面，用記事本打開複製的檔案。記一則通知的標題和內文的幾個字（先在畫面上看），按 Ctrl+F 搜尋。再搜一次寄件人的名字。
    - 預期：打開是一堆亂碼。標題、內文、寄件人都搜不到。
    - 做完刪掉桌面上的複本。
    - 結果：

## 要親眼看的項目

自動測試做不到的，要在真的視窗看。

24. **長清單捲動**
    - 做：接上一個發言很多的 Mattermost 頻道，放到「所有通知」有幾百則通知。往下捲到底，再往上捲回頂端。
    - 預期：捲動條的長度穩定，不會一邊捲一邊變長變短。往上捲時，畫面不會跳動。
    - 結果：

25. **螢幕報讀程式：念通知列**
    - 做：開 NVDA。在「所有通知」用 Tab 和方向鍵，一則一則往下移。
    - 預期：NVDA 念得出每一列的寄件人、標題、內文，也念得出每個按鈕的名稱：「標成已讀」或「標成未讀」、「刪除」。
    - 結果：

26. **確認視窗關掉後，焦點回到哪裡**
    - 做：用鍵盤在「回收桶」按「永久刪除」，開出確認視窗。分別按「取消」和「刪除」關掉。再按「清空回收桶」，同樣做一次。
    - 預期：視窗關掉後，鍵盤焦點回到主視窗裡合理的位置，例如剛才按的按鈕，或清單。不會消失，不會停在看不見的地方。再按一次 Tab 就能接著操作。
    - 結果：

27. **螢幕報讀程式：念確認視窗的標題**
    - 做：開 NVDA。在「回收桶」按「永久刪除」，開出確認視窗。
    - 預期：NVDA 念出視窗標題「要永久刪除這則通知嗎？」，再念說明和按鈕。「清空回收桶」的確認視窗念出「要永久刪除回收桶裡的 {n} 則通知嗎？」。
    - 結果：

28. **選單上兩位數的未讀數**
    - 做：讓 Mattermost 的未讀數是兩位數，例如 12。在 Windows 真的字型下看左側選單，不要縮放視窗。
    - 預期：「Mattermost」那一列顯示完整的名稱和兩位數，名稱沒有被「…」截掉，數字沒有被切掉。
    - 結果：

## 這一階段沒有的

- 在 Desk Notifier 標成已讀，不會讓 Mattermost 或 Mail2000 那邊變成已讀。插件只讀，不改信箱和聊天室的狀態。
- 在 Mail2000 網頁先讀過、之後才刪的信，Desk Notifier 不會跟著刪。插件只追蹤還沒看的信，最多 100 封。這種信照一般規則在收件夾和回收桶各留 30 天。
- Mattermost 斷線期間被刪掉的訊息，重新連線後不會補查，Desk Notifier 不會跟著刪。
- 多選和批次刪除。一次刪一則，或用「清空回收桶」。
- 搜尋伺服器上的內容。只搜尋存在本機的通知。
- 降回舊版程式。存成新格式（第 2 版）後再打開舊版，舊版會停在「通知清單是比較新的 Desk Notifier 存的，這一版讀不懂。請更新 Desk Notifier。」，檔案不會被刪，裝回新版就好。

## 驗收完要清掉的東西

這一版會在系統裡留下設定，名稱都是 `DeskNotifier`。先從常駐圖示的選單按「結束」，程式還開著的話，有些東西刪不掉，或會被程式寫回去。下面的指令都在 PowerShell 裡貼上，一次一段，順序照著做。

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

最後刪掉 `desk-notifier/artifacts/app-win` 和 `desk-notifier-plugins/artifacts`。驗收時在 Mail2000 建的「報價單」資料夾和測試信，Mattermost 的測試訊息，也記得到網頁處理。確認電腦的日期已經調回來，「自動設定時間」是開著的（第 9 項）。
