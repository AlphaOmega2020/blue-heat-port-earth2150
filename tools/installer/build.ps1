param(
    [switch]$SkipExport,
    [switch]$SkipTest,
    [switch]$SkipInstaller,
    [string]$Version
)
# Builds the Windows release of Blue Heat Port into dist\:
#   1. exports the game with Godot (headless) to dist\BlueHeatPort\,
#   2. stamps the exe with the icon and version (rcedit),
#   3. checks the export with the headless level smoke test,
#   4. writes the portable zip and the Inno Setup installer.
# Tools: Godot 4.7.1 .NET ($env:GODOT, "godot" on PATH, or a Godot_v4.7.1-stable_mono_win64_console.exe found under
# the user's Desktop, Programs or C:\Godot), the .NET SDK, Inno Setup 6 (winget JRSoftware.InnoSetup) and rcedit
# (winget ElectronCommunity.rcedit). Run from anywhere: paths are relative to this script.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$game = Join-Path $root 'game'
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'BlueHeatPort'
$exe = Join-Path $out 'BlueHeatPort.exe'
New-Item -ItemType Directory -Force $dist | Out-Null

function Find-Tool([string[]]$Candidates) {
    foreach ($c in $Candidates) {
        if (-not $c) { continue }
        if (Test-Path $c) { return (Resolve-Path $c).Path }
        $cmd = Get-Command $c -ErrorAction SilentlyContinue
        if ($cmd) { return $cmd.Source }
    }
    return $null
}

if (-not $Version) {
    $m = Select-String -Path (Join-Path $game 'project.godot') -Pattern 'config/version="([^"]+)"'
    $Version = if ($m) { $m.Matches[0].Groups[1].Value } else { '0.0.0' }
}
Write-Host "Blue Heat Port $Version"

# ---------------------------------------------------------------- 1. export
if (-not $SkipExport) {
    $godotCandidates = @($env:GODOT, 'godot', 'godot-mono', 'Godot_v4.7.1-stable_mono_win64_console.exe')
    foreach ($dir in @("$env:USERPROFILE\Desktop", "$env:LOCALAPPDATA\Programs", 'C:\Godot')) {
        if (Test-Path $dir) {
            $godotCandidates += Get-ChildItem $dir -Recurse -Depth 2 -Filter 'Godot_v4.7*mono_win64_console.exe' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
        }
    }
    $godot = Find-Tool $godotCandidates
    if (-not $godot) { throw 'Godot 4.7 .NET not found: set $env:GODOT to the console executable.' }
    Write-Host "Exporting with $godot ..."
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    New-Item -ItemType Directory -Force $out | Out-Null
    $log = Join-Path $dist 'export.log'
    $err = Join-Path $dist 'export.err.log'
    $p = Start-Process -FilePath $godot -ArgumentList @('--headless', '--path', "`"$game`"", '--export-release', '"Windows Desktop"', "`"$exe`"") `
        -NoNewWindow -PassThru -Wait -RedirectStandardOutput $log -RedirectStandardError $err
    if ($p.ExitCode -ne 0 -or -not (Test-Path $exe)) { throw "Export failed (exit code $($p.ExitCode)); see $log and $err" }
    $problems = Select-String -Path $log, $err -Pattern 'ERROR|error CS|Failed to' -ErrorAction SilentlyContinue
    if ($problems) { $problems | ForEach-Object { Write-Warning $_.Line } }

    foreach ($extra in @('README.md', 'docs\media\CREDITS.md', 'LICENSE', 'LICENSE.md', 'game\icon.ico')) {
        $src = Join-Path $root $extra
        if (Test-Path $src) { Copy-Item $src $out }
    }
}
if (-not (Test-Path $exe)) { throw "No export at $exe; run without -SkipExport first." }

# ---------------------------------------------------------------- 2. icon and version
$rcedit = Find-Tool @('rcedit', 'rcedit-x64', "$env:LOCALAPPDATA\Microsoft\WinGet\Links\rcedit.exe", "$env:LOCALAPPDATA\Microsoft\WinGet\Links\rcedit-x64.exe")
if (-not $rcedit) {
    $pkg = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter 'rcedit*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($pkg) { $rcedit = $pkg.FullName }
}
if ($rcedit) {
    Write-Host "Stamping icon and version with $rcedit ..."
    & $rcedit $exe --set-icon (Join-Path $game 'icon.ico') `
        --set-version-string ProductName 'Blue Heat Port' `
        --set-version-string FileDescription 'Blue Heat Port' `
        --set-version-string CompanyName 'Blue Heat Port contributors' `
        --set-version-string OriginalFilename 'BlueHeatPort.exe' `
        --set-version-string LegalCopyright 'Blue Heat Port contributors. Not affiliated with TopWare Interactive.' `
        --set-file-version "$Version.0" --set-product-version $Version
    if ($LASTEXITCODE -ne 0) { Write-Warning "rcedit failed with exit code $LASTEXITCODE" }
} else {
    Write-Warning 'rcedit not found: the exe keeps the Godot icon and version info (winget install ElectronCommunity.rcedit).'
}

# ---------------------------------------------------------------- 3. check the export
if (-not $SkipTest) {
    Write-Host 'Smoke-testing the export (headless, one level) ...'
    $smoke = Join-Path $dist 'smoke.log'
    if (Test-Path $smoke) { Remove-Item $smoke -Force }
    $p = Start-Process -FilePath $exe -ArgumentList @('--headless', '--log-file', "`"$smoke`"", '--', '--smoke-levels=_Skirmish8', '--no-save') -NoNewWindow -PassThru
    if (-not $p.WaitForExit(600000)) { Stop-Process -Id $p.Id -Force; throw 'Smoke test timed out' }
    $summary = Select-String -Path $smoke -Pattern 'SMOKE SUMMARY ok=(\d+) failed=(\d+)' -ErrorAction SilentlyContinue
    if (-not $summary -or $summary.Matches[0].Groups[2].Value -ne '0' -or $summary.Matches[0].Groups[1].Value -eq '0') {
        throw "Smoke test failed; see $smoke"
    }
    Write-Host "  $($summary.Matches[0].Value)"
}

# ---------------------------------------------------------------- 4. portable zip and installer
$zip = Join-Path $dist "BlueHeatPort-$Version-portable-win64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Write-Host 'Writing the portable zip ...'
& tar.exe -a -c -f $zip -C $out .
if ($LASTEXITCODE -ne 0) { throw 'tar failed' }

if (-not $SkipInstaller) {
    $iscc = Find-Tool @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", 'ISCC')
    if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup).' }
    Write-Host "Compiling the installer with $iscc ..."
    $isccLog = Join-Path $dist 'iscc.log'
    & $iscc "/DAppVersion=$Version" "/DSourceDir=$out" "/DOutputDir=$dist" (Join-Path $PSScriptRoot 'BlueHeatPort.iss') *> $isccLog
    if ($LASTEXITCODE -ne 0) { Get-Content $isccLog | Select-Object -Last 15; throw "ISCC failed with exit code $LASTEXITCODE" }
}

Write-Host ''
Write-Host 'Release files:'
Get-ChildItem $dist -File | Where-Object { $_.Extension -in '.exe', '.zip' } | ForEach-Object {
    $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    Write-Host ("  {0,-48} {1,8:N1} MB  sha256 {2}" -f $_.Name, ($_.Length / 1MB), $hash)
}
