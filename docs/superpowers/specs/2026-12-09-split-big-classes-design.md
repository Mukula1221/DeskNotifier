# 拆 PluginsViewModel.cs 和 NotificationCenter.cs 設計

2026-12-09。路線文件（`docs/superpowers/plans/2026-12-09-roadmap.md`）階段 5。使用者同一天決定：沒有真的需要使用者決定的地方自己判斷。

## 為什麼

- `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs` 有 965 行，裝了兩個類別：「插件」畫面左欄的一列（`PluginItemViewModel`）和整個畫面（`PluginsViewModel`）。只改一個按鈕的動作，也要翻過整份。
- `src/DeskNotifier.Core/Notifications/NotificationCenter.cs` 有 1001 行。收件夾和回收桶的清單操作，和決定什麼時候跳系統通知（合併、延後、補漏、暫停、通知規則）寫在同一個檔。

## 目標

- 使用者看不到任何改變：畫面、訊息文字、log 都一樣。
- 公開和 internal 的成員不變，呼叫的程式和測試都不用改。
- 現有測試不改就全部通過。
- 每個檔只負責一件事。

## 不做

- 不改任何一行程式的內容，只搬位置。
- 不把 `NotificationCenter` 拆成不同的類別。清單操作和跳通知的決定共用同一把鎖 `_gate` 和同一份狀態，拆成不同類別要把狀態傳來傳去，鎖的範圍和順序可能跟著變。
- 不把「插件」畫面的按鈕動作拆成不同的類別。按鈕的動作和清單的重整共用 `_isBlocked`、`_working`、`_selected` 這些狀態。

## 怎麼切

照 `PluginUpdates.Jobs.cs` 的做法：同一個類別用 `partial` 分成幾個檔，檔名是「類別名稱.負責的事.cs」。`PluginItemViewModel` 本來就是另一個類別，搬到自己的檔。

| 檔案 | 負責 |
|---|---|
| `ViewModels/PluginItemViewModel.cs`（新） | 左欄的一列：狀態文字、圖示、右鍵選單哪些能用。 |
| `ViewModels/PluginsViewModel.cs` | 畫面的狀態：清單、選取、還沒存的修改、忙碌和封鎖。 |
| `ViewModels/PluginsViewModel.Actions.cs`（新） | 按鈕的動作：從檔案安裝、移除、重新啟動、下載、檢查更新、更新主程式。 |
| `Notifications/NotificationCenter.cs` | 欄位、建立、事件、暫停、收通知、補漏、狀態通知、點了通知。 |
| `Notifications/NotificationCenter.List.cs`（新） | 清單上的操作：已讀、未讀、移到回收桶、還原、刪除、清空回收桶、打開、讀完整內文。 |
| `Notifications/NotificationCenter.Toasts.cs`（新） | 決定跳不跳、什麼時候跳，合併和收回系統通知，以及只在這裡用的 `Entry`、`ShownToast`、`Countdown`。 |

## 怎麼驗

- 每搬完一個檔就比對：新舊檔案去掉 `using`、`namespace`、類別宣告和空行之後，排序後的每一行都一樣。
- 每搬完一個檔就編譯並跑那個專案的測試，全部搬完跑整個 `DeskNotifier.slnx`。
