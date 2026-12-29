(() => {
  const root = document.getElementById("boards");
  const nav = document.querySelector('[data-view="boards"]');
  const tabs = ["Race history", "Lap records", "Driver standings", "Driver profiles", "Championship"];
  let data, page = tabs[0], filters = {}, accessKey, checked = 0, version = 0, order = "Wins";
  const el = (tag, cls, ...children) => {
    const node = document.createElement(tag);
    node.className = cls;
    node.append(...children);
    return node;
  };
  const button = (text, fn, cls = "") => {
    const b = el("button", "action " + cls, text);
    b.type = "button";
    b.onclick = () => Promise.resolve().then(fn).catch(fail);
    return b;
  };
  const hint = text => el("p", "edit-note", text);
  const panel = (name, ...items) => el("article", "panel", el("h2", "", name), ...items);
  const bar = (...items) => el("div", "edit-bar", ...items);
  const fields = (...items) => el("div", "edit-fields", ...items);
  const label = (title, control) => {
    control.setAttribute("aria-label", title);
    return el("label", "", title, control);
  };
  const admin = () => data?.access === "admin";
  const fail = err => showToast(err.message, true);
  const date = run => new Date(run.started).toLocaleString();
  const track = run => [run.track, run.layout].filter(Boolean).join(" / ");
  const clock = t => Number.isFinite(t) && t > 0 ? Math.floor(t / 60000) + ":" + (t % 60000 / 1000).toFixed(3).padStart(6, "0") : "—";
  const pct = (n, d) => d ? (100 * n / d).toFixed(1) + "%" : "—";
  const name = d => d.name + (d.bot ? " · AI" : d.verified ? "" : " · LAN");
  const uniq = a => [...new Set(a)].sort();
  const eligible = d => !d.bot || data.rankBots;
  const byTime = (a, b) => a.driver.best - b.driver.best;
  const profileLink = d => {
    const text = name(d) + (d.self ? " · You" : "");
    if (!eligible(d)) return text;
    return button(text, () => { filters.driver = String(d.id); page = tabs[3]; render(); }, "driver-link");
  };
  function select(title, values, current, onChange) {
    const box = el("select", "");
    for (const [id, text] of values) box.add(new Option(text, id));
    box.value = current ?? "";
    box.onchange = () => onChange(box.value);
    return label(title, box);
  }
  function input(title, type, value, change) {
    const box = el("input", "");
    Object.assign(box, { type, value });
    box.onchange = () => change(type === "number" ? box.valueAsNumber : box.value);
    return label(title, box);
  }
  function table(columns, rows) {
    if (!rows.length) return hint("No matching entries.");
    const row = (tag, values) => el("tr", "", ...values.map(value => el(tag, "", value ?? "—")));
    return el("div", "board-scroll", el("table", "", el("thead", "", row("th", columns)),
      el("tbody", "", ...rows.map(values => row("td", values)))));
  }
  async function api(path, body, raw = false) {
    const headers = controlToken ? { "X-ASRC-Control": controlToken } : {};
    if (body) headers["Content-Type"] = "application/json";
    const response = await fetch(adminBase + "/api/v1/" + path,
      { headers, cache: "no-store", method: body ? "POST" : "GET", body: body && JSON.stringify(body) });
    if (!response.ok) throw Error((await response.json().catch(() => null))?.message || "History unavailable.");
    return raw ? response.blob() : response.json();
  }
  async function access() {
    const key = controlToken + ":" + (me?.steamId || "");
    if (key === accessKey && Date.now() - checked < 30000) return;
    if (key !== accessKey) {
      version++;
      data = null; filters = {}; page = tabs[0];
      root.replaceChildren();
    }
    accessKey = key;
    checked = Date.now();
    try {
      const probe = await api("boards?probe");
      if (key !== accessKey) return;
      nav.hidden = probe.access === "off";
      if (nav.hidden) { data = null; root.replaceChildren(); }
      if (nav.classList.contains("active")) {
        if (nav.hidden) showView("live");
        else if (!data || probe.access !== data.access) await load();
      }
    } catch { nav.hidden = true; }
  }
  async function load(season = data?.season) {
    const id = ++version;
    try {
      const next = await api("boards" + (season ? "?season=" + encodeURIComponent(season) : ""));
      if (id !== version) return;
      if (next.access === "off") { root.replaceChildren(); nav.hidden = true; showView("live"); return; }
      data = next;
      delete filters.driver;
      render();
    } catch (e) { root.replaceChildren(hint(e.message), button("Retry", () => load())); }
  }
  async function change(body, warning) {
    if (!admin() || (warning && !confirm(warning))) return;
    await api("history", body);
    showToast(body.action === "snapshot" ? "Backup saved." : "History updated.");
    await load(["season", "restore"].includes(body.action) ? null : data.season);
  }
  function download(blob, file) {
    const a = el("a", "");
    a.href = URL.createObjectURL(blob);
    a.download = file;
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 5000);
  }
  function csv(run, entries) {
    function cell(value) {
      let text = String(value ?? "");
      if (/^\s*[=+@-]/.test(text)) text = "'" + text;
      return '"' + text.replaceAll('"', '""') + '"';
    }
    const rows = [["Date", "Event", "Track", "Layout", "Position", "Grid", "Driver", "AI", "Car", "Laps",
      "Time", "Best lap", "Finished", "DNF", "Disconnected"]];
    for (const car of entries) for (const d of car.drivers)
      rows.push([run.started, run.event, run.track, run.layout, car.position, car.grid, d.name, d.bot, car.model,
        d.laps, clock(car.total), clock(d.best), car.finished, car.dnf, d.disconnected]);
    const text = rows.map(r => r.map(cell).join(",")).join("\r\n");
    download(new Blob(["\ufeff" + text], {type:"text/csv"}), "race-" + run.id + ".csv");
  }

  function matchingRuns() {
    return data.runs.filter(r => (!filters.track || track(r) === filters.track)
      && (!filters.from || Date.parse(r.started) >= +new Date(filters.from + "T00:00:00"))
      && (!filters.to || Date.parse(r.started) <= +new Date(filters.to + "T23:59:59.999")));
  }
  function filterPanel() {
    const cars = data.runs.flatMap(r => r.cars);
    const drivers = new Map(cars.flatMap(c => c.drivers).filter(eligible).map(d => [String(d.id), name(d)]));
    function set(k, v) { filters[k] = v; render(); }
    const filter = (title, key, values) => select(title, [["", "All"], ...values.map(v => [v, v])], filters[key], v => set(key, v));
    const pick = fields(select("Season", [["*", "All seasons"], ...data.seasons.map(s => [s, s])], data.season,
      s => { filters = {}; load(s); }),
      filter("Track & layout", "track", uniq(data.runs.map(track))),
      filter("Car", "car", uniq(cars.map(c => c.model))),
      select("Driver", [["", "All"], ...[...drivers].sort((a,b) => a[1].localeCompare(b[1]))], filters.driver, v => set("driver", v)),
      input("From", "date", filters.from || "", v => set("from", v)),
      input("Through", "date", filters.to || "", v => set("to", v)));
    if (page === tabs[1]) pick.append(filter("Session", "kind", ["Practice","Qualifying","Race"]));
    return el("div", "panel", pick, bar(button("Clear filters", () => { filters = {}; render(); }),
      button("Refresh", () => load()), hint(data.access === "personal" ? "Only your verified results are visible."
        : "LAN identities are unverified and kept separate from Steam accounts.")));
  }
  function rows(allDrivers = false) {
    const output = [];
    for (const run of matchingRuns()) for (const car of run.cars) {
      if (filters.car && car.model !== filters.car) continue;
      for (const driver of car.drivers) if (eligible(driver) && (allDrivers || !filters.driver || driver.id == filters.driver))
        output.push({run, car, driver});
    }
    return output;
  }
  function results() {
    const races = matchingRuns().filter(r => r.kind === "Race" && r.cars.some(c =>
      (!filters.car || c.model === filters.car) && (!filters.driver || c.drivers.some(d => d.id == filters.driver))));
    const section = panel("RACE HISTORY · " + races.length);
    if (!races.length) section.append(hint("No races match these filters. Completed qualifying and practice laps appear under Lap records."));
    for (const run of races) {
      const cars = run.cars.filter(c => c.show).sort((a,b) => (a.position || 999) - (b.position || 999));
      const first = cars.find(c => c.position === 1);
      const block = el("details", "board-race", el("summary", "", el("strong", "", run.event + " · " + track(run)),
        el("span", "", date(run) + " · " + run.status.replaceAll("_"," ") + " · " + run.season)));
      const commands = bar(button("Download CSV", () => csv(run, cars)));
      if (admin()) commands.append(button("Delete result", () => change({action:"delete", run:run.id},
        "Delete this race and all its lap records? This cannot be undone.")));
      block.ontoggle = () => {
        if (!block.open || block.childElementCount > 1) return;
        const columns = ["Pos", "Grid", "Change", "Drivers", "Team", "Car", "Laps", "Time", "Gap", "Best lap", "Status"];
        if (data.humanPositions) columns.splice(1,0,"Human");
        block.append(table(columns, cars.map(c => {
          const delta = c.grid - c.position;
          const gap = !first || !c.position || c === first ? "—" : first.laps > c.laps ? "+" + (first.laps - c.laps) + "L"
            : c.total >= first.total ? "+" + ((c.total - first.total) / 1000).toFixed(3) : "—";
          const line = [c.position || "—", c.grid || "—", c.grid && c.position ? (delta > 0 ? "+" : "") + delta : "—",
            el("div", "", ...c.drivers.map(d => el("div", "", profileLink(d), d.disconnected ? " · DC" : ""))),
            c.team || "—", c.model, c.laps, clock(c.total), gap, clock(Math.min(...c.drivers.map(d => d.best || Infinity))),
            c.dnf ? "DNF" : c.finished ? "Finished" : "Incomplete"];
          if (data.humanPositions) line.splice(1,0,c.humanPosition || "—");
          return line;
        })), commands);
      };
      section.append(block);
    }
    root.append(section);
  }
  function records() {
    const groups = new Map();
    for (const row of rows().filter(r => r.driver.best && (!filters.kind || r.run.kind === filters.kind)).sort(byTime)) {
      const key = track(row.run) + " · " + row.car.model;
      if (!groups.has(key)) groups.set(key, new Map());
      const group = groups.get(key);
      if (!group.has(row.driver.id)) group.set(row.driver.id, row);
    }
    if (!groups.size) root.append(panel("LAP RECORDS", hint("No timed laps match these filters.")));
    for (const [key, group] of groups) {
      const entries = [...group.values()], best = entries[0].driver.best;
      const head = ["Rank","Driver","Lap time","Gap","Session","Date"];
      if (admin()) head.push("");
      root.append(panel(key, table(head, entries.map(({run, car, driver}, i) => {
        const row = [i+1, profileLink(driver), clock(driver.best), "+" + ((driver.best-best)/1000).toFixed(3), run.kind, date(run)];
        if (admin()) row.push(button("Remove time", () => change({action:"lap",run:run.id,slot:car.index,driver:driver.index,lap:driver.best},
          "Remove this recorded time and promote the next best lap?")));
        return row;
      }))));
    }
    if (admin() && filters.track && data.season !== "*") {
      const run = matchingRuns()[0];
      if (run) root.append(bar(button("Reset lap records", () => change({action:"reset-laps",season:data.season,track:run.track,
        layout:run.layout,model:filters.car || ""}, "Clear all lap times for " + filters.track + " · " + (filters.car || "all cars")
        + " in " + data.season + "? Includes all drivers, dates and session types. Race results are kept."))));
    }
  }
  function standings(profile) {
    const people = new Map();
    for (const row of rows()) {
      const {driver:d, car:c, run:r} = row;
      if (!people.has(d.id)) people.set(d.id, {
        driver:d, starts:0, wins:0, podiums:0, poles:0, fastest:0, finished:0, dnf:0, sum:0,
        gained:0, laps:0, km:0, cars:new Map(), pbs:new Map(), history:[]
      });
      const p = people.get(d.id);
      p.history.push(row);
      p.laps += d.laps;
      p.km += d.laps * r.metres / 1000;
      p.cars.set(c.model, (p.cars.get(c.model) || 0) + 1);
      const key = track(r) + " · " + c.model;
      if (d.best && (!p.pbs.has(key) || byTime(row,p.pbs.get(key)) < 0)) p.pbs.set(key,row);
      if (r.kind !== "Race" || r.status !== "finished") continue;
      p.starts++;
      if (c.grid === 1) p.poles++;
      if (d.fastest) p.fastest++;
      if (c.dnf) p.dnf++;
      if (!c.finished || !c.position) continue;
      p.finished++;
      p.sum += c.position;
      if (c.grid) p.gained += c.grid - c.position;
      if (c.position === 1) p.wins++;
      if (c.position <= 3) p.podiums++;
    }
    const metrics = {
      "Wins":p=>p.wins, "Podiums":p=>p.podiums, "Fastest laps":p=>p.fastest, "Poles":p=>p.poles,
      "Races":p=>p.starts, "Win %":p=>p.wins/p.starts, "Finish %":p=>p.finished/p.starts,
      "Avg finish":p=>p.sum/p.finished, "Net places":p=>p.gained, "DNFs":p=>p.dnf,
      "Laps":p=>p.laps, "Distance (km)":p=>p.km
    };
    const stats = Object.keys(metrics);
    const values = p => [p.wins,p.podiums,p.fastest,p.poles,p.starts,pct(p.wins,p.starts),
      pct(p.finished,p.starts),p.finished ? (p.sum/p.finished).toFixed(2) : "—",p.gained,p.dnf,p.laps,p.km.toFixed(1)];
    const list = [...people.values()];
    if (!profile) {
      const score = p => {
        const n = metrics[order](p);
        return isNaN(n) ? -Infinity : order === "Avg finish" ? -n : n;
      };
      list.sort((a,b) => score(b)-score(a) || b.wins-a.wins || b.podiums-a.podiums || name(a.driver).localeCompare(name(b.driver)));
      root.append(panel("DRIVER STANDINGS", fields(select("Rank by",stats.map(k => [k,k]),order,v => { order=v; render(); })),
        hint("Finishing positions include AI. Wins and podiums count completed races only. Laps and distance include all sessions."),
        table(["Rank","Driver", ...stats], list.map((p,i) => [i+1,profileLink(p.driver),...values(p)]))));
      return;
    }
    const p = list.find(x => x.driver.self) || list[0];
    if (!p) return root.append(panel("DRIVER PROFILES",hint("No drivers match these filters.")));
    const fav = [...p.cars].sort((a,b) => b[1]-a[1])[0];
    root.append(panel(name(p.driver), hint("Select a driver above to switch profiles. Most used car · " + fav[0]),
      el("div","board-stats",...stats.map((s,i) => el("div","",s,el("strong","",values(p)[i]))))),
      panel("PERSONAL BESTS",table(["Track & layout","Car","Time","Session","Date"],
        [...p.pbs.values()].map(({run:r,car:c,driver:d}) => [track(r),c.model,clock(d.best),r.kind,date(r)]))),
      panel("PERFORMANCE HISTORY",table(["Date","Event","Track","Session","Car","Grid","Result","Laps","Best lap"],
        p.history.map(({run:r,car:c,driver:d}) => [date(r),r.event,track(r),r.kind,c.model,c.grid || "—",
          r.kind !== "Race" ? "—" : c.dnf ? "DNF" : c.finished ? c.position : "Incomplete", d.laps,clock(d.best)]))));
  }
  function championship() {
    root.append(fields(select("Season",data.seasons.map(s => [s,s]),data.season, s => load(s))));
    if (!data.championship) return;
    root.append(panel(data.season + " · CHAMPIONSHIP",
      hint("Points by finishing position · " + data.scoring.join(" / ")),
      hint("Finished races across all tracks. Retirements score zero. Ties use wins, then podiums, then driver name."),
      table(["Rank","Driver","Starts","Wins","Podiums","Points"], data.championship.map((r,i) =>
        [i + 1,r.name + (r.bot ? " · AI" : ""),r.starts,r.wins,r.podiums,r.points]))));
  }
  function settings() {
    const cfg = data.config, opts = {...cfg.options};
    function check(key, title) {
      const box = el("input", "");
      box.type = "checkbox";
      box.checked = opts[key];
      box.onchange = () => opts[key] = box.checked;
      return el("label", "check", box, title);
    }
    let next = "", season = cfg.season;
    let scores = data.currentScoring.join(", ");
    const restore = el("input", "");
    restore.type = "file";
    restore.accept = ".json";
    const file = label("Backup file",restore);
    root.append(panel("RECORDING",hint("Stop the race server before making changes. Recording starts at the next launch."),
      fields(check("enabled","Record session history"),check("humanOnly","Require human drivers"),
        input("Minimum human drivers","number",opts.minimumHumans,v => opts.minimumHumans=v)),
      hint("Spectators and idle connections do not count. The session options below control lap records."),
      fields(check("practice","Practice laps"),check("qualifying","Qualifying laps"),check("race","Race laps"),
        check("cleanOnly","Exclude laps with cuts")),
      el("h2","","VISIBILITY"),
      fields(check("public","Share leaderboards with all viewers"),check("personal","Let signed-in players see their own results"),
        check("showBots","Show AI in race results"),check("rankBots","Rank AI on leaderboards"),check("humanPositions","Show human positions alongside overall")),
      el("h2","","CHAT & RETENTION"),
      fields(check("chat","Log in-game chat for admins"),input("Keep days · 0 for unlimited","number",opts.retentionDays,v => opts.retentionDays=v)),
      hint("Chat logging works independently. Commands are excluded. Tell drivers when logging is on. Retention covers all seasons and chat."),
      el("h2","","AUTOMATIC BACKUPS"),
      fields(input("Interval in hours · 0 for off","number",opts.backupHours,v => opts.backupHours=v),
        input("Backups to keep · 1–100","number",opts.keepBackups,v => opts.keepBackups=v)),
      hint("Runs while the admin Web UI service is running. The next successful backup removes older copies beyond this limit."),
      bar(button("Save settings", () => change({action:"settings", options:opts},
        [opts.public && !cfg.options.public ? "Share all recorded results and driver names with everyone who can access the player site?" : "",
          opts.retentionDays && opts.retentionDays !== cfg.options.retentionDays ? "Older results and messages will be permanently deleted." : ""].filter(Boolean).join(" ")), "primary"))),
      panel("CHAMPIONSHIP · " + cfg.season,
        fields(input("Points from first place down, separated by commas","text",scores,v => scores=v)),
        hint("Overall positions count, including AI. Each co-driver earns the car’s points. New seasons inherit this table."),
        bar(button("Save points", () => {
          if (!/^\s*\d+(\s*,\s*\d+)*\s*$/.test(scores)) throw Error("Enter whole points separated by commas.");
          return change({action:"points",season:cfg.season,points:scores.split(",").map(Number)},
            "Recalculate all races in " + cfg.season + " with these points?");
        }))),
      panel("SEASONS · " + cfg.season,fields(input("New season name","text","",v => next=v)),
        bar(button("Start season", () => change({action:"season",season:next}, "Archive the current season and start a new one?"))),
        fields(select("Season to clear",cfg.seasons.map(s=>[s,s]),season,v=>season=v)),
        bar(button("Clear season", () => change({action:"clear-season",season},"Permanently remove every result and lap in " + season + "? Chat is kept.")))),
      panel("BACKUP & RESTORE",hint("Keep backups private. They include driver identifiers, settings, all seasons and chat."),
        bar(button("Back up now", () => change({action:"snapshot"})),
          button("Download backup",async () => download(await api("history/backup",null,true),"race-control-history.json"))),
        ...(data.backupError ? [hint(data.backupError)] : []),
        ...(data.snapshots.length ? [table(["Server backup","Size",""],data.snapshots.map(s =>
          [new Date(s.at).toLocaleString(), Math.ceil(s.bytes/1024) + " KB",
            button("Restore", () => change({action:"restore",snapshot:s.name},
              "Replace history and settings with this backup? Public sharing and chat logging will be switched off."))]))] : [hint("No server backups yet.")]),
        fields(file),bar(button("Restore backup",async () => {
          if (!restore.files.length) throw Error("Choose a backup first.");
          await change({action:"restore",backup:JSON.parse(await restore.files[0].text())},
            "Replace all recorded data and settings? Public sharing and chat logging will be switched off.");
        }))));
  }
  async function chat() {
    const id = version;
    const lines = await api("history/chat");
    if (version !== id || !admin() || page !== "Chat log") return;
    const box = el("div","");
    function search(term) {
      box.replaceChildren(table(["Date","Season","Track","Sender","Message"],lines.filter(l =>
        (l.sender + " " + l.message).toLowerCase().includes(term.toLowerCase()))
        .map(l => [new Date(l.at).toLocaleString(),l.season,l.track,l.sender,l.message])));
    }
    search("");
    root.append(panel("CHAT LOG · " + (data.config.options.chat ? "ON" : "OFF"),hint("Admin only · latest 500 messages"),
      fields(input("Find sender or message","search","",search)),bar(button("Refresh",() => load()),
        button("Clear chat log",() => change({action:"clear-chat"},"Permanently delete all recorded messages across every season?"))),box));
  }
  function render() {
    const pages = admin() ? [...tabs,"Chat log","Settings"] : data.access === "personal" ? tabs.slice(0,4) : tabs;
    if (!pages.includes(page)) page = tabs[0];
    root.replaceChildren(bar(...pages.map(p => button(p,() => { page=p; render(); },page===p ? "primary" : ""))));
    if (page === "Settings") return settings();
    if (page === "Chat log") return chat().catch(fail);
    if (page === "Championship") return data.season === "*" ? load(data.seasons.at(-1)) : championship();
    root.append(filterPanel());
    if (page === tabs[0]) results();
    else if (page === tabs[1]) records();
    else standings(page === tabs[3]);
  }
  window.boards = { access, load };
})();
