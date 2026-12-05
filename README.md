# Desk Notifier

Desk Notifier 是常駐在桌面右下角的小程式，把各個服務的新內容變成系統通知，例如新信和團隊聊天的訊息。不用一直開著網頁，也不會漏掉。

- 每個服務是一個插件，要用哪些自己選。
- 電腦關機、睡眠或斷網的時候漏掉的，恢復後會補上，合併成一則通知。
- 密碼和 token 存在作業系統的密碼庫，不會寫進設定檔和 log。

> **還在開發，還沒有發布，現在不能拿來用。** Windows 版的主程式做好了：常駐圖示、系統通知，以及「通知」「插件」「設定」三個畫面。插件可以在「插件」畫面從插件檔安裝，現在只有送假通知的示範插件，信箱和聊天的插件還沒做。自己編譯來試的步驟在 [docs/stage2-acceptance.md](docs/stage2-acceptance.md)。
>
> 先做 Windows 11，之後才做 macOS。

## 編譯和測試

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。`global.json` 指定用 10.0，只裝 .NET 11 的不行。

共用的函式庫在另一個 repo，叫做 [DeskKit](https://github.com/Mukula1221/deskkit)。兩個資料夾要放在同一層，名稱也要一樣：

```text
任何資料夾/
  deskkit/
  desk-notifier/
```

少了 `deskkit`，或那邊的版本太舊，編譯會馬上停下來，並說明要怎麼做。**不要改成從 nuget.org 安裝**，DeskKit 還沒有發布，那裡如果有同名的套件，不是我們放的。

```bash
dotnet build DeskNotifier.slnx
dotnet test --solution DeskNotifier.slnx
```

編譯時不會送 Avalonia 的匿名統計。[Avalonia](https://avaloniaui.net/) 是畫視窗的函式庫，原本每次編譯都會送。

## 資料夾

| 資料夾 | 內容 |
|---|---|
| `src/DeskNotifier.App` | 主程式的執行檔：啟動、常駐圖示和畫面 |
| `src/DeskNotifier.Core` | 主程式不含畫面的部分：設定、通知清單、執行插件、匯出和匯入 |
| `src/DeskNotifier.PluginSdk` | 主程式和插件之間的約定，以及寫插件用的基底類別 |
| `src/DeskNotifier.PluginSdk.Testing` | 檢查插件有沒有遵守約定的工具 |
| `samples/DemoPlugin` | 示範插件，送假的通知，不連到任何主機 |
| `tests` | 測試。`Architecture.Tests` 檢查專案之間的依賴和安全相關的編譯設定 |
| `docs` | 文件 |
| `probe` | 開工前的試驗程式，用來確認連得到信箱和聊天、跳得出系統通知。不是正式的程式，也不會發布，說明在 [probe/README.md](probe/README.md) |

## 文件

- [docs/writing-plugins.md](docs/writing-plugins.md)：第一次寫插件看這份。
- [SECURITY.md](SECURITY.md)：怎麼回報漏洞、擋得住什麼、擋不住什麼。
- [設計文件](docs/superpowers/specs/2026-12-03-desk-notifier-design.md)：要解決什麼問題、畫面長什麼樣子、為什麼這樣設計。
- [主程式的計畫](docs/superpowers/plans/2026-12-03-stage2-main-app.md)：接下來要做什麼，分成哪些步驟。
- [開工前的試驗結果](docs/stage1-results.md)。
- [第二階段驗收項目](docs/stage2-acceptance.md)：怎麼打包、啟動，以及要一項一項確認的操作。

授權是 [MIT](LICENSE)。
