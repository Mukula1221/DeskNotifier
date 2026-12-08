# 外觀第二批：控制項、對話框和細節

日期：2026-12-08。根據 `.superpowers/research/2026-12-08-modern-look-review.md`（下面叫「檢討報告」）的第三、四階段。檢討報告第 8 節的 8 題在第一批的計畫 `2026-12-08-modern-look-1.md` 已經定案，這一批用到的是第 4 題（主題色改圓形色塊）和第 5 題（常駐圖示維持）。

分支：deskkit、desk-notifier 都從 `feature/message-content` 開 `feature/modern-look-2`。plugins 不動。

## Task 1：一般按鈕跟著配色（DeskKit＋App）

- `LookResources.cs` 補 Fluent 內建 `Button` 用的資源，底色用卡片色、框線用線條色、滑鼠移過和按下用 `DeskKitSubtleHoverBrush`、`DeskKitSubtlePressedBrush`。資源名稱照 Avalonia 12.2.1 的 Fluent 原始碼核對。
- `deskkit/src/DeskKit.UI/README.md` 拿掉「沒有指定樣式的 `Button` 還是原本的顏色」。
- App 改成一般按鈕：確認、安裝、匯入視窗的「取消」，「插件」畫面的「測試連線」「放棄修改」，「設定」的「匯出設定」「匯入設定」。
- 「更多操作」按鈕的「…」字元換成三個圓點的圖示，按鈕 32×32。
- 測試：每一種外觀，一般按鈕的字和框線看得清楚，用的是配色表的顏色。焦點外框完整。

## Task 2：對話框的按鈕區（App）

- `App.axaml` 加 `Border.dialogfooter`：最下面一塊，底色 `DeskKitPanelBrush`，上面一條線，內距 24。
- 確認、安裝、匯入視窗的按鈕靠右，一樣寬（至少 120），主要按鈕在左、「取消」在右。
- `IsDefault` 照舊不設，Esc 等於取消。
- 測試：按鈕順序和寬度、Esc 取消、Enter 不會刪除。

## Task 3：「設定」畫面（App）

- 頁面最上面加大標題「設定」。區塊標題「外觀」「匯出和匯入設定」改成新的 `TextBlock.subheading`（14 號 SemiBold、主要文字顏色，寫在 DeskKit 的 `Styles.axaml`）。
- 每個區塊一張卡片，一個設定一列：左邊標題，右邊控制項，列和列之間一條線。列高至少 48，左右內距 16。
- 三個開關改成 Fluent 內建的 `ToggleSwitch`，開關靠右，`AutomationProperties.Name` 設成那一列的標題。
- 主題色改成直徑 24 的圓形色塊。「跟著 Windows」的色塊畫目前系統的主題色。選到的外面一圈主題色。螢幕報讀和滑鼠移上去的文字念「跟著 Windows」「綠」「藍」「橘」。
- 「插件」頁最上面也加大標題「插件」，右欄的插件名稱改成 `subheading`。
- 測試：開關切換馬上生效、鍵盤走得到每個開關和色塊、每一種外觀看得清楚。

## Task 4：插件設定表單（DeskKit）

- 卡片風格：整份表單放在一張卡片裡，欄位之間間距 16，沒有分隔線。簡潔、緊湊維持現在的樣子。
- 欄位名稱改一般字重。
- 測試：`FormLookTests` 每一種外觀看得清楚，截圖更新。

## Task 5：提示卡（App）

- `Border.notice` 底色改 `DeskKitAccentBackgroundBrush`，不畫框線，圓角 8。
- 測試：每一種外觀看得清楚。

## Task 6：字型和未讀標題（DeskKit＋App）

- 字型清單前面加 Segoe UI Variable。先用一行中英混排確認中文還是正黑體，認不得 `Segoe UI Variable Text` 就用 `Segoe UI Variable`。
- 未讀標題 `Bold` 改 `SemiBold`。
- 重跑量寬度的測試（左側選單寬度、最窄視窗的標題列）。

## Task 7：左側選單的動畫和間距（DeskKit＋App）

- 箭頭固定畫向右，展開時轉 90 度，`.motion` 時 167 ms。展開時新出現的子項目淡入 83 ms。
- 間距改 4 的倍數：內容區外距 24、16，清單格子間距 12，卡片內距 16、12。清單兩個圖示按鈕的位置跟著改。

## 不做的

- 新通知進來的動畫：第一批的結果已經看到，清單會重複使用列，捲動時換到別則通知的列也會跑動畫，看起來像在閃。做之前要先確定分得出「新插入」和「捲動重用」，分不出來就不做。
- 常駐圖示維持（檢討報告第 8 節第 5 題）。

## 怎麼驗

1. deskkit、desk-notifier 全測。
2. 重新產生 `artifacts/looks/` 截圖逐張看。
3. 只用鍵盤走一遍，焦點外框都看得到。

## 做完的結果

- 一般按鈕（沒加 class）的框線 1 加內距 13、8，和主要按鈕一樣高，並排時上下對齊。
- 「設定」的三個開關加了區塊標題「一般」，和「外觀」「匯出和匯入設定」一樣分區。
- 主題色色塊「跟著 Windows」畫的是 Windows 的主題色。測試環境讀不到 Windows 的設定，畫成藍色。
- 插件設定的表單：卡片風格時「顯示名稱」和插件自己的設定各是一張卡片，中間留 12。表單左右的內距是卡片 12 加欄位 4，因為表單清單會切掉超出的勾選框焦點外框。
- 字型改成 `Segoe UI, Microsoft JhengHei UI, PingFang TC`。Segoe UI Variable（含 Text、Small 這些名稱）放進清單時 Avalonia 找不到，整行會變成正黑體，所以用 Segoe UI。中文還是正黑體，一個字一個字往後找。
- 英文字變窄，左側選單量出來只要 212 寬，從 220 改成 212。視窗最小寬度維持 684。
- 選單的子項目淡入用 DeskKit 的 `Entrance` 淡入，只在第一次畫完選單之後新出現的子項目跑。
- 驗證：deskkit 1123 項（7 項略過）、desk-notifier 1332 項（8 項略過）全過。`artifacts/looks/` 的截圖逐張看過，新增 `notice-light.png`、`notice-dark.png` 看視窗上方的提示。
