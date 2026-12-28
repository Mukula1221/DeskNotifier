-- 用 macOS 的輔助使用功能操作選單列的圖示和通知中心，給 try.sh 和 try-update.sh 用。主視窗用 ui.swift。
-- tray-help：選單列圖示的提示文字。tray：按選單列的圖示，列出選單。tray-press <名稱>：按選單裡的那一項。
-- center：列出畫面上的通知和上面的按鈕。center-all <圖檔>：打開通知中心，列出全部的通知並截圖。center-open <文字>：點有那段文字的通知，橫幅收起來了就到通知中心點。center-press <文字> <按鈕>：按那則通知的按鈕。
on run argv
	if item 1 of argv starts with "center" then return my doCenter(argv)
	return my doTray(argv)
end run

on doTray(argv)
	tell application "System Events"
		set theApp to first process whose bundle identifier is "io.github.mukula1221.DeskNotifier"
		set theItem to menu bar item 1 of menu bar (count of menu bars of theApp) of theApp
		if item 1 of argv is "tray-help" then return help of theItem
		click theItem
		delay 1
		if (count of argv) is 1 then
			set theNames to name of every menu item of menu 1 of theItem
			set AppleScript's text item delimiters to linefeed
			return theNames as text
		end if
		click (first menu item of menu 1 of theItem whose name is (item 2 of argv))
	end tell
	return "按了 " & (item 2 of argv)
end doTray

on doCenter(argv)
	set theMode to item 1 of argv
	if theMode is "center-all" then
		my clickClock()
		delay 2
		do shell script "screencapture -x " & quoted form of (item 2 of argv)
		set theReport to my doCenter({"center"})
		my clickClock()
		delay 1
		return "通知中心：" & linefeed & theReport
	end if
	if theMode is "center-open" then
		try
			return my doCenter({"center-press-open", item 2 of argv})
		end try
		my clickClock()
		delay 2
		return my doCenter({"center-press-open", item 2 of argv})
	end if
	set theReport to ""
	tell application "System Events"
		set theApps to (every process whose bundle identifier is "com.apple.notificationcenterui")
		if (count of theApps) is 0 then return "沒有通知中心"
		repeat with theWindow in (windows of item 1 of theApps)
			set theElements to {}
			try
				set theElements to entire contents of theWindow
			end try
			repeat with theElement in theElements
				set isNotice to false
				try
					set isNotice to (subrole of theElement) starts with "AXNotificationCenter"
				end try
				if isNotice then
					set theText to ""
					repeat with thePart in (static texts of theElement)
						try
							set theText to theText & (value of thePart) & " | "
						end try
					end repeat
					if theMode is "center" then
						repeat with theAction in (actions of theElement)
							set theText to theText & "[" & (description of theAction) & "]"
						end repeat
						set theReport to theReport & theText & linefeed
					else if theText contains (item 2 of argv) then
						if theMode is "center-press-open" then
							perform action "AXPress" of theElement
							return "點了 " & theText
						end if
						repeat with theAction in (actions of theElement)
							if (description of theAction) is (item 3 of argv) then
								perform theAction
								return "按了 " & (item 3 of argv)
							end if
						end repeat
					end if
				end if
			end repeat
		end repeat
	end tell
	if theMode is "center" then return theReport
	error "通知中心沒有「" & (item 2 of argv) & "」"
end doCenter

-- 按選單列的時間會打開通知中心，再按一次關掉
on clickClock()
	tell application "System Events"
		set theNames to {}
		repeat with theItem in (menu bar items of menu bar 1 of (first process whose bundle identifier is "com.apple.controlcenter"))
			set theName to description of theItem
			if theName is "Clock" then
				click theItem
				return
			end if
			set end of theNames to theName
		end repeat
	end tell
	set AppleScript's text item delimiters to ", "
	error "選單列沒有時間，只有 " & (theNames as text)
end clickClock
