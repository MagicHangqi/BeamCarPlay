-- BeamCarPlay Vehicle Extension (LuaJIT / Lua 5.1)
-- Injects a non-destructive fullscreen CarPlay overlay into ANY vehicle's existing
-- beamNavigator WebView (@screen_gps, @ardente_gps_screen, @vivace_gps_screen,
-- @etk800_screen, @bastion_gps_screen, etc.). Video frames are pushed directly from
-- GE Lua via veh:queueJSUITexture -> window.beamCarPlay.drawBase64(b64), avoiding
-- BeamNG CEF's OnBeforeResourceLoad network block completely!

local M = {}

local screenInfo = nil
local carPlayActive = false
local overlayOptions = {
  reverseCamera = true,
  damageEffects = true,
  ignitionSync = true
}

local telemetryAccum = 0
local overlayAccum = 0
local injectRetryAccum = 0
local maxImpactG = 0
local crackLevel = 0     -- 0 = clean, 1 = cracked, 2 = shattered/blackout
local prevIgnition = -1
local cachedRedline = 7000
local cachedRhd = false
local discoveredSent = false

-- Self-contained zero-network DOM overlay injected into any vehicle navigation WebView.
local OVERLAY_BOOTSTRAP_JS = [[
(function(){
  if (window.__bcpOverlayV3) return;
  window.__bcpOverlayV3 = true;

  var oldRoot = document.getElementById('bcpRoot');
  if (oldRoot && oldRoot.parentNode) oldRoot.parentNode.removeChild(oldRoot);
  var oldStyle = document.getElementById('bcp-style');
  if (oldStyle && oldStyle.parentNode) oldStyle.parentNode.removeChild(oldStyle);

  var style = document.createElement('style');
  style.id = 'bcp-style';
  style.textContent =
    '#bcpRoot{position:fixed;inset:0;width:100vw;height:100vh;z-index:2147483647;background:#05070c;overflow:hidden;font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",sans-serif;color:#f4f7ff;display:none;}' +
    '#bcpRoot.active{display:block;}' +
    '#bcpCanvas{position:absolute;inset:0;width:100%;height:100%;object-fit:fill;display:block;}' +
    '#bcpOff{position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;background:radial-gradient(circle at 30% 20%,#16223a 0%,#070b14 75%);text-align:center;padding:5%;z-index:5;transition:opacity .25s;}' +
    '#bcpOff.hide{opacity:0;pointer-events:none;}' +
    '#bcpOff .t{font-size:24px;font-weight:700;}' +
    '#bcpOff .s{margin-top:6px;font-size:13px;color:#9db2d3;}' +
    '#bcpBoot{position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;background:#000;z-index:20;opacity:0;pointer-events:none;transition:opacity .3s;}' +
    '#bcpBoot.show{opacity:1;}' +
    '#bcpBoot .t{font-size:26px;font-weight:700;letter-spacing:1.5px;color:#dbeafe;}' +
    '#bcpPwr{position:absolute;inset:0;background:#020305;z-index:30;opacity:0;pointer-events:none;transition:opacity .25s;}' +
    '#bcpPwr.show{opacity:1;}' +
    '#bcpRev{position:absolute;inset:0;background:radial-gradient(circle at 50% 35%,rgba(16,26,40,.88),rgba(5,8,14,.96));z-index:15;opacity:0;pointer-events:none;transition:opacity .15s;}' +
    '#bcpRev.show{opacity:1;}' +
    '#bcpRev .hdr{position:absolute;top:8px;left:12px;right:12px;display:flex;justify-content:space-between;font-size:13px;font-weight:600;}' +
    '#bcpRev .pill{background:rgba(255,69,58,.9);padding:3px 10px;border-radius:6px;}' +
    '#bcpRev .spd{background:rgba(0,0,0,.55);padding:3px 8px;border-radius:6px;color:#d6e2f5;}' +
    '#bcpRev svg{position:absolute;inset:0;width:100%;height:100%;}' +
    '#bcpCrack{position:absolute;inset:0;width:100%;height:100%;z-index:25;opacity:0;pointer-events:none;transition:opacity .12s;}' +
    '#bcpCrack.show{opacity:1;}' +
    '#bcpDead{position:absolute;inset:0;z-index:28;opacity:0;pointer-events:none;background:repeating-linear-gradient(0deg,rgba(255,255,255,.06) 0,rgba(255,255,255,.06) 2px,rgba(0,0,0,.92) 2px,rgba(0,0,0,.92) 5px);display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center;padding:6%;}' +
    '#bcpDead.show{opacity:1;}' +
    '#bcpDead .sos{background:#ff3b30;color:#fff;font-weight:800;font-size:14px;padding:4px 12px;border-radius:99px;margin-bottom:8px;}' +
    '#bcpDead .tt{font-size:20px;font-weight:700;color:#ff6961;}' +
    '#bcpDead .sb{margin-top:4px;font-size:12px;color:#aab7cc;}' +
    '#bcpCur{position:absolute;width:24px;height:24px;margin-left:-12px;margin-top:-12px;border-radius:50%;border:2px solid rgba(255,255,255,0.92);background:rgba(255,255,255,0.24);box-shadow:0 0 10px rgba(0,0,0,0.65);z-index:40;pointer-events:none;opacity:0;transform:scale(1);transition:opacity .08s,transform .06s,background .06s;}' +
    '#bcpCur.vis{opacity:1;}' +
    '#bcpCur.down{background:rgba(10,132,255,0.65);border-color:#fff;transform:scale(0.78);box-shadow:0 0 14px rgba(10,132,255,0.9);}';
  document.head.appendChild(style);

  var root = document.createElement('div');
  root.id = 'bcpRoot';
  root.innerHTML =
    '<canvas id="bcpCanvas" width="640" height="360"></canvas>' +
    '<div id="bcpOff"><div class="t">BeamCarPlay</div><div class="s">正在等待桥接画面流 (Lua TCP)...</div></div>' +
    '<div id="bcpRev"><div class="hdr"><div class="pill">R · 倒车辅助</div><div class="spd" id="bcpRevSpd">0 km/h</div></div>' +
      '<svg viewBox="0 0 960 480" preserveAspectRatio="none">' +
        '<line x1="250" y1="450" x2="360" y2="210" stroke="rgba(255,255,255,0.22)" stroke-width="3" stroke-dasharray="10 8"/>' +
        '<line x1="710" y1="450" x2="600" y2="210" stroke="rgba(255,255,255,0.22)" stroke-width="3" stroke-dasharray="10 8"/>' +
        '<path id="bcpRevL" d="M 250 455 Q 305 320 365 205" fill="none" stroke="#ffd60a" stroke-width="6" stroke-linecap="round"/>' +
        '<path id="bcpRevR" d="M 710 455 Q 655 320 595 205" fill="none" stroke="#ffd60a" stroke-width="6" stroke-linecap="round"/>' +
        '<line x1="365" y1="220" x2="595" y2="220" stroke="#30d158" stroke-width="5" stroke-linecap="round"/>' +
        '<line x1="318" y1="320" x2="642" y2="320" stroke="#ffd60a" stroke-width="5" stroke-linecap="round"/>' +
        '<line x1="270" y1="415" x2="690" y2="415" stroke="#ff453a" stroke-width="7" stroke-linecap="round"/>' +
      '</svg></div>' +
    '<div id="bcpBoot"><div class="t">CarPlay · BeamNG</div></div>' +
    '<svg id="bcpCrack" viewBox="0 0 960 480" preserveAspectRatio="none">' +
      '<g stroke="rgba(255,255,255,0.72)" stroke-width="2.2" fill="none">' +
        '<path d="M 670 155 L 610 110 L 545 45 L 490 0"/><path d="M 670 155 L 760 95 L 860 55 L 960 22"/>' +
        '<path d="M 670 155 L 725 235 L 780 340 L 845 480"/><path d="M 670 155 L 590 215 L 485 280 L 340 360 L 180 480"/>' +
        '<path d="M 670 155 L 648 255 L 620 380 L 605 480"/><path d="M 670 155 L 795 190 L 960 235"/>' +
      '</g><circle cx="670" cy="155" r="8" fill="rgba(255,255,255,0.62)"/>' +
    '</svg>' +
    '<div id="bcpDead"><div class="sos">CRASH DETECTED</div><div class="tt">NO SIGNAL · 车机断电</div><div class="sb">按 R 复原车辆后自动重启</div></div>' +
    '<div id="bcpPwr"></div>' +
    '<div id="bcpCur"></div>';
  document.body.appendChild(root);

  var cv = document.getElementById('bcpCanvas');
  var ctx = cv.getContext('2d', { alpha: false });
  var offEl = document.getElementById('bcpOff');
  var bootEl = document.getElementById('bcpBoot');
  var pwrEl = document.getElementById('bcpPwr');
  var revEl = document.getElementById('bcpRev');
  var revSpd = document.getElementById('bcpRevSpd');
  var revL = document.getElementById('bcpRevL');
  var revR = document.getElementById('bcpRevR');
  var crackEl = document.getElementById('bcpCrack');
  var deadEl = document.getElementById('bcpDead');
  var curEl = document.getElementById('bcpCur');

  var frameImg = new Image();
  var busy = false;
  var pendingB64 = null;
  var bootTimer = 0;

  frameImg.onload = function() {
    if (cv.width !== frameImg.naturalWidth || cv.height !== frameImg.naturalHeight) {
      cv.width = frameImg.naturalWidth;
      cv.height = frameImg.naturalHeight;
    }
    ctx.drawImage(frameImg, 0, 0);
    offEl.classList.add('hide');
    busy = false;
    if (pendingB64) {
      var next = pendingB64;
      pendingB64 = null;
      busy = true;
      frameImg.src = 'data:image/jpeg;base64,' + next;
    }
  };
  frameImg.onerror = function() {
    busy = false;
    pendingB64 = null;
  };

  function bootSplash() {
    bootEl.classList.add('show');
    if (bootTimer) clearTimeout(bootTimer);
    bootTimer = setTimeout(function(){ bootEl.classList.remove('show'); }, 1100);
  }

  window.beamCarPlay = {
    drawBase64: function(b64) {
      if (!b64) return;
      if (busy) {
        pendingB64 = b64;
        return;
      }
      busy = true;
      frameImg.src = 'data:image/jpeg;base64,' + b64;
    },
    setVisible: function(vis) {
      if (vis) root.classList.add('active');
      else root.classList.remove('active');
    },
    setCursor: function(u, v, vis, down) {
      if (!curEl) return;
      if (!vis) { curEl.classList.remove('vis'); curEl.classList.remove('down'); return; }
      curEl.style.left = (Math.max(0, Math.min(1, Number(u) || 0)) * 100).toFixed(2) + '%';
      curEl.style.top = (Math.max(0, Math.min(1, Number(v) || 0)) * 100).toFixed(2) + '%';
      curEl.classList.add('vis');
      if (down) curEl.classList.add('down'); else curEl.classList.remove('down');
    },
    updateVehicle: function(v) {
      if (!v) return;
      if (typeof v.active === 'boolean') {
        if (v.active) root.classList.add('active');
        else root.classList.remove('active');
      }
      var isOff = v.optIgn !== false && (Number(v.ign) <= 0);
      if (isOff) pwrEl.classList.add('show');
      else { pwrEl.classList.remove('show'); if (v.boot) bootSplash(); }

      var showRev = !isOff && v.optRev !== false && !!v.rev && Number(v.crack || 0) < 2;
      if (showRev) {
        revEl.classList.add('show');
        var cl = Math.max(-540, Math.min(540, Number(v.steer) || 0));
        var sh = (cl / 540) * 185;
        revL.setAttribute('d', 'M 250 455 Q ' + (305 + sh * 0.55).toFixed(1) + ' 320 ' + (365 + sh).toFixed(1) + ' 205');
        revR.setAttribute('d', 'M 710 455 Q ' + (655 + sh * 0.55).toFixed(1) + ' 320 ' + (595 + sh).toFixed(1) + ' 205');
        revSpd.textContent = Math.round(Number(v.spdKmh) || 0) + ' km/h';
      } else {
        revEl.classList.remove('show');
      }

      var cr = v.optDmg !== false ? Number(v.crack || 0) : 0;
      if (cr >= 1) crackEl.classList.add('show'); else crackEl.classList.remove('show');
      if (cr >= 2) deadEl.classList.add('show'); else deadEl.classList.remove('show');
    },
    resetEffects: function() {
      crackEl.classList.remove('show');
      deadEl.classList.remove('show');
      revEl.classList.remove('show');
      bootSplash();
    }
  };
})();
]]

local function discoverScreen(hintMaterial)
  if screenInfo and screenInfo.material and screenInfo.material ~= "" then
    return screenInfo
  end

  local foundMat = hintMaterial
  local foundHtml = "local://local/vehicles/common/navi_screen.html"
  local foundW = 256
  local foundH = 128
  local foundFps = 30

  if v and v.data and type(v.data.controller) == "table" then
    for _, ctrl in pairs(v.data.controller) do
      if type(ctrl) == "table" and ctrl.fileName == "beamNavigator" then
        local cname = ctrl.name or ctrl.fileName
        local extra = (cname and type(v.data[cname]) == "table") and v.data[cname] or {}
        foundMat = extra.screenMaterialName or ctrl.screenMaterialName or foundMat or "@screen_gps"
        foundHtml = extra.htmlFilePath or ctrl.htmlFilePath or foundHtml
        foundW = extra.textureWidth or ctrl.textureWidth or foundW
        foundH = extra.textureHeight or ctrl.textureHeight or foundH
        foundFps = extra.textureFPS or ctrl.textureFPS or foundFps
        break
      end
    end
  end

  if powertrain and powertrain.getDevicesByCategory then
    local engines = powertrain.getDevicesByCategory("engine")
    if engines and engines[1] and engines[1].maxRPM then
      cachedRedline = tonumber(engines[1].maxRPM) or 7000
    end
  end

  if v and v.data and v.data.information and type(v.data.information.name) == "string" then
    local n = string.lower(v.data.information.name)
    if string.find(n, "rhd", 1, true) then cachedRhd = true end
  end

  if foundMat and foundMat ~= "" then
    screenInfo = {
      material = foundMat,
      origHtml = foundHtml,
      origW = foundW,
      origH = foundH,
      origFps = foundFps
    }
  end
  return screenInfo
end

local function collectRefNodesInfo()
  if not v or not v.data or not v.data.refNodes or not v.data.nodes then return nil end
  local rn = v.data.refNodes[0]
  if not rn or rn.ref == nil or rn.left == nil or rn.back == nil then return nil end
  local nRef = v.data.nodes[rn.ref]
  local nLeft = v.data.nodes[rn.left]
  local nBack = v.data.nodes[rn.back]
  if not nRef or not nLeft or not nBack or not nRef.pos or not nLeft.pos or not nBack.pos then return nil end
  return {
    refId = rn.ref,
    leftId = rn.left,
    backId = rn.back,
    refPos = { nRef.pos.x, nRef.pos.y, nRef.pos.z },
    leftPos = { nLeft.pos.x, nLeft.pos.y, nLeft.pos.z },
    backPos = { nBack.pos.x, nBack.pos.y, nBack.pos.z }
  }
end

local function notifyGeScreen()
  if not screenInfo then return end
  local refInfo = collectRefNodesInfo()
  obj:queueGameEngineLua(string.format(
    "if extensions.beamCarPlay then extensions.beamCarPlay.onVehicleScreenDiscovered(%d, %q, %q, %d, %d, %s, %s) end",
    obj:getID(),
    screenInfo.material,
    screenInfo.origHtml,
    screenInfo.origW,
    screenInfo.origH,
    carPlayActive and "true" or "false",
    refInfo and serialize(refInfo) or "nil"
  ))
  discoveredSent = true
end

local function injectOverlay(visible)
  if not screenInfo or not screenInfo.material or screenInfo.material == "" then return end
  obj:queueWebViewJS(screenInfo.material, OVERLAY_BOOTSTRAP_JS)
  obj:queueWebViewJS(screenInfo.material, string.format(
    "if (window.beamCarPlay && window.beamCarPlay.setVisible) { window.beamCarPlay.setVisible(%s); }",
    visible and "true" or "false"
  ))
end

local function setCarPlayActive(enabled)
  discoverScreen(nil)
  if not screenInfo then
    carPlayActive = false
    return false
  end

  carPlayActive = enabled == true
  injectOverlay(carPlayActive)
  log("I", "beamCarPlayVeh", string.format("CarPlay overlay on %s -> %s",
    screenInfo.material, carPlayActive and "ON" or "OFF"))
  notifyGeScreen()
  return true
end

local function setOverlayOptions(opts)
  if type(opts) ~= "table" then return end
  for k, val in pairs(opts) do
    overlayOptions[k] = val
  end
end

local function configure(hintMaterial, enabled, opts)
  setOverlayOptions(opts)
  discoverScreen(hintMaterial)
  if screenInfo then
    carPlayActive = enabled == true
    injectOverlay(carPlayActive)
    notifyGeScreen()
  end
end

local function onReset()
  maxImpactG = 0
  crackLevel = 0
  prevIgnition = -1
  if screenInfo then
    injectOverlay(carPlayActive)
    if carPlayActive then
      obj:queueWebViewJS(screenInfo.material, "if (window.beamCarPlay && window.beamCarPlay.resetEffects) { window.beamCarPlay.resetEffects(); }")
    end
  end
end

local function updateGFX(dt)
  if not playerInfo or not playerInfo.anyPlayerSeated then return end

  local ev = electrics and electrics.values or {}

  local curG = 0
  if sensors then
    local gx = sensors.gx2 or 0
    local gy = sensors.gy2 or 0
    local gz = sensors.gz2 or 0
    local totalG = math.sqrt(gx * gx + gy * gy + gz * gz) / 9.81
    curG = math.abs(totalG - 1.0)
    if curG > maxImpactG then maxImpactG = curG end
  end

  local rawDmg = (beamstate and beamstate.damage) or 0
  local normDmg = math.min(1.0, rawDmg / 65000.0)

  if overlayOptions.damageEffects then
    if maxImpactG >= 28 or normDmg >= 0.78 then
      crackLevel = 2
    elseif maxImpactG >= 14 or normDmg >= 0.35 then
      if crackLevel < 1 then crackLevel = 1 end
    end
  else
    crackLevel = 0
  end

  local ign = ev.ignitionLevel
  if ign == nil then ign = 2 end
  local reverse = (ev.reverse and ev.reverse > 0.5) or (ev.gearIndex and ev.gearIndex < 0) or false
  local steerDeg = ev.steering or 0
  if math.abs(steerDeg) <= 1.05 and ev.steering_input then
    steerDeg = ev.steering_input * 450
  end

  local speedMs = ev.wheelspeed or ev.airspeed or 0
  if reverse and speedMs > 0 then speedMs = -speedMs end

  injectRetryAccum = injectRetryAccum + dt
  if screenInfo and injectRetryAccum >= 1.5 then
    injectRetryAccum = 0
    injectOverlay(carPlayActive)
  end

  -- 1. Push instant low-latency overlay state to the in-car 3D screen (~15 Hz)
  overlayAccum = overlayAccum + dt
  if screenInfo and overlayAccum >= 0.066 then
    overlayAccum = 0
    local justBooted = (prevIgnition == 0 and ign >= 1)
    prevIgnition = ign
    local uiPayload = jsonEncode({
      active = carPlayActive,
      ign = ign,
      boot = justBooted,
      rev = reverse,
      steer = steerDeg,
      spdKmh = math.abs(speedMs * 3.6),
      crack = crackLevel,
      dmg = normDmg,
      g = curG,
      lights = ev.lights_state or 0,
      optRev = overlayOptions.reverseCamera,
      optDmg = overlayOptions.damageEffects,
      optIgn = overlayOptions.ignitionSync
    })
    obj:queueWebViewJS(screenInfo.material, string.format(
      "if (window.beamCarPlay && window.beamCarPlay.updateVehicle) { window.beamCarPlay.updateVehicle(%s); }",
      uiPayload
    ))
  end

  -- 2. Push telemetry to GE Lua (~30 Hz) -> UDP -> ChairPlay.Telemetry.v1
  telemetryAccum = telemetryAccum + dt
  if telemetryAccum >= 0.033 then
    telemetryAccum = 0
    local payload = {
      spd = speedMs,
      rpm = ev.rpm or 0,
      redline = cachedRedline,
      gear = ev.gearIndex or 0,
      thr = ev.throttle or 0,
      brk = ev.brake or 0,
      steer = steerDeg,
      topSpd = 75,
      ign = ign,
      lights = ev.lights_state or 0,
      rev = reverse,
      dmg = normDmg,
      g = curG,
      rhd = cachedRhd
    }
    obj:queueGameEngineLua(string.format(
      "if extensions.beamCarPlay then extensions.beamCarPlay.onVehicleTelemetry(%d, %s) end",
      obj:getID(),
      serialize(payload)
    ))
  end
end

M.configure = configure
M.setCarPlayActive = setCarPlayActive
M.setOverlayOptions = setOverlayOptions
M.onReset = onReset
M.updateGFX = updateGFX

return M
