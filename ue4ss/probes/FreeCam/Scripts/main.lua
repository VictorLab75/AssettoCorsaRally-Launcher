-- FreeCam: lets the Photo Mode free camera fly anywhere on the map.
--
-- The game ships the switch itself: the PhotoMode.UnlockFreeCam console variable
--   0 = stock (leashed to the car, collides with the world)
--   1 = no leash, still collides
--   2 = no leash, flies through walls and terrain
-- This mod sets it, and as a fallback also widens the photo pawn's leash radii and
-- turns its collision off directly. It adds speed keys for crossing a whole stage.
--
-- Keys (in Photo Mode, free camera):
--   F4         cycle mode: fly anywhere + no collision -> fly anywhere -> stock
--   Page Up / numpad +   camera faster (x2 per press)
--   Page Down / numpad - camera slower (/2 per press)
--   Home / numpad *      reset speed (to start_speed)
-- 2026-12-09: keys from keys.txt / keys-user.txt (AcrKeys block, set in the ACR Launcher). A key the probe hub's active
-- probe uses is quiet here (was: the numpad copies while AcrReplayCamTool is active, whose Num - deletes a camera).

local config = {
    start_mode = 2,          -- mode applied when the game starts (0, 1 or 2)
    start_speed = 4.0,       -- speed multiplier at start and on reset (stock camera = 1)
    speed_step = 2.0,        -- factor per faster / slower press
    min_speed = 0.125,
    max_speed = 64.0,
}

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
keys_setup("FreeCam", {
    {"mode", "F4", "Cycle mode: fly anywhere + no collision, fly anywhere, stock"},   -- was F8 until 2026-11-27 (AcrMenuShots)
    {"faster", "PAGE_UP, ADD", "Camera faster (x2 per press)"},
    {"slower", "PAGE_DOWN, SUBTRACT", "Camera slower (/2 per press)"},
    {"reset", "HOME, MULTIPLY", "Reset the camera speed"},
}, "yields")

local huge_radius = 1.0e9

local mode = config.start_mode
local speed = config.start_speed
local pawn_state = {}        -- keyed by pawn address: original values to restore
local cvar_sent = nil

local mode_names = {
    [0] = "stock (leashed, colliding)",
    [1] = "fly anywhere (colliding)",
    [2] = "fly anywhere, no collision",
}

local function log(message)
    print("[FreeCam] " .. message .. "\n")
end

local function valid(object)
    return object and object:IsValid()
end

local function try_get(object, name)
    local ok, value = pcall(function() return object[name] end)
    if ok then return value end
    return nil
end

local function try_set(object, name, value)
    return pcall(function() object[name] = value end)
end

local function send_cvar()
    local system = StaticFindObject("/Script/Engine.Default__KismetSystemLibrary")
    local controller = FindFirstOf("PlayerController")
    if not valid(system) or not valid(controller) then return false end
    local ok, err = pcall(function()
        system:ExecuteConsoleCommand(controller, "PhotoMode.UnlockFreeCam " .. mode, nil)
    end)
    if not ok then
        log("console command failed: " .. tostring(err))
        return false
    end
    cvar_sent = mode
    return true
end

local leash_fields = {"MinLeashRadius", "MaxLeashRadius", "ServiceParkMaxLeashRadius"}
local pawn_speed_fields = {"MoveAcceleration", "MoveDeceleration"}
local movement_speed_fields = {"MaxSpeed", "Acceleration", "Deceleration"}

local function remember(pawn)
    local key = pawn:GetAddress()
    local state = pawn_state[key]
    if state then return state end
    state = {leash = {}, pawn_speed = {}, movement_speed = {}}
    for _, name in ipairs(leash_fields) do state.leash[name] = try_get(pawn, name) end
    for _, name in ipairs(pawn_speed_fields) do state.pawn_speed[name] = try_get(pawn, name) end
    local movement = try_get(pawn, "FloatingMovement")
    if valid(movement) then
        for _, name in ipairs(movement_speed_fields) do
            state.movement_speed[name] = try_get(movement, name)
        end
    end
    pawn_state[key] = state
    log(string.format("photo camera found (leash %s / %s cm, speed %s)",
        tostring(state.leash.MinLeashRadius), tostring(state.leash.MaxLeashRadius),
        tostring(state.movement_speed.MaxSpeed)))
    return state
end

local function apply(pawn)
    local state = remember(pawn)

    for _, name in ipairs(leash_fields) do
        local original = state.leash[name]
        if type(original) == "number" then
            try_set(pawn, name, mode >= 1 and huge_radius or original)
        end
    end

    pcall(function() pawn:SetActorEnableCollision(mode < 2) end)

    for _, name in ipairs(pawn_speed_fields) do
        local original = state.pawn_speed[name]
        if type(original) == "number" then try_set(pawn, name, original * speed) end
    end
    local movement = try_get(pawn, "FloatingMovement")
    if valid(movement) then
        for _, name in ipairs(movement_speed_fields) do
            local original = state.movement_speed[name]
            if type(original) == "number" then try_set(movement, name, original * speed) end
        end
    end
end

local function apply_all()
    if cvar_sent ~= mode then send_cvar() end
    local pawns = FindAllOf("PhotoCameraPawn")
    if not pawns then return end
    for _, pawn in ipairs(pawns) do
        if valid(pawn) and not pawn:GetFName():ToString():find("^Default__") then apply(pawn) end
    end
end

local function on_game_thread(action)
    ExecuteInGameThread(function()
        local ok, err = pcall(action)
        if not ok then log("error: " .. tostring(err)) end
    end)
end

keys_bind("mode", function()
    on_game_thread(function()
        mode = (mode + 2) % 3        -- 2 -> 1 -> 0 -> 2
        cvar_sent = nil
        apply_all()
        log("mode " .. mode .. ": " .. mode_names[mode])
    end)
end)

local function change_speed(new_speed)
    on_game_thread(function()
        speed = math.max(config.min_speed, math.min(config.max_speed, new_speed))
        apply_all()
        log(string.format("speed x%g (%.0f km/h)", speed, 600 * speed * 0.036))
    end)
end

keys_bind("faster", function() change_speed(speed * config.speed_step) end)
keys_bind("slower", function() change_speed(speed / config.speed_step) end)
keys_bind("reset", function() change_speed(config.start_speed) end)

-- The photo pawn is spawned on each Photo Mode entry; re-apply twice a second.
-- Cheap when Photo Mode is closed (no pawn found), and a stale pawn table entry
-- is harmless since addresses are only used to keep the original values.
LoopAsync(500, function()
    ExecuteInGameThread(function()
        local ok, err = pcall(apply_all)
        if not ok then log("error: " .. tostring(err)) end
    end)
    return false
end)

log("loaded, mode " .. mode .. ": " .. mode_names[mode] .. ", speed x" .. speed .. " (" .. keys_label("mode") .. " cycle, " .. keys_label("faster") .. " / " .. keys_label("slower") .. " speed, " .. keys_label("reset") .. " reset)")
