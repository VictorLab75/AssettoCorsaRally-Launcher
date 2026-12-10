-- AcrSoundMixer v7 (2026-12-03; v3 2026-12-02): mix the AC-converted car sounds live in game, then copy the numbers into the bank.
--
-- User 2026-12-02: "Is it possible to mix the volumes in game?" -> "Build the in game mixer".
-- The car bank (scripts/fmod_mixer.py, fmod_build.json "mixer") carries global FMOD parameters acMix*: each is a gain in
-- dB on one sound group, 0 = the bank as built. The game never sets them; this mod does, with
-- FMODBlueprintStatics.SetGlobalParameterByName. A bank without them ignores the calls.
--
-- v3 (user 2026-12-02 "add them"): turbo whistle, hiss and blow-off. These are the stock turbo event's volumes, which
-- the game takes from the car's CarAudioComponent (Turbo1SpindleVolCoef / Turbo1HissVolCoef / Turbo1BovVolCoef, dB,
-- FMOD range -40..0). The mod sets them on the Celica cars only (owner name contains ToyotaCelica), as an offset from
-- the value the car spawned with (0 = as built), every 2 s.
-- v4 (2026-12-03, user: turbo levels "don't change"): the game reads them only when the car spawns, so the mod now
-- also writes them into the Celica blueprints' CarAudio component template (BC_<car>_C:CarAudio_GEN_VARIABLE): every
-- car spawned after a change (restart the stage) starts with the new values.
--
-- Keys (numpad; the probe mods that used it were uninstalled 2026-12-02):
-- v7 (2026-12-03, user: "add the transmission whine to the mixer"): gearbox whine, the stock transmission event's two
-- volumes (TransmissionInVolCoef -> volTransmissionIn, TransmissionOutVolCoef -> volTransmissionOut, -40..0 dB), set
-- like the turbo (template + live car, heard after a respawn). Same names as the sound lab's mixer.
--
--   Num 1 / Num 2        previous / next sound group
--   Num 4 / Num 5        selected group -1 dB / +1 dB
--   Num 7 / Num 8        selected group -5 dB / +5 dB (v5, user 2026-12-03)
--   Num 9                mute / unmute the selected group (v6): muted = the lowest setting (mixer groups -30 dB from
--                        the as-built level, turbo volumes -40 dB, the FMOD minimum); its level is kept and comes back
--                        on unmute. Mute is not saved: a game restart starts unmuted.
--   Num 0                selected group back to 0 dB
--   Num .                every group back to 0 dB
--   Num 3                (v8) switch car by hand; the mod also follows the car it finds loaded
-- The table shows on screen for a few seconds after each key. Values are saved to mixer-values.txt next to the Scripts
-- folder on every change, loaded at start, and re-sent every 2 s (a stage load reloads the bank and its parameters).
--
-- v8 (2026-12-07, user: "Do A first" = mix the Focus in game, the game being the reference for the lab): one group list
-- per car. Ford Focus RS WRC '01: its own globals acMixFocusWRC01Engine / Exhaust / CrackleOut / BangsOut (rule 87) and
-- its BC turbo / gearbox volumes under FocusWRC01* names. Every car's lines live in the one mixer-values.txt; the sound
-- lab reads the Focus lines through mix_globals in its car file. The keys act on the car shown in the readout.
-- v9 (2026-12-07, user: the turbo hiss "still very loud" -> "Do both"): the Focus turbo whistle / hiss / blow-off are
-- bank globals now (acMixFocusWRC01Turbo*, bank r6q), so they act at once instead of at the next spawn. The gearbox
-- whine lines stay car data (restart the stage to hear them).

local config = {
    step_db = 1.0,
    big_step_db = 5.0,
    min_db = -30.0,
    max_db = 20.0,
    resend_ms = 2000,
    loop_ms = 500,
    label_font_size = 18,
    label_left = 24.0,
    label_top = 120.0,
    label_seconds = 8.0,
}

-- per car: same names and order as the car's fmod_build.json "mixer"; prop = a CarAudioComponent (BC) volume
local cars = {
    {
        id = "Celica", label = "Toyota Celica ST205 (AC)", match = "ToyotaCelica",
        templates = {
            "/Game/Data/Vehicles/ToyotaCelicaST205AC/BC_ToyotaCelicaST205AC.BC_ToyotaCelicaST205AC_C:CarAudio_GEN_VARIABLE",
            "/Game/Data/Vehicles/ToyotaCelicaST205ACv2/BC_ToyotaCelicaST205ACv2.BC_ToyotaCelicaST205ACv2_C:CarAudio_GEN_VARIABLE",
        },
        groups = {
            {name = "acMixEngine", label = "Engine (cockpit + its outside layer)"},
            {name = "acMixExhaust", label = "Exhaust (outside views)"},
            {name = "acMixCrackleOut", label = "Crackle outside"},
            {name = "acMixCrackleIn", label = "Crackle cockpit"},
            {name = "acMixBangsOut", label = "Backfire bangs outside"},
            {name = "acMixBangsIn", label = "Backfire bangs cockpit"},
            {name = "turboWhistle", label = "Turbo whistle", prop = "Turbo1SpindleVolCoef"},
            {name = "turboHiss", label = "Turbo hiss", prop = "Turbo1HissVolCoef"},
            {name = "turboBlowOff", label = "Turbo blow-off", prop = "Turbo1BovVolCoef"},
            {name = "transIn", label = "Gearbox whine, input shaft", prop = "TransmissionInVolCoef"},
            {name = "transOut", label = "Gearbox whine, output shaft", prop = "TransmissionOutVolCoef"},
        },
    },
    {
        id = "FordFocusWRC01", label = "Ford Focus RS WRC '01 (EAWRC)", match = "FordFocusWRC01",
        templates = {
            "/Game/Data/Vehicles/FordFocusWRC01/BC_FordFocusWRC01.BC_FordFocusWRC01_C:CarAudio_GEN_VARIABLE",
        },
        groups = {
            {name = "acMixFocusWRC01Engine", label = "Engine (cockpit + its outside layer)"},
            {name = "acMixFocusWRC01Exhaust", label = "Exhaust engine loops (outside views)"},
            {name = "acMixFocusWRC01CrackleOut", label = "Crackle outside"},
            {name = "acMixFocusWRC01BangsOut", label = "Backfire bangs outside"},
            -- v9: bank globals since bank r6q, live (no stage restart); hiss baked -12 dB in the bank
            {name = "acMixFocusWRC01TurboWhistle", label = "Turbo whistle (live)"},
            {name = "acMixFocusWRC01TurboHiss", label = "Turbo hiss (live)"},
            {name = "acMixFocusWRC01TurboBlowOff", label = "Turbo blow-off (live)"},
            {name = "FocusWRC01TransIn", label = "Gearbox whine, input shaft", prop = "TransmissionInVolCoef"},
            {name = "FocusWRC01TransOut", label = "Gearbox whine, output shaft", prop = "TransmissionOutVolCoef"},
        },
    },
}
local groups = {}   -- every car's groups, for the file and the resend
for _, car in ipairs(cars) do
    for _, g in ipairs(car.groups) do
        g.car = car
        groups[#groups + 1] = g
    end
end
local active = 1    -- the car the keys and the readout act on
local active_auto = true
local turbo_min, turbo_max = -40.0, 0.0   -- car-data (BC) volumes: turbo and gearbox

local function log(message)
    print("[AcrSoundMixer] " .. message .. "\n")
end

local function valid(object)
    return object and object:IsValid()
end

local mod_dir = (function()
    local source = debug.getinfo(1, "S").source or ""
    source = source:gsub("^@", "")
    local dir = source:match("^(.*)[/\\][Ss]cripts[/\\][^/\\]+$")
    if dir then return dir .. "/" end
    return "ue4ss/Mods/AcrSoundMixer/"
end)()
local values_file = mod_dir .. "mixer-values.txt"

local value = {}
for _, g in ipairs(groups) do value[g.name] = 0.0 end
local muted = {}

-- the value actually sent: the kept level, or the lowest setting while muted
local function eff(name)
    if muted[name] then return -1000.0 end
    return value[name]
end
local selected = 1
local sent_ok = {}

---------------------------------------------------------------------------------------------------------------------------
-- Values file

local function load_values()
    local file = io.open(values_file, "r")
    if not file then return end
    for line in file:lines() do
        local name, v = line:match("^(%w+)%s*=%s*([-+]?[%d%.]+)")
        if name and value[name] ~= nil then value[name] = tonumber(v) or 0.0 end
    end
    file:close()
end

local function write_values(reason)
    local file = io.open(values_file, "w")
    if not file then return end
    file:write("# AcrSoundMixer " .. os.date("%Y-%m-%d %H:%M:%S") .. " (" .. reason .. "); dB, 0 = bank as built\n")
    for _, g in ipairs(groups) do
        file:write(string.format("%s = %+.1f    # %s\n", g.name, value[g.name], g.label))
    end
    file:close()
end

---------------------------------------------------------------------------------------------------------------------------
-- FMOD

local function fmod()
    local f = StaticFindObject("/Script/FMODStudio.Default__FMODBlueprintStatics")
    if valid(f) then return f end
    return nil
end

local function send(name)
    local f = fmod()
    if not f then return false end
    local ok, err = pcall(function() f:SetGlobalParameterByName(FName(name), math.max(eff(name), config.min_db)) end)
    if not ok then
        if sent_ok[name] ~= false then log("SetGlobalParameterByName " .. name .. " failed: " .. tostring(err)) end
        sent_ok[name] = false
        return false
    end
    if sent_ok[name] ~= true then log(string.format("%s = %+.1f dB sent", name, value[name])) end
    sent_ok[name] = true
    return true
end

---------------------------------------------------------------------------------------------------------------------------
-- Turbo volumes on the car's CarAudioComponent

local car_base = {}      -- component full name -> {prop = value at first sight}
local car_state = {}     -- group name -> text for the readout

local function car_audio(car)
    local list = {}
    local all = FindAllOf("CarAudioComponent")
    if not all then return list end
    for _, comp in ipairs(all) do
        if valid(comp) then
            local ok, owner = pcall(function() return comp:GetOwner():GetFullName() end)
            if ok and owner and owner:find(car.match, 1, true) then list[#list + 1] = comp end
        end
    end
    return list
end

-- the car's template for a spawned car: the template whose blueprint class name is in the owner's name (longest wins)
local function template_for(car, owner)
    local best, best_len = car.templates[1], -1
    for _, path in ipairs(car.templates) do
        local class = path:match("%.([%w_]+):")
        if class and owner:find(class, 1, true) and #class > best_len then best, best_len = path, #class end
    end
    return best
end

local template_base = {}   -- template path -> {prop = value at first sight}

local function clamp_turbo(v)
    if v < turbo_min then return turbo_min end
    if v > turbo_max then return turbo_max end
    return v
end

local function send_templates(g)
    local n = 0
    for _, path in ipairs(g.car.templates) do
        local tpl = StaticFindObject(path)
        if valid(tpl) then
            local base = template_base[path]
            if not base then
                base = {}
                for _, x in ipairs(g.car.groups) do
                    if x.prop then base[x.prop] = tpl[x.prop] end
                end
                template_base[path] = base
                log(g.car.id .. " audio template found: " .. path)
            end
            tpl[g.prop] = clamp_turbo(base[g.prop] + eff(g.name))
            n = n + 1
        end
    end
    return n
end

local function send_car(g)
    local tn = send_templates(g)
    local comps = car_audio(g.car)
    if #comps == 0 then
        car_state[g.name] = tn > 0 and "set for the next spawn" or "car not loaded"
        return tn > 0
    end
    local shown
    for _, comp in ipairs(comps) do
        local key = comp:GetFullName()
        local base = car_base[key]
        if not base then
            -- built values: from the blueprint template (a car spawned after a change already carries the offset)
            local owner = ""
            pcall(function() owner = comp:GetOwner():GetFullName() end)
            local path = template_for(g.car, owner)
            base = template_base[path]
            if not base then
                base = {}
                for _, x in ipairs(g.car.groups) do
                    if x.prop then base[x.prop] = comp[x.prop] end
                end
            end
            car_base[key] = base
            -- what the car spawned with: equal to the template's values when the template change reached the spawn
            local got = {}
            for _, x in ipairs(g.car.groups) do
                if x.prop then got[#got + 1] = string.format("%s %.1f (built %.1f)", x.prop, comp[x.prop], base[x.prop]) end
            end
            log(g.car.id .. " audio found: " .. key .. "; spawned with " .. table.concat(got, ", "))
        end
        comp[g.prop] = clamp_turbo(base[g.prop] + eff(g.name))
        shown = string.format("%.1f, built %.1f; restart the stage to hear it", comp[g.prop], base[g.prop])
    end
    car_state[g.name] = shown
    return true
end

local function send_any(g)
    if g.prop then return send_car(g) end
    return send(g.name)
end

local function send_all(only_changed, car)
    for _, g in ipairs(groups) do
        if (not car or g.car == car) and (not only_changed or value[g.name] ~= 0.0 or muted[g.name]) then send_any(g) end
    end
end

local function car_groups() return cars[active].groups end

local function set_active(i, why)
    if i == active then return end
    active = i
    selected = 1
    log("car: " .. cars[i].label .. " (" .. why .. ")")
end

-- follow the car that is loaded (the first one found; a hand switch with Num 3 stops this until a game restart)
local function detect_car()
    if not active_auto then return end
    for i, car in ipairs(cars) do
        if #car_audio(car) > 0 then
            set_active(i, "found loaded")
            return
        end
    end
end

---------------------------------------------------------------------------------------------------------------------------
-- Readout (a bare UMG text, built like AcrFogProbe's)

-- Probe hub (AcrProbeHub, 2026-12-09): keys and readout only while this mod is the hub's active probe; always on without the hub.
local HUB_NAME = "AcrSoundMixer"
local function hub_get(k)
    local ok, v = pcall(function() return ModRef:GetSharedVariable(k) end)
    if ok then return v end
    return nil
end
local function hub_active()
    local a = hub_get("AcrProbeHub_Active")
    return a == nil or a == HUB_NAME
end
local function hub_overlay() return hub_get("AcrProbeHub_Overlay") ~= false end
pcall(function() ModRef:SetSharedVariable("AcrProbeHub_Loaded_" .. HUB_NAME, true) end)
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
keys_setup("AcrSoundMixer", {
    {"group_prev", "NUM_ONE", "Previous sound group"},
    {"group_next", "NUM_TWO", "Next sound group"},
    {"car", "NUM_THREE", "Switch car by hand"},
    {"down", "NUM_FOUR", "Selected group -1 dB"},
    {"up", "NUM_FIVE", "Selected group +1 dB"},
    {"down5", "NUM_SEVEN", "Selected group -5 dB"},
    {"up5", "NUM_EIGHT", "Selected group +5 dB"},
    {"mute", "NUM_NINE", "Mute / unmute the selected group"},
    {"reset", "NUM_ZERO", "Selected group back to 0 dB"},
    {"reset_all", "DECIMAL", "Every group of the car back to 0 dB"},
}, "hub")
local function K(id) return keys_label(id) end
local function keys_short()
    return string.format("%s/%s group, %s/%s -/+1 dB, %s/%s -/+5 dB, %s mute, %s reset group, %s reset all", K("group_prev"),
        K("group_next"), K("down"), K("up"), K("down5"), K("up5"), K("mute"), K("reset"), K("reset_all"))
end
pcall(function() ModRef:SetSharedVariable("AcrProbeHub_Help_" .. HUB_NAME, string.format(
    "%s/%s previous/next group | %s switch car | %s/%s -/+1 dB | %s/%s -/+5 dB | %s mute | %s reset group | %s reset all groups of the car",
    K("group_prev"), K("group_next"), K("car"), K("down"), K("up"), K("down5"), K("up5"), K("mute"), K("reset"), K("reset_all"))) end)


local label = {widget = nil, text = nil, serial = 0, until_time = 0.0, failed = false}

local function build_label()
    local outer = FindFirstOf("GameInstance")
    if not valid(outer) then return false end
    label.serial = label.serial + 1
    local suffix = tostring(label.serial)
    local widget = StaticConstructObject(StaticFindObject("/Script/UMG.UserWidget"), outer, FName("AcrSoundMixerLabel" .. suffix))
    local tree = StaticConstructObject(StaticFindObject("/Script/UMG.WidgetTree"), widget, FName("AcrSoundMixerTree" .. suffix))
    widget.WidgetTree = tree
    local canvas = StaticConstructObject(StaticFindObject("/Script/UMG.CanvasPanel"), tree, FName("AcrSoundMixerCanvas" .. suffix))
    tree.RootWidget = canvas
    local text = StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"), tree, FName("AcrSoundMixerText" .. suffix))
    pcall(function() text.Font.Size = config.label_font_size end)
    pcall(function() text:SetShadowOffset({X = 2.0, Y = 2.0}) end)
    pcall(function() text:SetShadowColorAndOpacity({R = 0.0, G = 0.0, B = 0.0, A = 0.9}) end)
    text:SetText(FText(""))
    local slot = canvas:AddChildToCanvas(text)
    pcall(function() slot:SetAutoSize(true) end)
    pcall(function() slot:SetPosition({X = config.label_left, Y = config.label_top}) end)
    pcall(function() text:SetVisibility(3) end)   -- HitTestInvisible
    widget:AddToViewport(10000)
    label.widget = widget
    label.text = text
    log("on-screen readout created")
    return true
end

local function label_ready()
    if label.failed then return false end
    if valid(label.widget) and valid(label.text) then
        local ok, shown = pcall(function() return label.widget:IsInViewport() end)
        if not ok or shown then return true end
    end
    label.widget = nil
    label.text = nil
    local ok, result = pcall(build_label)
    if not ok then
        log("on-screen readout failed: " .. tostring(result))
        label.failed = true
        return false
    end
    return result
end

local function readout_lines()
    local lines = {"AcrSoundMixer  (" .. keys_short() .. ")",
        "Car: " .. cars[active].label .. (active_auto and "   (follows the loaded car; " or "   (picked by hand; ") .. K("car") .. " switch)"}
    for i, g in ipairs(car_groups()) do
        local state = ""
        if g.prop then
            if car_state[g.name] then state = "   (" .. car_state[g.name] .. ")" end
        elseif sent_ok[g.name] == false then state = "   (not in the loaded bank)" end
        if muted[g.name] then state = "   MUTED" .. state end
        lines[#lines + 1] = string.format("%s %-38s %+5.1f dB%s", i == selected and ">" or " ", g.label, value[g.name], state)
    end
    return table.concat(lines, "\n")
end

local function show_readout()
    label.until_time = os.clock() + config.label_seconds
    if not hub_overlay() then return end
    if label_ready() then pcall(function() label.text:SetText(FText(readout_lines())) end) end
end

local function update_readout()
    if label.text and valid(label.text) and label.until_time > 0 then
        if os.clock() > label.until_time or not hub_active() or not hub_overlay() then
            pcall(function() label.text:SetText(FText("")) end)
            label.until_time = 0
        else
            pcall(function() label.text:SetText(FText(readout_lines())) end)
        end
    end
end

---------------------------------------------------------------------------------------------------------------------------
-- Keys

local function on_game_thread(action)
    ExecuteInGameThread(function()
        local ok, err = pcall(action)
        if not ok then log("error: " .. tostring(err)) end
    end)
end

local function bind(id, action)
    keys_bind(id, function() on_game_thread(function() if hub_active() then action() end end) end)
end

local function change(delta, reason)
    local g = car_groups()[selected]
    local v = value[g.name] + delta
    if v < config.min_db then v = config.min_db end
    if v > config.max_db then v = config.max_db end
    value[g.name] = v
    send_any(g)
    log(string.format("%s %s -> %+.1f dB", g.name, reason, v))
    write_values(g.name .. " " .. reason)
    show_readout()
end

bind("group_prev", function()
    selected = (selected - 2) % #car_groups() + 1
    show_readout()
end)
bind("group_next", function()
    selected = selected % #car_groups() + 1
    show_readout()
end)
bind("car", function()
    active_auto = false
    set_active(active % #cars + 1, K("car"))
    show_readout()
end)
bind("down", function() change(-config.step_db, "down") end)
bind("up", function() change(config.step_db, "up") end)
bind("down5", function() change(-config.big_step_db, "down 5") end)
bind("up5", function() change(config.big_step_db, "up 5") end)
bind("reset", function()
    local g = car_groups()[selected]
    muted[g.name] = nil
    change(-value[g.name], "reset")
end)
bind("mute", function()
    local g = car_groups()[selected]
    muted[g.name] = not muted[g.name] or nil
    send_any(g)
    log(string.format("%s %s (level %+.1f dB kept)", g.name, muted[g.name] and "muted" or "unmuted", value[g.name]))
    show_readout()
end)
bind("reset_all", function()
    for _, g in ipairs(car_groups()) do value[g.name] = 0.0; muted[g.name] = nil end
    send_all(false, cars[active])
    log(cars[active].id .. ": all groups reset to 0 dB")
    write_values(cars[active].id .. " reset all")
    show_readout()
end)

---------------------------------------------------------------------------------------------------------------------------
-- Start

load_values()
local last_send = 0.0
LoopAsync(config.loop_ms, function()
    ExecuteInGameThread(function()
        local ok, err = pcall(function()
            if os.clock() - last_send >= config.resend_ms / 1000.0 then
                last_send = os.clock()
                detect_car()
                send_all(true)
            end
            update_readout()
        end)
        if not ok then log("error: " .. tostring(err)) end
    end)
    return false
end)

local start = {}
for _, g in ipairs(groups) do start[#start + 1] = string.format("%s %+.1f", g.name, value[g.name]) end
log("v10 (keys from keys.txt / keys-user.txt) + probe hub loaded (" .. keys_short() .. "); " .. table.concat(start, ", "))
