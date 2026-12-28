# 程式整理 實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 `src/` 裡重複的程式各收成一份，拿掉過時和走不到的程式，修好四個小問題，使用者平常的操作看不出差別。

**Architecture:** 專案之間的依賴不變。共用的程式放在用得到的人都看得到的那一層：`Core` 的放 `Core`，只有畫面用的放 `App`，只有發布用的放 `Release`。

**Tech Stack:** .NET 10、C#、Avalonia 12.2、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-28-code-cleanup-design.md`

## Global Constraints

- 使用者看得到的文字、設定檔和通知檔的格式不變。
- 現有的測試不改內容。例外只有設計文件寫的兩個。
- 註解照現有的寫法：繁體中文，只寫「為什麼」。
- 每個任務一個或幾個 commit，訊息照現有的格式，例如 `refactor: …`。修行為的另外一個 `fix: …`。
- 不推、不合併、不改版本號。

## Review Focus

- 插件更新的 handler 一直丟例外時，下載照樣做完，而且每次的例外都進 log。
- 設定檔的連線清單只有 null，或 null 混在好的連線中間：好的照樣載入，順序不變。
- 匯出再匯入同一個檔案，內容一個字都不變（拆 `SettingsTransfer` 之後）。
- 收件夾和回收桶都滿的時候，一次改好幾則的規則和之前一樣。
- 發布指令少給參數、多給參數、參數後面沒有值，都印出用法、回傳 2。

---

### Task 1: 事件的 handler 只有一份寫法

**Files:**
- Create: `src/DeskNotifier.Core/EventHandlers.cs`，`tests/DeskNotifier.Core.Tests/EventHandlersTests.cs`
- Modify: `PluginManager.cs`、`PluginRunner.cs`、`Packages/PluginInstaller.cs`、`NotificationStore.Saving.cs`、`NotificationCenter.Toasts.cs`、`Updates/PluginUpdates.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginUpdatesJobTests.cs`

**Interfaces:**
- Produces: `internal static void EventHandlers.RaiseEach<T>(T? handlers, Action<T> call, Action<Exception> onFailure) where T : Delegate`

- [x] `EventHandlersTests`：沒有 handler 不做事。第一個丟例外，第二個照樣呼叫，例外交給 `onFailure`
- [x] 五個地方改用它，跑 `core`，Expected：全部通過
- [x] Commit `refactor: 呼叫事件的 handler 只留一份寫法`
- [x] `PluginUpdatesJobTests.BrokenHandler_DoesNotStopTheDownloads`：handler 一直丟例外，`Download` 兩個插件，兩個都 `IsStaged`，log 有 handler 的例外。Expected：FAIL
- [x] `PluginUpdates.RaiseChanged` 改用 `RaiseEach`，Expected：PASS
- [x] Commit `fix: 插件更新的狀態通知有一個處理失敗時，後面的下載照樣做`

### Task 2: 設定

**Files:**
- Modify: `AppSettings.cs`、`Notifications/ToastRules.cs`、`Notifications/SnoozeTimes.cs`、`AppServices.cs`、`NotificationsViewModel.Items.cs`、`SettingsViewModel.cs`、`CustomSnoozeViewModel.cs`、`Transfer/SettingsTransfer.cs`
- Test: `AppSettingsTests.cs`、`AppServicesTests.cs`

**Interfaces:**
- Produces: `public const int ToastRules.DefaultWorkStartHour = 9`、`DefaultWorkEndHour = 18`，`public static bool ToastRules.IsHour(int hour)`

- [x] `AppSettingsTests`：`"ToastRules": null` 讀出來 `WasBroken` 是 true、用預設值（保證拿掉防護是安全的）
- [x] `AppServicesTests.Start_WithANullConnection_SkipsIt`：連線清單是 `[null, 好的一筆, null]`，啟動成功，好的那一筆還在。Expected：FAIL
- [x] `AppSettings.Connections` 建立時拿掉 null，Expected：PASS，commit `fix: 設定檔的連線清單裡有壞掉的一筆時，程式照樣打得開`
- [x] 拿掉五個 `ToastRules` 的 null 防護，`AppServices` 三個設定合成一個 `ApplyNotificationSettings()`，小時的檢查用 `IsHour`
- [x] Commit `refactor: 拿掉走不到的設定檢查，上下班整點的規則放在一起`

### Task 3: 讀別人給的 JSON 檔

**Files:**
- Create: `src/DeskNotifier.Core/OutsideJson.cs`、`src/DeskNotifier.Core/Transfer/SettingsFile.cs`、`tests/DeskNotifier.Core.Tests/OutsideJsonTests.cs`
- Modify: `Packages/PluginManifest.cs`、`Transfer/SettingsTransfer.cs`

**Interfaces:**
- Produces: `internal static JsonSerializerOptions OutsideJson.Readable`、`JsonDocument Parse(string json, Func<Exception> broken)`、`void CheckFormat(JsonElement root, int current, Func<Exception> broken, Func<Exception> newer)`、`string Text(JsonElement value, Func<Exception> broken)`
- Produces: `internal sealed record SettingsFile(AppSettings Options, IReadOnlyList<SettingsFileConnection> Connections)`，`static SettingsFile Read(string json, AppSettings current)`，`static string Write(AppSettings settings, IReadOnlyList<PluginEntry> plugins, bool includeIdentity)`

- [x] `OutsideJsonTests`：重複的欄位、語法錯、欄位名稱和文字裡一半的 surrogate、`format` 不是數字／0／比較新
- [x] 兩邊改用 `OutsideJson`，匯出檔的讀寫搬到 `SettingsFile`，跑 `core`
- [x] Commit `refactor: 讀插件檔和匯入檔用同一份檢查，匯出檔的格式放在自己的檔`

### Task 4: 整理文字

**Files:**
- Create: `src/DeskNotifier.Core/CleanText.cs`、`Plugins/PluginReasons.cs`、`Notifications/HashedId.cs`，`tests/DeskNotifier.Core.Tests/CleanTextTests.cs`
- Modify: `NotificationCenter.Toasts.cs`、`NotificationStore.cs`、`ContentCleaner.cs`、`PluginCall.cs`、`PluginRunner.cs`、`PluginEntry.cs`、`PluginInspection.cs`、`StatusAlerts.cs`、`PluginInstaller.cs`、`PluginManifest.cs`、`PluginIndex.cs`

**Interfaces:**
- Produces: `internal static string CleanText.Or(string? text, int maxLength, string fallback)`，`string PluginReasons.Unreachable(Exception? error)`、`string PluginReasons.SignIn(Exception? error)`，`string HashedId.Of(string id)`、`bool HashedId.LooksHashed(string id)`

- [x] `CleanTextTests`：有字、null、只有控制字元、超過長度
- [x] 改用，跑 `core`，commit `refactor: 整理文字、插件的失敗原因、太長的 Id 各留一份`

### Task 5: 插件管理

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/Remote/RemotePlugin.Connection.cs`
- Modify: `PluginManager.cs`、`PluginManager.Connections.cs`、`PluginEntry.cs`、`ConnectionSecrets.cs`、`PluginContext.cs`、`PluginRunner.cs`、`PluginLoading.cs`、`Packages/PluginCandidate.cs`、`Packages/PluginInstaller.cs`、`Transfer/SettingsTransfer.cs`、`Transfer/ImportPreview.cs`、`Remote/RemotePlugin.cs`

**Interfaces:**
- Produces: `PluginFolder.Name`（資料夾名稱），`internal static string PluginEntry.LogSourceOf(string? connectionId)`，`internal Dictionary<string, string> PluginEntry.Complete(IReadOnlyDictionary<string, string>? values)`

- [x] `PluginFolder.Name` 取代 5 個地方的 `Path.GetFileName(Path.TrimEndingDirectorySeparator(…))`
- [x] `PluginManager` 加兩個私有方法：`Store(entry, change)` 存一組連線的設定，`TryForgetCheckpoint(connectionId)` 刪「上次看到哪裡」
- [x] 說明還寫著「一個插件只有一組連線」的改掉
- [x] 跑 `core`，commit `refactor: 插件管理的存檔、log 名稱和補預設值各留一份`
- [x] `RemotePlugin.Connection` 搬到自己的檔，比對搬家前後的行，commit `refactor: 和插件執行程式的連線搬到自己的檔`

### Task 6: 資料資料夾和插件資料夾

**Files:**
- Create: `src/DeskNotifier.Core/DataFiles.cs`、`src/DeskNotifier.Core/Plugins/Packages/PluginsDirectory.cs`
- Modify: `BackedUpData.cs`、`PluginContext.cs`、`PluginInstaller.cs`、`AppServices.cs`、`AppFolders.cs`、`App.axaml.cs`、`Program.cs`、`Updates/InstallPlace.cs`、`Updates/UninstallHook.cs`

**Interfaces:**
- Produces: `public static class DataFiles`：`Settings`、`Plugins`、`Notifications`、`Contents`、`Checkpoints`、`Logs`；`internal FileLog AppFolders.OpenLog(TimeProvider time)`；`internal static string AppFolders.Comparable(string folder)`
- Produces: `internal sealed class PluginsDirectory(string path, FileLog log, Action<string, string> move)`：`string Name`、`string PathOf(string folderName)`、`HashSet<string>? List(bool writeLog = true)`、`void Unpack(PluginPackage package, string folderName)`、`bool Remove(string folderName)`、`void TryDelete(string folderName)`、`static bool IsInstalled(string name)`、`static bool IsChildName(string name)`

- [x] 跑 `core` 和 `app`，commit `refactor: 資料檔的名稱只寫一次，備份的清單從那裡來`
- [x] commit `refactor: 解壓和刪插件資料夾的部分搬出 PluginInstaller`

### Task 7: 通知清單

**Files:**
- Modify: `NotificationStore.cs`、`StoredItem.cs`、`ContentStore.cs`、`NotificationCenter.List.cs`、`StatusAlerts.cs`、`NotificationsViewModel*.cs`、`ReadingViewModel.cs`、`SettingsViewModel.cs`、`CustomSnoozeViewModel.cs`、`NotificationsView.axaml`、`ReadingView.axaml`

**Interfaces:**
- Produces: `StoredItem.Key`（`(string ConnectionId, string ItemId)`），`NotificationStore.KeepFor`（public），`StatusAlerts.AlertAfter`（public）

- [x] `NotificationStoreTests`：兩個桶都滿時，一次標成未讀、加星號只動給的那幾則（釘住 Review Focus 第 4 條），改之前先跑一次要過
- [x] 四個迴圈改用 `ChangeEach`，文字裡的天數、分鐘、附件數從程式的數字組出來
- [x] 跑 `core`、`app`，commit `refactor: 一次改好幾則通知只留一份寫法，畫面上的天數從程式來`

### Task 8: 主程式的啟動

**Files:**
- Create: `src/DeskNotifier.App/PlatformServices.cs`、`src/DeskNotifier.App/QueuedUpdate.cs`、`tests/DeskNotifier.App.Tests/QueuedUpdateTests.cs`
- Modify: `AppServices.cs`、`App.axaml.cs`、`Program.cs`、`MainViewModel.cs`、`NotificationsViewModel.cs`、`HostUpdateViewModel.cs`、`Plugins/PluginHostConnection.cs`、`Plugins/SandboxedPluginLauncher.cs`、`Plugins/MacPluginLauncher.cs`

**Interfaces:**
- Produces: `internal sealed class QueuedUpdate(Action update)`：`void Request()`，任何執行緒都能呼叫

- [x] `QueuedUpdateTests`：連續要求三次只做一次。做到一半又要求，會再做一次。第一次丟例外，之後的要求照樣做
- [x] 跑 `app`，commit `refactor: 選作業系統功能的部分搬出 AppServices，啟動的重複收成一份`
- [x] commit `refactor: 排一次畫面更新的寫法只留一份，常駐圖示也用`

### Task 9: 畫面的 ViewModel

**Files:**
- Create: `ViewModels/PluginMenuViewModel.cs`、`ViewModels/NotificationStateViewModel.cs`
- Modify: `PluginActions.cs`、`PluginDetailViewModel.cs`、`PluginItemViewModel.cs`、`PluginsViewModel.Actions.cs`、`PluginsView.axaml`、`NotificationItemViewModel.cs`、`ReadingViewModel.cs`、`NotificationsViewModel.Items.cs`

**Interfaces:**
- Produces: `public abstract class PluginMenuViewModel : ObservableObject`（六個 `ActionState`、`EnableText`、`MuteText`、`ShowsMute`、`ShowsRemoveConnection`，`private protected void ShowActions(PluginActionContext context)`）
- Produces: `public abstract class NotificationStateViewModel : ObservableObject`（`IsRead`、`IsInTrash`、`IsSnoozed`、`IsStarred`、`ShowsReadToggle`、`ShowsStar`、`StarText`、`ReadToggleText`，`private protected void ShowState(StoredItem stored, bool isRead)`）

- [x] 跑 `app`，commit `refactor: 插件的「…」選單共用一份`
- [x] commit `refactor: 清單和閱讀畫面的已讀、星號共用一份`

### Task 10: 畫面

**Files:**
- Create: `Views/Focusing.cs`
- Modify: `App.axaml`、`PluginsView.axaml(.cs)`、`SettingsView.axaml`、`SnoozeDialog.axaml`、`ImportDialog.axaml`、`InstallDialog.axaml`、`NotificationsView.axaml(.cs)`、`ReadingView.axaml.cs`、`MainWindow.axaml(.cs)`

**Interfaces:**
- Produces: `internal static NavigationMethod Focusing.MethodOf(object? sender)`

- [x] 改之前和改之後各跑一次畫面測試，比對 `artifacts/looks` 的截圖，Expected：每一張都一樣
- [x] Commit `refactor: 錯誤文字的樣式和鈴鐺的圖案只寫一次`

### Task 11: 發布工具

**Files:**
- Create: `src/DeskNotifier.Release/IndexFile.cs`、`ReleaseFolder.cs`、`ReleaseShellExtensions.cs`、`GitHubReleases.cs`、`CommandOptions.cs`，`tests/DeskNotifier.Core.Tests/CommandOptionsTests.cs`
- Modify: `ReleaseCommands.cs`、`HostReleaseCommands.cs`、`GitHubPublisher.cs`、`ReleaseKey.cs`、`Program.cs`

**Interfaces:**
- Produces: `internal static class IndexFile`：`JsonObject Start(Uri source, long serial, string tag, DateTimeOffset published)`、`byte[] ToBytes(JsonObject index)`、`byte[] Sign(ECDsa key, byte[] index)`、`Task RefusePublishedAsync(Downloader downloader, Uri address, int maxBytes, string name)`
- Produces: `ECDsa ReleaseKey.LoadTrusted(string path, string password, IReadOnlyList<ReadOnlyMemory<byte>> trustedKeys)`
- Produces: `internal static class ReleaseFolder`：`const string NotesFileName`、`void RefuseExisting(string folder)`、`void Write(string folder, string notes, Action<string> fill)`
- Produces: `string Git(this IReleaseShell shell, string folder, params string[] arguments)`、`string PushedMain(this IReleaseShell shell, string folder, string name)`
- Produces: `internal static class GitHubReleases`：`string OwnerAndName(Uri source)`、`string UploadArguments(string folder, IEnumerable<string> files)`
- Produces: `internal sealed class CommandOptions`：`static CommandOptions? Parse(string[] args, string[] values, string[] flags)`（看不懂是 null）、`string? Value(string name)`、`IReadOnlyList<string> Values(string name)`、`bool Has(string name)`

- [x] `CommandOptionsTests`：少了值、不認得的參數、同一個參數給兩次、`--drop` 給兩次
- [x] 跑 `core`，commit `refactor: 發布插件和主程式共用的步驟各留一份`
- [x] 改之前先存下每一份輸出、錯誤訊息和 36 組指令列參數的結果，改完逐字比對，Expected：都一樣。再用臨時的金鑰實際跑 `keygen`、`check`、`release`（公鑰不在清單裡，要被拒絕）和 `host-release`（不在 main，要被擋）

### Task 12: 收尾

**Files:**
- Modify: 有沒用到的 `using` 的檔、`tests/Architecture.Tests/BuildSettingsTests.cs`、`README.md`、`PluginUpdates*.cs`（補 `ConfigureAwait`）

- [x] 清掉沒用到的 `using`，再掃一次是 0 個檔
- [x] `BuildSettingsTests` 改看主程式的 `project.assets.json`
- [x] README 的資料夾表格補 `PluginHost`、`PluginProtocol`
- [x] 跑 `dotnet test --solution DeskNotifier.slnx` 和三個效能測試，結果寫在這份最後
- [x] Commit `chore: 清掉沒用到的 using，編譯設定的測試改看主程式`

### Task 13: 星號、已讀和刪除的按鈕

**Files:**
- Create: `Views/StarButton.axaml(.cs)`、`Views/ReadToggleButton.axaml(.cs)`、`Views/DeleteButton.axaml(.cs)`
- Modify: `Views/NotificationsView.axaml`、`Views/ReadingView.axaml`、`ViewModels/NotificationStateViewModel.cs`、`NotificationItemViewModel.cs`、`ReadingViewModel.cs`、`tests/DeskNotifier.App.Tests/NotificationsViewTests.cs`

**Interfaces:**
- Produces: `internal sealed partial class StarButton : Button`、`ReadToggleButton`、`DeleteButton`，`DataContext` 是 `NotificationStateViewModel`，樣式照一般的 `Button`
- Produces: `NotificationStateViewModel` 加 `abstract IRelayCommand ToggleReadCommand`、`ToggleStarCommand`、`DeleteCommand`

- [x] `Row_Icons_FollowTheState`、`Reading_Icons_FollowTheState`、`Row_Delete_IsATrashCan`、`Reading_Delete_IsATrashCan`：看得到的是哪個圖示、星號有沒有塗滿，改之前先跑一次要過。改完故意換掉共用那份的圖示，兩個畫面的都要失敗
- [x] 按鈕要直接放在那一排裡面，不能多包一層：清單擋連點兩下的第二下，看的是按鈕的上一層是不是 `Actions`
- [x] 比對截圖。清單的按鈕滑鼠移過去才看得到，原本的 114 張拍不到，所以另外拍 462 張：六種外觀，收件夾、稍後提醒、回收桶，有沒有星號、已讀未讀，各拍平常、滑鼠移過去、按住、鍵盤的焦點，Expected：每一張都一樣
- [x] 跑全部測試，commit `refactor: 清單和閱讀畫面的星號、已讀、刪除按鈕共用一份`

---

## 結果

2026-12-28 做完，在分支 `feature/code-cleanup`。

| 量什麼 | 重構前（`main` 9921572） | 重構後 |
|---|---|---|
| `dotnet test --solution DeskNotifier.slnx` | 2145 個，0 失敗，9 個略過 | 2201 個，0 失敗，9 個略過 |
| 編譯警告 | 0 | 0 |
| 連續 5 行以上一樣的程式 | 35 組，最長 12 行 | 15 組，最長 9 行，都在畫面的 XAML |
| 有沒用到的 `using` 的檔 | 19 個 | 1 個，是 `docs/writing-plugins.md` 的範例，要和文件一樣 |
| `src/` 的行數 | 新增 2155 行，刪除 2432 行 | |
| 114 張畫面截圖 | | 內容都一樣。`settings-developer` 和 `settings-rules` 會拍到開關滑到一半，同一份程式每次拍也有一小塊不同 |

效能沒有變。重構前後的程式在同樣的條件下輪流量：

| 量什麼 | 重構前 | 重構後 |
|---|---|---|
| 清單 4000 則時標成已讀，到畫面變化 | 9～12 ms | 9～16 ms |
| 兩千則的清單從回收桶切回來 | 69～93 ms | 70～84 ms |
| 清單 200 則時收到一則，含寫檔 | 2.7～14 ms | 3.2～14 ms |
| 清單 4000 則、每則 1000 字時收到一則，含寫檔 | 31～42 ms | 32～43 ms |

有 5 個測試在 Git Bash 裡會自己略過，因為那裡的程式不受檔案權限限制。要在 PowerShell 跑才算數。
