# 插件更新與可以安裝：實作計畫

> **For agentic workers:** 用 superpowers:executing-plans 在主對話一個任務一個任務做。步驟用 `- [ ]` 追蹤。

**目標：** 「插件」畫面直接從 GitHub 更新和安裝插件，下載的東西要對得上維護者簽過章的插件索引。主程式升到 0.4.0。

**做法：** DeskKit.Core 加通用的下載和驗章。DeskNotifier.Core 加插件索引、檢查排程、下載工作和插件異動鎖，裝的時候交給現有的 `PluginInstaller.Stage`。App 加畫面，PluginPack 加 `keygen`、`release`、`check-published`。

**技術：** .NET 10 內建的 `HttpClient`、`SHA256`、`ECDsa`（P-256、IEEE P1363），Avalonia 12，xUnit v3。

**設計：** `docs/superpowers/specs/2026-12-07-plugin-updates-design.md`（下面叫「設計」）。設計的表格和文字照寫，計畫只寫設計留給實作的決定。

使用者 2026-12-08 說「沒有遇到真的非得要我確認的部分就不要停下來」。設計第 25 節的提案和協調者決定照寫的做。

## 分支

| repo | 分支 | 起點 |
|---|---|---|
| deskkit | `feature/plugin-updates` | `feature/modern-look-2` |
| desk-notifier | `feature/plugin-updates` | `feature/modern-look-2` |
| desk-notifier-plugins | `feature/plugin-updates` | `feature/message-content` |

## 全域限制

- `DeskKit.Core` 不加任何套件。整個子專案不加第三方套件（設計第 5 節）。
- DeskKit 的時間一律透過 `TimeProvider`。逾時用 `new CancellationTokenSource(TimeSpan, TimeProvider)`。
- 啟動流程 `Prepare` → `LoadAll` → `Commit` 中間不加網路動作。第一次檢查在啟動後 2 分鐘。
- 不搶焦點：背景檢查、自動續傳、失敗都不跳視窗或系統通知。
- 程式、文件、插件索引不能有公司名稱、內部主機和帳號。
- 給使用者看的字照設計第 8.3、8.4、8.5 節，一字不改。
- 插件索引上限 256 KB，簽章 1 KB，插件檔照 `size`（1 到 100 MB）。轉址最多 5 次，只走 https。
- 逾時：插件索引整次 30 秒；插件檔整次 5 分鐘，30 秒沒資料就停。

## 這次替設計決定的事

- **公鑰清單一開始是空的。** 私鑰要由維護者自己跑 `keygen` 產生並設密碼，不能由我產生。清單空的時候主程式不接受任何插件索引，畫面只會顯示「檢查更新失敗：下載的資料沒有正確的簽章，沒有使用」。這件事寫進驗收文件的「上線前」步驟。
- **`OWNER` 填 `Mukula1221`。** DeskKit 的 README 已經用 `github.com/Mukula1221/deskkit`，repo 名稱照設計的 `desk-notifier-plugins`。推上 GitHub 時名字不同再改 `PluginReleases.Default`。
- **ETag 存在 `.part` 旁邊的 `{檔名}.part.etag`。**
- **向上箭頭**：`M8 13V3 M4 7l4-4 4 4`，16×16、線寬和狀態圖示一樣，主題色。

## 檔案

| 檔案 | 負責 |
|---|---|
| deskkit `src/DeskKit.Core/Updates/SignatureCheck.cs` | 驗 ECDSA P-256 簽章，一組信任的公鑰有一把對就算對 |
| deskkit `src/DeskKit.Core/Updates/Downloader.cs` | 只走 https 的下載：轉址、大小上限、逾時、續傳、SHA-256 |
| deskkit `src/DeskKit.Core/Updates/DownloadException.cs` | 下載失敗的例外和失敗的分類 |
| desk-notifier `src/DeskNotifier.Core/Updates/SigningKeys.cs` | 內建的信任公鑰清單 |
| desk-notifier `src/DeskNotifier.Core/Updates/PluginReleases.cs` | 組插件索引、簽章、插件檔的網址 |
| desk-notifier `src/DeskNotifier.Core/Updates/PluginIndex.cs` | 讀插件索引、驗章、檢查每個欄位 |
| desk-notifier `src/DeskNotifier.Core/Updates/PluginUpdateState.cs` | `plugin-updates.json` 的內容 |
| desk-notifier `src/DeskNotifier.Core/Updates/PluginUpdates.cs` | 檢查排程、存插件索引、算哪些插件可以更新或安裝 |
| desk-notifier `src/DeskNotifier.Core/Updates/PluginUpdates.Jobs.cs` | 下載工作、3 次規則、交給 `Stage` |
| desk-notifier `src/DeskNotifier.Core/Updates/UpdateErrors.cs` | 把失敗翻成設計第 8.5 節的原因 |
| desk-notifier `src/DeskNotifier.Core/Plugins/PluginChangeLock.cs` | 同一時間只有一件事在改已安裝的插件 |
| desk-notifier `src/DeskNotifier.PluginPack/Release*.cs` | `keygen`、`release`、`check-published` |
| desk-notifier `src/DeskNotifier.App/ViewModels/AvailablePluginViewModel.cs` | 「可以安裝」插件的右欄 |

## Review Focus

1. 下載工作進行中使用者移除同一個插件：插件不能被裝回來，`downloads` 不留檔（Task 6 的測試）。
2. 插件索引的 `serial` 一樣但內容不一樣：不用，只寫 log（Task 4 的測試）。
3. 電腦時間往回調，存的時間比現在晚：當成現在，不會永遠不檢查（Task 5 的測試）。
4. `downloads` 資料夾有沒有工作對應的舊檔：啟動時刪掉（Task 6 的測試）。
5. 插件索引的檔名有 `..\` 或 `/`：拒絕，不會寫到 `downloads` 外面（Task 4 的測試）。

---

### Task 1：DeskKit 驗章（設計第 11、17、23 節）

**檔案：** 建 `src/DeskKit.Core/Updates/SignatureCheck.cs`，測試 `tests/DeskKit.Core.Tests/SignatureCheckTests.cs`。

**介面：**
- `public static class SignatureCheck`
- `public static bool IsValid(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, IEnumerable<ReadOnlyMemory<byte>> trustedKeys)`：`trustedKeys` 是 SubjectPublicKeyInfo DER。不是 P-256 或讀不了的公鑰略過。簽章不是 64 bytes 回 false。

- [ ] 測試：對的簽章過；資料改一 byte、簽章改一 byte、別的鑰匙簽的、P-384 公鑰都不過；兩把信任的鑰匙用第二把簽的過；空清單不過。
- [ ] 實作，跑 `dotnet test tests/DeskKit.Core.Tests --filter-class "*SignatureCheckTests"` 全過。
- [ ] commit。

### Task 2：DeskKit 下載（設計第 12、17、23 節）

**檔案：** 建 `src/DeskKit.Core/Updates/Downloader.cs`、`DownloadException.cs`，測試 `tests/DeskKit.Core.Tests/DownloaderTests.cs`。改 `src/DeskKit.Core/README.md`、`CHANGELOG.md`。

**介面：**
- `public enum DownloadFailure { Network, Http, Certificate, TooLarge, HashMismatch, UnsafeAddress }`
- `public enum NetworkProblem { Unreachable, TimedOut, Stalled }`
- `public sealed class DownloadException : Exception`：`Failure`、`int? StatusCode`、`NetworkProblem? Network`。
- `public sealed class Downloader : IDisposable`
  - `public Downloader(TimeProvider time, string userAgent, HttpMessageHandler? handler = null)`：沒給 handler 時建 `SocketsHttpHandler { AllowAutoRedirect = false }`。給了 handler 的人要自己關掉自動轉址。
  - `public TimeSpan StallTimeout { get; init; } = 30 秒`
  - `public Task<byte[]> GetBytesAsync(Uri address, int maxBytes, TimeSpan timeout, CancellationToken cancel = default)`
  - `public Task DownloadFileAsync(Uri address, string path, long size, ReadOnlyMemory<byte> sha256, TimeSpan timeout, IProgress<long>? progress = null, CancellationToken cancel = default)`：寫到 `{path}.part`，對了才改名成 `path`。
- 取消丟 `OperationCanceledException`，不包成 `DownloadException`。

- [ ] 測試（假的 `HttpMessageHandler`、`FakeTimeProvider`）：設計第 23 節「DeskKit 的下載」每一條。另外：憑證錯誤（`HttpRequestException` 內層是 `AuthenticationException`）丟 `Certificate`；`GetBytesAsync` 超過 `maxBytes` 丟 `TooLarge`；User-Agent 有送出去。
- [ ] 實作。HTTP 4xx、5xx 丟 `Http` 附狀態碼。連不上、整次逾時、沒有進度都丟 `Network`。
- [ ] README 加用法，CHANGELOG 加一條。
- [ ] 跑 deskkit 全測，commit。

### Task 3：插件異動鎖和本機錯誤訊息改字（設計第 8.6、13 節）

**檔案：** 建 `src/DeskNotifier.Core/Plugins/PluginChangeLock.cs`。改 `PluginRemover.cs`、`SettingsTransfer`（套用匯入的那一段）、`PluginsViewModel.InstallAsync`（`Stage` 那一段）、`AppServices`（建立並傳進去）。第 8.6 節三句字和四處註解、`PluginInfo.cs` 註解。`PluginPackage.NeedsNewerHost` 改 `public const`。

**介面：**
- `public sealed class PluginChangeLock`：`public Task<IDisposable> EnterAsync(CancellationToken cancel = default)`。
- `AppServices.ChangeLock`。
- `PluginRemover` 建構式多收 `PluginChangeLock`。移除時在鎖裡面呼叫 `Action<string>? Removing`（Task 6 用來拿掉下載工作）。

- [ ] 測試：拿著鎖時 `RemoveAsync` 和匯入套用都等到放開才動手；三句改過的字（照設計第 8.6 節表的「改成」）。
- [ ] 實作，Core 和 App 全測，commit。

### Task 4：插件索引（設計第 10、11、14 節）

**檔案：** 建 `SigningKeys.cs`、`PluginReleases.cs`、`PluginIndex.cs`，測試 `tests/DeskNotifier.Core.Tests/PluginIndexTests.cs`。

**介面：**
- `public static class SigningKeys { public static IReadOnlyList<ReadOnlyMemory<byte>> Trusted { get; } }`：一開始是空的清單，註解寫維護者怎麼用 `keygen` 加。
- `public static class PluginReleases`：`Default`（`https://github.com/Mukula1221/desk-notifier-plugins/releases`）、`IndexAddress(Uri source)`、`SignatureAddress(Uri source, string tag)`、`FileAddress(Uri source, string tag, string file)`。
- `public sealed record IndexedPlugin(string Id, string Name, string Description, string? Icon, string? AccentColor, Version Version, Version MinimumHostVersion, string? Notes, string File, long Size, string Sha256)`
- `public sealed record PluginIndex(int Format, Uri Source, long Serial, string Tag, IReadOnlyList<IndexedPlugin> Plugins)`
  - `public static PluginIndex Read(byte[] json, byte[] signature, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys)`：先驗章才讀 JSON。
- `public enum IndexProblem { BadSignature, NewerFormat }`，`public sealed class PluginIndexException(IndexProblem problem, string detail) : Exception`。
- 名稱、說明、`notes` 經過 `DisplayText.Clean`，長度照現有插件名稱和說明的上限，`notes` 200 字。

- [ ] 測試：設計第 10 節表每個欄位各一個不合格的例子都丟 `BadSignature`（格式不對歸這一類）；認不得的欄位略過；`format` 2 丟 `NewerFormat`；`source` 不同、`tag` 不是 `release-{serial}`、超過 200 筆、識別碼重複、檔名有 `..`、`/`、`\`、超過 256 KB 都拒絕；簽章超過 1 KB 拒絕。
- [ ] 實作，commit。

### Task 5：檢查和排程（設計第 9、14 節）

**檔案：** 建 `PluginUpdateState.cs`、`PluginUpdates.cs`、`UpdateErrors.cs`，測試 `PluginUpdatesCheckTests.cs`。

**介面：**
- `public sealed record PluginUpdateState`：`long HighestSerial`、`DateTimeOffset? LastCheckAttempt`、`DateTimeOffset? LastCheckSuccess`、`IReadOnlyList<DownloadJob> Jobs`、`IReadOnlyList<FailedVersion> FailedVersions`。
- `public enum JobKind { Update, Install }`
- `public sealed record DownloadJob(string Id, JobKind Kind, Version Version, string Tag, string File, long Size, string Sha256, int Failures, string? Problem)`
- `public sealed record FailedVersion(string Id, Version Version, string Reason)`
- `public sealed class PluginUpdates : IDisposable`
  - `public PluginUpdates(string dataFolder, Uri source, IEnumerable<ReadOnlyMemory<byte>> keys, Version hostVersion, Downloader downloader, PluginInstaller installer, PluginChangeLock changeLock, FileLog log, TimeProvider time)`
  - `public PluginIndex? Index`、`public bool IsChecking`、`public string? CheckProblem`、`public bool FoundNothing`（按「檢查更新」而且沒有新版）、`public event Action? Changed`。
  - `public void Start()`：讀存下來的插件索引並重新驗章；建 timer，2 分鐘後第一次，之後每小時看一次「距離上次嘗試超過 24 小時」。
  - `public Task CheckAsync(bool byUser)`：同一時間只抓一次，第二個呼叫等第一個的結果。
  - `public void PageOpened()`：上次嘗試超過 10 分鐘就抓。`public void ClearFoundNothing()`。
  - `public void CameBack()`：上次成功超過 24 小時就抓，並自動接著做下載工作（Task 6）。
- `public static class UpdateErrors`：`public static string Reason(Exception error)`，照設計第 8.5 節的表；`public static bool IsNetwork(Exception error)`。

- [ ] 測試（`FakeTimeProvider`）：設計第 9 節表每一列；時間往回調；同時要求兩次只抓一次；`serial` 變小不用、一樣但內容不同不用、都寫 log；存檔後重開重新驗章；壞掉的 `plugin-updates.json` 靠存下來的插件索引保住最大 `serial`；檢查失敗時 `Index` 還是上次的；第 8.5 節每一列的原因文字。
- [ ] 實作，commit。

### Task 6：可以更新、可以安裝、下載工作（設計第 8.3、8.4、13 節）

**檔案：** 建 `PluginUpdates.Jobs.cs`，改 `PluginUpdates.cs`、`PluginCandidate.cs`（`CandidateResult` 加 `string? Reason = null`）、`PluginManager.LoadAll`（填 `Reason`）、`PluginInstaller`（加 `public IReadOnlyList<InstalledPlugin> Installed`）。測試 `PluginUpdatesOfferTests.cs`、`PluginUpdatesJobTests.cs`。

**介面：**
- `public enum OfferState { Available, NeedsNewerHost, Waiting, Downloading, Installing, Failed, StoppedRetrying, LoadFailed }`
- `public sealed record PluginOffer(IndexedPlugin Latest, JobKind Kind, Version? Current, OfferState State, string? Problem, int? Percent)`：`Problem` 是原因，畫面自己接「更新沒有完成：」這些字。
- `PluginUpdates`：
  - `public IReadOnlyList<PluginOffer> Offers()`：已安裝的照設計第 8.3 節「哪些插件會出現更新」，可以安裝的照第 8.4 節。從 `PluginInstaller.Installed` 算，資料夾名稱不是 32 個十六進位字的不算從插件檔裝的。
  - `public int UpdateCount`：設計第 8.1 節要算的那些。
  - `public void Download(string id)`：第一次按「更新」「安裝」和「再試一次」都呼叫這個。
  - `public void RecordLoadResults(IReadOnlyList<CandidateResult> results)`：設計第 13 節「新版載入失敗之後」。
  - `public void Forget(string id)`：在插件異動鎖裡面呼叫，拿掉工作、刪 `.part`、拿掉載入失敗的紀錄。
- 進度最多每 100 毫秒觸發一次 `Changed`。

- [ ] 測試：第 8.3 節「哪些插件會出現更新」每一列；第 13 節七個步驟每一步失敗現在用的那一份沒動到；插件索引換版本、拿掉插件、同版不同雜湊；「連續失敗 3 次」表每一列；「中斷之後」表每一列；載入失敗紀錄的四種情況和五種拿掉的情況；移除後同一個插件不再 `Stage`；啟動時刪掉沒有工作對應的下載檔。
- [ ] 實作，commit。

### Task 7：主程式接起來（設計第 8.1、16 節的 `--plugin-releases`）

**檔案：** 改 `AppServices.cs`（建 `Downloader`、`Updates`，`Start` 裡 `Commit` 之後呼叫 `RecordLoadResults` 和 `Updates.Start()`，`OnCameBack` 呼叫 `Updates.CameBack()`，`DisposeAsync` 收掉）、`AppFolders.cs`（`--plugin-releases <https 網址>`，`AppFolders.PluginReleases`）、`MainViewModel.cs`（`PluginsNav.Count = Updates.UpdateCount`）。`Directory.Build.props` 版本 0.4.0。User-Agent `DeskNotifier/0.4.0`。

- [ ] 測試：`--plugin-releases` 只收 https；啟動後 2 分鐘內沒有任何請求；左側選單「插件」的數字跟著 `UpdateCount`。
- [ ] 實作，App 全測，commit。

### Task 8：「插件」畫面（設計第 8.2、8.3、8.4 節）

**檔案：** 改 `PluginsViewModel.cs`、`PluginDetailViewModel.cs`、`PluginsView.axaml`，建 `AvailablePluginViewModel.cs`。測試 `PluginsViewTests.Updates.cs`。

**介面：**
- `PluginItemViewModel` 加 `internal PluginItemViewModel(PluginsViewModel page, PluginOffer offer)`、`public bool HasUpdate`、`public string? UpdateTip`（「有新版 0.2.0」）。
- `PluginsViewModel`：`public ObservableCollection<PluginItemViewModel> Available`、`public bool HasAvailable`、`public ICommand CheckCommand`（`[RelayCommand]` 的 `CheckAsync`）、`public string? CheckText`、`public bool IsChecking`。`HasPlugins` 改成已安裝或可以安裝有任何一個。
- `PluginDetailViewModel`：`public bool ShowsUpdate`、`public string? UpdateText`、`public string? UpdateNotes`、`public string? UpdateButtonText`（「更新」或「再試一次」，沒有按鈕是 null）、`public bool CanUpdate`、`public string? UpdateButtonTip`（「正在更新」）、`[RelayCommand] Update`。有「0.2.0 裝不上去」時藏起原本的紅字。
- `AvailablePluginViewModel`：`Name`、`Icon`、`VersionText`（「版本 0.2.0」）、`Description`、`ButtonText`（「安裝」或「再試一次」，不顯示是 null）、`CanInstall`、`ButtonTip`（「正在安裝」）、`StatusText`、`[RelayCommand] Install`。
- 打開「插件」畫面呼叫 `Updates.PageOpened()`，離開呼叫 `ClearFoundNothing()`。

- [ ] 測試：設計第 8.3、8.4 節兩張表每個狀態的文字和按鈕；左欄的箭頭和 tooltip；「可以安裝」依名稱排序、沒有就不顯示標題；一個都沒裝但有「可以安裝」時顯示兩欄、預設選第一個；換到「可以安裝」的插件時有沒存的修改要先問；只用鍵盤選到「可以安裝」、按「安裝」「更新」「再試一次」「檢查更新」；每一種外觀新加的文字和箭頭看得清楚（截圖 `plugins-update-*.png`）。
- [ ] 實作，App 全測，看截圖，commit。

### Task 9：發布指令（設計第 11、16 節）

**檔案：** 建 `src/DeskNotifier.PluginPack/ReleaseCommands.cs`、`ReleaseKey.cs`，改 `Program.cs`。測試 `tests/DeskNotifier.Core.Tests/ReleaseCommandsTests.cs`。

**介面：**
- `internal static class ReleaseKey`：`Create(string path, string password)`、`Load(string path, string password)`、`IsInsideRepository(string path)`。PBKDF2 SHA-256 600000 次、AES-256-CBC。
- `internal sealed class ReleaseCommands(Downloader downloader, TextWriter output)`：`KeygenAsync`、`ReleaseAsync(ReleaseOptions)`、`CheckPublishedAsync(Uri source, long expect)`。密碼由 `Program.cs` 用不回顯的方式讀 console，不收參數和環境變數。
- `ReleaseOptions(string PluginsRepo, string KeyPath, string Output, Uri Source, bool First, IReadOnlyList<string> Drop)`。
- 插件版本變大時 `notes` 從 `src/{插件}/CHANGELOG.md` 的 `## {版本}` 下一行抄。

- [ ] 測試：設計第 23 節「發布指令」每一條；`keygen` 不蓋掉已有的檔案；簽完用 `SigningKeys` 同一段驗章程式驗得過（測試用自己的鑰匙，透過參數給 `trustedKeys`）。
- [ ] 實作，commit。

### Task 10：插件 repo 的版本號（設計第 15 節）

**檔案：** `Directory.Build.props` 拿掉 `<Version>`；`src/Mail2000/Mail2000.csproj`、`src/Mattermost/Mattermost.csproj` 各寫 `<Version>0.3.0</Version>`；建 `src/Shared/OwnVersion.cs`（`internal static Version Of(Type type)`，取前三段），兩個插件用它；各加 `CHANGELOG.md`；測試 `Info.Version` 等於 `.csproj` 的版本、不是 `1.0.0`、只有三段。`README.md` 和 `docs/writing-plugins.md`（desk-notifier）的「打包」照設計第 21 節改。

- [ ] 測試，實作，plugins 全測，commit。

### Task 11：文件和驗收（設計第 21、22 節）

- 主設計照第 21 節的表改。收件夾設計第 7、12 節那兩處。`SECURITY.md` 補插件索引的簽章和公鑰放在哪裡。
- 建 `docs/stage5-plugin-updates-acceptance.md`：設計第 22 節的 20 條，加上「上線前」：`keygen`、把公鑰貼進 `SigningKeys`、推上 GitHub、第一次 `release --first`。
- 全部 repo 全測，跑安全檢查清單（設計第 20 節）一遍，結果寫在這份計畫最後面。commit。

## 做完的結果

2026-12-08 做完 Task 1 到 11。驗收步驟在 `docs/stage5-plugin-updates-acceptance.md`，還沒驗收。

### 測試

| repo | 測試專案 | 結果 |
|---|---|---|
| deskkit | DeskKit.Core.Tests | 472 個，全過，2 個略過 |
| deskkit | DeskKit.Forms.Tests | 79 個，全過 |
| deskkit | DeskKit.Platform.Tests | 110 個，全過，4 個略過 |
| deskkit | DeskKit.UI.Tests | 359 個，全過 |
| deskkit | Architecture.Tests | 134 個，全過 |
| desk-notifier | DeskNotifier.Core.Tests | 1052 個，全過，5 個略過 |
| desk-notifier | DeskNotifier.App.Tests | 333 個，全過，2 個只在手動時跑 |
| desk-notifier | Architecture.Tests | 53 個，全過 |
| desk-notifier-plugins | Mattermost.Tests | 293 個，全過 |
| desk-notifier-plugins | Mail2000.Tests | 143 個，全過 |

### 安全檢查清單（設計第 20 節）

每一條都對到程式裡的檢查。

| 攻擊方式 | 程式裡怎麼擋 |
|---|---|
| 換掉插件檔 | `Downloader` 下載時算 SHA-256 和大小，對不上丟 `HashMismatch`，`PluginPackage.Read` 不會執行 |
| 換掉插件索引 | `PluginIndex.Read` 用 `SigningKeys` 驗章，失敗時 `PluginUpdates` 繼續用存下來的那一份 |
| 拿舊的插件索引 | `PluginUpdates` 比對 `HighestSerial`，比較小的不用，記一行 log。`CanUpdate` 只接受比現在新的版本 |
| 冒充來源 | `PluginIndex.Parse` 要求 `source` 和主程式用的網址一模一樣 |
| A 版插件索引配 B 版插件檔 | 下載後比對 SHA-256，再比對插件檔說明檔裡的識別碼和版本 |
| 超大的檔案 | 插件索引最多 256 KB，插件檔照插件索引的 `size` 卡上限，`PluginPackage` 另有 100 MB 上限 |
| 竊聽或冒充主機 | `Downloader` 只走 https，自己跟轉址，每一次都要是 https，最多 5 次 |
| 插件索引的字串 | 名稱、說明、`notes` 經過 `DisplayText.Clean` |
| 插件索引的檔名 | 只接受 `^[A-Za-z0-9_-][A-Za-z0-9._-]*\.dnplugin\z`，寫在 `downloads` 資料夾裡 |
| 同識別碼的插件 | 「更新」換成插件索引裡、有簽章保護的版本 |
| 私鑰外流 | `ReleaseKey` 拒絕 git repo 裡的金鑰檔，金鑰用密碼加密，密碼只從主控台讀 |

log 只記網址、狀態碼、大小、比對結果和 serial，不記下載到的內容。

設計第 20 節要的「請安全檢查的 agent 看一次驗章和下載的程式」還沒做，這次只有作者自己對過一遍。

### 做的時候另外修的

- 兩個在硬碟上建插件資料夾的測試改用 U+200B，不再建含 U+202E 的檔名，因為資安軟體會把這種檔名當成攻擊。
- 測試建的 `PluginRuns` 在所有測試做完時刪掉。
- 主程式關閉時，等插件更新的背景檢查和下載收尾。
