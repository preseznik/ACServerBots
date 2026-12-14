-- Server-delivered Race Control. Only the server can grant access or apply changes.
local APPLY, SKIP, RESTART, EXTEND, START, ANNOUNCE, RESET = 1, 2, 3, 4, 5, 6, 7
local TUNE, CLEAR, STOP, RESUME, RECOVER, RETIRE, WARN, PIT, KICK, BAN = 8, 9, 10, 11, 12, 13, 14, 15, 16, 17
local sessions = { 'Practice', 'Qualifying', 'Race' }
local response = {
    'Racecraft updated', 'Session advanced', 'Session restarted', 'Session extended', 'Start requested',
    'Announcement sent', 'Preset restored', 'Bot settings applied', 'Bot settings restored', 'Bot stopped',
    'Bot resumed', 'Bot recovered', 'Bot retired', 'Warning sent', 'Driver returned to pits',
    'Kick requested', 'Ban requested'
}
local controls = {
    { key = 'skill', label = 'Skill' }, { key = 'skillVariance', label = 'Skill variance' },
    { key = 'aggression', label = 'Aggression' }, { key = 'aggressionVariance', label = 'Aggression variance' }
}
local accent, muted = rgbm(0.75, 0.96, 0.28, 1), rgbm(0.68, 0.74, 0.82, 1)
local bestColor, highlight = rgbm(0.85, 0.61, 1, 1), rgbm(0.23, 0.32, 0.14, 1)
local board, incoming, host, values = nil, nil, nil, {}
local page, selected, editing, confirmation = 'Session', nil, {}, nil
local pending, feedback, feedbackUntil = 0, '', 0
local app, tower
local function available() return board ~= nil and ui.time() < board.expires end
local function admin() return host ~= nil and ui.time() < host.expires and available() end
local function valid(t) return t and t > 0 and t < 999999999 end
local function flag(bits, mask) return bit.band(bits, mask) ~= 0 end
local function notice(text) feedback, feedbackUntil = text, ui.time() + 4 end

local send = ac.OnlineEvent({
    ac.StructItem.key('ASRC_RaceHostCommand'),
    revision = ac.StructItem.uint32(),
    action = ac.StructItem.byte(),
    skill = ac.StructItem.byte(),
    skillVariance = ac.StructItem.byte(),
    aggression = ac.StructItem.byte(),
    aggressionVariance = ac.StructItem.byte(),
    target = ac.StructItem.byte(),
    ticket = ac.StructItem.uint32(),
    message = ac.StructItem.string(96)
}, function () end)

ac.OnlineEvent({
    ac.StructItem.key('ASRC_RaceHostState'),
    revision = ac.StructItem.uint32(),
    session = ac.StructItem.byte(),
    waiting = ac.StructItem.byte(),
    bots = ac.StructItem.byte(),
    reply = ac.StructItem.byte(),
    skill = ac.StructItem.byte(),
    skillVariance = ac.StructItem.byte(),
    aggression = ac.StructItem.byte(),
    aggressionVariance = ac.StructItem.byte(),
    ownPace = ac.StructItem.uint32(),
    botPace = ac.StructItem.uint32(),
    sampleBots = ac.StructItem.byte(),
    suggested = ac.StructItem.byte(),
    sameModel = ac.StructItem.byte(),
    canSkip = ac.StructItem.byte(),
    canExtend = ac.StructItem.byte()
}, function (sender, state)
    if sender ~= nil then return end
    local now = ui.time()
    -- Do not overwrite sliders during a drag. A revision invalidates pending confirmations.
    if not host or host.revision ~= state.revision or state.reply ~= 0 or now >= host.expires
        or (pending > 0 and now >= pending) then
        for _, c in ipairs(controls) do values[c.key] = state[c.key] end
        confirmation, pending, editing = nil, 0, {}
    end
    host = { revision = state.revision, expires = now + 5, bots = state.bots == 1, canSkip = state.canSkip == 1,
        own = state.ownPace, botsPace = state.botPace, sample = state.sampleBots, same = state.sameModel == 1,
        skill = state.skill, suggested = state.suggested, canExtend = state.canExtend == 1 }
    if state.reply ~= 0 then notice(response[state.reply] or 'Request declined. Check the current driver or session.') end
end)

-- Copy CSP packet data here. Only publish a complete timing frame, even on large grids.
ac.OnlineEvent({
    ac.StructItem.key('ASRC_RaceTiming'),
    frame = ac.StructItem.uint32(),
    offset = ac.StructItem.byte(),
    count = ac.StructItem.byte(),
    total = ac.StructItem.byte(),
    session = ac.StructItem.byte(),
    phase = ac.StructItem.byte(),
    seconds = ac.StructItem.uint32(),
    lapLimit = ac.StructItem.uint16(),
    leaderLap = ac.StructItem.uint16(),
    connected = ac.StructItem.byte(),
    ready = ac.StructItem.byte(),
    required = ac.StructItem.byte(),
    slots = ac.StructItem.array(ac.StructItem.byte(), 16),
    flags = ac.StructItem.array(ac.StructItem.byte(), 16),
    laps = ac.StructItem.array(ac.StructItem.uint16(), 16),
    last = ac.StructItem.array(ac.StructItem.uint32(), 16),
    best = ac.StructItem.array(ac.StructItem.uint32(), 16),
    elapsed = ac.StructItem.array(ac.StructItem.uint32(), 16)
}, function (sender, p)
    if sender ~= nil then return end
    if p.offset == 0 then
        incoming = { frame = p.frame, session = p.session, phase = p.phase, seconds = p.seconds,
            limit = p.lapLimit, leader = p.leaderLap, connected = p.connected, ready = p.ready,
            required = p.required, rows = {}, bySlot = {}, fastest = 999999999, humans = 0, bots = 0 }
    end
    if not incoming or p.frame ~= incoming.frame or p.offset ~= #incoming.rows then return end
    for i = 0, p.count - 1 do
        local flags = p.flags[i]
        local r = { slot = p.slots[i], bot = flag(flags, 1), finished = flag(flags, 2), dnf = flag(flags, 4),
            spectator = flag(flags, 8), loading = flag(flags, 16), laps = p.laps[i], last = p.last[i],
            best = p.best[i], elapsed = p.elapsed[i] }
        if not (r.spectator or r.loading) then
            if r.bot then incoming.bots = incoming.bots + 1
            elseif not r.dnf then incoming.humans = incoming.humans + 1 end
            if valid(r.best) then incoming.fastest = math.min(incoming.fastest, r.best) end
        end
        incoming.rows[#incoming.rows + 1], incoming.bySlot[r.slot] = r, r
    end
    if #incoming.rows == p.total then
        incoming.expires = ui.time() + 5
        board = incoming
    end
end)

ac.OnlineEvent({
    ac.StructItem.key('ASRC_RaceRoster'),
    frame = ac.StructItem.uint32(),
    offset = ac.StructItem.byte(),
    count = ac.StructItem.byte(),
    tickets = ac.StructItem.array(ac.StructItem.uint32(), 16),
    skill = ac.StructItem.array(ac.StructItem.byte(), 16),
    aggression = ac.StructItem.array(ac.StructItem.byte(), 16),
    flags = ac.StructItem.array(ac.StructItem.byte(), 16),
    ping = ac.StructItem.array(ac.StructItem.uint16(), 16)
}, function (sender, p)
    if sender ~= nil or not incoming or p.frame ~= incoming.frame then return end
    for i = 0, p.count - 1 do
        local r = incoming.rows[p.offset + i + 1]
        if r then
            r.ticket, r.skill, r.aggression, r.ping = p.tickets[i], p.skill[i], p.aggression[i], p.ping[i]
            r.protected, r.tuned, r.stopped = flag(p.flags[i], 1), flag(p.flags[i], 2), flag(p.flags[i], 4)
            r.manual, r.override = flag(p.flags[i], 8), flag(p.flags[i], 16)
        end
    end
end)

local function request(action, row, message, skill, aggression)
    if not admin() or pending > 0 then return end
    pending, confirmation = ui.time() + 3, nil
    send({ revision = host.revision, action = action, target = row and row.slot or 0, ticket = row and row.ticket or 0,
        skill = skill or values.skill, skillVariance = values.skillVariance, aggression = aggression or values.aggression,
        aggressionVariance = values.aggressionVariance, message = message or '' })
end

local function confirm(label, action, row, width)
    local armed = confirmation and confirmation.action == action and ui.time() < confirmation.untilTime
        and confirmation.ticket == (row and row.ticket) and confirmation.slot == (row and row.slot)
    local caption = armed and 'Confirm ' .. label or label:gsub('^%l', string.upper)
    if ui.button(caption .. '##' .. action, vec2(width or -0.1, 28)) then
        if armed then request(action, row)
        else confirmation = { action = action, untilTime = ui.time() + 4,
            ticket = row and row.ticket, slot = row and row.slot } end
    end
end

local function lap(ms)
    if not valid(ms) then return '—' end
    return string.format('%d:%02d.%03d', math.floor(ms / 60000), math.floor(ms / 1000) % 60, ms % 1000)
end

local function car(row)
    local c = ac.getCar.serverSlot(row.slot)
    if c and c.sessionID == row.slot then return c end
    for i = 0, ac.getSim().carsCount - 1 do
        c = ac.getCar(i)
        if c and c.sessionID == row.slot then return c end
    end
end

local function name(row, c)
    local text = c and ac.getDriverName(c.index)
    return (text and text ~= '' and text or 'Slot ' .. (row.slot + 1)):gsub('##', '#')
end

local function clock()
    if board.phase == 1 then return 'Waiting for drivers' end
    if board.phase == 3 then return 'Session ended' end
    if board.phase == 4 then return 'Unlimited' end
    if board.phase == 2 then return 'Start in ' .. board.seconds .. 's' end
    if board.limit > 0 then return string.format('Lap %d / %d', math.min(board.limit, board.leader + 1), board.limit) end
    return string.format('%d:%02d left', math.floor(board.seconds / 60), board.seconds % 60)
end

local function header()
    ui.textColored(string.upper(sessions[board.session] or 'Server') .. '    /    ' .. clock(), accent)
    ui.sameLine(ui.windowWidth() - 96)
    ui.textColored(admin() and 'ADMIN' or 'DRIVER', muted)
    ui.separator()
end

local function messageBox(text, key, label, action, row)
    ui.setNextItemWidth(-112)
    text = ui.inputText('##' .. key, text)
    ui.sameLine()
    if ui.button(label, vec2(-0.1, 0)) then
        if #text >= 96 or not text:find('%S') or text:find('%c') then notice('Enter a short, single-line message (95 bytes max).')
        else request(action, row, text); return '' end
    end
    return text
end

local announcement = ''
local function count(n, label)
    return n .. ' ' .. label .. (n == 1 and '' or 's')
end

local function session()
    ui.textColored('FIELD', muted)
    ui.text(count(board.humans, 'driver') .. '    /    ' .. count(board.bots, 'bot') .. '    /    ' .. board.connected .. ' connected')
    ui.text(board.required > 0 and string.format('%d ready    /    %d required for race start', board.ready, board.required)
        or string.format('%d ready    /    No minimum grid', board.ready))
    if valid(board.fastest) then ui.textColored('Session best    ' .. lap(board.fastest), bestColor) end
    ui.separator()
    if not admin() then
        ui.textWrapped('Open Timing to follow the field, view lap times and switch cameras.')
        if tower and ui.button('Open Live Timing', vec2(-0.1, 28)) then tower('open') end
        return
    end
    ui.textColored('SESSION CONTROL', muted)
    if board.phase == 1 then
        confirm('start without minimum', START)
        ui.textWrapped('Bypasses the minimum for this start. Drivers still loading must finish connecting.')
    else
        local current = (sessions[board.session] or 'session'):lower()
        if board.session ~= 3 and host.canSkip then confirm('skip ' .. current, SKIP) end
        if host.canExtend and (board.phase == 0 or board.phase == 2) then
            if ui.button(board.limit > 0 and 'Add 1 lap' or 'Add 5 minutes', vec2(-0.1, 26)) then request(EXTEND) end
        end
        confirm('restart ' .. current, RESTART)
    end
    ui.separator()
    ui.textColored('ANNOUNCE TO ALL DRIVERS', muted)
    announcement = messageBox(announcement, 'announcement', 'Send', ANNOUNCE)
    for i, text in ipairs({ 'Last lap', 'Return to pits', 'Leave racing room' }) do
        if i > 1 then ui.sameLine() end
        if ui.button(text) then announcement = text end
    end
end

local function slider(key, label, target)
    ui.setNextItemWidth(-0.1)
    local n, changed = ui.slider('##' .. key, target[key], 0, 100, label .. '   %.0f%%')
    target[key] = math.max(0, math.min(100, math.floor(n + 0.5)))
    return ui.itemDeactivatedAfterEdit() or (changed and not ui.itemActive())
end

local function racecraft()
    if not host.bots then ui.textWrapped('AI racing is disabled for this server.'); return end
    ui.textColored('GRID    /    Applies on release', muted)
    for _, control in ipairs(controls) do
        if slider(control.key, control.label, values) then request(APPLY); return end
    end
    local width = (ui.availableSpaceX() - 28) / 4
    for i, preset in ipairs({ { 'Club', 50 }, { 'Sport', 75 }, { 'Pro', 90 }, { 'Alien', 100 } }) do
        if i > 1 then ui.sameLine() end
        if ui.button(preset[1] .. '  ' .. preset[2] .. '%', vec2(width, 25)) then request(APPLY, nil, nil, preset[2]) end
    end
    ui.textWrapped('Individual bot settings take priority. Changes last until the server stops.')
    ui.separator()
    ui.textColored('AI PACE ADVISOR', accent)
    ui.text('You    ' .. lap(host.own) .. '      AI    ' .. lap(host.botsPace) .. '      ' .. count(host.sample, 'bot')
        .. (host.sample == 0 and '' or host.same and '  /  same model' or '  /  mixed grid'))
    if host.own == 0 or host.sample == 0 then
        ui.textWrapped('Waiting for two clean flying laps from you and at least one bot using grid skill. Out laps are skipped.')
    else
        local gap = (host.botsPace - host.own) / 1000
        ui.text(string.format('AI minus you    %+.3f s    /    Recent median', gap))
        if host.suggested ~= host.skill then
            if ui.button('Apply suggested skill    ' .. host.suggested .. '%', vec2(-0.1, 26)) then
                request(APPLY, nil, nil, host.suggested)
            end
        else
            local limit = (host.skill == 100 and gap > 0) or (host.skill == 0 and gap < 0)
            ui.textColored((limit and 'At skill limit    ' or 'Keep skill at ') .. host.skill .. '%', accent)
        end
    end
    ui.separator()
    confirm('restore preset and clear bot overrides', RESET)
end

local interval = false
local function gap(row, ref)
    if row.dnf then return 'DNF' end
    if row.finished and row == ref then return 'FIN' end
    if not ref or row == ref or board.phase == 2 then return '—' end
    local delta
    if board.session ~= 3 then
        if valid(row.best) and valid(ref.best) then delta = (row.best - ref.best) / 1000 end
    elseif ref.finished and row.finished then
        if ref.laps > row.laps then return '+' .. (ref.laps - row.laps) .. 'L' end
        delta = (row.elapsed - ref.elapsed) / 1000
    else
        local a, b = car(ref), car(row)
        if a and b then
            local behind = ref.laps - row.laps + a.splinePosition - b.splinePosition
            if behind >= 1 then return '+' .. math.floor(behind) .. 'L' end
            delta = math.abs(ac.getGapBetweenCars(a.index, b.index))
        end
    end
    return delta and delta >= 0 and delta < 3600 and string.format('+%.3f', delta) or '—'
end

local function timing(compact)
    if not compact and tower then
        if ui.button(tower('opened') and 'Close Live Timing' or 'Open Live Timing') then tower('toggle') end
        ui.sameLine()
    end
    if ui.button(interval and 'Interval' or 'To leader') then interval = not interval end
    ui.sameLine()
    if ui.button('My car') then ac.focusCar(0) end
    if not compact then ui.textColored('Select a driver to follow. Live race gaps are estimates.', muted) end
    ui.separator()
    ui.childWindow('##standings', vec2(-0.1, -0.1), function ()
        local w = ui.availableSpaceX()
        local gapX, lastX, bestX = w - (compact and 70 or 220), w - 148, w - 73
        ui.textColored('P', muted)
        ui.sameLine(30); ui.textColored('DRIVER', muted)
        ui.sameLine(gapX - 36); ui.textColored('LAP', muted)
        ui.sameLine(gapX); ui.textColored(interval and 'INT' or 'GAP', muted)
        if not compact then
            ui.sameLine(lastX); ui.textColored('LAST', muted)
            ui.sameLine(bestX); ui.textColored('BEST', muted)
        end
        local previous, leader
        for i, row in ipairs(board.rows) do
            if not row.spectator and not row.loading then
                local c = car(row)
                leader = leader or row
                local mine = c and c.index == 0
                ui.textColored(tostring(i), mine and accent or muted)
                ui.sameLine(30)
                local text = (row.bot and 'AI  ' or '') .. name(row, c)
                if mine then ui.pushStyleColor(ui.StyleColor.Text, accent) end
                ui.textAligned(text, 0, vec2(gapX - 70, ui.textLineHeight()), true)
                if mine then ui.popStyleColor() end
                if c and ui.itemClicked() then ac.focusCar(c.index) end
                if c and ui.itemHovered() then ui.setTooltip(text .. '   /   ' .. ac.getCarName(c.index)) end
                local running = board.session == 3 and not row.finished and not row.dnf
                ui.sameLine(gapX - 36); ui.text(tostring(row.laps + (running and 1 or 0)))
                ui.sameLine(gapX); ui.text(gap(row, interval and previous or leader))
                if not compact then
                    ui.sameLine(lastX)
                    if valid(row.last) and row.last == row.best then ui.textColored(lap(row.last), accent)
                    else ui.text(lap(row.last)) end
                    ui.sameLine(bestX)
                    if valid(row.best) and row.best == board.fastest then ui.textColored(lap(row.best), bestColor)
                    else ui.text(lap(row.best)) end
                end
                previous = row
            end
        end
        if not leader then ui.textDisabled('Waiting for drivers') end
    end)
end

local function driverLabel(r)
    return string.format('#%d   %s   /   %s', r.slot + 1, name(r, car(r)),
        r.dnf and 'DNF' or r.loading and 'Connecting' or r.spectator and 'Spectator'
        or r.bot and 'AI' or r.protected and 'Admin' or 'Driver')
end

local warning = ''
local function drivers()
    local row = selected and board.bySlot[selected.slot]
    if row and row.ticket ~= selected.ticket then row = nil end
    ui.setNextItemWidth(-0.1)
    ui.combo('##drivers', row and driverLabel(row) or 'Select a driver or bot', function ()
        for _, r in ipairs(board.rows) do
            if r.ticket and ui.selectable(driverLabel(r) .. '##slot' .. r.slot, row == r) then
                selected, row, editing, confirmation, warning = { slot = r.slot, ticket = r.ticket }, r, {}, nil, ''
            end
        end
    end)
    if not row then
        ui.textColored('DRIVERS    /    Select a name to manage', muted)
        ui.childWindow('##roster', vec2(-0.1, -0.1), function ()
            for _, r in ipairs(board.rows) do
                if r.ticket and ui.selectable(driverLabel(r) .. '##car' .. r.slot) then
                    selected, editing, confirmation, warning = { slot = r.slot, ticket = r.ticket }, {}, nil, ''
                end
            end
        end)
        return
    end
    local c = car(row)
    if c then
        if ui.button('Follow') then ac.focusCar(c.index) end
        ui.sameLine()
        ui.textAligned(ac.getCarName(c.index), 0, vec2(ui.availableSpaceX(), 20), true)
    end
    ui.text('Laps    ' .. row.laps .. '      Last    ' .. lap(row.last) .. '      Best    ' .. lap(row.best))
    ui.separator()
    if row.loading or row.dnf then ui.textDisabled('Driver unavailable'); return end
    if row.bot then
        if not host.bots or row.manual or row.finished then ui.textDisabled('Bot controls unavailable'); return end
        ui.textColored(row.tuned and 'LIVE OVERRIDE' or row.override and 'GRID OVERRIDE' or 'GRID SETTINGS', accent)
        if not editing.skill then editing = { skill = row.skill, aggression = row.aggression } end
        slider('skill', 'Skill', editing)
        slider('aggression', 'Aggression', editing)
        if ui.button('Apply to this bot', vec2(-0.1, 26)) then request(TUNE, row, nil, editing.skill, editing.aggression) end
        if row.tuned and ui.button('Restore grid settings', vec2(-0.1, 24)) then request(CLEAR, row) end
        ui.separator()
        if row.stopped then
            if ui.button('Resume bot', vec2(-0.1, 28)) then request(RESUME, row) end
        else
            confirm('stop bot', STOP, row)
            confirm('recover stuck bot', RECOVER, row)
            if ui.itemHovered() then ui.setTooltip('Requires a clear route and speed below 11 km/h.') end
        end
        if board.session == 3 and board.phase == 0 then confirm('retire bot (DNF)', RETIRE, row) end
    else
        ui.text('Ping    ' .. row.ping .. ' ms')
        if row.protected or (c and c.index == 0) then ui.textDisabled('Admin protected'); return end
        ui.textColored('PRIVATE WARNING', muted)
        warning = messageBox(warning, 'warning', 'Warn', WARN, row)
        if not row.spectator then confirm('send to pits', PIT, row) end
        confirm('kick driver', KICK, row)
        confirm('ban driver', BAN, row)
        ui.textWrapped('Bans persist and also apply to the game owner on a shared account.')
    end
end

local function navigate(nextPage)
    page, confirmation = nextPage, nil
    ac.store('ASRC.RaceControl.page', page)
end

local function draw()
    if not available() then return true end
    local elevated = admin()
    if not elevated and page ~= 'Timing' then page = 'Session' end
    header()
    local tabs = elevated and { 'Session', 'Racecraft', 'Timing', 'Drivers' } or { 'Session', 'Timing' }
    local width = (ui.availableSpaceX() - (#tabs - 1) * 9) / #tabs
    for i, label in ipairs(tabs) do
        if i > 1 then ui.sameLine() end
        local active = page == label
        if active then
            ui.pushStyleColor(ui.StyleColor.Button, highlight)
            ui.pushStyleColor(ui.StyleColor.Text, accent)
        end
        if ui.button(label, vec2(width, 29)) then navigate(label) end
        if active then ui.popStyleColor(2) end
    end
    ui.separator()
    if pending > ui.time() and elevated then ui.text('Waiting for server…'); return end
    if confirmation and ui.time() < confirmation.untilTime then
        if ui.button('Cancel') then confirmation = nil end
        ui.sameLine(); ui.textColored('Confirm within four seconds', accent)
    elseif elevated and ui.time() < feedbackUntil then ui.textColored(feedback, accent)
    elseif elevated and page ~= 'Timing' then ui.textColored('Live server    /    Admin controls', muted) end
    if page == 'Timing' then timing(false)
    elseif page == 'Racecraft' and elevated then racecraft()
    elseif page == 'Drivers' and elevated then drivers()
    else session() end
end

local title, size = 'Race Control', vec2(482, 456)
-- Independent entries in CSP's main list. Chat remains a fallback on older builds.
if ui.addSettings then
    setInterval(function ()
        if not available() then
            if app then app(); app = nil end
            if tower then tower(); tower = nil end
        elseif not app then
            local ok, window = pcall(ui.addSettings, {
                id = 'ASRC_RaceControl', name = title, category = 'main', icon = ui.Icons.Flag,
                tags = { 'server', 'admin', 'host', 'AI', 'racecraft', 'timing' },
                size = { default = size, min = vec2(450, 450) },
                onOpen = function ()
                    page, confirmation = ac.load('ASRC.RaceControl.page') or 'Session', nil
                end
            }, draw)
            if not ok or not window then return clearInterval end
            app = window
            local added, small = pcall(ui.addSettings, {
                id = 'ASRC_LiveTiming', name = 'Live Timing', category = 'main', icon = ui.Icons.Flag,
                tags = { 'Race Control', 'timing', 'standings' },
                size = { default = vec2(307, 310), min = vec2(280, 150) }
            }, function ()
                if available() then header(); timing(true) end
            end)
            if added then tower = small end
        end
    end, 0.5)
end

local function openFromChat()
    if available() and app and app('opened') ~= nil then
        app('open')
        return true
    end
    return draw()
end

ui.registerOnlineExtra(ui.Icons.Flag, title, available, openFromChat, nil, ui.OnlineExtraFlags.Tool, nil, size)
