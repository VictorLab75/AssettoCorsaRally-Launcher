-- AcrQuickLaunch: starts a single stage straight from game start, with the car and stage picked in the launcher.
--
-- How it works (all of it is the game's own flow, read from its menu state machines):
--   FSM_UserSelection: LogoLegals (logos) -> SplashScreen ("press any key", waits for the user component's
--     OnUserSelectedDelegate) -> Initialization (player profile) -> main menu. The mod fires "Proceed" in the logo
--     state and "UserSelected" in the splash state, which is where the key press leads.
--   FSM_MainPCClient, state MainMenu, trigger "QuickGoToTrack"
--     -> SetQuickStart(true) -> SelectSingleStage (the Single Stage event type) -> SetupSingleEvent
--   FSM_SetupRaceEventClient: InitNewRaceEvent (loads your last Single Stage settings) -> InitTrackSelection
--     (calls GarageComponent.SelectTrackVariant) -> CheckQuickStart: quick start skips the setup screens -> StartEvent.
-- Right after that SelectTrackVariant call the mod sets the requested stage and car the way the game's own pickers do
-- (PlayerRaceConfigurationComponent.ServerSetTrack / ServerSetCar, GarageComponent.SelectTrackVariant / SelectCar,
-- PlayerProfile.SetRaceEventDefaultCar). Weather, time and options stay as in your last Single Stage.
-- (The blueprint OnEnter_<State> functions can't be hooked: the FSM doesn't call them through ProcessEvent.)
-- Race options picked in the launcher (opt=Target|Path|Kind|Value lines) are written on the Single Stage settings
-- component right after InitNewRaceEvent (WeatherOptions, RaceOptions, HardCoreOptions, RacePenaltyOptions, FreePracticeRaceOptions on the free
-- practice settings component: the fields the game's own option screens set), driving aids in place on the player
-- profile (PlayerData.GameOptions.DrivingAids) and through ServerSetDrivingAids (always called: with no aid picked in
-- the launcher the race gets the ones the player set in the game, unchanged); StartEvent then saves them as
-- your Single Stage settings, as the menus would.
-- Tyres: the menu's Start button passes through a TiresAllocation step before StartEvent; quick start skips it, so the
-- car kept the tyres allotted for your last stage (tarmac tyres in Sweden: gravel ones or none on the car). The mod asks
-- for the game's own automatic allotment (RaceEventUtils.AutoSetTiresAllocationForLocalPlayerParticipant) for the new stage.
-- livery= is written as the
-- car's picked livery in the player profile (PlayerData.CarsLivery), as picking it in the garage does.
-- event=<DT_FixedChallenges row> opens one of the game's events instead: MainMenu "Challenges" -> FSM_Challenges in
-- ChallengeSelection -> ChallengesSubsystem.SelectFixedChallenge(id) -> "SelectChallenge" -> the event's own setup
-- screen (FSM_SetupRaceEventClient RaceEventSetup): driving aids set, then its "StartEvent" ("Start Challenge").
-- With quit_on_exit=1, going back to the main menu from the stage closes the game through its own exit dialog
-- (MainMenu "ExitGame" -> "Quit" -> QuitGame). Only in a quick launched session: a normal start has no request.
--
-- The launcher writes %LOCALAPPDATA%\AcrLauncher\quicklaunch.txt (key=value lines: car, stage, created, and
-- skip_splash=0 to keep the logos and splash) just before it starts the game. The mod deletes it on start, so a request
-- is used once; without one the mod does nothing.
-- Every step is logged to UE4SS.log and to %LOCALAPPDATA%\AcrLauncher\quicklaunch.log.

local MAX_AGE = 15 * 60          -- seconds: an older request is ignored (game started much later by hand)
local GIVE_UP = 600              -- seconds from game start without reaching the main menu
local TRANSITION_STATE = 1       -- EFsmTransitionType::State

local dir = (os.getenv("LOCALAPPDATA") or ".") .. "\\AcrLauncher\\"
local request_path = dir .. "quicklaunch.txt"
local log_path = dir .. "quicklaunch.log"
local defaults_path = dir .. "gamedefaults.txt"

local function log(message)
    print("[AcrQuickLaunch] " .. message .. "\n")
    local f = io.open(log_path, "a")
    if f then
        f:write(os.date("%Y-%m-%d %H:%M:%S ") .. message .. "\n")
        f:close()
    end
end

local function valid(object)
    return object ~= nil and object:IsValid()
end

local function name_text(value)
    if value == nil then return "nil" end
    local ok, text = pcall(function() return value:ToString() end)
    if ok then return text end
    return tostring(value)
end

-- --- restart key (every session, quick launched or not) ---
-- The game has no restart input: restart is a pause menu step. The key walks that path the way the menus do:
--   FSM_ResultsClient "Restart" (stage results), FSM_PlayerRaceClient "Restart" (start sequence), or
--   FSM_PlayerDrivingClient "Pause" -> FSM_PlayerPauseClient "Restart" -> RestartDialog "Confirm".
-- restart.txt (written by the launcher) names the keyboard key: key=F5 (a UE4SS Key name), ctrl/shift/alt=1 for a
-- modifier. A wheel or pedal button can't be read here: the launcher reads it and writes restart.flag, which the mod
-- picks up (and deletes) within a quarter of a second.

local restart_cfg_path = dir .. "restart.txt"
local restart_flag_path = dir .. "restart.flag"

local function restart_fsms(class)
    local list = {}
    for _, o in ipairs(FindAllOf(class) or {}) do
        if valid(o) and not o:GetFullName():find("Default__", 1, true) then table.insert(list, o) end
    end
    return list
end

local function restart_accepts(fsm, value)
    local ok, ready = pcall(function() return fsm:IsValidTransition({ Type = 1, Value = FName(value) }) end)
    return ok and ready == true
end

local function restart_fire(class, value)
    for _, fsm in ipairs(restart_fsms(class)) do
        if restart_accepts(fsm, value) then
            local ok, err = pcall(function() fsm:Trigger({ Type = 1, Value = FName(value) }) end)
            log("restart: " .. class .. " " .. value .. (ok and "" or (" FAILED " .. tostring(err))))
            return ok
        end
    end
    return false
end

local restart_phase = nil   -- nil idle, "pause" pause asked, "dialog" restart asked in the pause menu
local restart_since = 0

-- One step of a restart in progress (game thread). Gives up after 6 s.
local function restart_step()
    if restart_phase == nil then return end
    if os.time() - restart_since > 6 then
        log("restart: gave up in phase " .. restart_phase)
        restart_phase = nil
        return
    end
    if restart_phase == "start" then
        if restart_fire("FSM_ResultsClient_C", "Restart") or restart_fire("FSM_PlayerRaceClient_C", "Restart") then
            restart_phase = nil
            return
        end
        if restart_fire("FSM_PlayerDrivingClient_C", "Pause") then restart_phase = "pause" return end
        -- already paused (or the pause menu was open): straight to its Restart
        if restart_fire("FSM_PlayerPauseClient_C", "Restart") then restart_phase = "dialog" return end
        log("restart: nothing to restart right now (not on a stage?)")
        restart_phase = nil
    elseif restart_phase == "pause" then
        if restart_fire("FSM_PlayerPauseClient_C", "Restart") then restart_phase = "dialog" end
    elseif restart_phase == "dialog" then
        -- only the dialog this key opened: MainMenuDialog has a "Confirm" too, but it isn't reached from here
        if restart_fire("FSM_PlayerPauseClient_C", "Confirm") then restart_phase = nil end
    end
end

local function restart_now(why)
    if restart_phase ~= nil then return end
    log("restart asked (" .. why .. ")")
    restart_phase = "start"
    restart_since = os.time()
end

local function read_restart_cfg()
    local cfg = {}
    local f = io.open(restart_cfg_path, "r")
    if not f then return cfg end
    for line in f:lines() do
        local k, v = line:match("^%s*([%w_]+)%s*=%s*(.-)%s*$")
        if k then cfg[k] = v end
    end
    f:close()
    return cfg
end

os.remove(restart_flag_path) -- a press left from an earlier session isn't for this one
local restart_cfg = read_restart_cfg()
if (restart_cfg.key or "") ~= "" then
    local key = Key[restart_cfg.key]
    if key == nil then
        log("restart key " .. restart_cfg.key .. ": not a key name UE4SS knows")
    else
        local mods = {}
        if restart_cfg.ctrl == "1" then table.insert(mods, ModifierKey.CONTROL) end
        if restart_cfg.shift == "1" then table.insert(mods, ModifierKey.SHIFT) end
        if restart_cfg.alt == "1" then table.insert(mods, ModifierKey.ALT) end
        local ok, err = pcall(function()
            local fn = function() ExecuteInGameThread(function() restart_now("key " .. restart_cfg.key) end) end
            if #mods > 0 then RegisterKeyBind(key, mods, fn) else RegisterKeyBind(key, fn) end
        end)
        log("restart key " .. restart_cfg.key .. (ok and ": set" or (": not set " .. tostring(err))))
    end
end

-- The mod's only LoopAsync (two loops in one mod have crashed the game): the restart key for the whole session, and in a
-- quick launched one the two parts set at the end of this file. A part returns true when it is finished.
local launch_part = nil  -- every 0.25 s: the steps up to the stage, then the settings check
local quit_part = nil    -- every second: back in the main menu, the game quits
local ticks = 0

-- Runs one part; what to run next time is returned (nil: it is finished). An error ends that part only.
local function run_part(part, what)
    local ok, done = pcall(part)
    if not ok then log(what .. " stopped: " .. tostring(done)) return nil end
    if done then return nil end
    return part
end

LoopAsync(250, function()
    local f = io.open(restart_flag_path, "r")
    if f then
        f:close()
        os.remove(restart_flag_path)
        ExecuteInGameThread(function() restart_now("launcher button") end)
    end
    if restart_phase ~= nil then
        ExecuteInGameThread(function()
            local ok, err = pcall(restart_step)
            if not ok then log("restart error: " .. tostring(err)) restart_phase = nil end
        end)
    end
    if launch_part then launch_part = run_part(launch_part, "quick launch") end
    ticks = ticks + 1
    if quit_part and ticks % 4 == 0 then quit_part = run_part(quit_part, "quit on exit") end
    return false -- for the whole session
end)

-- --- the request ---

local function read_request()
    local f = io.open(request_path, "r")
    if not f then return nil end
    local req = { options = {}, asks = {}, rstages = {} }
    for line in f:lines() do
        local k, v = line:match("^%s*([%w_]+)%s*=%s*(.-)%s*$")
        if k == "opt" then
            local target, path, kind, value = v:match("^([^|]+)|([^|]+)|([^|]+)|([^|]+)$")
            if target then table.insert(req.options, { target = target, path = path, kind = kind, value = value }) end
        elseif k == "rstage" then
            -- custom rally stage: day|track|service park 0/1|weather (EWeatherType number, "random" or empty)|start seconds or empty
            local day, track, zone, weather, start = v:match("^(%d+)|([^|]+)|([01])|([^|]*)|([^|]*)$")
            if day then
                table.insert(req.rstages, { day = tonumber(day), track = track, zone = zone == "1",
                    weather = weather, start = tonumber(start) })
            end
        elseif k == "ask" then
            local target, path, kind = v:match("^([^|]+)|([^|]+)|([^|]+)$")
            if target then table.insert(req.asks, { target = target, path = path, kind = kind }) end
        elseif k then
            req[k] = v
        end
    end
    f:close()
    os.remove(request_path) -- used once, whatever happens next
    local created = tonumber(req.created or "")
    if created == nil or os.time() - created > MAX_AGE then
        log("request ignored: too old or without a time (" .. tostring(req.created) .. ")")
        return nil
    end
    if (req.car or "") == "" and (req.stage or "") == "" and (req.event or "") == "" and (req.mode or "") == "" then
        log("request ignored: no car, no stage and no event")
        return nil
    end
    return req
end

local request = read_request()
if request == nil then
    return -- normal game start: nothing to do
end
local skip_splash = request.skip_splash ~= "0"
local quit_on_exit = request.quit_on_exit == "1"
local event_id = request.event or ""
local event_mode = event_id ~= ""
-- mode=timeattack / rally (no mode: Single Stage). Rally: rally_preset=<DT_RallyWeekendCalendarPreset row>, and for a
-- calendar of your own the rstage lines (built on that preset after the game loads it).
local mode = request.mode or "single"
if event_mode then mode = "event" end
if mode == "rally" then
    log("request: rally preset=" .. tostring(request.rally_preset) .. " custom stages=" .. #request.rstages .. " car=" .. tostring(request.car))
elseif event_mode then
    log("request: event=" .. event_id .. " skip_splash=" .. tostring(skip_splash) .. " quit_on_exit=" .. tostring(quit_on_exit))
else
    log("request: car=" .. tostring(request.car) .. " stage=" .. tostring(request.stage) .. " livery=" .. tostring(request.livery) ..
        " options=" .. #request.options .. " skip_splash=" .. tostring(skip_splash) .. " quit_on_exit=" .. tostring(quit_on_exit))
end

-- --- game objects ---

local function player_controller()
    local pc = FindFirstOf("PlayerController")
    if valid(pc) then return pc end
    return nil
end

local function lib(path)
    local o = StaticFindObject(path)
    if valid(o) then return o end
    return nil
end

local function call(what, fn)
    local ok, err = pcall(fn)
    if ok then
        log(what .. ": done")
    else
        log(what .. ": FAILED " .. tostring(err))
    end
    return ok
end

local fired = false      -- QuickGoToTrack sent
local applied = false    -- car and stage set

local function report_race(where)
    local pc = player_controller()
    local race = lib("/Script/acr.Default__RaceEventUtilsFunctionLibrary")
    if pc == nil or race == nil then return end
    local ok, err = pcall(function()
        local data = race:GetRaceEventDataComponent(pc)
        if valid(data) then log(where .. ": race track is " .. name_text(data:GetTrackId())) end
    end)
    if not ok then log(where .. ": couldn't read the race track: " .. tostring(err)) end
end

-- --- race options ---

-- Live (not class default) objects of a class.
local function live(class)
    local list = {}
    for _, o in ipairs(FindAllOf(class) or {}) do
        if valid(o) and not o:GetFullName():find("Default__", 1, true) then table.insert(list, o) end
    end
    return list
end

local function split(path)
    local parts = {}
    for part in path:gmatch("[^%.]+") do table.insert(parts, part) end
    return parts
end

-- Writes one option into `root` (a struct: a property of an object, or a table the game handed back).
local function write_option(root, opt)
    local parts = split(opt.path)
    local s = root
    for i = 1, #parts - 1 do s = s[parts[i]] end
    local last = parts[#parts]
    if opt.kind == "Bool" then
        s[last] = opt.value == "1"
    elseif opt.kind == "Enum" or opt.kind == "Percent" then -- Percent: a level from 0 to 1
        s[last] = tonumber(opt.value)
    elseif opt.kind == "Time" then
        s[last].TimeSeconds = tonumber(opt.value) -- FWeatherTime
    elseif opt.kind == "Weather" then
        local preset = s[last]                      -- FWeatherPresetOption
        if opt.value == "random" then
            preset.bRandom = true
        else
            preset.WeatherType = tonumber(opt.value)
            preset.bRandom = false
        end
    end
end

local function read_back(root, opt)
    local ok, v = pcall(function()
        local s = root
        for _, part in ipairs(split(opt.path)) do s = s[part] end
        if opt.kind == "Time" then return s.TimeSeconds end
        if opt.kind == "Weather" then return tostring(s.WeatherType) .. (s.bRandom and " (random)" or "") end
        return s
    end)
    if ok then return tostring(v) end
    return "?"
end

-- Where each race option target lives: the Single Stage settings component, except free drive, which only the free
-- practice settings component has (RaceEventRaceSettingsFreePracticeComponent.FreePracticeRaceOptions).
local OPTION_OWNER = { FreePracticeRaceOptions = "RaceEventRaceSettingsFreePracticeComponent" }
local SINGLE_STAGE = "RaceEventRaceSettingsSingleEventComponent"

-- Every field of DrivingAidsOptions (usmap), copied into a plain Lua table: ServerSetDrivingAids gets a fresh table,
-- never a struct the game handed back by value (UE4SS can leave those pointing at freed call memory).
local function aids_table(a)
    return {
        Transmission = a.Transmission, bABSEnabled = a.bABSEnabled, bTCSEnabled = a.bTCSEnabled,
        bHandbrakeStartingHelp = a.bHandbrakeStartingHelp, bAutomaticClutch = a.bAutomaticClutch,
        CarIgnition = a.CarIgnition, StartSequenceOptions = { StartSequenceType = a.StartSequenceOptions.StartSequenceType },
        bGearDownProtection = a.bGearDownProtection, GearDownProtectionThresholdKmh = a.GearDownProtectionThresholdKmh,
    }
end

local function apply_options(pc, game, config)
    local by_owner, aids = {}, {}
    for _, o in ipairs(request.options) do
        if o.target == "DrivingAids" then
            table.insert(aids, o)
        else
            local owner = OPTION_OWNER[o.target] or SINGLE_STAGE
            by_owner[owner] = by_owner[owner] or {}
            table.insert(by_owner[owner], o)
        end
    end
    for owner, opts in pairs(by_owner) do
        local comps = live(owner)
        log("options: " .. #comps .. " " .. owner .. "(s)")
        for _, comp in ipairs(comps) do
            for _, o in ipairs(opts) do
                local what = o.target .. "." .. o.path .. " = " .. o.value
                local was = read_back(comp[o.target], o)
                local ok, err = pcall(function() write_option(comp[o.target], o) end)
                if ok then log(what .. ": was " .. was .. ", now " .. read_back(comp[o.target], o)) else log(what .. ": FAILED " .. tostring(err)) end
            end
        end
    end
    do
        -- The driving aids the options menu sets live in the player profile (AcrPlayerProfile.PlayerData.GameOptions):
        -- written there in place. The old way (GetPlayerGameOptions -> edit -> SetPlayerGameOptions) went through the
        -- whole GameOptions struct returned by value and sometimes killed the game at this step (2026-11-19).
        local profile = game:GetPlayerProfile(pc)
        if not valid(profile) then
            log("driving aids: no player profile, not set")
            return
        end
        local ok, err = pcall(function()
            local a = profile.PlayerData.GameOptions.DrivingAids
            for _, o in ipairs(aids) do write_option(a, o) end
            for _, o in ipairs(aids) do log("DrivingAids." .. o.path .. " = " .. o.value .. ": now " .. read_back(a, o)) end
            -- the game's menu only allows the automatic clutch with the automatic gearbox
            if #aids > 0 and tonumber(a.Transmission) == 1 and not a.bAutomaticClutch then
                a.bAutomaticClutch = true
                log("DrivingAids.bAutomaticClutch: on, the gearbox is automatic")
            end
            log("driving aids: " .. #aids .. " set from the launcher, the others as set in the game (Transmission " ..
                tostring(a.Transmission) .. ", bAutomaticClutch " .. tostring(a.bAutomaticClutch) .. ")")
        end)
        if not ok then log("driving aids in the profile FAILED: " .. tostring(err)) return end
        if valid(config) then
            call("ServerSetDrivingAids", function()
                config:ServerSetDrivingAids(aids_table(profile.PlayerData.GameOptions.DrivingAids))
            end)
        end
    end
end

-- --- the settings check ---
-- The options are written once, at the track picker's init. Whatever the game does between that and leaving for the stage
-- (its saved Single Stage loading later on a slower PC, the component being made later) would silently undo them, so they
-- are read again every second until the menu is gone, and written again when they differ (3 times at most each). What
-- still isn't in place then is logged as "NOT SET Target.Path", which the launcher shows when the game closes.

local CHECK_FOR = 30     -- seconds after the quick start: the stage load has begun long before
local check_done = false
local check_state = {}   -- option index -> { ok, now, tries }

-- True when the option holds what was asked.
local function holds(root, opt)
    local s = root
    for _, part in ipairs(split(opt.path)) do s = s[part] end
    if opt.kind == "Bool" then return (s and true or false) == (opt.value == "1") end
    if opt.kind == "Enum" then return tonumber(s) == tonumber(opt.value) end
    if opt.kind == "Time" then return math.abs(s.TimeSeconds - tonumber(opt.value)) < 1 end
    if opt.kind == "Percent" then return math.abs(s - tonumber(opt.value)) < 0.005 end
    if opt.kind == "Weather" then
        if opt.value == "random" then return true end -- the game draws one and stores it
        return tonumber(s.WeatherType) == tonumber(opt.value) and not s.bRandom
    end
    return true
end

local function check_finish(why)
    check_done = true
    local count, missing = 0, 0
    for i, o in ipairs(request.options) do
        if o.target ~= "DrivingAids" then
            count = count + 1
            local st = check_state[i]
            -- free drive: only the free practice settings have it, so "off" is already what a Single Stage does
            if not (st and st.ok) and not (OPTION_OWNER[o.target] and o.value == "0") then
                missing = missing + 1
                log("NOT SET " .. o.target .. "." .. o.path .. " asked " .. o.value .. ", is " .. (st and st.now or "not there"))
            end
        end
    end
    log("settings check (" .. why .. "): " .. (count - missing) .. " of " .. count .. " race settings in place")
end

local function check_step(menu_there)
    if not menu_there then check_finish("left for the stage") return end
    for i, o in ipairs(request.options) do
        if o.target ~= "DrivingAids" then
            local st = check_state[i] or { ok = false, now = "not there", tries = 0 }
            check_state[i] = st
            local comps = live(OPTION_OWNER[o.target] or SINGLE_STAGE)
            if #comps == 0 then st.ok = false st.now = "not there" end
            for _, comp in ipairs(comps) do
                local ok, same = pcall(function() return holds(comp[o.target], o) end)
                st.now = read_back(comp[o.target], o)
                st.ok = ok and same == true
                if not st.ok and st.tries < 3 then
                    st.tries = st.tries + 1
                    pcall(function() write_option(comp[o.target], o) end)
                    local ok2, same2 = pcall(function() return holds(comp[o.target], o) end)
                    log("check: " .. o.target .. "." .. o.path .. " was " .. st.now .. ", set again to " .. o.value .. ": now " .. read_back(comp[o.target], o))
                    st.ok = ok2 and same2 == true
                    st.now = read_back(comp[o.target], o)
                end
            end
        end
    end
end

-- The game's defaults of the options the launcher asked about (ask=Target|Path|Kind): the class defaults of the Single
-- Stage settings (RaceOptions, HardCoreOptions, RacePenaltyOptions) and of the driving aids (RaceParticipantDataComponent),
-- written to gamedefaults.txt as Target|Path|Value for the launcher's option pages.
local function write_defaults()
    if #request.asks == 0 then return end
    local roots = {
        settings = StaticFindObject("/Script/acr.Default__RaceEventRaceSettingsSingleEventComponent"),
        aids = StaticFindObject("/Script/acr.Default__RaceParticipantDataComponent"),
    }
    local known = {}
    local f = io.open(defaults_path, "r")
    if f then
        for line in f:lines() do
            local key, value = line:match("^([^|]+|[^|]+)|([^|]+)$")
            if key then known[key] = value end
        end
        f:close()
    end
    local count = 0
    for _, a in ipairs(request.asks) do
        local ok, value = pcall(function()
            local s
            if a.target == "DrivingAids" then
                if not valid(roots.aids) then error("no driving aids defaults") end
                s = roots.aids.DrivingAids
            else
                if not valid(roots.settings) then error("no Single Stage settings defaults") end
                s = roots.settings[a.target]
            end
            for _, part in ipairs(split(a.path)) do s = s[part] end
            if a.kind == "Bool" then return s and "1" or "0" end
            if a.kind == "Enum" then return tostring(math.floor(tonumber(s))) end
            if a.kind == "Time" then return tostring(math.floor(s.TimeSeconds + 0.5)) end
            if a.kind == "Weather" then
                if s.bRandom then return "random" end
                return tostring(math.floor(tonumber(s.WeatherType)))
            end
            error("unknown kind " .. a.kind)
        end)
        if ok and value then
            known[a.target .. "|" .. a.path] = value
            count = count + 1
        else
            log("default " .. a.target .. "." .. a.path .. ": " .. tostring(value))
        end
    end
    local out = io.open(defaults_path, "w")
    if out then
        for key, value in pairs(known) do out:write(key .. "|" .. value .. "\n") end
        out:close()
    end
    log("game defaults: " .. count .. " of " .. #request.asks .. " read")
end

-- The livery the profile holds for a car (PlayerData.CarsLivery: car row -> livery row), nil when it holds none.
local function saved_livery(profile, car)
    local found = nil
    profile.PlayerData.CarsLivery:ForEach(function(key, value)
        if key:get():ToString():lower() == car:lower() then found = value:get():ToString() end
    end)
    return found
end

-- Picks a car's livery where the game keeps the pick, so the car spawns with it.
-- (PlayerCustomizationComponent.ApplyLivery only works on a car open in the garage's customization: here, with the
-- garage skipped, it returned without an error and changed nothing, seen 2026-12-21.)
local function set_livery(profile, car, livery)
    local function there()
        local ok, now = pcall(saved_livery, profile, car)
        return ok and now ~= nil and now:lower() == livery:lower(), ok and tostring(now) or ("unreadable: " .. tostring(now))
    end
    if not valid(profile) then log("livery " .. livery .. ": NOT SET, no player profile") return end
    local _, was = there()
    local ok, err = pcall(function()
        profile.PlayerData.CarsLivery:ForEach(function(key, value)
            if key:get():ToString():lower() == car:lower() then value:set(FName(livery)) end
        end)
    end)
    local done, now = there()
    if not done then -- a car never given a livery yet has no entry
        ok, err = pcall(function() profile.PlayerData.CarsLivery:Add(FName(car), FName(livery)) end)
        done, now = there()
    end
    log("livery of " .. car .. ": was " .. was .. ", now " .. now .. (done and "" or (" - NOT SET, wanted " .. livery ..
        (ok and "" or (": " .. tostring(err))))))
end

-- The tyres for the stage being set up, picked by the game itself: quick start skips the menu's tyre step (see the top).
local tires_done = false -- set again once everything is in place
local function auto_tires(where)
    local pc = player_controller()
    local race = lib("/Script/acr.Default__RaceEventUtilsFunctionLibrary")
    if pc == nil or race == nil then
        log("tyres (" .. where .. "): no player controller or RaceEventUtils, left as they were")
        return false
    end
    local ok = call("tyres (" .. where .. "): AutoSetTiresAllocationForLocalPlayerParticipant", function()
        race:AutoSetTiresAllocationForLocalPlayerParticipant(pc)
    end)
    local read, has = pcall(function() return race:HasTiresAllocatedForLocalPlayerParticipant(pc) end)
    log("tyres (" .. where .. "): allotted = " .. (read and tostring(has) or ("unreadable: " .. tostring(has))))
    return ok
end

-- Sets the requested stage and car on the race being set up.
local function apply_request(where)
    if applied then return end
    applied = true
    local pc = player_controller()
    local game = lib("/Script/acr.Default__AcrGameUtilsFunctionLibrary")
    if pc == nil or game == nil then
        log("apply (" .. where .. "): no player controller or AcrGameUtilsFunctionLibrary, nothing set")
        return
    end
    -- Only setters that store a value. No garage calls here: GarageComponent.SelectCar starts loading a car model in
    -- the menu garage, and with the game already leaving for the stage that crashed it (2026-11-18 test). The garage
    -- gets the requested stage and car by having its own calls' arguments swapped (hooks below).
    local config = game:GetPlayerRaceConfigurationComponent(pc)
    local profile = game:GetPlayerProfile(pc)
    log("apply (" .. where .. "): config=" .. tostring(valid(config)) .. " profile=" .. tostring(valid(profile)))

    local stage = request.stage or ""
    if stage ~= "" and valid(config) then
        call("ServerSetTrack " .. stage, function() config:ServerSetTrack(FName(stage)) end)
    end
    local car = request.car or ""
    if car ~= "" then
        -- before the car: whatever reads the livery when the car is set finds the new one
        if (request.livery or "") ~= "" then set_livery(profile, car, request.livery) end
        if valid(profile) then call("profile SetRaceEventDefaultCar " .. car, function() profile:SetRaceEventDefaultCar(FName(car)) end) end
        if valid(config) then call("ServerSetCar " .. car, function() config:ServerSetCar(FName(car)) end) end
    end
    apply_options(pc, game, config)
    report_race("after apply")
    auto_tires("after apply") -- last: it reads the stage and the weather
end

-- --- hooks on native functions the menu state machines call (these go through ProcessEvent) ---

local function hook(path, fn)
    local ok, err = pcall(function() RegisterHook(path, fn) end)
    if ok then
        log("hook set: " .. path)
    else
        log("hook " .. path .. " not set: " .. tostring(err))
    end
    return ok
end

local function param_name(p)
    local ok, v = pcall(function() return p:get() end)
    if ok then return name_text(v) end
    return "?"
end

local SWAP_WINDOW = 90   -- seconds after QuickGoToTrack in which the game's own track/car calls get the request's ids
local fired_at = 0

local function in_window()
    return fired and not event_mode and os.time() - fired_at <= SWAP_WINDOW
end

-- The game calls `what` with `param` (an FName): during the quick start it gets the requested id instead.
local function swap(what, param, want)
    local was = param_name(param)
    if want == nil or want == "" or was == want then
        log(what .. " " .. was)
        return
    end
    local ok, err = pcall(function() param:set(FName(want)) end)
    log(what .. " " .. was .. (ok and (" -> " .. want) or (": couldn't swap: " .. tostring(err))))
end

-- --- rally weekend: a calendar of your own ---
-- The game loads the rally preset into the rally settings (RaceEventRaceSettingsRallyWeekendComponent.RallyWeekendCalendar)
-- when its rally selection closes (RaceEventUtils.LoadRaceEventRallyWeekendCalendar). A calendar of your own is then
-- built the way the game's calendar editor does it (AddDefaultedRallyWeekendSubEvent, the first one clearing the list),
-- and each stage's day, service park, weather and start time are written on its sub event.

local custom_done = false

-- The stage the rally starts on: the custom calendar's first (nil: the game's own).
local function rally_track()
    local first = request.rstages[1]
    if first then return first.track end
    return nil
end

local function log_calendar(where)
    local ok, err = pcall(function()
        for _, comp in ipairs(live("RaceEventRaceSettingsRallyWeekendComponent")) do
            local cal = comp.RallyWeekendCalendar
            local subs = cal.RallyWeekendSubEvents
            log(where .. ": calendar " .. name_text(cal.CalendarPresetId) .. " custom=" .. tostring(cal.bIsCustomPreset) ..
                ", " .. subs:GetArrayNum() .. " stage(s)")
            subs:ForEach(function(i, e)
                local sub = e:get()
                log(string.format("  %d: day %s %s zone %s weather %s start %s", i, tostring(sub.Day), name_text(sub.TrackId),
                    name_text(sub.PreRaceZoneConfigurationId), tostring(sub.WeatherOptions.Preset.WeatherType),
                    tostring(sub.WeatherOptions.StartingTime.TimeSeconds)))
            end)
        end
    end)
    if not ok then log(where .. ": couldn't read the calendar: " .. tostring(err)) end
end

local function build_custom_calendar(where)
    if custom_done or #request.rstages == 0 then return end
    custom_done = true
    local pc = player_controller()
    local race = lib("/Script/acr.Default__RaceEventUtilsFunctionLibrary")
    if pc == nil or race == nil then
        log("custom rally (" .. where .. "): no player controller or RaceEventUtils")
        return
    end
    log_calendar("custom rally: before")
    local prev_day = nil
    for i, st in ipairs(request.rstages) do
        local new_day = i > 1 and st.day ~= prev_day
        call(string.format("AddDefaultedRallyWeekendSubEvent %d %s day %d", i - 1, st.track, st.day), function()
            race:AddDefaultedRallyWeekendSubEvent(pc, FName(st.track), i == 1, not st.zone, i - 1, new_day)
        end)
        prev_day = st.day
    end
    for _, comp in ipairs(live("RaceEventRaceSettingsRallyWeekendComponent")) do
        local ok, err = pcall(function()
            local cal = comp.RallyWeekendCalendar
            local subs = cal.RallyWeekendSubEvents
            if subs:GetArrayNum() ~= #request.rstages then
                error("the calendar has " .. subs:GetArrayNum() .. " stages, " .. #request.rstages .. " asked")
            end
            subs:ForEach(function(i, e)
                local sub = e:get()
                local st = request.rstages[i]
                sub.Day = st.day - 1
                sub.PreRaceZoneConfigurationId = FName(st.zone and "ServiceParkDefault" or "NoZone")
                if st.weather == "random" then
                    sub.WeatherOptions.Preset.bRandom = true
                elseif st.weather ~= "" then
                    sub.WeatherOptions.Preset.WeatherType = tonumber(st.weather)
                    sub.WeatherOptions.Preset.bRandom = false
                    sub.WeatherOptions.TargetPreset.WeatherType = tonumber(st.weather)
                    sub.WeatherOptions.TargetPreset.bRandom = false
                end
                if st.start then sub.WeatherOptions.StartingTime.TimeSeconds = st.start end
            end)
            cal.bIsCustomPreset = true
            if (request.rally_name or "") ~= "" then pcall(function() cal.CustomPresetName = request.rally_name end) end
        end)
        log("custom rally: stages written" .. (ok and "" or (" FAILED " .. tostring(err))))
    end
    log_calendar("custom rally: after")
end

local function register_hooks()
    -- rally weekend: the preset its selection loads (your last one) becomes the one asked for
    hook("/Script/acr.PlayerRallyWeekendPresetSelectionComponent:SelectRallyWeekendCalendarPreset", function(_, preset)
        if in_window() and mode == "rally" then swap("rally SelectRallyWeekendCalendarPreset", preset, request.rally_preset) end
    end)
    local ok_post, err_post = pcall(function()
        RegisterHook("/Script/acr.RaceEventUtilsFunctionLibrary:LoadRaceEventRallyWeekendCalendar", function() end, function()
            if fired and mode == "rally" then build_custom_calendar("calendar loaded") end
        end)
    end)
    log("hook LoadRaceEventRallyWeekendCalendar (after): " .. (ok_post and "set" or ("not set " .. tostring(err_post))))
    hook("/Script/acr.PlayerRaceConfigurationComponent:ServerSetRaceEventConfigurationId", function()
        if in_window() then log("SelectSingleStage: race event type set") end
        if event_mode and fired then log("event: race event configuration set") end
    end)
    -- InitTrackSelection: the track picker takes the race's track (your last one) right after InitNewRaceEvent.
    hook("/Script/acr.GarageComponent:SelectTrackVariant", function(_, track)
        if not in_window() then return end
        if mode == "rally" then
            build_custom_calendar("track picker init") -- when the calendar-loaded hook didn't run
            swap("garage SelectTrackVariant (rally)", track, rally_track())
        else
            swap("garage SelectTrackVariant", track, request.stage)
        end
        apply_request("track picker init")
    end)
    hook("/Script/acr.GarageComponent:SelectCar", function(_, car)
        if in_window() then swap("garage SelectCar", car, request.car) end
    end)
    hook("/Script/acr.PlayerRaceConfigurationComponent:ServerSetTrack", function(_, track)
        if in_window() then swap("ServerSetTrack", track, mode == "rally" and rally_track() or request.stage) end
    end)
    hook("/Script/acr.PlayerRaceConfigurationComponent:ServerSetCar", function(_, car)
        if in_window() then swap("ServerSetCar", car, request.car) end
    end)
end

-- --- the steps, polled until each is possible ---

local function transition(value)
    return { Type = TRANSITION_STATE, Value = FName(value) }
end

-- True when `fsm` accepts the transition right now (its current state has that trigger).
local function accepts(fsm, value)
    local ok, ready = pcall(function() return fsm:IsValidTransition(transition(value)) end)
    if not ok then
        log("IsValidTransition " .. value .. " failed: " .. tostring(ready))
        return false
    end
    return ready == true
end

-- Fires `value` on the first FSM of `class` that accepts it right now. True when fired.
-- `before(fsm)` runs just before the trigger (the FSM may move on inside the Trigger call itself).
local function fire_if_valid(class, value, what, before)
    local fsm = FindFirstOf(class)
    if not valid(fsm) or not accepts(fsm, value) then return false end
    if before then before(fsm) end
    call(what .. ": Trigger " .. value, function() fsm:Trigger(transition(value)) end)
    return true
end

local hooked = false
local rally_sub = false  -- rally: the rally sub-selection was opened
local event_done = false -- event mode: the event was started (or that failed / timed out)
local event_picked_at = nil -- event mode: when the event was picked on the list
local setup_seen_at = nil   -- event mode: when its setup screen (RaceEventSetup) was first seen
local start_menu = nil   -- address of the menu FSM the quick start left from
local splash_done = not skip_splash
local proceeds = 0       -- "Proceed" sent to the user selection FSM (SkipLegals -> LogoLegals -> SplashScreen)
local waited = 0

local function step()
    if not hooked and valid(FindFirstOf("FSM_MainPCClient_C")) then
        hooked = true
        register_hooks()
        local ok, err = pcall(write_defaults)
        if not ok then log("game defaults: " .. tostring(err)) end
        log("menu state machine found, waiting for the main menu")
    end
    if not splash_done then
        -- logos: LogoLegals leaves on "Proceed" (SkipLegals has one too, leading to LogoLegals: hence up to 3 tries)
        if proceeds < 3 and fire_if_valid("FSM_UserSelection_C", "Proceed", "logos") then
            proceeds = proceeds + 1
        end
        if fire_if_valid("FSM_UserSelection_C", "UserSelected", "splash screen") then
            splash_done = true
        end
    end
    if event_mode then
        if not fired then
            fire_if_valid("FSM_MainPCClient_C", "Challenges", "main menu reached, opening the events", function(fsm)
                fired = true
                fired_at = os.time()
                start_menu = fsm:GetAddress()
            end)
            return
        end
        if event_picked_at then
            -- The event's setup screen (FSM_SetupRaceEventClient in RaceEventSetup) is what "Start Challenge" leaves
            -- with the "StartEvent" trigger: set the driving aids picked in the launcher, then press it.
            local setup = nil
            for _, f in ipairs(live("FSM_SetupRaceEventClient_C")) do
                if accepts(f, "StartEvent") then setup = f end
            end
            if setup then
                if not setup_seen_at then
                    setup_seen_at = os.time()
                    log("event: setup screen reached")
                    local pc = player_controller()
                    local game = lib("/Script/acr.Default__AcrGameUtilsFunctionLibrary")
                    if pc and game then apply_options(pc, game, game:GetPlayerRaceConfigurationComponent(pc)) end
                elseif os.time() - setup_seen_at >= 2 then -- let the screen finish opening
                    call("event: Trigger StartEvent (Start Challenge)", function() setup:Trigger(transition("StartEvent")) end)
                    event_done = true
                end
            elseif os.time() - event_picked_at > 120 then
                log("event: its setup screen didn't open in 120 s (a race to resume?), left to you")
                event_done = true
            end
            return
        end
        -- The events open on their list (ChallengeSelection): pick ours the way the list does, then go on.
        local fsm = FindFirstOf("FSM_Challenges_C")
        if valid(fsm) and accepts(fsm, "SelectChallenge") then
            local sub = FindFirstOf("ChallengesSubsystem")
            if not valid(sub) then
                log("event: no ChallengesSubsystem")
                event_done = true
                return
            end
            call("event SelectFixedChallenge " .. event_id, function() sub:SelectFixedChallenge(FName(event_id)) end)
            pcall(function() log("event: selected " .. name_text(sub:GetSelectedChallengeId().Row)) end)
            call("events: Trigger SelectChallenge", function() fsm:Trigger(transition("SelectChallenge")) end)
            event_picked_at = os.time()
        elseif os.time() - fired_at > 60 then
            log("event: the events list didn't open in 60 s")
            event_done = true
        end
        return
    end
    local function quick_on(fsm)
        local ok = pcall(function() fsm:SetQuickStart(true) end)
        if not ok then ok = pcall(function() fsm.QuickStart = true end) end
        log("SetQuickStart(true): " .. (ok and "done" or "FAILED"))
    end
    local function mark(fsm)
        fired = true
        fired_at = os.time()
        start_menu = fsm:GetAddress()
    end
    if mode == "timeattack" then
        -- MainMenu SetupTimeAttack -> SelectTimeAttack -> the race setup, which quick start skips as for a Single Stage
        fire_if_valid("FSM_MainPCClient_C", "SetupTimeAttack", "main menu reached, time attack", function(fsm)
            quick_on(fsm)
            mark(fsm)
        end)
        return
    end
    if mode == "rally" then
        -- MainMenu SetupSingleEvent -> RallySubSelection "SelectRallyWeekend" -> the rally weekend setup
        if not rally_sub then
            if fire_if_valid("FSM_MainPCClient_C", "SetupSingleEvent", "main menu reached, rally", quick_on) then rally_sub = true end
            return
        end
        fire_if_valid("FSM_MainPCClient_C", "SelectRallyWeekend", "rally weekend", function(fsm)
            quick_on(fsm)
            mark(fsm)
        end)
        return
    end
    fire_if_valid("FSM_MainPCClient_C", "QuickGoToTrack", "main menu reached", mark)
end

local function menus()
    local list = {}
    for _, fsm in ipairs(FindAllOf("FSM_MainPCClient_C") or {}) do
        if valid(fsm) and not fsm:GetFullName():find("Default__", 1, true) then table.insert(list, fsm) end
    end
    return list
end

-- Single Stage with options: the check above goes on after the quick start (event mode sets its own weather).
local function checking()
    return fired and mode == "single" and #request.options > 0 and not check_done
end

local function launch_tick()
    if fired and (not event_mode or event_done) and not checking() then return true end
    waited = waited + 0.25
    if checking() then
        if waited % 1 ~= 0 then return false end
        ExecuteInGameThread(function()
            if check_done or not applied then
                if not check_done and os.time() - fired_at > CHECK_FOR then check_finish("the track picker never opened") end
                return
            end
            local ok, err = pcall(function()
                local there = false
                for _, fsm in ipairs(menus()) do
                    if fsm:GetAddress() == start_menu then there = true end
                end
                if there and os.time() - fired_at > CHECK_FOR then check_finish("30 s") else check_step(there) end
                if there and not tires_done then
                    tires_done = true
                    auto_tires("stage and car in place")
                end
            end)
            if not ok then
                log("settings check error: " .. tostring(err))
                check_done = true
            end
        end)
        return false
    end
    if waited > GIVE_UP then
        log("gave up: the main menu wasn't reached in " .. GIVE_UP .. " s")
        return true
    end
    ExecuteInGameThread(function()
        if not fired or (event_mode and not event_done) then
            local ok, err = pcall(step)
            if not ok then log("error: " .. tostring(err)) end
        end
    end)
    return false
end

-- --- quick launch session only: leaving the stage for the main menu quits the game ---
-- The menu FSM the quick start left from goes away with the menu world; coming back from the stage builds a new one.
-- Once the old one is gone, the next menu FSM in its MainMenu state means the player is back, and the game's own exit
-- runs: MainMenu "ExitGame" -> MainMenuExitGameDialog "Quit" -> QuitGame. A normal game start has no request, so this
-- never runs there.

local quit_phase = -1    -- -1 waiting for the menu the quick start left to go, 0 waiting for the menu again,
                         -- 1 exit dialog asked for, 2 quit sent

local function quit_step()
    local list = menus()
    if quit_phase == -1 then
        for _, fsm in ipairs(list) do
            if fsm:GetAddress() == start_menu then return end
        end
        quit_phase = 0
        log("left the menu for the stage; the game quits when you go back to the main menu")
        return
    end
    local fsm = list[1]
    if fsm == nil then return end
    if quit_phase == 0 and accepts(fsm, "ExitGame") then
        log("back in the main menu after the stage: quitting the game (quick launch session)")
        quit_phase = 1
        call("Trigger ExitGame", function() fsm:Trigger(transition("ExitGame")) end)
    elseif quit_phase == 1 and accepts(fsm, "Quit") then
        quit_phase = 2
        call("exit dialog: Trigger Quit", function() fsm:Trigger(transition("Quit")) end)
    end
end

local function quit_tick()
    if quit_phase == 2 then return true end
    if not fired then
        return waited > GIVE_UP -- the quick start never happened: nothing to quit from
    end
    ExecuteInGameThread(function()
        if quit_phase < 2 then
            local ok, err = pcall(quit_step)
            if not ok then log("quit error: " .. tostring(err)) end
        end
    end)
    return false
end

-- Everything above is ready: the loop takes both parts from here on.
if quit_on_exit then quit_part = quit_tick end
launch_part = launch_tick
