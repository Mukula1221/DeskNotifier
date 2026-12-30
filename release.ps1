#Requires -Version 5.1
<#
.SYNOPSIS
發布主程式或插件，一個指令做完：打包、簽章、上傳到 GitHub、等檢查過、改成正式版。

.DESCRIPTION
在 desk-notifier 的根目錄執行，步驟寫在 CONTRIBUTING.md「發布新版」。Windows 上雙擊旁邊的 release.bat 也可以，會問要做哪一件。
第一次執行會問金鑰檔和「不能出現在程式裡的字」清單放在哪裡，記在這台電腦的使用者設定資料夾，不放進 repo。
要問的都在最前面問完，最後一個是金鑰的密碼，每次都要自己輸入。之後不用守著。
Windows 內建的 PowerShell 5.1 和 PowerShell 7 都能跑。

.EXAMPLE
./release.ps1 host

.EXAMPLE
./release.ps1 host --first

.EXAMPLE
./release.ps1 host --macos

.EXAMPLE
./release.ps1 plugins --drop mail2000
#>
param(
    # 沒有寫的話會問
    [Parameter(Position = 0)]
    [ValidateSet('host', 'plugins')]
    [string] $What,

    # 原樣交給發布指令，例如 --first、--drop mail2000
    [Parameter(ValueFromRemainingArguments)]
    [string[]] $Rest = @()
)

$ErrorActionPreference = 'Stop'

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

function Read-ExistingPath([string] $Question, [string] $Type) {
    while ($true) {
        $answer = (Read-Host $Question).Trim().Trim('"')
        if ($answer -and (Test-Path -LiteralPath $answer -PathType $Type)) { return (Resolve-Path -LiteralPath $answer).Path }
        Write-Host "找不到：$answer"
    }
}

# 記過的位置還在就直接用，不在了才再問
function Get-SavedPath([string] $Name, [string] $Question, [string] $Type = 'Leaf') {
    $saved = $settings[$Name]
    if ($saved -and (Test-Path -LiteralPath $saved -PathType $Type)) { return $saved }

    $settings[$Name] = Read-ExistingPath $Question $Type
    New-Item -ItemType Directory -Force -Path $settingsFolder | Out-Null
    $settings | ConvertTo-Json | Set-Content -LiteralPath $settingsPath -Encoding UTF8
    Write-Host "記在 $settingsPath，下次不用再打。"
    return $settings[$Name]
}

# 照 global.json 找得到 SDK 才算。只裝了別的版本時，dotnet 執行得了，但是找不到 SDK
function Test-Sdk([string] $Dotnet) {
    # PowerShell 5.1 會把 dotnet 印到 stderr 的字當成錯誤，整個停下來
    $ErrorActionPreference = 'Continue'
    & $Dotnet --version 2>&1 | Out-Null
    return $LASTEXITCODE -eq 0
}

function Use-Sdk {
    if ((Get-Command dotnet -ErrorAction SilentlyContinue) -and (Test-Sdk 'dotnet')) { return }

    # 微軟的安裝腳本 dotnet-install 預設裝在這兩個資料夾，不會永久加進 PATH
    $folders = @(Join-Path $HOME '.dotnet')
    if ($env:LOCALAPPDATA) { $folders = @(Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet') + $folders }
    foreach ($folder in $folders) {
        $dotnet = 'dotnet.exe', 'dotnet' | ForEach-Object { Join-Path $folder $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if ($dotnet -and (Test-Sdk $dotnet)) {
            # 只改這次執行的 PATH
            $env:PATH = $folder + [IO.Path]::PathSeparator + $env:PATH
            return
        }
    }

    $version = (Get-Content -Raw -LiteralPath 'global.json' | ConvertFrom-Json).sdk.version -replace '^(\d+\.\d+).*', '$1'
    Write-Host "這台電腦沒有 .NET $version 的 SDK。到 https://dotnet.microsoft.com/download/dotnet/$version 下載安裝，再跑一次。"
    exit 1
}

while (-not $What) {
    switch ((Read-Host '要發布哪一個？主程式打 1，插件打 2').Trim()) {
        '1' { $What = 'host' }
        '2' { $What = 'plugins' }
    }
}

# 自己加了參數的人知道要什麼，不用再問
if ($What -eq 'host' -and $Rest.Count -eq 0) {
    $answer = (Read-Host '要一起發布 macOS 試用版嗎？要的話打 y，只發布 Windows 版直接按 Enter').Trim()
    if ($answer -in 'y', 'yes') { $Rest = @('--macos') }
}

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    $gh = Get-SavedPath 'Gh' '找不到 gh。GitHub CLI 的執行檔（gh.exe）在哪裡？'
    # 只改這次執行的 PATH，發布指令才找得到 gh
    $env:PATH = (Split-Path $gh) + [IO.Path]::PathSeparator + $env:PATH
}

$key = Get-SavedPath 'Key' '金鑰檔（例如 desk-notifier-signing.pem）在哪裡？'

Push-Location $PSScriptRoot
try {
    Use-Sdk
    if ($What -eq 'host') {
        $forbidden = Get-SavedPath 'Forbidden' '「不能出現在程式裡的字」清單（例如 forbidden-words.txt）在哪裡？'
        dotnet run --project src/DeskNotifier.Release -- host-release --key $key --forbidden $forbidden --output artifacts/releases --publish @Rest
    }
    else {
        $plugins = Join-Path (Split-Path $PSScriptRoot) 'desk-notifier-plugins'
        if (-not (Test-Path -LiteralPath $plugins -PathType Container)) {
            $plugins = Get-SavedPath 'Plugins' '插件 repo（desk-notifier-plugins）的資料夾在哪裡？' 'Container'
        }

        dotnet run --project src/DeskNotifier.Release -- release --plugins $plugins --key $key --output (Join-Path $plugins 'artifacts/releases') --publish @Rest
    }

    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
