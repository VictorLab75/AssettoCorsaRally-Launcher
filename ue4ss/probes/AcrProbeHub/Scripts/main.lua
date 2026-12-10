-- AcrProbeHub v1 (2026-12-09, user: "Is there a way to cycle the probes mods? That way we can only have one active at a time and
-- use the same keys for multiple probes" -> "build the hub, AcrSoundMixer join the cycle").
-- One probe listens to its keys and shows its overlay at a time; the others stay loaded but do nothing on keys and hide their text
-- (their background work, e.g. the sound mixer's levels, keeps running).
--   F11  previous probe        F12  next probe
--   F9   show the active probe's keys for a few seconds
--   F10  show / hide the probes' overlay text
-- How the probes know: UE4SS shared variables (ModRef:SetSharedVariable / GetSharedVariable, plain values only):
--   AcrProbeHub_Active        name of the active probe (string)
--   AcrProbeHub_Overlay       overlay shown (bool)
--   AcrProbeHub_Loaded_<name> set true by each probe when it loads (the hub cycles only through loaded ones)
--   AcrProbeHub_Help_<name>   the probe's key list (string, lines split by " | ")
-- A probe with the guard acts as always active when the hub is not loaded (AcrProbeHub_Active unset).
-- Order of the cycle: probes.txt next to the Scripts folder (one mod name per line), else the list below. The active probe and
-- the overlay state are kept in hub-state.txt for the next game start.

-- v1c (2026-12-09): keys from the AcrKeys block (keys.txt / keys-user.txt, set in the ACR Launcher).

local VERSION = "v1c"

---------------------------------------------------------------------------------------------------------------------------
-- AcrKeys v1 (2026-12-09; the same block is pasted into every probe, source: eawrc-acr/ue4ss/AcrKeys/AcrKeys.lua).
-- User: "Let the user change the control keys of each UE4SS probe mod from the ACR Launcher".
-- The probe's actions are the KEYS table below it (id, default keys, what it does). At load this block:
--   writes keys.txt next to Scripts/ from that table (the launcher reads it: ids, defaults, descriptions);
--   reads keys-user.txt (written by the launcher: "id = keys"), a bad or unknown name keeps that action's default;
--   binds every action with keys_bind(id, fn); keys_label(id) gives the keys as shown on screen ("Ctrl+F7 / F8").
-- Keys syntax: combos split by ",", a combo is modifiers and one key joined by "+": "CONTROL+LEFT_ARROW, F8". Key names are
-- UE4SS Key.* names; modifiers CONTROL, SHIFT, ALT; SHIFT, CONTROL or ALT alone as the key = the Windows key code (UE4SS has
-- them only as modifiers: Key.SHIFT is nil and a nil key stops the script), bound alone and with its own modifier held.
-- "NONE" leaves the action unbound. Keys change at the next game start (UE4SS cannot unbind).

local function keys_mod_dir()
    local source = (debug.getinfo(1, "S").source or ""):gsub("^@", "")
    local dir = source:match("^(.*)[/\\][Ss]cripts[/\\][^/\\]+$")
    if dir then return dir .. "/" end
    return nil
end

local KEYS_MODIFIERS = {CONTROL = "CONTROL", SHIFT = "SHIFT", ALT = "ALT"}
local KEYS_VK = {SHIFT = 0x10, CONTROL = 0x11, ALT = 0x12}
local KEYS_PRETTY = {CONTROL = "Ctrl", SHIFT = "Shift", ALT = "Alt", LEFT_ARROW = "Left", RIGHT_ARROW = "Right",
    UP_ARROW = "Up", DOWN_ARROW = "Down", PAGE_UP = "PgUp", PAGE_DOWN = "PgDn", ADD = "Num +", SUBTRACT = "Num -",
    MULTIPLY = "Num *", DIVIDE = "Num /", DECIMAL = "Num .", NUM_ZERO = "Num 0", NUM_ONE = "Num 1", NUM_TWO = "Num 2",
    NUM_THREE = "Num 3", NUM_FOUR = "Num 4", NUM_FIVE = "Num 5", NUM_SIX = "Num 6", NUM_SEVEN = "Num 7", NUM_EIGHT = "Num 8",
    NUM_NINE = "Num 9", HOME = "Home", END = "End", INS = "Ins", DEL = "Del", SPACE = "Space", RETURN = "Enter",
    ESCAPE = "Esc", BACKSPACE = "Backspace", TAB = "Tab"}

local function keys_trim(s) return (s:gsub("^%s+", ""):gsub("%s+$", "")) end

-- "CONTROL+F7, F8" -> {{key = <Key value or VK code>, name = "F7", mods = {"CONTROL"}}, ...}; nil + reason when a name is bad
local function keys_parse(spec)
    spec = keys_trim(spec or "")
    if spec:upper() == "NONE" then return {} end
    local out = {}
    for combo in spec:gmatch("[^,]+") do
        local parts = {}
        for p in combo:gmatch("[^+]+") do parts[#parts + 1] = keys_trim(p):upper() end
        if #parts == 0 then return nil, "empty combo" end
        local name = parts[#parts]
        local mods = {}
        for i = 1, #parts - 1 do
            if not KEYS_MODIFIERS[parts[i]] then return nil, "not a modifier: " .. parts[i] end
            mods[#mods + 1] = parts[i]
        end
        local key = KEYS_VK[name]
        if key == nil then
            local ok, v = pcall(function() return Key[name] end)
            if ok then key = v end
        end
        if key == nil then return nil, "unknown key: " .. name end
        out[#out + 1] = {key = key, name = name, mods = mods}
    end
    if #out == 0 then return nil, "no key" end
    return out
end

local function keys_label_of(combos)
    if #combos == 0 then return "-" end
    local L = {}
    for _, c in ipairs(combos) do
        local p = {}
        for _, m in ipairs(c.mods) do p[#p + 1] = KEYS_PRETTY[m] or m end
        p[#p + 1] = KEYS_PRETTY[c.name] or c.name
        L[#L + 1] = table.concat(p, "+")
    end
    return table.concat(L, " / ")
end

local KEYS_BOUND = {}   -- id -> combos in use
local KEYS_KIND = nil   -- "hub": a probe of the hub cycle; "yields": quiet on a key the active hub probe uses

-- One combo as a fixed string ("CONTROL+SHIFT+F7"): modifiers sorted, then the key.
local function keys_canon(c)
    local m = {}
    for _, n in ipairs(c.mods) do m[#m + 1] = n end
    table.sort(m)
    m[#m + 1] = c.name
    return table.concat(m, "+")
end

-- kind: "core" (the probe hub itself: always on), "hub" (acts only while the probe hub has it active: it publishes its keys as AcrProbeHub_Keys_<mod>, so a "yields"
-- mod can keep quiet on them) or "yields" (always on, but quiet on a key the active hub probe uses) or nil.
local function keys_setup(mod_name, keys, kind)
    KEYS_KIND = kind
    local dir = keys_mod_dir() or ("ue4ss/Mods/" .. mod_name .. "/")
    local user = {}
    local f = io.open(dir .. "keys-user.txt", "r")
    if f then
        for line in f:lines() do
            line = line:gsub("\r$", "")
            if not line:match("^%s*#") then
                local id, spec = line:match("^%s*([%w_%.]+)%s*=%s*(.-)%s*$")
                if id then user[id] = spec end
            end
        end
        f:close()
    end
    local out = {"# " .. mod_name .. " keys, written by the mod at every game start: do not edit.",
        "# Your keys go in keys-user.txt (the ACR Launcher writes it): id = keys",
        "# kind: " .. (kind or "plain"),
        "# id | default keys | what it does"}
    for _, k in ipairs(keys) do
        local combos = keys_parse(k[2]) or {}
        local spec = user[k[1]]
        if spec ~= nil then
            local mine, why = keys_parse(spec)
            if mine then combos = mine
            else print("[" .. mod_name .. "] keys-user.txt " .. k[1] .. " = " .. spec .. ": " .. why .. ", default kept\n") end
        end
        KEYS_BOUND[k[1]] = combos
        out[#out + 1] = k[1] .. " | " .. k[2] .. " | " .. k[3]
    end
    local w = io.open(dir .. "keys.txt", "w")
    if w then w:write(table.concat(out, "\n") .. "\n"); w:close() end
    if kind == "hub" then
        local all = {}
        for _, combos in pairs(KEYS_BOUND) do
            for _, c in ipairs(combos) do all[#all + 1] = keys_canon(c) end
        end
        pcall(function() ModRef:SetSharedVariable("AcrProbeHub_Keys_" .. mod_name, "," .. table.concat(all, ",") .. ",") end)
    end
end

-- "yields" mods: is this combo used by the probe the hub has active now?
local function keys_taken(c)
    local ok, active = pcall(function() return ModRef:GetSharedVariable("AcrProbeHub_Active") end)
    if not ok or type(active) ~= "string" then return false end
    local ok2, used = pcall(function() return ModRef:GetSharedVariable("AcrProbeHub_Keys_" .. active) end)
    return ok2 and type(used) == "string" and used:find("," .. keys_canon(c) .. ",", 1, true) ~= nil
end

local function keys_mods(c)
    local m = {}
    for _, n in ipairs(c.mods) do m[#m + 1] = ModifierKey[n] end
    return m
end

-- Binds every combo of an action; a combo whose key is SHIFT/CONTROL/ALT itself is bound alone and with that modifier held.
local function keys_bind(id, fn)
    for _, c in ipairs(KEYS_BOUND[id] or {}) do
        local act = fn
        if KEYS_KIND == "yields" then act = function() if not keys_taken(c) then fn() end end end
        local ok, e = pcall(function()
            local m = keys_mods(c)
            if #m > 0 then RegisterKeyBind(c.key, m, act) else RegisterKeyBind(c.key, act) end
            if KEYS_VK[c.name] then
                local m2 = keys_mods(c)
                m2[#m2 + 1] = ModifierKey[c.name]
                RegisterKeyBind(c.key, m2, act)
            end
        end)
        if not ok then print("[AcrKeys] bind " .. id .. " failed: " .. tostring(e) .. "\n") end
    end
end

local function keys_label(id) return keys_label_of(KEYS_BOUND[id] or {}) end
-- end of AcrKeys
---------------------------------------------------------------------------------------------------------------------------
keys_setup("AcrProbeHub", {
    {"prev", "F11", "Previous probe"},
    {"next", "F12", "Next probe"},
    {"help", "F9", "Show the active probe's keys"},
    {"overlay", "F10", "Show / hide the probes' overlay text"},
}, "core")
local DEFAULT_ORDER = {"AcrReplayCamTool", "AcrSoundMixer", "AcrCarFxProbe", "AcrStickerProbe", "AcrCutProbe", "AcrDamageProbe",
    "AcrFogProbe", "AcrDecalProbe", "AcrShadowTest", "AcrCoords", "AcrSoundProbe"}
local SWITCH_SECONDS, HELP_SECONDS = 4.0, 8.0

local function log(s) print("[AcrProbeHub] " .. s .. "\n") end
local function valid(o) return o ~= nil and o:IsValid() end

local mod_dir = (function()
    local source = (debug.getinfo(1, "S").source or ""):gsub("^@", "")
    local dir = source:match("^(.*)[/\\][Ss]cripts[/\\][^/\\]+$")
    if dir then return dir .. "/" end
    return "ue4ss/Mods/AcrProbeHub/"
end)()

local function get(k)
    local ok, v = pcall(function() return ModRef:GetSharedVariable(k) end)
    if ok then return v end
    return nil
end
local function set(k, v)
    local ok, e = pcall(function() ModRef:SetSharedVariable(k, v) end)
    if not ok then log("SetSharedVariable " .. k .. " failed: " .. tostring(e)) end
end

local order = {}
do
    local f = io.open(mod_dir .. "probes.txt", "r")
    if f then
        for line in f:lines() do
            local n = line:match("^%s*([%w_]+)%s*$")
            if n then order[#order + 1] = n end
        end
        f:close()
    end
    if #order == 0 then order = DEFAULT_ORDER end
end

local state = {active = nil, overlay = true}
do
    local f = io.open(mod_dir .. "hub-state.txt", "r")
    if f then
        for line in f:lines() do
            local k, v = line:match("^(%w+)%s*=%s*(%S+)")
            if k == "active" then state.active = v end
            if k == "overlay" then state.overlay = (v ~= "false") end
        end
        f:close()
    end
end
local function save_state()
    local f = io.open(mod_dir .. "hub-state.txt", "w")
    if f then
        f:write("active = " .. tostring(state.active) .. "\n" .. "overlay = " .. tostring(state.overlay) .. "\n")
        f:close()
    end
end

local function loaded()
    local out = {}
    for _, n in ipairs(order) do
        if get("AcrProbeHub_Loaded_" .. n) == true then out[#out + 1] = n end
    end
    return out
end

local function publish()
    set("AcrProbeHub_Active", state.active or "none")
    set("AcrProbeHub_Overlay", state.overlay)
end

---------------------------------------------------------------------------------------------------------------------------
-- Label (bare UMG text, top centre; dropped without touching it when the world changes)

local label = {widget = nil, text = nil, world = nil, world_now = nil, serial = 0, failed = false, until_time = 0.0, lines = nil}

local function world_id()
    for _, pc in ipairs(FindAllOf("PlayerController") or {}) do
        if valid(pc) and not pc:GetFullName():find("Default__", 1, true) then
            local ok, n = pcall(function() return pc:GetFullName() end)
            if ok then return n end
        end
    end
    return nil
end

local function build_label()
    local outer = FindFirstOf("GameInstance")
    if not valid(outer) then return false end
    label.serial = label.serial + 1
    local sfx = tostring(label.serial)
    local widget = StaticConstructObject(StaticFindObject("/Script/UMG.UserWidget"), outer, FName("AcrProbeHubLabel" .. sfx))
    local tree = StaticConstructObject(StaticFindObject("/Script/UMG.WidgetTree"), widget, FName("AcrProbeHubTree" .. sfx))
    widget.WidgetTree = tree
    local canvas = StaticConstructObject(StaticFindObject("/Script/UMG.CanvasPanel"), tree, FName("AcrProbeHubCanvas" .. sfx))
    tree.RootWidget = canvas
    local text = StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"), tree, FName("AcrProbeHubText" .. sfx))
    pcall(function() text.Font.Size = 18 end)
    pcall(function() text:SetShadowOffset({X = 2.0, Y = 2.0}) end)
    pcall(function() text:SetShadowColorAndOpacity({R = 0.0, G = 0.0, B = 0.0, A = 0.9}) end)
    pcall(function() text:SetJustification(1) end)
    text:SetText(FText(""))
    local slot = canvas:AddChildToCanvas(text)
    pcall(function() slot:SetAutoSize(true) end)
    pcall(function() slot:SetAnchors({Minimum = {X = 0.5, Y = 0.0}, Maximum = {X = 0.5, Y = 0.0}}) end)
    pcall(function() slot:SetAlignment({X = 0.5, Y = 0.0}) end)
    pcall(function() slot:SetPosition({X = 0.0, Y = 8.0}) end)
    widget:AddToViewport(10001)
    label.widget, label.text, label.world = widget, text, label.world_now
    return true
end

local function refresh()
    if label.failed then return end
    label.world_now = world_id()
    if label.widget and label.world ~= label.world_now then label.widget, label.text = nil, nil end
    if not label.world_now then return end
    local show = os.clock() < label.until_time and label.lines
    -- v1b (2026-12-09 crash fix): never touch a widget that left the viewport (stage exit), and hide it once, not every tick
    if label.widget and not (valid(label.widget) and valid(label.text) and label.widget:IsInViewport()) then
        label.widget, label.text, label.shown = nil, nil, false
    end
    if not show and not label.shown then return end
    if not (valid(label.widget) and valid(label.text)) then
        label.widget, label.text = nil, nil
        local ok, r = pcall(build_label)
        if not ok then log("label failed: " .. tostring(r)); label.failed = true; return end
        if not r then return end
    end
    if show then
        label.text:SetText(FText(table.concat(label.lines, "\r\n")))
        label.widget:SetVisibility(3)
        label.shown = true
    else
        label.widget:SetVisibility(1)
        label.shown = false
    end
end

local function show(lines, seconds)
    label.lines = lines
    label.until_time = os.clock() + seconds
    pcall(refresh)
end

local function title()
    local L = loaded()
    local idx = 0
    for i, n in ipairs(L) do if n == state.active then idx = i end end
    return string.format("Probe: %s (%d/%d)   %s/%s switch  %s keys  %s overlay %s", tostring(state.active), idx, #L,
        keys_label("prev"), keys_label("next"), keys_label("help"), keys_label("overlay"), state.overlay and "on" or "off")
end

local function help_lines()
    local lines = {title()}
    local h = get("AcrProbeHub_Help_" .. tostring(state.active))
    if type(h) == "string" and #h > 0 then
        for part in h:gmatch("[^|]+") do lines[#lines + 1] = (part:gsub("^%s+", ""):gsub("%s+$", "")) end
    else
        lines[#lines + 1] = "(this probe published no key list)"
    end
    return lines
end

local function step(dir)
    local L = loaded()
    if #L == 0 then show({"Probe hub: no probe loaded (enable one in mods.txt)"}, SWITCH_SECONDS); return end
    local idx = 0
    for i, n in ipairs(L) do if n == state.active then idx = i end end
    if idx == 0 then idx = (dir > 0) and 0 or 1 end
    idx = (idx - 1 + dir) % #L + 1
    state.active = L[idx]
    publish(); save_state()
    log("active probe: " .. state.active)
    show(help_lines(), SWITCH_SECONDS)
end

local function on_game(f)
    ExecuteInGameThread(function()
        local ok, e = pcall(f)
        if not ok then log("error: " .. tostring(e)) end
    end)
end

keys_bind("prev", function() on_game(function() step(-1) end) end)
keys_bind("next", function() on_game(function() step(1) end) end)
keys_bind("help", function() on_game(function() show(help_lines(), HELP_SECONDS) end) end)
keys_bind("overlay", function() on_game(function()
    state.overlay = not state.overlay
    publish(); save_state()
    log("overlay " .. tostring(state.overlay))
    show({title()}, SWITCH_SECONDS)
end) end)

-- The probes load in mods.txt order, maybe after the hub: settle the active one once they have registered.
local settled = false
LoopAsync(500, function()
    ExecuteInGameThread(function()
        if not settled then
            local L = loaded()
            if #L > 0 then
                local ok = false
                for _, n in ipairs(L) do if n == state.active then ok = true end end
                if not ok then state.active = L[1] end
                publish()
                settled = true
                log(VERSION .. " active probe " .. tostring(state.active) .. " of " .. table.concat(L, ", "))
            end
        end
        local ok, e = pcall(refresh)
        if not ok then log("label error: " .. tostring(e)) end
    end)
    return false
end)

publish()
log(VERSION .. " loaded; order " .. table.concat(order, ", ") .. "; F11/F12 switch, F9 keys, F10 overlay")
