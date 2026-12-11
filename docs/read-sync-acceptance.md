# 已讀狀態同步驗收項目

這一版可以把在 Desk Notifier 標的已讀、未讀，改到原本的信箱和聊天室。

- Mail2000 和 Mattermost 的連線設定最下面各多一個開關：「已讀狀態同步到 Mail2000」「已讀狀態同步到 Mattermost」。預設關閉，關著時和以前一樣，不改信箱和聊天室。
- 打開之後，這些操作會同步：清單上滑過一則按信封圖示、勾選列的「標成已讀」和「標成未讀」、閱讀畫面的已讀按鈕、點開一則未讀的通知、點桌面通知、桌面通知的「在瀏覽器打開」。
- 刪除、星號、稍後提醒不同步。
- Mail2000 一封一封改。Mattermost 是每個頻道記「看到哪裡」，所以在工具把一則標成已讀，同一個頻道裡比它早的也會變已讀，比它晚的保持未讀。

自動測試涵蓋：哪些操作會同步、插件自己回報的已讀不會再送回去、連不上時先留著、Mail2000 送出的 IMAP 指令、Mattermost 每個頻道和討論串要改成什麼、Mattermost 那邊已經是這個狀態就不動、主機回錯時只寫 log。下面要用真的信箱和 Mattermost 確認。每一項填「通過」或「不通過」。

更新日期：2026-12-11。

## 打包和啟動

需要 .NET 10 SDK，`desk-notifier`、`deskkit`、`desk-notifier-plugins` 放在同一層，三個 repo 都在 `main`。在 `desk-notifier` 的根目錄打包主程式：

```powershell
dotnet publish src/DeskNotifier.App -c Release -r win-x64 --self-contained -o artifacts/app-win-0.16.0 --nologo
```

```powershell
dotnet vpk pack --packId DeskNotifierApp --packVersion 0.16.0 --packDir artifacts/app-win-0.16.0 --runtime win-x64 --packTitle "Desk Notifier" --mainExe DeskNotifier.exe --shortcuts StartMenuRoot --outputDir artifacts/installer-0.16.0
```

換版的方法和 `docs/plugin-sandbox-acceptance.md` 的「打包和啟動」一樣。換好後到「設定」最下面的「版本」，確認寫「目前版本 0.16.0」。

再到 `desk-notifier-plugins` 的根目錄打包兩個插件：

```powershell
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mail2000/Mail2000.csproj --output artifacts
```

```powershell
dotnet run --project ../desk-notifier/src/DeskNotifier.Release -- src/Mattermost/Mattermost.csproj --output artifacts
```

兩行指令做出 `artifacts/Mail2000-0.4.0.dnplugin` 和 `artifacts/Mattermost-0.4.0.dnplugin`。在「插件」畫面按「從檔案安裝…」裝這兩個檔，確認視窗會寫「要把「Mail2000」換成 0.4.0 嗎？」，原本的設定保留。裝完按畫面上方的「重新啟動」。

這一版也包含 0.15.2 的修改。`docs/selection-star-snooze-acceptance.md` 可以用這一版測，確認版本那一步看到 0.16.0 就算通過。

## 事前準備

- Mail2000 和 Mattermost 的連線都啟用，收得到新通知。
- Mail2000 網頁和 Mattermost 網頁各開一個分頁，用來看結果。Mattermost 網頁平常停在跟測試無關的頻道。
- 請一位同事幫忙在 Mattermost 發訊息。準備一個測試頻道，「通知內容」選「所有的新訊息」，測試頻道不要勾進「這些頻道不用每則都通知」。
- 看 Mail2000 網頁之前先重新整理。Mattermost 網頁會自己更新。

## Mail2000

1. **開關預設關閉**
   - 做：到「插件」畫面，左欄選「Mail2000」，看設定最下面。
   - 預期：多一個「已讀狀態同步到 Mail2000」，是關著的。
   - 結果：

2. **關著時不改信箱**
   - 做：開關保持關閉。寄一封信給自己，等 Desk Notifier 跳通知。在清單上滑過那一則，按信封圖示標成已讀。
   - 預期：Mail2000 網頁上那封信還是未讀。
   - 結果：

3. **打開後標成已讀**
   - 做：打開「已讀狀態同步到 Mail2000」，按「儲存」。再寄一封信給自己，等跳通知。在清單上標成已讀。等 10 秒，看網頁。
   - 預期：
     - 網頁上那封信變成已讀。
     - 同一個資料夾裡其他未讀的信不變。
     - 第 2 項那封還是未讀。
   - 結果：

4. **標成未讀**
   - 做：第 3 項那一則，在 Desk Notifier 標成未讀。等 10 秒，看網頁。接著在網頁上點開那封信讀，等下一輪查信（「多久查一次」設的時間）。
   - 預期：網頁上那封變回未讀。在網頁讀過之後，Desk Notifier 裡那一則也跟著變已讀。
   - 結果：

5. **一次好幾封**
   - 做：寄三封信給自己，等跳通知。勾選這三則，按勾選列的「標成已讀」。等 10 秒，看網頁。
   - 預期：三封都變成已讀。
   - 結果：

6. **點開和點桌面通知**
   - 做：寄兩封信給自己。第一封跳桌面通知時直接點桌面通知。第二封等它進清單，在清單上點開來看。看網頁。
   - 預期：兩封都變成已讀。
   - 結果：

7. **自己建的資料夾**
   - 做：在網頁設一條規則，把某個寄件人的信放進你自己建的資料夾。請那個人寄一封信給你，等跳通知，在 Desk Notifier 標成已讀。
   - 預期：那個資料夾裡的那封信變成已讀。
   - 結果：

8. **刪除不同步**
   - 做：寄一封信給自己，等跳通知。在 Desk Notifier 刪除那一則。看網頁。
   - 預期：信還在原本的資料夾，還是未讀。
   - 結果：

## Mattermost

9. **開關預設關閉**
   - 做：「插件」畫面左欄選「Mattermost」，看設定最下面。
   - 預期：多一個「已讀狀態同步到 Mattermost」，是關著的。說明寫「在這裡標成已讀或未讀，Mattermost 上也跟著改。同一個頻道裡更早的訊息會一起變成已讀。」
   - 結果：

10. **關著時不改 Mattermost**
    - 做：開關保持關閉。請同事在測試頻道發一則訊息，等跳通知，在 Desk Notifier 標成已讀。
    - 預期：Mattermost 網頁左側的測試頻道還是粗體（未讀）。做完在網頁打開測試頻道看過，再進下一項。
    - 結果：

11. **標到那一則為止**
    - 做：打開「已讀狀態同步到 Mattermost」，按「儲存」。網頁停在別的頻道。請同事在測試頻道依序發 A、B、C 三則，每則隔幾秒。三則都跳通知後，在 Desk Notifier 把 B 標成已讀。等 10 秒。
    - 預期：
      - Desk Notifier 裡 A 也自動變成已讀，C 還是未讀。
      - 網頁左側的測試頻道還是粗體。
      - 在網頁打開測試頻道，「新訊息」那條線在 C 上面。打開之後，Desk Notifier 裡 C 也變成已讀。
    - 結果：

12. **標成未讀**
    - 做：網頁切到別的頻道。在 Desk Notifier 把 B 標成未讀。等 10 秒。再到網頁打開測試頻道。
    - 預期：
      - 網頁左側的測試頻道變成粗體。
      - 打開測試頻道，「新訊息」那條線在 B 上面。
      - 打開之後，Desk Notifier 裡 B 跟著變已讀。
    - 結果：

13. **一次好幾個頻道**
    - 做：網頁停在無關的頻道。請同事在測試頻道發一則，再私訊你一則。兩則都跳通知後，在 Desk Notifier 勾選這兩則，按「標成已讀」。
    - 預期：網頁左側的測試頻道和那個私訊都不是粗體了。
    - 結果：

14. **收合回覆的討論串**
    - 做：這一項要 Mattermost 開著「收合回覆」（網頁左側有「討論串」）。在測試頻道發一則訊息，請同事在那則底下回覆你。跳通知後，在 Desk Notifier 標成已讀。看網頁的「討論串」。再在 Desk Notifier 把那則標成未讀，看「討論串」。
    - 預期：
      - 標成已讀後，「討論串」裡那個討論串不是未讀。測試頻道本身的未讀狀態不變。
      - 標成未讀後，那個討論串變回未讀。
    - 結果：

15. **連不上時標的**
    - 做：關掉公司 VPN 或拔網路，等「插件」畫面左欄 Mattermost 的狀態圖示不是「正常」（滑鼠移上去看提示）。在 Desk Notifier 把一則 Mattermost 的未讀通知標成已讀。接回網路，等狀態圖示回到「正常」，再等 10 秒。
    - 預期：網頁上那一則所在的頻道變成已讀。
    - 結果：

16. **手機推播【未查證】**
    - 做：手機裝 Mattermost app，推播設定成有人提到你就推。打開同步，在 Desk Notifier 把測試頻道的一則標成已讀，接著馬上請同事在測試頻道 @你。
    - 預期：手機收到推播。Mattermost 把頻道標成看過時，可能會把你當成正在看這個頻道，一段時間內不推。收不到的話記下隔了多久才恢復。
    - 結果：

## 0.16.1 和 Mattermost 0.4.1 加的

17. **停用中的連線不同步**
    - 做：Mattermost 打開同步。到「插件」畫面把 Mattermost 這組連線停用。在 Desk Notifier 把測試頻道一則未讀的通知標成已讀。等一分鐘，再把連線啟用，等狀態變回「正常」。
    - 預期：網頁上那個頻道還是未讀。停用期間標的不會在啟用後同步出去。
    - 結果：

18. **桌面通知的按鈕在同一行**
    - 做：讓 Mattermost 收到一則新訊息，看跳出的桌面通知。
    - 預期：三顆按鈕是「打開網頁」「標成已讀」「稍後提醒」，每一顆的字都在同一行。按「稍後提醒」，那一則移到左側的「稍後提醒」，1 小時後再跳。
    - 結果：

## 怎麼看問題

- 沒同步成功時不會跳出來，原因寫在 `%LOCALAPPDATA%\DeskNotifier\logs` 最新的 log，例如「已讀狀態沒有同步到 Mattermost：…」「…封信的已讀狀態沒有同步」。哪一項不通過，請附上當時的 log。log 看得到伺服器的網址和帳號，傳給別人前先看過。
- 一則沒同步成功不會重試。在 Desk Notifier 再標一次未讀、已讀，就會再送一次。
