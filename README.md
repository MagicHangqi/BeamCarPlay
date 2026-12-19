# BeamCarPlay — Real Apple CarPlay inside BeamNG.drive

把 **真机 iPhone 的 Apple CarPlay** 直接投射进 **BeamNG.drive** 车内 3D 中控导航屏！  
不修改任何游戏原版文件、不向游戏进程注入 DLL，DX11 / DX12 / Vulkan 全兼容，自动适配所有原厂及 Mod 车辆的 `beamNavigator` 车机屏幕。

---

## 核心特性

- **真机 CarPlay 3D 中控屏渲染**：自动接管 Vivace / Ardente / ETK 800 / Bastion / Sunburst / Scintilla 及通用吸盘 GPS（`@screen_gps`）等全部导航屏，1:1 原分辨率直出，零销毁非侵入覆盖层，0ms 无缝切换「CarPlay ↔ 原车导航」。
- **HUD 触控小工具（Vue 3 UI App）**：经典无屏老车也能玩；支持鼠标点按、拖动、滚轮操控真机 CarPlay，以及一键切换 GPS 预设和物理联动开关。
- **方向盘 / 手柄 / 键盘原生旋钮映射**：在 BeamNG `Options › Controls` 注册 14 项原生按键（切屏、旋钮左右/确认、返回、Home、Siri、上一曲/下一曲/播放暂停、音量、地图缩放）。
- **BeamNG 专属物理与声学沉浸联动**：
  - **3D 车厢空间音频（配合 ChairPlay Binaural 3D）**：按实车驾驶舱自动校准头部坐标——车内清脆立体、转头定位左右车门喇叭；切到车外追尾/自由视角瞬间变成隔着车门玻璃的闷响与距离衰减。
  - **R 档倒车影像接管**：挂入倒档自动弹出带方向盘动态轨迹线的倒车辅助画面。
  - **ACC 点火开机 + 物理裂屏/碰撞断电**：中度撞击叠加裂屏玻璃，剧烈撞击触发车机断电提示，按 `R` 修车瞬间重新通电开机。
  - **实时 GPS 同步（含 GCJ-02 火星坐标纠偏）**：将游戏坐标与车速实时喂给 ChairPlay 虚拟 GPS（支持旧金山、意大利、上海陆家嘴、北京长安街、东京首都高、纽博格林等锚点）。

---

## 工作原理

```text
iPhone (真实 iOS CarPlay)
  ⇅  蓝牙握手 + Wi-Fi 无线 CarPlay
ChairPlay (独立第三方开源 Windows CarPlay 接收端)
  ⇅  D3D11 共享纹理 (Local\ChairPlay.Bridge.v1) + 共享内存遥测/控制 (Local\ChairPlay.Telemetry.v1)
BeamCarPlayBridge.exe (轻量 64 位原生 C# 守护进程，无外部依赖)
  ⇅  本地 LuaSocket TCP 帧流 (127.0.0.1:28767) + UDP 遥测/控制 (127.0.0.1:28766)
BeamNG.drive Mod (完全走游戏原生 Lua / queueJSUITexture / guihooks，零 CEF 外部网络拦截)
```

---

## 快速安装与使用

### 前置条件
- Windows 10 / 11（64 位），具备经典蓝牙与 Wi-Fi（或与手机在同一 WPA2 路由器下）
- 一台支持无线 CarPlay 的 iPhone
- BeamNG.drive（已在 v0.41 验证）

### 步骤 1：获取 ChairPlay（独立第三方接收端）
本仓库**不包含**第三方 ChairPlay 二进制文件。你可以：
- 运行仓库自带的下载校验脚本自动获取官方最新版本：
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\download_chairplay.ps1
  ```
- 或手动从 [NumberOneBot/ChairPlay Releases](https://github.com/NumberOneBot/ChairPlay/releases) 下载便携版解压到 `vendor\ChairPlay\ChairPlay\`。

### 步骤 2：编译桥接器并部署 Mod
无需安装 Visual Studio 或 .NET SDK，直接用 Windows 自带 64 位 `.NET Framework 4.8` 编译器：
```powershell
# 编译 BeamCarPlayBridge.exe（并可运行 --selftest 验证 GPU 共享纹理）
powershell -ExecutionPolicy Bypass -File .\bridge\build.ps1
.\bin\BeamCarPlayBridge.exe --selftest

# 部署 Mod 到 BeamNG 用户目录 mods/unpacked/beamcarplay/
powershell -ExecutionPolicy Bypass -File .\deploy_mod.ps1
```
*(也可以直接运行 `.\pack_release.ps1` 生成可分发的 `release/beamcarplay.zip` 与 `release/BeamCarPlay-Bridge-win64.zip`。)*

### 步骤 3：启动并连接 iPhone
1. 双击运行 `Start-BeamCarPlay.bat`（会拉起 ChairPlay 与 `BeamCarPlayBridge.exe`，并自动开启 ChairPlay 的共享纹理与遥测接收）。
2. 在 ChairPlay 中配对你的 iPhone 启用无线 CarPlay。
   - **推荐设置**：BeamNG 原厂车机纹理均为 **2 : 1**（如 Vivace 原生 `512×256`），推荐在 ChairPlay 中设为 `512×256`、`800×400` 或 `960×480`（30fps），按需微调 **Rounded corners** 与 **Safe area**；开启 **Minimize to the system tray** 后可静默在托盘后台运行。
3. 进入 BeamNG.drive 刷出任意带中控导航屏的车辆（或为老车加装 `BeamNavigator` 吸盘导航），车机屏会自动点亮真机 CarPlay！
4. 按 `Esc › UI Apps` 添加 **`BeamCarPlay`** 小工具即可触控与配置；按 `Esc › Options › Controls` 搜索 `BeamCarPlay` 可绑定方向盘/键盘旋钮。

---

## 项目目录结构

```text
BeamCarPlay/
├── bridge/                  # 64 位原生 C# 桥接守护进程源码（零第三方依赖）
│   ├── BridgeLayout.cs      # ChairPlay IPC v1 256 字节共享内存结构定义
│   ├── SharedMemoryBridge.cs# 共享内存 Seqlock 读写、GPS 投影(WGS84/GCJ02)与车厢 EQ
│   ├── D3D11TextureCapture.cs# Direct3D 11 命名共享纹理 1:1 采集与 GPU 自测
│   ├── ChairPlayApiClient.cs# ChairPlay 本地 HTTP API 自动配置与启动
│   ├── WebServer.cs         # 本地调试台 + Lua TCP 帧流 + UDP 遥测/控制服务
│   ├── Program.cs           # 主循环与 --selftest
│   └── build.ps1            # Windows 内置 csc.exe 一键编译脚本
├── mod/                     # BeamNG.drive 通用 Mod（零覆盖原版文件）
│   ├── scripts/beamCarPlay/modScript.lua
│   ├── lua/ge/extensions/beamCarPlay.lua
│   ├── lua/ge/extensions/core/input/actions/beamCarPlay.json
│   ├── lua/vehicle/extensions/beamCarPlayVeh.lua
│   └── ui/modules/apps/BeamCarPlay/{app.json,app.vue}
├── scripts/
│   └── download_chairplay.ps1
├── deploy_mod.ps1           # 同步部署到 BeamNG mods/unpacked/beamcarplay/
├── pack_release.ps1         # 打包可发布的 Mod zip 与 Bridge zip
├── Start-BeamCarPlay.bat    # 一键启动脚本
└── LICENSE                  # MIT License
```

---

## 开源协议与致谢（License & Credits）

- **本仓库原创代码**：基于 **[MIT License](LICENSE)** 开源。仓库中 100% 代码均为独立编写，仅通过操作系统级进程间通信（Windows 共享内存、DXGI 共享纹理与本地 HTTP API）与外部独立运行的 ChairPlay 交互，**未包含或复制任何 ChairPlay 或 BeamNG.drive 源码及二进制文件**。
- **核心上游与参考项目致谢**：
  - **[ChairPlay](https://github.com/NumberOneBot/ChairPlay)**（by Oleksiy Strelets / `NumberOneBot`，**GPL-3.0**）：提供 Windows 无线 CarPlay 接收端及公开的 [Integration API](https://github.com/NumberOneBot/ChairPlay/blob/main/docs/INTEGRATIONS.md)（`native/bridge/bridge_layout.h`）。若你打算将 ChairPlay 本体打包一并分发，请严格遵守 GPL-3.0 协议。
  - **[DiPlay](https://github.com/shihabal3amri/DiPlay)**：开源 CarPlay 接收端先驱项目。
  - **BeamNG.drive**（BeamNG GmbH）：本项目为非官方社区 Mod，遵循 BeamNG Modding Guidelines 开发。
- **免责声明**：Apple CarPlay 是 Apple Inc. 的注册商标；本项目与 Apple Inc.、BeamNG GmbH 或 ChairPlay 作者无官方隶属关系。
