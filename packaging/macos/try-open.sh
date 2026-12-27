#!/bin/bash
# 要發布的那一份打包好之後，用安裝檔裝起來，確認打得開、關得掉。其他的步驟 CI 用 try.sh 跑過了。
# 給 CI 用：會寫進登入項目和鑰匙圈，不要在自己的 Mac 上跑。
# 用法：bash packaging/macos/try-open.sh <pack.sh 的輸出資料夾> <放截圖的資料夾>
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
packed="$(cd "$1" && pwd)"; mkdir -p "$2"; out="$(cd "$2" && pwd)"
exec > >(tee "$out/steps.txt") 2>&1
source "$here/try-steps.sh"

install_app
sleep 2; shot opened
check "視窗上看得到「所有通知」" has_text 所有通知
osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to quit'
check "關得掉" within 20 none_running
# 第一次打開、沒有事要記的話，不會有 log 檔
if ls "$data"/logs/* > /dev/null 2>&1; then check "log 沒有錯誤" clean_log; else echo "沒有 log 檔"; fi
finish
