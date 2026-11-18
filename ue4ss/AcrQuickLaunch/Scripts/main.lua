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

-- --- the request ---

local function read_request()
    local f = io.open(request_path, "r")
    if not f then return nil end
    local req = {}
    for line in f:lines() do
        local k, v = line:match("^%s*([%w_]+)%s*=%s*(.-)%s*$")
        if k then req[k] = v end
    end
    f:close()
    os.remove(request_path) -- used once, whatever happens next
    local created = tonumber(req.created or "")
    if created == nil or os.time() - created > MAX_AGE then
        log("request ignored: too old or without a time (" .. tostring(req.created) .. ")")
        return nil
    end
    if (req.car or "") == "" and (req.stage or "") == "" then
        log("request ignored: no car and no stage")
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
log("request: car=" .. tostring(request.car) .. " stage=" .. tostring(request.stage) ..
    " skip_splash=" .. tostring(skip_splash) .. " quit_on_exit=" .. tostring(quit_on_exit))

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
        if valid(profile) then call("profile SetRaceEventDefaultCar " .. car, function() profile:SetRaceEventDefaultCar(FName(car)) end) end
        if valid(config) then call("ServerSetCar " .. car, function() config:ServerSetCar(FName(car)) end) end
    end
    report_race("after apply")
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
    return fired and os.time() - fired_at <= SWAP_WINDOW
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

local function register_hooks()
    hook("/Script/acr.PlayerRaceConfigurationComponent:ServerSetRaceEventConfigurationId", function()
        if in_window() then log("SelectSingleStage: race event type set") end
    end)
    -- InitTrackSelection: the track picker takes the race's track (your last one) right after InitNewRaceEvent.
    hook("/Script/acr.GarageComponent:SelectTrackVariant", function(_, track)
        if not in_window() then return end
        swap("garage SelectTrackVariant", track, request.stage)
        apply_request("track picker init")
    end)
    hook("/Script/acr.GarageComponent:SelectCar", function(_, car)
        if in_window() then swap("garage SelectCar", car, request.car) end
    end)
    hook("/Script/acr.PlayerRaceConfigurationComponent:ServerSetTrack", function(_, track)
        if in_window() then swap("ServerSetTrack", track, request.stage) end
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
local start_menu = nil   -- address of the menu FSM the quick start left from
local splash_done = not skip_splash
local proceeds = 0       -- "Proceed" sent to the user selection FSM (SkipLegals -> LogoLegals -> SplashScreen)
local waited = 0

local function step()
    if not hooked and valid(FindFirstOf("FSM_MainPCClient_C")) then
        hooked = true
        register_hooks()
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
    fire_if_valid("FSM_MainPCClient_C", "QuickGoToTrack", "main menu reached", function(fsm)
        fired = true
        fired_at = os.time()
        start_menu = fsm:GetAddress()
    end)
end

LoopAsync(250, function()
    if fired then return true end
    waited = waited + 0.25
    if waited > GIVE_UP then
        log("gave up: the main menu wasn't reached in " .. GIVE_UP .. " s")
        return true
    end
    ExecuteInGameThread(function()
        if not fired then
            local ok, err = pcall(step)
            if not ok then log("error: " .. tostring(err)) end
        end
    end)
    return false
end)

-- --- quick launch session only: leaving the stage for the main menu quits the game ---
-- The menu FSM the quick start left from goes away with the menu world; coming back from the stage builds a new one.
-- Once the old one is gone, the next menu FSM in its MainMenu state means the player is back, and the game's own exit
-- runs: MainMenu "ExitGame" -> MainMenuExitGameDialog "Quit" -> QuitGame. A normal game start has no request, so this
-- never runs there.

local quit_phase = -1    -- -1 waiting for the menu the quick start left to go, 0 waiting for the menu again,
                         -- 1 exit dialog asked for, 2 quit sent

local function menus()
    local list = {}
    for _, fsm in ipairs(FindAllOf("FSM_MainPCClient_C") or {}) do
        if valid(fsm) and not fsm:GetFullName():find("Default__", 1, true) then table.insert(list, fsm) end
    end
    return list
end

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

if quit_on_exit then
    LoopAsync(1000, function()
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
    end)
end
