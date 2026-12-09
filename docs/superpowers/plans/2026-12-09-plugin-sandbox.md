# 插件獨立程序與沙箱 實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 每個插件改在自己的插件執行程式裡跑，Windows 上關進那個插件專用的 AppContainer 和 job，擋住惡意插件讀密碼、讀檔和開程式。

**Architecture:** 主程式這邊用 `RemotePlugin` 扮演插件，主程式其他部分照舊呼叫 `INotifierPlugin`。`RemotePlugin` 透過 `IPluginProcessLauncher` 開插件執行程式 `DeskNotifier.PluginHost`，兩邊用 named pipe 傳 JSON 訊息（`DeskNotifier.PluginProtocol`）。Windows 的 `SandboxedPluginLauncher` 用 deskkit 新的 `AppContainerSandbox` 開程式，測試用 `InProcessPluginLauncher` 在同一個程式裡跑插件執行程式的邏輯。

**Tech Stack:** .NET 10、System.Text.Json、System.IO.Pipes、Windows API（userenv、kernel32、advapi32）、xUnit v3、Avalonia 12 headless 測試。

**Spec:** [docs/superpowers/specs/2026-12-09-plugin-sandbox-design.md](../specs/2026-12-09-plugin-sandbox-design.md)。前提實驗：[docs/plugin-sandbox-probe.md](../../plugin-sandbox-probe.md)，實驗程式 `probe/SandboxProbe`（`Native.cs`、`SandboxLauncher.cs`、`ChildChecks.cs` 可以照著改寫）。

## Global Constraints

- 分支：deskkit 從 `main` 開 `feature/plugin-sandbox`。desk-notifier 從 `feature/plugin-sandbox-probe` 開 `feature/plugin-sandbox`。照 superpowers 流程每個任務 commit 自己改到的檔案，列出檔名，不用 `git add -A`，不 push。git 指令加 `-c safe.directory=*`，身分用 Mukula1221。
- Windows 10 22H2 以上、Windows 11，一般帳號，不能需要系統管理員權限。
- 插件 SDK（`DeskNotifier.PluginSdk`）的約定不能改。現有插件不用改、不用重新編譯。
- `IPluginContext` 的每個成員都要馬上返回，不能等主程式回答。
- `DeskNotifier.PluginProtocol` 只能用 `DeskNotifier.PluginSdk`、`DeskKit.Forms`。`DeskNotifier.PluginHost` 只能用 `DeskNotifier.PluginProtocol`、`DeskNotifier.PluginSdk`、`DeskKit.Core`、`DeskKit.Forms`，不裝套件。`DeskNotifier.Core` 不能用 `DeskKit.Platform`。
- 一則訊息最大 4 MB（`4 * 1024 * 1024` bytes）。插件執行程式送新通知前，內文截到 100,000 字。
- 停止：取消之後等 10 秒，插件執行程式還沒回「完成」就結束它。插件執行程式開起來之後 10 秒內沒有連上 pipe 或沒有送出介紹，就結束它。
- job：關掉 job 時結束裡面的程式、只准一個程式、沒處理的例外直接結束、記憶體上限 512 MB。
- 網路權限只給 internetClient。privateNetworkClientServer 等公司主機測試結果再決定（設計第 11 節），先不給。
- 每個插件一個 AppContainer，名稱 `{InstanceName}.Plugin.{SHA-256(插件鍵) 的前 16 個小寫十六進位字}`。插件鍵是識別碼，手動放的資料夾還沒有識別碼時用資料夾名稱。
- 開插件執行程式時，`TEMP` 和 `TMP` 指到 AppContainer 自己的資料夾。
- named pipe 名稱每次隨機，權限只開放給目前的使用者和那個插件的 AppContainer，只准一個連線，主程式要是第一個建立這個名稱的。
- 沙箱開不起來時插件不執行，狀態文字一字不差：
  - 「這台電腦不允許建立沙箱，插件沒有啟動。」
  - 「沒辦法讓沙箱讀取插件資料夾，插件沒有啟動。」
  - 「插件沒辦法在沙箱裡啟動。」
- 開發者選項：開關文字「允許從檔案安裝沒有簽章的插件」，放在「設定」最下面自成一區「開發者」，預設關，不匯出也不被匯入改掉。打開前的確認文字：「沒有簽章的插件沒辦法確認是誰做的。它會在沙箱裡執行，但還是拿得到你在那個插件填的帳號密碼。只在測試自己寫的插件時打開。」
- 測試建立的 AppContainer、檔案、認證管理員項目、登錄機碼，跑完都要刪掉。測試的 AppContainer 名稱用 `DeskKit.Test.` 或測試用的 InstanceName 開頭，不能碰真的 `DeskNotifier` 的登錄、AUMID、開機啟動。不建含 U+202E 這類偽裝字元的檔名。
- 註解照使用者的規則：繁體中文，只寫為什麼、反直覺的處理、陷阱。

## Review Focus

1. **啟動時有好幾個插件。** `LoadAll` 在畫面執行緒同步等介紹。每個插件各花半秒到一秒的話，三個插件依序等就是好幾秒。要同時開所有插件執行程式再一起等。測試：Task 8 的 `LoadAll_StartsAllHostsBeforeWaiting`。
2. **插件執行程式在執行中因為超過記憶體上限被 Windows 結束。** 主程式要把這一次執行算成「當掉」，照現有規則重試，不能有等不到回答而卡住的要求。測試：Task 6 的 `HostExits_DuringRun_RunFails_AndPendingCallsFail`。
3. **主程式更新後換了新的程式資料夾。** 新資料夾沒有開放給 AppContainer，插件執行程式會開不起來。要每次開之前檢查、少了才補。測試：Task 2 的 `AllowRead_Twice_AddsOneRule` 和 Task 7 的 `Start_GrantsAppFolderAndPluginFolder`。
4. **插件在取消之後、或執行結束之後還呼叫 `Publish` 這類方法。** 要安靜地忽略，不能丟例外，也不能送到主程式之後被套到下一次執行。測試：Task 5 的 `Run_CallsAfterEnd_SendNothing` 和 Task 6 的 `Report_ForFinishedRun_IsIgnored`。
5. **同一台電腦同時有正式版和開發用的 Desk Notifier。** 兩邊的 AppContainer 名稱要分開，啟動時清理用不到的 AppContainer 不能刪到另一邊的。測試：Task 7 的 `ContainerName_DependsOnInstanceName` 和 `ForgetExcept_OnlyDeletesOwnRecords`。

## 跟設計不一樣的地方

以下幾點計畫的做法和設計寫的不同，使用者看過計畫才開始實作。

1. **停用卡住的插件時，由誰結束插件執行程式。**
   - 設計第 9 節的表寫要改 `PluginRunner.cs`（執行一個插件、停止時等 10 秒的類別）。
   - 計畫改成由 `RemotePlugin` 處理：取消後等 10 秒，插件執行程式還沒回「完成」就結束它，`PluginRunner.cs` 不動。
   - 使用者看到的行為一樣：停用卡住的插件，10 秒後插件執行程式被結束。
   - 原因：`PluginRunner` 不知道插件在另一支程式裡，只有 `RemotePlugin` 拿得到那支程式。
2. **移除插件時，什麼時候刪 AppContainer。**
   - 設計第 9 節的表寫要改 `PluginRemover.cs`（移除插件的類別）。
   - 計畫改成下次啟動時，`ForgetExcept` 刪掉已經不在的插件的 AppContainer，`PluginRemover.cs` 不動。
   - 原因：移除插件本來就要重新啟動才完成（畫面上寫「重新啟動後就會移除」）。另外 `DeskNotifier.Core` 不能直接用 `DeskKit.Platform`。
3. **停用的插件什麼時候關掉插件執行程式。** 設計寫「介紹完就關掉」。計畫改成沒有進行中的呼叫超過 30 秒才關，啟動時啟用的插件才不會開兩次。
4. **macOS 的啟動器先不接上。** 設計第 6.6 節要 macOS 也改成獨立程序。App 現在只在 Windows 啟動服務，所以 `ChildPluginLauncher` 先做好、測好，等 macOS 版做的時候再接。
5. **「從檔案安裝」的警告文字。** 設計沒提。原本寫「插件讀得到你在 Desk Notifier 存的密碼」，在 Windows 上已經不對，計畫改成 Task 11 的文字。

---

### Task 1：deskkit 的 `MessageChannel`

在一條資料流上收送一則則訊息。每則前面帶 4 個 byte 的長度（little-endian `int`）。

**Files:**
- Create: `deskkit/src/DeskKit.Core/Messaging/MessageChannel.cs`
- Test: `deskkit/tests/DeskKit.Core.Tests/MessageChannelTests.cs`
- Modify: `deskkit/src/DeskKit.Core/README.md`（「要用哪個類別」加一列）、`deskkit/README.md`（「要用哪一個」加一列）、`deskkit/CHANGELOG.md`（0.1.0 的 DeskKit.Core 加一行）

**Interfaces:**
- Produces:
  - `public sealed class MessageChannel : IAsyncDisposable`
  - `public MessageChannel(Stream stream, int maxMessageBytes)`：`maxMessageBytes` 小於 1 丟 `ArgumentOutOfRangeException`。
  - `public int MaxMessageBytes { get; }`
  - `public Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct)`：超過上限丟 `ArgumentException`，什麼都不寫。同時呼叫時一則一則寫，不會交錯。
  - `public Task<byte[]?> ReceiveAsync(CancellationToken ct)`：剛好在兩則之間結束時回傳 null。長度超過上限、長度是負的、讀到一半結束，丟 `InvalidDataException`，超過上限時不讀內容。只能一個人收。
  - `public ValueTask DisposeAsync()`：關掉資料流。

- [ ] **Step 0：開分支**

```bash
git -C deskkit -c safe.directory=* switch -c feature/plugin-sandbox main
git -C desk-notifier -c safe.directory=* switch -c feature/plugin-sandbox feature/plugin-sandbox-probe
```

- [ ] **Step 1：寫測試**

用 `MemoryStream`：一個 `MessageChannel` 寫完，`Position = 0`，另一個讀。pipe 那一則用同一個程式裡的 `NamedPipeServerStream` 和 `NamedPipeClientStream`。

| 測試 | 確認 |
|---|---|
| `Send_ThenReceive_GivesSameBytes` | 依序送 `[]`、`[1,2,3]`、1 MB 的內容，讀回來一樣，第四次讀到 null。 |
| `Receive_AtEndOfStream_ReturnsNull` | 空的資料流讀到 null。 |
| `Receive_StreamEndsInsideMessage_Throws` | 長度寫 10，內容只有 3 個 byte，丟 `InvalidDataException`。 |
| `Receive_LengthOverLimit_Throws_WithoutReadingBody` | 上限 100，長度寫 101，丟 `InvalidDataException`，資料流的 `Position` 停在 4。 |
| `Receive_NegativeLength_Throws` | 長度寫 -1，丟 `InvalidDataException`。 |
| `Send_OverLimit_Throws_AndWritesNothing` | 上限 100，送 101 個 byte，丟 `ArgumentException`，資料流長度是 0。 |
| `Send_FromManyThreads_DoesNotInterleave` | 100 個執行緒各送一則 1,000 byte、內容全部是自己的編號，讀回來 100 則，每則的 byte 都一樣。 |
| `OverPipe_BothDirections` | pipe 兩端各包一個 `MessageChannel`，互送一則，雙方都收到。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test deskkit/tests/DeskKit.Core.Tests --filter "FullyQualifiedName~MessageChannelTests"`
Expected: 編譯失敗，找不到 `MessageChannel`。

- [ ] **Step 3：實作 `MessageChannel`**

送出用 `SemaphoreSlim(1, 1)` 排隊，長度和內容寫完才 `FlushAsync`。長度用 `BinaryPrimitives.WriteInt32LittleEndian`。讀內容用 `ReadExactlyAsync`，碰到 `EndOfStreamException` 轉成 `InvalidDataException`。

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2。
Expected: 8 則全過。

- [ ] **Step 5：補文件**

- `src/DeskKit.Core/README.md` 的表加 `| 兩支程式之間傳一則則訊息 | `MessageChannel` |`。
- `README.md` 的表加 `| 兩支程式之間傳訊息 | [`DeskKit.Core`](src/DeskKit.Core/README.md) |`，放在「載入插件」下面。
- `CHANGELOG.md` 的 0.1.0、DeskKit.Core 加：「`MessageChannel`：在一條資料流上收送一則則訊息，有大小上限，同時送不會交錯。」
- 不加程式碼範例。README 的程式碼範例要從編譯過的檔案抄，`ReadmeTests` 會檢查。

Run: `dotnet test deskkit/tests/Architecture.Tests`
Expected: 全過。

- [ ] **Step 6：Commit（deskkit）**

```bash
git add src/DeskKit.Core/Messaging/MessageChannel.cs tests/DeskKit.Core.Tests/MessageChannelTests.cs src/DeskKit.Core/README.md README.md CHANGELOG.md
git commit -m "DeskKit.Core 加 MessageChannel：在資料流上收送一則則訊息"
```

---

### Task 2：deskkit 的 `AppContainerSandbox`：建立、開放資料夾、在 job 裡開程式

**Files:**
- Create: `deskkit/src/DeskKit.Platform/Sandbox/AppContainerSandbox.cs`
- Create: `deskkit/src/DeskKit.Platform/Sandbox/SandboxedProcess.cs`
- Create: `deskkit/src/DeskKit.Platform/Sandbox/SandboxNative.cs`（P/Invoke，照 `probe/SandboxProbe/Native.cs` 改寫，只留用得到的）
- Create: `deskkit/tests/SandboxChild/SandboxChild.csproj`、`deskkit/tests/SandboxChild/Program.cs`（被測的小程式，照 `probe/SandboxProbe/ChildChecks.cs` 改寫）
- Modify: `deskkit/DeskKit.slnx`（加 SandboxChild）、`deskkit/tests/DeskKit.Platform.Tests/DeskKit.Platform.Tests.csproj`（引用 SandboxChild）
- Test: `deskkit/tests/DeskKit.Platform.Tests/AppContainerSandboxTests.cs`、`deskkit/tests/DeskKit.Platform.Tests/SandboxFixture.cs`

**Interfaces:**
- Produces（全部 `[SupportedOSPlatform("windows")]`，namespace `DeskKit.Platform.Sandbox`）：
  - `public enum SandboxCapability { InternetClient, PrivateNetwork }`：對應 S-1-15-3-1、S-1-15-3-3。
  - `public sealed record SandboxLimits(ulong MemoryBytes)`
  - `public sealed class AppContainerSandbox`
    - `public static AppContainerSandbox CreateOrOpen(string name, string displayName, IReadOnlyList<SandboxCapability> capabilities)`：已經有同名的就沿用。失敗丟 `Win32Exception`。
    - `public static void Delete(string name)`：沒有這個名稱時什麼都不做。
    - `public string Name { get; }`、`public SecurityIdentifier Sid { get; }`
    - `public string Folder { get; }`：AppContainer 自己的資料夾（`GetAppContainerFolderPath`）。
    - `public bool AllowRead(string folder)`：資料夾還沒有這個 SID 的「讀取和執行、繼承到子資料夾和檔案」規則時加上，回傳有沒有加。改不了丟 `UnauthorizedAccessException` 或 `IOException`。
    - `public SandboxedProcess Start(string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, SandboxLimits limits)`：照 Global Constraints 的 job 限制，先暫停建立、放進 job 再繼續執行。`environment` 是要蓋掉的變數，其他照目前的程式。失敗丟 `Win32Exception`。
  - `public sealed class SandboxedProcess : IDisposable`
    - `public int Id { get; }`
    - `public Task<int> Exited { get; }`：結束時給結束代碼。
    - `public void Kill()`：關掉 job，裡面的程式全部結束。可以呼叫很多次。
    - `public void Dispose()`：`Kill()` 再關掉 handle。

- [ ] **Step 1：寫被測的小程式 `SandboxChild`**

Exe、net10.0-windows、framework-dependent。一次做一件事，用結束代碼回報：0 做得到、5 存取被拒、1816 配額不足、7003 記憶體不夠、7999 其他。檢查項目：

| 參數 | 做什麼 |
|---|---|
| `ok` | 什麼都不做。 |
| `read <檔案>` | 讀檔。 |
| `write <資料夾>` | 在資料夾寫一個檔再刪掉。 |
| `cred <目標名稱>` | `CredReadW` 讀認證管理員的一般認證。 |
| `spawn` | 開 `cmd.exe /c exit 0`。 |
| `alloc <MB>` | 配置記憶體並寫滿。 |
| `env <名稱> <值>` | 環境變數等於這個值才回 0，不然回 1。 |
| `sleep` | 睡 60 秒。 |
| `pipe <名稱>` | 連 named pipe，送 1 個 byte。 |

- [ ] **Step 2：寫測試的共用設定 `SandboxFixture`**

- 從 `AppContext.BaseDirectory` 複製 `SandboxChild.exe`、`.dll`、`.runtimeconfig.json`、`.deps.json` 到 `%TEMP%\DeskKitSandboxTests\{Guid}`，不開放 repo 的輸出資料夾。
- 建立 `DeskKit.Test.{Guid 前 12 字}` 的 AppContainer，能力只給 internetClient。
- `Dispose` 刪 AppContainer、刪暫存資料夾。
- 非 Windows 跳過，用 `SingleInstanceTests` 現有的 `SkipUnlessWindows()` 寫法。

- [ ] **Step 3：寫測試**

| 測試 | 確認 |
|---|---|
| `CreateOrOpen_Twice_GivesSameSid` | 同名建兩次，`Sid` 一樣。 |
| `Delete_Missing_DoesNothing` | 刪不存在的名稱不丟例外。 |
| `Start_FolderNotAllowed_ChildCannotRun` | 沒呼叫 `AllowRead` 就跑 `ok`，結束代碼不是 0。 |
| `Start_AfterAllowRead_ChildRuns` | `AllowRead(複製的資料夾)` 後跑 `ok`，結束代碼 0。 |
| `AllowRead_Twice_AddsOneRule` | 第一次回 true、第二次回 false，資料夾 ACL 裡這個 SID 的規則只有一條。 |
| `Child_CannotReadCredential` | 測試先用 `new WindowsSecretStore("DeskKitSandboxTest-{Guid}")` 寫一筆，`cred` 回 5。`finally` 刪掉。放進 `CredentialManagerTurn` 的 collection。 |
| `Child_CannotReadOrWriteUserFiles` | 在 `%TEMP%\DeskKitSandboxTests` 另建一個沒開放的資料夾和檔案，`read` 回 5、`write` 回 5。 |
| `Child_CanWriteOwnFolder` | `write <sandbox.Folder>` 回 0。 |
| `Environment_ReachesChild` | `environment` 給 `TEMP=<sandbox.Folder>`，`env TEMP <sandbox.Folder>` 回 0。 |
| `Child_CannotStartAnotherProcess` | `spawn` 回 1816。 |
| `Child_OverMemoryLimit_RunsOutOfMemory` | 上限 300 MB，`alloc 600` 回 7003。 |
| `Kill_EndsChild` | 跑 `sleep`，`Kill()` 後 `Exited` 在 5 秒內完成。 |

- [ ] **Step 4：跑測試，確認失敗**

Run: `dotnet test deskkit/tests/DeskKit.Platform.Tests --filter "FullyQualifiedName~AppContainerSandboxTests"`
Expected: 編譯失敗，找不到 `AppContainerSandbox`。

- [ ] **Step 5：實作 `AppContainerSandbox`、`SandboxedProcess`、`SandboxNative`**

- `CreateOrOpen`：`CreateAppContainerProfile` 回 `HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS)` 時改用 `DeriveAppContainerSidFromAppContainerName`。
- `Start`：`PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES`（0x20009），`CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW`。job 用 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`（0x2000）、`ACTIVE_PROCESS`（0x8）且上限 1、`PROCESS_MEMORY`（0x100）、`DIE_ON_UNHANDLED_EXCEPTION`（0x400）。參數照 Windows 的命令列規則加引號。
- `Exited`：背景執行緒 `WaitForSingleObject` 後讀 `GetExitCodeProcess`。

`Start_AfterAllowRead_ChildRuns` 失敗、而且結束代碼是 0x8000808x 的話，代表沙箱讀不到 .NET 執行環境。這時改成把 `SandboxChild` 發布成 self-contained，再複製到暫存資料夾，在 ledger 記一筆 Ruling。

- [ ] **Step 6：跑測試，確認通過**

Run: 同 Step 4。
Expected: 12 則全過。跑完 `%TEMP%\DeskKitSandboxTests` 底下沒有留下資料夾。

- [ ] **Step 7：Commit（deskkit）**

```bash
git add src/DeskKit.Platform/Sandbox/AppContainerSandbox.cs src/DeskKit.Platform/Sandbox/SandboxedProcess.cs src/DeskKit.Platform/Sandbox/SandboxNative.cs tests/SandboxChild/SandboxChild.csproj tests/SandboxChild/Program.cs DeskKit.slnx tests/DeskKit.Platform.Tests/DeskKit.Platform.Tests.csproj tests/DeskKit.Platform.Tests/AppContainerSandboxTests.cs tests/DeskKit.Platform.Tests/SandboxFixture.cs
git commit -m "DeskKit.Platform 加 AppContainerSandbox：把程式關進 AppContainer 和 job"
```

---

### Task 3：deskkit 的 `AppContainerSandbox.CreatePipe` 和文件

**Files:**
- Modify: `deskkit/src/DeskKit.Platform/Sandbox/AppContainerSandbox.cs`
- Test: `deskkit/tests/DeskKit.Platform.Tests/AppContainerSandboxTests.cs`
- Modify: `deskkit/src/DeskKit.Platform/README.md`、`deskkit/README.md`、`deskkit/CHANGELOG.md`

**Interfaces:**
- Consumes: Task 2 的 `AppContainerSandbox`、`SandboxFixture`、`SandboxChild pipe`。
- Produces: `public NamedPipeServerStream CreatePipe(string pipeName)`：雙向、byte 模式、非同步、只准一個連線、`PipeOptions.FirstPipeInstance`。權限只給目前的使用者（完整）和這個 AppContainer 的 SID（讀寫）。同名的 pipe 已經存在時丟 `UnauthorizedAccessException` 或 `IOException`。

- [ ] **Step 1：寫測試**

| 測試 | 確認 |
|---|---|
| `Pipe_OwnContainerCanConnect` | A 沙箱建 pipe，A 裡的 `pipe <名稱>` 回 0，主程式這邊讀到 1 個 byte。 |
| `Pipe_OtherContainerCannotConnect` | 另建 B 沙箱，B 裡的 `pipe <A 的名稱>` 回 5。B 跑完刪掉。 |
| `CreatePipe_NameTaken_Throws` | 先用 `NamedPipeServerStream` 建同名的 pipe，`CreatePipe` 丟例外。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test deskkit/tests/DeskKit.Platform.Tests --filter "FullyQualifiedName~AppContainerSandboxTests"`
Expected: 編譯失敗，找不到 `CreatePipe`。

- [ ] **Step 3：實作 `CreatePipe`**

用 `NamedPipeServerStreamAcl.Create`，`PipeSecurity` 加兩條 `PipeAccessRule`。

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2。
Expected: 15 則全過。

- [ ] **Step 5：補文件**

- `src/DeskKit.Platform/README.md`「各個類別要注意的事」加一段「`AppContainerSandbox`」：
  - 只有 Windows。
  - 程式資料夾要先 `AllowRead`，不然程式開不起來。
  - 沙箱裡寫不了 `%TEMP%`，要用 `environment` 把 `TEMP` 指到 `Folder`。
  - 連本機的 TCP 會被擋，用 `CreatePipe` 溝通。
  - 用完呼叫 `Delete`。
- `README.md` 的表加 `| 把一支程式關進 Windows 的沙箱 | [`DeskKit.Platform`](src/DeskKit.Platform/README.md) |`。
- `CHANGELOG.md` 的 0.1.0 加 DeskKit.Platform 一行：「`AppContainerSandbox`、`SandboxedProcess`：把程式關進 AppContainer 和 job，開放指定資料夾的讀取權限，用只有它連得進來的 named pipe 溝通。」

Run: `dotnet test deskkit/tests/Architecture.Tests` 和 `dotnet test deskkit/DeskKit.slnx`
Expected: 全過。

- [ ] **Step 6：Commit（deskkit）**

```bash
git add src/DeskKit.Platform/Sandbox/AppContainerSandbox.cs tests/DeskKit.Platform.Tests/AppContainerSandboxTests.cs src/DeskKit.Platform/README.md README.md CHANGELOG.md
git commit -m "AppContainerSandbox 加只開放給沙箱的 named pipe"
```

---

### Task 4：`DeskNotifier.PluginProtocol`：兩邊傳的訊息

**Files:**
- Create: `desk-notifier/src/DeskNotifier.PluginProtocol/DeskNotifier.PluginProtocol.csproj`（引用 `DeskNotifier.PluginSdk`）
- Create: `desk-notifier/src/DeskNotifier.PluginProtocol/Messages.cs`、`Protocol.cs`、`RemoteError.cs`
- Modify: `desk-notifier/DeskNotifier.slnx`、`desk-notifier/tests/Architecture.Tests/DependencyTests.cs`（表加 `DeskNotifier.PluginProtocol`、`DeskNotifier.PluginHost`，`DeskNotifier.Core` 加 `DeskNotifier.PluginProtocol`）
- Modify: `desk-notifier/src/DeskNotifier.Core/DeskNotifier.Core.csproj`（引用 PluginProtocol）、`desk-notifier/src/DeskNotifier.Core/Plugins/PluginInspection.cs`（`UsesNewerContract` 改成呼叫 `Protocol.UsesNewerContract`）
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/ProtocolTests.cs`

**Interfaces:**
- Produces（namespace `DeskNotifier.PluginProtocol`）：
  - 主程式 → 插件執行程式，`[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]` 的 `public abstract record MainMessage`：
    - `TestRequest(long Id, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets)`
    - `ChoicesRequest(long Id, string FieldKey, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets)`
    - `RunRequest(long Id, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Secrets, string? Checkpoint)`
    - `CancelRequest(long Id)`
  - 插件執行程式 → 主程式，同樣寫法的 `public abstract record HostMessage`：
    - `Loaded(PluginInfo Info, IReadOnlyList<SettingField> Fields)`
    - `LoadFailed(LoadError Error)`
    - `InfoFailed(RemoteError Error)`：插件載入了，但讀 `Info` 或 `Fields` 時丟例外。
    - `Done(long RequestId, IReadOnlyList<FieldChoice>? Choices, RemoteError? Error)`
    - `CheckpointSaved(long RunId, string Value)`、`Connected(long RunId)`、`Published(long RunId, NotificationItem Item)`、`MarkedRead(long RunId, string ItemId)`、`MarkedDeleted(long RunId, string ItemId)`、`CaughtUp(long RunId)`、`Logged(long RunId, string Message)`
  - `public enum ErrorKind { Unreachable, SignIn, Other }`
  - `public sealed record RemoteError(ErrorKind Kind, string Message, string TypeName, string Details, bool UsesNewerContract)`，`public static RemoteError From(Exception error)`：`PluginUnreachableException` → Unreachable、`PluginSignInException` → SignIn、其他 → Other。`Details` 是 `error.ToString()`。
  - `public enum LoadErrorKind { PluginLoad, BadMainName, Other }`
  - `public sealed record LoadError(LoadErrorKind Kind, string FolderName, string Reason, string? Detail, bool ThrownByPlugin, string Message, string Details, bool UsesNewerContract)`
  - `public static class Protocol`
    - `public const int MaxMessageBytes = 4 * 1024 * 1024;`
    - `public const int MaxTextLength = 100_000;`
    - `public static byte[] Write(MainMessage message)`、`public static byte[] Write(HostMessage message)`
    - `public static MainMessage ReadMain(ReadOnlySpan<byte> json)`、`public static HostMessage ReadHost(ReadOnlySpan<byte> json)`：格式不對丟 `JsonException`。
    - `public static NotificationItem Shortened(NotificationItem item)`：內文超過 `MaxTextLength` 字時截短，其他欄位不動。
    - `public static bool UsesNewerContract(Exception? error)`：從 `PluginInspection.UsesNewerContract` 搬過來，邏輯不變。
  - JSON 選項：`RespectNullableAnnotations = true`、`RespectRequiredConstructorParameters = true`，其他用預設。

- [ ] **Step 1：寫測試**

| 測試 | 確認 |
|---|---|
| `EveryMessage_RoundTrips` | 每種訊息各一則，`Write` → `Read` → `Write` 得到一樣的 byte。`Loaded` 用 `new Samples.DemoPlugin(TimeProvider.System)` 的 `Info` 和 `Fields`，`Published` 用每個欄位都有值的 `NotificationItem`。 |
| `Read_UnknownType_Throws` | `{"type":"nope"}` 丟 `JsonException`。 |
| `Read_MissingRequiredField_Throws` | 少了 `Id` 的 `TestRequest` 丟 `JsonException`。 |
| `Read_NullWhereNotAllowed_Throws` | `Published` 的 `Item` 是 null 時丟 `JsonException`。 |
| `Shortened_LongText_IsCut` | 內文 150,000 字，截完剛好 100,000 字，標題不變。 |
| `Shortened_ShortText_IsSameObject` | 內文 10 字，回傳同一個物件。 |
| `RemoteError_From_MapsKinds` | 三種例外各對到 Unreachable、SignIn、Other，`TypeName` 是例外的完整型別名稱。 |
| `RemoteError_From_MissingMember_IsNewerContract` | `MissingMethodException` 的 `UsesNewerContract` 是 true。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~ProtocolTests"`
Expected: 編譯失敗，找不到 `DeskNotifier.PluginProtocol`。

- [ ] **Step 3：建專案並實作**

有型別存成 JSON 讀不回來的話（例如 `IconPath`），只在 PluginProtocol 裡加 `JsonConverter`，不改 PluginSdk 的型別。

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2，再跑 `dotnet test desk-notifier/tests/Architecture.Tests` 和 `dotnet test desk-notifier/tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~PluginInspection|FullyQualifiedName~PluginManagerTests"`
Expected: 全過。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.PluginProtocol/DeskNotifier.PluginProtocol.csproj src/DeskNotifier.PluginProtocol/Messages.cs src/DeskNotifier.PluginProtocol/Protocol.cs src/DeskNotifier.PluginProtocol/RemoteError.cs DeskNotifier.slnx tests/Architecture.Tests/DependencyTests.cs src/DeskNotifier.Core/DeskNotifier.Core.csproj src/DeskNotifier.Core/Plugins/PluginInspection.cs tests/DeskNotifier.Core.Tests/ProtocolTests.cs
git commit -m "加 PluginProtocol：主程式和插件執行程式之間的訊息"
```

---

### Task 5：`DeskNotifier.PluginHost`：插件執行程式

**Files:**
- Create: `desk-notifier/src/DeskNotifier.PluginHost/DeskNotifier.PluginHost.csproj`（Exe，AssemblyName `DeskNotifier.PluginHost`，引用 PluginProtocol 和 `../../../deskkit/src/DeskKit.Core`）
- Create: `desk-notifier/src/DeskNotifier.PluginHost/HostSession.cs`、`HostContext.cs`、`Program.cs`
- Modify: `desk-notifier/DeskNotifier.slnx`、`desk-notifier/tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj`（引用 PluginHost）
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/HostSessionTests.cs`

**Interfaces:**
- Consumes: Task 1 `MessageChannel`。Task 4 全部。
- Produces：
  - `public static class HostSession`
    - `public static Task<int> RunAsync(Stream stream, string pluginFolder, string mainName, CancellationToken ct)`：回傳結束代碼。
  - `public static class HostExitCodes`：`Normal = 0`、`BadArguments = 2`、`PluginNotLoaded = 3`、`ProtocolError = 4`、`CannotConnect = 5`。
  - `Program.cs` 的參數：`--pipe <名稱> --folder <插件資料夾> --main <主檔名稱>`。10 秒內連不上 pipe 回 `CannotConnect`。
- 行為：
  - 用 `new PluginLoader<INotifierPlugin>(typeof(FieldValues).Assembly)` 載入，和現在 `PluginManager` 一樣。
  - 先送 `Loaded`、`LoadFailed` 或 `InfoFailed`。送出失敗的那兩種就結束，回 `PluginNotLoaded`。
    - `PluginLoadException` 填 `LoadErrorKind.PluginLoad`。
    - `loader.Load` 丟 `ArgumentException` 時填 `BadMainName`。
    - 其他例外填 `Other`。
  - 每則要求各用一個 `CancellationTokenSource`，`CancelRequest` 取消那一個。
  - 所有要送出的訊息排進同一個 `Channel<HostMessage>`，由一個背景工作依序送出。`Done` 也排在同一個佇列，所以一次執行的回報一定比它的 `Done` 先到。
  - `HostContext : IPluginContext`：
    - `Values` 用 `new FieldValues(values, key => secrets.GetValueOrDefault(key))`。
    - 「看到哪裡」照設計第 6.3 節：`LoadCheckpoint` 回手上那一份，`SaveCheckpoint` 先更新手上那一份再排進佇列。
    - `Publish` 先 `Protocol.Shortened` 再排進佇列。
    - `RunAsync` 結束後關掉，之後的呼叫什麼都不做。
  - 收到格式不對的訊息，或 `MessageChannel` 丟 `InvalidDataException`，回 `ProtocolError`。
  - 主程式關掉資料流時取消所有要求，最多等 10 秒，回 `Normal`。

- [ ] **Step 1：寫測試**

測試用同一個程式裡的 named pipe 接一端，自己扮演主程式。插件用 `PluginFolder.WithDemoPlugin`，或用 `PluginFolder` 的 `Add(name, () => new FakePlugin { ... })` 產生。

| 測試 | 確認 |
|---|---|
| `Start_SendsLoaded` | 示範插件：第一則是 `Loaded`，`Info.Name` 是「示範插件」，`Fields` 的 key 和示範插件一樣。 |
| `Start_BrokenDll_SendsLoadFailed_AndEnds` | 主檔寫成「這不是 DLL」：送 `LoadFailed`（`Kind = PluginLoad`），回 `PluginNotLoaded`。 |
| `Start_BadMainName_SendsLoadFailed` | 主檔名稱帶 `..\x.dll`：`Kind = BadMainName`。 |
| `Start_InfoThrows_SendsInfoFailed` | `FakePlugin` 的 `Info` 丟例外：送 `InfoFailed`。 |
| `Test_Ok_SendsDone` | `Done.Error` 是 null。 |
| `Test_SignIn_SendsKindAndMessage` | 插件丟 `new PluginSignInException("密碼錯了")`：`Kind = SignIn`、`Message = "密碼錯了"`。 |
| `Test_ReadsValuesAndSecrets` | `FakePlugin` 記下 `values.Text("url")` 和 `values.Secret("password")`，和送過去的一樣。 |
| `Choices_SendsList` | `Done.Choices` 是插件回的清單。 |
| `Run_LoadCheckpoint_GivesRequestValue` | `RunRequest.Checkpoint = "42"`，插件讀到 "42"。 |
| `Run_SaveThenLoad_GivesSaved` | 插件存 "43" 再讀，讀到 "43"。主程式收到 `CheckpointSaved("43")`。 |
| `Run_PublishThenSave_ArriveInOrder` | 收到的順序是 `Published`、`CheckpointSaved`、`Done`。 |
| `Run_LongText_IsShortened` | 插件送 150,000 字的內文，收到的 `Published` 內文 100,000 字，插件執行程式沒有結束。 |
| `Run_PublishDoesNotWaitForMain` | 主程式那端不讀，插件連續 `Publish` 1,000 則，`RunAsync` 照樣在 1 秒內結束。 |
| `Run_Cancel_CancelsToken_AndSendsDone` | 送 `CancelRequest`，插件的 token 被取消，收到 `Done`。 |
| `Run_TestDuringRun_BothAnswer` | 執行中送 `TestRequest`，先收到測試的 `Done`，執行還在跑。 |
| `Run_CallsAfterEnd_SendNothing` | 插件把 context 存起來，`RunAsync` 結束後再 `Publish`，主程式沒有收到 `Published`，也沒有例外。 |
| `MainCloses_SessionEnds` | 執行中主程式關掉資料流，插件的 token 被取消，回 `Normal`。 |
| `Garbage_EndsWithProtocolError` | 送一則不是 JSON 的訊息，回 `ProtocolError`。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~HostSessionTests"`
Expected: 編譯失敗，找不到 `HostSession`。

- [ ] **Step 3：建專案並實作 `HostSession`、`HostContext`、`Program`**

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2，再跑 `dotnet test desk-notifier/tests/Architecture.Tests`。
Expected: 全過。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.PluginHost/DeskNotifier.PluginHost.csproj src/DeskNotifier.PluginHost/HostSession.cs src/DeskNotifier.PluginHost/HostContext.cs src/DeskNotifier.PluginHost/Program.cs DeskNotifier.slnx tests/DeskNotifier.Core.Tests/DeskNotifier.Core.Tests.csproj tests/DeskNotifier.Core.Tests/HostSessionTests.cs
git commit -m "加插件執行程式 PluginHost：載入一個插件，照主程式的要求呼叫它"
```

---

### Task 6：`RemotePlugin`：主程式這邊扮演插件

**Files:**
- Create: `desk-notifier/src/DeskNotifier.Core/Plugins/Remote/IPluginProcessLauncher.cs`（介面、`PluginHostRequest`、`IPluginProcess`）
- Create: `desk-notifier/src/DeskNotifier.Core/Plugins/Remote/PluginSandboxException.cs`
- Create: `desk-notifier/src/DeskNotifier.Core/Plugins/Remote/RemotePluginException.cs`
- Create: `desk-notifier/src/DeskNotifier.Core/Plugins/Remote/RemotePlugin.cs`
- Create: `desk-notifier/tests/DeskNotifier.Core.Tests/InProcessPluginLauncher.cs`、`desk-notifier/tests/DeskNotifier.Core.Tests/ScriptedLauncher.cs`
- Modify: `desk-notifier/src/DeskNotifier.Core/Plugins/PluginInspection.cs`（`UsesNewerContract` 認得 `RemotePluginException`）
- Modify: `desk-notifier/src/DeskNotifier.Core/DeskNotifier.Core.csproj`（`InternalsVisibleTo` 加 App.Tests）
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/RemotePluginTests.cs`

**Interfaces:**
- Consumes: Task 1、Task 4、Task 5 的 `HostSession.RunAsync`（只有 `InProcessPluginLauncher` 用）。
- Produces（namespace `DeskNotifier.Core.Plugins.Remote`）：
  - `public sealed record PluginHostRequest(string PluginKey, string Folder, string MainName)`
  - `public interface IPluginProcess : IAsyncDisposable`：`Stream Stream { get; }`、`Task<int> Exited { get; }`、`void Kill()`。
  - `public interface IPluginProcessLauncher`
    - `Task<IPluginProcess> StartAsync(PluginHostRequest request, CancellationToken ct)`：沙箱開不起來丟 `PluginSandboxException`。
    - `void ForgetExcept(IReadOnlyCollection<string> keepKeys)`：刪掉不在清單裡的插件的沙箱。
  - `public enum SandboxProblem { NotAllowed, FolderAccess, HostFailed }`
  - `public sealed class PluginSandboxException(SandboxProblem problem, Exception? inner = null) : Exception`：`Message` 是 Global Constraints 那三句，依序對到三種 `SandboxProblem`。`public SandboxProblem Problem { get; }`。
  - `public sealed class RemotePluginException : Exception`：從 `RemoteError` 建立。`TypeName`、`UsesNewerContract` 兩個屬性。`ToString()` 回 `Details`，log 才看得到插件執行程式那邊的完整內容。
  - `internal sealed class RemotePlugin : INotifierPlugin, IAsyncDisposable`
    - `internal static Task<LoadedPlugin<INotifierPlugin>> LoadAsync(IPluginProcessLauncher launcher, PluginHostRequest request, TimeProvider time, CancellationToken ct)`：`LoadedPlugin` 的資料夾名稱用 `Path.GetFileName(Path.TrimEndingDirectorySeparator(request.Folder))`。App.Tests 也要用，所以 `DeskNotifier.Core.csproj` 加 `<InternalsVisibleTo Include="DeskNotifier.App.Tests" />`。
      - 開不起來：`LoadedPlugin(folderName, null, PluginSandboxException)`。
      - `LoadFailed` 是 `PluginLoad`：還原成 `new PluginLoadException(FolderName, Reason, Detail, ThrownByPlugin, new RemotePluginException(...))`，`Message` 和原本一樣。
      - `BadMainName`：`InvalidOperationException`，文字和 `PluginManager.Load` 現在的一樣。
      - `InfoFailed`：回傳 `RemotePlugin`，它的 `Info` 和 `Fields` 丟 `RemotePluginException`。
    - `Info`、`Fields`：介紹裡的值。
    - `TestConnectionAsync`、`LoadChoicesAsync`、`RunAsync`：沒有開著的插件執行程式就重開一支。重開時介紹的識別碼或版本不一樣，丟 `RemotePluginException`。
- 行為：
  - 介紹逾時：開起來後 10 秒（用 `TimeProvider`）沒收到介紹，`Kill()`，當成 `PluginSandboxException(HostFailed)`。
  - 送出的設定值：照 `Fields` 一個個用 `values.Text(key)`；`FieldKind.Secret` 的欄位另外用 `values.Secret(key)`，null 的不放。
  - `RunAsync`：
    - 「看到哪裡」用 `context.LoadCheckpoint()`。
    - 收到的回報照順序轉給 `context`。`RunId` 對不到進行中的執行就丟掉。
    - 取消時送 `CancelRequest`。10 秒內沒收到 `Done` 就 `Kill()`，然後丟 `OperationCanceledException`。
  - `Done.Error` 還原成 `PluginUnreachableException(Message)`、`PluginSignInException(Message)` 或 `RemotePluginException`。
  - 收到格式不對、超過 4 MB、`RequestId` 不認得的 `Done`，就 `Kill()`。這時所有進行中的呼叫丟 `RemotePluginException`。
  - 插件執行程式結束時（`Exited` 完成），進行中的呼叫都丟 `RemotePluginException`，訊息帶結束代碼。
  - 沒有進行中的呼叫超過 30 秒，就關掉插件執行程式。【Ruling：設計寫「介紹完就關掉」，改成閒置 30 秒才關，啟動時啟用的插件才不會開兩次。】
  - `DisposeAsync`：`Kill()` 並等 `Exited`。
- 測試用的啟動器（放在 Core.Tests，App.Tests 用 `<Compile Include ... Link>` 共用）：
  - `InProcessPluginLauncher`：同一個程式裡開一對 named pipe，一端在背景跑 `HostSession.RunAsync`。`Kill()` 取消它並關掉資料流。`ForgetExcept` 什麼都不做。另外記錄 `Started` 次數。
  - `ScriptedLauncher`：交給測試自己扮演插件執行程式，可以送任意的 byte、不回答、結束。記錄 `Kill()` 次數。

- [ ] **Step 1：寫測試**

| 測試 | 確認 |
|---|---|
| `Load_GivesInfoAndFields` | `InProcessPluginLauncher` 加示範插件：`Plugin.Info.Name` 是「示範插件」。 |
| `Load_SandboxNotAllowed_GivesThatText` | 啟動器丟 `PluginSandboxException(NotAllowed)`：`Error.Message` 是「這台電腦不允許建立沙箱，插件沒有啟動。」 |
| `Load_NoIntroIn10Seconds_KillsAndGivesHostFailed` | `ScriptedLauncher` 不回答，時間走 10 秒：`Kill` 一次，`Error.Message` 是「插件沒辦法在沙箱裡啟動。」 |
| `Load_BrokenDll_GivesSameMessageAsBefore` | 主檔是「這不是 DLL」：`Error` 是 `PluginLoadException`，`Message` 和直接用 `PluginLoader` 載入的一樣。 |
| `Load_InfoFailed_InfoThrowsRemoteError` | 讀 `Info` 丟 `RemotePluginException`。 |
| `Test_SignIn_ThrowsSignInException` | 丟 `PluginSignInException`，`Message` 是插件給的。 |
| `Test_Unreachable_ThrowsUnreachableException` | 丟 `PluginUnreachableException`。 |
| `Test_Other_ThrowsRemoteError_WithTypeName` | `RemotePluginException.TypeName` 是插件丟的型別名稱。 |
| `Run_SendsValuesSecretsAndCheckpoint` | 用 `PluginSdk.Testing` 的 `RecordingContext`，插件讀到的設定值、密碼、「看到哪裡」都和 context 一樣。 |
| `Run_ReportsReachContextInOrder` | 插件 `Publish`、`SaveCheckpoint`、`CatchUpFinished`，`RecordingContext` 記到的順序一樣。 |
| `Run_Cancel_HostStops` | 取消後插件結束，`RunAsync` 丟 `OperationCanceledException`，沒有 `Kill`。 |
| `Run_Cancel_HostIgnores_KilledAfter10Seconds` | `ScriptedLauncher` 不回 `Done`，時間走 10 秒：`Kill` 一次。 |
| `HostSendsTooBig_IsKilled_AndCallFails` | 送 4 MB + 1 的訊息：`Kill`，進行中的測試連線丟 `RemotePluginException`。 |
| `HostSendsGarbage_IsKilled` | 送不是 JSON 的內容：`Kill`。 |
| `HostExits_DuringRun_RunFails_AndPendingCallsFail` | 執行中又在測試連線時插件執行程式結束：兩個呼叫都丟 `RemotePluginException`，訊息有結束代碼。 |
| `Report_ForFinishedRun_IsIgnored` | 執行結束後才到的 `Published`，`RecordingContext` 沒有收到。 |
| `Idle30Seconds_ClosesHost_NextCallStartsNew` | 測試連線完成，時間走 30 秒：插件執行程式關掉。再測試一次，`Started` 變 2。 |
| `Restart_DifferentPlugin_Fails` | 重開後介紹的識別碼不一樣，呼叫丟 `RemotePluginException`。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~RemotePluginTests"`
Expected: 編譯失敗，找不到 `RemotePlugin`。

- [ ] **Step 3：實作**

收訊息用一個背景工作，依 `RequestId`、`RunId` 分給等待中的呼叫。

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2。
Expected: 18 則全過。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.Core/Plugins/Remote/IPluginProcessLauncher.cs src/DeskNotifier.Core/Plugins/Remote/PluginSandboxException.cs src/DeskNotifier.Core/Plugins/Remote/RemotePluginException.cs src/DeskNotifier.Core/Plugins/Remote/RemotePlugin.cs src/DeskNotifier.Core/Plugins/PluginInspection.cs src/DeskNotifier.Core/DeskNotifier.Core.csproj tests/DeskNotifier.Core.Tests/InProcessPluginLauncher.cs tests/DeskNotifier.Core.Tests/ScriptedLauncher.cs tests/DeskNotifier.Core.Tests/RemotePluginTests.cs
git commit -m "加 RemotePlugin：主程式透過插件執行程式呼叫插件"
```

---

### Task 7：Windows 的 `SandboxedPluginLauncher`

**Files:**
- Create: `desk-notifier/src/DeskNotifier.App/Plugins/SandboxedPluginLauncher.cs`
- Create: `desk-notifier/src/DeskNotifier.App/Plugins/SandboxRecords.cs`（記住建過哪些 AppContainer，存在資料資料夾的 `plugin-sandboxes.json`）
- Modify: `desk-notifier/src/DeskNotifier.App/Updates/UninstallHook.cs`（刪掉記錄裡的每個 AppContainer）
- Modify: `desk-notifier/tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`（引用 PluginHost，輸出資料夾才有 `DeskNotifier.PluginHost.exe`；用 `<Compile Include ... Link>` 共用 `InProcessPluginLauncher.cs`、`ScriptedLauncher.cs`）
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/SandboxedPluginLauncherTests.cs`、`desk-notifier/tests/DeskNotifier.App.Tests/UninstallHookTests.cs`（加一則）

**Interfaces:**
- Consumes: Task 2、3 的 `AppContainerSandbox`；Task 5 的參數和結束代碼；Task 6 的介面和 `RemotePlugin.LoadAsync`。
- Produces：
  - `[SupportedOSPlatform("windows")] internal sealed class SandboxedPluginLauncher(string instanceName, string appFolder, string dataFolder, FileLog log, TimeProvider time) : IPluginProcessLauncher`
  - `internal static string ContainerName(string instanceName, string pluginKey)`：`$"{instanceName}.Plugin.{SHA-256(UTF-8 pluginKey) 前 16 個小寫十六進位字}"`。
  - `internal static void DeleteAll(string dataFolder, FileLog? log)`：`UninstallHook` 用。
- 行為（`StartAsync`）：
  1. `AppContainerSandbox.CreateOrOpen(name, $"Desk Notifier 插件 {pluginKey}", [SandboxCapability.InternetClient])`，先記進 `plugin-sandboxes.json`。失敗：`PluginSandboxException(NotAllowed)`。
  2. `AllowRead(appFolder)`、`AllowRead(request.Folder)`。失敗：`PluginSandboxException(FolderAccess)`。
  3. `CreatePipe($"DeskNotifier.{Guid.NewGuid():N}")`。
  4. `Start(Path.Combine(appFolder, "DeskNotifier.PluginHost.exe"), ["--pipe", 名稱, "--folder", request.Folder, "--main", request.MainName], { TEMP, TMP = sandbox.Folder }, new SandboxLimits(512UL * 1024 * 1024))`。失敗：`PluginSandboxException(HostFailed)`。
  5. 10 秒內等 pipe 連上，逾時就 `Kill()`，丟 `PluginSandboxException(HostFailed)`。
  6. 每一步失敗都寫進 log，例外放進 `inner`。
- `ForgetExcept`：記錄裡不在清單上的插件鍵，刪掉它的 AppContainer，再從記錄拿掉。刪不掉的寫進 log，留在記錄裡下次再試。
- 網路能力寫成一個常數，公司主機測試之後要加 `PrivateNetwork` 只改這裡。

- [ ] **Step 1：寫測試**

測試的 `instanceName` 用 `"DeskNotifierTest-" + Guid 前 8 字`。插件資料夾從 `PluginFolder.WithDemoPlugin` 複製到暫存資料夾。`appFolder` 是測試的輸出資料夾，裡面有 `DeskNotifier.PluginHost.exe`。每則測試最後呼叫 `ForgetExcept([])`，刪掉暫存資料夾。非 Windows 跳過。

| 測試 | 確認 |
|---|---|
| `ContainerName_DependsOnInstanceName` | 同一個插件鍵，`DeskNotifier` 和 `DeskNotifier-1234abcd` 得到不同的名稱，長度都不超過 64。 |
| `Sandbox_RunsDemoPlugin_FromStartToStop` | 用 `RemotePlugin.LoadAsync` 加這個啟動器載入示範插件，`Info.Name` 是「示範插件」。設定 `server = https://example.invalid`、`scenario = burst`，配 `RecordingContext` 執行，收到 5 則通知後取消。`RunAsync` 在 10 秒內結束，沒有被 `Kill`。 |
| `Start_GrantsAppFolderAndPluginFolder` | 跑完之後，兩個資料夾的 ACL 都有這個 AppContainer 的 SID。 |
| `Start_HostMissing_GivesHostFailed` | `appFolder` 指向沒有 `DeskNotifier.PluginHost.exe` 的資料夾：丟 `PluginSandboxException`，`Problem` 是 `HostFailed`。 |
| `ForgetExcept_OnlyDeletesOwnRecords` | 兩個 `instanceName` 各開一個插件。A 的 `ForgetExcept([])` 只刪掉 A 的 AppContainer，B 的 `CreateOrOpen` 拿到的 SID 和之前一樣。 |

`UninstallHookTests` 加 `Run_DeletesPluginSandboxes`：記錄裡有一個測試用的 AppContainer，解除安裝之後就不在了。

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.App.Tests --filter "FullyQualifiedName~SandboxedPluginLauncherTests|FullyQualifiedName~UninstallHookTests"`
Expected: 編譯失敗，找不到 `SandboxedPluginLauncher`。

- [ ] **Step 3：實作 `SandboxedPluginLauncher`、`SandboxRecords`，接上 `UninstallHook`**

這個任務還不接到 `AppServices`，Task 8 才接。

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2。
Expected: 全過。跑完用下面的指令確認沒有留下 `DeskNotifierTest-` 開頭的 AppContainer：

```powershell
Get-ChildItem 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer\Mappings' | Where-Object { (Get-ItemProperty $_.PSPath).Moniker -like 'DeskNotifierTest-*' }
```

Expected: 沒有輸出。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.App/Plugins/SandboxedPluginLauncher.cs src/DeskNotifier.App/Plugins/SandboxRecords.cs src/DeskNotifier.App/Updates/UninstallHook.cs tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj tests/DeskNotifier.App.Tests/SandboxedPluginLauncherTests.cs tests/DeskNotifier.App.Tests/UninstallHookTests.cs
git commit -m "Windows 上用 AppContainer 開插件執行程式"
```

---

### Task 8：插件管理改用插件執行程式

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.Core/Plugins/PluginManager.cs`
- Modify: `desk-notifier/src/DeskNotifier.App/AppServices.cs`（`PlatformServices` 加第 5 個參數；`ForWindows` 建 `SandboxedPluginLauncher`；`Start()` 呼叫 `ForgetExcept`）
- Modify: `desk-notifier/src/DeskNotifier.App/DeskNotifier.App.csproj`（引用 PluginHost，主程式的輸出資料夾才有插件執行程式）
- Modify: `desk-notifier/tests/Architecture.Tests/DependencyTests.cs`（`DeskNotifier.App` 可以用 `DeskNotifier.PluginHost`、`DeskNotifier.PluginProtocol`）
- Modify: 測試裡所有 `new PluginManager(` 和 `new PlatformServices(` 的地方：
  - `tests/DeskNotifier.Core.Tests/PluginManagerTests.cs`、`PluginInstallerTests.cs`、`PluginRemoverTests.cs`、`SettingsTransferTests.cs`
  - `tests/DeskNotifier.App.Tests/AppServicesTests.cs`、`HostUpdateViewTests.cs`、`NotificationsViewTests.cs`、`PluginsViewTests.cs`、`SettingsViewTests.cs`
- Test: `desk-notifier/tests/DeskNotifier.Core.Tests/PluginManagerTests.cs`（加三則）

**Interfaces:**
- Consumes: Task 6 全部；Task 7 的 `SandboxedPluginLauncher`。
- Produces：
  - `PluginManager` 建構式最後加 `IPluginProcessLauncher launcher`。
  - `public static string SandboxKey(PluginCandidate candidate)`：`candidate.Id`，沒有的話是 `First` 的資料夾名稱。
  - `PlatformServices(ISecretStore Secrets, IToastService Toasts, IStartupRegistration Startup, IWakeMonitor Wake, IPluginProcessLauncher PluginLauncher)`：用位置參數，漏傳就編譯不過。正式程式不能有在主程式裡跑插件的預設值。
- 行為：
  - `LoadAll` 一開始就替每個 `candidate.First` 呼叫 `RemotePlugin.LoadAsync`，全部開起來後才依序等結果。舊版（`Fallback`）用到時才開。`PluginManager.Load` 裡的 `loader.Load(...)` 改成等那個結果，說明檔、`InspectOne`、改寫原因的部分不動。
  - `LoadAll` 的 `<remarks>`「會執行插件的建構式」拿掉。插件的建構式現在在插件執行程式裡跑。
  - `DisposeAsync` 停完所有 runner 之後，再 `DisposeAsync` 每個 `RemotePlugin`。
  - `ForWindows` 建 `new SandboxedPluginLauncher(folders.InstanceName, AppContext.BaseDirectory, folders.Data, log, TimeProvider.System)`。`log` 用 `ForWindows` 能拿到的那一份，拿不到的話把 `FileLog` 加成 `ForWindows` 的參數。
  - `AppServices.Start()` 在 `Installer.Commit(results)` 之後呼叫 `_platform.PluginLauncher.ForgetExcept([.. results.Select(r => PluginManager.SandboxKey(r.Candidate))])`。

- [ ] **Step 1：寫新的測試**

| 測試 | 確認 |
|---|---|
| `LoadAll_StartsAllHostsBeforeWaiting` | `ScriptedLauncher` 三個插件都先不送介紹：三個都開起來之後才送，`LoadAll` 拿到三個插件。 |
| `LoadAll_SandboxNotAllowed_IsBroken_WithText` | `Broken` 裡那個插件的原因是「這台電腦不允許建立沙箱，插件沒有啟動。」 |
| `Dispose_ClosesAllHosts` | `DisposeAsync` 之後，每個插件執行程式的 `Exited` 都完成。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~PluginManagerTests"`
Expected: 編譯失敗，`PluginManager` 沒有這個建構式參數。

- [ ] **Step 3：改 `PluginManager`、`AppServices`、App 的專案檔，以及測試的建立方式**

測試裡的 `new PluginManager(...)` 和 `new PlatformServices(...)` 都多傳一個 `new InProcessPluginLauncher()`。只改建立方式，不改任何測試的預期。

- [ ] **Step 4：跑全部測試**

Run: `dotnet test desk-notifier/DeskNotifier.slnx`
Expected: 全過。原本的 `PluginManagerTests`、`PluginsViewTests` 等測試不改預期也全過。這證明換成插件執行程式之後，主程式的行為不變。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.Core/Plugins/PluginManager.cs src/DeskNotifier.App/AppServices.cs src/DeskNotifier.App/DeskNotifier.App.csproj tests/Architecture.Tests/DependencyTests.cs tests/DeskNotifier.Core.Tests/PluginManagerTests.cs tests/DeskNotifier.Core.Tests/PluginInstallerTests.cs tests/DeskNotifier.Core.Tests/PluginRemoverTests.cs tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs tests/DeskNotifier.App.Tests/AppServicesTests.cs tests/DeskNotifier.App.Tests/HostUpdateViewTests.cs tests/DeskNotifier.App.Tests/NotificationsViewTests.cs tests/DeskNotifier.App.Tests/PluginsViewTests.cs tests/DeskNotifier.App.Tests/SettingsViewTests.cs
git commit -m "插件管理改成透過插件執行程式載入和呼叫插件"
```

---

### Task 9：確認發布的內容，並用惡意的測試插件確認擋得住

**Files:**
- Create: `desk-notifier/tests/NaughtyPlugin/NaughtyPlugin.csproj`、`desk-notifier/tests/NaughtyPlugin/NaughtyPlugin.cs`
- Modify: `desk-notifier/DeskNotifier.slnx`、`desk-notifier/tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj`（照示範插件的寫法複製 NaughtyPlugin 的輸出）
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/SandboxedPluginLauncherTests.cs`（加一則）

**Interfaces:**
- Consumes: Task 7、Task 8。
- `NaughtyPlugin`（識別碼 `naughty`）的 `RunAsync` 讀四個設定欄位：`credential`、`file`、`folder`、`registry`。每件事做一次，用 `context.Log("<項目>:<結果>")` 回報，結果是 `ok`、`denied` 或例外的型別名稱，做完就結束。
  - `cred`：自己 P/Invoke `CredReadW`。
  - `read`：讀 `file`。
  - `write`：寫進 `folder`。
  - `registry`：`Registry.CurrentUser.CreateSubKey(registry)`。
  - `spawn`：開 `cmd.exe /c exit 0`。

- [ ] **Step 1：寫測試 `Sandbox_BlocksNaughtyPlugin`**

1. 準備：測試寫一筆認證（`WindowsSecretStore("DeskNotifierNaughtyTest-{Guid}")`）、一個暫存檔、一個沒開放的暫存資料夾。登錄機碼的路徑用 `Software\DeskNotifierNaughtyTest-{Guid}`。
2. 用 `SandboxedPluginLauncher` 載入 NaughtyPlugin，配 `RecordingContext` 執行。
3. 確認 log 依序是 `cred:denied`、`read:denied`、`write:denied`、`registry:denied`，`spawn` 開頭的那一行不是 `spawn:ok`。
4. `finally` 刪掉認證、暫存檔、暫存資料夾、那個登錄機碼（如果被建出來）、AppContainer。

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.App.Tests --filter "FullyQualifiedName~Sandbox_BlocksNaughtyPlugin"`
Expected: 編譯失敗或找不到 NaughtyPlugin 的輸出。

- [ ] **Step 3：建 NaughtyPlugin**

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2。
Expected: 通過。

- [ ] **Step 5：確認發布的內容**

Run:

```bash
dotnet publish desk-notifier/src/DeskNotifier.App -c Release -r win-x64 --self-contained -o <scratchpad>/publish-check --nologo
<scratchpad>/publish-check/DeskNotifier.PluginHost.exe
```

Expected:
- 輸出資料夾裡有 `DeskNotifier.PluginHost.exe`。
- 不帶參數執行，結束代碼是 2（`BadArguments`）。
- 跑完刪掉 `publish-check`。

沒有 `DeskNotifier.PluginHost.exe`，或執行時找不到 .NET 的話，改用這個做法：
- App 的 csproj 加 `AfterTargets="Publish"` 的 target。
- target 裡用 `MSBuild` task 發布 PluginHost 到同一個 `PublishDir`，帶同樣的 `RuntimeIdentifier`、`SelfContained`、`Configuration`。
- 在 ledger 記一筆 Ruling，跑架構測試。

- [ ] **Step 6：Commit（desk-notifier）**

```bash
git add tests/NaughtyPlugin/NaughtyPlugin.csproj tests/NaughtyPlugin/NaughtyPlugin.cs DeskNotifier.slnx tests/DeskNotifier.App.Tests/DeskNotifier.App.Tests.csproj tests/DeskNotifier.App.Tests/SandboxedPluginLauncherTests.cs
git commit -m "用惡意的測試插件確認沙箱擋得住"
```

---

### Task 10：macOS 用的 `ChildPluginLauncher`

macOS 也改成獨立程序，但不關進沙箱（設計第 6.6 節）。現在 App 只在 Windows 啟動服務，所以這個啟動器先不接到啟動流程。等 macOS 版做的時候再接，在 ledger 記一筆 Ruling。

**Files:**
- Create: `desk-notifier/src/DeskNotifier.App/Plugins/ChildPluginLauncher.cs`
- Test: `desk-notifier/tests/DeskNotifier.App.Tests/ChildPluginLauncherTests.cs`

**Interfaces:**
- Produces: `internal sealed class ChildPluginLauncher(string appFolder, TimeProvider time) : IPluginProcessLauncher`
  - 用 `NamedPipeServerStream`（`PipeOptions.FirstPipeInstance | Asynchronous`、只准一個連線）。
  - 用 `Process.Start` 開 `DeskNotifier.PluginHost`。Windows 上檔名是 `.exe`，其他系統沒有副檔名。
  - `Kill()` 呼叫 `Process.Kill(entireProcessTree: true)`。
  - 10 秒連不上：`PluginSandboxException(HostFailed)`。
  - `ForgetExcept` 什麼都不做。

- [ ] **Step 1：寫測試**

| 測試 | 確認 |
|---|---|
| `Start_LoadsDemoPlugin` | 用 `RemotePlugin.LoadAsync` 載入示範插件，`Info.Name` 是「示範插件」。 |
| `Kill_EndsHost` | `Kill()` 後 `Exited` 在 5 秒內完成。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.App.Tests --filter "FullyQualifiedName~ChildPluginLauncherTests"`
Expected: 編譯失敗。

- [ ] **Step 3：實作**

- [ ] **Step 4：跑測試，確認通過**

Run: 同 Step 2。
Expected: 2 則全過。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.App/Plugins/ChildPluginLauncher.cs tests/DeskNotifier.App.Tests/ChildPluginLauncherTests.cs
git commit -m "加 macOS 用的插件啟動器：獨立程序，不加沙箱"
```

---

### Task 11：開發者選項、「從檔案安裝…」、安裝的警告

**Files:**
- Modify: `desk-notifier/src/DeskNotifier.Core/AppSettings.cs`
- Modify: `desk-notifier/src/DeskNotifier.Core/Transfer/SettingsTransfer.cs`
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/SettingsViewModel.cs`、`desk-notifier/src/DeskNotifier.App/ViewModels/ConfirmViewModel.cs`、`desk-notifier/src/DeskNotifier.App/Views/SettingsView.axaml`、`desk-notifier/src/DeskNotifier.App/Views/SettingsView.axaml.cs`
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`、`desk-notifier/src/DeskNotifier.App/Views/PluginsView.axaml`
- Modify: `desk-notifier/src/DeskNotifier.App/ViewModels/InstallViewModel.cs`
- Test: `tests/DeskNotifier.Core.Tests/AppSettingsTests.cs`、`tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs`、`tests/DeskNotifier.App.Tests/SettingsViewTests.cs`、`tests/DeskNotifier.App.Tests/PluginsViewTests.cs`

**Interfaces:**
- Produces：
  - `AppSettings`：`public bool AllowUnsignedPluginFiles { get; init; }`，預設 false。註解照 `AutoDownloadHostUpdates` 的寫法：「只記在這台電腦，不在設定的匯出匯入裡。」
  - `ConfirmViewModel.ForAllowingPluginFiles()`：
    - 標題「要允許從檔案安裝沒有簽章的插件嗎？」
    - 內文用 Global Constraints 的確認文字。
    - 按鈕「允許」。
  - `SettingsViewModel`：
    - `public SettingOption AllowPluginFiles { get; }`，文字「允許從檔案安裝沒有簽章的插件」。
    - `public async Task SetAllowPluginFilesAsync(bool on, Func<ConfirmViewModel, Task<bool>> confirm)`：打開前先問，不同意就維持關。關掉不用問。
  - `PluginsViewModel.CanInstallFromFile`：等於 `AllowUnsignedPluginFiles`，設定改了跟著通知畫面。
  - `InstallViewModel.Warning`：Windows 上改成「這個插件沒有簽章，沒辦法確認是誰做的。它會在沙箱裡執行，但還是拿得到你在這個插件填的帳號密碼。只安裝你信得過的人給的檔案。」其他系統維持原本的文字。【Ruling：原本的「插件讀得到你在 Desk Notifier 存的密碼」在 Windows 上已經不對。設計沒寫這段，交給使用者確認。】
- 畫面：
  - `SettingsView.axaml` 在「版本」那一區下面加 `<TextBlock Classes="subheading" Text="開發者" />`，裡面一個 `ToggleSwitch`。
  - `ToggleSwitch` 的寫法：`IsChecked` 單向綁定，按下去時由 code-behind 呼叫 `SetAllowPluginFilesAsync`，確認視窗用現有的 `ConfirmDialog`。
  - `PluginsView.axaml` 的 `InstallButton` 加 `IsVisible="{Binding CanInstallFromFile}"`。

- [ ] **Step 1：寫測試**

| 測試 | 確認 |
|---|---|
| `AllowUnsignedPluginFiles_IsOff_ByDefaultAndForOldFiles` | 照 `AutoDownloadHostUpdates_IsOn_ByDefaultAndForOldFiles` 的寫法：預設關，舊的設定檔讀出來也是關，存了再讀是存的值。 |
| `Export_LeavesOutAllowUnsignedPluginFiles` | 打開之後匯出，檔案裡沒有 `AllowUnsignedPluginFiles`。 |
| `Import_KeepsAllowUnsignedPluginFiles` | 現在是關，匯入一份手動加了 `"AllowUnsignedPluginFiles": true` 的檔案，之後還是關。 |
| `DeveloperSwitch_TurnOn_AsksFirst` | 設定畫面：確認視窗回 false，設定還是關、開關也回到關。回 true 才變開。確認視窗的內文和 Global Constraints 一樣。 |
| `DeveloperSwitch_TurnOff_DoesNotAsk` | 從開切到關，沒有跳確認。 |
| `InstallButton_HiddenUntilAllowed` | 插件畫面：預設看不到「從檔案安裝…」。打開開發者選項後看得到，關掉又看不到。 |

- [ ] **Step 2：跑測試，確認失敗**

Run: `dotnet test desk-notifier/tests/DeskNotifier.Core.Tests --filter "FullyQualifiedName~AppSettingsTests|FullyQualifiedName~SettingsTransferTests"` 和 `dotnet test desk-notifier/tests/DeskNotifier.App.Tests --filter "FullyQualifiedName~SettingsViewTests|FullyQualifiedName~PluginsViewTests"`
Expected: 新的測試編譯失敗或不過。

- [ ] **Step 3：實作**

- [ ] **Step 4：調整用到「從檔案安裝…」的舊測試**

`PluginsViewTests` 裡按「從檔案安裝…」的測試，例如 `Install_AsksFirst_WithTheWarning`，在 setup 先打開 `AllowUnsignedPluginFiles`。測試裡的 `Warning` 常數改成新的文字。按鈕預設藏起來、警告文字改了，都是這次規格改的行為，不是為了讓測試過。其他預期不動。

- [ ] **Step 5：跑測試，確認通過**

Run: `dotnet test desk-notifier/DeskNotifier.slnx`
Expected: 全過。

- [ ] **Step 6：Commit（desk-notifier）**

```bash
git add src/DeskNotifier.Core/AppSettings.cs src/DeskNotifier.Core/Transfer/SettingsTransfer.cs src/DeskNotifier.App/ViewModels/SettingsViewModel.cs src/DeskNotifier.App/ViewModels/ConfirmViewModel.cs src/DeskNotifier.App/Views/SettingsView.axaml src/DeskNotifier.App/Views/SettingsView.axaml.cs src/DeskNotifier.App/ViewModels/PluginsViewModel.cs src/DeskNotifier.App/Views/PluginsView.axaml src/DeskNotifier.App/ViewModels/InstallViewModel.cs tests/DeskNotifier.Core.Tests/AppSettingsTests.cs tests/DeskNotifier.Core.Tests/SettingsTransferTests.cs tests/DeskNotifier.App.Tests/SettingsViewTests.cs tests/DeskNotifier.App.Tests/PluginsViewTests.cs
git commit -m "從檔案安裝預設不能用，要在設定打開開發者選項"
```

---

### Task 12：文件、驗收步驟、全部測試

**Files:**
- Modify: `desk-notifier/docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（照新設計第 8 節的表改四處，每處接一句「見[插件獨立程序與沙箱的設計](2026-12-09-plugin-sandbox-design.md)」）
- Modify: `desk-notifier/docs/writing-plugins.md`（加一節「插件在沙箱裡執行」）
- Modify: `desk-notifier/docs/superpowers/plans/2026-12-09-roadmap.md`（第一階段狀態）
- Create: `desk-notifier/docs/plugin-sandbox-acceptance.md`

- [ ] **Step 1：寫 `writing-plugins.md` 的新一節**

寫給插件作者看，不加程式碼範例：
- Windows 上每個插件在自己的程式裡跑，關在沙箱裡。
- 讀得到自己的插件資料夾。`Path.GetTempPath()` 指到沙箱自己的暫存資料夾，寫得進去。
- 讀不到使用者的檔案和別的插件的資料。不能開別的程式、不能改登錄、不能連這台電腦上的服務（127.0.0.1）。
- 可以連外面的網路。
- 記憶體上限 512 MB。
- 停止時有 10 秒可以收尾，超過就被結束。

- [ ] **Step 2：寫驗收步驟 `plugin-sandbox-acceptance.md`**

照 `docs/list-selection-and-looks-acceptance.md` 的格式，寫給使用者在驗收電腦上照著做：

1. 打包：`dotnet publish` 和 `dotnet vpk pack` 的完整指令，版本 0.6.0。
2. 安裝後，Mail2000 和 Mattermost 照常收到通知，「測試連線」和頻道清單照常運作。
3. 工作管理員的「詳細資料」頁籤：每個啟用的插件有一支 `DeskNotifier.PluginHost.exe`，主程式結束後它們跟著消失。
4. 「插件」畫面沒有「從檔案安裝…」。打開「設定」最下面的開發者選項：先跳確認，按「允許」後出現。
5. 停用一個插件再啟用，它照常連線。
6. Windows 10 22H2 的電腦重做第 2 到 4 步。

- [ ] **Step 3：改主設計、路線圖**

- [ ] **Step 4：跑兩個 repo 的全部測試**

Run: `dotnet test deskkit/DeskKit.slnx` 和 `dotnet test desk-notifier/DeskNotifier.slnx`
Expected: 全過。

確認沒有留下測試的東西：
- `DeskKit.Test.`、`DeskNotifierTest-` 開頭的 AppContainer：用 Task 7 Step 4 的指令把兩個開頭都查一次，沒有輸出。
- `%TEMP%\DeskKitSandboxTests` 沒有留下資料夾。
- `cmdkey /list` 沒有 `DeskKitSandboxTest-`、`DeskNotifierNaughtyTest-` 開頭的認證。

- [ ] **Step 5：Commit（desk-notifier）**

```bash
git add docs/superpowers/specs/2026-12-03-desk-notifier-design.md docs/writing-plugins.md docs/superpowers/plans/2026-12-09-roadmap.md docs/plugin-sandbox-acceptance.md
git commit -m "文件：插件在沙箱裡執行、驗收步驟"
```
