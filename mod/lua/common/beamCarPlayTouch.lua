-- BeamCarPlay 3D Cockpit Touchscreen Engine (LuaJIT / Lua 5.1)
-- Projects the player's first-person mouse cursor onto the vehicle's exact 3D infotainment
-- screen quad (auto-extracted from stock .dae meshes or calibrated per vehicle), driving
-- ChairPlay touch_x / touch_y / touch_down + wheel_notches directly in 3D!

local M = {}

local ffi = require("ffi")
local bit = require("bit")

pcall(ffi.cdef, [[
  short GetAsyncKeyState(int vKey);
  void* GetForegroundWindow(void);
  unsigned long GetWindowThreadProcessId(void* hWnd, unsigned long* lpdwProcessId);
  unsigned long GetCurrentProcessId(void);
]])

local user32 = nil
local kernel32 = nil
local function ensureWin32()
  if user32 == nil then
    local okU, libU = pcall(ffi.load, "user32")
    user32 = okU and libU or false
  end
  if kernel32 == nil then
    local okK, libK = pcall(ffi.load, "kernel32")
    kernel32 = okK and libK or false
  end
  return user32 and kernel32
end

local CALIB_FILE = "settings/beamCarPlay_touch.json"
local clientOrigin = Point2I(0, 0)

-- Exact millimeter-accurate 3D screen quads in JBeam/DAE rest space (+X=left, +Y=back, +Z=up),
-- extracted directly from stock BeamNG Collada (.dae) mesh vertices and UVs:
--   tl = top-left (u=0, v=0), tr = top-right (u=1, v=0), bl = bottom-left (u=0, v=1)
local STOCK_QUADS = {
  ["@ardente_gps_screen"]   = { tl = {0.0905, -0.5448, 0.9576}, tr = {-0.0905, -0.5448, 0.9576}, bl = {0.0905, -0.5315, 0.8768} },
  ["@vivace_gps_screen"]    = { tl = {0.1096, -0.6020, 1.0721}, tr = {-0.1110, -0.5631, 1.0721}, bl = {0.1115, -0.5912, 0.9466} },
  ["@etk800_screen"]        = { tl = {0.1150, -0.5266, 0.9651}, tr = {-0.0674, -0.5008, 0.9651}, bl = {0.1174, -0.4941, 0.8916} },
  ["@etkc_screen"]          = { tl = {0.0863, -0.4844, 0.8140}, tr = {-0.0822, -0.4380, 0.8071}, bl = {0.0994, -0.4504, 0.7268} },
  ["@bastion_gps_screen"]   = { tl = {0.1008, -0.6799, 0.9742}, tr = {-0.1020, -0.6799, 0.9742}, bl = {0.1008, -0.6572, 0.8928} },
  ["@scintilla_gps_screen"] = { tl = {0.0602, -0.6041, 0.7349}, tr = {-0.0332, -0.6059, 0.7369}, bl = {0.0567, -0.5173, 0.6401} },
  ["@van_gps_screen"]       = { tl = {0.0646, -0.8252, 1.3375}, tr = {-0.0646, -0.8252, 1.3375}, bl = {0.0646, -0.8129, 1.2089} },
}

-- Fallback generic center-console quad for modded / uncatalogued cars (easily nudged in Settings)
local DEFAULT_QUAD = {
  tl = { 0.095, -0.560, 0.960 },
  tr = {-0.095, -0.560, 0.960 },
  bl = { 0.095, -0.545, 0.865 }
}

local customQuads = {}
local loadedCustom = false

-- Per-vehicle refNodes geometry reported from Vehicle Lua
local vehRefInfo = {}

-- Runtime touch tracking state
local touchActive = false      -- true while a touch started on the 3D screen is held down
local prevMouseDown = false
local lastCursorVisible = false
local lastSentU = -1
local lastSentV = -1
local lastTouchSendTime = 0
local lastCursorSendTime = 0

local function cloneQuad(q)
  return {
    tl = { q.tl[1], q.tl[2], q.tl[3] },
    tr = { q.tr[1], q.tr[2], q.tr[3] },
    bl = { q.bl[1], q.bl[2], q.bl[3] }
  }
end

local function loadCustomQuads()
  if loadedCustom then return end
  loadedCustom = true
  if FS and FS.fileExists and FS:fileExists(CALIB_FILE) then
    local ok, data = pcall(jsonReadFile, CALIB_FILE)
    if ok and type(data) == "table" then
      customQuads = data
    end
  end
end

local function saveCustomQuads()
  if jsonWriteFile then
    pcall(jsonWriteFile, CALIB_FILE, customQuads, true)
  end
end

local function screenKey(vehName, material)
  if material and material ~= "" and STOCK_QUADS[material] then
    return material
  end
  return tostring(vehName or "unknown") .. "|" .. tostring(material or "@screen_gps")
end

local function getQuadFor(vehName, material)
  loadCustomQuads()
  local key = screenKey(vehName, material)
  if customQuads[key] then
    return customQuads[key], key, true
  end
  if material and STOCK_QUADS[material] then
    return STOCK_QUADS[material], key, false
  end
  return DEFAULT_QUAD, key, false
end

local function setVehicleRefInfo(vehId, refInfo)
  if not vehId or type(refInfo) ~= "table" then return end
  if refInfo.refId == nil or refInfo.leftId == nil or refInfo.backId == nil then return end
  if not refInfo.refPos or not refInfo.leftPos or not refInfo.backPos then return end

  -- Precompute JBeam/DAE orthonormal basis at rest
  local jOrigin = vec3(refInfo.refPos[1], refInfo.refPos[2], refInfo.refPos[3])
  local jLeft = vec3(refInfo.leftPos[1], refInfo.leftPos[2], refInfo.leftPos[3]) - jOrigin
  local jBack0 = vec3(refInfo.backPos[1], refInfo.backPos[2], refInfo.backPos[3]) - jOrigin
  if jLeft:length() < 1e-4 or jBack0:length() < 1e-4 then return end
  jLeft:normalize()
  jBack0:normalize()
  local jUp = jLeft:cross(jBack0)
  if jUp:length() < 1e-4 then return end
  jUp:normalize()
  local jBack = jUp:cross(jLeft)
  jBack:normalize()

  vehRefInfo[vehId] = {
    refId = refInfo.refId,
    leftId = refInfo.leftId,
    backId = refInfo.backId,
    jOrigin = jOrigin,
    jLeft = jLeft,
    jBack = jBack,
    jUp = jUp
  }
end

-- Transform a JBeam/DAE 3D point {x, y, z} into live world coordinates using the vehicle's exact physical refNodes
local function daePointToWorld(veh, ref, pt)
  local vPos = veh:getPosition()
  local p = vec3(pt[1], pt[2], pt[3])

  if ref then
    local rel = p - ref.jOrigin
    local dx = rel:dot(ref.jLeft)
    local dy = rel:dot(ref.jBack)
    local dz = rel:dot(ref.jUp)

    local nRef = veh:getNodePosition(ref.refId)
    local nLeft = veh:getNodePosition(ref.leftId)
    local nBack = veh:getNodePosition(ref.backId)
    local wOrigin = vPos + nRef
    local wLeft = nLeft - nRef
    local wBack0 = nBack - nRef
    if wLeft:length() > 1e-4 and wBack0:length() > 1e-4 then
      wLeft:normalize()
      wBack0:normalize()
      local wUp = wLeft:cross(wBack0)
      if wUp:length() > 1e-4 then
        wUp:normalize()
        local wBack = wUp:cross(wLeft)
        wBack:normalize()
        return wOrigin + wLeft * dx + wBack * dy + wUp * dz
      end
    end
  end

  -- Fallback using vehicle direction vectors if refNodes haven't reported yet
  local vFwd = veh:getDirectionVector()
  local vUp = veh:getDirectionVectorUp()
  vFwd:normalize()
  vUp:normalize()
  local vLeft = vUp:cross(vFwd)
  vLeft:normalize()
  local vBack = -vFwd
  return vPos + vLeft * p.x + vBack * p.y + vUp * p.z
end

local function isGameWindowForeground()
  if not ensureWin32() then return true end
  local ok, res = pcall(function()
    local hwnd = user32.GetForegroundWindow()
    if hwnd == nil then return false end
    local pidOut = ffi.new("unsigned long[1]")
    user32.GetWindowThreadProcessId(hwnd, pidOut)
    return pidOut[0] == kernel32.GetCurrentProcessId()
  end)
  if ok then return res end
  return true
end

local function isCtrlHeld()
  if not ensureWin32() then return false end
  local ok, held = pcall(function()
    return bit.band(user32.GetAsyncKeyState(0x11), 0x8000) ~= 0
  end)
  return ok and held or false
end

local function isLeftMouseDown()
  if not isGameWindowForeground() then return false end
  -- 1. Check Win32 user32 key state (works even when ImGui editor is closed)
  if ensureWin32() then
    local ok, down = pcall(function()
      return bit.band(user32.GetAsyncKeyState(0x01), 0x8000) ~= 0
    end)
    if ok then return down end
  end
  -- 2. Fallback to ImGui
  if ui_imgui and ui_imgui.IsMouseDown then
    local ok2, d2 = pcall(function() return ui_imgui.IsMouseDown(0) end)
    if ok2 then return d2 end
  end
  return false
end

local function getCursorRay()
  -- Respect BeamNG's mouse lock, cursor visibility, CEF UI focus, and Ctrl (Node Grabber)
  if core_vehicleTriggers and core_vehicleTriggers.state then
    if core_vehicleTriggers.state.mouseLocked then return nil end
    if core_vehicleTriggers.state.cursorVisibility == false then return nil end
    if core_vehicleTriggers.state.cefMouseCaptured then return nil end
  end
  if type(getCEFFocusMouse) == "function" and getCEFFocusMouse() == true then
    return nil
  end
  if isCtrlHeld() then
    return nil
  end
  if not isGameWindowForeground() then
    return nil
  end

  -- 1. Preferred: BeamNG's native C++ main-view camera mouse ray (handles single-player, fullscreen, DPI scaling cleanly)
  if type(getCameraMouseRayPosDir) == "function" then
    local ok, pos, dir = getCameraMouseRayPosDir()
    if ok and pos and dir then
      return pos, dir
    end
  end
  if type(getCameraMouseRay) == "function" then
    local ray = getCameraMouseRay()
    if ray and ray.pos and ray.dir then
      return ray.pos, ray.dir
    end
  end

  -- 2. Fallback: explicit RenderView unprojection (split-screen / secondary views)
  local canvas = scenetree.findObject("Canvas")
  if not canvas or not canvas.getCursorPosXY or not canvas.getWindowClientSizeXY or not canvas.clientToScreenXY then
    return nil
  end

  local cursorX, cursorY = canvas:getCursorPosXY()
  local clientW, clientH = canvas:getWindowClientSizeXY()
  local originX, originY = canvas:clientToScreenXY(clientOrigin)
  if not cursorX or cursorX < 0 or not clientW or clientW <= 0 or clientH <= 0 or not originX then
    return nil
  end

  local localX = cursorX - originX
  local localY = cursorY - originY
  if localX < 0 or localY < 0 or localX > clientW or localY > clientH then
    return nil
  end

  local ctxId = (core_camera and core_camera.getContextIdForPlayer and core_camera.getContextIdForPlayer(0)) or "main"
  local rv = RenderViewManagerInstance and RenderViewManagerInstance:getView(ctxId)
  if not rv or not rv.getUnprojectedRayPosDir then return nil end

  local viewX, viewY = localX, localY
  if rv.compositeRect and rv.compositeRect.point and rv.compositeRect.extent then
    local r = rv.compositeRect
    viewX = localX - r.point.x
    viewY = localY - r.point.y
    if viewX < 0 or viewY < 0 or viewX > r.extent.x or viewY > r.extent.y then
      return nil
    end
  end

  local ok, pos, dir = rv:getUnprojectedRayPosDir(viewX, viewY)
  if not ok or not pos or not dir then return nil end
  return pos, dir
end

-- Ray-plane intersection with parallelogram (tl, tr, bl) -> returns hit, u, v, t, hitWorld
local function intersectQuad(rayPos, rayDir, wTL, wTR, wBL)
  local eRight = wTR - wTL
  local eDown  = wBL - wTL
  local normal = eRight:cross(eDown)
  local nLen = normal:length()
  if nLen < 1e-6 then return false end

  -- Front-face only: normal = eRight x eDown points forward into the dash (-Y), so rayDir.dot(normal) > 0 from driver/cabin side
  local denom = rayDir:dot(normal)
  if denom <= 1e-6 then return false end

  local t = (wTL - rayPos):dot(normal) / denom
  if t <= 0.04 or t > 2.2 then return false end

  local hitPt = rayPos + rayDir * t
  local rel = hitPt - wTL

  -- Solve 2x2 least squares for (u, v) in P = wTL + u*eRight + v*eDown (handles non-rectangular quads too!)
  local a = eRight:dot(eRight)
  local b = eRight:dot(eDown)
  local c = eDown:dot(eDown)
  local d = rel:dot(eRight)
  local e = rel:dot(eDown)
  local det = a * c - b * b
  if math.abs(det) < 1e-9 then return false end

  local u = (d * c - b * e) / det
  local v = (a * e - b * d) / det
  return true, u, v, t, hitPt
end

local function drawDebugQuad(wTL, wTR, wBL, wBR, hitPt, inside, down)
  if not debugDrawer or not debugDrawer.drawLine then return end
  local col = down and ColorF(0.1, 0.6, 1.0, 1.0) or (inside and ColorF(0.2, 1.0, 0.35, 1.0) or ColorF(1.0, 0.85, 0.15, 0.95))
  debugDrawer:drawLine(wTL, wTR, col)
  debugDrawer:drawLine(wTR, wBR, col)
  debugDrawer:drawLine(wBR, wBL, col)
  debugDrawer:drawLine(wBL, wTL, col)
  -- Diagonal + top-edge marker so orientation is obvious
  debugDrawer:drawLine(wTL, wBR, ColorF(col.r, col.g, col.b, 0.35))
  if debugDrawer.drawSphere then
    debugDrawer:drawSphere(wTL, 0.004, ColorF(1, 0.2, 0.2, 1))
    debugDrawer:drawSphere(wTR, 0.004, ColorF(0.2, 1, 0.2, 1))
    debugDrawer:drawSphere(wBL, 0.004, ColorF(0.2, 0.5, 1, 1))
    if hitPt and inside then
      debugDrawer:drawSphere(hitPt, down and 0.006 or 0.004, ColorF(0.1, 0.7, 1.0, 1))
    end
  end
end

local function nudgeQuad(vehName, material, axis, delta)
  local base, key = getQuadFor(vehName, material)
  local q = cloneQuad(base)
  local d = tonumber(delta) or 0

  if axis == "x" then
    q.tl[1] = q.tl[1] + d; q.tr[1] = q.tr[1] + d; q.bl[1] = q.bl[1] + d
  elseif axis == "y" then
    q.tl[2] = q.tl[2] + d; q.tr[2] = q.tr[2] + d; q.bl[2] = q.bl[2] + d
  elseif axis == "z" then
    q.tl[3] = q.tl[3] + d; q.tr[3] = q.tr[3] + d; q.bl[3] = q.bl[3] + d
  elseif axis == "w" then
    -- Expand/shrink width symmetrically around screen center
    local ex = (q.tr[1] - q.tl[1])
    local ey = (q.tr[2] - q.tl[2])
    local ez = (q.tr[3] - q.tl[3])
    local len = math.sqrt(ex * ex + ey * ey + ez * ez)
    if len > 1e-4 then
      local s = (d * 0.5) / len
      q.tl[1] = q.tl[1] - ex * s; q.tl[2] = q.tl[2] - ey * s; q.tl[3] = q.tl[3] - ez * s
      q.bl[1] = q.bl[1] - ex * s; q.bl[2] = q.bl[2] - ey * s; q.bl[3] = q.bl[3] - ez * s
      q.tr[1] = q.tr[1] + ex * s; q.tr[2] = q.tr[2] + ey * s; q.tr[3] = q.tr[3] + ez * s
    end
  elseif axis == "h" then
    -- Expand/shrink height symmetrically around screen center
    local ex = (q.bl[1] - q.tl[1])
    local ey = (q.bl[2] - q.tl[2])
    local ez = (q.bl[3] - q.tl[3])
    local len = math.sqrt(ex * ex + ey * ey + ez * ez)
    if len > 1e-4 then
      local s = (d * 0.5) / len
      q.tl[1] = q.tl[1] - ex * s; q.tl[2] = q.tl[2] - ey * s; q.tl[3] = q.tl[3] - ez * s
      q.tr[1] = q.tr[1] - ex * s; q.tr[2] = q.tr[2] - ey * s; q.tr[3] = q.tr[3] - ez * s
      q.bl[1] = q.bl[1] + ex * s; q.bl[2] = q.bl[2] + ey * s; q.bl[3] = q.bl[3] + ez * s
    end
  end

  customQuads[key] = q
  saveCustomQuads()
  return q
end

local function resetQuad(vehName, material)
  loadCustomQuads()
  local _, key = getQuadFor(vehName, material)
  customQuads[key] = nil
  saveCustomQuads()
end

local function hasPresetFor(material)
  return material ~= nil and STOCK_QUADS[material] ~= nil
end

-- Main per-frame update called from beamCarPlay.lua onUpdate
-- callbacks = { sendTouch(u, v, down), sendWheel(delta), updateCursor(mat, u, v, vis, down) }
local function update(veh, material, opts, callbacks)
  if not veh or not material or material == "" then
    if touchActive and callbacks.sendTouch then
      touchActive = false
      callbacks.sendTouch(math.max(0, math.min(1, lastSentU)), math.max(0, math.min(1, lastSentV)), false)
    end
    return
  end

  local vid = veh:getID()
  local vehName = veh:getJBeamFilename() or ""
  local quad = getQuadFor(vehName, material)
  local ref = vehRefInfo[vid]

  local wTL = daePointToWorld(veh, ref, quad.tl)
  local wTR = daePointToWorld(veh, ref, quad.tr)
  local wBL = daePointToWorld(veh, ref, quad.bl)
  local wBR = wTR + (wBL - wTL)

  local rayPos, rayDir = getCursorRay()
  local hit, u, v, t, hitPt = false, 0, 0, 0, nil
  local inside = false

  if rayPos and rayDir then
    hit, u, v, t, hitPt = intersectQuad(rayPos, rayDir, wTL, wTR, wBL)
    if hit and u >= 0 and u <= 1 and v >= 0 and v <= 1 then
      inside = true
    end
  end

  if opts.showTouchFrame then
    drawDebugQuad(wTL, wTR, wBL, wBR, hitPt, inside, touchActive)
  end

  if not opts.touch3d then
    if touchActive and callbacks.sendTouch then
      touchActive = false
      callbacks.sendTouch(0.5, 0.5, false)
    end
    if lastCursorVisible and callbacks.updateCursor then
      lastCursorVisible = false
      callbacks.updateCursor(material, 0, 0, false, false)
    end
    return
  end

  local now = os.clock()
  local mouseDown = isLeftMouseDown()
  local justPressed = mouseDown and not prevMouseDown
  local justReleased = (not mouseDown) and prevMouseDown
  prevMouseDown = mouseDown

  -- Start touch ONLY on a fresh click inside the 3D screen (so dragging outside into screen doesn't accidentally click)
  if inside and justPressed then
    touchActive = true
    lastSentU = u
    lastSentV = v
    lastTouchSendTime = now
    if callbacks.sendTouch then callbacks.sendTouch(u, v, true) end
  elseif touchActive and mouseDown then
    -- Continue drag smoothly (clamped to [0..1] even if finger drifts slightly off screen edge)
    local cu = hit and math.max(0, math.min(1, u)) or lastSentU
    local cv = hit and math.max(0, math.min(1, v)) or lastSentV
    if (now - lastTouchSendTime) >= 0.022 and (math.abs(cu - lastSentU) > 0.002 or math.abs(cv - lastSentV) > 0.002) then
      lastSentU = cu
      lastSentV = cv
      lastTouchSendTime = now
      if callbacks.sendTouch then callbacks.sendTouch(cu, cv, true) end
    end
  elseif touchActive and (justReleased or not mouseDown) then
    touchActive = false
    local cu = hit and math.max(0, math.min(1, u)) or lastSentU
    local cv = hit and math.max(0, math.min(1, v)) or lastSentV
    if callbacks.sendTouch then callbacks.sendTouch(cu, cv, false) end
  end

  -- Mouse wheel over 3D CarPlay screen turns the CarPlay knob!
  if inside and ui_imgui and ui_imgui.GetIO then
    local okW, wheel = pcall(function() return ui_imgui.GetIO().MouseWheel end)
    if okW and type(wheel) == "number" and math.abs(wheel) >= 0.5 then
      if callbacks.sendWheel then
        callbacks.sendWheel(wheel > 0 and -1 or 1)
      end
    end
  end

  -- Render tactile fingertip dot right ON the 3D CarPlay screen
  local showDot = inside or touchActive
  if showDot then
    local du = inside and u or lastSentU
    local dv = inside and v or lastSentV
    if (not lastCursorVisible) or (now - lastCursorSendTime) >= 0.033 then
      lastCursorVisible = true
      lastCursorSendTime = now
      if callbacks.updateCursor then callbacks.updateCursor(material, du, dv, true, touchActive) end
    end
  elseif lastCursorVisible then
    lastCursorVisible = false
    if callbacks.updateCursor then callbacks.updateCursor(material, 0, 0, false, false) end
  end
end

local function releaseTouch(sendTouchCb)
  if touchActive then
    touchActive = false
    if sendTouchCb then
      sendTouchCb(math.max(0, math.min(1, lastSentU)), math.max(0, math.min(1, lastSentV)), false)
    end
  end
  prevMouseDown = false
  lastCursorVisible = false
end

M.setVehicleRefInfo = setVehicleRefInfo
M.nudgeQuad = nudgeQuad
M.resetQuad = resetQuad
M.hasPresetFor = hasPresetFor
M.releaseTouch = releaseTouch
M.update = update

return M
