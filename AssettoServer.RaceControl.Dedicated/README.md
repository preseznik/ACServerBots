# Race Control Dedicated for Linux x64

Local proof of concept based on Race Control 0.1.24. It reads a trusted racing preset, stages a private server instance, prepares physics on Linux and starts AssettoServer. It accepts LAN presets only. The Windows launcher and the published Windows release are unchanged.

## Build

Use the repository's .NET SDKs and a clean output directory. Set `OUT` to an absolute path outside the game and state directories.

```bash
OUT="$HOME/racecontrol-poc"
dotnet publish AssettoServer/AssettoServer.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false -o "$OUT/server"
dotnet publish AssettoServer.RaceControl.Dedicated -c Release -r linux-x64 --self-contained true -o "$OUT/host"
```

## Run

Use an unprivileged user on a private test network. Keep the executable directories separate from the game files and writable state. Supply a local copy of the AC content tree with the required cars, skins, colliders, track models, AI line and weather. Keep filenames and case intact. The proof of concept includes no game content.

Save a LAN racing preset in Race Control. Use the private Linux interface address in the preset's `Network.BindAddress`, or loopback for local simulation. Disable UPnP and event downloads. The command replaces the two Windows root paths in memory. It leaves the preset file unchanged.

```bash
cd "$OUT"
chmod u+x host/RaceControl.Dedicated server/AssettoServer
umask 077
host/RaceControl.Dedicated "$HOME/event.json" "$HOME/ac" "$OUT/server" "$HOME/race-state"
```

Use a new empty state directory for each instance. Subsequent runs reuse the same directory and physics cache. Only one host may use it at a time. The staged preset can contain passwords, so keep this directory private. The live state is in `Instances/Current/live/state.json` under the state directory. Send SIGTERM to the host to request a graceful shutdown.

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

This preview has no web administration, Steam-authenticated public hosting, auto-update service or FPS support. The server still targets .NET 9 and carries the existing YamlDotNet advisory. Keep it off public networks.
