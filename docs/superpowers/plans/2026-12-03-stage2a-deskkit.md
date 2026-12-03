# 第二階段 A：共用函式庫 DeskKit Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把桌面程式都會用到的功能做成四個獨立的函式庫，Desk Notifier 是第一個使用者，以後的專案可以單獨拿去用。

**Architecture:** 四個函式庫，依「會帶進什麼依賴」切開：`DeskKit.Forms`（設定欄位的定義）和 `DeskKit.Core`（存檔、背景工作、載入插件）不裝任何第三方套件。`DeskKit.Platform` 放作業系統功能。`DeskKit.UI` 放畫面元件。誰可以用誰由自動測試把關。

**Tech Stack:** C#、.NET 10、Avalonia 12.2.1、Avalonia.Labs.Notifications 12.2.0、CommunityToolkit.Mvvm 8.4.2、Microsoft.Win32.SystemEvents 11.0.0、xunit.v3 4.0.3、Avalonia.Headless 12.2.1、Microsoft.Extensions.TimeProvider.Testing 11.0.1

**Spec:** `docs/superpowers/specs/2026-12-03-desk-notifier-design.md`（第 8、9、10 節，第 6 節的「外觀」）

做完後接著做 `docs/superpowers/plans/2026-12-03-stage2-main-app.md`（第二階段 B：主程式）。

## Global Constraints

- `libs/` 裡的程式、文件、測試都不能出現 `DeskNotifier`、`Mattermost`、`Mail2000`，也不能有「通知清單」「補漏」這類只有 Desk Notifier 才有的概念。
- 只做 Desk Notifier 現在用得到的功能，不加「以後可能會用到」的選項。
- `DeskKit.Forms` 和 `DeskKit.Core` 不能有任何 `PackageReference`。
- 公開的類別和方法都要有 XML 註解，寫給沒看過原始碼的人：做什麼、什麼時候會丟例外、能不能從多個執行緒呼叫。這是對外公用的 API，適用使用者規定的例外。其他註解只寫「為什麼」。
- 給人看的文字用繁體中文。
- 時間一律透過 `TimeProvider`，不用 `DateTime.Now` 和 `Task.Delay(TimeSpan)`。
- 密碼不能出現在 `ToString()`、例外訊息、log。
- repo 會公開，不能出現公司名稱、公司網址、主機位址、真實帳號。
- `TargetFramework` 是 `net10.0`，`Nullable` 和 `TreatWarningsAsErrors` 已經在 `Directory.Build.props` 開啟。
- commit 只能在 `feature/stage2-main-app` 分支，從 `feature/stage1-feasibility` 開出來。一律列出檔名，不用 `git add -A`。不 push。
- commit 前確認 `git var GIT_AUTHOR_IDENT` 是 `Mukula1221`。
- commit 訊息結尾加上 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`。

## Review Focus

1. 存檔存到一半，程式被關掉或電腦斷電。下次讀到的要是完整的舊內容或新內容，不能是壞掉的檔案。（Task 2）
2. 背景工作不理會停止的要求，或在第一個 `await` 之前就卡住。呼叫端不能跟著卡死。（Task 3）
3. 插件資料夾裡有一個壞掉的 DLL。其他插件要照常載入。（Task 4）
4. 使用者在工作管理員關掉了開機啟動。程式要讀到真實狀態，不能以為還開著。（Task 5）
5. 使用者的顏色設定和視窗大小讓文字看不清楚或被切掉。（Task 6、Task 7）

## 檔案結構

```
libs/
  Directory.Build.props         套件的共同資訊（版本 0.1.0、作者、授權）
  DeskKit.Forms/
  DeskKit.Core/
    Storage/                    存檔
    Secrets/                    存密碼的介面
    Work/                       背景工作
    Plugins/                    載入插件
    Toasts/                     系統通知的介面
    Look/                       外觀的設定值
  DeskKit.Platform/
  DeskKit.UI/
    Look/                       配色和三種風格
    Forms/                      依欄位產生表單
  （每個函式庫都有自己的 README.md）
tests/
  Architecture.Tests/           檢查誰用了誰
  DeskKit.Forms.Tests/、DeskKit.Core.Tests/、DeskKit.Platform.Tests/、DeskKit.UI.Tests/
```

---

### Task 1: 架構規則和 DeskKit.Forms

**Files:**
- Create: `LICENSE`（MIT，著作權人 `Mukula1221`）、`libs/Directory.Build.props`
- Create: `libs/DeskKit.Forms/DeskKit.Forms.csproj`、`SettingField.cs`、`FieldValues.cs`、`FormRules.cs`
- Create: `tests/Architecture.Tests/Architecture.Tests.csproj`、`tests/DeskKit.Forms.Tests/DeskKit.Forms.Tests.csproj`
- Modify: `DeskNotifier.slnx`
- Test: `tests/Architecture.Tests/DependencyTests.cs`、`tests/DeskKit.Forms.Tests/FieldValuesTests.cs`、`FormRulesTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace DeskKit.Forms;

public enum FieldKind { Text, Url, Secret, Choice, Toggle, MultiChoice }
public sealed record FieldChoice(string Value, string Label);
public sealed record FieldCondition(string Key, string Value);

public sealed record SettingField(string Key, string Label, FieldKind Kind)
{
    public string? Help { get; init; }
    public string Default { get; init; } = "";
    public bool IsRequired { get; init; }
    public bool IsIdentity { get; init; }                      // 屬於個人身分，分享設定時可以拿掉
    public IReadOnlyList<FieldChoice> Choices { get; init; }   // 預設是空的
    public bool LoadsChoices { get; init; }                    // 選項要在執行時才取得
    public FieldCondition? VisibleWhen { get; init; }
    public bool IsVisible(IReadOnlyDictionary<string, string> values);
}

// 勾選存成 "true"／"false"，多選存成 JSON 字串陣列
public sealed class FieldValues(IReadOnlyDictionary<string, string> values, Func<string, string?> readSecret)
{
    public string Text(string key);
    public bool Toggle(string key);
    public IReadOnlyList<string> List(string key);
    public Uri Url(string key);                                // 不是 https 就丟 FormatException
    public string? Secret(string key);
}

public sealed record FieldProblem(string FieldKey, string Message);

public static class FormRules
{
    // hasSecret 回答某個密碼欄位是不是已經有值（以前存的或這次輸入的）
    public static IReadOnlyList<FieldProblem> Check(
        IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values, Func<string, bool> hasSecret);
}
```

- [ ] **Step 1: 開分支**

```bash
git switch -c feature/stage2-main-app
git var GIT_AUTHOR_IDENT
```

Expected: 開頭是 `Mukula1221`。

- [ ] **Step 2: 寫會失敗的架構測試**

`DependencyTests` 讀 `libs/` 和 `src/` 底下每一個 `.csproj` 的 `ProjectReference` 和 `PackageReference`，和這張表比對：

| 專案 | 可以用的專案 | 可以裝的套件 |
|---|---|---|
| `DeskKit.Forms` | 無 | 無 |
| `DeskKit.Core` | 無 | 無 |
| `DeskKit.Platform` | `DeskKit.Core` | `Microsoft.Win32.SystemEvents` |
| `DeskKit.UI` | `DeskKit.Core`、`DeskKit.Forms` | `Avalonia`、`Avalonia.Themes.Fluent`、`Avalonia.Labs.Notifications`、`CommunityToolkit.Mvvm` |
| `DeskNotifier.PluginSdk` | `DeskKit.Forms` | 無 |
| `DeskNotifier.Core` | `DeskNotifier.PluginSdk`、`DeskKit.Core` | 無 |
| `DeskNotifier.App` | 全部 | `Avalonia.Desktop`、`CommunityToolkit.Mvvm` |

```csharp
[Fact] public void EveryProject_UsesOnlyWhatItMay();          // 訊息要寫出哪個專案多用了什麼
[Fact] public void EveryProject_IsInTheTable();               // 新增專案卻沒有登記就失敗
[Fact] public void Libraries_DoNotMentionTheProduct();        // libs/ 的 .cs、.axaml、.md 都找不到 Global Constraints 列的三個名稱
```

- [ ] **Step 3: 寫會失敗的 Forms 測試**

```csharp
private static FieldValues Values(params (string Key, string Value)[] pairs) =>
    new(pairs.ToDictionary(p => p.Key, p => p.Value), key => key == "password" ? "s3cret" : null);

[Fact] public void Toggle_IsTrue_OnlyForTrue() { Assert.True(Values(("a", "true")).Toggle("a")); Assert.False(Values(("a", "")).Toggle("a")); Assert.False(Values().Toggle("a")); }
[Fact] public void List_ReadsJsonArray() => Assert.Equal(["x,1", "y"], Values(("a", """["x,1","y"]""")).List("a"));
[Fact] public void List_IsEmpty_WhenMissing() => Assert.Empty(Values().List("a"));
[Fact] public void Url_RejectsHttp() => Assert.Throws<FormatException>(() => Values(("a", "http://example.com")).Url("a"));
[Fact] public void ToString_DoesNotShowSecrets() => Assert.DoesNotContain("s3cret", Values(("a", "b")).ToString());

// 欄位：login（Choice）、account（必填，login 是 password 時顯示）、token（Secret，必填，login 是 token 時顯示）、server（Url，必填）
[Fact] public void Check_FindsMissingRequiredFields();        // account 的訊息是「必填」
[Fact] public void Check_IgnoresHiddenFields();               // login 是 token 時，不管 account
[Fact] public void Check_AcceptsASecretThatIsAlreadySaved();
[Theory, InlineData("http://example.com"), InlineData("example"), InlineData("ftp://example.com")]
public void Check_RejectsAddressesThatAreNotHttps(string address);   // 「只接受 https 開頭的網址」
[Fact] public void Check_RejectsAChoiceThatDoesNotExist();    // LoadsChoices 的欄位不檢查
```

- [ ] **Step 4: 執行測試，確認失敗**

Run: `dotnet test --solution DeskNotifier.slnx`
Expected: 編譯失敗，找不到 `FieldValues`。

- [ ] **Step 5: 實作**，再執行同一個指令，Expected: 全部通過。

- [ ] **Step 6: Commit**，訊息：`feat: 加入 DeskKit.Forms 與架構規則測試`

---

### Task 2: DeskKit.Core 的存檔和 log

**Files:**
- Create: `libs/DeskKit.Core/DeskKit.Core.csproj`、`Storage/AtomicFile.cs`、`Storage/JsonStore.cs`、`Storage/EncryptedFile.cs`、`Storage/FileLog.cs`
- Create: `Secrets/ISecretStore.cs`、`Secrets/MemorySecretStore.cs`、`Secrets/SecretKey.cs`
- Create: `tests/DeskKit.Core.Tests/DeskKit.Core.Tests.csproj`
- Test: `AtomicFileTests.cs`、`JsonStoreTests.cs`、`EncryptedFileTests.cs`、`FileLogTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace DeskKit.Core.Storage;

public static class AtomicFile
{
    public static void Write(string path, ReadOnlySpan<byte> content);   // 資料夾不存在就建立
}

// 檔案壞掉時改名成 {檔名}.broken{副檔名}，用 defaultValue 重新開始
public sealed class JsonStore<T>(string path, T defaultValue) where T : class
{
    public T Current { get; }
    public bool WasBroken { get; }
    public event Action? Changed;
    public void Update(Func<T, T> change);
}

public sealed class EncryptedFile(string path, byte[] key)
{
    public byte[]? Read();               // 沒有檔案是 null。內容被改過或金鑰不對就丟 CryptographicException
    public void Write(ReadOnlySpan<byte> content);
}

public sealed class FileLog(string folder, TimeProvider time, int keepDays = 7)
{
    public void Write(string source, string message);
    public void Write(string source, Exception error);
}

namespace DeskKit.Core.Secrets;

public interface ISecretStore
{
    string? Read(string name);
    void Write(string name, string value);
    void Delete(string name);            // 沒有這個名稱時不做任何事
}
public sealed class MemorySecretStore : ISecretStore;      // 給測試和示範用
public static class SecretKey { public static byte[] GetOrCreate(ISecretStore secrets, string name); }   // 32 bytes 亂數
```

- [ ] **Step 1: 寫會失敗的測試**（每個測試用自己的暫存資料夾）

```csharp
[Fact] public void Write_ReplacesTheWholeFile();                  // 先寫長的再寫短的，後面沒有殘留
[Fact] public void HalfWrittenTempFile_DoesNotAffectTheRealFile(); // 資料夾裡留著寫了一半的暫存檔，讀到的還是舊內容，也能再寫入
[Fact] public async Task ConcurrentWrites_LeaveOneCompleteVersion();  // 20 個工作同時寫，結果是其中一份完整內容

[Fact] public void Update_IsKept_AfterRestart();
[Fact] public void BrokenFile_StartsOver_AndKeepsTheOldFile();    // 內容是 "{ not json"，WasBroken 是 true，舊檔在 settings.broken.json
[Fact] public void OlderFile_StillLoads();                        // 少了的欄位用預設值，多的欄位略過
[Fact] public void Changed_IsRaised_AfterTheFileIsWritten();
[Fact] public void Update_ThatFailsToWrite_KeepsTheOldValue();    // 把路徑換成資料夾讓寫入失敗，Current 不變，例外往上拋

[Fact] public void Encrypted_CanBeReadBack();
[Fact] public void Encrypted_HidesTheContent();                   // 檔案裡找不到原文的 UTF-8 bytes
[Fact] public void Encrypted_SameContentTwice_LooksDifferent();   // 每次換新的 nonce
[Fact] public void Encrypted_WrongKey_Throws();
[Fact] public void Encrypted_ChangedByOneByte_Throws();
[Fact] public void SecretKey_IsCreatedOnce();                     // 第二次拿到一樣的 32 bytes

[Fact] public void Log_DeletesFilesOlderThanTheLimit();           // 用 FakeTimeProvider，留下第 7 天的，刪掉第 8 天的
[Fact] public void Log_WritesExceptionTypeMessageAndStack();
[Fact] public void Log_ThatCannotWrite_DoesNotCrashTheProgram();  // log 資料夾的位置被一個檔案佔住
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskKit.Core.Tests/DeskKit.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `AtomicFile`。

- [ ] **Step 3: 實作**

- `AtomicFile` 先寫到同一個資料夾的隨機檔名，用 `FileStream.Flush(flushToDisk: true)` 確定寫進磁碟，再用 `File.Move(overwrite: true)` 換掉舊檔。
- `EncryptedFile` 用 `AesGcm`，檔案內容依序是 1 byte 格式版本、12 bytes nonce、16 bytes 驗證碼、密文。
- `FileLog` 的檔名是 `yyyy-MM-dd.log`。寫不進去時改寫到 `System.Diagnostics.Trace`，因為 log 失敗不該讓程式跟著壞掉。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: DeskKit.Core 加入安全存檔與 log`

---

### Task 3: DeskKit.Core 的背景工作

**Files:**
- Create: `libs/DeskKit.Core/Work/Supervisor.cs`、`SupervisorOptions.cs`、`WorkState.cs`
- Test: `tests/DeskKit.Core.Tests/SupervisorTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace DeskKit.Core.Work;

public enum FailureKind
{
    Retry,    // 暫時的問題，等一下再試，不限次數
    GiveUp,   // 再試也沒用，停下來等人處理
    Crash,    // 沒有預期的錯誤，連續太多次就停下來
}

public enum WorkCondition { Stopped, Starting, Running, Waiting, GaveUp, Crashed }
public sealed record WorkState(WorkCondition Condition, Exception? Error = null);

public sealed record SupervisorOptions
{
    public Func<Exception, FailureKind> Classify { get; init; }            // 預設全部是 Crash
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; }              // 預設 5、15、30、60、120、300 秒，用完後重複最後一個
    public int MaxCrashes { get; init; } = 5;
    public TimeSpan HealthyAfter { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

public interface IWorkSignal { void ReportRunning(); }                     // 工作開始正常運作時呼叫

public sealed class Supervisor(
    Func<IWorkSignal, CancellationToken, Task> work, SupervisorOptions options, TimeProvider time) : IAsyncDisposable
{
    public WorkState State { get; }
    public event Action<WorkState>? StateChanged;
    public void Start();                 // 已經在執行時不做任何事。GaveUp 和 Crashed 之後可以再呼叫
    public void RetryNow();              // 只在 Waiting 時有作用
    public Task StopAsync();             // 最多等 StopTimeout
}
```

- [ ] **Step 1: 寫會失敗的測試**（時間用 `FakeTimeProvider`，工作用可以指定每一次行為的假工作）

```csharp
[Fact] public async Task ReportRunning_ChangesTheState();
[Fact] public async Task Retry_WaitsLongerEachTime();             // 連續 8 次失敗，間隔是 5、15、30、60、120、300、300 秒
[Fact] public async Task AfterRunning_DelaysStartOver();
[Fact] public async Task RetryNow_DoesNotWait();
[Fact] public async Task GiveUp_IsNeverRetried();                 // 過 24 小時，還是只執行過 1 次
[Fact] public async Task RetryNow_DoesNotRestartAfterGiveUp();
[Fact] public async Task Start_AfterGiveUp_TriesAgain();
[Fact] public async Task FiveCrashesInARow_StopTheWork();         // State 是 Crashed，執行過 5 次
[Fact] public async Task CrashesFarApart_DoNotAddUp();            // 每次正常運作超過 10 分鐘才當掉
[Fact] public async Task WorkThatReturnsEarly_CountsAsACrash();
[Fact] public async Task Stop_ReturnsWithinTheTimeout_EvenIfTheWorkIgnoresIt();
[Fact] public async Task WorkThatBlocksBeforeItsFirstAwait_DoesNotBlockStart();
[Fact] public async Task LateResultAfterStop_DoesNotChangeTheState();
[Fact] public async Task StartAndStopFromManyThreads_NeverRunTwoAtOnce();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskKit.Core.Tests/DeskKit.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `Supervisor`。

- [ ] **Step 3: 實作**

工作用 `Task.Run` 執行。停止逾時後放棄那一次的工作，之後它回報什麼都不理會。`StateChanged` 在 lock 外面觸發，`StateChanged` 丟的例外往上拋給觸發它的那一方，不影響下一次重試。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: DeskKit.Core 加入背景工作的重試與停止`

---

### Task 4: DeskKit.Core 的插件載入

**Files:**
- Create: `libs/DeskKit.Core/Plugins/PluginLoader.cs`
- Create: `tests/TestPlugins/Greeter/`、`tests/TestPlugins/Contract/`（測試用的假插件和約定）
- Test: `tests/DeskKit.Core.Tests/PluginLoaderTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace DeskKit.Core.Plugins;

public sealed record LoadedPlugin<T>(string FolderName, T? Plugin, Exception? Error) where T : class;

// sharedAssemblies 是主程式和插件共用的約定，一定要用主程式已經載入的那一份，不然型別對不起來
public sealed class PluginLoader<T>(params Assembly[] sharedAssemblies) where T : class
{
    // 每個子資料夾一個插件，主檔是 {資料夾名稱}.dll，裡面要剛好有一個實作 T、可以不帶參數建立的公開類別
    public IReadOnlyList<LoadedPlugin<T>> LoadAll(string pluginsFolder);
}
```

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void LoadsAPlugin_FromItsOwnFolder();
[Fact] public void PluginsWithDifferentVersionsOfTheSameLibrary_BothWork();  // 兩個插件各自帶一份不同版本的 Helper.dll
[Fact] public void BrokenFile_DoesNotStopTheOthers();             // bad/bad.dll 是亂碼，Error 不是 null，其他照常
[Fact] public void PluginThatThrowsInItsConstructor_IsReported();
[Fact] public void FolderWithoutAMatchingClass_IsReported();
[Fact] public void MissingFolder_MeansNoPlugins();
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskKit.Core.Tests/DeskKit.Core.Tests.csproj`
Expected: 編譯失敗，找不到 `PluginLoader`。

- [ ] **Step 3: 實作**，每個插件用自己的 `AssemblyLoadContext`，用 `AssemblyDependencyResolver` 找它附帶的函式庫。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: DeskKit.Core 加入插件載入`

---

### Task 5: DeskKit.Platform

**Files:**
- Create: `libs/DeskKit.Platform/DeskKit.Platform.csproj`、`WindowsSecretStore.cs`、`IStartupRegistration.cs`、`WindowsStartup.cs`、`SingleInstance.cs`、`WakeMonitor.cs`
- Create: `tests/DeskKit.Platform.Tests/DeskKit.Platform.Tests.csproj`
- Test: `WindowsSecretStoreTests.cs`、`WindowsStartupTests.cs`、`SingleInstanceTests.cs`、`WakeMonitorTests.cs`

**Interfaces:**
- Consumes: `ISecretStore`
- Produces:

```csharp
namespace DeskKit.Platform;

[SupportedOSPlatform("windows")]
public sealed class WindowsSecretStore(string appName) : ISecretStore;     // 名稱是 "{appName}/{name}"

public interface IStartupRegistration { bool IsEnabled { get; } void Set(bool isEnabled); }

[SupportedOSPlatform("windows")]
public sealed class WindowsStartup(string appName, string executablePath, string arguments) : IStartupRegistration;

public sealed class SingleInstance : IDisposable
{
    public static SingleInstance? TryStart(string appName, Action onStartedAgain);   // 已經有一個在執行時是 null
}

public interface IWakeMonitor : IDisposable { event Action? CameBack; }              // 電腦喚醒，或網路恢復
public sealed class WakeMonitor(TimeProvider time) : IWakeMonitor;
```

- [ ] **Step 1: 寫會失敗的測試**（非 Windows 用 `Assert.SkipUnless` 略過，`appName` 用隨機字串，測完清乾淨）

```csharp
[Fact] public void Secret_CanBeReadBack();                        // 值是 "密碼 p@ss\n123"，包含中文和換行
[Fact] public void Secret_IsReplaced();
[Fact] public void Secret_IsNull_WhenMissing();
[Fact] public void Secret_DeletedTwice_IsFine();
[Fact] public void Secrets_OfDifferentApps_DoNotMix();
[Fact] public void Secret_ThatIsTooLong_IsExplained();            // 超過 2560 bytes 丟 ArgumentException

[Fact] public void Startup_CanBeTurnedOnAndOff();
[Fact] public void Startup_TurnedOffInTaskManager_IsSeenAsOff();  // 在 StartupApproved\Run 寫入停用的值，IsEnabled 是 false
[Fact] public void Startup_TurnedOnAgain_ClearsTheTaskManagerBlock();
[Fact] public void Startup_PathWithSpaces_IsQuoted();

[Fact] public async Task StartingAgain_TellsTheRunningOne();
[Fact] public void ManyEventsWithin5Seconds_AreOneEvent();        // WakeMonitor 的合併規則，用 FakeTimeProvider
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskKit.Platform.Tests/DeskKit.Platform.Tests.csproj`
Expected: 編譯失敗，找不到 `WindowsSecretStore`。

- [ ] **Step 3: 實作**

- 密碼用 `advapi32` 的 `CredWriteW`、`CredReadW`、`CredDeleteW`，類型 `CRED_TYPE_GENERIC`，保存範圍 `CRED_PERSIST_LOCAL_MACHINE`，內容 UTF-8。找不到（錯誤碼 1168）回傳 `null`，其他錯誤丟 `Win32Exception`。
- 開機啟動寫在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`。工作管理員的停用狀態在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run`，第一個 byte 是奇數代表停用。
- `SingleInstance` 照 `probe/ShellTrial/SingleInstance.cs` 的做法。
- 喚醒用 `SystemEvents.PowerModeChanged` 的 `Resume`（只有 Windows），網路用 `NetworkChange.NetworkAddressChanged`。

- [ ] **Step 4: 執行測試，確認通過**，再 **Commit**，訊息：`feat: 加入 DeskKit.Platform`

---

### Task 6: DeskKit.UI 的外觀

**Files:**
- Create: `libs/DeskKit.Core/Look/Appearance.cs`
- Create: `libs/DeskKit.UI/DeskKit.UI.csproj`、`Look/Palette.cs`、`Look/LookManager.cs`、`Look/Styles.axaml`
- Create: `tests/DeskKit.UI.Tests/DeskKit.UI.Tests.csproj`、`HeadlessApp.cs`、`GalleryWindow.axaml`
- Test: `PaletteTests.cs`、`LookManagerTests.cs`、`GalleryTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace DeskKit.Core.Look;      // 放在 Core，設定檔才能存外觀，又不用依賴 Avalonia

public enum LookStyle { Cards, Lines, Compact }
public enum ColorMode { System, Light, Dark }
public enum AccentColor { Teal, Blue, Coral }
public sealed record Appearance(LookStyle Style, ColorMode Mode, AccentColor Accent)
{
    public static Appearance Default { get; }      // Cards、System、Teal
}

namespace DeskKit.UI.Look;

public sealed record PaletteColors(
    Color Background, Color Panel, Color Card, Color Text, Color Subtle, Color Line, Color Accent, Color AccentBackground);

public static class Palette
{
    public static Color Ok { get; }                // #1D9E75，不跟主題色
    public static PaletteColors Get(bool dark, AccentColor accent);
    public static double Contrast(Color a, Color b);
}

public sealed class LookManager(Window window)
{
    public PaletteColors Colors { get; }
    public void Apply(Appearance appearance);      // 馬上生效。Mode 是 System 時會跟著系統變
}
```

`Styles.axaml` 提供的樣式，名稱寫進 README：`Button.flat`、`Button.primary`、`RadioButton.chip`、`Button.item`（清單裡的一列）、`Border.tile`（圖示底色）、`TextBlock.heading`、`TextBlock.title`、`TextBlock.preview`、`TextBlock.caption`。

- [ ] **Step 1: 寫會失敗的測試**

配色值照設計文件第 6 節的配色表。`PaletteTests` 和切換外觀的測試從 `probe/ShellTrial.Tests` 搬過來改。整個測試類別共用一個 `HeadlessUnitTestSession`，`UseHeadlessDrawing` 設成 `false`。

```csharp
[Theory] public void EveryCombination_IsReadable(bool dark, AccentColor accent);   // 文字對比都在 4.5 以上，包含焦點的底色
[Fact] public Task Apply_ChangesColorsAtOnce();
[Fact] public Task SystemMode_FollowsTheSystem();
[Fact] public Task FocusedControls_ShowAnOutline_InEveryStyle();   // 焦點外框和背景的對比至少 3
[Fact] public Task Gallery_IsDrawn_InEveryLook();                  // 所有樣式放在同一個視窗，3 種風格 x 2 種明暗，存到 artifacts/looks/kit-{style}-{mode}.png
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskKit.UI.Tests/DeskKit.UI.Tests.csproj`
Expected: 編譯失敗，找不到 `Palette`。

- [ ] **Step 3: 實作**，樣式從 `probe/ShellTrial/Look/LookWindow.axaml` 整理出來。字型是 `Microsoft JhengHei UI, PingFang TC`，文字用灰階平滑。

- [ ] **Step 4: 執行測試，確認通過**，打開 6 張圖確認沒有文字被切掉。再 **Commit**，訊息：`feat: 加入 DeskKit.UI 的外觀`

---

### Task 7: DeskKit.UI 的表單、系統通知、圖示

**Files:**
- Create: `libs/DeskKit.Core/Toasts/IToastService.cs`
- Create: `libs/DeskKit.UI/Forms/FormModel.cs`、`Forms/FieldModel.cs`、`Forms/FormView.axaml`（含 `.axaml.cs`）、`ToastService.cs`、`BadgeIcon.cs`、`IFilePicker.cs`、`FilePicker.cs`
- Test: `tests/DeskKit.UI.Tests/FormViewTests.cs`、`BadgeIconTests.cs`

**Interfaces:**
- Consumes: `SettingField`、`FieldProblem`、`FieldChoice`
- Produces:

```csharp
namespace DeskKit.Core.Toasts;

public sealed record Toast(string Id, string Title, string Body);
public interface IToastService
{
    event Action<string>? Clicked;       // 參數是 Toast.Id
    void Show(Toast toast);              // 同一個 Id 再呼叫一次就是更新
    void Withdraw(string id);
}

namespace DeskKit.UI;

// 用 Avalonia.Labs.Notifications。系統通知不能用時 IsAvailable 是 false，Show 不做任何事
public sealed class ToastService : IToastService { public bool IsAvailable { get; } }

public static class BadgeIcon
{
    // shape 是 24x24 的 SVG path。badge 是右下角的小字，例如 "3" 或 "9+"，null 就不畫
    public static Bitmap Draw(Color background, string shape, string? badge);
}

public interface IFilePicker
{
    Task<string?> ReadTextAsync();                                  // 使用者取消時是 null
    Task<bool> WriteTextAsync(string suggestedName, string text);   // 使用者取消時是 false
}

namespace DeskKit.UI.Forms;

public sealed class FormModel : ObservableObject
{
    public FormModel(
        IReadOnlyList<SettingField> fields, IReadOnlyDictionary<string, string> values, Func<string, bool> hasSavedSecret,
        Func<string, CancellationToken, Task<IReadOnlyList<FieldChoice>>> loadChoices);
    public IReadOnlyDictionary<string, string> Values { get; }        // 不含密碼欄位
    public IReadOnlyDictionary<string, string> TypedSecrets { get; }  // 只有這次輸入的
    public bool HasChanges { get; }
    public void ShowProblems(IReadOnlyList<FieldProblem> problems);
}

public partial class FormView : UserControl;    // DataContext 是 FormModel
```

- [ ] **Step 1: 寫會失敗的測試**（用一份涵蓋六種欄位型別的假欄位清單）

```csharp
[Fact] public Task EveryKindOfField_HasAControl();
[Fact] public Task ConditionalFields_AppearAndDisappear();
[Fact] public Task SavedPassword_IsNeverShown();                  // 輸入框是空的，提示文字是「已儲存，要換才需要輸入」
[Fact] public Task TypedPassword_IsNotInValues();                 // 只在 TypedSecrets
[Fact] public Task Problems_AreShownUnderTheirField_AndClearedOnEdit();
[Fact] public Task Choices_AreLoadedOnRequest();                  // 按「載入清單」
[Fact] public Task Choices_ThatFailToLoad_ShowTheReason();        // loadChoices 丟例外時，顯示它的訊息，其他欄位照常可用
[Fact] public Task SavedChoice_ThatIsNotInTheList_IsKept();       // 以前選的頻道這次沒載入到，不能被清掉
[Fact] public Task HasChanges_IsFalse_AfterChangingBack();
[Fact] public Task Keyboard_CanFillInTheWholeForm();
[Fact] public Task Form_IsDrawn_InEveryLook();                    // 存到 artifacts/looks/form-{style}-{mode}.png
[Fact] public Task Badge_IsReadable_AndDiffersFromNoBadge();      // 存到 artifacts/looks/badge-*.png
```

- [ ] **Step 2: 執行測試，確認失敗**

Run: `dotnet test --project tests/DeskKit.UI.Tests/DeskKit.UI.Tests.csproj`
Expected: 編譯失敗，找不到 `FormModel`。

- [ ] **Step 3: 實作**，密碼輸入框用 `PasswordChar`。`ToastService` 照 `probe/ShellTrial/TrialApp.cs` 的用法，點擊事件送回畫面執行緒。

- [ ] **Step 4: 執行測試，確認通過**，打開表單和圖示的圖確認。再 **Commit**，訊息：`feat: DeskKit.UI 加入表單、系統通知與圖示`

---

### Task 8: 說明文件，並證明別的專案真的能用

**Files:**
- Create: `libs/DeskKit.Forms/README.md`、`libs/DeskKit.Core/README.md`、`libs/DeskKit.Platform/README.md`、`libs/DeskKit.UI/README.md`、`libs/README.md`
- Create: `samples/DeskKitSample/DeskKitSample.csproj`、`Program.cs`、`nuget.config`

**Interfaces:**
- Consumes: 四個函式庫打包後的 `.nupkg`
- Produces: 第二階段 B 可以開始

- [ ] **Step 1: 打包**

```bash
dotnet pack libs/DeskKit.Forms -c Release -o artifacts/packages
dotnet pack libs/DeskKit.Core -c Release -o artifacts/packages
dotnet pack libs/DeskKit.Platform -c Release -o artifacts/packages
dotnet pack libs/DeskKit.UI -c Release -o artifacts/packages
```

Expected: `artifacts/packages` 有四個 `0.1.0` 的 `.nupkg`，沒有警告。

- [ ] **Step 2: 寫範例專案**

`DeskKitSample` 是一支跟通知無關的小程式：「定時檢查磁碟剩餘空間」。它只用 `PackageReference` 安裝上面的套件，不參考任何原始碼，也不放進 `DeskNotifier.slnx`。它的 `nuget.config` 只有 nuget.org 和 `../../artifacts/packages`。

功能：用 `FormView` 設定磁碟和警告門檻、用 `JsonStore` 存設定、用 `Supervisor` 每 10 秒檢查一次、低於門檻用 `ToastService` 跳通知、外觀可以切換。

- [ ] **Step 3: 執行範例，確認能用**

Run: `dotnet run --project samples/DeskKitSample`
Expected: 出現視窗，改門檻後重開還在，門檻設成 100% 時會跳通知。

範例寫起來卡卡的地方，代表函式庫的介面不好用，回到對應的 Task 修改，並記在 ledger。

- [ ] **Step 4: 寫 README**

`libs/README.md` 一張表說明四個函式庫各做什麼、要用哪一個、誰依賴誰。每個函式庫的 README 有：用途一句話、安裝方式、最短的可執行範例、限制（例如 `DeskKit.Platform` 目前只有 Windows）。範例程式碼要實際編譯過。

- [ ] **Step 5: 掃描套件**，確認四個 `.nupkg` 裡沒有 Windows 帳號、開發電腦的路徑、公司資訊。

- [ ] **Step 6: Commit**，訊息：`docs: DeskKit 的說明與範例專案`
