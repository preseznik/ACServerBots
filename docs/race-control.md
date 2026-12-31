# AssettoServer Race Control

Race Control is the native Windows event editor and launcher for this fork’s race bots. It reads cars, skins, tracks, layouts, weather, previews, pit capacity, AI lines, checksum data, and collision inputs from the local Assetto Corsa installation. It never edits installed game content.

The installed-content catalog is cached per Assetto Corsa installation under `%LocalAppData%\AssettoServer Race Control\Cache`. After the first scan, startup loads that cache immediately and checks for added, removed, or changed cars and track layouts in the background. The refreshed catalog replaces the cache atomically and preserves any grid edits made while scanning. Use **Refresh content** to force an immediate foreground rescan.

The application targets .NET 10 WPF and opens in Visual Studio 2026 through `AssettoServer.slnx`. Its three projects are:

- `AssettoServer.RaceControl`: native WPF interface;
- `AssettoServer.RaceControl.Core`: content, validation, configuration, staging, persistence, and process services;
- `AssettoServer.RaceControl.Tests`: focused NUnit regressions.

## Workflow

1. Race Control detects the standard Steam installation and bundled standalone server. To use different locations, open the cog menu and select **Local Installations**.
2. Choose a track layout. The UI reports its pit capacity and whether a usable `fast_lane.ai` exists.
3. Build the **Grid**. Every entry can select any installed car and skin. `Auto` means a bot occupies the slot until a human claims it, `Fixed` is bot-only, `None` is a human-only racing slot, and `Spectator` reserves a camera-only connection. New and default entries are `Auto`.
4. Set sessions, rules, weather, bots, rigid-body fidelity, and network ports. Clear **Enable server-authoritative race bots** to stage every entry as human-only without losing the saved per-slot modes.
5. Open **Status**, validate, then use **Start new**. The default **LAN / VPN** mode supports local discovery in Content Manager under **Drive → Online → LAN** and direct connections over a [private VPN](#racing-over-a-vpn-tailscale). To host outside your network, see [Internet races](#internet-races).
6. In **Network → Joining**, use **Copy address** or **Copy CM link**. LAN details are available before launch. Internet invites use the running server's public address. **Join from this PC** uses the local address. Invite links omit passwords.
7. After editing the running event's **Grid**, choose **Status → Restart** or **Live → Restart server**. Race Control prepares the new cars, skins, driver assignments and **Wait for players** settings before disconnecting drivers. They can then reconnect. **Restart race** only resets the session. For a different event, track or network settings, stop the server and use **Start new**.

For car selection, restart or join problems, go to **Settings → General → Diagnostics**, enable **Advanced diagnostic log**, and save. Reproduce the issue while logging is on. For a wrong car, change the car, restart the server and join through Content Manager. For missing join buttons, visit **Network** and **Status**. Return to Diagnostics, choose **Open log folder**, and share `race-control-diagnostics.log`. You can turn logging off afterwards.

The log records car and skin IDs, grid edits, generated or reused server entries, restart decisions and results, live slot changes, join button states, endpoint validation and Content Manager launch attempts. Grid rows start at 1. Server slots start at `CAR_0`. The entry list summary maps them to each other even when the track limits the grid or spectators move to the end. The log omits driver names, Steam IDs, IP addresses, join links, passwords and local paths.

**Race Bots -> Player slot selection** controls which eligible `Auto` slot is claimed when several slots use the connecting player's selected car. **First** uses the lowest configured grid entry, **Last** uses the highest, and **Random** chooses independently on every connection. Occupied, fixed-bot, human-only, and otherwise ineligible slots are skipped; explicit GUID reservations and CSP slot requests retain priority. Before race start this controls grid placement. With mid-race bot takeover enabled, it instead selects the active bot to replace at its current track position.

In **Grid**, use **Search cars** to find a car by name, brand, version, or folder ID. Choose a result and click **Add** once for each new entry you want. Each click creates a fresh **Auto** slot before any spectators. To change existing entries, use **Apply to selected** or **Apply to all slots**.

You can also open a row's **Car** dropdown and type in the search box at the top. Click a result or use the arrow keys and **Enter** to choose it. **Esc** cancels the search. The pickers show the installed version and folder ID and offer cars with packed physics (`data.acd`) or unpacked physics (`data/car.ini`). A saved row whose car is unavailable keeps its original assignment until you change it. Changing a car keeps a matching skin if available and otherwise picks the first installed skin for that car.

**Grid → Wait for players** holds a race start or restart until the expected drivers finish loading. **Manual count** accepts any ready human drivers in racing slots. **Event registrations** captures the registered drivers when you stage the server and waits for each of those drivers. Re-stage after changing the roster. For endurance teams sharing a car, use a manual count of the starting drivers. Spectators and bots do not count. Race-only events open a waiting practice session so players can join. While the gate is active, the Live view and the in-game driving HUD show the ready count, for example **Waiting for drivers (1/2)**. When the requirement is met, the banner clears and the server starts the normal countdown. The setting is off by default and applies to the Race Control server.

**Unpacked multiplayer cars.** Update the launcher and server together. Race Control stages a copy of the physics files and checks the contents of every file directly inside the data folder. It leaves the installed car alone. If both formats exist, the packed archive supplies the multiplayer checksum and the private working copy stays out of downloads.

Assetto Corsa can create `data/proview_nodes.ini` on the first drive. A first online join with a missing file can fail. The simplest way to give drivers the same files is to use the reviewed event ZIP, which includes the staged index. For a manually installed car, load it once before joining. If the check still fails, compare the entire data folder with the host, including this index and any extra files. Custom Shaders Patch model replacements can change the index by skin. Race Control uses the first grid skin for each car when generating a missing index.

**Grid -> Populate by characteristics** builds a requested number of `Auto` racing entries from installed, bot-capable cars with packed or unpacked physics. Filters support exact `ui_car.json` class, maximum horsepower, exact model year, maximum horsepower per tonne, or the complete eligible catalog. Cars without metadata required by the selected filter are excluded rather than guessed. When fewer slots than cars match, Race Control samples across the sorted catalog instead of taking only the first names; larger grids cycle matching models and their installed skins. Population replaces racing rows but retains configured spectator reservations. Protocol capacity is enforced immediately, while a grid larger than the selected layout's pit capacity remains visible and is trimmed from the end during staging as usual.

**Grid -> Favorite grids** saves and reloads the grid independently from the event preset. A favorite includes car, skin, driver and team names, slot modes, ballast, restrictor, nation, and spectator rows; loading one does not change the track, sessions, conditions, bot settings, or network configuration. Favorites are stored under `%LocalAppData%\AssettoServer Race Control\Grids`. Saving with an existing name updates that favorite.

**Race Bots -> Racecraft** defaults to **75% Skill**. By default, Skill scales top speed and corner speed. Aggression controls gaps, passing decisions and yielding. The two variance sliders vary each setting independently and reproducibly across the grid. A Grid cell overrides that setting for one driver. At 100% Skill, drivers use the full car profile without skill variance. Race Control sets the server's separate speed variation to zero across the slider. Event presets, favorite grids and Content Manager exports retain per-slot settings.

Enable **Full speed on straights** under **Race Bots → Racecraft** and stage the event to let both Classic and Learned bots use the car’s full speed on clear straights. This is off by default. It removes the top-speed reduction from Skill, including individual Grid overrides. Skill still affects cornering and braking. Drivers already at 100% Skill keep the same limit. Traffic, power, grip and upcoming bends can all prevent a car from reaching its top speed.

For large Skill differences, try a short race first. A slow leader can be harder to pass when it reaches the same straight-line speed as the car behind. Classic recorded more contacts with the option on in tests with a 25% or 50% leader.

If a bot plateaus near 185 km/h, check **Grid → Skill**, the global Skill variance and the car’s `TopSpeedKph` in the staged `extra_cfg.yml`. With the option off, the normal clear-road target is the car’s top speed multiplied by `0.65 + 0.35 × Skill`. With the defaults of 75% Skill and 10% variance, the sixth grid slot gets 82.33% Skill. That gives the 197 km/h Mazda MX-5 Miata a target of 184.82 km/h. Race Control also uses 200 km/h as a fallback when neither the car’s UI data nor its gearing supplies a speed. To isolate the effect of Skill, set that car’s Grid value to `1.00` and stage the same event again.

Race Control reads grip and braking from the car's default tyre compound. When the UI omits weight or top speed, the launcher uses installed mass or estimates speed from gearing, rev limit and tyre radius. All Skill levels use the same steering limits and check upcoming corners, road width and other cars before passing. Bots also reserve space beside players and use gaps measured along the track when the player can be matched to the route.

`Spectator` entries are appended after the racing roster when the server configuration is rendered. They count toward Assetto Corsa's 254-client protocol limit and must name an installed carrier car, but they do not consume pit boxes, physical grid poses, rigid-body bot geometry, race positions, lap packets, or race-completion responsibility. A spectator client must advertise CSP's `SPECTATING_AWARE` feature; exact CSP slot requests can claim a spectator entry even while the race session is closed to new drivers. Unmodified clients cannot claim these slots.

Race Control keeps one reusable runnable server rather than copying the self-contained payload for every start. Staging replaces `Instances\Current` only after preserving the previous run's compact configuration, logs, telemetry summary/events, track map, and gzip-compressed telemetry samples under `History`. Use **Export package…** when a complete portable server ZIP is actually needed; export is available while the server is stopped and does not disturb the working instance.

## Leaderboards and chat

In the admin Web GUI, stop the race server and open **Leaderboards → Settings**. Turn on session history, save and launch the event. History, sharing with all viewers and in-game chat logging start off. These settings apply across racing presets on this host. Simulations and FPS matches are excluded.

By default a session needs at least one human driver who moved or completed a lap. Spectators and idle connections do not count. Drivers who disconnect still count. Race history keeps the overall order including AI, with optional human positions. Only finished races count toward wins and podiums. Standings exclude bots by default. Lap records compare each car on the same track and layout. Choose which session types contribute times and whether to exclude laps with cuts. Distance uses the racing line length. Select a driver to see personal bests and previous sessions.

Signed-in players can see their own verified Steam results by default when history is enabled. Unverified identities are marked LAN and tracked separately. Sharing with all viewers exposes names and results on the player site. Public access to the site itself is configured separately. CSV exports contain the visible race results.

Notify drivers before enabling recording. The independent chat option stores public in-game messages and server announcements for admins only. Slash commands are excluded. The log shows the latest 500 messages. The retention period applies to both history and chat across all seasons. Zero keeps them indefinitely. Starting a new season archives the current one. Clearing a season keeps the chat log.

Use **Download backup** to save a private copy of all seasons, settings, driver identifiers and chat. Restoring replaces the archive and disables public sharing and chat recording. Deleting a lap promotes the next qualifying time. Resetting records for a track and car clears lap times across the selected season while preserving race classifications.

## Saved presets

Use **Manage…** beside **Load** and **Save** in the Windows launcher, or **Presets → Manage presets** in the Web GUI. Rename a saved preset, duplicate it with its grid, or confirm deletion. Use the track and last saved time to distinguish older presets with identical names. Managing saved presets leaves the running session unchanged.

When a new setup matches an existing name in the same mode, choose **Overwrite**, **Make a copy** or **Cancel**. Matching ignores capitalization and surrounding spaces. Overwriting keeps the destination’s ID and player registrations. A copy gets a new ID and a unique name. In the launcher, cancelling this prompt during staging also cancels the launch.

### Finish and results timers

Open **Sessions & Rules** in the Windows launcher or **Presets → Sessions** in the admin Web UI. Each preset stores both timers in whole seconds.

- **Race finish window** sets the maximum wait after the winner crosses the line. Results can start sooner when everyone finishes. Use 0 for immediate results. Turning Race off keeps this value for the next time you enable it.
- **Results screen** sets how long results stay visible after each session, including Practice and Qualifying. The minimum is 1 second.

New presets default to 60 seconds for the finish window and 30 seconds for results. Existing presets keep their values. For a mixed grid at Spa, try a 120-second window and 30 seconds of results. To change the hosted event in the Web UI, stop the game server, choose **Save and apply**, then start it again.

## Endurance races with driver swaps

Two or more friends can share one car and hand it over during a race, as in a real endurance pit stop.

1. On the **Grid**, enter each team member's 17-digit SteamID64 in the car's **Drivers (Steam IDs)** cell, separated by `;` or commas. Any driver can find their ID in Steam under their profile URL or account details. A car with Steam IDs is reserved for those drivers and is never driven by a bot; its saved slot mode is kept for when the IDs are removed.
2. Under **Sessions**, set **Driver change time (minutes)**. The default is 5 minutes; `0` turns driver changes off.
3. Make the race long enough with **Race laps**. A team car can start empty: until the driver change time has passed after the start, a listed driver can still join. They start from the pits with no laps, and the car is classified DNF if nobody joins in time.
4. To swap, the current driver pits and leaves the server. Within the driver change time, the next team member joins with the same car in Content Manager. They start from the pits and continue with the car's laps, race time, and position. The same driver can also rejoin after a crash or a dropped connection.

If nobody listed for the car rejoins in time, the car is classified DNF with the laps it completed. While a car waits, the Live view and the Web GUI show it as awaiting a driver change with the time left, and both list every driver who has driven the car.

With driver changes on, a team is the drivers sharing one car, so each team name can be on only one car. The Grid refuses a Team edit that another car already uses, and validation reports duplicates (for example from an older preset). The bots' default team "Race Control" is the exception.

While the server runs, the Grid's **Driver / bot name** column shows the name of the player connected in each row in green. It's display only: the name you entered for the entry list stays as it was.

Race Control writes driver reservations to the entry list's `GUID` field. In **LAN / VPN** mode, Steam IDs reserve a car without verifying the driver's identity. Both internet modes require Steam ticket validation. Content Manager presets keep their driver reservations on import.

## Missing cars and tracks in Content Manager

Turn on **Network → Missing content → Offer mod downloads in Content Manager**, then use **Stage & Start** on the host PC. Sharing starts off. Saving the preset saves the review preference only.

1. Select the track and individual cars you want to offer. The list uses the final grid and shows each car model once. Each ZIP includes the mod's supported game files, including all track layouts or installed car skins. Check the folders for private edits and scripts first.
2. Check the size and time estimates. Set the upload limit **per download**. At the default 2 MiB/s, four simultaneous transfers can use 8 MiB/s of upstream bandwidth. Leave room for the race and allow disk space and time for packaging. **Continue without downloads** skips sharing for this run.
3. Confirm you have permission to redistribute every selected file, then choose **Share selected**. Known base-game and DLC items are disabled. The launcher cannot identify every paid or restricted mod. For those, give players the creator's page instead.

Players open the server in Content Manager's Online browser and choose the missing downloads before joining. Content Manager handles installation. Dependencies outside a mod folder, such as a separate base mod, still need to be installed separately.

While sharing, **Status → Mod downloads** shows each ZIP, progress, bytes sent and upload speed. Active downloads appear first, followed by the last eight transfers. **Sent** means the server finished sending the ZIP. Only Content Manager can confirm installation. Downloads happen before joining, so the launcher uses temporary client numbers. Restarting the server clears the live list.

Open **Status → Download stats** beside the live server log, even when the server is stopped. Choose all time, the last 24 hours, 7 days or 30 days. **Refresh** picks up new results. Each ZIP request counts once when it ends, including retries. The table groups files by ZIP name across events. Data sent includes partial transfers and uses decimal units (1 GB = 1,000,000,000 bytes). File-size checks, rejected requests and missing files are excluded.

Client counts estimate distinct IP addresses in the selected period. A client downloading two files counts once in the overall total. Drivers sharing an address count as one, and changing addresses can count the same driver twice. Race Control keeps monthly records in **DownloadStats** under the launcher's data folder. The records contain a timestamp, ZIP name, outcome, byte count and a client code derived using a private local key. Keep this folder private. Staging and restarting preserve the records. To clear all statistics, stop the server and remove the **DownloadStats** folder.

Downloads use AssettoServer's existing HTTP port. Keep the Web GUI private. **Without a join password, anyone who can reach the game HTTP port can download the ZIPs without joining**, even for an unlisted race. A join password also protects downloads, but HTTP is unencrypted. Use a private VPN for a trusted group.

**Network → Network status** shows the actual ZIP total and upload limit while serving. Stopping the server stops downloads. Restarting with an unchanged grid reuses its ZIPs. If the grid changed, restart from the desktop to review the new file selection before the server stops. Cancelling leaves the current server running. Simulations, FPS events and Content Manager preset exports skip packaging.

## Internet races

Choose **Network → Server visibility**. New events, older presets, Content Manager imports, FPS matches, accelerated simulations and exported Content Manager presets default to **LAN / VPN**. Saving an internet race remembers its settings. Each internet launch and server restart requires confirmation on the desktop.

| Hosting mode | Discovery | Player access |
|---|---|---|
| LAN / VPN | LAN discovery or a private invite | Local and VPN addresses only |
| Internet — Unlisted | Direct invite | Anyone who knows the address can try to join |
| Internet — Public | Kunos lobby and direct invite | Search by the server name in Content Manager’s Online list |

1. Select the host PC's private LAN address. Give the event a recognizable server name. Leave at least one driver slot available. Fixed bots and spectator slots are excluded from the advertised driver capacity. Auto slots count because a human can replace the bot. Reservations and session rules still apply.
2. Use a join password for a private race, including unlisted races. Choose a separate admin password if you need in-game control. Use Steam with a current Content Manager and CSP, and install matching cars and track content.
3. Allow the game ports through the host firewall. Forward TCP **9600**, UDP **9600** and TCP **8081** (HTTP) on the router to the same ports on that PC, or substitute your configured ports. Keep the Web GUI port (default **8772**) private. Race Control never changes firewall rules.
4. Instead of manual forwarding you can enable **Automatically forward game ports with UPnP** on a trusted router. The launcher leaves this off by default. The server requests the three game mappings and attempts to remove the mappings it created when stopped. Check the router after a crash or forced shutdown.
5. Start the server and confirm the warning. Check **Network → Network status** for the public IPv4 address, Steam connection, port mapping and lobby response. Use **Copy CM link** to invite drivers. Public servers can still require a password.

**Test connectivity** checks the local TCP listener, UDP discovery response and HTTP server details. Outside traffic is reported separately for each port. A registered listing or a local check alone cannot confirm a successful remote join. Verify by connecting from another network. If your router is behind another router, both need forwarding. With carrier-grade NAT, ask the ISP for a public IPv4 address or use **LAN / VPN** with Tailscale.

If Kunos rejects registration, the race can keep running while the server retries. Check the port numbers, selected adapter, firewall and forwarding. For a public race, clear filters that hide empty, locked or missing-content servers. Bots do not count as connected players.

## Racing over a VPN (Tailscale)

Friends outside your LAN can join without port forwarding through a VPN overlay such as [Tailscale](https://tailscale.com). Keep **Network → Server visibility** on **LAN / VPN**.

1. Everyone installs Tailscale and joins the same tailnet (or the host shares their machine with the others). Connect Tailscale on the host before starting the server, because the server listens on that one address.
2. On the **Network** tab, pick the host's Tailscale address (`100.x.y.z`) as the **Bind address**. VPN addresses are listed after the LAN addresses.
3. Allow the server through Windows Firewall on **Public** networks. Windows usually puts the Tailscale adapter in the Public profile, so if only Private is allowed, friends' connections are dropped without an error. The first time AssettoServer starts, Windows asks for access: tick **Public networks**. If you already answered, open **Windows Defender Firewall -> Allow an app through Windows Defender Firewall** and tick **Public** for AssettoServer, or allow the game ports on the Public profile: TCP and UDP 9600 and TCP 8081 by default (the TCP, UDP and HTTP ports on the Network tab). Race Control doesn't change firewall rules itself.
4. Start the server. Friends won't see it under `Drive -> Online -> LAN`, because LAN discovery doesn't cross the VPN. Send them the address or Content Manager link from **Status** (**Copy address** / **Copy CM link**); they join directly with it.

If you've restricted your tailnet with Tailscale access controls, allow those ports to the host; the default policy already allows them.

Race Control accepts any address in the shared range `100.64.0.0/10`, which Tailscale and similar VPNs use and which is never routed on the public internet. Only devices on the same VPN can reach the server. LAN players can't join a server bound to a VPN address unless they're on the VPN too.

For the Web GUI's Players page, also set **Settings -> Web GUI -> Bind address** to the host's Tailscale address and allow its port (8772 by default) on the Public profile the same way. Steam sign-in needs internet access on the host. See [Player registration](#player-registration).

## FPS matches

Race Control [0.1.6](https://github.com/preseznik/ACServerBots/releases/tag/race-control-v0.1.6)
ships **FPS client pack 60**, **map pack 2** (six maps), and **arena preparation version 5**.
The client and map packs are unchanged since 0.1.3; existing pack 60 and map pack 2
installations remain compatible. Product, client-pack, map-pack, preparation, and protocol versions
are separate identifiers. See [release packaging](release-packaging.md) and
[`Release/build-provenance.json`](../Release/build-provenance.json) for the component inventory.

For players, install `RaceControl-0.1.6-FPS-client-v60.zip` into the Assetto Corsa root,
or select the FPS client component in Setup. Use CSP `0.3.0-preview520` or a newer compatible
preview, the host's carrier car, and the same arena. The client pack does not contain the maps:
install `RaceControl-0.1.6-FPS-maps-v2.zip` separately into the game root, or select the client
map component in Setup. Map pack 2 contains Nuketown 2020, Fire Pit, Krvava Rotunda,
Shipment 1519, Dust II, and Last Shift. Hosting maps and player map installation are separate
choices; a portable Full host reads bundled maps without installing them into the game.
Restart AC after updating the companion HUD; restart/re-stage the host and reconnect to receive
its online Lua and versioned model archives.

Older pack and bridge numbers in feature implementation notes below identify their original
milestones; use the release inventory above for current installation requirements.

The FPS editor’s **MATCH SETTINGS** section supports **FFA**, **TDM**, **Hardcore FFA**, and
**Hardcore TDM**. TDM uses each lobby slot’s **Team 1**, **Team 2**, or **Auto-balance** assignment;
unassigned slots are distributed deterministically to the smaller team and teammates cannot damage
one another. The kill target applies to an individual in FFA and to the shared team score in TDM.
Hardcore direct weapon hits kill with one torso/head hit or two limb hits. The optional **Headshot
only**, **Infinite sprint**, and **No HP regen** mutators are authoritative server rules and compose
with every match type. Presets created before these fields existed load as Blocks + FFA, with Auto
teams and all mutators disabled. Race Control 0.1.6 uses client pack 60, ready protocol 7, and HUD
bridge `asrc.fps.hud.v17` (companion 1.17.2); older incompatible HUD apps fall back to the server
HUD instead of masking newer presentation fields. The compact ammo panel has a separate weapon
cutout on its left, and confirmed frag/sticky kills display a short grenade-kill medal.

When the time or kill limit is reached, combat freezes and the full-screen **MATCH COMPLETE**
leaderboard shows every participant (up to 32), score, kills, deaths, K/D, winner, and team totals.
Both the companion HUD and online fallback show the same server-controlled **20-second** countdown.
At zero the server starts another round on the same arena without disconnecting clients or restarting
the AC carrier session. Scores, team totals, health, ammunition, stamina, positions, grenades, and
dropped weapons reset. Connections, teams, confirmed loadouts, and slot ownership remain; queued
loadout changes apply at the new spawn. Players who have not confirmed a loadout remain inactive.
If everyone leaves and bots-only start is disabled, the reset match waits for a human as usual.
This cycle repeats after every completed round. Map rotation and client travel are not implemented.

Hostile live grenades within 18 metres are exposed to HUD bridge v12 and rendered by both the companion
HUD and its online fallback. Their marker follows the snapshot trajectory, points toward off-screen
grenades, and escalates from white to amber/red with fuse urgency. The local player's grenades and TDM
teammate grenades do not produce warnings.

The earlier presentation- and movement-layer corrections described here were runtime-only. At that milestone, Modern
crouch and prone applied an exact -0.50 m world-up offset to the animated KN5 child because CSP's
KN5-to-KSANIM conversion raises those hips tracks by 50 cm; the authoritative actor root and hitbox
do not move. Grounded movement uses graduated 0.48 m, 0.8 m, and 1.2 m probes to bridge an
imported collision-only floor strip only when comparable reachable support exists on two opposing
sides. That rule covers Nuketown's measured 0.45-0.50 m colored-ring hole and the 1.05 m side-yard
collision void around `(17.31, -0.07, 10.69)`, while one-sided ledges, wider gaps, and walls remain
blocking. Overlapping imported floor bands can report several visually equivalent support planes;
changes up to 0.22 m now converge at no more than 0.025 m per 0.08 m sweep instead of making the
authoritative capsule pop between them. Those runtime-only corrections did not themselves invalidate version-4 arenas. For 0.1.4,
preparation version 5 is required; re-prepare older sidecars. Modern revision 13 subsequently
replaced the child offset with baked stance grounding (see the Modern handoff).

**Event mode** switches between the existing Racing editor and an isolated **FPS** editor. Each mode retains its unsaved draft while the application is open and has a separately filtered saved-preset list. The last map and layout selected in FPS mode are also stored in the local application settings and restored on the next switch to FPS, including after an application restart. If that map is no longer installed, Race Control selects a prepared FPS arena; it never inherits the active racing circuit or silently falls back to the first racetrack. FPS mode renames the circuit selector to Map / Arena and layout, replaces sessions with Deathmatch settings, exposes FPS-specific difficulty, aggression, variance, and 50–200 HP controls, and displays grid roles as `Auto`, `Bot`, `Human`, and `Spectator`. Racing presets and behavior are not migrated or rewritten when modes are switched.

FPS mode remains experimental. Choose a map, use **Prepare as FPS arena**, and stage a two-or-more-slot event. Preparation version 5 reads physical collision, explicit collision-proxy KN5s, and selectively named solid visual meshes (including Fire Pit's `FPV_` structural meshes) together with `AC_START_n` transforms. It also builds a layered 0.6 m navigation asset with standing-capsule clearance, walkable slopes, stairs, and explicit drop, jump, vault, and mantle links. Redundant jump/traversal links across ordinary walkable neighbors are omitted so large arenas do not inflate the runtime search graph. **Bounds padding** controls the horizontal area sampled beyond the outermost spawn (5–100 m, default 45 m); compact arenas can use a smaller value, but changing it requires preparing the arena again. Optional include/exclude glob lists are retained in the arena sidecar under the application data root for track-specific corrections; foliage, decals, billboards, glass, and effects remain excluded by default. Preparation writes bounded spawns plus navigation and collision-BVH summaries to `FpsArenas` under the application data root (AppData for installed editions, package-local `Data` for portable editions) and atomically stores the generated geometry and navigation binaries in `Cache\Physics`; the first staging pass reuses those binaries unless a track model, bounds padding, collision override, or preparation version has changed. The BVH itself is rebuilt deterministically in memory when a staged server loads the binary geometry, so current preparation-version-5 arenas receive that runtime optimization without an additional preparation pass. Runtime capsule validation treats every walkable top within the 48 cm auto-step range as support rather than a ceiling, even during the one-tick support-height reconciliation at thin imported paint, kerb, and terrain layers. Unrelated server rebuilds do not invalidate prepared FPS assets. It never modifies the installed track. Sidecars from preparation version 4 or earlier must be prepared again. Bundled map pack 2 already includes version-5 preparation; its seeds are reused only when map input hashes and preparation options match. **Show FPS arenas only** filters against current sidecars. **Export FPS Client Pack** writes client pack 60 with the CSP version, carrier-car requirement, both visual themes, project-owned assets, attributed third-party assets, the 54-clip audio catalog, and the optional hybrid HUD app; the authoritative online Lua client is still delivered by AssettoServer. The confirmed CSP rendering pipeline and failure checklist are maintained in [FPS client rendering handoff](fps-client-rendering.md), and the generated skinned-model pipeline is maintained in [FPS Modern visual theme handoff](fps-modern-theme.md).

**Lobby Setup -> Theme** selects one server-wide FPS presentation. **Blocks** is the unchanged default. **Modern** loads the generated animated army officer, attached third-person carbine, and animated first-person arms/carbine. The selection is captured when the server is staged and is shown read-only in Live Match and the web GUI; editing the preset during a running match takes effect only after staging/restarting. Movement, collision, hitboxes, hitscan, damage, ammunition, and networking are theme-independent. Any Modern asset or animation failure reports a persistent error and immediately rebuilds the playable Blocks presentation. Dynamic skinned KN5 loading still has an explicit CSP `0.3.0-preview520` live acceptance gate documented in the Modern handoff.

**Deathmatch -> Loadouts** configures server allow-lists plus separate human and bot defaults for one main weapon, one lethal, and one secondary weapon. The initial catalog contains Assault Rifle or MP5 SMG, Frag or Sticky Grenade, and Desert Eagle or Colt 1911. A joining human claims the carrier slot but remains inactive until the server accepts an explicit loadout confirmation; a locally saved choice is preselected but never auto-spawns the player. Changes made from the FPS pause menu are validated immediately and queued until that actor's next respawn. Auto slots return to the bot default when their human disconnects. Main and secondary ammunition are independent, `1`/`2` switches slots with a 0.35 s action lock and cancels reload, and `G` throws the one lethal granted per life. Frag grenades bounce and use a 3 s fuse; sticky grenades attach to actors or world collision and use a 2.2 s fuse. Both use server-side motion, line-of-sight radial damage, self-damage, and reliable item-attributed hit/kill results. Grenades survive their owner's death, detach from a dead or respawned target, and are removed if the owner disconnects. The server releases a primed grenade 0.28 s into its 0.8 s throw lock so the authoritative projectile agrees with the first-person release pose. The MP5 SMG uses Rotuma's attributed CC BY model, the Desert Eagle uses ELIZION's attributed CC BY model, and the Colt 1911 uses DanaeH's attributed CC BY model. Frag and Sticky use attributed M67 and Semtex-like models, respectively. Client pack 38 and base asset archive v21 carry real first-person and world KN5s for every loadout item, weapon animations, both 48-frame grenade throw clips, attribution notices, and the FPS sound catalog. Explosion presentation adds type-specific audio, sparks, smoke, flame, and a short-lived orange light at the server-reported detonation point. The HUD and loadout model share one CSP remote-assets request for that archive so cache extraction cannot race.

The match runs over one long AC Practice session. Every participant occupies a normal AC carrier slot, while the embedded CSP online script immobilizes and hides carrier cars, owns the camera, captures keyboard/mouse or Xbox-controller input, renders a project-owned procedural operator, and draws the crosshair, health, clock, kill feed, scoreboard, and final ranking. Remote operators and the first-person rifle are dynamic CSP scene nodes created in the early guaranteed portion of the simulation-update phase. Remote world nodes are created, interpolated, and transformed atomically per actor in that early update callback so CSP cannot complete preparation while skipping movement, while the camera-relative rifle is transformed in `frameBegin` to remain synchronized with the view; both retain normal depth, per-frame motion history, and floating-origin-corrected transforms; short-lived tracers and impacts remain custom effect draws. `Auto` and `Bot` slots are active authoritative opponents: they acquire enemies in the same reachable navigation component, path at 5 Hz, steer and collide at 60 Hz, traverse prepared links, search last-known positions, strafe, fire, reload, take damage, die, and choose safer respawns. A blocked combat strafe immediately falls back to the reachable path instead of alternating in place. A failed mantle or vault edge is quarantined for three seconds and excluded from replanning so an invalid authored link cannot consume every 60 Hz tick. Difficulty controls reaction, tracking, accuracy, and burst length; its low end deliberately uses slow reacquisition, wide aim error, short bursts, and long pauses. Aggression controls engagement distance, pursuit memory, strafing, exposure, and target switching. After repeated failed replans a stuck bot is recovered to a safe spawn without changing its score. Bots use the same movement resolver and server-validated rifle path as human actors. Their shot follows the tracked actor yaw and pitch rather than silently snapping to the target, and world occlusion is checked against the exact entry point of the target capsule. The server asset archive includes a generated 4-by-4 operator UV atlas; explicit mesh UV regions map the face and hair, shirt and sleeves, cargo trousers, straps, gloves, and boots instead of stretching a material swatch over the whole body. The rifle holds 40 rounds and starts with four reserve magazines; `R` begins a timed manual reload and an empty magazine reloads automatically. Authoritative hitscan and the visible tracer originate at the stance-adjusted center of view; the displaced weapon muzzle is cosmetic only. Targets use their full standing, crouching, or prone capsule rather than a waist-height sphere. Every accepted server shot is broadcast to every client and produces a small short-lived tracer and muzzle flash plus a pooled shadowless warm point light for 55 ms. Local first-person fire retains its 5.5 m illumination range; local third-person and remote fire use a 2.25 m illumination range around each actor's interpolated rendered weapon pose and stance height. Remote flares use three distance LODs and a 500 m light fade threshold, so the visible flash is not culled or reduced below a few pixels across the arena even though its physical illumination stays local. World hits leave a temporary impact mark with spark fragments and smoke. The dynamic light is disposed after a one-second reuse window and safely disables itself if the client CSP build cannot create it. Actor impact marks are tied to the victim's spawn generation and are discarded on death or respawn. Press `F6` to switch between first-person and a collision-clipped over-the-shoulder view. The authoritative capsule walks slopes up to 45 degrees and auto-steps stair, kerb, terrain-seam, and decorative ridge faces up to the shared 0.48 m limit, including imported faces without an exact matching tread. Projected edge cracks up to 0.06 m snap to nearby walkable support; missing imported floor strips up to 1.2 m are bridged through graduated probes only while comparable support exists on opposing sides. Wider gaps and true ledges still enter a gravity-driven fall; taller geometry remains solid and requires a walkable step top, jumping, vaulting, or mantling. Movement uses bounded capsule sweeps with contact-normal sliding and a visual wall-clearance skin. All ground, capsule, step-top, and hitscan lookups use one deterministic three-dimensional static BVH with at most eight source triangles per leaf; the former fixed 4 m buckets and their multi-thousand-triangle worst cells no longer exist. Grounded and airborne depenetration are capped at 64 distributed probes before the existing safe-pose rollback takes over, bounding a malformed or impossible collision recovery within one simulation tick. Grounded poses are retained as rollback points; an airborne capsule which overlaps the side of a ledge is pushed to the nearest horizontal clearance and continues falling instead of looping at its last mid-air height. Airborne sweeps do not require a walkable support directly beneath every intermediate sample, so narrow imported terrain cracks cannot masquerade as walls and freeze a jump; while unsupported, the last authoritative support height remains stable instead of recursively becoming a new lower ground plane. Grounded edge traversal still requires support, so this does not permit walking over true ledges. Vault and mantle paths are collision-preflighted and checked every simulation tick; the capsule lifts beside a closed obstacle, crosses only above it, and then lowers instead of diagonally cutting through enclosed crates. Blocked directions are included in authoritative snapshots: client prediction removes only motion into the surface, keeps tangent and escape movement, and reconciles through the same multi-height collision fan instead of freezing at the 20 Hz snapshot rate. The first-person rifle retracts smoothly near scenery. A tap always remains a normal jump; mantling begins only after holding jump for 0.2 seconds near a valid ledge. The server runs a separate fixed-step `FpsWorld`: inputs are authenticated to the sender's assigned slot, stale or impossible inputs are rejected, actor snapshots (including spawn generation, landing surface, collision constraint, ammunition, and reload state) are sent at 20 Hz, local and remote poses are reconciled immediately after respawn, firing and damage are server-authoritative, and reliable events carry hits, kills, score, and match state. Once per second server logs now include authoritative bot pose, mode, target, path progress, blocked state, and movement delta. The tick-cost diagnostic records the maximum tick's human, bot, post-processing, and path-planning time together with BVH query, candidate, maximum-query, and depenetration counts, so future regressions can be assigned to a phase instead of inferred from total backlog. The client diagnostic packet reports one remote actor's snapshot and rendered pose so a visible/server hitbox mismatch can be measured directly. No client-reported hit is accepted and no `acs.exe` hook is installed.

Client pack version 47 includes one background-loaded **ASRC FPS HUD** app. A versioned local `ac.connect` bridge exposes presentation state only; the app uses CSP's exclusive-HUD callback to replace normal AC UI and other Lua/Python apps during active FPS gameplay, then yields in results, replay, and non-FPS sessions. Before the first Drive, the server-delivered script now owns a full-screen **DEPLOYMENT** surface over the existing arena camera: it presents the mode and objective, current assignment, FFA or two-column team roster, active loadout, FPS controls, explicit deploy, and confirmed leave actions. Deployment validates and applies the selected loadout before calling CSP's start action. **NATIVE AC MENU** yields to the original pre-Drive UI, and F2 restores the FPS deployment screen. The server-delivered online script also owns the FPS pause surface: it replaces AC/CSP's racing-oriented pause screen with a **MATCH MENU**, live standings, **RETURN TO MATCH**, **FPS CONTROLS**, **LOADOUT**, **TIME & WEATHER**, **ASSETTO CORSA OPTIONS**, and a confirmed **LEAVE SERVER** action. CSP does not invoke an online server script's normal `script.drawUI()` pass in this setup, so the exclusive-HUD callback owns both rendering and input. Pause buttons and submenus therefore use project-owned screen-space drawing and hit rectangles instead of CSP controls that render empty or lose input on this surface. The controls submenu captures keyboard and mouse buttons directly and persists fire, sprint, crouch/prone, reload, jump, grenade, and melee bindings with `ac.storage`; grenade is active and melee remains reserved. The crouch row also persists **HOLD** or **TOGGLE** behavior. In toggle mode, a short press latches crouch, a second short press stands, and holding the same control still enters prone. It also persists independent **HIP-FIRE AIM SENSITIVITY** and **ADS AIM SENSITIVITY** sliders for both mouse and right-stick look. Defaults preserve the existing hip-fire response at 100% and set ADS to 80%; changing one slider does not overwrite the other. Rebinding replaces the previous keyboard input, while the existing controller path remains independent. **TIME & WEATHER** no longer attempts to open Pure Planner, whose controller is unavailable during an online session. It sends the selected hour and WeatherFX type to the authoritative server, which broadcasts the resulting time and weather state to every CSP/Pure client. The lowest connected non-spectator session owns this in-game control until user roles are introduced. AC options can still yield to the full native menu for video, audio, controls, and CSP settings. Pause ownership is cleared from the always-running simulation state transition after resuming, because the companion HUD can legitimately pre-empt the online exclusive callback's first gameplay frame. If the app heartbeat is missing, stale for 0.5 seconds, or version-incompatible, the embedded online script immediately resumes the complete gameplay HUD, including the same player-up combat radar. In team modes, living teammates are always blue dots and clamp to the rim beyond its 40 m scale; enemies remain red and retain the existing 40 m line-of-sight or two-second authoritative-shot reveal rules. Version 47 retains the corrected radar handedness, decoded player names, authoritative score presentation, the mode-specific FFA single-list and TDM two-column scoreboards, both FPS themes, and delivers the Modern rifle through the same skinned render path as its arms. Its redesigned lower-left operator panel shows configured health and server-backed stamina, while the lower-right weapon panel uses a transparent render of the shipped carbine with rounds, reserve magazines, and reload progress; the online fallback draws the same information and artwork. Modern asset archive revision 9 changes the remote URL whenever KN5, KSANIM, or team texture content changes so CSP cannot silently reuse stale character poses. Team 1 retains the source officer uniform and gear. Team 2 replaces those diffuse slots per operator instance with deterministic dark blue-grey derivatives, after isolating its materials so the darker textures cannot leak onto Team 1. The Modern operator uses a baked two-bone rifle-ready grip instead of the source T-pose; its generated crouch and prone clips own skeleton-space grounding while the KN5 child remains at its authored scene origin. Prone uses immediate local stance plus redundant protocol-v2 snapshot state so local and remote third-person models select the authored horizontal pose reliably. Jump from crouch immediately stands and performs the jump, remaining standing until crouch is released; jump from prone is consumed as a prone-to-crouch transition. Its optic lens is a separately skinned, alpha-blended mesh using a compact generated red-dot texture, and HUD bridge v8 suppresses the ordinary crosshair during ADS while retaining hitmarkers. A kill is 100 points; every other attacker who damaged that victim during the same life receives one 50-point assist. The reliable award event carries total score and server-classified kill flags so both HUD paths show the same fading crosshair-adjacent `KILL`, `ASSIST`, `HEADSHOT`, and `ONE SHOT` messages. Match placement and the configured win limit remain kill-based. Content Manager presets, desktops, and user app configuration are not modified.

Client pack version 44 and HUD bridge v11 retain the dropped-weapon interaction prompt and hold progress.
The server-delivered fallback HUD exposes the same interaction if the companion app is unavailable.

By default an FPS match remains in **Waiting** until the first human player finishes joining and
confirms a loadout. The match clock and bot simulation stay frozen during that wait. A five-second,
server-authoritative opening countdown then shows **GAME MODE** plus the full mode name in both HUD
paths. Players may look around, but movement, firing, ADS, stance changes, reloads, weapon switching,
grenades, and pickups remain locked until the countdown reaches zero. **Match settings -> Start with
bots only** is a sliding opt-in that bypasses the human wait and starts unattended bot matches
immediately; it is disabled by default and does not affect racing events.

Sprint consumes a server-authoritative 100-point stamina pool only while a standing, grounded actor is actually moving. Continuous sprint lasts about five seconds, recovery begins after a 0.9-second delay, and exhaustion remains latched until 25 stamina so latency cannot oscillate sprint speed. Health regeneration is also server-authoritative: every accepted hit restarts a 3.5-second out-of-combat delay, after which health recovers at 15 HP/s up to the configured maximum, slightly slower than the 18 stamina/s recovery rate. Death, respawn, and a newly claimed player slot clear partial regeneration state. The existing vitality snapshot carries both values, so no protocol or client-pack change is required. The online client predicts stamina and reconciles both values from that packed snapshot.

Hold right mouse or the controller left trigger to aim down sights. ADS smoothly aligns the optic to screen center, narrows the FPS camera field of view, suppresses weapon bob and visual kick, reduces camera recoil, tightens authoritative sustained-fire spread, cancels sprint, and reduces authoritative movement speed by 60% once fully aimed. Standing fire now has a small 1.10 spread and 1.08 visual/camera-recoil multiplier; crouching reduces those multipliers to 0.70, and prone reduces them to 0.55. The stance multiplier composes with ADS, so crouched ADS is more stable and accurate than standing ADS without changing damage or fire rate. Client prediction applies the same 40% movement multiplier, so the slower movement does not introduce reconciliation rubber-banding. The FPS companion HUD app (1.14.1, client pack 55) sets the grabbed camera's near plane to 5 mm while FPS gameplay is live, so the close Modern receiver and stock are not sliced by the default 100 mm plane. The online script cannot apply this global override; install the updated HUD app and restart AC. The override is released outside live FPS gameplay and on app unload; racing cameras are not changed. At steep downward look angles, a cubic pull-in curve moves only the Modern viewmodel toward that camera surface, hiding the finite arm and stock ends without changing aim or shot origin. Viewmodel orientation uses a complete camera-relative orthonormal frame, including at steep up/down pitch, so ADS no longer shears or folds the rifle. On death, the authored limb collapse is combined with an 84-degree foot-pivot, inherited momentum, gravity, and damped settling; the corpse is hidden after 3.75 seconds or on respawn. The carried rifle detaches into a separate authoritative pickup. A different living player carrying the same rifle can collect it after 0.4 seconds for exactly one reserve magazine, up to four reserves; uncollected drops expire after 15 seconds. Gameplay state and hitboxes remain authoritative and no unsafe dynamic skinned ragdoll is created. Shot origin, damage, and collision remain server-authoritative. FPS gamepad input is decoded independently from racing controls: left-stick movement and right-stick horizontal look use FPS-correct handedness, the left trigger aims, the right trigger fires, Xbox `Y` switches between the primary and secondary weapon slots, and `RB` throws the equipped lethal grenade. AC throttle/brake are explicitly suppressed while FPS owns input. This logic is delivered only with FPS mode; racing controller behavior and bindings are unchanged.

Dropped weapons matching the weapon actively held are collected automatically after the brief spawn
delay and grant one reserve magazine up to the weapon's cap; no interaction prompt is shown. A
different weapon displays a lower, unboxed swap prompt and requires holding `F` or Xbox `X` for 0.45
seconds. It replaces the primary or secondary weapon in the matching slot, keeps the dropped
magazine's remaining rounds, and leaves the other slot unchanged. The server validates range,
ownership, slot, ammunition, and continuous hold time.

Before the first **Drive**, the FPS script replaces the racing-oriented menu with its deployment surface and replaces the out-of-bounds carrier-pit background with a fixed, collision-clipped establishing camera anchored at the player's authoritative arena spawn. The original AC pre-match menu remains one click away as a compatibility fallback. After gameplay has begun, pause, results, and replay return camera ownership to AC as before.

During FPS sessions, **Live Match** reads authoritative actors directly from `FpsWorld` instead of the hidden carrier cars used to host AC connections. Its top-down view draws the prepared navigation cells as the arena floor and overlays current player and bot positions, headings, names, health, kills, and deaths. The desktop **Arena view**, **Selected player**, and **Environment** cards are collapsible. The web Live Match surface provides the same collapsible arena, selected-player, and environment panels. Environment changes from either launcher use the same authoritative WeatherFX path as the pause menu, so connected Pure clients remain synchronized. Racing sessions continue to use their existing spline and car-telemetry map without behavior changes.

The next compatibility gate is two real LAN clients plus bots completing five consecutive kill/respawn cycles with stable camera ownership, identical scores, and accepted spatial audio. Auto-slot transfer, disconnect replacement, broader arena tooling, and additional-map tuning follow that gate. No native executable hook is planned.

If more entries are requested than the track has pit boxes, validation shows a warning and staging keeps the first entries that fit. This is not a launch blocker.

**Event & Content -> Conditions -> Time of day** selects the starting hour from `00:00` through `23:00`. Race Control converts that clock value to Assetto Corsa's native `SUN_ANGLE` representation when staging or exporting a Content Manager preset, and converts imported `SUN_ANGLE` values back to the nearest displayed hour. Existing presets that store only a sun angle remain compatible.

While the `F6` third-person camera is active, hold either `Shift` key and scroll the mouse wheel to move the camera smoothly between 1.25 m and 7 m. Scrolling up zooms in and scrolling down zooms out. This binding exists only in the server-delivered FPS client and does not alter racing controls.

Grounded movement also handles one malformed-import case which ordinary stepping cannot: a thin decorative support can end before the real floor resumes. The capsule may cross at most 0.65 m of unsupported collision only when a forward probe confirms a real walkable landing. An arena edge with no landing remains impassable, and wall collision is still evaluated throughout the sweep.

Firearm damage uses a server-authoritative effective-range profile evaluated at the measured hit distance. Assault Rifle damage is 34 through 20 m, 24 from above 20 m through 45 m, and 17 beyond 45 m. The MP5 SMG uses the same range breakpoints with 25/18/13 damage. Both pistols use 8 m and 15 m breakpoints: the Desert Eagle deals 55/39/28 damage and the Colt 1911 deals 34/24/17 damage. The medium and minimum bands are 70% and 50% of each weapon's maximum damage, rounded to the nearest whole health point.

## Menus and settings

Under **Race Bots → Racecraft → Opponent AI**, choose **Classic** (the default) or **Learned Racecraft (Experimental)** for the next staged event. One shared model works across the cars, tracks and grid sizes supported by Race Bots, including mixed grids. You can keep your usual physics fidelity and update rate. Results vary by combination. Most tests used eight cars with Balanced physics at 60 Hz. See [Learned Racecraft](learned-racecraft.md) for the results and testing limits.

The native menu bar groups event actions under **File**, appearance under **View**, process actions under **Server**, and documentation under **Help**. The cog button in the header and `Ctrl+,` both open application settings. `Ctrl+N` creates a new race and `Ctrl+S` saves the current preset.

**View → Theme** switches the launcher immediately. **Night Stint** opens a dark circuit gallery with orange accents. **Pit Wall** pairs a list with a large preview. **Works** uses a light timing table and a navy sidebar. **Legacy** retains the original navigation and dropdown, including System, Light and Dark under **View → Legacy colors**. System follows Windows at startup.

New installations start in **Pit Wall**. Updates keep your saved theme. Installations from before the theme selector keep their colors in **Legacy**. On the first launch of each update, Legacy users can try Pit Wall, Night Stint or Works, or choose **Keep Legacy**. Switching themes leaves the active event and server alone.

On the racing Event page, choose **Change circuit** (**Search…** in Legacy) or press **Ctrl+F**. Type any combination of track, layout, city, country and folder ID. Search ignores accents and recognizes both spellings of C1. Use the arrow keys to preview a layout, then press **Enter**, double-click a result or choose **Use circuit**. **Esc** clears a search, then closes the picker without changing the event.

Star layouts to keep favorites. **Recent** lists the last ten layouts chosen through the browser. **AI line only** checks for readable spline data. Switch between tiles, list and table in the browser or in Settings. **Follow theme** restores the layout associated with the current theme.

Select **Check grid** to verify the starting positions and the road ahead of each car without hosting a race. **Unchecked** means the physical check has yet to run. **No bot grid** means the layout failed a bot requirement. Select it to see why. An amber start count means only the first positions are usable. The preview compares your racing entries with both pit capacity and usable starts. Spectators do not count toward either limit.

The browser reuses results from previous checks and race preparation. Changing the layout models, AI line or server build invalidates the cached check. **Recheck grid** runs it again. Vehicle checks still run during race preparation.

The Settings window separates **General** preferences, **Local Installations**, and the **Web GUI** listener. General controls compact grid rows, loading the most recent saved race at startup, returning to the last open page, and confirmation before an active server is stopped on exit. Local Installations selects the Assetto Corsa content root and standalone AssettoServer payload. These machine-specific paths take precedence over paths embedded in older race presets, so loading an event cannot silently switch the app to another installation. All application-wide preferences are saved in `%LocalAppData%\AssettoServer Race Control\settings.json`.

## Web GUI

In the admin **Presets** tab, open **Sessions** and select any combination of **Practice**, **Qualifying** and **Race**. The Windows launcher has the same checkboxes under **Sessions**. At least one session must be selected. They run in that order and repeat. Unchecking a session preserves its minutes or laps for later. For a race-only event, leave just **Race** checked. In the Web GUI, stop the server, choose **Save and apply**, then start it again. Leaderboard recording settings are separate.

Race Control starts a browser dashboard automatically with the desktop launcher. The safe defaults are **enabled**, bind address `127.0.0.1`, and port `8772`; use the header's **WEB GUI** button or **View -> Open Web GUI** to open it. The Web GUI port is independent of AssettoServer's game TCP/UDP and HTTP ports. Saving changed Web GUI settings restarts only this listener.

Closing the main Race Control window owns the desktop process lifetime. The close path first cancels
in-flight dashboard requests and asynchronously stops Kestrel before WPF exits; it never blocks the
UI dispatcher waiting for a request which is itself waiting on that dispatcher. This prevents the
headless `AssettoServer Race Control.exe` process and port `8772` listener from surviving the window.

The Web GUI provides an **Overview** of the event (track picture and outline, the cars with their skin previews, the teams and the entry list from the desktop Grid, with connected players' names), launcher and server state, responsive desktop/mobile views, the authoritative live race or match map, real participant names and results, guarded server/session start, stop, and restart actions, and the **Players** page for event registration. Administrators can edit racing presets, configure the grid and browse installed cars and tracks. Save a draft while the current session runs. Stop the server before applying a saved preset or rescanning content. [Dedicated hosts on Windows and Linux](../AssettoServer.RaceControl.Dedicated/README.md) can also install new car and track ZIPs and restore the last applied event. **Network** on loopback or authenticated HTTPS provides game visibility, ports, passwords and local connectivity checks. See [Internet hosting on a dedicated server](../AssettoServer.RaceControl.Dedicated/README.md#internet-races). The browser reads the same `state.json` and `track.json` files used by the desktop Live view; it does not infer positions from carrier cars or client visuals.

The listener accepts loopback, a specific RFC1918 private IPv4 address, or a VPN overlay address (`100.64.0.0/10`, e.g. Tailscale). It never binds to `0.0.0.0` or a public address, publishes no saved game/admin passwords, sends no permissive CORS headers, and denies framing.

The Windows and Linux dedicated hosts also support [HTTPS on a private address](../AssettoServer.RaceControl.Dedicated/README.md#optional-direct-lan-administration). Share `/` for the live session and `/#players` for Steam sign-in and race registration. For administration, open `/admin`. Dedicated HTTPS requires the admin key for management, even for Steam accounts listed as administrators.

- **Admin** can manage the server, race and environment and see player Steam IDs. A local browser starts as a visitor. With the desktop listener on loopback, click **WEB GUI** in the launcher and enter the one-time code on **Admin** within two minutes. An administrator listed under **Settings → Web GUI → Admins** can also sign in through Steam on loopback or a VPN overlay. Plain LAN connections have spectator and player access.
- **Player**: anyone else signed in through Steam. Players can register for the event, update their entry or withdraw.
- **Visitor**: not signed in. Visitors can watch the live view and sign in.

Steam sign-in uses Steam's OpenID: the browser goes to steamcommunity.com and returns with a SteamID64 that Race Control confirms with Steam directly. No Steam password or Web API key passes through Race Control, but the host needs internet access. Administrator sessions last two hours and player sessions last up to seven days. Sign-out revokes the current session. Restarting the Web GUI ends all sessions. The desktop listener uses plain HTTP. Use a private VPN for remote desktop access.

The Admin page shows server state, connected players and bots, session expiration and the last 20 administrative actions. Start, stop and restart controls operate on the active event. Server control requests need an authenticated session and its matching control token. Local key and code sign-ins are limited to eight attempts per minute. For a headless Windows or Linux host, see the [dedicated server guide](../AssettoServer.RaceControl.Dedicated/README.md).

The versioned routes are `/api/v1/health`, `/api/v1/status`, `/api/v1/track`, `/api/v1/actions/{action}`, `/api/v1/environment`, `/api/v1/editor`, `/api/v1/editor/{operation}`, `/api/v1/content`, `/api/v1/me`, `/api/v1/event` and `/api/v1/registration`, plus `/api/v1/admin`, `/auth/admin`, `/auth/steam/login`, `/auth/steam/callback` and `/auth/logout` for sign-in.

## Player registration

Players can sign up for a planned racing event on the Web GUI's **Players** page, and you assign them to cars on the Grid.

1. Under **Settings -> Web GUI**, set the bind address to your LAN or Tailscale address so players can reach the page, and use Tailscale with your own SteamID64 under **Admins** for remote controls.
2. On **Event & Content -> Player registration**, tick **Open registration in the Web GUI**. Optionally set the start date, the start time in 24-hour `HH:mm` (20:00 until you change it; `2030` and `20.30` also work) and a note (format, stint length, rules). Save the preset to keep these settings.
3. Send players the Web GUI address. On **Players** they choose **Sign in through Steam**, then enter the name to show on the grid, an optional team name and a preferred car from the event's grid. They can update or withdraw while registration is open. Players who enter the same team name share one car.
4. On the **Grid** tab, each row's **Registered player** list shows everyone who signed up and where they are. Picking a player puts them in that row: it fills **Drivers (Steam IDs)**, the driver name (the team name for a team car) and the team. Teammates with the same team name come along, and a player moved from another row frees that row again. The **Registrations** panel below the grid opens by itself when the first player signs up. There, **Auto-assign everyone** gives each player or team without a car a free row, preferring the car they asked for; spectator rows and rows that already have Steam IDs are left alone. **Remove registration** deletes an entry.

Registrations are stored per event in the `Registrations` folder of Race Control's data folder. Closing registration keeps them. Registration applies to racing events; FPS slots can't be reserved by Steam ID.

## In-game Race Control

Join a live race server started by Race Control, then open **Race Control** (flag icon) in the in-game app list. The server delivers the app automatically. Older CSP builds can use **Chat → online tools → Race Control**. The app stays hidden in FPS matches and accelerated simulations.

### Drivers

- **Session** shows the clock or lap target, race start requirements and driver and bot counts.
- **Timing** ranks practice and qualifying by best lap and races by progress. Switch between gap to the leader and interval to the car ahead. Race gaps are estimates while cars are moving. Green marks personal bests and purple marks the session best. Select a name to follow the car, then **My car** to return.
- Open **Live Timing** for a separate, movable timing tower. It can stay open when Race Control is closed.

### Administrators

In **Network → Access**, set an **Admin password** different from the player join password. Join with it or use `/admin <password>` on your own trusted server. Anyone with this password has full server administration rights. Administrators verified through Steam on servers with Steam authentication enabled also have access. Event registration, Web GUI access and a claimed Steam ID alone grant no privileges. The server checks every command and sends management data only to verified administrators.

- **Session** adds skip, restart, extension and announcement controls. Skip advances practice or qualifying by one scheduled session. Extend adds five minutes or one lap to the current session. Point-to-point races stay at one run. The companion shows the updated limit even if AC's own HUD retains the original target. Restart restores the scheduled limit. While waiting for drivers, an admin can bypass the minimum for one start after all connecting drivers have loaded.
- **Racecraft** changes skill, skill variance, aggression and aggression variance when you release a slider. The four quick presets change skill only. Individual grid settings take priority. Changes persist across sessions until the server stops. **Restore preset** also clears live per-bot overrides.
- **AI pace advisor** compares your median over the last two or three clean flying laps with the median of eligible bots' recent paces. It prefers the same car model and labels a mixed-grid comparison. It skips first laps, cuts, reported contacts and recoveries. Bots under manual control or with fixed skill are excluded. It suggests at most 10 skill points per adjustment. Only **Apply suggested skill** changes the grid. After a change, affected bots need fresh laps.
- **Drivers** lets you follow a car, tune one bot, restore its grid settings, stop or resume it, recover a stuck bot at a clear location, or retire it from the race. For human drivers you can send a private warning, return them to the pits, kick them or ban them. A ban persists and applies to the game owner on a shared account. Administrators are protected. Confirm disruptive actions within four seconds.

## Live Race view

`LIVE RACE` provides a server-authoritative top-down view of every active bot and connected human. Click a car marker or use the car list to select it, then clear **Full track view** to follow it. Adjust the follow-view width with its slider or the mouse wheel. Scrolling inward from the full-track camera enters the selected-car view; scrolling outward past the maximum returns to fit-to-track.

**Live timing** starts at the top right of the map. Drag its heading to move it. The chevron collapses or restores the table. The diagonal arrows expand it to show more rows and the current race lap clock. The compact view shows position, driver, completed laps and last and best lap times. Click a row to select that driver. Empty slots and spectators are excluded.

**Chat** shows public driver messages and server announcements. Type a message and press **Enter** or **Send** to broadcast it as **[Race Control]**. The box accepts up to 200 characters on a single line. Slash commands and private messages stay out of public chat.

**Connections** shows when a player joins or leaves, along with their name and grid slot. Hover over the row to see the car model. Bot changes do not count as player connections.

Both panels use the same drag, collapse and expand controls as Live Timing and start folded on small maps. Each keeps the last 100 entries for the current server run. Restarting a race preserves the logs. Restarting the server clears them. The full **Live server log** remains under **Status**.

Practice and qualifying use best valid laps. During a race, completed laps and progress around the circuit determine live positions. Finishers keep their classified order. A dash means a time is unavailable.

Selecting an active server bot opens its controls in the scrollable sidebar below Camera.

- **STOP** removes its horizontal and angular velocity every physics tick, stopping it at its current location; the button becomes green **GO**, which returns the bot to autonomous AI.
- **TELEPORT P1** relocates it about 12 metres ahead of the current physical leader on the racing spline. Teleported distance is not added to its lap tracker, so this does not award a skipped lap.
- **TAKE OVER** switches the map to a Direct3D 11 chase view and routes arrow-key or Xbox-controller input to that bot's existing rigid-body controller. Left/right or the left stick steer, Up or the right trigger accelerates, and Down/Space or the left trigger brakes. A compact HUD shows authoritative speed, protocol gear, and engine RPM. **RELEASE CONTROL** or Escape returns it to AI. While takeover is active, input, authoritative snapshots, UI polling, and rendering target 60 Hz; normal live-map monitoring retains its lower-overhead rates.

Manual input is local-only, bounded, and fails safe: if fresh input stops arriving for 750 ms, throttle is removed and full braking is applied. Takeover controls only server-owned bots; unmodified Assetto Corsa human clients remain authoritative for their own cars. The 2.5D view is a Race Control visualization of server telemetry, not the Assetto Corsa renderer.

The controls deliberately distinguish the process from the session:

- **Start live server**, **Stop server**, and **Restart server** manage the AssettoServer process.
- **Start race** selects the configured race and begins its normal grid countdown even with zero humans.
- **Stop race** broadcasts race-over, classifies unfinished participants as DNF, holds the bots, and leaves the server online.
- **Restart race** rebuilds the race state and starts a fresh countdown regardless of connected-player count.
- **Simulate race** stages the current setup and runs its bots with deterministic virtual time and no network listeners. Seed and duration are set beside the button. **Limit by** selects virtual minutes or leader laps; in Laps mode the run stops when the leading active car reaches the selected count, while normal configured race completion can still end it earlier. The **Time acceleration** slider sets a 1x-100x target and remains live while the simulation runs. A change is sent through the same local-only command channel and rebases the pacing clock, so large adjustments do not cause a catch-up burst or a long stall. Simulation remains fixed-step and can run slower than the target when the CPU cannot keep up.

The progress bar advances toward the first condition that can end the run: configured race completion, the selected leader-lap limit, or the maximum virtual-time limit. Fractional leader position provides continuous progress in Laps mode. Its remaining wall-time estimate uses the current acceleration target and is therefore approximate; a race can finish sooner than its selected maximum.

When a simulation completes, reaches its limit, or is stopped, the map is covered by its final race classification even if the server has already transitioned to practice. The table shows rank, driver and car, laps, total and best-lap time, average and top speed, contact episodes, full-stop count and stopped duration, and completed/DNF status. The summary keeps contact manifolds and server recoveries as separate fields. Accepted STOP/GO commands remain deliberate stopped-obstacle test episodes; the overview reports completed versus committed passes instead of discarding those commands as artificial data. Starting-grid time is excluded from full stops. **Back to map** dismisses the panel without discarding the result.

**Take over** replaces the flat chase approximation with a Vortice-backed Direct3D 11 scene hosted in WPF. Separate static-track and dynamic-car GPU buffers render a lit road ribbon, green terrain extending beyond the server's off-course recovery envelope, and vehicle geometry; the perspective camera, road elevation, vehicle transforms, gear, and engine RPM use authoritative AI telemetry streamed by the server. The current renderer uses deliberately simple vehicle geometry rather than pretending to load Kunos materials or meshes; this keeps simulation authority and visual asset loading separate while providing correct spatial motion, slopes, occlusion, and mouse-wheel chase distance. Gravel and other material-specific runoff require track-surface metadata that is not currently part of live telemetry and are therefore not guessed from spline geometry.

Takeover remains subject to the prepared physical track. If manual steering leaves all drivable geometry, the authoritative physics world immediately resets the car to a supported course position. A missing surface is never treated as a valid continuation at the falling body's current height.

Live control remains independent of AssettoServer's LAN HTTP port. Race Control passes a private directory inside the staged instance; AssettoServer writes `state.json` and `track.json` there and consumes single-use command files from `commands`. The optional Race Control Web GUI is a separate launcher-owned listener with its own bind address, port, and authenticated control policy described above.

The working instance directory is deliberately reused between launches. The live viewer therefore keys its track cache by both launch generation and the `track.json` file revision, and ignores empty or partial maps until a renderable replacement appears. Switching event mode, staging, launching, or restarting invalidates the cached map so both the top-down and takeover views rebuild from the current event.

## Race results

When a real race finishes, the server saves its classification and **Live** shows it: position, driver and car, team, laps, total time, gap to the winner, best lap, and result. For cars that changed drivers, every driver who drove the car is listed. The results update as the remaining cars cross the line. **Back to map** hides them, and **Race results** next to the race controls shows them again.

- **Copy** copies a readable list to paste into a chat.
- **Save CSV…** saves a spreadsheet-friendly file.

Results are also saved when Race Control stops the race, when the session moves on before everyone finishes, and when the server stops mid-race; the title then says the results are incomplete. Races where nobody completed a lap aren't saved. Each race is a JSON file under `Instances\Current\race-control-live\results` and is copied to `History` with the rest of the run when you next stage. Accelerated simulations keep their own results view.

## Content Manager interoperation

**Import latest CM preset** reads the most recently modified `server_cfg.ini` and `entry_list.ini` pair under `<Assetto Corsa>\server\presets`. A single imported entry is cloned to the two-slot minimum. Import does not modify the CM preset.

**Export new CM preset** writes a new `RACE_CONTROL_*` directory and never overwrites an existing CM preset. The native app is the authoritative editor for bot-specific options because ordinary CM presets do not model the race-bot extension.

## Files and safety

Installed editions keep mutable application data under `%LocalAppData%\AssettoServer Race Control`.
Portable ZIP editions use `Data` beneath the extracted package root, with no AppData fallback.
The directories below are relative to that data root:

- `Presets`: JSON event presets;
- `Grids`: reusable named grid favorites;
- `FpsArenas`: FPS arena bounds and safe-spawn sidecars, separate from installed tracks;
- `FpsClientPacks`: exported FPS companion client packs;
- `Instances\Current`: the single reusable runnable server;
- `History`: compact per-run configuration, logs, results, and compressed telemetry rather than duplicated server binaries and physics assets;
- `Cache\Physics`: prepared track/grid/car collision assets keyed by input and server versions;
- `Logs`: reserved for exported logs.

The current working instance contains the published server, generated configuration, the car checksum files, the selected `fast_lane.ai`, and a compressed prepared physics asset. Compact history deliberately omits the server payload, copied checksum content, and `race-physics.bin`; simulation `samples.jsonl` is retained as `samples.jsonl.gz`. Passwords are present in the locally retained generated `server_cfg.ini`, as they are in CM presets, but are excluded from the instance manifest and UI logs.

This storage model applies to newly staged runs. Legacy timestamped instance directories created by older builds are left untouched so an update never deletes user data implicitly; **Settings -> General -> Old instance folders** lists them with their size and moves the ones you select to the Windows Recycle Bin. It never lists `Instances\Current` or `History`.

The game server listens on one private IPv4 interface. **LAN / VPN** also accepts loopback and VPN overlay addresses (`100.64.0.0/10`). Internet races require a private LAN address and Steam authentication. Only public races register with Kunos. The admin dashboard stays private. Dedicated hosts can enable a [separate public player website](../AssettoServer.RaceControl.Dedicated/README.md#public-player-website) for registration and live timing. Stopping from the GUI requests a graceful shutdown before falling back to process termination after ten seconds.

## Build and publish

From a PowerShell prompt in the repository:

```powershell
dotnet test .\AssettoServer.RaceControl.Tests\AssettoServer.RaceControl.Tests.csproj -c Release
.\tools\Publish-RaceControl.ps1
```

The portable self-contained output is always replaced at `out-race-control`; publishing does not create architecture- or change-specific output folders. The root contains the single-file Race Control executable and notices, runtime/server files live under `lib`, framework localization resources live under `lang`, and documentation lives under `docs`. Source and build instructions must accompany any distributed or network-accessible modified AGPL build.

For a local installed-content smoke test using two bots at Magione:

```powershell
.\tools\Test-RaceControlLocal.ps1
```

The smoke test scans the installed catalog, stages an isolated two-slot instance, prepares its rigid-body inputs, starts it on loopback-only acceptance ports, requests graceful shutdown, and retains the logs under `.artifacts\race-control-local-acceptance`.

For repeated bot-only regression races across installed tracks, use:

```powershell
.\tools\Test-RaceBotsMatrix.ps1 -Slots 8 -Seeds 1,2,3
```

The runner uses the bundled server's network-free virtual-time mode, preserves structured per-run telemetry, and writes an aggregate report under `.artifacts\race-bot-matrix`. It never edits installed Assetto Corsa content. The local acceptance runner also supports `-SimulateRace -SimulationTimeScale 10` to verify paced live telemetry and the versioned per-car result fields. Add `-VerifyStoppedObstaclePassing` to stop the settled race leader and require another bot to steer around it, complete the pass, and gain race position before the test can pass.

### Comparing AI pace with 0.1.11

Run this block in a fresh PowerShell session for each build so the launcher and server assemblies match. First use the installed 0.1.11 directory and set `$baseline = $true`. Then use the new build and set it to `$false`.

```powershell
$baseline = $true
$build = if ($baseline) { "$env:LOCALAPPDATA\Programs\AssettoServer Race Control" } else { (Resolve-Path '.\out-race-control').Path }
$cases = @(
    @('ks_audi_r8_lms', 'ks_red_bull_ring/layout_gp', 3),
    @('bmw_z4_gt3', 'imola', 3),
    @('ks_mazda_mx5_cup', 'magione', 3),
    @('bmw_m3_e30', 'ks_nordschleife/nordschleife', 2),
    @('ks_ferrari_f2004', 'ks_zandvoort', 3)
)
foreach ($case in $cases) {
    foreach ($slots in 4,16) {
        $key = "$($case[0])-$slots"
        $options = @{ OutputRoot = ".artifacts\pace\baseline\$key" }
        if (!$baseline) {
            $options.BaselineRoot = $options.OutputRoot
            $options.OutputRoot = ".artifacts\pace\candidate\$key"
        }
        .\tools\Test-RaceBotsMatrix.ps1 @options -RaceControlBuild $build -Slots $slots `
            -CarModels $case[0] -TrackKeys $case[1] -RaceLaps $case[2] -Seeds 31,7 `
            -BotDifficulty 0.25,0.50,0.75,0.90,0.99,1 -PhysicsFidelity Balanced `
            -MaximumSimulatedMinutes 60 -SampleIntervalMs 5000 -ContinueOnError
    }
}
```

Inspect each `matrix-report.md`. With `-ContinueOnError` the script records failures and continues. Pace is the median of each driver's best lap, requiring the entire grid to finish at least two laps. A negative delta means the new build was faster. A missing baseline time means the old field did not finish cleanly enough to compare. The runner checks increasing Skill for each seed and flags slower laps, increased contact rates, recoveries or overturns, and hard physics anomalies including suspension compression over 120 mm. At 100% Skill the two GT3 checks allow 3% above the supplied Track Titan top-5% times for the [Audi](https://app.tracktitan.io/track-guides/en/ks_audi_r8_lms-ks_red_bull_ring-assettoCorsa-Track-Guide) and [BMW](https://app.tracktitan.io/track-guides/en/bmw_z4_gt3-imola-assettoCorsa-Track-Guide). For a passing test use separate output directories and replace the Skill list with `-BotDifficulty 1 -LeaderDifficulty 0.25`. Check `LeaderFinish` in the JSON report and the contact rate. The pass counter requires sustained separation and clearance behind the passer. Finishing ahead alone does not establish a clean overtake.

For live validation, run the same grid, cars, layouts, conditions and lap counts in multiplayer and single-player. Compare the AI field's median best laps separately from human results. Check the replay for side-by-side space, contact, aborted passes and recovery placement. Record the client and server versions with each result.

Use `-AllUsableTracks -FullGrid -Seeds 1 -ContinueOnError` for an installation-wide diagnostic sweep. The runner records preflight-incompatible layouts separately and does not let one failed track abort later runs.

FPS bot jump links are collision-preflighted before takeoff. An obstructed edge is quarantined for three seconds and excluded from the next path search so the bot can use an alternate walk route. A jump which lands short is recorded as a failed traversal instead of being immediately retriggered; after three repeated failures the existing safe-spawn recovery ends the loop without changing score.

## FPS audio packaging

Client pack version 41 carries 54 manifested one-shots under `extension/audio/asrc_fps`: 47
ElevenLabs-generated effects, six CC0 footsteps recorded by GboxMikeFozzy and one CC0 close AR-15/M4
shot from The Free Firearm Sound Library (`fire_assault_rifle_02.wav`). The rifle uses the approved
A audition at -1 dBFS; variants 01/03 and runtime gains are unchanged. All six boot variants
use the approved A audition with gentle EQ, edge fades and -6 dBFS peaks; generated effects keep
their -1 dBFS peaks. Source author, URLs, license, original hashes and processing are preserved in
the manifest, and generation skips sourced recordings even with `-Force`. Race Control embeds the WAV catalog,
`audio-manifest.json`, and `NOTICE.txt`; `asrc-fps-client.json` records catalog version, durations,
paths, and hashes. Staging rejects missing, duplicate, non-mono, non-PCM, non-44.1 kHz, incorrectly
peak-limited, or hash-mismatched assets. The remote model archive remains v21 because no model or
network contract changed; packet protocol remains 2 and the existing HUD bridge remains v6.
`fire_desert_eagle_03.wav` deliberately copies `_01` instead of the rejected third shot.
Its source prompt/date and `copyOf` relationship are manifested; the 54 named entries contain
53 unique sounds. Playback code, category gains and distance attenuation are unchanged.

Reliable gameplay packets own weapon fire, impacts, hurt/death, kill confirmation, pickup, and
type-specific grenade explosions. Client snapshot transitions derive locomotion, jump/landing,
traversal, reload, and equip sounds; local grenade input owns immediate prime/release feedback.
Because CSP online scripts run without filesystem I/O, the server-delivered client relays those cue
requests through `asrc.fps.audio.v1`; the installed background HUD app owns file playback. Local cues
are 2D; remote/world cues are occluded 3D with a squared camera-distance gain and a hard radius cutoff,
including 14 m footsteps. Local footsteps use a quieter 0.16 base gain, crouching halves locomotion
gain, sprinting raises it by 20%, and prone movement is silent. The app disposes the oldest entry in a bounded
64-event pool. The network packet protocol remains 2 and typed HUD bridge remains v6. Weapon fire and explosions
retain one-time logged carrier/collision fallbacks if the compatible app is unavailable; optional cues
fail silent after one relay warning. See [FPS client rendering handoff](fps-client-rendering.md) for the
per-action live-listening checklist and source gains.

## FPS playable boundaries

Client pack version 44 and HUD bridge v11 retain the optional, server-authoritative
playable-area polygon. Arena preparation reads contiguous `FPS_BOUNDARY_n`
transforms, rejects polygons that exclude a spawn, and omits outside cells from
bot navigation. Players can still cross or jump the physical fence. While
outside, both HUD paths show a large `RETURN TO PLAYABLE AREA` warning and 3-2-1
countdown over a dark red screen tint; re-entry cancels it. Expiry adds exactly one uncredited arena death
and uses the normal respawn flow. Arenas without boundary transforms retain the
existing rectangular-bounds behavior.

For an ordinary FPS connection, an available `Human` slot is selected before an
`Auto` slot; `Auto` remains the fallback and explicit slot requests still win.
The claimed actor name comes from Assetto Corsa's handshake, which Content Manager
populates from **Settings -> Content Manager -> Online -> Online name**. Releasing
an `Auto` slot restores its configured bot name before bot control resumes.

## FPS loadout selection

The join and pause-menu loadout screens use clickable pictures of all six actual weapon/equipment
assets. Cyan outlines and checkmarks identify the chosen item in each slot. Primary filters are
All, Assault Rifles, and SMGs; LMG, Sniper, and Shotgun are shown disabled. Secondary has Pistol,
with Launcher and Special shown disabled. Future items automatically enable their category and
extend its horizontal card row. Rows show two cards at a time; additional cards are reached with
left/right buttons or the mouse wheel over that row. Changing a filter never changes the selection.
Server restrictions still gate selection, and Confirm & Spawn remains explicit. During a match,
Queue for Respawn applies changes to the next life. Client pack 46 / base asset archive v22 deliver
the thumbnails; restart/re-stage the server and reconnect to receive the updated menu and images.

## FPS grenade input

Press and hold the configured lethal control (`G` by default, or Xbox `RB`) to prime and cook the
equipped grenade; release it to throw. The authoritative fuse starts at priming, continues through
the 0.28-second release animation, and carries its remaining time into the projectile. Holding past
the fuse detonates the grenade at the player's hand, bypasses spawn protection for the owner, and
applies the normal line-of-sight radial damage to everyone nearby. Frag grenades now retain a stable
surface clearance after their final bounce instead of tunnelling through the floor at low speed.
Frag damage falls off across a 7.5 m blast radius; Sticky damage falls off across 6.5 m.

## Current limits

- Race Control 0.1.6 is available as a selectable Inno Setup installer and portable ZIP editions. See [release packaging](release-packaging.md).
- Installed mod metadata can be incomplete. Such content remains visible, but validation blocks missing server checksums, AI lines, models, or bot colliders required by the selected mode.
- The cached background scan preflights race-bot spline closure/readability and physical `MODEL_*` references. Unsupported content is rejected before a server preparation process starts.
- Race Control caps the staged roster at the number of pit boxes and authored starts. If a missing or unsafe start interrupts the grid, a smaller race can use the consecutive positions before it. A race that needs the unsafe position stops with the marker name and usable count. The saved roster stays intact.
- For unusually high or slightly buried starts, the server can correct a bot's height at the original coordinates when the physical road agrees with the projected AI line. This check permits up to 6 m down or 30 cm up.
- On bridges such as DiRT 2 Battersea, the server can lift a misplaced bot start by up to 5 m if the marker is clear of the lower road, a single AI route deck matches the physical surface within 10 cm, and the heading agrees within 20 degrees. The launch path must still support the car. Bots slow for sharp crests near the start line. Assetto Corsa still handles human starts using the unchanged track files.
- The server can straighten sideways or upside-down markers in place when their forward direction agrees with the nearby AI line. If the heading cannot be verified or two grounded starts end up less than two metres apart, the grid stops before that marker.
- The server derives bounded vehicle-controller values from `ui_car.json`; exact collision geometry does not turn the server into Kunos' proprietary tyre, suspension, aero, or damage simulation.
- Internet hosting supports racing events only. Firewall setup stays under the host's control. Keep the admin dashboard on a private network.
