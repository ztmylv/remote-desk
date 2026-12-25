import SwiftUI
import AppKit
import RemoteDeskCore

public struct NetworkNodeView: View {
    @EnvironmentObject private var vm: AppViewModel
    @Environment(\.palette) private var palette
    @State private var isManualConfigExpanded: Bool = false
    @State private var showNetworkHelpSheet: Bool = false

    public init() {}

    public var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                accountCloudSyncCard
                if vm.isLoggedIn {
                    syncedCloudDevicesCard
                }
                easyTierMeshCard
                peerTopologyCard
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 16)
        }
        .sheet(isPresented: $showNetworkHelpSheet) {
            MacNetworkHelpSheet()
                .environment(\.palette, palette)
        }
    }

    // MARK: - Account Cloud Sync Card

    private var accountCloudSyncCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("账号云同步与自动组网")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("登录同账号后自动分配固定虚拟 IP、同步设备状态并支持零 PIN 静默配对")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Button {
                    showNetworkHelpSheet = true
                } label: {
                    Label("组网帮助", systemImage: "questionmark.circle")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                if let thumb = vm.settings.account?.serverCertThumbprint, !thumb.isEmpty {
                    RDStatusBadge("TLS TOFU \(String(thumb.prefix(10)))…", tone: .purple)
                }
                RDStatusBadge(
                    vm.isLoggedIn ? "已登录" : (vm.hasUnreadableLegacySession ? "需重新登录" : "未登录"),
                    tone: vm.isLoggedIn ? .ready : (vm.hasUnreadableLegacySession ? .warning : .neutral)
                )
            }

            if vm.isLoggedIn, let acct = vm.settings.account {
                loggedInPanel(acct)
            } else {
                loggedOutPanel
            }
        }
        .rdCard()
    }

    private var loggedOutPanel: some View {
        VStack(alignment: .leading, spacing: 12) {
            // Login / Invite-Code Register Segmented Switch
            HStack(spacing: 2) {
                authModePill("账号登录", isRegister: false)
                authModePill("邀请码注册", isRegister: true)
            }
            .padding(3)
            .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(palette.surfaceSubtle))

            Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 10) {
                GridRow {
                    labeledField("同步服务器地址") {
                        TextField("https://your-server:11020", text: $vm.syncServerUrlInput)
                            .textFieldStyle(RDTextFieldStyle())
                    }
                    labeledField("用户名") {
                        TextField("输入账号用户名", text: $vm.syncUsernameInput)
                            .textFieldStyle(RDTextFieldStyle())
                    }
                }
                GridRow {
                    labeledField("密码") {
                        SecureField("输入账号密码", text: $vm.syncPasswordInput)
                            .textFieldStyle(RDTextFieldStyle())
                            .onSubmit { Task { await vm.submitSyncAuth() } }
                    }
                    if vm.isRegisterMode {
                        labeledField("服务器邀请码") {
                            TextField("填写管理员发放的邀请码", text: $vm.syncInviteCodeInput)
                                .textFieldStyle(RDTextFieldStyle())
                                .onSubmit { Task { await vm.submitSyncAuth() } }
                        }
                    } else {
                        Color.clear.frame(height: 1)
                    }
                }
            }

            HStack(spacing: 10) {
                Button {
                    Task { await vm.submitSyncAuth() }
                } label: {
                    HStack(spacing: 6) {
                        if vm.isAuthBusy {
                            ProgressView().controlSize(.small).tint(.white)
                        }
                        Text(vm.isRegisterMode ? "注册并自动组网" : "登录并自动组网")
                    }
                }
                .buttonStyle(RDPrimaryButtonStyle())
                .disabled(vm.isAuthBusy)

                if vm.showResetTlsTrustButton {
                    Button("重置 TLS 指纹信任") {
                        vm.resetTlsTrust()
                    }
                    .buttonStyle(RDQuietButtonStyle())
                }
            }

            if let fb = vm.syncAccountFeedback, !fb.isEmpty {
                Text(fb)
                    .font(.system(size: 12))
                    .foregroundStyle(vm.syncAccountFeedbackIsError ? palette.danger : palette.ready)
            }
        }
    }

    @ViewBuilder
    private func loggedInPanel(_ acct: AccountSettings) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 3) {
                    Text("当前账号")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    Text(acct.username)
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(palette.ink)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                VStack(alignment: .leading, spacing: 3) {
                    Text("分配虚拟 IP")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    Text(acct.assignedVirtualIpv4 ?? vm.effectiveLocalVirtualIpv4 ?? "--")
                        .font(.system(size: 14, weight: .semibold, design: .monospaced))
                        .foregroundStyle(palette.accent)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                VStack(alignment: .leading, spacing: 3) {
                    Text("虚拟网络 / 服务器")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    Text(acct.meshConfig?.networkName ?? "--")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(palette.ink)
                        .lineLimit(1)
                    Text(acct.serverUrl)
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                        .lineLimit(1)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()
            }

            HStack(spacing: 10) {
                Button {
                    Task { await vm.syncNow() }
                } label: {
                    Label("立即同步设备", systemImage: "arrow.triangle.2.circlepath")
                }
                .buttonStyle(RDPrimaryButtonStyle())

                if acct.serverCertThumbprint != nil {
                    Button("重置 TLS 指纹信任") {
                        vm.resetTlsTrust()
                    }
                    .buttonStyle(RDQuietButtonStyle())
                }

                Spacer()

                Button("退出登录") {
                    Task { await vm.logoutAccount() }
                }
                .buttonStyle(RDDangerButtonStyle())
            }

            if let fb = vm.syncAccountFeedback, !fb.isEmpty {
                Text(fb)
                    .font(.system(size: 12))
                    .foregroundStyle(vm.syncAccountFeedbackIsError ? palette.danger : palette.ready)
            }
        }
    }

    // MARK: - Cloud Synced Devices Card

    private var syncedCloudDevicesCard: some View {
        let remotes = vm.remoteSyncedDevices
        let onlineCount = vm.onlineRemoteDeviceCount

        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("同账号云同步设备")
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Text("来自同步服务器的实时在线状态（即使 EasyTier 尚未启动也可查看）")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                RDStatusBadge("\(onlineCount) 在线 / 共 \(remotes.count) 台", tone: onlineCount > 0 ? .ready : .neutral)
            }

            if remotes.isEmpty {
                Text("当前账号暂无其他已同步设备；请在另一台电脑登录同一账号后自动出现。")
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
                    .padding(.vertical, 4)
            } else {
                VStack(spacing: 8) {
                    ForEach(remotes) { dev in
                        HStack(spacing: 10) {
                            Circle()
                                .fill(dev.isOnline ? palette.ready : palette.muted.opacity(0.45))
                                .frame(width: 8, height: 8)

                            VStack(alignment: .leading, spacing: 2) {
                                HStack(spacing: 6) {
                                    Text(dev.name)
                                        .font(.system(size: 13.5, weight: .semibold))
                                        .foregroundStyle(palette.ink)
                                    if let os = dev.osVersion, !os.isEmpty {
                                        Text(os)
                                            .font(.system(size: 10))
                                            .foregroundStyle(palette.muted)
                                            .lineLimit(1)
                                    }
                                }
                                Text("\(dev.virtualIpv4.isEmpty ? dev.hostname : dev.virtualIpv4)\(dev.lanIpv4.map { " · LAN \($0)" } ?? "")")
                                    .font(.system(size: 11.5, design: .monospaced))
                                    .foregroundStyle(palette.muted)
                            }

                            Spacer()

                            RDStatusBadge(
                                dev.isOnline ? (dev.sunshineReady ? "在线就绪" : "在线") : "离线",
                                tone: dev.isOnline ? .ready : .neutral
                            )

                            Button("前往控制") {
                                vm.selectedTab = .remote
                                vm.selectDevice("cloud:\(dev.id)")
                            }
                            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                        }
                        .rdSubtleCard(padding: 10, cornerRadius: 10)
                    }
                }
            }
        }
        .rdCard()
    }

    // MARK: - EasyTier Mesh Card

    private var easyTierMeshCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("EasyTier 虚拟内网组网")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text(vm.easyTierStatus.detailMessage ?? "正在检测 EasyTier 状态…")
                        .font(.system(size: 12))
                        .foregroundStyle(vm.easyTierStatus.needsElevationWarning ? palette.warning : palette.muted)
                }
                Spacer()
                RDStatusBadge(
                    vm.easyTierStatus.running ? (vm.easyTierStatus.managedByService ? "守护托管运行中" : "运行中") : "未启动",
                    tone: vm.easyTierStatus.running ? .ready : .neutral
                )
            }

            HStack(spacing: 10) {
                Text("本机虚拟 IPv4：")
                    .font(.system(size: 12.5))
                    .foregroundStyle(palette.muted)

                Text(vm.effectiveLocalVirtualIpv4 ?? "未分配")
                    .font(.system(size: 14, weight: .bold, design: .monospaced))
                    .foregroundStyle(palette.accent)

                Button("复制") {
                    if let ip = vm.effectiveLocalVirtualIpv4 {
                        vm.copyToPasteboard(ip)
                        vm.showBanner("已复制虚拟 IP：\(ip)", tone: .ready)
                    }
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 4))
                .disabled(vm.effectiveLocalVirtualIpv4 == nil)

                Spacer()

                Button("启动组网") {
                    Task { await vm.startEasyTier() }
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))

                Button("停止组网") {
                    Task { await vm.stopEasyTier() }
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))

                Button {
                    Task { await vm.refreshEasyTierStatus() }
                } label: {
                    Label("刷新节点", systemImage: "arrow.clockwise")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
            }

            if vm.easyTierStatus.needsElevationWarning || (!vm.easyTierStatus.running && vm.daemonStatus?.isSystemService != true) {
                HStack(spacing: 8) {
                    Image(systemName: "shield.lefthalf.filled")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.warning)
                    Text("macOS 创建 EasyTier 虚拟网卡 (utun) 需要管理员权限；如需跨网直连，请在「本机被控」安装系统守护服务。")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                    Spacer(minLength: 6)
                    Button("前往配置守护服务") {
                        vm.selectedTab = .host
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                }
                .padding(10)
                .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(palette.warningSoft))
            }

            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Text("路由模式")
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Picker("", selection: Binding(
                        get: { vm.easyTierRouteMode },
                        set: { newMode in
                            Task { await vm.setEasyTierRouteMode(newMode) }
                        }
                    )) {
                        ForEach(EasyTierRouteMode.allCases, id: \.self) { mode in
                            Text(mode.displayName).tag(mode)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                }
                Text(vm.easyTierRouteMode.shortDescription)
                    .font(.system(size: 11.5))
                    .foregroundStyle(palette.muted)
            }
            .rdSubtleCard(padding: 10, cornerRadius: 10)

            DisclosureGroup("手动组网参数配置", isExpanded: $isManualConfigExpanded) {
                VStack(alignment: .leading, spacing: 10) {
                    Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 10) {
                        GridRow {
                            labeledField("中继 / Peer URL") {
                                TextField("tcp://your-server:11010", text: $vm.manualEasyTierPeerUrl)
                                    .textFieldStyle(RDTextFieldStyle())
                            }
                            labeledField("网络名称") {
                                TextField("remotedesk-mesh", text: $vm.manualEasyTierNetworkName)
                                    .textFieldStyle(RDTextFieldStyle())
                            }
                        }
                        GridRow {
                            labeledField("网络密钥") {
                                SecureField("输入组网密钥", text: $vm.manualEasyTierSecret)
                                    .textFieldStyle(RDTextFieldStyle())
                            }
                            labeledField("静态虚拟 IPv4（关闭自动分配时填写）") {
                                TextField("例如：10.126.126.2/24", text: $vm.manualEasyTierVirtualIpv4)
                                    .textFieldStyle(RDTextFieldStyle())
                                    .disabled(vm.manualEasyTierAutoAssign)
                            }
                        }
                    }

                    HStack(spacing: 18) {
                        Toggle("自动分配虚拟 IP (-d)", isOn: $vm.manualEasyTierAutoAssign)
                        Toggle("随应用自启组网", isOn: $vm.manualEasyTierAutoStart)
                        Spacer()
                        Button("保存组网配置") {
                            Task { await vm.saveManualEasyTierConfig() }
                        }
                        .buttonStyle(RDQuietButtonStyle())
                    }
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .font(.system(size: 12))
                    .foregroundStyle(palette.ink)

                    if let fb = vm.easyTierFeedback, !fb.isEmpty {
                        Text(fb)
                            .font(.system(size: 12))
                            .foregroundStyle(palette.muted)
                    }
                }
                .padding(.top, 10)
            }
            .font(.system(size: 12.5, weight: .semibold))
            .foregroundStyle(palette.ink)
        }
        .rdCard()
    }

    // MARK: - Live Peer Topology Card

    private var peerTopologyCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("虚拟内网在线节点拓扑")
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundStyle(palette.ink)
                Spacer()
                Text("\(vm.easyTierPeerRows.count) 个节点")
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
            }

            if vm.easyTierPeerRows.isEmpty {
                Text("尚未检测到 EasyTier 在线节点，请先登录同步或启动虚拟组网。")
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
                    .padding(.vertical, 8)
            } else {
                VStack(spacing: 8) {
                    ForEach(vm.easyTierPeerRows) { row in
                        HStack(spacing: 12) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(row.displayHostname)
                                    .font(.system(size: 13.5, weight: .semibold))
                                    .foregroundStyle(palette.ink)
                                Text(row.displayVirtualIpv4)
                                    .font(.system(size: 11.5, design: .monospaced))
                                    .foregroundStyle(palette.muted)
                            }

                            Spacer()

                            RDStatusBadge(row.connectionBadgeText, tone: row.connectionBadgeTone)

                            VStack(alignment: .trailing, spacing: 1) {
                                Text(row.latencyText)
                                    .font(.system(size: 12, weight: .semibold, design: .monospaced))
                                    .foregroundStyle(palette.ink)
                                Text(row.protocolText)
                                    .font(.system(size: 10.5))
                                    .foregroundStyle(palette.muted)
                            }
                            .frame(width: 72, alignment: .trailing)

                            if row.canAddAsDevice {
                                Button("+ 添加设备") {
                                    vm.addPeerAsDevice(row)
                                }
                                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                            } else if row.isAlreadyAdded {
                                Button("定位设备") {
                                    vm.locateExistingPeerDevice(row)
                                }
                                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                            } else {
                                Text(row.isSelf ? "本机节点" : "中继节点")
                                    .font(.system(size: 11))
                                    .foregroundStyle(palette.muted)
                                    .frame(width: 68, alignment: .trailing)
                            }
                        }
                        .rdSubtleCard(padding: 10, cornerRadius: 10)
                    }
                }
            }
        }
        .rdCard()
    }

    // MARK: - Helpers

    @ViewBuilder
    private func authModePill(_ title: String, isRegister: Bool) -> some View {
        let selected = vm.isRegisterMode == isRegister
        Button {
            vm.isRegisterMode = isRegister
        } label: {
            Text(title)
                .font(.system(size: 12, weight: selected ? .semibold : .medium))
                .foregroundStyle(selected ? palette.ink : palette.muted)
                .padding(.horizontal, 12)
                .padding(.vertical, 5)
                .background(
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .fill(selected ? palette.segmentThumb : Color.clear)
                )
        }
        .buttonStyle(.plain)
    }

    @ViewBuilder
    private func labeledField<Content: View>(_ label: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(label)
                .font(.system(size: 11.5))
                .foregroundStyle(palette.muted)
            content()
        }
    }
}

// MARK: - macOS Self-Hosted Networking Help & AI Agent Prompts Sheet

private struct MacNetworkHelpSheet: View {
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    @State private var selectedPromptId: String = NetworkHelpContent.existingServerPromptId
    @State private var copiedPromptId: String?
    @State private var copiedDeployCommand: Bool = false
    @State private var feedbackResetTask: Task<Void, Never>?

    private var selectedPrompt: NetworkHelpPromptItem {
        NetworkHelpContent.prompts.first(where: { $0.id == selectedPromptId })
            ?? NetworkHelpContent.prompts[0]
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            // Header
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text(NetworkHelpContent.guideTitle)
                        .font(.system(size: 18, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text(NetworkHelpContent.guideSubtitle)
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Button {
                    if let url = URL(string: NetworkHelpContent.fullAliyunGuideURL) {
                        NSWorkspace.shared.open(url)
                    }
                } label: {
                    Label("打开完整阿里云教程", systemImage: "arrow.up.right.square")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))

                Button("关闭") {
                    dismiss()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 16)
            .background(palette.card)

            Divider().overlay(palette.line)

            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    // Section 1: Step-by-Step Self-Hosted Tutorial
                    VStack(alignment: .leading, spacing: 10) {
                        HStack {
                            Text("四步完成自建组网")
                                .font(.system(size: 14.5, weight: .bold))
                                .foregroundStyle(palette.ink)
                            Spacer()
                            RDStatusBadge("11020/TCP · 11010/TCP+UDP · 11011/TCP", tone: .accent)
                        }

                        VStack(spacing: 10) {
                            ForEach(NetworkHelpContent.tutorialSteps) { step in
                                VStack(alignment: .leading, spacing: 6) {
                                    HStack(spacing: 8) {
                                        Text(step.numberText)
                                            .font(.system(size: 11, weight: .bold, design: .monospaced))
                                            .foregroundStyle(palette.accent)
                                            .padding(.horizontal, 7)
                                            .padding(.vertical, 3)
                                            .background(RoundedRectangle(cornerRadius: 6).fill(palette.accentSoft))
                                        Text(step.title)
                                            .font(.system(size: 13.5, weight: .semibold))
                                            .foregroundStyle(palette.ink)
                                    }
                                    Text(step.summary)
                                        .font(.system(size: 12))
                                        .foregroundStyle(palette.muted)
                                    VStack(alignment: .leading, spacing: 4) {
                                        ForEach(step.highlights, id: \.self) { point in
                                            HStack(alignment: .top, spacing: 6) {
                                                Text("•")
                                                    .font(.system(size: 12, weight: .bold))
                                                    .foregroundStyle(palette.accent)
                                                Text(point)
                                                    .font(.system(size: 11.5))
                                                    .foregroundStyle(palette.ink)
                                                    .textSelection(.enabled)
                                            }
                                        }
                                    }
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .rdSubtleCard(padding: 12, cornerRadius: 10)
                            }
                        }

                        // One-click Deploy Command Strip
                        HStack(spacing: 10) {
                            Text(NetworkHelpContent.deployCommand)
                                .font(.system(size: 11.5, design: .monospaced))
                                .foregroundStyle(palette.ink)
                                .textSelection(.enabled)
                                .lineLimit(2)
                            Spacer()
                            Button {
                                copyText(NetworkHelpContent.deployCommand)
                                copiedDeployCommand = true
                                scheduleFeedbackReset()
                            } label: {
                                Label(copiedDeployCommand ? "已复制命令" : "复制部署命令", systemImage: copiedDeployCommand ? "checkmark" : "doc.on.doc")
                            }
                            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                        }
                        .rdSubtleCard(padding: 10, cornerRadius: 10)
                    }
                    .rdCard()

                    // Section 2: Dual AI Agent Prompts
                    VStack(alignment: .leading, spacing: 12) {
                        HStack {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("AI Agent 一键部署 / 零基础带教提示词")
                                    .font(.system(size: 14.5, weight: .bold))
                                    .foregroundStyle(palette.ink)
                                Text("复制下方提示词发给任意 AI Agent / 编程助手（如 Claude Code、Codex、Cursor、通义/ChatGPT 等）即可全程自动或手把手完成部署")
                                    .font(.system(size: 12))
                                    .foregroundStyle(palette.muted)
                            }
                            Spacer()
                        }

                        Picker("选择 AI 提示词场景", selection: $selectedPromptId) {
                            ForEach(NetworkHelpContent.prompts) { item in
                                Text(item.title).tag(item.id)
                            }
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()

                        Text(selectedPrompt.subtitle)
                            .font(.system(size: 12))
                            .foregroundStyle(palette.muted)

                        ScrollView {
                            Text(selectedPrompt.prompt)
                                .font(.system(size: 12, design: .monospaced))
                                .foregroundStyle(palette.ink)
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(12)
                        }
                        .frame(minHeight: 190, maxHeight: 240)
                        .background(
                            RoundedRectangle(cornerRadius: 10, style: .continuous)
                                .fill(palette.inputBg)
                        )
                        .overlay(
                            RoundedRectangle(cornerRadius: 10, style: .continuous)
                                .strokeBorder(palette.fieldBorder, lineWidth: 1)
                        )

                        HStack(spacing: 10) {
                            let isCopied = (copiedPromptId == selectedPrompt.id)
                            Button {
                                copyText(selectedPrompt.prompt)
                                copiedPromptId = selectedPrompt.id
                                scheduleFeedbackReset()
                            } label: {
                                Label(
                                    isCopied ? "已复制提示词到剪贴板" : "一键复制提示词",
                                    systemImage: isCopied ? "checkmark.circle.fill" : "doc.on.doc.fill"
                                )
                            }
                            .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 8))

                            if isCopied {
                                RDStatusBadge("已复制，直接粘贴给 AI 即可", tone: .ready)
                            }

                            Spacer()
                        }
                    }
                    .rdCard()
                }
                .padding(20)
            }
            .background(palette.windowSurface)
        }
        .frame(minWidth: 720, idealWidth: 780, maxWidth: 880, minHeight: 580, idealHeight: 680, maxHeight: 800)
        .onDisappear {
            feedbackResetTask?.cancel()
        }
    }

    private func copyText(_ text: String) {
        let pb = NSPasteboard.general
        pb.clearContents()
        pb.setString(text, forType: .string)
    }

    private func scheduleFeedbackReset() {
        feedbackResetTask?.cancel()
        feedbackResetTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 2_800_000_000)
            guard !Task.isCancelled else { return }
            copiedPromptId = nil
            copiedDeployCommand = false
        }
    }
}
