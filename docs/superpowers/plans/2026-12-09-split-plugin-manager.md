# 拆 PluginManager.cs 實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 `PluginManager.cs` 的載入、密碼、選項名稱三塊搬到各自的類別，行為完全不變。

**Architecture:** 三個新的 internal 類別放在 `src/DeskNotifier.Core/Plugins/`。`PluginManager` 留著鎖、插件清單、啟停和存檔流程，呼叫新類別做事。

**Tech Stack:** .NET 10、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-09-split-plugin-manager-design.md`

## Global Constraints

- `PluginManager` 的公開成員、訊息文字、log 內容都不變。
- 現有測試不改。
- 註解用繁體中文，搬過去的註解照原文搬。
- 分支 `feature/split-plugin-manager`，從 `main` 097da74 切出。

## Review Focus

- 存檔時密碼存不進去：訊息還是「沒有全部存好。密碼存不進去，詳細內容在 log。」，設定沒有動。
- 移除插件時有密碼刪不掉：其他密碼和通知照樣刪，回傳 false。
- 新版和舊版都載入不了：`Broken` 的原因和資料夾名稱跟拆之前一樣。
- 同時載入清單和存檔：`ChoiceNames` 裡的選項要在鎖裡讀寫。

---

### Task 1: ChoiceNames

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/ChoiceNames.cs`
- Modify: `src/DeskNotifier.Core/Plugins/PluginManager.cs`、`src/DeskNotifier.Core/Transfer/SettingsTransfer.cs`
- Test: `tests/DeskNotifier.Core.Tests/ChoiceNamesTests.cs`

**Interfaces:**
- Produces:
  - `void Remember(string connectionId, string fieldKey, IReadOnlyList<FieldChoice> choices)`
  - `Dictionary<string, IReadOnlyList<FieldChoice>> For(PluginEntry entry, IReadOnlyDictionary<string, string> values)`
  - `static List<FieldChoice> WithAncestors(IEnumerable<FieldChoice> selected, Func<string, FieldChoice?> find)`
  - `static IReadOnlyList<string> Selected(SettingField field, IReadOnlyDictionary<string, string> values)`

- [ ] **Step 1:** 寫 `ChoiceNamesTests`：
  - `WithAncestors_AddsParents`：選 `c`（上層 `b`，`b` 的上層 `a`），結果是 `c, b, a`。
  - `WithAncestors_StopsAtALoop`：`a` 的上層是 `b`、`b` 的上層是 `a`，結果是 `a, b`。
  - `Selected_BrokenList_IsEmpty`：多選欄位的值是 `"[壞掉"`，結果是空的。
- [ ] **Step 2:** 跑 `dotnet test --project tests/DeskNotifier.Core.Tests -- --filter-class *ChoiceNamesTests`。Expected：編譯失敗，找不到 `ChoiceNames`。
- [ ] **Step 3:** 建 `ChoiceNames`，搬 `_choicesGate`、`_loadedChoices`、`KnownChoices`（改名 `For`）、`WithAncestors`、`Selected`。`PluginManager` 改用 `_choiceNames.Remember` 和 `_choiceNames.For`，`SettingsTransfer` 改呼叫 `ChoiceNames`。
- [ ] **Step 4:** 跑 `dotnet test --project tests/DeskNotifier.Core.Tests`。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 2: ConnectionSecrets

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/ConnectionSecrets.cs`
- Modify: `src/DeskNotifier.Core/Plugins/PluginManager.cs`
- Test: `tests/DeskNotifier.Core.Tests/ConnectionSecretsTests.cs`

**Interfaces:**
- Produces（建構子 `ConnectionSecrets(ISecretStore secrets, FileLog log)`）：
  - `Dictionary<string, string> Read(PluginEntry entry, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> typed)`
  - `string? Write(PluginEntry entry, IReadOnlyDictionary<string, string> typed, IReadOnlyDictionary<string, string> names)`：成功是 null，失敗是接在「沒有全部存好。」後面的原因。
  - `void DeleteOld(PluginEntry entry, IReadOnlyDictionary<string, string> oldValues, IReadOnlyDictionary<string, string> newValues)`
  - `bool DeleteAll(string pluginId, IEnumerable<string> connectionIds)`：全部刪掉是 true。

- [ ] **Step 1:** 寫 `ConnectionSecretsTests`：
  - `DeleteAll_KeepsAConnectionWithALongerId`：密碼庫有 `connection/demo/password` 和 `connection/demo2/password`，`DeleteAll("demo", ["demo"])` 回傳 true，只剩 `connection/demo2/password`。
  - `DeleteAll_OneFails_DeletesTheRest_AndReturnsFalse`：`FailsToDelete` 擋 `connection/a/` 開頭，`DeleteAll("p", ["a", "b"])` 回傳 false，`connection/b/password` 刪掉了，log 有 `插件 p`。
- [ ] **Step 2:** 跑 `--filter-class *ConnectionSecretsTests`。Expected：編譯失敗。
- [ ] **Step 3:** 建 `ConnectionSecrets`，搬 `ReadSecrets`、`WriteSecrets`、`DeleteOldSecrets`、`SecretPrefix` 和 `ForgetPluginAsync` 裡刪密碼的迴圈。`SaveProblem` 留在 `PluginManager`，包住 `Write` 回傳的原因。
- [ ] **Step 4:** 跑 `DeskNotifier.Core.Tests`。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 3: PluginLoading

**Files:**
- Create: `src/DeskNotifier.Core/Plugins/PluginLoading.cs`
- Modify: `src/DeskNotifier.Core/Plugins/PluginManager.cs`
- Test: `tests/DeskNotifier.Core.Tests/PluginLoadingTests.cs`

**Interfaces:**
- Produces（建構子 `PluginLoading(IPluginProcessLauncher launcher, TimeProvider time, FileLog log)`）：
  - `LoadedPlugins Load(IReadOnlyList<PluginCandidate> candidates, IReadOnlyList<BrokenPlugin>? notInstalled)`
  - `internal sealed record LoadedPlugins(IReadOnlyList<InspectedPlugin> Usable, IReadOnlyList<string?> InstallProblems, IReadOnlyList<BrokenPlugin> Broken, IReadOnlyList<CandidateResult> Results)`，`Broken` 已經併進 `notInstalled` 並照名稱排好。
  - `internal static string NotInstalled(string name, Version version, string? reason, bool hasOld, Version? oldVersion)`

- [ ] **Step 1:** 寫 `PluginLoadingTests`：
  - `NotInstalled_NoOldVersion_AsksToInstallAgain`：`NotInstalled("Mail2000", 0.3.1, "需要更新主程式", false, null)` 是 `Mail2000 0.3.1 沒有裝上去：需要更新主程式。要安裝請再從檔案安裝一次`。
  - `NotInstalled_UnknownReason_WithOldVersion_SaysWhichIsUsed`：`NotInstalled("Mail2000", 0.3.1, null, true, 0.3.0)` 是 `Mail2000 0.3.1 的檔案壞了，裝不上去，詳細內容在 log。現在用的是 0.3.0`。
- [ ] **Step 2:** 跑 `--filter-class *PluginLoadingTests`。Expected：編譯失敗。
- [ ] **Step 3:** 建 `PluginLoading`，搬 `LoadAll` 的迴圈、`Start`、`Load`、`Shown`、`WithoutFolder`、`NotInstalled`、`WithNotInstalled`、`Attempt`、`Launch`。`PluginManager.LoadAll` 留下參數檢查、鎖、只能呼叫一次，以及用結果建 `PluginEntry`。
- [ ] **Step 4:** 跑 `DeskNotifier.Core.Tests`。Expected：全部通過。
- [ ] **Step 5:** commit。

### Task 4: 全部測試和文件

- [ ] **Step 1:** 跑 `dotnet test --solution DeskNotifier.slnx`。Expected：全部通過。
- [ ] **Step 2:** 路線文件階段 1 的「還沒做」拿掉拆 `PluginManager.cs`，寫明拆成哪幾個檔。
- [ ] **Step 3:** commit。
