#!/bin/bash
# 照使用者會做的事移除程式：先保留設定，裝回來，再全部刪掉。每一步檢查結果並截圖。
# 給 CI 用，接在 try-update.sh 後面跑。會刪掉真的設定和鑰匙圈裡的密碼，不要在自己的 Mac 上跑。
# 用法：bash packaging/macos/try-uninstall.sh <pack.sh 的輸出資料夾> <放截圖的資料夾>
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
packed="$(cd "$1" && pwd)"; mkdir -p "$2"; out="$(cd "$2" && pwd)"
exec > >(tee "$out/steps-uninstall.txt") 2>&1
source "$here/try-steps.sh"

removal() { TRY_REMOVAL=1 ui "$@"; }
removal_window() { removal windows | grep -qx '移除 Desk Notifier'; }
removal_pressed() { local said; said="$(removal press "$1")"; echo "$said"; [[ "$said" =~ ^(按|點)了 ]]; }
removal_says() { removal dump | grep -F "$1"; }
gone() { [ ! -e "$1" ]; }
has_key() { security find-generic-password -s DeskNotifier; }
no_key() { ! has_key; }
no_receipts() { ! ls ~/Library/Receipts/io.github.mukula1221.DeskNotifier.* 2>/dev/null; }
no_copies() { ! ls -d "$(getconf DARWIN_USER_TEMP_DIR)"DeskNotifier-remove-* 2>/dev/null; }
open_removal() {
  check "打得開「設定」" within 30 pressed press 設定
  check "按「移除…」" within 30 pressed press 移除…
  check "移除視窗打開了" within 60 removal_window
}

osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'; within 30 none_running
install_app

echo "== 移除並保留設定 =="
check "鑰匙圈裡有金鑰" within 30 has_key
open_removal; sleep 1; shot 1-choose
check "按「移除」" removal_pressed 移除
check "說移除好了" within 120 removal_says '已移除 Desk Notifier'
sleep 1; shot 2-kept; removal dump > "$out/2-kept.txt"
check "程式刪掉了" gone "$app"
check "登入時自動啟動的設定刪掉了" gone "$agent"
check "安裝工具的檔案刪掉了" gone ~/Library/Caches/velopack/DeskNotifierApp
check "安裝工具的 log 刪掉了" gone ~/Library/Logs/velopack_DeskNotifierApp.log
check "安裝紀錄刪掉了" no_receipts
check "設定還在" test -f "$data/settings.json"
check "金鑰還在" has_key
check "有手動移除的步驟" test -f "$data/手動移除的步驟.txt"
check "按「關閉」" removal_pressed 關閉
check "移除程式結束了" within 30 none_running
check "暫存資料夾裡的移除程式也刪掉了" within 60 no_copies

echo "== 裝回來，完整移除 =="
install_app
check "設定還在" test -f "$data/settings.json"
check "登入時自動啟動恢復了" within 30 grep -qF "$program" "$agent"
check "「已經移除」的說明刪掉了" within 30 gone "$data/手動移除的步驟.txt"
open_removal
check "選「完整移除」" removal_pressed 完整移除
check "按「移除」" removal_pressed 移除
check "再問一次" within 30 removal_says '要全部刪除嗎？'
sleep 1; shot 3-ask
check "按「全部刪除」" removal_pressed 全部刪除
check "說移除好了" within 120 removal_says '已移除 Desk Notifier'
sleep 1; shot 4-removed; removal dump > "$out/4-removed.txt"
check "程式刪掉了" gone "$app"
check "設定刪掉了" gone "$data"
check "登入時自動啟動的設定刪掉了" gone "$agent"
check "鑰匙圈裡都刪掉了" no_key
check "按「關閉」" removal_pressed 關閉
check "暫存資料夾裡的移除程式也刪掉了" within 60 no_copies
# 系統會在程式關掉時再寫一次，所以等移除程式也結束才看
check "系統記的偏好設定刪掉了" gone ~/Library/Preferences/io.github.mukula1221.DeskNotifier.plist

echo "還留在這台電腦的（只列出來看）："
find ~/Library -iname '*desknotifier*' -not -path '*/DiagnosticReports/*' 2>/dev/null | head -20
pkgutil --volume ~ --pkgs 2>/dev/null | grep -i desknotifier
finish
