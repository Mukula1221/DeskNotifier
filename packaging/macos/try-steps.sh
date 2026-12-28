# try.sh、try-open.sh 和 try-update.sh 共用的檢查。用法：先設好 here、packed、out，再 source 這個檔
app=~/Applications/"Desk Notifier.app"; program="$app/Contents/MacOS/DeskNotifier"
data=~/Library/"Application Support"/DeskNotifier; agent=~/Library/LaunchAgents/io.github.mukula1221.DeskNotifier.plist
failed=0
# macOS 收到通知之後做了什麼
log stream --level info --style compact --predicate '(process == "usernoted" OR process == "NotificationCenter") AND eventMessage CONTAINS "DeskNotifier"' >> "$out/notifications.log" 2>&1 & watching=$!
trap 'kill "$watching"' EXIT

# 操作主視窗的工具。編譯不過的話，後面每一步都會失敗，看不出原因
window_tool="$(mktemp -d)/ui"; swiftc -O "$here/ui.swift" -o "$window_tool" || exit 1
ui() { case "$1" in tray* | center*) osascript "$here/ui.applescript" "$@" 2>&1 ;; *) "$window_tool" "$@" 2>&1 ;; esac; }
shot() { screencapture -x "$out/$1.png"; }
# within <秒數> <檢查>：一直試到成功或超過秒數，至少試一次。沒有成功的話，印出最後一次的結果。成功就往下走，所以秒數寧可多給
within() { local said end=$((SECONDS + $1)); shift; while ! said="$("$@" 2>&1)"; do [ "$SECONDS" -lt "$end" ] || { echo "$said"; return 1; }; sleep 0.5; done; }
check() {
  local what="$1" said; shift
  if said="$("$@" 2>&1)"; then echo "通過　${what}"; return; fi
  failed=$((failed + 1)); shot "failed-${failed}"
  echo "失敗　${what}（截圖 failed-${failed}.png）"; echo "　　　視窗：$(ui windows | head -3 | tr '\n' ' ')"
  [ -z "$said" ] || echo "$said" | tail -8 | cut -c1-400 | sed 's/^/　　　/'
}
has_window() { ui windows | grep -qx 'Desk Notifier'; }
# 讀不到畫面不算沒有視窗
no_window() { local all; all="$(ui windows)" || { echo "$all"; return 1; }; ! grep -x 'Desk Notifier' <<< "$all"; }
one_running() { [ "$(pgrep -x DeskNotifier | wc -l)" -eq 1 ]; }
none_running() { ! pgrep -x DeskNotifier; }
clean_log() { ls "$data"/logs/* && ! grep -hE '失敗|例外|出錯|沒有允許' "$data"/logs/*; }
# 橫幅只停 5 秒，電腦忙的時候看畫面會來不及，所以看 macOS 的紀錄：從 seen=$(banners) 之後，有沒有再跳出新的橫幅
banners() { grep -oE 'listItem: [^ ]+ from app [^,]+, canDisplayWhileCenterIsClosed: true' "$out/notifications.log" | sort -u | wc -l | tr -d " "; }
new_banner() { [ "$(banners)" -gt "$seen" ]; }
# 橫幅自己收起來之後還在通知中心，打開來才知道有沒有真的收回
arrived() { local all; all="$(ui center-all "$out/center-arrived.png")"; echo "$all"; grep -qF "$1" <<< "$all"; }
withdrawn() { local all; all="$(ui center-all "$out/center-withdrawn.png")" || { echo "$all"; return 1; }; ! grep -F "$1" <<< "$all"; }
pressed() { local said; said="$(ui "$@")"; echo "$said"; [[ "$said" =~ ^(按|點)了 ]]; }
tray_says() { local said; said="$(ui tray-help)"; echo "$said"; grep -qF "$1" <<< "$said"; }
has_text() { ui dump | grep -E "$1"; }
no_text() { local all; all="$(ui dump)" && ! grep -F "$1" <<< "$all"; }
dark() { osascript -e "tell application \"System Events\" to tell appearance preferences to set dark mode to $1"; sleep 2; }
# type_keys <按鍵>：按 ⌘ 加上那個鍵。type_keys <按鍵> <文字>：再打字
type_keys() { osascript -e "tell application \"System Events\" to keystroke \"$1\" using command down" -e 'delay 1' ${2:+-e "tell application \"System Events\" to keystroke \"$2\""}; }
# 別的程式來讀。要跳視窗問使用者的話會一直等，所以設時限
readable_by_others() { perl -e 'alarm 15; exec @ARGV' security find-generic-password -s DeskNotifier -w > /dev/null; }
is_version() { [ "$(plutil -extract CFBundleShortVersionString raw "$app/Contents/Info.plist")" = "$1" ]; }
in_dock() { osascript -e 'tell application "System Events" to get name of every UI element of list 1 of process "Dock"' | grep -q 'Desk Notifier'; }
not_in_dock() { ! in_dock; }
# 登出、重新開機、關機時 macOS 也是這樣請程式結束，多帶一個原因。程式回答取消（-128）的話，登出會被擋住。平常的結束一定會回答取消，再自己關掉
quit_for_logout() { local answer; answer="$(osascript -e 'tell application id "io.github.mukula1221.DeskNotifier" to «event aevtquit» given «class why?»:«constant ****rlgo»' 2>&1)"; echo "程式回答：${answer:-可以結束}"; ! grep -qF -- '-128' <<< "$answer"; }
# 最前面的是 Desk Notifier，使用者打的字會進來
in_front() { local front; front="$(lsappinfo info -only bundleid "$(lsappinfo front)")"; echo "最前面的是 ${front}"; grep -qF io.github.mukula1221.DeskNotifier <<< "$front"; }
not_in_front() { ! in_front; }

# 和使用者一樣用安裝檔裝，選「只為我安裝」
install_app() {
  sw_vers; mkdir -p ~/Applications; rm -rf "$app"
  check "安裝檔裝得起來" installer -pkg "$packed/DeskNotifierApp-macOS-Setup.pkg" -target CurrentUserHomeDirectory
  check "簽章完整" codesign --verify --deep --strict --verbose=2 "$app"
  check "裝好之後自己打開，看得到主視窗" within 60 has_window
  # 視窗打不開的話，後面每一項都會等到逾時才失敗，所以直接停
  has_window || { open "$app"; within 30 has_window; } || finish
}

# 全部做完時呼叫，有一項不對就失敗
finish() {
  cp ~/Library/Logs/DiagnosticReports/DeskNotifier* "$out/" 2>/dev/null && echo "程式當掉過，報告在截圖的資料夾"
  [ "$failed" -eq 0 ] || echo "有 ${failed} 項沒過"
  exit $((failed > 0))
}
