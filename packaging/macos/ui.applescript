-- 用 macOS 的輔助使用功能操作 Desk Notifier，給 try.sh 用。
-- windows：視窗的標題，一行一個。close：按視窗左上角的關閉。dump：列出視窗裡看得到的東西。press <名稱>：按下那個名稱的按鈕或選項。
on run argv
  set mode to item 1 of argv
  tell application "System Events"
    set found to (every process whose bundle identifier is "io.github.mukula1221.DeskNotifier")
    if (count of found) is 0 then return "沒有在執行"
    tell (item 1 of found)
      if mode is "windows" then
        set AppleScript's text item delimiters to linefeed
        return (name of every window) as text
      else if mode is "close" then
        click (first button of window 1 whose subrole is "AXCloseButton")
        return "關了"
      end if

      set report to ""
      repeat with e in (entire contents of window 1)
        try
          set label to name of e
          if label is missing value or label is "" then set label to description of e
          if mode is "dump" then
            set report to report & (role of e) & " | " & label & linefeed
          else if mode is "press" and label is (item 2 of argv) then
            if (name of every action of e) contains "AXPress" then
              perform action "AXPress" of e
            else
              click e
            end if
            return "按了 " & (role of e) & " " & label
          end if
        end try
      end repeat
      if mode is "dump" then return report
      error "畫面上沒有「" & (item 2 of argv) & "」"
    end tell
  end tell
end run
