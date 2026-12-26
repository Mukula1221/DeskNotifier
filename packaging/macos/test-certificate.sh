#!/bin/bash
# 產生一張用完就丟的簽章憑證，放進新的鑰匙圈。給 CI 用，正式版一直用同一張。
# 用法：bash packaging/macos/test-certificate.sh <要建立的鑰匙圈檔> <憑證名稱>
set -euo pipefail
keychain="$1"; name="$2"; password="$(uuidgen)"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT

/usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -keyout "$work/key.pem" -out "$work/certificate.pem" -days 7 -subj "/CN=$name" -extensions sign \
  -config <(printf '%s\n' '[req]' 'distinguished_name=name' '[name]' '[sign]' 'keyUsage=critical,digitalSignature' 'extendedKeyUsage=critical,codeSigning' 'basicConstraints=critical,CA:false') 2>/dev/null
/usr/bin/openssl pkcs12 -export -inkey "$work/key.pem" -in "$work/certificate.pem" -out "$work/certificate.p12" -passout "pass:$password"

security create-keychain -p "$password" "$keychain"
security set-keychain-settings "$keychain"
security unlock-keychain -p "$password" "$keychain"
security import "$work/certificate.p12" -k "$keychain" -P "$password" -T /usr/bin/codesign >/dev/null
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$password" "$keychain" >/dev/null 2>&1

# codesign 只在這份清單裡的鑰匙圈找憑證。原本的要留著，程式的密碼存在那裡
security list-keychains -d user | tr -d '" ' | tr '\n' '\0' | xargs -0 security list-keychains -d user -s "$keychain"
echo "簽章憑證「$name」放在 $keychain"
