"use strict";

const adminBase = /^\/admin\/?$/i.test(location.pathname) ? "/admin" : "";
const playerPage = document.body.classList.contains("player-page");

const ui = {
  connection: document.querySelector(".connection"),
  serverState: document.getElementById("server-state"),
  webAddress: document.getElementById("web-address"),
  updatedAt: document.getElementById("updated-at"),
  liveTitle: document.getElementById("live-title"),
  metricSession: document.getElementById("metric-session"),
  metricTrack: document.getElementById("metric-track"),
  metricTimeLabel: document.getElementById("metric-time-label"),
  metricTime: document.getElementById("metric-time"),
  metricTargetLabel: document.getElementById("metric-target-label"),
  metricTarget: document.getElementById("metric-target"),
  metricActive: document.getElementById("metric-active"),
  metricThemeCard: document.getElementById("metric-theme-card"),
  metricTheme: document.getElementById("metric-theme"),
  mapTitle: document.getElementById("map-title"),
  mapCaption: document.getElementById("map-caption"),
  mapEmpty: document.getElementById("map-empty"),
  canvas: document.getElementById("live-map"),
  rosterCaption: document.getElementById("roster-caption"),
  rosterBody: document.getElementById("roster-body"),
  launcherStatus: document.getElementById("launcher-status"),
  joinPanel: document.getElementById("join-panel"),
  joinSummary: document.getElementById("join-summary"),
  copyJoinAddress: document.getElementById("copy-join-address"),
  copyJoinLink: document.getElementById("copy-join-link"),
  sessionControlTitle: document.getElementById("session-control-title"),
  environmentPanel: document.getElementById("environment-panel"),
  environmentWeather: document.getElementById("environment-weather"),
  environmentTime: document.getElementById("environment-time"),
  applyEnvironment: document.getElementById("apply-environment"),
  selectedPlayerPanel: document.getElementById("selected-player-panel"),
  selectedPlayer: document.getElementById("selected-player"),
  selectedPlayerCaption: document.getElementById("selected-player-caption"),
  selectedPlayerType: document.getElementById("selected-player-type"),
  selectedPlayerHealth: document.getElementById("selected-player-health"),
  selectedPlayerScore: document.getElementById("selected-player-score"),
  toast: document.getElementById("toast"),
  viewerNote: document.getElementById("viewer-note"),
  accountStatus: document.getElementById("account-status"),
  steamSignIn: document.getElementById("steam-sign-in"),
  signOut: document.getElementById("sign-out"),
  eventTitle: document.getElementById("event-title"),
  eventWhen: document.getElementById("event-when"),
  eventTrack: document.getElementById("event-track"),
  eventState: document.getElementById("event-state"),
  eventCount: document.getElementById("event-count"),
  eventNote: document.getElementById("event-note"),
  registrationPanel: document.getElementById("registration-panel"),
  registrationTitle: document.getElementById("registration-title"),
  registrationForm: document.getElementById("registration-form"),
  regName: document.getElementById("reg-name"),
  regTeam: document.getElementById("reg-team"),
  regCar: document.getElementById("reg-car"),
  regSubmit: document.getElementById("reg-submit"),
  regWithdraw: document.getElementById("reg-withdraw"),
  playerRoster: document.getElementById("player-roster"),
  playerRosterCaption: document.getElementById("player-roster-caption"),
};

let status = null;
let track = null;
let controlToken = "";
let actionPending = false;
let toastTimer = 0;
let selectedPlayerId = null;
let environmentDirty = false;
let pendingEnvironment = null;
let me = null;
let playerEvent = null;
let registrationDirty = false;
let registrationPending = false;

const adminForm = document.getElementById("admin-form");
const adminSecret = document.getElementById("admin-secret");
const adminError = document.getElementById("admin-error");
const adminLog = document.getElementById("admin-actions");
const adminSignOut = document.getElementById("admin-logout");
let adminDetails = null;

adminSignOut.addEventListener("click", signOut);
adminForm.addEventListener("submit", async event => {
  event.preventDefault();
  const submit = adminForm.querySelector("button");
  submit.disabled = true;
  adminError.textContent = "";
  try {
    const response = await fetch("/auth/admin", {
      method: "POST",
      headers: { "X-ASRC-Admin": adminSecret.value.trim() },
    });
    if (!response.ok) {
      adminError.textContent = response.status === 429
        ? "Too many attempts. Try again in a minute." : "Sign-in failed. Check your key or request a new code.";
      return;
    }
    await Promise.all([pollPlayers(), pollStatus()]);
    await pollAdmin();
  } catch {
    adminError.textContent = "Could not reach Race Control.";
  } finally {
    adminSecret.value = "";
    submit.disabled = false;
  }
});

async function pollAdmin() {
  if (!controlToken || !document.getElementById("view-admin").classList.contains("active")) return;
  const token = controlToken;
  try {
    const data = await fetchJson("/api/v1/admin");
    if (token !== controlToken) return;
    adminDetails = data;
    const errors = [...(data.game?.errors || [])];
    if (data.backupError) errors.unshift(data.backupError);
    document.getElementById("admin-errors").replaceChildren(...(errors.length ? errors : ["No recent errors."]).map(message => {
      const row = document.createElement("div");
      row.textContent = message;
      return row;
    }));
    adminLog.replaceChildren(...data.activity.map(item => {
      const row = document.createElement("li");
      if (!item.accepted) row.className = "rejected";
      for (const value of [new Date(item.at).toLocaleTimeString(), item.actor,
        item.action.replaceAll("-", " "), item.accepted ? "Accepted" : "Rejected"]) {
        const cell = document.createElement("span");
        cell.textContent = value;
        row.append(cell);
      }
      return row;
    }));
    renderAdmin();
  } catch {
    if (token === controlToken) {
      adminDetails = null;
      adminLog.replaceChildren();
      renderAdmin();
    }
  }
}

function renderAdmin() {
  const loggedIn = Boolean(controlToken && adminDetails);
  document.getElementById("admin-console").hidden = !loggedIn;
  document.getElementById("admin-login").hidden = loggedIn;
  adminSignOut.hidden = !loggedIn;
  if (!loggedIn) {
    const mode = me?.adminLogin;
    document.getElementById("key-help").hidden = mode !== "key";
    adminForm.hidden = !mode || mode === "steam" || Boolean(controlToken);
    document.getElementById("admin-label").textContent = mode === "code" ? "ONE-TIME CODE" : "ADMIN KEY";
    document.getElementById("admin-help").textContent = controlToken || !mode ? "Checking access…"
      : mode === "code" ? "Open Web GUI from the desktop launcher. Enter the code shown there within two minutes."
      : mode === "key" ? "Enter the private admin key configured on the dedicated host."
      : "For remote administration, connect over the configured VPN and sign in through Steam on Players with a listed administrator account.";
    return;
  }

  const launcher = status.launcher;
  const cars = status.live?.cars || [];
  const players = cars.filter(car => car.isConnected && !car.isBot).length;
  const bots = cars.filter(car => car.isBot).length;
  const text = (id, value) => { document.getElementById("admin-" + id).textContent = value; };
  text("host-type", adminDetails.host.toUpperCase() + " HOST");
  text("host", adminDetails.platform);
  const {game,diskFree,diskTotal} = adminDetails;
  text("game-time", game?.started ? formatDuration(Date.parse(status.generatedAt) - Date.parse(game.started), true) : "—");
  text("cpu", game?.cpuPercent == null ? "—" : game.cpuPercent.toFixed(1) + "%");
  text("memory", game?.memory ? Math.round(game.memory / 1048576) + " MiB" : "—");
  text("used", diskTotal ? (100 * (1 - diskFree / diskTotal)).toFixed(1) + "%" : "—");
  text("free", diskFree == null ? "—" : (diskFree / 1073741824).toFixed(1) + " GiB");
  text("uptime", formatDuration(Date.parse(status.generatedAt) - Date.parse(adminDetails.started), true));
  text("state", launcher.serverState.split("  ")[0]);
  text("grid", players + " / " + bots);
  text("expires", new Date(adminDetails.expires).toLocaleTimeString());
  text("event", launcher.eventName);
  text("track", displayTrack(launcher.track, launcher.layout));
  text("status", actionPending ? "Sending command…" : launcher.status);
}

function showView(name) {
  if (playerPage && name === "admin") return location.assign("/admin");
  const button = document.querySelector(`.nav-item[data-view="${name}"]`);
  if (!button) return;
  if (playerPage && (name === "players" || location.hash === "#players"))
    history.replaceState(null, "", name === "players" ? "/#players" : "/");
  document.querySelectorAll(".nav-item").forEach(item => item.classList.toggle("active", item === button));
  document.querySelectorAll(".view").forEach(view => view.classList.toggle("active", view.id === `view-${name}`));
  if (name === "admin") { pollPlayers(); pollAdmin(); }
  else { adminSecret.value = ""; adminError.textContent = ""; }
  window.raceEditor?.refresh();
  if (name === "players") pollPlayers();
  if (name === "boards") window.boards?.load();
  if (name === "overview") pollOverview();
  requestAnimationFrame(drawMap);
}

document.querySelectorAll(".nav-item").forEach(button => {
  button.addEventListener("click", () => showView(button.dataset.view));
});

document.querySelectorAll(".action").forEach(button => {
  if (button.dataset.action) button.addEventListener("click", () => executeAction(button.dataset.action));
});
ui.applyEnvironment.addEventListener("click", executeEnvironment);
ui.registrationForm.addEventListener("submit", event => { event.preventDefault(); submitRegistration(); });
ui.registrationForm.addEventListener("input", () => { registrationDirty = true; });
ui.regWithdraw.addEventListener("click", withdrawRegistration);
ui.signOut.addEventListener("click", signOut);
ui.copyJoinAddress.addEventListener("click", () => copyText(status?.launcher?.joinAddress, "Join address"));
ui.copyJoinLink.addEventListener("click", () => copyText(status?.launcher?.joinLink, "Content Manager join link"));
ui.environmentWeather.addEventListener("change", () => { environmentDirty = true; });
ui.environmentTime.addEventListener("change", () => { environmentDirty = true; });
ui.selectedPlayer.addEventListener("change", () => {
  selectedPlayerId = Number(ui.selectedPlayer.value);
  renderSelectedPlayer(status?.live?.cars || []);
});
document.querySelectorAll(".collapsible").forEach(panel => panel.addEventListener("toggle", () => requestAnimationFrame(drawMap)));

new ResizeObserver(drawMap).observe(ui.canvas.parentElement);
window.addEventListener("resize", drawMap);

async function fetchJson(path) {
  const response = await fetch(adminBase + path, { cache: "no-store" });
  if (response.status === 401 && path === "/api/v1/status") location.replace(adminBase || "/");
  if (response.status === 204) return null;
  if (!response.ok) throw new Error(`${response.status} ${response.statusText}`);
  return response.json();
}

async function pollStatus() {
  try {
    status = await fetchJson("/api/v1/status");
    const previous = controlToken;
    controlToken = status.controlToken || "";
    window.boards?.access();
    if (previous !== controlToken) {
      adminDetails = null;
      adminLog.replaceChildren();
      pollAdmin();
    }
    renderStatus();
    renderAdmin();
  } catch (error) {
    controlToken = "";
    adminDetails = null;
    adminLog.replaceChildren();
    renderAdmin();
    renderButtons();
    renderDisconnected(error);
  }
}

async function pollTrack() {
  try {
    const next = await fetchJson("/api/v1/track");
    if (next) track = next;
    drawMap();
  } catch {
    // State polling owns the visible connection warning.
  }
}

async function executeAction(action) {
  if (!controlToken || actionPending) return;
  if ((action.startsWith("stop-") || action.startsWith("restart-"))
      && !window.confirm("Confirm " + action.replace("-", " ") + "?")) return;
  actionPending = true;
  renderButtons();
  renderAdmin();
  try {
    const headers = { "X-ASRC-Control": controlToken };
    if (status.networkAdmin && status.launcher.mode === "RACING" && ["launch-server", "restart-server"].includes(action)) {
      const approval = await window.raceEditor.confirmHosting();
      if (!approval) return;
      headers["X-ASRC-Hosting"] = approval;
    }
    const response = await fetch(adminBase + `/api/v1/actions/${action}`, {
      method: "POST",
      headers,
    });
    const payload = await response.json().catch(() => ({ message: response.statusText }));
    if (!response.ok) throw new Error(payload.message || "Action was rejected.");
    showToast(payload.message || "Action accepted.");
    await pollStatus();
    await pollAdmin();
  } catch (error) {
    showToast(error.message || String(error), true);
  } finally {
    actionPending = false;
    renderButtons();
  }
}

async function executeEnvironment() {
  if (!controlToken || actionPending) return;
  actionPending = true;
  renderButtons();
  const request = {
    weatherType: Number(ui.environmentWeather.value),
    timeOfDaySeconds: Number(ui.environmentTime.value),
  };
  try {
    const response = await fetch(adminBase + "/api/v1/environment", {
      method: "POST",
      headers: { "X-ASRC-Control": controlToken, "Content-Type": "application/json" },
      body: JSON.stringify(request),
    });
    const payload = await response.json().catch(() => ({ message: response.statusText }));
    if (!response.ok) throw new Error(payload.message || "Environment update was rejected.");
    pendingEnvironment = request;
    showToast(payload.message || "Environment update requested.");
    await pollStatus();
  } catch (error) {
    showToast(error.message || String(error), true);
  } finally {
    actionPending = false;
    renderButtons();
  }
}

function renderStatus() {
  const launcher = status.launcher;
  const live = status.live;
  const online = Boolean(launcher.canStopServer || live?.serverRunning);
  ui.connection.classList.toggle("online", online);
  ui.serverState.textContent = launcher.serverState || (online ? "ONLINE" : "OFFLINE");
  ui.webAddress.textContent = new URL(status.webAddress).host;
  ui.updatedAt.textContent = `Updated ${new Date(status.generatedAt).toLocaleTimeString()}`;
  ui.launcherStatus.textContent = launcher.status || "Ready";
  ui.joinPanel.hidden = !launcher.joinAddress;
  ui.joinSummary.textContent = launcher.joinSummary || "";

  const isFps = Boolean(live?.isFps || launcher.mode === "FPS");
  const sessionLabel = isFps ? "MATCH" : "RACE";
  ui.metricThemeCard.hidden = !isFps;
  ui.metricTheme.textContent = isFps ? (launcher.fpsTheme || "Blocks") : "—";
  ui.liveTitle.textContent = `LIVE ${sessionLabel}`;
  ui.sessionControlTitle.textContent = `${sessionLabel} CONTROL`;
  document.querySelector('[data-action="start-session"]').textContent = `START ${sessionLabel}`;
  document.querySelector('[data-action="stop-session"]').textContent = `STOP ${sessionLabel}`;
  document.querySelector('[data-action="restart-session"]').textContent = `RESTART ${sessionLabel}`;

  ui.metricSession.textContent = live?.session?.type || live?.session?.name || launcher.sessionLabel || "—";
  ui.metricTrack.textContent = displayTrack(launcher.track, launcher.layout);
  ui.metricActive.textContent = String((live?.cars || []).filter(car => car.isActive).length);

  if (isFps) {
    ui.metricTimeLabel.textContent = "TIME LEFT";
    ui.metricTime.textContent = formatDuration(live?.session?.timeLeftMilliseconds);
    ui.metricTargetLabel.textContent = "TARGET";
    ui.metricTarget.textContent = live?.session?.killLimit ? `${live.session.killLimit} KILLS` : "—";
    ui.mapTitle.textContent = "ARENA MAP";
    ui.environmentPanel.hidden = false;
    ui.selectedPlayerPanel.hidden = false;
    const environment = live?.environment;
    if (environment) {
      if (pendingEnvironment
          && environment.weatherType === pendingEnvironment.weatherType
          && Math.floor(environment.timeOfDaySeconds / 3600)
             === Math.floor(pendingEnvironment.timeOfDaySeconds / 3600)) {
        pendingEnvironment = null;
        environmentDirty = false;
      }
      if (!environmentDirty && !pendingEnvironment) {
        ui.environmentWeather.value = String(environment.weatherType ?? 15);
        const hourSeconds = Math.floor((environment.timeOfDaySeconds || 0) / 3600) * 3600;
        if ([...ui.environmentTime.options].some(option => Number(option.value) === hourSeconds)) {
          ui.environmentTime.value = String(hourSeconds);
        }
      }
    }
  } else {
    const waitingForPlayers = live?.session?.waitingForRacePlayers;
    ui.metricTimeLabel.textContent = waitingForPlayers ? "DRIVERS READY" : live?.session?.phase === "countdown" ? "COUNTDOWN" : "SERVER TIME";
    ui.metricTime.textContent = waitingForPlayers
        ? `${live.session.readyRacePlayers}/${live.session.requiredRacePlayers}`
        : formatDuration(live?.session?.phase === "countdown" ? live.session.countdownMilliseconds : live?.simulatedMilliseconds, true);
    ui.metricTargetLabel.textContent = "LAPS";
    ui.metricTarget.textContent = live?.session?.laps || "—";
    ui.mapTitle.textContent = "TRACK MAP";
    ui.environmentPanel.hidden = true;
    ui.selectedPlayerPanel.hidden = true;
  }

  renderRoster(live?.cars || [], isFps);
  renderSelectedPlayer(live?.cars || []);
  renderButtons();
  renderSecondaryViews(launcher);
  drawMap();
}

function renderButtons() {
  window.raceEditor?.refresh();
  ui.viewerNote.hidden = !status || Boolean(controlToken);
  document.querySelectorAll(".controls [data-action]").forEach(button => {
    button.closest(".control-group").hidden = !controlToken;
  });
  const launcher = status?.launcher;
  const capabilities = {
    "launch-server": launcher?.canLaunchServer,
    "stop-server": launcher?.canStopServer,
    "restart-server": launcher?.canRestartServer,
    "start-session": launcher?.canStartSession,
    "stop-session": launcher?.canStopSession,
    "restart-session": launcher?.canRestartSession,
  };
  document.querySelectorAll(".action").forEach(button => {
    if (button.dataset.action) button.disabled = actionPending || !controlToken || !capabilities[button.dataset.action];
  });
  ui.applyEnvironment.disabled = actionPending || !controlToken
    || !(status?.live?.isFps && status?.live?.serverRunning);
}

function renderSelectedPlayer(cars) {
  const active = cars.filter(car => car.isActive);
  if (!active.some(car => car.sessionId === selectedPlayerId)) {
    selectedPlayerId = active[0]?.sessionId ?? null;
  }
  const previous = String(selectedPlayerId ?? "");
  ui.selectedPlayer.replaceChildren();
  active.forEach(car => {
    const option = document.createElement("option");
    option.value = String(car.sessionId);
    option.textContent = car.name || `Slot ${car.sessionId + 1}`;
    ui.selectedPlayer.append(option);
  });
  ui.selectedPlayer.value = previous;
  const selected = active.find(car => car.sessionId === selectedPlayerId);
  ui.selectedPlayerCaption.textContent = selected?.name || "No active player";
  ui.selectedPlayerType.textContent = selected
    ? `${selected.isBot ? "BOT" : "HUMAN"}${selected.team ? ` / TEAM ${selected.team}` : ""}`
    : "—";
  ui.selectedPlayerHealth.textContent = selected ? `${Math.max(0, selected.health || 0)}%` : "—";
  ui.selectedPlayerScore.textContent = selected
    ? `${selected.score || 0} / ${selected.kills || 0} / ${selected.deaths || 0}` : "—";
}

function renderRoster(cars, isFps) {
  // A car waiting for its next driver (driver change) stays in the race classification.
  const active = cars.filter(car => car.isActive || car.awaitingDriverChange);
  active.sort((a, b) => isFps
    ? (b.kills - a.kills) || (a.deaths - b.deaths) || (a.sessionId - b.sessionId)
    : ((a.racePosition ?? 999) - (b.racePosition ?? 999)) || (a.sessionId - b.sessionId));
  ui.rosterCaption.textContent = `${active.length} active`;
  ui.rosterBody.replaceChildren();
  if (!active.length) {
    const row = ui.rosterBody.insertRow();
    const cell = row.insertCell();
    cell.colSpan = 8;
    cell.className = "table-empty";
    cell.textContent = "No live participants.";
    return;
  }

  active.forEach((car, index) => {
    const row = ui.rosterBody.insertRow();
    addCell(row, String(index + 1));
    const drivers = car.drivers?.length > 1 ? car.drivers.join(" / ") : car.name;
    const name = addCell(row, drivers || `Slot ${car.sessionId + 1}`);
    if (!car.isBot) name.className = "player-human";
    const participantType = car.isBot ? "BOT" : car.isConnected ? "HUMAN" : "PLAYER";
    addCell(row, isFps && car.team ? `TEAM ${car.team} / ${participantType}` : participantType);
    if (isFps) addHealthCell(row, car.health);
    else addCell(row, `${Math.round(car.speedKmh || 0)} km/h`);
    addCell(row, isFps ? String(car.score || 0) : "—");
    addCell(row, isFps ? String(car.kills || 0) : String(car.lap || 0));
    addCell(row, isFps ? String(car.deaths || 0) : String(car.racePosition ?? "—"));
    const state = isFps ? (car.health > 0 ? "ALIVE" : "RESPAWNING") : car.isDnf ? "DNF" : car.hasFinished ? "FINISHED"
      : car.awaitingDriverChange ? "DRIVER CHANGE" : "ACTIVE";
    const stateCell = addCell(row, state === "DRIVER CHANGE" ? `${state} ${formatCountdown(car.driverChangeSecondsLeft)}` : state);
    stateCell.className = state === "ALIVE" || state === "ACTIVE" ? "state-alive" : state === "RESPAWNING" || state === "DNF" ? "state-dead" : "";
  });
}

function formatCountdown(seconds) {
  const total = Math.max(0, seconds || 0);
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, "0")}`;
}

function addCell(row, text) {
  const cell = row.insertCell();
  cell.textContent = text;
  return cell;
}

function addHealthCell(row, healthValue) {
  const health = Math.max(0, Math.min(100, Number(healthValue) || 0));
  const cell = row.insertCell();
  const wrap = document.createElement("div");
  wrap.className = "health";
  const label = document.createElement("span");
  label.textContent = `${health}%`;
  const bar = document.createElement("span");
  bar.className = "health-track";
  const fill = document.createElement("span");
  fill.className = "health-fill";
  fill.style.width = `${health}%`;
  bar.append(fill);
  wrap.append(label, bar);
  cell.append(wrap);
}

function renderSecondaryViews(launcher) {
  setText("overview-event", launcher.eventName);
  setText("overview-mode", launcher.mode);
  setText("overview-server", launcher.serverName);
  // The overview poll shows the track by its display name; this is only the first-load fallback.
  if (!overview) setText("overview-track", displayTrack(launcher.track, launcher.layout));
  setText("preset-name", launcher.eventName);
  setText("preset-mode", launcher.mode);
  setText("preset-track", displayTrack(launcher.track, launcher.layout));
  setText("preset-theme", launcher.mode === "FPS" ? launcher.fpsTheme : "—");
  setText("preset-match-type", launcher.mode === "FPS" ? launcher.fpsMatchType : "—");
  setText("preset-start-policy", launcher.mode === "FPS" ? launcher.fpsStartPolicy : "—");
  setText("preset-mutators", launcher.mode === "FPS" ? launcher.fpsMutators : "—");
  setText("settings-address", status.webAddress);
}

function setText(id, value) {
  document.getElementById(id).textContent = value || "—";
}

function renderDisconnected(error) {
  ui.connection.classList.remove("online");
  ui.serverState.textContent = "WEB GUI OFFLINE";
  ui.updatedAt.textContent = `Connection error: ${error.message || error}`;
  ui.launcherStatus.textContent = "The browser cannot reach Race Control.";
  ui.joinPanel.hidden = true;
  status = null;
  renderButtons();
}

function drawMap() {
  const canvas = ui.canvas;
  const width = canvas.clientWidth;
  const height = canvas.clientHeight;
  if (!width || !height) return;
  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  canvas.width = Math.round(width * dpr);
  canvas.height = Math.round(height * dpr);
  const ctx = canvas.getContext("2d");
  ctx.scale(dpr, dpr);
  ctx.clearRect(0, 0, width, height);

  const cars = status?.live?.cars?.filter(car => car.isActive) || [];
  if (!track || (!track.hasFpsArena && (!track.points || track.points.length < 2))) {
    ui.mapEmpty.classList.remove("hidden");
    ui.mapCaption.textContent = "No track data";
    return;
  }
  ui.mapEmpty.classList.add("hidden");
  ui.mapCaption.textContent = `${track.track || "Track"}${track.layout ? ` / ${track.layout}` : ""}`;

  const bounds = getBounds(track, cars);
  const padding = 30;
  const scale = Math.min((width - padding * 2) / Math.max(1, bounds.maxX - bounds.minX), (height - padding * 2) / Math.max(1, bounds.maxZ - bounds.minZ));
  const offsetX = (width - (bounds.maxX - bounds.minX) * scale) / 2;
  const offsetY = (height - (bounds.maxZ - bounds.minZ) * scale) / 2;
  // AC track maps use +Z down. FPS arenas use +Z up.
  const project = (x, z) => [offsetX + (x - bounds.minX) * scale,
    offsetY + (track.hasFpsArena ? bounds.maxZ - z : z - bounds.minZ) * scale];

  if (track.hasFpsArena) drawArena(ctx, track, project, scale);
  else drawTrack(ctx, track.points, project, scale);
  cars.forEach(car => drawActor(ctx, car, project));
}

function getBounds(map, cars) {
  if (map.hasFpsArena) return { minX: map.minimumX, maxX: map.maximumX, minZ: map.minimumZ, maxZ: map.maximumZ };
  const points = [...(map.points || []), ...cars];
  return points.reduce((b, point) => ({ minX: Math.min(b.minX, point.x), maxX: Math.max(b.maxX, point.x), minZ: Math.min(b.minZ, point.z), maxZ: Math.max(b.maxZ, point.z) }), { minX: Infinity, maxX: -Infinity, minZ: Infinity, maxZ: -Infinity });
}

function drawArena(ctx, map, project, scale) {
  const size = Math.max(1, map.arenaCellSize * scale);
  ctx.fillStyle = "#202830";
  for (const cell of map.arenaCells || []) {
    const [x, y] = project(cell.x, cell.z);
    ctx.fillRect(x - size / 2, y - size / 2, size + .5, size + .5);
  }
  ctx.strokeStyle = "#46515c";
  ctx.lineWidth = 1;
  ctx.strokeRect(...project(map.minimumX, map.maximumZ), (map.maximumX - map.minimumX) * scale, (map.maximumZ - map.minimumZ) * scale);
}

function drawTrack(ctx, points, project, scale) {
  const averageWidth = points.reduce((sum, p) => sum + (p.leftWidth || 4) + (p.rightWidth || 4), 0) / Math.max(1, points.length);
  ctx.lineJoin = "round";
  ctx.lineCap = "round";
  ctx.beginPath();
  points.forEach((point, index) => {
    const [x, y] = project(point.x, point.z);
    if (index === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
  });
  ctx.closePath();
  ctx.strokeStyle = "#45505a";
  ctx.lineWidth = Math.max(5, averageWidth * scale);
  ctx.stroke();
  ctx.strokeStyle = "#252c33";
  ctx.lineWidth = Math.max(3, averageWidth * scale - 3);
  ctx.stroke();
}

function drawActor(ctx, car, project) {
  const [x, y] = project(car.x, car.z);
  const heading = Number(car.headingRadians) || 0;
  ctx.save();
  ctx.translate(x, y);
  // Match the desktop map: show travel direction at speed, facing direction at rest.
  const vx = car.velocityX, vz = car.velocityZ;
  ctx.rotate(track.hasFpsArena ? heading - Math.PI / 2
    : vx * vx + vz * vz > 0.25 ? Math.atan2(vx, -vz) : -heading - Math.PI / 2);
  ctx.beginPath();
  ctx.moveTo(0, -9);
  ctx.lineTo(6, 7);
  ctx.lineTo(-6, 7);
  ctx.closePath();
  ctx.fillStyle = car.isBot ? "#ef4348" : "#48d8e6";
  ctx.fill();
  ctx.strokeStyle = "#f4f6f8";
  ctx.lineWidth = 1;
  ctx.stroke();
  ctx.restore();
  ctx.font = "11px Segoe UI";
  ctx.textAlign = "center";
  ctx.fillStyle = car.isBot ? "#e3e7eb" : "#69e6f1";
  ctx.fillText(car.name || `Slot ${car.sessionId + 1}`, x, y + 21);
}

function displayTrack(trackName, layout) {
  if (!trackName) return "—";
  return layout ? `${trackName} / ${layout}` : trackName;
}

function formatDuration(milliseconds, includeHours = false) {
  if (!Number.isFinite(milliseconds)) return "—";
  const total = Math.max(0, Math.floor(milliseconds / 1000));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const seconds = total % 60;
  return includeHours || hours > 0
    ? `${String(hours).padStart(2, "0")}:${String(minutes).padStart(2, "0")}:${String(seconds).padStart(2, "0")}`
    : `${String(minutes).padStart(2, "0")}:${String(seconds).padStart(2, "0")}`;
}

async function copyText(text, label) {
  if (!text) return;
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
    } else {
      // On a LAN address the Web GUI is plain HTTP, where the async clipboard API isn't available.
      const field = document.createElement("textarea");
      field.value = text;
      field.setAttribute("readonly", "");
      field.style.position = "fixed";
      field.style.opacity = "0";
      document.body.append(field);
      field.select();
      const copied = document.execCommand("copy");
      field.remove();
      if (!copied) throw new Error("copy was blocked");
    }
    showToast(`${label} copied: ${text}`);
  } catch {
    showToast(`Couldn't copy. ${label}: ${text}`, true);
  }
}

function showToast(message, error = false) {
  window.clearTimeout(toastTimer);
  ui.toast.textContent = message;
  ui.toast.classList.toggle("error", error);
  ui.toast.classList.add("show");
  toastTimer = window.setTimeout(() => ui.toast.classList.remove("show"), 3500);
}


// ---- Players: Steam sign-in and event registration ----

async function pollPlayers() {
  try {
    const [nextMe, nextEvent] = await Promise.all([fetchJson("/api/v1/me"), fetchJson("/api/v1/event")]);
    me = nextMe;
    playerEvent = nextEvent;
    renderPlayers();
  } catch {
    // The status poll already reports a lost connection.
  }
}

function renderPlayers() {
  const signedIn = Boolean(me?.signedIn);
  const role = me?.role || "visitor";
  ui.steamSignIn.hidden = signedIn;
  document.getElementById("player-link").hidden = !adminBase;
  ui.signOut.hidden = !signedIn;
  renderAdmin();
  if (signedIn && !me.steamId) {
    ui.accountStatus.textContent = me.adminOnly ? "Signed in as operator. Open the player page to register through Steam."
      : "Signed in as operator. Sign out and use Steam to register.";
  } else if (signedIn) {
    const roleText = role === "admin" ? "admin" : "player";
    ui.accountStatus.textContent = `Signed in with Steam (${me.steamId}) as ${roleText}.`;
  } else {
    ui.accountStatus.textContent = "Sign in through Steam to register for the event.";
  }

  const event = playerEvent?.available ? playerEvent : null;
  ui.eventTitle.textContent = event ? event.eventName.toUpperCase() : "NO EVENT";
  ui.eventWhen.textContent = event?.scheduledStart ? new Date(event.scheduledStart).toLocaleString() : "Not scheduled yet";
  ui.eventTrack.textContent = event ? displayTrack(event.track, event.layout) : "—";
  ui.eventState.textContent = !event ? "—" : event.isOpen ? "Open" : "Closed";
  ui.eventCount.textContent = String(event?.registeredCount ?? 0);
  ui.eventNote.hidden = !event?.note;
  ui.eventNote.textContent = event?.note || "";

  const mine = event?.myRegistration || null;
  ui.registrationPanel.hidden = !(me?.steamId && event && (event.isOpen || mine));
  ui.registrationTitle.textContent = mine ? "YOUR REGISTRATION" : "REGISTER";
  ui.regSubmit.textContent = mine ? "UPDATE" : "REGISTER";
  ui.regSubmit.disabled = registrationPending || !event?.isOpen;
  ui.regWithdraw.hidden = !mine;
  ui.regWithdraw.disabled = registrationPending;
  if (event) renderCarOptions(event.cars, mine);
  if (!registrationDirty) {
    ui.regName.value = mine?.displayName || ui.regName.value;
    ui.regTeam.value = mine?.teamName || ui.regTeam.value;
  }

  const isAdmin = role === "admin";
  const roleLabel = { admin: "Admin", player: "Player", visitor: "Visitor" }[role] || "Visitor";
  document.getElementById("settings-role").textContent = roleLabel;
  document.getElementById("owner-note").innerHTML = isAdmin
    ? "Admin access<br>Server controls enabled"
    : signedIn ? "Player access<br>Registration on Players" : "Watching<br>Sign in on Players";
  document.querySelectorAll(".admin-only").forEach(element => { element.hidden = !isAdmin; });
  const roster = event?.roster || [];
  ui.playerRosterCaption.textContent = `${roster.length} ${roster.length === 1 ? "player" : "players"}`;
  ui.playerRoster.replaceChildren();
  if (roster.length === 0) {
    const row = ui.playerRoster.insertRow();
    const cell = row.insertCell();
    cell.colSpan = 5;
    cell.className = "table-empty";
    cell.textContent = event ? "Nobody has registered yet." : "Race Control has no event open.";
    return;
  }
  roster.forEach((player, index) => {
    const row = ui.playerRoster.insertRow();
    row.insertCell().textContent = String(index + 1);
    const name = row.insertCell();
    name.textContent = player.isYou ? `${player.displayName} (you)` : player.displayName;
    if (player.isYou) name.className = "you";
    row.insertCell().textContent = player.teamName || "—";
    row.insertCell().textContent = player.preferredCar || "No preference";
    if (isAdmin) row.insertCell().textContent = player.steamId || "";
  });
}

function renderCarOptions(cars, mine) {
  const current = registrationDirty ? ui.regCar.value : (mine?.preferredCarId ?? ui.regCar.value);
  const signature = cars.map(car => car.id).join("|");
  if (ui.regCar.dataset.cars !== signature) {
    ui.regCar.replaceChildren();
    const none = document.createElement("option");
    none.value = "";
    none.textContent = "No preference";
    ui.regCar.append(none);
    cars.forEach(car => {
      const option = document.createElement("option");
      option.value = car.id;
      option.textContent = car.name;
      ui.regCar.append(option);
    });
    ui.regCar.dataset.cars = signature;
  }
  ui.regCar.value = cars.some(car => car.id === current) ? current : "";
}

async function sendPlayerRequest(method, path, body) {
  const response = await fetch(adminBase + path, {
    method,
    headers: { "X-ASRC-Session": me?.sessionToken || "", "Content-Type": "application/json" },
    body: body ? JSON.stringify(body) : undefined,
  });
  const payload = await response.json().catch(() => ({ message: response.statusText }));
  if (!response.ok) throw new Error(payload.message || `Request failed (${response.status}).`);
  return payload;
}

async function submitRegistration() {
  if (registrationPending) return;
  registrationPending = true;
  renderPlayers();
  try {
    const result = await sendPlayerRequest("POST", "/api/v1/registration", {
      displayName: ui.regName.value,
      teamName: ui.regTeam.value,
      preferredCarId: ui.regCar.value,
    });
    registrationDirty = false;
    showToast(result.message || "You're registered.");
  } catch (error) {
    showToast(error.message || String(error), true);
  } finally {
    registrationPending = false;
    await pollPlayers();
  }
}

async function withdrawRegistration() {
  if (registrationPending || !window.confirm("Withdraw your registration for this event?")) return;
  registrationPending = true;
  try {
    const result = await sendPlayerRequest("DELETE", "/api/v1/registration");
    registrationDirty = false;
    ui.registrationForm.reset();
    showToast(result.message);
  } catch (error) {
    showToast(error.message || String(error), true);
  } finally {
    registrationPending = false;
    await pollPlayers();
  }
}

async function signOut() {
  try {
    await sendPlayerRequest("POST", "/auth/logout");
    if (adminBase) return location.replace("/");
    registrationDirty = false;
    ui.registrationForm.reset();
    controlToken = "";
    adminDetails = null;
    adminLog.replaceChildren();
    renderButtons();
    renderAdmin();
    await pollStatus();
    showToast("Signed out.");
  } catch (error) {
    showToast(error.message || String(error), true);
  }
  await pollPlayers();
}

function handleSignInReturn() {
  const params = new URLSearchParams(window.location.search);
  const result = params.get("signin");
  if (result === "failed") showToast("Steam sign-in didn't complete. Try again.", true);
  if (result === "expired") showToast("The sign-in took too long or was started elsewhere. Try again.", true);
  if (result) window.history.replaceState(null, "", "/" + window.location.hash);
  if (window.location.hash === "#players") showView("players");
}


// ---- Overview: track and car pictures, teams and entry list ----

let overview = null;

async function pollOverview() {
  try {
    const next = await fetchJson("/api/v1/overview");
    overview = next?.available ? next.overview : null;
    renderOverview();
  } catch {
    // The status poll already reports a lost connection.
  }
}

function mediaUrl(key) {
  return adminBase + `/api/v1/media?key=${encodeURIComponent(key)}`;
}

function setImage(img, key) {
  const wrap = img.closest(".media-frame") || img;
  if (!key) {
    wrap.hidden = true;
    img.removeAttribute("src");
    img.dataset.key = "";
    return;
  }
  wrap.hidden = false;
  if (img.dataset.key !== key) {
    img.dataset.key = key;
    img.src = mediaUrl(key);
  }
}

function renderOverview() {
  const data = overview;
  setImage(document.getElementById("overview-track-image"), data?.trackImageKey);
  setImage(document.getElementById("overview-track-outline"), data?.trackOutlineKey);
  if (data) {
    setText("overview-event", data.eventName);
    setText("overview-mode", data.mode);
    setText("overview-track", displayTrack(data.track, data.layout) + (data.country ? ` • ${data.country}` : ""));
  }

  const carList = document.getElementById("overview-cars");
  const cars = data?.cars || [];
  const carSignature = cars.map(car => `${car.imageKey}|${car.count}`).join(";");
  if (carList.dataset.signature !== carSignature) {
    carList.dataset.signature = carSignature;
    carList.replaceChildren();
    cars.forEach(car => {
      const tile = document.createElement("figure");
      tile.className = "car-tile";
      if (car.imageKey) {
        const img = document.createElement("img");
        img.src = mediaUrl(car.imageKey);
        img.alt = car.name;
        img.loading = "lazy";
        img.addEventListener("error", () => img.remove());
        tile.append(img);
      }
      const caption = document.createElement("figcaption");
      caption.textContent = car.count > 1 ? `${car.name} ×${car.count}` : car.name;
      tile.append(caption);
      carList.append(tile);
    });
  }
  document.getElementById("overview-cars-empty").hidden = cars.length > 0;

  const teamList = document.getElementById("overview-teams");
  const teams = data?.teams || [];
  teamList.replaceChildren();
  teams.forEach(team => {
    const item = document.createElement("li");
    const name = document.createElement("strong");
    name.textContent = team.name;
    const detail = document.createElement("span");
    detail.className = "muted";
    const drivers = team.drivers.slice(0, 6).join(", ") + (team.drivers.length > 6 ? ` +${team.drivers.length - 6}` : "");
    detail.textContent = ` ${team.cars} ${team.cars === 1 ? "car" : "cars"}${drivers ? ` • ${drivers}` : ""}`;
    item.append(name, detail);
    teamList.append(item);
  });
  document.getElementById("overview-teams-empty").hidden = teams.length > 0;

  const body = document.getElementById("overview-entries");
  const entries = data?.entries || [];
  document.getElementById("overview-entries-caption").textContent = `${entries.length} ${entries.length === 1 ? "car" : "cars"}`;
  body.replaceChildren();
  if (entries.length === 0) {
    const row = body.insertRow();
    const cell = row.insertCell();
    cell.colSpan = 5;
    cell.className = "table-empty";
    cell.textContent = "No grid entries.";
    return;
  }
  entries.forEach(entry => {
    const row = body.insertRow();
    row.insertCell().textContent = String(entry.number);
    const driver = row.insertCell();
    driver.textContent = entry.driverName || "—";
    if (entry.isLive) {
      driver.className = "player-human";
      driver.title = "Connected now";
    }
    row.insertCell().textContent = entry.teamName || "—";
    row.insertCell().textContent = entry.carName || "—";
    row.insertCell().textContent = entry.role;
  });
}

handleSignInReturn();
window.addEventListener("hashchange", () => {
  if (location.hash === "#players") showView("players");
});
pollStatus();
pollTrack();
pollPlayers();
window.setInterval(pollStatus, 750);
window.setInterval(pollTrack, 5000);
window.setInterval(pollPlayers, 5000);
window.setInterval(pollAdmin, 3000);
pollOverview();
window.setInterval(pollOverview, 5000);
