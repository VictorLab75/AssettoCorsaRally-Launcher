-- AcrStickerProbe v2 (2026-12-06): shows how the game builds the runtime stickers (race plates, location logo, crew names)
-- of every car in the scene, to find why the converted Focus WRC '01 shows none (SDK known gap G29).
-- Read only: polls the reflected state of LiveryCustomizationComponent, CarStickersComponent and StickerProjector
-- (names from the build 26756580 usmap) and writes it on screen (top left) and to the log once per change.
-- On screen, per car (the BC_* actor that owns the component):
--   livery row / customization asset, projector actor class, active projector sets
--   livery contexts: default livery texture -> render target, vehicle pieces, size
--   stickers component: atlases (texture, size, regions), sticker set rows, track location row
--   projectors: region id, size, region found (StickersRegion), UV bounds
-- Log: ue4ss/Mods/AcrStickerProbe/sticker-log.txt (full text of each new state).
-- Keys: none. No hooks, no ForEachUObject: polling only (LoopAsync + FindAllOf), like the other Acr probes.

local MOD = "AcrStickerProbe"
local LOG_FILE = "ue4ss/Mods/AcrStickerProbe/sticker-log.txt"
local config = {
  font_size = 11,
  anchor_x = 0.0, anchor_y = 0.0,
  pos_x = 24.0, pos_y = 120.0,
  refresh_ms = 1000,
  max_lines = 70,
}

local function log(s) print("[" .. MOD .. "] " .. s .. "\n") end

local function fullName(o)
  local s = ""
  pcall(function() s = o:GetFullName() end)
  if type(s) ~= "string" then s = tostring(s) end
  return s
end

local function valid(o)
  local ok, v = pcall(function() return o ~= nil and o:IsValid() end)
  return ok and v
end

local function live(o)
  return valid(o) and not fullName(o):find("Default__", 1, true)
end

local function short(o)
  if not valid(o) then return "none" end
  local s = fullName(o)
  s = s:gsub("^%S+%s+", "")            -- drop the class part
  return s:match("([^%.:/]+)$") or s
end

local function str(v)
  local s = nil
  pcall(function() s = v:ToString() end)
  if type(s) ~= "string" then pcall(function() s = tostring(v) end) end
  return s or "?"
end

local function num(v) if type(v) == "number" then return v end return nil end

local function fmt(v, f) if v == nil then return "?" end return string.format(f, v) end

local function arrayEach(arr, fn)
  local n = 0
  pcall(function()
    arr:ForEach(function(i, e)
      n = n + 1
      local v = e
      pcall(function() v = e:get() end)
      fn(n, v)
    end)
  end)
  return n
end

local function ownerOf(c)
  local o = nil
  pcall(function() o = c:GetOwner() end)
  if not valid(o) then pcall(function() o = c:GetOuter() end) end
  return o
end

local function vec2(v)
  local x, y = nil, nil
  pcall(function() x = num(v.X); y = num(v.Y) end)
  return fmt(x, "%.0f") .. "x" .. fmt(y, "%.0f")
end

local function dbref(r)
  local t, w = "?", "?"
  pcall(function() t = str(r.Table) end)
  pcall(function() w = str(r.Row) end)
  return t .. "/" .. w
end

-- one block of text per car ------------------------------------------------------------------------------------------------------
local function liveryBlock(c, L)
  table.insert(L, "Car " .. short(ownerOf(c)))
  pcall(function() table.insert(L, "  livery " .. short(c.CurrentLivery) .. "   asset " .. short(c.CurrentCustomizationAsset)) end)
  pcall(function() table.insert(L, "  selected " .. short(c.SelectedLivery)) end)
  pcall(function() table.insert(L, "  projectors actor " .. short(c.StickersProjectorsActor)) end)
  pcall(function()
    local sets = {}
    c.ActiveProjectorsSets:ForEach(function(e) local v = e; pcall(function() v = e:get() end); table.insert(sets, str(v)) end)
    table.insert(L, "  active sets: " .. (#sets > 0 and table.concat(sets, ", ") or "none"))
  end)
  pcall(function() table.insert(L, "  livery size " .. vec2(c.LiverySize) .. "  px->world " .. fmt(num(c.PixelToWorldFactor), "%.3f")) end)
  local nCtx = 0
  pcall(function()
    nCtx = arrayEach(c.LiveryContexts, function(i, ctx)
      local line = string.format("  ctx%d %s -> %s", i, short(ctx.DefaultLiveryTexture), short(ctx.RenderTarget))
      local pieces = 0
      pcall(function() pieces = arrayEach(ctx.VehiclePiecesData, function() end) end)
      local exp = "?"
      pcall(function() exp = tostring(ctx.bRequireLiveryTextureExpansion) end)
      table.insert(L, line .. string.format("  pieces %d  expand %s  compressed %s", pieces, exp, short(ctx.CompressedRenderTarget)))
    end)
  end)
  table.insert(L, "  livery contexts: " .. nCtx)
  pcall(function()
    local n = arrayEach(c.LiveryVehiclePiecesData, function() end)
    table.insert(L, "  vehicle pieces data: " .. n)
  end)
  local s = nil
  pcall(function() s = c.StickersComponent end)
  if valid(s) then
    table.insert(L, "  stickers " .. short(s))
    pcall(function() table.insert(L, "    track location " .. dbref(s.TrackLocationRef) .. "   crew " .. dbref(s.CrewCountryStickersRef)) end)
    pcall(function()
      local rows = {}
      arrayEach(s.StickerSetDBRef.Values, function(i, r) table.insert(rows, dbref(r)) end)
      table.insert(L, "    sticker set: " .. (#rows > 0 and table.concat(rows, ", ") or "empty"))
    end)
    pcall(function()
      local n = arrayEach(s.StickersAtlases, function(i, a)
        local regions = 0
        pcall(function() regions = arrayEach(a.Regions, function() end) end)
        table.insert(L, string.format("    atlas %s  tex %s  size %s  regions %d", str(a.ID), short(a.Texture), vec2(a.Size), regions))
      end)
      table.insert(L, "    atlases: " .. n)
    end)
  else
    table.insert(L, "  stickers component: none")
  end
end

local function projectorLines(L)
  local byOwner = {}
  for _, p in ipairs(FindAllOf("StickerProjector") or {}) do
    if live(p) then
      local o = short(ownerOf(p))
      byOwner[o] = byOwner[o] or {}
      local reg = "?"
      pcall(function() reg = str(p.StickerRegionId) end)
      local found = "no"
      pcall(function() if valid(p.StickersRegion) then found = short(p.StickersRegion) end end)
      local size, uv = "?", "?"
      pcall(function() size = vec2(p.StickerSize) end)
      pcall(function() uv = vec2(p.UVBounds) end)
      local w, h = nil, nil
      pcall(function() w = num(p.Width); h = num(p.Height) end)
      table.insert(byOwner[o], string.format("    %-26s %-26s box %sx%s  region %s  size %s  uv %s", short(p), reg,
        fmt(w, "%.0f"), fmt(h, "%.0f"), found, size, uv))
    end
  end
  for o, lines in pairs(byOwner) do
    table.insert(L, "Projectors of " .. o .. " (" .. #lines .. ")")
    for _, l in ipairs(lines) do table.insert(L, l) end
  end
end

-- v2 (2026-12-06): which livery the game knows and the player has saved per car. The Focus never got a livery
-- (CurrentLivery / SelectedLivery none) while its only DT_Liveries row was FordFocusWRC01_00; stock default rows are
-- named like the car row. Lists AcrPlayerProfile.PlayerData.CarsLivery and LiveryCustomizationSubsystem.CarLiveriesMap
-- for the cars that match WATCH.
local WATCH = {"Focus", "Peugeot206", "CitroenXsara", "AudiQuattro"}

local function watched(name)
  for _, w in ipairs(WATCH) do if name:find(w, 1, true) then return true end end
  return false
end

local function mapEach(map, fn)
  pcall(function()
    map:ForEach(function(k, v)
      local kk, vv = k, v
      pcall(function() kk = k:get() end)
      pcall(function() vv = v:get() end)
      fn(kk, vv)
    end)
  end)
end

local function registryLines(L)
  local prof = nil
  pcall(function() prof = FindFirstOf("AcrPlayerProfile") end)
  if live(prof) then
    local saved = {}
    pcall(function()
      mapEach(prof.PlayerData.CarsLivery, function(k, v)
        local car = str(k)
        if watched(car) then table.insert(saved, car .. "=" .. str(v)) end
      end)
    end)
    table.sort(saved)
    table.insert(L, "Saved livery per car: " .. (#saved > 0 and table.concat(saved, ", ") or "none for the watched cars"))
  else
    table.insert(L, "Saved livery per car: no AcrPlayerProfile")
  end
  local sub = nil
  pcall(function() sub = FindFirstOf("LiveryCustomizationSubsystem") end)
  if live(sub) then
    local cars = {}
    pcall(function()
      mapEach(sub.CarLiveriesMap, function(k, v)
        local car = str(k)
        if watched(car) then
          local ids = {}
          pcall(function() mapEach(v.Liveries, function(lk, lv) table.insert(ids, str(lk) .. ":" .. short(lv)) end) end)
          table.sort(ids)
          table.insert(cars, "  " .. car .. " -> " .. (#ids > 0 and table.concat(ids, ", ") or "no liveries"))
        end
      end)
    end)
    table.sort(cars)
    table.insert(L, "Livery subsystem map (" .. #cars .. " watched cars):")
    for _, c in ipairs(cars) do table.insert(L, c) end
  else
    table.insert(L, "Livery subsystem: not found")
  end
end

local function snapshot()
  local L = {}
  local okr, er = pcall(registryLines, L)
  if not okr then table.insert(L, "registry read error " .. tostring(er)) end
  local n = 0
  for _, c in ipairs(FindAllOf("LiveryCustomizationComponent") or {}) do
    if live(c) then
      n = n + 1
      local ok, e = pcall(liveryBlock, c, L)
      if not ok then table.insert(L, "  read error " .. tostring(e)) end
    end
  end
  if n == 0 then table.insert(L, "No LiveryCustomizationComponent in the scene") end
  local ok, e = pcall(projectorLines, L)
  if not ok then table.insert(L, "projectors read error " .. tostring(e)) end
  return L
end

-- on-screen readout (same bare UMG text as AcrDamageProbe) ---------------------------------------------------------------------
local label = { widget = nil, text = nil, serial = 0, failed = false }

local function buildLabel()
  local outer = FindFirstOf("GameInstance")
  if not outer or not outer:IsValid() then return false end
  label.serial = label.serial + 1
  local sfx = tostring(label.serial)
  local widget = StaticConstructObject(StaticFindObject("/Script/UMG.UserWidget"), outer, FName("AcrStickerLabel" .. sfx))
  local tree = StaticConstructObject(StaticFindObject("/Script/UMG.WidgetTree"), widget, FName("AcrStickerTree" .. sfx))
  widget.WidgetTree = tree
  local canvas = StaticConstructObject(StaticFindObject("/Script/UMG.CanvasPanel"), tree, FName("AcrStickerCanvas" .. sfx))
  tree.RootWidget = canvas
  local text = StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"), tree, FName("AcrStickerText" .. sfx))
  pcall(function() text.Font.Size = config.font_size end)
  pcall(function() text:SetShadowOffset({ X = 2.0, Y = 2.0 }) end)
  pcall(function() text:SetShadowColorAndOpacity({ R = 0.0, G = 0.0, B = 0.0, A = 0.9 }) end)
  text:SetText(FText(""))
  local slot = canvas:AddChildToCanvas(text)
  pcall(function() slot:SetAutoSize(true) end)
  pcall(function() slot:SetAnchors({ Minimum = { X = config.anchor_x, Y = config.anchor_y }, Maximum = { X = config.anchor_x, Y = config.anchor_y } }) end)
  pcall(function() slot:SetAlignment({ X = config.anchor_x, Y = config.anchor_y }) end)
  pcall(function() slot:SetPosition({ X = config.pos_x, Y = config.pos_y }) end)
  pcall(function() text:SetVisibility(3) end)
  widget:AddToViewport(10000)
  label.widget, label.text = widget, text
  return true
end

local function labelReady()
  if label.failed then return false end
  if label.widget and label.text then
    local ok, shown = pcall(function() return label.widget:IsValid() and label.text:IsValid() and label.widget:IsInViewport() end)
    if ok and shown then return true end
  end
  label.widget, label.text = nil, nil
  local ok, r = pcall(buildLabel)
  if not ok then log("on-screen label failed: " .. tostring(r)); label.failed = true; return false end
  return r
end

local last = ""

local function fileWrite(text)
  local f = io.open(LOG_FILE, "a")
  if f then
    f:write("==== " .. os.date("%Y-%m-%d %H:%M:%S") .. "\n" .. text .. "\n")
    f:close()
  end
end

local function tick()
  local L = snapshot()
  local text = table.concat(L, "\n")
  if text ~= last then
    last = text
    fileWrite(text)
    log("state changed (" .. #L .. " lines)")
  end
  if labelReady() then
    local shown = {}
    for i = 1, math.min(#L, config.max_lines) do shown[i] = L[i] end
    if #L > config.max_lines then table.insert(shown, "... " .. (#L - config.max_lines) .. " more lines in the log") end
    pcall(function() label.text:SetText(FText("Sticker probe\r\n" .. table.concat(shown, "\r\n"))) end)
  end
end

LoopAsync(config.refresh_ms, function()
  ExecuteInGameThread(function()
    local ok, e = pcall(tick)
    if not ok then log("tick error " .. tostring(e)) end
  end)
  return false
end)

log("loaded: sticker readout top left, full state in " .. LOG_FILE)
