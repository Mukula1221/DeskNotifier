#!/bin/bash
# 在 Mac 上打開打包好的程式，照使用者會做的事走一遍，每一步檢查結果並截圖。有一項不對就失敗。
# 給 CI 用：會寫進登入項目和鑰匙圈，不要在自己的 Mac 上跑。
# 用法：bash packaging/macos/try.sh <pack.sh 的輸出資料夾> <放截圖的資料夾>
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; packed="$(cd "$1" && pwd)"; mkdir -p "$2"; out="$(cd "$2" && pwd)"
app=~/Applications/"Desk Notifier.app"; program="$app/Contents/MacOS/DeskNotifier"
data=~/Library/"Application Support"/DeskNotifier; agent=~/Library/LaunchAgents/io.github.mukula1221.DeskNotifier.plist
failed=0

ui() { osascript "$here/ui.applescript" "$@" 2>&1; }
shot() { screencapture -x "$out/$1.png"; }
within() { local seconds="$1"; shift; for _ in $(seq 1 "$seconds"); do "$@" >/dev/null 2>&1 && return 0; sleep 1; done; return 1; }
check() { local what="$1"; shift; if "$@" >/dev/null 2>&1; then echo "通過　$what"; else echo "失敗　$what"; failed=1; shot "failed-$failed-$RANDOM"; fi; }
has_window() { ui windows | grep -qx 'Desk Notifier'; }
no_window() { ! has_window; }
one_running() { [ "$(pgrep -x DeskNotifier | wc -l)" -eq 1 ]; }
none_running() { ! pgrep -x DeskNotifier; }
clean_log() { ls "$data"/logs/* && ! grep -hE '失敗|例外|出錯' "$data"/logs/*; }

sw_vers
mkdir -p ~/Applications; rm -rf "$app"; ditto -xk "$packed/DeskNotifierApp-osx-Portable.zip" ~/Applications
check "簽章完整" codesign --verify --deep --strict "$app"

open "$app"
check "打開後看得到主視窗" within 40 has_window
sleep 3; shot 1-first-start; ui dump > "$out/1-first-start.txt"
check "登記了登入時自動啟動" grep -qF "$program" "$agent"
check "加密用的金鑰存進鑰匙圈" security find-generic-password -s DeskNotifier

ui close
check "關掉視窗，視窗不見了" within 10 no_window
check "關掉視窗，程式還在執行" one_running
echo "　　　只剩圖示時的記憶體：$(ps -axo rss,comm | grep '[D]eskNotifier$' | awk '{printf "%d MB", $1/1024}')"
shot 2-window-closed
open "$app"
check "再點一次程式，視窗回來" within 10 has_window
ui close; within 10 no_window
"$program" & second=$!
check "直接執行第二份，視窗回來" within 10 has_window
check "第二份自己結束" within 10 one_running
wait "$second"

osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'
check "選「結束」後程式關掉" within 20 none_running
check "log 沒有錯誤" clean_log
cat "$data"/logs/* > "$out/log.txt" 2>/dev/null

"$program" --background &
sleep 8; check "登入時啟動只有圖示，不打開視窗" no_window; shot 3-background
check "登入時啟動有在執行" one_running
pkill -x DeskNotifier; within 20 none_running
exit $failed
