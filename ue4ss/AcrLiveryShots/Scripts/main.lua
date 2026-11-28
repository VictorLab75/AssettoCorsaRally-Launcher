-- AcrLiveryShots (test, 2026-11-21): pictures of the car shown in the garage, in each of its liveries, with an empty
-- background, for the launcher's livery pictures.
--
-- Ctrl+Shift+L in the garage (the car on screen): for every livery= line of %LOCALAPPDATA%\AcrLauncher\liveryshots.txt
-- the mod applies the livery the way the game's menu does (PlayerCustomizationComponent.ApplyLivery), waits for it to
-- settle, then takes pictures with its own capture camera (a SceneCaptureComponent2D on the player controller):
--   <livery>__ldr.png        final colour (the game's look), only the car drawn, written over black
--   <livery>__ldr_white.png  the same, composited over white (black + white = how much each pixel is covered)
--   <livery>__ldr_inherit.png  final colour with the main camera's post process (exposure / grading) inherited
--   <livery>__hdr.png        scene colour, only the car: its alpha channel holds the coverage (1 - opacity)
--   <livery>__hdr_black.png / __hdr_white.png  scene colour composited over black / white
--   <livery>__scene.png      everything drawn (the garage and the car's shadow on the floor)
-- plus once, before the first livery, _nocar__scene.png (the car hidden: the floor without its shadow).
-- At the end the livery that was on the car is put back. Every step goes to UE4SS.log and to
-- %LOCALAPPDATA%\AcrLauncher\liveryshots.log. The pictures go to the request's out= folder.
-- Nothing is saved by the mod; the game itself may remember the last livery applied.

local W, H = 2000, 972         -- the size of the stock car pictures (T_AlpineA110)
local FOV = 30                 -- horizontal field of view, degrees
local SETTLE = 6               -- seconds after ApplyLivery before the pictures
local YAW = 45                 -- camera: degrees from the car's nose towards its right side (stock pictures: nose on the left)
local PITCH = 8                -- camera: degrees above the car's centre
local FILL = 0.88              -- part of the picture width the car takes

-- The request, the log and the pictures live in the mod's own folder (request.txt, liveryshots.log, shots\).
-- ql_car= / ql_stage= lines in the request: at load the mod writes a quick launch request for them
-- (%LOCALAPPDATA%\AcrLauncher\quicklaunch.txt), so it must come before AcrQuickLaunch in mods.txt.
local source = debug.getinfo(1, "S").source:sub(2)
local mod_dir = (source:match("^(.*)[/\\]Scripts[/\\]") or "."):gsub("/", "\\")
local dir = mod_dir .. "\\"
local request_path = dir .. "request.txt"
local log_path = dir .. "liveryshots.log"

local function log(message)
    print("[AcrLiveryShots] " .. message .. "\n")
    local f = io.open(log_path, "a")
    if f then
        f:write(os.date("%Y-%m-%d %H:%M:%S ") .. message .. "\n")
        f:close()
    end
end

local function valid(object)
    return object ~= nil and object:IsValid()
end

local function full_name(object)
    local ok, text = pcall(function() return object:GetFullName() end)
    if ok then return text end
    return "?"
end

local function lib(path)
    local o = StaticFindObject(path)
    if valid(o) then return o end
    return nil
end

local function read_request()
    local f, err = io.open(request_path, "r")
    if not f then
        print("[AcrLiveryShots] can't open " .. request_path .. ": " .. tostring(err) .. "\n")
        return nil
    end
    local r = { liveries = {}, views = {} }
    for line in f:lines() do
        local k, v = line:match("^%s*([%w_]+)%s*=%s*(.-)%s*$")
        if k == "livery" then
            table.insert(r.liveries, v)
        elseif k == "view" then
            -- view=<yaw>,<pitch>,<fov>,<fill>: several give several pictures per livery, named <livery>_v<n>
            local a, b, c, d = v:match("^([%d%.%-]+)%s*,%s*([%d%.%-]+)%s*,%s*([%d%.]+)%s*,%s*([%d%.]+)$")
            if a then table.insert(r.views, { yaw = tonumber(a), pitch = tonumber(b), fov = tonumber(c), fill = tonumber(d) }) end
        elseif k then
            r[k] = v
        end
    end
    f:close()
    return r
end

local function player_controller()
    for _, pc in ipairs(FindAllOf("PlayerController") or {}) do
        if valid(pc) and not full_name(pc):find("Default__", 1, true) then return pc end
    end
    return nil
end

local function customization(pc)
    local game = lib("/Script/acr.Default__AcrGameUtilsFunctionLibrary")
    if not game then return nil end
    local ok, c = pcall(function() return game:GetPlayerCustomizationComponent(pc) end)
    if ok and valid(c) then return c end
    return nil
end

-- The car on screen: the customization component's cars first, then any CarAvatar.
local function find_car(pc, quiet)
    local found = {}
    local custom = customization(pc)
    if custom then
        pcall(function()
            custom.Cars:ForEach(function(_, element)
                local car = element:get()
                if valid(car) then table.insert(found, car) end
            end)
        end)
    end
    for _, c in ipairs(FindAllOf("CarAvatar") or {}) do
        if valid(c) and not full_name(c):find("Default__", 1, true) then table.insert(found, c) end
    end
    if not quiet then
        for i, c in ipairs(found) do
            local l = c:K2_GetActorLocation()
            log(string.format("car %d: %s at %.0f %.0f %.0f", i, full_name(c), l.X, l.Y, l.Z))
        end
    end
    return found[1]
end

local function current_livery(custom)
    local id = nil
    pcall(function()
        local l = custom.LiveryCustomization.SelectedLivery
        if valid(l) then id = l.ID:ToString() end
    end)
    return id
end

-- --- capture camera ---
local rt, comp = nil, nil

local function setup(pc, car)
    local render = lib("/Script/Engine.Default__KismetRenderingLibrary")
    local cls = lib("/Script/Engine.SceneCaptureComponent2D")
    if not render or not cls then error("KismetRenderingLibrary or SceneCaptureComponent2D not found") end
    rt = render:CreateRenderTarget2D(car, W, H, 2, { R = 0, G = 0, B = 0, A = 1 }, false, false)
    if not valid(rt) then error("no render target") end
    local identity = { Rotation = { X = 0, Y = 0, Z = 0, W = 1 }, Translation = { X = 0, Y = 0, Z = 0 }, Scale3D = { X = 1, Y = 1, Z = 1 } }
    comp = pc:AddComponentByClass(cls, true, identity, false)
    if not valid(comp) then error("no capture component") end
    comp.bCaptureEveryFrame = false
    comp.bCaptureOnMovement = false
    comp.FOVAngle = FOV
    comp.TextureTarget = rt
    pcall(function() comp.bConsiderUnrenderedOpaquePixelAsFullyTranslucent = true end)
    pcall(function()
        comp:SetShowFlagSettings({
            { ShowFlagName = "Fog", Enabled = false },
            { ShowFlagName = "VolumetricFog", Enabled = false },
            { ShowFlagName = "Atmosphere", Enabled = false },
            { ShowFlagName = "Cloud", Enabled = false },
        })
    end)
    log("capture camera ready: " .. full_name(comp) .. ", target " .. W .. "x" .. H)
end

local function teardown()
    if valid(comp) then pcall(function() comp:K2_DestroyComponent(comp) end) end
    comp, rt = nil, nil
end

-- Camera in front of the car's right front corner (the nose on the left of the picture, as in the stock pictures),
-- looking at its centre; the car fills `fill` of the width. view: { yaw, pitch, fov, fill }, else the defaults.
local function place(car, view)
    view = view or {}
    local YAW, PITCH, FOV, FILL = view.yaw or YAW, view.pitch or PITCH, view.fov or FOV, view.fill or FILL
    comp.FOVAngle = FOV
    local loc = car:K2_GetActorLocation()
    local f = car:GetActorForwardVector()
    local r = car:GetActorRightVector()
    local cx, cy, cz = loc.X, loc.Y, loc.Z + 60
    local ex, ey, ez = 205, 92, 75             -- a Rally2 car, half sizes in cm, used when the bounds can't be read
    local from_bounds = false
    pcall(function()
        local o, e = {}, {}
        car:GetActorBounds(true, o, e, false)
        if o.X and e.X and e.X > 120 and e.X < 400 and e.Y > 60 and e.Z > 40 and e.Z < 200 then
            cx, cy, cz = o.X, o.Y, o.Z
            from_bounds = true
            log(string.format("bounds: origin %.0f %.0f %.0f, extent %.0f %.0f %.0f", o.X, o.Y, o.Z, e.X, e.Y, e.Z))
        elseif o.X then
            log(string.format("bounds not used: origin %.0f %.0f %.0f, extent %.0f %.0f %.0f", o.X, o.Y, o.Z, e.X or -1, e.Y or -1, e.Z or -1))
        end
    end)
    if not from_bounds then log("bounds not read: a Rally2 car's size is used") end
    local yaw, pitch = math.rad(YAW), math.rad(PITCH)
    -- direction from the car to the camera: towards the nose, turned to the car's right, a little up. On the car actor
    -- the "right" vector points to the nose and the "forward" vector to the car's right side (2026-11-21 runs:
    -- f - r showed the rear right, r - f the front left, -f - r the rear left).
    local dx = (r.X * math.cos(yaw) + f.X * math.sin(yaw)) * math.cos(pitch)
    local dy = (r.Y * math.cos(yaw) + f.Y * math.sin(yaw)) * math.cos(pitch)
    local dz = math.sin(pitch)
    -- width of the car seen from there (its footprint across the view), then the distance that fits it
    local seen = 2 * (ex * math.sin(yaw) + ey * math.cos(yaw))
    local dist = (seen / 2) / math.tan(math.rad(FOV / 2)) / FILL + ex * math.cos(yaw)
    local cam = { X = cx + dx * dist, Y = cy + dy * dist, Z = cz + dz * dist }
    local maths = lib("/Script/Engine.Default__KismetMathLibrary")
    local rot = maths:FindLookAtRotation(cam, { X = cx, Y = cy, Z = cz })
    comp:K2_SetWorldLocationAndRotation(cam, rot, false, {}, true)
    log(string.format("camera at %.0f %.0f %.0f, %.0f cm from the centre, pitch %.1f yaw %.1f", cam.X, cam.Y, cam.Z, dist, rot.Pitch, rot.Yaw))
end

-- One picture. source: 0 scene colour HDR, 2 final colour LDR. only_car: draw only the car (else everything).
-- composite: 0 overwrite, 2 over what the target holds (cleared to `over` first).
local function shot(car, out, name, source, only_car, composite, over, inherit)
    local render = lib("/Script/Engine.Default__KismetRenderingLibrary")
    local ok, err = pcall(function()
        comp.CaptureSource = source
        comp.PrimitiveRenderMode = only_car and 2 or 1
        comp.CompositeMode = composite
        pcall(function() comp.bInheritMainViewCameraPostProcessSettings = inherit and true or false end)
        render:ClearRenderTarget2D(car, rt, over or { R = 0, G = 0, B = 0, A = 1 })
        comp:CaptureScene()
        render:ExportRenderTarget(car, rt, out, name .. ".png")
    end)
    log(name .. (ok and ": saved" or (": FAILED " .. tostring(err))))
end

local BLACK = { R = 0, G = 0, B = 0, A = 1 }
local WHITE = { R = 1, G = 1, B = 1, A = 1 }

local function shots(car, out, prefix)
    comp:ClearShowOnlyComponents()
    comp:ClearHiddenComponents()
    comp:ShowOnlyActorComponents(car, true)
    shot(car, out, prefix .. "__ldr", 2, true, 0, BLACK, false)
    shot(car, out, prefix .. "__ldr_white", 2, true, 2, WHITE, false)
    shot(car, out, prefix .. "__ldr_inherit", 2, true, 0, BLACK, true)
    shot(car, out, prefix .. "__hdr", 0, true, 0, BLACK, false)
    shot(car, out, prefix .. "__hdr_black", 0, true, 2, BLACK, false)
    shot(car, out, prefix .. "__hdr_white", 0, true, 2, WHITE, false)
    shot(car, out, prefix .. "__scene", 2, false, 0, BLACK, false)
end

-- --- the run: a list of steps, one per quarter second tick, some of them waiting ---
local busy = false
local steps = {}
local wait_until = 0

local quit_when_done = false

local function quit_game(why)
    log("closing the game: " .. why)
    pcall(function()
        local pc = player_controller()
        lib("/Script/Engine.Default__KismetSystemLibrary"):QuitGame(pc, pc, 0, false)
    end)
end

local function finish(why)
    log("done: " .. why)
    teardown()
    steps = {}
    busy = false
    if quit_when_done then quit_game("pictures taken") end
end

local function start()
    if busy then log("already taking pictures") return end
    local req = read_request()
    if not req then log("no request file: " .. request_path) return end
    if #req.liveries == 0 then log("no livery= lines in the request") return end
    local out = req.out or (dir .. "shots")
    local pc = player_controller()
    if not pc then log("no player controller") return end
    local custom = customization(pc)
    if not custom then log("no PlayerCustomizationComponent") return end
    local car = find_car(pc, false)
    if not car then log("no car on screen") return end
    local before = current_livery(custom) or req.restore
    log("start: car=" .. tostring(req.car) .. ", " .. #req.liveries .. " liveries, livery now " .. tostring(before) .. ", out " .. out)
    local ok, err = pcall(function() setup(pc, car) end)
    if not ok then log("setup FAILED " .. tostring(err)) finish("setup failed") return end
    busy = true
    steps = {}
    table.insert(steps, function()
        local c = find_car(pc, true)
        place(c)
        comp:ClearShowOnlyComponents()
        comp:ClearHiddenComponents()
        comp:HideActorComponents(c, true)
        shot(c, out, "_nocar__scene", 2, false, 0, BLACK, false)
        comp:ClearHiddenComponents()
    end)
    for _, livery in ipairs(req.liveries) do
        table.insert(steps, function()
            local ok2, err2 = pcall(function() custom:ApplyLivery(FName(livery)) end)
            log("ApplyLivery " .. livery .. (ok2 and ": done" or (": FAILED " .. tostring(err2))))
            wait_until = os.time() + SETTLE
        end)
        table.insert(steps, function()
            local c = find_car(pc, true)
            if not c then log("car gone after " .. livery) return end
            log("livery now " .. tostring(current_livery(custom)) .. ", car " .. full_name(c))
            if #req.views == 0 then
                place(c)
                shots(c, out, livery)
            else
                for i, v in ipairs(req.views) do
                    log(string.format("view %d: yaw %g pitch %g fov %g fill %g", i, v.yaw, v.pitch, v.fov, v.fill))
                    place(c, v)
                    shots(c, out, livery .. "_v" .. i)
                end
            end
        end)
    end
    if before then
        table.insert(steps, function()
            local ok3 = pcall(function() custom:ApplyLivery(FName(before)) end)
            log("put back " .. before .. (ok3 and "" or " FAILED"))
        end)
    end
end

local queued = false   -- one step at a time, even when the game thread is slow

LoopAsync(250, function()
    if not busy or queued or os.time() < wait_until then return false end
    queued = true
    ExecuteInGameThread(function()
        queued = false
        if not busy or os.time() < wait_until then return end
        local step = table.remove(steps, 1)
        if not step then finish("all liveries") return end
        local ok, err = pcall(step)
        if not ok then
            log("step FAILED " .. tostring(err))
            finish("stopped on an error")
        end
    end)
    return false
end)

-- Automatic run (auto=1 in the request): once a car has been on screen for AUTO_STABLE seconds (and its full name
-- holds wait_for=, the stage's level, when given) the pictures start by themselves; quit=1 closes the game after them,
-- or after AUTO_GIVE_UP seconds without a car. The request is renamed to liveryshots.done.txt when the run starts, so a
-- later normal game start does nothing.
local AUTO_STABLE = 10
local AUTO_GIVE_UP = 420
local auto_req = read_request()
if auto_req and auto_req.auto == "1" and (auto_req.ql_car or auto_req.ql_stage) then
    local ql_path = (os.getenv("LOCALAPPDATA") or ".") .. "\\AcrLauncher\\quicklaunch.txt"
    local f, err = io.open(ql_path, "w")
    if f then
        f:write("car=" .. (auto_req.ql_car or "") .. "\nstage=" .. (auto_req.ql_stage or "") ..
            "\nskip_splash=1\nquit_on_exit=1\ncreated=" .. os.time() .. "\n")
        f:close()
        log("quick launch request written: " .. ql_path)
    else
        log("quick launch request NOT written: " .. tostring(err))
    end
end
-- skip_splash=1: the logos and "Press any button" are passed the way AcrQuickLaunch does it (FSM_UserSelection:
-- "Proceed" in the logo states, "UserSelected" on the splash screen), so the main menu and its car come up by themselves.
if auto_req and auto_req.auto == "1" and auto_req.skip_splash == "1" then
    local proceeds, since = 0, os.time()
    local function fire(value)
        local fsm = FindFirstOf("FSM_UserSelection_C")
        if not valid(fsm) then return false end
        local transition = { Type = 1, Value = FName(value) }
        local ok, ready = pcall(function() return fsm:IsValidTransition(transition) end)
        if not (ok and ready == true) then return false end
        local ok2, err = pcall(function() fsm:Trigger(transition) end)
        log("splash: Trigger " .. value .. (ok2 and ": done" or (": FAILED " .. tostring(err))))
        return ok2
    end
    local splash_done = false
    LoopAsync(250, function()
        if splash_done then return true end
        if os.time() - since > 180 then log("splash: gave up") return true end
        ExecuteInGameThread(function()
            if splash_done then return end
            if proceeds < 3 and fire("Proceed") then proceeds = proceeds + 1 end
            if fire("UserSelected") then splash_done = true end
        end)
        return false
    end)
end
if auto_req and auto_req.auto == "1" then
    local loaded_at = os.time()
    local stable, last_name, triggered = 0, nil, false
    local asked_car = false
    quit_when_done = auto_req.quit == "1"
    log("automatic run: waiting for a car" .. (auto_req.wait_for and (" in " .. auto_req.wait_for) or ""))
    LoopAsync(1000, function()
        if triggered then return true end
        if os.time() - loaded_at > AUTO_GIVE_UP then
            triggered = true
            log("automatic run: no car after " .. AUTO_GIVE_UP .. " s")
            if quit_when_done then ExecuteInGameThread(function() quit_game("no car") end) end
            return true
        end
        ExecuteInGameThread(function()
            if triggered or busy then return end
            local pc = player_controller()
            local car = pc and find_car(pc, true)
            local name = car and full_name(car) or nil
            if name and auto_req.wait_for and not name:find(auto_req.wait_for, 1, true) then
                if name ~= last_name then log("automatic run: not this one yet: " .. name) end
                -- menu_car=<car row>: the main menu shows another car; make it the default car and have the menu
                -- garage load it (once), the way choosing a car in the menu does
                if auto_req.menu_car and not asked_car and name:find("MainMenu", 1, true) then
                    asked_car = true
                    local game = lib("/Script/acr.Default__AcrGameUtilsFunctionLibrary")
                    local ok1, e1 = pcall(function() game:GetPlayerProfile(pc):SetRaceEventDefaultCar(FName(auto_req.menu_car)) end)
                    log("menu car: profile SetRaceEventDefaultCar " .. auto_req.menu_car .. (ok1 and ": done" or (": FAILED " .. tostring(e1))))
                    local garage = nil
                    for _, g in ipairs(FindAllOf("GarageComponent") or {}) do
                        if valid(g) and not full_name(g):find("Default__", 1, true) then garage = g break end
                    end
                    if valid(garage) then
                        local ok2, e2 = pcall(function() garage:SelectCar(FName(auto_req.menu_car)) end)
                        log("menu car: garage SelectCar " .. auto_req.menu_car .. (ok2 and ": done" or (": FAILED " .. tostring(e2))))
                    else
                        log("menu car: no GarageComponent")
                    end
                end
                last_name, stable = name, 0
                return
            end
            if name and name == last_name then stable = stable + 1 else stable = 0 end
            last_name = name
            if name and stable >= AUTO_STABLE then
                triggered = true
                os.remove(dir .. "request.done.txt")   -- Windows does not rename over an existing file
                os.rename(request_path, dir .. "request.done.txt")
                request_path = dir .. "request.done.txt"
                local ok, err = pcall(start)
                if not ok then log("start FAILED " .. tostring(err)) finish("start failed") end
            end
        end)
        return false
    end)
end

RegisterKeyBind(Key.L, { ModifierKey.CONTROL, ModifierKey.SHIFT }, function()
    ExecuteInGameThread(function()
        local ok, err = pcall(start)
        if not ok then log("start FAILED " .. tostring(err)) teardown() busy = false end
    end)
end)

log("loaded: Ctrl+Shift+L in the garage takes the livery pictures (" .. request_path .. ")")
