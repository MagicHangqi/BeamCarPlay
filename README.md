# BeamCarPlay — Real Apple CarPlay inside BeamNG.drive

> **把真机 iPhone 的 Apple CarPlay 直接“焊”进 BeamNG.drive 车内 3D 中控屏！**  
> Bring **real iPhone Apple CarPlay** onto any in-car 3D infotainment screen in **BeamNG.drive** — zero DLL injection, zero stock game file edits, DX11 / DX12 / Vulkan compatible.

---

## 🤖 给人类玩家 & AI Agent 的最快上手方式（Zero-Friction Setup）

如果你正在使用 AI 编程助手（Antigravity / Claude Code / Codex / Cursor 等），直接把下面这句话发给它即可全自动部署：

> 「请按本仓库 README 的 *AI Agent 自动化安装步骤*，帮我下载 ChairPlay、编译 `BeamCarPlayBridge.exe`、运行 `--selftest`、部署 BeamNG Mod，并启动桥接服务。」

---

## 核心特性 / Features

- **全车通用 3D 车机投屏**：自动发现并接管所有使用 `beamNavigator` 的原厂及 Mod 车辆中控屏（Vivace / Ardente `@ardente_gps_screen`、ETK 800 `@etk800_screen`、Bastion `@bastion_gps_screen`、Sunburst、Scintilla、通用吸盘 GPS `@screen_gps` 等），1:1 原分辨率直出，0ms 无缝切换「CarPlay ↔ 原车导航」。
- **第一人称 3D 驾驶舱直戳中控屏（3D Cockpit Touchscreen）**：
  - 直接从原厂 Collada `.dae` 模型提取毫米级 3D 屏幕四角坐标（内置 Vivace Ardente、Vivace、ETK 800、ETK K、Bastion、Scintilla、Van 7 套精准预设），通过物理 `refNodes` 实时映射到世界空间——即使车身颠簸、漂移或变形，点击点依然死锁在 3D 屏幕上！
  - 第一人称视角下把鼠标移到 3D 中控屏上，屏幕玻璃表面自动亮起半透明指尖光标，支持**直接左键点击、按住拖动地图/滑屏、滚轮拨动 CarPlay 焦点**（悬停 HUD、按住 `Ctrl` 节点抓取器、或窗口失焦时自动避让，零误触）。
  - 内置 **3D 触控绿框可视化 + 5mm 步进微调器**（按车型自动保存到 `settings/beamCarPlay_touch.json`），任何第三方 Mod 车 10 秒即可对齐；并提供一键下发 ChairPlay `display.touch=swipe` 按钮。
- **HUD 触控小工具（BeamNG Vue 3 UI App）**：经典无屏老车也能玩；支持鼠标点按、拖动、滚轮直接操控真机 CarPlay，以及一键切换 GPS 预设、3D 触控校准与物理联动开关。
- **方向盘 / 手柄 / 键盘原生旋钮控制**：在 BeamNG `Options › Controls` 注册 14 项原生按键（切屏、旋钮左右/确认、返回、Home、Siri、切歌、音量、地图缩放）。
- **BeamNG 专属物理与声学沉浸联动**：
  - **3D 车厢空间音频（配合 ChairPlay Binaural 3D）**：按每台车的真实驾驶舱相机自动校准驾驶员头部原点——车内第一人称满音量清脆立体声（转头定位左右车门喇叭），切到车外追尾/自由视角或下车步行瞬间变成隔着车门玻璃的闷响与距离衰减。
  - **R 档倒车影像接管**：挂入倒档自动弹出带方向盘动态轨迹线的倒车辅助画面。
  - **ACC 点火开机 + 撞车裂屏 / 断电黑屏**：中度撞击（>14G）叠加裂屏玻璃，剧烈撞击（>28G）触发断电黑屏，按 `R` 修车瞬间重新通电开机。
  - **实时 GPS 同步（支持 WGS-84 与 GCJ-02 火星坐标纠偏）**：将游戏坐标、航向与车速实时喂给 ChairPlay 虚拟 GPS（内置旧金山、意大利、上海陆家嘴、北京长安街、东京首都高、纽博格林等锚点）。

---

## 系统架构 / Architecture

```text
iPhone (real iOS CarPlay, tested on iPhone 12 mini / iOS 27.3)
  ⇅  Bluetooth iAP2 handshake + Wi-Fi AirPlay / H.264 / H.265
ChairPlay (independent third-party Windows wireless CarPlay receiver, GPL-3.0)
  ⇅  Direct3D 11 Shared Texture (Local\ChairPlay.Bridge.v1)
  ⇅  Shared Memory Telemetry / Controls / Spatial Head Pose (Local\ChairPlay.Telemetry.v1)
BeamCarPlayBridge.exe (standalone 64-bit native C# daemon, zero external dependencies)
  ⇅  LuaSocket TCP 127.0.0.1:28767 (1:1 native-res Base64 JPEG stream)
  ⇅  LuaSocket UDP 127.0.0.1:28766 (60Hz telemetry + controls + status reply)
BeamNG.drive Mod (unpacked in user folder, 100% native Lua -> veh:queueJSUITexture + guihooks)
```

---

## 🛠️ AI Agent 自动化安装与验证指南（Agent-Friendly Playbook）

以下步骤全部为确定性 PowerShell 命令，**无需安装 Visual Studio 或 .NET SDK**（直接使用 Windows 10/11 内置 64 位 `.NET Framework 4.8` 的 `csc.exe`）：

### 前置环境检查（Agent 可先验证）
- OS: Windows 10 / 11 x64，具备经典蓝牙适配器与 Wi-Fi（或与 iPhone 在同一非隔离 WPA2 路由器下）
- Compiler: `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`
- BeamNG 用户目录（默认）：`%LOCALAPPDATA%\BeamNG\BeamNG.drive\current\`（如用户自定义了 UserFolder，请调整 `deploy_mod.ps1` 中的 `$dstMod`）

### 一键执行流（5 步）

```powershell
# 1. 下载并校验官方 ChairPlay 便携版（不内置在仓库中，避免 GPL 混包与大文件）
powershell -ExecutionPolicy Bypass -File .\scripts\download_chairplay.ps1

# 2. 编译 64 位原生桥接守护进程 -> bin\BeamCarPlayBridge.exe
powershell -ExecutionPolicy Bypass -File .\bridge\build.ps1

# 3. 运行 4 项硬核自检（256B 结构体偏移 + 真机 GPU D3D11 命名共享纹理读写 + GPS 投影 + TCP/UDP/HTTP 回环）
.\bin\BeamCarPlayBridge.exe --selftest

# 4. 部署 Mod 到 BeamNG 用户目录 mods\unpacked\beamcarplay\（绝不修改 Steam 游戏本体目录）
powershell -ExecutionPolicy Bypass -File .\deploy_mod.ps1

# 5. 一键启动 ChairPlay（最小化到托盘）与 BeamCarPlayBridge.exe
.\Start-BeamCarPlay.bat
```

### 自动化健康检查接口（Agent 排障专用）
- **桥接总状态**：`GET http://127.0.0.1:28765/status`
  - 正常联调成功指标：`chairplayAlive == true`、`isRealCarPlay == true`、`beamngConnected == true`、`captureError == ""`
- **浏览器实时预览与触控调试台**：`http://127.0.0.1:28765/`
- **Lua 视频帧流端口**：TCP `127.0.0.1:28767`（行分隔 ASCII Base64 JPEG，每帧 `\n` 结尾）
- **BeamNG 双向遥测/控制端口**：UDP `127.0.0.1:28766`
- **ChairPlay 本地配置 API**：`http://127.0.0.1:<uiPort>/api/settings`（`uiPort` 默认 `7529`，可从 `/status` 读到）
- **BeamNG 游戏内热重载**：改完 Lua 后无需重启游戏，在游戏里按 **`Ctrl + L`** 重载 GE Lua、**`Ctrl + R`** 重载车辆、**`F5`** 刷新 UI App；完整日志在 `%LOCALAPPDATA%\BeamNG\BeamNG.drive\current\beamng.log`。

---

## 玩家端最后 2 步手动操作

1. **无线配对 iPhone**：打开系统托盘里的 ChairPlay，按提示让 PC 蓝牙与 iPhone 配对并连入同一 WPA2 Wi-Fi（建议在 ChairPlay Connection 页点一下添加 Windows 防火墙放行规则）。
   - **推荐 ChairPlay 显示设置**：
     - BeamNG 原厂中控屏纹理比例统一为 **`2 : 1`**（Vivace/Ardente 原生 `512×256`，其余车型默认 `256×128`）。
     - 推荐设成 **`512×256`**（1:1 点对点最流畅）、**`800×400`** 或 **`960×480`** @ `30fps`；如车机带圆角，可调 **Rounded corners** 与 **Safe area** 边距。
     - 推荐开启 **Minimize to the system tray (`window.tray=true`)** 让 ChairPlay 静默在托盘运行，可消除后台窗口重绘开销和偶发音频卡顿；**Playback mode** 建议选 `standard` 降低音频延迟。
2. **进入 BeamNG.drive 开车**：
   - 刷出带中控屏的车辆（Vivace / ETK 800 / Bastion 等，或给老车装 `BeamNavigator` 吸盘导航），3D 中控屏即自动亮起真机 CarPlay！
   - **第一人称直接戳屏**：切入车内驾驶视角（`driver`），直接把鼠标移到 3D 中控屏上即可看到屏幕表面浮现白色指尖圆点，左键点按 / 拖动 / 滚轮即可直接操作真机 CarPlay；如需开启丝滑拖拽滑屏，在设置里点一下 **「开启滑动触控」**（写入 `display.touch=swipe`，重连 CarPlay 后生效）；若开的是第三方 Mod 车，勾选 **「显示 3D 触控绿框 (校准)」** 用微调按钮贴齐中控屏即可自动记忆。
   - 按 `Esc › UI Apps` 添加 **`BeamCarPlay`** 小工具即可直接触控、校准 3D 触控框和开关特效；
   - 按 `Esc › Options › Controls` 搜索 **`BeamCarPlay`** 可绑定方向盘/键盘切歌与旋钮按键。

---

## 💡 关键工程经验与排障备忘（给二次开发与 AI Agent）

这些都是实机联调踩出来的坑，写在这里帮你省掉 99% 调试时间：

1. **为什么视频帧必须走 Lua TCP (`28767`) 而不是在 CEF 里直接连 `ws://` / `http://`？**
   - BeamNG v0.41 的 `BNGCefClient::OnBeforeResourceLoad` 会直接取消 CEF（包括 3D 车机 `VehicleTex` 和 HUD `MainGEUI`）发起的所有 `http://127.0.0.1` 和 `ws://127.0.0.1` 请求。
   - 改为 **GE Lua `socket.tcp()` 接收 Base64 JPEG → `veh:queueJSUITexture` + `guihooks.trigger`**，所有触控/按键走 **Vue → `api.engineLua` → GE Lua UDP**，100% 合规且零拦截。
2. **为什么用 DOM 覆盖层注入而不是 `destroyUITexture` / `createWebView`？**
   - 在 BeamNG v0.41 中，`veh:destroyUITexture` 会把原车屏彻底删掉且难以在运行时重建；重复调用 `obj:createWebView` 不会替换已存在的同材质 WebView。
   - 直接向原车已有的 `beamNavigator` WebView 注入全屏 `<div id="bcpRoot">` 覆盖层，原车导航静默留在底层，兼容 100% 原厂车和 Mod 车，切换零闪烁。
3. **ChairPlay `/api/settings` 整批回滚特性**：
   - `POST /api/settings` 只要包含一个不支持在线修改的键（例如 `car.label`），会返回 HTTP 400 并**回滚整批所有改动**。本桥接器只下发合法键 `bridge.picture` 与 `bridge.telemetry`。
4. **3D 空间音频（Binaural 3D）头部自动校准**：
   - 不同车型的 `veh:getPosition()` 高度差异很大，写死偏移会导致驾驶员头部“穿出虚拟车顶”而在车内误触发车外闷声 EQ。`beamCarPlay.lua` 会在进入 `driver` / `occupant.*` 视角时自动标定该车真实座椅原点。
5. **第一人称 3D 触控坐标精度与射线来源**：
   - BeamNG 车辆 `veh:getPosition()` 对应 `refNode` 而非 `.dae` 原点 `(0,0,0)`，因此 `beamCarPlayVeh.lua` 会上报 `v.data.refNodes[0]` 的节点 ID 与静止坐标，`beamCarPlayTouch.lua` 据此把 `.dae` 四角变换到实时世界坐标；鼠标射线优先调用原生 `getCameraMouseRayPosDir()`，左键通过 LuaJIT `ffi.load("user32")` 读取并校验前台窗口 PID 与 `getCEFFocusMouse()`，确保零误触。
6. **改分辨率后 iPhone 连不上**：
   - 连续快速重连或切分辨率后，iOS 无线 CarPlay 蓝牙状态机容易卡在半连接态——把 iPhone 蓝牙关 3 秒再开即可恢复。
7. **打包发布**：运行 `.\pack_release.ps1` 会自动生成 `release\beamcarplay.zip`（丢进 `mods/` 即用）与 `release\BeamCarPlay-Bridge-win64.zip`。

---

## 🔧 延伸玩法：实体仪表盘 & 转速灯带（抛砖引玉）

演示视频里和游戏联动的桌面实体奔驰仪表盘与 WS2812 转速灯带不包含在本仓库内，不过实现思路非常简单，提供上游入口供参考——**具体接线与固件细节都可以直接交给你的 AI Agent 一起商量完成**：

- **实体汽车仪表盘**：参考上游开源项目 **[CarCluster (`r00li/CarCluster`)](https://github.com/r00li/CarCluster)**（ESP32 + MCP2515 CAN 总线，支持奔驰 W204/W221、宝马 E/F 系、大众 PQ/MQB 等），配合 BeamNG 内置的 **OutGauge UDP 协议**（在游戏 `Options › Other › OutGauge support` 开启）即可实时同步车速、转速、挡位、水温、油量与故障灯。
- **WS2812 转速换挡灯带**：不需要 CAN 总线，直接监听 BeamNG 的 **OutGauge UDP** 拿到实时 `rpm` 字段发给单片机（ESP32 / Arduino + FastLED）即可，甚至可以和实体仪表共用同一块 ESP32。

---

## 仓库目录结构

```text
BeamCarPlay/
├── bridge/                   # 64 位原生 C# 桥接守护进程源码（零第三方依赖）
│   ├── BridgeLayout.cs       # ChairPlay IPC v1 256 字节结构定义与偏移校验
│   ├── SharedMemoryBridge.cs # Seqlock 读写、WGS84/GCJ02 投影与车厢 EQ
│   ├── D3D11TextureCapture.cs# Direct3D 11 命名共享纹理 1:1 采集与 GPU 自测
│   ├── ChairPlayApiClient.cs # ChairPlay 本地 HTTP API 自动开启集成开关
│   ├── WebServer.cs          # 本地调试台 + Lua TCP 帧流 + UDP 遥测/控制
│   ├── Program.cs            # 主循环与 --selftest
│   └── build.ps1             # Windows 内置 csc.exe 一键编译脚本
├── mod/                      # BeamNG.drive 通用 Mod（零覆盖原版文件）
│   ├── scripts/beamCarPlay/modScript.lua
│   ├── lua/common/beamCarPlayTouch.lua # 第一人称 3D 中控触控射线引擎 & .dae 预设库
│   ├── lua/ge/extensions/beamCarPlay.lua
│   ├── lua/ge/extensions/core/input/actions/beamCarPlay.json
│   ├── lua/vehicle/extensions/beamCarPlayVeh.lua
│   └── ui/modules/apps/BeamCarPlay/{app.json,app.vue}
├── scripts/
│   └── download_chairplay.ps1
├── deploy_mod.ps1            # 同步部署到 BeamNG mods/unpacked/beamcarplay/
├── pack_release.ps1          # 打包可分发的 Mod zip 与 Bridge zip
├── Start-BeamCarPlay.bat     # 一键静默启动脚本
└── LICENSE                   # MIT License
```

---

## 开源协议与致谢 / License & Credits

- **本仓库原创代码**：采用 **[MIT License](LICENSE)** 开源。仓库内所有受版本控制的文件均为独立编写，仅通过操作系统级 IPC 与外部独立运行的 ChairPlay 通信，**不包含任何第三方源码或二进制文件**。
- **上游与生态致谢**：
  - **[ChairPlay](https://github.com/NumberOneBot/ChairPlay)**（by Oleksiy Strelets / `NumberOneBot`，**GPL-3.0**）：Windows 无线 CarPlay 接收端与公开的 [Integration API](https://github.com/NumberOneBot/ChairPlay/blob/main/docs/INTEGRATIONS.md)（`native/bridge/bridge_layout.h`）。若你将 ChairPlay 本体打包一并分发，请遵守 GPL-3.0 协议。
  - **[CarCluster](https://github.com/r00li/CarCluster)**（by `r00li`）：ESP32 + CAN 实体汽车仪表盘驱动方案，视频中实体奔驰 W204 仪表联动的上游参考仓库。
  - **[DiPlay](https://github.com/shihabal3amri/DiPlay)**：开源 CarPlay 接收端先驱项目。
  - **BeamNG.drive**（BeamNG GmbH）：非官方社区 Mod，严格遵循 BeamNG Modding Guidelines。
- **商标声明**：Apple CarPlay 为 Apple Inc. 注册商标；本项目与 Apple Inc.、BeamNG GmbH 及 ChairPlay 作者无官方隶属关系。
