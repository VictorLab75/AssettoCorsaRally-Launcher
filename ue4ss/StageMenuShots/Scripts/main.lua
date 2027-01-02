-- StageMenuShots: takes a stage's menu pictures in the game's Photo Mode, at the exact sizes the menus use.
--
-- The list of pictures (name, size) is in shots.txt and the keys are in config.txt, both next to this mod's Scripts folder.
-- The picture is rendered by the engine's own HighResShot command at the listed size, so it can be larger than your screen.
-- The game writes it to %LOCALAPPDATA%/acr/Saved/Screenshots/Windows. This mod's label and frame are not in the picture.
--
-- Photo Mode's camera is leashed to the car. The game has its own switch for that, the console variable
-- PhotoMode.UnlockFreeCam (0 stock, 1 no leash, 2 no leash and no collision); this mod sends the value of unlock_camera.
--
-- Pitfalls found in the game while making it, keep them in mind when you edit this file:
--   * no RegisterHook on the Photo Mode component and no ForEachUObject: both crashed the game;
--   * the label widget is destroyed when the level changes: its Lua pointer must be dropped without calling it;
--   * one LoopAsync only.

local config = {
    key_next = "F5", key_previous = "F6", key_shoot = "F7", key_save_shot = "F8", key_forget = "DEL",
    key_load = "HOME", key_save = "END",
    unlock_camera = 2,
    show_label = true, show_frame = true,
    frame_thickness = 2.0, frame_color = {R = 1.0, G = 0.85, B = 0.1, A = 0.9},
    label_font_size = 22, label_top = 36.0, status_seconds = 4.0,
}

local spots = {}    -- from shots.txt: {name, w, h, use}

local current = 0   -- index into spots; 0 = none chosen yet
local shots_taken = 0

local function log(message)
    print("[StageMenuShots] " .. message .. "\n")
end

local function valid(object)
    return object and object:IsValid()
end
-- Files live next to the Scripts folder.
local mod_dir = (function()
    local source = debug.getinfo(1, "S").source or ""
    source = source:gsub("^@", "")
    local dir = source:match("^(.*)[/\\][Ss]cripts[/\\][^/\\]+$")
    if dir then return dir .. "/" end
    return "ue4ss/Mods/StageMenuShots/"
end)()
local spots_file = mod_dir .. "spots_saved.txt"
local settings_file = mod_dir .. "photo_settings.txt"

---------------------------------------------------------------------------------------------------------------------------
-- Saved spot poses

local saved_poses = {}   -- spot name -> {x, y, z, pitch, yaw, roll, fov}

local function read_saved_poses()
    local file = io.open(spots_file, "r")
    if not file then return end
    for line in file:lines() do
        if not line:match("^%s*#") and line:match("%S") then
            local fields = {}
            for word in line:gmatch("%S+") do fields[#fields + 1] = word end
            local name = fields[1]
            local numbers = {}
            for i = 2, #fields do numbers[#numbers + 1] = tonumber(fields[i]) end
            if name and #numbers >= 5 then
                saved_poses[name] = {x = numbers[1], y = numbers[2], z = numbers[3], pitch = numbers[4], yaw = numbers[5],
                    roll = numbers[6] or 0.0, fov = numbers[7]}
            end
        end
    end
    file:close()
end

-- Writes every saved camera, not only those of this shots.txt: the file is shared by all the stages shot so far.
-- The text is made before the file is opened, so an error while making it can't leave an emptied file.
local function write_saved_poses()
    local names = {}
    for name in pairs(saved_poses) do names[#names + 1] = name end
    table.sort(names)
    local lines = {
        "# StageMenuShots saved cameras. One line per shot: name x y z pitch yaw roll fov (UE cm, degrees).\n",
        "# Delete a line (or press the forget key on that shot in game) to drop it.\n",
    }
    for _, name in ipairs(names) do
        local p = saved_poses[name]
        lines[#lines + 1] = string.format("%s %.1f %.1f %.1f %.2f %.2f %.2f %s\n", name, p.x, p.y, p.z, p.pitch, p.yaw, p.roll or 0.0,
            p.fov and string.format("%.2f", p.fov) or "-")
    end
    local file, err = io.open(spots_file, "w")
    if not file then return false, tostring(err) end
    file:write(table.concat(lines))
    file:close()
    return true
end

local function read_config()
    local file = io.open(mod_dir .. "config.txt", "r")
    if not file then log("no config.txt: default keys") return end
    for line in file:lines() do
        local key, value = line:match("^%s*([%w_]+)%s*=%s*([%w_%.]+)")
        if key and not line:match("^%s*#") and config[key] ~= nil and type(config[key]) ~= "table" then
            local kind = type(config[key])
            if kind == "number" then config[key] = tonumber(value) or config[key]
            elseif kind == "boolean" then config[key] = (value == "true" or value == "1")
            else config[key] = value end
        end
    end
    file:close()
end

local function trim(text) return (text:gsub("^%s+", ""):gsub("%s+$", "")) end

local function read_shots()
    local file = io.open(mod_dir .. "shots.txt", "r")
    if not file then log("no shots.txt in " .. mod_dir .. ": nothing to shoot") return end
    local number, seen = 0, {}
    for line in file:lines() do
        number = number + 1
        if line:match("%S") and not line:match("^%s*#") then
            local name, w, h, use = line:match("^([^|]+)|%s*(%d+)%s*[xX]%s*(%d+)%s*|?(.*)$")
            name = name and trim(name)
            if not name or not name:match("^[%w_%-]+$") or seen[name:lower()] then
                log(string.format("shots.txt line %d skipped (wanted: name | width x height | note; name = letters, digits, _ or -, used once): %s", number, line))
            else
                seen[name:lower()] = true
                spots[#spots + 1] = {name = name, w = math.floor(tonumber(w)), h = math.floor(tonumber(h)), use = trim(use)}
            end
        end
    end
    file:close()
end

read_config()
read_shots()

-- The saved camera of a shot, or nil.
local function pose_of(index)
    return saved_poses[spots[index].name]
end



---------------------------------------------------------------------------------------------------------------------------
-- Game objects

local function first_live(class_name)
    local objects = FindAllOf(class_name)
    if not objects then return nil end
    for _, object in ipairs(objects) do
        if valid(object) and not object:GetFName():ToString():find("^Default__") then return object end
    end
    return nil
end

local function photo_pawn() return first_live("PhotoCameraPawn") end

local function controller()
    local c = FindFirstOf("PlayerController")
    if valid(c) then return c end
    return nil
end

local function camera_of(pawn)
    local ok, camera = pcall(function() return pawn.CameraComponent end)
    if ok and valid(camera) then return camera end
    return nil
end

-- Camera pose now: location from the pawn, rotation from the camera (includes tilt) or the controller.
local function current_pose()
    local pawn = photo_pawn()
    if not pawn then return nil end
    local loc = pawn:K2_GetActorLocation()
    local camera = camera_of(pawn)
    local rot
    if camera then
        local ok, r = pcall(function() return camera:K2_GetComponentRotation() end)
        if ok then rot = r end
    end
    if not rot then
        local pc = controller()
        rot = pc and pc:GetControlRotation() or pawn:K2_GetActorRotation()
    end
    local fov = nil
    if camera then
        local ok, f = pcall(function() return camera.FieldOfView end)
        if ok and type(f) == "number" then fov = f end
    end
    return {x = loc.X, y = loc.Y, z = loc.Z, pitch = rot.Pitch, yaw = rot.Yaw, roll = rot.Roll, fov = fov}
end

local function pose_text(p)
    if not p then return "no photo camera (open Photo Mode first)" end
    return string.format("x = %.1f, y = %.1f, z = %.1f, pitch = %.2f, yaw = %.2f, roll = %.2f, fov = %s",
        p.x, p.y, p.z, p.pitch, p.yaw, p.roll or 0.0, p.fov and string.format("%.2f", p.fov) or "-")
end

---------------------------------------------------------------------------------------------------------------------------
-- On-screen label (a bare UMG text built at run time; HighResShot does not draw UI, so it never shows in the images)

local label = {widget = nil, text = nil, bars = {}, serial = 0, status = nil, status_until = 0.0, edge_note = nil,
    failed = not (config.show_label or config.show_frame)}

local function build_label()
    local outer = FindFirstOf("GameInstance")
    if not valid(outer) then return false end
    label.serial = label.serial + 1
    local suffix = tostring(label.serial)
    local widget = StaticConstructObject(StaticFindObject("/Script/UMG.UserWidget"), outer, FName("StageMenuShotsLabel" .. suffix))
    local tree = StaticConstructObject(StaticFindObject("/Script/UMG.WidgetTree"), widget, FName("StageMenuShotsTree" .. suffix))
    widget.WidgetTree = tree
    local canvas = StaticConstructObject(StaticFindObject("/Script/UMG.CanvasPanel"), tree, FName("StageMenuShotsCanvas" .. suffix))
    tree.RootWidget = canvas
    local text = StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"), tree, FName("StageMenuShotsText" .. suffix))
    pcall(function() text.Font.Size = config.label_font_size end)
    pcall(function() text:SetShadowOffset({X = 2.0, Y = 2.0}) end)
    pcall(function() text:SetShadowColorAndOpacity({R = 0.0, G = 0.0, B = 0.0, A = 0.9}) end)
    pcall(function() text:SetJustification(1) end)   -- ETextJustify::Center
    text:SetText(FText(""))
    local slot = canvas:AddChildToCanvas(text)
    pcall(function() slot:SetAutoSize(true) end)
    pcall(function() slot:SetAnchors({Minimum = {X = 0.5, Y = 0.0}, Maximum = {X = 0.5, Y = 0.0}}) end)
    pcall(function() slot:SetAlignment({X = 0.5, Y = 0.0}) end)
    pcall(function() slot:SetPosition({X = 0.0, Y = config.label_top}) end)
    label.bars = {}
    if config.show_frame then
        for _, side in ipairs({"Top", "Bottom", "Left", "Right"}) do
            local bar = StaticConstructObject(StaticFindObject("/Script/UMG.Image"), tree, FName("StageMenuShotsFrame" .. side .. suffix))
            pcall(function() bar:SetColorAndOpacity(config.frame_color) end)
            local bar_slot = canvas:AddChildToCanvas(bar)
            label.bars[side] = {image = bar, slot = bar_slot}
        end
    end
    pcall(function() text:SetVisibility(config.show_label and 3 or 1) end)
    widget:AddToViewport(10000)
    label.widget = widget
    label.text = text
    label.world = label.world_now
    log("on-screen label created")
    return true
end

local function label_ready()
    if valid(label.widget) and valid(label.text) then
        local ok, shown = pcall(function() return label.widget:IsInViewport() end)
        if not ok or shown then return true end
    end
    label.widget = nil
    label.text = nil
    local ok, result = pcall(build_label)
    if not ok then
        log("on-screen label failed: " .. tostring(result))
        label.failed = true   -- stop retrying every half second; the log says why
        return false
    end
    return result
end

---------------------------------------------------------------------------------------------------------------------------
-- Capture frame

-- ECameraAspectRatioAxisConstraint: 0 MaintainYFOV, 1 MaintainXFOV, 2 MaintainMajorAxisFOV. UE's default is 1.
local axis_names = {[0] = "keep vertical FOV", [1] = "keep horizontal FOV", [2] = "keep major-axis FOV"}
local logged_axis = nil

local function aspect_axis()
    local axis = 1
    local pc = controller()
    if pc then
        local ok, value = pcall(function() return pc.Player.AspectRatioAxisConstraint end)
        if ok and type(value) == "number" then axis = value end
    end
    local pawn = photo_pawn()
    local camera = pawn and camera_of(pawn)
    if camera then
        local ok, override = pcall(function() return camera.bOverrideAspectRatioAxisConstraint end)
        if ok and override == true then
            local ok_value, value = pcall(function() return camera.AspectRatioAxisConstraint end)
            if ok_value and type(value) == "number" then axis = value end
        end
    end
    return axis
end

-- Half extents of a view of the given aspect ratio, in units of the FOV tangent.
local function view_extents(aspect, axis)
    if axis == 1 or (axis == 2 and aspect >= 1.0) then return 1.0, 1.0 / aspect end
    return aspect, 1.0
end

local function viewport_size()
    local library = StaticFindObject("/Script/UMG.Default__WidgetLayoutLibrary")
    local pc = controller()
    if not valid(library) or not pc then return nil end
    local ok, size = pcall(function() return library:GetViewportSize(pc) end)
    if ok and size and size.X and size.X > 0 and size.Y > 0 then return size.X, size.Y end
    return nil
end

local function place_bar(bar, min_x, min_y, max_x, max_y, left, top, right, bottom, shown)
    pcall(function()
        bar.slot:SetAnchors({Minimum = {X = min_x, Y = min_y}, Maximum = {X = max_x, Y = max_y}})
        bar.slot:SetOffsets({Left = left, Top = top, Right = right, Bottom = bottom})
        bar.image:SetVisibility(shown and 3 or 1)
    end)
end

local function hide_frame()
    for _, bar in pairs(label.bars) do pcall(function() bar.image:SetVisibility(1) end) end
end

local function update_frame()
    label.edge_note = nil
    if not config.show_frame or current == 0 or not label.bars.Top then
        hide_frame()
        return
    end
    local screen_w, screen_h = viewport_size()
    if not screen_w then
        hide_frame()
        return
    end
    local s = spots[current]
    local axis = aspect_axis()
    if axis ~= logged_axis then
        logged_axis = axis
        log(string.format("capture frame: aspect axis %d (%s), viewport %.0fx%.0f", axis, axis_names[axis] or "?", screen_w, screen_h))
    end
    local capture_x, capture_y = view_extents(s.w / s.h, axis)
    local screen_x, screen_y = view_extents(screen_w / screen_h, axis)
    local fx, fy = capture_x / screen_x, capture_y / screen_y
    local x0, x1 = 0.5 - fx / 2.0, 0.5 + fx / 2.0
    local y0, y1 = 0.5 - fy / 2.0, 0.5 + fy / 2.0
    local t = config.frame_thickness
    local cx0, cx1 = math.max(x0, 0.0), math.min(x1, 1.0)
    local cy0, cy1 = math.max(y0, 0.0), math.min(y1, 1.0)
    place_bar(label.bars.Top, cx0, cy0, cx1, cy0, 0.0, 0.0, 0.0, t, y0 >= 0.0)
    place_bar(label.bars.Bottom, cx0, cy1, cx1, cy1, 0.0, -t, 0.0, t, y1 <= 1.0)
    place_bar(label.bars.Left, cx0, cy0, cx0, cy1, 0.0, 0.0, t, 0.0, x0 >= 0.0)
    place_bar(label.bars.Right, cx1, cy0, cx1, cy1, -t, 0.0, t, 0.0, x1 <= 1.0)
    if fy > 1.001 then
        label.edge_note = string.format("capture is %.0f%% taller than the screen: top and bottom are off screen", (fy - 1.0) * 100.0)
    elseif fx > 1.001 then
        label.edge_note = string.format("capture is %.0f%% wider than the screen: left and right are off screen", (fx - 1.0) * 100.0)
    end
end

local function spot_title(index)
    local s = spots[index]
    return string.format("%d/%d   %s   %dx%d   %s%s", index, #spots, s.name, s.w, s.h, s.use, pose_of(index) and "   (camera saved)" or "")
end

-- The label widget is taken off the screen and destroyed when the world changes; any call on the old pointer (even IsValid)
-- crashes. So the world is identified from a fresh PlayerController, and on a change the old label is dropped untouched.
local function world_id()
    local pc = controller()
    if not pc then return nil end
    local ok, name = pcall(function() return pc:GetFullName() end)
    return ok and name or nil
end

local function refresh_label()
    if label.failed then return end
    label.world_now = world_id()
    if label.widget and label.world ~= label.world_now then
        label.widget, label.text, label.bars = nil, nil, {}
        log("world changed: on-screen label dropped (built again in Photo Mode)")
    end
    if not label.world_now then return end
    local in_photo = photo_pawn() ~= nil
    if not in_photo and not valid(label.widget) then return end
    if not label_ready() then return end
    local ok_frame, err_frame = pcall(update_frame)
    if not ok_frame then
        log("capture frame error: " .. tostring(err_frame))
        config.show_frame = false
        hide_frame()
    end
    local lines = {}
    if current > 0 then lines[#lines + 1] = spot_title(current) end
    if label.edge_note then lines[#lines + 1] = label.edge_note end
    if label.status and os.clock() < label.status_until then lines[#lines + 1] = label.status end
    label.text:SetText(FText(table.concat(lines, "\r\n")))
    label.widget:SetVisibility((in_photo and current > 0) and 3 or 1)   -- HitTestInvisible / Collapsed
end

-- A short message shown under the spot name for a few seconds, and logged.
local function status(message, details)
    label.status = message
    label.status_until = os.clock() + config.status_seconds
    log(details and (message .. "; " .. details) or message)
end

---------------------------------------------------------------------------------------------------------------------------
-- Files and calls

local function spot_settings_file(name)
    return mod_dir .. "settings_" .. name .. ".txt"
end

local function file_exists(path)
    local file = io.open(path, "r")
    if file then file:close() return true end
    return false
end

local function find_function(object, name)
    local ok, class = pcall(function() return object:GetClass() end)
    local found = nil
    while ok and class and class:IsValid() and not found do
        pcall(function()
            class:ForEachFunction(function(func)
                if func:GetFName():ToString() == name then found = func return true end
            end)
        end)
        local ok_super, super = pcall(function() return class:GetSuperStruct() end)
        if not ok_super or not super or not super:IsValid() then break end
        class = super
    end
    return found
end

---------------------------------------------------------------------------------------------------------------------------
-- Photo Mode settings through the menu rows
--
-- The menu rows (WB_PhotomodeOptionSetting_C, EntryId PhotoModeAperture ...) hold the real values; the component's
-- PhotoModeOptions struct holds others. So the rows are saved as EntryId, value index and shown text, and loaded by setting
-- the row's value index, the menu's own route.
-- The index functions are looked up on the row and on its ValueProvider at run time (names from acr.exe:
-- GetCurrentValueIndex / SetCurrentValueIndex(InNewValueIndex, bInClampToValidRange)), and their lists are logged once.

local row_class_name = "WB_PhotomodeOptionSetting_C"

local function list_functions(object)
    local names = {}
    local ok, class = pcall(function() return object:GetClass() end)
    while ok and class and class:IsValid() do
        local class_name = class:GetFName():ToString()
        if class_name == "UserWidget" or class_name == "Widget" or class_name == "Object" then break end
        local own = {}
        pcall(function()
            class:ForEachFunction(function(func) own[#own + 1] = func:GetFName():ToString() end)
        end)
        names[#names + 1] = class_name .. ": " .. table.concat(own, ", ")
        local ok_super, super = pcall(function() return class:GetSuperStruct() end)
        if not ok_super or not super or not super:IsValid() then break end
        class = super
    end
    return table.concat(names, " | ")
end

-- Parameters of a function as {name, class} without the return value.
local function params_of(func)
    local params = {}
    func:ForEachProperty(function(prop)
        local name = prop:GetFName():ToString()
        local is_return = name == "ReturnValue"
        pcall(function() is_return = is_return or prop:HasAnyPropertyFlags(0x400) end)
        if not is_return then params[#params + 1] = {name = name, class = prop:GetClass():GetFName():ToString()} end
    end)
    return params
end

-- Calls object:name with the given values by parameter position; bools left out get true, numbers 0.
local function call_function(object, name, values)
    local func = find_function(object, name)
    if not func then return false, "no " .. name end
    local args = {}
    local params = params_of(func)
    for i, p in ipairs(params) do
        local v = values[i]
        if v == nil then v = (p.class == "BoolProperty") and true or 0 end
        args[i] = v
    end
    local ok, result = pcall(function() return object[name](object, table.unpack(args, 1, #params)) end)
    return ok, result
end

local logged_functions = false

-- Only rows of the live Photo Mode page are used (rows of a closed menu can linger until garbage collection), and every
-- sub-object is checked with IsValid before a call: a call on a dead object crashes the game and pcall cannot catch it.
local function live_page()
    for _, page in ipairs(FindAllOf("WB_PhotomodePage_C") or {}) do
        if valid(page) and not page:GetFName():ToString():find("^Default__") then return page end
    end
    return nil
end

local function valid_field(object, field)
    local ok, value = pcall(function() return object[field] end)
    if ok and value and type(value) == "userdata" and value.IsValid and value:IsValid() then return value end
    return nil
end

local function menu_rows()
    local rows = {}
    local page = live_page()
    if not page then return rows end
    local page_path = page:GetFullName():match("^%S+%s+(.+)$") or page:GetFName():ToString()
    local others = 0
    for _, row in ipairs(FindAllOf(row_class_name) or {}) do
        if valid(row) and not row:GetFName():ToString():find("^Default__") then
            local full = row:GetFullName()
            if not full:find(page_path, 1, true) then
                others = others + 1
            else
                local entry = {row = row, id = nil, label = "?", shown = nil, provider = nil}
                pcall(function() entry.id = row.EntryId:ToString() end)
                pcall(function() entry.label = row.SettingText:ToString() end)
                local block = valid_field(row, "SettingValueBlock")
                if block then pcall(function() entry.shown = block:GetText():ToString() end) end
                entry.provider = valid_field(row, "ValueProvider")
                if entry.id and entry.id ~= "None" and block then rows[#rows + 1] = entry end
            end
        end
    end
    if #rows == 0 and others > 0 then
        log(string.format("%d menu rows found, none inside the live page %s", others, page_path))
    end
    if not logged_functions and #rows > 0 then
        logged_functions = true
        log("row functions: " .. list_functions(rows[1].row))
        if rows[1].provider then log("value provider functions: " .. list_functions(rows[1].provider)) end
    end
    return rows
end

local function shown_of(entry)
    if not valid(entry.row) then return nil end
    local block = valid_field(entry.row, "SettingValueBlock")
    if not block then return nil end
    local ok, text = pcall(function() return block:GetText():ToString() end)
    return ok and text or nil
end

-- The row's value index and where it came from, or nil.
local function index_of(entry)
    for _, target in ipairs({entry.row, entry.provider}) do
        if target and valid(target) then
            local ok, result = call_function(target, "GetCurrentValueIndex", {})
            if ok and type(result) == "number" then return math.floor(result) end
        end
    end
    return nil
end

local function set_index(entry, index)
    for _, target in ipairs({entry.row, entry.provider}) do
        if target and valid(target) and find_function(target, "SetCurrentValueIndex") then
            local ok, err = call_function(target, "SetCurrentValueIndex", {index, true})
            if ok then return true end
            log("SetCurrentValueIndex failed on " .. entry.id .. ": " .. tostring(err):match("^[^\n]*"))
        end
    end
    return false
end

local function save_settings_to(path, title)
    local rows = menu_rows()
    if #rows == 0 then return false, "no Photo Mode menu rows: open the Photo Mode menu once, then save again" end
    local lines, shown, no_index = {}, {}, 0
    for _, entry in ipairs(rows) do
        local index = index_of(entry)
        if not index then no_index = no_index + 1 end
        lines[#lines + 1] = string.format("%s\t%s\t%s", entry.id, index and tostring(index) or "-", entry.shown or "")
        shown[#shown + 1] = string.format("%s = %s (%s)", entry.label, entry.shown or "?", index and tostring(index) or "no index")
    end
    local file, err = io.open(path, "w")
    if not file then return false, "could not write " .. path, tostring(err) end
    file:write("# StageMenuShots Photo Mode settings (" .. title .. "). menu row id <TAB> value index <TAB> value as shown.\n")
    for _, line in ipairs(lines) do file:write(line .. "\n") end
    file:close()
    return true, string.format("%d menu rows%s", #lines, no_index > 0 and (", " .. no_index .. " without index (log)") or ""),
        table.concat(shown, "; ")
end

local function load_settings_from(path)
    local file = io.open(path, "r")
    if not file then return false, "no settings file " .. path end
    local saved = {}
    for line in file:lines() do
        local id, index, text = line:match("^([%w_]+)\t([%-%d]+)\t(.*)$")
        if id then
            saved[#saved + 1] = {id = id, index = tonumber(index), shown = text}
        end
    end
    file:close()
    if #saved == 0 then
        return false, "no settings in " .. path
    end
    local rows = menu_rows()
    if #rows == 0 then return false, "no Photo Mode menu rows: open the Photo Mode menu once, then load again" end
    local by_id = {}
    for _, entry in ipairs(rows) do by_id[entry.id] = entry end
    local set, same, missed, changes = 0, 0, {}, {}
    for _, s in ipairs(saved) do
        local entry = by_id[s.id]
        if not entry then
            missed[#missed + 1] = s.id .. " (no row)"
        elseif shown_of(entry) == s.shown then
            same = same + 1
        elseif not s.index then
            missed[#missed + 1] = s.id .. " (saved without index)"
        else
            local before = shown_of(entry)
            if set_index(entry, s.index) then
                local after = shown_of(entry)
                changes[#changes + 1] = string.format("%s %s -> %s", s.id, tostring(before), tostring(after))
                if after == s.shown then set = set + 1
                else missed[#missed + 1] = string.format("%s (wanted %s, shows %s)", s.id, s.shown, tostring(after)) end
            else
                missed[#missed + 1] = s.id .. " (no SetCurrentValueIndex)"
            end
        end
    end
    if #missed > 0 then log("settings not set: " .. table.concat(missed, "; ")) end
    return true, string.format("%d set, %d already right%s", set, same, #missed > 0 and (", " .. #missed .. " missed (log)") or ""),
        table.concat(changes, "; ")
end

local function save_settings()
    local ok, message, details = save_settings_to(settings_file, "general")
    status(ok and ("Photo Mode settings saved (" .. message .. ")") or message, details)
end

local function load_settings()
    if not file_exists(settings_file) then
        status("no photo_settings.txt yet: save with " .. config.key_save .. " first")
        return
    end
    local ok, message, details = load_settings_from(settings_file)
    status(ok and ("Photo Mode settings loaded (" .. message .. ")") or message, details)
end

---------------------------------------------------------------------------------------------------------------------------
-- Spots and shots

local function console(command)
    local system = StaticFindObject("/Script/Engine.Default__KismetSystemLibrary")
    local pc = controller()
    if not valid(system) or not pc then return false end
    return (pcall(function() system:ExecuteConsoleCommand(pc, command, nil) end))
end

local function go_to(index)
    if #spots == 0 then status("shots.txt has no pictures") return end
    local pawn = photo_pawn()
    if not pawn then
        log("no photo camera: open Photo Mode first")
        return
    end
    if config.unlock_camera > 0 then console("PhotoMode.UnlockFreeCam " .. math.floor(config.unlock_camera)) end
    current = index
    local s, p = spots[index], pose_of(index)
    if p then
        local rotation = {Pitch = p.pitch, Yaw = p.yaw, Roll = p.roll or 0.0}
        pawn:K2_SetActorLocationAndRotation({X = p.x, Y = p.y, Z = p.z}, rotation, false, {}, true)
        local pc = controller()
        if pc then pc:SetControlRotation(rotation) end
        if p.fov then
            local camera = camera_of(pawn)
            if camera then pcall(function() camera:SetFieldOfView(p.fov) end) end
        end
    end
    log(string.format("shot %d/%d %s (%dx%d, %s): %s", index, #spots, s.name, s.w, s.h,
        p and "saved camera" or "no saved camera, camera not moved", pose_text(current_pose())))
    -- This shot's own Photo Mode settings, if some were saved.
    local path = spot_settings_file(s.name)
    if file_exists(path) then
        local ok, message, details = load_settings_from(path)
        status(ok and (s.name .. ": its settings loaded (" .. message .. ")") or message, details)
    end
end

-- Never overwrite an earlier picture: NAME.png if free, else NAME_1.png, NAME_2.png ... Names sent this session are
-- remembered too, since a big shot reaches the disk a moment after the command.
local shot_dir = (os.getenv("LOCALAPPDATA") or "") .. "\\acr\\Saved\\Screenshots\\Windows\\"
local names_sent = {}

local function free_shot_name(base)
    local n = 0
    while true do
        local candidate = n == 0 and base or (base .. "_" .. n)
        if not names_sent[candidate:lower()] and not file_exists(shot_dir .. candidate .. ".png") then
            names_sent[candidate:lower()] = true
            return candidate
        end
        n = n + 1
    end
end

local function shoot()
    if current == 0 then
        status("choose a shot first (" .. config.key_next .. ")")
        return
    end
    if not photo_pawn() then
        status("open Photo Mode first")
        return
    end
    local s = spots[current]
    local file_name = free_shot_name(s.name)
    local command = string.format("HighResShot %dx%d filename=%s", s.w, s.h, file_name)
    if not console(command) then
        status("the console command could not be sent")
        return
    end
    shots_taken = shots_taken + 1
    status(string.format("shot %d: %s.png sent", shots_taken, file_name),
        string.format("\"%s\"; camera %s", command, pose_text(current_pose())))
end

-- The camera and the Photo Mode settings, both kept for this shot.
local function save_shot()
    if current == 0 then
        status("choose a shot first (" .. config.key_next .. "), then frame it and save")
        return
    end
    local p = current_pose()
    if not p then
        status("no photo camera: open Photo Mode first")
        return
    end
    local s = spots[current]
    local old = saved_poses[s.name]
    saved_poses[s.name] = p
    local ok, err = write_saved_poses()
    if not ok then
        saved_poses[s.name] = old
        status("could not write spots_saved.txt", err)
        return
    end
    log(string.format("%s camera saved: %s; before: %s", s.name, pose_text(p), old and pose_text(old) or "none"))
    local ok_settings, message, details = save_settings_to(spot_settings_file(s.name), s.name)
    if ok_settings then
        status(s.name .. ": camera and " .. message .. " saved", details)
    else
        status(s.name .. ": camera saved, settings not: " .. message, details)
    end
end

local function forget_shot()
    if current == 0 then return end
    local s = spots[current]
    local old = saved_poses[s.name]
    local settings_path = spot_settings_file(s.name)
    local had_settings = file_exists(settings_path)
    if not old and not had_settings then
        status(s.name .. ": nothing saved")
        return
    end
    saved_poses[s.name] = nil
    local ok, err = write_saved_poses()
    if not ok then
        saved_poses[s.name] = old
        status("could not write spots_saved.txt", err)
        return
    end
    if had_settings then os.remove(settings_path) end
    status(s.name .. ": saved camera and settings removed", old and ("removed " .. pose_text(old)) or nil)
end

---------------------------------------------------------------------------------------------------------------------------
-- Keys

local function on_game_thread(action)
    ExecuteInGameThread(function()
        local ok, err = pcall(action)
        if not ok then log("error: " .. tostring(err)) end
        local ok_label, err_label = pcall(refresh_label)
        if not ok_label then log("label error: " .. tostring(err_label)) end
    end)
end

local function bind(name, action)
    local key = Key[config[name]]
    if not key then
        log(string.format("config.txt: %s = %s is not a key name UE4SS knows, so it is off", name, tostring(config[name])))
        return
    end
    RegisterKeyBind(key, function() on_game_thread(action) end)
end

bind("key_next", function() go_to(current % math.max(#spots, 1) + 1) end)
bind("key_previous", function() go_to((current - 2) % math.max(#spots, 1) + 1) end)
bind("key_shoot", shoot)
bind("key_save_shot", save_shot)
bind("key_forget", forget_shot)
bind("key_load", load_settings)
bind("key_save", save_settings)

-- Keeps the label in step with Photo Mode (shown inside it, hidden outside) and clears old status lines.
LoopAsync(500, function()
    ExecuteInGameThread(function()
        local ok, err = pcall(refresh_label)
        if not ok then log("label error: " .. tostring(err)) end
    end)
    return false
end)

read_saved_poses()
local saved_count = 0
for _ in pairs(saved_poses) do saved_count = saved_count + 1 end
log(string.format("loaded: %d pictures, %d saved cameras; %s/%s choose, %s shoot, %s save shot, %s forget, %s load / %s save settings; files in %s",
    #spots, saved_count, config.key_next, config.key_previous, config.key_shoot, config.key_save_shot, config.key_forget,
    config.key_load, config.key_save, mod_dir))
