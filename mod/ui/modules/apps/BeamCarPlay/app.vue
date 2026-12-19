<template>
  <div class="bcp-app">
    <header class="bcp-head">
      <div class="bcp-title">
        <span class="bcp-dot" :class="dotClass"></span>
        <span>BeamCarPlay</span>
        <span class="bcp-badge">{{ statusText }}</span>
      </div>
      <div class="bcp-head-actions">
        <button class="bcp-btn primary" @click="toggle3dScreen">
          {{ state.options.enabled ? "3D屏: CarPlay" : "3D屏: 原车导航" }}
        </button>
        <button class="bcp-btn" @click="showSettings = !showSettings">
          {{ showSettings ? "返回画面" : "设置" }}
        </button>
      </div>
    </header>

    <!-- Live Touch-Interactive CarPlay Viewport (driven natively via Lua guihooks, zero CEF HTTP block!) -->
    <div v-show="!showSettings" class="bcp-stage-wrap">
      <div class="bcp-stage">
        <canvas
          ref="canvasRef"
          class="bcp-canvas"
          width="640"
          height="360"
          @pointerdown="onPointerDown"
          @pointermove="onPointerMove"
          @pointerup="onPointerUp"
          @pointercancel="onPointerUp"
          @wheel.prevent="onWheel"
        ></canvas>
        <div v-if="!hasFrame" class="bcp-offline">
          <div>{{ state.bridge.connected ? "正在等待第一帧画面..." : "未连接到 BeamCarPlayBridge" }}</div>
          <small>点击右上角「设置」或运行 Start-BeamCarPlay.bat</small>
        </div>
      </div>

      <!-- Automotive Quick Control Strip (100% routed via GE Lua -> UDP -> ChairPlay.Telemetry.v1) -->
      <div class="bcp-controls">
        <button class="bcp-btn" @click="pulse('home')">Home</button>
        <button class="bcp-btn" @click="pulse('back')">返回</button>
        <button class="bcp-btn" @click="knob(-1)">⟲</button>
        <button class="bcp-btn" @click="pulse('select')">确认</button>
        <button class="bcp-btn" @click="knob(1)">⟳</button>
        <button class="bcp-btn" @click="pulse('previous')">⏮</button>
        <button class="bcp-btn" @click="pulse('play_pause')">⏯</button>
        <button class="bcp-btn" @click="pulse('next')">⏭</button>
        <button class="bcp-btn siri" @click="pulse('siri')">Siri</button>
        <button class="bcp-btn" @click="vol(-1)">🔉</button>
        <button class="bcp-btn" @click="vol(1)">🔊</button>
      </div>
    </div>

    <!-- Settings & ChairPlay Control Drawer -->
    <div v-show="showSettings" class="bcp-settings">
      <div class="bcp-row">
        <span>当前车机材质</span>
        <code>{{ state.screen.material || "未检测到内置导航屏 (可装吸盘GPS)" }}</code>
      </div>

      <div class="bcp-row">
        <span>ChairPlay 一键操作</span>
        <div class="bcp-inline">
          <button class="bcp-btn primary" @click="doLaunchChairPlay">启动 ChairPlay</button>
          <button class="bcp-btn" @click="doSetupChairPlay">开启共享纹理</button>
          <button class="bcp-btn" @click="doEnableSwipe">开启滑动触控</button>
        </div>
      </div>

      <div class="bcp-row">
        <span>GPS 导航坐标预设</span>
        <select class="bcp-select" :value="state.options.gpsPreset" @change="setOpt('gpsPreset', $event.target.value)">
          <option value="auto">按当前地图自动映射</option>
          <option value="west_coast_usa">旧金山 (West Coast)</option>
          <option value="italy">意大利阿马尔菲 (Italy)</option>
          <option value="east_coast_usa">美国东海岸 (Maine)</option>
          <option value="shanghai">上海陆家嘴 (GCJ-02)</option>
          <option value="beijing">北京长安街 (GCJ-02)</option>
          <option value="tokyo">东京涉谷 / 首都高</option>
          <option value="nurburgring">纽博格林北环</option>
        </select>
      </div>

      <div class="bcp-grid">
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.touch3d" @change="setOpt('touch3d', $event.target.checked)" />
          <span>3D 驾驶舱鼠标直戳触控</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.showTouchFrame" @change="setOpt('showTouchFrame', $event.target.checked)" />
          <span>显示 3D 触控绿框 (校准)</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.gpsEnabled" @change="setOpt('gpsEnabled', $event.target.checked)" />
          <span>实时同步游戏 GPS</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.forceGcj02" @change="setOpt('forceGcj02', $event.target.checked)" />
          <span>强制 GCJ-02 火星坐标纠偏</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.reverseCamera" @change="setOpt('reverseCamera', $event.target.checked)" />
          <span>挂 R 档自动切倒车影像</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.damageEffects" @change="setOpt('damageEffects', $event.target.checked)" />
          <span>碰撞裂屏 / 剧烈撞击断电</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.ignitionSync" @change="setOpt('ignitionSync', $event.target.checked)" />
          <span>ACC 点火联动开机/熄屏</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.autoTheme" @change="setOpt('autoTheme', $event.target.checked)" />
          <span>大灯/夜间自动深色模式</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.spatialAudio" @change="setOpt('spatialAudio', $event.target.checked)" />
          <span>3D 车厢空间音频 (车外闷声)</span>
        </label>
        <label class="bcp-check">
          <input type="checkbox" :checked="state.options.autoPlay" @change="setOpt('autoPlay', $event.target.checked)" />
          <span>通电自动续播 iPhone 音乐</span>
        </label>
      </div>

      <!-- 3D Touch Calibration Nudger (shown when alignment wireframe is toggled on) -->
      <div v-if="state.options.showTouchFrame" class="bcp-calib">
        <div class="bcp-calib-title">3D 触控框微调 (5mm 步进 · 按车型自动保存)</div>
        <div class="bcp-calib-btns">
          <button class="bcp-btn" @click="nudge('x', 0.005)">左移</button>
          <button class="bcp-btn" @click="nudge('x', -0.005)">右移</button>
          <button class="bcp-btn" @click="nudge('z', 0.005)">上移</button>
          <button class="bcp-btn" @click="nudge('z', -0.005)">下移</button>
          <button class="bcp-btn" @click="nudge('y', -0.005)">前推</button>
          <button class="bcp-btn" @click="nudge('y', 0.005)">后拉</button>
          <button class="bcp-btn" @click="nudge('w', 0.006)">宽+</button>
          <button class="bcp-btn" @click="nudge('w', -0.006)">宽-</button>
          <button class="bcp-btn" @click="nudge('h', 0.006)">高+</button>
          <button class="bcp-btn" @click="nudge('h', -0.006)">高-</button>
          <button class="bcp-btn" @click="resetCalib">恢复出厂</button>
        </div>
      </div>

      <div class="bcp-foot">
        <span>GPS: {{ state.bridge.lat.toFixed(5) }}, {{ state.bridge.lon.toFixed(5) }}</span>
        <span v-if="toast" class="bcp-toast">{{ toast }}</span>
      </div>
    </div>
  </div>
</template>

<script setup>
import { computed, onBeforeUnmount, onMounted, reactive, ref } from "vue"
import { useBridge } from "@/bridge"
import { useEvents } from "@/services/events"

const { api } = useBridge()
const events = useEvents()

const canvasRef = ref(null)
const showSettings = ref(false)
const hasFrame = ref(false)
const toast = ref("")

const state = reactive({
  screen: { material: "", active: false },
  options: {
    enabled: true,
    touch3d: true,
    showTouchFrame: false,
    reverseCamera: true,
    damageEffects: true,
    ignitionSync: true,
    autoTheme: true,
    spatialAudio: true,
    gpsEnabled: true,
    gpsPreset: "auto",
    forceGcj02: false,
    autoPlay: false,
  },
  bridge: {
    connected: false,
    videoConnected: false,
    cpAlive: false,
    cpState: 0,
    cpFps: 0,
    real: false,
    lat: 37.7749,
    lon: -122.4194,
  },
})

const dotClass = computed(() => {
  if (state.bridge.real) return "is-live"
  if (state.bridge.connected) return "is-standby"
  return "is-off"
})

const statusText = computed(() => {
  if (state.bridge.real) return `真机 CarPlay · ${state.bridge.cpFps || 30}fps`
  if (state.bridge.cpAlive) return "ChairPlay 待连 iPhone"
  if (state.bridge.connected) return "桥接就绪 (待机)"
  return "桥接未启动"
})

let pointerIsDown = false
let lastTouchSentMs = 0
let imgBusy = false
let pendingB64 = null
const frameImg = new Image()

frameImg.onload = () => {
  const cv = canvasRef.value
  if (cv) {
    if (cv.width !== frameImg.naturalWidth || cv.height !== frameImg.naturalHeight) {
      cv.width = frameImg.naturalWidth
      cv.height = frameImg.naturalHeight
    }
    const ctx = cv.getContext("2d", { alpha: false })
    if (ctx) ctx.drawImage(frameImg, 0, 0)
  }
  hasFrame.value = true
  imgBusy = false
  if (pendingB64) {
    const next = pendingB64
    pendingB64 = null
    imgBusy = true
    frameImg.src = "data:image/jpeg;base64," + next
  }
}

frameImg.onerror = () => {
  imgBusy = false
  pendingB64 = null
}

function onFrameBase64(b64) {
  if (!b64 || typeof b64 !== "string" || b64.length < 64) return
  if (imgBusy) {
    pendingB64 = b64
    return
  }
  imgBusy = true
  frameImg.src = "data:image/jpeg;base64," + b64
}

function applyState(s) {
  if (!s) return
  if (s.screen) Object.assign(state.screen, s.screen)
  if (s.options) Object.assign(state.options, s.options)
  if (s.bridge) Object.assign(state.bridge, s.bridge)
}

function callLua(fn, ...args) {
  if (!api || typeof api.engineLua !== "function") return Promise.resolve(null)
  const serialized = args.map((a) => api.serializeToLua(a)).join(", ")
  const expr = `(function() extensions.load('beamCarPlay'); return extensions.beamCarPlay and extensions.beamCarPlay.${fn}(${serialized}) end)()`
  return new Promise((resolve) => {
    api.engineLua(expr, (res) => resolve(res))
  })
}

function showToast(msg) {
  toast.value = msg
  window.setTimeout(() => { toast.value = "" }, 2500)
}

async function toggle3dScreen() {
  const next = await callLua("toggleCarPlayScreen")
  if (next) applyState(next)
}

async function setOpt(key, value) {
  state.options[key] = value
  const patch = {}
  patch[key] = value
  const next = await callLua("setOptions", patch)
  if (next) applyState(next)
}

function pulse(name) { callLua("pulseButton", name) }
function knob(delta) { callLua("sendKnob", delta) }
function vol(delta) { callLua("sendVolume", delta) }

async function doLaunchChairPlay() {
  await callLua("launchChairPlay")
  showToast("已通知桥接器启动 ChairPlay")
}

async function doSetupChairPlay() {
  await callLua("setupChairPlay")
  showToast("已下发开启共享纹理与遥测指令")
}

async function doEnableSwipe() {
  await callLua("enableSwipeTouch")
  showToast("已将 ChairPlay 设为滑动触控 (重连 CarPlay 生效)")
}

function nudge(axis, delta) {
  callLua("nudgeTouchQuad", axis, delta)
}

function resetCalib() {
  callLua("resetTouchQuad")
  showToast("已恢复出厂 .dae 3D 坐标")
}

function calcNormCoords(ev) {
  const cv = canvasRef.value
  if (!cv) return { x: 0.5, y: 0.5 }
  const rect = cv.getBoundingClientRect()
  const x = Math.max(0, Math.min(1, (ev.clientX - rect.left) / Math.max(1, rect.width)))
  const y = Math.max(0, Math.min(1, (ev.clientY - rect.top) / Math.max(1, rect.height)))
  return { x, y }
}

function onPointerDown(ev) {
  pointerIsDown = true
  try { ev.currentTarget.setPointerCapture(ev.pointerId) } catch {}
  const { x, y } = calcNormCoords(ev)
  lastTouchSentMs = performance.now()
  callLua("sendTouch", x, y, true)
}

function onPointerMove(ev) {
  if (!pointerIsDown) return
  const now = performance.now()
  if (now - lastTouchSentMs < 24) return
  lastTouchSentMs = now
  const { x, y } = calcNormCoords(ev)
  callLua("sendTouch", x, y, true)
}

function onPointerUp(ev) {
  if (!pointerIsDown) return
  pointerIsDown = false
  const { x, y } = calcNormCoords(ev)
  callLua("sendTouch", x, y, false)
}

function onWheel(ev) {
  callLua("sendWheel", ev.deltaY > 0 ? 1 : -1)
}

onMounted(async () => {
  events.on("BeamCarPlayState", applyState)
  events.on("BeamCarPlayFrame", onFrameBase64)
  callLua("setHudVisible", true)
  const init = await callLua("getState")
  if (init) applyState(init)
  const last = await callLua("getLastFrame")
  if (last) onFrameBase64(last)
})

onBeforeUnmount(() => {
  events.off("BeamCarPlayState", applyState)
  events.off("BeamCarPlayFrame", onFrameBase64)
  callLua("setHudVisible", false)
})
</script>

<style scoped>
.bcp-app {
  width: 100%;
  height: 100%;
  display: flex;
  flex-direction: column;
  background: rgba(11, 16, 26, 0.92);
  color: #edf3ff;
  border-radius: 12px;
  border: 1px solid rgba(115, 150, 210, 0.28);
  overflow: hidden;
  font-family: "Segoe UI", system-ui, sans-serif;
  box-shadow: 0 10px 28px rgba(0, 0, 0, 0.45);
}
.bcp-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 6px 10px;
  background: rgba(18, 26, 42, 0.95);
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
  gap: 8px;
}
.bcp-title {
  display: flex;
  align-items: center;
  gap: 7px;
  font-size: 13px;
  font-weight: 700;
}
.bcp-dot {
  width: 9px;
  height: 9px;
  border-radius: 50%;
  background: #64748b;
}
.bcp-dot.is-live { background: #30d158; box-shadow: 0 0 8px #30d158; }
.bcp-dot.is-standby { background: #ff9f0a; box-shadow: 0 0 8px #ff9f0a; }
.bcp-badge {
  font-size: 11px;
  font-weight: 500;
  color: #a9bddb;
  background: rgba(255, 255, 255, 0.06);
  padding: 2px 7px;
  border-radius: 999px;
}
.bcp-head-actions { display: flex; gap: 6px; }
.bcp-stage-wrap {
  flex: 1;
  display: flex;
  flex-direction: column;
  min-height: 0;
}
.bcp-stage {
  position: relative;
  flex: 1;
  background: #04060b;
  min-height: 0;
}
.bcp-canvas {
  width: 100%;
  height: 100%;
  display: block;
  object-fit: contain;
  cursor: pointer;
  touch-action: none;
}
.bcp-offline {
  position: absolute;
  inset: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  background: rgba(6, 10, 18, 0.85);
  color: #c2d2ec;
  font-size: 13px;
  gap: 4px;
  pointer-events: none;
}
.bcp-controls {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  padding: 6px 8px;
  background: rgba(14, 20, 34, 0.96);
  border-top: 1px solid rgba(255, 255, 255, 0.08);
  justify-content: center;
}
.bcp-btn {
  background: rgba(34, 48, 74, 0.9);
  color: #e6eefc;
  border: 1px solid rgba(110, 145, 205, 0.25);
  border-radius: 7px;
  padding: 4px 8px;
  font-size: 11px;
  cursor: pointer;
  transition: background 0.12s ease;
}
.bcp-btn:hover { background: rgba(54, 76, 114, 0.95); }
.bcp-btn.primary { background: #0a84ff; border-color: #3a9eff; color: #fff; font-weight: 600; }
.bcp-btn.siri { background: linear-gradient(135deg, #5e5ce6, #bf5af2); border-color: transparent; color: #fff; }
.bcp-settings {
  flex: 1;
  padding: 10px 12px;
  overflow-y: auto;
  display: flex;
  flex-direction: column;
  gap: 10px;
  font-size: 12px;
}
.bcp-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}
.bcp-inline { display: flex; gap: 6px; }
.bcp-select {
  background: #172236;
  color: #eef4ff;
  border: 1px solid rgba(110, 145, 205, 0.35);
  border-radius: 6px;
  padding: 4px 8px;
  font-size: 12px;
}
.bcp-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 7px 10px;
  padding-top: 4px;
  border-top: 1px solid rgba(255, 255, 255, 0.08);
}
.bcp-check {
  display: flex;
  align-items: center;
  gap: 6px;
  cursor: pointer;
  color: #d6e3f8;
}
.bcp-foot {
  margin-top: auto;
  display: flex;
  justify-content: space-between;
  color: #8fa6ca;
  font-size: 11px;
  padding-top: 6px;
  border-top: 1px solid rgba(255, 255, 255, 0.08);
}
.bcp-calib {
  border-top: 1px solid rgba(255, 255, 255, 0.08);
  padding-top: 6px;
  display: flex;
  flex-direction: column;
  gap: 5px;
}
.bcp-calib-title {
  font-size: 11px;
  color: #8fd3ff;
  font-weight: 600;
}
.bcp-calib-btns {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}
.bcp-toast { color: #30d158; font-weight: 600; }
</style>
