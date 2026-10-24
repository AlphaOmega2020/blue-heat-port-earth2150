<#
.SYNOPSIS
  AI-vs-AI matchups of different difficulties: runs hidden headless 1v1 skirmish games (res://scenes/debug/AiSkirmish.tscn)
  in parallel and summarises wins per level, waves, first attack and stalls.

.DESCRIPTION
  A matchup "hard:normal" plays level A against level B on every map of -Maps, for every seed of -Seeds, with all six
  ordered pairs of two different factions. Maps are "id:slots:slotA:slotB" (slots = start positions of the map, the
  two slots are the far-apart start positions the players take; the others stay open). A game ends when one player is
  left or after -Minutes; at the time limit the player with the most unit/building value left counts as the winner.
  Logs go to -OutDir (one per game); the summary is written to summary.txt there. -ProjectDir runs a copy of the Godot
  project (a snapshot of game/ including .godot) so that comparisons between variants are not disturbed by rebuilds.

.EXAMPLE
  pwsh tools/balance/Run-AiMatchups.ps1 -ProjectDir $env:TEMP\base-game -OutDir $env:TEMP\ai-base
  pwsh tools/balance/Run-AiMatchups.ps1 -Extra "--no-ai-platoons" -OutDir $env:TEMP\ai-old-platoons
#>
param(
    [string]$Godot = $(if ($env:GODOT) { $env:GODOT } else { "godot" }),
    [string[]]$Matchups = @("hard:normal", "normal:easy", "expert:hard"),
    [string[]]$Maps = @("_Skirmish8:4:0:3", "_Skirmish14:2:0:1"),
    [int[]]$Seeds = @(1, 2),
    [double]$Minutes = 25,
    [int]$Parallel = 3,
    [string[]]$Extra = @(),
    [switch]$SummaryOnly,
    [string]$OutDir = (Join-Path $env:TEMP "e2150-ai-matchups"),
    [string]$ProjectDir = ""
)

$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "..\..")
if (-not $ProjectDir) { $ProjectDir = Join-Path $repo "game" }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$factions = @("ED", "UCS", "LC")

$games = @()
foreach ($matchup in $Matchups) {
    $levels = $matchup.Split(":")
    foreach ($mapSpec in $Maps) {
        $m = $mapSpec.Split(":")
        $map = $m[0]; $slots = [int]$m[1]; $slotA = [int]$m[2]; $slotB = [int]$m[3]
        foreach ($seed in $Seeds) {
            foreach ($fa in $factions) {
                foreach ($fb in $factions) {
                    if ($fa -eq $fb) { continue }
                    $parts = foreach ($p in 0..($slots - 1)) {
                        if ($p -eq $slotA) { "p$p=$($levels[0])/$fa/$p/0" }
                        elseif ($p -eq $slotB) { "p$p=$($levels[1])/$fb/$p/0" }
                        else { "p$p=open" }
                    }
                    $spec = "$map;money=20000;" + ($parts -join ";")
                    $games += [pscustomobject]@{ Name = "$($levels[0])-$($levels[1])_${map}_${fa}${fb}_s$seed"; Spec = $spec; Seed = $seed;
                        Matchup = $matchup; Map = $map; A = $levels[0]; B = $levels[1]; SlotA = $slotA; SlotB = $slotB }
                }
            }
        }
    }
}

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
        $args = @("--headless", "--path", "`"$ProjectDir`"", "res://scenes/debug/AiSkirmish.tscn", "--", "--no-save", "--ai-stats", "--ai-minutes=$Minutes",
            "--log-dir=`"$OutDir`"", "--report-every=600", "--seed=$($game.Seed + 2150)", "--skirmish=$($game.Spec)") + $Extra
        $process = Start-Process -FilePath $Godot -ArgumentList $args -WorkingDirectory $repo -RedirectStandardOutput $log `
            -RedirectStandardError "$log.err" -WindowStyle Hidden -PassThru
        try { $process.PriorityClass = 'BelowNormal' } catch { }
        $running += $process
    }

    $deadline = (Get-Date).AddHours(2)
    while ((Count-Running $running) -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
}

# Summary
function Median($values) {
    $sorted = @($values | Sort-Object)
    if ($sorted.Count -eq 0) { return "-" }
    return $sorted[[int][Math]::Floor(($sorted.Count - 1) / 2)]
}

$rows = foreach ($game in $games) {
    $logFile = Join-Path $OutDir "$($game.Name).log"
    $lines = if (Test-Path $logFile) { Get-Content $logFile } else { @() }
    $result = $lines | Where-Object { $_ -like "RESULT *" } | Select-Object -Last 1
    $winnerLine = $lines | Where-Object { $_ -like "WINNER *" } | Select-Object -Last 1
    $cpu = $lines | Where-Object { $_ -like "ai cpu:*" } | Select-Object -Last 1
    if (-not $result) { [pscustomobject]@{ Game = $game; Winner = "?"; Decided = $false; Players = @(); Cpu = ""; Stalls = @() }; continue }
    $players = foreach ($pm in [regex]::Matches($result, "P(\d+)=(\w+):(out@(\d+)|alive):value(\d+):kills(\d+):lostU(\d+):lostB(\d+):earned(\d+)(?::waves(\d+):first(-?\d+))?")) {
        [pscustomobject]@{ Player = [int]$pm.Groups[1].Value; Faction = $pm.Groups[2].Value; Out = if ($pm.Groups[4].Success) { [int]$pm.Groups[4].Value } else { -1 };
            Value = [int]$pm.Groups[5].Value; Kills = [int]$pm.Groups[6].Value; Lost = [int]$pm.Groups[7].Value;
            Waves = if ($pm.Groups[10].Success) { [int]$pm.Groups[10].Value } else { -1 }; First = if ($pm.Groups[11].Success) { [int]$pm.Groups[11].Value } else { -1 } }
    }
    $alive = @($players | Where-Object { $_.Out -lt 0 })
    $decided = $alive.Count -eq 1
    $winnerPlayer = if ($decided) { $alive[0] } else { $alive | Sort-Object Value -Descending | Select-Object -First 1 }
    $winnerLevel = if ($winnerPlayer.Player -eq $game.SlotA) { $game.A } else { $game.B }
    [pscustomobject]@{ Game = $game; Winner = $winnerLevel; Decided = $decided; Players = $players; Cpu = $cpu;
        Stalls = @($lines | Where-Object { $_ -like "STALLS *" }) }
}

$out = New-Object System.Collections.Generic.List[string]
$out.Add("AI matchups: $Minutes min, project $ProjectDir, extra: $($Extra -join ' ')")
foreach ($matchup in $Matchups) {
    $a = $matchup.Split(":")[0]; $b = $matchup.Split(":")[1]
    foreach ($mapSpec in $Maps) {
        $map = $mapSpec.Split(":")[0]
        $set = @($rows | Where-Object { $_.Game.Matchup -eq $matchup -and $_.Game.Map -eq $map })
        if ($set.Count -eq 0) { continue }
        $aw = @($set | Where-Object { $_.Winner -eq $a }).Count
        $bw = @($set | Where-Object { $_.Winner -eq $b }).Count
        $dec = @($set | Where-Object { $_.Decided }).Count
        $firstA = Median ($set | ForEach-Object { $g = $_.Game; $_.Players | Where-Object { $_.Player -eq $g.SlotA -and $_.First -ge 0 } | ForEach-Object { $_.First } })
        $firstB = Median ($set | ForEach-Object { $g = $_.Game; $_.Players | Where-Object { $_.Player -eq $g.SlotB -and $_.First -ge 0 } | ForEach-Object { $_.First } })
        $wavesA = ($set | ForEach-Object { $g = $_.Game; $_.Players | Where-Object { $_.Player -eq $g.SlotA -and $_.Waves -ge 0 } | ForEach-Object { $_.Waves } } | Measure-Object -Average).Average
        $wavesB = ($set | ForEach-Object { $g = $_.Game; $_.Players | Where-Object { $_.Player -eq $g.SlotB -and $_.Waves -ge 0 } | ForEach-Object { $_.Waves } } | Measure-Object -Average).Average
        $out.Add(("{0,-14} {1,-12} {2} {3}-{4} {5} of {6} ({7} last standing) | first wave (median s) {2} {8}, {5} {9} | waves per game {2} {10:0.0}, {5} {11:0.0}" -f `
            $matchup, $map, $a, $aw, $bw, $b, $set.Count, $dec, $firstA, $firstB, $wavesA, $wavesB))
    }
}

$out.Add("")
$out.Add("Games:")
foreach ($row in $rows) {
    $out.Add(("{0,-40} winner {1,-7} {2}  {3}" -f $row.Game.Name, $row.Winner, $(if ($row.Decided) { "(last standing)" } else { "(on value)     " }),
        (($row.Players | ForEach-Object { "P$($_.Player) $($_.Faction) $(if ($_.Out -ge 0) { "out@$([math]::Floor($_.Out / 60)):$('{0:00}' -f ($_.Out % 60))" } else { 'alive' }) k$($_.Kills) l$($_.Lost) w$($_.Waves)/$($_.First)" }) -join " | ")))
}

$out.Add("")
$out.Add("Stalls (per game and player):")
foreach ($row in $rows) {
    foreach ($s in $row.Stalls) { $out.Add("$($row.Game.Name) $s") }
}

$out.Add("")
$out.Add("AI cpu (us/tick):")
foreach ($row in $rows) { if ($row.Cpu) { $out.Add("$($row.Game.Name) $($row.Cpu)") } }
$out | Set-Content (Join-Path $OutDir "summary.txt")
$out | Select-Object -First 12 | ForEach-Object { Write-Host $_ }
