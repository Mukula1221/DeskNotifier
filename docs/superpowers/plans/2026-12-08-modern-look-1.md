# 外觀第一批：底、手感、清單和回饋

日期：2026-12-08。根據 `.superpowers/research/2026-12-08-modern-look-review.md`（下面叫「檢討報告」）的第一、二階段。

使用者 2026-12-08 說「沒有遇到真的非得要我確認的部分就不要停下來」。檢討報告第 8 節的 8 題由我照建議定：

| 題 | 定案 | 備註 |
|---|---|---|
| 1 配色 | 乙：中性灰，主題色加「跟著 Windows」並設成預設 | 兩份設計文件的配色表一起改 |
| 2 Mica | 甲：主視窗開 Mica 加延伸標題列，對話框不開 | |
| 3 選單選取 | 甲：灰底加左邊主題色直條，左側選單和「插件」左欄一起改 | |
| 4 主題色色塊 | 乙：圓形色塊 | 第三階段做 |
| 5 常駐圖示 | 甲：維持 | |
| 6 空狀態 | 甲：字置中，不加圖示 | |
| 7 第一次打開的說明 | 乙：維持原文 | 縮短會少掉總設計第 202 行要求的內容，改規格要使用者決定 |
| 8 順序 | 乙：第一、二階段 → 閱讀內文 → 第三、四階段 | |

分支：deskkit 從 `feature/initial-libraries` 開 `feature/modern-look`，desk-notifier 從 `feature/stage2-main-app` 開 `feature/modern-look`。

## Task 1：配色（DeskKit）

- `Palette.cs` 中性色換成檢討報告 2.2 節的值，藍換成 `#005FB8`／`#60CDFF`，淡底跟著重算。
- `AccentColor` 加 `System`（跟著 Windows）。`Palette.Get` 多一個系統主題色參數：拿系統色當主題色，對比不夠就往深（淺色）或往淺（深色）調到每種底色都 4.5 以上。拿不到系統色時用藍。
- `LookManager` 選「跟著 Windows」時讀 `PlatformSettings.GetColorValues().AccentColor1`，`ColorValuesChanged` 時重套。
- `Appearance.Default` 的主題色改 `System`。
- 測試：`PaletteTests` 的對比規則對新值、對各種系統色（含很淺的黃、很深的藍）都成立。
- 文件：`deskkit/docs/design.md`、desk-notifier 總設計的配色表。

## Task 2：動畫效果開關（DeskKit＋App）

- `DeskKit.Platform` 新增 `ClientAreaAnimation`：讀 `SPI_GETCLIENTAREAANIMATION`，`SystemEvents.UserPreferenceChanged` 時通知。
- `LookManager.Motion`：開時視窗加 class `motion`。
- 所有轉場只寫在 `:is(Window).motion` 底下，測試沒有 class，截圖不會拍到變到一半。
- App 的 `MainWindow` 讀設定並跟著變。

## Task 3：圓角、滑鼠移過、按下、選取（DeskKit＋App）

- `LookResources` 加 `DeskKitSubtleHoverBrush`、`DeskKitSubtlePressedBrush`、`DeskKitControlCornerRadius`（4）、`DeskKitCardCornerRadius`（8），`ControlCornerRadius` 改 4。
- `Styles.axaml`：寫死的圓角換成兩個資源。`Button.flat` 字用主要文字色，滑鼠移過和按下換底色。chip 滑鼠移過換底色。`Button.item` 滑鼠移過、按下換底色，鍵盤焦點只畫外框。停用的按鈕不用半透明。
- chip 加 class `nav` 時，選到的樣子是灰底加左邊 3×16 的主題色直條，字維持主要文字色。`SideNav` 的每一列和「插件」左欄加 `nav`。
- `.motion` 下顏色漸變 83 ms 線性。

## Task 4：Mica、延伸標題列、程式圖示（DeskKit＋App）

- `LookManager.Mica`：開時視窗加 class `mica`、`TransparencyLevelHint` 設 Mica、背景透明。測試保持關的。
- App：主視窗延伸標題列，最上面 32 高的標題區（圖示加「Desk Notifier」），內容區包一層實色、左上圓角 8 的 `Border`。左側選單底色在 `mica` 時透明。
- 程式圖示：做 `Assets/DeskNotifier.ico`（和常駐圖示同一個鈴鐺），csproj 設 `ApplicationIcon`，`Window.Icon` 也設。
- 要在真的 Windows 11 上看：系統的最小化、最大化、關閉按鈕有沒有畫出來，拖曳標題區能不能移動視窗。

## Task 5：清單和回饋（App＋DeskKit）

- 清單的兩個圖示按鈕平常 `Opacity` 0，滑鼠移過或焦點在那一則時 1（不用 `IsVisible`）。
- 訊息列疊在清單上、靠下置中、最寬 480、圓角 8 加陰影；`.motion` 時出現滑上淡入，自己消失淡出下滑，按「復原」淡出。`IsOpen` 照舊立刻變 false。
- 換頁：每一頁加 class `page`，`.motion` 時淡入加從下 8 px 上移，167 ms。清單整份換掉時淡入 83 ms。
- 已讀圓點淡入淡出 83 ms。
- 空狀態置中，14 號次要文字色。
- 「測試中…」「儲存中…」前面加不確定進度條。

## 怎麼驗

1. deskkit、desk-notifier、plugins 全測。
2. 重新產生 `artifacts/looks/` 截圖逐張看。
3. 真的 Windows 11 開主程式截圖看標題列和 Mica。
4. 只用鍵盤走一遍，焦點外框都看得到（`Outline.Expect` 的測試）。

## 做完的結果

- 已讀圓點的淡入淡出沒做。清單會重複使用列，捲動時換到別則通知的列也會跑淡入淡出，看起來像在閃。
- 標題列延伸之後，Avalonia 12 的 Fluent 會自己畫標題文字、全螢幕按鈕和黑底。DeskKit 加了 `DeskKitWindowDecorations`，只畫最小化、最大化、關閉三顆按鈕，樣子照 Windows 11。
- 程式圖示：視窗和標題列用 `BadgeIcon` 畫，和常駐圖示同一個圖案。`Assets/DeskNotifier.ico` 只給執行檔用。
- 只有 Windows 會延伸標題列。Mica 只在 Windows 11（build 22000 以上）開。
- 「進度條」的顏色改用樣式設定，不靠 Fluent 的資源名稱。
- 驗證：deskkit 1043 項（7 項略過）、desk-notifier 1228 項全過。用另一個資料夾啟動開發版截圖，標題列和左側選單透出 Mica，關閉按鈕移過去是紅底，其他按鈕是灰底。
