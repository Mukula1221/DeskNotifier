#!/bin/bash
# 在 Mac 上打包 macOS 版。Velopack 只能在 Mac 上打包 macOS 版。
# 用法：bash packaging/macos/pack.sh <輸出資料夾> [帶哪一版 .NET，沒給就是這台電腦的 SDK 那一版] [版本，沒給就是 Directory.Build.props 的]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; root="$(cd "$here/../.." && pwd)"
mkdir -p "$1"; output="$(cd "$1" && pwd)"; runtime="${2:-}"
version="${3:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")}"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT

cd "$root"
dotnet tool restore
dotnet publish src/DeskNotifier.App/DeskNotifier.App.csproj -c Release -r osx-arm64 --self-contained -o "$work/publish" --nologo \
  "-p:Version=$version" ${runtime:+"-p:RuntimeFrameworkVersion=$runtime"}

# .dll、.json 放在 MacOS 資料夾的話，它們的簽章記在檔案的附加屬性上，Velopack 更新時不會保留，更新之後整個程式的簽章就壞了。
# 放在 Resources 就由整個程式的簽章一起保護。MacOS 只留啟動程式，和讓它找到 Resources 的連結
contents="$work/Desk Notifier.app/Contents"
mkdir -p "$contents/MacOS" "$contents/Resources"
mv "$work/publish" "$contents/Resources/app"
mv "$contents/Resources/app/DeskNotifier" "$contents/MacOS/DeskNotifier"
ln -s ../Resources/app/DeskNotifier.dll "$contents/MacOS/DeskNotifier.dll"
cp "$here/DeskNotifier.icns" "$contents/Resources/"
cp "$here/Info.plist" "$contents/"
plutil -replace CFBundleShortVersionString -string "$version" "$contents/Info.plist"
plutil -replace CFBundleVersion -string "$version" "$contents/Info.plist"

# vpk 只會簽 MacOS 資料夾裡的執行檔。微軟的檔案帶著自己的簽章，直接換掉的話，macOS 15 的 codesign 會嫌裡面的時間不對，所以先移除
find "$contents/Resources/app" -type f -exec sh -c 'file -b "$1" | grep -q "^Mach-O"' _ {} \; -print0 > "$work/programs"
xargs -0 codesign --remove-signature < "$work/programs"
xargs -0 codesign --options runtime --entitlements "$here/DeskNotifier.entitlements" --sign - < "$work/programs"

dotnet vpk pack --packId DeskNotifierApp --packVersion "$version" --packDir "$work/Desk Notifier.app" --runtime osx-arm64 \
  --packTitle "Desk Notifier" --mainExe DeskNotifier \
  --signAppIdentity=- --signEntitlements "$here/DeskNotifier.entitlements" --outputDir "$output"

# Velopack 取的檔名寫舊名稱 osx。給人下載的兩個改寫 macOS，更新用的套件只有程式會抓，不改
mv "$output/DeskNotifierApp-osx-Setup.pkg" "$output/DeskNotifierApp-macOS-Setup.pkg"
mv "$output/DeskNotifierApp-osx-Portable.zip" "$output/DeskNotifierApp-macOS-Portable.zip"
