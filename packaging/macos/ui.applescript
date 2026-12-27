-- 用 macOS 的輔助使用功能操作 Desk Notifier 和通知中心，給 try.sh 用。
-- windows：主視窗的標題。close：按視窗左上角的關閉。dump：列出視窗裡的東西。press <名稱>：按下那個名稱的按鈕或選項。press-last <名稱>：左側選單也有同樣名稱時，按頁面上的那一個。
-- tray-help：選單列圖示的提示文字。tray：按選單列的圖示，列出選單。tray-press <名稱>：按選單裡的那一項。
-- center：列出畫面上的通知和上面的按鈕。center-all <圖檔>：打開通知中心，列出全部的通知並截圖。center-open <文字>：點有那段文字的通知，橫幅收起來了就到通知中心點。center-press <文字> <按鈕>：按那則通知的按鈕。
on run argv
	set theMode to item 1 of argv
	if theMode starts with "center" then return my doCenter(argv)
	if theMode starts with "tray" then return my doTray(argv)
	return my doWindow(argv)
end run

on doWindow(argv)
	set theMode to item 1 of argv
	tell application "System Events"
		set theApps to (every process whose bundle identifier is "io.github.mukula1221.DeskNotifier")
		if (count of theApps) is 0 then return "沒有在執行"
		set theApp to item 1 of theApps
		if theMode is "windows" then
			set theNames to name of every window of theApp
			set AppleScript's text item delimiters to linefeed
			return theNames as text
		end if

		set theWindow to window 1 of theApp
		if theMode is "close" then
			click (first button of theWindow whose subrole is "AXCloseButton")
			return "關了"
		end if
		if theMode is "dump" then return my listElement(theWindow, "")

		set theFound to my buttonsCalled(theWindow, item 2 of argv, theMode is "press")
		if theFound is not {} then
			my pressElement(last item of theFound)
			return "按了 " & (item 2 of argv)
		end if
	end tell
	error "畫面上沒有「" & (item 2 of argv) & "」"
end doWindow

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
		my showMore()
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

-- macOS 15 的通知中心放不下時，比較舊的收在「2 more notifications」裡
on showMore()
	tell application "System Events"
		repeat with theWindow in (windows of (first process whose bundle identifier is "com.apple.notificationcenterui"))
			set theElements to {}
			try
				set theElements to entire contents of theWindow
			end try
			repeat with theElement in theElements
				set theText to my elementName(theElement)
				try
					set theText to theText & (value of theElement)
				end try
				if theText ends with "more notifications" then
					my pressElement(theElement)
					delay 1
					return
				end if
			end repeat
		end repeat
	end tell
end showMore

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

-- 主視窗的 entire contents 是空的，所以一層一層往下找
on buttonsCalled(theElement, theName, firstOnly)
	tell application "System Events"
		set isButton to false
		try
			set isButton to (role of theElement) is in {"AXButton", "AXRadioButton", "AXCheckBox"}
		end try
		if isButton and my elementName(theElement) is theName then return {theElement}
		set theFound to {}
		set theParts to {}
		try
			set theParts to UI elements of theElement
		end try
		repeat with thePart in theParts
			set theFound to theFound & my buttonsCalled(thePart, theName, firstOnly)
			if firstOnly and theFound is not {} then return theFound
		end repeat
	end tell
	return theFound
end buttonsCalled

on elementName(theElement)
	tell application "System Events"
		set theName to missing value
		try
			set theName to name of theElement
		end try
		if theName is missing value or theName is "" then
			try
				set theName to description of theElement
			end try
		end if
		if theName is missing value then return ""
		return theName
	end tell
end elementName

on pressElement(theElement)
	tell application "System Events"
		try
			perform action "AXPress" of theElement
		on error
			click theElement
		end try
	end tell
end pressElement

on listElement(theElement, thePadding)
	set theReport to thePadding & my elementName(theElement)
	tell application "System Events"
		try
			set theReport to theReport & " | " & (role of theElement)
			if role of theElement is "AXTextField" then set theReport to theReport & " | " & (value of theElement)
		end try
		set theReport to theReport & linefeed
		set theParts to {}
		try
			set theParts to UI elements of theElement
		on error theProblem
			set theReport to theReport & thePadding & "  （" & theProblem & "）" & linefeed
		end try
	end tell
	if (count of thePadding) < 200 then
		repeat with thePart in theParts
			set theReport to theReport & my listElement(thePart, thePadding & "  ")
		end repeat
	end if
	return theReport
end listElement
