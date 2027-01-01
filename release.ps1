#Requires -Version 5.1
<#
.SYNOPSIS
發布主程式或插件：測試、打包、簽章、上傳到 GitHub、等檢查通過、設為正式版。

.DESCRIPTION
在 desk-notifier 的根目錄執行，步驟寫在 CONTRIBUTING.md「發布新版」。Windows 上雙擊旁邊的 release.bat 也可以。
問題都在最前面，最後一個是金鑰密碼，之後不用守著。某一步失敗時會問要不要再重試。
停下來之後再執行一次，可以從停下來的那一步接著做。
第一次執行會問金鑰檔和禁用字清單的路徑，記在這台電腦的使用者設定資料夾，不放進 repo。
Windows 內建的 PowerShell 5.1 和 PowerShell 7 都能執行。

.EXAMPLE
./release.ps1 host

.EXAMPLE
./release.ps1 host --macos --go-live --retry

.EXAMPLE
./release.ps1 plugins --drop mail2000

.EXAMPLE
./release.ps1 all
#>
param(
    # 沒有寫的話會問。all 是主程式發布完接著發布插件
    [Parameter(Position = 0)]
    [ValidateSet('host', 'plugins', 'all')]
    [string] $What,

    # 原樣交給發布工具，例如 --first、--macos、--drop mail2000、--go-live、--retry
    [Parameter(ValueFromRemainingArguments)]
    [string[]] $Rest = @()
)

$ErrorActionPreference = 'Stop'

# 發布工具的結束代碼，和 src/DeskNotifier.Release/Program.cs 一樣
$wrongPassword = 3
$stopped = 10

$passwordTimes = 3
$project = 'src/DeskNotifier.Release'
$isInteractive = -not $What

$settingsFolder = if ($env:APPDATA) { Join-Path $env:APPDATA 'DeskNotifier.Release' } else { Join-Path $HOME '.config/DeskNotifier.Release' }
$settingsPath = Join-Path $settingsFolder 'settings.json'
$settings = @{}
if (Test-Path -LiteralPath $settingsPath) {
    # PowerShell 5.1 沒有 ConvertFrom-Json -AsHashtable，自己轉成 hashtable。
    # 5.1 讀沒有 BOM 的檔案會當成系統的編碼，PowerShell 7 存的檔案沒有 BOM，所以指定 UTF8，路徑有中文才不會亂掉
    $saved = Get-Content -Raw -Encoding UTF8 -LiteralPath $settingsPath | ConvertFrom-Json
    if ($saved) {
        foreach ($property in $saved.PSObject.Properties) { $settings[$property.Name] = $property.Value }
    }
}

function Read-Answer([string] $Prompt) {
    Write-Host $Prompt -NoNewline
    $answer = if ([Console]::IsInputRedirected) { [Console]::In.ReadLine() } else { Read-Host }
    if ($null -eq $answer) {
        Write-Host ''
        exit 1
    }

    return $answer.Trim()
}

function Read-YesNo([string] $Question, [bool] $Default) {
    $choices = if ($Default) { 'Y/n' } else { 'y/N' }
    while ($true) {
        switch (Read-Answer "$Question [$choices]：") {
            '' { return $Default }
            { $_ -in 'y', 'yes' } { return $true }
            { $_ -in 'n', 'no' } { return $false }
        }
    }
}

# 列出選項，回傳選了第幾個，從 1 開始
function Read-Choice([string[]] $Choices) {
    for ($i = 0; $i -lt $Choices.Count; $i++) { Write-Host "  $($i + 1)  $($Choices[$i])" }
    $numbers = 1..$Choices.Count
    while ($true) {
        $answer = Read-Answer "請選擇 [$($numbers -join '/')]："
        if ($answer -in $numbers) { return [int] $answer }
    }
}

function Read-Password {
    Write-Host '金鑰密碼：' -NoNewline
    if ([Console]::IsInputRedirected) {
        $typed = [Console]::In.ReadLine()
        Write-Host ''
        return $typed
    }

    $text = New-Object System.Text.StringBuilder
    while ($true) {
        $key = [Console]::ReadKey($true)
        if ($key.Key -eq 'Enter') {
            Write-Host ''
            return $text.ToString()
        }

        if ($key.Key -eq 'Backspace') {
            if ($text.Length -gt 0) {
                $text.Length--
                Write-Host "`b `b" -NoNewline
            }
        }
        elseif (-not [char]::IsControl($key.KeyChar)) {
            [void] $text.Append($key.KeyChar)
            Write-Host '*' -NoNewline
        }
    }
}

# 記過的路徑還在就直接用，不在了才再問
function Get-SavedPath([string] $Name, [string] $Question, [string] $Type = 'Leaf') {
    $saved = $settings[$Name]
    if ($saved -and (Test-Path -LiteralPath $saved -PathType $Type)) { return $saved }

    while ($true) {
        $answer = (Read-Answer $Question).Trim('"')
        if ($answer -and (Test-Path -LiteralPath $answer -PathType $Type)) { break }
        Write-Host "$(if ($Type -eq 'Leaf') { '檔案' } else { '資料夾' })不存在：$answer"
    }

    $settings[$Name] = (Resolve-Path -LiteralPath $answer).Path
    New-Item -ItemType Directory -Force -Path $settingsFolder | Out-Null
    $settings | ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding UTF8
    return $settings[$Name]
}

# PowerShell 5.1 用的 .NET 沒有 ArgumentList，要自己照 Windows 的規則加引號
function Format-Argument([string] $Value) {
    if ($Value -and $Value -notmatch '[\s"]') { return $Value }
    return '"' + (($Value -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

# 用 .NET 直接啟動，不用 PowerShell 的 &。PowerShell 在函式裡執行程式時可能會接走輸出，發布工具就沒辦法更新經過的時間。
# $InputText 從標準輸入交過去，別的程式看得到參數和環境變數，看不到標準輸入
function Start-Program([string] $File, [string[]] $Arguments, [string] $InputText = '', [switch] $Capture) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $File
    $info.Arguments = ($Arguments | ForEach-Object { Format-Argument $_ }) -join ' '
    $info.WorkingDirectory = $PSScriptRoot
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    if ($Capture) {
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $info.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    }

    $process = [System.Diagnostics.Process]::Start($info)
    if ($InputText) {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes("$InputText`n")
        $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    }

    $process.StandardInput.BaseStream.Close()
    $printed = ''
    if ($Capture) {
        # 兩個輸出都要同時讀，不然其中一個塞滿，程式會卡住
        $errors = $process.StandardError.ReadToEndAsync()
        $printed = $process.StandardOutput.ReadToEnd()
        [void] $errors.Result
    }

    $process.WaitForExit()
    return [pscustomobject] @{ ExitCode = $process.ExitCode; Output = $printed }
}

# 照 global.json 找得到 SDK 才算。只裝了別的版本時，dotnet 執行得了，但是找不到 SDK
function Test-Sdk([string] $Dotnet) {
    return (Start-Program $Dotnet @('--version') -Capture).ExitCode -eq 0
}

function Find-Program([string] $Name) {
    $found = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { return $found.Source }
}

function Get-Sdk {
    $dotnet = Find-Program 'dotnet'
    if ($dotnet -and (Test-Sdk $dotnet)) { return $dotnet }

    # 微軟的安裝腳本 dotnet-install 預設裝在這兩個資料夾，不會永久加進 PATH
    $folders = @(Join-Path $HOME '.dotnet')
    if ($env:LOCALAPPDATA) { $folders = @(Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet') + $folders }
    foreach ($folder in $folders) {
        $dotnet = 'dotnet.exe', 'dotnet' | ForEach-Object { Join-Path $folder $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if ($dotnet -and (Test-Sdk $dotnet)) {
            # 只改這次執行的 PATH，發布工具也要用 dotnet
            $env:PATH = $folder + [IO.Path]::PathSeparator + $env:PATH
            return $dotnet
        }
    }

    $version = (Get-Content -Raw -LiteralPath 'global.json' | ConvertFrom-Json).sdk.version -replace '^(\d+\.\d+).*', '$1'
    Write-Host "找不到 .NET $version SDK"
    Write-Host "到 https://dotnet.microsoft.com/download/dotnet/$version 下載安裝後重新執行。"
    exit 1
}

# 上次編譯好的發布工具
function Get-Tool {
    return Get-ChildItem -Path "$project/bin/Debug/*/DeskNotifier.Release.dll" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
}

function Update-Tool {
    # 沒問題時什麼都不印，有問題再印一次
    if ((Start-Program $dotnet @('build', $project, '--nologo', '-noconlog')).ExitCode -eq 0) { return }
    if ((Start-Program $dotnet @('build', $project, '--nologo', '-v', 'q')).ExitCode -eq 0) { return }

    Write-Host '發布工具編譯失敗'
    exit 1
}

function Start-Tool([string[]] $Arguments, [string] $InputText = '') {
    return (Start-Program $dotnet (@(Get-Tool) + $Arguments) $InputText).ExitCode
}

function Get-ReleaseFolder([string] $Item) {
    if ($Item -eq 'host') { return Join-Path $PSScriptRoot 'artifacts/releases' }
    $plugins = Get-PluginsRepo
    if ($plugins) { return Join-Path $plugins 'artifacts/releases' }
}

# 不在旁邊、也沒有記過的話是 $null
function Get-PluginsRepo {
    foreach ($folder in (Join-Path (Split-Path $PSScriptRoot) 'desk-notifier-plugins'), $settings['Plugins']) {
        if ($folder -and (Test-Path -LiteralPath $folder -PathType Container)) { return $folder }
    }
}

# 上次停下來的進度。第一步都還沒做完的不算，和發布工具的 ReleaseProgress.IsUnfinished 一樣
function Get-Unfinished([string] $Item) {
    $folder = Get-ReleaseFolder $Item
    if (-not $folder) { return }
    $path = Join-Path $folder 'progress.json'
    if (-not (Test-Path -LiteralPath $path)) { return }
    $progress = Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json
    if ($progress.Done.Count -gt 0 -or $progress.Leftover) { return $progress }
}

# 回傳發布工具的參數。$CanSkip 時多一個「發布其他項目」，選了是空字串
function Read-Resume([object] $Progress, [bool] $CanSkip) {
    Write-Host "上次發布未完成：$($Progress.Title)，停在「$($Progress.Step)」"
    $choices = @('接著做', '重新開始')
    if ($CanSkip) { $choices += '發布其他項目' }
    $choice = Read-Choice $choices
    Write-Host ''
    return @('--resume', '--restart', '')[$choice - 1]
}

function Get-Items([string] $Selected) {
    if ($Selected -eq 'all') { return @('host', 'plugins') }
    return @($Selected)
}

# 只看本機，不連網路。沒有問題是 $null。連網路的檢查是發布工具的第一步
function Get-Problem([string] $Item) {
    $repo = if ($Item -eq 'host') { $PSScriptRoot } else { Get-PluginsRepo }
    if (-not $repo) { return }

    $status = (Start-Program $git @('-C', $repo, 'status', '--porcelain=v2', '--branch') -Capture).Output -split "`r?`n"
    $branch = ($status -match '^# branch\.head ') -replace '^# branch\.head ', ''
    if ($branch -ne 'main') { return "目前在 $branch，必須在 main 發布" }
    if ($status -match '^[^#]') { return '有未 commit 的改動' }
    if (($status -match '^# branch\.ab ') -and -not ($status -match '^# branch\.ab \+0 -0$')) { return '和 origin/main 不同' }
    if ($Item -eq 'host' -and $changelogVersion -ne $version) { return "CHANGELOG.md 最上面是 $changelogVersion" }
}

function Show-Problem([string] $Item) {
    $problem = Get-Problem $Item
    if (-not $problem) { return $false }
    Write-Host "$($names[$Item])：$problem"
    Write-Host ''
    return $true
}

Push-Location $PSScriptRoot

# dotnet 和 vpk 會把主控台改成 UTF-8，發布工具開始之後才改的話，中文會變亂碼。所以一開始就改
$encoding = [Console]::OutputEncoding
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
try {
    $dotnet = Get-Sdk
    $git = Find-Program 'git'
    if (-not $git) {
        Write-Host '找不到 git'
        exit 1
    }

    Write-Host 'Desk Notifier 發布'
    Write-Host ''

    # 沒有編譯過，或上次編譯的是還不認得 check-key 的舊版
    if (-not (Get-Tool) -or (Start-Program $dotnet @((Get-Tool), 'check-key') -Capture).ExitCode -ne 0) {
        Write-Host '第一次使用，正在準備'
        Write-Host ''
        Update-Tool
    }

    $version = [regex]::Match((Get-Content -Raw -Encoding UTF8 -LiteralPath 'Directory.Build.props'), '<Version>([^<]+)</Version>').Groups[1].Value
    $changelogVersion = [regex]::Match((Get-Content -Raw -Encoding UTF8 -LiteralPath 'CHANGELOG.md'), '(?m)^## (\S+)').Groups[1].Value
    $names = @{ host = "主程式 $version"; plugins = '插件' }
    $given = $Rest | Where-Object { $_ -in '--resume', '--restart' } | Select-Object -First 1

    # 每一項從哪裡開始：空字串是從頭，--resume 是接著做，--restart 是重新開始
    while ($true) {
        $starts = @{ host = ''; plugins = '' }
        $selected = $What
        if ($isInteractive) {
            foreach ($item in 'host', 'plugins') {
                $progress = Get-Unfinished $item
                if (-not $progress) { continue }
                $starts[$item] = Read-Resume $progress $true
                if ($starts[$item]) {
                    $selected = $item
                    break
                }
            }

            if (-not $selected) {
                Write-Host '發布項目'
                $choices = foreach ($item in 'host', 'plugins') { "$($names[$item])   $(Get-Problem $item)".TrimEnd() }
                $selected = @('host', 'plugins', 'all')[(Read-Choice (@($choices) + '主程式和插件')) - 1]
            }
        }

        $hostProgress = $null
        foreach ($item in 'host', 'plugins') {
            # 主程式停下來的那一次選了「主程式和插件」
            if ($item -eq 'plugins' -and $starts['host']) {
                $hostProgress = Get-Unfinished 'host'
                if ($hostProgress.WithPlugins) { $selected = 'all' }
            }

            if ($item -notin (Get-Items $selected)) { continue }

            # 兩個一起發布時，可能只有其中一個有上次的進度
            if ($given -and ($selected -ne 'all' -or (Get-Unfinished $item))) { $starts[$item] = $given }
            elseif (-not $starts[$item] -and ($progress = Get-Unfinished $item)) { $starts[$item] = Read-Resume $progress $false }
        }

        # 接著做的可能已經是正式版，只剩確認下載，這時候有別的改動也沒關係
        $hasProblem = $false
        foreach ($item in Get-Items $selected) {
            if ($starts[$item] -ne '--resume' -and (Show-Problem $item)) { $hasProblem = $true }
        }

        if (-not $hasProblem) { break }
        if (-not $isInteractive) { exit 1 }
    }

    $items = @(Get-Items $selected)
    $flags = @()
    if ($items | Where-Object { $starts[$_] -ne '--resume' }) {
        # 自己加了參數的話，只問要不要設為正式版
        $asksAll = -not ($Rest | Where-Object { $_ -ne $given })
        if ($asksAll -and 'host' -in $items -and $starts['host'] -ne '--resume') {
            if (Read-YesNo '包含 macOS 版' $false) { $Rest += '--macos' }
        }

        if ($hostProgress -and $starts['host'] -eq '--resume') {
            if ($hostProgress.GoLive) { $flags += '--go-live' }
            if ($hostProgress.AutoRetry) { $flags += '--retry' }
        }
        else {
            if ('--go-live' -notin $Rest -and (Read-YesNo '檢查通過後設為正式版' $false)) { $flags += '--go-live' }
            if ($asksAll -and (Read-YesNo '失敗的步驟自動重試一次' $true)) { $flags += '--retry' }
        }
    }

    if (-not (Find-Program 'gh')) {
        $gh = Get-SavedPath 'Gh' 'GitHub CLI（gh.exe）路徑：'
        # 只改這次執行的 PATH，發布工具才找得到 gh
        $env:PATH = (Split-Path $gh) + [IO.Path]::PathSeparator + $env:PATH
    }

    $key = Get-SavedPath 'Key' '金鑰檔路徑：'
    if ('host' -in $items) { $forbidden = Get-SavedPath 'Forbidden' '禁用字清單路徑：' }
    if ('plugins' -in $items) {
        $plugins = Get-PluginsRepo
        if (-not $plugins) { $plugins = Get-SavedPath 'Plugins' '插件 repo（desk-notifier-plugins）路徑：' 'Container' }
    }

    for ($left = $passwordTimes - 1; ; $left--) {
        $password = Read-Password
        $code = Start-Tool @('check-key', $key) "$password"
        if ($code -eq 0) { break }
        if ($code -ne $wrongPassword) { exit $code }
        if ($left -le 0) {
            Write-Host '密碼錯誤'
            exit 1
        }

        Write-Host "密碼錯誤，剩餘 $left 次。"
    }

    # 主程式和插件一起發布時，--drop 給插件，其他的給主程式。--go-live 和 --retry 兩邊都要
    $both = @($Rest | Where-Object { $_ -in '--go-live', '--retry' }) + $flags
    $own = @{ host = @(); plugins = @() }
    for ($i = 0; $i -lt $Rest.Count; $i++) {
        if ($Rest[$i] -in '--go-live', '--retry', '--resume', '--restart') { continue }
        if ('plugins' -in $items -and $Rest[$i] -eq '--drop' -and $i + 1 -lt $Rest.Count) { $own['plugins'] += $Rest[$i], $Rest[++$i] }
        else { $own[$items[0]] += $Rest[$i] }
    }

    if ($selected -eq 'all') { $own['host'] += '--with-plugins' }

    Write-Host ''
    $first = $items[0]
    $then = if ($selected -eq 'all') { '，接著發布插件' } else { '' }
    if ($starts[$first] -eq '--resume') { Write-Host "繼續發布$((Get-Unfinished $first).Title)$then。" }
    elseif ($first -eq 'host') { Write-Host "開始發布$($names['host'])（$(if ('--macos' -in $Rest) { 'Windows、macOS' } else { 'Windows' })），約 20 分鐘$then。" }
    else { Write-Host '開始發布插件。' }
    Write-Host ''

    foreach ($item in $items) {
        $output = Get-ReleaseFolder $item
        $arguments = if ($item -eq 'host') { @('host-release', '--forbidden', $forbidden) } else { @('release', '--plugins', $plugins) }
        $arguments += @('--key', $key, '--output', $output, '--publish', '--from-script') + $both + $own[$item]
        $start = $starts[$item]
        while ($true) {
            # 重試之前可能改過程式，發布工具也要是新的
            Update-Tool
            $code = Start-Tool ($arguments + @($start | Where-Object { $_ })) $password
            if ($code -ne $stopped) { break }
            if (-not (Read-YesNo '再重試一次' $false)) {
                [void] (Start-Tool @('release-summary', $output))
                exit 1
            }

            $start = '--again'
        }

        if ($code -ne 0) { exit $code }
        if ($item -ne $items[-1]) { Write-Host '' }
    }
}
finally {
    [Console]::OutputEncoding = $encoding
    Pop-Location
}
