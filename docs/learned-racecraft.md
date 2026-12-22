# Learned Racecraft for Race Control

## Set up a race

Select **Race Bots → Racecraft → Opponent AI → Learned Racecraft (Experimental)** and stage a new event. A host running the server directly can set `AiParams.Race.DriverModel` to `LearnedRacecraft` in `extra_cfg.yml`.

Starting with 0.1.21 you can use the same model with any car, track and grid supported by Race Bots, including mixed grids. You can keep your physics and update settings. The model uses the road and traffic around each bot, so switching combinations requires no retraining. Results vary. The [44-combination comparison](#shared-model-comparison-22-december-2026) used eight cars of one model with **Balanced** physics at **60 Hz**.

**Classic** remains the default, including for old presets. Switch back to Classic and stage again to turn the experiment off. Changing the editor does not change a running race. Skill, aggression and slot overrides still apply. The optional **Full speed on straights** checkbox lets either policy use the car’s full speed on clear straights while retaining each driver’s braking and cornering limits. Leave it off to use the original Skill scaling.

For a quick comparison, take the fourth slot and set the other drivers' skills to 80%, 96%, 81%, 98%, 94%, 83% and 95% in grid order. Set aggression to 50% and both variances to zero. Run the same three laps with each driver model. This gives faster cars behind you a chance to attack while you catch the slower cars ahead.

Check the server log for `Learned Racecraft is driving` after the start. If the selected server lacks the model, Race Control warns you and stages Classic while keeping the saved preference. If model validation or a decision fails, the server logs the reason and switches to Classic. No client update, Python, GPU, external model downloads or online training are required.

## What the model controls

The server evaluates one frozen policy for the whole grid during race sessions. It chooses a line, a passing or defensive move, a lift or a braking target. It can hold or abandon a pass. Steering, physical grip, the launch, stopped queues, lane clearance, recovery, timing and player authority remain with the server's existing systems. Race Control STOP, manual input and replacement by a human take priority.

The player build embeds only the 33,424-byte actor in `AssettoServer/Server/Ai/magione-v2.bin`. It validates the ARC1 header, dimensions, finite weights and SHA-256 digest. The C# evaluator uses two 64-unit tanh layers and 24 output scores. Each 100 ms decision uses 40 values covering vehicle motion, skill, aggression, grip, upcoming track geometry, nearby traffic, available road and previous manoeuvre. Eight manoeuvres each have normal braking and two earlier targets. The highest scoring legal action wins. Road width, closing speeds, predicted occupancy and surface checks restrict the allowed choices before evaluation. The driver reserves extra room around humans and limits defensive positioning to one move per challenge.

On a bend that turns more than 45° over the 1.5-second passing preview, the driver can start an attack only if the closing speed projects overlap within that time. A quarter turn within 2.5 seconds calls for at least one early braking step when close to the route limit. Once ahead by more than five metres, a driver with confirmed lateral separation may begin a safe return to the racing line. The existing timeout, road, occupancy and human clearance checks still apply.

The driver checks the passing lane up to three seconds ahead, capped at 180 m, every 100 ms until the car returns to the racing line. It checks for pavement under the outer tyre, a height difference of at most 25 cm across the lane, raised kerbs between the outer tyre and the racing line, and barriers facing either way. The barrier check leaves the same 35–80 cm speed-dependent margin used at the edge of the road. A rise of 12 cm above the cross slope triggers a steepness check. If the probe skims a rounded crest, a second check 2 cm lower distinguishes a steep kerb face from a smooth bank. When the lane ends, a following bot makes space for the merge. A car already alongside keeps the other car’s body clear.

On long approaches to moving bots, the driver can close faster than 12 m/s when more than three seconds of space remain at that closing speed. The stopping-distance limit still applies. Human cars, slow obstacles and merging traffic keep the previous speed cap. The driver also delays committing when a leader over 20 m ahead is pulling away by at least 1 m/s.

A downhill queue needs extra braking room. When the car immediately ahead is braking behind another bot with less than a second of headway, the closing driver also uses its corner approach braking margin on descents steeper than 5%.

When a follower catches a slower bot returning to its lane, it also considers the other car's intended movement. The braking check projects up to 1.6 m of lateral travel and allows another half metre for steering lag. Human cars still use measured sideways velocity and their wider safety margin.

The focused race starts and corner exercises draw on [Sony AI's published training approach](https://ai.sony/archive/how-to-train-your-race-car). This implementation trains independently in AssettoServer using [Maskable PPO](https://sb3-contrib.readthedocs.io/en/master/modules/ppo_mask.html).

## Reproduce the simulations

Use PowerShell 7 from the repository root with a local Assetto Corsa installation, a matching portable Race Control build, the .NET SDKs for this repository and Python 3.11. The matrix runner stages a copy of the installed content for eight fixed bots. Use a fresh output directory for each run. Extract the Full ZIP to `out-race-control` or set `$launcher` below to an existing extracted Full folder. Keep both standalone server builds outside the portable launcher folder.

```powershell
$work = '.artifacts/racecraft-repro'
$launcher = 'out-race-control'
& ./tools/Test-RaceBotsMatrix.ps1 -RaceControlBuild (Resolve-Path $launcher).Path `
    -TrackKeys magione -CarModels ks_mazda_mx5_cup -Slots 8 -RaceLaps 3 `
    -BotDifficulty 1 -Seeds 31 -PhysicsFidelity Balanced -OutputRoot "$work/fixture"
$fixture = "$work/fixture/staging/Instances/Current"
dotnet build AssettoServer -c Release --artifacts-path "$work/dev" -p:RacecraftTraining=true
dotnet build AssettoServer -c Release --artifacts-path "$work/player"
$dev = "$work/dev/bin/AssettoServer/release_win-x64/AssettoServer.exe"
$player = "$work/player/bin/AssettoServer/release_win-x64/AssettoServer.exe"
$tools = 'tools/racecraft'
py -3.11 -m unittest discover -s $tools
py -3.11 "$tools/worker.py" --server $dev --fixture $fixture --output "$work/smoke"
py -3.11 "$tools/evaluate.py" --server $dev --fixture $fixture --output "$work/dev-duels" `
    --drivers classic script embedded --count 100 --workers 4
```

The smoke test compares Python and server decisions for the same scripted manoeuvres, then repeats the Classic run after a reset. It checks the three-lap 90% leader versus 100% challenger with **both cars using Learned** and fixed 50% and 100% aggression. It also holds each front-row car with STOP before launch and checks that the next row passes safely and the next reset clears the command. `evaluate.py` accepts a candidate actor file as a driver. Use `--rival` with an independently trained actor to test against an unfamiliar opponent. Development cases and final cases have different fixed seeds.

Run the original three-lap duel separately through the packaged simulator. This keeps the default per-slot aggression spread. Check that the challenger wins, earns a clean pass and finishes without a physical incident, recovery or anomaly.

```powershell
foreach ($aggression in 0.5, 1.0) {
    & ./tools/Test-RaceBotsMatrix.ps1 -RaceControlBuild (Resolve-Path $launcher).Path `
        -TrackKeys magione -CarModels ks_mazda_mx5_cup -Slots 2 -RaceLaps 3 -Seeds 7,31 `
        -BotDifficulty 1 -LeaderDifficulty 0.90 -BotAggression $aggression -SampleIntervalMs 100 `
        -PhysicsFidelity Balanced -DriverModel LearnedRacecraft -OutputRoot "$work/duel-$aggression"
}
```

## Train a candidate

The training entry point exists only in builds with `RacecraftTraining=true`. The worker selects network-free race simulation and exchanges resets, observations, masks, actions and results over private process pipes. Each step runs six 60 Hz physics ticks. The same tactical filters and physical scoring run in the simulator. The curriculum keeps earlier exercises as it adds catches, inside and outside attacks, defence, overlaps, starts and three-lap races against Classic, historical actors and recent snapshots. Scenario parameters and simulation personality use separate random streams.

```powershell
py -3.11 -m venv "$work/env"
$python = "$work/env/Scripts/python.exe"
& $python -m pip install -r "$tools/requirements.txt"
& $python "$tools/train.py" --server $dev --fixture $fixture --output "$work/benchmark" `
    --steps 1000000 --workers 8 --device cpu --seed 7713
```

A one-million-step run with eight workers took 194.84 seconds on CPU and a separate RTX 4080 SUPER run took 340.53 seconds. These were development runs on different simulator revisions. They include physics and PPO updates. Steps include launch and other periods with only one legal action. The `active` counter in `history.jsonl` tracks steps with a choice. Use `--device cuda` with a CUDA-enabled PyTorch installation to measure another machine.

Inspect `history.jsonl` and compare snapshots on development cases. Save each run in a separate folder. Only copy a selected frozen `.bin` to the server resource. Use its sibling JSON file for the PyTorch parity test and rebuild both servers before final evaluation. Do not distribute worker builds, training logs, Python environments, optimizer files, local track data or candidate checkpoints.

### Refit defensive choices

`tools/racecraft/magione-v1.bin` is the frozen PPO training input. The first 5.5 seconds of each rolling start are searched for a legal defence. From the same observation and action history, the worker runs the rest of the 18.2-second scenario once holding the line and once for each available defensive side. It checks that each replay reaches exactly the same observation and mask. Opponents use Classic or the frozen input actor.

The fit predicts the score difference from holding the line, using legal holds, progress and penalties for contact, squeezing, recovery and leaving the course. Reflected examples reverse both the observation and the side labels. Masked choices contribute no training target. Ridge regression changes only the six defence outputs and retains the line action's brake ranking. It imposes no side quotas.

```powershell
& $python "$tools/defence.py" --server $dev --fixture $fixture --actor "$tools/magione-v1.bin" `
    --output "$work/calibration" --count 5400 --seed 238489 --workers 5
Get-FileHash "$work/calibration/magione-v2.bin" -Algorithm SHA256
```

The selected build used 2,811 matched decisions, including 2,154 with both sides legal. Its SHA-256 is `6b26fc1f1c66ced95f3bb997ce73fed9bca9d8b0646020d978d63ed46ab3b3cf`. The two hidden layers and all 18 remaining output rows are byte-identical to the input. The trainer writes only to the requested output directory. Review a new candidate on development cases before replacing the embedded actor, then verify the C# scores against a PyTorch forward pass.

## Test another car and circuit offline

For a reproducible comparison, stage three laps for eight fixed bots of the same model, then pass `--transfer` to the race runner. Use a fresh directory for each combination.

```powershell
& ./tools/Test-RaceBotsMatrix.ps1 -RaceControlBuild (Resolve-Path $launcher).Path `
    -TrackKeys imola -CarModels bmw_z4_gt3 -Slots 8 -RaceLaps 3 -Seeds 7 `
    -BotDifficulty 1 -LeaderDifficulty 0.90 -PhysicsFidelity Balanced -OutputRoot "$work/imola"
py -3.11 "$tools/races.py" --server $player --fixture "$work/imola/staging/Instances/Current" `
    --transfer --holdout --pairs 30 --workers 2 --output "$work/imola-grids"
```

This runs paired Classic and Learned grids at both aggression settings and rejects unexpected fallback. The benchmark fixes the grid size, fidelity and update rate to match the published comparison. It uses the ordinary server for both drivers. For mixed grids or other settings, run `Test-RaceBotsMatrix.ps1` directly with `-DriverModel LearnedRacecraft`, `-Slots`, `-PhysicsFidelity` and `-UpdateHz`.

Long circuits need extra time for the last car. At Spa the 25% leader finished up to 107 seconds after the winner in a Z4 GT3 test, exceeding the preset's 60-second finish window. For transfer runs the runner gives the disposable copy at least 900 seconds after the winner, with a 55-minute simulated race limit and a 480-second wall limit. It rejects any result that spans multiple sessions. In transfer races the winner must complete three laps. A lapped driver counts only if the server classifies the car at the finish after the winner, with a timed lap and no DNF. Reports identify lapped cars and keep their actual distance, contacts and recoveries. The original Magione benchmark still requires three laps from every car.

For rolling duels, use the Python environment from the training section and record a separate Classic pace run on the same car and layout. The default exercises use Magione distances and speeds. `--pace-run` samples the whole circuit and uses the 95th percentile speed in each 15 m section of the flying laps. It skips cars that recovered, left the line by over 0.8 m or lost wheel contact. Over 80% of the circuit must have measurements. Use the same `--series` for repeated comparisons.

```powershell
& ./tools/Test-RaceBotsMatrix.ps1 -RaceControlBuild (Resolve-Path $launcher).Path `
    -TrackKeys imola -CarModels bmw_z4_gt3 -Slots 2 -RaceLaps 3 -Seeds 7 `
    -BotDifficulty 1 -LeaderDifficulty 1 -DriverModel Classic -SampleIntervalMs 100 `
    -PhysicsFidelity Balanced -OutputRoot "$work/imola-pace"
$pace = (Get-ChildItem "$work/imola-pace/runs" -Recurse -Filter summary.json).DirectoryName
& $python "$tools/evaluate.py" --server $dev --fixture "$work/imola/staging/Instances/Current" `
    --pace-run $pace --series 0 --holdout --count 1000 --workers 2 --output "$work/imola-duels"
py -3.11 "$tools/report.py" --duels "$work/imola-duels" --races "$work/imola-grids" `
    --output "$work/imola.md"
```

For a straight-line comparison, repeat staging with `-FullSpeedOnStraights` in a separate directory and use the same seeds. For the post-pass regression, use `ks_nordschleife/nordschleife`, `ks_nissan_gtr_gt3`, the default speed option and the same three-lap transfer command with `--pairs 2`. Inspect Classic seed `373340297` at 50% aggression. Slot 4 must stay on the road after completing its pass on Döttinger Höhe. The regression occurred around 19.05 km along the AI line on the second lap.

For a three-car conflict use the same GT-R event with `--pairs 30` and inspect Classic seed `652550944` at 50% aggression. Slot 7 must not start a pass of slot 2 across slot 3's established lane. Check for contact as well as a recovery on Döttinger Höhe.

For the barrier check use `ks_nordschleife/endurance` and `ks_porsche_911_gt3_r_2016`. Run the same 30 pairs with both speed settings. Inspect Classic seeds `558167425` and `201732681` at both aggression settings through Kesselchen. Around 13.86 km along the AI line an earlier pass left less room to the wall than the car needed to settle into its lane. Inspect for recoveries and subsequent contact with cars arriving from behind.

To replay the Imola pit exit, record the Z4 GT3 pace run with seed 31 and use `--holdout --series 18512 --count 1000`. In attack seed `1975471444` the challenger starts about 17 m behind. It must keep its tyres on the main road while braking behind the leader. A projected overlap used to push it into the gap before the pit lane joined the circuit. The planner now checks the gap remaining after the braking reaction before reserving extra lateral room on a missing lane. It still protects a car already alongside.

The pace reader uses NumPy from the training requirements. It expects Kunos v7 `fast_lane.ai` data and a zero start point. Both policies receive identical gaps, speeds, lateral positions, skills and opponents. Only the tested car changes policy in a rolling duel.

For the Porsche GT3 R on Nordschleife Endurance, check Classic seed `871338500` at 75% nominal Skill and maximum aggression in the same 30 pairs. Repeat with both speed settings. On Döttinger Höhe a passer waiting for room to accelerate matches the other car’s speed. The other car must avoid repeatedly braking in response. For a second example use seed `879044020`, zero aggression variance and individual Skill values `0.83, 0.73, 0.84, 0.73, 0.81, 0.83, 0.64, 0.85` in grid order.

### Shared-model comparison, 22 December 2026

The same v2 weights ran on 44 Kunos car and circuit combinations. Two sets of starts covered 50% and 100% aggression, each with 1,000 attack and 1,000 defence pairs per combination and aggression level. Each set also included 30 paired three-lap races per combination and aggression level, plus 20 extra pairs per level in the first MX-5 Cup set at Magione. The eight-car grids used Balanced physics at 60 Hz with full straight-line speed disabled.

| Measure | Classic | Learned |
| --- | ---: | ---: |
| Clean attacks out of 176,000 | 22,357 | 44,744 |
| Legal defences out of 176,000 | 95,669 | 96,849 |
| Clean passes in 5,320 races per policy | 16,367 | 35,440 |
| Vehicle incidents in those races | 1,540 | 163 |
| Recoveries in those races | 2 | 0 |
| Physics warnings in those races | 55 | 27 |

Learned recorded more clean passes in total on each of the 44 combinations. Only three met every simulation target in both sets. In a separate test of a 100% challenger against a 90% leader, the Learned Audi R8 LMS won 24 of 24 chases cleanly at Red Bull Ring GP. The Ferrari 488 GT3 won 12 of 24 there and 3 of 24 at Barcelona GP. Classic won 0, 0 and 8 respectively. These targets measure performance. They do not determine which events can use the model.

The Z4 GT3 at Imola completed 120 races per policy without recovery. Learned had no race contacts but missed the attack and defence targets. At Magione the MX-5 Cup passed the first set. In the second set at 50% aggression and 100% nominal Skill, Learned was 2.59% faster with overrides included. Without overrides the medians were 82.30 s for Classic and 82.15 s for Learned. Three MX-5 Cup races at Spa exceeded the 2 ms inference target, peaking at 2.362 ms. Replays matched the results at or below 0.285 ms. The original measurements count toward acceptance.

In a separate comparison across seven combinations, enabling full speed on straights changed incidents from 98 to 127 for Classic and from 42 to 27 for Learned across 420 paired starts per policy. Classic recorded 22 of the 29 extra incidents in grids with a 25% or 50% leader. All 140 pairs with automatic 100% Skill reproduced the same race results and physics. Neither policy needed a recovery with either setting.

### Initial shared-model simulation results, 18 December 2026

All eight combinations used the same v2 weights. At each aggression setting the comparison used 1,000 attack and 1,000 defence pairs against Classic, plus 30 paired eight-car races (50 for the MX-5 at Magione). The table shows the smaller attack gain across the two settings and total distinct vehicle incidents in the full races. Each target must pass at **both** settings.

| Car and layout | Attack gain | Incidents, Classic / Learned | Simulation result |
| --- | ---: | ---: | --- |
| MX-5 Cup at Magione | +12.8 pp | 122 / 1 | Pass |
| Z4 GT3 at Magione | +10.5 pp | 209 / 0 | Pass |
| Alfa Romeo 4C at Red Bull Ring GP | +15.2 pp | 146 / 21 | Pass |
| MX-5 Cup at Imola | +13.6 pp | 173 / 0 | Two fewer legal defences at maximum aggression |
| Z4 GT3 at Imola | −0.7 pp | 286 / 0 | Attack and defence below target |
| M3 E92 at Imola | +10.7 pp | 178 / 0 | Seven fewer legal defences at maximum aggression |
| R8 LMS at Red Bull Ring GP | +22.7 pp | 223 / 27 | Three extra suspension warnings at maximum aggression |
| M3 GT2 at Red Bull Ring National | −5.1 pp | 132 / 0 | Attack below target at maximum aggression |

The original four Imola grids fell from ten recoveries to zero, with 19 clean passes instead of 27. All 246 Learned Imola grids finished without a vehicle incident or recovery, with 30 suspension warnings. The offline worker also starts moving cars on the measured road surface. Spawning on the elevated spline had caused a repeatable rebound and recovery 0.4 seconds into an exercise.

The 4C won all four 100% versus 90% replays cleanly at Red Bull Ring GP. The Z4 reached every aggregate target at Magione but won none of those replays. With the MX-5 at Magione the revised planner scored 579 clean passes across 100 grids, down from 600 in 0.1.20.

A separate screen of 31 additional Kunos combinations found 121 Learned recoveries in the 62 eight-car races, all on Black Cat County. The same three cars also reset alone at full skill. All 31 combinations completed after correcting an invalid Mustang collider transform during physics preparation. Both policies use that correction.

## Score a frozen build

```powershell
py -3.11 "$tools/evaluate.py" --server $dev --fixture $fixture --output "$work/duels" `
    --holdout --count 1000 --workers 5
py -3.11 "$tools/races.py" --server $player --fixture $fixture --output "$work/races" `
    --holdout --pairs 30 --extra-shuffled 20 --workers 4
py -3.11 "$tools/report.py" --duels "$work/duels" --races "$work/races" --output "$work/results.md"
```

- A duel succeeds once at most. Each starting situation counts, including those where a driver never attacks. The challenger catches a slower Classic or starts in attacking range. The defender faces a faster Classic. Each pair uses the same initial conditions, seed and aggression.
- A clean pass requires a real order change, at least 2.5 m of lateral separation when within 4.5 m longitudinally and a lead of at least 16 m held for one second. Contact involving either driver, recovery, leaving the course or teleportation invalidates the move. Lapping a car earns no positional credit.
- A defence requires a challenge within 13 m, no order reversal and a clean hold. The gap must exceed 40 m or the battle must last at least 12 seconds with over 5 m in hand for the last second and the attacker gaining less than 0.5 m/s at the end. A closing attacker keeps the battle open, including its contact history. Previously, a timed hold could trigger a three-second pause in scoring just before a genuine pass. This affects simulation statistics for both models. It has no effect on car motion.
- Each physical vehicle pair counts once until it has gone over 500 ms without touching. Only a nonempty contact manifold within 1 cm counts. The older broad contact episode counter includes speculative physics callbacks, so compare both drivers with the new measure. The denominator is measured vehicle distance excluding jumps.
- The race recovery total includes both physics resets and field recoveries when the server moves a stuck car. Manual teleports invalidate a pass but do not count as a recovery.
- Keep the sample interval identical when comparing older telemetry. Replaying seeds 7 and 31 at both 75% and 100% skill with 100 ms samples reproduced all 32 per-car Classic result records and the legacy pass and contact counters from the 0.1.18 benchmark. The independent physical scorer runs every physics tick regardless of the output interval.
- Each aggression setting gets 30 pairs of eight-car, three-lap races. Nominal skill alternates between 75% and 100%. Grids rotate between ordinary fields, slowed leaders and individual skill overrides. Use `--extra-shuffled 20` to append 20 pairs with distinct per-car skills. Maximum aggression has zero variance. Timing is the sum of inference times across all evaluated cars in one decision frame. Report the worst race's 99th percentile.

## Magione validation for 0.1.20

**Why the faster car followed.** At normal aggression the original learned challenger committed left at 97.8 s, about 12 m behind. The leader was braking into a tight turn. At 99.9 s the lane narrowed and the challenger abandoned the pass. The three-second return allowance and three-second retry delay together prevented another attempt until about 105.9 s. The better exit opportunity had already passed. With the new approach check it committed at 102.9 s, drew level at 112.1 s and went on to win. The leader's skill, grip limits and cooldowns are unchanged.

**Why it only defended right.** In 71 recorded opportunities from development races the planner allowed left 64 times and right 58 times. Both were legal in 51. Relative to staying on line, the old median scores in those 51 cases were −5.09 for left and −0.01 for right. Replaying those identical inputs and masks changed the choices from 22 right defences, 28 holds and one attack to 31 left defences, 19 right defences and one attack.

On 1,264 separate rolling-start observations the line or defensive side matched the reflected choice in 1,084 cases, up from 174. This test mirrors the entire observation and legal sides. Magione still gives asymmetric opportunities. In 909 of 987 cases with both sides legal there was more room on the right. When there was more room on the left, the revised model chose left 42 times out of 78, up from zero. Ordinary line positioning is a separate action and still favours the right.

### Revised results

The same two-car grids at seeds 7 and 31, with the original 15% aggression spread, gave one clean pass and a 4.383 s win to the 100% challenger in each of the four races. There were no contacts, squeezes, recoveries or anomalies. The repeats at each setting gave identical results. Swapping the two sets of weights in the training worker also isolated the cause. Both networks passed with the revised planner and neither passed with the previous planner. Across nine nearby skill pairings at four fixed aggression levels, the faster car went from 14 wins and 13 clean passes to 36 wins and 36 clean passes.

The following comparison uses the same revised scorer for all three drivers. Each column covers 1,000 attack and 1,000 defence starts against Classic, then 50 three-lap races of eight cars using the indicated policy. Each cell gives **normal / maximum aggression**. The 50 grids include 37 distinct skill configurations.

| Measure | Classic | Previous Learned | Revised Learned |
| --- | ---: | ---: | ---: |
| Clean attacks | 26.2% / 30.0% | 42.5% / 42.2% | 43.1% / 42.0% |
| Legal defences | 52.8% / 54.7% | 56.5% / 57.2% | 56.9% / 57.2% |
| Duel incidents | 93 / 67 | 28 / 32 | 20 / 24 |
| Full-race clean passes | 124 / 236 | 217 / 341 | 297 / 303 |
| Full-race physical incidents | 64 / 58 | 0 / 0 | 1 / 0 |
| Full-race squeeze flags | 73 / 187 | 79 / 32 | 9 / 11 |
| Explicit left defences | — | 0 / 0 | 46 / 45 |
| Explicit right defences | — | 33 / 53 | 33 / 26 |

All simulation targets against Classic passed at both aggression settings. The median best laps were within 1.4% of Classic at both skill levels with and without overrides. The worst eight-car p99 was 0.405 ms. No race had a recovery or anomaly. Rerunning the comparison under the original scoring rules also passed all targets. With that scorer, previous and revised Learned had 199 and 251 clean passes at normal aggression and 305 and 285 at maximum.

**Regressions to watch.** At maximum aggression, three repeats with a 25% leader and seven 100% cars accounted for 29 of the 38 lost passes. All seven faster cars still overtook the leader each time. There were fewer exchanges among them. At normal aggression, two cars touched at 32.23 s in the 75% field with a 25% leader (seed `652550944`). The legacy episode rate at normal aggression rose from 11.15 to 16.15 per 100 vehicle-km. Both counters need monitoring.

In 60 additional grids with new skills, clean passes changed from 97 to 123 at normal aggression and 154 to 135 at maximum. Physical incidents fell from four to zero. In 2,000 additional rolling starts, clean attacks fell from 448 to 439 of 1,000 and legal holds rose from 547 to 550 of 1,000. Against an earlier network, clean attacks fell from 139 to 130 of 300 and legal holds rose from 183 to 195 of 300. Both cars use their build's safeguards in that last test.

**Offline stress checks.** Across 400 late returns to the racing line, contacts fell from 37 to eight. All 56 stationary or delayed grid starts stayed contact-free. Replaying two recorded cars and six bots with 0–150 ms delay across four seeds reduced total incidents from 40 to 22. All 22 involved a recorded car, at 100 or 150 ms delay. In ten timed STOP/GO disruptions, each version needed six field recoveries. The revision added one contact between moving cars and eliminated one stuck warning. These runs are outside the acceptance comparison. Two moving human clients are still required for live validation.

## Original model results

The following measurements and client tests cover the original v1 policy. Its right-only defences and missed 90% leader passes motivated the revision. Keep these records separate from results for the current model.

The development build used a Ryzen 7 9800X3D. A six-million-step Maskable PPO run used eight CPU workers, seed `81289`, and the default settings in `train.py`. The chosen checkpoint was `snapshot-03700000.bin`, with SHA-256 `654b583bebd78605418b48bd013db6f6435db8de54fa37dd130a3e09eef198c2`. The run reached one million steps in 175.73 seconds and six million in 1,166.55 seconds with other tests running. At 3.7 million steps, 2,012,924 frames had a choice of actions. That checkpoint had seen the full curriculum including earlier opponents, self-play, starts and three-lap races.

The release simulator ran 30 paired eight-car races at each aggression, followed by 20 more pairs with shuffled individual skills. Some identical-skill fields produced identical lap times across seeds. The combined sample included 37 distinct skill configurations per aggression. All 200 three-lap races completed. Each held-out duel row covers 1,000 pairs against Classic, counting each assigned scenario once. The figures below show Classic followed by Learned.

| Measure | Normal aggression | Maximum aggression |
| --- | ---: | ---: |
| Clean attack success | 25.2% → 41.4% | 28.2% → 40.9% |
| Legal defence success | 56.5% → 58.1% | 59.0% → 60.6% |
| Physical incidents in duels | 93 → 28 | 67 → 32 |
| Full-race clean passes | 111 → 199 | 214 → 305 |
| Full-race holds per challenge | 86.30% → 85.04% | 76.18% → 82.48% |
| Full-race squeeze flags | 67 → 75 | 173 → 32 |
| Physical incidents per 100 vehicle-km | 2.163 → 0 | 1.960 → 0 |
| Mean legacy contact episodes per 100 vehicle-km | 15.669 → 11.152 | 13.227 → 18.139 |
| Median best lap at 75% nominal skill | 88.475 → 88.500 s | 87.891 → 88.317 s |
| Median best lap at 100% nominal skill | 84.150 → 83.500 s | 82.984 → 83.700 s |
| Median best lap at 75% without overrides | 88.100 → 88.150 s | 87.450 → 87.725 s |
| Median best lap at 100% without overrides | 82.200 → 83.025 s | 82.200 → 83.400 s |
| Full-race recoveries and anomalies | 0 → 0 | 0 → 0 |
| Worst Learned grid p99 | 0.327 ms | 0.321 ms |

All simulation targets also passed on the first 30 pairs alone. Two earlier runs of the same 200 races had the same driving results, with worst grid p99 timings of 0.387 and 0.476 ms. Across a separate 150 attack and 150 defence pairs per aggression against an unseen GPU-trained rival, Learned recorded 136 clean attacks and 183 successful defences versus 85 and 177 for Classic. The zero above refers only to physical incidents in the eight-car Learned fields.

The defence target uses the same challenger for both drivers. In a full race the attackers also change, so the number and difficulty of challenges can change. At normal aggression, Learned held a smaller share and produced more squeeze flags. A flag means a leader moved towards the attacker while the cars were closer than the required lateral separation. At maximum aggression, the legacy episode rate rose even as physical incidents fell. It includes speculative contacts and uses the legacy distance estimate. Review close approaches in the client replays.

The largest gains came in mixed fields. Across both aggression settings, clean passes went from 309 to 464 in the 80 pairs with skill overrides and from 16 to 40 in the 20 pairs without them. Against a Classic leader within 15 skill points, Learned won 104 of 323 attacks at normal aggression and 102 at maximum, compared with 76 and 75 for Classic. Those smaller gains of 8.7 and 8.4 percentage points fell short of the aggregate target for this subgroup.

### What learning added

Two additional drivers ran the same held-out duels with the tactical filters and speed limits unchanged. One always chose the normal line when it had a choice. The developer script took the first legal attack, then the first legal defence, otherwise the normal line. The trained actor completed 89 more clean attacks than the script across 2,000 starts, with 3,180 commitments versus 5,055. The script produced fewer boundary excursions. The trained actor and script had similar contact totals.

| Policy | Clean attacks | Legal defences | Physical incidents | Cases outside the course |
| --- | ---: | ---: | ---: | ---: |
| Classic | 252 / 282 | 565 / 590 | 93 / 67 | 45 / 34 |
| Hold line | 5 / 6 | 574 / 597 | 16 / 21 | 5 / 9 |
| Script | 372 / 362 | 571 / 594 | 28 / 31 | 17 / 27 |
| Learned | 414 / 409 | 581 / 606 | 28 / 32 | 37 / 44 |

Each cell gives normal then maximum aggression. Attack and defence each have 1,000 cases per setting. The last two columns combine both exercises. A boundary case means the evaluated car recorded over 1 m of course boundary error at least once. The normal-line diagnostic used a zero-weight actor whose first legal score always wins. To reproduce the script comparison add `--drivers classic script embedded` to the held-out duel command and use a separate output directory. Supply the two-policy output to `report.py`.

### Limits and control checks

- At seeds 7 and 31 with a four-car grid and a 25% leader, both drivers scored one clean pass per race. Each Classic run had one physical contact incident, each Learned run had zero. The older reservation counter missed the position exchange in Classic.
- The policy chose both attack sides and mainly defended by holding its line. All 86 explicit defensive moves and all uncommitted positioning moves in the combined race sample went to the right. The model chose earlier braking only when yielding. The regular controller still applies braking limits to every manoeuvre.
- With both opponents using Learned, the packaged 90% leader versus 100% challenger test produced several attempts but no clean pass at seeds 7 and 31 at either aggression slider setting. Do not promise a pass whenever the trailing car has higher skill.
- STOP holds the current pose until released, including when issued before suspension has settled on the grid. Bots keep turning room behind a blocked lane. In ten separate paired stress tests, a test harness held slot 0 for 67–103 seconds at different points on the circuit, then released it. Classic recorded 21 completed stopped-obstacle passes, 257 distinct contacts, 31 field recoveries and 20 anomalies. Learned recorded 51 completed stopped-obstacle passes, no contacts, six field recoveries and one stuck warning. These are forced disruptions, excluded from the race benchmark. The stopped-obstacle counter includes only committed manoeuvres and uses different criteria from clean passes.
- In a separate test, the packaged server accepted STOP, GO, teleport to P1, manual control and release. The 95-second stop caused four field recoveries, a stuck warning and one physical contact. A second contact occurred 0.47 s after TELEPORT P1 placed a stationary bot about 12 m ahead of the leader. Manual teleports and field recoveries cannot earn clean pass credit.
- On the grid, a Learned bot can leave the straight launch path early once it has reserved a clear lane around a stationary player. In an offline test of 56 launches against stationary or delayed player trajectories, none had a physical contact. In six cases two parked cars blocked both lanes and the bots waited. This test isolated driving decisions from the server's automatic deadlock recovery.
- A separate offline diagnostic replayed two recorded trajectories as moving obstacles against six bots. It used 20 Hz updates with 0–150 ms delay and runs with and without lateral changes. Across eight 120-second cases per policy there were 26 physical incidents with Classic and 10 with Learned. Incidents involving the replay cars fell from 11 to 10. Recorded cars cannot react to the bots. This diagnostic cannot establish multiplayer safety.

### One-client live checks

In an early build, a real Assetto Corsa client replaced an Auto bot while the six fixed bots kept racing. A later three-lap run with a stationary client exposed two field recoveries behind that car. This prompted the grid launch change above.

Two live runs of the revised server used one stationary client, one empty human slot and six fixed bots on localhost. Both recorded two completed passes around the stationary car. There was no fallback to Classic and no physical contact or recovery through the racing portion of either test.

- In the first run the host reached 100% CPU usage. The server reported delays up to 29.072 s. The test's 400-second limit expired during lap three, so this run does not establish race completion.
- In the repeat, all six bots exceeded 25 km/h after 14.76 s. The client stayed connected and active across all 1,681 racing snapshots. The bots completed 18 laps, with the first and last finishers at 266.56 s and 292.27 s from the first racing snapshot. The server reported a 1.74 s delay during countdown and a 1.80 s delay during racing. Three seconds after the client disconnected and the server received the shutdown request, the server logged an off-track recovery for bot 4. All six had finished 14 seconds before this recovery.

**Two-client acceptance is pending.** These tests establish that the revised launch can clear a parked car. Smoothness, latency and racecraft against two moving players still need live testing.

## Two-client LAN check

1. Set two human slots and six fixed MX-5 Cup bots. Choose the private LAN address. Use three laps and identical settings for Classic and Learned. Check that the selected driver appears in the server log.
2. Connect two separate Assetto Corsa installations through Content Manager. Confirm all eight cars appear, launch together and agree on timing. Run a slower leader, inside and outside challenges and side-by-side corner entries. Have the other driver abort, change line once before braking and rejoin safely.
3. Review both replays for space left, late blocks, weaving, hesitation, stutter, corrections and contact. Record client ping and compare the server's classification, finish, DNF handling and return to practice. Check STOP and resume, manual takeover and a separate Auto-slot replacement.
4. Keep broader car and track support on hold until the simulation targets and the two-client review pass.

After starting the live server, run the optional read-only recorder from the repository root in PowerShell 7. Adjust the instance path to match the staged event.

```powershell
& ./tools/racecraft/Record-LanRace.ps1 -Instance "$launcher/Data/Instances/Current" -Seconds 900
```

The recorder writes anonymous motion samples and `coverage.json` under `.artifacts/racecraft/live-*`. It counts snapshots with both drivers active, all eight cars moving above 25 km/h and the maximum number of finishers. The largest snapshot gap measures the host's reporting cadence. Record network latency separately on each client. Review the current server log for the selected policy and any fallback.
