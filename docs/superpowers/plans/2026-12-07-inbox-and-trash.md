# 通知的收件夾、回收桶和左側選單 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 看過的通知留在「通知」畫面上標成已讀，刪除的先進回收桶。左側選單分成「所有通知」、每個插件、「回收桶」。插件還沒啟用時，「插件」畫面有「儲存並啟用」。

**Architecture:** 通知檔 `notifications.dat` 升到第 2 版，每則多記已讀、進收件夾的時間、移進回收桶的時間。讀寫加密檔和版本轉換抽成 DeskKit.Core 的 `EncryptedJsonFile<T>`。`NotificationStore` 管狀態和保留規則，`NotificationCenter` 管系統通知要不要收回、每小時清一次過期的。畫面這邊，左側選單換成 DeskKit.UI 的 `SideNav`，刪除後的「復原」用 DeskKit.UI 的 `MessageBar`。插件介面加 `MarkDeleted`，Mattermost 和 Mail2000 在來源刪掉訊息時改呼叫它。

**Tech Stack:** C#/.NET 10、Avalonia 12、CommunityToolkit.Mvvm、xunit.v3（Microsoft.Testing.Platform）、Avalonia.Headless、FakeTimeProvider。

**Spec:** `desk-notifier/docs/superpowers/specs/2026-12-07-inbox-and-trash-design.md`（下面簡稱「設計」，引用時寫「設計 §8」）。

## Global Constraints

### 分支和 git

- 三個 repo 放在同一層資料夾，都開一個叫 `feature/inbox-and-trash` 的分支：
  - `deskkit`：從 `feature/initial-libraries` 開（Task 1–3）。
  - `desk-notifier`：從 `feature/stage2-main-app` 開（Task 4–10、Task 13）。
  - `desk-notifier-plugins`：從 `main` 開（Task 11–12）。
- `desk-notifier` 用相對路徑參考 `../deskkit`，`desk-notifier-plugins` 用相對路徑參考 `../desk-notifier`。跑測試前，三個 repo 都要在 `feature/inbox-and-trash`。
- git 一律用 `git -c safe.directory=*`。commit 只 add 列出的檔案，不用 `git add -A`。訊息結尾加 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。作者應該是 `Mukula1221`，不是的話停下來回報。不 push。

### 測試指令

- `deskkit`：`dotnet test --solution DeskKit.slnx`。單一類別用 `dotnet test --project tests/DeskKit.Core.Tests --filter-class "*EncryptedJsonFileTests"`。
- `desk-notifier`：`dotnet test --solution DeskNotifier.slnx`。單一類別用 `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-class "*NotificationStoreTests"`。
- `desk-notifier-plugins`：`dotnet test --solution DeskNotifier.Plugins.slnx`。
- 改到哪個 repo，那個 repo 的全部測試都要過。改到 `deskkit` 或 `desk-notifier` 的 `PluginSdk`，下游的 repo 也要跑一次。
- 標成 `[Fact(Explicit = true)]` 的量測用 `--filter-method "*方法名*" --explicit only` 單獨跑【未驗證：xunit.v3 在 Microsoft.Testing.Platform 下的參數】。

### 不能碰的

- 不碰 `desk-notifier/artifacts/app-win`、正在跑的 Desk Notifier、`%LOCALAPPDATA%\DeskNotifier`、Windows 認證管理員。不連真的 Mattermost 或 Mail2000。
- `desk-notifier` 和 `desk-notifier-plugins` 會公開。程式、測試、文件裡不能出現公司名稱、網址、主機名稱、Windows 帳號。

### DeskKit 的規定（Task 1–3）

- 照 `deskkit/CONTRIBUTING.md`。
- 名稱、程式、文件、測試不能提到使用 DeskKit 的產品，也不能用「通知、插件、收件夾」這些 Desk Notifier 的概念。`Architecture.Tests` 會擋 `DeskNotifier`、`Desk Notifier`、`Mattermost`、`Mail2000`。範例改用筆記、日記、聊天紀錄這類題材。
- 公開的類別和方法要有 XML 說明：做什麼、什麼時候丟例外、能不能跨執行緒用。少了會 build 失敗（CS1591）。
- 時間一律經過 `TimeProvider`。`DeskKit.Core` 不加任何套件。
- README 的每個 ```` ```csharp ```` 區塊，要和 `tests/**/ReadmeExamples/` 裡某個檔案的 `#region README` 一字不差（`ReadmeTests` 會檢查）。
- `CHANGELOG.md` 的新項目加在「0.1.0（還沒有發布）」底下對應的套件段落。

### 插件介面的規定（Task 6）

- 照 `desk-notifier/docs/writing-plugins.md`「約定以後怎麼變」：`IPluginContext` 新成員要有預設實作。`PollResult` 新欄位是有預設值的 init 屬性，不能是 null。
- 主程式版本 `desk-notifier/Directory.Build.props` 從 `0.1.0` 升到 `0.2.0`。
- 兩個插件的 `Version` 和 `MinimumHostVersion` 都升到 `0.2.0`。

### 數字

| 項目 | 值 |
|---|---|
| 收件夾保留 | 進收件夾後 30 天 |
| 收件夾上限 | 2000 則 |
| 回收桶保留 | 移進回收桶後 30 天 |
| 回收桶上限 | 2000 則 |
| 定時清理 | 每 1 小時 |
| 每組連線記住的收過的 Id | 最新的 4000 個（原本 2000；改成收件夾加回收桶的上限，永久刪除的才不會因為被擠掉而重新出現） |
| 搜尋延遲 | 停止打字 0.2 秒 |
| 「復原」訊息列 | 5 秒 |
| 選單數字 | 0 不顯示，超過 999 顯示 `999+` |
| 通知檔格式版本 | 2 |

### 畫面文字

一字不改，包含全形標點。

| 地方 | 文字 |
|---|---|
| 左側選單 | 所有通知、回收桶、插件、設定 |
| 清單標題 | 所有通知／插件的顯示名稱／回收桶 |
| 標題旁 | `{n} 則未讀`、都看完了（回收桶不顯示） |
| 清單上方 | 只看未讀、全部標成已讀。搜尋框的浮水印是「搜尋」 |
| 每則的按鈕（收件夾） | 標成已讀、標成未讀、刪除 |
| 每則的按鈕（回收桶） | 移回收件夾、永久刪除 |
| 空的時候 | 還沒有通知、回收桶是空的、找不到符合的通知 |
| 刪除後的訊息列 | 文字「已移到回收桶」，按鈕「復原」 |
| 回收桶上方 | 超過 30 天的通知會自動刪除。按鈕「清空回收桶」 |
| 永久刪除的確認 | 標題「要永久刪除這則通知嗎？」，說明「刪除後找不回來。」，按鈕「刪除」「取消」 |
| 清空回收桶的確認 | 標題「要永久刪除回收桶裡的 {n} 則通知嗎？」，說明「刪除後找不回來。」，按鈕「刪除」「取消」 |
| 「插件」畫面 | 儲存並啟用、啟用、儲存、儲存中…、啟用中…、已儲存並啟用、`已儲存，但沒有啟用：{原因}` |
| 常駐圖示的提示 | `{n} 則未讀` |
| 通知檔太新 | 通知清單是比較新的 Desk Notifier 存的，這一版讀不懂。請更新 Desk Notifier。 |

### 程式寫法

- 既有檔案的風格優先。不吞例外。不為了讓測試過而改測試的意思。
- 程式碼註解和文件用繁體中文：只寫「為什麼」、反直覺的處理、陷阱。一則註解講一件事。
- log 只記動作和數量，不記標題、內文、搜尋打的字（設計 §14）。
- 新加的文字只用 `DeskKitTextBrush`、`DeskKitSubtleBrush`、`DeskKitAccentBrush`，放在 DeskKit 既有的底色上，文字本身不調透明度。DeskKit 的 `PaletteTests` 已經保證這些組合對比至少 4.5（設計 §16 第 21 項）。

## Review Focus

1. 刪除後 5 秒內，那則通知在來源被刪掉，或插件被移除：按「復原」什麼都不做，不丟例外，訊息列關掉（Task 7 `Undo_AfterTheItemIsGone_DoesNothing`）。
2. 電腦時間往回調：進收件夾和移進回收桶的時間比現在晚的，當成現在。通知不會馬上被移走，也不會永遠不過期（Task 4 `ClockMovedBack_CountsFromNow`）。
3. 正在看的插件被移除：選單回到「所有通知」，清單顯示全部（Task 2 `RemovedSelectedChild_SelectsItsParent`、Task 9 `RemovedPluginWhileSelected_FallsBackToAll`）。
4. 開著搜尋或「只看未讀」時收到新通知：新通知照樣套用篩選。「全部標成已讀」不影響按下之後才到的（Task 7 `NewItemsWhileFiltering_FollowTheFilter`、`MarkAllRead_OnlyTheShownItems`）。
5. 通知所屬的插件已經不在（例如插件資料夾被手動刪掉）：通知照樣出現在「所有通知」和回收桶，用預設圖示，選單沒有那一列（Task 7 `UnknownConnection_StillShownInAll`）。

## 檔案地圖

| 檔案 | 負責什麼 | Task |
|---|---|---|
| `deskkit/src/DeskKit.Core/Storage/EncryptedJsonFile.cs` | 讀寫帶格式版本號的加密 JSON | 1 |
| `deskkit/src/DeskKit.Core/Storage/NewerFileVersionException.cs` | 檔案比程式新時丟的例外 | 1 |
| `deskkit/src/DeskKit.Core/Storage/BrokenFile.cs` | 壞檔改名的規則，`JsonStore` 和上面共用 | 1 |
| `deskkit/src/DeskKit.UI/SideNav.cs`、`SideNavItem.cs` | 側邊選單和它的一列 | 2 |
| `deskkit/src/DeskKit.UI/MessageBar.cs` | 底部訊息列 | 3 |
| `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationStore.cs` | 通知檔：收件夾、回收桶、保留規則 | 4 |
| `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationCenter.cs` | 系統通知要不要跳、要不要收回 | 5 |
| `desk-notifier/src/DeskNotifier.PluginSdk/IPluginContext.cs`、`PollingNotifierPlugin.cs` | 插件介面 | 6 |
| `desk-notifier/src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`、`NotificationItemViewModel.cs`、`ListPlace.cs` | 「通知」畫面的資料 | 7–8 |
| `desk-notifier/src/DeskNotifier.App/Views/NotificationsView.axaml` | 「通知」畫面 | 7–8 |
| `desk-notifier/src/DeskNotifier.App/ViewModels/ConfirmViewModel.cs`、`Views/ConfirmDialog.axaml` | 確認視窗，由原本的「移除插件」確認視窗改成共用 | 8 |
| `desk-notifier/src/DeskNotifier.App/Views/MainWindow.axaml`、`ViewModels/MainViewModel.cs` | 主視窗和左側選單 | 9 |
| `desk-notifier/src/DeskNotifier.App/ViewModels/PluginDetailViewModel.cs` | 「插件」畫面右欄的資料 | 10 |
| `desk-notifier-plugins/src/Mattermost/MattermostRunner.cs` | Mattermost 即時連線的處理 | 11 |
| `desk-notifier-plugins/src/Mail2000/MailPoller.cs` | Mail2000 每一輪查信 | 12 |

執行順序照 Task 編號。相依：1 → 4 → 5 → 6 → 11、12。2、3、5 → 7 → 8 → 9。10 只需要現有的程式。13 最後。

---

### Task 1: DeskKit.Core 的加密 JSON 檔

**Files:**
- Create: `deskkit/src/DeskKit.Core/Storage/EncryptedJsonFile.cs`
- Create: `deskkit/src/DeskKit.Core/Storage/NewerFileVersionException.cs`
- Create: `deskkit/src/DeskKit.Core/Storage/BrokenFile.cs`（internal）
- Modify: `deskkit/src/DeskKit.Core/Storage/JsonStore.cs:210-211`（`BrokenPath` 改呼叫 `BrokenFile.PathFor`）
- Modify: `deskkit/src/DeskKit.Core/README.md`（「要用哪個類別」表格加一列，「加密的檔案」加一段用法）
- Modify: `deskkit/CHANGELOG.md`（DeskKit.Core 段落）
- Create: `deskkit/tests/DeskKit.Core.Tests/EncryptedJsonFileTests.cs`
- Create: `deskkit/tests/DeskKit.Core.Tests/ReadmeExamples/KeepJournal.cs`（README 範例：加密存日記，第 1 版轉第 2 版）

**Interfaces:**
- Produces（namespace `DeskKit.Core.Storage`）：
  ```csharp
  public sealed class EncryptedJsonFile<T> where T : class
  {
      public EncryptedJsonFile(string path, string purpose, byte[] key, int version, JsonSerializerOptions? options = null);
      public bool WasBroken { get; }                    // 最近一次 Read 發現檔案壞了
      public T? Read(Func<int, JsonElement, T> upgrade); // 沒有檔案或壞掉回傳 null
      public void Write(T value);
  }
  public sealed class NewerFileVersionException : Exception
  {
      public NewerFileVersionException(int fileVersion, int supportedVersion);
      public int FileVersion { get; }
      public int SupportedVersion { get; }
  }
  internal static class BrokenFile { public static string PathFor(string path); } // a.dat → a.broken.dat
  ```
- 檔案內容是一個 JSON 物件，第一個屬性是 `"Version"`，後面接 `T` 的屬性，例如 `{"Version":2,"Notes":[...]}`。這和 Desk Notifier 第 1 版通知檔的寫法一樣，所以舊檔不用特別處理。
- 加密交給現有的 `EncryptedFile`，`purpose` 和 `key` 原樣傳進去。`EncryptedFile` 自己的 `FormatVersion` 是加密容器的版本，和這裡的 `version` 是兩回事，不要共用名稱。

`Read` 的規則：

| 情況 | 結果 |
|---|---|
| 檔案不存在 | 回傳 null，`WasBroken` 是 false |
| 解不開（`CryptographicException`）、不是 JSON 物件、沒有 `Version`、`Version` 不是大於 0 的整數、內容對不上 `T`（`JsonException`）、`upgrade` 丟 `JsonException` | 檔案改名成 `BrokenFile.PathFor(path)`，覆蓋舊的壞檔。回傳 null，`WasBroken` 是 true |
| `Version` 比 `version` 大 | 丟 `NewerFileVersionException`，檔案不動 |
| `Version` 比 `version` 小 | 回傳 `upgrade(檔案的版本, 整份 JSON 的根)`。不寫檔，呼叫的人下次 `Write` 才存成新版 |
| `Version` 等於 `version` | 拿掉 `Version` 後反序列化成 `T` |
| `upgrade` 丟其他例外、`IOException`、`UnauthorizedAccessException` | 原樣往上丟，檔案不動 |

`Write`：`T` 序列化後不是 JSON 物件，或已經有 `Version` 屬性，丟 `ArgumentException`，什麼都不寫。可以跨執行緒呼叫，和 `EncryptedFile` 一樣。

- [ ] **Step 1: 寫失敗的測試** `EncryptedJsonFileTests`，用 `TempFolder` 和 `RandomNumberGenerator.GetBytes(32)` 的金鑰：
  - `Written_CanBeReadBack`
  - `MissingFile_IsNull_AndNotBroken`
  - `WrittenFile_StartsWithTheVersion`：用 `EncryptedFile` 解開，第一個屬性是 `"Version": 2`，後面是 `T` 的屬性。
  - `OlderVersion_IsGivenToUpgrade_WithTheWholeDocument`：用 `EncryptedFile` 寫 `{"Version":1,"Lines":["a"]}`，以第 2 版讀。`upgrade` 收到 `1` 和含 `Lines` 的根，回傳值就是 `Read` 的結果。
  - `UpgradedContent_IsNotWrittenUntilWrite`：讀完後檔案的位元組沒變。
  - `NewerVersion_Throws_AndKeepsTheFile`：檔案寫 `Version` 3，以第 2 版讀。例外的 `FileVersion` 是 3、`SupportedVersion` 是 2。檔案位元組沒變，沒有 `.broken` 檔。
  - `WrongKey_IsBroken_AndRenamed`：換一把金鑰讀。回傳 null，`WasBroken` 是 true，`x.broken.dat` 的位元組等於原檔，`x.dat` 不在了。
  - `NotADocumentWithAVersion_IsBroken`（Theory）：`[]`、`{"Lines":[]}`、`{"Version":"2"}`、`{"Version":0}`、`not json`。
  - `ContentThatDoesNotFit_IsBroken`：options 開 `RespectNullableAnnotations`，非 nullable 屬性是 null。
  - `UpgradeThrowingJsonException_IsBroken`
  - `UpgradeThrowingSomethingElse_PassesThrough_AndKeepsTheFile`：`InvalidOperationException` 原樣丟出，檔案沒變，沒有 `.broken` 檔。
  - `ValueWithItsOwnVersion_IsRejected`：`T` 有 `Version` 屬性，`Write` 丟 `ArgumentException`，檔案不存在。
  - `SecondBrokenFile_ReplacesTheFirst`
- [ ] **Step 2: 跑 `dotnet test --project tests/DeskKit.Core.Tests --filter-class "*EncryptedJsonFileTests"`，確認編譯失敗（類別還不存在）**
- [ ] **Step 3: 實作上面三個類別，`JsonStore` 改用 `BrokenFile.PathFor`**
- [ ] **Step 4: 寫 README 範例**：`ReadmeExamples/KeepJournal.cs` 照 `EncryptNotes.cs` 的寫法（繼承 `ReadmeExample`，`#region README`，`[Fact]` 檢查 `Console.Printed`）。範例內容：日記第 1 版只有文字，第 2 版多了日期，用 `upgrade` 轉換。README「加密的檔案」補一段：什麼時候用這個類別、版本怎麼轉、壞掉和太新各會怎樣。「要用哪個類別」表格加一列「加密存一份會改版的資料 → `EncryptedJsonFile<T>`」。
- [ ] **Step 5: CHANGELOG 的 DeskKit.Core 加一條**：`` - `EncryptedJsonFile<T>`、`NewerFileVersionException`：加密的 JSON 檔，記著格式版本。舊版本交給呼叫的程式轉換，檔案比程式新時丟例外，壞掉時改名留著。``
- [ ] **Step 6: 跑 `dotnet test --solution DeskKit.slnx`，全部通過**
- [ ] **Step 7: Commit**

```bash
git add src/DeskKit.Core/Storage/EncryptedJsonFile.cs src/DeskKit.Core/Storage/NewerFileVersionException.cs src/DeskKit.Core/Storage/BrokenFile.cs src/DeskKit.Core/Storage/JsonStore.cs src/DeskKit.Core/README.md CHANGELOG.md tests/DeskKit.Core.Tests/EncryptedJsonFileTests.cs tests/DeskKit.Core.Tests/ReadmeExamples/KeepJournal.cs
git commit -m "feat: 加密的 JSON 檔記著格式版本，舊版本交給呼叫的程式轉換"
```

---

### Task 2: DeskKit.UI 的側邊選單

**Files:**
- Create: `deskkit/src/DeskKit.UI/SideNavItem.cs`
- Create: `deskkit/src/DeskKit.UI/SideNav.cs`
- Modify: `deskkit/src/DeskKit.UI/Look/Styles.axaml`（選單每一列的樣式。`RadioButton.chip` 的 `ControlTheme` 改成 `TargetType="ToggleButton"`，selector 改成 `:is(ToggleButton).chip`，讓 `ToggleButton.chip` 也能用）
- Modify: `deskkit/tests/DeskKit.UI.Tests/GalleryWindow.axaml`、`GalleryWindow.axaml.cs`（加一個 `SideNav` 和一個 `ToggleButton.chip`，讓 `GalleryTests` 的對比檢查涵蓋）
- Modify: `deskkit/src/DeskKit.UI/README.md`（新增「## 側邊選單」，「外觀」的樣式表加 `ToggleButton.chip`）
- Modify: `deskkit/CHANGELOG.md`（DeskKit.UI 段落）
- Create: `deskkit/tests/DeskKit.UI.Tests/SideNavTests.cs`
- Create: `deskkit/tests/DeskKit.UI.Tests/NavWindow.cs`（測試用視窗，照 `FormWindow.cs` 的寫法）
- Create: `deskkit/tests/DeskKit.UI.Tests/ReadmeExamples/SideNavExample.cs`（README 範例；資料夾不存在就建立）

**Interfaces:**
- Produces（namespace `DeskKit.UI`）：
  ```csharp
  public sealed class SideNavItem : ObservableObject
  {
      public SideNavItem(string key, string text);
      public string Key { get; }
      public string Text { get; set; }
      public Geometry? Icon { get; set; }          // 24x24 的線條圖示，用這一列的文字顏色畫
      public int Count { get; set; }
      public string? CountText { get; }            // Count <= 0 是 null，1–999 是數字，超過 999 是 "999+"
      public bool IsExpanded { get; set; }         // 預設 true
      public bool StartsGroup { get; init; }       // 上面畫一條分隔線
      public ObservableCollection<SideNavItem> Children { get; }
  }
  public sealed class SideNav : Control // 實際的基底類別由實作的人選，只要符合下面的行為
  {
      public static readonly StyledProperty<IList<SideNavItem>?> ItemsProperty;
      public static readonly StyledProperty<SideNavItem?> SelectedItemProperty; // 預設 TwoWay
      public IList<SideNavItem>? Items { get; set; }
      public SideNavItem? SelectedItem { get; set; }
  }
  ```

行為：

- 只畫一層子項目，子項目的 `Children` 不畫（寫在 XML 說明）。
- 選到的那一列用 chip 選到時的顏色：底色 `DeskKitAccentBackgroundBrush`，文字 `DeskKitAccentBrush`。滑鼠移過去文字變 `DeskKitTextBrush`，鍵盤焦點有主題色外框。和現在 `MainWindow.axaml` 的 `RadioButton.page` 看起來一樣：字 14、內距 10,7、圖示 16x16、線寬 1.7。
- 有子項目的那一列左邊有箭頭。按箭頭只收合或展開，不改 `SelectedItem`。子項目縮排，和上層的文字對齊。
- 數字靠右，用 `TextBlock.caption` 的大小和顏色，選到時跟著那一列的文字顏色。
- 文字太長用「…」截掉。被截掉的那一列，滑鼠移上去顯示全名。沒被截掉的不顯示提示【未驗證：Avalonia 12 有沒有現成的屬性判斷文字被截掉，沒有的話量寬度】。
- 列多到放不下時可以捲動。
- 鍵盤：Tab 進來停在選到的那一列。上下鍵在看得到的列之間移動並選取。Home、End 到第一列和最後一列。左鍵：展開的上層收合；子項目跳到上層。右鍵：收合的上層展開。
- 收合時，選到的是它的子項目，改選這個上層。
- 選到的那一列被拿掉（從 `Items` 或某個 `Children` 移除）：有上層就改選上層，沒有就變成 null。
- 螢幕報讀念的名稱：`Text`，有數字時加一個空格和 `CountText`，例如「工作 3」。
- `Text`、`Count`、`Icon`、`Children` 改了，畫面立刻跟著變。

- [ ] **Step 1: 寫失敗的測試** `SideNavTests`（`HeadlessApp.Run`，視窗用 `NavWindow`，外觀用 `Looks.All` 的第一個）：
  - `Click_SelectsTheRow`
  - `Arrow_CollapsesAndExpands_WithoutChangingTheSelection`
  - `Collapse_WhileAChildIsSelected_SelectsTheParent`
  - `UpAndDown_MoveThroughVisibleRows`：展開時從上層按下鍵到第一個子項目。收合時跳過子項目。
  - `HomeAndEnd_GoToTheEnds`
  - `LeftAndRight_CollapseExpandAndGoToTheParent`
  - `CountText_FollowsTheRules`（Theory）：-1 → null、0 → null、5 → "5"、999 → "999"、1000 → "999+"。
  - `Changes_ShowRightAway`：改 `Text`、`Count`，加一個子項目，畫面上找得到新的文字。
  - `RemovedSelectedChild_SelectsItsParent`
  - `RemovedSelectedTopRow_SelectsNothing`
  - `StartsGroup_DrawsALineAbove`
  - `AutomationName_HasTextAndCount`
  - `LongText_IsTrimmed_AndShowsTheFullTextOnHover`、`ShortText_HasNoTooltip`
  - `ToggleChip_LooksLikeRadioChip`：勾起來的 `ToggleButton.chip`，`Background` 和 `Foreground` 分別是 `DeskKitAccentBackgroundBrush`、`DeskKitAccentBrush`。
  - `GalleryTests` 裡現有的對比檢查（`Readable.Check`）涵蓋到 gallery 新加的選單和 chip。檢查是逐個控制項列的話，加一個 `SideNav_IsReadableInEveryLook`。
- [ ] **Step 2: 跑 `dotnet test --project tests/DeskKit.UI.Tests --filter-class "*SideNavTests"`，確認失敗**
- [ ] **Step 3: 實作 `SideNavItem`、`SideNav` 和樣式**
- [ ] **Step 4: README 和 CHANGELOG**：README 範例是筆記程式的選單（全部筆記、底下工作和生活、封存、設定）。CHANGELOG：`` - `SideNav`、`SideNavItem`：側邊選單。每一列有圖示、文字、數字，可以有一層子項目並收合，可以只用鍵盤操作。`` 和 `` - 共用樣式 `ToggleButton.chip`：和 `RadioButton.chip` 一樣的外觀，按一下切換。``
- [ ] **Step 5: 跑 `dotnet test --solution DeskKit.slnx`，全部通過**
- [ ] **Step 6: Commit**

```bash
git add src/DeskKit.UI/SideNavItem.cs src/DeskKit.UI/SideNav.cs src/DeskKit.UI/Look/Styles.axaml src/DeskKit.UI/README.md CHANGELOG.md tests/DeskKit.UI.Tests/SideNavTests.cs tests/DeskKit.UI.Tests/NavWindow.cs tests/DeskKit.UI.Tests/GalleryWindow.axaml tests/DeskKit.UI.Tests/GalleryWindow.axaml.cs tests/DeskKit.UI.Tests/ReadmeExamples/SideNavExample.cs
git commit -m "feat: 側邊選單，可以有子項目、顯示數字、只用鍵盤操作"
```

（`GalleryTests.cs` 有改的話一起 add。）

---

### Task 3: DeskKit.UI 的底部訊息列

**Files:**
- Create: `deskkit/src/DeskKit.UI/MessageBar.cs`
- Modify: `deskkit/src/DeskKit.UI/Look/Styles.axaml`（訊息列的外觀：卡片底色、線條框、圓角 12、按鈕用 `Button.flat.accent`）
- Modify: `deskkit/tests/DeskKit.UI.Tests/DeskKit.UI.Tests.csproj`（加 `<PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" />`）
- Modify: `deskkit/tests/DeskKit.UI.Tests/GalleryWindow.axaml`、`.axaml.cs`（加一個顯示中的訊息列）
- Modify: `deskkit/src/DeskKit.UI/README.md`（新增「## 底部訊息列」）、`deskkit/CHANGELOG.md`
- Create: `deskkit/tests/DeskKit.UI.Tests/MessageBarTests.cs`
- Create: `deskkit/tests/DeskKit.UI.Tests/ReadmeExamples/MessageBarExample.cs`

**Interfaces:**
- Produces（namespace `DeskKit.UI`）：
  ```csharp
  public sealed class MessageBar : Control // 基底類別由實作的人選
  {
      public MessageBar();                    // 用 TimeProvider.System
      internal MessageBar(TimeProvider time);
      public TimeSpan ShowFor { get; set; }   // 預設 5 秒
      public bool IsOpen { get; }
      public string? Text { get; }
      public void Show(string text, string actionText, Action action);
      public void Close();
  }
  ```

行為：

- 關著時不佔位置（`IsVisible` 是 false）。
- `Show` 換掉目前的文字和按鈕，重新計時。舊的 `action` 不會再被呼叫。
- 滑鼠在訊息列上，或鍵盤焦點在訊息列裡面時，不計時。離開後從頭算 `ShowFor`。
- 按按鈕：先關掉，再呼叫 `action`。`action` 丟的例外不接，照 Avalonia 一般的方式往上丟。
- 計時用 `TimeProvider`，時間到時用 `Dispatcher.UIThread.Post` 回到畫面執行緒關掉。

- [ ] **Step 1: 寫失敗的測試** `MessageBarTests`（`FakeTimeProvider`）：
  - `Show_ShowsTheTextAndTheAction`
  - `ClosesAfterShowFor`：前進 4.9 秒還開著，再 0.1 秒關掉。
  - `PointerOver_KeepsItOpen_AndLeavingRestartsTheWait`：滑鼠移上去後前進 10 秒還開著。移開後前進 4.9 秒還開著，再 0.1 秒關掉。
  - `KeyboardFocusOnTheAction_KeepsItOpen`
  - `Action_ClosesFirst_ThenRuns`：`action` 裡讀到的 `IsOpen` 是 false，只被呼叫一次。
  - `ShowAgain_ReplacesTheAction_AndRestartsTheWait`
  - `Close_StopsTheTimer`：關掉後再 `Show`，計時從新的那次算。
- [ ] **Step 2: 跑 `dotnet test --project tests/DeskKit.UI.Tests --filter-class "*MessageBarTests"`，確認失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: README 和 CHANGELOG**：README 範例是筆記程式刪掉一則筆記後「已封存　復原」。CHANGELOG：`` - `MessageBar`：視窗下方的一行訊息加一個按鈕，幾秒後自動關掉。滑鼠或鍵盤焦點在上面時不關。``
- [ ] **Step 5: 跑 `dotnet test --solution DeskKit.slnx`，全部通過**
- [ ] **Step 6: Commit**

```bash
git add src/DeskKit.UI/MessageBar.cs src/DeskKit.UI/Look/Styles.axaml src/DeskKit.UI/README.md CHANGELOG.md tests/DeskKit.UI.Tests/DeskKit.UI.Tests.csproj tests/DeskKit.UI.Tests/GalleryWindow.axaml tests/DeskKit.UI.Tests/GalleryWindow.axaml.cs tests/DeskKit.UI.Tests/MessageBarTests.cs tests/DeskKit.UI.Tests/ReadmeExamples/MessageBarExample.cs
git commit -m "feat: 底部訊息列，幾秒後自動關掉，滑鼠或焦點在上面時不關"
```

---

### Task 4: 通知檔第 2 版

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationStore.cs`（通知檔的讀寫和規則）
- Modify: `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationCenter.cs`（只把 `UnseenItem` 改名成 `StoredItem`，行為不變）
- Modify: 用到 `UnseenItem` 的地方，只改名：`desk-notifier/src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`、`NotificationItemViewModel.cs`，以及測試
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/NotificationStoreTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `EncryptedJsonFile<T>`、`NewerFileVersionException`。
- Produces（namespace `DeskNotifier.Core.Notifications`）：
  ```csharp
  // 取代 UnseenItem
  public sealed record StoredItem(
      string ConnectionId, NotificationItem Item, DateTimeOffset VisibleAt,
      bool IsRead, DateTimeOffset InboxSince, DateTimeOffset? TrashedAt)
  {
      public bool IsInTrash => TrashedAt is not null;
  }

  public sealed class NotificationStore
  {
      public const int MaxInbox = 2000;
      public const int MaxTrash = 2000;
      public IReadOnlyList<StoredItem> Items { get; }   // 收件夾和回收桶全部，新的在前；每次讀都是當下的一份
      public bool Add(string connectionId, NotificationItem item);                 // 不變
      public bool Remove(string connectionId, string itemId);                      // 永久刪除，收件夾或回收桶都可以
      public void Remove(IReadOnlyCollection<StoredItem> items);                   // 不變，永久刪除
      public bool MarkRead(string connectionId, string itemId);                    // 還在等 HoldFor 的直接永久刪除
      public bool MarkRead(IReadOnlyCollection<StoredItem> items);                 // 只寫一次檔
      public bool MarkUnread(string connectionId, string itemId);                  // 只對收件夾有效
      public bool MoveToTrash(string connectionId, string itemId);                 // 只對收件夾有效
      public bool Restore(string connectionId, string itemId);                     // 只對回收桶有效
      public int EmptyTrash();                                                     // 回傳刪了幾則
      public bool Tidy();                                                          // 過期和超過上限的處理
      public void ForgetConnection(string connectionId);                           // 不變
      public void SavePending();                                                   // 不變
  }
  ```
- 回傳 bool 的方法：有改變才是 true，才寫檔。找不到那一則、或已經是那個狀態，回傳 false，不寫檔。
- `Items` 換新的一份時，沒變的那幾則 `Item` 要是同一個 `NotificationItem` 物件。`NotificationCenter` 用 `NotificationItem` 的參考認一則通知。

狀態怎麼變（設計 §8、§9）：

| 方法 | `IsRead` | `InboxSince` | `TrashedAt` |
|---|---|---|---|
| `Add` | false | 現在 | null |
| `MarkRead`（已經可以顯示的） | true | 不變 | 不變 |
| `MarkRead`（`VisibleAt` 還沒到） | — 整則刪掉，Id 留在收過的清單 | | |
| `MarkUnread` | false | 不變 | 必須是 null |
| `MoveToTrash` | 不變 | 不變 | 現在 |
| `Restore` | 不變 | 現在 | null |

`Tidy` 的順序（`Add` 和建構時也照這個做）：

1. `InboxSince`、`TrashedAt`、收到的時間比現在晚的，改成現在。
2. 收件夾裡 `InboxSince` 早於「現在 − 30 天」的，`TrashedAt` 設成現在。
3. 收件夾超過 2000 則，依 `InboxSince` 從舊的開始移到回收桶，`TrashedAt` 設成現在。
4. 回收桶裡 `TrashedAt` 早於「現在 − 30 天」的永久刪除。
5. 回收桶超過 2000 則，依 `TrashedAt` 從舊的開始永久刪除。`TrashedAt` 一樣時，`InboxSince` 舊的先刪。

存檔：

- `EncryptedJsonFile<Content>`，purpose 還是 `"notifications"`，金鑰還是 `SecretKey.GetOrCreate(secrets, "store-key")`，版本 2。
- 第 2 版的每一則：`Entry(string ConnectionId, NotificationItem Item, DateTimeOffset ReceivedAt, bool IsRead, DateTimeOffset InboxSince, DateTimeOffset? TrashedAt)`。`Content` 拿掉 `Version`，由 `EncryptedJsonFile` 處理。
- 第 1 版轉第 2 版：每則 `IsRead = false`、`InboxSince = ReceivedAt`、`TrashedAt = null`。
- 建構時 `Tidy` 有改到東西的話，記成還沒存（`_isUnsaved`），不在建構函式裡寫檔。Task 5 的 `NotificationCenter` 建構完會呼叫 `SavePending`。只是從第 1 版轉過來、沒有其他改變的，不算還沒存（設計 §11：等下一次存檔才寫成第 2 版）。
- `NewerFileVersionException` 轉成 `NotSupportedException`，訊息改成 Global Constraints 的「通知檔太新」那句，原本的例外放進 `InnerException`。`AppServices` 對 `NotSupportedException` 的處理不動。
- 每組連線收過的 Id 上限從 2000 改成 4000。
- `Add` 照舊在返回前寫完檔。插件等 `Publish` 返回才存「上次看到哪裡」，順序不能反過來（設計 §13）。
- `ForgetConnection` 收件夾和回收桶的都刪（設計 §8：移除插件、帳號或 server 改了）。

這一步 `NotificationCenter` 只做最少的改動，讓畫面行為和現在一樣，Task 5 再改：讀 `_store.Items` 的地方都先濾掉 `IsRead` 和 `IsInTrash` 的。這樣 30 天到了移進回收桶的通知，對通知中心來說還是「從清單消失」，系統通知照樣收回。

- [ ] **Step 1: 改既有的測試**：`UnseenItem` 改成 `StoredItem`，期望值補上 `IsRead: false, InboxSince: 收到的時間, TrashedAt: null`。原本測 1000 則上限、2000 個 Id 上限的，改成新的數字。原本「超過 30 天就刪掉」的測試改成「移到回收桶」。
- [ ] **Step 2: 寫失敗的新測試**（`NotificationStoreTests`，`Open()` 是重新建一個 store，等於重開程式）：
  - `MarkRead_KeepsTheItem_AcrossRestart`
  - `MarkRead_WhileHeld_RemovesIt_AndItNeverComesBack`：`HoldFor` 3 秒，前進 2 秒後 `MarkRead`，`Items` 空的。再 `Add` 同一個 Id 回傳 false。
  - `MarkRead_AfterHold_KeepsIt`
  - `MarkRead_InTrash_StaysInTrash`
  - `MarkReadMany_WritesOnce`：用 `Saved` 事件數次數，是 1。
  - `MarkUnread_InTrash_DoesNothing`
  - `MoveToTrash_KeepsTheReadState`
  - `Restore_StartsTheThirtyDaysAgain_AndKeepsTheReadState`
  - `Remove_FromInboxOrTrash_AndItNeverComesBack`
  - `EmptyTrash_RemovesOnlyTheTrash_AndCountsThem`
  - `ForgetConnection_RemovesItsInboxAndTrash`：別的連線的不動（設計 §16 第 17 項）。
  - `RemovedContent_IsNotInTheFile`：`Remove` 一則、`EmptyTrash` 一則後，用 `EncryptedFile` 和同一把金鑰解開通知檔，UTF-8 文字裡找不到那兩則的標題和內文（設計 §14）。
  - `Tidy_MovesInboxOlderThan30DaysToTrash`
  - `Tidy_DeletesTrashOlderThan30Days`
  - `Tidy_InboxOverTheLimit_MovesTheOldestByInboxSince`：2001 則，最舊的那則先 `MoveToTrash` 再 `Restore`，它留在收件夾，被移走的是第二舊的。
  - `Tidy_TrashOverTheLimit_DeletesTheOldestByTrashedAt`
  - `RestoredItem_IsNotMovedAgainByTheNextTidy`（設計 §16 第 16 項）
  - `Restart31DaysLater_MovesToTrash_And31MoreDaysEmptiesIt`：重開時在 +31 天，通知在回收桶。呼叫 `SavePending` 後在 +62 天重開，回收桶空的（設計 §16 第 9 項）。
  - `Version1File_BecomesUnreadInbox`：用 `EncryptedFile` 寫一份第 1 版的檔案（照現在 `Content` 的 JSON 形狀），打開後每則 `IsRead` false、`InboxSince` 等於收到的時間、`TrashedAt` null。打開後檔案位元組沒變（設計 §16 第 11 項）。
  - `Version1File_OlderThan30Days_GoesToTrash_NotLost`
  - `NewerFile_StillStopsTheProgram`：第 3 版的檔案，丟 `NotSupportedException`，訊息是 Global Constraints 那句，檔案位元組沒變。
  - `ClockMovedBack_CountsFromNow`：在 T 收到，用 T − 10 天的時間重開。`InboxSince` 變成 T − 10 天。前進 29 天還在收件夾，再 1 天移到回收桶。
  - `MarkRead_With4000LongItems_TakesUnder100ms`（`[Fact(Explicit = true)]`）：收件夾 2000 則、回收桶 2000 則，內文各 1000 字。量 10 次 `MarkRead` 的平均時間，斷言小於 100 ms，並用 `TestContext.Current.SendDiagnosticMessage` 印出平均值。
- [ ] **Step 3: 跑 `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-class "*NotificationStoreTests"`，確認失敗**
- [ ] **Step 4: 實作 `NotificationStore`。`NotificationCenter` 照上面濾掉已讀和回收桶的，App 只把型別改名**
- [ ] **Step 5: 跑 Explicit 的量測**：`dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-method "*TakesUnder100ms" --explicit only`。把平均值寫進回報。超過 100 ms 的話不要自己改成背景存檔，停下來回報（設計 §13）。
- [ ] **Step 6: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**
- [ ] **Step 7: Commit**

```bash
git add src/DeskNotifier.Core/Notifications/NotificationStore.cs src/DeskNotifier.Core/Notifications/NotificationCenter.cs src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs src/DeskNotifier.App/ViewModels/NotificationItemViewModel.cs tests/DeskNotifier.Core.Tests/NotificationStoreTests.cs
git commit -m "feat: 通知檔升到第 2 版，記已讀、收件夾和回收桶"
```

（其他只改型別名稱的測試檔一起列出來 add。）

---

### Task 5: 通知中心改成收件夾和回收桶

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.Core/Notifications/NotificationCenter.cs`（系統通知要不要跳、要不要收回）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`、`NotificationItemViewModel.cs`、`desk-notifier/src/DeskNotifier.App/App.axaml.cs:207`（只換成新的方法名稱，畫面行為還是只列未讀，Task 7 再改）
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/NotificationCenterTests.cs`

**Interfaces:**
- Consumes: Task 4 的 `NotificationStore`、`StoredItem`。
- Produces（`NotificationCenter`）：
  ```csharp
  public IReadOnlyList<StoredItem> Inbox { get; }   // 收件夾，不含還在等 HoldFor 的，新的在前
  public IReadOnlyList<StoredItem> Trash { get; }   // 回收桶，新的在前
  public int UnreadCount { get; }                    // Inbox 裡沒讀的數量
  public event Action? Changed;                      // Inbox 或 Trash 有任何改變
  public void MarkRead(string connectionId, string itemId);            // 使用者和插件共用
  public void MarkAllRead(IReadOnlyCollection<StoredItem> items);      // 只動傳進來的
  public void MarkUnread(string connectionId, string itemId);
  public void MoveToTrash(string connectionId, string itemId);
  public void Restore(string connectionId, string itemId);
  public void Delete(string connectionId, string itemId);              // 永久刪除。使用者的「永久刪除」和插件的 MarkDeleted 共用
  public int EmptyTrash();
  public void Open(string connectionId, string itemId);                // 標成已讀，留在原本的地方
  ```
- 拿掉 `Unseen`、`MarkSeen`、`MarkAllSeen`。其他成員不變。

行為：

- 系統通知收回：一則通知從「收件夾未讀」變成已讀、移到回收桶、或被永久刪除時，收回它的系統通知，也從補漏的待公告清單拿掉。做法：`FollowTheList` 除了比對加入和拿掉的，也比對留下來的那幾則狀態有沒有從「收件夾未讀」變成別的。
- 標成未讀、復原、移回收件夾，不再跳系統通知。
- 還在等 `HoldFor` 時被 `MarkRead` 或 `Delete`：不跳，也不在 `Inbox`（store 已經刪掉）。
- `Open`：先標成已讀。網址可以開就觸發 `OpenRequested`，不能開就觸發 `ListRequested`（設計 §7：網址不能開時只標成已讀）。
- 每小時呼叫一次 `_store.Tidy()`：用 `TimeProvider.CreateTimer`，週期 1 小時，有改變時觸發 `Changed`。`Dispose` 停掉計時器。
- 建構時，跟上清單之後呼叫 `_store.SavePending()`，把建構時 `Tidy` 的結果寫進檔案。
- `Changed` 只在看得到的東西變了才觸發。還在等 `HoldFor` 的那一則被刪掉，不觸發。

App 這一步只換名稱：

- `NotificationsViewModel` 的 `_shown` 改成 `center.Inbox` 裡沒讀的。`MarkAllSeenCommand` 改呼叫 `MarkAllRead`。
- `NotificationItemViewModel.MarkSeenCommand` 改呼叫 `MarkRead`。
- `App.axaml.cs` 的常駐圖示改用 `UnreadCount`。
- App 現有的測試應該全部照樣通過。

- [ ] **Step 1: 改既有的測試**：`MarkSeen` 改 `MarkRead`，`Unseen` 改 `Inbox`。`HeldItem_ReadMeanwhile_NeverShows(bool isSeenHere)` 改成不帶參數，只測插件的 `MarkRead`，因為還在等的通知使用者看不到。
- [ ] **Step 2: 寫失敗的新測試**（`NotificationCenterTests`）：
  - `MarkRead_KeepsItInTheInbox_AndWithdrawsTheToast`
  - `Delete_WhileHeld_NeverShows`
  - `Delete_WithdrawsTheToast_AndRemovesItEverywhere`
  - `MoveToTrash_WithdrawsTheToast`
  - `MarkUnreadOrRestore_DoesNotShowTheToastAgain`
  - `Open_MarksRead_AndKeepsItWhereItIs`（Theory：收件夾、回收桶）
  - `Open_UnsafeAddress_MarksRead_AndRequestsTheList`
  - `CatchUp_ReadOrTrashedMeanwhile_IsNotCounted`
  - `MergedToast_StaysUntilEveryItemInItIsReadOrGone`：一次跳 4 則變成合併通知，讀掉 3 則合併通知還在，第 4 則讀掉才收回。
  - `EveryHour_OldItemsMoveToTrash`：沒有新通知，前進 30 天又 1 小時，`Inbox` 空的，`Trash` 一則，`Changed` 至少一次。
  - `UnreadCount_LeavesOutHeldReadAndTrash`
  - `MarkAllRead_OnlyTheGivenItems`：拿 `Inbox` 當下的一份之後才到的通知，還是未讀。
  - `Start_SavesWhatTheStoreTidied`：通知檔裡有一則 31 天前的，建 center 後重開 store，那一則在回收桶。
- [ ] **Step 3: 跑 `dotnet test --project tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj --filter-class "*NotificationCenterTests"`，確認失敗**
- [ ] **Step 4: 實作 `NotificationCenter`，App 換名稱**
  - 拿掉 Task 4 加的「濾掉已讀和回收桶」，改成上面的收回規則。
  - `NotificationStore.Remove(IReadOnlyCollection<StoredItem>)` 沒人用了就拿掉。
  - XML 說明裡「還沒看」「看過」的字眼照新的意思改。
- [ ] **Step 5: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**
- [ ] **Step 6: Commit**

```bash
git add src/DeskNotifier.Core/Notifications/NotificationCenter.cs src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs src/DeskNotifier.App/ViewModels/NotificationItemViewModel.cs src/DeskNotifier.App/App.axaml.cs tests/DeskNotifier.Core.Tests/NotificationCenterTests.cs
git commit -m "feat: 通知看過後標成已讀留著，刪除的先進回收桶"
```

---

### Task 6: 插件介面加「來源刪掉了」，主程式升到 0.2.0

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.PluginSdk/IPluginContext.cs:48-54`（`MarkRead` 的說明，新增 `MarkDeleted`）
- Modify: `desk-notifier/src/DeskNotifier.PluginSdk/PollingNotifierPlugin.cs:19-25,161-177`（`PollResult.DeletedElsewhere`、`Send`、`ThrowIfIncomplete`）
- Modify: `desk-notifier/src/DeskNotifier.PluginSdk/NotificationItem.cs:39-43`（`HoldFor` 的說明）
- Modify: `desk-notifier/src/DeskNotifier.PluginSdk.Testing/RecordingContext.cs:53-58,151`（記錄 `MarkDeleted`）
- Modify: `desk-notifier/src/DeskNotifier.Core/Plugins/PluginContext.cs:180`（新增 `MarkDeleted`）
- Modify: `desk-notifier/Directory.Build.props:13`（`0.1.0` → `0.2.0`）
- Modify: `desk-notifier/docs/writing-plugins.md:25,380-388,476-488`
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/PollingNotifierPluginTests.cs`、`PluginContractChecksTests.cs:593`、`PluginRunnerTests.cs`，以及 `RecordingContext` 的測試（在哪個檔就加在哪個檔）

**Interfaces:**
- Consumes: Task 5 的 `NotificationCenter.Delete`。
- Produces：
  ```csharp
  // IPluginContext
  void MarkDeleted(string itemId) => MarkRead(itemId);
  // PollResult
  public IReadOnlyList<string> DeletedElsewhere { get; init; } = [];
  // RecordingContext.Calls 多一種："MarkDeleted <id>"
  ```

規則：

- `MarkRead` 的說明改成：在別的地方讀過了。還沒跳的就不跳，也不放進清單。已經在清單的標成已讀，跳過的收回。
- `MarkDeleted` 的說明：在來源刪掉了，例如傳的人刪掉訊息、信被刪掉或搬走。還沒跳的就不跳。已經在清單的，收件夾和回收桶都拿掉，跳過的收回。主程式 0.2.0 才有，用到的插件 `MinimumHostVersion` 要 0.2.0 以上。預設實作呼叫 `MarkRead`，給自己實作 `IPluginContext` 的測試替身用。
- `HoldFor` 的說明：這段時間內呼叫 `MarkRead` 或 `MarkDeleted`，就不會跳，也不會放進清單。
- `Send` 的順序：`Items` 的 `Publish`，`ReadElsewhere` 的 `MarkRead`，`DeletedElsewhere` 的 `MarkDeleted`。
- `ThrowIfIncomplete` 加兩條：「DeletedElsewhere 不能是 null」、「DeletedElsewhere 裡不能有 null」。
- `PluginContext.MarkDeleted` 照 `MarkRead` 的寫法：null 寫 log「略過 MarkDeleted：插件送了 null」；例外寫 log「MarkDeleted 沒有處理完。」加 `ErrorText.WithoutMessages(ex)`。呼叫 `_center.Delete`。

`writing-plugins.md`：

- 第 25 行的問題表多一列：`| 服務會不會告訴你，哪些在來源被刪掉了？ | 看[在來源刪掉的](#在來源刪掉的) |`。
- 「在別的地方讀過的」：通知不再「消失」，改成「在 Desk Notifier 裡標成已讀」。第 386 行「使用者可以在主程式按『看過了』」改成「使用者可以在主程式標成已讀」。
- 新增「### 在來源刪掉的」，接在「在別的地方讀過的」後面：
  - 什麼時候用 `MarkDeleted`、`DeletedElsewhere`。
  - 分不出是讀過還是刪掉的時候用 `MarkRead`，因為刪掉的找不回來。
  - 要把 `MinimumHostVersion` 設成 0.2.0。
- 「約定以後怎麼變」加一句：主程式 0.2.0 加了 `MarkDeleted` 和 `DeletedElsewhere`。
- 不改任何 ```` ```csharp ```` 區塊。`WritingPluginsTests` 要求它們和 `tests/DeskNotifier.Core.Tests/WritingPlugins/*.cs` 一字不差。

- [ ] **Step 1: 寫失敗的測試**：
  - `PollingNotifierPluginTests.Polling_PassesOnWhatWasDeletedElsewhere`：呼叫順序是 `"Publish 11"`、`"MarkRead 7"`、`"MarkDeleted 8"`、`"SaveCheckpoint 12"`。
  - `PollingNotifierPluginTests.DeletedElsewhereWithNull_IsRejected`（Theory：清單是 null、清單裡有 null），訊息照上面兩條。
  - `PluginContractChecksTests`：第 593 行那組加 `["刪掉的 Id 有密碼"] = (Leak(c => c.MarkDeleted(Secret)), "MarkDeleted")`。
  - `RecordingContext`：`MarkDeleted_IsRecorded`、`MarkDeleted_Null_Throws`。
  - `OldContext_MarkDeleted_FallsBackToMarkRead`：一個沒有實作 `MarkDeleted` 的 `IPluginContext`，呼叫 `MarkDeleted("1")` 等於呼叫 `MarkRead("1")`。
  - `PluginRunnerTests.MarkDeleted_RemovesItFromInboxAndTrash`、`MarkDeleted_Null_IsLoggedAndSkipped`。
- [ ] **Step 2: 跑 `dotnet test --solution DeskNotifier.slnx`，確認新測試失敗**
- [ ] **Step 3: 實作，升版本，改文件和說明註解**
- [ ] **Step 4: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過。再到 `desk-notifier-plugins` 跑 `dotnet test --solution DeskNotifier.Plugins.slnx`，也全部通過**（插件還沒改，確認新版 SDK 沒有弄壞它們）
- [ ] **Step 5: Commit**

```bash
git add src/DeskNotifier.PluginSdk/IPluginContext.cs src/DeskNotifier.PluginSdk/PollingNotifierPlugin.cs src/DeskNotifier.PluginSdk/NotificationItem.cs src/DeskNotifier.PluginSdk.Testing/RecordingContext.cs src/DeskNotifier.Core/Plugins/PluginContext.cs Directory.Build.props docs/writing-plugins.md tests/DeskNotifier.Core.Tests/PollingNotifierPluginTests.cs tests/DeskNotifier.Core.Tests/PluginContractChecksTests.cs tests/DeskNotifier.Core.Tests/PluginRunnerTests.cs
git commit -m "feat: 插件可以說某一則在來源刪掉了，主程式升到 0.2.0"
```

（`RecordingContext` 的測試檔一起 add。）

---

### Task 7: 「通知」畫面：已讀、刪除、復原、篩選

**Files:**
- Create: `desk-notifier/src/DeskNotifier.App/ViewModels/ListPlace.cs`（目前看的是哪裡）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`（「通知」畫面的資料）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/NotificationItemViewModel.cs`（清單裡的一則）
- Modify: `desk-notifier/src/DeskNotifier.App/Views/NotificationsView.axaml`、`NotificationsView.axaml.cs`（「通知」畫面）
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`

**Interfaces:**
- Consumes: Task 3 的 `MessageBar`；Task 5 的 `NotificationCenter`；Task 2 的 `ToggleButton.chip` 樣式。
- Produces：
  ```csharp
  public enum ListKind { All, Plugin, Trash }
  public sealed record ListPlace(ListKind Kind, string? ConnectionId, string Title)
  {
      public static ListPlace All { get; }    // (All, null, "所有通知")
      public static ListPlace Trash { get; }  // (Trash, null, "回收桶")
      public static ListPlace Plugin(string? connectionId, string name);
  }

  // NotificationsViewModel 新增或改掉的
  public ListPlace Place { get; }
  public void Show(ListPlace place);       // Kind 或 ConnectionId 不同才算換地方
  public string Heading { get; }            // Place.Title
  public string? Summary { get; }           // "{n} 則未讀"／"都看完了"；回收桶是 null。n 是這個地方的未讀，不受篩選影響
  public bool OnlyUnread { get; set; }
  public string SearchText { get; set; }
  public void ClearSearch();
  public bool HasItems { get; }
  public string? EmptyText { get; }         // 清單是空的才有值
  public bool CanMarkAllRead { get; }
  public IRelayCommand MarkAllReadCommand { get; }
  public event Action<NotificationItemViewModel>? MovedToTrash;
  public void Undo(NotificationItemViewModel item);

  // NotificationItemViewModel 新增或改掉的（建構參數改成 StoredItem）
  public bool IsRead { get; }               // 會變，Refresh 時更新
  public bool IsInTrash { get; }
  public string ReadToggleText { get; }     // "標成已讀"／"標成未讀"
  public IRelayCommand OpenCommand { get; }
  public IRelayCommand ToggleReadCommand { get; }
  public IRelayCommand DeleteCommand { get; }   // 收件夾：移到回收桶
  ```
- 拿掉 `MarkSeenCommand`、`MarkAllSeenCommand`。`NotificationItemViewModel` 的指令都轉給 `NotificationsViewModel` 處理，「只看未讀」先留著的那幾則和「復原」才集中在一個地方。

規則（設計 §7）：

- 清單內容：
  - `All` 是 `center.Inbox`。
  - `Plugin` 是 `center.Inbox` 裡 `ConnectionId` 相同的。`ConnectionId` 是 null 的話是空的。
  - `Trash` 是 `center.Trash`（Task 8 補完回收桶的按鈕）。
- 篩選依序套用：
  1. 「只看未讀」：沒讀的，加上這次打開「只看未讀」後使用者自己標成已讀的那幾則（`_kept`）。使用者自己標的包含點開、按「標成已讀」、按「全部標成已讀」。插件說讀過的不算。換地方或關掉「只看未讀」時清掉 `_kept`。
  2. 搜尋：`SearchText` 去掉前後空白後不是空的，標題或內文含有那段文字，用 `StringComparison.OrdinalIgnoreCase`。
- 搜尋延遲：`SearchText` 改了之後 0.2 秒才重新篩選，用建構時傳進來的 `TimeProvider`。`ClearSearch` 立刻篩選。換地方時清掉搜尋。
- 「只看未讀」換地方時保留。不存檔，重開程式是關的。
- 排列：
  - `All` 和 `Trash` 照設定的 `GroupBySource`，跟現在一樣。
  - `Plugin` 一律照時間分段。
- `EmptyText`：
  - 這個地方本來就沒有通知：`All`、`Plugin` 是「還沒有通知」，`Trash` 是「回收桶是空的」。
  - 有通知但被篩選掉：「找不到符合的通知」。
- 「全部標成已讀」：呼叫 `center.MarkAllRead`，傳清單上看得到的那幾則裡沒讀的。`Trash` 不顯示這個按鈕。
- 刪除：`center.MoveToTrash`，然後觸發 `MovedToTrash`。畫面用 `MessageBar.Show("已移到回收桶", "復原", () => vm.Undo(item))`。
- `Undo`：那一則還在回收桶才 `center.Restore`，不在就什麼都不做。
- 換地方或重新整理時，沿用現在 `Sync` 重複使用 `NotificationItemViewModel` 的做法。已讀狀態改了也用同一個物件，只更新 `IsRead`。

畫面：

- 上方左邊：`TextBlock.heading` 放 `Heading`，旁邊 `TextBlock.caption` 放 `Summary`。
- 上方右邊依序是：
  - `ToggleButton.chip`「只看未讀」。
  - 搜尋框：`TextBox`，浮水印「搜尋」，寬 180，用 Avalonia 內建的清除鈕【未驗證：Avalonia 12 的 `TextBox` 有沒有 `clearButton` class；沒有的話放一個 `Button.flat` 的 ✕，螢幕報讀名稱「清除搜尋」】。按 Esc 呼叫 `ClearSearch`。
  - `Button.flat`「全部標成已讀」，`CanMarkAllRead` 是 false 時隱藏。
- 每一則（收件夾）：
  - 左邊一個 8x8 的圓點，用 `DeskKitAccentBrush`。已讀時 `Opacity` 0，位置保留。
  - 標題：未讀是粗體（`FontWeight.Bold`）。已讀是一般字重，用 `DeskKitSubtleBrush`。
  - 右邊兩個圖示按鈕（`Button.flat`），照現在「看過了」的做法疊在整則上面，不放在整則按鈕裡面，螢幕報讀才念得到。
    - 第一個是「標成已讀／標成未讀」，`ToolTip.Tip` 和 `AutomationProperties.Name` 綁 `ReadToggleText`。
    - 第二個是「刪除」。
    - 圖示是 24x24 的線條，線寬 1.7，形狀由實作的人畫。
- 下方：`MessageBar`。
- 焦點：
  - 刪除後，焦點移到下一則，沒有就上一則，都沒有就標題。沿用現在 `OnSeenClick` 的做法，改名成 `OnDeleteClick`。
  - 「復原」後，焦點移到移回來的那一則。

- [ ] **Step 1: 改既有的測試**：「看過了」「全部看過了」「則還沒看」的斷言照新的畫面改。
- [ ] **Step 2: 寫失敗的新測試**（`NotificationsViewTests`，用現有的 `Open()`、`Publish` 輔助方法）：
  - `Heading_ShowsThePlaceAndUnreadCount`：「所有通知」「2 則未讀」。全部讀完是「都看完了」。
  - `ReadItem_StaysInTheList_WithNormalWeight`：未讀標題 `FontWeight.Bold`。已讀是 `Normal`，`Foreground` 是 `DeskKitSubtleBrush`。
  - `ToggleRead_ButtonNameFollowsTheState`
  - `ClickItem_OpensAndMarksRead_AndStays`
  - `Delete_MovesToTrash_AndUndoRestoresTheReadState`（Theory：已讀、未讀）
  - `Undo_AfterTheItemIsGone_DoesNothing`：刪除後 `center.Delete` 那一則，再按「復原」，不丟例外，訊息列關掉。
  - `MarkAllRead_OnlyTheShownItems`：在某個插件裡、有搜尋時按。別的插件和不符合搜尋的還是未讀。按下之後才到的也是未讀。
  - `OnlyUnread_HidesRead_ButKeepsWhatYouJustRead`：打開後標成已讀的那一則還在。換到別的地方再回來就不見。關掉再打開也不見。
  - `OnlyUnread_StaysOnWhenChangingPlace`
  - `Search_MatchesTitleOrBody_IgnoringCase_AfterAPause`：打字後前進 0.1 秒還沒篩，前進到 0.2 秒篩好。
  - `Search_EscClearsIt`、`Search_IsClearedWhenChangingPlace`
  - `Search_NothingMatches_SaysSo`：「找不到符合的通知」。
  - `Plugin_ShowsOnlyItsItems_ByTime_EvenWhenGroupedBySource`
  - `Empty_SaysNoNotificationsYet`：「還沒有通知」。
  - `NewItemsWhileFiltering_FollowTheFilter`：搜尋和「只看未讀」開著時收到新通知，符合的才出現。
  - `UnknownConnection_StillShownInAll`：連線 Id 沒有對應的插件，通知出現在「所有通知」，用預設圖示。
  - `ReadChange_ReusesTheSameItem`：標成已讀前後，清單裡是同一個 `NotificationItemViewModel` 物件。
  - `MarkRead_With4000LongItems_UpdatesWithin100ms`（`[Fact(Explicit = true)]`）：收件夾和回收桶各 2000 則、內文 1000 字。從執行 `ToggleReadCommand` 到那一則的 `IsRead` 變 true，平均時間小於 100 ms，印出平均值（設計 §16 第 22 項）。
- [ ] **Step 3: 跑 `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj --filter-class "*NotificationsViewTests"`，確認失敗**
- [ ] **Step 4: 實作**
- [ ] **Step 5: 跑 Explicit 的量測，把平均值寫進回報。超過 100 ms 停下來回報，不要自己改成背景存檔**
- [ ] **Step 6: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**
- [ ] **Step 7: Commit**

```bash
git add src/DeskNotifier.App/ViewModels/ListPlace.cs src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs src/DeskNotifier.App/ViewModels/NotificationItemViewModel.cs src/DeskNotifier.App/Views/NotificationsView.axaml src/DeskNotifier.App/Views/NotificationsView.axaml.cs tests/DeskNotifier.App.Tests/NotificationsViewTests.cs
git commit -m "feat: 通知看過後留在畫面上，可以刪除、復原、只看未讀、搜尋"
```

---

### Task 8: 回收桶畫面和確認視窗

**Files:**
- Rename: `desk-notifier/src/DeskNotifier.App/ViewModels/RemoveViewModel.cs` → `ConfirmViewModel.cs`
- Rename: `desk-notifier/src/DeskNotifier.App/Views/RemoveDialog.axaml`、`.axaml.cs` → `ConfirmDialog.axaml`、`.axaml.cs`
- Modify: 用到 `RemoveViewModel`、`RemoveDialog` 的地方（`PluginsViewModel.RemoveAsync`、`PluginsView.axaml.cs`、`MainWindow.axaml.cs` 和測試）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs`、`NotificationItemViewModel.cs`、`Views/NotificationsView.axaml`、`.axaml.cs`
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`、`PluginsViewTests.cs`（移除插件的確認視窗改名）

**Interfaces:**
- Consumes: Task 7 的 `ListPlace.Trash`、`NotificationsViewModel`。
- Produces：
  ```csharp
  public sealed class ConfirmViewModel
  {
      public ConfirmViewModel(string title, string details, string confirmText);
      public string Title { get; }
      public string Details { get; }
      public string ConfirmText { get; }
      // 原本 RemoveViewModel 的兩段文字一字不改，ConfirmText 是 "移除"
      public static ConfirmViewModel ForRemovingPlugin(string name, bool isPendingInstall);
  }
  // NotificationItemViewModel
  public IRelayCommand RestoreCommand { get; }   // 回收桶：移回收件夾
  // NotificationsViewModel
  public bool ShowsTrashNotice { get; }          // 在回收桶，而且回收桶不是空的
  public Task DeleteForeverAsync(NotificationItemViewModel item, Func<ConfirmViewModel, Task<bool>> confirm);
  public Task EmptyTrashAsync(Func<ConfirmViewModel, Task<bool>> confirm);
  ```
- `ConfirmDialog` 的主按鈕文字綁 `ConfirmText`。主按鈕沒有 `IsDefault`。「取消」是 `Classes="flat" IsCancel="True"`。其他和現在的 `RemoveDialog` 一樣。

規則（設計 §7「回收桶」）：

- 回收桶有搜尋，沒有「只看未讀」和「全部標成已讀」，標題旁沒有 `Summary`。
- `ShowsTrashNotice` 是 true 時，清單上方顯示 `Border.notice`：文字「超過 30 天的通知會自動刪除」，右邊 `Button.flat`「清空回收桶」。
- 每一則：圓點和粗體的規則和收件夾一樣。右邊兩個文字按鈕（`Button.flat`）「移回收件夾」「永久刪除」，疊在整則上面。
- 點整則：`center.Open`，留在回收桶。
- 「永久刪除」：用 Global Constraints 的文字問。確定才 `center.Delete`。焦點移法和刪除一樣。
- 「清空回收桶」：用 `center.Trash.Count` 組標題，有搜尋時也算全部。確定才 `center.EmptyTrash()`。

- [ ] **Step 1: 寫失敗的測試**（`NotificationsViewTests`）：
  - `Trash_ShowsTrashedItemsFromEveryPlugin`
  - `Trash_NoticeOnlyWhenNotEmpty`
  - `Trash_HasNoUnreadFilterOrMarkAllRead`
  - `RestoreFromTrash_GoesBackToTheInbox`
  - `DeleteForever_AsksFirst`（Theory：取消 → 還在；確定 → 收件夾和回收桶都沒有）。斷言確認視窗的三段文字。
  - `EmptyTrash_AsksWithTheCount_EvenWhenSearching`：回收桶 3 則、搜尋只符合 1 則，標題是「要永久刪除回收桶裡的 3 則通知嗎？」，確定後全部清掉。
  - `ClickTrashItem_OpensAndStaysInTrash`
  - `ConfirmDialog_DeleteIsNotTheDefault`：主按鈕 `IsDefault` 是 false，「取消」`IsCancel` 是 true。
  - `PluginsViewTests` 裡移除插件確認視窗的測試，只把型別名稱換掉，文字斷言不動。
- [ ] **Step 2: 跑 `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj --filter-class "*NotificationsViewTests"`，確認失敗**
- [ ] **Step 3: 實作**（改名用 `git mv`）
- [ ] **Step 4: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**
- [ ] **Step 5: Commit**

```bash
git add src/DeskNotifier.App/ViewModels/ConfirmViewModel.cs src/DeskNotifier.App/ViewModels/RemoveViewModel.cs src/DeskNotifier.App/Views/ConfirmDialog.axaml src/DeskNotifier.App/Views/ConfirmDialog.axaml.cs src/DeskNotifier.App/Views/RemoveDialog.axaml src/DeskNotifier.App/Views/RemoveDialog.axaml.cs src/DeskNotifier.App/ViewModels/PluginsViewModel.cs src/DeskNotifier.App/Views/PluginsView.axaml.cs src/DeskNotifier.App/Views/MainWindow.axaml.cs src/DeskNotifier.App/ViewModels/NotificationsViewModel.cs src/DeskNotifier.App/ViewModels/NotificationItemViewModel.cs src/DeskNotifier.App/Views/NotificationsView.axaml src/DeskNotifier.App/Views/NotificationsView.axaml.cs tests/DeskNotifier.App.Tests/NotificationsViewTests.cs tests/DeskNotifier.App.Tests/PluginsViewTests.cs
git commit -m "feat: 回收桶可以移回收件夾、永久刪除、清空"
```

---

### Task 9: 左側選單換成所有通知、各插件、回收桶

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.App/Views/MainWindow.axaml:18-30,49-72`（三個 `RadioButton.page` 換成 `SideNav`，加回收桶的圖示）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/MainViewModel.cs`（主視窗的資料：選單、數字、選到哪一列）
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`（`PluginItemViewModel` 加 `ConnectionId` 和 `IsLeftover`）
- Modify: `desk-notifier/src/DeskNotifier.Core/AppSettings.cs:40-47`（記住「所有通知」收合了沒）
- Modify: `desk-notifier/src/DeskNotifier.App/TrayPresenter.cs:33`（常駐圖示的提示文字）
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`（`Window_HasThreePages_AndNoStatusList`、`ListRequest_ShowsTheNotificationsPage`）、`PluginsViewTests.cs:251`、`TrayPresenter` 的測試

**Interfaces:**
- Consumes: Task 2 的 `SideNav`、`SideNavItem`；Task 5 的 `UnreadCount`、`Inbox`；Task 7 的 `ListPlace`、`NotificationsViewModel.Show`。
- Produces：
  ```csharp
  // AppSettings
  public bool IsAllNotificationsCollapsed { get; init; }   // 預設 false，展開
  // PluginItemViewModel
  internal string? ConnectionId { get; }   // Entry?.ConnectionId ?? Broken?.Id ?? Install?.Id
  internal bool IsLeftover { get; }        // Removal 不是 null
  // MainViewModel
  public IReadOnlyList<SideNavItem> Nav { get; }
  public SideNavItem? SelectedNav { get; set; }
  ```
- `ConnectionId` 用 `Broken.Id` 和 `Install.Id` 的原因：連線 Id 現在和插件 Id 一樣（`AppSettings.cs:11`）。在 `ConnectionId` 上面寫一行註解說明。

規則（設計 §7「左側選單」）：

- 選單由上到下：
  1. 「所有通知」，用現在的 `BellIcon`。
  2. 「所有通知」的子項目：每個插件一列。
  3. 「回收桶」，新的垃圾桶圖示。
  4. 「插件」，`StartsGroup`，用 `PlugIcon`。
  5. 「設定」，用 `GearIcon`。
- 插件那幾列：
  - 來自 `PluginsViewModel.Items`，拿掉 `IsLeftover` 的，順序不變。
  - `Text` 是 `Name`，`Icon` 是 `Icon`。`Name` 改了跟著改，`Items` 換了整批重建。
  - `Key` 是 `plugin:{ConnectionId}`。`ConnectionId` 是 null 的用 `plugin#{在清單的位置}`，點進去是「還沒有通知」。
- 數字：
  - 「所有通知」是 `center.UnreadCount`。
  - 插件那一列是 `center.Inbox` 裡同一個 `ConnectionId` 沒讀的數量。
  - 「回收桶」和「設定」沒有數字。「插件」顯示可以更新的插件數量，看插件更新的設計第 8.1 節。
  - `center.Changed` 時用 `Dispatcher.UIThread.Post` 重算。
- 選到哪一列就顯示哪一頁：
  - 「所有通知」、插件、「回收桶」是「通知」頁，呼叫 `Notifications.Show(...)`。
  - 選到的插件改了顯示名稱，用新的名稱再呼叫一次 `Show`。
  - `ShowsNotifications` 在這三種都是 true。`ShowsPlugins`、`ShowsSettings` 照舊。
- 選到的插件那一列被拿掉：`SideNav` 會改選「所有通知」（Task 2），清單跟著顯示全部。
- 選單寬度維持 176，不放插件狀態燈。
- 「所有通知」的 `IsExpanded` 存在 `AppSettings.IsAllNotificationsCollapsed`（相反的意思），改了就 `Settings.Update`。不加進設定的匯出匯入（`SettingsTransfer`）。
- `ShowList()`（點合併通知、網址不能開時）選「所有通知」。
- 常駐圖示的提示：`TrayPresenter.Describe` 第一個參數改名 `unreadCount`，文字改成 `{n} 則未讀`。

- [ ] **Step 1: 改既有的測試**：
  - `Window_HasThreePages_AndNoStatusList` 改名成 `Window_Nav_HasAllNotificationsPluginsTrashPluginsAndSettings`。選單文字依序是「所有通知」、每個插件、「回收桶」、「插件」、「設定」。還是找不到 `StatusList`。
  - `ListRequest_ShowsTheNotificationsPage` 改成選到「所有通知」。
  - `PluginsViewTests:251` 切到「插件」頁的方式換成選 `Nav` 裡的「插件」。
  - `TrayPresenter` 的測試文字改成「則未讀」。
- [ ] **Step 2: 寫失敗的新測試**（`NotificationsViewTests` 或新的 `NavTests.cs`）：
  - `Nav_ListsDisabledBrokenAndPendingPlugins_ButNotLeftovers`
  - `Nav_FollowsDisplayNameChanges`
  - `Nav_CountsFollowUnread`：收到 2 則，「所有通知」和那個插件都是 2。標成已讀一則變 1。移到回收桶的不算，回收桶那一列沒有數字。
  - `Nav_SelectPlugin_ShowsOnlyItsNotifications`
  - `Nav_CollapseIsRemembered`：收合後 `Settings.Current.IsAllNotificationsCollapsed` 是 true。重開視窗還是收合的。
  - `RemovedPluginWhileSelected_FallsBackToAll`
  - `Nav_KeyboardMovesBetweenPlaces`：焦點在「所有通知」，按下鍵選到第一個插件，清單標題變成那個插件的名稱。
- [ ] **Step 3: 跑 `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`，確認失敗**
- [ ] **Step 4: 實作**。`MainWindow.axaml` 裡只給三個 `RadioButton.page` 用的 style 拿掉。`Border.notice` 留著。
- [ ] **Step 5: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**
- [ ] **Step 6: Commit**

```bash
git add src/DeskNotifier.App/Views/MainWindow.axaml src/DeskNotifier.App/ViewModels/MainViewModel.cs src/DeskNotifier.App/ViewModels/PluginsViewModel.cs src/DeskNotifier.Core/AppSettings.cs src/DeskNotifier.App/TrayPresenter.cs tests/DeskNotifier.App.Tests/NotificationsViewTests.cs tests/DeskNotifier.App.Tests/PluginsViewTests.cs
git commit -m "feat: 左側選單列出所有通知、每個插件和回收桶，顯示未讀數"
```

（新的測試檔、`TrayPresenter` 的測試檔一起列出來 add。）

---

### Task 10: 「插件」畫面的「儲存並啟用」

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/PluginDetailViewModel.cs:186,203-234,351-372`（「插件」畫面右欄的資料）
- Modify: `desk-notifier/src/DeskNotifier.App/Views/PluginsView.axaml:148-156`（按鈕列）
- Modify: `desk-notifier/src/DeskNotifier.App/Views/PluginsView.axaml.cs:16`（按鈕的處理）
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Produces（`PluginDetailViewModel`）：
  ```csharp
  public string PrimaryText { get; }       // 已啟用："儲存"；沒啟用且有修改："儲存並啟用"；沒啟用且沒修改："啟用"
  public bool ShowsPlainSave { get; }      // 沒啟用時是 true，顯示次要的「儲存」
  public bool CanPrimary { get; }
  public string? PrimaryTip { get; }       // 不能按的原因
  public Task SaveOrEnableAsync();
  ```
- 內部拆成 `private Task<bool> TrySaveAsync()`（現在 `SaveAsync` 的內容，不含顯示「已儲存」）和 `private Task<string?> TryEnableAsync()`（現在 `SetEnabledAsync(true)` 的內容，失敗時回傳原因）。`SaveAsync`、`ToggleEnabledAsync`、`RestartAsync` 改呼叫它們，行為不變。

規則（設計 §10）：

- 已啟用：`PrimaryText` 是「儲存」，`CanPrimary` 等於 `CanSave`，`PrimaryTip` 等於 `SaveTip`，`SaveOrEnableAsync` 等於 `SaveAsync`。
- 沒啟用、有修改：
  - `CanPrimary` 是 `CanSave && ToggleState.IsEnabled`。
  - 不能按時，`PrimaryTip` 先看 `SaveTip`，再看 `ToggleState` 的原因。
  - 按下去的過程：
    1. 顯示「儲存中…」，呼叫 `TrySaveAsync`。欄位有問題就照現在顯示在欄位下面，訊息清掉，不啟用。
    2. 顯示「啟用中…」，呼叫 `TryEnableAsync`。
    3. 成功顯示「已儲存並啟用」。
    4. 啟用失敗顯示 `已儲存，但沒有啟用：{原因}`，算問題（`MessageIsProblem`）。
- 沒啟用、沒修改：`PrimaryText` 是「啟用」，`CanPrimary` 等於 `ToggleState.IsEnabled`。按了等於「…」選單的「啟用」，不顯示訊息。
- 畫面：
  - 按鈕依序是：「測試連線」、主按鈕（`Button.primary`，文字綁 `PrimaryText`）、次要「儲存」（`Button.flat.accent`，只在 `ShowsPlainSave` 時出現，`IsEnabled` 綁 `CanSave`）、「放棄修改」。
  - 主按鈕 `ToolTip.ShowOnDisabled="True"`。
- 不先測連線才啟用。「…」選單的「啟用／停用」不變。

- [ ] **Step 1: 寫失敗的測試**（`PluginsViewTests`）：
  - `NotEnabled_WithChanges_PrimaryIsSaveAndEnable`：主按鈕「儲存並啟用」，旁邊有「儲存」。
  - `NotEnabled_NoChanges_PrimaryIsEnable`
  - `Enabled_OnlySave`：沒有次要的「儲存」。
  - `SaveAndEnable_SavesEnablesAndSaysSo`：設定檔裡 `IsEnabled` 是 true，訊息「已儲存並啟用」，「…」選單的項目變成「停用」。
  - `SaveAndEnable_ShowsProgress`：記下 `Message` 每次改變的值，依序有「儲存中…」「啟用中…」「已儲存並啟用」。
  - `SaveAndEnable_FieldProblems_NothingSavedOrEnabled`
  - `SaveAndEnable_EnableFails_SaysSavedButNotEnabled`：照現有測試讓 `SetEnabledAsync` 存不進設定檔的做法（找測試裡用 `SettingsMessages.NotSaved` 的地方）。訊息以「已儲存，但沒有啟用：」開頭，設定已經存好。
  - `PlainSave_DoesNotEnable`
- [ ] **Step 2: 跑 `dotnet test --project tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj --filter-class "*PluginsViewTests"`，確認失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**
- [ ] **Step 5: Commit**

```bash
git add src/DeskNotifier.App/ViewModels/PluginDetailViewModel.cs src/DeskNotifier.App/Views/PluginsView.axaml src/DeskNotifier.App/Views/PluginsView.axaml.cs tests/DeskNotifier.App.Tests/PluginsViewTests.cs
git commit -m "feat: 插件還沒啟用時，主按鈕是「儲存並啟用」"
```

---

### Task 11: Mattermost 插件：刪掉的訊息改呼叫 MarkDeleted

**Files:**
- Modify: `desk-notifier-plugins/src/Mattermost/MattermostRunner.cs:399-416`（`HandleDeleted`）
- Modify: `desk-notifier-plugins/src/Mattermost/MattermostPlugin.cs:35`（版本）
- Modify: `desk-notifier-plugins/src/Mattermost/Checkpoint.cs:16-17`（`MaxUnread` 的註解）
- Test: `desk-notifier-plugins/tests/Mattermost.Tests/MattermostRunnerTests.cs:640,657-667`、`MattermostPluginTests.cs`

**Interfaces:**
- Consumes: Task 6 的 `IPluginContext.MarkDeleted`、`RecordingContext` 的 `"MarkDeleted <id>"`。

規則（設計 §8「在來源被刪掉的訊息」）：

- `HandleDeleted` 裡兩個 `MarkRead` 改成 `MarkDeleted`：被刪的那一則，和刪討論串第一則時一起算的回覆。
- 網頁版看過（`MarkViewed`）、退出頻道後查不到，照舊 `MarkRead`。
- `Version` 和 `MinimumHostVersion` 都是 `new Version(0, 2, 0)`。
- `MaxUnread` 維持 1000，註解改成：`// 同時超過 1000 則未讀的情況很少；記太多的話，重新連線時要問主機的也跟著變多`。

- [ ] **Step 1: 改測試**：
  - `PostDeleted_MarksRead_TwiceIsFine` 改名成 `PostDeleted_MarksDeleted_TwiceIsFine`，斷言改成 `MarkDeleted`。
  - `PostDeleted_ThreadRoot_AlsoMarksItsReplies` 改名成 `PostDeleted_ThreadRoot_AlsoDeletesItsReplies`，期望值是 `["MarkDeleted r1", "MarkDeleted p1", "MarkDeleted p2"]`。
  - 新增 `MattermostPluginTests.Info_NeedsHost020`：`Version` 和 `MinimumHostVersion` 都是 0.2.0。
  - 網頁看過、退出頻道的測試不動，確認還是 `MarkRead`。
- [ ] **Step 2: 跑 `dotnet test --solution DeskNotifier.Plugins.slnx`，確認改過的測試失敗**
- [ ] **Step 3: 實作**
- [ ] **Step 4: 跑 `dotnet test --solution DeskNotifier.Plugins.slnx`，全部通過**
- [ ] **Step 5: 打包**：`dotnet run --project ../desk-notifier/src/DeskNotifier.PluginPack -- src/Mattermost/Mattermost.csproj --output artifacts`，`artifacts` 裡有 `Mattermost-0.2.0.dnplugin`
- [ ] **Step 6: Commit**

```bash
git add src/Mattermost/MattermostRunner.cs src/Mattermost/MattermostPlugin.cs src/Mattermost/Checkpoint.cs tests/Mattermost.Tests/MattermostRunnerTests.cs tests/Mattermost.Tests/MattermostPluginTests.cs
git commit -m "feat: Mattermost 訊息被刪掉時，Desk Notifier 也跟著刪掉"
```

---

### Task 12: Mail2000 插件：讀過和刪掉分開回報

**Files:**
- Modify: `desk-notifier-plugins/src/Mail2000/MailPoller.cs:123-132,155-187`（`CheckTrackedAsync` 和呼叫它的地方）
- Modify: `desk-notifier-plugins/src/Mail2000/Mail2000Plugin.cs:29`（版本）
- Test: `desk-notifier-plugins/tests/Mail2000.Tests/MailPollerTests.cs:169-189,207-235`、`Mail2000PluginTests.cs:57-58`

**Interfaces:**
- Consumes: Task 6 的 `PollResult.DeletedElsewhere`。
- Produces: `CheckTrackedAsync` 回傳 `(List<TrackedMail> Kept, List<string> ReadElsewhere, List<string> DeletedElsewhere)`。`PollResult` 加 `DeletedElsewhere = deletedElsewhere`。

每一封記著的信怎麼判斷（照順序，先符合的算）：

| 情況 | 結果 |
|---|---|
| 資料夾不在這次要查的清單（使用者取消勾選、資料夾被改名或刪掉） | `ReadElsewhere` |
| 資料夾在清單上，但這一輪打不開 | 留著 |
| `UIDVALIDITY` 和記著的不同 | `DeletedElsewhere` |
| 主機說這個 UID 不存在 | `DeletedElsewhere` |
| 標成刪除（不管有沒有讀過） | `DeletedElsewhere` |
| 讀過 | `ReadElsewhere` |
| 其他 | 留著 |

`Version` 和 `MinimumHostVersion` 都是 `new Version(0, 2, 0)`。

- [ ] **Step 1: 改測試**：
  - `MailMovedAfterBeingNotified_IsRetractedAndNotNotifiedAgain` 改名成 `MailMovedAfterBeingNotified_IsDeletedAndNotNotifiedAgain`：`DeletedElsewhere` 是 `[$"1:{uid}:INBOX"]`，`ReadElsewhere` 是空的。其他斷言不動。
  - `ReadDeletedOrGone_AreReadElsewhere` 改名成 `ReadOnesAreRead_DeletedOrGoneOnesAreDeleted`：
    - `ReadElsewhere` 和 `[$"1:{seen}:INBOX", "1:1:改名前"]` 等價。
    - `DeletedElsewhere` 和 `[$"1:{deleted}:INBOX", $"1:{gone}:INBOX", "1:1:重建"]` 等價。
    - `Unread` 和 `Items` 的斷言不動。
  - 新增 `SeenAndDeleted_IsDeleted`。
  - `TrackedMailInANowSkippedFolder_IsReadElsewhere`、`TrackedMailInABrokenFolder_IsKept_UntilTheFolderOpensAgain`：各加一行 `Assert.Empty(...DeletedElsewhere)`。
  - `Mail2000PluginTests:57-58`：版本改成 0.2.0。
- [ ] **Step 2: 跑 `dotnet test --solution DeskNotifier.Plugins.slnx`，確認改過的測試失敗**
- [ ] **Step 3: 實作**。`CheckTrackedAsync` 裡「不在清單上就直接收掉」的註解改成「當成讀過」。
- [ ] **Step 4: 跑 `dotnet test --solution DeskNotifier.Plugins.slnx`，全部通過**
- [ ] **Step 5: 打包**：`dotnet run --project ../desk-notifier/src/DeskNotifier.PluginPack -- src/Mail2000/Mail2000.csproj --output artifacts`，`artifacts` 裡有 `Mail2000-0.2.0.dnplugin`
- [ ] **Step 6: Commit**

```bash
git add src/Mail2000/MailPoller.cs src/Mail2000/Mail2000Plugin.cs tests/Mail2000.Tests/MailPollerTests.cs tests/Mail2000.Tests/Mail2000PluginTests.cs
git commit -m "feat: Mail2000 刪掉或搬走的信，Desk Notifier 也跟著刪掉"
```

---

### Task 13: 文件跟著改、驗收文件

**Files:**
- Modify: `desk-notifier/docs/superpowers/specs/2026-12-03-desk-notifier-design.md`
- Modify: `desk-notifier/docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md`
- Modify: `desk-notifier/docs/superpowers/specs/2026-12-07-mail2000-plugin-design.md`
- Modify: `desk-notifier/docs/stage3-mattermost-acceptance.md`（第 8 項）
- Modify: `desk-notifier/docs/stage3-mail2000-acceptance.md`（第 10 項）
- Create: `desk-notifier/docs/inbox-and-trash-acceptance.md`
- Add: `desk-notifier/docs/superpowers/specs/2026-12-07-inbox-and-trash-design.md`、`desk-notifier/docs/superpowers/plans/2026-12-07-inbox-and-trash.md`（還沒 commit 過）

**Interfaces:**
- Consumes: 前面每個 Task 定下來的名稱和文字。

- [ ] **Step 1: 改主設計文件**，照設計 §15 的清單。每一處寫成「改看 `2026-12-07-inbox-and-trash-design.md`」加一句新的規則：
  - 第 6 節的配置圖：左側換成設計 §7 的選單。
  - 第 6 節「通知」畫面（第 173 到 178 行）：改成收件夾、回收桶、已讀的規則。拿掉「看過的立刻刪除」「網頁版讀過的自動從清單移除」。
  - 第 6 節「插件」畫面：補「儲存並啟用」。
  - 第 192 行：「還沒看的數量」改成「未讀的數量」。
  - 第 342 行：補上已讀和回收桶也加密存放。
  - 第 10 節：「還沒看的通知清單」改成「通知清單（收件夾和回收桶）」。DeskKit 的表格補 `EncryptedJsonFile<T>`、`SideNav`、`MessageBar`。
  - 第 15 節第 19 條：「標成看過」改成「標成已讀」。
- [ ] **Step 2: 改兩份插件設計文件**，照設計 §15：
  - Mattermost：
    - 訊息被刪除時呼叫 `MarkDeleted`。
    - 1000 則的原因換成 Task 11 的註解。
    - 講 `MarkRead` 的「從清單拿掉」「收回」改成「標成已讀」。
  - Mail2000：「網頁看過、刪掉或搬走的信，從『通知』清單收掉」改成兩句：看過的標成已讀，刪掉或搬走的永久刪除。補 Task 12 的判斷表。
- [ ] **Step 3: 改兩份插件驗收文件**：
  - Mattermost 第 8 項的預期改成「在網頁看過就標成已讀」。
  - Mail2000 第 10 項的預期改成：看過的那封標成已讀；刪掉和搬走的兩封，在收件夾和回收桶都找不到。
  - 兩份的「打包和啟動」：主程式和插件都要用這一版重新打包，插件檔名是 `-0.2.0.dnplugin`。
- [ ] **Step 4: 寫 `docs/inbox-and-trash-acceptance.md`**，格式照 `docs/stage3-mail2000-acceptance.md`：
  - 開頭一段講這一版做了什麼。
  - 「打包和啟動」：三個 repo 都切到 `feature/inbox-and-trash`，主程式和兩個插件都重新打包，先關掉正在跑的 Desk Notifier。
  - 「事前準備」：
    - 先用舊版收幾則通知，不要看。這是第 11 項要用的。
    - 準備一個可以傳 Mattermost 私訊的同事帳號。
    - 準備一個可以寄信進 Mail2000 的信箱。
  - 「驗收項目」：設計 §16 的 23 項，每項寫步驟、預期、結果欄。
    - 第 9 項要改電腦時間，寫明做完要調回來。
    - 第 22、23 項給具體做法。第 22 項看 Task 7 的 Explicit 量測。第 23 項用記事本打開 `%LOCALAPPDATA%\DeskNotifier\notifications.dat`，搜尋一則通知的標題。
  - 「驗收完要清掉的東西」。
  - 網址一律寫 `https://chat.example.com`、`https://mail.example.com`，帳號一律寫 `me@example.com`。
- [ ] **Step 5: 跑 `dotnet test --solution DeskNotifier.slnx`，全部通過**（`Architecture.Tests` 有檢查文件的部分）
- [ ] **Step 6: Commit**

```bash
git add docs/superpowers/specs/2026-12-03-desk-notifier-design.md docs/superpowers/specs/2026-12-07-mattermost-plugin-design.md docs/superpowers/specs/2026-12-07-mail2000-plugin-design.md docs/stage3-mattermost-acceptance.md docs/stage3-mail2000-acceptance.md docs/inbox-and-trash-acceptance.md docs/superpowers/specs/2026-12-07-inbox-and-trash-design.md docs/superpowers/plans/2026-12-07-inbox-and-trash.md
git commit -m "docs: 收件夾和回收桶的設計、計畫、驗收，相關文件跟著改"
```
