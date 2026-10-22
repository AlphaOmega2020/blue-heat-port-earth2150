param(
    [string]$Setup,
    [string]$Target = (Join-Path $env:TEMP 'BlueHeatPort-install-test')
)
# End-to-end check of the installer without showing a window: installs silently into a scratch folder for the
# current user (no desktop icon, no ffmpeg task), checks the files, the registry entry with the original's folder
# and the Start menu entry, runs the installed game's headless level smoke test, then uninstalls silently and
# checks that everything is gone again. Prints CHECK lines and a final RESULT line.
$ErrorActionPreference = 'Continue'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Setup) { $Setup = Get-ChildItem (Join-Path $root 'dist') -Filter 'BlueHeatPort-Setup-*.exe' | Sort-Object LastWriteTime | Select-Object -Last 1 -ExpandProperty FullName }
if (-not $Setup -or -not (Test-Path $Setup)) { throw 'No installer found in dist\' }
$fails = 0
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:fails++ }
    "CHECK $(if ($ok) { 'PASS' } else { 'FAIL' }) $name$(if ($detail) { " ($detail)" })"
}

# Refuse to run where Blue Heat Port is really installed: the test setup has the same AppId, so it would take over
# that installation's uninstall entry and registered game folder, and its uninstall would then remove them.
$installed = foreach ($key in 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall') {
    Get-ChildItem $key -ErrorAction SilentlyContinue | ForEach-Object { Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue } |
        Where-Object { $_.DisplayName -eq 'Blue Heat Port' -and $_.InstallLocation -and ($_.InstallLocation.TrimEnd('\') -ine $Target.TrimEnd('\')) }
}
if ($installed) {
    throw "Blue Heat Port is installed at $(@($installed)[0].InstallLocation); this test would take over that installation. Uninstall it first or test on another PC."
}

if (Test-Path $Target) { Remove-Item $Target -Recurse -Force }
$log = Join-Path $env:TEMP 'BlueHeatPort-setup.log'
$p = Start-Process -FilePath $Setup -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/CURRENTUSER', '/NORESTART', '/LANG=de', "/DIR=`"$Target`"", "/LOG=`"$log`"", '/MERGETASKS=!desktopicon,!ffmpeg') -PassThru -Wait
Check 'setup exit code 0' ($p.ExitCode -eq 0) "exit $($p.ExitCode)"
Check 'game executable installed' (Test-Path (Join-Path $Target 'BlueHeatPort.exe'))
Check 'game data installed' ((Test-Path (Join-Path $Target 'BlueHeatPort.pck')) -and (Test-Path (Join-Path $Target 'data_Earth2150_windows_x86_64')))
$uninstaller = Join-Path $Target 'unins000.exe'
Check 'uninstaller present' (Test-Path $uninstaller)
$gameDir = (Get-ItemProperty 'HKCU:\Software\Blue Heat Port' -ErrorAction SilentlyContinue).GameDir
Check 'original folder registered' ($gameDir -and (Test-Path (Join-Path $gameDir 'WDFiles\Meshes.wd'))) "$gameDir"
$lnk = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Blue Heat Port\Blue Heat Port.lnk'
$lnkTarget = if (Test-Path $lnk) { (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath } else { '' }
Check 'Start menu entry points at the game' ($lnkTarget -ieq (Join-Path $Target 'BlueHeatPort.exe')) "$lnkTarget"
$uninstallKey = Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue | Where-Object { (Get-ItemProperty $_.PSPath).DisplayName -eq 'Blue Heat Port' }
Check 'listed in Apps & features' ($null -ne $uninstallKey)

# The installed game runs: one level through the headless smoke test (writes nothing to the user's saves).
$smoke = Join-Path $env:TEMP 'BlueHeatPort-installed-smoke.log'
if (Test-Path $smoke) { Remove-Item $smoke -Force }
$exe = Join-Path $Target 'BlueHeatPort.exe'
if (Test-Path $exe) {
    $g = Start-Process -FilePath $exe -ArgumentList @('--headless', '--log-file', "`"$smoke`"", '--', '--smoke-levels=_Skirmish8', '--no-save') -WorkingDirectory $Target -PassThru
    try { $g.PriorityClass = 'BelowNormal' } catch {}
    if (-not $g.WaitForExit(600000)) { Stop-Process -Id $g.Id -Force }
    $summary = Select-String -Path $smoke -Pattern 'SMOKE SUMMARY ok=(\d+) failed=(\d+)' -ErrorAction SilentlyContinue
    Check 'installed game runs a level' ($summary -and $summary.Matches[0].Groups[2].Value -eq '0' -and $summary.Matches[0].Groups[1].Value -ne '0') "$(if ($summary) { $summary.Matches[0].Value } else { 'no summary' })"
    $mounted = Select-String -Path $smoke -Pattern '^Mounted (.+) \(' -ErrorAction SilentlyContinue
    Check 'installed game found the original' ($null -ne $mounted) "$(if ($mounted) { $mounted.Matches[0].Groups[1].Value })"
    # Right after the game exits, Windows (usually the virus scanner checking the freshly run exe) can hold the file
    # for a moment, and the uninstaller then leaves it behind ("in use"). A player never uninstalls within a second of
    # closing the game, so wait until the exe can be opened exclusively (at most 60 s) before uninstalling.
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt 60) {
        try { [IO.File]::Open($exe, 'Open', 'ReadWrite', 'None').Dispose(); break } catch { Start-Sleep -Milliseconds 500 }
    }
    if ($sw.Elapsed.TotalSeconds -ge 1) { "NOTE the game's exe stayed locked for $([math]::Round($sw.Elapsed.TotalSeconds, 1)) s after the game exited" }
}

# Uninstall and make sure nothing is left behind (the player's saves in %APPDATA% are kept on purpose).
if (Test-Path $uninstaller) {
    $ulog = Join-Path $env:TEMP 'BlueHeatPort-uninstall.log'
    $u = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$ulog`"") -PassThru -Wait
    # The uninstaller hands over to a copy of itself in %TEMP% and keeps deleting after this process has returned.
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ((Test-Path (Join-Path $Target 'BlueHeatPort.exe')) -and $sw.Elapsed.TotalSeconds -lt 90) { Start-Sleep -Milliseconds 500 }
    Check 'uninstall exit code 0' ($u.ExitCode -eq 0) "exit $($u.ExitCode)"
    $left = if (Test-Path $Target) { (Get-ChildItem $Target -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 5 -ExpandProperty Name) -join ', ' } else { '' }
    Check 'install folder removed' (-not (Test-Path (Join-Path $Target 'BlueHeatPort.exe'))) "after $([int]$sw.Elapsed.TotalSeconds) s$(if ($left) { ", left: $left" })"
    Check 'Start menu entry removed' (-not (Test-Path $lnk))
    Check 'registry entry removed' ($null -eq (Get-ItemProperty 'HKCU:\Software\Blue Heat Port' -ErrorAction SilentlyContinue).GameDir)
}
if (Test-Path $Target) { Remove-Item $Target -Recurse -Force -ErrorAction SilentlyContinue }
"RESULT $(if ($fails -eq 0) { 'PASS' } else { "FAIL ($fails)" }) setup log: $log"
