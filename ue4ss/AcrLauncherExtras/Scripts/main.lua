-- AcrLauncherExtras: the ACR Launcher's own small add-ons for the game, switched on and off in its Settings (Extras).
-- The launcher installs this mod and keeps it out of its mods lists. extras.txt next to Scripts/ (written by the
-- launcher, read at game start) names what is on, one "name=1" per line:
--   skip_titles   the logos and the title screen ("press any key") are passed as a key press would, up to the main menu
--   free_camera   Photo Mode's free camera flies anywhere (the game's own PhotoMode.UnlockFreeCam variable, as the
--                 FreeCam mod does), with keys for its mode and speed
--   car_pictures  car select and the race setup screen show each car in the livery picked for it: the launcher's livery pictures (Car Studio
--                 renders or the player's own files), copied by the launcher to car_pictures\ next to Scripts\
-- Nothing on: nothing is bound and nothing runs.

---------------------------------------------------------------------------------------------------------------------------
-- AcrKeys v1 (2026-12-09): lets the player change a mod's keys from the ACR Launcher.
-- The mod's actions are the KEYS table below it (id, default keys, what it does). At load this block:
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
keys_setup("AcrLauncherExtras", {
    {"camera_mode", "F4", "Free camera: fly anywhere through everything, fly anywhere, stock"},
    {"camera_faster", "PAGE_UP, ADD", "Free camera faster (x2 per press)"},
    {"camera_slower", "PAGE_DOWN, SUBTRACT", "Free camera slower (/2 per press)"},
    {"camera_reset", "HOME, MULTIPLY", "Free camera speed back to its start"},
}, "yields")

local function log(message) print("[AcrLauncherExtras] " .. message .. "\n") end

local function valid(object)
    return object ~= nil and object:IsValid()
end

local function try_get(object, name)
    local ok, value = pcall(function() return object[name] end)
    if ok then return value end
    return nil
end

local function try_set(object, name, value)
    return pcall(function() object[name] = value end)
end

local function on_game_thread(action)
    ExecuteInGameThread(function()
        local ok, err = pcall(action)
        if not ok then log("error: " .. tostring(err)) end
    end)
end

local on = {}
do
    local f = io.open((keys_mod_dir() or "ue4ss/Mods/AcrLauncherExtras/") .. "extras.txt", "r")
    if f then
        for line in f:lines() do
            local name = line:match("^%s*([%w_]+)%s*=%s*1%s*$")
            if name then on[name] = true end
        end
        f:close()
    end
end

-- --- skip the title screens ---
-- FSM_UserSelection: SkipLegals / LogoLegals leave on "Proceed", SplashScreen on "UserSelected" (where the key press leads).
-- Each is fired only when the state machine accepts it. Done once the main menu's state machine is there.

local skip_done = not on.skip_titles
local skip_proceeds = 0
local skip_ticks = 0

local function accepts(fsm, value)
    local ok, ready = pcall(function() return fsm:IsValidTransition({ Type = 1, Value = FName(value) }) end)
    return ok and ready == true
end

local function skip_step()
    local fsm = FindFirstOf("FSM_UserSelection_C")
    if valid(fsm) then
        if skip_proceeds < 3 and accepts(fsm, "Proceed") then
            skip_proceeds = skip_proceeds + 1
            fsm:Trigger({ Type = 1, Value = FName("Proceed") })
            log("logos skipped")
        end
        if accepts(fsm, "UserSelected") then
            fsm:Trigger({ Type = 1, Value = FName("UserSelected") })
            log("title screen skipped")
            skip_done = true
        end
    end
    if not skip_done and valid(FindFirstOf("FSM_MainPCClient_C")) then skip_done = true end
end

-- --- free camera ---

local START_SPEED, SPEED_STEP, MIN_SPEED, MAX_SPEED = 4.0, 2.0, 0.125, 64.0
local huge_radius = 1.0e9
local mode = 2               -- 0 stock, 1 no leash, 2 no leash and no collision
local speed = START_SPEED
local pawn_state = {}        -- by pawn address: the values to go back to
local cvar_sent = nil
local mode_names = { [0] = "stock", [1] = "fly anywhere", [2] = "fly anywhere, through everything" }

local function send_cvar()
    local system = StaticFindObject("/Script/Engine.Default__KismetSystemLibrary")
    local controller = FindFirstOf("PlayerController")
    if not valid(system) or not valid(controller) then return end
    local ok, err = pcall(function() system:ExecuteConsoleCommand(controller, "PhotoMode.UnlockFreeCam " .. mode, nil) end)
    if ok then cvar_sent = mode else log("console command failed: " .. tostring(err)) end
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

local function camera_apply()
    if cvar_sent ~= mode then send_cvar() end
    for _, pawn in ipairs(FindAllOf("PhotoCameraPawn") or {}) do
        if valid(pawn) and not pawn:GetFName():ToString():find("^Default__") then apply(pawn) end
    end
end

if on.free_camera then
    local function change_speed(of)
        on_game_thread(function()
            speed = math.max(MIN_SPEED, math.min(MAX_SPEED, of(speed)))
            camera_apply()
            log(string.format("camera speed x%g", speed))
        end)
    end
    keys_bind("camera_mode", function()
        on_game_thread(function()
            mode = (mode + 2) % 3        -- 2 -> 1 -> 0 -> 2
            cvar_sent = nil
            camera_apply()
            log("camera: " .. mode_names[mode])
        end)
    end)
    keys_bind("camera_faster", function() change_speed(function(s) return s * SPEED_STEP end) end)
    keys_bind("camera_slower", function() change_speed(function(s) return s / SPEED_STEP end) end)
    keys_bind("camera_reset", function() change_speed(function() return START_SPEED end) end)
end

-- --- car pictures of the menus in the picked livery ---
-- car_pictures\index.txt (written by the launcher): "texture <TAB> car id <TAB> livery row <TAB> file <TAB> car name", file
-- relative to car_pictures\. The texture is the full path of the car's stock car select picture (DT_Cars.CarTexture, e.g.
-- /Game/Data/UITextures/Cars/T_Hyundai20.T_Hyundai20): each car button (WB_CarButton_C) shows it in CarImage. Two cars of
-- a mod can share one: then the button's id or name tells them apart. Livery rows "*default": the default livery's picture
-- (the profile holds no livery for a car whose livery was never changed), "*car": the picture made for the car itself,
-- shown when the livery has none. The livery picked for each car
-- is read from the player profile (PlayerData.CarsLivery, car id -> livery row; "usergen_<folder>" for the player's own).
-- The PNG is loaded with KismetRenderingLibrary.ImportFileAsTexture2D and set with SetBrushFromTexture (game test
-- 2026-12-18, AcrCarPicProbe). Leaving car select builds new buttons with the stock pictures: the buttons are checked
-- every half second. The race setup screen's car tile (WB_HubCarButton_C) stays and gets another stock picture when the
-- car changes. A car whose picked livery has no picture keeps (or gets back) its stock picture. No hooks.

local pictures = {by_texture = {}, count = 0, textures = {}, originals = {}, applied = {}, warned = {}}

if on.car_pictures then
    local dir = ((keys_mod_dir() or "ue4ss/Mods/AcrLauncherExtras/") .. "car_pictures/"):gsub("/", "\\")
    local f = io.open(dir .. "index.txt", "r")
    if f then
        for line in f:lines() do
            local tex, car, livery, file, label = line:match("^([^#\t][^\t]*)\t([^\t]+)\t([^\t]+)\t([^\t]+)\t?([^\t]*)$")
            if tex then
                local cars = pictures.by_texture[tex:lower()] or {}
                pictures.by_texture[tex:lower()] = cars
                local entry = nil
                for _, c in ipairs(cars) do if c.car == car:lower() then entry = c end end
                if not entry then
                    entry = {car = car:lower(), label = label:lower(), files = {}}
                    cars[#cars + 1] = entry
                end
                entry.files[livery:lower()] = dir .. file:gsub("/", "\\")
                pictures.count = pictures.count + 1
            end
        end
        f:close()
    end
end

local function picked_liveries()
    local picked = {}
    local ok, err = pcall(function()
        local lib = StaticFindObject("/Script/acr.Default__AcrGameUtilsFunctionLibrary")
        local pc = FindFirstOf("PlayerController")
        if not valid(lib) or not valid(pc) then return end
        local profile = lib:GetPlayerProfile(pc)
        if not valid(profile) then return end
        profile.PlayerData.CarsLivery:ForEach(function(key, value)
            picked[key:get():ToString():lower()] = value:get():ToString():lower()
        end)
    end)
    if not ok and not pictures.warned.map then
        pictures.warned.map = true
        log("car pictures: the picked liveries could not be read: " .. tostring(err))
    end
    return picked
end

local function picture_texture(file)
    local t = pictures.textures[file]
    if t ~= nil and valid(t) then return t end
    pictures.textures[file] = nil
    local probe = io.open(file, "rb")
    if not probe then
        if not pictures.warned[file] then pictures.warned[file] = true; log("car pictures: missing " .. file) end
        return nil
    end
    probe:close()
    local ok, tex = pcall(function()
        return StaticFindObject("/Script/Engine.Default__KismetRenderingLibrary"):ImportFileAsTexture2D(FindFirstOf("PlayerController"), file)
    end)
    if ok and tex ~= nil and valid(tex) then
        pictures.textures[file] = tex
        return tex
    end
    if not pictures.warned[file] then pictures.warned[file] = true; log("car pictures: could not load " .. file .. ": " .. tostring(tex)) end
    return nil
end

local function texture_name(img)
    local name = nil
    pcall(function()
        local t = img.Brush.ResourceObject
        if t ~= nil and t:IsValid() then name = t:GetFullName():match("^%S+%s+(.+)$") end
    end)
    return name
end

-- where the game shows the car's picture in the menus: the car select buttons, and the car tile of the race setup screen
-- (all modes and lobbies; both have it in CarImage, with the same stock textures)
local picture_widgets = {"WB_CarButton_C", "WB_HubCarButton_C"}

-- the car a widget shows, among those with the same stock picture
local function picture_car(widget, cars)
    if #cars == 1 then return cars[1] end
    local seen = {}
    local function try(read)
        local ok, text = pcall(read)
        if not ok or type(text) ~= "string" or text == "" then return nil end
        seen[#seen + 1] = text
        for _, c in ipairs(cars) do
            if text:lower() == c.car or text:lower() == c.label then return c end
        end
        return nil
    end
    local found = try(function() return widget.MenuButtonId:ToString() end)
        or try(function() return widget.CarNameTextBlock:GetText():ToString() end)
        or try(function() return widget.DisplayableText:ToString() end)
        or try(function() return FindFirstOf("GarageComponent").CarId:ToString() end)
    if not found and not pictures.warned[cars] then
        pictures.warned[cars] = true
        log("car pictures: " .. #cars .. " cars share a picture and can't be told apart (" .. table.concat(seen, " | ") .. "), shown as " .. cars[1].car)
    end
    return found or cars[1]
end

local function picture_apply(widget, picked)
    local key = valid(widget) and not widget:GetFName():ToString():find("^Default__") and widget:GetFullName() or nil
    local img = key and try_get(widget, "CarImage")
    if img == nil or not valid(img) then return picked end
    local shown = texture_name(img)
    local original = pictures.originals[key]
    local file = pictures.applied[key]
    local ours = file and pictures.textures[file]
    ours = ours and valid(ours) and ours:GetFullName():match("^%S+%s+(.+)$") or nil
    if shown and shown ~= ours then
        -- the game put a picture there (a new button, another car in the race setup tile): that is the stock one now
        original = pictures.by_texture[shown:lower()] and {name = shown, tex = img.Brush.ResourceObject} or nil
        pictures.originals[key] = original
        pictures.applied[key] = nil
    end
    local cars = original and pictures.by_texture[original.name:lower()]
    if not cars then return picked end
    local entry = picture_car(widget, cars)
    picked = picked or picked_liveries()
    local livery = picked[entry.car]
    file = entry.files[livery or "*default"] or entry.files["*car"]
    local tex = file and picture_texture(file)
    if tex then
        if pictures.applied[key] ~= file then
            if pcall(function() img:SetBrushFromTexture(tex, false) end) then pictures.applied[key] = file end
        end
    elseif pictures.applied[key] and valid(original.tex) then
        -- picked livery without a picture: the stock picture comes back
        if pcall(function() img:SetBrushFromTexture(original.tex, false) end) then pictures.applied[key] = nil end
    end
    return picked
end

-- Looking for the widgets goes through all the game's objects: done in the menus only. Their state machine goes away
-- when a stage loads and a new one comes with the menus; while there is none it is looked for every 2 seconds.
local menu_fsm, menu_wait = nil, 0
local function pictures_apply()
    if menu_fsm == nil or not valid(menu_fsm) then
        menu_fsm = nil
        menu_wait = menu_wait - 1
        if menu_wait > 0 then return end
        menu_wait = 4
        local fsm = FindFirstOf("FSM_MainPCClient_C")
        if not valid(fsm) then return end
        menu_fsm, menu_wait = fsm, 0
    end
    local picked = nil
    for _, class in ipairs(picture_widgets) do
        for _, widget in ipairs(FindAllOf(class) or {}) do picked = picture_apply(widget, picked) end
    end
end

-- --- one loop for all of it ---

local tick = 0
if on.skip_titles or on.free_camera or (on.car_pictures and pictures.count > 0) then
    LoopAsync(250, function()
        tick = tick + 1
        if not skip_done then
            skip_ticks = skip_ticks + 1
            if skip_ticks > 1200 then skip_done = true else on_game_thread(skip_step) end
        end
        -- the photo camera is made anew each time Photo Mode opens
        if on.free_camera and tick % 2 == 0 then on_game_thread(camera_apply) end
        if on.car_pictures and pictures.count > 0 and tick % 2 == 1 then on_game_thread(pictures_apply) end
        return skip_done and not on.free_camera and not (on.car_pictures and pictures.count > 0) -- true: nothing left to do, the loop ends
    end)
end

local names = {}
for name in pairs(on) do names[#names + 1] = name end
table.sort(names)
log("loaded: " .. (#names > 0 and table.concat(names, ", ") or "nothing on")
    .. (on.car_pictures and string.format(" (%d car pictures)", pictures.count) or ""))
