#!/bin/bash
# 在 Mac 上執行：把 Windows 編譯出來的 shell-mac 資料夾包成 .app
set -euo pipefail

if [ $# -ne 1 ] || [ ! -f "$1/ShellTrial" ]; then
  echo "用法：bash make-mac-app.sh <shell-mac 資料夾>" >&2
  exit 1
fi

source_folder="$1"
app="Desk Notifier Trial.app"

rm -rf "$app"
mkdir -p "$app/Contents/MacOS"
cp -R "$source_folder/." "$app/Contents/MacOS/"
mv "$app/Contents/MacOS/Info.plist" "$app/Contents/Info.plist"
chmod +x "$app/Contents/MacOS/ShellTrial"

# 沒有 Apple 開發者憑證時的臨時簽章，沒有簽章就不能跳通知
codesign --force --deep --sign - "$app"
codesign --verify --verbose "$app"
echo "完成：$PWD/$app"
