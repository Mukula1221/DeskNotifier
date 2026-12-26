#!/bin/bash
# 在 Mac 上打包 macOS 版。Velopack 只能在 Mac 上打包 macOS 版。
# 用法：bash packaging/macos/pack.sh <輸出資料夾> <簽章憑證名稱>
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; root="$(cd "$here/../.." && pwd)"
mkdir -p "$1"; output="$(cd "$1" && pwd)"; certificate="$2"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT

version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")"
cp "$here/Info.plist" "$work/Info.plist"
plutil -replace CFBundleShortVersionString -string "$version" "$work/Info.plist"
plutil -replace CFBundleVersion -string "$version" "$work/Info.plist"

cd "$root"
dotnet tool restore
dotnet publish src/DeskNotifier.App/DeskNotifier.App.csproj -c Release -r osx-arm64 --self-contained -o "$work/publish" --nologo
dotnet vpk pack --packId DeskNotifierApp --packVersion "$version" --packDir "$work/publish" --runtime osx-arm64 \
  --packTitle "Desk Notifier" --mainExe DeskNotifier --plist "$work/Info.plist" --icon "$here/DeskNotifier.icns" \
  --signAppIdentity "$certificate" --signEntitlements "$here/DeskNotifier.entitlements" --outputDir "$output"
