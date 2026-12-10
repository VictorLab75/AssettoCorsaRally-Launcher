-- AcrCarFxProbe v5 (2026-12-09): windscreen rain test after r7c (Focus glass slots now `Windows`, still no drops on the
-- windscreen from the cockpit). Belt scan off; windscreen readout on; + REFLECT: every property of each
-- AcrWindShieldDropletsComponent (names + types from the class chain, values for plain types only, read-only,
-- no game function calls) -> windshield-reflect-<car class>.txt. Drive the Focus, then the Xsara, on a wet stage.
-- v4c (2026-12-09): + the seatbelt components live (garage / car select rest pose), see BELTS below.
-- v3 (2026-12-09): + the windscreen-droplets components live (rain test), see WINDSHIELD below.
-- v2 (2026-12-08): what the game's runtime car systems do to the player car's materials, to find why the
-- Focus WRC '01 shows no dirt, no rain / snow on the windows and no lamp glow while stock cars do.
-- Dirt / window FX: CarFXComponent fills a per-car texture (VehicleFX_Mask) that the car materials read; lamp glow:
-- CarLightsComponent sets CarLights_*Intensity on the lamp materials. Both work through material instance dynamics
-- (MIDs) on the car's mesh components. This probe lists, for the player car, every mesh component's materials: whether
-- each is a MID, the texture it has in VehicleFX_Mask and its lamp intensities.
-- On screen (top right, always on; nothing to press): the car class, counts per kind of component, and the lamp and
-- glass slots in detail.
-- File: ue4ss/Mods/AcrCarFxProbe/carfx-<car class>.txt, every material of every mesh component, rewritten every 10 s.
-- Test: drive a stock car and the Focus on a wet or snowy gravel stage, toggle the headlights; send both files.
-- No hooks, no ForEachUObject: polling only (LoopAsync + FindAllOf), like the other Acr probes.

local MOD = "AcrCarFxProbe"
local DIR = "ue4ss/Mods/AcrCarFxProbe/"
local config = {
  font_size = 12,
  anchor_x = 1.0, anchor_y = 0.0,
  pos_x = -24.0, pos_y = 140.0,
  refresh_ms = 1000,
  dump_every = 10,
  windshield = true, -- v5: on (belts off: one suspect at a time)
  belts = false,
}
local NL = string.char(10)

local function log(s) print("[" .. MOD .. "] " .. s .. NL) end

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

local function shortName(o)
  local s = "?"
  pcall(function() s = o:GetFName():ToString() end)
  return s
end

local function className(o)
  local s = "?"
  pcall(function() s = o:GetClass():GetFName():ToString() end)
  return s
end

local SCALARS = { "CarLights_LowBeamIntensity", "CarLights_HighBeamIntensity", "CarLights_BrakeIntensity",
  "CarLights_LeftIndicatorIntensity", "LightIntensityMultiplier", "VehicleFX_ZoneIdPrimitive" }
local TEXTURES = { "VehicleFX_Mask" }

local function scalar(m, n)
  local v = nil
  pcall(function() v = m:K2_GetScalarParameterValue(FName(n)) end)
  if type(v) ~= "number" then return nil end
  return v
end

local function texture(m, n)
  local t = nil
  pcall(function() t = m:K2_GetTextureParameterValue(FName(n)) end)
  if t == nil or not valid(t) then return "none" end
  return shortName(t)
end

-- the player car: the owner of the first live CarFXComponent (one car on a stage)
local function playerCar()
  for _, c in ipairs(FindAllOf("CarFXComponent") or {}) do
    if live(c) then
      local o = nil
      pcall(function() o = c:GetOwner() end)
      if live(o) then return o end
    end
  end
  return nil
end

-- v2 (2026-12-08): K2_GetComponentsByClass returned nothing in the first test; the car blueprint's components are in
-- its BlueprintCreatedComponents array, kept when they have materials (GetNumMaterials > 0)
local probeWay = "-"
local lastWs = {}
local function meshComponents(car)
  local out = {}
  pcall(function()
    car.BlueprintCreatedComponents:ForEach(function(_, e)
      local c = e:get()
      if live(c) then
        local n = 0
        pcall(function() n = c:GetNumMaterials() end)
        if type(n) == "number" and n > 0 then table.insert(out, c) end
      end
    end)
  end)
  probeWay = "BlueprintCreatedComponents"
  if #out == 0 then
    -- fallback: every skeletal / static mesh component owned by the car
    probeWay = "FindAllOf"
    for _, cn in ipairs({ "SkeletalMeshComponent", "StaticMeshComponent" }) do
      for _, c in ipairs(FindAllOf(cn) or {}) do
        local o = nil
        pcall(function() o = c:GetOwner() end)
        if live(c) and o ~= nil and fullName(o) == fullName(car) then table.insert(out, c) end
      end
    end
  end
  return out
end

local compCache = { key = nil, list = {}, n = 0 }
local function cachedComponents(car)
  local k = fullName(car)
  compCache.n = compCache.n + 1
  if compCache.key ~= k or compCache.n % 10 == 1 or #compCache.list == 0 then
    compCache.key, compCache.list = k, meshComponents(car)
  end
  return compCache.list
end

local function readCar(car)
  local rows = {}
  for _, c in ipairs(cachedComponents(car)) do
    local n = 0
    pcall(function() n = c:GetNumMaterials() end)
    local slots = {}
    pcall(function() slots = c:GetMaterialSlotNames() end)
    local slotNames = {}
    pcall(function() slots:ForEach(function(i, e) slotNames[i] = e:get():ToString() end) end)
    for i = 0, (n or 0) - 1 do
      local m = nil
      pcall(function() m = c:GetMaterial(i) end)
      local r = { comp = shortName(c), idx = i, slot = slotNames[i + 1] or "?", mat = "none", cls = "-" }
      if valid(m) then
        r.mat = shortName(m)
        r.cls = className(m)
        if r.cls == "MaterialInstanceDynamic" then
          r.mid = true
          r.tex = {}
          for _, t in ipairs(TEXTURES) do r.tex[t] = texture(m, t) end
          r.sc = {}
          for _, s in ipairs(SCALARS) do r.sc[s] = scalar(m, s) end
          local p = nil
          pcall(function() p = m.Parent end)
          if valid(p) then r.parent = shortName(p) end
        end
      end
      table.insert(rows, r)
    end
  end
  return rows
end

local function fmtScalars(sc)
  local o = {}
  for _, s in ipairs(SCALARS) do
    local v = sc and sc[s]
    if v ~= nil then table.insert(o, s:gsub("CarLights_", ""):gsub("Intensity", "") .. "=" .. string.format("%.2f", v)) end
  end
  return table.concat(o, " ")
end

local function dump(car, rows)
  local cls = className(car)
  local f = io.open(DIR .. "carfx-" .. cls .. ".txt", "w")
  if not f then return end
  f:write(os.date("%Y-%m-%d %H:%M:%S") .. "  " .. fullName(car) .. NL)
  for _, r in ipairs(rows) do
    local line = string.format("%-34s %2d %-26s %-34s %-26s", r.comp, r.idx, r.slot, r.mat, r.cls)
    if r.mid then
      line = line .. " parent=" .. tostring(r.parent) .. " FXMask=" .. tostring(r.tex.VehicleFX_Mask) .. " " .. fmtScalars(r.sc)
    end
    f:write(line .. NL)
  end
  f:close()
end

-- v3 WINDSHIELD (2026-12-09): the Focus front windscreen shows no drops from the cockpit (side windows do). For every
-- AcrWindShieldDropletsComponent of the player car: MaterialMode (0 Fake, 1 Simulated), zone, emission area, cell
-- size, the glass components it resolved (GlassData *MeshComponent) with their slot names and current materials
-- (MID parent + every texture / scalar parameter), and the wipers it resolved (mesh, origin, forward, extents, length).
-- File: windshield-<car class>.txt every 10 s; on screen: one line per windscreen component.
local function v2s(v)
  local s = "?"
  pcall(function() s = string.format("(%.3f, %.3f)", v.X, v.Y) end)
  return s
end

local function matInfo(c)
  local o = {}
  if not valid(c) then return "none" end
  local slots = {}
  pcall(function() c:GetMaterialSlotNames():ForEach(function(i, e) slots[i] = e:get():ToString() end) end)
  local n = 0
  pcall(function() n = c:GetNumMaterials() end)
  local vis = "?"
  pcall(function() vis = tostring(c:IsVisible()) end)
  table.insert(o, shortName(c) .. " visible=" .. vis .. " slots=" .. table.concat(slots, ","))
  for i = 0, (n or 0) - 1 do
    local m = nil
    pcall(function() m = c:GetMaterial(i) end)
    local line = "    [" .. i .. "] " .. (valid(m) and (shortName(m) .. " " .. className(m)) or "none")
    if valid(m) then
      local p = nil
      pcall(function() p = m.Parent end)
      if valid(p) then line = line .. " parent=" .. shortName(p) end
      pcall(function()
        m.TextureParameterValues:ForEach(function(_, e)
          local t = e:get()
          local nm, tv = "?", "none"
          pcall(function() nm = t.ParameterInfo.Name:ToString() end)
          pcall(function() if valid(t.ParameterValue) then tv = shortName(t.ParameterValue) end end)
          line = line .. NL .. "        tex " .. nm .. " = " .. tv
        end)
      end)
      pcall(function()
        m.ScalarParameterValues:ForEach(function(_, e)
          local t = e:get()
          local nm, sv = "?", 0
          pcall(function() nm = t.ParameterInfo.Name:ToString() end)
          pcall(function() sv = t.ParameterValue end)
          line = line .. NL .. "        scalar " .. nm .. " = " .. tostring(sv)
        end)
      end)
    end
    table.insert(o, line)
  end
  return table.concat(o, NL)
end

local function windshields(car)
  local out = {}
  for _, c in ipairs(FindAllOf("AcrWindShieldDropletsComponent") or {}) do
    local o = nil
    pcall(function() o = c:GetOwner() end)
    if live(c) and o ~= nil and fullName(o) == fullName(car) then table.insert(out, c) end
  end
  return out
end

local function wsGet(f)
  local ok, v = pcall(f)
  if ok then return v end
  return nil
end

local function wsRead(c)
  local r = { name = shortName(c), lines = {}, intMat = "?" }
  r.mode = wsGet(function() return c.MaterialMode end)
  r.zone = wsGet(function() return c.Zone end)
  local ea = wsGet(function() return string.format("(%d, %d)", c.EmissionArea.X, c.EmissionArea.Y) end) or "?"
  table.insert(r.lines, string.format("%s mode=%s zone=%s emission=%s cell=%s slot=%s extslot=%s sockets=%s/%s/%s",
    r.name, tostring(r.mode), tostring(r.zone), ea, tostring(wsGet(function() return c.CellSize end)),
    tostring(wsGet(function() return c.WindShieldMaterialSlot:ToString() end)),
    tostring(wsGet(function() return c.WindShieldExternalMaterialSlot:ToString() end)),
    tostring(wsGet(function() return c.WindShieldOriginSocket:ToString() end)),
    tostring(wsGet(function() return c.WindShieldRightSocket:ToString() end)),
    tostring(wsGet(function() return c.WindShieldUpSocket:ToString() end))))
  pcall(function()
    c.GlassData:ForEach(function(i, e)
      local d = e:get()
      for _, k in ipairs({ "ExternalGlassMeshComponent", "InternalGlassMeshComponent", "InternalParticlesMeshComponent" }) do
        local mc = nil
        pcall(function() mc = d[k] end)
        table.insert(r.lines, "  glass " .. i .. " " .. k .. ": " .. matInfo(mc))
        if i == 1 and k == "InternalGlassMeshComponent" and valid(mc) then
          pcall(function() r.intMat = shortName(mc:GetMaterial(0)) end)
        end
      end
      for _, k in ipairs({ "ExternalGlassSimulatedMaterial", "InternalGlassSimulatedMaterial", "InternalParticlesSimulatedMaterial" }) do
        local m = nil
        pcall(function() m = d[k] end)
        table.insert(r.lines, "  glass " .. i .. " " .. k .. " = " .. (valid(m) and shortName(m) or "none"))
      end
    end)
  end)
  pcall(function()
    c.Wipers:ForEach(function(i, e)
      local w = e:get()
      if valid(w) then
        local mesh = "none"
        pcall(function() if valid(w.Mesh) then mesh = shortName(w.Mesh) end end)
        table.insert(r.lines, string.format("  wiper %d mesh=%s sockets=%s/%s origin=%s forward=%s right=%s extents=%s length=%s width=%s",
          i, mesh, tostring(wsGet(function() return w.ExtentsSocket1:ToString() end)),
          tostring(wsGet(function() return w.ExtentsSocket2:ToString() end)), v2s(w.Origin), v2s(w.Forward), v2s(w.Right),
          v2s(w.Extents), tostring(wsGet(function() return w.Length end)), tostring(wsGet(function() return w.Width end))))
      end
    end)
  end)
  return r
end

-- v5 REFLECT: property list of the component's class chain; values only for plain property types
local PLAIN = { BoolProperty = 1, IntProperty = 1, FloatProperty = 1, DoubleProperty = 1, ByteProperty = 1,
  EnumProperty = 1, NameProperty = 1, StrProperty = 1, ObjectProperty = 1, UInt32Property = 1, Int64Property = 1,
  ArrayProperty = 1, StructProperty = 1 }
local SMALLSTRUCT = { Vector = { "X", "Y", "Z" }, Vector2D = { "X", "Y" }, IntPoint = { "X", "Y" },
  LinearColor = { "R", "G", "B", "A" }, Rotator = { "Pitch", "Yaw", "Roll" } }
local function propVal(o, name, ptype, prop)
  if not PLAIN[ptype] then return "(not read)" end
  local v = nil
  local ok = pcall(function() v = o[name] end)
  if not ok then return "(read failed)" end
  if v == nil then return "nil" end
  if ptype == "NameProperty" then local s = "?"; pcall(function() s = v:ToString() end); return s end
  if ptype == "StrProperty" then local s = "?"; pcall(function() s = v:ToString() end); return s end
  if ptype == "ObjectProperty" then
    if valid(v) then return shortName(v) .. " (" .. className(v) .. ")" end
    return "none"
  end
  if ptype == "ArrayProperty" then local n = "?"; pcall(function() n = v:GetArrayNum() end); return "array n=" .. tostring(n) end
  if ptype == "StructProperty" then
    local sn = "?"
    pcall(function() sn = prop:GetStruct():GetFName():ToString() end)
    local f = SMALLSTRUCT[sn]
    if not f then
      -- v8: open camera-view structs one level (plain fields only)
      if sn ~= "WindshieldCameraViewParameters" then return "struct " .. sn end
      local parts = {}
      pcall(function()
        prop:GetStruct():ForEachProperty(function(sp)
          local nm, ty = "?", "?"
          pcall(function() nm = sp:GetFName():ToString() end)
          pcall(function() ty = sp:GetClass():GetFName():ToString() end)
          local sv = "?"
          if ty == "StructProperty" then
            local ssn = "?"
            pcall(function() ssn = sp:GetStruct():GetFName():ToString() end)
            local ff = SMALLSTRUCT[ssn]
            if ff then
              local q = {}
              for _, k in ipairs(ff) do local x = "?"; pcall(function() x = string.format("%.4f", v[nm][k]) end); table.insert(q, x) end
              sv = ssn .. "(" .. table.concat(q, ", ") .. ")"
            else sv = "struct " .. ssn end
          elseif ty == "FloatProperty" or ty == "DoubleProperty" or ty == "IntProperty" or ty == "BoolProperty"
            or ty == "ByteProperty" or ty == "EnumProperty" or ty == "UInt32Property" then
            pcall(function() sv = tostring(v[nm]) end)
          elseif ty == "ObjectProperty" then
            pcall(function() local x = v[nm]; sv = valid(x) and shortName(x) or "none" end)
          else sv = "(" .. ty .. ")" end
          table.insert(parts, NL .. "      ." .. nm .. " " .. ty .. " = " .. sv)
        end)
      end)
      return "struct " .. sn .. table.concat(parts, "")
    end
    local parts = {}
    for _, k in ipairs(f) do local x = "?"; pcall(function() x = string.format("%.4f", v[k]) end); table.insert(parts, x) end
    return sn .. "(" .. table.concat(parts, ", ") .. ")"
  end
  return tostring(v)
end

local function reflect(o)
  local out = {}
  local cls = nil
  pcall(function() cls = o:GetClass() end)
  local depth = 0
  while cls ~= nil and valid(cls) and depth < 8 do
    local cn = shortName(cls)
    if cn == "ActorComponent" or cn == "Object" then break end
    table.insert(out, "class " .. cn)
    pcall(function()
      cls:ForEachProperty(function(prop)
        local name, ptype = "?", "?"
        pcall(function() name = prop:GetFName():ToString() end)
        pcall(function() ptype = prop:GetClass():GetFName():ToString() end)
        table.insert(out, string.format("  %-44s %-18s %s", name, ptype, propVal(o, name, ptype, prop)))
      end)
    end)
    local sup = nil
    pcall(function() sup = cls:GetSuperStruct() end)
    cls = sup
    depth = depth + 1
  end
  return out
end

local function reflectStructFields(o, arrayName)
  local out = {}
  pcall(function()
    o[arrayName]:ForEach(function(i, e)
      local d = e:get()
      local st = nil
      pcall(function() st = d:GetStruct() end)
      table.insert(out, "  " .. arrayName .. "[" .. i .. "]")
      if st ~= nil then
        pcall(function()
          st:ForEachProperty(function(prop)
            local name, ptype = "?", "?"
            pcall(function() name = prop:GetFName():ToString() end)
            pcall(function() ptype = prop:GetClass():GetFName():ToString() end)
            table.insert(out, string.format("    %-42s %-18s %s", name, ptype, propVal(d, name, ptype, prop)))
          end)
        end)
      end
    end)
  end)
  return out
end

local function reflectDump(car, comps)
  local f = io.open(DIR .. "windshield-reflect-" .. className(car) .. ".txt", "w")
  if not f then return end
  f:write(os.date("%Y-%m-%d %H:%M:%S") .. "  " .. fullName(car) .. NL)
  for _, c in ipairs(comps) do
    f:write(NL .. "== " .. shortName(c) .. NL)
    f:write(table.concat(reflect(c), NL) .. NL)
    for _, a in ipairs({ "GlassData", "Wipers" }) do f:write(table.concat(reflectStructFields(c, a), NL) .. NL) end
  end
  f:close()
end

local function wsDump(car, list)
  local f = io.open(DIR .. "windshield-" .. className(car) .. ".txt", "w")
  if not f then return end
  f:write(os.date("%Y-%m-%d %H:%M:%S") .. "  " .. fullName(car) .. NL)
  for _, r in ipairs(list) do f:write(table.concat(r.lines, NL) .. NL .. NL) end
  f:close()
end

-- v4b BELTS (2026-12-09): stock belts rest on an empty seat in the garage / car select (Xsara), the Focus's re-fitted
-- belts (rule 112) keep the worn shape. Every SkeletalMeshComponent whose name starts with "Seatbelt": mesh, anim mode,
-- AnimClass, the live anim instance and its inputs (BasePose, the four body transforms the control rig reads, female,
-- vibration, correction input), physics, visibility / pause flags and the attach parent.
-- v4 crashed the game (UE4SS access violation) once the menu car appeared: v4b only READS PROPERTIES, it calls no
-- game function on a belt (no GetSocketLocation / GetAnimInstance / IsSimulatingPhysics / GetOwner).
-- File: belts-<owner class>.txt every 10 s; on screen: one line per belt.
local lastBelts = {}

local function bGet(f)
  local ok, v = pcall(f)
  if ok then return v end
  return nil
end

local function trs(t)
  local s = "?"
  pcall(function() s = string.format("T(%.1f, %.1f, %.1f)", t.Translation.X, t.Translation.Y, t.Translation.Z) end)
  return s
end

local function objName(o)
  if valid(o) then return shortName(o) end
  return "none"
end

local function beltRead(c)
  local r = { name = shortName(c), lines = {}, owner = "?" }
  local o = bGet(function() return c:GetOuter() end)
  if valid(o) then r.owner = className(o) end
  r.mesh = objName(bGet(function() return c.SkinnedAsset end))
  r.mode = bGet(function() return c.AnimationMode end)
  local ai = bGet(function() return c.AnimScriptInstance end)
  r.ai = valid(ai) and className(ai) or "none"
  r.sim = bGet(function() return c.BodyInstance.bSimulatePhysics end)
  r.vis = bGet(function() return c.bVisible end)
  r.bp = "?"
  table.insert(r.lines, string.format("%s owner=%s mesh=%s mode=%s animclass=%s instance=%s",
    r.name, r.owner, r.mesh, tostring(r.mode), objName(bGet(function() return c.AnimClass end)), r.ai))
  table.insert(r.lines, string.format("  visible=%s hidden=%s simulatePhysics=%s pause=%s noSkelUpdate=%s visTick=%s parent=%s",
    tostring(r.vis), tostring(bGet(function() return c.bHiddenInGame end)), tostring(r.sim),
    tostring(bGet(function() return c.bPauseAnims end)), tostring(bGet(function() return c.bNoSkeletonUpdate end)),
    tostring(bGet(function() return c.VisibilityBasedAnimTickOption end)),
    objName(bGet(function() return c.AttachParent end))))
  -- v4c: where the car and the crew are (properties only), to put the rig inputs in car space
  pcall(function()
    local root = o.RootComponent
    local l, q = root.RelativeLocation, root.RelativeRotation
    table.insert(r.lines, string.format("  car root %s loc (%.1f, %.1f, %.1f) rot P%.2f Y%.2f R%.2f", objName(root), l.X, l.Y, l.Z, q.Pitch, q.Yaw, q.Roll))
  end)
  pcall(function()
    local p = c.AttachParent
    local l, q = p.RelativeLocation, p.RelativeRotation
    table.insert(r.lines, string.format("  parent %s rel (%.1f, %.1f, %.1f) rot P%.2f Y%.2f R%.2f visible=%s hidden=%s parent=%s",
      objName(p), l.X, l.Y, l.Z, q.Pitch, q.Yaw, q.Roll, tostring(bGet(function() return p.bVisible end)),
      tostring(bGet(function() return p.bHiddenInGame end)), objName(bGet(function() return p.AttachParent end))))
    local m = c.RelativeLocation
    table.insert(r.lines, string.format("  belt rel (%.1f, %.1f, %.1f)", m.X, m.Y, m.Z))
  end)
  if valid(ai) then
    r.bp = objName(bGet(function() return ai.BasePose end))
    table.insert(r.lines, string.format("  anim: BasePose=%s female=%s vibration=%s correction=%s alpha=%s",
      r.bp, tostring(bGet(function() return ai.bIsCharacterFemale end)),
      tostring(bGet(function() return ai.VibrationIntensity end)),
      tostring(bGet(function() return ai.SeatbeltCorrectionBSInput end)), tostring(bGet(function() return ai.Alpha end))))
    table.insert(r.lines, string.format("  rig inputs: ClavicleL=%s ClavicleR=%s Spine02=%s Spine03=%s",
      trs(bGet(function() return ai.ClavicleL end)), trs(bGet(function() return ai.ClavicleR end)),
      trs(bGet(function() return ai.Spine02 end)), trs(bGet(function() return ai.Spine03 end))))
  end
  return r
end

local function beltScan()
  local out = {}
  for _, c in ipairs(FindAllOf("SkeletalMeshComponent") or {}) do
    if live(c) then
      local n = shortName(c)
      if n:sub(1, 8) == "Seatbelt" then table.insert(out, beltRead(c)) end
    end
  end
  return out
end

local function beltDump(list)
  local by = {}
  for _, r in ipairs(list) do
    by[r.owner] = by[r.owner] or {}
    table.insert(by[r.owner], r)
  end
  for owner, rs in pairs(by) do
    local f = io.open(DIR .. "belts-" .. owner .. ".txt", "w")
    if f then
      f:write(os.date("%Y-%m-%d %H:%M:%S") .. NL)
      for _, r in ipairs(rs) do f:write(table.concat(r.lines, NL) .. NL .. NL) end
      f:close()
    end
  end
end

-- on-screen readout (same bare UMG text as AcrDamageProbe) --------------------------------------------------------------------
local label = { widget = nil, text = nil, serial = 0, failed = false }

-- Probe hub (AcrProbeHub, 2026-12-09): keys and readout only while this mod is the hub's active probe; always on without the hub.
local HUB_NAME = "AcrCarFxProbe"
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
keys_setup("AcrCarFxProbe", {
    {"fields", "F6", "List the windscreen fields"},
    {"values", "F7", "Read their values (cockpit, wet stage)"},
    {"glass", "F8", "Front glass material parameters"},
}, "hub")
pcall(function() ModRef:SetSharedVariable("AcrProbeHub_Help_" .. HUB_NAME, keys_label("fields") .. " list windscreen fields | "
  .. keys_label("values") .. " read their values (cockpit, wet stage) | " .. keys_label("glass") .. " front glass material parameters") end)

local function buildLabel()
  local outer = FindFirstOf("GameInstance")
  if not outer or not outer:IsValid() then return false end
  label.serial = label.serial + 1
  local sfx = tostring(label.serial)
  local widget = StaticConstructObject(StaticFindObject("/Script/UMG.UserWidget"), outer, FName("AcrCarFxLabel" .. sfx))
  local tree = StaticConstructObject(StaticFindObject("/Script/UMG.WidgetTree"), widget, FName("AcrCarFxTree" .. sfx))
  widget.WidgetTree = tree
  local canvas = StaticConstructObject(StaticFindObject("/Script/UMG.CanvasPanel"), tree, FName("AcrCarFxCanvas" .. sfx))
  tree.RootWidget = canvas
  local text = StaticConstructObject(StaticFindObject("/Script/UMG.TextBlock"), tree, FName("AcrCarFxText" .. sfx))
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

local function readout(car, rows)
  local L = {}
  table.insert(L, "CarFx probe v5 (windscreen)")
  for _, b in ipairs(lastBelts) do
    table.insert(L, string.format("%s %s mesh=%s mode=%s inst=%s sim=%s vis=%s pose=%s",
      b.owner, b.name, b.mesh, tostring(b.mode), b.ai, tostring(b.sim), tostring(b.vis), b.bp))
  end
  if not car then
    table.insert(L, "no car (CarFXComponent) yet")
    return table.concat(L, "\r\n")
  end
  local nMat, nMid, nMask = 0, 0, 0
  for _, r in ipairs(rows) do
    nMat = nMat + 1
    if r.mid then
      nMid = nMid + 1
      if r.tex.VehicleFX_Mask ~= "none" then nMask = nMask + 1 end
    end
  end
  table.insert(L, "car: " .. className(car) .. "   (files: windshield-*.txt every 10 s)")
  for _, w in ipairs(lastWs) do
    table.insert(L, string.format("WS %s mode=%s int glass mat=%s", w.name, tostring(w.mode), tostring(w.intMat)))
  end
  table.insert(L, string.format("components %d (%s)   materials %d   MIDs %d   with VehicleFX_Mask %d",
    #compCache.list, probeWay, nMat, nMid, nMask))
  local shown = 0
  for _, r in ipairs(rows) do
    local key = r.comp:find("Lights", 1, true) or r.comp:find("Glass", 1, true) or r.comp == "BodyMesh"
      or r.comp:find("Body", 1, true) or r.comp:find("Hood", 1, true)
    if key and shown < 30 then
      local mid = r.mid and ("MID mask=" .. tostring(r.tex.VehicleFX_Mask) .. " " .. fmtScalars(r.sc)) or r.cls
      table.insert(L, string.format("%s/%s  %s  %s", r.comp, r.slot, r.mat, mid))
      shown = shown + 1
    end
  end
  return table.concat(L, "\r\n")
end

-- v6 (2026-12-09): v5 crashed the game in the menu on its first automatic windscreen read (as v4 did): nothing runs on its
-- own now. In the cockpit on a wet stage: F9 = list the windscreen components' fields (names and types only, no values),
-- F10 = read their values. Every step is written and flushed to windshield-steps.txt BEFORE it runs, so after a crash
-- the last line names the field that crashed. Screen: 3 lines.
local status = "press " .. keys_label("values") .. " in the cockpit (wet stage)"
local steps = nil
local function step(s)
  if not steps then steps = io.open(DIR .. "windshield-steps.txt", "a") end
  if steps then steps:write(os.date("%H:%M:%S") .. " " .. s .. NL); steps:flush() end
end

local function fieldList(st)
  local out = {}
  pcall(function()
    st:ForEachProperty(function(prop)
      local name, ptype, sub = "?", "?", ""
      pcall(function() name = prop:GetFName():ToString() end)
      pcall(function() ptype = prop:GetClass():GetFName():ToString() end)
      if ptype == "StructProperty" then pcall(function() sub = prop:GetStruct():GetFName():ToString() end) end
      if ptype == "ArrayProperty" then
        pcall(function()
          local inner = prop:GetInner()
          sub = inner:GetClass():GetFName():ToString()
          if sub == "StructProperty" then sub = "Struct " .. inner:GetStruct():GetFName():ToString() end
        end)
      end
      table.insert(out, { name = name, ptype = ptype, sub = sub, prop = prop })
    end)
  end)
  return out
end

local function classChain(o)
  local out = {}
  local cls = nil
  pcall(function() cls = o:GetClass() end)
  local depth = 0
  while cls ~= nil and valid(cls) and depth < 8 do
    local cn = shortName(cls)
    if cn == "ActorComponent" or cn == "SceneComponent" or cn == "Object" then break end
    table.insert(out, { name = cn, fields = fieldList(cls) })
    local sup = nil
    pcall(function() sup = cls:GetSuperStruct() end)
    cls = sup
    depth = depth + 1
  end
  return out
end

local function carWindshields()
  step("find player car")
  local car = playerCar()
  if not car then status = "no car yet"; step("no car"); return nil, {} end
  step("car " .. className(car) .. "; find windscreen components")
  local comps = windshields(car)
  step("found " .. #comps)
  return car, comps
end

local function listFields()
  step("== F9 list fields")
  local car, comps = carWindshields()
  if not car then return end
  local f = io.open(DIR .. "windshield-fields-" .. className(car) .. ".txt", "w")
  for _, c in ipairs(comps) do
    step("fields of " .. shortName(c))
    f:write(NL .. "== " .. shortName(c) .. NL)
    for _, k in ipairs(classChain(c)) do
      f:write("class " .. k.name .. NL)
      for _, fd in ipairs(k.fields) do f:write(string.format("  %-44s %-18s %s", fd.name, fd.ptype, fd.sub) .. NL) end
    end
    for _, k in ipairs(classChain(c)) do
      for _, fd in ipairs(k.fields) do
        if fd.ptype == "ArrayProperty" and fd.sub:find("Struct", 1, true) then
          local sf = {}
          pcall(function() sf = fieldList(fd.prop:GetInner():GetStruct()) end)
          f:write("  fields of " .. fd.name .. " (" .. fd.sub .. ")" .. NL)
          for _, x in ipairs(sf) do f:write(string.format("    %-42s %-18s %s", x.name, x.ptype, x.sub) .. NL) end
        end
      end
    end
  end
  f:close()
  step("F9 done")
  status = keys_label("fields") .. " done (" .. #comps .. " components); now " .. keys_label("values")
end

local function readValues()
  step("== F10 read values")
  local car, comps = carWindshields()
  if not car then return end
  local f = io.open(DIR .. "windshield-values-" .. className(car) .. ".txt", "w")
  f:write(os.date("%Y-%m-%d %H:%M:%S") .. "  " .. fullName(car) .. NL)
  -- v8: camera and car placement (world), to put the cockpit eye in car space
  local function vstr(v) local s = "?"; pcall(function() s = string.format("(%.2f, %.2f, %.2f)", v.X, v.Y, v.Z) end); return s end
  local function rstr(r) local s = "?"; pcall(function() s = string.format("(P %.2f, Y %.2f, R %.2f)", r.Pitch, r.Yaw, r.Roll) end); return s end
  step("car transform")
  local cl, cr = nil, nil
  pcall(function() cl = car:K2_GetActorLocation() end)
  pcall(function() cr = car:K2_GetActorRotation() end)
  f:write("car location " .. vstr(cl) .. " rotation " .. rstr(cr) .. NL); f:flush()
  step("camera manager")
  local pcm = FindFirstOf("PlayerCameraManager")
  if valid(pcm) then
    local kl, kr = nil, nil
    step("camera location")
    pcall(function() kl = pcm:GetCameraLocation() end)
    pcall(function() kr = pcm:GetCameraRotation() end)
    local fov = "?"
    pcall(function() fov = string.format("%.2f", pcm:GetFOVAngle()) end)
    f:write("camera " .. shortName(pcm) .. " location " .. vstr(kl) .. " rotation " .. rstr(kr) .. " fov " .. fov .. NL); f:flush()
  end
  for _, c in ipairs(comps) do
    f:write(NL .. "== " .. shortName(c) .. NL); f:flush()
    for _, k in ipairs(classChain(c)) do
      for _, fd in ipairs(k.fields) do
        step("read " .. shortName(c) .. "." .. fd.name .. " " .. fd.ptype)
        f:write(string.format("  %-44s %-18s %s", fd.name, fd.ptype, propVal(c, fd.name, fd.ptype, fd.prop)) .. NL); f:flush()
        if fd.ptype == "ArrayProperty" and fd.sub:find("Struct", 1, true) then
          local sf = {}
          pcall(function() sf = fieldList(fd.prop:GetInner():GetStruct()) end)
          local arr = nil
          pcall(function() arr = c[fd.name] end)
          if arr then
            pcall(function()
              arr:ForEach(function(i, e)
                local d = e:get()
                for _, x in ipairs(sf) do
                  step("read " .. fd.name .. "[" .. i .. "]." .. x.name .. " " .. x.ptype)
                  local v = propVal(d, x.name, x.ptype, x.prop)
                  f:write(string.format("    [%d] %-40s %-18s %s", i, x.name, x.ptype, v) .. NL); f:flush()
                  if x.ptype == "ObjectProperty" then
                    local mc = nil
                    pcall(function() mc = d[x.name] end)
                    if valid(mc) and className(mc):find("MeshComponent", 1, true) then
                      step("materials of " .. shortName(mc))
                      local m = nil
                      pcall(function() m = mc:GetMaterial(0) end)
                      local par = "-"
                      if valid(m) then pcall(function() if valid(m.Parent) then par = shortName(m.Parent) end end) end
                      f:write("        material 0 = " .. (valid(m) and shortName(m) or "none") .. " parent=" .. par .. NL); f:flush()
                    end
                  end
                end
              end)
            end)
          end
        end
      end
    end
  end
  f:close()
  step("F10 done")
  status = "F10 done: windshield-values-" .. className(car) .. ".txt"
end

local function runKey(fn)
  ExecuteInGameThread(function()
    local ok, e = pcall(fn)
    if not ok then status = "error: " .. tostring(e); step("lua error " .. tostring(e)) end
  end)
end
-- v7 F11: the live material parameters of the front windscreen glass (inside, outside, particles): every texture /
-- scalar / vector parameter the MID holds while it rains (the droplet render targets are set here at runtime)
local function midParams(f, label, mc)
  if not valid(mc) then f:write(label .. ": none" .. NL); return end
  step("material of " .. label)
  local m = nil
  pcall(function() m = mc:GetMaterial(0) end)
  if not valid(m) then f:write(label .. ": no material" .. NL); return end
  local par = "-"
  pcall(function() if valid(m.Parent) then par = shortName(m.Parent) end end)
  f:write(label .. " (" .. shortName(mc) .. "): " .. shortName(m) .. " " .. className(m) .. " parent=" .. par .. NL); f:flush()
  for _, arr in ipairs({ "TextureParameterValues", "ScalarParameterValues", "VectorParameterValues" }) do
    step(label .. " " .. arr .. " count")
    local n = 0
    pcall(function() n = m[arr]:GetArrayNum() end)
    f:write("  " .. arr .. " n=" .. tostring(n) .. NL); f:flush()
    for i = 1, (n or 0) do
      step(label .. " " .. arr .. " [" .. i .. "] name")
      local e = nil
      pcall(function() e = m[arr][i] end)
      local nm = "?"
      pcall(function() nm = e.ParameterInfo.Name:ToString() end)
      step(label .. " " .. arr .. " [" .. i .. "] " .. nm .. " value")
      local v = "?"
      if arr == "TextureParameterValues" then
        pcall(function() local t = e.ParameterValue; v = valid(t) and (shortName(t) .. " (" .. className(t) .. ")") or "none" end)
      elseif arr == "ScalarParameterValues" then
        pcall(function() v = string.format("%.4f", e.ParameterValue) end)
      else
        pcall(function() local c = e.ParameterValue; v = string.format("(%.3f, %.3f, %.3f, %.3f)", c.R, c.G, c.B, c.A) end)
      end
      f:write(string.format("    %-48s %s", nm, v) .. NL); f:flush()
    end
  end
end

local function readMaterials()
  step("== F11 front glass material parameters")
  local car, comps = carWindshields()
  if not car then return end
  local f = io.open(DIR .. "windshield-mats-" .. className(car) .. ".txt", "w")
  f:write(os.date("%Y-%m-%d %H:%M:%S") .. "  " .. fullName(car) .. NL)
  for _, c in ipairs(comps) do
    if shortName(c):find("Front", 1, true) then
      local d = nil
      pcall(function() d = c.GlassData[1] end)
      if d then
        for _, k in ipairs({ "InternalGlassMeshComponent", "ExternalGlassMeshComponent", "InternalParticlesMeshComponent" }) do
          local mc = nil
          pcall(function() mc = d[k] end)
          midParams(f, k, mc)
          f:write(NL)
        end
      end
    end
  end
  f:close()
  step("F11 done")
  status = "F11 done: windshield-mats-" .. className(car) .. ".txt"
end

-- 2026-12-09 probe hub: F9-F12 belong to the hub now, so F9/F10/F11 -> F6/F7/F8
-- 2026-12-09 v9: keys from keys.txt / keys-user.txt (AcrKeys, set in the ACR Launcher)
keys_bind("glass", function() if hub_active() then runKey(readMaterials) end end)
keys_bind("fields", function() if hub_active() then runKey(listFields) end end)
keys_bind("values", function() if hub_active() then runKey(readValues) end end)

local function tick()
  if not (hub_active() and hub_overlay()) then
    -- 2026-12-09 crash fix: the text was cleared every tick without checking it still exists; after a stage exit it was
    -- freed (EXCEPTION_ACCESS_VIOLATION in UE4SS). Clear once, only a live on-screen text, then let it go.
    if label.text then
      local ok, live = pcall(function() return label.widget:IsValid() and label.text:IsValid() and label.widget:IsInViewport() end)
      if ok and live then pcall(function() label.text:SetText(FText("")) end) end
      label.widget, label.text = nil, nil
    end
    return
  end
  if labelReady() then
    pcall(function() label.text:SetText(FText("CarFx probe v9 (windscreen): " .. keys_label("fields") .. " fields, " .. keys_label("values") .. " values, " .. keys_label("glass") .. " glass" .. "\r\n" .. status)) end)
  end
end

LoopAsync(config.refresh_ms, function()
  ExecuteInGameThread(function()
    local ok, e = pcall(tick)
    if not ok then log("tick error " .. tostring(e)) end
  end)
  return false
end)

log("v9 + probe hub loaded: " .. keys_label("fields") .. " list windscreen fields, " .. keys_label("values") .. " read values, " .. keys_label("glass") .. " glass parameters (cockpit, wet stage); steps in " .. DIR .. "windshield-steps.txt")
