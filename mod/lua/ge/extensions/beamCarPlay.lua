-- BeamCarPlay Game Engine Extension (LuaJIT / Lua 5.1)
-- Bridges BeamNG.drive telemetry, 3D dashboard screen overlay, camera spatial head pose,
-- native steering-wheel/keyboard controls, AND live CarPlay video frames directly via
-- LuaSocket -> veh:queueJSUITexture + guihooks (zero CEF external network requests!).

local M = {}

package.loaded["beamCarPlayTouch"] = nil
local touch3d = require("beamCarPlayTouch")

local BRIDGE_HOST = "127.0.0.1"
local BRIDGE_UDP_PORT = 28766
local BRIDGE_TCP_VIDEO_PORT = 28767
local BRIDGE_HTTP_PORT = 28765

local udp = nil
local frameTcp = nil
local frameBuf = ""
local lastFrameB64 = nil
local tcpRetryAccum = 0
local frameConnected = false

local origRequestVehicleDashboardMap = nil
local hookInstalled = false

-- Per-vehicle discovered navigation screen info
local vehicleScreens = {}
-- Latest telemetry snapshot pushed from the active player vehicle's Vehicle Lua
local vehTelemetry = {}

local options = {
  enabled = true,
  touch3d = true,
  showTouchFrame = false,
  reverseCamera = true,
  damageEffects = true,
  ignitionSync = true,
  autoTheme = true,
  spatialAudio = true,
  gpsEnabled = true,
  gpsPreset = "auto",
  forceGcj02 = false,
  autoPlay = false,
  displayOverride = false
}

local bridgeStatus = {
  bridgeConnected = false,
  lastReplyTime = 0,
  cpAlive = false,
  cpState = 0,
  cpScreen = 0,
  cpW = 0,
  cpH = 0,
  cpFps = 0,
  real = false,
  lat = 37.7749,
  lon = -122.4194
}

local lastCpScreen = 0
local sendAccum = 0
local uiPushAccum = 0
local activeVehId = -1
local hudVisible = false
local frameDeliveredToVeh = {}
local calibratedSeatLocal = {}

local function safeNum(v, def)
  if type(v) == "number" and v == v and v ~= math.huge and v ~= -math.huge then
    return v
  end
  return def or 0
end

local function ensureUdp()
  if udp then return true end
  if not socket or not socket.udp then return false end
  local s = socket.udp()
  if not s then return false end
  s:settimeout(0)
  udp = s
  return true
end

local function sendUdpTable(tbl)
  if not ensureUdp() then return false end
  local ok, payload = pcall(jsonEncode, tbl)
  if not ok or not payload then return false end
  local sent = udp:sendto(payload, BRIDGE_HOST, BRIDGE_UDP_PORT)
  return sent ~= nil
end

local function closeFrameTcp()
  if frameTcp then
    pcall(function() frameTcp:close() end)
    frameTcp = nil
  end
  frameBuf = ""
  frameConnected = false
end

local function ensureFrameTcp(dt)
  if frameTcp then return true end
  tcpRetryAccum = tcpRetryAccum + (dt or 0.016)
  if tcpRetryAccum < 1.0 then return false end
  tcpRetryAccum = 0

  if not socket or not socket.tcp then return false end
  local c = socket.tcp()
  if not c then return false end
  c:settimeout(0.02)
  local ok = c:connect(BRIDGE_HOST, BRIDGE_TCP_VIDEO_PORT)
  if not ok then
    pcall(function() c:close() end)
    return false
  end
  c:settimeout(0)
  pcall(function() c:setoption("tcp-nodelay", true) end)
  frameTcp = c
  frameBuf = ""
  frameConnected = true
  log("I", "beamCarPlay", "Connected to Bridge Lua TCP video stream on port " .. tostring(BRIDGE_TCP_VIDEO_PORT))
  return true
end

local function getPlayerVeh()
  if be and be.getPlayerVehicle then
    return be:getPlayerVehicle(0)
  end
  return getPlayerVehicle and getPlayerVehicle(0) or nil
end

local function pushFrameToActiveDisplays(b64)
  if not b64 or #b64 < 64 then return end
  local veh = getPlayerVeh()
  if veh and options.enabled then
    local vid = veh:getID()
    local scr = vehicleScreens[vid]
    if scr and scr.material and scr.material ~= "" then
      veh:queueJSUITexture(
        scr.material,
        'if(window.beamCarPlay&&window.beamCarPlay.drawBase64){window.beamCarPlay.drawBase64("' .. b64 .. '");}'
      )
      frameDeliveredToVeh[vid] = true
    end
  end
  if hudVisible and guihooks and guihooks.trigger then
    guihooks.trigger("BeamCarPlayFrame", b64)
  end
end

local function setHudVisible(vis)
  hudVisible = vis == true
  if hudVisible and lastFrameB64 and guihooks and guihooks.trigger then
    guihooks.trigger("BeamCarPlayFrame", lastFrameB64)
  end
end

local function pollFrameTcp(dt)
  if not ensureFrameTcp(dt) then return end

  local gotNewData = false
  for _ = 1, 16 do
    local chunk, err, partial = frameTcp:receive(65536)
    local data = chunk or partial
    if data and #data > 0 then
      frameBuf = frameBuf .. data
      gotNewData = true
      -- Guard against runaway buffer on corrupt stream
      if #frameBuf > 512 * 1024 then
        frameBuf = ""
      end
    end
    if err == "closed" then
      closeFrameTcp()
      return
    end
    if not chunk then break end
  end

  if not gotNewData then return end

  -- Extract ONLY the latest complete line (drops stale frames if game hiccupped -> minimal latency)
  local lastNl = nil
  local prevNl = nil
  local pos = 1
  while true do
    local found = string.find(frameBuf, "\n", pos, true)
    if not found then break end
    prevNl = lastNl
    lastNl = found
    pos = found + 1
  end

  if lastNl then
    local startIdx = prevNl and (prevNl + 1) or 1
    local latestLine = string.sub(frameBuf, startIdx, lastNl - 1)
    frameBuf = string.sub(frameBuf, lastNl + 1)
    if #latestLine > 64 then
      lastFrameB64 = latestLine
      pushFrameToActiveDisplays(latestLine)
    end
  end
end

local function initVehicleExtension(veh, hintMaterial, forceReload)
  if not veh then return end
  local vid = veh:getID()
  local matArg = hintMaterial and string.format("%q", tostring(hintMaterial)) or "nil"
  local loadStmt = forceReload
    and "if extensions.beamCarPlayVeh then extensions.reload('beamCarPlayVeh') else extensions.load('beamCarPlayVeh') end"
    or "extensions.load('beamCarPlayVeh')"
  local cmd = string.format(
    "%s; if extensions.beamCarPlayVeh then extensions.beamCarPlayVeh.configure(%s, %s, %s) end",
    loadStmt,
    matArg,
    options.enabled and "true" or "false",
    serialize({
      reverseCamera = options.reverseCamera,
      damageEffects = options.damageEffects,
      ignitionSync = options.ignitionSync
    })
  )
  veh:queueLuaCommand(cmd)
  activeVehId = vid
end

local function onVehicleScreenDiscovered(vehId, materialName, origHtml, origW, origH, active, refInfo)
  if not vehId then return end
  vehicleScreens[vehId] = {
    material = materialName or "",
    origHtml = origHtml or "",
    origW = origW or 256,
    origH = origH or 128,
    active = active == true,
    hasTouchPreset = touch3d.hasPresetFor(materialName)
  }
  if refInfo then
    touch3d.setVehicleRefInfo(vehId, refInfo)
  end
  log("I", "beamCarPlay", string.format("Vehicle %d screen discovered: %s (active=%s, preset=%s)",
    vehId, tostring(materialName), tostring(active), tostring(vehicleScreens[vehId].hasTouchPreset)))
  if lastFrameB64 and active == true then
    pushFrameToActiveDisplays(lastFrameB64)
  end
end

local function onVehicleTelemetry(vehId, data)
  if type(data) ~= "table" then return end
  data._vehId = vehId
  data._time = os.clock()
  vehTelemetry = data
end

local function applyScreenModeToVehicle(veh, enabled)
  if not veh then return end
  local cmd = string.format(
    "extensions.load('beamCarPlayVeh'); if extensions.beamCarPlayVeh then extensions.beamCarPlayVeh.setCarPlayActive(%s) end",
    enabled and "true" or "false"
  )
  veh:queueLuaCommand(cmd)
  if enabled and lastFrameB64 then
    pushFrameToActiveDisplays(lastFrameB64)
  end
end

local function pushOverlayOptionsToVehicle(veh)
  if not veh then return end
  local cmd = string.format(
    "if extensions.beamCarPlayVeh then extensions.beamCarPlayVeh.setOverlayOptions(%s) end",
    serialize({
      reverseCamera = options.reverseCamera,
      damageEffects = options.damageEffects,
      ignitionSync = options.ignitionSync
    })
  )
  veh:queueLuaCommand(cmd)
end

local function getState()
  local veh = getPlayerVeh()
  local vid = veh and veh:getID() or -1
  local scr = vehicleScreens[vid]
  local now = os.clock()
  local connected = (bridgeStatus.bridgeConnected and (now - bridgeStatus.lastReplyTime < 2.5)) or frameConnected
  return {
    options = options,
    httpPort = BRIDGE_HTTP_PORT,
    udpPort = BRIDGE_UDP_PORT,
    vehicleId = vid,
    vehicleName = veh and veh:getJBeamFilename() or "",
    levelName = getCurrentLevelIdentifier and getCurrentLevelIdentifier() or "",
    screen = scr or { material = "", active = false },
    bridge = {
      connected = connected,
      videoConnected = frameConnected,
      cpAlive = connected and bridgeStatus.cpAlive or false,
      cpState = connected and bridgeStatus.cpState or 0,
      cpScreen = connected and bridgeStatus.cpScreen or 0,
      cpW = bridgeStatus.cpW,
      cpH = bridgeStatus.cpH,
      cpFps = bridgeStatus.cpFps,
      real = connected and bridgeStatus.real or false,
      lat = bridgeStatus.lat,
      lon = bridgeStatus.lon
    },
    telemetry = {
      speedKmh = math.abs(safeNum(vehTelemetry.spd, 0) * 3.6),
      rpm = safeNum(vehTelemetry.rpm, 0),
      gear = safeNum(vehTelemetry.gear, 0),
      ignition = safeNum(vehTelemetry.ign, 2),
      reverse = vehTelemetry.rev == true,
      damage = safeNum(vehTelemetry.dmg, 0),
      gForce = safeNum(vehTelemetry.g, 0)
    }
  }
end

local function getLastFrame()
  return lastFrameB64 or ""
end

local function broadcastUiState()
  if guihooks and guihooks.trigger then
    guihooks.trigger("BeamCarPlayState", getState())
  end
end

local function toggleCarPlayScreen(forceState)
  if type(forceState) == "boolean" then
    options.enabled = forceState
  else
    options.enabled = not options.enabled
  end
  local veh = getPlayerVeh()
  if veh then
    applyScreenModeToVehicle(veh, options.enabled)
  end
  sendUdpTable({
    type = "control",
    action = "pulse",
    name = options.enabled and "carplay" or "car",
    ms = 80
  })
  broadcastUiState()
  return getState()
end

local function setOptions(patch)
  if type(patch) ~= "table" then return getState() end
  local prevEnabled = options.enabled
  for k, v in pairs(patch) do
    if options[k] ~= nil then
      options[k] = v
    end
  end

  local veh = getPlayerVeh()
  if veh then
    if options.enabled ~= prevEnabled then
      applyScreenModeToVehicle(veh, options.enabled)
    end
    pushOverlayOptionsToVehicle(veh)
  end

  sendUdpTable({
    type = "config",
    gpsEnabled = options.gpsEnabled,
    gpsPreset = options.gpsPreset,
    forceGcj02 = options.forceGcj02,
    autoTheme = options.autoTheme,
    spatialAudio = options.spatialAudio,
    autoPlay = options.autoPlay,
    displayOverride = options.displayOverride
  })

  broadcastUiState()
  return getState()
end

local function sendButton(name, down)
  sendUdpTable({ type = "control", action = "button", name = tostring(name), down = down == true })
end

local function pulseButton(name)
  sendUdpTable({ type = "control", action = "pulse", name = tostring(name), ms = 90 })
end

local function sendKnob(delta)
  sendUdpTable({ type = "control", action = "knob", delta = tonumber(delta) or 0 })
end

local function sendVolume(delta)
  sendUdpTable({ type = "control", action = "volume", delta = tonumber(delta) or 0 })
end

local function sendZoom(delta)
  sendUdpTable({ type = "control", action = "zoom", delta = tonumber(delta) or 0 })
end

local function sendWheel(delta)
  sendUdpTable({ type = "control", action = "wheel", delta = tonumber(delta) or 0 })
end

local function sendTouch(x, y, down)
  sendUdpTable({
    type = "control",
    action = "touch",
    x = tonumber(x) or 0.5,
    y = tonumber(y) or 0.5,
    down = down == true
  })
end

local function launchChairPlay()
  sendUdpTable({ type = "control", action = "launch_chairplay" })
  return true
end

local function setupChairPlay()
  sendUdpTable({ type = "control", action = "setup_chairplay" })
  return true
end

local function enableSwipeTouch()
  sendUdpTable({ type = "control", action = "set_touch_swipe" })
  return true
end

local function nudgeTouchQuad(axis, delta)
  local veh = getPlayerVeh()
  if not veh then return false end
  local scr = vehicleScreens[veh:getID()]
  if not scr or not scr.material or scr.material == "" then return false end
  touch3d.nudgeQuad(veh:getJBeamFilename() or "", scr.material, tostring(axis), tonumber(delta) or 0)
  return true
end

local function resetTouchQuad()
  local veh = getPlayerVeh()
  if not veh then return false end
  local scr = vehicleScreens[veh:getID()]
  if not scr or not scr.material or scr.material == "" then return false end
  touch3d.resetQuad(veh:getJBeamFilename() or "", scr.material)
  return true
end

local function installUiNaviHook()
  if hookInstalled then return end
  if not extensions.isExtensionLoaded or not extensions.isExtensionLoaded("ui_uinavi") then
    return
  end
  if not extensions.ui_uinavi or not extensions.ui_uinavi.requestVehicleDashboardMap then
    return
  end
  origRequestVehicleDashboardMap = extensions.ui_uinavi.requestVehicleDashboardMap
  extensions.ui_uinavi.requestVehicleDashboardMap = function(dashboard, initmap, vehId)
    local res = origRequestVehicleDashboardMap(dashboard, initmap, vehId)
    local targetVeh = vehId and scenetree.findObjectById(vehId) or getPlayerVeh()
    if targetVeh and dashboard then
      local vid = targetVeh:getID()
      if not vehicleScreens[vid] then
        vehicleScreens[vid] = { material = dashboard, active = false }
      else
        vehicleScreens[vid].material = dashboard
      end
      local playerVeh = getPlayerVeh()
      if playerVeh and playerVeh:getID() == vid and options.enabled then
        initVehicleExtension(targetVeh, dashboard)
      end
    end
    return res
  end
  hookInstalled = true
  log("I", "beamCarPlay", "Hooked ui_uinavi.requestVehicleDashboardMap cleanly")
end

local function clampVal(x, lo, hi)
  if x < lo then return lo end
  if x > hi then return hi end
  return x
end

local function computeSpatialHeadPose(veh)
  if not options.spatialAudio or not veh or not core_camera or not core_camera.getPosition then
    return nil
  end
  local camPos = core_camera.getPosition()
  local camFwd = core_camera.getForward and core_camera.getForward() or nil
  local camUp = core_camera.getUp and core_camera.getUp() or nil
  if not camPos or not camFwd or not camUp then return nil end

  local vPos = veh:getPosition()
  local vFwd = veh:getDirectionVector()
  local vUp = veh:getDirectionVectorUp()
  if not vPos or not vFwd or not vUp then return nil end

  vFwd:normalize()
  vUp:normalize()
  local vRight = vFwd:cross(vUp)
  if vRight:length() < 1e-4 then return nil end
  vRight:normalize()

  local vid = veh:getID()
  local camName = ""
  if core_camera.getActiveCamName then
    camName = string.lower(tostring(core_camera.getActiveCamName() or ""))
  end
  local isInterior = (camName == "driver" or string.sub(camName, 1, 8) == "occupant")

  -- Express camera position in vehicle local cab axes: x = right, y = up, z = back (-vFwd)
  local relRaw = camPos - vPos
  local rawX = relRaw:dot(vRight)
  local rawY = relRaw:dot(vUp)
  local rawZ = -relRaw:dot(vFwd)

  -- Auto-calibrate the vehicle's exact driver seat head origin the first time interior camera is active!
  if isInterior and not calibratedSeatLocal[vid] then
    calibratedSeatLocal[vid] = { x = rawX, y = rawY, z = rawZ }
  end

  local seat = calibratedSeatLocal[vid]
  local hx, hy, hz
  if isInterior then
    -- Guaranteed inside the cabin box -> full volume, zero outside-door muffling, pure door-speaker HRTF stereo!
    if seat then
      hx = clampVal(rawX - seat.x, -0.25, 0.25)
      hy = clampVal(rawY - seat.y, -0.20, 0.18)
      hz = clampVal(rawZ - seat.z, -0.25, 0.25)
    else
      hx, hy, hz = 0, 0, 0
    end
  else
    -- Outside camera (orbit / chase / external / free / unicycle): measure true distance from cabin center
    local ox = seat and seat.x or (vehTelemetry.rhd and 0.36 or -0.36)
    local oy = seat and seat.y or 0.95
    local oz = seat and seat.z or 0.0
    hx = rawX - ox
    hy = rawY - oy
    hz = rawZ - oz
    -- Ensure non-interior chase/orbit cameras never accidentally clip inside the cab box
    local distSq = hx * hx + hy * hy + hz * hz
    if distSq < 1.6 then
      local d = math.sqrt(math.max(distSq, 1e-4))
      local scale = 1.4 / d
      hx, hy, hz = hx * scale, hy * scale, hz * scale
    end
  end

  local hfx = camFwd:dot(vRight)
  local hfy = camFwd:dot(vUp)
  local hfz = -camFwd:dot(vFwd)

  local hux = camUp:dot(vRight)
  local huy = camUp:dot(vUp)
  local huz = -camUp:dot(vFwd)

  return {
    hx = hx, hy = hy, hz = hz,
    hfx = hfx, hfy = hfy, hfz = hfz,
    hux = hux, huy = huy, huz = huz
  }
end

local function pollBridgeUdpReplies()
  if not udp then return end
  for _ = 1, 8 do
    local data = udp:receivefrom(2048)
    if not data then break end
    local ok, parsed = pcall(jsonDecode, data)
    if ok and type(parsed) == "table" then
      bridgeStatus.bridgeConnected = true
      bridgeStatus.lastReplyTime = os.clock()
      bridgeStatus.cpAlive = parsed.cpAlive == true
      bridgeStatus.cpState = tonumber(parsed.cpState) or 0
      bridgeStatus.cpScreen = tonumber(parsed.cpScreen) or 0
      bridgeStatus.cpW = tonumber(parsed.cpW) or 0
      bridgeStatus.cpH = tonumber(parsed.cpH) or 0
      bridgeStatus.cpFps = tonumber(parsed.cpFps) or 0
      bridgeStatus.real = parsed.real == true
      bridgeStatus.lat = tonumber(parsed.lat) or bridgeStatus.lat
      bridgeStatus.lon = tonumber(parsed.lon) or bridgeStatus.lon

      if bridgeStatus.cpAlive and bridgeStatus.cpScreen ~= lastCpScreen then
        lastCpScreen = bridgeStatus.cpScreen
        local wantCarPlay = (bridgeStatus.cpScreen == 0)
        if wantCarPlay ~= options.enabled then
          options.enabled = wantCarPlay
          local veh = getPlayerVeh()
          if veh then applyScreenModeToVehicle(veh, wantCarPlay) end
          broadcastUiState()
        end
      end
    end
  end
end

local function onUpdate(dtReal, dtSim, dtRaw)
  local dt = dtReal or 0.016
  if not hookInstalled then
    installUiNaviHook()
  end

  -- 1. Receive & push live CarPlay video frames over native LuaSocket TCP (zero CEF HTTP/WS blocking!)
  pollFrameTcp(dt)
  pollBridgeUdpReplies()

  -- 1b. 3D Cockpit Touchscreen Raycast (runs every frame for crisp 60Hz drag & hover dot!)
  local playerVehForTouch = getPlayerVeh()
  local tScr = playerVehForTouch and vehicleScreens[playerVehForTouch:getID()] or nil
  if playerVehForTouch and options.enabled and tScr and tScr.material and tScr.material ~= "" then
    touch3d.update(playerVehForTouch, tScr.material, options, {
      sendTouch = sendTouch,
      sendWheel = sendWheel,
      updateCursor = function(mat, u, v, vis, down)
        playerVehForTouch:queueJSUITexture(mat, string.format(
          "if(window.beamCarPlay&&window.beamCarPlay.setCursor){window.beamCarPlay.setCursor(%.4f,%.4f,%s,%s);}",
          u, v, vis and "true" or "false", down and "true" or "false"
        ))
      end
    })
  else
    touch3d.releaseTouch(sendTouch)
  end

  sendAccum = sendAccum + dt
  uiPushAccum = uiPushAccum + dt

  -- Only push cached frame once to a vehicle that hasn't received one yet (avoids redundant 1.2s static spam)
  if lastFrameB64 and options.enabled then
    local veh0 = getPlayerVeh()
    if veh0 then
      local vid0 = veh0:getID()
      if not frameDeliveredToVeh[vid0] and vehicleScreens[vid0] and vehicleScreens[vid0].material ~= "" then
        pushFrameToActiveDisplays(lastFrameB64)
      end
    end
  end

  -- 2. Push vehicle telemetry to Bridge at ~30 Hz
  if sendAccum >= 0.033 then
    sendAccum = 0
    local veh = getPlayerVeh()
    if veh then
      local vid = veh:getID()
      if vid ~= activeVehId then
        local scr = vehicleScreens[vid]
        initVehicleExtension(veh, scr and scr.material or nil)
      end

      local pos = veh:getPosition()
      local fwd = veh:getDirectionVector()
      local hdg = 0
      if fwd then
        hdg = (math.deg(math.atan2(fwd.x, fwd.y)) + 360) % 360
      end

      local tod = 0.25
      if core_environment and core_environment.getTimeOfDay then
        local t = core_environment.getTimeOfDay()
        if type(t) == "table" and type(t.time) == "number" then
          tod = t.time
        end
      end

      local paused = (simTimeAuthority and simTimeAuthority.getPause and simTimeAuthority.getPause()) or false

      local pkt = {
        type = "telemetry",
        level = getCurrentLevelIdentifier and getCurrentLevelIdentifier() or "unknown",
        veh = veh:getJBeamFilename() or "",
        x = pos and pos.x or 0,
        y = pos and pos.y or 0,
        z = pos and pos.z or 0,
        hdg = hdg,
        spd = safeNum(vehTelemetry.spd, 0),
        rpm = safeNum(vehTelemetry.rpm, 0),
        redline = safeNum(vehTelemetry.redline, 7000),
        gear = safeNum(vehTelemetry.gear, 0),
        thr = safeNum(vehTelemetry.thr, 0),
        brk = safeNum(vehTelemetry.brk, 0),
        steer = safeNum(vehTelemetry.steer, 0),
        topSpd = safeNum(vehTelemetry.topSpd, 70),
        paused = paused,
        ign = safeNum(vehTelemetry.ign, 2),
        lights = safeNum(vehTelemetry.lights, 0),
        tod = tod,
        rev = vehTelemetry.rev == true,
        dmg = safeNum(vehTelemetry.dmg, 0),
        g = safeNum(vehTelemetry.g, 0),
        scrOn = options.enabled,
        rhd = vehTelemetry.rhd == true,
        scrW = 640,
        scrH = 360
      }

      local head = computeSpatialHeadPose(veh)
      if head then
        pkt.hx = head.hx; pkt.hy = head.hy; pkt.hz = head.hz
        pkt.hfx = head.hfx; pkt.hfy = head.hfy; pkt.hfz = head.hfz
        pkt.hux = head.hux; pkt.huy = head.huy; pkt.huz = head.huz
      end

      sendUdpTable(pkt)
    end
  end

  if uiPushAccum >= 0.4 then
    uiPushAccum = 0
    broadcastUiState()
  end
end

local function onVehicleSwitched(oldId, newId, player)
  if player and player ~= 0 then return end
  if newId and newId ~= -1 then
    local veh = scenetree.findObjectById(newId)
    if veh then
      local scr = vehicleScreens[newId]
      initVehicleExtension(veh, scr and scr.material or nil)
    end
  end
  broadcastUiState()
end

local function onVehicleSpawned(vehId)
  local playerVeh = getPlayerVeh()
  if playerVeh and playerVeh:getID() == vehId then
    local scr = vehicleScreens[vehId]
    initVehicleExtension(playerVeh, scr and scr.material or nil)
  end
end

local function onVehicleResetted(vehId)
  frameDeliveredToVeh[vehId] = false
  local playerVeh = getPlayerVeh()
  if playerVeh and playerVeh:getID() == vehId then
    -- Ctrl+R resets vehicle Lua VM with the same vehId, so re-init extension cleanly + reset effects
    local scr = vehicleScreens[vehId]
    initVehicleExtension(playerVeh, scr and scr.material or nil)
    playerVeh:queueLuaCommand("if extensions.beamCarPlayVeh then extensions.beamCarPlayVeh.onReset() end")
  end
end

local function onClientPostStartMission()
  local veh = getPlayerVeh()
  if veh then
    initVehicleExtension(veh, nil)
  end
end

local function onExtensionLoaded()
  ensureUdp()
  tcpRetryAccum = 10.0 -- connect immediately on first update
  local veh = getPlayerVeh()
  if veh then
    initVehicleExtension(veh, nil, true)
  end
  setOptions({})
  log("I", "beamCarPlay", "BeamCarPlay GE extension loaded (Lua TCP video + 3D Touch mode)")
end

local function onExtensionUnloaded()
  touch3d.releaseTouch(sendTouch)
  if hookInstalled and extensions.ui_uinavi and origRequestVehicleDashboardMap then
    extensions.ui_uinavi.requestVehicleDashboardMap = origRequestVehicleDashboardMap
    hookInstalled = false
  end
  closeFrameTcp()
  if udp then
    pcall(function() udp:close() end)
    udp = nil
  end
  log("I", "beamCarPlay", "BeamCarPlay GE extension unloaded")
end

M.onExtensionLoaded = onExtensionLoaded
M.onExtensionUnloaded = onExtensionUnloaded
M.onUpdate = onUpdate
M.onVehicleSwitched = onVehicleSwitched
M.onVehicleSpawned = onVehicleSpawned
M.onVehicleResetted = onVehicleResetted
M.onClientPostStartMission = onClientPostStartMission

-- Internal callbacks from Vehicle Lua
M.onVehicleScreenDiscovered = onVehicleScreenDiscovered
M.onVehicleTelemetry = onVehicleTelemetry

-- Public API for UI App & Keybindings
M.getState = getState
M.getLastFrame = getLastFrame
M.setHudVisible = setHudVisible
M.toggleCarPlayScreen = toggleCarPlayScreen
M.setOptions = setOptions
M.sendButton = sendButton
M.pulseButton = pulseButton
M.sendKnob = sendKnob
M.sendVolume = sendVolume
M.sendZoom = sendZoom
M.sendWheel = sendWheel
M.sendTouch = sendTouch
M.launchChairPlay = launchChairPlay
M.setupChairPlay = setupChairPlay
M.enableSwipeTouch = enableSwipeTouch
M.nudgeTouchQuad = nudgeTouchQuad
M.resetTouchQuad = resetTouchQuad

return M
