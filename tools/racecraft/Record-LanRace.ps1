#requires -Version 7.0
# Collect anonymous motion samples from the live MX-5 test. No server commands.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Instance,
    [ValidateRange(1,3600)][int]$Seconds = 900,
    [string]$OutputRoot = '.artifacts/racecraft'
)

$ErrorActionPreference = 'Stop'
$state = Join-Path (Resolve-Path -LiteralPath $Instance) 'race-control-live/state.json'
$out = Join-Path $OutputRoot ('live-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
$directory = New-Item -ItemType Directory -Path $out
Write-Output "Recording for up to $Seconds seconds in $($directory.FullName)"
$summary = [ordered]@{
    RaceSamples = 0
    MaxActiveDrivers = 0
    MaxMovingBots = 0
    TwoDriversAndSixBots = 0
    AllEightMoving = 0
    MaxFinishedBots = 0
    MaxFinishedDrivers = 0
    MaxSnapshotGapMs = 0
}
$until = [DateTimeOffset]::UtcNow.AddSeconds($Seconds)
$last = -1
$previous = $null
$frames = [IO.StreamWriter]::new((Join-Path $directory.FullName 'motion.jsonl'))
try {
    while ([DateTimeOffset]::UtcNow -lt $until) {
        Start-Sleep -Milliseconds 100
        try {
            # Never block the server's atomic snapshot replacement.
            $stream = [IO.File]::Open($state, 'Open', 'Read', ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
            try { $row = [IO.StreamReader]::new($stream).ReadToEnd() | ConvertFrom-Json -AsHashtable }
            finally { $stream.Dispose() }
        } catch [IO.IOException] { continue }

        if ($row.isSimulation) { throw 'Select a live server instance.' }
        $when = [DateTimeOffset]$row.capturedAt
        if (([DateTimeOffset]::UtcNow - $when).TotalSeconds -gt 3) { continue }
        if (!$row.serverRunning -or $row.sequence -lt $last) { break }
        if ($row.sequence -eq $last) { continue }
        $last = $row.sequence
        if ($row.session.type -ne 'Race') {
            if ($summary.RaceSamples) { break }
            continue
        }

        $grid = @($row.cars | Where-Object model -eq 'ks_mazda_mx5_cup')
        $players = @($grid | Where-Object { !$_.isBot -and $_.isConnected -and $_.isActive })
        $bots = @($grid | Where-Object isBot)
        $moving = @($players | Where-Object speedKmh -gt 25)
        $rolling = @($bots | Where-Object speedKmh -gt 25)
        $summary.RaceSamples++
        if ($previous) {
            $summary.MaxSnapshotGapMs = [Math]::Max($summary.MaxSnapshotGapMs, [int]($when - $previous).TotalMilliseconds)
        }
        $previous = $when
        $summary.MaxActiveDrivers = [Math]::Max($summary.MaxActiveDrivers, $players.Count)
        $summary.MaxMovingBots = [Math]::Max($summary.MaxMovingBots, $rolling.Count)
        $summary.MaxFinishedBots = [Math]::Max($summary.MaxFinishedBots, @($bots | Where-Object hasFinished).Count)
        $summary.MaxFinishedDrivers = [Math]::Max($summary.MaxFinishedDrivers, @($players | Where-Object hasFinished).Count)
        if ($players.Count -eq 2 -and $bots.Count -eq 6) {
            $summary.TwoDriversAndSixBots++
            if ($moving.Count -eq 2 -and $rolling.Count -eq 6) { $summary.AllEightMoving++ }
        }
        $cars = @($grid | Select-Object sessionId,isBot,isConnected,isActive,x,y,z,speedKmh,headingRadians,lap,
            normalizedPosition,racePosition,isDnf,hasFinished,controlMode)
        $frame = [ordered]@{time=$when.ToUniversalTime().ToString('o'); sequence=$last; phase=$row.session.phase; cars=$cars}
        $frames.WriteLine(($frame | ConvertTo-Json -Depth 4 -Compress))
    }
} finally {
    $frames.Dispose()
    $summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'coverage.json') -Encoding utf8
}
if (!$summary.RaceSamples) { throw 'No live race data captured.' }
[pscustomobject]$summary
