# Race Control Dedicated for Linux and Windows x64

Race Control 0.1.32 dedicated server preview for LAN, unlisted and public races. It reads a trusted racing preset, stages a private server instance, prepares physics on the host and starts AssettoServer. The desktop launcher and dedicated host share staging and process management.

Under **Presets → Sessions**, select at least one of **Practice**, **Qualifying** and **Race**. The server runs the selected sessions in that order. Unchecked sessions keep their saved durations or lap count. Stop the game server, choose **Save and apply**, then start it to use the new schedule.

## Optional history and chat

Stop the race server in the admin Web GUI and open **Leaderboards → Settings**. Session history, public sharing and in-game chat logging are separate and off by default. Save settings and launch the event again. The default minimum is one human driver. Spectators and idle connections do not count. With history enabled, Steam players can see their own verified results by default. Public sharing allows anyone with player website access to see recorded driver names and results.

The state directory holds `Leaderboards.sqlite`. Set retention in days for both sessions and chat across all seasons or leave zero for unlimited storage. Inform players before enabling recording. Only admins can read the stored chat log. Use **Download backup** to export all recorded data, including private identifiers and chat. Protect these files. Restoring replaces the archive and turns off public sharing and chat logging.

In **Leaderboards → Settings**, choose an automatic backup interval in hours (zero disables it) and keep 1–100 copies. The private Web service checks every minute and writes a first backup when due. **Back up now** shares the same retention limit. Keep a separate download off the server. Server backups live in `HistoryBackups` under the state folder. Stop the game before restoring. Restore replaces history and settings, keeps the local backup schedule, and turns off public history sharing and chat logging.

**Championship** scores completed races for one season. Set points from first place down in **Settings**. The default table awards 25, 18, 15, 12, 10, 8, 6, 4, 2 and 1. Changes rescore the current season. New seasons inherit the rules. Overall positions count even if AI drivers are hidden. Each co-driver gets the car's points. A retirement earns zero. Wins, podiums and then name break ties. Personal-only access hides other drivers and the championship.

## Windows x64 dedicated package

In Windows Setup, choose **Dedicated server only** or **Everything**, then open **Race Control Dedicated** from Start. For the commands below, open PowerShell in the installation's `lib` directory. If using the dedicated ZIP instead, extract it to a new folder and run `host\RaceControl.Dedicated.exe` from there.

The first run asks for a racing preset JSON saved in the desktop launcher, a private AC folder containing `content`, a Web GUI address and a port. Press Enter for local access on port 8772. Choose a listed LAN IP for HTTPS access by players and administrators. The host generates a private admin key and saves your choices. LAN events start immediately. Confirm Internet events in the Web GUI. Open the same executable again to reuse them.

On the server PC, open the desktop launcher's **Settings → Web GUI → Copy admin key**. For a custom state folder, click **Choose folder** first. Paste the key into the dashboard. The desktop launcher's own Web GUI still uses a one-time code.

Alternatively, run these commands from the extracted directory in PowerShell. Use `--setup` to configure without starting and `--run` to start with saved settings.

```powershell
.\host\RaceControl.Dedicated.exe --setup
.\host\RaceControl.Dedicated.exe --show-admin-key
.\host\RaceControl.Dedicated.exe --run
```

The default state folder is `%LOCALAPPDATA%\RaceControl.Dedicated`. Append a custom state path to each command for additional instances. To replace a key, stop that instance, run `.\host\RaceControl.Dedicated.exe --regenerate-admin-key`, then show or copy the replacement and restart. Never post the key in chat or logs.

## Linux x64 package

Build on Windows or Linux with Python 3.11+ and the repository's .NET SDKs. From the repository root, run `python tools/build-race-control-linux.py dist/linux`. This creates a preview tarball and a SHA-256 file. Both runtimes are included. The archive excludes game content, FPS asset packs, presets and credentials.

### First installation

Use a private x86-64 glibc host running systemd 247 or newer. Tested on Ubuntu 24.04 with the standard system utilities including Bash, GNU coreutils, find, flock and useradd. Use a trusted package. Compare its SHA-256 with the build receipt before installing. Extract on a Linux filesystem in a private directory.

Prepare a LAN racing preset with the correct private `Network.BindAddress`, UPnP off and downloads off. Supply a separate AC root containing only the cars, tracks and weather you need. The installer copies those three directories into a private, writable library. Include `system/data/surfaces.ini` in the AC root to check global surfaces too. For an existing installation, place a matching copy at `/var/lib/race-control/ac/system/data/surfaces.ini` readable by the service account. It rejects symlinks. Allow disk space for both the content copy and the staged instance.

```bash
pkg=RaceControl-Dedicated-0.1.32-preview-linux-x64
sha256sum -c "$pkg.tar.gz.sha256"
tar -xzf "$pkg.tar.gz"
sudo "$pkg/install.sh" --setup
sudo /opt/race-control/current/install.sh --show-admin-key
sudo systemctl enable --now race-control.service
sudo journalctl -u race-control.service -f
```

Enter absolute paths for the preset and the AC folder. Use the local defaults or choose a listed private IP and a web port for HTTPS. The installer generates a 64-digit hexadecimal key. The service reads it using systemd credentials. The unattended command `sudo "$pkg/install.sh" "$HOME/event.json" "$HOME/ac"` still uses loopback. Never expose the dashboard port to the internet.

To rotate a managed key, run the following on the server. Stopping the service ends the race and revokes existing browser sessions.

```bash
sudo systemctl stop race-control
sudo /opt/race-control/current/install.sh --regenerate-admin-key
sudo /opt/race-control/current/install.sh --show-admin-key
sudo systemctl start race-control
```

- Edit `/etc/race-control/event.json` for the event loaded on service start. Set `ASRC_WEB_PORT` or optional `ASRC_WEB_ADMIN_STEAM_IDS` in `/etc/race-control/host.env`. Restart the service after changes.
- The private library is in `/var/lib/race-control/ac/content`. Presets, physics caches, staged files and logs are in `/var/lib/race-control/runtime`. Protect backups of both `/etc/race-control` and `/var/lib/race-control`.
- **Stop server** in the GUI leaves the dashboard running. `sudo systemctl stop race-control` stops both processes. Check `sudo journalctl -u race-control -b` on errors. After correcting repeated startup failures use `sudo systemctl reset-failed race-control` and start again.
- To upgrade, verify and extract the next archive, stop the service, run `sudo ./install.sh --upgrade` from the new extracted directory, then run `sudo systemctl start race-control`. This switches `/opt/race-control/current` and updates the unit while preserving the library, configuration, key and state. Previous build directories remain under `/opt/race-control`. To roll back, run the earlier archive's installer with `--upgrade` while stopped. Restore compatible backups if needed.
- To retire a host, use `sudo systemctl disable --now race-control`. This leaves all files and the service account in place.

## Optional automatic Linux updates

Managed installations include a disabled systemd timer. Use Python 3.11 or later. Back up configuration, content and runtime data first. These commands check the latest stable GitHub release, enable nightly checks around 04:00 local time and display the update log.

```bash
sudo /opt/race-control/update.py --check
sudo systemctl enable --now race-control-update.timer
sudo journalctl -u race-control-update.service
```

Run `sudo /opt/race-control/update.py --update` for an immediate check. The updater verifies the release digest and archive checksums, then checks again for connected drivers before stopping the service. It defers if the game is stopped, telemetry is stale or Internet hosting needs manual confirmation. A successful restart requires fresh game telemetry and the Web listener. Startup failure restores the previous binaries. The updater keeps prior builds under `/opt/race-control`. Monitor free space.

For manual rollback, disable the timer first so the next check does not reapply the release. Wait for drivers to disconnect. Stop the service first if the race requires manual confirmation. Rollback switches builds without restoring older data.

```bash
sudo systemctl disable --now race-control-update.timer
sudo /opt/race-control/update.py --rollback
sudo systemctl start race-control
```

## Manual build

Use the repository's .NET SDKs and a clean output directory. Set `OUT` to an absolute path outside the game and state directories.

```bash
OUT="$HOME/racecontrol-poc"
dotnet publish AssettoServer/AssettoServer.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=false -o "$OUT/server"
dotnet publish AssettoServer.RaceControl.Dedicated -c Release -r linux-x64 --self-contained true -o "$OUT/host"
```

For a Windows build, replace `linux-x64` with `win-x64`. Run the resulting `host\RaceControl.Dedicated.exe` with the same four arguments. Use a matching server build and keep both output directories outside the state directory.

## Run

Use an unprivileged user on a private test network. Keep the executable directories separate from the game files and writable state. Supply a local copy of the AC content tree with the required cars, skins, colliders, track models, AI line and weather. Keep filenames and case intact. The package includes no game content.

Save a LAN racing preset in Race Control. Use the private host interface address in the preset's `Network.BindAddress`, or loopback for local simulation. Disable UPnP and event downloads. The command replaces the two Windows root paths in memory. It leaves the preset file unchanged.

```bash
cd "$OUT"
chmod u+x host/RaceControl.Dedicated server/AssettoServer
umask 077
host/RaceControl.Dedicated "$HOME/event.json" "$HOME/ac" "$OUT/server" "$HOME/race-state"
```

Use a new empty state directory for each instance. Subsequent runs reuse the same directory and physics cache. Only one host may use it at a time. The staged preset can contain passwords, so keep this directory private. The live state is in `Instances/Current/race-control-live/state.json` under the state directory. Use Ctrl+C or Linux SIGTERM to request a graceful shutdown.

## Web administration

**Admin** shows host and game uptime, game CPU and memory, data disk usage and recent error categories. CPU appears after two samples. Check the host log for details. With the game stopped, **Save and apply** in **Presets** or **Grid** saves the edits and selects the event for the next launch. If application fails, the saved preset remains available.

The four-argument command runs without a browser listener and exits when the server exits. Add `--web 8772` to keep the dashboard running independently, even when an admin stops the game server. The web port must be separate from the game's TCP and HTTP ports.

With the manual four-path command and `--web`, the host automatically creates `admin-key` in the state directory. Use `--show-admin-key STATE_DIR` to view it and `--regenerate-admin-key STATE_DIR` while stopped to rotate it. If you explicitly set `ASRC_WEB_ADMIN_KEY`, the manual command uses your 64 hexadecimal digits instead. That override is never saved or printed. Do not put keys in presets or command-line arguments.

```bash
host/RaceControl.Dedicated "$HOME/event.json" "$HOME/ac" "$OUT/server" "$HOME/race-state" --web 8772
```

Open `http://127.0.0.1:8772/admin` and enter the key. To manage another machine with SSH access, forward the same loopback port and open that URL on your computer.

```bash
ssh -N -L 127.0.0.1:8772:127.0.0.1:8772 operator@server
```

The default listener uses HTTP on loopback. The game server uses the address in the event preset independently. The dashboard rejects forwarded headers and mismatched hosts or origins.

For loopback HTTP only, optionally set `ASRC_WEB_ADMIN_STEAM_IDS` to a comma-separated list of trusted SteamID64 values before starting the host. Listed operators can use Steam sign-in on **Players**. A key login alone cannot register a player. Steam sign-in for the dashboard is independent of game server authentication.

Administrator sessions last two hours. Sign out on shared devices. The Admin page shows host and server state, the current grid counts, controls and the last 20 admin actions in memory. Server logs also record the action and outcome. Key sign-ins share the label “Operator”. To revoke a key, restart the host with a new one. Stopping only the game server leaves the dashboard sessions intact.

The desktop **WEB GUI** button issues a single-use two-minute code for a loopback listener. The dedicated key flow works independently of the desktop application.

## Automatic game binding (DHCP)

Windows and Linux dedicated hosts use a fixed game address by default. Stop the game server in **Admin**, open **Network**, select the adapter's current private IPv4 address, enable **Automatic game binding (DHCP)**, save and start. This is a host setting shared by all racing presets. Internet hosting still requires explicit approval for automatic startup.

The host remembers the adapter ID, hardware address and subnet. If the original address disappears, a single replacement on that adapter and subnet can be used. The host checks every five seconds, waits for an address at startup and restarts the event on a changed address once live telemetry shows no connected drivers. A restart resets the session. A manual stop stays stopped. Check **Network status** and the host log for address changes. After an adapter replacement or subnet change, select the new address explicitly.

The admin listener stays on its configured HTTPS address. If that address is unavailable, use the local key sign-in at `http://127.0.0.1:8772/admin` on the host, or reach it through an SSH tunnel using the configured port. The HTTPS listener returns when the configured IP becomes available. The host never issues a replacement certificate or enables public Web access automatically. Keep a DHCP reservation for stable admin access and router forwarding. Check forwarding after any address change.

## Optional direct LAN administration

The wizard generates a self-signed certificate for the selected LAN address, valid for one year. Check the SHA-256 fingerprint shown during setup before trusting it. Only distribute `web.cer`. Keep `web.pfx` and `admin-key` private. Files are in the state folder for a manual installation or `/etc/race-control` for systemd. The wizard never changes OS trust settings. Rerunning the standalone wizard generates a fresh LAN certificate and preserves the admin key. For a managed installation, replace the PFX before expiry and restart the service.

### Advanced manual configuration

Set `ASRC_WEB_BIND_ADDRESS` to a specific private IPv4 address on the host. Set `ASRC_WEB_CERTIFICATE` to a passwordless PFX containing the TLS certificate and private key. The certificate must be in date and include the exact IP as a subject alternative name. Restrict the PFX to the service account and keep it outside the game library. Use a certificate trusted by your admin devices. Never forward the dashboard port to the internet.

Share the HTTPS address with drivers on the trusted LAN or VPN. A non-loopback bind without a usable certificate stops startup. To return to loopback HTTP, remove both settings and restart the host.

- **Spectators** can open `/` to see the live session, map, standings and event overview.
- **Drivers** can open `/#players`, sign in through Steam and register, update their entry or withdraw. Only administrators see other drivers’ Steam IDs. Steam sign-in needs internet access on the host and the browser.
- **Administrators** use `/admin` with the dedicated key. The management API uses the `/admin/api/v1/` prefix. The HTTPS player and admin sessions are separate even in the same browser. Never give drivers the admin key.

On Windows set these variables before running the dedicated host with `--web 8772`.

```powershell
$env:ASRC_WEB_BIND_ADDRESS = '192.168.1.25'
$env:ASRC_WEB_CERTIFICATE = 'C:\Racing\private\web.pfx'
```

On Linux, copy your PFX into the private configuration directory and run `sudo systemctl edit race-control.service`.

```bash
sudo install -m 0600 web.pfx /etc/race-control/web.pfx
sudo systemctl edit race-control.service
```

Add these lines to the override, replacing the example address with your host's LAN IP.

```ini
[Service]
LoadCredential=web.pfx:/etc/race-control/web.pfx
Environment=ASRC_WEB_BIND_ADDRESS=192.168.1.25
Environment=ASRC_WEB_CERTIFICATE=%d/web.pfx
```

Run `sudo systemctl restart race-control`. Open `https://192.168.1.25:8772/` using the configured IP and port. If you use a self-signed certificate, verify its fingerprint independently before trusting it. Replace the PFX and restart the service before expiry.

## Public player website

Off by default on Windows and Linux dedicated hosts. The private dashboard keeps its own port (normally 8772). Keep that port accessible only on loopback, your LAN or a private VPN. **Never forward the dashboard port or put it behind your public proxy.** Enabling a website is independent of Kunos listing and game port forwarding.

1. Choose a dedicated DNS hostname such as `race.example.com` and point it at your public HTTPS endpoint. In the private dashboard, open **Network → Public player website**. Enter the full external address, for example `https://race.example.com`. Include a nonstandard external port if needed. Use a hostname without a path.
2. Choose one TLS setup below. The local player port defaults to 8773 and must be separate from the dashboard and game ports. Click **Enable website**. Only this listener serves the public site. It has no admin login, editor, content management or server control routes.
3. In **Presets**, enable **Open registration**, save and apply the event while the game server is stopped. Anyone who can reach the player site can see the race, live timing and roster. Steam sign-in is required to register or change an entry. Share the link or QR code from **Network**. Steam returns to the configured site at `/auth/steam/callback`.
4. Check the link from another network, such as a phone with Wi-Fi off. Verify the trusted certificate, Steam return, event and live map. Check that `/admin` on this hostname returns 404. The listener status alone cannot verify DNS or router reachability.

**Local HTTPS reverse proxy** — Run the proxy on the same host. Forward TCP 443 to the proxy. The player listener accepts HTTP only on 127.0.0.1 in this mode. Preserve the external Host header including any nonstandard port. Forwarding headers do not determine the website address. An example Caddyfile for automatic TLS follows.

```caddyfile
race.example.com {
    reverse_proxy 127.0.0.1:8773
}
```

**Direct HTTPS certificate** — Install a current passwordless PFX with a private key, certificate chain and the website's DNS name in its subject alternative names. Put it at `players.pfx` in the host state folder or set `ASRC_PLAYER_CERTIFICATE` to its absolute path before starting the host. Limit file access to the service account. For systemd you can use a service override with the following lines and restart the service after installing or renewing the certificate.

```ini
[Service]
LoadCredential=players.pfx:/etc/race-control/players.pfx
Environment=ASRC_PLAYER_CERTIFICATE=%d/players.pfx
```

Select the host's LAN IPv4 address and forward the external HTTPS port to the player's TCP port, for example 443 to 8773. Renew direct certificates before expiry and reload them by restarting the host or disabling and enabling the website.

**Disable website** disconnects visitors and removes the persisted setting. A host restart otherwise restores the public listener from `player-website.json` in the state folder. If the certificate or listener fails, use the private dashboard to check the error. To disable while offline, remove that settings file with the host stopped.

## Internet races

1. Install the Steam server runtime on the host. Windows can use an installed Steam client. On Linux, run [SteamCMD](https://developer.valvesoftware.com/wiki/SteamCMD) once with `+quit` as a regular user. For the systemd installation, copy its 64-bit library into the service account's home. From the SteamCMD directory run the following commands.

   ```bash
   sudo -u race-control mkdir -p /var/lib/race-control/.steam/sdk64
   sudo -u race-control tee /var/lib/race-control/.steam/sdk64/steamclient.so < linux64/steamclient.so >/dev/null
   ```

   For a manual host, use `~/.steam/sdk64/steamclient.so` under the account running the server. Keep that library up to date with SteamCMD.

2. Sign in as an admin. Stop the game server under **Admin**. Open **Network** and select **Internet — Unlisted** for direct invites or **Internet — Public** to request a Kunos lobby listing. Both modes require Steam ticket validation. Drivers should use Content Manager’s Join dialog and current CSP. The admin dashboard must stay on loopback or private HTTPS.
3. Choose the server's LAN IPv4 address. Allow and forward only the game ports to that address. Defaults are TCP and UDP 9600 and HTTP over TCP 8081. UPnP is optional. Never forward the dashboard port. Set an optional join password and a different in-game admin password. Blank fields keep stored passwords. Use **Remove password** to clear one.
4. Save, then start the race from **Admin** and confirm the visibility and forwarding settings. In **Network**, check Steam, the public address, lobby response and mapping status. **Test connectivity** tests local TCP, UDP discovery and HTTP. Verify inbound access with a driver on another network. A rejected listing can indicate router, firewall or carrier NAT restrictions.
5. The dedicated host restores the last applied event and network settings after restart. Internet events wait for admin confirmation unless you explicitly enable automatic hosting under **Network**. This option applies to subsequent event selections. LAN events start automatically. If you replace the original preset file with different contents or switch content roots, that selection no longer applies.

Keep the state directory private. The applied snapshot in `active-event.json` includes game passwords. To reset the selection, stop the host and move this file out of the state directory. On systemd it is under `/var/lib/race-control/runtime`. The original preset stays unchanged.

## Manage an event

1. Sign in at `/admin` and open **Presets**. The browser remembers the last saved preset you opened. **Applied on host** identifies the event drivers see. **View applied event** opens that copy even if you have edited or deleted its saved preset. To accept entries, enable **Open registration** and optionally add a note for drivers. Set the name, circuit, weather, session lengths and bot settings. Zero minutes skips practice or qualifying.
2. Open **Grid** to arrange entrants, choose skins and roles, reserve seats with Steam IDs, or auto-fill by car class. **Content** lists installed cars, physics, skins, layouts, pit capacity and AI lines. Use **Add to grid** or **Use track** to change the draft.
3. Save the draft while the current race runs. **Save changes** updates the open preset. If a new draft matches an existing name, choose **Overwrite**, **Make a copy** or **Cancel**. Names ignore capitalization and surrounding spaces. **Save copy** keeps your edits in a separate preset with a unique name.
4. Stop the game server under **Admin**, choose **Apply to host** under **Presets**, then launch from **Admin**. Applying saves the selected grid and race settings on the dedicated host. Network settings remain with the host. Editing a draft does not change the active event. Saved presets remain under `Presets` in the state directory.

**Saved changes not applied** means the next launch will still use the previously applied event and grid. Stop the game server in **Admin**, choose **Apply to host** in **Presets** or **Grid**, then start the server. Use **View applied event** to check the current selection.

Use **Presets → Manage presets** to open, rename, duplicate or delete a saved race. **Duplicate** copies the last saved grid and settings. Delete requires confirmation and leaves the applied host event unchanged. If another operator changes a preset, refresh the list before trying again.

### Manage the dedicated content library

Open **Content** as an administrator. Choose **Cars** or **Tracks** and search by name or folder ID. A track folder includes every layout. Use a private, writable content directory for the host.

1. **Back up** a server folder with **Download ZIP**, even while the game is running. The host needs free space to prepare the archive. Check the saved ZIP before removing the original.
2. **Transfer** from another PC by stopping the game under **Admin** and choosing **Choose content folder** under **Content**. Select the local `assettocorsa/content` directory. The browser lists cars and tracks locally with previews. Select the folders you want and click **Upload selected**. The browser sends only the selected folders, one at a time. Already installed IDs are protected.

   On supported browsers, this site remembers the folder in the current browser profile. Open **Content** to rescan it. Click **Reconnect** if read permission has expired. To reconnect automatically, select **Allow on every visit** when your browser offers it. Use **Choose once** for a temporary folder, or **Disconnect** to forget the saved selection. Browsers without folder persistence require a new selection each visit.

3. **Delete** removes one server folder, including its skins or layouts. Stop the game first. The dialog offers a backup and requires a separate confirmation. Update any presets that reference removed items. If the startup preset is missing a car or track on restart, the Web GUI stays available for recovery.

**Install ZIP** accepts a single new `content/cars/id/` or `content/tracks/id/` folder. Use letters, digits, underscores and hyphens for the folder ID. Include physics and skins for cars or models for tracks. Each upload is limited to 2 GiB of files and 10,000 entries, with a 1 GiB limit for ZIP uploads. Folder transfers report skipped hidden or unsupported files. ZIP imports reject unsupported files, scripts, links and overwrites. Backups preserve all regular files. For an archive outside the import limits, restore the trusted folder directly on the host while the game is stopped and select **Rescan**. Install matching client content separately.

The Windows launcher can browse and rescan its local library. Use Content Manager for local installation. FPS and Content Manager download approvals still require the desktop launcher.

## Verify

1. Confirm the expected slot count, track and car checksum counts, and server startup in the log. For standard Monza with global surfaces installed, expect three track checksums. These cover the model list, track surface data and global surfaces. They do not verify all geometry or textures. Check the log for the exact paths on custom layouts.
2. Connect from Windows using the configured IP and HTTP port. Check the selected model, checksum success, CSP handshake and active human slot in the live state.
3. Stop the host and verify a clean exit. Restart with the same preset and check the physics cache hit.
4. For a bot-only race, disable practice and qualifying, enable bots and use Auto slots. After staging and stopping the host, run the simulator in the staged directory.

```bash
cd "$HOME/race-state/Instances/Current"
./AssettoServer --preset race-control --simulate-race \
  --simulation-output "$HOME/race-results" --simulation-seed 1234 \
  --simulation-max-minutes 24 --simulation-max-wall-seconds 220 --simulation-sample-ms 250
```

This preview has no auto-update service or FPS support. The game server still targets .NET 9. Keep the admin dashboard and service credentials private.
