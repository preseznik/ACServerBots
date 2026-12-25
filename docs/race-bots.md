# LAN race bots

This fork adds an experimental `Race` behavior beside AssettoServer's existing `Traffic` AI. It does not expose Assetto Corsa's offline AI session. The standalone server owns one dynamic rigid body per bot slot and sends it through AssettoServer's normal car position protocol, so unmodified Assetto Corsa clients can join through Content Manager.

The fork is based on upstream commit `6ce86addc1b1c70caf018a7b39f6d7bc9aa9493f`. The Git remote named `upstream` points to `https://github.com/compujuckel/AssettoServer.git`. AssettoServer and this modification remain AGPL-3.0; anyone receiving or interacting with a hosted modified build must be offered the corresponding modified source and build instructions.

## Behavior and limits

`AiParams.Behavior` defaults to `Traffic`, leaving existing configurations unchanged. `Race` mode:

- freezes the starting roster when the server enters the race session;
- keeps `AI=fixed` as bots and `AI=none` as human-only slots;
- can optionally expose only active, unfinished `AI=auto` bots for replacement by players joining during a race;
- creates exactly one bot state per frozen bot slot and places each participant on its track-defined `AC_START_n` transform in the session's actual grid order;
- extracts the selected track's physical KN5 triangle meshes, retains only the bank-aware road layer connected to the selected `fast_lane.ai`, and prepares each car from its real `collider.kn5`, standard `WHEEL_LF/RF/LR/RR` transforms, and authoritative `tyres.ini` data;
- holds dynamic bodies stationary until the server start time, then advances a shared BEPU rigid-body world with gravity, four-corner raycast suspension, pitch/roll, validated barrier contact, and bot-to-bot collision response;
- reaches lane and avoidance targets with a wheelbase-aware steering controller: engine and brake force remains on the chassis' forward axis, yaw is limited by available tyre grip, and no direct sideways propulsion is applied;
- applies bounded attitude control and speed-dependent downforce to resist rollover and crest launches without bypassing rigid-body contacts; propulsion is cut when a car is no longer safely upright;
- resets a bot to its current spline target after one second continuously overturned or materially off track, preserving its lap state while excluding the teleport from progress accounting;
- represents connected humans as solver kinematic bodies, so bots physically react to their reported position and collider;
- offers `Efficient`, `Balanced`, and `High` solver fidelity without reducing collision geometry;
- selects a vehicle profile by car model and uses its mass, power, top speed, reported 0–100 time, braking, grip, tyre diameter, RPM range, and gear count;
- uses `fast_lane.ai` radius and side-width fields for corner speed, following, proactive committed passes around AI or human cars, AI obstacle avoidance, and collision recovery. Human cars within the route corridor use the same track-relative ordering as bots through bends. Nearby cars that cannot be projected onto the route use direct world-space sensing;
- assigns deterministic per-slot base-line and pace variation, then adds continuous distance-based line drift so the field does not collapse onto one spline trace;
- lets any unobstructed bot commit a smooth steering-limited pass around a slower or stopped human or bot, continuously maintains the selected side relative to that opponent, and gives only the separated passer bounded route-speed headroom;
- reserves the chosen pass corridor against cars ahead and behind, rejects a reciprocal counter-pass while that pair is still side by side, waits for measured physical separation before accelerating, and requires 16 metres of longitudinal clearance before returning to line; a pair-specific cooldown prevents immediate pass/re-pass oscillation without blocking either bot from racing other opponents;
- accepts a bot lap only after at least 85% forward travel around a closed spline and a forward start-line wrap;
- publishes bot laps in the normal classification packet and includes bot identities in final results;
- marks a disconnected racing human DNF and does not replace that driver until the next practice session.

With `AllowMidRaceBotTakeover: true`, a successful handshake atomically despawns the selected bot before assigning its slot to the player. The bot is removed from the classification and the player starts with a fresh result from the normal online spawn path. Standard clients cannot inherit the bot's moving physics state, so this is a pit-lane entry rather than a seamless moving-car takeover. A player that disconnects is still a DNF and does not turn back into a bot during that race. The exception is a car reserved by `GUID` when `DriverSwapGraceSeconds` (top level of `extra_cfg.yml`, default 0) is above zero: the car keeps its running result for that many seconds, and a driver listed in its `GUID` who joins in that time continues with the car's laps and time (a driver change). If nobody listed rejoins, the car is classified DNF. `AI=fixed` and `AI=none` slots are never offered as ordinary mid-race takeover slots.

`JoinSlotSelection` controls which eligible `AI=auto` slot is claimed when several slots use the player's selected car model. `First` uses the lowest configured `CAR_n`, `Last` uses the highest, and `Random` chooses independently for each connection. The default is `First`. Occupied and ineligible slots are skipped, `AI=fixed` slots remain protected, GUID-reserved slots retain priority, and an explicit CSP `SLOT_INDEX` request still wins. Before a race starts, this controls the player's grid position. During a race, it selects the active bot being replaced at that bot's current position; it does not teleport a joining player back to the starting grid.

With `RestartSessionOnFirstHumanConnect: true`, the first human joining an otherwise bot-filled server restarts the current session after initial client synchronization. In a race this produces a fresh grid, countdown, lap state, and classification. Additional humans do not restart it. The behavior re-arms after the last human disconnects, so a later first human does not inherit an unattended bot session. If multiple clients connect together, the restart waits until all currently connected clients have sent their first update.

Road geometry is no longer treated as a single centre-height approximation. A cached, lightweight preflight first rejects unreadable, truncated, open, or unsupported race splines and missing physical `MODEL_*` references before starting physics preparation. Physics preparation rasterizes the selected `fast_lane.ai` into a bank-aware height corridor, then rejects physical triangles from other decks, undersides, adjacent roads, and steep wall-like surfaces. Preparation reports source/selected triangle counts and centerline coverage and fails closed below 70 percent coverage. AC grid transforms are grounded on that route surface first; if an authored transform misses a triangle edge, its position may snap at most 6 metres to the selected route or 3 metres to a same-height layout fallback while preserving its heading. Preparation reports the snap count and maximum distance. A legal staggered grid column outside the retained triangle samples may otherwise use the selected layout's physical road only when it is within 1.5 metres below `AC_START_n`. A fallback slot contributes only a direction-limited, height-bounded launch apron to the final runtime collider, and preparation validates the exact saved triangles under a representative four-wheel footprint through the first 25 metres. This supports stock layouts such as Vallelunga Classic without importing the layout's complete raw road mesh or allowing a missing upper deck to snap to unrelated road geometry below it. Single-level layouts keep their route-matched KN5 road and nearby wall-like barrier faces. If the selected corridor contains materially separated physical decks, preparation projects the spline centreline back onto the matching physical road deck before building its continuous banked suspension ribbon, then suppresses the ambiguous raw barrier mesh; lane bounds and recovery remain active, while car-to-car and human-to-bot contacts are unchanged. The projected route is also serialized as a surface atlas. Physical wheel raycasts remain authoritative, but the atlas selects the expected nearby deck, rejects hits over 1.5 metres from it, and bridges at most 200 ms of contact loss after an established physical contact. It never fabricates first contact or reaches beyond the authored lane plus a two-metre edge margin. The height correction is smoothed without replacing the spline's authored bank normal. A one-metre non-raceable suspension shoulder sits outside the authored lane bounds so a wheel cannot fall through an artificial ribbon edge during a bounded correction; AI planning never treats that shoulder as passing room. This prevents multilevel mod tracks from feeding duplicate floors or invisible collision walls into the chassis solver without making the car follow an inaccurate spline height. Each bot keeps one dynamic chassis and raycasts the prepared support road below every installed wheel transform. Independent spring and damper impulses are applied at those four contact points, with compression and extension bounded from the actual front/rear radii in `tyres.ini`. The launcher reads unpacked `data` first and otherwise decodes only `tyres.ini` and `car.ini` from `data.acd` in memory; installed files are never extracted or modified. The network reference height compensates for AC's client-side `GRAPHICS_OFFSET` and the difference between visual wheel-node height and actual tyre radius; this changes only the transmitted render reference, not the physical chassis. Sampling across each tyre is selected by fidelity, while a slope-aware residual filter rejects one-frame triangle-edge steps. The chassis does not collide directly with drivable triangle soup, so KN5 seams cannot launch it. Network position comes directly from the resulting chassis pose and the per-model AC reference height—there is no per-tick vertical snap or road clamp. Recovery relocation is reserved for a non-driveable roll attitude, implausible excess vertical velocity, material off-course state, or a chassis that has lost wheel support below the physical road. Attitude is measured relative to the sampled bank normal rather than world-up, so ordinary banking does not look overturned. A cooldown prevents a malformed surface from causing a teleport loop, while a deeply unsupported chassis or complete inversion can bypass that cooldown before falling through the world. A recovery scans forward and laterally for a target supported by the final runtime collider, projects the requested heading onto that road plane, and aligns the chassis with its bank normal; if no supported target exists yet, it waits instead of reusing the falling car's current height. Fidelity changes solver iterations, substeps, threading, chassis CCD, and tyre ray sample count without changing the suspension tune. This is still not the proprietary Kunos vehicle simulation. Longitudinal and lateral tyre forces are supplied by the race controller from installed car metadata; the server does not reproduce Kunos tyre slip curves, detailed aero, damage, pit strategy, weather adaptation, or offline AI behavior. Connected humans remain authoritative on their clients and therefore act as kinematic obstacles in the server world: bots receive contact response, but the server cannot apply the equal collision impulse back into an unmodified human client. Mixed models are supported, but control-profile quality depends on installed car metadata.

All bots are released on the same race-start tick. A shared half-second launch window prevents stationary grid rows from creating a one-car-at-a-time start. Each bot follows the position and forward heading of its authored grid transform for at least 25 metres before steering towards the spline. It then blends the path heading into the track course over at least another 40 metres. At every skill level the steering preview blends from the straight grid heading to the spline ahead so the bot can see the first bend even while its lane change is blocked. Lateral movement toward its independent racing line uses half the normal line-change rate and waits whenever another participant occupies the nearby target corridor. Pass commitments remain disabled until both transitions are complete.

When a grid row starts merging, both drivers check the actual distance between nearby cars. The distance measured along the racing line can overstate the available room during that transition.

Classic checks the road under the outside tyre and across the passing lane as a moving pass develops. If the lane narrows, it tries a smaller offset on the same side and checks the path back before moving over. It keeps checking during the brief hold after a completed pass. If a failed pass leaves two bots alongside each other, the trailing car slows to make room to rejoin.

Once moving, a bot changes lane by looking ahead toward the requested line, applying rate-limited steering, and rotating its velocity through bounded lateral grip. The controller derives wheelbase from the installed car's four wheel transforms and reports its steering command through the normal AC steering fields, so clients can animate front-wheel steering. This is a bounded nonholonomic controller rather than Kunos tyre physics: it prevents commanded crabwalking, but real-client visual motion and wheel-animation direction remain part of LAN acceptance.

Nearby bots and human cars with a valid route projection share the spline-relative lane frame. Direct world-space sensing is the fallback for human positions outside the projection corridor. A bot follows a slower competitor until it finds a safe passing route. A stationary lead car is planned around from at least 30 metres and cannot trap the field at the normal following gap, including while a bot is still completing its gradual post-grid merge. The planner samples the narrowest usable corridor ahead, derives clearance from both prepared car colliders, and shortens rear-lane reservation for a stationary queue so the next racer can escape. Only the first stopped car in a queue is treated as the root obstacle, and the passing car itself is excluded from occupancy checks. Moving passes use both car widths and a safety margin, with a minimum lateral separation of 2.5 metres. The planner reserves an extra 0.65 metres for a human opponent. It checks clearance within 30 metres and requires at least 2.75 metres of lateral separation for 350 ms before accelerating past a moving car. Losing clearance cancels that permission. Stopped-obstacle passes use the actual collider-width clearance plus a smaller bounded margin, allowing legal moves on narrow tracks without making wide cars overlap. The car steers through the lane change.

Passing-lane tracking is deliberately separate from off-course protection. The drive limiter receives only the physical chassis overrun beyond the current spline corridor; distance from the racing line or from a newly selected passing lane cannot cut throttle. A committed lane command is also held within a speed-bounded 1.25-to-2.25-metre lead of the chassis, so a rapid planner update cannot run away from the car, remove its drive, and freeze the lane transition. Emergency overlap braking retains a bounded crawl target instead of commanding a permanent zero-speed queue.

Crossing the physical lane-centre corridor applies a progressive off-road response immediately. At two metres of overrun the automatic target-speed scale reaches 45 percent and planar rolling resistance reaches 3 m/s². The steering target is clamped farther inside the authored road widths and uses a shorter intercept until the chassis returns, while at least 35 percent drive authority is retained so a car in grass or sand does not become a permanent stopped obstacle. This uses `fast_lane.ai` road widths as the portable pavement boundary because the prepared collision asset does not retain KN5 material names; it does not claim per-material Kunos grass, gravel, or sand fidelity. Network steering telemetry reverses the rigid-body positive-yaw sign to match AC's visual wheel convention.

A stopped obstruction activates predictive corridor planning. The bot evaluates several legal centres on both sides over a 2.5-to-4-second horizon, predicts the longitudinal and lateral paths of every nearby bot and human, and rejects any candidate that overlaps a collider envelope. The planner excludes overlapping reservations and scores the remaining candidates for interaction risk and steering distance. Before commitment, five points along the selected path must also have a prepared physical road surface within 0.75 metres of the authored spline height. A bot with fewer than two grounded wheels, more than 1.25 metres of surface-height error, or an active recovery cooldown is excluded from obstacle, pass, and reservation planning. The bot cancels a pass against such a car immediately. Explicitly STOP-controlled cars remain valid grounded obstacles and receive the extended lookahead.

Stopped queues coordinate their escape routes rather than letting every follower independently choose the same gap. At most one bot per side reserves an overlapping stopped cluster, reciprocal stopped-pass targets are rejected, and unreserved followers retain a bounded 2.5 m/s crawl instead of commanding zero speed. A blocked passer may replan or reverse only twice before abandoning that route and observing a cooldown. As a final on-track safeguard, if at least four automatic bots and 75 percent of the active automatic field remain below 0.75 m/s for six seconds, the foremost unblocked recovery candidate is moved to the first clear spline point 18 to 60 metres ahead. Only one candidate is recovered per cooldown. Countdown holding, Race Control pause, finished/DNF participants, human cars, manual takeover, and explicit STOP commands are excluded from this watchdog.

Local contact knots do not always stop enough cars to trigger the field watchdog. An automatic bot that remains below 0.25 m/s for eight seconds is therefore moved to the next clear route point, with recoveries spaced out so a whole pack cannot teleport at once. Race yielding also retains a bounded crawl speed instead of preserving a near-zero speed captured when a pass began in contact. Explicit STOP and manual takeover remain authoritative and are never overridden.

The planner works backwards from the bends ahead. It uses the tighter inside radius while the car is off line and reduces braking as cornering consumes grip. Skill scales the complete approach and corner speed profile so a slower driver also brakes earlier. Automatic steering uses the same lateral grip allowance at every skill level. A 95% corner-speed limit leaves about 10% of lateral grip in reserve. The controller also limits acceleration and braking to the longitudinal force available while turning. Spline progress corrects for shorter inside and longer outside paths in proportion to actual forward travel.

Bots reduce line variation through demanding bends. Before committing to a moving pass they check track width, upcoming curvature and grip. They also check 12 points along the outer edge of the proposed lane for physical road support. If the corridor narrows or a bend needs more grip, the bot abandons the pass and checks that there is room to merge. Recovery clears the active pass and targets the racing line. The suspension damper uses the measured height change between wheel samples to handle kerbs spanning multiple road triangles per step.

Classic checks for slower traffic on the racing line before rejoining after a pass. If two bots try to pass the same car, the second also checks the physical gap to the first. A following bot leaves room for an aborted pass and starts braking earlier when the car ahead is already braking close behind another bot.

## Configuration

The optional [Learned Racecraft driver](learned-racecraft.md) uses `AiParams.Race.DriverModel: LearnedRacecraft`. Set `DriverModel` to `Classic` or omit it to keep the default. The choice applies to all race bots at the next event start. Both drivers accept the same cars, tracks, grid sizes, physics settings and update rates. If the model fails to load or produces an invalid decision, the server logs the reason and switches to Classic.

When `RequiredRacePlayers` holds a race start or restart, the server sends the ready and required driver counts through CSP client messages. The in-game driving HUD shows **Waiting for drivers (1/2)** for one ready driver out of two and clears the notice when the gate releases. This display needs `EnableClientMessages`, which Race Control enables for its racing presets.

Race Control also supports `Spectator` grid entries. They render as `SPECTATOR_MODE=1` with `AI=none`, remain available as CSP camera-only network slots, and are excluded from bot simulation, physical grid capacity, timing, classification, DNF handling, and race-over checks. Spectator rows are always staged after racing rows so they cannot displace a valid `AC_START_n` position.

```yaml
NetworkBindAddress: 192.168.1.10
UseSteamAuth: false
EnableUPnP: false
EnableAi: true
AiParams:
  Behavior: Race
  AutoAssignTrafficCars: false
  HideAiCars: false
  NamePrefix: Bot
  UseParodyNames: false
  MaxSpeedKph: 160
  Race:
    DriverModel: Classic
    FullSpeedOnStraights: false
    Difficulty: 0.75
    Aggression: 0.50
    StartSplinePointId: 0
    UpdateHz: 60
    Physics:
      Fidelity: Balanced
      AssetFile: race-physics.bin
      Friction: 1.15
    AllowMidRaceBotTakeover: true
    JoinSlotSelection: First
    RestartSessionOnFirstHumanConnect: true
    VehicleProfiles:
      - Model: bmw_m3_e30
        Source: ui_car.json
        MassKg: 1200
        PowerKw: 177.5
        TopSpeedKph: 248
        ZeroToHundredSeconds: 7.4
        MaxBrakeDeceleration: 8.5
        LateralGripG: 1
        TyreDiameterMeters: 0.65
        EngineIdleRpm: 900
        EngineMaxRpm: 7250
        GearCount: 6
```

`Difficulty` and `Aggression` must be in `0..1`, the update rate must be `10..120`, the start point must belong to a closed usable spline, and the prepared asset must contain enough contiguous `AC_START_0..n` transforms for the roster. Physical-road preparation only switches to a synthetic spline ribbon after sustained multilevel evidence; a local overlap is not sufficient. Every final grid pose and its launch footprint are validated against the collider actually written to disk, with a bounded layout-mesh support apron added where needed. `Fidelity` selects solver iterations, substeps, worker threads, and continuous collision detection: `Efficient` is the lowest CPU setting, `Balanced` is the default, and `High` enables swept continuous collision detection with the strongest solver. All levels use the same exact track triangles and car colliders. Vehicle profile models must be unique and their physical inputs are bounded during configuration validation. Race mode also requires visible AI and a private or VPN overlay (`100.64.0.0/10`, e.g. Tailscale) IPv4 listener. Dynamic hourly traffic density cannot be combined with race mode. Mid-race takeover and first-human restart are disabled by default in generic configuration; the CM LAN stager enables both when bots are active. Takeover additionally requires `RACE IS_OPEN=1` and at least one `AI=auto` slot.

Use 60 Hz for normal racing. Below 30 Hz the server takes extra physics steps inside each update to keep the suspension stable, so reducing the update rate further saves less CPU. The driver still receives the configured update rate. On closed circuits the braking preview also checks for a sharp crest after a steep climb.

Set `AiParams.Race.FullSpeedOnStraights` to `true` to remove the Skill multiplier from the straight-line speed ceiling for Classic and Learned race bots. This option defaults to `false`. The cornering and braking calculation still uses each driver’s resolved Skill, including changes made during a race. Explicit speed variation, vehicle limits, obstacle avoidance, STOP and manual control still apply.

When staging a race, Race Control reads each car’s idle RPM, limiter and forward gears from unpacked data or `data.acd`. It computes `GearRpmPerKph` from the gear ratios, final drive and driven tyre radius. `UpshiftRpm` uses `ai.ini` → `[GEARS] UP`, then `drivetrain.ini` → `[AUTO_SHIFTER] UP`, then the limiter. Shifts never exceed the limiter. A 5% downshift margin prevents repeated shifts near a threshold. Older profiles and cars without complete ratios retain evenly spaced gear estimates. Gear and RPM telemetry do not control acceleration or the race pace target.

At a standing race start, both drivers build revs over the last three seconds of the countdown and hold them through lights out. The estimated launch target varies by driver from 54% to 58% of the way from idle to the upshift point, or to the limiter if no shift point is available. Revs dip as the clutch takes load, then follow road speed once first gear catches up. Blocked bots gradually release the throttle. STOP, manual takeover and recovery cancel launch revs.

Race Control reads `tyres.ini` from unpacked data or `data.acd`. For the default compound it uses the lower of the front and rear `DY_REF` values for lateral grip and the lower `DX_REF` times gravity for braking, capped at 20 m/s². Missing or implausible references fall back independently to 1.0 G and 8.5 m/s². These are calibration estimates. When UI weight is missing, a valid `[BASIC] TOTALMASS` in `car.ini` supplies mass. If the UI omits top speed, gearing, the rev limiter and driven tyre radius supply `TopSpeedKph` when available. Older profiles with `FullPaceTopSpeedKph` use that ceiling at all skills.

`DifficultyVariancePercent` and `AggressionVariancePercent` accept 0 to 100. Race mode resolves stable values around the field settings and clamps them to 0 through 1. Near 100% Skill, positive variation scales to the remaining range so faster drivers still improve when Skill increases. Entry-list keys `AI_DIFFICULTY` and `AI_AGGRESSION` override each setting independently. Omit a key or set it to -1 to inherit the field setting. Explicit Skill 1 bypasses skill variance and any manually configured `AiParams.MaxSpeedVariationPercent`. Race Control sets this extra variation to zero for all generated race grids.

## Build and stage

Prerequisite: a .NET 9 or newer SDK. The repository pins the upstream target framework and publishes a self-contained Win64 executable.

```powershell
$env:DOTNET_ROLL_FORWARD = 'Major'
dotnet test AssettoServer.slnx --configuration Release
dotnet publish AssettoServer\AssettoServer.csproj --configuration Release --runtime win-x64 --self-contained true
```

### Accelerated bot-only simulation

`--simulate-race` runs the configured bot race without TCP, UDP, HTTP, Steam, lobby, or UPnP listeners. A manual server clock advances at the configured race `UpdateHz`; the fixed physics step is unchanged. Use `--simulation-max-minutes N` for a virtual-time limit or `--simulation-max-laps N` to stop when the leading active bot reaches that lap count. By default the update loop executes as quickly as the CPU permits. `--simulation-time-scale 10` instead applies a wall-clock target from 1x to 100x, sleeping between fixed ticks when the machine is ahead; the achieved factor can be lower when physics cannot keep up. Race Control can update this target during a run through its private command directory. The pacing clock rebases at each change instead of trying to recover the prior run-wide average. Simulation mode disables the parallel Bepu dispatcher and seeds each bot's bounded line and pace personality, so a track/seed/configuration combination is reproducible while a different seed produces a different race. It does not increase vehicle speed or deliberately script crashes.

Each run writes `events.jsonl`, `samples.jsonl`, and `summary.json`. Samples include a session generation plus each bot's lap, spline point, position, velocity, requested and effective target speed, physical corridor overrun, course-drive scale, line offset, obstacle distance, steering, slip, road-height error, suspension compression, grounded-wheel count, raw-surface discontinuity count, actual upward speed, slope-relative excess upward speed, upright state, recoveries, pass state, and pass counters. Session changes snapshot the completed race before statistics are cleared, so a later practice session cannot overwrite race classification with zeroes. Accepted STOP/GO commands are preserved as explicit stopped-obstacle episodes with the stopped slot, duration, committed and completed passes, and contact manifolds. Aggregate counters remain cumulative across session restarts. Summary schema 4 records classification, run-wide physics maxima, contacts, anomalies, simulated/wall duration, target and achieved real-time factors, travelled vehicle-kilometres, and recoveries, contact episodes, and full stops per 100 vehicle-kilometres both per car and across the field. These normalized rates make dense and sparse grids and short and long circuits directly comparable.

When launched by Race Control, the accelerated run also publishes a wall-clock-throttled live snapshot for the `LIVE RACE` viewport. The snapshot contains complete vehicle position, orientation, forward vector, velocity, and track elevation. This does not slow or alter fixed-step simulation; the display samples authoritative state while the simulation continues as fast as the CPU permits.

Race Control may temporarily stop, relocate, or manually drive an active server bot through its private per-instance command directory. Manual steering and longitudinal input feed the same bounded rigid-body controller used by AI, while AI planning continues in the background for a clean hand-back. A 750 ms stale-input timeout brakes the car. These administrative controls are not exposed through the LAN HTTP listener and cannot take authority from an unmodified human client.

Run a staged preset directly:

```powershell
AssettoServer.exe --preset race-control --simulate-race `
  --simulation-output .\simulation-red-bull-seed-7 `
  --simulation-seed 7 `
  --simulation-time-scale 10 `
  --simulation-max-minutes 45 `
  --simulation-max-wall-seconds 300
```

The installed-content matrix runner stages bot-only events and repeats deterministic seeds across representative tracks:

```powershell
.\tools\Test-RaceBotsMatrix.ps1 -Slots 8 -Seeds 1,2,3
```

The local harness can also stop the current leader after the field has settled and require another bot to navigate around it and complete the pass:

```powershell
.\tools\Test-RaceControlLocal.ps1 -Slots 8 -SimulateRace -VerifyStoppedObstaclePassing
```

By default it prefers Magione, Red Bull Ring GP, Nordschleife, and one additional usable installed layout. Use `-TrackKeys magione,ks_red_bull_ring/layout_gp` for an explicit set and `-FailOnAnomaly` for CI-style failure. Per-run artifacts live under `.artifacts\race-bot-matrix\runs`; `matrix-report.md` and `matrix-summary.json` provide the aggregate result. Accelerated runs validate authoritative AI, physics, laps, results, and recovery behavior. Real-time LAN clients remain necessary for handshake, interpolation, rendered ride height, wheel animation, and human/bot contact acceptance.

For a diagnostic pass over every installed layout that has models, an AI line, and at least two pits, use one deterministic full-grid run per layout and continue after bad mod content or native failures:

```powershell
.\tools\Test-RaceBotsMatrix.ps1 -AllUsableTracks -FullGrid -RaceLaps 1 `
  -Seeds 1 -MaximumSimulatedMinutes 20 -MaximumWallSeconds 120 -ContinueOnError
```

Layouts that cannot be simulated are retained in `preflight-unsupported.json` and in the report rather than silently skipped.

### One-click Content Manager workflow

Configure and save the event in Content Manager, then double-click:

```text
tools\Start-CmLanRaceBots.cmd
```

The launcher reads Content Manager's server preset directly from `<Assetto Corsa>\server\presets`, waits until `server_cfg.ini` and `entry_list.ini` have stopped changing, snapshots them, stages the standalone server, prepares `race-physics.bin` from the installed track/car KN5 and car-data files, and launches it. No Pack export or zip is required. Physics preparation reads only the layout's `MODEL_*` KN5 entries; optional `DYNAMIC_OBJECT_*` scenery is client-side decoration and is not required for server physics. A missing real track model still fails closed. Physics preparation is mandatory when bots are enabled and fails closed if the selected layout has no usable route-matched physical mesh, insufficient spline coverage, or non-contiguous grid transforms, or a selected car lacks `collider.kn5` or the four standard AC wheel transforms. Grid transforms are projected onto the selected road layer before countdown holding. The physical chassis is supported by four spring/damper ray contacts sampled at those wheel transforms and sized from the actual front/rear tyres, so road crests and kerbs affect the body without exposing it to triangle-edge collision impulses. Network updates use a separate AC reference point derived from actual tyre radius, with a bounded visual-node fallback only when packed mod data cannot be decoded, so rendering does not move the collision body. Incoming human positions are converted back to the same grounded origin for contact simulation. Physics cache keys include the car model, collider, packed/unpacked car data, track models, and spline. It guarantees at least two replaceable slots in the isolated snapshot: if CM contains only one entry, that car entry is cloned without changing CM. Every staged slot defaults to `AI=auto`, so a bot occupies it until a human claims it before the grid freezes or through the enabled mid-race takeover path. Pass `-MinimumSlots` to create more than two slots.

Race Control owns at most one staged server at a time in `%LocalAppData%\AssettoServer Race Control\Instances\Current`. Before replacing or launching it, Race Control scans running `AssettoServer.exe` processes, but claims only executables located below its own local `Instances` directory. Any such orphan from an interrupted or replaced GUI is sent its instance-specific `shutdown.signal`; if it does not exit within ten seconds, only that process tree is terminated. Content Manager servers and manually launched AssettoServer copies outside the Race Control data directory are not touched. Re-staging archives only compact run artifacts under `History`; the full server payload is produced as a ZIP only through Race Control's explicit **Export package…** action.

Restarting a session recreates each AI-controlled remote car on connected clients after its new grid pose is ready. This clears AC's interpolation and wheel-slip history for the old pose without disconnecting the authoritative bot slot or replacing its new-session result, preventing restart-only tyre-smoke clouds. An ordinary first session start does not perform this extra client refresh.

CM's track, layout, sessions, lap count, weather, assists, fuel, damage, tyre wear, ports, passwords, and entry skins are preserved. If the CM roster exceeds the selected layout's pit capacity, staging removes the trailing `CAR_n` entries from the isolated snapshot until it fits and records them in `race-bot-manifest.json`; the CM preset itself is unchanged. The isolated server overlay disables public lobby registration and UPnP, selects a private LAN listener, opens the race for bot takeover, enables a fresh-session restart for the first human, and applies the race-bot configuration. It never edits the CM preset or installed game files.

Automatic selection is deliberately conservative. A single valid CM preset is selected automatically; if several exist, the double-click launcher displays their directory IDs and asks which one to use. For scripts or shortcuts, select one explicitly:

```powershell
.\tools\Start-CmLanRaceBots.ps1 -CmPresetId SERVER_00
```

If Content Manager uses a custom server-preset directory, pass it with `-CmServerPresetsRoot`. Use `-DisableBots` to make every staged slot human-only; AI and takeover are then disabled and `fast_lane.ai` is not required. Mixed car models are accepted in both modes. With bots enabled, staging derives one profile per model from the installed `ui/ui_car.json`, using bounded defaults when metadata is missing or incomplete. A usable `fast_lane.ai`, installed skins and `data.acd`, enough pit boxes, and a configured race session are still required. Profile values and provenance are recorded in `race-bot-manifest.json`; installed car files are not modified.

Choose server CPU cost without changing the prepared collision geometry:

```powershell
.\tools\Start-CmLanRaceBots.ps1 -PhysicsFidelity Efficient
.\tools\Start-CmLanRaceBots.ps1 -PhysicsFidelity High
```

Use `-NoLaunch` to validate and stage the current CM preset without starting the server:

```powershell
.\tools\Start-CmLanRaceBots.ps1 -NoLaunch
```

To launch the same CM event without bots:

```powershell
.\tools\Start-CmLanRaceBots.ps1 -DisableBots
```

### Explicit pack workflow

The reproducible pack workflow remains available for the fixed Magione acceptance event:

```powershell

.\tools\Stage-CmRaceBotServer.ps1 `
  -CmServerPack 'C:\path\to\content-manager-server-pack.zip' `
  -AssettoCorsaRoot 'C:\Program Files (x86)\Steam\steamapps\common\assettocorsa' `
  -SlotMode ReservedHumans `
  -Force

.\tools\Start-LanRaceBots.ps1
```

The staging script treats Content Manager as the preset authoring source. It accepts automatic discovery, a directory, or a zip; locates a matching `server_cfg.ini` and `entry_list.ini` pair; validates the selected cars, skins, `data.acd`, `collider.kn5`, `fast_lane.ai`, and track pit count; then creates an isolated runtime. It copies only server-required checksum/spline data and a compressed prepared physics asset from the installed game. It does not edit Assetto Corsa or Content Manager.

The staged event forces lobby registration and UPnP off, binds HTTP/TCP/UDP to the selected private LAN address, advertises eight slots, assigns the first two as human-only and the next six as replaceable `AI=auto` bots, removes qualifying, and writes the five-minute practice/three-lap race settings. The race is advertised as open, but its slot filter only offers active unfinished bots once the race has started. Content Manager clients should find it under `Drive -> Online -> LAN`.

## Acceptance

Automated acceptance covers configuration, exact grid-transform handling, final-collider launch support for bounded layout fallbacks, prepared-geometry serialization and winding, packed/unpacked car-data calibration, separation of tyre radius from visual wheel height, multilevel road-deck rejection, countdown holding, grid-heading preservation, forward-distance and occupancy-gated grid merging, forward lap wraps, wrong-way/double-crossing rejection, roster claims/freeze, mid-race takeover eligibility and fresh results, first-human restart gating/re-arming, DNF policy, classification ordering, packet rows, cornering, following, continuous line variation, collider-width stopped-car escape, target-relative committed passing, pair cooldowns, off-surface obstacle rejection, collision recovery, mixed-model staging, profile-driven acceleration, bounded top speed, braking, gears, and RPM. Prepared track physics accepts AC's numbered physical meshes and explicitly named wall/collision meshes; visual geometry that merely shares a `surfaces.ini` prefix is excluded, duplicate triangles are collapsed, and suspension geometry must match the selected route layer before the Bepu mesh is built. Headless passing acceptance requires a measured lane change, authoritative collider clearance, a completed pass, and bounded vehicle-contact frames; the stopped-leader gate additionally requires the passer to gain race position. It also records maximum upward speed so a short-lived collision launch cannot pass between five-second log samples.

Release acceptance still requires two real LAN clients using Content Manager. Both clients must see all eight cars start together, stable bot motion and classification updates, coherent finishes/DNFs, final results, and the return to practice. Physical contact quality and on-track behavior cannot be certified by unit or headless tests.
