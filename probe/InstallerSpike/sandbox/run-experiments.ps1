# 跑安裝檔實驗。步驟和過關條件在 docs/stage4-installer-probe.md
# 沙箱裡：powershell -ExecutionPolicy Bypass -File C:\probe\run-experiments.ps1
# 這台電腦上：powershell -ExecutionPolicy Bypass -File <這個檔> -Root <artifacts\installer-probe 的完整路徑>
# 只用 Windows PowerShell 5.1 也有的寫法，沙箱裡只有 5.1。檔案要存成有 BOM 的 UTF-8，中文才不會亂碼。
# -Only E 只跑安裝版的實驗，-Only P 只跑 portable 版的實驗。不給就全部跑
param([string]$Root, [ValidateSet('', 'E', 'P')][string]$Only = '')
$ErrorActionPreference = 'Stop'

if ($Root) {
    $probe = Join-Path $Root 'input'
    $results = Join-Path $Root 'results'
    $work = Join-Path $Root 'run'
}
else {
    $probe = 'C:\probe'
    $results = 'C:\results'
    $work = 'C:\work'
}
$startedAt = Get-Date
$feed = Join-Path $probe 'spike-releases'
# 一定要裝 1.0.0。feed 裡的 Setup.exe 是最後打包的 1.0.1，裝了就沒有新版可以換
$setup = Join-Path $probe 'DeskNotifierSpike-1.0.0-Setup.exe'
$installDir = Join-Path $env:LOCALAPPDATA 'DeskNotifierSpike'
$packagesDir = Join-Path $installDir 'packages'
$dataDir = Join-Path $env:LOCALAPPDATA 'DeskNotifierSpikeData'
$spikeLog = Join-Path $dataDir 'spike.log'
$exe = Join-Path $installDir 'current\DeskNotifierSpike.exe'
$updateExe = Join-Path $installDir 'Update.exe'
$report = New-Object System.Collections.Generic.List[string]

function Add-Line([string]$text) {
    $report.Add($text)
    Write-Host $text
}

function Save-Report {
    $report | Set-Content (Join-Path $results 'run-results.md') -Encoding UTF8
}

function Invoke-Experiment([string]$title, [scriptblock]$body) {
    if ($Only -and $title -match '^[EP]\d' -and -not $title.StartsWith($Only)) { return }
    Add-Line ''
    Add-Line "## $title"
    Add-Line ''
    try {
        & $body
    }
    catch {
        Add-Line "- 出錯，這一項沒做完：$($_.Exception.Message)"
    }
    Save-Report
}

# 等不到就強制結束，免得一個卡住的視窗讓整個腳本停住
function Start-AndWait([string]$file, [string]$arguments, [int]$seconds) {
    if ($arguments) {
        $process = Start-Process -FilePath $file -ArgumentList $arguments -PassThru
    }
    else {
        $process = Start-Process -FilePath $file -PassThru
    }
    # Windows PowerShell 5.1 要先拿過 Handle，結束後才讀得到 ExitCode
    $null = $process.Handle
    if (-not $process.WaitForExit($seconds * 1000)) {
        $process.Kill()
        throw "$(Split-Path $file -Leaf) 超過 $seconds 秒沒有結束，已經強制結束"
    }
    return $process
}

function Invoke-Spike([string[]]$arguments, [string]$file = $exe) {
    $line = ($arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    return (Start-AndWait $file $line 180).Id
}

function Get-SpikeLog {
    if (-not (Test-Path $spikeLog)) { return @() }
    Get-Content $spikeLog -Encoding UTF8 | ForEach-Object {
        $fields = $_ -split "`t", 5
        [pscustomobject]@{
            Time      = [DateTimeOffset]::Parse($fields[0], [Globalization.CultureInfo]::InvariantCulture)
            Version   = $fields[1]
            ProcessId = [int]$fields[2]
            Event     = $fields[3]
            Detail    = $fields[4]
        }
    }
}

function Get-SpikeEvent([int]$processId, [string]$event) {
    Get-SpikeLog | Where-Object { $_.ProcessId -eq $processId -and $_.Event -eq $event } | Select-Object -Last 1
}

function Install-Spike([string]$setupPath, [string]$extra) {
    return (Start-AndWait $setupPath ("--silent $extra").Trim() 180).ExitCode
}

function Remove-PendingPackage {
    Get-ChildItem $packagesDir -Filter '*1.0.1*' -ErrorAction SilentlyContinue | Remove-Item -Force
}

function Get-PendingVersion {
    $id = Invoke-Spike @()
    if ((Get-SpikeEvent $id 'started').Detail -match 'pending=(\S*)') {
        if ($Matches[1]) { return $Matches[1] }
        return '沒有'
    }
    return '讀不到'
}

function Get-Shortcut {
    Get-ChildItem (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs') -Recurse -Filter '*.lnk' |
        Where-Object Name -like 'Desk Notifier Spike*' | Select-Object -First 1
}

function Start-FromShortcut {
    $shortcut = Get-Shortcut
    if (-not $shortcut) { return '' }
    return Start-AndReadVersion $shortcut.FullName
}

# 打開捷徑或小啟動檔，等新的一行 started，回傳那一行的版本。打不開回傳空字串
function Start-AndReadVersion([string]$target) {
    $since = [DateTimeOffset]::Now
    if (-not (Test-Path $target)) { return '' }
    Start-Process $target
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 500
        $started = Get-SpikeLog | Where-Object { $_.Event -eq 'started' -and $_.Time -ge $since } | Select-Object -Last 1
        if ($started) { return $started.Version }
    }
    return ''
}

# 只看實驗程式和它的 Update.exe、Setup.exe。在這台電腦上跑時，使用者自己開的視窗不算
function Get-VisibleWindows {
    Get-Process | Where-Object {
        $_.MainWindowHandle -ne 0 -and $_.Path -and (
            $_.Path -like "$installDir*" -or $_.Path -like "$probe*" -or $_.Path -like "$work*")
    } | ForEach-Object { "$($_.ProcessName)「$($_.MainWindowTitle)」" }
}

$spikeKeys = @(
    'HKCU:\Software\Classes\CLSID\{6B0C2F7E-5A41-4C1B-9E3D-2F8A7C1D4B90}',
    'HKCU:\Software\Classes\AppUserModelId\DeskNotifierSpike',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskNotifierSpike'
)
$runKeys = @(
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
)

# 實驗留下的東西全部刪掉，回傳刪了什麼。只刪名稱是 DeskNotifierSpike 或在實驗資料夾裡的東西
function Remove-Leftovers {
    $removed = New-Object System.Collections.Generic.List[string]
    if (Test-Path $updateExe) {
        try {
            Start-AndWait $updateExe '--silent uninstall' 180 | Out-Null
            $removed.Add('還裝著的實驗程式（用 Update.exe 解除安裝）')
        }
        catch {
            $removed.Add("解除安裝失敗：$($_.Exception.Message)")
        }
    }
    # portable 版的程式還開著的話，實驗資料夾刪不掉
    Get-Process DeskNotifierSpike, Update -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -like "$work*" } | Stop-Process -Force
    foreach ($folder in $installDir, $dataDir, $work) {
        if (Test-Path $folder) {
            Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
            $removed.Add($folder)
        }
    }
    # Velopack 的 log 解除安裝後還在。velopack.log 是 Setup.exe 寫的，所有用 Velopack 的程式共用，只刪這次實驗期間新建的
    $veloLogs = Join-Path $env:LOCALAPPDATA 'velopack'
    $ownLog = Join-Path $veloLogs 'velopack_DeskNotifierSpike.log'
    if (Test-Path $ownLog) {
        Remove-Item $ownLog -Force
        $removed.Add($ownLog)
    }
    $sharedLog = Join-Path $veloLogs 'velopack.log'
    if ((Test-Path $sharedLog) -and (Get-Item $sharedLog).CreationTime -ge $startedAt) {
        Remove-Item $sharedLog -Force
        $removed.Add($sharedLog)
    }
    if ((Test-Path $veloLogs) -and -not (Get-ChildItem $veloLogs -Force)) { Remove-Item $veloLogs -Force }
    $shortcut = Get-Shortcut
    if ($shortcut) {
        Remove-Item $shortcut.FullName -Force
        $removed.Add($shortcut.FullName)
    }
    foreach ($key in $spikeKeys) {
        if (Test-Path $key) {
            Remove-Item $key -Recurse -Force
            $removed.Add($key)
        }
    }
    foreach ($key in $runKeys) {
        if ((Get-ItemProperty $key -ErrorAction SilentlyContinue).DeskNotifierSpike) {
            Remove-ItemProperty $key -Name 'DeskNotifierSpike'
            $removed.Add("$key 的 DeskNotifierSpike")
        }
    }
    return $removed
}

Add-Line '# 安裝檔實驗結果'
Add-Line ''
Add-Line "- 日期：$(Get-Date -Format 'yyyy-MM-dd HH:mm')"
Add-Line "- 在哪裡跑：$(if ($Root) { '這台電腦，目前登入的 Windows 帳號' } else { 'Windows 沙箱' })"
Add-Line "- Windows：$([Environment]::OSVersion.VersionString)"
$earlier = Remove-Leftovers
if ($earlier.Count -gt 0) { Add-Line "- 開始前先清掉上一次留下的：$($earlier -join '、')" }
New-Item -ItemType Directory $work -Force | Out-Null
Save-Report

Invoke-Experiment 'E11 下載資料夾的 DLL' {
    $folder = Join-Path $work 'e11'
    New-Item -ItemType Directory $folder -Force | Out-Null
    Copy-Item $setup $folder
    New-Item -ItemType File (Join-Path $folder 'version.dll') -Force | Out-Null
    $code = Install-Spike (Join-Path $folder (Split-Path $setup -Leaf)) ''
    Add-Line "- Setup.exe 旁邊放了 0 位元組的 version.dll，結束代碼：$code"
    Add-Line "- 裝好了：$(Test-Path $exe)"
    Add-Line '- 空的 DLL 一載入就會失敗。裝得好，代表 Setup.exe 沒有載入旁邊的 version.dll。'
}

if ($Only -ne 'P' -and -not (Test-Path $exe)) {
    Add-Line ''
    Add-Line "- 改從原本的位置安裝，結束代碼：$(Install-Spike $setup '')"
}

Invoke-Experiment 'E4 安裝的位置' {
    Add-Line "- 安裝資料夾：$installDir，存在：$(Test-Path $installDir)"
    Add-Line "- 裡面有：$((Get-ChildItem $installDir | ForEach-Object Name) -join '、')"
    Add-Line "- packages 裡有：$((Get-ChildItem $packagesDir -ErrorAction SilentlyContinue | ForEach-Object Name) -join '、')"
    Add-Line "- 開始功能表捷徑：$((Get-Shortcut).FullName)"
}

Invoke-Experiment 'E10 啟動多花的時間' {
    $rows = for ($i = 0; $i -lt 20; $i++) {
        $id = Invoke-Spike @()
        $detail = (Get-SpikeEvent $id 'started').Detail
        if ($detail -cmatch 'ms=([\d.]+) run=([\d.]+) manager=([\d.]+)') {
            [pscustomobject]@{ Total = [double]$Matches[1]; Run = [double]$Matches[2]; Manager = [double]$Matches[3] }
        }
    }
    function Get-Median([double[]]$values) {
        $sorted = @($values | Sort-Object)
        return ($sorted[9] + $sorted[10]) / 2
    }
    $median = Get-Median ($rows | ForEach-Object Total)
    Add-Line "- 20 次（毫秒）：$(($rows | ForEach-Object Total) -join '、')"
    Add-Line "- 中位數：$median 毫秒。其中 VelopackApp.Run() $(Get-Median ($rows | ForEach-Object Run)) 毫秒，建立 UpdateManager $(Get-Median ($rows | ForEach-Object Manager)) 毫秒，剩下的是讀 UpdatePendingRestart"
    Add-Line "- 過關條件：不超過 50 毫秒。結果：$(if ($median -le 50) { '過關' } else { '沒過' })"
}

Invoke-Experiment 'E2 Velopack 對雜湊的要求（只用 full 套件）' {
    $expected = [ordered]@{
        'both-nodelta'      = 'ok'
        'upper-nodelta'     = 'ok'
        'lower-nodelta'     = 'fail'
        'wrong-nodelta'     = 'fail'
        'sha1lower-nodelta' = 'ok'
    }
    $names = @{
        'both-nodelta'      = 'SHA1 和大寫 SHA256 都給'
        'upper-nodelta'     = '只給大寫 SHA256'
        'lower-nodelta'     = '只給小寫 SHA256'
        'wrong-nodelta'     = '給錯的 SHA256'
        'sha1lower-nodelta' = 'SHA256 空的，只給小寫 SHA1'
    }
    Add-Line '| 給的雜湊 | 結果 | 之後有沒有待換的版本 | 和預期一樣 |'
    Add-Line '|---|---|---|---|'
    foreach ($mode in $expected.Keys) {
        Remove-PendingPackage
        $id = Invoke-Spike @('update', $feed, $mode)
        $result = (Get-SpikeEvent $id 'result').Detail
        $pending = Get-PendingVersion
        $same = $result -like "$($expected[$mode])*"
        Add-Line "| $($names[$mode]) | $result | $pending | $(if ($same) { '是' } else { '否' }) |"
    }
    Remove-PendingPackage
}

Invoke-Experiment 'E1 自訂來源接得起來' {
    Remove-PendingPackage
    $id = Invoke-Spike @('update', $feed, 'both')
    $result = (Get-SpikeEvent $id 'result').Detail
    $downloads = (Get-SpikeLog | Where-Object { $_.ProcessId -eq $id -and $_.Event -eq 'download' } | ForEach-Object Detail) -join '、'
    Add-Line "- 清單：$((Get-SpikeEvent $id 'feed').Detail)"
    Add-Line "- 下載了：$downloads"
    Add-Line "- 結果：$result"
    Add-Line "- 過關條件：成功，待換的版本是 1.0.1。結果：$(if ($result -match '^ok .*pending=1\.0\.1') { '過關' } else { '沒過' })"

    Add-Line ''
    Add-Line '下載到一半結束程式，再跑一次：'
    Remove-PendingPackage
    $id = Invoke-Spike @('interrupt', $feed, 'download')
    Add-Line "- 中斷：$((Get-SpikeEvent $id 'result').Detail)"
    Add-Line "- 中斷後 packages 裡有：$((Get-ChildItem $packagesDir | ForEach-Object Name) -join '、')"
    $id = Invoke-Spike @('update', $feed, 'both')
    Add-Line "- 再跑一次：$((Get-SpikeEvent $id 'result').Detail)"

    Add-Line ''
    Add-Line '用 delta 組回完整版時結束程式，再跑一次：'
    foreach ($ms in 100, 300, 800) {
        Remove-PendingPackage
        $id = Invoke-Spike @('interrupt', $feed, 'rebuild', "$ms")
        $interrupted = (Get-SpikeEvent $id 'result').Detail
        $id = Invoke-Spike @('update', $feed, 'both')
        Add-Line "- 下載完 $ms 毫秒後結束：$interrupted。再跑一次：$((Get-SpikeEvent $id 'result').Detail)"
    }
    Add-Line "- 最後 packages 裡有：$((Get-ChildItem $packagesDir | ForEach-Object Name) -join '、')"
}

# 安裝版和 portable 版都跑同一套：$file 是 current 裡的程式，$root 是 Update.exe 所在的資料夾
function Test-BackgroundApply([string]$file, [string]$root) {
    Get-ChildItem (Join-Path $root 'packages') -Filter '*1.0.1*' -ErrorAction SilentlyContinue | Remove-Item -Force
    $id = Invoke-Spike @('update', $feed, 'both', 'apply') $file
    $exit = Get-SpikeEvent $id 'apply-exit'
    if (-not $exit) { throw "沒有開始換版本：$((Get-SpikeEvent $id 'result').Detail)" }
    $windows = New-Object System.Collections.Generic.List[string]
    $started = $null
    for ($i = 0; $i -lt 240 -and -not $started; $i++) {
        Get-VisibleWindows | ForEach-Object { if (-not $windows.Contains($_)) { $windows.Add($_) } }
        Start-Sleep -Milliseconds 250
        $started = Get-SpikeLog | Where-Object { $_.Event -eq 'started' -and $_.Time -gt $exit.Time } | Select-Object -First 1
    }
    if (-not $started) { throw '60 秒內新版沒有啟動' }
    $seconds = [Math]::Round(($started.Time - $exit.Time).TotalSeconds, 1)
    $received = if ($started.Detail -match 'args=(.*)$') { $Matches[1] } else { '' }
    Add-Line "- 舊版結束時給的參數：$(($exit.Detail -replace '^restartArgs=', ''))"
    Add-Line "- 新版 $($started.Version) 拿到的參數：$received"
    Add-Line "- 新版的位置：$(if ($started.Detail -match 'path=(.*) args=') { $Matches[1] })"
    Add-Line "- 從舊版結束到新版啟動：$seconds 秒"
    Add-Line "- 看到的視窗：$(if ($windows.Count -eq 0) { '沒有' } else { $windows -join '、' })"
    $pass = $started.Version -eq '1.0.1' -and $received -eq '[--background][--x][a b]' -and $windows.Count -eq 0
    Add-Line "- 過關條件：沒有視窗，參數一模一樣。結果：$(if ($pass) { '過關' } else { '沒過' })"
}

# $open 打開程式，回傳開起來的版本，打不開回傳空字串
function Test-Interrupts([string]$file, [string]$root, [scriptblock]$open, [string]$openName) {
    $current = & $open
    if (-not $current) { throw "一開始就沒辦法從$($openName)打開" }
    Add-Line "- 開始前的版本：$current"

    # 先完整換兩次，量第二次 Update.exe 從出現到結束要多久，中斷的時間點平均分布在這段時間裡。
    # 每個版本第一次解開到新資料夾時慢很多（實測 10–13 秒，之後 1–3 秒），用第一次量的話，後面大半輪都來不及中斷。
    for ($warm = 1; $warm -le 2; $warm++) {
        $target = if ($current -eq '1.0.0') { '1.0.1' } else { '1.0.0' }
        Invoke-Spike @('goto', $feed, $target) $file | Out-Null
        $watch = $null
        for ($i = 0; $i -lt 6000; $i++) {
            $update = Get-Process Update -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }
            if ($update -and -not $watch) { $watch = [Diagnostics.Stopwatch]::StartNew() }
            if (-not $update -and $watch) { break }
            Start-Sleep -Milliseconds 10
        }
        $duration = if ($watch) { [int]$watch.ElapsedMilliseconds } else { 0 }
        $current = & $open
        Add-Line "- 第 $warm 次完整換：Update.exe 跑了約 $duration 毫秒，換完是 $current"
    }

    Add-Line ''
    Add-Line "| 次數 | 要換到 | Update.exe 出現後幾毫秒結束它 | 結束時還在跑 | 從$($openName)打開的版本 |"
    Add-Line '|---|---|---|---|---|'
    $failures = 0
    for ($round = 1; $round -le 20; $round++) {
        $target = if ($current -eq '1.0.0') { '1.0.1' } else { '1.0.0' }
        $delay = [int]($duration * ($round - 1) / 19)
        $id = Invoke-Spike @('goto', $feed, $target) $file
        $result = (Get-SpikeEvent $id 'result').Detail
        $update = $null
        for ($i = 0; $i -lt 1000 -and -not $update; $i++) {
            $update = Get-Process Update -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" } | Select-Object -First 1
            if (-not $update) { Start-Sleep -Milliseconds 10 }
        }
        $running = '沒看到 Update.exe'
        if ($update) {
            Start-Sleep -Milliseconds $delay
            $running = if ($update.HasExited) { '已經跑完' } else { '是' }
            $update | Stop-Process -Force -ErrorAction SilentlyContinue
        }
        Start-Sleep -Milliseconds 500
        $opened = & $open
        if (-not $opened) {
            $failures++
            $opened = '打不開'
        }
        else {
            $current = $opened
        }
        if ($result -notlike 'ok*') { $running = "沒開始換：$result" }
        Add-Line "| $round | $target | $delay | $running | $opened |"
    }
    Add-Line ''
    Add-Line "- 過關條件：每一次都打得開。結果：$(if ($failures -eq 0) { '過關' } else { "沒過，$failures 次打不開" })"
}

Invoke-Experiment 'E3 背景換版本、參數保留' { Test-BackgroundApply $exe $installDir }

Invoke-Experiment 'E6 換到一半中斷' { Test-Interrupts $exe $installDir { Start-FromShortcut } '開始功能表' }

Invoke-Experiment 'E5 解除安裝 hook 清 registry，E4 解除安裝保留資料' {
    $id = Invoke-Spike @('register')
    Add-Line "- 登記測試值：$((Get-SpikeEvent $id 'result').Detail)"
    $keys = [ordered]@{
        '開機啟動'           = { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).DeskNotifierSpike }
        '工作管理員的啟動開關' = { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -ErrorAction SilentlyContinue).DeskNotifierSpike }
        '點通知叫起程式的登記' = { Test-Path 'HKCU:\Software\Classes\CLSID\{6B0C2F7E-5A41-4C1B-9E3D-2F8A7C1D4B90}' }
        '通知認得程式的名稱'   = { Test-Path 'HKCU:\Software\Classes\AppUserModelId\DeskNotifierSpike' }
    }
    foreach ($name in $keys.Keys) { Add-Line "- 解除安裝前，$name：$(if (& $keys[$name]) { '有' } else { '沒有' })" }

    # 解除安裝會刪掉安裝資料夾，裡面的 Velopack log 先存起來
    $logs = Join-Path $results 'logs'
    New-Item -ItemType Directory $logs -Force | Out-Null
    Get-ChildItem $installDir -Recurse -Filter '*.log' -ErrorAction SilentlyContinue |
        ForEach-Object { Copy-Item $_.FullName (Join-Path $logs ('install-' + $_.Name)) -Force }

    $marker = Join-Path $dataDir 'marker.txt'
    Set-Content $marker 'E4' -Encoding UTF8
    $stay = Start-Process -FilePath $exe -ArgumentList 'stay 120' -PassThru
    Start-Sleep -Seconds 2

    $watch = [Diagnostics.Stopwatch]::StartNew()
    $code = (Start-AndWait $updateExe '--silent uninstall' 180).ExitCode
    Add-Line "- 解除安裝（程式開著）：結束代碼 $code，花了 $([Math]::Round($watch.Elapsed.TotalSeconds, 1)) 秒"
    Start-Sleep -Seconds 3
    Add-Line "- 開著的程式被結束了：$($stay.HasExited)"
    if (-not $stay.HasExited) { $stay.Kill() }

    $hook = Get-SpikeLog | Where-Object Event -eq 'uninstall-hook' | ForEach-Object Detail
    Add-Line "- hook 的紀錄：$(if ($hook) { $hook -join '；' } else { '沒有，hook 沒有跑' })"
    $left = @($keys.Keys | Where-Object { & $keys[$_] })
    foreach ($name in $keys.Keys) { Add-Line "- 解除安裝後，$name：$(if (& $keys[$name]) { '還在' } else { '清掉了' })" }
    Add-Line "- 安裝資料夾還在：$(Test-Path $installDir)"
    Add-Line "- 資料資料夾和標記檔還在：$(Test-Path $marker)"
    Add-Line "- 開始功能表捷徑還在：$([bool](Get-Shortcut))"
    $e4 = -not (Test-Path $installDir) -and (Test-Path $marker)
    Add-Line "- E4 過關條件：安裝資料夾不見，資料資料夾和標記檔都在。結果：$(if ($e4) { '過關' } else { '沒過' })"
    $hookMs = if (($hook -join ' ') -match 'ms=([\d.]+)') { [double]$Matches[1] } else { -1 }
    $e5 = $left.Count -eq 0 -and $hookMs -ge 0 -and $hookMs -lt 30000
    Add-Line "- E5 過關條件：四處都清掉，hook 不到 30 秒。結果：$(if ($e5) { '過關' } else { '沒過' })"
}

Invoke-Experiment 'E12 能不能關掉或限制 --installto' {
    $help = Join-Path $results 'setup-help.txt'
    try {
        $process = Start-Process -FilePath $setup -ArgumentList '--help' -RedirectStandardOutput $help -PassThru
        if (-not $process.WaitForExit(15000)) { $process.Kill() }
    }
    catch {
        Add-Line "- Setup.exe --help 跑不起來：$($_.Exception.Message)"
    }
    $text = if (Test-Path $help) { (Get-Content $help -Raw) } else { '' }
    Add-Line "- Setup.exe --help 印出來的內容：$(if ($text) { '存在 setup-help.txt' } else { '沒有輸出' })"

    $target = Join-Path $work 'e12target'
    New-Item -ItemType Directory $target -Force | Out-Null
    Set-Content (Join-Path $target 'marker.txt') 'E12' -Encoding UTF8
    $code = Install-Spike $setup "--installto `"$target`""
    Add-Line "- 用 --installto 裝到放了標記檔的資料夾：結束代碼 $code"
    Add-Line "- 標記檔還在：$(Test-Path (Join-Path $target 'marker.txt'))"
    Add-Line "- 資料夾裡有：$((Get-ChildItem $target | ForEach-Object Name) -join '、')"
    $otherUpdate = Join-Path $target 'Update.exe'
    if (Test-Path $otherUpdate) { Start-AndWait $otherUpdate '--silent uninstall' 180 | Out-Null }
}

Invoke-Experiment 'E7 通知登記的路徑（用真的 Desk Notifier）' {
    # 加 --data-folder 換一個資料夾，程式會用另一個名稱登記通知和開機啟動。
    # 在這台電腦上跑時，才不會改到使用者正在用的那一份 Desk Notifier 的登記。
    $e7 = Join-Path $work 'e7'
    $data = Join-Path $e7 'data'
    $classes = 'HKCU:\Software\Classes\AppUserModelId'
    $before = @(Get-ChildItem $classes -ErrorAction SilentlyContinue | ForEach-Object PSChildName)
    $script:e7Name = $null
    $script:e7Guid = $null
    function Read-Activation {
        if (-not $script:e7Name) {
            $script:e7Name = Get-ChildItem $classes -ErrorAction SilentlyContinue | ForEach-Object PSChildName |
                Where-Object { $_ -like 'DeskNotifier-*' -and $before -notcontains $_ } | Select-Object -First 1
        }
        if (-not $script:e7Name) { return '沒有登記' }
        $guid = (Get-ItemProperty "$classes\$($script:e7Name)" -ErrorAction SilentlyContinue).CustomActivator
        if (-not $guid) { return "$($script:e7Name) 沒有 CustomActivator" }
        $script:e7Guid = $guid
        $server = Get-ItemProperty "HKCU:\Software\Classes\CLSID\$guid\LocalServer32" -ErrorAction SilentlyContinue
        return "$($script:e7Name)：$guid → $($server.'(default)')"
    }
    function Start-App([string]$folder) {
        Start-Process -FilePath (Join-Path $folder 'DeskNotifier.exe') -ArgumentList "--data-folder `"$data`"" | Out-Null
        Start-Sleep -Seconds 20
        $read = Read-Activation
        Get-Process DeskNotifier -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$e7*" } | Stop-Process -Force
        Start-Sleep -Seconds 2
        return $read
    }
    function Remove-Registration {
        if ($script:e7Name) {
            Remove-Item "$classes\$($script:e7Name)" -Recurse -ErrorAction SilentlyContinue
            Remove-Item "HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\$($script:e7Name)" -Recurse -ErrorAction SilentlyContinue
            foreach ($key in $runKeys) { Remove-ItemProperty $key -Name $script:e7Name -ErrorAction SilentlyContinue }
        }
        if ($script:e7Guid) { Remove-Item "HKCU:\Software\Classes\CLSID\$($script:e7Guid)" -Recurse -ErrorAction SilentlyContinue }
    }

    New-Item -ItemType Directory $e7 -Force | Out-Null
    foreach ($name in 'a', 'b') { Copy-Item (Join-Path $probe 'app-unzipped') (Join-Path $e7 $name) -Recurse -Force }
    try {
        Add-Line "- 從 e7\a 啟動後：$(Start-App (Join-Path $e7 'a'))"
        Add-Line "- 再從 e7\b 啟動後：$(Start-App (Join-Path $e7 'b'))"
        Remove-Registration
        Add-Line "- 刪掉登記後，從 e7\b 啟動：$(Start-App (Join-Path $e7 'b'))"
        Add-Line '- 看法：第二行的路徑換成 b，代表每次啟動都會改寫。第三行又有登記，代表刪掉後會重新登記。'
    }
    finally {
        Get-Process DeskNotifier -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$e7*" } | Stop-Process -Force
        Start-Sleep -Seconds 2
        Remove-Registration
        $left = @()
        if ($script:e7Name -and (Test-Path "$classes\$($script:e7Name)")) { $left += "$classes\$($script:e7Name)" }
        if ($script:e7Guid -and (Test-Path "HKCU:\Software\Classes\CLSID\$($script:e7Guid)")) { $left += "CLSID\$($script:e7Guid)" }
        Add-Line "- 這一項留下的登記：$(if ($left.Count -eq 0) { '都清掉了' } else { $left -join '、' })"
    }
}

$portableZip = Join-Path $probe 'DeskNotifierSpike-1.0.0-Portable.zip'
# 路徑故意有空白和中文，使用者常解壓縮到這種地方
$portableDir = Join-Path $work 'Portable 測試'
$portableExe = Join-Path $portableDir 'current\DeskNotifierSpike.exe'
$portableLauncher = Join-Path $portableDir 'Desk Notifier Spike.exe'

# 實驗程式在這台電腦留下的痕跡：登記、捷徑、資料夾、Velopack 的 log
function Get-SpikeTraces {
    $traces = New-Object System.Collections.Generic.List[string]
    foreach ($key in $runKeys) { if ((Get-ItemProperty $key -ErrorAction SilentlyContinue).DeskNotifierSpike) { $traces.Add("$key 的 DeskNotifierSpike") } }
    foreach ($key in $spikeKeys) { if (Test-Path $key) { $traces.Add($key) } }
    $shortcut = Get-Shortcut
    if ($shortcut) { $traces.Add($shortcut.FullName) }
    foreach ($path in $installDir, $dataDir, (Join-Path $env:LOCALAPPDATA 'velopack\velopack_DeskNotifierSpike.log')) {
        if (Test-Path $path) { $traces.Add($path) }
    }
    return $traces.ToArray()
}

function Wait-UpdateDone([string]$root) {
    for ($i = 0; $i -lt 1000; $i++) {
        if (Get-Process Update -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }) { break }
        Start-Sleep -Milliseconds 10
    }
    for ($i = 0; $i -lt 600; $i++) {
        if (-not (Get-Process Update -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" })) { return }
        Start-Sleep -Milliseconds 100
    }
    throw "$root 的 Update.exe 60 秒還沒跑完"
}

Invoke-Experiment 'P1 portable：解壓縮後就能用' {
    $before = @(Get-SpikeTraces)
    if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force }
    Expand-Archive $portableZip $portableDir
    Add-Line "- 解壓縮到：$portableDir"
    Add-Line "- 最上層有：$((Get-ChildItem $portableDir -Force | ForEach-Object Name) -join '、')"
    $id = Invoke-Spike @() $portableExe
    $detail = (Get-SpikeEvent $id 'started').Detail
    Add-Line "- 直接打開 current 裡的程式：$detail"
    $version = Start-AndReadVersion $portableLauncher
    Add-Line "- 打開最上層的小啟動檔：$(if ($version) { "開起來是 $version" } else { '打不開' })"
    $added = @(Get-SpikeTraces | Where-Object { $before -notcontains $_ })
    Add-Line "- 解壓縮和打開之後多出來的：$(if ($added.Count -eq 0) { '沒有' } else { $added -join '、' })"
    $pass = $detail -match 'installed=True portable=True' -and $version -eq '1.0.0'
    Add-Line "- 過關條件：程式認得自己是 portable，小啟動檔打得開。結果：$(if ($pass) { '過關' } else { '沒過' })"
}

Invoke-Experiment 'P2 portable：背景換版本、參數保留' {
    Test-BackgroundApply $portableExe $portableDir
    Add-Line "- 下載的套件放在：$(Join-Path $portableDir 'packages')，裡面有：$((Get-ChildItem (Join-Path $portableDir 'packages') -Force -ErrorAction SilentlyContinue | ForEach-Object Name) -join '、')"
}

Invoke-Experiment 'P3 portable：換到一半中斷' {
    Test-Interrupts $portableExe $portableDir { Start-AndReadVersion $portableLauncher } '小啟動檔'
}

Invoke-Experiment 'P4 安裝版和 portable 版同時存在' {
    $code = Install-Spike $setup ''
    Add-Line "- 再用 Setup.exe 安裝 1.0.0：結束代碼 $code"
    $portableBefore = Start-AndReadVersion $portableLauncher
    $installedBefore = Start-FromShortcut
    Add-Line "- 安裝後：portable 是 $portableBefore，安裝版（從開始功能表打開）是 $installedBefore"

    $target = if ($portableBefore -eq '1.0.0') { '1.0.1' } else { '1.0.0' }
    $id = Invoke-Spike @('goto', $feed, $target) $portableExe
    Add-Line "- portable 換到 $target：$((Get-SpikeEvent $id 'result').Detail)"
    Wait-UpdateDone $portableDir
    $portableAfter = Start-AndReadVersion $portableLauncher
    $installedAfter = Start-FromShortcut
    $shortcut = Get-Shortcut
    $points = if ($shortcut) { (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut.FullName).TargetPath } else { '沒有捷徑' }
    Add-Line "- 換完：portable 是 $portableAfter，安裝版是 $installedAfter，開始功能表捷徑指向 $points"

    $code = (Start-AndWait $updateExe '--silent uninstall' 180).ExitCode
    $portableLeft = Start-AndReadVersion $portableLauncher
    Add-Line "- 解除安裝安裝版（結束代碼 $code）之後，portable 打開是：$(if ($portableLeft) { $portableLeft } else { '打不開' })"
    $pass = $portableAfter -eq $target -and $installedAfter -eq $installedBefore -and $points -like "$installDir*" -and $portableLeft -eq $target
    Add-Line "- 過關條件：兩邊互不影響。結果：$(if ($pass) { '過關' } else { '沒過' })"
}

Invoke-Experiment 'P5 portable：刪掉資料夾後留下什麼' {
    $id = Invoke-Spike @('register') $portableExe
    Add-Line "- 從 portable 登記測試值：$((Get-SpikeEvent $id 'result').Detail)"
    $logs = Join-Path $results 'logs'
    New-Item -ItemType Directory $logs -Force | Out-Null
    $portableLogs = @(Get-ChildItem $portableDir -Recurse -Filter '*.log' -ErrorAction SilentlyContinue)
    $portableLogs | ForEach-Object { Copy-Item $_.FullName (Join-Path $logs ('portable-' + $_.Name)) -Force }
    Add-Line "- portable 資料夾裡的 log：$(if ($portableLogs.Count -eq 0) { '沒有' } else { ($portableLogs | ForEach-Object FullName) -join '、' })"

    Get-Process DeskNotifierSpike, Update -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$portableDir*" } | Stop-Process -Force
    Start-Sleep -Seconds 1
    Remove-Item $portableDir -Recurse -Force
    Add-Line "- 刪掉 portable 資料夾：$(if (Test-Path $portableDir) { '沒刪乾淨' } else { '刪掉了' })"
    $left = @(Get-SpikeTraces)
    Add-Line "- 刪掉之後還留著：$(if ($left.Count -eq 0) { '沒有' } else { $left -join '、' })"
}

Invoke-Experiment 'Velopack 的 log 和實驗程式的 log' {
    $logs = Join-Path $results 'logs'
    New-Item -ItemType Directory $logs -Force | Out-Null
    # 只拿這次實驗期間寫的，在這台電腦上跑時才不會拿到別的程式的 log
    $found = @(Get-ChildItem $env:TEMP, $env:LOCALAPPDATA, $work -Depth 2 -File -Filter '*.log' -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like '*velopack*' -and $_.LastWriteTime -ge $startedAt })
    foreach ($file in $found) {
        Add-Line "- $($file.FullName)"
        Copy-Item $file.FullName (Join-Path $logs ($file.Directory.Name + '-' + $file.Name)) -Force
    }
    if ($found.Count -eq 0) { Add-Line '- 找不到這次寫的 velopack*.log' }
    if (Test-Path $spikeLog) { Copy-Item $spikeLog (Join-Path $logs 'spike.log') -Force }
}

Invoke-Experiment '清掉實驗留下的東西' {
    $removed = Remove-Leftovers
    Add-Line "- 刪掉的：$(if ($removed.Count -eq 0) { '沒有' } else { $removed -join '、' })"
    $left = @($spikeKeys | Where-Object { Test-Path $_ })
    foreach ($key in $runKeys) { if ((Get-ItemProperty $key -ErrorAction SilentlyContinue).DeskNotifierSpike) { $left += "$key 的 DeskNotifierSpike" } }
    foreach ($folder in $installDir, $dataDir, $work) { if (Test-Path $folder) { $left += $folder } }
    Add-Line "- 還留著的：$(if ($left.Count -eq 0) { '沒有' } else { $left -join '、' })"
}

Add-Line ''
Add-Line "做完了。$(if ($Root) { '' } else { '這個視窗可以關掉，再關掉沙箱。' })"
Save-Report
