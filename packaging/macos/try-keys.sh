#!/bin/bash
# 給 try-update.sh 準備：把程式改成多認得假的下載網站，包含簽主程式索引的金鑰和網站的憑證，兩個都用完就丟。
# 只給 CI 用，要在 pack.sh 之前跑。會改這個 repo 和旁邊 deskkit 的程式，打包出來的不能給人用。
# 用法：bash packaging/macos/try-keys.sh <放金鑰的資料夾>
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"; keys="$1"
change() { # change <檔案> <要換掉的樣子> <換成什麼>
  WITH="$3" perl -pi -e "s/$2/\$ENV{WITH}/" "$1"
  grep -qF "$3" "$1" || { echo "$1 裡找不到要換掉的地方"; exit 1; }
}

dotnet build "$root/tests/TryRelease" -c Release --nologo -v q
{ read -r key; read -r site; } < <("$root/tests/TryRelease/bin/Release/net10.0/TryRelease" key "$keys" | tr -d '\r')
# 原本的金鑰留著，才裝得了正式的插件
change "$root/src/DeskNotifier.Core/Updates/SigningKeys.cs" '"\];' "\", \"$key\"];"

# macOS 不讓腳本把憑證加進系統信任的清單，所以讓程式多認這一張，其他的照平常檢查
change "$root/../deskkit/src/DeskKit.Core/Updates/Downloader.cs" 'new SocketsHttpHandler \{ AllowAutoRedirect = false \}' \
  "new SocketsHttpHandler { AllowAutoRedirect = false, SslOptions = new() { RemoteCertificateValidationCallback = (_, certificate, _, problems) => problems == System.Net.Security.SslPolicyErrors.None || certificate?.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256) == \"$site\" } }"
