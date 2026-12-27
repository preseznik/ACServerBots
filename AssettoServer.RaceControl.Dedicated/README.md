# Race Control Dedicated for Linux and Windows x64

Local proof of concept based on Race Control 0.1.24. It reads a trusted racing preset, stages a private server instance, prepares physics on the host and starts AssettoServer. It accepts LAN presets only. The desktop launcher and dedicated host share staging and process management. The published Windows release is unchanged.

## Build

Use the repository's .NET SDKs and a clean output directory. Set `OUT` to an absolute path outside the game and state directories.

```bash
OUT="$HOME/racecontrol-poc"
dotnet publish AssettoServer/AssettoServer.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false -o "$OUT/server"
dotnet publish AssettoServer.RaceControl.Dedicated -c Release -r linux-x64 --self-contained true -o "$OUT/host"
```

For a Windows build, replace `linux-x64` with `win-x64`. Run the resulting `host\RaceControl.Dedicated.exe` with the same four arguments. Use a matching server build and keep both output directories outside the state directory.

## Run

Use an unprivileged user on a private test network. Keep the executable directories separate from the game files and writable state. Supply a local copy of the AC content tree with the required cars, skins, colliders, track models, AI line and weather. Keep filenames and case intact. The proof of concept includes no game content.

Save a LAN racing preset in Race Control. Use the private host interface address in the preset's `Network.BindAddress`, or loopback for local simulation. Disable UPnP and event downloads. The command replaces the two Windows root paths in memory. It leaves the preset file unchanged.

```bash
cd "$OUT"
chmod u+x host/RaceControl.Dedicated server/AssettoServer
umask 077
host/RaceControl.Dedicated "$HOME/event.json" "$HOME/ac" "$OUT/server" "$HOME/race-state"
```

Use a new empty state directory for each instance. Subsequent runs reuse the same directory and physics cache. Only one host may use it at a time. The staged preset can contain passwords, so keep this directory private. The live state is in `Instances/Current/race-control-live/state.json` under the state directory. Use Ctrl+C or Linux SIGTERM to request a graceful shutdown.

## Web administration

The four-argument command runs without a browser listener and exits when the server exits. Add `--web 8772` to keep the dashboard running independently, even when an admin stops the game server. The web port must be separate from the game's TCP and HTTP ports.

Generate a random 32-byte key once, keep it in a password manager and provide its 64 hexadecimal characters through `ASRC_WEB_ADMIN_KEY`. For example, generate a key on a trusted machine with `openssl rand -hex 32`. The host rejects a missing or malformed key before it starts a web-enabled server. Do not put keys in your preset or command-line arguments.

```bash
read -rsp 'Admin key: ' ASRC_WEB_ADMIN_KEY
export ASRC_WEB_ADMIN_KEY
host/RaceControl.Dedicated "$HOME/event.json" "$HOME/ac" "$OUT/server" "$HOME/race-state" --web 8772
unset ASRC_WEB_ADMIN_KEY
```

Open `http://127.0.0.1:8772/`, choose **Admin**, and enter the key. To manage another machine with SSH access, forward the same loopback port and open that URL on your computer.

```bash
ssh -N -L 127.0.0.1:8772:127.0.0.1:8772 operator@server
```

The dedicated listener only binds to loopback. Keep the port private. The listener uses HTTP and rejects forwarded headers and mismatched hosts or origins. Use an encrypted tunnel for remote access. The game server still uses the private address in the event preset.

Optionally set `ASRC_WEB_ADMIN_STEAM_IDS` to a comma-separated list of trusted SteamID64 values before starting the host. Listed operators can use Steam sign-in on **Players**. A key login alone cannot register a player. Steam sign-in for the dashboard is independent of game server authentication.

Administrator sessions last two hours. Sign out on shared devices. The Admin page shows host and server state, the current grid counts, controls and the last 20 admin actions in memory. Server logs also record the action and outcome. Key sign-ins share the label “Operator”. To revoke a key, restart the host with a new one. Stopping only the game server leaves the dashboard sessions intact.

The desktop **WEB GUI** button issues a single-use two-minute code for a loopback listener. The dedicated key flow works independently of the desktop application.

## Verify

1. Confirm the expected slot count, car checksum count and server startup in the log.
2. Connect from Windows using the configured IP and HTTP port. Check the selected model, checksum success, CSP handshake and active human slot in the live state.
3. Stop the host and verify a clean exit. Restart with the same preset and check the physics cache hit.
4. For a bot-only race, disable practice and qualifying, enable bots and use Auto slots. After staging and stopping the host, run the simulator in the staged directory.

```bash
cd "$HOME/race-state/Instances/Current"
./AssettoServer --preset race-control --simulate-race \
  --simulation-output "$HOME/race-results" --simulation-seed 1234 \
  --simulation-max-minutes 24 --simulation-max-wall-seconds 220 --simulation-sample-ms 250
```

Preset editing remains in the desktop launcher. This preview has no Steam-authenticated public hosting, auto-update service or FPS support. The server still targets .NET 9 and carries the existing YamlDotNet advisory. Keep it off public networks.
