# 安裝檔與主程式自我更新 實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 主程式 0.5.0：同事用 `Setup.exe` 或 `Portable.zip` 裝好 Desk Notifier，之後主程式在背景抓簽過章的主程式索引、下載新版，下次啟動或按「重新啟動並更新」時換版本。

**Architecture:** 主程式索引的檢查、排程、下載工作、3 次規則、備份放 `DeskNotifier.Core`，不認識 Velopack，只靠一個 `IHostInstaller` 介面。`DeskNotifier.App` 實作 `IHostInstaller` 和 Velopack 的 `IUpdateSource`，`Program.Main` 決定什麼時候換版本。發布指令 `DeskNotifier.Release`（由 `DeskNotifier.PluginPack` 改名）多 `check`、`host-release`、`check-published --host`。

**Tech Stack:** .NET 10、Avalonia、Velopack 1.2.161（NuGet 套件和 `vpk` 本機工具同一版）、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-07-installer-design.md`（下面寫「設計第 N 節」）。

## Global Constraints

- Velopack 只放 `DeskNotifier.App`。`DeskNotifier.Core`、`DeskKit.*` 不加 Velopack。`DeskKit.Core` 不加任何套件。
- `packId` 寫死 `DeskNotifierApp`，`--packTitle "Desk Notifier"`，不收參數（設計第 8.1 節）。
- 我們的程式不能刪掉 `%LOCALAPPDATA%\DeskNotifier` 裡原本的任何檔案，也不能動認證管理員的密碼（設計第 4 節）。
- 檢查、下載、換版本都不跳視窗、確認框、系統通知。換版本用 `silent: true`。
- `AppServices.Start` 不加網路動作。啟動多花的時間上限 150 毫秒。
- 不呼叫 GitHub REST API。網址只用 `releases/latest/download/...` 和 `releases/download/{tag}/...`。
- 計時都透過 `TimeProvider`。
- 主程式的更新檔只放 `host-downloads\`，插件的清理永遠不碰它，主程式的清理也不碰 `downloads\`。
- 畫面上的字照設計第 12 節一字不改。
- 程式、文件、索引不能有公司名稱、內部主機、帳號。範例用 `example.com` 和 `OWNER`。Releases 網址沿用 `PluginReleases.Default` 的寫法，主程式是 `https://github.com/Mukula1221/desk-notifier/releases`。
- 測試建的檔案跑完就刪，檔名不能有 U+202E 這類改變文字方向的字元。
- 不在這台電腦安裝 `DeskNotifierApp`。安裝版用的資料資料夾就是使用者自己的，驗收在另一台電腦做（設計第 18.6 節）。
- 註解照使用者的規則：繁體中文，只寫「為什麼」、反直覺的處理和陷阱。

## Review Focus

1. 插件索引、測試 repo 的索引、`format` 2 的索引被當成主程式索引：`source` 不一樣一律拒絕，`format` 2 只顯示「這一版沒辦法自動更新」，不下載。
2. 一直換不上去的新版：每次開機都換、每次都失敗。換版本後還是舊版算一次失敗，3 次後不再自動換；`-Embedding` 叫起來的那一次永遠不換。
3. 解除安裝 hook 清到 portable 版或解壓縮版的登記：只清路徑在安裝資料夾底下的。
4. 兩邊的下載清理互相刪檔：`PluginUpdates.Start` 跑完 `host-downloads` 的檔案都在；`HostUpdates.Start` 不碰 `downloads`。
5. 安裝資料夾和資料資料夾互相包含：在建立任何資料檔之前擋下來，用 `App.StartProblem` 說明。

---

### Task 1: `DeskNotifier.PluginPack` 改名 `DeskNotifier.Release`

設計第 23 節。單獨一個 commit，不夾別的改動。

**Files:**
- Rename: `src/DeskNotifier.PluginPack/` → `src/DeskNotifier.Release/`（資料夾、`.csproj`、namespace）
- Modify: `DeskNotifier.slnx`、參考它的測試專案、`docs/writing-plugins.md`、`README.md`、`docs/superpowers/specs/2026-12-07-plugin-updates-design.md`（只改指令裡的專案路徑）、`src/DeskNotifier.Release/Program.cs` 的用法字串、`ReleaseCommands.PrintUpload` 印的指令
- Modify（plugins repo，另一個 commit）：`desk-notifier-plugins/README.md`

**Interfaces:**
- Produces: 專案 `src/DeskNotifier.Release/DeskNotifier.Release.csproj`，namespace `DeskNotifier.Release`。子指令和參數名稱不變。

- [ ] `git mv` 資料夾和專案檔，改 namespace 和所有寫到舊名稱的地方。`grep -r PluginPack` 在三個 repo 都找不到（`.superpowers` 和歷史計畫除外）。
- [ ] 建置 desk-notifier，跑全部測試。Expected: 和改名前一樣全過。
- [ ] 用新名稱打包 Mail2000 插件一次確認指令能跑，跑完刪掉產生的檔案。
- [ ] Commit（desk-notifier）：`refactor: 發布指令改名 DeskNotifier.Release`。Commit（plugins）：`docs: 打包指令改用 DeskNotifier.Release`。

### Task 2: 共同的索引檢查和主程式索引

設計第 9 節。

**Files:**
- Create: `src/DeskNotifier.Core/Updates/SignedIndex.cs`、`HostIndex.cs`、`HostReleases.cs`
- Modify: `src/DeskNotifier.Core/Updates/PluginIndex.cs`（改用 `SignedIndex`）、`PluginReleases.cs`（網址組法共用）、`UpdateErrors.cs`
- Test: `tests/DeskNotifier.Core.Tests/Updates/HostIndexTests.cs`、`UpdateErrorsTests.cs`（補主程式的原因）

**Interfaces:**
- Produces:
  - `internal static class SignedIndex`：大小上限、驗章（Base64 一行）、去 BOM、`AllowDuplicateProperties = false`、`format`（比現在新丟 `NewerFormat`）、`source`、`serial`、`Text`/`OptionalText`/`Number`、檔名格式（給副檔名）、`sha256` 格式。錯誤用呼叫端給的 `Func<IndexProblem, string, Exception>` 建。
  - `public enum HostPackageKind { Full, Delta }`
  - `public sealed record HostPackage(HostPackageKind Kind, Version? From, string File, long Size, string Sha256)`
  - `public sealed record HostFile(string File, long Size, string Sha256)`
  - `public sealed class HostIndexException(IndexProblem problem, string detail) : Exception(detail)`，`Problem` 屬性
  - `public sealed record HostIndex(int Format, Uri Source, long Serial, string Tag, Version Version, IReadOnlyList<string> Notes, IReadOnlyList<HostPackage> Packages, HostFile? Setup, HostFile? Portable)`：`MaxBytes = 64 * 1024`、`MaxSignatureBytes = 1024`、`MaxPackageBytes = 300L * 1024 * 1024`、`static HostIndex Read(byte[] json, byte[] signature, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys)`、`HostPackage Full`、`HostPackage? Delta`
  - `public static class HostReleases`：`IndexFileName = "host-index.json"`、`SignatureFileName`、`Default`、`IndexAddress(Uri)`、`SignatureAddress(Uri, string tag)`、`FileAddress(Uri, string tag, string file)`、`DownloadPage(Uri)`（`{source}/latest`）、`static string TagOf(byte[] json)`（只接受 `^v\d+\.\d+\.\d+\z`）
  - `UpdateErrors.HostReason(Exception)`、`UpdateErrors.HostTampered = "下載的更新檔不完整或被改過，沒有使用"`

規則（設計第 9 節的表）：`tag` 一定等於 `v` 加三段的 `version`；`notes` 最多 20 行、每行 `DisplayText.Clean` 到 200 字，空行拿掉；`packages` 恰好一個 full、最多一個 delta，delta 一定有三段的 `from`，full 不能有 `from`；`file` 只能 `^[A-Za-z0-9_-][A-Za-z0-9._-]*\.nupkg\z`、最長 100 字、不含 `..`、不是裝置名稱；`size` 1 byte 到 300 MB；`sha256` 64 個小寫十六進位字；`setup` 和 `portable` 可以沒有，有的話檔名分別以 `.exe`、`.zip` 結尾，大小和雜湊照同樣規則；沒有 `sha1` 欄位（E2 的結果，設計第 6.2 節）。

`HostReason` 的對照（設計第 12.5 節）：404 →「GitHub 上找不到主程式的更新資料」；`DownloadFailure.HashMismatch`、`TooLarge` 和 `HostInstallException(Tampered)` → `HostTampered`；`HostInstallException(Prepare)` →「更新檔準備不起來，詳細內容在 log」；`HostIndexException` →「下載的資料沒有正確的簽章，沒有使用」；`IOException`、`UnauthorizedAccessException` → `InstallErrors.Reason`，沒有的話「更新檔存不進去，詳細內容在 log」；網路、憑證、proxy、HTTP、轉址和 `Reason` 一樣。`HostInstallException` 在 Task 4 定義，這個 task 先定義型別（`HostInstallFailure { Tampered, Prepare }`）。

- [ ] 寫 `HostIndexTests`：一份合格的索引讀得到每個欄位；第 9 節的表每個欄位各一個不合格的例子丟 `BadSignature`；`tag` 不等於 `v`+`version`、沒有 full、兩個 full、兩個 delta、delta 沒有 `from` 都拒絕；`format` 2 丟 `NewerFormat`；用插件索引的 `source` 簽的主程式索引拒絕；`notes` 超過 20 行只留 20 行、每行經過 `DisplayText.Clean`；認不得的欄位略過；簽章錯一個 byte 拒絕；`TagOf` 拒絕 `release-3` 和結尾換行。測試自己產生 ECDSA P-256 金鑰簽（照 `PluginIndexTests` 的做法）。
- [ ] 跑，Expected: 編譯失敗（型別不存在）。
- [ ] 實作 `SignedIndex`，`PluginIndex` 改用它；實作 `HostIndex`、`HostReleases`、`UpdateErrors.HostReason`。
- [ ] 跑 `DeskNotifier.Core.Tests` 全部。Expected: 新測試過，`PluginIndexTests` 一行都沒改照樣全過。
- [ ] Commit：`feat: 主程式索引的格式和檢查，和插件索引共用驗章`

### Task 3: 主程式更新檔的下載和交給 Velopack 的清單

設計第 10.2、19.1 節。

**Files:**
- Create: `src/DeskNotifier.Core/Updates/HostDownloads.cs`
- Test: `tests/DeskNotifier.Core.Tests/Updates/HostDownloadsTests.cs`、`PluginUpdatesTests.cs` 補一個測試

**Interfaces:**
- Consumes: `HostIndex`、`HostPackage`、`HostReleases.FileAddress`、DeskKit 的 `Downloader`
- Produces:
  - `public sealed record HostFileProgress(string File, long Received, long Size)`
  - `public sealed class HostDownloads(string dataFolder, Uri source, Downloader downloader, FileLog log)`
    - `public const string FolderName = "host-downloads"`
    - `public static IReadOnlyList<HostPackage> Offer(HostIndex? index, Version? latestLocalFull)`：沒有索引回傳空的；一定有 full；delta 只在 `From == latestLocalFull` 時放
    - `public Task FetchAsync(HostIndex index, string file, string localFile, IProgress<HostFileProgress>? progress, CancellationToken cancel)`：索引裡找不到 `file` 丟 `InvalidOperationException`，不連網路；`host-downloads/{file}` 已經在而且大小和 SHA-256 對，就不連網路直接複製；否則用 `Downloader.DownloadFileAsync` 下載到 `host-downloads/{file}`（整次 30 分鐘、30 秒沒資料就停），再複製到 `localFile`
    - `public void DeleteUnused(HostIndex? keepFor)`：`keepFor` 是 null 時刪掉 `host-downloads` 裡全部的檔案；不是 null 時只留 `keepFor` 的套件檔名和它們的 `.part`、`.part.etag`
    - `public void DeleteAll()`

- [ ] 寫測試（設計第 26 節「自訂來源」）：第 10.2 節的例子放 delta；delta 從別的版本來、或 `latestLocalFull` 是 null 時只放 full；沒有索引回傳空的；`FetchAsync` 找不到檔名丟例外，假的 `HttpMessageHandler` 沒收到請求；雜湊不對時 `localFile` 不存在；已經有完整的檔案時不連網路；`DeleteUnused` 只刪 `host-downloads`，`downloads` 裡的檔案還在。`PluginUpdatesTests` 加一個：`Start` 之後 `host-downloads` 的檔案都還在。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作。
- [ ] 跑 `DeskNotifier.Core.Tests`。Expected: 全過。
- [ ] Commit：`feat: 主程式更新檔下載到自己的資料夾，再交給 Velopack`

### Task 4: 主程式更新的排程、下載工作和 3 次規則

設計第 11.1–11.3 節。照 `PluginUpdates` 的寫法，主程式只有一筆下載工作。

**Files:**
- Create: `src/DeskNotifier.Core/Updates/IHostInstaller.cs`、`HostUpdateState.cs`、`HostUpdates.cs`
- Test: `tests/DeskNotifier.Core.Tests/Updates/HostUpdatesTests.cs`

**Interfaces:**
- Consumes: Task 2、3
- Produces:
  - `public enum HostInstallFailure { Tampered, Prepare }`、`public sealed class HostInstallException(HostInstallFailure failure, string detail, Exception? inner = null)`（Task 2 已建型別）
  - `public interface IHostInstaller { Version? Pending { get; } Version? LatestLocalFull { get; } Task PrepareAsync(Version target, CancellationToken cancel); }`：`PrepareAsync` 要 Velopack 找新版並下載，Velopack 會回頭呼叫 `HostDownloads.FetchAsync`；Velopack 自己的例外由 App 換成 `HostInstallException`
  - `public sealed record HostJob(Version Version, int Failures, string? Problem)`
  - `public sealed record HostApply(Version Target, int Failures, string? Problem, bool InProgress)`
  - `public sealed record HostUpdateState { long HighestSerial; DateTimeOffset? LastCheckAttempt; DateTimeOffset? LastCheckSuccess; HostJob? Job; HostApply? Apply; string? LastRunVersion; }`（`init` 屬性，`Empty`）
  - `public enum HostJobStage { None, Waiting, Downloading, Preparing, Failed, StoppedRetrying }`
  - `public sealed record HostUpdateStatus(Version Current, Version? Ready, Version? Latest, IReadOnlyList<string> Notes, HostJobStage Job, long Received, long Total, string? Problem, bool Checking, bool FoundNothing, string? CheckProblem, bool NewerFormat, HostApply? ApplyFailure)`：`Ready` 是下載好、比目前新的版本；`Latest` 是驗過的索引裡比目前新的版本；`ApplyFailure` 是上次換版本或備份失敗的紀錄
  - `public sealed partial class HostUpdates : IDisposable`
    - `public const string StateFileName = "host-update.json"`
    - 建構式 `(string dataFolder, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys, Version current, Downloader downloader, IHostInstaller installer, Func<bool> autoDownload, FileLog log, TimeProvider time)`
    - `event Action? Changed`、`HostIndex? Index`、`HostDownloads Downloads`、`HostUpdateStatus Status`、`IProgress<HostFileProgress> DownloadProgress`、`bool IsFirstStartOfNewVersion`
    - `void Start()`、`Task CheckAsync(bool byUser)`、`void CameBack()`、`void Download()`（「下載並更新」「再試一次」）、`void ClearFoundNothing()`、`Task StopAsync()`、`void Dispose()`
    - `internal HostUpdateState State`、`internal Task LastCheck`、`internal Task LastWork`

行為：
- 排程照 `PluginUpdates`：啟動後 2 分鐘才看、每小時看一次距離上次嘗試是否超過一天、`CameBack` 距離上次成功超過一天才抓；`CheckAsync(byUser: true)` 一定抓。主程式索引的時間和插件索引分開記。
- 接受索引：`serial` 比看過的小不用、一樣但內容不同不用（照 `PluginUpdates.Accept`）；存 `host-index.json(.sig)`；建構時讀存下來的那一份並重新驗章。
- 抓到比目前新的版本：`autoDownload()` 是 true 就記工作並馬上做；false 只更新 `Status`。已經有工作、又抓到更新的版本，工作改成新版本，`DeleteUnused` 刪掉舊的 `.part`。
- 工作四步（設計第 11.2 節）：索引版本不比目前新就丟掉工作；`installer.Pending` 已經是同版或更新版就丟掉工作；`installer.PrepareAsync`；成功後 `Downloads.DeleteAll()`、拿掉工作。
- 失敗：網路失敗不算次數；一般失敗只有自動再試時算；`autoDownload()` 打開時自動建立的工作第一次嘗試當成使用者按的；到 3 次停止自動再試（`StoppedRetrying`），自動再試只在啟動後 2 分鐘、`CameBack`。
- 下載中 `autoDownload()` 變成 false：這一次照樣下完。
- `IsFirstStartOfNewVersion`：建構時比 `State.LastRunVersion` 和目前版本，不一樣就是 true，然後存目前版本。
- `Start` 呼叫 `Downloads.DeleteUnused`（有工作就留那一版的檔案）。
- 進度最多每 100 毫秒觸發一次 `Changed`；`FetchAsync` 都做完、`PrepareAsync` 還沒回來時是 `Preparing`。

- [ ] 寫測試（設計第 26 節「下載工作」「3 次規則」）：假的 `IHostInstaller` 和假的 `HttpMessageHandler`、`FakeTimeProvider`。四個步驟各一個；新版本取代舊工作；`Pending` 已經是同版或更新版時丟掉工作；自動下載開和關；下載中關掉照樣下完；網路失敗不算次數；自動再試 3 次後 `StoppedRetrying`、之後 `CameBack` 不再做；使用者按的第一次失敗不算；`serial` 變小不用；新版第一次啟動 `IsFirstStartOfNewVersion` 是 true、第二次是 false；`format` 2 的索引 `NewerFormat` 是 true，不建立工作；檢查失敗 `CheckProblem` 有原因，下一次成功清掉。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作。
- [ ] 跑 `DeskNotifier.Core.Tests`。Expected: 全過。
- [ ] Commit：`feat: 主程式更新的檢查排程、下載工作和 3 次規則`

### Task 5: 換版本前備份和換版本的紀錄

設計第 11.4、13 節。`Program.Main` 在 `AppServices` 之前用，所以獨立成小元件。

**Files:**
- Create: `src/DeskNotifier.Core/Updates/DataBackup.cs`、`HostApplyLog.cs`
- Test: `tests/DeskNotifier.Core.Tests/Updates/DataBackupTests.cs`、`HostApplyLogTests.cs`

**Interfaces:**
- Produces:
  - `public static class DataBackup`：`const string FolderName = "backups"`；`static string Create(string dataFolder, Version target)` 複製 `settings.json`、`plugins.json`、`notifications.dat`、`checkpoints\`、`contents\` 到 `backups\.partial\`，再改名成 `backups\before-{target}`，成功後刪掉其他 `before-*`，回傳資料夾；`static void DeletePartial(string dataFolder)`。複製失敗丟原本的 `IOException`／`UnauthorizedAccessException`，舊的備份還在。
  - `public sealed class HostApplyLog`（包 `JsonStore<HostUpdateState>`，同一個 `host-update.json`）：`static HostApplyLog Open(string dataFolder)`；`void RecordStart(Version current)`（`Apply.InProgress` 時：目前版本 ≥ `Target` 就清掉 `Apply`，否則 `Failures + 1`、`Problem = "新版換不上去，詳細內容在 log"`、`InProgress = false`）；`bool MayApply(Version pending, bool byUser)`（使用者按的一定可以；自動的在同一個 `Target` 失敗 3 次後不行）；`void MarkApplying(Version target)`；`void RecordFailure(Version target, string problem, bool counts)`

- [ ] 寫測試（設計第 26 節「備份」「換版本的時機」的紀錄部分）：五樣都複製到，`contents` 底下的連線資料夾和檔名一樣；用 `ContentStore` 寫一個內文檔，複製回去後用同一把金鑰解得開；`.partial` 留著時下次刪掉；只留一份；複製失敗（目標是唯讀檔或檔案被鎖）時丟例外、舊的備份還在；沒有 `contents` 時照樣成功。`RecordStart`：換成功清掉、還是舊版算一次失敗、3 次後 `MayApply(byUser: false)` 是 false、`MayApply(byUser: true)` 是 true。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作。
- [ ] 量一次最壞情況：在暫存資料夾放 4000 個 90 KB 的檔案加 25 MB 的 `notifications.dat`，跑 `DataBackup.Create`，記下秒數寫進 ledger，量完刪掉。超過 15 秒就停下來回報使用者（設計第 13 節）。
- [ ] 跑 `DeskNotifier.Core.Tests`。Expected: 全過。
- [ ] Commit：`feat: 換版本前備份資料檔，記下換版本的結果`

### Task 6: 接上 Velopack

設計第 10 節。

**Files:**
- Modify: `Directory.Packages.props`（`Velopack` 1.2.161）、`src/DeskNotifier.App/DeskNotifier.App.csproj`、`Directory.Build.props`（`<Version>0.5.0</Version>`）
- Create: `.config/dotnet-tools.json`（`vpk` 1.2.161）
- Create: `src/DeskNotifier.App/Updates/VelopackHost.cs`、`HostUpdateSource.cs`、`VelopackLog.cs`
- Modify: `src/DeskNotifier.App/AppFolders.cs`（`--host-releases`、`IsDefaultData`）、`AppServices.cs`（`PlatformServices.HostInstaller`、`HostUpdates`）
- Test: `tests/DeskNotifier.App.Tests/Updates/HostUpdateSourceTests.cs`、`AppFoldersTests.cs`、`AppServicesTests.cs`

**Interfaces:**
- Consumes: Task 3、4
- Produces:
  - `internal sealed class HostUpdateSource(Func<HostIndex?> index, HostDownloads downloads, IProgress<HostFileProgress> progress) : IUpdateSource`：`GetReleaseFeed` 用 `HostDownloads.Offer(index(), latestLocalRelease?.Version)`，轉成 `VelopackAsset`（`PackageId = "DeskNotifierApp"`、`SHA256` 轉大寫、`SHA1` 空字串），不連網路；`DownloadReleaseEntry` 呼叫 `downloads.FetchAsync`，進度同時換算成 0–100 給 Velopack
  - `internal sealed class VelopackHost : IHostInstaller`：包一個整個程式共用的 `UpdateManager`；`IsInstalled`、`IsPortable`、`RootAppDir`；`PrepareAsync` 呼叫 `CheckForUpdatesAsync`（目標版本不是 `target` 時丟 `HostInstallException(Prepare)`）和 `DownloadUpdatesAsync`；`ChecksumFailedException` 換成 `Tampered`，其他 Velopack 例外換成 `Prepare`，`DownloadException`、`IOException`、取消照原樣往上丟（找 inner exception）；`void Apply(Version target, string[] restartArgs)` 呼叫 `WaitExitThenApplyUpdates(pending, silent: true, restart: true, restartArgs)`
  - `internal sealed class VelopackLog : IVelopackLogger`：寫進預設資料資料夾的 `logs`，來源「更新」，資料夾不存在就不寫
  - `AppFolders.HostReleases`（預設 `HostReleases.Default`，只收 https，`StartupArguments` 帶著）、`AppFolders.IsDefaultData`
  - `PlatformServices.HostInstaller`（`IHostInstaller?`，null 代表這一份不更新）
  - `AppServices.HostUpdates`（`HostUpdates?`）：`Start` 呼叫 `HostUpdates.Start`，`IsFirstStartOfNewVersion` 時馬上 `Updates.CheckAsync(byUser: false)`；`OnCameBack` 呼叫 `HostUpdates.CameBack`；`DisposeAsync` 等 `HostUpdates.StopAsync`（和插件一樣最多 10 秒）
  - `internal static class HostUpdatePolicy { static bool IsEnabled(bool isInstalled, AppFolders folders) }`：安裝版或 portable 版，而且是預設資料資料夾；`--host-releases` 不影響

- [ ] 加套件和工具清單。`dotnet tool restore`，`dotnet vpk -h` 印得出說明。`dotnet list package --include-transitive --vulnerable` 沒有漏洞，結果寫進 ledger。
- [ ] 寫測試：`GetReleaseFeed` 收到請求就失敗的假 handler 照樣回傳清單；`SHA256` 是大寫、索引裡存的照樣是小寫；沒有驗過的索引回傳空的；`HostUpdatePolicy` 五種情況（不是安裝版、帶 `--data-folder`、帶 `--host-releases`、正常的安裝版、portable 版）；`--host-releases` 只收 https、會寫進 `StartupArguments`；`AppServices` 用假的 `IHostInstaller` 時 `HostUpdates` 不是 null，沒給時是 null；新版第一次啟動會馬上抓插件索引（假的 handler 看得到請求）。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作。
- [ ] 跑 desk-notifier 全部測試。Expected: 全過。
- [ ] Commit：`feat: 接上 Velopack，主程式更新走自己的來源和下載`

### Task 7: 啟動時換版本、安裝位置和舊的那一份

設計第 8.3、10.1、11.4、14.1 節。

**Files:**
- Modify: `src/DeskNotifier.App/Program.cs`、`ExitChoice.cs`、`App.axaml.cs`
- Create: `src/DeskNotifier.App/Updates/UpdateLaunch.cs`、`InstallPlace.cs`、`OtherCopy.cs`
- Test: `tests/DeskNotifier.App.Tests/Updates/UpdateLaunchTests.cs`、`InstallPlaceTests.cs`、`OtherCopyTests.cs`、`ExitChoiceTests.cs`

**Interfaces:**
- Consumes: Task 5、6
- Produces:
  - `Program.Main` 第一行：`VelopackApp.Build().SetAutoApplyOnStartup(false).SetLogger(new VelopackLog()).OnBeforeUninstallFastCallback(_ => UninstallHook.Run(...)).Run()`（hook 本體在 Task 9，這裡先接一個空的 `UninstallHook.Run`）
  - `ExitChoice.TryUpdate()`、`ExitChoice.Updates`：和「重新啟動」「結束」誰先算誰
  - `App.RequestUpdate()`：記下要更新，關掉程式
  - `internal static class UpdateLaunch`：`static bool ApplyAtStart(string[] args, Version? pending, Version current, HostApplyLog log)`（有比目前新的 `pending`、沒有 `-Embedding`、`log.MayApply(pending, byUser: false)`）；`static string[] StartArguments(string[] args)`（拿掉 `--after` 和它的值，其他照舊）
  - `internal static class InstallPlace { static bool Overlaps(string installFolder, string dataFolder) }`：一樣、互相包含都算，Windows 不分大小寫，比完整路徑
  - `internal static class OtherCopy { static bool IsOutside(string? processPath, string root); static bool AnyOutside(string root) }`

`Program.Main` 的順序：
1. Velopack `Run()`。
2. 讀資料夾。安裝版或 portable 版用 `InstallPlace.Overlaps(RootAppDir, folders.Data)` 檢查，重疊時 `App.StartProblem` 寫設計第 8.3 節那句，不建立任何資料檔。
3. 拿 `SingleInstance`。拿不到、而且是安裝版或 portable 版、`OtherCopy.AnyOutside(RootAppDir)`：`App.StartProblem` 寫設計第 14.1 節那句。
4. 拿到之後、更新開著時：`HostApplyLog.RecordStart(目前版本)`；`UpdateLaunch.ApplyAtStart` 是 true 就 `DataBackup.Create` → `MarkApplying` → `VelopackHost.Apply(pending, UpdateLaunch.StartArguments(args))` → 結束。備份失敗記 `RecordFailure(counts: true)`，照常啟動。
5. 畫面關掉後：`App.UpdateRequested` 時備份 → `MarkApplying` → `Apply(pending, RestartArguments(args))`；備份失敗記下原因，用 `StartAgain` 打開舊版。`RestartRequested` 照舊 `StartAgain`（新的一份啟動時走第 4 步換版本）。

- [ ] 寫測試（設計第 26 節「換版本的時機」「安裝位置的檢查」「舊的那一份還開著」）：有新版且拿到 `SingleInstance` 時換、參數拿掉 `--after`；帶 `-Embedding` 不換；同一版失敗 3 次後不自動換；`ExitChoice` 三種狀態誰先按誰算；`Overlaps` 四種情況加大小寫不同；`IsOutside` 在裡面和外面。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作。
- [ ] 跑 desk-notifier 全部測試。Expected: 全過。
- [ ] 用 `--data-folder` 指到暫存資料夾從 `bin` 啟動開發版（設定檔先寫 `StartWithSystem: false`、`HasSeenWelcome: true`），確認照常打開、log 沒有抓主程式索引的紀錄。量 20 次 `VelopackApp.Run()` 的時間，中位數寫進 ledger。跑完刪掉暫存資料夾。
- [ ] Commit：`feat: 啟動時換上下載好的新版，擋住裝錯位置和舊的那一份`

### Task 8: 畫面

設計第 12 節。

**Files:**
- Modify: `src/DeskNotifier.Core/AppSettings.cs`（`AutoDownloadHostUpdates`，預設 true）
- Create: `src/DeskNotifier.App/Updates/HostUpdateLook.cs`、`src/DeskNotifier.App/ViewModels/HostUpdateViewModel.cs`
- Modify: `ViewModels/SettingsViewModel.cs`、`Views/SettingsView.axaml`（「版本」區塊）、`ViewModels/MainViewModel.cs`、`Views/MainWindow.axaml`（上方橫條）、`Tray.cs`、`App.axaml.cs`（選單多一項）、`ViewModels/PluginsViewModel.cs` 和它的 view（「更新主程式」）
- Test: `tests/DeskNotifier.App.Tests/Updates/HostUpdateLookTests.cs`、`SettingsViewModelTests.cs`、`MainViewModelTests.cs`、`tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs`

**Interfaces:**
- Consumes: `HostUpdateStatus`（Task 4）、`App.RequestUpdate`（Task 7）
- Produces:
  - `public sealed record HostUpdateLook(string? Line, string? Button, HostAction Action, bool CanPress, string? ButtonTip, bool ShowsProgress, double Progress, IReadOnlyList<string> Notes, bool ShowsAutoDownload)`、`public enum HostAction { None, Check, Download, RestartAndUpdate, OpenDownloadPage }`
  - `static HostUpdateLook HostUpdateLook.ForSection(HostUpdateStatus? status)`（null 代表不是安裝版）、`static (string Text, string Button, HostAction Action)? ForBanner(HostUpdateStatus? status, bool autoDownload)`、`static string? ForTray(HostUpdateStatus? status)`

`ForSection` 照設計第 12.1 節的表，一列一個測試；第一行「目前版本 0.5.0」由畫面自己放。`ForBanner` 照第 12.2 節的表。`ForTray` 只在 `Ready` 不是 null 時回傳「重新啟動並更新到 {Ready}」。「再試一次」在 `ApplyFailure` 時是 `RestartAndUpdate`，下載失敗時是 `Download`。數字用 MB、小數一位以內照設計的例子「18 / 47 MB」取整數。

- [ ] 寫測試：兩張表每一種狀態的字和按鈕；常駐圖示選單只在下載好時多一項；「更新主程式」只在安裝版出現；「自動下載新版」預設打開、舊的 `settings.json` 沒有這個欄位時是打開；匯出檔沒有這個欄位；「已經是最新版」換畫面後消失（`ClearFoundNothing`）。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作。區塊放在「設定」畫面最下面、「匯出和匯入設定」後面，標題用 `TextBlock.caption section`，按鈕用 `Button.flat.accent`，勾選照「開機時自動啟動」，進度條用 Fluent 內建 `ProgressBar`；橫條用 `Border.notice`，放在現有兩條下面。`Tray` 改成可以加減一項，放在「結束」上面。
- [ ] 跑 desk-notifier 全部測試。Expected: 全過。
- [ ] 用 `--data-folder` 啟動開發版，截圖看「設定」畫面最下面的「版本」區塊（這一份會是「這一份不是安裝版，不會自動更新」），淺色和深色各一張，對比照第 25 節第 27 條。跑完刪掉暫存資料夾。
- [ ] Commit：`feat: 「版本」區塊、主視窗橫條和常駐圖示選單的更新提示`

### Task 9: 解除安裝 hook 和 DeskKit 的解除通知登記

設計第 15、22 節。

**Files:**
- Create（deskkit）：`src/DeskKit.UI/ToastRegistration.cs`、`tests/DeskKit.UI.Tests/ToastRegistrationTests.cs`；Modify：`src/DeskKit.UI/README.md`、`CHANGELOG.md`
- Create（desk-notifier）：`src/DeskNotifier.App/Updates/UninstallHook.cs`、`tests/DeskNotifier.App.Tests/Updates/UninstallHookTests.cs`

**Interfaces:**
- Produces:
  - `public static class ToastRegistration`（DeskKit.UI）：`static bool Remove(string appUserModelId, Func<string?, bool>? keepUnless = null)` 刪掉 `HKCU\Software\Classes\AppUserModelId\{名稱}` 和 `CustomActivator` 指的 `CLSID`；`keepUnless` 收 `LocalServer32` 記的路徑，回傳 false 時兩個都不刪；`internal` 多載收測試用的根路徑（照 `WindowsStartup` 的做法）。不出現 Desk Notifier 的概念，有 XML 說明。
  - `internal static class UninstallHook`：`static void Run(string installRoot, string dataFolder)` 和收測試用 registry 位置的多載。開機啟動的路徑在 `installRoot` 底下才用 `WindowsStartup.Set(false)` 清（`Run` 和 `StartupApproved\Run`）；通知登記用 `ToastRegistration.Remove("DeskNotifier", path => 在 installRoot 底下)`。每一步失敗只寫 log 接著做，不丟例外。log 寫在 `dataFolder\logs`，資料資料夾不存在就不寫、不建立。

- [ ] 寫測試（設計第 26 節「解除安裝 hook」「DeskKit 的解除通知登記」）：四處都清掉；其中一處不存在或刪不掉時其他照樣清；`Run` 和 `LocalServer32` 指到安裝資料夾外面時不清，`AppUserModelId` 也不清；資料資料夾不存在時不建立。測試用 `HKCU\Software\DeskKitTests\{guid}` 底下的位置，跑完刪掉。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作，接進 `Program.Main` 的 `OnBeforeUninstallFastCallback`。
- [ ] 跑 deskkit 和 desk-notifier 全部測試。Expected: 全過。
- [ ] Commit（deskkit）：`feat: DeskKit.UI 可以解除系統通知的登記`。Commit（desk-notifier）：`feat: 解除安裝時清掉開機啟動和通知登記`

### Task 10: 發布指令

設計第 16–18 節。

**Files:**
- Create: `CHANGELOG.md`（從 0.5.0 開始，照設計第 17 節的格式）
- Create: `src/DeskNotifier.Release/Changelog.cs`、`HostReleaseCommands.cs`、`ReleaseShell.cs`
- Modify: `src/DeskNotifier.Release/Program.cs`
- Test: `tests/DeskNotifier.Core.Tests/Release/ChangelogTests.cs`、`HostReleaseCommandsTests.cs`（放在現有發布指令測試的位置，Task 1 確認）

**Interfaces:**
- Consumes: `HostIndex.Read`、`HostReleases`、`ReleaseKey`、`SigningKeys.Trusted`、`Downloader`
- Produces:
  - `internal sealed record ChangelogEntry(Version Version, DateOnly Date, IReadOnlyList<string> Items, IReadOnlyList<string> Notices)`
  - `internal static class Changelog`：`static IReadOnlyList<ChangelogEntry> Parse(string text)`；`static IReadOnlyList<string> Problems(string text, string version, string? tag)`：版本是 X.Y.Z、最上面一版等於 `<Version>`、新的在前、日期是 YYYY-MM-DD、`--tag` 時標籤等於 `v` 加版本、每一版至少一行
  - `internal interface IReleaseShell { (int ExitCode, string Output) Run(string file, IReadOnlyList<string> arguments, string folder); }`
  - `internal sealed class HostReleaseCommands`：`void Check(string repo, string? tag)`；`Task HostReleaseAsync(HostReleaseOptions options, string password)`；`Task CheckPublishedAsync(Uri source, string expectTag)`
  - `internal sealed record HostReleaseOptions(string Repo, string KeyPath, string ForbiddenPath, string Output, Uri Source, bool First)`
  - 子指令：`check [--tag v0.5.1]`、`host-release --key <檔> --forbidden <檔> --output <資料夾> [--first] [--host-releases <https 網址>]`、`check-published --host --expect v0.5.1 [--host-releases <https 網址>]`

`host-release` 照設計第 18.3 節 14 步。git、`dotnet`、`vpk` 都走 `IReleaseShell`，測試換成假的。`--forbidden` 檔案在 git repo 裡就拒絕（照 `ReleaseKey` 的檢查），`#` 開頭的行是註解。`notes` 只抄條列、不抄「### 要注意」。full 套件檢查用 `ZipFile` 列出裡面的檔案找 `.pdb`。主程式索引不寫 `sha1`。

- [ ] 寫測試（設計第 26 節「發布指令」）：`check` 每一條規則各一個不合格的例子；`notes` 只抄條列；掃描找到禁用字串時停、輸出資料夾沒有東西；`.config/dotnet-tools.json` 的 `vpk` 和 `Directory.Packages.props` 的 Velopack 版本不同時停；full 套件有 `.pdb` 或超過 60 MB 時停；`Setup.exe` 或 `Portable.zip` 沒產生時停；git 有沒 commit 的改動時停；版本沒有比目前發布的大時停；金鑰的公鑰不在內建清單時什麼都不簽；簽完用 `HostIndex.Read` 和內建清單驗得過；印出的指令有 `--verify-tag --draft`。
- [ ] 跑，Expected: 編譯失敗。
- [ ] 實作，寫 `CHANGELOG.md` 的 0.5.0。
- [ ] 跑 `dotnet run --project src/DeskNotifier.Release -- check`。Expected: 通過。跑 desk-notifier 全部測試，Expected: 全過。
- [ ] Commit：`feat: 發布指令加上 check、host-release 和主程式的 check-published`

### Task 11: GitHub Actions、文件和驗收清單

設計第 18.4、18.5、24、25 節。

**Files:**
- Create: `.github/workflows/release-check.yml`、`CONTRIBUTING.md`、`docs/stage6-installer-acceptance.md`
- Modify: `README.md`、`SECURITY.md`、`docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（設計第 24 節的表）、`docs/superpowers/specs/2026-12-07-inbox-and-trash-design.md` 第 11 節、`docs/superpowers/specs/2026-12-07-plugin-updates-design.md` 第 18 節

- [ ] `release-check.yml`：推 `v*.*.*` 標籤觸發；`permissions: contents: read`；`concurrency` 照 PasswordKeeperExtension；`windows-latest` 和 `macos-latest`、`fail-fast: false`；checkout 和 setup-dotnet 的 commit SHA 照抄 `deskkit/.github/workflows/ci.yml`；從 annotated tag 的訊息讀 `deskkit` 的 commit，checkout 到 `../deskkit`；跑 `check --tag "$GITHUB_REF_NAME"`、`dotnet build`、`dotnet test`。
- [ ] `CONTRIBUTING.md`：「版本號」「發布新版」兩節，內容照設計第 17、18.5 節，格式照 PasswordKeeperExtension 的同名兩節。
- [ ] `README.md`：設計第 24 節「其他文件」列的每一項；`--installto` 只有警告，沒有用法。`SECURITY.md`：主程式索引、第一次安裝的已知限制、解除安裝留下什麼。
- [ ] 主設計和兩份設計照設計第 24 節改。行號先用文字找到位置再改。
- [ ] 驗收清單 `docs/stage6-installer-acceptance.md`：設計第 25 節的每一條，寫成可以照著做的步驟，標明要在另一台電腦做。
- [ ] Commit：`docs: 安裝、更新、解除安裝的說明，發布流程和驗收清單`

### Task 12: 總檢查和打包

- [ ] 三個 repo 全部測試跑一次，結果寫進這份計畫最後面。
- [ ] 安全檢查清單（設計第 21 節）每一條對到程式裡的檢查，寫進這份計畫最後面。
- [ ] 打一次包確認做得出來：`dotnet publish` 到暫存資料夾，`dotnet vpk pack`（設計第 16 節的參數），確認有 `Setup.exe`、`Portable.zip`、full 套件，full 套件不超過 60 MB、沒有 `.pdb`。不執行 `Setup.exe`。記下大小，刪掉暫存資料夾。
- [ ] 整個分支自己審一次（使用者不讓派子 agent），結果和自己做的決定寫在這份計畫最後面。
- [ ] Commit：`docs: 安裝檔子專案的驗證結果`

## 結果

更新日期：2026-12-08。三個 repo 都在 `feature/installer` 分支，都沒有 push。

### 自動測試

| repo | 測試專案 | 結果 |
|---|---|---|
| desk-notifier | Architecture.Tests | 53 個全過 |
| desk-notifier | DeskNotifier.Core.Tests | 1250 個全過，從 PowerShell 跑，權限相關的測試也有跑 |
| desk-notifier | DeskNotifier.App.Tests | 436 個全過 |
| deskkit | 全部 5 個測試專案 | 1165 個，1159 個過，6 個略過 |
| desk-notifier-plugins | Mail2000.Tests、Mattermost.Tests | 464 個全過 |

- desk-notifier 的 Core 和 App 各有 2 個量時間的測試標成 Explicit，平常不跑，驗收第 22-3 條另外跑。
- deskkit 略過的 6 個原本就會略過：4 個是只在 macOS 跑的「其他作業系統不支援」，2 個要建立 symlink 的權限。
- 把 `Directory.Build.props` 的版本暫時改成 0.5.1，App 和 Core 也全過。發布指令升版號後跑測試不會因為寫死的版本號失敗。

### 打包試跑

照設計第 16 節的參數 `dotnet publish`，再 `dotnet vpk pack` 0.5.0，沒有執行 `Setup.exe`，暫存資料夾已經刪掉。

| 檔案 | 大小 |
|---|---|
| `DeskNotifierApp-0.5.0-full.nupkg` | 52,015,053 bytes（49.6 MB），246 個檔，沒有 `.pdb` |
| `DeskNotifierApp-win-Setup.exe` | 59,529,165 bytes（56.8 MB） |
| `DeskNotifierApp-win-Portable.zip` | 52,013,974 bytes（49.6 MB） |

- publish 資料夾裡有 SkiaSharp 和 HarfBuzzSharp 原生檔附的 `.pdb`，`vpk pack` 照預設排除掉了。
- `vpk` 只印「沒有簽章參數」的警告，沒有 `Velopack.dll` 版本不同的警告。
- 第一次打包失敗，原因和修法寫在下面「自己審查」的第 3 條。

### 安全檢查清單（設計第 21 節）

| 攻擊方式 | 程式裡的檢查 |
|---|---|
| 換掉 Release 裡的套件 | `HostDownloads` 照主程式索引的 size 和 SHA-256 下載和比對，`HostUpdateSource` 把同一個 SHA-256 交給 Velopack 再比一次。 |
| 換掉主程式索引 | `HostIndex.Read` 用 `SigningKeys.Trusted` 驗章，發布指令簽完也用同一份清單驗一次。 |
| 拿舊的合法索引騙主程式裝回舊版 | `HostUpdates` 拒絕 serial 比看過的小的索引，版本不比目前新就不建下載工作。 |
| 拿插件索引或測試 repo 的索引冒充 | `SignedIndex.Header` 比對 `source`，`HostReleases.TagOf` 只收 `v` 加三段版本號的 tag。 |
| 刪掉 Release 或一直不發新版 | 設計決定不擋。 |
| 換掉 `Setup.exe` 或 `Portable.zip` | 發布指令把兩個檔案的 SHA-256 寫進 Release 說明，README 教怎麼用 `Get-FileHash` 對。 |
| 別人改掉 portable 資料夾裡的程式 | README 提醒解壓縮到只有自己能寫入的資料夾。 |
| 改 repo 原始碼等維護者打包 | `release-check.yml` 在推標籤後用同一份程式在 Windows 和 macOS 跑測試。 |
| 回傳超大的檔案 | 主程式索引最多 64 KB，套件照索引的 size 卡，size 只能 1 byte 到 300 MB。 |
| 索引裡的檔名想寫到別的資料夾 | `SignedIndex.IsFileName` 只收英文、數字、`.`、`_`、`-`。 |
| 索引的 `notes` 想弄壞畫面 | `HostIndex` 讀 `notes` 時每一行都經過 `DisplayText.Clean`。 |
| `Setup.exe` 載入旁邊的假 DLL | 實驗 E11 確認不會載入，所以 README 不另外寫。 |
| 解除安裝刪到資料 | packId 是 `DeskNotifierApp`，`Program` 在建立任何資料檔之前用 `InstallPlace.Overlaps` 擋下互相包含的位置。 |
| `--installto` 指到已經有東西的資料夾 | 實驗 E12 找不到限制的參數，README 只寫警告。 |
| 公司資訊或帳號出現在公開的 exe | 發布指令掃描打包結果，找 `--forbidden` 清單和這台電腦的帳號名稱、電腦名稱、家目錄。 |
| SmartScreen 擋下沒簽章的程式 | README 有「Windows 擋下來的時候」一節，Release 說明連到那一節。 |

- 解除安裝 hook 只清路徑在安裝資料夾底下的登記，portable 版和解壓縮版的登記留著。測試：`UninstallHookTests.Run_KeepsWhatPointsOutside_LikeAPortableCopy`。
- 設計第 21 節最後要求「請安全檢查的 agent 看一次」，使用者同意後派了 1 個 Sonnet 審查，結果寫在下面「安全審查」。

### 自己審查

使用者規定不派子 agent，整個分支由寫程式的人自己審一次。作者自己審比換一個人審弱。

找到三個要修的問題，每個都先寫出會失敗的測試再修：

1. 備份資料夾改名被防毒軟體擋下。換版本前的備份最後一步把 `backups\.partial` 改名成 `before-<版本>`，防毒軟體剛好在掃複製好的檔案時，改名會被拒絕，整個備份失敗。全部測試一起跑時實際遇過。現在 `DataBackup.MoveWhenFree` 最多等約 3 秒再試。測試：`DataBackupTests.MoveWhenFree_WaitsForAFileThatIsBrieflyInUse`。
2. User-Agent 的測試寫死 `DeskNotifier/0.5.0`。每次升版號，發布指令跑測試就失敗。現在期望值跟著 `PluginManager.HostVersion`。測試：`AppServicesTests.PluginUpdates_AreNotCheckedInTheFirstTwoMinutes`，版本暫改 0.5.1 時先看到失敗。
3. 打包試跑時 `vpk pack` 停下來。`vpk` 打包前會掃 `Main`，找直接呼叫 `VelopackApp.Run()` 的地方。Task 11 為了記開機時間，把 `velopack.Run` 當 delegate 傳給別的函式，`vpk` 就找不到。現在 `Main` 直接呼叫 `velopack.Run()`，前後記時間。測試：`ProgramTests.Main_CallsVelopackAppRunDirectly` 掃描 `Main` 的 IL。

Review Focus 的五條都有測試：

| Review Focus | 測試 |
|---|---|
| 1. 別的索引冒充主程式索引 | `HostIndexTests.Read_RejectsAnIndexSignedForAnotherSource`、`HostIndexTests.Read_NewerFormat_SaysSo` |
| 2. 一直換不上去的新版 | `HostApplyLogTests.ThreeFailures_StopAutomaticApplying_ButNotTheUsers`、`UpdateLaunchTests.ApplyAtStart_StopsAfterThreeFailuresOfTheSameVersion` |
| 3. 解除安裝清到 portable 版的登記 | `UninstallHookTests.Run_KeepsWhatPointsOutside_LikeAPortableCopy` |
| 4. 兩邊的下載清理互相刪檔 | `PluginUpdatesJobTests.Start_NeverTouchesHostDownloads`、`HostDownloadsTests.DeleteUnused_KeepsOnlyTheFilesOfThatIndex_AndNeverTouchesPluginDownloads` |
| 5. 安裝資料夾和資料資料夾互相包含 | `InstallPlaceTests`，`Program` 在建立任何資料檔之前檢查 |

延後不修的小問題：

- `HostUpdateState.HighestSerial` 和存下來的主程式索引不分來源。用 `--host-releases` 指到測試來源、又沒帶 `--data-folder` 時，換回正式來源後，serial 比測試來源小的正式索引會被當成舊的，畫面顯示「已經是最新版」。測試來源已經下載好的版本，下次啟動也照樣會換上去。一般使用者不會用 `--host-releases`。驗收文件已經安排先做正式來源的項目，驗收完也會刪掉資料。
- `InstallPlace.Overlaps` 只用 `Path.GetFullPath` 比路徑，沒有解 junction 和 8.3 短檔名。使用者要自己用 junction 或短檔名把安裝資料夾和資料資料夾疊在一起，檢查才會放行。
- 發布指令最後印出的指令只在路徑有空格時加引號。路徑有 `$`、`;`、`&` 時，貼到 PowerShell 會出錯。路徑是維護者自己給的。

### 安全審查（設計第 21 節）

使用者同意後，派 1 個 Sonnet 只讀程式碼，看主程式索引的檢查、自訂來源、解除安裝 hook 和發布指令，順便看 `DataBackup`、`OtherCopy`。沒有 Critical 或 Important。

| 發現 | 處理 |
|---|---|
| `HighestSerial` 不分來源 | 和自己審查找到的是同一個，延後不修，見上面。 |
| 發布指令在跑測試之前就讀私鑰 | 不改，照設計第 18.3 節的順序。理由寫在下面「自己做的決定」。 |
| 發布指令用 `git`、`dotnet` 這種沒有路徑的名稱啟動外部程式 | 不改。理由寫在下面「自己做的決定」。 |
| `InstallPlace.Overlaps` 沒解 junction 和短檔名 | 延後不修，見上面。 |
| 第 7 步只掃 publish 資料夾，沒掃 `vpk` 加進去的檔案 | 實測一次：照發布指令的參數打包 0.5.0，解開 full 套件和 `Portable.zip`。`vpk` 多出來的 16 個檔案裡都找不到這台電腦的帳號名稱、家目錄、家目錄的短路徑和電腦名稱，UTF-8 和 UTF-16 都找了。搜尋方法先用放了家目錄的檔案確認找得到。不改。 |

審查員看過、沒發現問題的部分：驗章在讀任何欄位之前；`serial` 和版本只往上走；`source` 用 Ordinal 比對；檔名、大小、SHA-256 的限制；`notes` 經過 `DisplayText.Clean`；下載只走 https；解除安裝 hook 只刪安裝資料夾底下的登記；發布指令用 `ArgumentList` 帶參數、私鑰和密碼不進 log；`release-check.yml` 只有讀取權限、沒有 secrets、標籤名稱不放進 `${{ }}`。

### 自己做的決定

每一條的格式是「決定 — 為什麼 — 錯的話代價是什麼」。


- 開工前：Velopack 用 1.2.161，不另找更新的版本 — E1–E12、P1–P5 都用這一版驗過，換版本要重跑實驗 — 錯的話只是少了新版的修正，之後照發布流程升版。
- 開工前：主程式索引不寫 sha1 — 設計第 28 節第 8 條「E2 照預期就拿掉」，E2 結果和預期一樣 — 錯的話 Velopack 拿不到雜湊，但 E2 已證明只給大寫 SHA256 就夠。
- 開工前：主程式索引的 setup、portable 可以沒有，有的話要合格 — 設計沒寫一定要有，主程式也不用它們 — 錯的話只是少一個檢查，發布指令一定會寫。
- 開工前：主程式索引用自己的 HostIndexException，不把 PluginIndexException 改名 — 子專案 3 的程式和測試不動 — 錯的話只是多一個型別。
- 開工前：HostApplyLog 和 HostUpdates 讀寫同一個 host-update.json，但不會同時開：Program 在建立 AppServices 之前用完 HostApplyLog — 錯的話 HostUpdates 讀到的 Apply 紀錄是舊的，下次啟動會再讀。
- Task 2：測試檔放 tests/DeskNotifier.Core.Tests/ 根目錄，不放計畫寫的 Updates/ — 既有的 PluginIndexTests 等都在根目錄 — 錯的話只是位置不同。
- Task 2：HostReason 遇到 HostIndexException(NewerFormat) 回傳整句「這一版沒辦法自動更新，請到 GitHub 下載新版」（UpdateErrors.HostNewerFormat），不是簽章那句 — 設計第 12.5 節說格式比較新要用這一句，HostUpdates 也會單獨處理 — 錯的話只差在 log 和畫面的字。
- Task 2：version 和 from 只收寫成最簡形式的三段（0.5.1，不收 0.05.1）— tag 一定是 v 加 version，兩種寫法會對不上 — 錯的話維護者寫了前導 0 的版本會被拒絕，發布指令產生的不會。
- Task 2：HostInstallException 在 Task 2 就照 Task 4 的簽章建好（含 inner）— HostReason 要用 — 沒有代價。
- Task 3：PluginUpdates 的測試加在 PluginUpdatesJobTests.cs（Start_NeverTouchesHostDownloads），計畫寫的 PluginUpdatesTests.cs 不存在 — 和既有的 Start_DeletesDownloadsThatNoJobOwns 放一起 — 沒有代價。
- Task 3：HostDownloads 多一個 public Folder 屬性；host-downloads 裡已經有的檔案大小或雜湊不對時先刪掉再下載 — Velopack 的 FetchAsync 要能重來 — 錯的話只是多下載一次。
- Task 4：「格式比較新」（NewerFormat）只記在記憶體，不存進 host-update.json；簽章對所以算檢查成功，更新 LastCheckSuccess — 下一次檢查會再看到 — 錯的話重開程式後到下一次檢查前不顯示那一句。
- Task 4：「自動下載新版」關著時，已經有使用者按過的舊版本工作，抓到更新的版本照樣換成新版本繼續做 — 設計第 11.2 節「已經有下載工作，又抓到更新的版本：改成下載最新的」沒有限定自動下載 — 錯的話使用者會多下載一次新版。
- Task 4：下載中又抓到更新的版本，不取消正在做的那一次，做完接著做新版本 — Velopack 準備好舊版後，新版可以用差異版 — 錯的話多下載一個舊版。
- Task 4：IsFirstStartOfNewVersion 在第一次安裝（LastRunVersion 是 null）也是 true — 設計第 11.1 節「和目前的不一樣就是」— 錯的話第一次安裝時多抓一次插件索引。
- Task 5：DataBackup.Create 多一個 FileLog 參數 — 新的備份好了之後舊的刪不掉時要寫 log，不能吞例外 — 沒有代價，Program 本來就能開 FileLog。
- Task 5：備份失敗時馬上刪 .partial（刪不掉寫 log），不等下次啟動 — 最壞的情況有幾百 MB — 錯的話只是多一次刪除。
- Task 5：contents、checkpoints 用 8 個同時複製 — 一個一個複製量到 24.1 秒（超過設計第 13 節的 15 秒），同時 8 個量到 4.9 秒和 6.1 秒（4000 個 90 KB + 25 MB，這台有公司防毒）— 錯的話只是硬碟同時多幾個寫入；不用請使用者決定要不要少備份 contents。
- Task 5：HostApplyLog 多一個 static BackupProblem(Exception)（「資料備份不了：{InstallErrors 的說法}」），RecordStart 遇到已經是目標版本或更新的版本時，不管是不是 InProgress 都清掉紀錄 — 設計第 13 節的句子要有地方產生；使用者用 Setup.exe 手動換到新版時也該清掉 — 沒有代價。
- Task 6：測試放 tests/DeskNotifier.App.Tests/ 根目錄（HostUpdateSourceTests、AppFoldersTests、VelopackParts），不放 Updates/ — 和 Task 2 一樣照既有位置 — 沒有代價。
- Task 6：VelopackLog 建構式收 (dataFolder, TimeProvider)，多一個 Share(FileLog)，不是計畫寫的無參數、固定寫預設資料資料夾 — 帶 --data-folder 試用時 log 才不會寫進平常那一份；AppServices 建好後改用同一個 FileLog，避免兩個 FileLog 同時寫同一個資料夾掉一筆 — 錯的話只是 log 位置不同。
- Task 6：VelopackHost 建構式收 IVelopackLocator，UpdateManager 的來源先放一個空的，Connect(HostUpdates) 才接上 HostUpdateSource — AppServices 要先有安裝元件才能建 HostUpdates，HostUpdateSource 又要用 HostUpdates — 錯的話 Program 忘了 Connect，PrepareAsync 會變成「準備不起來」，有測試的 Task 7 會接。
- Task 6：AppServices 先傳 () => true 當「自動下載新版」，Task 8 加 AppSettings.AutoDownloadHostUpdates 時換掉 — 計畫把設定放在 Task 8，在那之前畫面沒有開關可以關，行為一樣 — 錯的話是 Task 8 忘了換，Task 8 的測試會抓到。
- Task 6：Architecture 測試的套件白名單在 DeskNotifier.App 加 Velopack — 設計「Velopack 只放 DeskNotifier.App」；Core、DeskKit 照樣不准 — 沒有代價。
- Task 6：AppServicesTests 的 UserAgent 從 DeskNotifier/0.4.0 改成 0.5.0 — 計畫要把版本升到 0.5.0，User-Agent 跟著版本 — 沒有代價。
- Task 7：不先放空的 UninstallHook.Run — Task 9 建立並接進 OnBeforeUninstallFastCallback，計畫 Task 9 也寫了「接進」— 沒有代價，Task 9 前解除安裝不清登記，本來就還不能發布。
- Task 7：Program 只在 VelopackLocator.IsCurrentSet 時建 VelopackHost；安裝位置、舊的那一份只在 IsInstalled（含 portable）時檢查；更新另外看 HostUpdatePolicy — 開發版 Run() 會失敗但照常啟動 — 錯的話開發版也會被擋，實測照常打開。
- Task 7：App 多兩個 static 屬性 Host、UpdateLog（和既有的 Folders、OpensWindow 一樣由 Program 設定）；StartServices 建好 AppServices 後 UpdateLog.Share(services.Log)、Host.Connect(services.HostUpdates) — Task 6 的接法 — 沒有代價。
- Task 7：App.RequestUpdate() 做成 static（和 ShowWindowFromAnotherStart 一樣），用 Current.ApplicationLifetime 關程式 — 畫面、常駐圖示都叫得到 — 沒有代價。
- Task 7：按「重新啟動並更新」（路徑 A）失敗時 RecordFailure(counts: false)，和 HostApplyLog 說明的「使用者按的不算」一致；接著 StartAgain 打開的舊版啟動時會照路徑 B 自動再試一次（算一次）— 設計第 13 節說失敗「算一次一般失敗」，這樣按一次剛好算一次 — 錯的話備份失敗時多等一次備份的時間（最壞 6 秒）。
- Task 7：HostApplyLog.RecordStart 沒有紀錄時不寫檔（新增測試 RecordStart_WithNothingRecorded_WritesNothing，先看到失敗）— JsonStore.Update 一定寫檔，第一次安裝時會在 AppServices 之前建立資料資料夾 — 沒有代價。
- Task 7：OtherCopy 用目前程式的名稱找同名程式，讀不到路徑（別的帳號、剛結束）不算；AnyOutside 沒有單元測試，要另一份真的程式，留給驗收第 34 條 — 錯的話舊的那一份還開著時照舊把視窗交給它，不會擋錯。
- Task 7：測試檔照既有位置放 tests/DeskNotifier.App.Tests/ 根目錄 — 同 Task 6 — 沒有代價。
- Task 8：測試放 tests/DeskNotifier.App.Tests/ 根目錄：HostUpdateLookTests、HostUpdateViewTests（SettingsViewTests 的 partial，共用它的小工具）、TrayTests，「更新主程式」放 PluginsViewTests.Updates；沒有另開 SettingsViewModelTests、MainViewModelTests — 這兩個畫面既有的測試都是 headless 畫面測試 — 沒有代價。
- Task 8：ForBanner 回傳 (string Text, string? Button, HostAction Action)?，按鈕可以是 null — 設計第 12.2 節「按了下載並更新之後，和版本區塊第二行同一句和同一個按鈕」，下載中那一列沒有按鈕 — 沒有代價。
- Task 8：「版本」的標題用 TextBlock.subheading、按鈕用沒有 class 的 Button，不是設計第 12.1 節寫的 TextBlock.caption section 和 Button.flat.accent — 同一段也寫「和現有的「匯出和匯入設定」同一個樣式」「和「匯出設定」一樣」，現有的這兩個實際上是 subheading 和沒有 class 的 Button；使用者決定照實作更正設計第 12.1 節 — 沒有代價。
- Task 8：「重新啟動並更新」經過 AppServices.RequestHostUpdate() 的事件，App 收到再呼叫 App.RequestUpdate()，和插件的 RequestRestart 同一個做法 — 測試不會碰到 App 的 static 結束狀態 — 沒有代價。
- Task 8：AppServices 多 OpenHostDownloadPage()，走既有的 OpenInBrowser（只開 https）；HostApplyLog.MaxFailures 改成 public，「版本」區塊用它分「之後會自動再試」和「上次更新沒有完成」— 設計第 12.1、12.5 節 — 沒有代價。
- Task 8：「版本」區塊第二行的按鈕放右邊（Grid 兩欄）；「可以安裝」的插件，「更新主程式」和那行字放在 WrapPanel，字太長時按鈕換到下一行 — 設計「右邊或下面」「旁邊」— 錯的話只是排版。
- Task 8：截圖改用 headless 畫出來（HeadlessApp.SaveLook，artifacts/looks/version-*.png），不開開發版 — 開發版每次都會在登錄檔留 AUMID 和 CLSID；headless 畫的是同一份 XAML，還能多畫「下載中」 — 錯的話是沒看到真的視窗外框，外框不是這次改的。
- Task 8：第 25 節第 27 條寫成自動測試 Version_TextAndProgress_AreReadableInEveryLook：3 種風格 × 2 種明暗 × 4 種主題色，「版本」區塊和橫條每一行字對它底下的顏色、進度條填滿的部分對卡片底色，都至少 4.5（不能按的按鈕除外）；全部通過；把一行字改成 #C8C8C8 時這個測試失敗 — 錯的話是進度條要和軌道比，DeskKit 的軌道是 DeskKitLineBrush。
- Task 9：ToastRegistration 的參數叫 onlyIf，不叫計畫寫的 keepUnless — 意思一樣（回傳 false 兩個都留著），onlyIf 讀起來是「只有…才刪」比較直接 — 錯的話只是名稱不同。
- Task 9：ToastRegistration 收 registry 位置的多載是 public，不是計畫寫的 internal — desk-notifier 的 hook 測試要用測試位置，DeskKit 不能為了 Desk Notifier 開 InternalsVisibleTo — 代價：DeskKit 多一個公開成員。
- Task 9：UninstallHook 直接刪 Run 和 StartupApproved\Run 的值，不呼叫設計寫的 WindowsStartup.Set(false) — WindowsStartup 換位置的建構式是 DeskKit 的 internal，測試換不了位置；而且要先讀 Run 的路徑判斷是不是安裝版的，WindowsStartup 不提供。刪的兩個值和 Set(false) 一樣 — 代價：兩個地方知道這兩個 registry 位置。
- Task 9：UninstallHook.Run(installRoot) 加上 Run(installRoot, name, dataFolder, places, time) 給測試，不是計畫寫的 Run(installRoot, dataFolder) — 名稱和資料資料夾都從預設的 AppFolders 拿，不會對不上 — 錯的話只是簽名不同。
- Task 9：沒有開機啟動（Run 值不存在）時，工作管理員的開關也清掉 — 開關少了 Run 就沒有作用，留著只會在工作管理員多一列 — 錯的話 portable 版之後重新打開開機啟動時，工作管理員的停用記號不見（WindowsStartup.Set(true) 本來就會刪）。
- Task 9：「刪不掉」用名稱超過 255 字的 registry 位置模擬，不改權限 — 使用者規定不能改 registry ACL — 沒有代價。測試位置叫 Software\DeskKitTests-{guid}，不是計畫寫的 DeskKitTests\{guid} — 照 DeskKit 既有測試，跑完整個刪掉 — 沒有代價。
- Task 9：測試檔放 tests/DeskNotifier.App.Tests/ 根目錄，照 Task 2、6 — 沒有代價。
- Task 9：Program 的 hook 用 VelopackLocator.Current.RootAppDir，沒設好時用程式所在資料夾的上一層 — Velopack 文件沒寫 hook 執行時 locator 設好了沒有，安裝版的程式一定在「安裝資料夾\current」— 錯的話兩個都指同一個資料夾，沒有代價；驗收第 20 條會看到。
- Task 9：DeskKit README 的範例另外放 tests/DeskKit.UI.Tests/ReadmeExamples/RemoveToastRegistrationExample.cs（只編譯、不執行），README 抄 #region — ReadmeTests 規定 — 沒有代價。
- Task 10：測試放 tests/DeskNotifier.Core.Tests/ 根目錄（ChangelogTests、HostReleaseCommandsTests），和既有的 ReleaseCommandsTests 一起 — 計畫寫「放在現有發布指令測試的位置」— 沒有代價。
- Task 10：主程式索引不寫 sha1，也不讀 vpk 的 releases.win.json — 照計畫（E2 確認 Velopack 有 SHA256 就不用 sha1），設計第 18.3 節第 10 步寫的抄 sha1 不做 — 錯的話 Velopack 要 sha1 時換不了版本，驗收會看到。
- Task 10：host-release 先檢查版本號和輸出資料夾，再檢查 git — 檢查標籤存不存在要先知道版本號，設計寫的順序是 git 在前 — 沒有代價。
- Task 10：git status --porcelain 把沒追蹤的檔案也算成沒 commit 的改動 — 沒追蹤的 .cs 也會被編進去 — 代價：發布前要先收掉沒追蹤的檔案；.superpowers/ 已經加進 .gitignore。
- Task 10：兩個 repo 都先 git fetch origin main 再比對 — 不 fetch 的話比的是上次抓的 origin/main — 代價：會更新本機的 origin/main 記錄，不動工作目錄。
- Task 10：掃描同時找 UTF-8 和 UTF-16 的寫法，英文字母不分大小寫；錯誤訊息只說是哪一條規則（這台電腦的帳號名稱…、--forbidden 第幾行），不印那個字 — 執行檔裡的字串兩種編碼都有，路徑大小寫常不一樣 — 代價：極少數情況會誤判，要維護者自己看。
- Task 10：Changelog 比 check.js 多擋三件事：每版最多 20 行、每行最多 200 字（主程式索引的上限）、只認得「### 要注意」、每行要用「- 」開頭。標題壞掉時先只報標題，不報順序和最上面一版 — 避免一個錯報三次 — 沒有代價。
- Task 10：上一版的 full 套件先下載到另一個資料夾，再複製進 vpk 的輸出資料夾 — 下載中途的暫存檔不會混進 vpk 的輸出 — 沒有代價。
- Task 10：CHANGELOG.md 0.5.0 的日期先寫 2026-12-08，發布當天要改成發布日 — check 不檢查日期是不是今天 — 代價：忘了改的話版本紀錄日期不對，CONTRIBUTING（Task 11）會寫。
- Task 10：Release 說明連到 README 的「Windows 擋下來的時候」一節，Task 11 的 README 要用這個標題 — 錯的話連結只到 README 開頭。
- Task 10：HostReleaseCommands 多收一個 thisComputer（帳號名稱、電腦名稱、家目錄），Program 傳 Environment 的值 — 測試才換得掉 — 沒有代價。
- Task 11：Program 啟動時在 log 寫「VelopackApp.Run() 花了 N 毫秒」（`UpdateLaunch.LogElapsed`，`Main` 裡照樣直接呼叫 `velopack.Run()`）— 驗收第 36 條要用真的程式量 Run() 的時間，程式原本沒有記錄，驗收量不到；讀 UpdatePendingRestart 照 E10 幾乎不花時間，不另外量 — 代價：每次啟動 log 多一行。
- Task 11：release-check.yml 先重新抓 annotated tag，標籤訊息要有「deskkit <40 碼 commit>」，deskkit 從固定的 https://github.com/Mukula1221/deskkit.git clone — checkout 可能把 annotated tag 換成輕量標籤；網址和 README、FindDeskKit 的說明一致 — 代價：fork 的人要改網址；macOS 那台從沒跑過 desk-notifier 的測試，第一次推標籤才知道過不過。
- Task 11：README 不寫「存到空的資料夾再點 Setup.exe」 — 設計第 21 節說 E11 沒過才寫，E11 過了 — 沒有代價。
- Task 11：README「移除 portable 版」的 PowerShell 清四處（和 hook 一樣），另外寫「同一台還有安裝版就跳過，改成打開安裝版一次」— 設計要求範圍和 hook 一樣；不加說明的話會關掉安裝版的開機啟動 — 代價：使用者多讀一段。
- Task 11：主設計第 476 行拆成兩條：Windows【已決定】加 SignPath，macOS 維持【提案】— 設計第 24 節只說 Windows 的部分改成已決定 — 沒有代價。
- Task 11：驗收的測試環境用 desk-notifier 的複本推到 desk-notifier-test 發布 — host-release 要求 main、乾淨、和 origin 一樣，改版本號一定要 commit，不能在正式 repo 做 — 代價：驗收前多一步 clone。
- Task 11：驗收第 16 項照設計用插件索引，但主程式在 tag 格式就擋下（release-N 不是 v 開頭），文件寫明 source 不同由 HostIndexTests 檢查；第 17 項用 pwsh 重新簽（這台實測過 ImportFromEncryptedPem 和 IeeeP1363 簽章可以在 PowerShell 7.7 呼叫）；第 18、19 項的做法標【未驗證】；第 22-3 項改在維護者電腦跑 Measure_TheWorstCase（驗收的電腦沒有 SDK）— 都是為了讓每一條照著做得出來 — 代價：第 16 項沒有在真的環境驗 source。
- 安全審查：發布指令照設計第 18.3 節，先讀私鑰再跑測試，不照審查建議改到測試之後 — 測試和編譯時跑的程式和維護者同一個身分，本來就能讀加密的金鑰檔、記下下次輸入的密碼，晚一點讀私鑰擋不住；先讀私鑰，密碼打錯時不用先等幾分鐘的測試 — 錯的話：某個 NuGet 套件被換成惡意的，可以在發布時從記憶體拿到解開的私鑰。
- 安全審查：發布指令用沒有路徑的 `git`、`dotnet` 啟動外部程式，不改成絕對路徑 — 照 Windows `CreateProcess` 的文件，會先找程式自己的資料夾和目前資料夾（沒實測）；能在那裡放假的 `git.exe` 的人，也能改 repo 裡的 `.csproj`，讓 `dotnet test` 跑他的程式，兩者要的權限一樣 — 錯的話：維護者在被放了假 `git.exe` 的資料夾執行發布指令，會跑到假的程式。
