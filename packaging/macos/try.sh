#!/bin/bash
# 在 Mac 上打開打包好的程式，照使用者會做的事走一遍，每一步檢查結果並截圖。有一項不對就失敗。
# 給 CI 用：會寫進登入項目和鑰匙圈，也會打開通知中心，不要在自己的 Mac 上跑。
# 中途會再打包一個新版來試更新，所以要有原始碼和 .NET 的 SDK。
# 用法：bash packaging/macos/try.sh <pack.sh 的輸出資料夾> <放截圖的資料夾>
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; root="$(cd "$here/../.." && pwd)"
packed="$(cd "$1" && pwd)"; mkdir -p "$2"; out="$(cd "$2" && pwd)"
# 每一步的結果也留一份在截圖的資料夾
exec > >(tee "$out/steps.txt") 2>&1
source "$here/try-steps.sh"

# 腳本有語法錯誤的話，後面每一步都會失敗，看不出原因
osacompile -o "$(mktemp -d)/ui.scpt" "$here/ui.applescript" || exit 1
# GitHub 的 Mac 平常關著通知中心
launchctl enable "gui/$(id -u)/com.apple.notificationcenterui.agent"
launchctl bootstrap "gui/$(id -u)" /System/Library/LaunchAgents/com.apple.notificationcenterui.plist 2>/dev/null
launchctl kickstart -k "gui/$(id -u)/com.apple.notificationcenterui.agent"

echo "== 安裝，第一次打開 =="
install_app
check "視窗打開時出現在 Dock" within 15 in_dock
check "第一次打開，Desk Notifier 在最前面" within 15 in_front
check "問能不能跳通知，按「允許」" within 60 pressed center-press "Desk Notifier" Allow
check "按了允許，畫面不再說沒有允許" within 30 no_text 沒有允許
shot 1-first-start; ui dump > "$out/1-first-start.txt"
check "登記了登入時自動啟動" grep -qF "$program" "$agent"
# macOS 把更新過的程式當成別的程式，別的程式讀得到，更新之後才讀得到
check "加密用的金鑰存進鑰匙圈，別的程式也讀得到" readable_by_others

echo "== 關掉再打開 =="
ui close
check "關掉視窗，視窗不見了" within 30 no_window
check "關掉視窗，程式還在執行" one_running
check "關掉視窗，Dock 的圖示不見了" within 15 not_in_dock
check "關掉視窗，換原本在用的程式到最前面" within 15 not_in_front
ui tray | tee "$out/2-tray.txt"; shot 2-tray; osascript -e 'tell application "System Events" to key code 53'
echo "只剩圖示時的記憶體：$(footprint -p "$(pgrep -x DeskNotifier)" 2>/dev/null | grep -oE 'Footprint: [0-9]+ [KMG]B')"
open "$app"
check "再點一次程式，視窗回來" within 30 has_window
check "再點一次程式，Desk Notifier 在最前面" within 15 in_front
ui close; within 30 no_window
"$program" & second=$!
check "直接執行第二份，視窗回來" within 30 has_window
check "第二份自己結束" within 30 one_running
wait "$second"
ui close; within 30 no_window
check "選單列的「打開」，視窗回來" pressed tray-press 打開
check "選單列的「打開」，看得到視窗" within 30 has_window
check "選單列的「打開」，Desk Notifier 在最前面" within 15 in_front
check "選單列的「結束」" pressed tray-press 結束
check "結束後程式關掉" within 30 none_running

echo "== 通知 =="
dotnet build "$root/tests/TryPlugin" -c Release -o "$out/../try-plugin" --nologo -v q | tail -3
mkdir -p "$data/plugins/TryPlugin"; cp "$out/../try-plugin/"*.dll "$out/../try-plugin/"*.deps.json "$data/plugins/TryPlugin/"
jq '.Connections = [{ConnectionId: "try", PluginId: "try", IsEnabled: true, Values: {}}] | .HasSeenWelcome = true' "$data/settings.json" > "$out/settings.json" && mv "$out/settings.json" "$data/settings.json"
seen=$(banners); "$program" --background &
check "登入時啟動有在執行" within 30 one_running
check "剛啟動就收到的通知，跳得出橫幅" within 60 new_banner
# 通知跳出來時已經啟動完了，這時候沒有視窗才算數。剛開始執行就看的話，視窗可能只是還沒打開
check "登入時啟動不打開視窗" no_window
seen=$(banners); shot 3-notification
check "在背景啟動，不會搶走正在用的程式" not_in_front
check "點通知" pressed center-open 小明
check "點了通知，視窗打開" within 30 has_window
check "點了通知，Desk Notifier 在最前面" within 15 in_front
sleep 2; shot 4-opened; ui dump > "$out/4-opened.txt"
check "點過的通知收掉了" within 30 withdrawn 小明
check "看過之後沒有未讀" within 15 tray_says 沒有新通知
ui close
check "跳出第二則通知" within 90 new_banner
ui center | tee "$out/3-notification.txt"
check "按「標成已讀」" pressed center-press 小美 標成已讀
check "標成已讀之後沒有未讀" within 30 tray_says 沒有新通知
check "標成已讀的通知收掉了" within 30 withdrawn 小美
check "按按鈕不會打開視窗" no_window

echo "== 每個畫面 =="
open "$app"; within 30 has_window
for look in light dark; do
  for page in 所有通知:list 插件:plugins 設定:settings; do check "打得開「${page%:*}」" pressed press "${page%:*}"; sleep 1; shot "5-${look}-${page#*:}"; done
  ui tray > /dev/null; shot "5-${look}-tray"; osascript -e 'tell application "System Events" to key code 53'
  [ "$look" = dark ] || dark true
done
dark false

check "打得開「所有通知」" pressed press 所有通知
type_keys f abc
check "按 ⌘F 之後打字，字在搜尋框裡" within 30 has_text '搜尋 .* abc'
type_keys a; osascript -e 'tell application "System Events" to key code 51'

echo "== 安裝正式的插件 =="
# 從 GitHub 下載發布的插件，重新啟動。沒有帳號可以用，所以只看載入得起來、看得到要填的欄位
check "打得開「插件」" pressed press 插件
check "按「查看可安裝插件」" within 30 pressed press 查看可安裝插件
for plugin in Mail2000 Mattermost; do
  check "看得到可以安裝的「${plugin}」" within 90 pressed press "$plugin"
  check "安裝「${plugin}」" within 30 pressed press 安裝
  check "「${plugin}」裝好了，等重新啟動" within 120 has_text "重新啟動後才會裝好.*${plugin}"
done
shot 5-plugin-store; ui dump > "$out/5-plugins.txt"
# 小視窗下方和「插件」畫面上方都有「重新啟動」，先找到的是最前面的小視窗
check "按「重新啟動」" pressed press 重新啟動
sleep 5
check "重新啟動之後視窗回來" within 60 has_window
check "重新啟動之後只有一份" within 30 one_running
check "重新啟動之後，Desk Notifier 在最前面" within 15 in_front
check "打得開「插件」" within 30 pressed press 插件
for page in Mail2000:信箱網址 Mattermost:伺服器網址; do
  check "「${page%:*}」載入好了" within 60 pressed press-last "${page%:*}"
  check "看得到「${page#*:}」" within 30 has_text "${page#*:}"
  shot "5-plugin-${page%:*}"
done
ui close

osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'
check "從系統結束，程式關掉" within 30 none_running
check "結束後通知中心沒有留下通知" within 30 withdrawn 試用插件

echo "== 更新到新版 =="
# try-update.sh 也用這一份
next="$packed/next"; mkdir -p "$next"
bash "$here/pack.sh" "$next" "" 99.0.0 > "$out/pack-next.log" 2>&1 || { tail -20 "$out/pack-next.log"; exit 1; }
"$app/Contents/MacOS/UpdateMac" apply --norestart --package "$next/DeskNotifierApp-99.0.0-osx-full.nupkg" > "$out/update.txt" 2>&1
check "換成新版" within 60 is_version 99.0.0
check "更新之後簽章還是對的" codesign --verify --deep --strict --verbose=2 "$app"

# 和重新登入時一樣在背景啟動。讀不到原本的密碼時，macOS 會跳視窗問，插件就不會啟動
seen=$(banners); "$program" --background &
check "新版跳得出通知，不用再問能不能跳" within 60 new_banner
sleep 6; check "橫幅收起來之後，通知中心找得到，內文照原樣" within 30 arrived '進度 100% %@ %d'
open "$app"
check "新版打得開，讀得到原本存的金鑰" within 60 has_window
check "新版的畫面沒有說不允許跳通知" within 30 no_text 沒有允許
sleep 1; shot 6-updated; cat "$data"/logs/* | grep -F 通知清單壞掉 && failed=$((failed + 1))
check "登出時請程式結束，不會擋住登出" quit_for_logout
check "新版也關得掉" within 30 none_running
check "log 沒有錯誤" clean_log
cat "$data"/logs/* > "$out/log.txt" 2>/dev/null
finish
