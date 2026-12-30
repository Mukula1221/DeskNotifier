# 參與開發

編譯和測試的方法寫在 [README.md](README.md#編譯和測試)。這份寫版本號怎麼取、CI 做什麼，以及怎麼發布新版的主程式。插件的發布寫在 `desk-notifier-plugins` 的 README。

## 版本號

照[語意化版本](https://semver.org/lang/zh-TW/)：

- 只修問題：加第三碼，例如 0.5.0 → 0.5.1。
- 加功能或改畫面：加第二碼，例如 0.5.1 → 0.6.0。
- 舊資料或舊設定不能直接沿用：加第一碼，例如 1.2.0 → 2.0.0。1.0.0 之前改成加第二碼，並寫進那一版的「要注意」。例如通知檔的格式升版，舊版主程式讀不懂。

版本號只寫在 `Directory.Build.props` 的 `<Version>`。主程式、`PluginSdk`、發布指令都讀那裡。

版本紀錄只寫在 [CHANGELOG.md](CHANGELOG.md)。發布指令從那裡抄到三個地方：主程式「版本」區塊顯示的新版說明、GitHub Release 的說明、安裝套件裡的說明。格式：

- 每一版一段 `## 0.5.1 - 2026-12-20`，新的版本放最上面。
- 底下每行一件事，用 `- ` 開頭，寫使用者看得懂的話。最多 20 行，每行最多 200 個字，全部加起來在更新的視窗裡最多 23 行（一行算 30 個字）。1.3.0 以前的視窗不能捲，太長的話，還沒更新的人會看不到「下載並更新」。
- 要另外提醒的事放在 `### 要注意` 底下，可以沒有。這一段只出現在 Release 說明，主程式的畫面不顯示。不能用其他的 `###` 標題。

標籤是 `v` 加版本號，例如 `v0.5.1`，打在 `main` 上。

## CI

推上任何分支時，GitHub Actions 在 Windows 和 macOS 各跑一次：

1. 照 `Directory.Build.props` 的 `DeskKitVersion` 抓 `deskkit` 同一版的標籤，例如 `v0.5.1`。標籤還沒推上 `deskkit` 的話，這一步就失敗。
2. 編譯，檢查版本號和 `CHANGELOG.md` 對得上，跑全部測試。
3. 只有 Windows：查套件的作者有沒有公布新的漏洞，打包安裝檔和 portable 版。
4. 只有 macOS：打包，裝起來照使用者會做的事走一遍，例如打開、關掉視窗、跳通知、點通知。再讓它從假的下載網站更新自己。每一步檢查結果並截圖，截圖在 Artifacts 的 `macos-screens`。步驟寫在 `packaging/macos/try.sh` 和 `try-update.sh`。讀主視窗、按按鈕用的是 `ui.swift`，選單列和通知中心用的是 `ui.applescript`。改了 macOS 的畫面要打開截圖來看。

同一個 commit 不會重跑：

- 自己的分支開 PR 時不跑，因為推分支時就跑過了。從 fork 來的 PR 照樣跑。
- 合併到 `main` 時，同一個 commit 在分支上全部通過的話就不跑，執行頁面會寫是哪一次。快轉合併（fast-forward）才會是同一個 commit，用 squash 或 merge commit 合併的會再跑一次。

打包好的 Windows 版在那次執行頁面最下面的「Artifacts」，名稱就是檔名，下載下來就能裝。`main` 上沒有重跑的話，要到執行頁面寫的那一次下載。這兩個檔沒有主程式索引，也沒有簽章，只給驗收用，90 天後會被 GitHub 刪掉。正式版一律從 Releases 下載。

合併到 `main` 時，另外一個流程 `package-macos.yml` 會打包要發布的 macOS 版。Velopack 只能在 Mac 上打包，所以不在維護者的電腦做。

CI 每天也會在 Windows 自己跑一次，不打包。沒有人改程式的時候，也會發現這三種問題：

- **用到的套件公布了漏洞。** 編譯會失敗，錯誤代碼是 NU1901 到 NU1904，升級那個套件。
- **套件的作者先公布了漏洞，GitHub 的漏洞資料庫還沒收。** 「套件的作者有沒有公布新的漏洞」會失敗，列出是哪個套件、修好的版本和說明的網址，升級那個套件。
- **目前發布的版本少了 .NET 的安全更新。** 安裝檔自己帶著 .NET，使用者更新電腦上的 .NET 也換不到，編譯時的檢查也看不到。Windows 版和 macOS 版都會查，「目前發布的版本有沒有少 .NET 的安全更新」失敗時會寫是哪一個，照下面的步驟再發布一版。微軟通常每個月出一次。

失敗時 GitHub 會寄信。公開的 repo 60 天沒有活動，GitHub 會停掉每天的檢查，要到 Actions 頁面重新打開。隨時想查的話，自己執行：

```powershell
dotnet run --project src/DeskNotifier.Release -- check-runtime
```

```powershell
dotnet run --project src/DeskNotifier.Release -- check-advisories src
```

Dependabot 只檢查 GitHub Actions 的新版。NuGet 套件查不了，因為 Dependabot 看不到旁邊的 `deskkit`。想知道哪些套件有新版，自己執行：

```powershell
dotnet list package --outdated
```

## 發布新版

### 只做一次的準備

1. **金鑰。** 主程式和插件用同一把金鑰簽章。還沒有的話，照 [插件更新驗收項目](docs/stage5-plugin-updates-acceptance.md#上線前) 的「上線前」第 1、2 步產生金鑰，把公鑰貼進 `src/DeskNotifier.Core/Updates/SigningKeys.cs`。
   - 能不能發布，看的是金鑰檔和密碼，不是哪台電腦。兩樣都要另外備份，而且分開放：例如金鑰檔放隨身碟收在抽屜，密碼存在密碼管理工具。
   - 維護者不在時要讓別人發布，接手的人要有這四樣：金鑰檔、密碼、三個 repo 的寫入權限、第 2 步的「不能出現在程式裡的字」清單。接著照這一節的第 3 步裝工具，就能照「每一版」發布。
   - 金鑰檔或密碼弄丟的話，沒有人能再簽，同事的主程式收不到新的主程式和插件。要重新產生金鑰、發一版內建新公鑰的主程式，請每位同事到 Releases 下載安裝檔自己裝一次，之後自動更新才恢復。細節在 [插件更新的設計](docs/superpowers/specs/2026-12-07-plugin-updates-design.md) 第 11 節「換鑰」。
2. **不能出現在程式裡的字。** 在任何 git repo 外面建一個文字檔，例如 `D:\keys\forbidden-words.txt`，一行寫一個不能出現在公開程式裡的字：公司名稱、內部主機的名稱和網址。`#` 開頭的行是註解。這個檔放在 repo 裡的話，發布指令會拒絕。
3. **工具。** 裝 [GitHub CLI](https://cli.github.com/)，用 `gh auth login` 登入。`release.ps1` 用 Windows 內建的 PowerShell 5.1 或 [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) 都能跑，macOS 要裝 PowerShell 7。`gh` 不在 PATH 裡也可以，第一次發布時會問它在哪裡。.NET 10 SDK 用[微軟的安裝腳本](https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script)裝在使用者資料夾、沒有加進 PATH 也可以，發布時會自己找。打包用的 `vpk` 是這個 repo 的本機工具，發布指令會自己還原，不用另外裝。

### 每一版

1. 在分支上改程式。改 `Directory.Build.props` 的 `<Version>`，在 `CHANGELOG.md` 最上面加這一版。日期先寫預計發布的那天。
2. 在 `desk-notifier` 的根目錄確認版本號和版本紀錄對得上，旁邊 `deskkit` 的版本號也和 `Directory.Build.props` 的 `DeskKitVersion` 一樣：

   ```powershell
   dotnet run --project src/DeskNotifier.Release -- check
   ```

3. 合併到 `main`，推上 GitHub。旁邊的 `deskkit` 目前的 commit 也要已經推上 `deskkit` 的 `main`。等 CI 跑完，從 Artifacts 下載安裝檔，在另一台電腦照這一版的驗收清單（`docs/` 底下的 `*-acceptance.md`）驗過，才做第 4 步。發布當天和 `CHANGELOG.md` 寫的日期不一樣的話，先改日期、commit、推上去。
4. 在 `main` 上，雙擊 `desk-notifier` 根目錄的 `release.bat`，打 1 選主程式。接著問要不要一起發布 macOS 試用版，打 `y` 就一起，直接按 Enter 只發布 Windows 版。在終端機跑也可以，macOS 用這個方式，要一起發布 macOS 版就加 `--macos`：

   ```powershell
   ./release.ps1 host --macos
   ```

   第一次發布、GitHub 上還沒有任何主程式的 Release 時，加 `--first`：`./release.ps1 host --first`。

   第一次執行會問金鑰檔和第 2 步的清單放在哪裡，記在 `%APPDATA%\DeskNotifier.Release\settings.json`（macOS 是 `~/.config/DeskNotifier.Release/settings.json`），之後不用再打。

   要回答的都在最前面，打完金鑰的密碼就不用守著，大約 20 分鐘發布完成。依序做這些事，任何一步不對就停下來，印出做到哪裡、要跑哪幾行才能重來：
   - 檢查 `desk-notifier` 在 `main`、沒有沒 commit 的改動、和 GitHub 上的 `main` 一樣，標籤 `v0.5.1` 還不存在。沒加進 git 的檔案和資料夾也算改動，先刪掉或寫進 `.gitignore`。
   - 檢查旁邊的 `deskkit` 沒有沒 commit 的改動，目前的 commit 已經在 GitHub 的 `main` 上。
   - 確認 `gh` 登入了。
   - 抓目前發布的主程式索引，確認新的版本號比較大。主程式索引是一份簽過章的清單，主程式靠它知道最新版是哪一版、每個檔案的 SHA-256。
   - 查微軟最新的 .NET 10 是哪一版。
   - 問檢查都過了要不要改成正式版，寫明是哪一版、有沒有 macOS。打 `y` 才會改，直接按 Enter 或打其他字，最後只留草稿。
   - 問金鑰的密碼，當場確認對不對，打錯可以再打，最多 3 次。這是最後一個要回答的。
   - 有選 macOS 版的話，抓 GitHub 從這個 commit 打包好的 macOS 版，還在打包就等它做完。驗過來源證明，再檢查 .NET 版本和不能出現的字。沒有打包好的話，到 [Package macOS](https://github.com/Mukula1221/DeskNotifier/actions/workflows/package-macos.yml) 按「Run workflow」。
   - 跑全部的測試，要幾分鐘。測試用的是這台電腦裝的 .NET。
   - 編譯，安裝檔裡帶著最新的 .NET 10，這台電腦的 SDK 比較舊也一樣。編譯完檢查檔案裡寫的 .NET 版本，不對就停下來。
   - 掃描編譯結果裡有沒有這台電腦的 Windows 帳號名稱、電腦名稱、家目錄路徑和第 2 步清單裡的字。
   - 打包，產生主程式索引並簽章，寫出 Release 說明。macOS 版有自己的主程式索引 `host-index-macos.json`，放在同一個 Release。做完的檔案在 `artifacts\releases\v0.5.1`。
   - 打標籤 `v0.5.1`，推上 GitHub。推不上去會自己再推，最多 4 次。標籤訊息記著 `deskkit` 的 commit，GitHub Actions 照這個 commit 編譯 `deskkit`。
   - 建 Release 草稿，上傳主程式索引、安裝檔、portable 版和更新套件。草稿不會出現在「最新版」的下載網址，同事的主程式還看不到新版。
   - 等 GitHub Actions 的 Release check 在 Windows 和 macOS 都跑完，大約 10 分鐘。沒過就停下來，不會改成正式。GitHub 沒有電腦可以跑、還沒開始就取消的話，會自己重跑，最多 3 次。
   - 改成正式、標成最新版，同事的主程式下次檢查就會下載。一開始回答不要的話，做到草稿為止，印出改成正式和刪掉的指令。
   - 用主程式抓的網址重新下載一次，確認簽章和每個檔案的 SHA-256 都對。GitHub 換成新版要一點時間，最多等 5 分鐘。印出「v0.5.1 發布好了：…」才算完成。5 分鐘還沒過的話，會印出之後再確認一次的指令。

   不用 `gh` 的話，直接執行發布指令、不加 `--publish`：`dotnet run --project src/DeskNotifier.Release -- host-release --key <金鑰檔> --forbidden <清單> --output artifacts\releases`。指令做到寫出檔案為止，最後印出要自己跑的指令。
5. 在自己的安裝版打開「設定」的「版本」區塊，按「檢查更新」，看得到新版。

### 測試沒過時

`release.ps1` 停下來時，會印出要跑哪幾行。重跑 3 次還是沒有電腦的話，草稿和標籤都還能用，照印出來的兩行接著做。真的有測試沒過、還沒改成正式之前，刪掉草稿和標籤、修好、從第 3 步重來。刪的指令（以 `v0.5.1` 為例，說找不到的可以略過）：

```powershell
gh release delete v0.5.1 --repo Mukula1221/DeskNotifier --cleanup-tag --yes
```

```powershell
git push origin :refs/tags/v0.5.1
```

```powershell
git tag -d v0.5.1
```

重跑發布指令之前，刪掉 `artifacts\releases\v0.5.1`。資料夾已經存在時，發布指令會拒絕，不會蓋掉。

已經改成正式的版本不要刪，也不要用同一個版本號重發。同事的主程式可能已經下載了，修好之後發下一個版本，例如 `v0.5.2`。
