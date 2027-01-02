import SwiftUI
import UIKit
import RemoteDeskCore

public struct NetworkAccountView: View {
    @EnvironmentObject private var vm: MobileAppViewModel
    @Environment(\.palette) private var palette

    @State private var isManualEasyTierExpanded: Bool = false
    @State private var isDirectP2PAdvancedExpanded: Bool = false
    @State private var isDirectP2PDetailsExpanded: Bool = false
    @State private var revealDirectP2PUri: Bool = false
    @State private var revealAdvancedSecret: Bool = false
    @State private var showResetDirectP2PAlert: Bool = false
    @State private var advancedValidationError: String?
    @State private var showNetworkHelpSheet: Bool = false

    public var onSwitchToDevicesTab: (() -> Void)?

    public init(onSwitchToDevicesTab: (() -> Void)? = nil) {
        self.onSwitchToDevicesTab = onSwitchToDevicesTab
    }

    public var body: some View {
        List {
            networkModeSwitcherSection

            if vm.selectedNetworkPanelMode == .directP2P {
                if vm.hasDirectP2PConfig {
                    directP2PStatusSection
                    directP2PShareSection
                    directP2PJoinSection
                } else {
                    directP2PUnconfiguredSection
                }
                directP2PAdvancedSection
                directP2PDetailsSection
            } else {
                accountSyncSection
                easyTierNoTunSection
                peerTopologySection
            }
        }
        .listStyle(.insetGrouped)
        .refreshable {
            await vm.refreshAllRuntimeState(includeCloudSync: true)
        }
        .navigationTitle("网络与账号")
        .navigationBarTitleDisplayMode(.large)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    showNetworkHelpSheet = true
                } label: {
                    Label("组网帮助", systemImage: "questionmark.circle")
                }
            }
        }
        .sheet(isPresented: $showNetworkHelpSheet) {
            IOSNetworkHelpSheet()
                .environment(\.palette, palette)
        }
        .sheet(item: $vm.pendingTlsMismatchPrompt) { prompt in
            TofuTlsMismatchSheet(prompt: prompt)
                .environmentObject(vm)
                .environment(\.palette, palette)
        }
        .sheet(isPresented: $vm.isPresentingDirectP2PQRCode) {
            if let uri = vm.activeDirectP2PInviteUri {
                DirectP2PQRCodeSheet(
                    inviteUri: uri,
                    maskedUri: vm.maskedDirectP2PInviteUri,
                    networkLabel: vm.settings.directP2P?.label,
                    onCopyUri: { vm.copyActiveDirectP2PInviteUri() }
                )
                .environment(\.palette, palette)
            }
        }
        .sheet(isPresented: $vm.isPresentingDirectP2PQRScanner) {
            DirectP2PQRScannerSheet(
                onScannedUri: { scanned in
                    vm.importDirectP2PInviteUri(scanned)
                },
                onFallbackToPaste: {
                    vm.isPresentingDirectP2PImportSheet = true
                }
            )
            .environment(\.palette, palette)
        }
        .sheet(isPresented: $vm.isPresentingDirectP2PImportSheet) {
            DirectP2PImportUriSheet()
                .environmentObject(vm)
                .environment(\.palette, palette)
        }
        .alert("确认重置组网口令", isPresented: $showResetDirectP2PAlert) {
            Button("重置口令", role: .destructive) {
                revealDirectP2PUri = false
                Task { await vm.resetDirectP2PNetwork() }
            }
            Button("取消", role: .cancel) {}
        } message: {
            Text("重置后将生成新的网络名和密钥，旧口令和其他设备上的旧配置将失效，需要重新扫码或导入新口令。")
        }
    }

    // MARK: - Mutually Exclusive Network Mode Switcher

    private var networkModeSwitcherSection: some View {
        Section {
            VStack(alignment: .leading, spacing: 10) {
                Picker("网络模式", selection: Binding(
                    get: { vm.selectedNetworkPanelMode },
                    set: { newMode in
                        Task { await vm.switchNetworkMode(to: newMode) }
                    }
                )) {
                    Text("P2P 直连组网").tag(NetworkMode.directP2P)
                    Text("账号同步").tag(NetworkMode.cloudSync)
                }
                .pickerStyle(.segmented)
                .labelsHidden()

                HStack(spacing: 8) {
                    Image(systemName: vm.selectedNetworkPanelMode == .directP2P ? "bolt.horizontal.circle.fill" : "server.rack")
                        .foregroundStyle(vm.selectedNetworkPanelMode == .directP2P ? palette.ready : palette.accent)
                        .imageScale(.medium)
                    Text(vm.selectedNetworkPanelMode == .directP2P
                         ? "无需自建服务器，扫码或粘贴组网口令即可加入并远控目标设备。"
                         : "连接自建同步服务器管理账号与设备列表；切换模式时各自配置与手动主机均会保留。")
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(.vertical, 4)
        } header: {
            HStack {
                Text("组网模式")
                Spacer()
                RDStatusBadge(
                    vm.activeNetworkMode.displayLabel,
                    tone: vm.activeNetworkMode == .directP2P ? .ready : (vm.activeNetworkMode == .cloudSync ? .accent : .neutral)
                )
            }
        }
    }

    // MARK: - DirectP2P Unconfigured Onboarding

    private var directP2PUnconfiguredSection: some View {
        Section {
            VStack(alignment: .leading, spacing: 8) {
                Text("创建网络或扫码加入已有网络")
                    .font(.headline)
                    .foregroundStyle(palette.ink)
                Text("扫描电脑端显示的二维码后，将自动加入网络并连接目标主机。")
                    .font(.caption)
                    .foregroundStyle(palette.muted)
            }
            .padding(.vertical, 2)

            RDGlassContainer(spacing: 10) {
                VStack(spacing: 10) {
                    HStack(spacing: 8) {
                        Button {
                            vm.isPresentingDirectP2PQRScanner = true
                        } label: {
                            HStack(spacing: 5) {
                                Image(systemName: "qrcode.viewfinder")
                                    .imageScale(.small)
                                Text("扫码加入")
                                    .lineLimit(1)
                            }
                            .font(.subheadline.weight(.semibold))
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassProminentButton(tint: palette.accent)
                        .controlSize(.regular)

                        Button {
                            vm.isPresentingDirectP2PImportSheet = true
                        } label: {
                            HStack(spacing: 5) {
                                Image(systemName: "doc.on.clipboard")
                                    .imageScale(.small)
                                Text("粘贴口令")
                                    .lineLimit(1)
                            }
                            .font(.subheadline.weight(.semibold))
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassButton(tint: palette.accent)
                        .controlSize(.regular)
                    }

                    Button {
                        Task { await vm.createNewDirectP2PNetwork() }
                    } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "sparkles")
                                .imageScale(.small)
                            Text("创建新 P2P 网络")
                                .font(.subheadline.weight(.medium))
                                .lineLimit(1)
                        }
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassButton()
                    .controlSize(.regular)
                }
            }
            .padding(.vertical, 4)
        } header: {
            Text("P2P 直连组网")
        } footer: {
            if let fb = vm.directP2PFeedback, !fb.isEmpty {
                Text(fb)
                    .foregroundStyle(vm.directP2PFeedbackIsError ? palette.danger : palette.ready)
            }
        }
    }

    // MARK: - DirectP2P Core Section 1: Status Overview

    @ViewBuilder
    private var directP2PStatusSection: some View {
        Section {
            if let d2p = vm.settings.directP2P {
                HStack(alignment: .center, spacing: 12) {
                    RDIconWell(
                        systemName: "point.3.connected.trianglepath.dotted",
                        tint: vm.easyTierRunning ? palette.ready : palette.accent,
                        size: 38
                    )
                    VStack(alignment: .leading, spacing: 3) {
                        HStack(spacing: 6) {
                            Text(d2p.label.flatMap { $0.isEmpty ? nil : $0 } ?? "P2P 直连组网")
                                .font(.headline)
                                .foregroundStyle(palette.ink)
                                .lineLimit(1)
                            Spacer(minLength: 4)
                            RDStatusBadge(
                                vm.easyTierRunning ? "运行中" : "未启动",
                                tone: vm.easyTierRunning ? .ready : .neutral
                            )
                        }
                        Text("\(vm.onlineDirectP2PDeviceCount) 台在线 · 共 \(vm.directP2PDiscoveredDevices.count) 台设备")
                            .font(.caption)
                            .foregroundStyle(palette.muted)
                    }
                }
                .padding(.vertical, 2)

                HStack {
                    Text("本机虚拟 IP")
                        .foregroundStyle(palette.ink)
                    Spacer()
                    Text(vm.effectiveLocalVirtualIpv4 ?? "等待分配")
                        .font(.subheadline.weight(.semibold).monospaced())
                        .foregroundStyle(palette.accent)
                    if let ip = vm.effectiveLocalVirtualIpv4 {
                        Button {
                            vm.copyToPasteboard(ip)
                            vm.showBanner("已复制本机虚拟 IP：\(ip)", tone: .ready)
                        } label: {
                            Image(systemName: "doc.on.doc")
                                .font(.caption.weight(.semibold))
                        }
                        .rdGlassButton()
                        .controlSize(.small)
                        .accessibilityLabel("复制本机虚拟 IP")
                    }
                }

                LabeledContent("网络名称") {
                    Text(d2p.networkName)
                        .font(.caption.weight(.semibold).monospaced())
                        .foregroundStyle(palette.muted)
                        .lineLimit(1)
                }

                Button {
                    Task { await vm.refreshDirectP2PNow() }
                } label: {
                    HStack(spacing: 6) {
                        if vm.isDiscoveringDirectP2P {
                            ProgressView().controlSize(.small)
                        } else {
                            Image(systemName: "arrow.clockwise")
                                .imageScale(.small)
                        }
                        Text("刷新在线设备")
                            .font(.subheadline.weight(.medium))
                    }
                    .frame(maxWidth: .infinity)
                }
                .rdGlassButton(tint: palette.accent)
                .controlSize(.regular)
                .disabled(vm.isDiscoveringDirectP2P)
            }
        } header: {
            Text("状态概览")
        } footer: {
            if let fb = vm.directP2PFeedback, !fb.isEmpty {
                Text(fb)
                    .foregroundStyle(vm.directP2PFeedbackIsError ? palette.danger : palette.ready)
            }
        }
    }

    // MARK: - DirectP2P Core Section 2: Share Network

    private var directP2PShareSection: some View {
        Section {
            // Masked / Revealed Invite URI Row (prevents copying ••••)
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("组网口令")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(palette.muted)
                    Spacer()
                    Button {
                        revealDirectP2PUri.toggle()
                    } label: {
                        Label(
                            revealDirectP2PUri ? "隐藏" : "显示明文",
                            systemImage: revealDirectP2PUri ? "eye.slash" : "eye"
                        )
                        .font(.caption.weight(.semibold))
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(palette.accent)
                }

                if revealDirectP2PUri {
                    Text(vm.activeDirectP2PInviteUri ?? "")
                        .font(.caption.monospaced())
                        .foregroundStyle(palette.ink)
                        .lineLimit(5)
                        .textSelection(.enabled)
                        .padding(10)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(palette.subtleFill, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                } else {
                    Text(vm.maskedDirectP2PInviteUri)
                        .font(.caption.monospaced())
                        .foregroundStyle(palette.ink)
                        .lineLimit(2)
                        .textSelection(.disabled)
                        .padding(10)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(palette.subtleFill, in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                        .contextMenu {
                            Button("复制完整组网口令") {
                                vm.copyActiveDirectP2PInviteUri()
                            }
                        }
                }
            }
            .padding(.vertical, 2)

            // Single-line Security Notice
            HStack(spacing: 8) {
                Image(systemName: "exclamationmark.shield.fill")
                    .font(.caption)
                    .foregroundStyle(palette.warning)
                Text("安全提示：口令等同控制权限，请仅限本人设备使用。")
                    .font(.caption)
                    .foregroundStyle(palette.ink)
                    .lineLimit(1)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .background(palette.warningSoft, in: RoundedRectangle(cornerRadius: 10, style: .continuous))

            RDGlassContainer(spacing: 8) {
                HStack(spacing: 8) {
                    Button {
                        vm.copyActiveDirectP2PInviteUri()
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "doc.on.doc")
                                .imageScale(.small)
                            Text("复制口令")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.semibold))
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassProminentButton(tint: palette.accent)
                    .controlSize(.regular)

                    Button {
                        vm.isPresentingDirectP2PQRCode = true
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "qrcode")
                                .imageScale(.small)
                            Text("二维码")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.semibold))
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassButton(tint: palette.accent)
                    .controlSize(.regular)

                    Button(role: .destructive) {
                        showResetDirectP2PAlert = true
                    } label: {
                        Image(systemName: "arrow.triangle.2.circlepath")
                            .imageScale(.small)
                    }
                    .rdGlassButton(tint: palette.danger)
                    .controlSize(.regular)
                    .fixedSize(horizontal: true, vertical: false)
                    .accessibilityLabel("重置口令")
                }
            }
            .padding(.vertical, 4)
        } header: {
            Text("分享当前网络")
        }
    }

    // MARK: - DirectP2P Core Section 3: Join Another Network

    private var directP2PJoinSection: some View {
        Section {
            RDGlassContainer(spacing: 8) {
                HStack(spacing: 8) {
                    Button {
                        vm.isPresentingDirectP2PQRScanner = true
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "qrcode.viewfinder")
                                .imageScale(.small)
                            Text("扫码 / 相册识图")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.semibold))
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassProminentButton(tint: palette.accent)
                    .controlSize(.regular)

                    Button {
                        vm.isPresentingDirectP2PImportSheet = true
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "doc.on.clipboard")
                                .imageScale(.small)
                            Text("粘贴口令")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.medium))
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassButton()
                    .controlSize(.regular)
                }
            }
            .padding(.vertical, 4)
        } header: {
            Text("加入其他网络")
        } footer: {
            Text("扫码或导入其他电脑的组网口令后，将自动切回设备页并连接该主机。")
        }
    }

    // MARK: - DirectP2P Collapsible Advanced Settings

    private var directP2PAdvancedSection: some View {
        Section {
            DisclosureGroup("高级设置", isExpanded: $isDirectP2PAdvancedExpanded) {
                Toggle(
                    "使用内置公共节点",
                    isOn: Binding(
                        get: { vm.directP2PUseBuiltinPeers },
                        set: { newVal in
                            Task { await vm.setDirectP2PUseBuiltinPeers(newVal) }
                        }
                    )
                )

                HStack {
                    Text("公共节点（已生效 \(vm.effectiveDirectP2PPeerUrls.count)/\(EasyTierConfig.maxEffectivePeerUrls)）")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(palette.muted)
                    Spacer()
                    Button {
                        Task { await vm.refreshPublicRelayCatalog() }
                    } label: {
                        HStack(spacing: 4) {
                            if vm.isRefreshingPublicRelays {
                                ProgressView()
                                    .controlSize(.mini)
                            } else {
                                Image(systemName: "arrow.clockwise")
                                    .imageScale(.small)
                            }
                            Text("刷新列表")
                                .font(.caption.weight(.semibold))
                        }
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(palette.accent)
                    .disabled(vm.isRefreshingPublicRelays)
                }

                if vm.directP2PUseBuiltinPeers {
                    ForEach(vm.activePublicRelayPeers, id: \.url) { entry in
                        HStack(spacing: 8) {
                            VStack(alignment: .leading, spacing: 2) {
                                HStack(spacing: 6) {
                                    Text(entry.label)
                                        .font(.caption.weight(.semibold))
                                        .foregroundStyle(palette.ink)
                                        .lineLimit(1)
                                    if let region = entry.region, !region.isEmpty {
                                        RDStatusBadge(region, tone: .neutral)
                                    }
                                }
                                Text(entry.url)
                                    .font(.caption2.monospaced())
                                    .foregroundStyle(palette.muted)
                                    .lineLimit(1)
                            }
                            Spacer()
                        }
                        .padding(.vertical, 1)
                    }
                }

                if !vm.directP2PCustomPeerUrls.isEmpty {
                    Text("自定义中继节点（优先）")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(palette.muted)
                        .padding(.top, 4)

                    ForEach(vm.directP2PCustomPeerUrls, id: \.self) { peerUrl in
                        HStack(spacing: 8) {
                            Text(peerUrl)
                                .font(.caption.monospaced())
                                .foregroundStyle(palette.ink)
                                .lineLimit(1)
                            Spacer()
                            Button(role: .destructive) {
                                Task { await vm.removeDirectP2PCustomPeerUrl(peerUrl) }
                            } label: {
                                Image(systemName: "minus.circle.fill")
                                    .foregroundStyle(palette.danger)
                            }
                            .buttonStyle(.plain)
                            .accessibilityLabel("移除自定义节点")
                        }
                    }
                }

                HStack(spacing: 8) {
                    TextField("添加自定义中继（tcp://host:11010）", text: $vm.directP2PNewPeerUrlInput)
                        .keyboardType(.URL)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .font(.caption.monospaced())

                    Button("添加") {
                        Task { await vm.addDirectP2PCustomPeerUrl() }
                    }
                    .rdGlassButton(tint: palette.accent)
                    .controlSize(.small)
                    .disabled(vm.directP2PNewPeerUrlInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }

                if let fb = vm.publicRelayFeedback, !fb.isEmpty {
                    Text(fb)
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                }

                // Route Mode
                VStack(alignment: .leading, spacing: 6) {
                    Text("路由模式")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(palette.muted)
                    Picker("路由模式", selection: Binding(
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
                .padding(.vertical, 2)

                // Custom Network Name & Secret
                TextField("组网备注（可选，最多 32 字）", text: $vm.directP2PLabelInput)

                TextField("组网名称（至少 10 位）", text: $vm.directP2PNetworkNameInput)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()

                HStack {
                    if revealAdvancedSecret {
                        TextField("组网密钥（至少 16 位）", text: $vm.directP2PNetworkSecretInput)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                    } else {
                        SecureField("组网密钥（至少 16 位）", text: $vm.directP2PNetworkSecretInput)
                    }
                    Button {
                        revealAdvancedSecret.toggle()
                    } label: {
                        Image(systemName: revealAdvancedSecret ? "eye.slash" : "eye")
                            .foregroundStyle(palette.muted)
                    }
                    .buttonStyle(.plain)
                }

                if let err = advancedValidationError, !err.isEmpty {
                    Text(err)
                        .font(.caption)
                        .foregroundStyle(palette.danger)
                }

                Button {
                    Task {
                        advancedValidationError = await vm.saveDirectP2PAdvancedConfig()
                    }
                } label: {
                    Text("保存高级设置")
                        .font(.subheadline.weight(.semibold))
                        .frame(maxWidth: .infinity)
                }
                .rdGlassButton(tint: palette.accent)
                .controlSize(.regular)
                .padding(.vertical, 2)
            }
        }
    }

    // MARK: - DirectP2P Collapsible EasyTier Details & Peer Topology

    private var directP2PDetailsSection: some View {
        Section {
            DisclosureGroup(
                "节点与连接详情（\(vm.easyTierPeerRows.count) 个节点）",
                isExpanded: $isDirectP2PDetailsExpanded
            ) {
                HStack {
                    Text(vm.easyTierDetailMessage)
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                    Spacer()
                    RDStatusBadge(vm.easyTierRunning ? "运行中" : "未启动", tone: vm.easyTierRunning ? .ready : .neutral)
                }

                RDGlassContainer(spacing: 8) {
                    HStack(spacing: 8) {
                        Button {
                            Task { await vm.startEasyTier() }
                        } label: {
                            Text("启动隧道")
                                .font(.caption.weight(.semibold))
                                .frame(maxWidth: .infinity)
                        }
                        .rdGlassProminentButton(tint: palette.accent)
                        .controlSize(.small)
                        .disabled(!vm.easyTierAvailable)

                        Button {
                            Task { await vm.stopEasyTier() }
                        } label: {
                            Text("停止")
                                .font(.caption.weight(.medium))
                                .frame(maxWidth: .infinity)
                        }
                        .rdGlassButton()
                        .controlSize(.small)
                        .disabled(!vm.easyTierRunning)
                    }
                }

                if vm.easyTierPeerRows.isEmpty {
                    Text("暂未检测到在线节点。")
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                } else {
                    ForEach(vm.easyTierPeerRows) { row in
                        peerTopologyRowView(row)
                    }
                }
            }
        }
    }

    // MARK: - Account Cloud Sync Section

    @ViewBuilder
    private var accountSyncSection: some View {
        Section {
            HStack(alignment: .top, spacing: 12) {
                RDIconWell(
                    systemName: vm.isLoggedIn ? "person.crop.circle.badge.checkmark" : "person.crop.circle",
                    tint: vm.isLoggedIn ? palette.ready : palette.accent,
                    size: 40
                )
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .center, spacing: 6) {
                        Text("账号同步")
                            .font(.headline)
                            .foregroundStyle(palette.ink)
                            .lineLimit(1)
                            .minimumScaleFactor(0.85)
                        Spacer(minLength: 4)
                        RDStatusBadge(vm.isLoggedIn ? "已登录" : "未登录", tone: vm.isLoggedIn ? .ready : .neutral)
                    }
                    Text("自动同步虚拟组网参数、在线主机列表并支持自动配对")
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                }
            }
            .padding(.vertical, 2)

            if let thumb = vm.settings.account?.serverCertThumbprint, !thumb.isEmpty {
                HStack(spacing: 8) {
                    Image(systemName: "checkmark.shield.fill")
                        .foregroundStyle(palette.purple)
                    Text("TOFU 指纹：\(String(thumb.prefix(20)))…")
                        .font(.caption.monospaced())
                        .foregroundStyle(palette.purple)
                        .lineLimit(1)
                }
            }

            if vm.isLoggedIn, let acct = vm.settings.account {
                loggedInRows(acct)
            } else {
                loggedOutRows
            }
        } header: {
            HStack {
                Text("账号云同步")
                Spacer()
                Button {
                    showNetworkHelpSheet = true
                } label: {
                    HStack(spacing: 4) {
                        Image(systemName: "questionmark.circle")
                            .imageScale(.small)
                        Text("组网帮助")
                    }
                    .font(.caption.weight(.semibold))
                    .textCase(nil)
                }
                .buttonStyle(.plain)
                .foregroundStyle(palette.accent)
            }
        } footer: {
            if let fb = vm.syncAccountFeedback, !fb.isEmpty {
                Text(fb)
                    .foregroundStyle(vm.syncAccountFeedbackIsError ? palette.danger : palette.ready)
            }
        }
    }

    @ViewBuilder
    private var loggedOutRows: some View {
        Picker("认证模式", selection: $vm.isRegisterMode) {
            Text("账号登录").tag(false)
            Text("邀请码注册").tag(true)
        }
        .pickerStyle(.segmented)

        TextField("同步服务器地址（https://your-server:11020）", text: $vm.syncServerUrlInput)
            .keyboardType(.URL)
            .textInputAutocapitalization(.never)
            .autocorrectionDisabled()

        TextField("用户名", text: $vm.syncUsernameInput)
            .textInputAutocapitalization(.never)
            .autocorrectionDisabled()

        SecureField("密码", text: $vm.syncPasswordInput)

        if vm.isRegisterMode {
            TextField("服务器邀请码", text: $vm.syncInviteCodeInput)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
        }

        RDGlassContainer(spacing: 10) {
            HStack(spacing: 10) {
                Button {
                    Task { await vm.submitSyncAuth() }
                } label: {
                    HStack(spacing: 6) {
                        if vm.isAuthBusy {
                            ProgressView()
                                .controlSize(.small)
                        }
                        Text(vm.isRegisterMode ? "注册并自动组网" : "登录并自动组网")
                            .font(.subheadline.weight(.semibold))
                            .lineLimit(1)
                            .minimumScaleFactor(0.9)
                    }
                    .frame(maxWidth: .infinity)
                }
                .rdGlassProminentButton(tint: palette.accent)
                .controlSize(.regular)
                .disabled(vm.isAuthBusy)

                if vm.showResetTlsTrustButton {
                    Button {
                        vm.resetTlsTrust()
                    } label: {
                        Text("重置 TLS")
                            .font(.subheadline.weight(.medium))
                            .lineLimit(1)
                    }
                    .rdGlassButton()
                    .controlSize(.regular)
                    .fixedSize(horizontal: true, vertical: false)
                }
            }
        }
        .padding(.vertical, 4)
    }

    @ViewBuilder
    private func loggedInRows(_ acct: AccountSettings) -> some View {
        LabeledContent("当前账号", value: acct.username)

        LabeledContent("分配虚拟 IP") {
            Text(acct.assignedVirtualIpv4 ?? vm.effectiveLocalVirtualIpv4 ?? "--")
                .font(.subheadline.weight(.semibold).monospaced())
                .foregroundStyle(palette.accent)
        }

        LabeledContent("虚拟网络", value: acct.meshConfig?.networkName ?? "--")

        LabeledContent("同步服务器") {
            Text(acct.serverUrl)
                .font(.caption.monospaced())
                .foregroundStyle(palette.muted)
                .lineLimit(1)
        }

        RDGlassContainer(spacing: 10) {
            VStack(spacing: 10) {
                Button {
                    Task { await vm.syncNow() }
                } label: {
                    HStack(spacing: 6) {
                        if vm.isSyncingDevices {
                            ProgressView()
                                .controlSize(.small)
                        } else {
                            Image(systemName: "arrow.triangle.2.circlepath")
                                .imageScale(.small)
                        }
                        Text("立即同步")
                            .lineLimit(1)
                    }
                    .font(.subheadline.weight(.semibold))
                    .frame(maxWidth: .infinity)
                }
                .rdGlassProminentButton(tint: palette.accent)
                .controlSize(.regular)
                .disabled(vm.isSyncingDevices)

                HStack(spacing: 10) {
                    if acct.serverCertThumbprint != nil {
                        Button {
                            vm.resetTlsTrust()
                        } label: {
                            HStack(spacing: 5) {
                                Image(systemName: "lock.rotation")
                                    .imageScale(.small)
                                Text("重置 TLS")
                                    .lineLimit(1)
                            }
                            .font(.subheadline.weight(.medium))
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassButton()
                        .controlSize(.regular)
                    }

                    Button(role: .destructive) {
                        Task { await vm.logoutAccount() }
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "rectangle.portrait.and.arrow.right")
                                .imageScale(.small)
                            Text("退出登录")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.medium))
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassButton(tint: palette.danger)
                    .controlSize(.regular)
                }
            }
        }
        .padding(.vertical, 4)
    }

    // MARK: - EasyTier No-Tun Mesh Section

    private var easyTierNoTunSection: some View {
        Section {
            HStack(alignment: .top, spacing: 12) {
                RDIconWell(
                    systemName: "network",
                    tint: vm.easyTierRunning ? palette.ready : palette.purple,
                    size: 40
                )
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .center, spacing: 6) {
                        Text("EasyTier (no-tun)")
                            .font(.headline)
                            .foregroundStyle(palette.ink)
                            .lineLimit(1)
                            .minimumScaleFactor(0.85)
                        Spacer(minLength: 4)
                        RDStatusBadge(vm.easyTierRunning ? "运行中" : "未启动", tone: vm.easyTierRunning ? .ready : .neutral)
                    }
                    RDStatusBadge("免 VPN 权限", tone: .purple)
                    Text(vm.easyTierDetailMessage)
                        .font(.caption)
                        .foregroundStyle(palette.muted)
                        .lineLimit(2)
                }
            }
            .padding(.vertical, 2)

            HStack {
                Text("本机虚拟 IPv4")
                    .foregroundStyle(palette.ink)
                Spacer()
                Text(vm.effectiveLocalVirtualIpv4 ?? "未分配")
                    .font(.subheadline.weight(.semibold).monospaced())
                    .foregroundStyle(palette.accent)
                if let ip = vm.effectiveLocalVirtualIpv4 {
                    Button {
                        vm.copyToPasteboard(ip)
                        vm.showBanner("已复制虚拟 IP：\(ip)", tone: .ready)
                    } label: {
                        Image(systemName: "doc.on.doc")
                            .font(.caption.weight(.semibold))
                    }
                    .rdGlassButton()
                    .controlSize(.small)
                    .accessibilityLabel("复制虚拟 IP")
                }
            }

            RDGlassContainer(spacing: 8) {
                HStack(spacing: 8) {
                    Button {
                        Task { await vm.startEasyTier() }
                    } label: {
                        HStack(spacing: 5) {
                            Image(systemName: "play.fill")
                                .imageScale(.small)
                            Text("启动隧道")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.semibold))
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassProminentButton(tint: palette.accent)
                    .controlSize(.regular)
                    .disabled(!vm.easyTierAvailable)

                    Button {
                        Task { await vm.stopEasyTier() }
                    } label: {
                        Text("停止")
                            .font(.subheadline.weight(.medium))
                            .lineLimit(1)
                    }
                    .rdGlassButton()
                    .controlSize(.regular)
                    .fixedSize(horizontal: true, vertical: false)
                    .disabled(!vm.easyTierRunning)

                    Button {
                        Task {
                            if vm.activeNetworkMode == .directP2P {
                                await vm.refreshDirectP2PNow()
                            } else {
                                await vm.refreshEasyTierStatus()
                            }
                        }
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: "arrow.clockwise")
                                .imageScale(.small)
                            Text("刷新")
                                .lineLimit(1)
                        }
                        .font(.subheadline.weight(.medium))
                    }
                    .rdGlassButton()
                    .controlSize(.regular)
                    .fixedSize(horizontal: true, vertical: false)
                }
            }
            .padding(.vertical, 4)

            VStack(alignment: .leading, spacing: 6) {
                Text("路由模式")
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(palette.ink)
                Picker("路由模式", selection: Binding(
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
                Text(vm.easyTierRouteMode.shortDescription)
                    .font(.caption)
                    .foregroundStyle(palette.muted)
            }
            .padding(.vertical, 2)

            if vm.selectedNetworkPanelMode != .directP2P {
                DisclosureGroup("手动 no-tun 组网参数配置", isExpanded: $isManualEasyTierExpanded) {
                    TextField("中继 / Peer URL（tcp://your-server:11010）", text: $vm.manualEasyTierPeerUrl)
                        .keyboardType(.URL)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()

                    TextField("网络名称（remotedesk-mesh）", text: $vm.manualEasyTierNetworkName)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()

                    SecureField("网络密钥", text: $vm.manualEasyTierSecret)

                    Toggle("自动分配虚拟 IP (DHCP)", isOn: $vm.manualEasyTierAutoAssign)

                    if !vm.manualEasyTierAutoAssign {
                        TextField("静态虚拟 IPv4（10.126.126.2/24）", text: $vm.manualEasyTierVirtualIpv4)
                            .keyboardType(.decimalPad)
                    }

                    Button {
                        Task { await vm.saveManualEasyTierConfig() }
                    } label: {
                        Text("保存组网配置")
                            .font(.subheadline.weight(.medium))
                            .lineLimit(1)
                            .frame(maxWidth: .infinity)
                    }
                    .rdGlassButton(tint: palette.accent)
                    .controlSize(.regular)
                    .padding(.vertical, 2)
                }
            }
        } header: {
            Text("虚拟内网")
        } footer: {
            if let fb = vm.easyTierFeedback, !fb.isEmpty {
                Text(fb)
            }
        }
    }

    // MARK: - Online Mesh Peer List Section

    private var peerTopologySection: some View {
        Section {
            if vm.easyTierPeerRows.isEmpty {
                Text("尚未检测到 EasyTier 在线节点，请先登录同步或启动虚拟内网隧道。")
                    .font(.footnote)
                    .foregroundStyle(palette.muted)
                    .padding(.vertical, 4)
            } else {
                ForEach(vm.easyTierPeerRows) { row in
                    peerTopologyRowView(row)
                }
            }
        } header: {
            HStack {
                Text("虚拟内网在线节点")
                Spacer()
                Text("\(vm.easyTierPeerRows.count) 个节点")
                    .font(.caption)
                    .foregroundStyle(palette.muted)
            }
        }
    }

    @ViewBuilder
    private func peerTopologyRowView(_ row: EasyTierPeerRow) -> some View {
        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text(row.displayHostname)
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(palette.ink)
                    .lineLimit(1)
                Text(row.displayVirtualIpv4)
                    .font(.caption.monospaced())
                    .foregroundStyle(palette.muted)
                    .lineLimit(1)
            }

            Spacer(minLength: 4)

            RDStatusBadge(row.connectionBadgeText, tone: row.connectionBadgeTone)

            VStack(alignment: .trailing, spacing: 1) {
                Text(row.latencyText)
                    .font(.caption.weight(.semibold).monospaced())
                    .foregroundStyle(palette.ink)
                    .lineLimit(1)
                Text(row.protocolText)
                    .font(.caption2)
                    .foregroundStyle(palette.muted)
                    .lineLimit(1)
            }
            .fixedSize(horizontal: true, vertical: false)

            if row.canAddAsDevice {
                Button {
                    vm.addPeerAsDevice(row)
                    onSwitchToDevicesTab?()
                } label: {
                    Text("+ 添加")
                        .font(.caption.weight(.semibold))
                        .lineLimit(1)
                }
                .rdGlassButton(tint: palette.accent)
                .controlSize(.small)
                .fixedSize(horizontal: true, vertical: false)
            }
        }
        .padding(.vertical, 2)
    }
}

// MARK: - TOFU Certificate Mismatch Prompt Sheet

private struct TofuTlsMismatchSheet: View {
    @EnvironmentObject private var vm: MobileAppViewModel
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    let prompt: TlsFingerprintMismatchPrompt

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    HStack(spacing: 12) {
                        Image(systemName: "exclamationmark.shield.fill")
                            .font(.title2)
                            .foregroundStyle(palette.warning)
                        VStack(alignment: .leading, spacing: 3) {
                            Text("同步服务器 TLS 证书指纹发生变化")
                                .font(.headline)
                            Text("这可能是因为服务器重新签发了自签名证书，也可能是中间人劫持。请核对以下 SHA-256 指纹。")
                                .font(.caption)
                                .foregroundStyle(palette.muted)
                        }
                    }
                }

                Section("本地已信任指纹") {
                    Text(prompt.expectedThumbprint)
                        .font(.caption.monospaced())
                        .textSelection(.enabled)
                }

                Section("服务器当前指纹") {
                    Text(prompt.actualThumbprint)
                        .font(.caption.monospaced())
                        .foregroundStyle(palette.warning)
                        .textSelection(.enabled)
                }

                Section {
                    RDGlassContainer(spacing: 10) {
                        HStack(spacing: 10) {
                            Button(role: .cancel) {
                                vm.pendingTlsMismatchPrompt = nil
                                dismiss()
                            } label: {
                                Text("取消")
                                    .font(.subheadline.weight(.medium))
                                    .lineLimit(1)
                                    .frame(maxWidth: .infinity)
                            }
                            .rdGlassButton()
                            .controlSize(.regular)

                            Button {
                                dismiss()
                                Task { await vm.trustPendingTlsFingerprintAndRetry() }
                            } label: {
                                Text("信任新指纹并重试")
                                    .font(.subheadline.weight(.semibold))
                                    .lineLimit(1)
                                    .minimumScaleFactor(0.85)
                                    .frame(maxWidth: .infinity)
                            }
                            .rdGlassProminentButton(tint: palette.accent)
                            .controlSize(.regular)
                        }
                    }
                    .listRowBackground(Color.clear)
                    .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))
                }
            }
            .navigationTitle("TOFU 安全校验")
            .navigationBarTitleDisplayMode(.inline)
        }
        .presentationDetents([.medium, .large])
    }
}

// MARK: - iOS Self-Hosted Networking Help & AI Agent Prompts Sheet

private struct IOSNetworkHelpSheet: View {
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL

    @State private var selectedPromptId: String = NetworkHelpContent.existingServerPromptId
    @State private var copiedPromptId: String?
    @State private var copiedDeployCommand: Bool = false
    @State private var feedbackResetTask: Task<Void, Never>?

    private var selectedPrompt: NetworkHelpPromptItem {
        NetworkHelpContent.prompts.first(where: { $0.id == selectedPromptId })
            ?? NetworkHelpContent.prompts[0]
    }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    // Header Intro & External Aliyun Guide Link
                    VStack(alignment: .leading, spacing: 10) {
                        Text(NetworkHelpContent.guideSubtitle)
                            .font(.subheadline)
                            .foregroundStyle(palette.muted)

                        HStack(spacing: 8) {
                            RDStatusBadge("11020/TCP", tone: .accent)
                            RDStatusBadge("11010/TCP+UDP", tone: .ready)
                            RDStatusBadge("11011/TCP", tone: .purple)
                        }

                        if let guideURL = URL(string: NetworkHelpContent.fullAliyunGuideURL) {
                            Button {
                                openURL(guideURL)
                            } label: {
                                HStack(spacing: 6) {
                                    Image(systemName: "safari")
                                        .imageScale(.small)
                                    Text("打开完整阿里云保姆级教程")
                                        .font(.subheadline.weight(.semibold))
                                        .lineLimit(1)
                                }
                                .frame(maxWidth: .infinity)
                            }
                            .rdGlassButton(tint: palette.accent)
                            .controlSize(.regular)
                        }
                    }
                    .rdContentCard()

                    // Step-by-Step Self-Hosted Tutorial
                    VStack(alignment: .leading, spacing: 12) {
                        Text("四步完成自建组网")
                            .font(.headline)
                            .foregroundStyle(palette.ink)

                        ForEach(NetworkHelpContent.tutorialSteps) { step in
                            VStack(alignment: .leading, spacing: 6) {
                                HStack(spacing: 8) {
                                    Text(step.numberText)
                                        .font(.caption.weight(.bold).monospaced())
                                        .foregroundStyle(palette.accent)
                                        .padding(.horizontal, 7)
                                        .padding(.vertical, 3)
                                        .background(RoundedRectangle(cornerRadius: 6).fill(palette.accentSoft))
                                    Text(step.title)
                                        .font(.subheadline.weight(.semibold))
                                        .foregroundStyle(palette.ink)
                                }

                                Text(step.summary)
                                    .font(.caption)
                                    .foregroundStyle(palette.muted)

                                ForEach(step.highlights, id: \.self) { point in
                                    HStack(alignment: .top, spacing: 6) {
                                        Text("•")
                                            .font(.caption.weight(.bold))
                                            .foregroundStyle(palette.accent)
                                        Text(point)
                                            .font(.caption)
                                            .foregroundStyle(palette.ink)
                                    }
                                }
                            }
                            .padding(12)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .background(
                                RoundedRectangle(cornerRadius: 14, style: .continuous)
                                    .fill(palette.elevatedBackground)
                            )
                        }

                        // Deploy Command Copy Card
                        VStack(alignment: .leading, spacing: 8) {
                            Text("一键部署命令")
                                .font(.caption.weight(.semibold))
                                .foregroundStyle(palette.muted)
                            Text(NetworkHelpContent.deployCommand)
                                .font(.caption.monospaced())
                                .foregroundStyle(palette.ink)
                                .textSelection(.enabled)
                            Button {
                                UIPasteboard.general.string = NetworkHelpContent.deployCommand
                                copiedDeployCommand = true
                                scheduleFeedbackReset()
                            } label: {
                                HStack(spacing: 5) {
                                    Image(systemName: copiedDeployCommand ? "checkmark" : "doc.on.doc")
                                        .imageScale(.small)
                                    Text(copiedDeployCommand ? "已复制部署命令" : "复制部署命令")
                                        .font(.caption.weight(.semibold))
                                }
                            }
                            .rdGlassButton(tint: copiedDeployCommand ? palette.ready : palette.accent)
                            .controlSize(.small)
                        }
                        .padding(12)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(
                            RoundedRectangle(cornerRadius: 14, style: .continuous)
                                .fill(palette.elevatedBackground)
                        )
                    }
                    .rdContentCard()

                    // Dual AI Agent Prompts
                    VStack(alignment: .leading, spacing: 12) {
                        Text("AI Agent 提示词（一键复制）")
                            .font(.headline)
                            .foregroundStyle(palette.ink)

                        Text("复制后发送给 Claude Code / Codex / Cursor / 通义 / ChatGPT 等任意 AI 助手即可全程托管或手把手带教。")
                            .font(.caption)
                            .foregroundStyle(palette.muted)

                        Picker("AI 提示词场景", selection: $selectedPromptId) {
                            ForEach(NetworkHelpContent.prompts) { item in
                                Text(item.title).tag(item.id)
                            }
                        }
                        .pickerStyle(.segmented)

                        Text(selectedPrompt.subtitle)
                            .font(.caption)
                            .foregroundStyle(palette.muted)

                        ScrollView {
                            Text(selectedPrompt.prompt)
                                .font(.caption.monospaced())
                                .foregroundStyle(palette.ink)
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(12)
                        }
                        .frame(minHeight: 180, maxHeight: 240)
                        .background(
                            RoundedRectangle(cornerRadius: 14, style: .continuous)
                                .fill(palette.elevatedBackground)
                        )
                        .overlay(
                            RoundedRectangle(cornerRadius: 14, style: .continuous)
                                .strokeBorder(palette.line, lineWidth: 0.5)
                        )

                        let isCopied = (copiedPromptId == selectedPrompt.id)
                        Button {
                            UIPasteboard.general.string = selectedPrompt.prompt
                            copiedPromptId = selectedPrompt.id
                            scheduleFeedbackReset()
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: isCopied ? "checkmark.circle.fill" : "doc.on.doc.fill")
                                    .imageScale(.small)
                                Text(isCopied ? "已复制提示词到剪贴板" : "一键复制提示词")
                                    .font(.subheadline.weight(.semibold))
                                    .lineLimit(1)
                            }
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassProminentButton(tint: isCopied ? palette.ready : palette.accent)
                        .controlSize(.regular)
                    }
                    .rdContentCard()
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 12)
            }
            .background(palette.groupedBackground)
            .navigationTitle("组网帮助")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("完成") {
                        dismiss()
                    }
                }
            }
        }
        .presentationDetents([.large])
        .onDisappear {
            feedbackResetTask?.cancel()
        }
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

// MARK: - DirectP2P Paste Invite URI Import Sheet

private struct DirectP2PImportUriSheet: View {
    @EnvironmentObject private var vm: MobileAppViewModel
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    @State private var errorMessage: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField(
                        "remotedesk://p2p/v1/...",
                        text: $vm.directP2PImportUriInput,
                        axis: .vertical
                    )
                    .font(.caption.monospaced())
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .lineLimit(3...6)

                    Button {
                        if let text = UIPasteboard.general.string?.trimmingCharacters(in: .whitespacesAndNewlines),
                           !text.isEmpty {
                            vm.directP2PImportUriInput = text
                            errorMessage = nil
                        } else {
                            errorMessage = "剪贴板为空，请先在另一台设备复制组网口令。"
                        }
                    } label: {
                        Label("从剪贴板粘贴", systemImage: "doc.on.clipboard")
                            .font(.subheadline.weight(.medium))
                    }
                } header: {
                    Text("粘贴组网口令 URI")
                } footer: {
                    if let errorMessage, !errorMessage.isEmpty {
                        Text(errorMessage)
                            .foregroundStyle(palette.danger)
                    } else {
                        Text("支持 Windows / Linux / macOS / Android / iOS 导出的 remotedesk://p2p/v1/... 组网口令。导入后将自动加入组网并连接目标主机。")
                    }
                }

                Section {
                    Button {
                        if let err = vm.importDirectP2PInviteUri(vm.directP2PImportUriInput) {
                            errorMessage = err
                        } else {
                            errorMessage = nil
                            dismiss()
                        }
                    } label: {
                        Text("验证并加入组网")
                            .font(.subheadline.weight(.semibold))
                            .frame(maxWidth: .infinity)
                    }
                    .rdGlassProminentButton(tint: palette.accent)
                    .listRowBackground(Color.clear)
                    .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))
                    .disabled(vm.directP2PImportUriInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
            }
            .navigationTitle("粘贴口令导入")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消") { dismiss() }
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button {
                        dismiss()
                        vm.isPresentingDirectP2PQRScanner = true
                    } label: {
                        Label("扫码", systemImage: "qrcode.viewfinder")
                    }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}
