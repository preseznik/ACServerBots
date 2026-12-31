(() => {
  const byId = id => document.getElementById(id);
  const preset = byId("preset-editor"), grid = byId("grid-editor"), library = byId("content-editor");
  const views = [preset, grid, library];
  let token = "", draft, catalog, busy = false, dirty = false, row = 0, search = "";
  const roles = ["Open with bot", "Bot", "Player", "Spectator"];
  const maxSeconds = 2147483647;

  function el(tag, cls, ...children) {
    const node = document.createElement(tag);
    node.className = cls;
    node.append(...children);
    return node;
  }
  const panel = (title, ...children) => el("article", "panel", el("h2", "", title), ...children);
  const bar = (...items) => el("div", "edit-bar", ...items);
  const fields = (...items) => el("div", "edit-fields", ...items);
  const hint = text => el("p", "edit-note", text);
  const label = (title, input) => el("label", "", title, input);
  function button(title, click, cls = "") {
    const b = el("button", "action " + cls, title);
    b.type = "button";
    b.onclick = click;
    return b;
  }
  function select(options, value, change) {
    const input = el("select", "");
    for (const [id, name] of options) input.add(new Option(name, id));
    input.value = value;
    input.onchange = () => change(input.value);
    return input;
  }
  function field(target, key, title, min, max, step = 1) {
    const input = el("input", "");
    if (min !== undefined) Object.assign(input, { type: "number", min, max, step });
    input.value = target[key] ?? "";
    input.oninput = () => {
      target[key] = min === undefined ? input.value : input.value === "" ? null : Number(input.value);
      changed();
    };
    return label(title, input);
  }
  function changed() { dirty = true; buttons(); }
  function presetStatus() {
    const node = el("div", "preset-status", el("strong", ""), el("span", ""));
    node.setAttribute("role", "status");
    return node;
  }
  function updatePresetStatus(view, stopped) {
    const node = view.querySelector(".preset-status");
    if (!node || !draft) return;
    const pending = draft.revision !== draft.hostRevision;
    const title = dirty ? "Unsaved changes" : pending ? "Saved changes not applied" : "Applied on host";
    const host = "“" + draft.hostName + "”";
    const next = stopped ? "Choose Apply to host before starting." : "Stop the server, then choose Apply to host.";
    const detail = dirty ? "Save your edits first. The host still uses " + host + "."
      : pending ? (draft.id === draft.hostId ? "The host still uses the previous version of " : "The host still uses ")
        + host + ". " + next
      : host + " and its grid will load on the next start.";
    node.classList.toggle("pending", dirty || pending);
    if (node.firstChild.textContent !== title) node.firstChild.textContent = title;
    if (node.lastChild.textContent !== detail) node.lastChild.textContent = detail;
  }
  function buttons() {
    const stopped = status?.launcher?.serverState === "STOPPED";
    for (const view of views) {
      view.inert = busy;
      updatePresetStatus(view, stopped);
      view.querySelectorAll(".needs-stop").forEach(b => {
        b.disabled = !stopped || (b.classList.contains("apply") && (!draft?.id || dirty))
          || (b.classList.contains("transfer") && !selected.size);
      });
      view.querySelectorAll(".edit-state").forEach(node => {
        node.textContent = busy ? progress || "Working…" : (dirty ? "Unsaved changes"
          : draft?.revision !== draft?.hostRevision ? "Saved changes not applied" : "Applied on host")
          + (stopped ? " · Server stopped" : view === library && catalog?.canInstall
            ? " · Stop the server to upload, delete or rescan" : " · Stop the server to apply or rescan");
      });
    }
  }

  async function api(path, body) {
    const headers = { "X-ASRC-Control": token };
    if (body) headers["Content-Type"] = "application/json";
    const response = await fetch(adminBase + "/api/v1/" + path, {
      method: body ? "POST" : "GET", headers, body: JSON.stringify(body)
    });
    const data = await response.json().catch(() => null);
    if (!response.ok) {
      if (response.status === 409 && data?.overwrite && path === "editor/save") return data;
      throw new Error(data?.message || "Request failed (" + response.status + ").");
    }
    return data;
  }

  async function run(task, success) {
    if (busy) return;
    const session = token;
    busy = true;
    buttons();
    try {
      const result = await task();
      if (session === token) { success(result); render(); }
    } catch (error) {
      if (session !== token) return;
      if (!draft) views.forEach(v => v.replaceChildren(panel("EDITOR UNAVAILABLE", hint(error.message),
        button("Try again", () => open("")))));
      showToast(error.message, true);
    } finally { busy = false; buttons(); }
  }

  const selectionKey = "race-control.open-preset";
  function rememberSelection() {
    try { localStorage.setItem(selectionKey, draft.id || "applied"); }
    catch { /* The editor also works without browser storage. */ }
  }

  async function initialPreset() {
    const host = await api("editor");
    let id;
    try { id = localStorage.getItem(selectionKey); } catch { /* Storage unavailable. */ }
    if (id === "applied") return host;
    const saved = host.saved.find(p => p.id === id) || host.saved.find(p => p.id === host.hostId);
    return saved ? api("editor?id=" + saved.id) : host;
  }

  function open(id) {
    if (dirty && !confirm("Discard unsaved preset and grid changes?")) return render();
    run(() => Promise.all([id === undefined ? initialPreset() : api("editor" + (id ? "?id=" + id : "")), api("content")]), result => {
      [draft, catalog] = result;
      rememberSelection();
      dirty = false;
      row = 0;
    });
  }

  function overwriteChoice(name) {
    return new Promise(resolve => {
      const dialog = el("dialog", "preset-dialog editor");
      const cancel = button("Cancel", () => dialog.close());
      dialog.append(el("h2", "", "Overwrite preset?"),
        hint("“" + name + "” already exists. Overwriting replaces its saved event and grid. A copy keeps both."),
        bar(cancel, button("Make a copy", () => dialog.close("copy")),
          button("Overwrite", () => dialog.close("overwrite"), "primary")));
      dialog.onclose = () => { dialog.remove(); resolve(dialog.returnValue); };
      document.body.append(dialog);
      dialog.showModal();
      cancel.focus();
    });
  }

  function save(copy, activate = false) {
    const { id, revision, race } = draft;
    if (!race.practiceEnabled && !race.qualifyingEnabled && !race.raceEnabled)
      return showToast("Select at least one session in the preset.", true);
    const validSeconds = (value, min) => Number.isInteger(value) && value >= min && value <= maxSeconds;
    if (!validSeconds(race.raceOverTimeSeconds, 0) || !validSeconds(race.resultScreenSeconds, 1))
      return showToast("Use whole seconds in Sessions. The finish window can be zero. Results must last at least one second.", true);
    if (activate && !confirmApply(race.name)) return;
    const session = token;
    run(async () => {
      let result = await api("editor/save", { id, revision, copy, race });
      if (result.overwrite && session === token) {
        const choice = await overwriteChoice(result.name);
        if (!choice || session !== token) return null;
        result = await api("editor/save", { id, revision, race, copy: choice === "copy",
          overwrite: choice === "overwrite" ? result.overwrite : null });
      }
      if (result.overwrite) throw Error("The destination changed. Review it and save again.");
      if (!activate || session !== token) return result;
      try {
        return await api("editor/apply", { id:result.id, revision:result.revision, hostRevision:draft.hostRevision });
      } catch (e) {
        return { ...result, applyError:e.message };
      }
    }, result => {
      if (!result) return;
      if (activate && !result.applyError) return applied(result);
      draft = result;
      rememberSelection();
      dirty = false;
      if (result.applyError) return showToast("Saved but not applied. " + result.applyError, true);
      showToast("Saved “" + draft.race.name + "”." +
        (draft.revision !== draft.hostRevision ? " Choose Apply to host to use it." : ""));
    });
  }

  let managing = false;
  function toggleManager() {
    if (managing) { managing = false; renderPreset(); return; }
    run(() => api("editor"), latest => { draft.saved = latest.saved; managing = true; });
  }

  function managePreset(item, action, name) {
    const current = item.id === draft.id && action !== "duplicate";
    if (action === "delete" && !confirm("Delete saved preset “" + item.name + "” and its grid? This cannot be undone. The host event stays unchanged.")) return;
    if (current && dirty && !confirm("Discard unsaved changes to this preset and grid?")) return;
    run(async () => {
      const result = await api("editor/manage-preset", { target: item.version, action, name });
      if (current) result.editor = await api("editor" + (result.id ? "?id=" + result.id : ""));
      return result;
    }, result => {
      if (current) { draft = result.editor; rememberSelection(); dirty = false; row = 0; }
      draft.saved = result.saved;
      const saved = result.saved.find(p => p.id === result.id);
      showToast(saved ? "Saved “" + saved.name + "”." : "Deleted “" + item.name + "”.");
    });
  }

  function presetManager() {
    const list = el("div", "edit-list");
    if (!draft.saved.length) list.append(hint("No saved presets yet."));
    for (const item of draft.saved) {
      const details = el("div", "", el("strong", "", item.name),
        hint(item.track + " · " + new Date(item.modifiedAt).toLocaleString()));
      const line = bar(details, button("Open", () => open(item.id)),
        button("Rename", () => {
          const input = el("input", "");
          input.value = item.name;
          input.maxLength = 100;
          line.replaceChildren(label("New name", input),
            button("Save name", () => managePreset(item, "rename", input.value), "primary"),
            button("Cancel", renderPreset));
          input.focus();
          input.select();
        }),
        button("Duplicate", () => managePreset(item, "duplicate")),
        button("Delete", () => managePreset(item, "delete"), "delete-preset"));
      list.append(line);
    }
    return panel("SAVED PRESETS", list);
  }

  function confirmApply(name) {
    return confirm("Replace the host selection with " + name + " for the next launch?"
      + (draft.autoStart ? " Automatic Internet hosting is enabled for this host." : ""));
  }
  function applied(result) {
    draft = result;
    dirty = false;
    rememberSelection();
    networkState = checks = null;
    network.replaceChildren();
    pollStatus();
    showToast("Event selected. Launch from Admin when ready.");
  }
  function apply() {
    const { id, revision, hostRevision, race } = draft;
    if (confirmApply(race.name)) run(() => api("editor/apply", { id, revision, hostRevision }), applied);
  }

  function actions() {
    return bar(el("span", "edit-state"), button(draft.id ? "Save changes" : "Save as preset", () => save(false), "primary"),
      button("Save copy", () => save(true)),
      button("Save and apply", () => save(false, true), "needs-stop"),
      button("Apply to host", apply, "apply needs-stop"));
  }

  function sessions(r) {
    const summary = hint("");
    summary.setAttribute("role", "status");
    function updateSummary() {
      const phases = [r.practiceEnabled && "Practice", r.qualifyingEnabled && "Qualifying", r.raceEnabled && "Race"];
      summary.textContent = phases.filter(Boolean).join(" → ") || "Select at least one session.";
    }
    function sessionValue(key, unit, min, max) {
      const value = field(r, key, unit, min, max);
      const input = value.querySelector("input");
      let lastValid = r[key];
      input.addEventListener("input", () => {
        if (input.value && input.validity.valid) lastValid = r[key];
      });
      function enable(on) {
        if (!on) input.value = r[key] = lastValid;
        input.disabled = !on;
      }
      return { value, input, enable };
    }
    const finish = sessionValue("raceOverTimeSeconds", "Race finish window (seconds)", 0, maxSeconds);
    function phase(title, enabled, key, unit, max) {
      const duration = sessionValue(key, unit, 1, max);
      duration.input.setAttribute("aria-label", title + " " + unit);
      function enable(on) {
        duration.enable(on);
        if (enabled === "raceEnabled") finish.enable(on);
      }
      enable(r[enabled]);
      const toggle = tick(title, r[enabled], on => {
        r[enabled] = on;
        enable(on);
        updateSummary();
        changed();
      });
      return el("div", "session-field", toggle, duration.value);
    }
    updateSummary();
    return panel("SESSIONS", fields(field(r, "hour", "Start hour · 0–23", 0, 23),
      phase("Practice", "practiceEnabled", "practice", "minutes", 1440),
      phase("Qualifying", "qualifyingEnabled", "qualifying", "minutes", 1440),
      phase("Race", "raceEnabled", "laps", "laps", 999)), summary,
      fields(finish.value, field(r, "resultScreenSeconds", "Results screen (seconds)", 1, maxSeconds)),
      hint("The finish window starts when the winner crosses the line and ends early if everyone finishes. " +
        "Use 0 for immediate results. Results appear after each session for at least 1 second."));
  }

  function renderPreset() {
    const r = draft.race;
    const list = select(draft.saved.map(p => [p.id, p.name]), draft.id || "", open);
    if (!draft.id) {
      const prompt = new Option(draft.saved.length ? "Choose a saved preset" : "No saved presets", "");
      prompt.disabled = true;
      list.prepend(prompt);
      list.value = "";
    }
    list.disabled = !draft.saved.length;
    const track = select(catalog.tracks.map(t => [t.key, t.name + " · " + t.key]), r.track,
      key => { r.track = key; changed(); renderGrid(); });
    const weather = select(catalog.weather.map(w => [w.id, w.name]), r.weather, id => { r.weather = id; changed(); });
    const note = el("textarea", "");
    note.value = r.registrationNote;
    note.maxLength = 500;
    note.oninput = () => { r.registrationNote = note.value; changed(); };
    preset.replaceChildren(
      presetStatus(),
      bar(label("Open preset", list), button(managing ? "Close manager" : "Manage presets", toggleManager),
        button("View applied event", () => open("")),
        button("Reload", () => open(draft.id)), button("Edit grid · " + r.grid.length, () => showView("grid"))),
      ...(managing ? [presetManager()] : []),
      panel("EVENT", fields(field(r, "name", "Preset name"), field(r, "serverName", "Server name"),
        label("Track & layout", track), label("Weather", weather))),
      panel("RACE REGISTRATION", fields(
        tick("Open registration", r.registrationOpen, value => { r.registrationOpen = value; changed(); }),
        label("Note for drivers", note))),
      sessions(r),
      panel("AI DRIVERS", fields(label("Bots", select([[1, "Enabled"], [0, "Disabled"]], +r.bots,
        value => { r.bots = value === "1"; changed(); })),
        label("Driver model", select([[0, "Classic"], [1, "Learned racecraft"]], r.driverModel,
          value => { r.driverModel = +value; changed(); })),
        field(r, "difficulty", "Difficulty · 0–1", 0, 1, 0.01), field(r, "aggression", "Aggression · 0–1", 0, 1, 0.01))),
      actions());
  }

  function add(car) {
    const slots = draft.race.grid;
    if (slots.length >= 254) return showToast("Grid is full.", true);
    slots.push({ carId: car.id, skinId: car.skins[0].id, driverName: "Driver " + (slots.length + 1),
      teamName: "", nationCode: "", mode: 0, ballastKg: 0, restrictorPercent: 0, driverSteamIds: [] });
    row = slots.length - 1;
    changed();
    render();
    showView("grid");
  }

  function renderGrid() {
    const r = draft.race, slots = r.grid;
    const track = catalog.tracks.find(t => t.key === r.track);
    const cars = catalog.cars.filter(c => c.physics !== "Missing" && c.skins.length);
    const count = el("input", "fill-count");
    Object.assign(count, { type: "number", min: 2, max: 254, value: slots.length || 2 });
    const classes = [...new Set(cars.map(c => c.className).filter(Boolean))].sort();
    const category = select([["", "All classes"], ...classes.map(c => [c,c])], "", () => {});
    const fill = () => {
      if (!confirm("Replace the entire draft grid?")) return;
      run(() => api("editor/populate", { count: +count.value, className: category.value }), result => {
        r.grid = result;
        row = 0;
        changed();
      });
    };
    grid.replaceChildren(presetStatus(), bar(label("Slots", count), label("Car class", category), button("Auto-fill", fill),
      button("Add car", () => showView("content")), button("Back to preset", () => showView("presets"))));
    if (slots.length) {
      const slot = slots[row], car = cars.find(c => c.id === slot.carId);
      const chooseRow = i => { row = i; renderGrid(); buttons(); };
      const move = i => {
        [slots[row], slots[i]] = [slots[i], slots[row]];
        changed();
        chooseRow(i);
      };
      const list = el("div", "edit-list");
      const entries = slots.map((s, i) => button(String(i+1).padStart(2, "0") + "   " + s.driverName + " · " + roles[s.mode],
        () => chooseRow(i), row === i ? "selected" : ""));
      list.append(...entries);
      const ids = el("input", "");
      ids.value = slot.driverSteamIds.join(", ");
      ids.oninput = () => { slot.driverSteamIds = ids.value.split(/[,\s]+/).filter(Boolean); changed(); };
      const model = select(cars.map(c => [c.id, c.name + " · " + c.id]), slot.carId, id => {
        slot.carId = id;
        slot.skinId = cars.find(c => c.id === id).skins[0].id;
        changed();
        chooseRow(row);
      });
      const skin = select((car?.skins || []).map(s => [s.id, s.name || s.id]), slot.skinId || car?.skins[0]?.id,
        id => { slot.skinId = id; changed(); });
      const role = select(roles.map((name,i) => [i,name]), slot.mode, mode => { slot.mode = +mode; changed(); chooseRow(row); });
      const name = field(slot, "driverName", "Driver");
      name.oninput = () => entries[row].textContent = String(row+1).padStart(2, "0") + "   " + slot.driverName + " · " + roles[slot.mode];
      grid.append(el("div", "grid-edit", panel(slots.length + " SLOTS · " + (track?.pitBoxes || "?") + " PITS", list),
        panel("SLOT " + (row+1), fields(label("Model", model), label("Skin", skin), name, label("Role", role),
          field(slot, "teamName", "Team"), field(slot, "nationCode", "Nation"),
          field(slot, "ballastKg", "Ballast · kg", 0, 1000), field(slot, "restrictorPercent", "Restrictor · %", 0, 100),
          field(slot, "difficulty", "Difficulty override · 0–1", 0, 1, 0.01), field(slot, "aggression", "Aggression override · 0–1", 0, 1, 0.01)),
          label("Reserved drivers · Steam IDs separated by commas", ids),
          bar(...(row > 0 ? [button("Move up", () => move(row-1))] : []),
            ...(row < slots.length-1 ? [button("Move down", () => move(row+1))] : []),
            button("Remove slot", () => { slots.splice(row,1); row = Math.max(0,row-1); changed(); render(); })))));
      if (list.clientHeight) list.scrollTop = entries[row].offsetTop - list.offsetTop - 60;
    }
    grid.append(actions());
    buttons();
  }
  let local = [], kind = "cars", progress = "", deleteDialog;
  const selected = new Set();
  const sizeText = n => n >= 1073741824 ? (n / 1073741824).toFixed(2) + " GiB" : (n / 1048576).toFixed(1) + " MiB";
  const folderUrl = (item, action) => adminBase + "/api/v1/content/" + item.kind + "/" + encodeURIComponent(item.id) + "/" + action;

  // Use browser upload events for bytes sent. A folder's multipart headers aren't part
  // of the size shown in the file list, so scale each request by its payload size.
  function uploadBatch(items) {
    const total = items.reduce((sum, item) => sum + item.size, 0);
    const started = performance.now();
    let sent = 0;
    const title = el("strong", ""), amount = el("span", ""), time = el("span", "");
    const meter = el("progress", "");
    meter.max = 100;
    meter.setAttribute("aria-label", "Upload progress");
    const panel = el("div", "panel upload-progress", title, time, meter, amount);
    library.before(panel);
    panel.scrollIntoView({ block: "nearest" });
    return {
      send(body, index) {
        const item = items[index];
        const name = item instanceof File ? item.name : item.id;
        const position = items.length > 1 ? (index + 1) + "/" + items.length + " · " : "";
        function update(fraction) {
          const bytes = sent + item.size * fraction;
          const elapsed = performance.now() - started;
          const percent = total ? Math.floor(100 * bytes / total) : 0;
          meter.value = percent;
          amount.textContent = percent + "% · " + sizeText(bytes) + " of " + sizeText(total);
          title.textContent = (fraction === 1 ? "Installing " : "Uploading ") + position + name;
          if (fraction === 1) time.textContent = "Checking files and refreshing library…";
          else if (!bytes || elapsed < 300) time.textContent = "Estimating time…";
          else {
            const seconds = Math.ceil((total - bytes) * elapsed / bytes / 1000);
            time.textContent = "About " + formatDuration(seconds * 1000) + " remaining";
          }
        }
        update(0);
        return new Promise((resolve, reject) => {
          const xhr = new XMLHttpRequest();
          const zip = body instanceof File;
          xhr.open("POST", adminBase + "/api/v1/editor/" + (zip ? "install" : "upload"));
          xhr.setRequestHeader("X-ASRC-Control", token);
          if (zip) xhr.setRequestHeader("Content-Type", "application/zip");
          xhr.responseType = "json";
          xhr.upload.onprogress = e => { if (e.lengthComputable && e.total) update(e.loaded / e.total); };
          xhr.upload.onload = () => update(1);
          xhr.onerror = xhr.onabort = () => reject(new Error("Upload interrupted. Check the connection and rescan."));
          xhr.onload = () => {
            if (xhr.status !== 200 || !xhr.response?.cars)
              return reject(new Error(xhr.response?.message || "Upload failed (" + xhr.status + ")."));
            sent += item.size;
            resolve(xhr.response);
          };
          xhr.send(body);
        });
      },
      close() { panel.remove(); }
    };
  }

  // Only the read handle is stored, scoped to this browser and dashboard origin.
  function savedFolder(handle) {
    return new Promise((resolve, reject) => {
      const request = indexedDB.open("race-control-content", 1);
      request.onupgradeneeded = () => request.result.createObjectStore("folders");
      request.onerror = () => reject(request.error);
      request.onsuccess = () => {
        const db = request.result;
        try {
          const tx = db.transaction("folders", handle === undefined ? "readonly" : "readwrite");
          const store = tx.objectStore("folders");
          const op = handle === undefined ? store.get("source") :
            handle === null ? store.delete("source") : store.put(handle, "source");
          tx.oncomplete = () => resolve(op.result);
          tx.onabort = () => reject(tx.error);
        } catch (error) { reject(error); }
        finally { db.close(); }
      };
    });
  }

  let directory = null, folderChecked = false, reading = false, folderName = "";

  async function scanSource(root, session) {
    const files = [];
    const batch = [];
    async function flush() {
      const entries = await Promise.all(batch.splice(0).map(async ({ entry, path }) =>
        ({ file: await entry.getFile(), path })));
      files.push(...entries);
    }
    async function walk(dir, prefix) {
      for await (const entry of dir.values()) {
        if (session !== token) return;
        const path = prefix + "/" + entry.name;
        if (entry.kind === "directory") {
          if (!entry.name.startsWith(".")) await walk(entry, path);
        } else {
          batch.push({ entry, path });
          if (batch.length === 32) await flush();
        }
      }
    }
    for await (const entry of root.values()) {
      if (session !== token) return;
      if (entry.kind === "directory" && ["cars", "tracks"].includes(entry.name))
        await walk(entry, entry.name);
    }
    await flush();
    return files;
  }

  async function connectFolder(action) {
    if (reading) return;
    const session = token;
    reading = folderChecked = true;
    try {
      let handle = directory;
      if (action === "choose") {
        handle = await window.showDirectoryPicker({ id: "ac-content", mode: "read" });
      } else if (action === "restore") {
        handle = await savedFolder();
        if (!handle || session !== token) return;
        directory = handle;
        if (await handle.queryPermission({ mode: "read" }) !== "granted") return;
      } else if (await handle.requestPermission({ mode: "read" }) !== "granted") {
        return showToast("Allow read access to reconnect, or choose another folder.", true);
      }
      if (session !== token) return;
      renderContent();
      const files = await scanSource(handle, session);
      if (session !== token || !readSource(files, handle.name)) return;
      directory = handle;
      if (action === "choose") {
        try { await savedFolder(handle); }
        catch { showToast("Folder opened for this visit. Browser storage is unavailable.", true); }
      }
    } catch (error) {
      if (session === token && error.name !== "AbortError" && !(action === "restore" && !directory))
        showToast("Cannot read this folder. Reconnect, choose another folder or use Choose once.", true);
    } finally {
      if (session === token) { reading = false; renderContent(); buttons(); }
    }
  }

  function restoreFolder() {
    if (window.showDirectoryPicker && !folderChecked && token && catalog?.canInstall &&
        library.parentElement.classList.contains("active")) connectFolder("restore");
  }

  async function forgetFolder() {
    if (directory) {
      try { await savedFolder(null); }
      catch { showToast("Could not forget the folder. Check this site's storage settings.", true); }
    }
    directory = null;
    folderName = "";
    local = [];
    selected.clear();
    if (catalog) { renderContent(); buttons(); }
  }

  function readSource(files, name) {
    const groups = new Map(), allowed = new Set(catalog.extensions);
    for (const entry of files) {
      const { file, path: relative } = entry;
      const [type, id, ...parts] = relative.split("/");
      if (!["cars", "tracks"].includes(type) || !id || !parts.length) continue;
      const key = type + "/" + id;
      if (!groups.has(key)) groups.set(key, { key, kind: type, id, files: [], size: 0, skipped: 0 });
      const folder = groups.get(key);
      const path = parts.join("/").toLowerCase();
      if (!allowed.has(path.slice(path.lastIndexOf("."))) || parts.some(p => p.startsWith("."))) {
        folder.skipped++;
        continue;
      }
      if (/^(skins\/[^/]+\/preview\.(jpg|jpeg|png)|ui\/(?:[^/]+\/)?preview\.png)$/.test(path))
        folder.preview ??= file;
      if (/^ui\/(badge|outline)\.png$/.test(path)) folder.fallback = file;
      folder.files.push(entry);
      folder.size += file.size;
    }
    if (!groups.size) {
      showToast("Choose the Assetto Corsa content folder containing cars or tracks.", true);
      return false;
    }
    folderName = name;
    local = [...groups.values()].sort((a,b) => a.id.localeCompare(b.id));
    if (!local.some(f => f.kind === kind)) kind = local[0].kind;
    selected.clear();
    search = "";
    return true;
  }

  let observer;
  function thumbnail(item, source) {
    const frame = el("div", "folder-thumb", item.kind === "cars" ? "CAR" : "TRACK");
    const file = item.preview || item.fallback;
    if (source && !file) return frame;
    const img = el("img", "");
    img.alt = "";
    img.onload = () => frame.replaceChildren(img);
    frame.loadPreview = async () => {
      try {
        let image = file;
        if (!source) {
          const r = await fetch(folderUrl(item, "preview"), { headers: { "X-ASRC-Control": token } });
          if (!r.ok) return;
          image = await r.blob();
        }
        if (image.size > 8388608 || !image.type.startsWith("image/")) return;
        const reader = new FileReader();
        reader.onload = () => { if (frame.isConnected) img.src = reader.result; };
        reader.readAsDataURL(image);
      } catch { /* Optional preview. Keep the text fallback. */ }
    };
    observer.observe(frame);
    return frame;
  }

  async function download(item) {
    progress = "Backing up " + item.id + "…";
    buttons();
    try {
      const response = await fetch(folderUrl(item, "backup"), { headers: { "X-ASRC-Control": token } });
      if (!response.ok || !response.headers.get("content-type")?.startsWith("application/zip"))
        throw new Error("Backup failed. Check free space, folder permissions and links.");
      const blob = await response.blob();
      if (!blob.size) throw new Error("The backup was empty.");
      const link = el("a", "");
      link.href = URL.createObjectURL(blob);
      link.download = item.kind + "-" + item.id + ".zip";
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 60000);
    } finally { progress = ""; buttons(); }
  }

  function confirmDelete(item, updated) {
    const path = "content/" + item.kind + "/" + item.id;
    const dialog = deleteDialog = el("dialog", "remove-folder");
    const note = hint("Download a ZIP backup first. Deleting permanently removes this folder and " +
      (item.kind === "cars" ? "all its skins" : "all its layouts") + ". Presets that use it will need a replacement.");
    const cancel = button("Cancel", () => dialog.close());
    const remove = button("Delete without backup", () => {
      if (!confirm("Are you sure you want to permanently delete " + path + " from the server?")) return;
      dialog.close();
      run(() => api("editor/delete", { kind: item.kind, id: item.id, confirmation: path }), updated);
    }, "danger");
    const backup = button("Download ZIP first", async () => {
      backup.disabled = remove.disabled = true;
      note.textContent = "Preparing backup…";
      try {
        await download(item);
        note.textContent = "Check that the ZIP was saved and opens correctly before deleting.";
        remove.textContent = "Delete from server";
      } catch (e) { note.textContent = e.message; }
      finally { backup.disabled = remove.disabled = false; }
    }, "primary");
    dialog.append(el("h2", "", "Delete from server?"), el("strong", "", path), note,
      hint("Backups keep all files. Archives containing scripts or unsupported files require a manual restore."),
      bar(cancel, backup, remove));
    dialog.onclose = () => { dialog.remove(); deleteDialog = null; };
    library.append(dialog);
    dialog.showModal();
    cancel.focus();
  }

  function renderManager(input, tools, updated) {
    const source = el("input", "");
    source.type = "file";
    source.webkitdirectory = true;
    source.multiple = true;
    source.hidden = true;
    source.onchange = () => {
      const files = Array.from(source.files, file => ({
        file, path: file.webkitRelativePath.split("/").slice(1).join("/")
      }));
      if (files.length && readSource(files, files[0].file.webkitRelativePath.split("/")[0])) {
        renderContent();
        buttons();
      }
    };
    const zip = el("input", "");
    zip.type = "file";
    zip.accept = ".zip";
    zip.hidden = true;
    zip.onchange = () => {
      const file = zip.files[0];
      zip.value = "";
      if (!file || file.size > 1073741824) return showToast("Choose a ZIP up to 1 GiB.", true);
      if (confirm("Install new content from " + file.name + " on the host?"))
        run(() => transferFiles([file]), updated);
    };
    const types = select([["cars", "Cars"], ["tracks", "Tracks"]], kind, value => {
      kind = value;
      search = "";
      renderContent();
      buttons();
    });
    tools.prepend(label("Show", types));
    const localList = el("div", "edit-list"), remoteList = el("div", "edit-list");
    const transfer = button("Upload selected", upload, "primary needs-stop transfer");
    const count = el("span", "edit-note");
    const localTitle = el("h2", ""), remoteTitle = el("h2", "");
    const persistent = !!window.showDirectoryPicker;
    const choose = button(local.length || directory ? "Change folder" : "Choose content folder",
      () => persistent ? connectFolder("choose") : source.click());
    const controls = bar(choose);
    if (directory && !local.length) controls.prepend(button("Reconnect", () => connectFolder("reconnect"), "primary"));
    if (persistent) controls.append(button("Choose once", () => source.click()));
    if (local.length || directory) controls.append(button(local.length ? "Disconnect" : "Forget folder", forgetFolder));
    controls.inert = reading;
    let note = reading ? "Reading local content…" :
      local.length ? folderName + " / " + kind + " · Only selected folders are sent." :
      directory ? "Saved folder “" + directory.name + "” · Reconnect to allow read access." :
      "Choose assettocorsa / content on this computer. " + (persistent
        ? "This browser remembers the folder until you disconnect." : "This browser needs a new selection each visit.");
    if (persistent && !reading && !local.length)
      note += " To reconnect automatically, select “Allow on every visit” when your browser offers it.";
    const left = el("article", "panel", localTitle, controls, source, hint(note), localList,
      bar(transfer, count));
    const right = el("article", "panel", remoteTitle, zip,
      bar(button("Install ZIP", () => zip.click(), "needs-stop"), ...tools.querySelectorAll("button")),
      hint("Back up a whole folder, including its skins or layouts."), remoteList);
    const installed = new Map();
    for (const car of catalog.cars) installed.set("cars/" + car.id.toLowerCase(), { ...car, kind: "cars" });
    for (const t of catalog.tracks) {
      const key = "tracks/" + t.trackId.toLowerCase();
      if (!installed.has(key)) installed.set(key, { kind: "tracks", id: t.trackId, name: t.name, layouts: [] });
      installed.get(key).layouts.push(t);
    }
    for (const key of selected) if (installed.has(key.toLowerCase())) selected.delete(key);
    const chosen = () => local.filter(f => selected.has(f.key));
    function total() {
      const items = chosen();
      count.textContent = items.length + " selected · " + sizeText(items.reduce((n,f) => n + f.size, 0));
      buttons();
    }
    function upload() {
      const items = chosen();
      if (!items.length) return;
      const skipped = items.reduce((n,f) => n + f.skipped, 0);
      if (!confirm("Upload " + items.length + " folder(s) to the server?\n" + items.map(f => f.key).join("\n") +
        (skipped ? "\n" + skipped + " hidden or unsupported files will be skipped." : ""))) return;
      run(() => transferFiles(items), updated);
    }

    async function transferFiles(items) {
      const session = token, batch = uploadBatch(items);
      try {
        if (items[0] instanceof File) return await batch.send(items[0], 0);
        let completed = 0;
        for (const item of items) {
          if (token !== session) return;
          const form = new FormData();
          for (const { file, path } of item.files)
            form.append("file", file, encodeURIComponent("content/" + path));
          try {
            const result = await batch.send(form, completed);
            if (token !== session) return;
            catalog = result;
            selected.delete(item.key);
            completed++;
          } catch (error) {
            if (token === session) render();
            throw new Error(completed + " uploaded. " + item.id + " — " + error.message);
          }
        }
        return catalog;
      } finally { batch.close(); }
    }
    function sourceRow(item) {
      const known = installed.has(item.key.toLowerCase());
      const reason = known ? "Installed" : !/^[a-zA-Z0-9_-]+$/.test(item.id) ? "Unsupported ID" :
        !item.files.length ? "No supported files" : item.files.length > 10000 ? "Over 10,000 files" :
        item.size > 2147483648 ? "Over 2 GiB" : "";
      const box = el("input", "");
      box.type = "checkbox";
      box.disabled = !!reason;
      box.checked = selected.has(item.key);
      box.onchange = () => { if (box.checked) selected.add(item.key); else selected.delete(item.key); total(); };
      const detail = sizeText(item.size) + " · " + item.files.length + " files" +
        (item.skipped ? " · " + item.skipped + " excluded" : "");
      return el("label", "folder-row", box, thumbnail(item, true),
        el("div", "", el("strong", "", item.id), hint(detail)),
        ...(reason ? [el("span", known ? "installed" : "edit-note", reason)] : []));
    }
    function serverRow(item) {
      const actions = bar();
      let detail;
      if (item.layouts) {
        const layouts = item.layouts;
        detail = layouts.length + (layouts.length === 1 ? " layout" : " layouts");
        let track = layouts[0];
        const use = button("Use track", () => { draft.race.track = track.key; changed(); render(); showView("presets"); });
        use.disabled = !track.hasModels;
        const dropdown = select(layouts.map(t => [t.key, t.name + " · " + t.pitBoxes + " pits" +
          (t.hasModels ? "" : " · Missing models") + (t.hasFastLane ? "" : " · No AI line")]), track.key,
          value => { track = layouts.find(t => t.key === value); use.disabled = !track.hasModels; });
        dropdown.setAttribute("aria-label", "Layout for " + item.id);
        actions.append(dropdown, use);
      } else {
        detail = item.physics + " · " + item.skins.length + " skins · " + (item.hasCollider ? "Collider" : "No collider");
        const use = button("Add to grid", () => add(item));
        use.disabled = item.physics === "Missing" || !item.skins.length;
        actions.append(use);
      }
      actions.append(button("Download ZIP", () => run(() => download(item), () => showToast("Download requested."))),
        button("Delete", () => confirmDelete(item, updated), "danger needs-stop"));
      return el("div", "folder-row", thumbnail(item, false),
        el("div", "", el("strong", "", item.name), hint(item.id + " · " + detail), actions));
    }
    function filter() {
      observer?.disconnect();
      observer = new IntersectionObserver(entries => {
        for (const e of entries) if (e.isIntersecting) {
          observer.unobserve(e.target);
          e.target.loadPreview();
        }
      });
      const match = item => item.kind === kind && [item.id, item.name, item.className, item.brand,
        ...item.layouts?.map(t => t.name) || []].join(" ").toLowerCase().includes(search.trim().toLowerCase());
      function list(node, title, caption, items, describe) {
        const matches = items.filter(match);
        title.textContent = caption + " · " + matches.length;
        node.replaceChildren();
        let offset = 0;
        const more = button("Show more", next);
        function next() {
          more.remove();
          node.append(...matches.slice(offset, offset + 40).map(describe));
          offset += 40;
          if (offset < matches.length) node.append(more);
          buttons();
        }
        next();
        if (!matches.length && (items !== local || local.length)) node.append(hint("No matching " + kind + "."));
      }
      list(localList, localTitle, "THIS COMPUTER", local, sourceRow);
      list(remoteList, remoteTitle, "SERVER", [...installed.values()], serverRow);
    }
    input.oninput = () => { search = input.value; filter(); };
    library.append(el("div", "grid-edit inventory manager", left, right));
    filter();
    total();
  }

  function renderContent() {
    const input = el("input", "");
    input.type = "search";
    input.placeholder = "Name, class or folder ID";
    input.value = search;
    const updated = result => { catalog = result; showToast("Library updated."); };
    const tools = bar(label("Search library", input),
      button("Rescan", () => run(() => api("editor/rescan", {}), updated), "needs-stop"), el("span", "edit-state"));
    library.replaceChildren(tools);
    if (catalog.canInstall) {
      renderManager(input, tools, updated);
      restoreFolder();
      return;
    }
    const results = el("div", "grid-edit inventory");
    library.append(results);
    function filter() {
      const match = (...values) => values.join(" ").toLowerCase().includes(search.toLowerCase().trim());
      const cars = catalog.cars.filter(c => match(c.id, c.brand, c.name, c.className));
      const tracks = catalog.tracks.filter(t => match(t.key, t.name));
      const show = (title, items, describe) => {
        if (!items.length) return panel(title + " · 0", hint("No matches in the host library."));
        const list = el("div", "edit-list");
        const more = button("Show more", next);
        let offset = 0;
        function next() {
          more.remove();
          list.append(...items.slice(offset, offset+50).map(describe), more);
          offset += 50;
          more.hidden = offset >= items.length;
        }
        next();
        return panel(title + " · " + items.length, list);
      };
      results.replaceChildren(show("CARS", cars, c => {
        const b = button("Add to grid", () => add(c));
        b.disabled = c.physics === "Missing" || !c.skins.length;
        return bar(el("div", "", el("strong", "", c.name), hint(c.id), hint(c.physics + " · " + c.skins.length +
          " skins · " + (c.hasCollider ? "Collider" : "No collider"))), b);
      }), show("TRACKS & LAYOUTS", tracks, t => {
        const b = button("Use track", () => { draft.race.track = t.key; changed(); render(); showView("presets"); });
        b.disabled = !t.hasModels;
        return bar(el("div", "", el("strong", "", t.name), hint(t.key), hint(t.pitBoxes + " pits · " +
          (t.hasModels ? "Models" : "Missing models") + (t.hasFastLane ? " · AI line" : " · No AI line"))), b);
      }));
    }
    input.oninput = () => { search = input.value; filter(); };
    filter();
  }

  function render() {
    renderPreset();
    renderGrid();
    renderContent();
    buttons();
  }

  const network = byId("network-editor");
  const networkTab = document.querySelector('[data-view="network"]');
  let networkState, checks, loadingNetwork = false;

  function warning(n) {
    return [n.serverName + " · Internet — " + n.hosting,
      n.hosting === "Public" ? "Kunos will publish your server name, public IP and event details."
        : "Anyone with the address can attempt to join. This race stays off the public list.",
      n.hasJoinPassword ? "Join password set." : "No join password.",
      "Steam authentication required. " + (n.upnp ? "Request UPnP forwarding" : "Manual forwarding")
        + " for TCP " + n.tcpPort + ", UDP " + n.udpPort + " and HTTP " + n.httpPort + "."].join("\n");
  }

  async function confirmHosting() {
    const n = await api("network");
    // Check the saved copy even if Admin was opened directly after a reload.
    const host = await api("editor");
    const saved = host.saved.some(p => p.id === host.hostId) ? await api("editor?id=" + host.hostId) : null;
    const reason = dirty ? "Your unsaved edits will be skipped."
      : saved && saved.revision !== host.hostRevision ? "The saved changes to this preset have not been applied."
      : draft?.id && draft.id !== host.hostId ? "The open preset “" + draft.race.name + "” is not applied." : "";
    if (reason && !confirm(reason + "\n\nStart with the applied event “" + host.hostName + "” and its grid?")) return null;
    if (n.hosting !== "Lan" && !confirm(warning(n) + (n.dedicated ? "" : "\nThe Windows launcher also requires desktop confirmation.") + "\n\nStart Internet hosting?")) return null;
    return n.revision;
  }

  function tick(title, checked, onChange) {
    const box = el("input", "");
    Object.assign(box, { type: "checkbox", checked, onchange: () => onChange(box.checked) });
    return el("label", "check", box, title);
  }

  function networkStatus() {
    if (!networkState || !network.childElementCount) return;
    const running = status?.launcher?.serverState === "RUNNING";
    const stopped = status?.launcher?.serverState === "STOPPED";
    const n = networkState;
    const live = running && status?.live?.serverRunning ? status.live.network : null;
    const internet = n.hosting !== "Lan";
    if (!running) checks = null;
    network.querySelector("fieldset").disabled = !stopped;
    byId("network-test").disabled = !running || loadingNetwork;
    byId("network-lock").textContent = stopped ? "Applies to the host and all its race presets."
      : "Stop the game server in Admin to edit network settings.";
    const lines = [running ? n.serverName + " · " + (internet ? "Internet — " + n.hosting : "LAN / VPN")
      : "Start the game server in Admin to test its ports."];
    lines.push(status?.bindingStatus || "Game address · " + n.bindAddress);
    if (n.dedicated) lines.push("Admin · " + status.webAddress + "admin");
    if (running && internet) lines.push(live
      ? "Steam " + live.steam + "   ·   Kunos " + live.lobby + "   ·   Forwarding " + live.mapping
        + "\n" + (live.publicAddress || "Waiting for a public IPv4 address")
      : "Waiting for Steam and lobby status…");
    if (running) for (const [name, key] of [["TCP", "Tcp"], ["UDP", "Udp"], ["HTTP", "Http"]]) {
      const field = key.toLowerCase();
      lines.push(name + " " + n[field + "Port"] + "   ·   " +
        (!checks ? "Unchecked" : checks[field] ? "Local OK" : "Local check failed") +
        (!internet ? "" : live?.["external" + key] ? "   ·   Outside traffic seen" : "   ·   Internet unverified"));
    }
    byId("network-results").textContent = lines.join("\n");
  }

  async function networkTask(task) {
    if (loadingNetwork) return;
    loadingNetwork = true;
    network.inert = true;
    const session = token;
    try {
      const result = await task();
      if (session !== token) return;
      if (result.revision) {
        networkState = result;
        checks = null;
        renderNetwork();
      } else checks = result;
    } catch (e) {
      if (!networkState) network.replaceChildren(panel("NETWORK UNAVAILABLE", hint(e.message), button("Retry", loadNetwork)));
      else showToast(e.message);
    } finally {
      loadingNetwork = false;
      network.inert = false;
      networkStatus();
    }
  }

  function loadNetwork() { return networkTask(() => api("network")); }

  function publicWebsite(n) {
    const { settings, link, qr, error } = n.players;
    const save = value => networkTask(async () => {
      const result = await api("editor/players", value);
      showToast(value.enabled ? "Player website started." : "Player website disabled.");
      return result;
    });
    const section = panel("PUBLIC PLAYER WEBSITE", hint("Optional. Anyone with the link can see the live session and roster. Steam sign-in is required to register. Keep admin port " + n.webPort + " private."));
    if (error) section.append(hint(error), bar(button("Forget saved website", () => save(settings))));
    if (link) {
      const address = el("a", "", link);
      Object.assign(address, { href: link, target: "_blank", rel: "noopener noreferrer" });
      const image = el("img", "");
      Object.assign(image, { src: "data:image/png;base64," + qr, width: 150, height: 150, alt: "Registration QR code" });
      section.append(hint("Listening on " + settings.bindAddress + ":" + settings.port +
        (settings.proxy ? " behind your HTTPS proxy." : " with HTTPS.") + " Open the link from another network to verify public access."),
        bar(address, button("Copy registration link", async () => {
          try { await navigator.clipboard.writeText(link); showToast("Link copied."); }
          catch { showToast("Select and copy the registration link."); }
        })), image, hint("Steam callback " + settings.origin + "/auth/steam/callback"),
        bar(button("Disable website", () => {
          if (confirm("Disconnect public visitors and disable the player website?")) save({ ...settings, enabled: false });
        })));
      return section;
    }
    const url = el("input", "");
    Object.assign(url, { type: "url", required: true, placeholder: "https://race.example.com" });
    const port = el("input", "");
    Object.assign(port, { type: "number", min: 1, max: 65535, required: true, value: settings.port });
    const mode = select([["proxy", "Local HTTPS reverse proxy"], ["direct", "Direct HTTPS certificate"]], "proxy", explain);
    const addresses = [...new Set(["127.0.0.1", ...n.addresses])];
    const bind = select(addresses.map(a => [a, a]), "127.0.0.1", () => {});
    const help = hint("");
    function explain() {
      bind.disabled = mode.value === "proxy";
      if (bind.disabled) bind.value = "127.0.0.1";
      help.textContent = bind.disabled
        ? "Point a local HTTPS proxy at http://127.0.0.1:" + port.value + " and preserve the public Host header. Forward TCP 443 to the proxy only."
        : "Install players.pfx in the host state folder or set ASRC_PLAYER_CERTIFICATE. Forward the public HTTPS port to this player listener only.";
    }
    port.oninput = explain;
    explain();
    const form = el("form", "", fields(label("Public HTTPS address", url), label("TLS setup", mode),
      label("Player bind address", bind), label("Player port", port)));
    form.onsubmit = e => e.preventDefault();
    section.append(form, help, bar(button("Enable website", () => {
      if (!form.reportValidity() || !confirm("Make the live session, race details and player roster available at " + url.value + "? This setting survives restarts.")) return;
      save({ enabled: true, proxy: mode.value === "proxy", origin: url.value.trim(), bindAddress: bind.value, port: port.valueAsNumber });
    }, "primary")));
    return section;
  }

  function renderNetwork() {
    const n = { ...networkState };
    function input(key, title, secret = false) {
      const box = el("input", "");
      if (secret) Object.assign(box, { type: "password", maxLength: 128, autocomplete: "new-password",
        placeholder: n["has" + key[0].toUpperCase() + key.slice(1)] ? "Set · leave blank to keep" : "Not set" });
      else Object.assign(box, { type: "number", min: 1, max: 65535, required: true, value: n[key] });
      box.oninput = () => n[key] = secret ? box.value || null : box.valueAsNumber;
      if (!secret) return label(title, box);
      return el("div", "password-field", label(title, box), tick("Remove password", false, clear => {
        box.disabled = clear;
        box.value = "";
        n[key] = clear ? "" : null;
      }));
    }
    const note = hint("");
    const options = el("div", "edit-fields", tick("Forward game ports with UPnP", n.upnp, v => n.upnp = v));
    if (n.dedicated) options.append(tick("Start Internet hosting after a host restart", n.autoStart, v => n.autoStart = v));
    const mode = select([["Lan", "LAN / VPN"], ["Unlisted", "Internet — Unlisted"], ["Public", "Internet — Public"]],
      n.hosting, value => { n.hosting = value; explain(); });
    function explain() {
      options.hidden = n.hosting === "Lan";
      note.textContent = options.hidden ? "Local discovery and private VPN invites. No public listing or UPnP."
        : (n.hosting === "Public" ? "List this race in the Kunos lobby." : "Direct invitations only.")
          + " Steam authentication is required. Select the host’s LAN IPv4 address. Forward the three game ports. Keep admin port " + n.webPort + " private."
          + (n.missingSteamRuntime ? " Steam runtime not found in ~/.steam/sdk64. See the Linux setup instructions before launching." : "");
    }
    explain();
    const addresses = n.addresses.map(a => [a, a]);
    if (!n.addresses.includes(n.bindAddress)) addresses.unshift([n.bindAddress, n.bindAddress + " (unavailable)"]);
    const settings = el("fieldset", "",
      fields(label("Server visibility", mode), label("Bind address", select(addresses, n.bindAddress, v => n.bindAddress = v))),
      ...(n.dedicated ? [tick("Automatic game binding (DHCP)", n.automatic, v => n.automatic = v),
        hint("Select a private LAN address. Follow its adapter on the same subnet. An address change restarts the event once drivers leave. Admin access stays on its configured address or localhost. Check router forwarding after a change.")] : []),
      note, fields(input("tcpPort", "TCP port"), input("udpPort", "UDP port"), input("httpPort", "HTTP / Content Manager port")),
      options, el("h2", "", "ACCESS"), fields(input("joinPassword", "Join password", true), input("adminPassword", "In-game admin password", true)),
      hint("These passwords are stored on the host. The Web UI admin key stays separate."),
      bar(button("Save network settings", () => {
        if (!form.reportValidity()) return;
        const body = { ...n, upnp: !options.hidden && n.upnp, autoStart: !options.hidden && n.autoStart };
        if (body.autoStart && !confirm(warning({ ...body, hasJoinPassword: body.joinPassword == null ? n.hasJoinPassword : !!body.joinPassword })
            + "\n\nAllow automatic Internet hosting when this host starts, including after a reboot?")) return;
        networkTask(async () => {
          const saved = await api("editor/network", body);
          showToast("Network settings saved.");
          return saved;
        });
      }, "primary"), button("Reload", loadNetwork)));
    const lock = hint("");
    lock.id = "network-lock";
    const form = el("form", "", settings);
    form.onsubmit = e => e.preventDefault();
    const results = el("p", "edit-state");
    results.id = "network-results";
    const test = button("Test connectivity", () => networkTask(() => api("editor/check-network", {})));
    test.id = "network-test";
    network.replaceChildren(panel("HOSTING", lock, form), panel("NETWORK STATUS", results,
      bar(test, hint("Only a join from another network confirms Internet access."))));
    if (n.players) network.append(publicWebsite(n));
    networkStatus();
  }

  function refresh() {
    networkTab.hidden = !(controlToken && status?.networkAdmin);
    if (token !== controlToken) {
      token = controlToken;
      networkState = checks = null;
      network.replaceChildren();
      if (!token && network.parentElement.classList.contains("active")) showView("admin");
      observer?.disconnect();
      deleteDialog?.close();
      local = [];
      directory = null;
      folderName = "";
      folderChecked = reading = false;
      selected.clear();
      draft = catalog = null;
      dirty = false;
      search = "";
      views.forEach(v => v.replaceChildren());
      preset.hidden = !token;
      byId("preset-summary").hidden = !!token;
      for (const name of ["grid", "content"]) {
        document.querySelector('[data-view="' + name + '"]').hidden = !token;
        if (!token && byId("view-" + name).classList.contains("active")) showView("presets");
      }
    }
    if (!networkTab.hidden && network.parentElement.classList.contains("active")) {
      if (!network.childElementCount) loadNetwork();
      else networkStatus();
    }
    if (token && !busy && !preset.childElementCount && views.some(v => v.parentElement.classList.contains("active"))) {
      views.forEach(v => v.replaceChildren(hint("Loading host library…")));
      open();
    }
    restoreFolder();
    buttons();
  }

  window.raceEditor = { refresh, confirmHosting };
  refresh();
})();
