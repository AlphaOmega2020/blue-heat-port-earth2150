<#
.SYNOPSIS
  AI-vs-AI balance series: runs hidden headless skirmish games (res://scenes/debug/AiSkirmish.tscn) in parallel and
  summarises win rates per faction.

.DESCRIPTION
  Games: every faction pair 1v1 on two start-position pairs (both faction orders), plus 4-player free-for-alls with
  rotated factions, for each seed. A game ends when one player is left or after -Minutes; at the time limit the player
  with the most unit/building value left counts as the winner. Never shows a window (--headless, --no-save); runs at
  most -Parallel (default 3) games at once at below-normal priority, so the PC stays usable.
  Logs go to -OutDir (one per game); the summary is printed and written to summary.txt there.
  -ProjectDir runs a copy of the Godot project (e.g. a snapshot of game/ including .godot), so that comparisons between
  variants are not disturbed by rebuilds of the working tree in the meantime.

.EXAMPLE
  pwsh tools/balance/Run-AiSeries.ps1 -Seeds 2 -Minutes 20 -OutDir $env:TEMP\ai-series
  pwsh tools/balance/Run-AiSeries.ps1 -Legacy   # the conversion before the combat-model review
#>
param(
    # The Godot 4.7.1 .NET console executable: the GODOT environment variable, else godot on PATH.
    [string]$Godot = $(if ($env:GODOT) { $env:GODOT } else { "godot" }),
    [string]$Map = "_Skirmish8",
    [int]$Seeds = 2,
    [int]$FirstSeed = 1,
    [double]$Minutes = 20,
    [int]$Parallel = 3,
    [string]$Difficulty = "normal",
    [switch]$Legacy,
    [string]$Battery = "",
    [string[]]$Extra = @(),
    [switch]$NoFfa,
    [switch]$SummaryOnly,
    [string]$OutDir = (Join-Path $env:TEMP "e2150-ai-series"),
    [string]$ProjectDir = ""
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if (-not $ProjectDir) { $ProjectDir = Join-Path $repo "game" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$factions = @("ED", "UCS", "LC")

# Slot pairs far apart on Summer Bay (players 0..3).
$pairs = @(@(0, 3), @(1, 2))
$games = @()
foreach ($seed in $FirstSeed..($FirstSeed + $Seeds - 1)) {
    for ($i = 0; $i -lt 3; $i++) {
        for ($j = $i + 1; $j -lt 3; $j++) {
            foreach ($pair in $pairs) {
                foreach ($order in 0, 1) {
                    $fa = if ($order -eq 0) { $factions[$i] } else { $factions[$j] }
                    $fb = if ($order -eq 0) { $factions[$j] } else { $factions[$i] }
                    $slots = @{}
                    foreach ($p in 0..3) { $slots[$p] = "open" }
                    $slots[$pair[0]] = "$Difficulty/$fa/$($pair[0])/0"
                    $slots[$pair[1]] = "$Difficulty/$fb/$($pair[1])/0"
                    $spec = "$Map;money=20000;" + (($slots.Keys | Sort-Object | ForEach-Object { "p$_=$($slots[$_])" }) -join ";")
                    $games += [pscustomobject]@{ Name = "1v1_${fa}_${fb}_p$($pair[0])$($pair[1])_s$seed"; Spec = $spec; Seed = $seed; Kind = "1v1" }
                }
            }
        }
    }
    if (-not $NoFfa) {
        $rotations = @(@("ED", "UCS", "LC", "ED"), @("UCS", "LC", "ED", "UCS"), @("LC", "ED", "UCS", "LC"), @("ED", "LC", "UCS", "UCS"))
        $r = 0
        foreach ($rot in $rotations) {
            $spec = "$Map;money=20000;" + ((0..3 | ForEach-Object { "p$_=$Difficulty/$($rot[$_])/$_/0" }) -join ";")
            $games += [pscustomobject]@{ Name = "ffa_r${r}_s$seed"; Spec = $spec; Seed = $seed; Kind = "ffa" }
            $r++
        }
    }
}

# Games of this series still running: Godot processes whose command line names this series' log directory (counted
# from the process table, so the cap holds even if a process handle is unusable).
function Count-Running($list) {
    $mine = @(Get-CimInstance Win32_Process -Filter "Name like 'Godot%console%'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($OutDir) })
    [Math]::Max($mine.Count, @($list | Where-Object { try { -not $_.HasExited } catch { $false } }).Count)
}

if (-not $SummaryOnly) {
Write-Host "$($games.Count) games, $Parallel at a time, logs in $OutDir"
$running = @()
foreach ($game in $games) {
    while ((Count-Running $running) -ge $Parallel) { Start-Sleep -Milliseconds 500 }
    $log = Join-Path $OutDir "$($game.Name).log"
    $args = @("--headless", "--path", "`"$ProjectDir`"", "res://scenes/debug/AiSkirmish.tscn", "--", "--no-save", "--ai-minutes=$Minutes", "--log-dir=`"$OutDir`"",
        "--report-every=300", "--seed=$($game.Seed + 2150)", "--skirmish=$($game.Spec)")
    if ($Legacy) { $args += "--legacy-rules" }
    if ($Battery) { $args += "--battery=$Battery" }
    $args += $Extra
    $process = Start-Process -FilePath $Godot -ArgumentList $args -WorkingDirectory $repo -RedirectStandardOutput $log `
        -RedirectStandardError "$log.err" -WindowStyle Hidden -PassThru
    try { $process.PriorityClass = 'BelowNormal' } catch { }
    $running += $process
}
$deadline = (Get-Date).AddHours(1)
while ((Count-Running $running) -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
}

# Summary: winner per game, wins per faction, faction-pair results for 1v1, average elimination time.
$rows = foreach ($game in $games) {
    $logFile = Join-Path $OutDir "$($game.Name).log"
    $line = if (Test-Path $logFile) { Get-Content $logFile | Where-Object { $_ -like "RESULT *" } | Select-Object -Last 1 }
    if (-not $line) { [pscustomobject]@{ Game = $game.Name; Kind = $game.Kind; Winner = "?"; Players = @() }; continue }
    $players = foreach ($m in [regex]::Matches($line, "P(\d+)=(\w+):(out@(\d+)|alive):value(\d+):kills(\d+):lostU(\d+):lostB(\d+):earned(\d+)")) {
        [pscustomobject]@{ Player = [int]$m.Groups[1].Value; Faction = $m.Groups[2].Value; Out = if ($m.Groups[4].Success) { [int]$m.Groups[4].Value } else { -1 };
            Value = [int]$m.Groups[5].Value; Kills = [int]$m.Groups[6].Value; Lost = [int]$m.Groups[7].Value; Earned = [int]$m.Groups[9].Value }
    }
    $alive = @($players | Where-Object { $_.Out -lt 0 })
    $winner = if ($alive.Count -eq 1) { $alive[0] } else { $alive | Sort-Object Value -Descending | Select-Object -First 1 }
    [pscustomobject]@{ Game = $game.Name; Kind = $game.Kind; Winner = $winner.Faction; Decided = ($alive.Count -eq 1); Players = $players }
}

$out = New-Object System.Collections.Generic.List[string]
$out.Add("AI series: map $Map, $Minutes min, seeds $Seeds, difficulty $Difficulty$(if ($Legacy) { ', LEGACY rules' })")
foreach ($row in $rows) {
    $out.Add(("{0,-24} winner {1,-4} {2}  {3}" -f $row.Game, $row.Winner, $(if ($row.Decided) { "(last standing)" } else { "(on value)     " }),
        (($row.Players | ForEach-Object { "P$($_.Player) $($_.Faction) $(if ($_.Out -ge 0) { "out@$([math]::Floor($_.Out / 60)):$('{0:00}' -f ($_.Out % 60))" } else { 'alive' }) k$($_.Kills) l$($_.Lost) `$$($_.Earned)" }) -join " | ")))
}
$out.Add("")
foreach ($kind in "1v1", "ffa") {
    $set = @($rows | Where-Object Kind -eq $kind)
    if ($set.Count -eq 0) { continue }
    $total = $set.Count
    $line = "$kind wins of $total games: " + (($factions | ForEach-Object { $f = $_; $w = @($set | Where-Object Winner -eq $f).Count; "$f $w" }) -join ", ")
    $out.Add($line)
    $entries = @($set | ForEach-Object { $_.Players }) 
    foreach ($f in $factions) {
        $mine = @($entries | Where-Object Faction -eq $f)
        if ($mine.Count -eq 0) { continue }
        $outs = @($mine | Where-Object { $_.Out -ge 0 })
        $out.Add(("  {0,-3}: {1} entries, eliminated {2}, avg kills {3:0.0}, avg units lost {4:0.0}, avg income {5:0}" -f $f, $mine.Count, $outs.Count,
            ($mine | Measure-Object Kills -Average).Average, ($mine | Measure-Object Lost -Average).Average, ($mine | Measure-Object Earned -Average).Average))
    }
}
foreach ($i in 0..1) {
    foreach ($j in ($i + 1)..2) {
        $fa = $factions[$i]; $fb = $factions[$j]
        $set = @($rows | Where-Object { $_.Kind -eq "1v1" -and ($_.Players.Faction -contains $fa) -and ($_.Players.Faction -contains $fb) })
        if ($set.Count -eq 0) { continue }
        $out.Add("1v1 $fa vs $fb`: $(@($set | Where-Object Winner -eq $fa).Count)-$(@($set | Where-Object Winner -eq $fb).Count) of $($set.Count)")
    }
}
$out | Set-Content (Join-Path $OutDir "summary.txt")
$out | ForEach-Object { Write-Host $_ }
