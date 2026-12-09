# 拆 PluginsViewModel.cs 和 NotificationCenter.cs 實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把兩個超過 900 行的檔照負責的事分成幾個檔，程式內容一行都不改。

**Architecture:** `PluginItemViewModel` 搬到自己的檔。`PluginsViewModel` 和 `NotificationCenter` 用 `partial` 分檔，照 `PluginUpdates.Jobs.cs` 的命名。

**Tech Stack:** .NET 10、C#、xUnit v3。

**Spec:** `docs/superpowers/specs/2026-12-09-split-big-classes-design.md`

## Global Constraints

- 只搬位置，不改任何一行程式的內容。
- 公開和 internal 的成員不變，測試不改。
- 新檔的 `using` 只留用得到的。
- 行號以 `main` 的 f46b861 為準。

## Review Focus

- `[RelayCommand]` 的 `CheckAsync` 搬到另一個 partial 檔之後，畫面上的「檢查更新」按鈕還接得到 `CheckCommand`。
- 類別的 XML 文件註解只留在主檔，不要每個 partial 檔都有一份。

---

### Task 1: PluginItemViewModel 搬到自己的檔

**Files:**
- Create: `src/DeskNotifier.App/ViewModels/PluginItemViewModel.cs`（`PluginsViewModel.cs` 第 17–276 行）
- Modify: `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`

- [ ] 搬過去，兩個檔都只留用得到的 `using`
- [ ] 比對搬家前後的行，Expected：去掉 using、namespace、空行後排序相同
- [ ] `dotnet test --project tests/DeskNotifier.App.Tests`，Expected：全部通過
- [ ] Commit

### Task 2: PluginsViewModel.Actions.cs

**Files:**
- Create: `src/DeskNotifier.App/ViewModels/PluginsViewModel.Actions.cs`（第 521–648 行：`InstallAsync` 到 `CheckAsync`；第 737–825 行：`InstallFileAsync` 到 `ShowRemoveProblem`）
- Modify: `src/DeskNotifier.App/ViewModels/PluginsViewModel.cs`

- [ ] 搬過去，新檔宣告 `public sealed partial class PluginsViewModel`，不帶基底類別和文件註解
- [ ] 比對搬家前後的行，Expected：相同
- [ ] `dotnet test --project tests/DeskNotifier.App.Tests`，Expected：全部通過
- [ ] Commit

### Task 3: NotificationCenter 分成三個檔

**Files:**
- Create: `src/DeskNotifier.Core/Notifications/NotificationCenter.List.cs`（第 296–426 行：`MarkRead` 到 `LoadContent`）
- Create: `src/DeskNotifier.Core/Notifications/NotificationCenter.Toasts.cs`（第 633–1000 行：`NameOf` 到 `Countdown`）
- Modify: `src/DeskNotifier.Core/Notifications/NotificationCenter.cs`（類別宣告加 `partial`）

- [ ] 搬過去
- [ ] 比對搬家前後的行，Expected：除了類別宣告多了 `partial`，其他相同
- [ ] `dotnet test --solution DeskNotifier.slnx`，Expected：全部通過
- [ ] 路線文件的階段 5 標成做完
- [ ] Commit
