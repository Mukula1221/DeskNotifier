# 在 Windows 上打開真的程式，照使用者會做的事移除一遍，每一步檢查並截圖。
# 用法：powershell -File packaging/windows/try-uninstall.ps1 -Packed <打包好的資料夾> -Screens <截圖放哪裡> [-Install]
# 平常只試免安裝版，用自己的資料資料夾，不會動到這台電腦平常用的 Desk Notifier。
# -Install 會真的安裝和完整移除，只能在 GitHub 的電腦上用。
# 要用 Windows PowerShell 5.1：按按鈕用的 UIAutomation 在 PowerShell 7 沒有。
param([Parameter(Mandatory)][string]$Packed, [Parameter(Mandatory)][string]$Screens, [switch]$Install)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -Namespace Try -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr canvas, uint flags);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr what, IntPtr where);
[DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr window, ref POINT at);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out RECT area);
public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
public struct POINT { public int X; public int Y; }
'@
[void][Try.Native]::SetProcessDPIAware()

if ($Install -and -not $env:GITHUB_ACTIONS) { throw '-Install 會刪掉真的設定，只能在 GitHub 的電腦上用' }

$Automation = [System.Windows.Automation.AutomationElement]
$Uninstalls = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskNotifierApp'
$Run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$Work = Join-Path ([IO.Path]::GetTempPath()) "desk-notifier-try-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory -Force $Work, $Screens | Out-Null
$script:shot = 0
$script:shown = @()

function Wait-For([string]$what, [scriptblock]$test, [int]$seconds = 60) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        $found = & $test
        if ($found) { return $found }
        Start-Sleep -Milliseconds 300
    }
    Save-Screen "failed"
    throw "等了 $seconds 秒：$what"
}

function Assert-That([string]$what, [bool]$ok) {
    if (-not $ok) { Save-Screen 'failed'; throw "不對：$what" }
    Write-Host "  OK  $what"
}

# 只拍我們自己的視窗，不會拍到桌面上別的東西
function Save-Screen([string]$name) {
    # 視窗的大小會跟著內容變，等它變好
    Start-Sleep -Milliseconds 700
    foreach ($window in @($script:shown)) {
        try { $handle = [IntPtr]$window.Current.NativeWindowHandle } catch { continue }
        $area = New-Object Try.Native+RECT
        if (-not [Try.Native]::GetWindowRect($handle, [ref]$area) -or $area.Right -le $area.Left) { continue }
        $script:shot++
        $image = New-Object System.Drawing.Bitmap ($area.Right - $area.Left), ($area.Bottom - $area.Top)
        $canvas = [System.Drawing.Graphics]::FromImage($image)
        $target = $canvas.GetHdc()
        try { [void][Try.Native]::PrintWindow($handle, $target, 2) } finally { $canvas.ReleaseHdc($target); $canvas.Dispose() }
        $image.Save((Join-Path $Screens ('{0:00}-{1}.png' -f $script:shot, $name)))
        $image.Dispose()
    }
}

# 只找我們打開的視窗，不會按到這台電腦平常用的那一份
function Get-Window([string]$title, [string]$folder) {
    $named = New-Object System.Windows.Automation.PropertyCondition $Automation::NameProperty, $title
    foreach ($window in $Automation::RootElement.FindAll('Children', $named)) {
        $path = (Get-Process -Id $window.Current.ProcessId -ErrorAction SilentlyContinue).Path
        if ($path -and $path.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase)) {
            $script:shown = @($window)
            return $window
        }
    }
}

function Get-Texts($window) {
    $window.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ }
}

function Find-Control($window, [string]$name) {
    $named = New-Object System.Windows.Automation.PropertyCondition $Automation::NameProperty, $name
    foreach ($control in $window.FindAll('Descendants', $named)) {
        foreach ($pattern in [System.Windows.Automation.InvokePattern]::Pattern, [System.Windows.Automation.SelectionItemPattern]::Pattern, [System.Windows.Automation.TogglePattern]::Pattern) {
            $found = $null
            if ($control.TryGetCurrentPattern($pattern, [ref]$found)) { return $found }
        }
    }
}

function Press($window, [string]$name) {
    $control = Wait-For "找不到「$name」" { Find-Control $window $name } 30
    if ($control -is [System.Windows.Automation.InvokePattern]) { $control.Invoke() }
    elseif ($control -is [System.Windows.Automation.SelectionItemPattern]) { $control.Select() }
    else { $control.Toggle() }
}

# 像滑鼠點一下，但是不會動到這台電腦的滑鼠。左側選單要這樣點，用輔助功能的「選取」不會換頁
function Click-On($window, [string]$name) {
    $named = New-Object System.Windows.Automation.PropertyCondition $Automation::NameProperty, $name
    $area = (Wait-For "找不到「$name」" { $window.FindFirst('Descendants', $named) } 30).Current.BoundingRectangle
    $at = New-Object Try.Native+POINT
    $at.X = [int]($area.X + $area.Width / 2)
    $at.Y = [int]($area.Y + $area.Height / 2)
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    [void][Try.Native]::ScreenToClient($handle, [ref]$at)
    $where = [IntPtr]($at.Y * 65536 + $at.X)
    foreach ($message in 0x200, 0x201, 0x202) {
        [void][Try.Native]::PostMessage($handle, $message, [IntPtr]$(if ($message -eq 0x201) { 1 } else { 0 }), $where)
        Start-Sleep -Milliseconds 100
    }
}

function Start-App([string]$root, [string[]]$arguments) {
    $program = Join-Path $root 'current\DeskNotifier.exe'
    if ($arguments) { Start-Process $program -ArgumentList $arguments } else { Start-Process $program }
    Wait-For '主視窗沒有打開' { Get-Window 'Desk Notifier' $root }
}

function Start-Uninstaller {
    $program = Join-Path $root 'Uninstall.exe'
    if ($arguments) { Start-Process $program -ArgumentList $arguments } elseif ($Install) { Start-Process $program } else { throw '沒有帶資料資料夾，會動到平常那一份' }
}

# 移除程式在暫存資料夾裡打開視窗，只找自己啟動的那一個
function Wait-Removal { Wait-For '移除視窗沒有打開' { Get-Window '移除 Desk Notifier' (Join-Path ([IO.Path]::GetTempPath()) 'DeskNotifier-remove-') } }

function Remove-Keeping($window) {
    Save-Screen 'choose'
    Press $window '移除'
    Wait-For '沒有說移除好了' { (Get-Texts $window) -contains '已移除 Desk Notifier' } 120 | Out-Null
    Save-Screen 'kept'
    Press $window '關閉'
}

function Remove-Everything($window) {
    Press $window '完整移除'
    Press $window '移除'
    $question = New-Object System.Windows.Automation.PropertyCondition $Automation::ControlTypeProperty, ([System.Windows.Automation.ControlType]::Window)
    $script:shown = @(Wait-For '沒有再問一次' { $window.FindFirst('Descendants', $question) })
    Save-Screen 'ask'
    $script:shown = @($window)
    Press $window '全部刪除'
    Wait-For '沒有說移除好了' { (Get-Texts $window) -contains '已移除 Desk Notifier' } 120 | Out-Null
    Save-Screen 'removed'
    Press $window '關閉'
}

function Assert-CopyGone { Wait-For '暫存資料夾裡的移除程式沒有刪掉' { -not (Get-ChildItem ([IO.Path]::GetTempPath()) -Filter 'DeskNotifier-remove-*' -Directory) } 60 | Out-Null; Write-Host '  OK  暫存的移除程式也刪掉了' }

function Get-Secrets([string]$name) { @(cmdkey /list | Select-String "target=$name/") }

# 免安裝版和這台電腦平常用的那一份共用安裝工具的 log，試完還原。平常那一份開著時讀不到，也刪不掉，不用管
$log = Join-Path $env:LOCALAPPDATA 'velopack\velopack_DeskNotifierApp.log'
$keptLog = $null
if (-not $env:GITHUB_ACTIONS -and (Test-Path $log)) { try { $keptLog = [IO.File]::ReadAllBytes($log) } catch { Write-Host '安裝工具的 log 正在用，不會被刪' } }

try {
    Write-Host '免安裝版：移除並保留設定'
    $root = Join-Path $Work '免安裝版'
    $data = if ($Install) { Join-Path $env:LOCALAPPDATA 'DeskNotifier' } else { Join-Path $Work '資料' }
    $hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($data.ToUpperInvariant()))).Replace('-', '').ToLowerInvariant().Substring(0, 8)
    $name = if ($Install) { 'DeskNotifier' } else { "DeskNotifier-$hash" }
    Expand-Archive (Join-Path $Packed 'DeskNotifierApp-win-Portable.zip') $root
    $arguments = if (-not $Install) { '--data-folder', "`"$data`"" }
    Start-App $root $arguments | Out-Null
    Save-Screen 'portable'
    if ($Install) { Assert-That 'Uninstall.exe 放到外層資料夾了' (Test-Path (Join-Path $root 'Uninstall.exe')) }
    else {
        # 直接點兩下會移除平常那一份的設定，所以用自己資料資料夾的那一份不能有。自己放一個來試，參數一定要帶
        Assert-That '用自己的資料資料夾，外層沒有 Uninstall.exe' (-not (Test-Path (Join-Path $root 'Uninstall.exe')))
        Copy-Item (Join-Path $root 'current\portable\Uninstall.exe') $root
    }
    Assert-That '有開機啟動' ([bool](Get-ItemProperty $Run).$name)
    Assert-That '認證管理員有金鑰' ((Get-Secrets $name).Count -gt 0)
    Start-Uninstaller
    $removal = Wait-Removal
    Start-Uninstaller
    Wait-For '第二次沒有打開' { @(Get-ChildItem ([IO.Path]::GetTempPath()) -Filter 'DeskNotifier-remove-*' -Directory).Count -eq 2 } 30 | Out-Null
    Wait-For '打開第二次，暫存的那一份沒有刪掉' { @(Get-ChildItem ([IO.Path]::GetTempPath()) -Filter 'DeskNotifier-remove-*' -Directory).Count -eq 1 } 60 | Out-Null
    Press $removal '取消'
    Assert-CopyGone
    Assert-That '取消之後什麼都沒有刪' ((Test-Path (Join-Path $root 'current')) -and (Test-Path (Join-Path $data 'settings.json')) -and [bool](Get-ItemProperty $Run).$name)
    Start-Uninstaller
    Remove-Keeping (Wait-Removal)
    Assert-That '程式資料夾刪掉了' (-not (Test-Path $root))
    Assert-That '通知的登記刪掉了' (-not (Test-Path "HKCU:\Software\Classes\AppUserModelId\$name"))
    Assert-That '開機啟動刪掉了' (-not (Get-ItemProperty $Run).$name)
    Assert-That '設定還在' (Test-Path (Join-Path $data 'settings.json'))
    Assert-That '金鑰還在' ((Get-Secrets $name).Count -gt 0)
    Assert-That '有手動移除的步驟' (Test-Path (Join-Path $data '手動移除的步驟.txt'))
    Assert-CopyGone

    Write-Host '免安裝版：裝回來，從「設定」畫面完整移除'
    Expand-Archive (Join-Path $Packed 'DeskNotifierApp-win-Portable.zip') $root
    Set-Content (Join-Path $root '我的筆記.txt') '不是程式的檔案'
    if (-not $Install) { Set-Content (Join-Path $data '我的檔案.txt') '不是程式的檔案' }

    # 同一個資料夾裡別的工具，移除時不能關掉。ping 一直跑到被結束
    $tool = Join-Path (New-Item (Join-Path $root '別的工具') -ItemType Directory) '別的工具.exe'
    Copy-Item (Join-Path $env:SystemRoot 'System32\PING.EXE') $tool
    $neighbour = Start-Process $tool '-t 127.0.0.1' -WindowStyle Hidden -PassThru
    $window = Start-App $root $arguments
    Wait-For '裝回來之後開機啟動沒有恢復' { (Get-ItemProperty $Run).$name } 30 | Out-Null
    Assert-That '「已經移除」的說明刪掉了' (-not (Test-Path (Join-Path $data '手動移除的步驟.txt')))
    Click-On $window '設定'
    Press $window '移除…'
    Remove-Everything (Wait-Removal)
    Assert-That '程式刪掉了' (-not (Test-Path (Join-Path $root 'current')))
    Assert-That '使用者自己的檔案還在' (Test-Path (Join-Path $root '我的筆記.txt'))
    Assert-That '同一個資料夾裡別的程式還開著' (-not $neighbour.HasExited)
    if ($Install) { Assert-That '設定刪掉了' (-not (Test-Path $data)) }
    else { Assert-That '自己選的資料資料夾只剩使用者的檔案' ((Get-ChildItem $data -Force).Name -join '、' -eq '我的檔案.txt') }
    Assert-That '密碼和金鑰刪掉了' ((Get-Secrets $name).Count -eq 0)
    Assert-That '開機啟動刪掉了' (-not (Get-ItemProperty $Run).$name)
    Assert-CopyGone

    if (-not $Install) { Write-Host '都對。'; return }
    $root = Join-Path $env:LOCALAPPDATA 'DeskNotifierApp'
    $data = Join-Path $env:LOCALAPPDATA 'DeskNotifier'
    $shortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Desk Notifier.lnk'
    $setup = Join-Path $Packed 'DeskNotifierApp-win-Setup.exe'
    $ours = "`"$root\current\Uninstall.exe`""

    foreach ($keeps in $true, $false) {
        Write-Host "安裝版：$(if ($keeps) { '移除並保留設定' } else { '完整移除' })"
        Start-Process $setup -ArgumentList '--silent' -Wait
        Get-Process DeskNotifier -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep 2
        $original = (Get-ItemProperty $Uninstalls).UninstallString
        Assert-That "安裝工具寫的是自己的指令：$original" ($original -like '*Update.exe*--uninstall*')
        if (-not $keeps) { Assert-That '上次留下的設定還在' (Test-Path (Join-Path $data 'settings.json')) }

        Start-App $root | Out-Null
        Wait-For '系統的解除安裝沒有換掉' { (Get-ItemProperty $Uninstalls).UninstallString -eq $ours } 30 | Out-Null
        Assert-That '安靜解除安裝沒有換' ((Get-ItemProperty $Uninstalls).QuietUninstallString -like '*Update.exe*--silent*')
        Save-Screen 'installed'

        if ($keeps) {
            # 更新會把系統的解除安裝改回安裝工具自己的，下一次啟動要再換過來
            Get-Process DeskNotifier | Stop-Process -Force
            Start-Sleep 2
            $package = (Get-ChildItem $Packed -Filter '*-full.nupkg')[0].FullName
            Start-Process (Join-Path $root 'Update.exe') -ArgumentList 'apply', '--norestart', '--silent', '--package', "`"$package`"" -Wait
            Assert-That '更新之後改回安裝工具的指令' ((Get-ItemProperty $Uninstalls).UninstallString -eq $original)
            Start-App $root | Out-Null
            Wait-For '更新之後沒有再換過來' { (Get-ItemProperty $Uninstalls).UninstallString -eq $ours } 30 | Out-Null
            Write-Host '  OK  更新之後再打開，又換過來了'
        }

        # 和系統的「安裝的應用程式」按下去一樣，執行登記的指令
        Start-Process 'cmd.exe' -ArgumentList "/c `"$((Get-ItemProperty $Uninstalls).UninstallString)`"" -WindowStyle Hidden
        $removal = Wait-Removal
        if ($keeps) { Remove-Keeping $removal } else { Remove-Everything $removal }

        Assert-That '安裝資料夾刪掉了' (-not (Test-Path $root))
        Assert-That '「安裝的應用程式」裡沒有了' (-not (Test-Path $Uninstalls))
        Assert-That '開始功能表的捷徑刪掉了' (-not (Test-Path $shortcut))
        Assert-That '開機啟動刪掉了' (-not (Get-ItemProperty $Run).DeskNotifier)
        Assert-That '通知的登記刪掉了' (-not (Test-Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifier'))
        Assert-That '安裝工具的 log 刪掉了' (-not (Test-Path (Join-Path $env:LOCALAPPDATA 'velopack\velopack_DeskNotifierApp.log')))
        Assert-That "設定$(if ($keeps) { '還在' } else { '刪掉了' })" ((Test-Path $data) -eq $keeps)
        Assert-That "密碼和金鑰$(if ($keeps) { '還在' } else { '刪掉了' })" (((Get-Secrets 'DeskNotifier').Count -gt 0) -eq $keeps)
        Assert-CopyGone
    }

    Write-Host '都對。'
}
finally {
    # 失敗時也不留下試用的程式和登記
    Get-Process DeskNotifier, DeskNotifier.PluginHost, Uninstall -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Work\*" -or $_.Path -like '*\DeskNotifier-remove-*' } | Stop-Process -Force
    if ($neighbour -and -not $neighbour.HasExited) { $neighbour.Kill(); $neighbour.WaitForExit() }
    if ($name) {
        Remove-ItemProperty $Run -Name $name -ErrorAction SilentlyContinue
        Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -Name $name -ErrorAction SilentlyContinue
        $toast = "HKCU:\Software\Classes\AppUserModelId\$name"
        if (Test-Path $toast) {
            Remove-Item "HKCU:\Software\Classes\CLSID\$((Get-ItemProperty $toast).CustomActivator)" -Recurse -ErrorAction SilentlyContinue
            Remove-Item $toast -Recurse -ErrorAction SilentlyContinue
        }
        Get-Secrets $name | ForEach-Object { if ($_ -match 'target=(.*)$') { cmdkey "/delete:$($Matches[1])" | Out-Null } }
    }
    if ($keptLog) { [IO.File]::WriteAllBytes($log, $keptLog) }
    # 防毒可能還拿著剛解開的檔案
    for ($i = 0; $i -lt 10 -and (Test-Path $Work); $i++) {
        Start-Sleep 1
        Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
