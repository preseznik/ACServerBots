[CmdletBinding()]
param(
    [string] $AssettoCorsaRoot = 'C:\Program Files (x86)\Steam\steamapps\common\assettocorsa',
    [string] $RaceControlBuild,
    [string[]] $TrackKeys,
    [string[]] $CarModels = @('bmw_m3_e30'),
    [ValidateRange(2, 254)]
    [int] $Slots = 8,
    [ValidateRange(1, 999)]
    [int] $RaceLaps = 2,
    [int[]] $Seeds = @(1, 2, 3),
    [ValidateSet('Efficient', 'Balanced', 'High')]
    [string] $PhysicsFidelity = 'Efficient',
    [ValidateRange(10, 120)]
    [int] $UpdateHz = 60,
    [ValidateSet('Classic', 'LearnedRacecraft')]
    [string] $DriverModel = 'Classic',
    [ValidateRange(0, 1)]
    [double] $BotAggression = 0.5,
    [ValidateRange(0, 1)]
    [double[]] $BotDifficulty = @(0.75),
    [ValidateRange(0, 1)]
    [Nullable[double]] $LeaderDifficulty,
    [ValidateRange(50, 60000)]
    [int] $SampleIntervalMs = 500,
    [string] $BaselineRoot,
    [ValidateRange(1, 1440)]
    [int] $MaximumSimulatedMinutes = 45,
    [ValidateRange(10, 86400)]
    [int] $MaximumWallSeconds = 300,
    [ValidateRange(1, 999)]
    [int] $MaximumTracks = 4,
    [string] $OutputRoot,
    [switch] $AllUsableTracks,
    [switch] $FullGrid,
    [switch] $ContinueOnError,
    [switch] $FailOnAnomaly,
    [switch] $FullSpeedOnStraights
)

$ErrorActionPreference = 'Stop'
# This is an unattended diagnostic runner. Bad third-party KN5/layout data can make the
# self-contained preparation child terminate through the CLR's native exception path.
# Suppress Windows' modal fault dialog so the exit code is recorded and the matrix can continue.
if ([OperatingSystem]::IsWindows()) {
    if ($null -eq ('RaceBotMatrix.NativeErrorMode' -as [type])) {
        Add-Type -TypeDefinition @'
namespace RaceBotMatrix
{
    public static class NativeErrorMode
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        public static extern uint SetErrorMode(uint mode);
    }
}
'@
    }
    [void][RaceBotMatrix.NativeErrorMode]::SetErrorMode(0x0001 -bor 0x0002)
}
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($RaceControlBuild)) {
    $RaceControlBuild = Join-Path $repositoryRoot 'out-race-control'
}
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $repositoryRoot '.artifacts\race-bot-matrix'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$coreAssembly = Join-Path $RaceControlBuild 'lib\AssettoServer.RaceControl.Core.dll'
if (-not (Test-Path -LiteralPath $coreAssembly -PathType Leaf)) {
    $coreAssembly = Join-Path $RaceControlBuild 'AssettoServer.RaceControl.Core.dll'
}
$serverPayload = Join-Path $RaceControlBuild 'lib\Server'
if (-not (Test-Path -LiteralPath $coreAssembly -PathType Leaf)) {
    throw "Race Control core not found: $coreAssembly"
}
$serverExecutable = Join-Path $serverPayload 'AssettoServer.exe'
if (-not (Test-Path -LiteralPath $serverExecutable -PathType Leaf)) {
    throw "Bundled server not found: $serverExecutable"
}

[IO.Directory]::CreateDirectory($OutputRoot) | Out-Null
Add-Type -Path $coreAssembly
$scanner = [AssettoServer.RaceControl.Core.Content.AcContentScanner]::new()
$catalog = $scanner.Scan($AssettoCorsaRoot)
Write-Host "Scanned $($catalog.Cars.Count) cars and $($catalog.Tracks.Count) track layouts"

$selectedCars = @($CarModels | ForEach-Object {
    $requested = $_
    $car = $catalog.Cars | Where-Object Id -IEQ $requested | Select-Object -First 1
    if ($null -eq $car) { throw "Car is not installed: $requested" }
    if (-not $car.HasCollider) { throw "Car has no collider.kn5: $requested" }
    if ($car.Skins.Count -eq 0) { throw "Car has no installed skins: $requested" }
    $car
})
if ($selectedCars.Count -eq 0) { throw 'At least one car model is required.' }
$Seeds = @($Seeds | Select-Object -Unique)
if ($Seeds.Count -eq 0) { throw 'At least one simulation seed is required.' }
$levels = @($BotDifficulty | ForEach-Object { [Math]::Round($_, 2) } | Sort-Object -Unique)
$cases = foreach ($skill in $levels) {
    foreach ($seed in $Seeds) { [pscustomobject]@{ Skill = $skill; Seed = $seed } }
}
if ($levels.Count -eq 0) { throw 'At least one Skill level is required.' }
if ($BaselineRoot -and [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($BaselineRoot)) -eq
    [IO.Path]::TrimEndingDirectorySeparator($OutputRoot)) {
    throw 'Baseline and candidate outputs must be separate.'
}

# One best lap per finisher keeps one unusually fast driver from masking a slow field.
function Get-GridPaceMs($summary) {
    $laps = @($summary.results | Where-Object {
        $_.hasCompletedLastLap -and -not $_.isDnf -and $_.numLaps -ge 2 -and $_.bestLap -gt 0
    } | ForEach-Object bestLap | Sort-Object)
    if ($summary.status -ne 'completed' -or $laps.Count -ne $summary.botCount) { return $null }
    $middle = [int][Math]::Floor($laps.Count / 2)
    if ($laps.Count % 2) { return $laps[$middle] }
    return ($laps[$middle - 1] + $laps[$middle]) / 2
}

function Resolve-TrackKey([string] $key) {
    $parts = @($key -split '/', 2)
    $trackId = $parts[0]
    $layoutId = if ($parts.Count -gt 1) { $parts[1] } else { '' }
    return $catalog.Tracks | Where-Object {
        $_.TrackId -ieq $trackId -and $_.LayoutId -ieq $layoutId
    } | Select-Object -First 1
}

$tracks = [Collections.Generic.List[object]]::new()
$unsupportedTracks = @($catalog.Tracks | Where-Object {
    -not $_.HasModels -or -not $_.HasFastLane -or $_.PitBoxes -lt 2
} | Sort-Object TrackId, LayoutId | ForEach-Object {
    $reasons = @()
    if (-not $_.HasModels) { $reasons += 'models missing' }
    if (-not $_.HasFastLane) { $reasons += 'fast_lane.ai missing' }
    if ($_.PitBoxes -lt 2) { $reasons += "only $($_.PitBoxes) pit boxes" }
    [pscustomobject]@{
        Track = $_.Key
        PitBoxes = $_.PitBoxes
        Reasons = $reasons -join ', '
    }
})
if ($AllUsableTracks) {
    foreach ($track in @($catalog.Tracks | Where-Object {
        $_.HasModels -and $_.HasFastLane -and $_.PitBoxes -ge 2
    } | Sort-Object TrackId, LayoutId)) {
        $tracks.Add($track)
    }
} elseif ($TrackKeys.Count -gt 0) {
    foreach ($key in $TrackKeys) {
        $track = Resolve-TrackKey $key
        if ($null -eq $track) { throw "Track layout is not installed: $key" }
        $tracks.Add($track)
    }
} else {
    foreach ($key in @('magione', 'ks_red_bull_ring/layout_gp', 'ks_nordschleife/nordschleife')) {
        $track = Resolve-TrackKey $key
        if ($null -ne $track -and -not $tracks.Contains($track)) { $tracks.Add($track) }
    }
    $fallbacks = $catalog.Tracks | Where-Object {
        $_.HasModels -and $_.HasFastLane -and $_.PitBoxes -ge 2 -and -not $tracks.Contains($_)
    } | Sort-Object @{ Expression = { [Math]::Abs($_.PitBoxes - $Slots) } }, TrackId, LayoutId
    foreach ($track in $fallbacks) {
        if ($tracks.Count -ge $MaximumTracks) { break }
        $tracks.Add($track)
    }
}
$tracks = if ($AllUsableTracks) { @($tracks) } else { @($tracks | Select-Object -First $MaximumTracks) }
if ($tracks.Count -eq 0) { throw 'No usable track layouts were selected.' }

[IO.File]::WriteAllText((Join-Path $OutputRoot 'preflight-unsupported.json'),
    ($unsupportedTracks | ConvertTo-Json -Depth 4))

$paths = [AssettoServer.RaceControl.Core.Infrastructure.RaceControlPaths]::new(
    (Join-Path $OutputRoot 'staging'))
$validator = [AssettoServer.RaceControl.Core.Validation.RaceControlValidator]::new()
$renderer = [AssettoServer.RaceControl.Core.Configuration.ServerConfigurationRenderer]::new()
$stager = [AssettoServer.RaceControl.Core.Staging.ServerInstanceStager]::new(
    $paths, $validator, $renderer)
$fidelity = [Enum]::Parse(
    [AssettoServer.RaceControl.Core.Models.PhysicsFidelity], $PhysicsFidelity)
$runs = [Collections.Generic.List[object]]::new()
$hardAnomalies = @('stuck', 'surface_height', 'suspension_compression', 'overturned', 'vertical_launch')

foreach ($track in $tracks) {
    $requestedSlots = if ($FullGrid) { $track.PitBoxes } else { $Slots }
    $effectiveSlots = [Math]::Min($requestedSlots, $track.PitBoxes)
    if ($effectiveSlots -lt $requestedSlots) {
        Write-Warning "$($track.Key) exposes $($track.PitBoxes) pits; reducing this run to $effectiveSlots bots."
    }
    $staged = $null
    $previousPace = @{}
    foreach ($case in $cases) {
        $skill = $case.Skill
        $seed = $case.Seed
        $safeKey = ($track.Key -replace '[^a-zA-Z0-9_.-]', '-')
        $runName = "$safeKey-seed-$seed"
        if ($levels.Count -gt 1) { $runName += '-skill-' + [Math]::Round($skill * 100) }
        $runOutput = Join-Path (Join-Path $OutputRoot 'runs') $runName
        [IO.Directory]::CreateDirectory($runOutput) | Out-Null
        foreach ($oldOutput in @('summary.json', 'events.jsonl', 'samples.jsonl',
            'server-stdout.log', 'server-stderr.log', 'harness-error.log', 'inputs.json')) {
            $oldPath = Join-Path $runOutput $oldOutput
            if ([IO.File]::Exists($oldPath)) { [IO.File]::Delete($oldPath) }
        }

        $process = $null
        $instance = $null
        $startedAt = [DateTimeOffset]::UtcNow
        try {
        $preset = [AssettoServer.RaceControl.Core.Models.RaceControlPreset]::CreateDefault(
            $AssettoCorsaRoot, $serverPayload)
        $preset.Name = "Race simulation $safeKey"
        $preset.ServerName = "Race simulation $safeKey"
        $preset.TrackId = $track.TrackId
        $preset.TrackLayoutId = $track.LayoutId
        $preset.Sessions.PracticeEnabled = $false
        $preset.Sessions.RaceLaps = $RaceLaps
        $preset.Bots.Enabled = $true
        if ($DriverModel -ne 'Classic') {
            $preset.Bots.DriverModel = [Enum]::Parse([AssettoServer.Shared.Model.RaceDriverModel], $DriverModel)
        }
        if ($FullSpeedOnStraights) { $preset.Bots.FullSpeedOnStraights = $true }
        $preset.Bots.Aggression = $BotAggression
        $preset.Bots.Difficulty = $skill
        $preset.Bots.PhysicsFidelity = $fidelity
        $preset.Bots.UpdateHz = $UpdateHz
        $preset.Bots.AllowMidRaceTakeover = $false
        $preset.Bots.RestartWhenFirstHumanConnects = $false
        $preset.Network.BindAddress = '127.0.0.1'

        $grid = [Collections.Generic.List[AssettoServer.RaceControl.Core.Models.GridSlotPreset]]::new()
        for ($index = 0; $index -lt $effectiveSlots; $index++) {
            $car = $selectedCars[$index % $selectedCars.Count]
            $slot = [AssettoServer.RaceControl.Core.Models.GridSlotPreset]::new()
            $slot.CarId = $car.Id
            $slot.SkinId = $car.Skins[$index % $car.Skins.Count].Id
            $slot.DriverName = "Simulation Bot $($index + 1)"
            $slot.Mode = [AssettoServer.RaceControl.Core.Models.SlotMode]::Fixed
            if ($index -eq 0 -and $null -ne $LeaderDifficulty) { $slot.Difficulty = $LeaderDifficulty }
            $grid.Add($slot)
        }
        $preset.Grid = $grid

        $validation = $validator.Validate($preset, $catalog)
        if (-not $validation.IsValid) {
            $errors = $validation.Messages | Where-Object Severity -EQ (
                [AssettoServer.RaceControl.Core.Validation.ValidationSeverity]::Error)
            throw (($errors | ForEach-Object Message) -join [Environment]::NewLine)
        }

        # Grid, geometry and server payload are identical across this track's cases.
        # Each seed gets a fresh server process. Only Skill changes the generated YAML.
        if ($null -eq $staged) {
            Write-Host "[$runName] staging $effectiveSlots bots..."
            $staged = $stager.StageAsync($preset, $catalog, $null,
                [Threading.CancellationToken]::None).GetAwaiter().GetResult()
        } else {
            $rendered = $renderer.Render($preset, $catalog, $staged.SlotCount)
            $config = Join-Path $staged.RootPath "presets\$($staged.PresetName)\extra_cfg.yml"
            [IO.File]::WriteAllText($config, $rendered.ExtraConfiguration)
        }
        $instance = $staged
        $stdoutPath = Join-Path $runOutput 'server-stdout.log'
        $stderrPath = Join-Path $runOutput 'server-stderr.log'
        $processInfo = [Diagnostics.ProcessStartInfo]::new()
        $processInfo.FileName = $instance.ExecutablePath
        $processInfo.WorkingDirectory = $instance.RootPath
        $processInfo.UseShellExecute = $false
        $processInfo.CreateNoWindow = $true
        $processInfo.RedirectStandardOutput = $true
        $processInfo.RedirectStandardError = $true
        foreach ($argument in @(
            '--preset', $instance.PresetName,
            '--simulate-race',
            '--simulation-output', $runOutput,
            '--simulation-seed', "$seed",
            '--simulation-max-minutes', "$MaximumSimulatedMinutes",
            '--simulation-max-wall-seconds', "$MaximumWallSeconds",
            '--simulation-sample-ms', "$SampleIntervalMs"
        )) { $processInfo.ArgumentList.Add($argument) }

        $process = [Diagnostics.Process]::new()
        $process.StartInfo = $processInfo
        if (-not $process.Start()) { throw "Failed to start simulation $runName" }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(($MaximumWallSeconds + 30) * 1000)) {
            $process.Kill($true)
            $process.WaitForExit()
        }
        [IO.File]::WriteAllText($stdoutPath, $stdoutTask.GetAwaiter().GetResult())
        [IO.File]::WriteAllText($stderrPath, $stderrTask.GetAwaiter().GetResult())

        $summaryPath = Join-Path $runOutput 'summary.json'
        if (Test-Path -LiteralPath $summaryPath -PathType Leaf) {
            $inputs = [ordered]@{
                Track = $track.Key; Cars = $CarModels; Slots = $effectiveSlots; Laps = $RaceLaps
                Seed = $seed; Skill = $skill; Aggression = $BotAggression; Fidelity = $PhysicsFidelity
            }
            if ($UpdateHz -ne 60) { $inputs.UpdateHz = $UpdateHz }
            if ($null -ne $LeaderDifficulty) { $inputs.LeaderSkill = $LeaderDifficulty }
            if ($FullSpeedOnStraights) { $inputs.FullSpeedOnStraights = $true }
            $inputs = $inputs | ConvertTo-Json -Compress
            [IO.File]::WriteAllText((Join-Path $runOutput 'inputs.json'), $inputs)
            $summary = Get-Content -Raw -LiteralPath $summaryPath | ConvertFrom-Json
            $recoveries = [int]$summary.physics.totalRecoveries + [int]$summary.racecraft.fieldRecoveries
            $anomalyNames = @($summary.anomalies.PSObject.Properties | Where-Object Value -GT 0 |
                ForEach-Object Name)
            $hardFailureNames = @($anomalyNames | Where-Object { $_ -in $hardAnomalies })
            $completeResults = @($summary.results | Where-Object {
                $_.hasCompletedLastLap -or $_.isDnf
            }).Count
            $rejectedAnomalies = if ($FailOnAnomaly) { $anomalyNames } else { $hardFailureNames }
            $pace = Get-GridPaceMs $summary
            $baselinePace = $delta = $null
            $regressions = @()
            if ($summary.updateHz -ne $UpdateHz) { $regressions += 'unexpected bot update rate' }
            if ($BaselineRoot) {
                $reference = Join-Path $BaselineRoot "runs\$runName"
                $before = Get-Content -Raw -LiteralPath (Join-Path $reference 'summary.json') | ConvertFrom-Json
                $beforeInputs = Get-Content -Raw -LiteralPath (Join-Path $reference 'inputs.json')
                if ($before.version -ne '0.1.11' -or $beforeInputs -cne $inputs -or
                    $before.botCount -ne $summary.botCount -or $before.updateHz -ne $summary.updateHz) {
                    throw "Expected a matching 0.1.11 baseline for $runName."
                }
                $baselinePace = Get-GridPaceMs $before
                if ($null -ne $baselinePace -and $null -ne $pace) {
                    $delta = $pace - $baselinePace
                    if ($delta -ge 0) { $regressions += 'pace' }
                }
                if ($recoveries -gt $before.physics.totalRecoveries) { $regressions += 'recoveries' }
                if ($summary.physics.overturnedBots -gt $before.physics.overturnedBots) { $regressions += 'overturns' }
                if ($summary.contactEpisodesPer100VehicleKilometers -gt $before.contactEpisodesPer100VehicleKilometers) {
                    $regressions += 'contact rate'
                }
            }
            if ($levels.Count -gt 1 -or $BaselineRoot) {
                if ($null -eq $pace) { $regressions += 'incomplete laps' }
                elseif ($null -ne $previousPace[$seed] -and $pace -ge $previousPace[$seed]) {
                    $regressions += 'skill order'
                }
                $previousPace[$seed] = $pace
                if ($skill -eq 1 -and $CarModels.Count -eq 1 -and $null -eq $LeaderDifficulty) {
                    # Track Titan top-5% benchmarks in milliseconds, with 3% tolerance.
                    $targets = @{ 'ks_audi_r8_lms@ks_red_bull_ring/layout_gp' = 91215; 'bmw_z4_gt3@imola' = 105501 }
                    $target = $targets["$($CarModels[0])@$($track.Key)"]
                    if ($target -and $null -ne $pace -and $pace -gt $target * 1.03) { $regressions += 'GT3 target' }
                }
            }
            if ($DriverModel -eq 'LearnedRacecraft' -and ($summary.driverModel -ne $DriverModel -or
                $summary.modelDecisions -lt 1 -or $summary.driverFailure)) { $regressions += 'model fallback' }
            $passed = $regressions.Count -eq 0 -and $process.ExitCode -eq 0 -and $summary.status -eq 'completed' -and
                $completeResults -eq $summary.botCount -and $rejectedAnomalies.Count -eq 0
            $runs.Add([pscustomobject]@{
                Track = $track.Key
                Seed = $seed
                Skill = $skill
                LeaderSkill = $LeaderDifficulty
                LeaderFinish = if ($null -ne $LeaderDifficulty) {
                    $leader = $summary.results | Where-Object sessionId -EQ 0
                    if ($leader.hasCompletedLastLap) { $leader.racePos + 1 }
                }
                MedianBestMs = $pace
                BaselineMs = $baselinePace
                DeltaMs = $delta
                Recoveries = $recoveries
                Overturns = $summary.physics.overturnedBots
                MaxCompression = $summary.physics.maximumSuspensionCompression
                ContactsPer100Km = $summary.contactEpisodesPer100VehicleKilometers
                DriverModel = $summary.driverModel
                IncidentsPer100Km = $summary.racecraft.incidentsPer100Km
                CleanPasses = $summary.racecraft.cleanPasses
                Attacks = $summary.racecraft.attacks
                LegalDefences = $summary.racecraft.legalDefences
                Challenges = $summary.racecraft.challenges
                ModelP99Us = $summary.modelP99Microseconds
                Regressions = $regressions -join ', '
                Bots = $summary.botCount
                Status = $summary.status
                SimulatedSeconds = [Math]::Round($summary.simulatedMilliseconds / 1000, 1)
                WallSeconds = [Math]::Round($summary.wallMilliseconds / 1000, 1)
                Factor = [Math]::Round($summary.realTimeFactor, 1)
                Anomalies = ($anomalyNames -join ', ')
                Passes = "$($summary.passCommits)/$($summary.separatedPasses)/$($summary.completedPasses)"
                ExitCode = $process.ExitCode
                Passed = $passed
                Output = $runOutput
                Instance = $instance.RootPath
            })
        } else {
            $runs.Add([pscustomobject]@{
                Track = $track.Key
                Seed = $seed
                Skill = $skill
                Bots = $effectiveSlots
                Status = 'no_summary'
                SimulatedSeconds = 0
                WallSeconds = [Math]::Round(([DateTimeOffset]::UtcNow - $startedAt).TotalSeconds, 1)
                Factor = 0
                Anomalies = 'server failed before producing a summary'
                Passes = '0/0/0'
                ExitCode = $process.ExitCode
                Passed = $false
                Output = $runOutput
                Instance = $instance.RootPath
            })
        }
        $last = $runs[$runs.Count - 1]
        Write-Host "[$runName] $($last.Status), $($last.Factor)x, anomalies: $($last.Anomalies)"
        } catch {
            if ($null -ne $process -and -not $process.HasExited) {
                $process.Kill($true)
                $process.WaitForExit()
            }
            $message = $_.Exception.ToString()
            [IO.File]::WriteAllText((Join-Path $runOutput 'harness-error.log'), $message)
            $runs.Add([pscustomobject]@{
                Track = $track.Key
                Seed = $seed
                Skill = $skill
                Bots = $effectiveSlots
                Status = 'harness_error'
                SimulatedSeconds = 0
                WallSeconds = [Math]::Round(([DateTimeOffset]::UtcNow - $startedAt).TotalSeconds, 1)
                Factor = 0
                Anomalies = ($_.Exception.Message -replace '[\r\n|]', ' ')
                Passes = '0/0/0'
                ExitCode = $(if ($null -ne $process -and $process.HasExited) { $process.ExitCode } else { $null })
                Passed = $false
                Output = $runOutput
                Instance = $(if ($null -ne $instance) { $instance.RootPath } else { $null })
            })
            Write-Warning "[$runName] $($_.Exception.Message)"
            if (-not $ContinueOnError) { throw }
        } finally {
            if ($null -ne $process) { $process.Dispose() }
        }
    }
}

$jsonReport = Join-Path $OutputRoot 'matrix-summary.json'
[IO.File]::WriteAllText($jsonReport, ($runs | ConvertTo-Json -Depth 6))
$markdown = [Text.StringBuilder]::new()
[void]$markdown.AppendLine('# Race bot simulation matrix')
[void]$markdown.AppendLine()
[void]$markdown.AppendLine("Generated: $([DateTimeOffset]::Now.ToString('u'))")
[void]$markdown.AppendLine()
[void]$markdown.AppendLine('| Track | Seed | Skill | Bots | Median best (ms) | 0.1.11 (ms) | Delta (ms) | Recoveries | Contacts/100 km | Status | Sim s | Wall s | Factor | Pass C/S/F | Anomalies | Regressions | Result |')
[void]$markdown.AppendLine('|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|---|---|---|---|')
foreach ($run in $runs) {
    $result = if ($run.Passed) { 'PASS' } else { 'FAIL' }
    $anomalies = if ([string]::IsNullOrWhiteSpace($run.Anomalies)) { 'none' } else { $run.Anomalies }
    $rate = if ($null -ne $run.ContactsPer100Km) { [Math]::Round($run.ContactsPer100Km, 2) }
    [void]$markdown.AppendLine("| $($run.Track) | $($run.Seed) | $($run.Skill) | $($run.Bots) | $($run.MedianBestMs) | $($run.BaselineMs) | $($run.DeltaMs) | $($run.Recoveries) | $rate | $($run.Status) | $($run.SimulatedSeconds) | $($run.WallSeconds) | $($run.Factor)x | $($run.Passes) | $anomalies | $($run.Regressions) | $result |")
}
if ($runs | Where-Object { $null -ne $_.IncidentsPer100Km }) {
    [void]$markdown.AppendLine()
    [void]$markdown.AppendLine('| Track | Seed | Skill | AI | Physical incidents/100 km | Clean passes/attacks | Legal defences/challenges | Model p99 (µs) |')
    [void]$markdown.AppendLine('|---|---|---|---|---|---|---|---|')
    foreach ($run in $runs | Where-Object { $null -ne $_.IncidentsPer100Km }) {
        $rate = [Math]::Round($run.IncidentsPer100Km, 2)
        [void]$markdown.AppendLine("| $($run.Track) | $($run.Seed) | $($run.Skill) | $($run.DriverModel) | $rate | $($run.CleanPasses)/$($run.Attacks) | $($run.LegalDefences)/$($run.Challenges) | $($run.ModelP99Us) |")
    }
}
$failed = @($runs | Where-Object { -not $_.Passed })
[void]$markdown.AppendLine()
[void]$markdown.AppendLine("Passed $($runs.Count - $failed.Count) of $($runs.Count) runs.")
[void]$markdown.AppendLine()
[void]$markdown.AppendLine("Preflight unsupported layouts: $($unsupportedTracks.Count).")
if ($unsupportedTracks.Count -gt 0) {
    [void]$markdown.AppendLine()
    [void]$markdown.AppendLine('| Unsupported layout | Pits | Reason |')
    [void]$markdown.AppendLine('|---|---:|---|')
    foreach ($track in $unsupportedTracks) {
        [void]$markdown.AppendLine("| $($track.Track) | $($track.PitBoxes) | $($track.Reasons) |")
    }
}
$markdownReport = Join-Path $OutputRoot 'matrix-report.md'
[IO.File]::WriteAllText($markdownReport, $markdown.ToString())
Write-Host "Matrix report: $markdownReport"

if ($failed.Count -gt 0 -and -not $ContinueOnError) {
    throw "$($failed.Count) of $($runs.Count) race simulation runs failed acceptance."
}
