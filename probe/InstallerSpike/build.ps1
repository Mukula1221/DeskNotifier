# 準備安裝檔實驗要用的檔案，在自己的電腦跑，不會執行任何安裝檔。
# 在 desk-notifier 資料夾執行：pwsh probe/InstallerSpike/build.ps1
# 做完之後照 docs/stage4-installer-probe.md 跑實驗。
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$root = (Resolve-Path "$PSScriptRoot/../..").Path
$out = [IO.Path]::GetFullPath((Join-Path $root "artifacts/installer-probe"))
$inputDir = Join-Path $out 'input'
$resultsDir = Join-Path $out 'results'
$work = Join-Path $out 'work'
$hostReport = Join-Path $resultsDir 'host-results.md'

# vpk 和實驗程式的 Velopack 套件要同一版，版本只寫在 csproj
$csproj = Join-Path $PSScriptRoot 'InstallerSpike.csproj'
$velopack = ([xml](Get-Content $csproj -Raw)).Project.ItemGroup.PackageReference |
    Where-Object Include -eq 'Velopack' | Select-Object -ExpandProperty Version

foreach ($folder in $inputDir, $resultsDir) {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
    New-Item -ItemType Directory $folder | Out-Null
}
New-Item -ItemType Directory $work -Force | Out-Null

$tools = Join-Path $work 'tools'
$vpk = Join-Path $tools 'vpk.exe'
$installed = if (Test-Path $vpk) { (dotnet tool list --tool-path $tools) -match "^vpk\s+$([regex]::Escape($velopack))\s" } else { @() }
if (-not $installed) {
    if (Test-Path $tools) { Remove-Item $tools -Recurse -Force }
    dotnet tool install vpk --version $velopack --tool-path $tools
}

function Publish-Project([string]$project, [string]$version, [string]$to) {
    if (Test-Path $to) { Remove-Item $to -Recurse -Force }
    dotnet publish (Join-Path $root $project) -c Release -r win-x64 --self-contained `
        -p:Version=$version -o $to --artifacts-path (Join-Path $work 'obj') --nologo -v quiet
}

function Get-Size([string]$file) { '{0:N1} MB' -f ((Get-Item $file).Length / 1MB) }

$report = [System.Collections.Generic.List[string]]::new()
$report.Add('# 在自己電腦上做的部分')
$report.Add('')
$report.Add("- 日期：$(Get-Date -Format 'yyyy-MM-dd HH:mm')")
$report.Add("- Velopack 套件和 vpk：$velopack")

# 實驗程式 1.0.0 和 1.0.1，放在同一個輸出資料夾，打 1.0.1 時才會產生 delta
$spikeReleases = Join-Path $inputDir 'spike-releases'
foreach ($version in '1.0.0', '1.0.1') {
    $publish = Join-Path $work "spike-$version"
    Publish-Project 'probe/InstallerSpike' $version $publish
    & $vpk pack --runtime win-x64 --packId DeskNotifierSpike --packVersion $version --packDir $publish `
        --packTitle 'Desk Notifier Spike' --mainExe DeskNotifierSpike.exe `
        --shortcuts StartMenuRoot --outputDir $spikeReleases
    # 每打一版都會蓋掉同一個 Setup.exe 和 Portable.zip。實驗要先裝 1.0.0 才有新版可以換，所以留一份 1.0.0 的
    if ($version -eq '1.0.0') {
        Copy-Item (Join-Path $spikeReleases 'DeskNotifierSpike-win-Setup.exe') (Join-Path $inputDir 'DeskNotifierSpike-1.0.0-Setup.exe')
        Copy-Item (Join-Path $spikeReleases 'DeskNotifierSpike-win-Portable.zip') (Join-Path $inputDir 'DeskNotifierSpike-1.0.0-Portable.zip')
    }
}
$report.Add('')
$report.Add('## 實驗程式的套件')
$report.Add('')
Get-ChildItem $spikeReleases | ForEach-Object { $report.Add("- $($_.Name)：$(Get-Size $_.FullName)") }

# E8、E9：用真的 Desk Notifier 打兩版。主程式還沒接 Velopack，所以要跳過 vpk 的檢查
$appReleases = Join-Path $work 'app-releases'
if (Test-Path $appReleases) { Remove-Item $appReleases -Recurse -Force }
foreach ($version in '0.5.0', '0.5.1') {
    $publish = Join-Path $work "app-$version"
    Publish-Project 'src/DeskNotifier.App' $version $publish
    & $vpk pack --runtime win-x64 --packId DeskNotifierApp --packVersion $version --packDir $publish `
        --packTitle 'Desk Notifier' --mainExe DeskNotifier.exe --skipVeloAppCheck `
        --shortcuts StartMenuRoot --outputDir $appReleases
}
$full = Join-Path $appReleases 'DeskNotifierApp-0.5.0-full.nupkg'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($full)
try { $pdbs = @($zip.Entries | Where-Object Name -like "*.pdb" | ForEach-Object FullName) } finally { $zip.Dispose() }
$report.Add('')
$report.Add('## E8 打包排除 .pdb、大小')
$report.Add('')
$report.Add("- publish 資料夾：$((Get-ChildItem (Join-Path $work 'app-0.5.0') -Recurse -File).Count) 個檔，" +
    ('{0:N1} MB' -f ((Get-ChildItem (Join-Path $work 'app-0.5.0') -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)))
$report.Add("- full 套件：$(Get-Size $full)，上限 60 MB")
$report.Add("- Setup.exe：$(Get-Size (Join-Path $appReleases 'DeskNotifierApp-win-Setup.exe'))")
$report.Add("- Portable.zip：$(Get-Size (Join-Path $appReleases 'DeskNotifierApp-win-Portable.zip'))")
$report.Add("- 套件裡的 .pdb：$(if ($pdbs.Count -eq 0) { '沒有' } else { $pdbs -join '、' })")
$report.Add("- Setup.exe：$(Get-Size (Join-Path $appReleases 'DeskNotifierApp-win-Setup.exe'))")

# E9：只留上一版的 full 套件，看 vpk 還會不會產生 delta
$report.Add('')
$report.Add('## E9 delta 多大、怎麼產生')
$report.Add('')
$delta = Join-Path $appReleases 'DeskNotifierApp-0.5.1-delta.nupkg'
$report.Add("- 輸出資料夾留著 0.5.0 的所有檔案時，delta：$(if (Test-Path $delta) { Get-Size $delta } else { '沒有產生' })")
$onlyFull = Join-Path $work 'app-releases-only-full'
if (Test-Path $onlyFull) { Remove-Item $onlyFull -Recurse -Force }
New-Item -ItemType Directory $onlyFull | Out-Null
Copy-Item $full $onlyFull
& $vpk pack --runtime win-x64 --packId DeskNotifierApp --packVersion 0.5.1 --packDir (Join-Path $work 'app-0.5.1') `
    --packTitle 'Desk Notifier' --mainExe DeskNotifier.exe --skipVeloAppCheck `
    --shortcuts StartMenuRoot --noPortable --outputDir $onlyFull
$deltaOnlyFull = Join-Path $onlyFull 'DeskNotifierApp-0.5.1-delta.nupkg'
$report.Add("- 輸出資料夾只有 0.5.0 的 full 套件時，delta：$(if (Test-Path $deltaOnlyFull) { Get-Size $deltaOnlyFull } else { '沒有產生' })")

# E7 用解壓縮版的 Desk Notifier
Copy-Item (Join-Path $work 'app-0.5.0') (Join-Path $inputDir 'app-unzipped') -Recurse

# E12：vpk pack 的所有參數，看有沒有能關掉 --installto 的
$report.Add('')
$report.Add('## E12 vpk pack 的參數')
$report.Add('')
$report.Add('```text')
(& $vpk pack -H) | ForEach-Object { $report.Add($_.TrimEnd()) }
$report.Add('```')

# 設計第 16 節：Velopack 帶進來哪些套件
$report.Add('')
$report.Add('## Velopack 帶進來的套件')
$report.Add('')
$report.Add('```text')
(dotnet list (Join-Path $root "probe/InstallerSpike") package --include-transitive --vulnerable) |
    ForEach-Object { $report.Add($_.TrimEnd()) }
(dotnet list (Join-Path $root 'probe/InstallerSpike') package --include-transitive) | ForEach-Object { $report.Add($_.TrimEnd()) }
$report.Add('```')

Copy-Item (Join-Path $PSScriptRoot 'sandbox/run-experiments.ps1') $inputDir
$report | Set-Content $hostReport -Encoding utf8

# 網路關掉：實驗全部用沙箱裡的檔案，不需要連線
$wsb = @"
<Configuration>
  <Networking>Disable</Networking>
  <VGpu>Disable</VGpu>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$inputDir</HostFolder>
      <SandboxFolder>C:\probe</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$resultsDir</HostFolder>
      <SandboxFolder>C:\results</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
</Configuration>
"@
$wsb | Set-Content (Join-Path $out 'installer-probe.wsb') -Encoding utf8

Write-Host "準備好了：$(Join-Path $out 'installer-probe.wsb')"
