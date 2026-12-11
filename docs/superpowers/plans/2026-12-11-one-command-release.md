# 一個指令發布 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 維護者打一行 `./release.ps1 host` 或 `./release.ps1 plugins`，就做完打包、簽章、上傳、等檢查、問過再改成正式、確認下載得到。

**Architecture:** `release` 和 `host-release` 加 `--publish`。加了之後，原本印出來的 git 和 gh 指令改由新的 `GitHubPublisher` 依序執行，改成正式之前問維護者 y/N。不加時行為不變。`release.ps1` 記住金鑰和清單的位置，找到 gh，再呼叫發布指令並加 `--publish`。

**Tech Stack:** .NET 10、xUnit v3、PowerShell 7、GitHub CLI 2.107。

**Spec:** `docs/superpowers/specs/2026-12-07-installer-design.md` 第 18.3 節、`docs/superpowers/specs/2026-12-07-plugin-updates-design.md` 第 16 節、`docs/superpowers/specs/2026-12-03-desk-notifier-design.md` 第 11 節。這次一併改寫三份規格裡「只印出、不幫維護者跑」的段落（使用者 12-11 同意）。

## Global Constraints

- 私鑰和簽章只在維護者電腦，不進 GitHub Actions。
- 金鑰密碼由維護者自己輸入，不收參數和環境變數。
- 改成正式版之前一定要問維護者，預設是不要（打 y 才改）。
- 主程式：Release check 在 Windows 和 macOS 都過了才問。
- 任何一步失敗就停，訊息寫清楚做到哪一步、要跑哪幾行才能重來。
- 不加 `--publish` 時，輸出和現在一模一樣。
- 畫面文字的規則不適用（這是維護者工具），但訊息照專案慣例用中文。

## Review Focus

1. 推標籤之前，同一個 commit 已經有舊的 Release check（上次失敗、刪標籤重推）：不能拿舊的結果當這次的。
2. 推標籤後 Release check 一直沒出現（workflow 被停用、標籤格式不符）：要在幾分鐘內停下來，不能一直等。
3. 維護者回答 N：草稿留著，不改成正式，告訴他之後怎麼發布或刪掉。
4. 改成正式後 GitHub 的 `latest/download` 還沒換過去：確認下載要重試幾次再判定失敗。
5. 插件 repo 有沒推上去的 commit：不能把本機的程式打包、標籤卻打在 GitHub 上別的 commit。

---

### Task 1: GitHubPublisher

**Files:**
- Create: `src/DeskNotifier.Release/GitHubPublisher.cs`
- Test: `tests/DeskNotifier.Core.Tests/GitHubPublisherTests.cs`

**Interfaces:**
- Produces:
  - `internal interface IReleasePublisher { void CheckSignedIn(); string PushedCommit(string repo); Task PublishHostAsync(HostUpload upload); Task PublishPluginsAsync(PluginUpload upload); }`
  - `internal sealed record HostUpload(string GitHubRepo, string Repo, string Tag, string Commit, string DeskKitCommit, string Released, string Notes, IReadOnlyList<string> Files, Func<Task> CheckPublished);`
  - `internal sealed record PluginUpload(string GitHubRepo, string Repo, string Tag, string Commit, string Released, string Notes, IReadOnlyList<string> Files, Func<Task> CheckPublished);`
  - `internal sealed class GitHubPublisher(IReleaseShell shell, TextWriter output, Func<string, bool> confirm, Func<TimeSpan, Task> wait) : IReleasePublisher`
  - `Files` 是 `Released` 底下要上傳的檔名，`Notes` 是 `release-notes.md` 的完整路徑。

主程式的步驟和指令（`R` 是 GitHubRepo，在 `Repo` 資料夾執行）：

1. `gh run list --repo R --workflow release-check.yml --commit {Commit} --limit 50 --json databaseId,headBranch,headSha,status,conclusion,url`：記下推標籤前已經有的 run。
2. `git tag -a {Tag} -m "deskkit {DeskKitCommit}"`
3. `git push origin {Tag}`
4. `gh release create {Tag} --repo R --verify-tag --draft --title {Tag} --notes-file {Notes} {Released/檔案…}`
5. 每 10 秒跑一次第 1 步的指令，最多 30 次，找第 1 步沒有的 run。
6. 每 30 秒 `gh run view {id} --repo R --json status,conclusion,url`，最多 120 次。`completed` 且 `success` 才往下。
7. `confirm(...)`，false 就停。
8. `gh release edit {Tag} --repo R --draft=false --latest`
9. `CheckPublished()`，失敗等 10 秒再試，最多 3 次。

插件：`gh release create {Tag} --repo R --target {Commit} --draft --title "插件 {Tag}" --notes-file {Notes} {檔案…}` → confirm → `gh release edit {Tag} --repo R --draft=false --latest` → `CheckPublished()`（同樣重試）。

`CheckSignedIn`：`gh auth status --hostname github.com` 失敗就停，訊息要有 `gh auth login`。
`PushedCommit`：分支是 main、`git status --porcelain` 是空的、`git fetch origin main` 後 `HEAD` 等於 `origin/main`，回傳 `HEAD`。

失敗訊息：推標籤之後的任何失敗，訊息都列出重來的指令：`gh release delete {Tag} --repo R --cleanup-tag --yes`、`git push origin :refs/tags/{Tag}`、`git tag -d {Tag}`，和要刪掉的 `Released` 資料夾。插件只有 `gh release delete {Tag} --repo R --yes` 和資料夾。回答 N 時另外列出改成正式的指令。

- [ ] **Step 1: 寫測試**（`GitHubPublisherTests`，用照順序回應的假 shell）
  - `PublishHost_RunsTheStepsInOrder_AndPublishesAfterTheCheckPasses`：指令順序如上，`CheckPublished` 跑一次。
  - `PublishHost_IgnoresAnOlderCheckOnTheSameCommit`：第 1 步已有 id 5（failure），推之後出現 9（success）→ 發布。
  - `PublishHost_CheckFails_DoesNotPublish_AndSaysHowToStartOver`：訊息有 run 的網址和三行重來的指令，沒有 `gh release edit`。
  - `PublishHost_CheckNeverStarts_Stops`：一直找不到 → 停，等了 30 次。
  - `PublishHost_MaintainerSaysNo_LeavesTheDraft`：沒有 `gh release edit`，訊息有改成正式的指令。
  - `PublishHost_PushFails_SaysToDeleteTheLocalTag`：訊息有 `git tag -d`，沒有 `gh release create`。
  - `PublishHost_CheckPublishedFailsOnce_TriesAgain` 和 `…AlwaysFails_SaysTheReleaseIsAlreadyPublic`。
  - `PublishPlugins_CreatesADraftOnTheCommit_ThenPublishes`、`PublishPlugins_MaintainerSaysNo_LeavesTheDraft`。
  - `CheckSignedIn_NotSignedIn_SaysHowToSignIn`。
  - `PushedCommit_ReturnsHead` 和 `PushedCommit_NotReady_Stops`（Theory：不在 main、有改動、和 origin/main 不同）。
- [ ] **Step 2: 跑測試看它失敗**：`dotnet test --project tests/DeskNotifier.Core.Tests -- --filter-class *GitHubPublisherTests` → 編譯失敗（沒有 `GitHubPublisher`）。
- [ ] **Step 3: 實作 `GitHubPublisher.cs`**。
- [ ] **Step 4: 跑測試看它通過**。
- [ ] **Step 5: Commit** `feat: 發布指令加 --publish 用的 GitHubPublisher`

### Task 2: 發布指令接上 `--publish`

**Files:**
- Modify: `src/DeskNotifier.Release/HostReleaseCommands.cs`、`src/DeskNotifier.Release/ReleaseCommands.cs`、`src/DeskNotifier.Release/Program.cs`
- Create: `tests/DeskNotifier.Core.Tests/FakePublisher.cs`
- Test: `tests/DeskNotifier.Core.Tests/HostReleaseCommandsTests.cs`、`tests/DeskNotifier.Core.Tests/ReleaseCommandsTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `IReleasePublisher`、`HostUpload`、`PluginUpload`。
- Produces: `HostReleaseOptions(..., bool First, bool Publish = false)`、`ReleaseOptions(..., IReadOnlyList<string> Drop, bool Publish = false)`；兩個指令類別的建構子多一個 `IReleasePublisher publisher`。

- [ ] **Step 1: 寫測試**
  - Host：`HostRelease_Publish_ChecksGhBeforeBuilding_AndHandsOverWhatWasBuilt`（`CheckSignedIn` 在 `dotnet test` 之前；`HostUpload` 的 Tag、GitHubRepo、Commit、DeskKitCommit、Files 對；沒有印出手動的 `gh release create`）、`HostRelease_Publish_NotSignedIn_BuildsNothing`。
  - 插件：`Release_Publish_TagsThePushedCommit_AndHandsOverTheFiles`、`Release_Publish_PluginsRepoNotPushed_PacksNothing`。
- [ ] **Step 2: 跑測試看它失敗**。
- [ ] **Step 3: 實作**。`host-release` 在檢查 git 之後就 `CheckSignedIn`；插件在驗過金鑰之後 `CheckSignedIn` 和 `PushedCommit`。寫好資料夾、刪掉暫存資料夾之後才上傳（等 Actions 要十幾分鐘，暫存資料夾不留那麼久）。`Program.cs` 解析 `--publish`，用 `Console.ReadLine` 問 y/N。
- [ ] **Step 4: 跑全部測試**：`dotnet test --solution DeskNotifier.slnx` → 全過。
- [ ] **Step 5: Commit** `feat: release 和 host-release 加 --publish，上傳和改成正式一起做`

### Task 3: `release.ps1` 和文件

**Files:**
- Create: `release.ps1`（UTF-8 有 BOM，Windows PowerShell 5.1 打開才不會亂碼；開頭 `#Requires -Version 7.0`）
- Modify: `CONTRIBUTING.md`、`docs/writing-plugins.md`、`docs/stage5-plugin-updates-acceptance.md`、三份規格、`../desk-notifier-plugins/README.md`

`release.ps1 host|plugins [其他參數]`：

- 設定檔：`$env:APPDATA/DeskNotifier.Release/settings.json`，沒有 `APPDATA` 時用 `~/.config/DeskNotifier.Release/settings.json`。記 `Key`、`Forbidden`、`Gh`、`Plugins`。
- 沒有或檔案不見了才問，問到存在的檔案為止。插件 repo 預設是旁邊的 `desk-notifier-plugins`。
- `gh` 不在 PATH 就問 gh 在哪裡，這次執行先把那個資料夾加到 PATH。
- host：`dotnet run --project src/DeskNotifier.Release -- host-release --key … --forbidden … --output artifacts/releases --publish @Rest`。
- plugins：`… -- release --plugins … --key … --output <插件 repo>/artifacts/releases --publish @Rest`。
- 回傳發布指令的結束代碼。

- [ ] **Step 1: 寫 `release.ps1`**。
- [ ] **Step 2: 驗證**：用暫時的 `APPDATA` 和假的設定檔跑 `./release.ps1 host`，密碼給空行，預期在檢查 git 時停下來（main 還沒推上去），不會讀金鑰。另外跑 `./release.ps1 nope` 預期被 `ValidateSet` 擋下來。
- [ ] **Step 3: 改文件**：CONTRIBUTING「每一版」第 4、5 步合成一步 `./release.ps1 host`；插件 README「發布」改成在 desk-notifier 跑 `./release.ps1 plugins`；規格裡「不幫維護者跑」改成兩種用法。
- [ ] **Step 4: Commit**（兩個 repo 各一個）`docs: 發布改成一個指令 release.ps1`
