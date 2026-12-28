#!/bin/bash
# 讓裝好的程式從假的下載網站更新自己，走一遍使用者真正會走的流程：檢查、下載、換版本、重新啟動。
# 給 CI 用，接在 try.sh 後面跑。程式要用 tests/TryRelease 產生的金鑰編譯，不然不會採用假網站的主程式索引。
# 用法：bash packaging/macos/try-update.sh <pack.sh 的輸出資料夾> <放截圖的資料夾> <TryRelease key 的資料夾>
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; root="$(cd "$here/../.." && pwd)"
packed="$(cd "$1" && pwd)"; mkdir -p "$2"; out="$(cd "$2" && pwd)"; keys="$(cd "$3" && pwd)"
exec > >(tee "$out/steps-update.txt") 2>&1
source "$here/try-steps.sh"

site=""
serve() {
  [ -z "$site" ] || kill "$site"
  "$root/tests/TryRelease/bin/Release/net10.0/TryRelease" serve "$keys" "$1" "$2" >> "$out/site.txt" 2>&1 & site=$!
}
trap 'kill "$site" "$watching"' EXIT
# 登入時 macOS 會照登入項目的設定檔啟動程式
log_in() { launchctl bootout "gui/$(id -u)/$(basename "$agent" .plist)" 2>/dev/null; launchctl bootstrap "gui/$(id -u)" "$agent"; }
# 按「檢查更新」和「下載並更新」，直到「版本」區塊說下載好了
downloaded() { ui dump | grep -F 重新啟動並更新 && return 0; ui press 下載並更新 || ui press 檢查更新; return 1; }

dotnet build "$root/tests/TryRelease" -c Release --nologo -v q | tail -3
rm -rf "$app"; ditto -xk "$packed/DeskNotifierApp-macOS-Portable.zip" ~/Applications
rm -rf ~/Library/Caches/velopack/DeskNotifierApp

echo "== 登入時啟動，按「重新啟動並更新」 =="
serve "$packed/next" 99.0.0
open "$app" --args --host-releases https://localhost:8443/releases
check "登入項目記得下載網站" within 60 grep -qF localhost:8443 "$agent"
osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'; within 30 none_running
seen=$(banners); check "登入時由 macOS 啟動" log_in
check "登入時啟動有在執行" within 30 one_running
within 60 new_banner; check "登入時啟動不打開視窗" no_window
check "登入時啟動，不會搶走正在用的程式" not_in_front
open "$app"
check "點一次程式，視窗回來" within 30 has_window
check "打得開「設定」" pressed press 設定
check "從網站下載好新版" within 120 downloaded
shot 7-downloaded
check "按「重新啟動並更新」" pressed press 重新啟動並更新
check "換成新版" within 60 is_version 99.0.0
check "換完自己打開視窗" within 60 has_window
check "只有一份在執行" one_running
check "更新之後簽章還是對的" codesign --verify --deep --strict --verbose=2 "$app"
sleep 2; shot 8-restarted

echo "== 下載好之後，下次登入時換上 =="
later="$packed/later"; mkdir -p "$later"
bash "$here/pack.sh" "$later" "" 100.0.0 > "$out/pack-later.log" 2>&1 || { tail -20 "$out/pack-later.log"; exit 1; }
serve "$later" 100.0.0
check "打得開「設定」" pressed press 設定
check "從網站下載好下一版" within 120 downloaded
osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'; within 30 none_running
seen=$(banners); check "再登入一次" log_in
check "登入時換成新版" within 60 is_version 100.0.0
check "換完自己啟動" within 60 one_running
check "換完跳得出通知" within 60 new_banner
check "登入時換版本不打開視窗" no_window
check "登入時換版本，不會搶走正在用的程式" not_in_front
osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'
check "關得掉" within 30 none_running
check "log 沒有錯誤" clean_log
cat "$data"/logs/* > "$out/log-update.txt" 2>/dev/null; cat "$out/site.txt"
cp ~/Library/Logs/velopack_DeskNotifierApp.log "$out/" 2>/dev/null
finish
