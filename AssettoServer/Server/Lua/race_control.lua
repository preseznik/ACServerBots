-- Delivered by the host. Only authenticated admins receive state from the server.
local APPLY, SKIP, RESTART = 1, 2, 3
local sessions = { 'Practice', 'Qualifying', 'Race' }
local controls = {
    { key = 'skill', label = 'Skill' }, { key = 'skillVariance', label = 'Skill variance' },
    { key = 'aggression', label = 'Aggression' }, { key = 'aggressionVariance', label = 'Aggression variance' }
}
local revision, session, waiting, bots
local values = {}
local expires, pending, confirmUntil = 0, 0, 0
local feedback, feedbackUntil = '', 0

local send = ac.OnlineEvent({
    ac.StructItem.key('ASRC_HostCommand'),
    revision = ac.StructItem.uint32(), action = ac.StructItem.byte(),
    skill = ac.StructItem.byte(), skillVariance = ac.StructItem.byte(),
    aggression = ac.StructItem.byte(), aggressionVariance = ac.StructItem.byte()
}, function () end)

ac.OnlineEvent({
    ac.StructItem.key('ASRC_HostState'),
    revision = ac.StructItem.uint32(), session = ac.StructItem.byte(),
    waiting = ac.StructItem.byte(), bots = ac.StructItem.byte(), reply = ac.StructItem.byte(),
    skill = ac.StructItem.byte(), skillVariance = ac.StructItem.byte(),
    aggression = ac.StructItem.byte(), aggressionVariance = ac.StructItem.byte()
}, function (sender, state)
    if sender ~= nil then return end
    local now = ui.time()
    expires = now + 5
    session, waiting, bots = state.session, state.waiting == 1, state.bots == 1
    -- Ignore periodic repeats during a drag. A fresh revision also cancels old confirmations.
    if revision ~= state.revision or state.reply ~= 0 or (pending > 0 and now >= pending) then
        for _, control in ipairs(controls) do values[control.key] = state[control.key] end
        revision, pending, confirmUntil = state.revision, 0, 0
        if state.reply ~= 0 then
            feedback = ({ 'Racecraft updated', 'Session advanced', 'Race restarted' })[state.reply]
                or 'Request declined. Check the current session.'
            feedbackUntil = now + 3
        end
    end
end)

local function available()
    return revision ~= nil and ui.time() < expires
end

local function request(action)
    pending, confirmUntil = ui.time() + 3, 0
    send({ revision = revision, action = action, skill = values.skill, skillVariance = values.skillVariance,
        aggression = values.aggression, aggressionVariance = values.aggressionVariance })
end

local accent = rgbm(0.75, 0.96, 0.28, 1)
local function draw()
    if not available() then return true end
    local now = ui.time()
    ui.textColored('RACE CONTROL   /   ' .. (sessions[session] or 'Server'), accent)
    ui.separator()
    if pending > now then
        ui.text('Waiting for server…')
        return
    end
    if waiting then
        ui.text('Waiting for drivers')
    elseif sessions[session] then
        local label = session == 3 and 'Restart race' or 'Skip ' .. sessions[session]:lower()
        local confirm = now < confirmUntil
        if ui.button(confirm and 'Confirm ' .. label:lower() or label, vec2(-0.1, 32)) then
            if confirm then request(session == 3 and RESTART or SKIP) else confirmUntil = now + 4 end
        end
        if confirm and ui.button('Cancel', vec2(-0.1, 0)) then confirmUntil = 0 end
    end

    if bots then
        ui.separator()
        ui.text('AI RACECRAFT')
        for _, control in ipairs(controls) do
            ui.setNextItemWidth(-0.1)
            local value, changed = ui.slider('##' .. control.key, values[control.key], 0, 100,
                control.label .. '   %.0f%%')
            values[control.key] = math.max(0, math.min(100, math.floor(value + 0.5)))
            if ui.itemDeactivatedAfterEdit() or (changed and not ui.itemActive()) then
                request(APPLY)
                return
            end
        end
        ui.textWrapped('Applies on release. Grid overrides stay in effect. Changes last until the server stops.')
    end
    if now < feedbackUntil and not waiting then ui.textWrapped(feedback) end
end

ui.registerOnlineExtra(ui.Icons.Flag, 'Race Control', available, draw, nil, ui.OnlineExtraFlags.Tool,
    nil, vec2(320, 340))
