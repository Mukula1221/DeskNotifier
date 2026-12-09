# 拆 PluginManager.cs 設計

2026-12-09。路線文件（`docs/superpowers/plans/2026-12-09-roadmap.md`）階段 1 的「順便做」。使用者同一天決定：沙箱驗收版合回 `main` 之後另開分支拆，沒有真的需要使用者決定的地方自己判斷。

## 為什麼

`src/DeskNotifier.Core/Plugins/PluginManager.cs` 負責插件的載入、啟停、存設定和密碼，有 1005 行。「插件」畫面和「設定」畫面的每個插件動作都會走到它，改任何一件事都要讀整份。

## 目標

- 使用者看不到任何改變：畫面、訊息文字、log 都一樣。
- `PluginManager` 的公開成員不變，`DeskNotifier.App` 不用改。
- 現有測試不改就全部通過。
- 每個新檔只負責一件事，可以單獨測。

## 不做

- 不改鎖（`_busy`）的範圍和順序。
- 不拆 `PluginEntry`、`PluginRunner`。
- 不拆啟停：存檔、啟用、重新載入、移除都要在同一把鎖裡停掉再啟動插件，啟停留在 `PluginManager`。

## 怎麼切

三個新的 internal 類別，放在 `src/DeskNotifier.Core/Plugins/`：

| 新檔 | 負責 |
|---|---|
| `PluginLoading.cs` | 照順序載入插件。新版載入不了改用舊版，整理沒載入的原因給使用者看。 |
| `ConnectionSecrets.cs` | 讀、寫、刪一組連線的密碼。密碼庫的錯誤轉成給使用者看的訊息，詳細內容寫進 log。 |
| `ChoiceNames.cs` | 記住最近一次「載入清單」的選項，存檔時算出要存的選項名稱和它們的上層。 |

從 `PluginManager` 搬過去的東西：

- `PluginLoading`：`LoadAll` 裡逐一載入的迴圈、`Start`、`Load`、`Shown`、`WithoutFolder`、`NotInstalled`、`WithNotInstalled`，以及 `Attempt`、`Launch` 兩個 record。`LoadAll` 留在 `PluginManager`，負責鎖、只能呼叫一次，以及把結果放進 `Plugins`、`Broken`。
- `ConnectionSecrets`：`ReadSecrets`、`WriteSecrets`、`DeleteOldSecrets`、`SecretPrefix`，以及 `ForgetPluginAsync` 裡逐一刪密碼的迴圈。
- `ChoiceNames`：`_choicesGate`、`_loadedChoices`、`KnownChoices`、`WithAncestors`、`Selected`。`SettingsTransfer`（匯入設定）原本呼叫 `PluginManager.WithAncestors` 和 `PluginManager.Selected`，改成呼叫 `ChoiceNames`。

`PluginManager.SandboxKey` 是公開的，`AppServices` 在用，留在 `PluginManager`，`PluginLoading` 呼叫它。

## 怎麼驗

- 每個新類別先寫直接測它的測試，看到編譯失敗（類別還不存在）再搬程式。
- 每搬完一個類別跑 `DeskNotifier.Core.Tests`，全部搬完跑整個 `DeskNotifier.slnx`。
