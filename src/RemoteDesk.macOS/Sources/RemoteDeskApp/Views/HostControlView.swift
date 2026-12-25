import SwiftUI
import RemoteDeskCore

public struct HostControlView: View {
    @EnvironmentObject private var vm: AppViewModel
    @Environment(\.palette) private var palette

    public init() {}

    public var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                macPermissionsBannerCard
                daemonServiceCard
                hostSunshineCard
                privacyBackgroundCard
                securityPinAndQuickPairCard
                localNetworkAndGpuCard
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 16)
        }
    }

    // MARK: - macOS Privacy Permissions Banner

    private var macPermissionsBannerCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("macOS 隐私与系统权限")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("被控端画面采集（ScreenCaptureKit）与键鼠控制（CGEvent）依赖以下 macOS 授权")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                RDStatusBadge(
                    vm.permissions.allHostPermissionsGranted ? "核心权限已授权" : "需检查授权",
                    tone: vm.permissions.allHostPermissionsGranted ? .ready : .warning
                )
                Button {
                    vm.refreshLocalSystemInfo()
                } label: {
                    Label("重新检测", systemImage: "arrow.clockwise")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
            }

            HStack(spacing: 10) {
                permissionTile(
                    title: "屏幕录制",
                    subtitle: "用于 Sunshine 采集本机桌面画面",
                    granted: vm.permissions.screenRecordingGranted,
                    pane: "Privacy_ScreenCapture"
                )
                permissionTile(
                    title: "辅助功能",
                    subtitle: "用于注入远程鼠标点击与键盘事件",
                    granted: vm.permissions.accessibilityGranted,
                    pane: "Privacy_Accessibility"
                )
                permissionTile(
                    title: "本地网络",
                    subtitle: "用于局域网发现、Agent 与串流直连",
                    granted: vm.permissions.localNetworkLikelyAllowed,
                    pane: "Privacy_LocalNetwork",
                    isHintOnly: true
                )
            }
        }
        .rdCard()
    }

    @ViewBuilder
    private func permissionTile(
        title: String,
        subtitle: String,
        granted: Bool,
        pane: String,
        isHintOnly: Bool = false
    ) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(title)
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(palette.ink)
                Spacer()
                if isHintOnly {
                    RDStatusBadge("系统弹窗确认", tone: .accent)
                } else {
                    RDStatusBadge(granted ? "已授权" : "未授权", tone: granted ? .ready : .warning)
                }
            }
            Text(subtitle)
                .font(.system(size: 11))
                .foregroundStyle(palette.muted)
                .lineLimit(2)
            Button("打开系统设置") {
                vm.openPrivacySettings(pane)
            }
            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .rdSubtleCard()
    }

    // MARK: - remotedesk-agent Daemon Card

    private var daemonServiceCard: some View {
        let running = vm.daemonStatus?.serviceRunning == true
        let isSystem = vm.daemonStatus?.isSystemService == true

        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("remotedesk-agent 后台守护服务 (launchd)")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text(running
                         ? (isSystem
                            ? "系统级 LaunchDaemon 运行中，支持 EasyTier utun 网卡与锁屏无人值守远控。"
                            : "用户级后台服务运行中（端口 \(vm.daemonStatus?.agentPort ?? AgentIpcConstants.defaultAgentPort)）。")
                         : "守护服务未运行，当前使用本地直连回退模式；启用守护服务可开启免 PIN 自动配对、文件快传与防窥屏。")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                RDStatusBadge(running ? (isSystem ? "系统守护运行中" : "用户守护运行中") : "未运行", tone: running ? .ready : .neutral)
            }

            HStack(spacing: 10) {
                Button {
                    Task { await vm.startOrStopDaemonService(installIfNeeded: false) }
                } label: {
                    HStack(spacing: 6) {
                        if vm.isDaemonActionBusy {
                            ProgressView().controlSize(.small)
                        }
                        Text(running ? "停止守护服务" : "启动守护服务")
                    }
                }
                .buttonStyle(RDPrimaryButtonStyle())
                .disabled(vm.isDaemonActionBusy)

                Button("安装开机自启 (launchd)") {
                    Task { await vm.startOrStopDaemonService(installIfNeeded: true) }
                }
                .buttonStyle(RDQuietButtonStyle())
                .disabled(vm.isDaemonActionBusy)

                Button {
                    Task { await vm.refreshDaemonAndHostStatus() }
                } label: {
                    Label("刷新状态", systemImage: "arrow.clockwise")
                }
                .buttonStyle(RDQuietButtonStyle())
            }
        }
        .rdCard()
    }

    // MARK: - Host Mode & Sunshine Card

    private var hostSunshineCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("允许本机被控（Sunshine 高刷宿主）")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text(vm.sunshineExecutablePath ?? "未检测到 Sunshine，请前往「引擎与设置」安装")
                        .font(.system(size: 11.5, design: .monospaced))
                        .foregroundStyle(palette.muted)
                        .lineLimit(1)
                }
                Spacer()
                RDStatusBadge(
                    vm.sunshineRunning ? "Sunshine 运行中" : (vm.isSunshineReady ? "已就绪" : "未安装"),
                    tone: vm.sunshineRunning ? .ready : (vm.isSunshineReady ? .accent : .neutral)
                )
                Toggle("", isOn: Binding(
                    get: { vm.hostModeEnabled },
                    set: { enabled in
                        guard enabled != vm.hostModeEnabled else { return }
                        Task { await vm.toggleHostMode(enabled) }
                    }
                ))
                .labelsHidden()
                .toggleStyle(.switch)
                .disabled(vm.isHostModeBusy || vm.isSunshineActionBusy)
            }

            HStack(spacing: 8) {
                Button("启动 Sunshine") {
                    Task { await vm.startSunshine() }
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))
                .disabled(vm.isSunshineActionBusy || vm.isHostModeBusy)

                Button("停止 Sunshine") {
                    Task { await vm.stopSunshine() }
                }
                .buttonStyle(RDQuietButtonStyle())
                .disabled(vm.isSunshineActionBusy || vm.isHostModeBusy)

                Button("打开 Sunshine 面板") {
                    vm.openSunshineWebUI()
                }
                .buttonStyle(RDQuietButtonStyle())

                Button("复制面板密码") {
                    Task { await vm.copySunshineCredentials() }
                }
                .buttonStyle(RDQuietButtonStyle())

                Button("重置远控状态") {
                    Task { await vm.resetHostSessionLocks() }
                }
                .buttonStyle(RDQuietButtonStyle())
            }
        }
        .rdCard()
    }

    // MARK: - Custom Privacy Background Card

    private var privacyBackgroundCard: some View {
        let info = vm.privacyBackgroundInfo
        let isContain = PrivacyBackgroundStore.normalizeFitMode(vm.privacyBackgroundFitMode) == PrivacyBackgroundFitMode.contain.rawValue

        return VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("防窥背景（图片 / GIF 动图）")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("被控开启防窥屏时，本地物理屏幕显示自定义图片或 GIF 动图，多显示器各自独立渲染；支持远程控制端随时更换")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                RDStatusBadge(
                    info.hasBackground ? (info.isAnimated ? "GIF 动图" : "自定义图片") : "默认纯黑",
                    tone: info.hasBackground ? .accent : .neutral
                )
            }

            HStack(alignment: .center, spacing: 14) {
                // 16:9 Preview Thumbnail
                ZStack {
                    Color.black
                    if info.hasBackground, let img = vm.privacyBackgroundPreviewImage {
                        Image(nsImage: img)
                            .resizable()
                            .aspectRatio(contentMode: isContain ? .fit : .fill)
                            .frame(width: 168, height: 94)
                            .clipped()
                    } else {
                        VStack(spacing: 4) {
                            Image(systemName: "eye.slash.fill")
                                .font(.system(size: 18))
                                .foregroundStyle(Color.white.opacity(0.45))
                            Text("默认纯黑")
                                .font(.system(size: 11))
                                .foregroundStyle(Color.white.opacity(0.6))
                        }
                    }

                    if info.hasBackground && info.isAnimated {
                        VStack {
                            HStack {
                                Spacer()
                                Text("GIF")
                                    .font(.system(size: 9.5, weight: .bold, design: .monospaced))
                                    .foregroundStyle(.white)
                                    .padding(.horizontal, 5)
                                    .padding(.vertical, 2)
                                    .background(Capsule().fill(Color.black.opacity(0.72)))
                                    .padding(5)
                            }
                            Spacer()
                        }
                    }
                }
                .frame(width: 168, height: 94)
                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                .overlay(
                    RoundedRectangle(cornerRadius: 10, style: .continuous)
                        .strokeBorder(palette.line, lineWidth: 1)
                )

                VStack(alignment: .leading, spacing: 8) {
                    if info.hasBackground {
                        let sizeMB = Double(info.sizeBytes) / (1024.0 * 1024.0)
                        let sizeText = sizeMB >= 1.0
                            ? String(format: "%.2f MB", sizeMB)
                            : "\(max(1, info.sizeBytes / 1024)) KB"
                        Text(info.fileName ?? "自定义防窥背景")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(palette.ink)
                            .lineLimit(1)
                        Text("\(info.mimeType ?? "image") · \(sizeText)")
                            .font(.system(size: 11.5, design: .monospaced))
                            .foregroundStyle(palette.muted)
                    } else {
                        Text("尚未设置自定义防窥背景")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Text("支持 PNG / JPEG / BMP / WebP / GIF（≤ 20 MB），纯净无水印展示")
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.muted)
                    }

                    HStack(spacing: 8) {
                        Text("填充模式")
                            .font(.system(size: 12))
                            .foregroundStyle(palette.muted)
                        Picker("", selection: Binding(
                            get: { vm.privacyBackgroundFitMode },
                            set: { mode in
                                Task { await vm.updateLocalPrivacyBackgroundFitMode(mode) }
                            }
                        )) {
                            Text("铺满裁剪").tag(PrivacyBackgroundFitMode.cover.rawValue)
                            Text("完整居中").tag(PrivacyBackgroundFitMode.contain.rawValue)
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()
                        .frame(width: 180)
                        .disabled(vm.isPrivacyBackgroundBusy)
                    }

                    HStack(spacing: 8) {
                        Button {
                            vm.chooseAndUploadLocalPrivacyBackground()
                        } label: {
                            HStack(spacing: 5) {
                                if vm.isPrivacyBackgroundBusy {
                                    ProgressView().controlSize(.small).tint(.white)
                                }
                                Text("上传图片 / 动图")
                            }
                        }
                        .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 6))
                        .disabled(vm.isPrivacyBackgroundBusy)

                        Button("恢复默认纯黑") {
                            Task { await vm.clearLocalPrivacyBackground() }
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 6))
                        .disabled(vm.isPrivacyBackgroundBusy || !info.hasBackground)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .rdSubtleCard()
        }
        .rdCard()
        .task {
            await vm.refreshPrivacyBackground()
        }
    }

    // MARK: - Security PIN & Local Quick Pair Card

    private var securityPinAndQuickPairCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("独立安全密码与手动 PIN 配对")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("开启独立安全密码后，同账号新设备首次免 PIN 自动配对需输入此密码校验（PBKDF2-SHA256 10万次加密）")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Toggle("", isOn: Binding(
                    get: { vm.securityPinRequired },
                    set: { req in Task { await vm.toggleHostSecurityPin(req) } }
                ))
                .labelsHidden()
                .toggleStyle(.switch)
            }

            if vm.securityPinRequired {
                HStack(spacing: 10) {
                    SecureField("输入 4 位及以上独立安全密码", text: $vm.hostSecurityPinInput)
                        .textFieldStyle(RDTextFieldStyle())
                        .onSubmit { Task { await vm.saveHostSecurityPin() } }
                    Button("保存安全密码") {
                        Task { await vm.saveHostSecurityPin() }
                    }
                    .buttonStyle(RDPrimaryButtonStyle())
                }
            }

            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 2) {
                    Text("本地快速配对（局域网非同账号客户端）")
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Text("输入控制端显示的 4 位配对 PIN 码即可直接授权")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                TextField("4 位数字 PIN", text: $vm.hostQuickPinInput)
                    .textFieldStyle(RDTextFieldStyle())
                    .frame(width: 150)
                    .onSubmit { Task { await vm.submitHostQuickPin() } }
                Button("提交配对 PIN") {
                    Task { await vm.submitHostQuickPin() }
                }
                .buttonStyle(RDQuietButtonStyle())
            }
            .rdSubtleCard()
        }
        .rdCard()
    }

    // MARK: - Local Display Name, LAN IPs & Metal/VideoToolbox GPUs

    private var localNetworkAndGpuCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(vm.localDisplayName)
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("系统主机名：\(vm.localNetworkInfo.hostName) · \(AgentIpcConstants.getOsVersionDisplay())")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Button("修改显示名称") {
                    vm.beginLocalHostRename()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))

                Button("复制主机名") {
                    vm.copyToPasteboard(vm.localNetworkInfo.hostName)
                    vm.showBanner("已复制主机名：\(vm.localNetworkInfo.hostName)", tone: .ready)
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))
            }

            if vm.isRenamingLocalHost {
                HStack(spacing: 8) {
                    TextField("输入新的本机显示名称", text: $vm.localHostRenameInput)
                        .textFieldStyle(RDTextFieldStyle())
                        .onSubmit { Task { await vm.confirmLocalHostRename() } }
                    Button("保存") {
                        Task { await vm.confirmLocalHostRename() }
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                    Button("取消") {
                        vm.isRenamingLocalHost = false
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                }
            }

            HStack(alignment: .top, spacing: 12) {
                // LAN IPv4
                VStack(alignment: .leading, spacing: 6) {
                    Text("局域网 IPv4")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    if vm.localNetworkInfo.ipv4Addresses.isEmpty {
                        Text("未检测到局域网 IPv4")
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.muted)
                    } else {
                        ForEach(vm.localNetworkInfo.ipv4Addresses, id: \.self) { ip in
                            HStack {
                                Text(ip)
                                    .font(.system(size: 12, design: .monospaced))
                                    .foregroundStyle(palette.ink)
                                    .lineLimit(1)
                                Spacer()
                                Button("复制") {
                                    vm.copyToPasteboard(ip)
                                    vm.showBanner("已复制 IPv4：\(ip)", tone: .ready)
                                }
                                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 7, verticalPadding: 2))
                            }
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                // IPv6
                VStack(alignment: .leading, spacing: 6) {
                    Text("IPv6 地址")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    if vm.localNetworkInfo.ipv6Addresses.isEmpty {
                        Text("未分配公网 IPv6")
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.muted)
                    } else {
                        ForEach(vm.localNetworkInfo.ipv6Addresses, id: \.self) { ip in
                            HStack {
                                Text(ip)
                                    .font(.system(size: 11, design: .monospaced))
                                    .foregroundStyle(palette.ink)
                                    .lineLimit(1)
                                Spacer()
                                Button("复制") {
                                    vm.copyToPasteboard(ip)
                                    vm.showBanner("已复制 IPv6：\(ip)", tone: .ready)
                                }
                                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 7, verticalPadding: 2))
                            }
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                // Metal / VideoToolbox GPU Encoders
                VStack(alignment: .leading, spacing: 6) {
                    Text("Metal / VideoToolbox GPU")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    if vm.gpuEncoders.isEmpty {
                        Text("未检测到 GPU 硬件编码器")
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.muted)
                    } else {
                        ForEach(vm.gpuEncoders, id: \.adapterName) { gpu in
                            VStack(alignment: .leading, spacing: 1) {
                                Text(gpu.encoderName)
                                    .font(.system(size: 11.5, weight: .semibold))
                                    .foregroundStyle(palette.accent)
                                Text(gpu.adapterName)
                                    .font(.system(size: 11))
                                    .foregroundStyle(palette.muted)
                                    .lineLimit(1)
                            }
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()
            }
        }
        .rdCard()
    }
}
