(() => {
  const byId = id => document.getElementById(id);
  const preset = byId("preset-editor"), grid = byId("grid-editor"), library = byId("content-editor");
  const views = [preset, grid, library];
  let token = "", draft, catalog, busy = false, dirty = false, row = 0, search = "";
  const roles = ["Open with bot", "Bot", "Player", "Spectator"];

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
  function buttons() {
    const stopped = status?.launcher?.serverState === "STOPPED";
    for (const view of views) {
      view.inert = busy;
      view.querySelectorAll(".needs-stop").forEach(b => {
        b.disabled = !stopped || (b.classList.contains("apply") && (!draft?.id || dirty));
      });
      view.querySelectorAll(".edit-state").forEach(node => {
        node.textContent = busy ? "Working…" : (dirty ? "Unsaved changes" : draft?.id ? "Saved preset" : "Host event")
          + (stopped ? " · Server stopped" : " · Stop the server to apply or rescan");
      });
    }
  }

  async function api(path, body) {
    const headers = { "X-ASRC-Control": token };
    const upload = body instanceof File;
    if (body) headers["Content-Type"] = upload ? "application/zip" : "application/json";
    const response = await fetch("/api/v1/" + path, {
      method: body ? "POST" : "GET", headers, body: upload ? body : JSON.stringify(body)
    });
    const data = await response.json().catch(() => null);
    if (!response.ok) throw new Error(data?.message || "Request failed (" + response.status + ").");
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

  function open(id) {
    if (dirty && !confirm("Discard unsaved preset and grid changes?")) return render();
    run(() => Promise.all([api("editor" + (id ? "?id=" + id : "")), api("content")]), result => {
      [draft, catalog] = result;
      dirty = false;
      row = 0;
    });
  }

  function save(copy) {
    const { id, revision, race } = draft;
    run(() => api("editor/save", { id, revision, copy, race }), result => {
      draft = result;
      dirty = false;
      showToast("Preset and grid saved.");
    });
  }

  function apply() {
    const { id, revision, hostRevision, race } = draft;
    if (!confirm("Replace the host selection with " + race.name + " for the next launch?")) return;
    run(() => api("editor/apply", { id, revision, hostRevision }), result => {
      draft = result;
      pollStatus();
      showToast("Event selected. Launch from Admin when ready.");
    });
  }

  function actions() {
    return bar(el("span", "edit-state"), button(draft.id ? "Save changes" : "Save as preset", () => save(false), "primary"),
      ...(draft.id ? [button("Save copy", () => save(true))] : []),
      button("Apply to host", apply, "apply needs-stop"));
  }

  function renderPreset() {
    const r = draft.race;
    const list = select([["", "Current host event"], ...draft.saved.map(p => [p.id, p.name])], draft.id || "", open);
    const track = select(catalog.tracks.map(t => [t.key, t.name + " · " + t.key]), r.track,
      key => { r.track = key; changed(); renderGrid(); });
    const weather = select(catalog.weather.map(w => [w.id, w.name]), r.weather, id => { r.weather = id; changed(); });
    preset.replaceChildren(
      bar(label("Open preset", list), button("Reload", () => open(draft.id)), button("Edit grid · " + r.grid.length, () => showView("grid"))),
      panel("EVENT", fields(field(r, "name", "Preset name"), field(r, "serverName", "Server name"),
        label("Track & layout", track), label("Weather", weather))),
      panel("SESSIONS", fields(field(r, "hour", "Start hour · 0–23", 0, 23), field(r, "practice", "Practice · min", 0, 1440),
        field(r, "qualifying", "Qualifying · min", 0, 1440), field(r, "laps", "Race laps", 1, 999)),
        hint("Set practice or qualifying to 0 to skip it.")),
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
    grid.replaceChildren(bar(label("Slots", count), label("Car class", category), button("Auto-fill", fill),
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
      const file = el("input", "");
      file.type = "file";
      file.accept = ".zip";
      const install = () => {
        const zip = file.files[0];
        if (!zip || zip.size > 1073741824) return showToast("Choose a ZIP up to 1 GiB.", true);
        if (confirm("Install new content from " + zip.name + " on the host?"))
          run(() => api("editor/install", zip), updated);
      };
      library.append(panel("INSTALL NEW CONTENT", bar(label("ZIP archive", file), button("Install ZIP", install, "needs-stop")),
        hint("Use a trusted ZIP up to 1 GiB with one content/cars/id or content/tracks/id folder. Existing folders are protected.")));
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

  function refresh() {
    if (token !== controlToken) {
      token = controlToken;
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
    if (token && !busy && !preset.childElementCount && views.some(v => v.parentElement.classList.contains("active"))) {
      views.forEach(v => v.replaceChildren(hint("Loading host library…")));
      open("");
    }
    buttons();
  }

  window.raceEditor = { refresh };
  refresh();
})();
