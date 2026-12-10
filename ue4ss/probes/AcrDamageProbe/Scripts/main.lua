-- AcrDamageProbe (2026-12-05): shows the player car's damage state on screen and logs every hit, to test what can damage
-- the car on stock and modded stages (SDK, Spawn, respawn and collision > What can damage the car).
-- On screen (top right, always on; nothing to press):
--   event options: damage on/off and the Collisions level, from the race event's settings component
--   the car's DamageCollisionsMultiplier (0 / 0.5 / 1.0 / 1.2 expected for Off / Light / Severe / Realistic)
--   every damageable part with its life (0-100) and state; parts that took damage are listed first
--   the last hits: part, life lost, seconds ago
-- Log: ue4ss/Mods/AcrDamageProbe/damage-log.csv, one line per part per hit:
--   time,map,part,life_before,life_after,lost,state,x,y,z   (x y z = camera position in cm, as in AcrCoords)
-- A "hit" is any drop of a part's LifePoints between two polls (every 100 ms); wear also lowers life slowly, so drops
-- under 0.05 are folded into a "wear" total instead of being listed as hits.
-- Keys: none. Keys kept clear of the other mods (F1-F11, END, DEL, PgUp, PgDn, Home, Insert, numpad, Scroll Lock, Pause).
-- No hooks, no ForEachUObject: polling only (LoopAsync + FindAllOf), like the other Acr probes.

local MOD = "AcrDamageProbe"
local LOG_FILE = "ue4ss/Mods/AcrDamageProbe/damage-log.csv"
local config = {
  font_size = 13,
  anchor_x = 1.0, anchor_y = 0.0,
  pos_x = -24.0, pos_y = 160.0,
  refresh_ms = 100,
  hit_min = 0.05,
  hits_shown = 6,
  hits_keep_s = 120.0,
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

local function str(v)
  local s = nil
  pcall(function() s = v:ToString() end)
  if type(s) ~= "string" then
    pcall(function() s = tostring(v) end)
  end
  return s or "?"
end

local function num(v)
  if type(v) == "number" then return v end
  return nil
end

-- wall clock (whole seconds are enough here) ----------------------------------------------------------------------------------
local function wallNow() return os.date("%Y-%m-%d %H:%M:%S") end

-- camera position, for the log ----------------------------------------------------------------------------------------------
local function cameraPos()
  local p = nil
  for _, m in ipairs(FindAllOf("PlayerCameraManager") or {}) do
    if live(m) then
      pcall(function()
        local l = m:GetCameraLocation()
        p = { X = num(l.X) or 0, Y = num(l.Y) or 0, Z = num(l.Z) or 0 }
      end)
      if p then return p end
    end
  end
  return { X = 0, Y = 0, Z = 0 }
end

local function mapName()
  for _, m in ipairs(FindAllOf("PlayerCameraManager") or {}) do
    if live(m) then
      local pkg = fullName(m):match(" (/[^%.:]+)") or ""
      return pkg:match("([^/]+)$") or "?"
    end
  end
  return "?"
end

-- game objects ------------------------------------------------------------------------------------------------------------------
local COLL = { [0] = "Off", [1] = "Light", [2] = "Severe", [3] = "Realistic" }
local STATE = { [0] = "None", [1] = "Normal", [2] = "Light", [3] = "Severe", [4] = "Critical" }

local function damageComponent()
  local first, n = nil, 0
  for _, c in ipairs(FindAllOf("CarDamageComponent") or {}) do
    if live(c) then
      n = n + 1
      if first == nil then first = c end
    end
  end
  return first, n
end

local function eventOptions()
  for _, c in ipairs(FindAllOf("RaceEventRaceSettingsComponent") or {}) do
    if live(c) then
      local o = {}
      pcall(function()
        local d = c.RaceOptions.CarDamage
        o.enabled = d.bDamagesEnabled
        o.coll = num(d.Collisions)
        o.wear = num(d.Wear)
        o.mf = num(d.MechanicalFailures)
      end)
      pcall(function()
        local v = c.CarDamagesCollisionsMultipliers:Find(o.coll)
        if v ~= nil then o.collMul = num(v) end
      end)
      return o
    end
  end
  return nil
end

-- part name: the instance id from the car's damages data (Engine, SuspensionFrontLeft...), else the DB row
local function partName(p)
  local s = nil
  pcall(function() s = str(p.InstanceId) end)
  if s == nil or s == "" or s == "None" or s == "?" then
    pcall(function() s = str(p.DBReference.Row) end)
  end
  return s or "?"
end

local function readParts(comp)
  local out = {}
  pcall(function()
    comp.Parts:ForEach(function(_, e)
      local p = e:get()
      if live(p) then
        local r = { name = partName(p) }
        pcall(function() r.life = num(p.LifePoints) end)
        pcall(function() r.state = num(p.State) end)
        pcall(function() r.full = num(p.OverriddenData.LifePoints) end)
        table.insert(out, r)
      end
    end)
  end)
  return out
end

-- CSV -------------------------------------------------------------------------------------------------------------------------------
local csv = { f = nil }
local NL = string.char(10)

local function csvWrite(line)
  if csv.f == nil then
    local fresh = true
    local r = io.open(LOG_FILE, "r")
    if r then
      if r:seek("end") > 0 then fresh = false end
      r:close()
    end
    csv.f = io.open(LOG_FILE, "a")
    if csv.f == nil then return false end
    if fresh then csv.f:write("time,map,part,life_before,life_after,lost,state,x,y,z" .. NL) end
  end
  local ok = pcall(function() csv.f:write(line .. NL); csv.f:flush() end)
  if not ok then
    pcall(function() csv.f:close() end)
    csv.f = nil
    return false
  end
  return true
end

-- on-screen readout (same bare UMG text as AcrCoords / AcrShadowTest) ----------------------------------------------------------
local label = { widget = nil, text = nil, serial = 0, failed = false }

local function buildLabel()
  local outer = FindFirstOf("GameInstance")
  if not outer or not outer:IsValid() then return false end
  label.serial = label.serial + 1
  local sfx = tostring(label.serial)
  local widget = StaticConstructObject(StaticFindObject("/Script/UMG.UserWidget"), outer, FName("AcrDamageLabel" .. sfx))
  local tree = StaticConstructObject(StaticFindObject("/Script/UMG.WidgetTree"), widget, FName("AcrDamageTree" .. sfx))
  widget.WidgetTree = tree
  local canvas = StaticConstructObject(StaticFindObject("/Script/UMG.CanvasPanel"), tree, FName("AcrDamageCanvas" .. sfx))
  tree.RootWidget = canvas
  local text = StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"), tree, FName("AcrDamageText" .. sfx))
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

-- state ---------------------------------------------------------------------------------------------------------------------------
local state = {
  comp = nil,     -- full name of the damage component the life table belongs to (UE4SS wraps objects anew each call,
                  -- so wrappers can't be compared)
  prev = {},      -- part name -> last life
  hits = {},      -- { t, part, lost, life }
  wear = 0.0,
  nHits = 0,
  map = "?",
}

local function resetFor(comp, name)
  state.comp = name
  state.prev = {}
  state.hits = {}
  state.wear = 0.0
  state.nHits = 0
  state.map = mapName()
  log("tracking " .. name .. " on " .. state.map)
end

local function fmt(v, f)
  if v == nil then return "?" end
  return string.format(f, v)
end

local function readout(comp, nComp, parts, opts)
  local L = {}
  if opts then
    local mul = "?"
    if opts.collMul then mul = string.format("%.2f", opts.collMul) end
    table.insert(L, string.format("Event: damage %s   Collisions %s (event map x%s)",
      opts.enabled == nil and "?" or (opts.enabled and "ON" or "OFF"), COLL[opts.coll or -1] or "?", mul))
  else
    table.insert(L, "Event: no race settings component")
  end
  if not comp then
    table.insert(L, "Car: no damage component")
    return table.concat(L, "\r\n")
  end
  local m = {}
  pcall(function() m.c = num(comp.DamageCollisionsMultiplier) end)
  pcall(function() m.w = num(comp.DamageWearMultiplier) end)
  pcall(function() m.f = num(comp.DamageMechanicalFailuresMultiplier) end)
  table.insert(L, string.format("Car x%s collisions  x%s wear  x%s failures%s", fmt(m.c, "%.2f"), fmt(m.w, "%.2f"),
    fmt(m.f, "%.2f"), nComp > 1 and ("  (" .. nComp .. " cars)") or ""))
  table.insert(L, string.format("Hits %d   wear %.2f   map %s", state.nHits, state.wear, state.map))
  -- damaged parts first, then the rest in one compact line
  local hurt, ok = {}, {}
  for _, p in ipairs(parts) do
    local full = p.full or 100
    if p.life and p.life < full - 0.005 then table.insert(hurt, p) else table.insert(ok, p.name) end
  end
  table.sort(hurt, function(a, b) return (a.life or 0) < (b.life or 0) end)
  for _, p in ipairs(hurt) do
    table.insert(L, string.format("  %-26s %6.2f  %s", p.name, p.life or -1, STATE[p.state or -1] or tostring(p.state)))
  end
  table.insert(L, string.format("  intact: %d parts", #ok))
  local now = os.clock()
  local shown = 0
  for i = #state.hits, 1, -1 do
    local h = state.hits[i]
    if shown >= config.hits_shown then break end
    table.insert(L, string.format("  hit %-22s -%5.2f  %4.0fs ago", h.part, h.lost, now - h.t))
    shown = shown + 1
  end
  return table.concat(L, "\r\n")
end

local function tick()
  local comp, nComp = damageComponent()
  local name = comp and fullName(comp) or nil
  if name ~= state.comp then
    if comp then resetFor(comp, name) else state.comp = nil end
  end
  local parts = comp and readParts(comp) or {}
  if comp then
    local pos = nil
    local now = os.clock()
    for _, p in ipairs(parts) do
      local before = state.prev[p.name]
      if p.life and before then
        local lost = before - p.life
        if lost >= config.hit_min then
          pos = pos or cameraPos()
          state.nHits = state.nHits + 1
          table.insert(state.hits, { t = now, part = p.name, lost = lost, life = p.life })
          local line = string.format("%s,%s,%s,%.3f,%.3f,%.3f,%s,%.0f,%.0f,%.0f", wallNow(), state.map, p.name, before,
            p.life, lost, STATE[p.state or -1] or tostring(p.state), pos.X, pos.Y, pos.Z)
          csvWrite(line)
          log("HIT " .. line)
        elseif lost > 0 then
          state.wear = state.wear + lost
        elseif lost < -1 then
          log("life rose on " .. p.name .. " (repair or reset): " .. string.format("%.2f -> %.2f", before, p.life))
        end
      end
      if p.life then state.prev[p.name] = p.life end
    end
    while #state.hits > 0 and now - state.hits[1].t > config.hits_keep_s do table.remove(state.hits, 1) end
  end
  if labelReady() then
    local opts = eventOptions()
    pcall(function() label.text:SetText(FText(readout(comp, nComp, parts, opts))) end)
  end
end

LoopAsync(config.refresh_ms, function()
  ExecuteInGameThread(function()
    local ok, e = pcall(tick)
    if not ok then log("tick error " .. tostring(e)) end
  end)
  return false
end)

log("loaded: damage readout top right, hits logged to " .. LOG_FILE)
