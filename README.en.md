<p align="center">
  <a href="site/"><img src="docs/images/hero-en-light.svg" alt="RemoteDesk" width="100%" /></a>
</p>

<p align="center">
  <strong>Bring your desktop closer.</strong><br />
  <sub>A native, cross-platform remote desktop for Windows, macOS, Ubuntu, iOS and Android. High-refresh streaming, device control and privacy boundaries in one clear workflow.</sub>
</p>

<p align="center">
  <a href="README.md">中文</a> · <a href="site/">Product site</a> · <a href="https://github.com/ztmylv/remote-desk/releases/latest">Download latest</a> · <a href="https://github.com/ztmylv/remote-desk">GitHub</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Release-v2.4.0-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Latest Release v2.4.0" />
  <img src="https://img.shields.io/badge/Platforms-5-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Five platforms" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-d6c29b?labelColor=0b0d0f&style=flat-square" alt="GPL-3.0 License" /></a>
</p>

<p align="center"><img src="docs/images/remotedesk-demo.gif" alt="RemoteDesk remote desktop demo" width="920" /></p>

> **See the product**: [`site/` product site](site/) · **Start connecting**: [`v2.4.0` latest release](https://github.com/ztmylv/remote-desk/releases/latest) · **Understand the system**: [`Desktop architecture`](docs/v2-architecture.md)

## What is RemoteDesk

RemoteDesk brings remote desktop, device lists, file transfer, Lite Console and privacy controls into one open-source platform. Desktop and mobile clients keep their native strengths while sharing one device, pairing and session model.

- **High-refresh streaming**: StreamCore, hardware decode and tunable quality presets for low-latency remote work.
- **Native across platforms**: Windows, macOS, Ubuntu, iOS / iPadOS and Android in one workflow.
- **Privacy with boundaries**: Privacy overlays, permission switches, local `Ctrl+Alt+End` emergency release and disconnect cleanup.
- **A complete workflow**: Device discovery, P2P / relay paths, file transfer, process and terminal tools in one device view.

### Quick entry points

| If you want to | Start here |
| --- | --- |
| Download and install | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) |
| Compare platform details | [Platform guides](docs/ubuntu-support-guide.md) · [macOS](docs/macos-support-guide.md) · [iOS](docs/ios-support-guide.md) · [Android](docs/android-support-guide.md) |
| Build from source | [Build from source](#build-from-source) |
| Read the latest changes | [What's new in v2.4](#whats-new-in-v24) |

---
## What's New in v2.4

> [!IMPORTANT]
> **[RemoteDesk v2.4.0](https://github.com/ztmylv/remote-desk/releases/tag/v2.4.0) · Phase 2 Lite Console, Live Hardware Radar, Resumable Transfers, Mini Terminal & GPU Process Sort**
>
> - **Stream-Free Lite Console & Live Hardware Metrics Radar**: Device cards across all 5 platforms display live host CPU / GPU / VRAM / RAM usage and temperature telemetry (backward-compatible optional `hardwareMetrics` sync field). Supports on-demand desktop thumbnails with strict fail-closed privacy & lock-screen gating (never leaks the desktop when privacy mode or lock screen is active) and one-click Lite Console access without starting a full video stream.
> - **4 MiB Chunked Resumable Bidirectional File Manager & Mobile Quick Send**: Browse remote directories and transfer files bidirectionally in 4 MiB resumable chunks with SHA-256 verification across all 5 platforms. Android adds system **Share Intent** Quick Send, while iOS maintains its zero-`.appex` design (1 free Apple ID app slot) with in-app Photos/Files Quick Send.
> - **Least-Privilege User-Context Process Manager (with GPU Sort) & WebSocket Mini Terminal**: Windows, macOS, and Ubuntu hosts isolate file, process, and terminal actions inside the interactive user context with granular host permission toggles. The process manager adds per-process GPU telemetry and **GPU sorting** across all 5 platforms, alongside an HMAC-authenticated native pseudo-terminal (Windows ConPTY / macOS & Linux PTY over WebSocket).
> - **Mobile Mesh & Session Bridge Hardening**: Hardened EasyTier `no_tun` agent port-forward recovery on mobile, fixed Windows `SessionBridge` multi-instance named pipe ACL and launch coalescing, and aligned Lite Console timeouts and VRAM formatting.
> - **Upgrade Notes & Verification**: Users on `v2.3.0` or earlier in-app-update-capable builds can upgrade directly. Before manually running `RemoteDesk.Windows-win-Setup.exe` for an in-place Windows overwrite, quit the running client and stop the `RemoteDeskAgent` service to avoid file locks (settings and device profiles are preserved). Updating both controller and host to `v2.4.0` is recommended for full Lite Console capabilities.
>
> **Earlier releases**
>
> - **`v2.3.0` 5-Platform Active Update Prompts, Privacy 2.0 & Zero-Reencode Replay**: Unified native Markdown active update dialogs with three-state DND rules across all 5 platforms plus one-click Ubuntu `pkexec apt-get install` `.deb` updates; added an HMAC-authenticated SSE event stream on `AgentPeerServer`, Windows Raw Input tiered physical intrusion alerts (optional auto-lock on `Ctrl+Alt+End`) and 4 WebView-free native dynamic decoy themes; added zero-reencode `StreamCore` ring-buffer instant replay, manual long recording (fast AAC `faststart` `.mp4` export), and lossless PNG screenshots.
>
> - **`v2.2.10` Windows Startup Crash Hotfix (Privacy Background Fit-Mode Initialization Guard)**: Fixed the WPF `InitializeComponent()` `NullReferenceException` triggered by `HostPrivacyBgFitModeChanged` on Windows `v2.2.9`, and added initialization guards, exception rollback, and automated XAML regression checks for local and remote privacy background handlers.
>
> - **`v2.2.9` Ubuntu Display-Layer Privacy Mode, Custom Privacy Backgrounds & 5-Platform Network Help**: Added Ubuntu display-layer privacy dimming (X11 `xrandr --brightness 0` + backlight/`ddcutil`, Wayland backlight/`ddcutil` safe fallback, `Ctrl+Alt+End` emergency dismiss and crash recovery), custom PNG/JPG/BMP/WebP/animated GIF privacy backgrounds (<= 20 MB) on Windows & macOS hosts with desktop remote upload and live hot-reload, and a 5-platform in-app **Network Help** sheet with 4-step guide and dual AI Agent prompts.
>
> - **`v2.2.8` Route-Switch LAN Fallback Fix & EasyTier UDP Multi-Thread Latency**: Prevented `Force Relay` from probing or falling back to LAN, prioritized virtual IP probing in `Latency First`, and enabled `--default-protocol udp --multi-thread` on desktop and `default_protocol = "udp"` on mobile `no_tun` to lower relay latency.
>
> - **`v2.2.7` EasyTier Three-Mode Routing Selector**: Added **Auto Direct** / **Latency First** / **Force Relay** across all 5 platforms using a unified `routeMode` field (enable on both controller and host for symmetric routing).
>
> - **`v2.2.6` Ubuntu, pairing and mobile privacy fixes**: Fixed the Ubuntu Engines & Settings crash, added verified fallback engine downloads on GitHub rate limits, moved Ubuntu decoding to a dedicated thread, fixed Android/Windows TLS and PIN pairing issues, and added mobile capsule **Privacy** controls for synced Windows and macOS hosts.
>
> - **`v2.2.5` fixes intermittent Windows privacy status errors and Android pairing and reconnection stalls.** The new Android app supports in-app updates and installs alongside Preview. Sign in and pair again on first use.
> - **`v2.2.4` Windows privacy and video fixes**. Update the host to check privacy curtain coverage in physical pixels when enabled and when display settings change. Update the controller to exclude decoder padding that could appear as a green strip at the bottom of the stream.
> - **`v2.2.3` Mobile Controls Overhaul & Privacy Cursor Fix**:
>   - **Tablet-Style Touch Mode & Unified Mobile Gesture Engine (iOS / Android)**: Rebuilt the cross-platform touch gesture engine, viewport transforms, and inertial two-finger scrolling with a new tablet-style touch mode for smoother tapping, dragging, right-click, and zoom/pan.
>   - **Edge-Hugging Floating Capsule & 4-Edge Adaptive Drawer**: Supports horizontal/vertical edge docking, auto-slimming into a low-profile idle handle, and 4-edge adaptive drawer expansion.
>   - **iOS In-App Dynamic Island Mode**: Adds an in-app Dynamic Island status mode on supported iPhones backed by a hardened native touch pad to prevent gesture conflicts and edge misfires.
>   - **UU-Style Mobile Shortcut & Function Keyboard Panel**: Adds a dedicated panel for frequent shortcuts, modifier combos, and function keys during mobile remote sessions.
>   - **Windows Privacy-Screen Hardware Cursor Suppression**: Hides the local host hardware cursor while the physical privacy curtain is active and reliably restores it on exit or failure.
> - **iOS / iPadOS 16+ Native Controller (`arm64`)**: Built in pure **SwiftUI + UIKit + Metal (`MTKView` + CAS sharpening)** with native **iOS 26/27 Liquid Glass** visual materials, a zero-copy **NV12 VideoToolbox -> Metal** hardware decode pipeline, **Tablet Touch / Trackpad** unified gestures, a **4-edge floating capsule / in-app Dynamic Island mode**, and a **UU-style shortcut & function keyboard panel**. Embeds **EasyTier `no_tun`** user-space port forwarding so no Apple VPN/NetworkExtension entitlement is needed—distributed as an **unsigned `.ipa`** ready for AltStore, SideStore, Sideloadly, or TrollStore ([iOS Guide (ZH)](docs/ios-support-guide.md)).
> - **Android 10+ Native Controller (`arm64-v8a`)**: Built with **Kotlin + Jetpack Compose (Material 3)** adaptive phone/tablet navigation, NDK **`AMediaCodec`** zero-copy hardware decoding, **`AAudio` / `Opus`** low-latency audio, unified **Tablet Touch / Trackpad** gestures with inertial two-finger scrolling, a **4-edge floating capsule**, a **shortcut & function keyboard panel**, and embedded **EasyTier `no_tun`** that never hijacks your system VPN slot. Ships as a CI-signed **`.apk`** for immediate installation ([Android Guide (ZH)](docs/android-support-guide.md)).
> - **macOS 13+ Universal2 & Ubuntu LTS Self-Contained Packages**: Native `arm64` + `x86_64` macOS `.dmg` (VideoToolbox + Metal CAS, zero .NET/Homebrew/Rosetta 2 dependencies) and self-contained `.deb` packages for **Ubuntu 22.04 / 24.04 / 26.04 LTS** with VA-API/CUDA decoding and `systemd` integration.
> - **`v2.2.2` Remote sessions** preserve the host display mode by default. Windows fixes privacy curtain click-through, improves keyboard focus, dragging and decoding, and adds Refresh to both toolbars. Update both ends for full functionality.
> - **`v2.2.1` Reliability & Engineering Hardening**:
>   - **StreamCore Deadlock Elimination**: Eliminated video/audio teardown deadlocks across Windows, Linux, and Apple backends with guaranteed Moonlight connection cleanup.
>   - **3-OS Display Restore & Self-Healing Leases**: Persisted display-mode restoration across Windows, Ubuntu, and macOS, backed by session timeout watchdogs and self-healing controlling-state leases.
>   - **EasyTier `ws://:11011` Relay & Mobile `no_tun` Hotfix**: Added WebSocket (`ws://:11011`) relay fallback for strict campus/corporate firewalls and hot-patched mobile `no_tun` port forwards and connect timeouts.
>   - **Sync Server TLS & Device Filtering**: Moved sync server TLS handshakes to worker threads with timeout protection, surfaced inner client diagnostics, deduplicated device identities, and automatically filtered controller-only mobile devices out of controllable host lists.

---

## 5-Platform Support Matrix

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/ecosystem-en-dark.svg" />
    <source media="(prefers-color-scheme: light)" srcset="docs/images/ecosystem-en-light.svg" />
    <img src="docs/images/ecosystem-en-light.svg" alt="RemoteDesk 2.4 Five-Platform Ecosystem" width="100%" />
  </picture>
</p>

| Platform | Role | Min OS & Arch | Graphics / Decode Stack | Cross-Network Mode | Installer & Guide |
| --- | --- | --- | --- | --- | --- |
| **Windows** | Host & Client | Windows 10 / 11 (`x64`) | WPF (Mica / Dark) · D3D11VA · WASAPI / Opus | `RemoteDeskAgent` (`LocalSystem`) + EasyTier Wintun | `RemoteDesk.Windows-win-Setup.exe` |
| **macOS** | Host & Client | macOS 13.0+ (`arm64` + `x86_64`) | SwiftUI + AppKit · Metal CAS · VideoToolbox | `launchd` Daemon + EasyTier `utun` | `.dmg` · [macOS Guide (ZH)](docs/macos-support-guide.md) |
| **Ubuntu** | Host & Client | Ubuntu 22.04 / 24.04 / 26.04 LTS (`amd64`) | Avalonia · VA-API / CUDA / FFmpeg · PulseAudio / PipeWire | `systemd` + Polkit + EasyTier TUN | `.deb` · [Ubuntu Guide (ZH)](docs/ubuntu-support-guide.md) |
| **iOS / iPadOS** | Controller | iOS / iPadOS 16.0+ (`arm64`) | SwiftUI (Liquid Glass) · Metal NV12 CAS · VideoToolbox | EasyTier `no_tun` -> `127.0.0.1` (Zero VPN) | Unsigned `.ipa` · [iOS Guide (ZH)](docs/ios-support-guide.md) |
| **Android** | Controller | Android 10+ (API 29, `arm64-v8a`) | Jetpack Compose M3 · `SurfaceView` · `AMediaCodec` + `AAudio` | EasyTier `no_tun` -> `127.0.0.1` (Zero VPN) | Signed `.apk` · [Android Guide (ZH)](docs/android-support-guide.md) |

---

## Why RemoteDesk 2.4?

| Dimension | Traditional DIY Stack (Manual Moonlight + RustDesk) | RemoteDesk 2.4 Unified Platform |
| --- | --- | --- |
| **Streaming Experience** | External launcher spawning separate pop-up windows | **Built-in native `StreamCore`** across all 5 platforms—hardware decode, audio, and input run directly inside the app |
| **Input & Focus Modes** | Full-screen mouse grab by default; awkward for everyday desktop work | **Windowed / Fullscreen instant toggle** with Dynamic Capsule bar and **Office Free Pointer / Game Relative Lock** modes |
| **Networking & Pairing** | Manual IP/key entry, browser PIN prompts, UAC/permission blocks | **Cloud Account Sync + Background Daemons**: invite-code isolation, static virtual IPs (`10.126.126.x`), and zero-PIN silent pairing |
| **Mobile Ergonomics** | Mobile VPN slot conflicts, forced enterprise certs, clunky touch cursor | **VPN-free `no_tun` port forwarding**, unified **Tablet Touch / Trackpad** gestures with inertial scroll, **4-edge floating capsule** (plus **iOS in-app Dynamic Island mode**), and a **shortcut & function keyboard panel** |
| **Productivity & Privacy** | Disconnected clipboard, file transfer, resolution, and privacy tools | **Unified HMAC-SHA256 channel**: bidirectional clipboard, 200 MB file transfer, 3-OS display restore, and Windows/macOS/Ubuntu physical privacy screen (custom image & animated GIF backgrounds on Windows/macOS) |

---

## Core Capabilities

### 1. Native High-Refresh Streaming Engine (`RemoteDesk.StreamCore`)
- Built on `moonlight-common-c` with platform-native crypto (`bcrypt` on Windows, `CommonCrypto` on Apple, `OpenSSL` on Linux/Android) and `Opus` low-latency audio (`WASAPI`, `CoreAudio`, `PulseAudio`/`PipeWire`, `AAudio`).
- Hardware-accelerated H.264 / HEVC / AV1 decoding via **D3D11VA** (Windows), **VideoToolbox + zero-copy NV12 Metal** (macOS/iOS), **VA-API / CUDA** with multi-threaded FFmpeg fallback (Ubuntu), and **NDK `AMediaCodec`** (Android).
- Supports `1080p120`, `2K60`, Bandwidth Saver, and custom resolution/FPS/bitrate (`5–150 Mbps`) with live in-session quality switching and FidelityFX CAS sharpening.

### 2. Desktop & Mobile Craftsmanship
- **Desktop**: Soft Light and Graphite Dark themes with Windows 11 **Mica** navigation rails, macOS **NSVisualEffectView** translucency, WPF micro-motion transitions, and an auto-hiding fullscreen **Dynamic Capsule** bar.
- **Mobile**: Native **Liquid Glass** surfaces on iOS/iPadOS and adaptive **Material 3** phone/tablet layouts on Android, sharing a unified touch gesture engine (**Tablet Touch / Trackpad** modes, inertial two-finger scroll, pinch zoom & pan), a **4-edge floating capsule** that slims into a low-profile idle handle and expands an adaptive drawer (with **iOS in-app Dynamic Island mode** & hardened native touch pad on supported iPhones), a **UU-style shortcut & function keyboard panel** (sticky `Ctrl/Alt/Shift/Win` modifiers, combos & F-keys), UTF-8 IME proxy, and external Bluetooth/Magic Keyboard & mouse pass-through.

### 3. Productivity, Adaptive Display & Physical Privacy
- **Bidirectional Clipboard**: Real-time sync for text (`<= 1 MB`) and PNG screenshots (`<= 8 MB`) with echo-loop suppression.
- **High-Speed File Transfer**: Drag-and-drop or pick files up to `200 MB` over the HMAC-SHA256 authenticated channel to the host's `Downloads\RemoteDesk` folder with full SHA-256 verification.
- **Host display settings** stay unchanged by default. To match the host display to the stream, opt in again after upgrading. RemoteDesk attempts to restore the original mode on disconnect.
- **Mobile privacy controls (v2.2.6)**. On Android or iOS, connect to a synced Windows or macOS computer on the same account. Expand the floating capsule and tap **Privacy** (防窥) to turn the physical screen curtain on or off. After someone dismisses it locally, **Refresh** only checks the status. Older hosts may report no status. Treat the physical display as potentially visible until confirmed.
- **Refresh** on the Windows session toolbar releases stuck keys and buttons, requests a new video frame and syncs session state in windowed or fullscreen mode. Updated Windows hosts also report the actual privacy screen state.
- **Privacy status pending (v2.2.5)**. If the host cannot confirm the curtain state, click the pending privacy button or **Refresh** to check again without toggling the curtain. Until confirmed, treat the physical display as potentially visible.
- **Physical Privacy Screen, Custom Backgrounds & Remote Power (Windows, macOS & Ubuntu Hosts)**: Uses `WDA_EXCLUDEFROMCAPTURE` (Windows), `NSWindow.sharingType = .none` (macOS), and display-layer dimming on Ubuntu (`v2.2.9`: X11 `xrandr --brightness 0` + backlight/`ddcutil`; Wayland backlight/`ddcutil` with safe fallback) to black out the host's physical monitor while keeping the remote stream crystal clear. Windows and macOS hosts also support custom PNG/JPG/BMP/WebP and animated GIF privacy backgrounds (`<= 20 MB`, per-monitor `Cover`/`Contain`, live hot-reload, local config & desktop remote upload). Windows suppresses the local hardware cursor while active and reliably restores on exit, `Ctrl+Alt+End` emergency release (`Cmd+Ctrl+Option+Esc` on macOS), or crash recovery—plus remote lock, restart, and shutdown with confirmation.

### 4. Zero-Config Networking: Serverless P2P & Self-Hosted Cloud Sync
- **Serverless EasyTier P2P Mesh (Windows & Ubuntu)**: Connect across networks with zero self-hosted infrastructure. Switch to **Serverless P2P Mesh** under **Network & Account** to generate a high-entropy invite URI (`remotedesk://p2p/v1/...`). Both ends deterministically derive the same `AgentAuthKey` offline via RFC 5869 `HKDF-SHA256`, connect through built-in multi-peer public bootstrap relays (with custom peer support and on-demand refresh from [`docs/public-peers.json`](docs/public-peers.json)) using automatic `-d` virtual IPs, and discover peers concurrently via `/agent/v1/info` bound by `DeviceKey` (seamless IP rebind across reboots and offline cache). All features—silent AutoPair, high-refresh streaming, Lite Console, clipboard, file transfer, privacy curtain, and display restore—work identically. Strict-NAT sessions gracefully fall back to public relay with a non-blocking **Public Relay · Bandwidth Limited** badge on device cards and stream HUDs.
- **Android and Windows pairing (v2.2.6)**. Android performs a fresh handshake with the existing client certificate for each Sunshine HTTPS request to avoid `TLSV1_ALERT_INTERNAL_ERROR` during session resumption. Windows allows more time for PIN submission and returns as soon as it receives the full reply. If the result is uncertain, check the pairing status on the phone before submitting another PIN.
- **Android pairing fix (v2.2.5)**. Fixed stalls during automatic pairing and reconnection with Sunshine 2026. If the HTTPS check times out, Android prompts you to retry and keeps the existing pairing.
- **In-App Network Help & Dual AI Agent Prompts (v2.2.9)**: All 5 platforms include a **Network Help** sheet under Network & Account with a 4-step self-hosted deployment walkthrough, required firewall ports, and one-click copyable AI Agent prompts for both existing servers and Aliyun student-coupon onboarding.
- Lightweight zero-dependency Python sync server ([`server/sync/`](server/sync/)) with **invite-code registration**, TOFU TLS certificate pinning, and per-account isolated EasyTier networks (`10.126.126.2..254`).
- System-level background daemons (**`RemoteDeskAgent`** on Windows `LocalSystem`, **`remotedesk-agent.service`** on Ubuntu `systemd`, **`com.remotedesk.agent`** on macOS `launchd`) keep EasyTier and Sunshine running across lock screens and reboots with zero-PIN pairing and optional secondary host security passwords.
- Unified **Engine Center** automatically fetches and manages **Sunshine** and **EasyTier** binaries with mirror acceleration, offline import, and **Velopack** incremental updates on Windows.

---

## Interface Gallery

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/desktop.png" alt="RemoteDesk Desktop Client (Soft Light Theme)" /><br />
      <sub><strong>Desktop Workspace (Soft Light Theme)</strong><br />Unified device list, quick-launch profiles, and native high-refresh streaming</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/ios-preview.png" alt="RemoteDesk iOS and iPadOS Native Controller (Liquid Glass)" /><br />
      <sub><strong>iOS &amp; iPadOS Controller (Liquid Glass)</strong><br />Zero-copy VideoToolbox + Metal rendering, 4-edge capsule / Dynamic Island mode, Tablet Touch &amp; shortcut keyboard</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/network.png" alt="Cloud Account Sync and EasyTier P2P Mesh Topology" /><br />
      <sub><strong>Cloud Sync &amp; EasyTier Mesh Nodes</strong><br />Isolated virtual subnets, static virtual IPs, and real-time P2P vs. relay latency</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/host.png" alt="Managed Host Control and Privacy Center (Graphite Dark Theme)" /><br />
      <sub><strong>Host Control &amp; Privacy Center (Graphite Dark)</strong><br />Background daemon health, Sunshine GPU encoder detection, and security password lock</sub>
    </td>
  </tr>
</table>

---

## System Architecture

```mermaid
flowchart LR
    subgraph Desktop["Desktop Controllers & Hosts (Windows · macOS · Ubuntu)"]
        DUI["Desktop Client<br/>(WPF · SwiftUI · Avalonia)"]
        DCore["Native StreamCore<br/>(D3D11VA · VideoToolbox · VA-API)"]
        Agent["Background Daemon<br/>(RemoteDeskAgent · systemd · launchd)"]
        SS["Sunshine Host<br/>(HTTPS 47984 · HTTP 47989 · NVENC · VideoToolbox · VA-API)"]
        Bridge["Session Bridge<br/>(Clipboard · Display Restore · WDA Privacy)"]
    end

    subgraph Mobile["Mobile Controllers (iOS 16+ · Android 10+)"]
        MUI["iOS (Liquid Glass) / Android (Compose M3)<br/>(4-Edge Capsule / Dynamic Island · Touch &amp; Key Panel)"]
        MCore["Static / JNI StreamCore<br/>(VideoToolbox Metal · AMediaCodec)"]
        MET["Embedded EasyTier FFI<br/>(no_tun · port_forward -> 127.0.0.1)"]
    end

    Sync["Self-Hosted Sync Server (server/sync/)<br/>(HTTPS 11020 · Invite Auth · TLS TOFU)"]

    subgraph Mesh["EasyTier Encrypted Mesh (10.126.126.0/24)"]
        ET["P2P Hole Punching &amp; Whitelisted Relay<br/>(TCP+UDP 11010 · WebSocket ws://:11011)"]
    end

    DUI --- DCore
    DUI <-->|"Account &amp; Host Sync"| Sync
    Agent <-->|"25s Heartbeat · Static Virtual IP"| Sync
    MUI --- MCore
    MUI <-->|"Sync (Controller-only)"| Sync
    MCore -->|"LAN Direct or 127.0.0.1"| MET
    MET <==>|"Encrypted Tunnel"| ET
    DCore <==>|"High-Refresh A/V &amp; Input"| ET
    ET <==>|"RTSP 48010 · UDP 47998/48000 · Control"| SS
    DUI <-->|"Zero-PIN Pair · Files · Clipboard"| ET
    MUI <-->|"Zero-PIN Pair · Clipboard · Power"| ET
    ET <-->|"TCP 47999 HMAC-SHA256"| Agent
    Agent <-->|"Local IPC"| Bridge
    Agent --- SS
```

For deeper protocol and networking specifications, see [v2.0 Architecture Design (ZH)](docs/v2-architecture.md) and [Mobile Architecture Design (ZH)](docs/mobile-architecture.md).

---

## Quick Start & Downloads

Download the latest `v2.4.0` binaries from [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest):

| Platform | Package Filename (`v2.4.0`) | Download & Guide |
| --- | --- | --- |
| **Windows 10/11 (`x64`)** | `RemoteDesk.Windows-win-Setup.exe` | [Direct Installer](https://github.com/ztmylv/remote-desk/releases/latest/download/RemoteDesk.Windows-win-Setup.exe) · [All Assets](https://github.com/ztmylv/remote-desk/releases/latest) |
| **macOS 13+ (`Universal2`)** | `RemoteDesk-2.4.0-macos-universal.dmg` | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) · [macOS Guide (ZH)](docs/macos-support-guide.md) |
| **Ubuntu LTS (`amd64`)** | `remotedesk_2.4.0_ubuntu24.04_amd64.deb` / `remotedesk_2.4.0_ubuntu22.04_amd64.deb` | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) · [Ubuntu Guide (ZH)](docs/ubuntu-support-guide.md) |
| **iOS / iPadOS 16+ (`arm64`)** | `RemoteDesk-2.4.0-ios-arm64-unsigned.ipa` | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) · [iOS Guide (ZH)](docs/ios-support-guide.md) |
| **Android 10+ (`arm64-v8a`)** | `RemoteDesk-2.4.0-android-arm64-preview.apk` | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) · [Android Guide (ZH)](docs/android-support-guide.md) |

> [!NOTE]
> **Windows Manual Overwrite Upgrade**: Before running `RemoteDesk.Windows-win-Setup.exe` (`v2.4.0`) manually to upgrade in-place, quit the running client and stop the `RemoteDeskAgent` service to prevent file locks. No uninstall is needed—all local settings, account credentials, and device profiles are preserved (users still on `v2.2.9` can run this installer directly to recover).

<details>
<summary><strong>Platform Install Guides (Ubuntu · macOS · iOS · Android)</strong></summary>

#### Ubuntu 22.04 / 24.04 / 26.04 LTS (`amd64`)
Self-contained `.deb` package—no pre-installed .NET Runtime required:
```bash
sudo apt-get update
# For Ubuntu 22.04, use the matching deb instead.
sudo apt-get install -y ./remotedesk_2.4.0_ubuntu24.04_amd64.deb
sudo systemctl enable --now remotedesk-agent.service
```
Or use the repository helper script (auto-installs clipboard tools and enables `systemd`):
```bash
bash packaging/linux/install-ubuntu.sh --deb ./remotedesk_2.4.0_ubuntu24.04_amd64.deb --enable-service
```

**Ubuntu client (v2.2.6)** runs video decoding on a separate thread and accelerates sharpening on CPUs with AVX2. When frames queue up, it decodes them in order but skips displaying some older frames. The dashboard’s `Decode` time includes GPU readback, color conversion and sharpening. If the picture lags despite a low RTT, try setting sharpening to 0% during the session to compare.

**Ubuntu hosts (v2.2.6)**. Install Sunshine under Engines & Settings. When the GitHub API rate-limits release queries, the amd64 build downloads a pinned official Sunshine or EasyTier package and verifies its SHA-256 before installing. If downloads are blocked, import a local Sunshine AppImage or EasyTier ZIP. On Ubuntu 22.04, use `sudo apt install ./filename.deb qt6-qpa-plugins` to install the matching Sunshine system package and Qt platform plugins, then select `/usr/bin/sunshine` as the executable.

Enable hosting on the Host page. If the client reports a refused connection, run `ss -lnt | grep -E ':(47984|47989)\b'` on the host. If neither port is listening, check Sunshine's startup message and the desktop session. If both are listening, verify the destination IP and firewall rules between the devices.

#### macOS 13+ Universal2 (`arm64` + `x86_64`)
Drag `RemoteDesk.app` from `RemoteDesk-2.4.0-macos-universal.dmg` into `/Applications`, or install with `launchd` daemon setup:
```bash
# Option 1: Install from .dmg and register launchd background daemons
bash packaging/macos/install-macos.sh --dmg ./RemoteDesk-2.4.0-macos-universal.dmg --enable-service

# Option 2: Clear quarantine attribute if opening an unnotarized build directly
xattr -dr com.apple.quarantine /Applications/RemoteDesk.app
open /Applications/RemoteDesk.app
```

#### iOS / iPadOS 16+ Unsigned `.ipa` (AltStore · SideStore · Sideloadly · TrollStore)
1. Download `RemoteDesk-2.4.0-ios-arm64-unsigned.ipa` (optional verify: `shasum -a 256 -c RemoteDesk-2.4.0-ios-arm64-unsigned.ipa.sha256`).
2. Install via your preferred sideloading tool:
   - **AltStore / SideStore**: Import the `.ipa` into the Files app, tap **My Apps -> `+`**, and install (zero `.appex` extensions; consumes only 1 free Apple ID app slot).
   - **Sideloadly**: Drag the `.ipa` into Sideloadly over USB/Wi-Fi, sign with your Apple ID, and click **Start**.
   - **TrollStore**: Share to TrollStore and tap **Install** for permanent installation without 7-day expiry.
3. For AltStore / SideStore / Sideloadly, trust your certificate in **Settings -> General -> VPN & Device Management**, enable **Settings -> Privacy & Security -> Developer Mode**, and allow **Local Network** access when prompted.

#### Android 10+ `.apk` (`arm64-v8a`)
For a fresh installation, open `RemoteDesk-2.4.0-android-arm64-preview.apk` on the device or use ADB.
```bash
adb install RemoteDesk-2.4.0-android-arm64-preview.apk
```

**Android 2.2.5 and later releases** use a separate application ID (`com.remotedesk.android.stable`) and a persistent signing key. Keep the old Preview installed and install **RemoteDesk 正式版** alongside it. Sign in and pair again. Local profiles, pairing credentials and preferences stay in the old app. Use `adb install -r` only for compatible signing certificates and version codes. Public Previews 2.2.2 through 2.2.4 used different signing keys and cannot update one another in place.

The new app checks GitHub Releases at startup. Go to **Settings → About RemoteDesk Android** to turn off automatic checks or check manually, including versions you chose to ignore. On the first update, authorize the app to install updates. Confirm installation after download and verification. Update prompts wait until the remote session ends.

</details>

### Scenario A: LAN / Campus Network Direct (Zero Server)

1. Install RemoteDesk on both your controller and host devices.
2. On the host, open **Host Control**, ensure **Sunshine** is installed and running via **Engines & Settings**, and copy the displayed LAN IPv4 or IPv6 address.
3. On the controller, go to **Remote Control -> `+ Add`**, enter the host IP, complete the one-time 4-digit Sunshine PIN pair if prompted, and start streaming.

### Scenario B: Serverless EasyTier P2P Mesh (Zero Server · Out of the Box on Windows & Ubuntu)

Connect across external networks without renting or deploying any server. **Serverless P2P Mesh** and **Self-Hosted Cloud Sync** are mutually exclusive network modes that preserve their own independent settings, while manual LAN devices are always retained:

1. **Create a Private P2P Mesh (Device A)**:
   - Open **Network & Account**, switch the top mode selector to **Serverless P2P Mesh**, and click **Create Private Mesh** to generate a high-entropy network name, secret, and single-line invite URI (`remotedesk://p2p/v1/...`).
   - On Windows, enable the **Background Service (`RemoteDeskAgent`)** when prompted so EasyTier can allocate a Wintun virtual IP without UAC prompts; enable **Host Control -> Allow Hosting** on machines you want to control.
2. **Import the Invite URI (Device B)**:
   - Switch Device B to **Serverless P2P Mesh** and paste the same `remotedesk://p2p/v1/...` URI. Both ends join the same encrypted EasyTier mesh and offline-derive the matching 256-bit `AgentAuthKey` via `HKDF-SHA256` (secrets are encrypted at rest via `SecretProtector`).
   - Uses built-in multi-peer public bootstrap nodes (`tcp/udp public.easytier.cn:11010`, `tcp public.easytier.top:11010`) with failover, custom/private peer overrides, and on-demand catalog refresh from [`docs/public-peers.json`](docs/public-peers.json) (silently falls back to built-ins if unreachable).
3. **Auto-Discovery & Full-Feature Streaming**:
   - Peer RemoteDesk hosts are discovered concurrently and shown directly in **My Devices**, bound persistently by `DeviceKey` (automatic virtual IP rebind after reboot without losing pairing or aliases; offline hosts stay cached and removable).
   - Full feature parity: silent zero-PIN AutoPair, native high-refresh streaming, Lite Console, Live Hardware Radar, bidirectional clipboard, file transfer, privacy curtain, and display auto-match/restore.
   - If UDP hole punching cannot traverse a strict NAT, traffic falls back through public relay without blocking the connection and displays an amber **Public Relay · Bandwidth Limited** badge on device cards and the stream HUD (with one-click Bandwidth Saver preset or upgrade to Scenario C).

> [!CAUTION]
> **Invite URI Security**: A `remotedesk://p2p/v1/...` URI carries both the private mesh secret and the derived host control key. **Use it only across your own devices.** For extra protection or temporary collaboration, enable an independent **Host Security PIN** and granular **Lite Console** toggles under **Host Control**, or rotate credentials anytime with **Reset Invite URI**.

### Scenario C: Self-Hosted Cloud Sync (Enhanced Mode · 3-Minute Aliyun Setup, All 5 Platforms)

1. **Deploy the Sync & Relay Node in One Command** (Ubuntu / Alibaba Cloud Linux; see the full walkthrough in [Aliyun Self-Hosted Node Guide (ZH)](docs/aliyun-server-guide.md)):
   ```bash
   git clone https://github.com/ztmylv/remote-desk.git
   cd remote-desk
   bash server/deploy.sh
   ```
   Open the following inbound ports in your cloud security group / firewall:

   | Port | Protocol | Purpose |
   | --- | --- | --- |
   | `11020` | `TCP` | Account registration/login, device sync, and isolated network key distribution (HTTPS) |
   | `11010` | `TCP + UDP` | EasyTier P2P peer discovery, NAT hole punching, and primary private relay |
   | `11011` | `TCP` | EasyTier WebSocket (`ws://`) fallback relay for strict campus/corporate firewalls |

2. **Sign In & Initialize Background Daemon**:
   - On desktop or mobile, open **Network & Account**, enter `https://<SERVER_PUBLIC_IP>:11020`, verify the TOFU TLS fingerprint, and register/sign in with the invite code printed by `deploy.sh`.
   - On desktop hosts, click **Enable Background Service** once to persist EasyTier and Sunshine hosting across reboots and lock screens.
3. **Zero-PIN Auto-Discovery**:
   - All online hosts signed into the same account appear automatically under **My Devices**. Click **Connect** for silent zero-PIN pairing and instant high-refresh streaming.

---

## Shortcuts & Touch Gestures

### Desktop Shortcuts

| Shortcut / Control | Action |
| --- | --- |
| `F11` / `Ctrl + Alt + F` / Toolbar Fullscreen | Toggle between resizable window (`1280×760`) and borderless fullscreen |
| `Ctrl + Alt` | Immediately release pointer lock in **Game Relative Lock** mode |
| `Ctrl + Alt + G` | Toggle between **Office Free Pointer** and **Game Relative Lock** mouse modes (macOS) |
| `Ctrl + Alt + End` / `Cmd + Ctrl + Option + Esc` | Emergency exit from **Physical Privacy Black Screen** on the local Windows or macOS host keyboard |
| Top **Dynamic Capsule** Bar | Send system hotkeys (`Ctrl+Alt+Del`, `Win`, `Win+D`, `Alt+Tab`, `TaskMgr`, `Win+L`), switch quality/audio, or lock/restart/shutdown |
| Drag & Drop / **Send File** | Stream files (up to `200 MB`, SHA-256 verified) to the host's `Downloads\RemoteDesk` directory |

### Mobile Touch Gestures, Floating Capsule & Shortcut Keyboard (iOS & Android)

| Gesture / Control | Action |
| --- | --- |
| **Tablet Touch / Trackpad** | Switch between tablet-style absolute touch (**Tablet Touch**) and relative virtual cursor (**Trackpad**) from the capsule or Dynamic Island drawer |
| **Single-Finger Tap** | Left click (at tap coordinates in Tablet Touch mode, or virtual cursor in Trackpad mode) |
| **Double-Tap & Hold Drag** | Left-button click-and-drag (move windows, select text, drag scrollbars) |
| **Two-Finger Tap** / **Long Press** | Right click (context menu) |
| **Two-Finger Inertial Scroll** | Smooth vertical and horizontal mouse wheel scrolling powered by the unified inertia engine |
| **Pinch Zoom** | Zoom in/out on remote desktop details with synchronized viewport coordinate transforms |
| **Three-Finger Pan** | Smooth viewport panning while zoomed in |
| **4-Edge Floating Capsule & iOS Dynamic Island** | Docks to any of the 4 screen edges in portrait or landscape, auto-slims into a low-profile idle handle, and expands a 4-edge adaptive drawer; supported iPhones can switch to **in-app Dynamic Island mode** backed by a hardened native touch pad |
| **UU-Style Shortcut & Function Keyboard Panel** | Dedicated panel with **Common Combos** & **Function Keys** tabs, sticky `Ctrl / Alt / Shift / Win` modifiers, and F1–F12 keys alongside the system UTF-8 IME keyboard |

---

## Build from Source

<details>
<summary><strong>1. Windows Client (.NET 8) &amp; Sync Server Tests</strong></summary>

The repository includes a prebuilt [`RemoteDesk.StreamCore.dll`](src/RemoteDesk/Native/RemoteDesk.StreamCore.dll). With **.NET 8 SDK** and **Python 3.12+** installed:

```powershell
# Build Release client
dotnet build src/RemoteDesk/RemoteDesk.csproj -c Release

# Run cross-platform core, sync, protocol, and host checks
dotnet run --project tests/RemoteDesk.Checks/RemoteDesk.Checks.csproj -c Release

# Run sync server unit tests
python -m unittest discover -s server/sync -p "test_*.py" -v

# Package Windows x64 installer and Velopack feed (outputs to artifacts/releases/2.4.0)
.\packaging\build.ps1
```

</details>

<details>
<summary><strong>2. C++ Native StreamCore (Windows)</strong></summary>

Requires **Visual Studio 2022 Build Tools** (C++ Desktop workload with CMake & Ninja):

```powershell
.\native\fetch_deps.ps1
.\native\build_streamcore.ps1
```

</details>

<details>
<summary><strong>3. Ubuntu 22.04 / 24.04 / 26.04 LTS (.deb)</strong></summary>

Requires **.NET 8 SDK** and native build packages (`build-essential cmake ninja-build pkg-config libssl-dev libavcodec-dev libavutil-dev libswscale-dev libpulse-dev dpkg-dev`):

```bash
bash native/fetch_deps.sh
bash native/build_streamcore_linux.sh
dotnet run --project tests/RemoteDesk.Checks/RemoteDesk.Checks.csproj -c Release
bash packaging/linux/build-deb.sh
```

</details>

<details>
<summary><strong>4. macOS Universal2 (.app / .dmg / .zip)</strong></summary>

Requires **Xcode 15+** (macOS SDK 13.0+; no Homebrew, CMake, FFmpeg, or .NET required):

```bash
bash native/build_streamcore_macos.sh
swift test --package-path src/RemoteDesk.macOS
bash packaging/macos/build_macos_universal.sh --skip-streamcore
```

</details>

<details>
<summary><strong>5. iOS Unsigned .ipa (macOS + Xcode 16+ + Rust)</strong></summary>

Requires **macOS 15 + Xcode 16+** and `rustup target add aarch64-apple-ios`:

```bash
# Dry-run validate Xcode project generator (works on Windows/Linux/macOS)
python3 packaging/ios/generate_xcodeproj.py --dry-run

# Build static StreamCore + EasyTier libs and package dist/ios/RemoteDesk-2.4.0-ios-arm64-unsigned.ipa
bash packaging/ios/build_ios_unsigned_ipa.sh
```

</details>

<details>
<summary><strong>6. Android Signed .apk (JDK 17 + Android SDK/NDK + Rust)</strong></summary>

Requires **JDK 17**, **Android SDK 35 / NDK 27.2.12479018 / CMake 3.22.1**, `protoc`, and `rustup target add aarch64-linux-android`:

```bash
# Set ANDROID_KEYSTORE_PATH, ANDROID_KEYSTORE_PASSWORD and ANDROID_KEY_ALIAS for release signing.
# For local debugging use gradle -p src/RemoteDesk.Android :app:assembleDebug
bash packaging/android/build_android_apk.sh
```

</details>

---

## License & Acknowledgments

RemoteDesk is open-source software licensed under the **GNU General Public License v3.0 (GPL-3.0)** since v2.0.0. See [LICENSE](LICENSE) for full terms.

| Dependency | Role in RemoteDesk | License |
| --- | --- | --- |
| [`moonlight-common-c`](https://github.com/moonlight-stream/moonlight-common-c) | GameStream / Sunshine streaming protocol & control core | GPL-3.0 |
| [`Sunshine`](https://github.com/LizardByte/Sunshine) | High-refresh host desktop capture & hardware encoding server | GPL-3.0 |
| [`EasyTier`](https://github.com/EasyTier/EasyTier) | Decentralized P2P NAT traversal, private relay & `no_tun` mesh engine | Apache-2.0 |
| [`Opus`](https://github.com/xiph/opus) | Ultra-low-latency audio codec | 3-Clause BSD |
| [`Velopack`](https://github.com/velopack/velopack) | Windows installer & delta update framework | MIT |

---

<p align="center">
  <strong>RemoteDesk 2.4 (v2.4.0)</strong> · Built for Windows, macOS, Ubuntu, iOS &amp; Android · <a href="README.md">中文文档</a>
</p>
