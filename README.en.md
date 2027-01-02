<p align="center">
  <img src="docs/images/hero-en-light.svg" alt="RemoteDesk" width="100%" />
</p>

<p align="center">
  <strong>Bring your desktop closer.</strong><br />
  <sub>A native, cross-platform remote desktop for Windows, macOS, Ubuntu, iOS and Android. High-refresh streaming, device control and privacy boundaries in one clear workflow.</sub>
</p>

<p align="center"><a href="https://github.com/ztmylv/remote-desk/releases/latest">Download latest</a> · <a href="README.md">中文</a> · <a href="https://github.com/ztmylv/remote-desk">GitHub</a></p>

<p align="center"><img src="https://img.shields.io/badge/Release-v2.5.0-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Latest Release v2.5.0" /> <img src="https://img.shields.io/badge/Platforms-5-9fe4d6?labelColor=0b0d0f&style=flat-square" alt="Five platforms" /> <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-d6c29b?labelColor=0b0d0f&style=flat-square" alt="GPL-3.0 License" /></a></p>

<p align="center"><img src="docs/images/remotedesk-demo.gif" alt="RemoteDesk recorded product demo" width="920" /></p>

> **In one line**: RemoteDesk brings remote desktop, device lists, file transfer, Lite Console and privacy controls into one open-source platform. Desktop and mobile clients keep their native strengths while sharing one device, pairing and session model.

## Start here

| You want to | Start with |
| --- | --- |
| Download and install | [GitHub Releases](https://github.com/ztmylv/remote-desk/releases/latest) |
| Compare platforms | [Ubuntu](docs/ubuntu-support-guide.md) · [macOS](docs/macos-support-guide.md) · [iOS](docs/ios-support-guide.md) · [Android](docs/android-support-guide.md) |
| Build from source | [Build and verify](#build-and-verify) |
| Read the release focus | [v2.5.0 focus](#v250-focus) |

## Why RemoteDesk

<table><tr><td width="33%"><strong>01 · High-refresh streaming</strong><br /><sub>Native StreamCore, hardware decode and quality presets for low-latency remote work.</sub></td><td width="33%"><strong>02 · Native across platforms</strong><br /><sub>Windows, macOS, Ubuntu, iOS / iPadOS and Android in one workflow.</sub></td><td width="33%"><strong>03 · Privacy with boundaries</strong><br /><sub>Privacy overlays, permission switches, local Ctrl+Alt+End and clean disconnects.</sub></td></tr></table>

### Real product surfaces

<p align="center"><img src="docs/images/desktop.png" alt="RemoteDesk desktop device and stream control" width="48%" /> <img src="docs/images/ios-preview.png" alt="RemoteDesk mobile device list" width="19%" /></p>

RemoteDesk is organized around **device → path → session**. LAN and EasyTier P2P paths live in the same device list. Once a session is active, files, processes, terminal access and hardware metrics stay close by.

## v2.5.0 focus

- **Five-platform serverless EasyTier P2P**: Full remote desktop, Lite Console, file transfer, terminal, and privacy controls across Windows, Ubuntu, macOS, iOS, and Android without deploying a self-hosted sync server.
- **Offline HKDF auth & QR pairing**: RFC 5869 HKDF-SHA256 offline `AgentAuthKey` derivation with one-click high-entropy invite URIs (`remotedesk://p2p/v1/...`) and QR display/scanning (macOS/iOS CoreImage + AVFoundation, Android ZXing + Camera2).
- **Public bootstrap peer catalog & decentralized discovery**: Built-in, refreshable public bootstrap peer catalog (`docs/public-peers.json`, up to 6 `-p` peers) and `/agent/v1/info` peer discovery with `DeviceKey` IP auto-rebind and offline cache.
- **Public relay HUD & saver preset**: Mutually exclusive DirectP2P vs CloudSync mode switching with clean daemon checkin teardown, amber `公共中继 · 带宽受限` badges, and a one-tap low-bitrate saver preset across device lists and stream HUDs.
- **Embedded Windows update notes**: Velopack `releases.win.json` embeds full `NotesMarkdown` release notes so update dialogs remain complete even when `api.github.com` is rate-limited or unreachable.

See the full update notes in [GitHub Release v2.5.0](https://github.com/ztmylv/remote-desk/releases/tag/v2.5.0).

## One connection path

```text
discover  →  pair  →  choose path  →  enter session  →  disconnect and restore
 LAN / EasyTier       direct / latency-first / relay       desktop / files / Lite Console
```

### Controller and host

- **Controller** browses devices, chooses a route, sends input and enters sessions.
- **Host** runs the RemoteDesk Agent and exposes desktop, file or system capabilities.
- **Session** owns its stream, input, permissions and disconnect cleanup lifecycle.

## Five platforms

| Platform | Native entry | Release shape | Best for |
| --- | --- | --- | --- |
| Windows 10 / 11 | WPF + D3D11VA / DXGI + WASAPI / Opus | x64 Setup.exe | Main workstation and host |
| macOS 13+ | SwiftUI + Metal + VideoToolbox | Universal2 `.dmg` | Apple Silicon / Intel |
| Ubuntu 22.04 / 24.04 / 26.04 | Avalonia + VA-API / CUDA / FFmpeg | x86_64 `.deb` | Linux workstations and servers |
| iOS / iPadOS 16+ | SwiftUI + VideoToolbox + Metal | arm64 unsigned `.ipa` | Mobile control and touch |
| Android 10+ | Kotlin + Compose + AMediaCodec | arm64 Preview APK | Mobile control and quick send |

## Privacy and security boundaries

- Privacy overlays remain mouse-through, do not activate the window and stay out of capture.
- The host keeps a local `Ctrl+Alt+End` emergency release path.
- Permission, file, process and terminal actions run in the interactive user context with HMAC authentication.
- State reads stay read-only. Failed toggles roll back. Reconnect and exit release session resources.

Read the [Ubuntu guide](docs/ubuntu-support-guide.md), [desktop architecture](docs/v2-architecture.md) and [mobile architecture](docs/mobile-architecture.md) for details.

## Build and verify

<details><summary>Cross-platform checks</summary>

`dotnet run --project tests/RemoteDesk.Checks -c Release` · `python -m unittest discover -s server/sync -p "test_*.py" -v` · `git diff --check`
</details>

<details><summary>Platform builds</summary>

Build dependencies and commands live in [AGENTS.md](AGENTS.md) and the platform guides. Windows uses `./native/fetch_deps.ps1`, `./native/build_streamcore.ps1` and `dotnet build src/RemoteDesk -c Release`. Ubuntu uses `bash native/fetch_deps.sh` and `bash native/build_streamcore_linux.sh`. macOS, iOS and Android commands are listed in the platform build matrix in `AGENTS.md`.
</details>

## Project material

- [Desktop architecture](docs/v2-architecture.md)
- [Mobile architecture](docs/mobile-architecture.md)
- [Platform guides](docs/)
- [Release and update notes](AGENTS.md)

## License

RemoteDesk is released under [GNU GPL-3.0](LICENSE). Third-party components and licenses are listed in the repository's [LICENSE](LICENSE).
