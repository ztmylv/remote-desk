<p align="center">
  <img src="docs/images/hero-zh-light.svg" alt="RemoteDesk" width="100%" />
</p>

<p align="center">
  <strong>把你的桌面，带到你手边。</strong><br />
  <sub>原生跨平台远程桌面，连接 Windows、macOS、Ubuntu、iOS 与 Android。高刷新串流、设备管理和隐私控制，在一个清晰的工作流里协同。</sub>
</p>

<p align="center"><a href="https://github.com/ztmylv/remote-desk/releases/latest">下载最新版本</a> · <a href="README.en.md">English</a> · <a href="https://github.com/ztmylv/remote-desk">GitHub</a></p>

<p align="center"><img src="https://img.shields.io/badge/Release-v2.5.1-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Latest Release v2.5.1" /> <img src="https://img.shields.io/badge/Platforms-5-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Five platforms" /> <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-d6c29b?labelColor=0b0d0f&style=flat-square" alt="GPL-3.0 License" /></a></p>

<p align="center"><img src="docs/images/remotedesk-demo.gif" alt="RemoteDesk 实际运行演示" width="920" /></p>

> **一句话**：RemoteDesk 把远程桌面、设备列表、文件传输、Lite Console 和隐私控制收进一个开源平台。桌面端与移动端保留原生体验，共享设备、配对和会话逻辑。

## 先看这里

| 你想做什么 | 入口 |
| --- | --- |
| 下载并安装 | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) |
| 了解平台差异 | [Ubuntu](docs/ubuntu-support-guide.md) · [macOS](docs/macos-support-guide.md) · [iOS](docs/ios-support-guide.md) · [Android](docs/android-support-guide.md) |
| 从源码构建 | [构建与验证](#构建与验证) |
| 查看版本变化 | [v2.5.1 版本重点](#v251-版本重点) |

## 为什么是 RemoteDesk

<table><tr><td width="33%"><strong>01 · 高刷新串流</strong><br /><sub>原生 StreamCore、硬件解码与画质预设，面向低延迟远程操作。</sub></td><td width="33%"><strong>02 · 原生跨平台</strong><br /><sub>Windows、macOS、Ubuntu、iOS / iPadOS 与 Android 共同工作。</sub></td><td width="33%"><strong>03 · 隐私有边界</strong><br /><sub>防窥遮罩、权限开关、本地 Ctrl+Alt+End 与断开清理。</sub></td></tr></table>

### 真实产品界面

<p align="center"><img src="docs/images/desktop.png" alt="RemoteDesk 桌面端设备与串流控制" width="48%" /> <img src="docs/images/ios-preview.png" alt="RemoteDesk 移动端设备列表" width="19%" /></p>

RemoteDesk 的界面围绕“设备 → 路径 → 会话”展开。局域网与 EasyTier P2P 路径出现在同一设备列表中，进入会话后可以继续处理文件、进程、终端和硬件指标。

## v2.5.1 版本重点

- **全五端 P2P 界面重构与扫码直连**：桌面端（Windows / Ubuntu / macOS）统一精简 P2P 主视图，内置配网二维码展示、放大保存与二维码图片/剪贴板截图识别；移动端（iOS / Android）支持扫码或相册识图后自动加入组网、切回设备页置顶高亮目标电脑并在在线后自动发起直连（支持随时取消）。
- **协议向后兼容扩展与脱敏防呆**：`remotedesk://p2p/v1/...` 载荷新增可选目标主机信息（`h` 字段，老版本无损忽略）；全端拦截脱敏口令误复制，粘贴含 `••••` 的隐藏口令时直接给出清晰指引。
- **Windows 体验修复**：修复剪贴板被其他程序短暂占用时频繁报错且与成功提示矛盾的问题（重试 + Win32 原生回退）；修复全部输入框左侧双倍内边距导致的超大空白；修复 P2P 卡片虚拟 IP 长期停在「等待分配…」的同步问题。
- **全五端界面文案精简**：全面梳理各端高频界面、弹窗与状态提示，去掉生硬术语与冗长括号说教，统一为简洁直白的中文工具风格。

完整更新记录见 [GitHub Release v2.5.1](https://github.com/ztmylv/remote-desk/releases/tag/v2.5.1)。

## 一次连接的路径

```text
发现设备  →  完成配对  →  选择路径  →  进入会话  →  正常断开并恢复状态
   LAN / EasyTier       直连 / 延迟优先 / 中继       桌面 / 文件 / Lite Console
```

### 控制端与被控端

- **控制端**负责浏览设备、选择连接路径、发送输入和进入会话。
- **被控端**运行 RemoteDesk Agent，提供桌面、文件或系统能力。
- **会话**拥有独立的串流、输入、权限和断开清理生命周期。

## 五端支持

| 平台 | 原生入口 | 发布形态 | 适合场景 |
| --- | --- | --- | --- |
| Windows 10 / 11 | WPF + D3D11VA / DXGI + WASAPI / Opus | x64 Setup.exe | 主力工作站与被控端 |
| macOS 13+ | SwiftUI + Metal + VideoToolbox | Universal2 `.dmg` | Apple Silicon / Intel |
| Ubuntu 22.04 / 24.04 / 26.04 | Avalonia + VA-API / CUDA / FFmpeg | x86_64 `.deb` | Linux 工作站与服务器 |
| iOS / iPadOS 16+ | SwiftUI + VideoToolbox + Metal | arm64 unsigned `.ipa` | 移动控制与触控操作 |
| Android 10+ | Kotlin + Compose + AMediaCodec | arm64 Preview APK | 移动控制与快速发送 |

## 隐私与安全边界

- 防窥遮罩保持鼠标穿透、不激活窗口，并从采集中排除。
- 被控端本地保留 `Ctrl+Alt+End` 紧急解除路径。
- 权限、文件、进程和终端操作在交互用户上下文中执行，并保留 HMAC 认证。
- 状态查询只读，切换失败回滚遮罩，重连和退出释放会话资源。

详细说明见 [Ubuntu 支持指南](docs/ubuntu-support-guide.md)、[桌面架构](docs/v2-architecture.md) 与 [移动端架构](docs/mobile-architecture.md)。

## 构建与验证

<details><summary>跨平台核心检查</summary>

`dotnet run --project tests/RemoteDesk.Checks -c Release` · `python -m unittest discover -s server/sync -p "test_*.py" -v` · `git diff --check`
</details>

<details><summary>Windows / Ubuntu / macOS / iOS / Android</summary>

平台构建命令与依赖见 [AGENTS.md](AGENTS.md) 和对应平台指南。Windows 使用 `./native/fetch_deps.ps1`、`./native/build_streamcore.ps1` 与 `dotnet build src/RemoteDesk -c Release`。Ubuntu 使用 `bash native/fetch_deps.sh`、`bash native/build_streamcore_linux.sh`。macOS、iOS 与 Android 的验证命令集中在 [构建说明](README.en.md#build-from-source)。
</details>

## 设计与项目资料

- [桌面架构](docs/v2-architecture.md)
- [移动端架构](docs/mobile-architecture.md)
- [平台支持指南](docs/)
- [发布与更新说明](AGENTS.md)

## 开源协议

RemoteDesk 使用 [GNU GPL-3.0](LICENSE) 发布。第三方组件和对应许可证见 [License & Acknowledgments](README.en.md#license--acknowledgments)。
