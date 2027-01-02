# 匯入時安裝插件、移除視窗 實作計畫

> **給執行的 agent：** 用 superpowers:executing-plans 在主對話照順序做，不派子 agent。步驟用 checkbox 記進度。

**目標：** 匯入設定時自動裝好缺的官方插件，並提供可以選要不要留設定的移除視窗。

**做法：** 匯入沿用現有的插件下載（`PluginUpdates`）和重新啟動，重新啟動前把匯入檔存下來，載入插件後接著匯入。移除程式是主程式的啟動檔改名，先複製到暫存資料夾再執行，用假的位置測每一步。

**用到的：** .NET 10、Avalonia、Velopack 1.2.161、xUnit。DeskKit 維持 0.14.0，不用改。

**設計：** [匯入](../specs/2027-01-02-import-plugins-design.md)、[移除](../specs/2027-01-02-uninstall-design.md)。分支 `feature/transfer-and-uninstall`。

## 全部 Task 都要遵守

- 畫面文字照設計文件，不寫 Windows，不加多餘的說明。樣式用現有的 `Border.settings`、`Border.setting`、`dialogfooter`。
- **測試和試用一律帶 `--data-folder`，或用假的位置。** 開發的電腦平常也在用，不能動到平常那一份的資料夾、`%LOCALAPPDATA%\DeskNotifier`、`DeskNotifier/` 開頭的密碼和 `DeskNotifier` 的登錄檔。
- 新的秒數是具名常數，回報時列出來：等程式結束 30 秒（程式自己收尾最久 20 秒）、刪不掉時重試 5 秒。
- 每個 Task 先寫會失敗的測試，做完跑那個專案的測試，再 commit 那個 Task 的檔案。不推送。
- 跑測試：`dotnet test --project tests/<專案> -c Release`，預期全部通過。

## 容易漏掉的情況

- 按了「安裝並匯入」，還沒重新啟動程式就當掉或被關掉：下次打開要接著匯入，只做一次。（Task 3、6）
- 匯入檔同一個插件有兩組連線，其中一組這台電腦已經有了。（Task 2、5）
- 資料資料夾裡有 junction 連到別的地方：完整移除不能刪到連結外面。（Task 9）
- 免安裝版的資料夾裡有使用者自己的檔案。（Task 9）
- 移除視窗開著時，使用者又打開 Desk Notifier。（Task 9：第 1 步關程式時才找一次正在執行的，不用打開視窗時記下的）

## 第一部分：匯出匯入

### Task 1：每一種設定都匯得出去

**檔案：** 新增 `tests/DeskNotifier.Core.Tests/SettingsRoundTripTests.cs`、`tests/DeskNotifier.Core.Tests/Exports/{1.0.0,1.6.0,1.10.0}.json`。有漏掉的再改 `src/DeskNotifier.Core/Transfer/SettingsFile.cs`。

- [ ] 測試 `EverySetting_ComesBackOrIsListedAsLocal`：用 reflection 列出 `AppSettings`、`ConnectionSettings`、`ToastRules`、`Appearance` 的每個屬性。每個都要在「會匯出」或「只留在這台」其中一份清單裡。會匯出的全部改成不是預設值，匯出、匯入到空的資料夾，逐項 `Assert.Equal`。
- [ ] 「只留在這台」的清單：`AutoDownloadHostUpdates`、`AllowUnsignedPluginFiles`、`SideNavWidth`、`IsSideNavCollapsed`、`WindowWidth`、`WindowHeight`、`WindowX`、`WindowY`、`IsWindowMaximized`。
- [ ] 在暫存資料夾 checkout 標籤 v1.0.0、v1.6.0、v1.10.0 和各自的 DeskKit，用當時的程式匯出，資料都是假的。測試 `OldExport_StillImports` 逐項比對。
- [ ] 測試 `SaveFails_KeepsOldSettings`、`GroupWithMissingPlugin_KeepsGroupAndOrder`，已經有同樣的就不重寫。
- [ ] Commit：`test: 每一種設定都要匯得出去，舊版的匯出檔也讀得進來`

### Task 2：匯入前看得到缺的插件和網址

**檔案：** 改 `src/DeskNotifier.Core/Transfer/ImportPreview.cs`、`SettingsTransfer.cs`。測試 `SettingsTransferTests.cs`。

**產出：**

- `ImportedPlugin(string ConnectionId, string PluginId, string Name, bool IsInstalled, …)`，多了 `ConnectionId`。沒有安裝的插件，`Addresses` 是值裡每一個 http 或 https 的完整網址。
- `IReadOnlyList<string> ImportPreview.AddressesNotIn(IReadOnlyDictionary<string, IReadOnlyList<string>> seen)`，key 是連線識別碼。
- [ ] 測試 `MissingPlugin_ListsEveryAddressInValues`：`{"server":"https://a.example","name":"x","note":"http://b.example"}` 得到兩個網址。西里爾字母的主機要顯示成 `xn--` 開頭。
- [ ] 測試 `AddressesNotIn_FindsChangedAndNewConnections`。
- [ ] 測試 `TwoConnectionsOfOnePlugin_OneInstalledOneMissing`。
- [ ] Commit：`feat: 匯入前列出還沒安裝的插件會連到哪裡`

### Task 3：取消安裝、記住等重新啟動的匯入檔

**檔案：** 改 `src/DeskNotifier.Core/Plugins/Packages/PluginInstaller.cs`、`DataFiles.cs`。新增 `src/DeskNotifier.Core/Transfer/PendingImportFile.cs`。測試 `PluginInstallerTests.cs`、`PendingImportFileTests.cs`。

**產出：**

- `bool PluginInstaller.Unstage(string id)`：拿掉排好、還沒載入過的新插件，檔案排進 `Discard`。已經在用的插件排好的新版不動，回傳 false。
- `record PendingImport(string Json, IReadOnlyDictionary<string, IReadOnlyList<string>> SeenAddresses)`。
- `PendingImportFile(string dataFolder)`：`void Save(PendingImport pending)`、`PendingImport? Take()`。`DataFiles.PendingImport = "pending-import.json"`，不加進 `BackedUpData`。
- [ ] 測試 `Take_ReadsOnceThenGone`、`Take_BrokenFile_IsDeletedAndNull`、`Take_NoFile_IsNull`、`Unstage_NewPlugin_IsGoneAfterRestart`、`Unstage_UpdateOfInstalled_IsKept`。
- [ ] Commit：`feat: 可以取消排好的安裝，匯入檔可以留到重新啟動後`

### Task 4：一次裝好幾個缺的插件

**檔案：** 新增 `src/DeskNotifier.Core/Updates/MissingPlugins.cs`。測試 `MissingPluginsTests.cs`，用現有的假下載網站。

**產出：**

- `enum MissingState { Reading, Unreadable, NotOfficial, NeedsNewerHost, CanInstall, Waiting, Downloading, Installing, Ready, Failed }`
- `record MissingPlugin(string Id, MissingState State, int? Percent, string? Problem)`
- `MissingPlugins(PluginUpdates updates, PluginInstaller installer)`：`MissingPlugin Find(string id)`、`Task ReadAsync()`（沒有清單才讀）、`void Install(IReadOnlyCollection<string> ids)`、`void Cancel()`、`event Action? Changed`。
- `Cancel` 只拿掉這一次開始的：下載中的用 `PluginUpdates.Forget`，排好的用 `Unstage`。
- [ ] 測試每一種狀態各一個，加上 `Cancel_KeepsPluginsStagedBefore`、`OneFails_OthersStayReady`。
- [ ] Commit：`feat: 一次安裝好幾個還沒裝的插件`

### Task 5：匯入視窗

**檔案：** 改 `src/DeskNotifier.App/ViewModels/ImportViewModel.cs`、`Views/ImportDialog.axaml`、`ImportDialog.axaml.cs`。測試新增 `tests/DeskNotifier.App.Plugins.Tests/ImportDialogTests.cs`。

**產出：** `ImportViewModel(ImportPreview preview, MissingPlugins missing)`，視窗回傳 `enum ImportAnswer { Cancel, Import, RestartThenImport }`。

- [ ] 測試設計文件「每一列的說明」那張表，一列一個，文字逐字比對。
- [ ] 測試 `AllOff_ButtonSaysImport`、`AnyOn_ButtonSaysInstallAndImport`、`Reading_ImportIsDisabled`、`Failed_ButtonSaysRetry`、`FailedTurnedOff_CanGoOn`、`TwoConnectionsSamePlugin_OneSwitch`、`CloseWhileDownloading_Cancels`。
- [ ] Commit：`feat: 匯入的視窗可以挑要安裝的插件`

### Task 6：重新啟動後接著匯入

**檔案：** 改 `src/DeskNotifier.App/ViewModels/SettingsViewModel.cs`、`MainViewModel.cs`、`AppServices.cs`、`App.axaml.cs`、`Views/SettingsView.axaml`、`SettingsView.axaml.cs`、`MainWindow.axaml.cs`。測試 `SettingsViewTests.cs`、`AppServicesTests.cs`。

**產出：** `AppServices.PendingImport`（啟動時讀到的，沒有是 null）、`Task SettingsViewModel.ContinueImportAsync(PendingImport pending, Func<ImportViewModel, Task<ImportAnswer>> confirm)`、`SettingsViewModel.SignIns`（`record SignInLink(string Name, string ConnectionId)`）。

- [ ] 測試 `Continue_SameAddresses_ImportsWithoutAsking`、`Continue_NewAddress_AsksAgain`、`Continue_OpensSettingsPage`、`Done_SignInLink_OpensThatConnection`、`PluginFailedToLoad_IsListedAsSkipped`。
- [ ] Commit：`feat: 裝好插件重新啟動後接著匯入，還要登入的點了就到`

## 第二部分：移除

### Task 7：先試三件不確定的事

結果寫回設計文件的〔沒查〕，做不到的先停下來問使用者。

- [ ] 系統的「安裝的應用程式」：在登錄檔加一筆名稱是 `DeskNotifierUninstallProbe` 的假程式，指令指到一支只寫一個文字檔的小程式。請使用者按一次「解除安裝」，看文字檔有沒有出現。試完刪掉那一筆和小程式。
- [ ] GitHub 的 Windows：用真的 `Setup.exe` 安裝，把 `UninstallString` 換掉，更新一次，確認會被改回去，再啟動一次又換過來。
- [ ] GitHub 的 Mac：一支程式從暫存資料夾刪掉 `/Applications/Desk Notifier.app`。

### Task 8：`Uninstall.exe`、找到程式的位置、請程式結束

**檔案：** 改 `src/DeskNotifier.App/DeskNotifier.App.csproj`（Windows 建置後把 `DeskNotifier.exe` 複製成 `Uninstall.exe`）、`App.axaml.cs`。新增 `src/DeskNotifier.App/Removal/RemovalPlace.cs`、`QuitRequest.cs`。測試 `RemovalPlaceTests.cs`、`QuitRequestTests.cs`。

**產出：**

- `enum RemovalKind { Installed, Portable, Mac }`
- `record RemovalPlace(string Root, RemovalKind Kind)`，`static RemovalPlace? Find(string programFolder)`：上一層有 `Update.exe` 才算，有 `.portable` 是免安裝版，在 `.app` 裡是 macOS，都不是回傳 null。
- `static IDisposable QuitRequest.Listen(string instanceName, Action quit)`、`static bool QuitRequest.AskAndWait(string instanceName, string root, TimeSpan longest)`：Windows 用具名的 event，macOS 用 SIGTERM。時間到了強制結束 `root` 裡的程式，還在就回傳 false。
- [ ] 測試 `Find_*` 四種、`Ask_RunningCopy_SavesAndExits`、`Ask_NobodyRunning_IsTrueAtOnce`、`Ask_OtherCopyOutsideRoot_IsLeftAlone`。
- [ ] Commit：`feat: 移除程式找得到自己的位置，也能請 Desk Notifier 存檔結束`

### Task 9：刪除的每一步

**檔案：** 新增 `src/DeskNotifier.App/Removal/ProgramRemoval.cs`、`RemovalTargets.cs`（每一樣東西的位置，測試換成假的）。改 `Updates/UninstallHook.cs`（清登記的程式共用）。測試 `ProgramRemovalTests.cs`。

**產出：**

- `ProgramRemoval(RemovalPlace place, AppFolders folders, RemovalTargets targets, ISecretStore secrets, TimeProvider time)`，`Task<RemovalResult> RunAsync(bool keepData)`。
- `record RemovalResult(bool CouldClose, IReadOnlyList<RemovalFailure> Failures)`、`record RemovalFailure(string What, string Where)`。
- [ ] 測試設計文件「兩個選項各刪什麼」那張表：每一列、兩種選項各驗一次。
- [ ] 測試 `CannotClose_DeletesNothing`、`OneStepFails_OthersStillRun`、`RunAgain_FinishesTheRest`、`Junction_TargetIsKept`、`PortableFolder_KeepsUserFiles`、`FolderWithoutOurFiles_IsNotDeleted`、`OtherCopyRegistration_IsKept`。
- [ ] Commit：`feat: 移除程式，可以保留設定或全部刪掉`

### Task 10：移除視窗和手動步驟

**檔案：** 新增 `Removal/RemovalProgram.cs`（複製到暫存資料夾、啟動、刪掉自己）、`Removal/ManualSteps.cs`、`ViewModels/RemovalViewModel.cs`、`Views/RemovalWindow.axaml`。改 `Program.cs`（在 Velopack 之前分出去）。測試 `RemovalViewTests.cs`、`ManualStepsTests.cs`、`ProgramTests.cs`。

**產出：** `static bool RemovalProgram.IsRequested(string? processPath, string[] args)`（檔名是 `Uninstall` 或有 `--remove-from`）、`static string ManualSteps.For(RemovalPlace place, AppFolders folders)`。

- [ ] 測試文字照設計文件，`KeepData_IsChosenFirst`、`RemoveAll_AsksAgainWithConnectionNames`、`OtherCopy_IsMentioned`、`Removing_CannotClose`、`Failures_AreListed`、`KeepData_WritesStepsFile`。
- [ ] 測試 `ManualSteps` 產生的指令在假的資料夾和登錄檔位置真的刪得掉。
- [ ] Commit：`feat: 移除視窗，做完列出手動清除的步驟`

### Task 11：從哪裡打開

**檔案：** 新增 `Removal/UninstallEntry.cs`。改 `AppServices.cs`、`SettingsViewModel.cs`、`Views/SettingsView.axaml`、`SettingsView.axaml.cs`。測試 `UninstallEntryTests.cs`、`SettingsViewTests.cs`。

**產出：** `static void UninstallEntry.Ensure(RemovalPlace place, FileLog log)`：安裝版換掉 `UninstallString`，免安裝版把 `Uninstall.exe` 放到外層資料夾。失敗只寫 log，不影響啟動。

- [ ] 測試 `Installed_ReplacesCommand`、`AfterUpdate_ReplacesAgain`、`OtherInstallLocation_IsLeftAlone`、`QuietCommand_IsKept`、`Portable_PutsLauncherOutside`、`DevBuild_HidesRemoveButton`、`ManualStepsButton_OpensReadmeSection`。
- [ ] Commit：`feat: 從系統的解除安裝、資料夾和「設定」畫面打開移除視窗`

### Task 12：macOS

**檔案：** 改 `Removal/RemovalProgram.cs`、`RemovalTargets.cs`、`packaging/macos/try.sh`。

- [ ] `.app` 整個複製到暫存資料夾再執行。刪 `~/Library/LaunchAgents`、鑰匙圈、`~/Library/Caches/velopack/DeskNotifierApp`。
- [ ] `try.sh` 加兩段：保留設定移除再裝回來，設定還在；完整移除，每個位置都不見了。每一步截圖。
- [ ] Commit：`feat: macOS 也有移除視窗`

### Task 13：真的走一遍

- [ ] 這台電腦：打包免安裝版到 `artifacts/try-1.13.0`，帶 `--data-folder`，匯入和兩種移除都用滑鼠點過。比對前後，使用者平常那一份的資料夾、密碼名稱和登錄檔都沒變。
- [ ] GitHub 的 Windows：新增 `packaging/windows/try-uninstall.ps1`，在 `ci.yml` 打包後執行。用 `Setup.exe` 安裝，兩種移除各走一次，檢查每個位置並截圖。
- [ ] Commit：`test: 在 GitHub 的 Windows 裝起來再移除`

### Task 14：文件和版本

- [ ] `README.md`：「移除」一節照設計重寫，匯出匯入補上會安裝插件，放新的截圖。`SECURITY.md`、`docs/stage5-plugin-updates-acceptance.md` 的「匯入設定時，不會自動下載」改掉。
- [ ] 新增 `docs/import-and-uninstall-acceptance.md` 驗收步驟。
- [ ] 版本 1.13.0，`CHANGELOG.md`，跑 `dotnet run --project src/DeskNotifier.Release -- check`。
- [ ] 重新看整個分支的改動，跑全部測試。
- [ ] Commit：`docs: 1.13.0 的說明、驗收步驟和版本`
