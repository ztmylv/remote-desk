<p align="center">
  <a href="site/"><img src="docs/images/hero-zh-light.svg" alt="RemoteDesk" width="100%" /></a>
</p>

<p align="center">
  <strong>把你的桌面，带到你手边。</strong><br />
  <sub>原生跨平台远程桌面，连接 Windows、macOS、Ubuntu、iOS 与 Android。高刷新串流、设备管理和隐私控制，在一个清晰的工作流里协同。</sub>
</p>

<p align="center">
  <a href="README.en.md">English</a> · <a href="site/">官网产品页</a> · <a href="https://github.com/ztmylv/remote-desk/releases/latest">下载最新版本</a> · <a href="https://github.com/ztmylv/remote-desk">GitHub</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Release-v2.4.0-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Latest Release v2.4.0" />
  <img src="https://img.shields.io/badge/Platforms-5-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Five platforms" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-d6c29b?labelColor=0b0d0f&style=flat-square" alt="GPL-3.0 License" /></a>
</p>

<p align="center"><img src="docs/images/remotedesk-demo.gif" alt="RemoteDesk remote desktop demo" width="920" /></p>

> **先看产品**：[`site/` 官网产品页](site/) · **先开始连接**：[`v2.4.0` 最新版本](https://github.com/ztmylv/remote-desk/releases/latest) · **先理解系统**：[`桌面架构`](docs/v2-architecture.md)

## RemoteDesk 是什么

RemoteDesk 把远程桌面、设备列表、文件传输、Lite Console 和隐私控制收进一个开源平台。桌面端与移动端保留各自的原生体验，共享设备、配对和会话逻辑。

- **高刷新串流**：StreamCore、硬件解码和可调画质预设，面向低延迟远程操作。
- **原生跨平台**：Windows、macOS、Ubuntu、iOS / iPadOS 与 Android 共同工作。
- **隐私有边界**：防窥遮罩、权限开关、本地 `Ctrl+Alt+End` 紧急解除和断开清理。
- **完整工作流**：设备发现、P2P / 中继路径、文件传输、进程与终端能力在同一设备视图中衔接。

### 快速入口

| 你想做什么 | 从这里开始 |
| --- | --- |
| 下载并安装 | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) |
| 了解平台差异 | [平台支持指南](docs/ubuntu-support-guide.md) · [macOS](docs/macos-support-guide.md) · [iOS](docs/ios-support-guide.md) · [Android](docs/android-support-guide.md) |
| 从源码构建 | [构建与验证](#源码构建) |
| 看最新变化 | [v2.4 版本亮点](#v24-版本亮点) |

---
## v2.4 重磅更新

> [!IMPORTANT]
> **[RemoteDesk v2.4.0](https://github.com/ztmylv/remote-desk/releases/tag/v2.4.0) · 轻量控制台（Lite Console）、实时硬件状态雷达、断点续传文件与迷你终端**
>
> - **免开画面「轻量控制台」与实时硬件状态雷达**：五端设备列表直接展示被控端实时 CPU / GPU / 显存 / 内存占用与温度等硬件雷达指标（同步服务端向后兼容可选 `hardwareMetrics` 上报）；支持按需拉取带隐私与锁屏双重拦截保护的桌面实时缩略图（开启防窥或锁屏时严格 fail-closed 不泄露桌面）；无需拉起高刷视频串流即可一键进入轻量控制台完成日常运维。
> - **4 MiB 分块断点续传双向文件管理与移动端快传**：支持五端远程目录浏览、4 MiB 分块双向上传/下载、SHA-256 校验与中断断点续传；Android 新增系统分享菜单（Share Intent）一键快传，iOS 保持零 `.appex` 扩展设计（仅占 1 个免费 Apple ID 名额）并在应用内支持相册/文件快速发送。
> - **最小权限用户态进程管理（含 GPU 占用与 GPU 排序）与 WebSocket 迷你终端**：Windows / macOS / Ubuntu 被控端将文件、进程与终端操作严格隔离在桌面交互用户上下文中执行，并支持主机端细粒度权限开关；进程管理器新增单进程 GPU 占用监控与 **GPU 排序**（五端同步展示与排序）；内置 HMAC 首包鉴权的原生伪终端（Windows ConPTY / macOS & Linux PTY over WebSocket）。
> - **移动端跨网与桥接稳定性加固**：加固移动端 EasyTier `no_tun` 代理端口转发自动恢复，修复 Windows `SessionBridge` 多实例命名管道 ACL 与桥接拉起竞态，统一跨端 Lite Console 超时与显存格式化展示。
> - **升级提示与验证说明**：`v2.3.0` 及支持应用内更新的版本可直接检查更新升级（Windows / Ubuntu / Android 均支持应用内安装）；Windows 手动运行 `RemoteDesk.Windows-win-Setup.exe` 覆盖安装前建议先退出旧客户端并停止 `RemoteDeskAgent` 服务（保留全部本机配置与设备列表）。建议控制端与被控端同步升级至 `v2.4.0` 以体验完整轻量控制台能力。
>
> **此前版本**
>
> - **`v2.3.0` 五端主动更新弹窗、防窥 2.0 与零开销即时回放**：五端统一原生 Markdown 主动更新弹窗与三态免打扰策略，Ubuntu 新增 `pkexec apt-get install` 系统内一键 `.deb` 更新；`AgentPeerServer` 新增 HMAC 鉴权 SSE 事件流，Windows 接入 Raw Input 物理入侵分级预警（可选强行解除自动锁屏）并新增 4 套零 WebView 原生动态伪装皮肤；跨五端 `StreamCore` 新增零重编码环形缓冲「时光倒流」即时回放、手动长录制（快速转 AAC 封装 `faststart` `.mp4`）与一键原画 PNG 截图。
>
> - **`v2.2.10` Windows 启动闪退热修复（防窥背景填充模式初始化空引用）**：修复 WPF 主窗口 `InitializeComponent()` 期间「防窥背景」单选框触发 `HostPrivacyBgFitModeChanged` 导致的 `NullReferenceException` 崩溃，并为本机与串流窗口的防窥背景异步事件补充初始化保护与异常状态回滚。
>
> - **`v2.2.9` Ubuntu 显示层防窥、自定义防窥背景与五端「组网帮助」**：Ubuntu 新增显示层防窥（X11 `xrandr --brightness 0` + 背光/`ddcutil`，Wayland 背光/`ddcutil` 安全回退，支持 `Ctrl+Alt+End` 紧急解除与崩溃恢复）；Windows / macOS 被控端支持 ≤ 20 MB 静态图与 GIF 动图自定义防窥背景（支持本机与桌面控制端远程上传及热更新）；五端「网络节点 / 网络与账号」新增「组网帮助」弹窗与双场景 AI Agent 一键部署提示词。
>
> - **`v2.2.8` 修复选路切换后回退局域网与 EasyTier UDP 多线程优化**：强制中转不再探测或回退局域网直连，低延迟优先先探测虚拟 IP；桌面端 EasyTier 默认启用 `--default-protocol udp --multi-thread`，移动端 `no_tun` 默认使用 `udp`，降低中转延迟与队头阻塞。
>
> - **`v2.2.7` 五端 EasyTier 三模式选路切换**：在「网络节点 / 网络与账号」主面板新增 **自动直连优先** / **低延迟优先（自动切中转）** / **强制中转**，跨端统一 `routeMode` 配置字段并建议控制端与被控端两端同时开启。
>
> - **`v2.2.6` Ubuntu、配对与移动端防窥修复**：Ubuntu 修复进入「引擎与设置」时闪退，引擎下载遇限流可使用经校验的备用安装包，视频解码改为独立线程；Android 与 Windows 修复配对 TLS 握手及等待 PIN 回执断开问题；Android 与 iOS 悬浮胶囊新增「防窥」开关与状态刷新。
>
> - **`v2.2.5` 修复 Windows 防窥状态偶发误报和 Android 自动配对、重连卡住的问题**。Android 新版支持应用内更新，可与旧预览版并存，首次使用需重新登录和配对。
> - **`v2.2.4` Windows 防窥与画面修复**。被控端在开启防窥和显示设置变化时按物理像素校验遮罩覆盖范围。控制端只显示解码帧的有效区域，避免画面底部出现绿色填充条。两项修复分别需要更新被控端和控制端。
> - **`v2.2.3` 移动端操控革新与防窥强化**：
>   - **平板式触控模式与统一手势引擎（iOS / Android）**：重构移动端统一手势状态机、视口变换与双指惯性滚动，新增平板式触控模式，点击、拖拽、右键与缩放平移更顺滑跟手；
>   - **四边贴合悬浮胶囊与自适应抽屉**：支持横竖屏贴边悬浮、闲置自动收窄为贴边细手柄与四边自适应抽屉展开，减少画面遮挡；
>   - **iOS 应用内灵动岛状态模式**：支持在灵动岛机型切换应用内灵动岛状态模式，并配备加固版原生触控垫，消除系统手势冲突与边缘误触；
>   - **类 UU 移动端快捷功能键盘面板**：内置常用快捷键、功能键与组合键独立面板，覆盖远控办公与游戏高频键位；
>   - **Windows 防窥隐藏物理鼠标**：开启物理防窥黑屏时自动隐藏被控端本地物理鼠标光标，解除防窥或异常退出后可靠恢复。
> - **iOS / iPadOS 16+ 原生控制端**：采用 **SwiftUI + iOS 26/27 原生 Liquid Glass 液态玻璃质感**，打通 **零拷贝 NV12 VideoToolbox → Metal（CAS 锐化）** 硬解渲染管线；支持 **平板触控 / 触控板双模式**、**四边贴合悬浮胶囊 / 应用内灵动岛状态模式** 与 **类 UU 快捷功能键盘面板**；内置 **EasyTier `no_tun` 免 VPN 跨网直连**（不依赖 `NetworkExtension` 权限），分发 **未签名 `.ipa`**（兼容 AltStore / SideStore / Sideloadly / TrollStore）。
> - **Android 10+ 原生控制端**：基于 **Kotlin + Jetpack Compose（Material 3 自适应手机与平板）**、NDK **`AMediaCodec` 零拷贝硬解** + **`AAudio` / `Opus`** 低延迟音频，搭载统一触控手势引擎（平板触控 / 触控板 + 双指惯性滚动）、四边贴合胶囊与快捷功能键盘面板；内置 **EasyTier `no_tun` 端口转发**不抢占系统 VPN 槽位，**CI 已签名 APK** 下载即装。
> - **macOS 13+ Universal2 原生版 & Ubuntu 22.04 / 24.04 / 26.04 LTS 自包含 `.deb`**：macOS 原生 `arm64 + x86_64` 双架构（SwiftUI + Metal + VideoToolbox + `launchd` 守护），Ubuntu 无需预装 .NET Runtime，一键部署桌面 GUI 与 `systemd` 守护。
> - **`v2.2.2` 远控体验更新**。默认保留被控端分辨率和刷新率。Windows 修复防窥遮罩拦截点击，改进键盘焦点、快速拖动和画面解码，新增窗口及全屏「刷新」按钮。建议两端同时更新。
> - **`v2.2.1` 底层工程硬化**：
>   - **StreamCore 稳定性**：消除音视频线程退出死锁并保证 `moonlight-common-c` 可靠销毁；
>   - **三端可靠性加固**：Windows / macOS / Ubuntu 三端持久化分辨率自动还原（Display Restore）、会话超时看门狗与控制态租约自愈；
>   - **跨网与移动端热修复**：强化 EasyTier WebSocket (`ws://:11011`) 备用中继与移动端 `no_tun` 本地端口转发热修复；
>   - **同步服务端增强**：TLS 握手移至工作线程并增加超时保护，同时自动过滤纯控制端移动设备，避免误展示为可被控主机。

---

## 全平台支持矩阵

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/ecosystem-zh-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="docs/images/ecosystem-zh-light.svg" />
    <img src="docs/images/ecosystem-zh-light.svg" alt="RemoteDesk 2.4 五端生态拓扑与全平台支持矩阵" width="100%" />
  </picture>
</p>

| 平台 | 角色定位 | 最低系统与架构 | 图形渲染与编解码栈 | 跨网组网模式 | 安装包与使用指南 |
| --- | --- | --- | --- | --- | --- |
| **Windows** | 控制端 + 被控端 | Windows 10 / 11 (`x64`) | WPF + D3D11VA / DXGI + WASAPI / Opus | `RemoteDeskAgent` (`LocalSystem`) + EasyTier Wintun | [Windows 安装包](https://github.com/ztmylv/remote-desk/releases/latest/download/RemoteDesk.Windows-win-Setup.exe) |
| **macOS** | 控制端 + 被控端 | macOS 13.0+ (`Universal2: arm64 + x86_64`) | SwiftUI + Metal (`MTKView` CAS) + VideoToolbox + CoreAudio | `launchd` (`com.remotedesk.agent`) + EasyTier `utun` | [Universal2 `.dmg`](https://github.com/ztmylv/remote-desk/releases/latest) · [macOS 指南](docs/macos-support-guide.md) |
| **Ubuntu** | 控制端 + 被控端 | Ubuntu 22.04 / 24.04 / 26.04 LTS (`x86_64`) | Avalonia + VA-API / CUDA / FFmpeg + PulseAudio / PipeWire | `systemd` (`remotedesk-agent`) + EasyTier TUN | [`.deb` 安装包](https://github.com/ztmylv/remote-desk/releases/latest) · [Ubuntu 指南](docs/ubuntu-support-guide.md) |
| **iOS / iPadOS** | 纯控制端 | iOS / iPadOS 16.0+ (`arm64`) | SwiftUI (Liquid Glass) + Metal 零拷贝 NV12 CAS + VideoToolbox + CoreAudio | 内置 `libeasytier_ffi.a` (`no_tun` 免 VPN 端口映射) | [未签名 `.ipa`](https://github.com/ztmylv/remote-desk/releases/latest) · [iOS 指南](docs/ios-support-guide.md) |
| **Android** | 纯控制端 | Android 10+ (`API 29+`, `arm64-v8a`) | Jetpack Compose (Material 3) + `SurfaceView` + NDK `AMediaCodec` + `AAudio` | 内置 `libeasytier_ffi.so` (`no_tun` 不占系统 VPN 槽位) | [已签名 `.apk`](https://github.com/ztmylv/remote-desk/releases/latest) · [Android 指南](docs/android-support-guide.md) |

---

## 为什么选择 RemoteDesk 2.4？

| 对比维度 | 传统组合方案（手动 Moonlight + RustDesk） | RemoteDesk 2.4 五端一体化平台 |
| --- | --- | --- |
| **控屏内核与集成度** | 仅作为外部启动器，另弹窗打开第三方软件，无移动端统一内核 | **内置原生 `StreamCore` 硬解内核**（Windows D3D11VA / Apple VideoToolbox + Metal / Linux VA-API / Android `AMediaCodec`），连接、解码与键鼠全在主程序内完成 |
| **交互与多端体验** | Moonlight 默认全屏锁鼠，日常办公易迷失焦点 | **窗口 / 全屏随时切换 + 四边贴合悬浮胶囊**：桌面「办公自由 / 游戏锁鼠」双模式，移动端「平板触控 / 触控板」统一手势引擎、iOS 应用内灵动岛模式与类 UU 快捷功能键盘面板 |
| **组网、VPN 与配对** | 手输 IP/ID/密钥，需开浏览器输 PIN，移动端易与现有 VPN 冲突 | **账号云同步 + 免配置组网**：邀请码隔离防蹭网，桌面守护服务自动托管虚拟网卡，移动端 `no_tun` 免 VPN 跨网，零 PIN 静默配对 |
| **协同办公与隐私** | 传文件、剪贴板、分辨率与物理防窥割裂分散 | **内网安全通道一体集成**：双向剪贴板、200 MB 流式快传、三端持久化分辨率自动还原与 Windows / macOS / Ubuntu 物理防窥黑屏（Windows/macOS 支持自定义图片与 GIF 动图背景） |

---

## 核心能力

### 1. 原生高刷串流内核（`StreamCore`）
- 基于 `moonlight-common-c` 深度集成五端原生硬件加速管线：Windows D3D11VA + CNG（`bcrypt`）、macOS / iOS **零拷贝 NV12 VideoToolbox → Metal (`MTKView` CAS 锐化)** + CommonCrypto、Ubuntu **VA-API / CUDA**（自动回退多线程 FFmpeg）+ PulseAudio/PipeWire、Android NDK **`AMediaCodec`** + **`AAudio` / `Opus`**。
- 支持 **1080p120**、**2K60**、省流及自定义分辨率/帧率/码率（5–150 Mbps），会话内调节画质后自动平滑重连；`v2.2.1` 彻底消除音视频退出死锁并保证 Moonlight 底层会话可靠销毁。

### 2. 桌面与移动端美学体验
- **桌面端**：Windows 提供柔和浅色与 macOS 石墨深色主题一键切换，支持 Windows 11 通透 **Mica 侧栏**与原生微动效；macOS 原生 **SwiftUI + AppKit + 毛玻璃侧栏**；Ubuntu 提供自包含 **Avalonia** 桌面客户端与无桌面 CLI。默认以可缩放窗口（`1280×760`）打开，随时按 `F11` 切换无边框全屏。
- **移动端**：iOS / iPadOS 采用 **SwiftUI + iOS 26/27 原生 Liquid Glass 液态玻璃质感** 与 iPad 横屏分栏 / 妙控键鼠适配；Android 采用 **Jetpack Compose（Material 3 自适应手机与平板）**；双端搭载统一触控手势引擎（**平板触控 / 触控板** 双模式、双指惯性滚动与捏合缩放平移）、横竖屏 **四边贴合悬浮胶囊**（闲置自动收窄为贴边细手柄，点击展开四边自适应抽屉；iOS 灵动岛机型支持切换 **应用内灵动岛状态模式** 与加固版原生触控垫），以及独立的 **类 UU 快捷功能键盘面板**（常用组合键、粘滞修饰键与功能键区）。

### 3. 协同办公、分辨率自愈与物理防窥
- **双向剪贴板**：支持文本（≤ 1 MB）与 PNG 截图（≤ 8 MB，桌面端）双向实时同步，内置 SHA-256 去重与防回环机制。
- **高速文件快传**：桌面端将文件拖入控屏窗口或点击「传文件」，经账号 HMAC-SHA256 签名通道流式发送至被控端 `Downloads\RemoteDesk`（单文件上限 200 MB，全量 SHA-256 校验与重名自动编号）。
- **保留被控端显示设置**。默认只调整串流画质，保留被控端的分辨率和刷新率。升级后如需自动匹配，请在画质设置中重新开启，断开时会尝试恢复原设置。
- **移动端防窥（v2.2.6）**。在 Android 或 iOS 上从同一账号的同步设备列表连接 Windows 或 macOS 电脑，展开悬浮胶囊，点「防窥」即可开启或关闭电脑物理屏幕的遮罩。电脑本地解除后，点「刷新」只会查询状态。旧版被控端可能显示「待确认」，此时请勿假定屏幕已遮挡。
- **Windows 会话刷新**。窗口和全屏工具栏的「刷新」会释放卡住的按键和鼠标按钮、请求新画面并同步会话状态。新版 Windows 被控端还会返回实际防窥状态。
- **防窥待确认（v2.2.5）**。当被控端暂时无法确认遮罩状态时，点击「防窥待确认」或「刷新」只会重新查询防窥状态。确认之前，请勿假定物理屏幕已经遮挡。
- **物理防窥黑屏、自定义背景与远程电源**：Windows（`WDA_EXCLUDEFROMCAPTURE`）、macOS（`NSWindow.sharingType = .none`）与 Ubuntu（`v2.2.9` 显示层调光：X11 `xrandr --brightness 0` + 背光/`ddcutil`，Wayland 背光/`ddcutil` 安全回退）均支持被控端物理黑屏防窥而远控画面完全清晰；Windows/macOS 被控端额外支持 ≤ 20 MB 的 PNG/JPG/BMP/WebP 静态图与 **GIF 动图**自定义防窥背景（每屏独立 `Cover`/`Contain` 渲染，支持本机设置与桌面控制端远程上传及热更新）；Windows 防窥时自动隐藏本地物理鼠标光标，解除防窥、被控端本地按 `Ctrl+Alt+End` 紧急退出或异常退出后可靠恢复；支持远程锁屏、二次确认重启与关机。

### 4. 零配置组网：免服务器 P2P 与自建云同步
- **免服务器 EasyTier P2P 组网（Windows & Ubuntu）**：无需自建任何服务器，在 **「网络节点 / 网络与账号」** 切换至 **「免服务器 P2P 组网」** 即可一键生成高熵私密「组网口令」（`remotedesk://p2p/v1/...`）；两端基于 RFC 5869 `HKDF-SHA256` 离线确定性派生 `AgentAuthKey`，内置多公共引导节点容灾（支持自定义节点与按需刷新 [`docs/public-peers.json`](docs/public-peers.json)）与 `-d` 自动虚拟 IP 分配；通过去中心化并发探测 `/agent/v1/info` 按 `DeviceKey` 绑定持久身份（重启换 IP 自动重绑，离线设备缓存可见），完整复用高刷串流、零 PIN 静默配对、防窥、剪贴板、文件快传、分辨率恢复与 Lite Console 全部能力；打洞失败自动走公共中继兜底并在设备卡片与串流 HUD 标注 **「公共中继 · 带宽受限」**。
- **Android 与 Windows 配对（v2.2.6）**。Android 使用原有客户端证书为每次 Sunshine HTTPS 请求重新握手，避免恢复 TLS 会话时出现 `TLSV1_ALERT_INTERNAL_ERROR`。Windows 提交 PIN 后会等待更久，收到完整回执即可返回。若提示结果待确认，请先在手机上检查配对状态，避免重复提交 PIN。
- **Android 配对修复（v2.2.5）**。修复了连接 Sunshine 2026 时自动配对卡住、配对后再次连接无响应的问题。若 HTTPS 探测超时，客户端会提示重试，保留现有配对。
- **应用内「组网帮助」与双 AI Agent 提示词（v2.2.9）**：五端「网络节点 / 网络与账号」均内置「组网帮助」弹窗，整合 4 步自建服务器教程、端口说明及双场景 AI Agent 一键复制提示词（支持直接把提示词发给 AI 助手托管部署或带教使用阿里云 300 元学生券开服）。
- 配套零依赖 Python 同步后端（[`server/sync/`](server/sync/)，Docker 内存上限仅 128 MB）与 **邀请码注册机制**，为每个账号生成独立隔离的 EasyTier 虚拟子网名称、密钥与固定虚拟 IPv4（`10.126.126.2..254`），中继白名单彻底防蹭网；服务端 TLS 握手独立运行于工作线程并具备超时保护，同时自动过滤纯控制端移动设备。
- 桌面端通过轻量系统守护服务（Windows `RemoteDeskAgent` / macOS `launchd` / Ubuntu `systemd`）永久托管 EasyTier 虚拟网卡与 Sunshine 被控进程，支持开机未登录/锁屏在线、远程点击 UAC 与零 PIN 静默配对（可选被控端独立安全密码）。
- 移动端内置 **EasyTier `no_tun`** 用户态端口转发，将目标主机流量自动映射至 `127.0.0.1` 并重写 RTSP 地址，**无需 iOS `NetworkExtension` 或 Android `BIND_VPN_SERVICE`**，不抢占设备原有 VPN 槽位，且支持 EasyTier WebSocket（`ws://:11011`）备用通道应对严格校园网。

---

## 界面预览

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/desktop.png" alt="RemoteDesk 桌面端主界面" /><br />
      <sub><strong>桌面控制端（柔和浅色模式）</strong><br />一体收纳账号云同步设备、手动局域网主机与高清连接入口</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/ios-preview.png" alt="RemoteDesk iOS 液态玻璃原生控制端" /><br />
      <sub><strong>iOS / iPadOS 原生控制端（Liquid Glass 质感）</strong><br />零拷贝 Metal 渲染、四边贴合胶囊 / 应用内灵动岛模式、平板触控与快捷功能键盘面板</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/network.png" alt="账号云同步与 EasyTier 跨网节点拓扑" /><br />
      <sub><strong>账号云同步与 EasyTier P2P 跨网节点</strong><br />登录后自动分配隔离虚拟子网与固定 IP，直连 / 中继延迟一目了然</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/host.png" alt="本机被控、守护服务与防窥协同中心" /><br />
      <sub><strong>本机被控中心与守护协同通道（石墨深色模式）</strong><br />系统级守护服务状态、Sunshine 高刷托管、独立安全密码与硬件编码器识别</sub>
    </td>
  </tr>
</table>

---

## 系统架构

```mermaid
flowchart LR
    subgraph Controllers["控制端（桌面 + 移动）"]
        Desktop["桌面控制端 (Windows / macOS / Ubuntu)\nStreamCore 硬解 · 办公/游戏双模式"]
        Mobile["移动控制端 (iOS 16+ / Android 10+)\n平板触控 · 四边胶囊/灵动岛 · 快捷键盘 · no_tun"]
    end

    Sync["阿里云账号与设备同步服务 (server/sync)\nHTTPS 11020 · 邀请码鉴权 · TLS TOFU"]

    subgraph Mesh["虚拟局域网传输层 (10.126.126.0/24)"]
        ET["EasyTier P2P 直连 / 私有中继\nTCP+UDP 11010 · WS 11011 · 移动端 no_tun"]
    end

    subgraph Hosts["受控主机（Windows / macOS / Ubuntu）"]
        Agent["跨平台守护服务 (Agent / launchd / systemd)\nTCP 47999 HMAC · 静默配对 · 租约自愈"]
        SS["Sunshine 高刷被控端\nNVENC / QSV / AMF / VideoToolbox · HTTPS 47984 / HTTP 47989"]
        Bridge["SessionBridge 交互桥\n剪贴板 · Display Restore · 防窥黑屏"]
    end

    Desktop <-->|"登录 / 心跳同步"| Sync
    Mobile <-->|"登录 / 拉取可被控主机"| Sync
    Hosts <-->|"后台心跳上报 · 固定虚拟 IP"| Sync

    Desktop <==>|"高刷音视频 / 键鼠流"| ET
    Mobile <==>|"127.0.0.1 端口转发映射"| ET
    ET <==>|"RTSP 48010 · UDP 47998/48000"| SS
    Desktop <-->|"零 PIN 配对 / 文件快传 / 协同指令"| ET
    Mobile <-->|"零 PIN 配对 / 剪贴板 / 防窥电源"| ET
    ET <-->|"HMAC-SHA256"| Agent
    Agent <-->|"IPC / 命名管道"| Bridge
    Agent --- SS
```

更多底层协议、静默配对、Display Restore 与移动端 `no_tun` 架构细节，请参考 [v2.0 架构设计文档](docs/v2-architecture.md) 与 [移动端架构设计文档](docs/mobile-architecture.md)。

---

## 快速上手与全平台下载

### 全平台安装包（`v2.4.0`）

| 平台 | 最新版本发行文件 | 下载与文档入口 | 说明 |
| --- | --- | --- | --- |
| **Windows x64** | `RemoteDesk.Windows-win-Setup.exe` | [直接下载](https://github.com/ztmylv/remote-desk/releases/latest/download/RemoteDesk.Windows-win-Setup.exe) | Velopack 一键安装包，含 `RemoteDeskAgent` 守护、D3D11VA 硬解内核与自动更新源（含 `.sha256`） |
| **macOS Universal2** | `RemoteDesk-2.4.0-macos-universal.dmg` | [Releases 下载](https://github.com/ztmylv/remote-desk/releases/latest) · [macOS 指南](docs/macos-support-guide.md) | 原生 `arm64 + x86_64` 通用镜像（含 `.zip` 与 `.sha256`） |
| **Ubuntu LTS x64** | `remotedesk_2.4.0_ubuntu24.04_amd64.deb`<br />`remotedesk_2.4.0_ubuntu22.04_amd64.deb` | [Releases 下载](https://github.com/ztmylv/remote-desk/releases/latest) · [Ubuntu 指南](docs/ubuntu-support-guide.md) | 自包含 `.deb`（兼容 Ubuntu 22.04 / 24.04 / 26.04 LTS，支持系统内 `pkexec` 一键更新） |
| **iOS / iPadOS arm64** | `RemoteDesk-2.4.0-ios-arm64-unsigned.ipa` | [Releases 下载](https://github.com/ztmylv/remote-desk/releases/latest) · [iOS 指南](docs/ios-support-guide.md) | 未签名 `.ipa`（支持 AltStore / SideStore / Sideloadly / TrollStore） |
| **Android arm64** | `RemoteDesk-2.4.0-android-arm64-preview.apk` | [Releases 下载](https://github.com/ztmylv/remote-desk/releases/latest) · [Android 指南](docs/android-support-guide.md) | CI 已签名 APK（Android 10+，`arm64-v8a`，支持直接安装或 ADB） |

> [!NOTE]
> **Windows 覆盖升级提示**：手动运行 `RemoteDesk.Windows-win-Setup.exe` 覆盖升级至 `v2.4.0` 前，建议先退出旧客户端并停止运行中的 `RemoteDeskAgent` 服务，避免文件占用导致升级延迟；无需卸载，原有配置、账号登录与设备列表均完整保留（仍停留在 `v2.2.9` 的用户可直接运行本安装包覆盖恢复）。

<details>
<summary>Ubuntu 22.04 / 24.04 / 26.04 LTS 快速安装命令</summary>

```bash
sudo apt-get update
# 以 Ubuntu 24.04 为例。22.04 请使用对应版本的 deb。
sudo apt-get install -y ./remotedesk_2.4.0_ubuntu24.04_amd64.deb
sudo systemctl enable --now remotedesk-agent.service
```

**Ubuntu 控制端（v2.2.6）** 将视频解码移到独立线程，并在支持 AVX2 的 CPU 上加速锐化。积压时会跳过部分旧画面的显示，仍按顺序解码。仪表盘的 `Decode` 包含显存回读、颜色转换和锐化耗时。如果 RTT 很低但画面滞后，可在会话中把锐化调到 0% 对比。

**Ubuntu 被控端（v2.2.6）**。在「引擎与设置」安装 Sunshine。GitHub API 返回限流错误时，amd64 版会改用指定版本的官方 Sunshine 或 EasyTier 包，并在部署前校验 SHA-256。下载受阻时，可导入本地 AppImage 或 EasyTier ZIP。Ubuntu 22.04 使用 Sunshine 系统包时，用 `sudo apt install ./文件名.deb qt6-qpa-plugins` 安装对应版本的包和 Qt 平台插件，再在「指定可执行文件」选择 `/usr/bin/sunshine`。

在「本机被控」开启「允许本机被控」。如果控制端提示连接被拒绝，在被控端运行 `ss -lnt | grep -E ':(47984|47989)\b'`。若没有输出，先检查 Sunshine 启动提示和桌面会话。若端口已监听，再核对目标 IP 和两台设备之间的防火墙规则。

完整 X11 / Wayland 能力对比与会话桥接说明见 [Ubuntu 支持与使用指南](docs/ubuntu-support-guide.md)。

</details>

<details>
<summary>macOS 13+ Universal2 安装与 Gatekeeper 放行</summary>

```bash
# 方式 1：从已下载的 Universal2 .dmg 一键安装应用、CLI 与 launchd 守护服务
bash packaging/macos/install-macos.sh --dmg ./RemoteDesk-2.4.0-macos-universal.dmg --enable-service

# 方式 2：若直接拖拽到 /Applications 安装未公证版本，首次运行请移除隔离属性
xattr -dr com.apple.quarantine /Applications/RemoteDesk.app
open /Applications/RemoteDesk.app
```

隐私权限授权（屏幕录制、辅助功能、本地网络）与常见问题见 [macOS 支持与使用指南](docs/macos-support-guide.md)。

</details>

<details>
<summary>iOS / iPadOS 16+ 未签名 .ipa 自签与安装步骤</summary>

1. 从 [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) 下载 `RemoteDesk-2.4.0-ios-arm64-unsigned.ipa`。
2. 选择任意安装工具安装至设备（无需付费 Apple 开发者账号）：
   - **AltStore / SideStore**：导入「文件」App 后在 **My Apps → `+`** 选择 `.ipa`（支持 Wi-Fi 自动续签）。
   - **Sideloadly**：USB 连接设备后拖入 `.ipa` 并输入 Apple ID 点击 **Start**。
   - **TrollStore**：在支持的系统上直接分享至 TrollStore 永久免签安装。
3. 非 TrollStore 用户首次打开前，前往 **设置 → 通用 → VPN 与设备管理** 信任开发者证书，并在 **设置 → 隐私与安全性 → 开发者模式** 开启开发者模式。

详细说明见 [iOS 支持与使用指南](docs/ios-support-guide.md)。

</details>

<details>
<summary>Android 10+ APK 直接安装与 ADB 部署</summary>

```bash
# 可选：校验文件完整性
sha256sum -c RemoteDesk-2.4.0-android-arm64-preview.apk.sha256

# 方式 1：直接传至手机/平板点击安装（按提示开启「允许安装未知应用」）
# 方式 2：通过 ADB 全新安装
adb install RemoteDesk-2.4.0-android-arm64-preview.apk
```

**Android 2.2.5 及后续版本**使用独立包名 `com.remotedesk.android.stable` 和固定签名。请保留旧预览版，单独安装「RemoteDesk 正式版」，重新登录并配对。旧版的本地设备、配对凭据和偏好设置保留在旧应用中。仅在签名兼容且版本号符合升级要求时使用 `adb install -r`。2.2.2 至 2.2.4 的公开预览版签名各不相同，不能互相覆盖。

新版默认在启动时检查 GitHub Releases。可在 **设置 → 关于 RemoteDesk Android** 关闭自动检查或点击「检查更新」。可忽略某个版本，手动检查仍会显示它。首次更新按系统提示授权，下载并校验后确认安装。远控期间不弹出更新提示。

详细说明见 [Android 支持与使用指南](docs/android-support-guide.md)。

</details>

---

### 场景 A：同校园网 / 同局域网（零服务器直连）

1. 在被控端（Windows / macOS / Ubuntu）打开 **「本机被控」**，确保 Sunshine 已通过「引擎与设置」安装并启动，复制本机显示的局域网 IPv4 或 IPv6 地址。
2. 在控制端（桌面端或 iOS / Android 移动端）进入 **「远程控制 / 我的设备 → + 添加」** 填入目标主机 IP（首次手动连接可用 4 位 PIN 完成 Sunshine 配对）。
3. 点击 **「发起高刷连接」** 即可开始低延迟串流（移动端首次扫描局域网请允许 **本地网络** 权限）。

### 场景 B：免服务器跨网 P2P 组网（零服务器开箱即用 · Windows & Ubuntu）

无需购买或部署任何云服务器，借助内置 EasyTier 公共引导节点即可实现异地 NAT 穿透与全功能远控（与「自建云同步账号」互斥切换，各自保留独立配置，手动局域网设备始终保留）：

1. **创建私密 P2P 组网（设备 A）**：
   - 打开 **「网络节点 / 网络与账号」**，顶部模式切换至 **「免服务器 P2P 组网」**，点击 **「一键创建私密组网」** 自动生成高熵组网名称、密钥与单行「组网口令」（`remotedesk://p2p/v1/...`）。
   - 如在 Windows 上使用，首次启用建议点击引导开启 **「后台守护服务 (`RemoteDeskAgent`)」**，避免无管理员权限导致虚拟网卡无法分配 IP；如需被控请同步开启 **「本机被控 → 允许本机被控」**。
2. **导入口令加入同网（设备 B）**：
   - 在另一台自己的电脑上切换至 **「免服务器 P2P 组网」**，点击 **「粘贴导入口令」** 导入同一条 `remotedesk://p2p/v1/...` 口令即可自动加入同一加密虚拟内网，并离线派生相同的 `AgentAuthKey`（无明文落盘）。
   - 客户端内置多个默认公共引导节点容灾（`tcp/udp public.easytier.cn:11010`、`tcp public.easytier.top:11010`），支持添加私有节点或按需点击 **「刷新公共节点」**（拉取 [`docs/public-peers.json`](docs/public-peers.json)，失败自动回退内置）。
3. **自动发现与全功能直连**：
   - 同网 RemoteDesk 设备自动并发探测并直接并入 **「我的设备」** 列表，以 `DeviceKey` 绑定持久身份（被控端重启换虚拟 IP 时自动重绑，不丢失已配对记录与别名；离线设备保留灰显并可手动移除）。
   - 完整支持无感自动配对、高刷串流、Lite Console、实时硬件雷达、剪贴板、文件快传、物理防窥与分辨率自动恢复。
   - 若网络处于严格 NAT 导致打洞失败，会自动通过公共节点中继兜底连通，并在设备卡片与串流 HUD 提示 **「公共中继 · 带宽受限」**（可一键切省流预设，或参考场景 C 升级自建私有中继）。

> [!CAUTION]
> **口令安全边界**：`remotedesk://p2p/v1/...` 口令包含私密组网密钥与设备控制鉴权凭证，拥有同等控制权限，**请仅在本人设备间使用**；如需临时协作或提升防护，请在 **「本机被控」** 开启「独立安全密码」与 Lite Console 细粒度开关，必要时可点击「重置口令」一键轮换密钥。

### 场景 C：自建云同步账号（增强模式 · 阿里云 3 分钟开服，五端通用）

1. **一行命令部署阿里云服务端**（支持 Ubuntu / Alibaba Cloud Linux；从高校学生领 300 元券、选型购买、安全组配置到一键部署与防坑指南，详见 [阿里云自建节点保姆级教程](docs/aliyun-server-guide.md)）：
   ```bash
   git clone https://github.com/ztmylv/remote-desk.git
   cd remote-desk
   bash server/deploy.sh
   ```
   并在阿里云控制台安全组放行入方向端口：

   | 端口 | 协议 | 用途说明 |
   | --- | --- | --- |
   | `11020` | `TCP` | 账号注册/登录、设备云同步与隔离密钥下发（HTTPS） |
   | `11010` | `TCP + UDP` | EasyTier P2P 节点发现、打洞与私有中继主端口 |
   | `11011` | `TCP` | EasyTier WebSocket 备用通道（严格校园网兜底） |

2. **客户端注册与初始化**：
   - 在 **「网络节点 / 网络与账号」** 输入同步服务器地址（`https://<服务器公网IP>:11020`）与部署脚本输出的邀请码注册/登录，首次连接核对并信任 TLS 证书指纹（TOFU）。
   - **桌面端**点击一次 **「启用后台守护服务」**，软件会自动托管 EasyTier 虚拟网卡与 Sunshine（如需被控请开启 **「本机被控 → 允许本机被控」**）。
   - **移动端（iOS / Android）** 登录即自动启用内置 EasyTier `no_tun` 端口映射，不占用系统 VPN。
3. **多设备自动发现与免密直连**：
   - 同账号下的受控主机自动出现在 **「我的设备」** 列表中（纯控制端移动设备会自动过滤不误显），选择在线主机点击 **「发起高刷连接」** 即可完成静默安全配对并进入远控。

---

## 快捷键与触控手势

### 桌面端快捷键

| 快捷键 / 入口 | 作用说明 |
| --- | --- |
| `F11` / `Ctrl + Alt + F` | 在可缩放窗口（`1280×760`）与无边框全屏之间快速切换 |
| `Ctrl + Alt` | 处于「游戏锁定」相对鼠标模式时，立即释放鼠标并退出锁定 |
| `Ctrl + Alt + G` | 在「办公自由」与「游戏锁定」鼠标模式间快速切换（macOS） |
| `Ctrl + Alt + End` | 被控端开启「物理防窥黑屏」后，在被控端本地键盘按此组合键紧急退出黑屏 |
| 顶部悬浮条「热键 / 电源」 | 发送远程组合键（`Ctrl+Alt+Del`、`Win`、`Win+D`、`Alt+Tab`、`TaskMgr`、`Win+L`）及锁屏 / 重启关机 |
| 拖放文件至画面 / 「传文件」 | 将本机文件流式发送至被控端 `Downloads\RemoteDesk` 目录（单文件上限 200 MB，SHA-256 校验） |

### 移动端触控手势、悬浮胶囊与快捷键盘（iOS / Android）

| 手势 / 控件 | 触发效果 | 说明 |
| --- | --- | --- |
| **平板触控 / 触控板切换** | 切换指针控制模式 | 在悬浮胶囊或灵动岛抽屉一键切换：「平板触控」采用绝对落点交互；「触控板」相对移动虚拟光标便于精细点选 |
| **单指轻点** | 鼠标左键点击 | 平板触控模式下点击落点位置；触控板模式下点击虚拟光标位置 |
| **单指双击并按住拖动** | 左键按住拖拽 | 拖动窗口、框选文本或滑动滚动条 |
| **双指轻点 / 单指长按** | 鼠标右键点击 | 打开远端上下文菜单 |
| **双指上下 / 左右滑动** | 惯性鼠标滚轮（垂直 / 水平） | 内置双指惯性滚动引擎，浏览网页、代码与长文档更顺滑跟手 |
| **双指捏合 / 张开** | 画面局部缩放与复位 | 放大查看高分屏小字号界面细节，配合视口坐标变换保持精准点击 |
| **三指平移** | 移动已放大视图视口 | 放大画面后用三指自由平移浏览远端桌面 |
| **四边贴合悬浮胶囊 & iOS 灵动岛** | 悬浮快捷控制台 | 横竖屏支持拖放吸附屏幕四边，闲置自动收窄为低遮挡贴边细手柄，点击展开四边自适应抽屉；iOS 灵动岛机型可切换为应用内灵动岛状态模式（内置加固版原生触控垫防误触） |
| **类 UU 快捷功能键盘面板** | 远程快捷键与功能键输入 | 提供「常用组合」与「功能键」双页签，内置 `Ctrl / Alt / Shift / Win` 粘滞修饰键、高频组合键及 F1–F12 功能键区，配合系统中文输入法覆盖办公与游戏场景 |

---

## 从源码构建

<details>
<summary>1. Windows 客户端（.NET 8 + Velopack，最快）</summary>

仓库已包含预编译好的 [`src/RemoteDesk/Native/RemoteDesk.StreamCore.dll`](src/RemoteDesk/Native/RemoteDesk.StreamCore.dll)，安装 **.NET 8 SDK** 后即可编译、测试与打包：

```powershell
# 编译 Release 客户端
dotnet build src/RemoteDesk/RemoteDesk.csproj -c Release

# 运行核心、组网、同步、原生协议与协同检查套件
dotnet run --project tests/RemoteDesk.Checks/RemoteDesk.Checks.csproj -c Release

# 运行同步服务端单元测试（需要 Python 3.12+）
python -m unittest discover -s server/sync -p "test_*.py" -v

# 生成 Windows x64 安装包与 Velopack 更新文件（输出至 artifacts/releases/2.4.0）
.\packaging\build.ps1
```

</details>

<details>
<summary>2. Windows C++ 原生串流内核（RemoteDesk.StreamCore.dll）</summary>

若修改了 [`src/RemoteDesk.StreamCore/`](src/RemoteDesk.StreamCore/) 原生代码，请安装 **Visual Studio 2022 Build Tools（C++ 桌面工作负载，含 CMake / Ninja）** 后执行：

```powershell
# 1. 拉取第三方原生依赖（third_party/moonlight-common-c 与 opus）
.\native\fetch_deps.ps1

# 2. 编译并自动更新 src/RemoteDesk/Native/RemoteDesk.StreamCore.dll
.\native\build_streamcore.ps1
```

</details>

<details>
<summary>3. Ubuntu 22.04 / 24.04 / 26.04 LTS（.deb 自包含安装包）</summary>

安装 **.NET 8 SDK** 与原生编译依赖（`build-essential cmake ninja-build pkg-config libssl-dev libavcodec-dev libavutil-dev libswscale-dev libpulse-dev dpkg-dev`）后执行（详见 [Ubuntu 支持与使用指南](docs/ubuntu-support-guide.md)）：

```bash
# 1. 拉取原生第三方依赖并编译 libRemoteDesk.StreamCore.so
bash native/fetch_deps.sh
bash native/build_streamcore_linux.sh

# 2. 运行跨平台检查套件
dotnet run --project tests/RemoteDesk.Checks/RemoteDesk.Checks.csproj -c Release

# 3. 打包 Ubuntu amd64 .deb 安装包（输出至 artifacts/releases/2.4.0/）
bash packaging/linux/build-deb.sh
```

</details>

<details>
<summary>4. macOS Universal2（.app / .dmg / .zip）</summary>

安装 **Xcode 15+**（含 macOS SDK 13.0+，零 Homebrew / CMake / FFmpeg / .NET 依赖）后执行（详见 [macOS 支持与使用指南](docs/macos-support-guide.md)）：

```bash
# 1. 编译并冒烟测试 Universal2 libRemoteDesk.StreamCore.dylib（arm64 + x86_64）
bash native/build_streamcore_macos.sh

# 2. 运行 SwiftPM 单元测试
swift test --package-path src/RemoteDesk.macOS

# 3. 编译 Universal2 RemoteDeskApp / remotedesk-agent 并打包 .app / .dmg / .zip / .sha256（输出至 dist/macos/）
bash packaging/macos/build_macos_universal.sh --skip-streamcore
```

</details>

<details>
<summary>5. iOS / iPadOS 未签名 .ipa（macOS + Xcode 16+）</summary>

需在 macOS 安装 **Xcode 16+**、**Rust 工具链**（`rustup target add aarch64-apple-ios`）与 `protoc`（详见 [iOS 支持与使用指南](docs/ios-support-guide.md)）：

```bash
# 1. 干跑校验 Xcode 工程生成器
python3 packaging/ios/generate_xcodeproj.py --dry-run

# 2. 编译 libRemoteDesk.StreamCore.a + libeasytier_ffi.a 并打包未签名 .ipa（输出至 dist/ios/）
bash packaging/ios/build_ios_unsigned_ipa.sh
```

</details>

<details>
<summary>6. Android arm64-v8a APK（Linux / macOS + JDK 17 + NDK 27）</summary>

需配置 **JDK 17**、**Android SDK 35 / NDK 27.2.12479018 / CMake 3.22.1**、**Rust**（`rustup target add aarch64-linux-android`）与 `protoc`（详见 [Android 支持与使用指南](docs/android-support-guide.md)）：

```bash
# 请先按 Android 指南配置发布签名。仅调试时可用 gradle -p src/RemoteDesk.Android :app:assembleDebug
bash packaging/android/build_android_apk.sh
```

</details>

---

## 开源许可与致谢

本项目自 v2.0.0 起以 **GNU General Public License v3.0 (GPL-3.0)** 开源协议发布，完整条款见 [LICENSE](LICENSE)。

| 关键依赖组件 | 在本项目中的用途 | 开源协议 |
| --- | --- | --- |
| [`moonlight-common-c`](https://github.com/moonlight-stream/moonlight-common-c) | 内置 GameStream / Sunshine 串流控制与加密协议核心 | GPL-3.0 |
| [`Sunshine`](https://github.com/LizardByte/Sunshine) | 被控端高刷桌面捕获与硬件编码服务端 | GPL-3.0 |
| [`EasyTier`](https://github.com/EasyTier/EasyTier) | 去中心化 P2P NAT 穿透、私有中继与移动端 `no_tun` 组网引擎 | Apache-2.0 |
| [`Opus`](https://github.com/xiph/opus) | 远控低延迟音频流编解码库 | 3-Clause BSD |
| [`Velopack`](https://github.com/velopack/velopack) | Windows 客户端安装包与增量热更新框架 | MIT |

<p align="center">
  <sub>RemoteDesk 2.4 (v2.4.0) · Built for high-refresh, zero-config cross-platform remote desktop across Windows, macOS, Ubuntu, iOS, and Android.</sub>
</p>
