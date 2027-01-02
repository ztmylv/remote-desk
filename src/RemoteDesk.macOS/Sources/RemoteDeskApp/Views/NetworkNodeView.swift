import SwiftUI
import AppKit
import CoreImage
import UniformTypeIdentifiers
import RemoteDeskCore

public struct NetworkNodeView: View {
    @EnvironmentObject private var vm: AppViewModel
    @Environment(\.palette) private var palette
    @State private var isManualConfigExpanded: Bool = false
    @State private var isDirectP2PAdvancedExpanded: Bool = false
    @State private var isDirectP2PDetailsExpanded: Bool = false
    @State private var isDirectP2PSecretVisible: Bool = false
    @State private var showNetworkHelpSheet: Bool = false

    public init() {}

    public var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                networkModeSwitcherCard
                if vm.isDirectP2PMode {
                    if !vm.isDirectP2PConfigured {
                        directP2PUnconfiguredCards
                    } else {
                        directP2PStatusOverviewCard
                        directP2PShareCard
                        directP2PJoinCard
                    }
                    if let fb = vm.directP2PFeedback, !fb.isEmpty {
                        Text(fb)
                            .font(.system(size: 12))
                            .foregroundStyle(vm.directP2PFeedbackIsError ? palette.danger : palette.ready)
                            .padding(.horizontal, 4)
                    }
                    directP2PAdvancedCard
                    directP2PDetailsCard
                } else {
                    accountCloudSyncCard
                    if vm.isLoggedIn {
                        syncedCloudDevicesCard
                    }
                    easyTierMeshCard
                    peerTopologyCard
                }
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 16)
        }
        .sheet(isPresented: $showNetworkHelpSheet) {
            MacNetworkHelpSheet()
                .environment(\.palette, palette)
        }
        .sheet(isPresented: $vm.isPresentingDirectP2PQRSheet) {
            DirectP2PQRCodeSheet(
                plainUri: vm.directP2PInviteUriPlain ?? "",
                maskedUri: vm.directP2PInviteUriMasked,
                networkName: vm.settings.directP2P?.networkName ?? "",
                label: vm.settings.directP2P?.label,
                hostName: vm.localDisplayName,
                onCopy: { vm.copyDirectP2PInviteUri() },
                onSaved: { msg, isError in
                    vm.showBanner(msg, tone: isError ? .danger : .ready)
                }
            )
            .environment(\.palette, palette)
        }
        .alert("确认重置组网口令", isPresented: $vm.isConfirmingDirectP2PReset) {
            Button("重置口令", role: .destructive) {
                Task { await vm.resetDirectP2PKeys() }
            }
            Button("取消", role: .cancel) {}
        } message: {
            Text("重置后将生成新的网络名和密钥，原口令及其他设备上的旧配置将立即失效。确定继续吗？")
        }
    }

    // MARK: - Mutually Exclusive Network Mode Switcher Card

    private var networkModeSwitcherCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("组网模式")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("P2P 直连组网与账号同步互相独立，切换时各自配置和手动局域网设备都会保留")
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
            }

            HStack(spacing: 10) {
                modeOptionCard(
                    mode: .directP2P,
                    title: "P2P 直连组网",
                    subtitle: "无需自建服务器，扫码或粘贴组网口令即可加入并远控",
                    badgeText: vm.isDirectP2PConfigured ? "已配置" : "推荐",
                    badgeTone: vm.isDirectP2PConfigured ? .ready : .accent,
                    symbol: "point.3.connected.trianglepath.dotted"
                )
                modeOptionCard(
                    mode: .cloudSync,
                    title: "账号同步",
                    subtitle: "连接自建同步服务器，跨设备同步设备列表与在线状态",
                    badgeText: vm.isLoggedIn ? "已登录" : "未登录",
                    badgeTone: vm.isLoggedIn ? .ready : .neutral,
                    symbol: "icloud.and.arrow.up"
                )
            }
        }
        .rdCard()
    }

    @ViewBuilder
    private func modeOptionCard(
        mode: NetworkMode,
        title: String,
        subtitle: String,
        badgeText: String,
        badgeTone: RDStatusBadge.Tone,
        symbol: String
    ) -> some View {
        let selected = (mode == .directP2P) ? vm.isDirectP2PMode : !vm.isDirectP2PMode
        Button {
            Task { await vm.switchNetworkMode(mode) }
        } label: {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 8) {
                    Image(systemName: symbol)
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(selected ? palette.accent : palette.muted)
                    Text(title)
                        .font(.system(size: 13.5, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Spacer()
                    RDStatusBadge(badgeText, tone: badgeTone)
                }
                Text(subtitle)
                    .font(.system(size: 11.5))
                    .foregroundStyle(palette.muted)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .padding(12)
            .background(
                RoundedRectangle(cornerRadius: 11, style: .continuous)
                    .fill(selected ? palette.accentSoft : palette.surfaceElevated)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 11, style: .continuous)
                    .strokeBorder(selected ? palette.accent : palette.line, lineWidth: selected ? 1.5 : 1)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .frame(maxWidth: .infinity)
    }

    // MARK: - DirectP2P Unconfigured Side-by-Side Onboarding

    private var directP2PUnconfiguredCards: some View {
        HStack(alignment: .top, spacing: 14) {
            // Left: Create Network
            VStack(alignment: .leading, spacing: 12) {
                HStack(spacing: 8) {
                    Image(systemName: "plus.circle.fill")
                        .font(.system(size: 16))
                        .foregroundStyle(palette.accent)
                    Text("创建网络")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                }

                Text("自动生成本机专属的 P2P 组网口令和二维码，其他设备扫码即可直连。")
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
                    .fixedSize(horizontal: false, vertical: true)

                TextField("备注名（可选，例如：家里与公司）", text: $vm.directP2PLabelInput)
                    .textFieldStyle(RDTextFieldStyle())

                Spacer(minLength: 4)

                Button {
                    Task { await vm.createDirectP2PMesh() }
                } label: {
                    Label("创建 P2P 网络", systemImage: "sparkles")
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 16, verticalPadding: 8))
            }
            .frame(maxWidth: .infinity, minHeight: 168, alignment: .topLeading)
            .rdCard()

            // Right: Join Existing Network
            VStack(alignment: .leading, spacing: 12) {
                HStack(spacing: 8) {
                    Image(systemName: "qrcode.viewfinder")
                        .font(.system(size: 16))
                        .foregroundStyle(palette.ready)
                    Text("加入已有网络")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                }

                Text("粘贴其他设备的组网口令，或直接识别二维码图片加入并连接目标主机。")
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
                    .fixedSize(horizontal: false, vertical: true)

                HStack(spacing: 6) {
                    TextField("粘贴 remotedesk://p2p/v1/... 组网口令", text: $vm.directP2PImportUriInput)
                        .textFieldStyle(RDTextFieldStyle())
                        .onSubmit { Task { await vm.importDirectP2PInviteUri() } }
                    Button("导入") {
                        Task { await vm.importDirectP2PInviteUri() }
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                    .disabled(vm.directP2PImportUriInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }

                HStack(spacing: 8) {
                    Button {
                        Task { await vm.pasteAndImportDirectP2PInviteUriFromClipboard() }
                    } label: {
                        Label("粘贴口令", systemImage: "doc.on.clipboard")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))

                    Button {
                        Task { await vm.importDirectP2PFromQRCodeImageFile() }
                    } label: {
                        Label("选二维码图片", systemImage: "photo")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))

                    Button {
                        Task { await vm.importDirectP2PFromClipboardImage() }
                    } label: {
                        Label("识别剪贴板图片", systemImage: "doc.viewfinder")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))
                }
            }
            .frame(maxWidth: .infinity, minHeight: 168, alignment: .topLeading)
            .rdCard()
        }
    }

    // MARK: - DirectP2P Core Area 1: Status Overview

    private var directP2PStatusOverviewCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .center) {
                HStack(spacing: 8) {
                    Text("状态概览")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    if let label = vm.settings.directP2P?.label, !label.isEmpty {
                        RDStatusBadge(label, tone: .purple)
                    }
                }
                Spacer()
                RDStatusBadge(
                    vm.easyTierStatus.running
                        ? "运行中 · \(vm.onlineDirectP2PDeviceCount) 台在线"
                        : "未启动",
                    tone: vm.easyTierStatus.running ? .ready : .neutral
                )
            }

            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 3) {
                    Text("本机虚拟 IP")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    HStack(spacing: 6) {
                        Text(vm.effectiveLocalVirtualIpv4 ?? "未分配")
                            .font(.system(size: 14, weight: .bold, design: .monospaced))
                            .foregroundStyle(palette.accent)
                            .lineLimit(1)
                        if let ip = vm.effectiveLocalVirtualIpv4 {
                            Button("复制") {
                                vm.copyToPasteboard(ip)
                                vm.showBanner("已复制本机虚拟 IP：\(ip)", tone: .ready)
                            }
                            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 7, verticalPadding: 3))
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard(padding: 10, cornerRadius: 10)

                VStack(alignment: .leading, spacing: 3) {
                    Text("网络名称")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    Text(vm.settings.directP2P?.networkName ?? "--")
                        .font(.system(size: 13, weight: .semibold, design: .monospaced))
                        .foregroundStyle(palette.ink)
                        .lineLimit(1)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard(padding: 10, cornerRadius: 10)

                VStack(alignment: .leading, spacing: 3) {
                    Text("已发现设备")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    Text("\(vm.onlineDirectP2PDeviceCount) 在线 / 共 \(vm.directP2PDevices.count) 台")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(vm.onlineDirectP2PDeviceCount > 0 ? palette.ready : palette.ink)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard(padding: 10, cornerRadius: 10)
            }

            HStack(spacing: 8) {
                if vm.easyTierStatus.running {
                    Button("停止组网") {
                        Task { await vm.stopEasyTier() }
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 6))
                } else {
                    Button("启动组网") {
                        Task { await vm.startEasyTier() }
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 6))
                }

                Button {
                    Task { await vm.refreshDirectP2PNow() }
                } label: {
                    Label("刷新设备", systemImage: "arrow.clockwise")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 6))

                Spacer()

                if vm.easyTierStatus.needsElevationWarning || (!vm.easyTierStatus.running && vm.daemonStatus?.isSystemService != true) {
                    Button {
                        vm.selectedTab = .host
                    } label: {
                        Label("配置守护服务（utun 权限）", systemImage: "shield.lefthalf.filled")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 6))
                }
            }
        }
        .rdCard()
    }

    // MARK: - DirectP2P Core Area 2: Share This Device

    private var directP2PShareCard: some View {
        let plainUri = vm.directP2PInviteUriPlain ?? ""
        let qrImage = MacDirectP2PQRCodeHelper.renderQRCodeImage(for: plainUri, targetSize: 160)

        return VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("分享本机")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("其他设备扫码或导入下方口令，将自动加入网络并连接「\(vm.localDisplayName)」")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
            }

            HStack(alignment: .top, spacing: 16) {
                // Inline QR Code Preview + Enlarge / Save button
                VStack(spacing: 8) {
                    Button {
                        vm.isPresentingDirectP2PQRSheet = true
                    } label: {
                        Group {
                            if let qrImage {
                                Image(nsImage: qrImage)
                                    .interpolation(.none)
                                    .resizable()
                                    .scaledToFit()
                                    .frame(width: 140, height: 140)
                                    .padding(10)
                                    .background(Color.white)
                                    .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                                    .overlay(
                                        RoundedRectangle(cornerRadius: 12, style: .continuous)
                                            .strokeBorder(Color.black.opacity(0.08), lineWidth: 1)
                                    )
                            } else {
                                VStack(spacing: 6) {
                                    Image(systemName: "qrcode")
                                        .font(.system(size: 28))
                                        .foregroundStyle(palette.muted)
                                    Text("二维码未就绪")
                                        .font(.system(size: 11))
                                        .foregroundStyle(palette.muted)
                                }
                                .frame(width: 160, height: 160)
                                .background(RoundedRectangle(cornerRadius: 12).fill(palette.surfaceSubtle))
                            }
                        }
                    }
                    .buttonStyle(.plain)
                    .help("点击放大或保存二维码图片")

                    Button {
                        vm.isPresentingDirectP2PQRSheet = true
                    } label: {
                        Label("放大 / 保存", systemImage: "arrow.up.left.and.arrow.down.right")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                }

                // Invite URI + Copy / Reveal / Reset
                VStack(alignment: .leading, spacing: 10) {
                    Text("组网口令")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(palette.ink)

                    Group {
                        if vm.directP2PInviteUriRevealed {
                            Text(plainUri)
                                .font(.system(size: 12, design: .monospaced))
                                .foregroundStyle(palette.ink)
                                .lineLimit(4)
                                .textSelection(.enabled)
                        } else {
                            Text(vm.directP2PInviteUriMasked)
                                .font(.system(size: 12, design: .monospaced))
                                .foregroundStyle(palette.ink)
                                .lineLimit(1)
                                .textSelection(.disabled)
                                .contextMenu {
                                    Button("复制完整组网口令") {
                                        vm.copyDirectP2PInviteUri()
                                    }
                                }
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 9)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(palette.inputBg))
                    .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(palette.fieldBorder, lineWidth: 1))

                    HStack(spacing: 8) {
                        Button {
                            vm.copyDirectP2PInviteUri()
                        } label: {
                            Label("复制口令", systemImage: "doc.on.doc")
                        }
                        .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))

                        Button {
                            vm.directP2PInviteUriRevealed.toggle()
                        } label: {
                            Label(
                                vm.directP2PInviteUriRevealed ? "隐藏口令" : "显示明文",
                                systemImage: vm.directP2PInviteUriRevealed ? "eye.slash" : "eye"
                            )
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 7))

                        Spacer()

                        Button {
                            vm.isConfirmingDirectP2PReset = true
                        } label: {
                            Label("重置口令", systemImage: "arrow.triangle.2.circlepath")
                        }
                        .buttonStyle(RDDangerButtonStyle(horizontalPadding: 11, verticalPadding: 7))
                    }

                    // Single-line security notice + Security PIN entry
                    HStack(spacing: 8) {
                        Image(systemName: "exclamationmark.shield.fill")
                            .font(.system(size: 12))
                            .foregroundStyle(palette.warning)
                        Text("安全提示：口令等同本机控制权限，请仅限本人设备使用。")
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.ink)
                            .lineLimit(1)
                        Spacer(minLength: 4)
                        Button {
                            vm.jumpToHostSecuritySettings(section: .securityPin)
                        } label: {
                            Label(
                                vm.securityPinRequired ? "安全密码（已开启）" : "设置安全密码",
                                systemImage: "lock.shield"
                            )
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 9, verticalPadding: 4))
                    }
                    .padding(.horizontal, 10)
                    .padding(.vertical, 7)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(palette.warningSoft))
                }
            }
        }
        .rdCard()
    }

    // MARK: - DirectP2P Core Area 3: Join Another Network

    private var directP2PJoinCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 2) {
                Text("加入其他网络")
                    .font(.system(size: 15, weight: .bold))
                    .foregroundStyle(palette.ink)
                Text("粘贴其他设备的组网口令或识别二维码图片，导入后将自动跳转并连接对方主机")
                    .font(.system(size: 11.5))
                    .foregroundStyle(palette.muted)
            }

            HStack(spacing: 8) {
                TextField("粘贴 remotedesk://p2p/v1/... 组网口令", text: $vm.directP2PImportUriInput)
                    .textFieldStyle(RDTextFieldStyle())
                    .onSubmit { Task { await vm.importDirectP2PInviteUri() } }

                Button("导入加入") {
                    Task { await vm.importDirectP2PInviteUri() }
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 13, verticalPadding: 7))
                .disabled(vm.directP2PImportUriInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }

            HStack(spacing: 8) {
                Button {
                    Task { await vm.pasteAndImportDirectP2PInviteUriFromClipboard() }
                } label: {
                    Label("从剪贴板粘贴口令", systemImage: "doc.on.clipboard")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))

                Button {
                    Task { await vm.importDirectP2PFromQRCodeImageFile() }
                } label: {
                    Label("选择二维码图片", systemImage: "photo")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))

                Button {
                    Task { await vm.importDirectP2PFromClipboardImage() }
                } label: {
                    Label("从剪贴板图片识别", systemImage: "doc.viewfinder")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))

                Spacer()
            }
        }
        .rdCard()
    }

    // MARK: - DirectP2P Collapsible Advanced Settings (Public Peers + Custom Relay + Credentials)

    private var directP2PAdvancedCard: some View {
        let effectivePeers = vm.directP2PEffectivePeerUrls
        let publicEntries = vm.activePublicRelayEntries
        let customPeers = vm.directP2PCustomPeers

        return VStack(alignment: .leading, spacing: 0) {
            DisclosureGroup(isExpanded: $isDirectP2PAdvancedExpanded) {
                VStack(alignment: .leading, spacing: 14) {
                    Divider().overlay(palette.line).padding(.top, 8)

                    // Public Nodes & Custom Relays
                    VStack(alignment: .leading, spacing: 10) {
                        HStack {
                            Toggle("使用内置公共节点", isOn: Binding(
                                get: { vm.directP2PUseBuiltinPublicPeers },
                                set: { val in Task { await vm.toggleDirectP2PBuiltinPublicPeers(val) } }
                            ))
                            .toggleStyle(.switch)
                            .controlSize(.small)
                            .font(.system(size: 12.5, weight: .medium))
                            .foregroundStyle(palette.ink)

                            Spacer()

                            RDStatusBadge("已生效 \(effectivePeers.count)/\(EasyTierConfig.maxEffectivePeerUrls) 个", tone: effectivePeers.isEmpty ? .warning : .accent)

                            Button {
                                Task { await vm.refreshPublicRelayCatalog() }
                            } label: {
                                HStack(spacing: 5) {
                                    if vm.isRefreshingPublicRelays {
                                        ProgressView().controlSize(.small)
                                    } else {
                                        Image(systemName: "arrow.triangle.2.circlepath")
                                    }
                                    Text("刷新公共节点")
                                }
                            }
                            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                            .disabled(vm.isRefreshingPublicRelays)
                        }

                        if vm.directP2PUseBuiltinPublicPeers {
                            VStack(spacing: 6) {
                                ForEach(publicEntries, id: \.url) { entry in
                                    HStack(spacing: 8) {
                                        Image(systemName: "globe")
                                            .font(.system(size: 11))
                                            .foregroundStyle(palette.accent)
                                        Text(entry.url)
                                            .font(.system(size: 11.5, design: .monospaced))
                                            .foregroundStyle(palette.ink)
                                            .lineLimit(1)
                                        Spacer()
                                        Text(entry.label)
                                            .font(.system(size: 11))
                                            .foregroundStyle(palette.muted)
                                            .lineLimit(1)
                                        if let region = entry.region, !region.isEmpty {
                                            RDStatusBadge(region, tone: .neutral)
                                        }
                                    }
                                    .rdSubtleCard(padding: 8, cornerRadius: 8)
                                }
                            }
                        }

                        VStack(alignment: .leading, spacing: 8) {
                            Text("自定义中继节点（优先使用）")
                                .font(.system(size: 11.5, weight: .semibold))
                                .foregroundStyle(palette.muted)

                            HStack(spacing: 8) {
                                TextField("tcp://your-relay:11010 或 udp://... / wss://...", text: $vm.directP2PCustomPeerInput)
                                    .textFieldStyle(RDTextFieldStyle())
                                    .onSubmit { Task { await vm.addDirectP2PCustomPeer() } }
                                Button {
                                    Task { await vm.addDirectP2PCustomPeer() }
                                } label: {
                                    Label("添加节点", systemImage: "plus")
                                }
                                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))
                                .disabled(vm.directP2PCustomPeerInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                            }

                            if !customPeers.isEmpty {
                                VStack(spacing: 6) {
                                    ForEach(customPeers, id: \.self) { url in
                                        HStack(spacing: 8) {
                                            Image(systemName: "server.rack")
                                                .font(.system(size: 11))
                                                .foregroundStyle(palette.ready)
                                            Text(url)
                                                .font(.system(size: 11.5, design: .monospaced))
                                                .foregroundStyle(palette.ink)
                                                .lineLimit(1)
                                            Spacer()
                                            RDStatusBadge("自定义", tone: .ready)
                                            Button("移除") {
                                                Task { await vm.removeDirectP2PCustomPeer(url) }
                                            }
                                            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 3))
                                        }
                                        .rdSubtleCard(padding: 8, cornerRadius: 8)
                                    }
                                }
                            }
                        }

                        if let fb = vm.publicRelayFeedback, !fb.isEmpty {
                            Text(fb)
                                .font(.system(size: 11.5))
                                .foregroundStyle(palette.muted)
                        }
                    }

                    Divider().overlay(palette.line)

                    // Route Mode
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

                    Divider().overlay(palette.line)

                    // Custom Network Name / Secret
                    VStack(alignment: .leading, spacing: 10) {
                        Text("自定义网络名与密钥")
                            .font(.system(size: 12.5, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Text("组网名称至少 10 位；组网密钥至少 16 位且包含至少两类字符。")
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.muted)

                        Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 10) {
                            GridRow {
                                labeledField("组网备注（可选，最多 32 字）") {
                                    TextField("例如：家里与公司", text: $vm.directP2PLabelInput)
                                        .textFieldStyle(RDTextFieldStyle())
                                }
                                labeledField("组网名称（至少 10 位）") {
                                    TextField("rdp2p-xxxxxxxxxxxxxxxx", text: $vm.directP2PNetworkNameInput)
                                        .textFieldStyle(RDTextFieldStyle())
                                }
                            }
                            GridRow {
                                labeledField("组网密钥（至少 16 位）") {
                                    HStack(spacing: 6) {
                                        if isDirectP2PSecretVisible {
                                            TextField("输入组网密钥", text: $vm.directP2PNetworkSecretInput)
                                                .textFieldStyle(RDTextFieldStyle())
                                        } else {
                                            SecureField("输入组网密钥", text: $vm.directP2PNetworkSecretInput)
                                                .textFieldStyle(RDTextFieldStyle())
                                        }
                                        Button {
                                            isDirectP2PSecretVisible.toggle()
                                        } label: {
                                            Image(systemName: isDirectP2PSecretVisible ? "eye.slash" : "eye")
                                                .font(.system(size: 11.5))
                                        }
                                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 6))
                                    }
                                }
                                VStack(alignment: .leading, spacing: 6) {
                                    Text("自动启动")
                                        .font(.system(size: 11.5))
                                        .foregroundStyle(palette.muted)
                                    Toggle("随应用自启 P2P 组网", isOn: Binding(
                                        get: { vm.directP2PAutoStart },
                                        set: { val in Task { await vm.toggleDirectP2PAutoStart(val) } }
                                    ))
                                    .toggleStyle(.switch)
                                    .controlSize(.small)
                                    .font(.system(size: 12))
                                    .foregroundStyle(palette.ink)
                                }
                            }
                        }

                        HStack {
                            Spacer()
                            Button("保存高级设置") {
                                Task { await vm.saveDirectP2PAdvancedParams() }
                            }
                            .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))
                        }
                    }
                }
            } label: {
                HStack {
                    Text("高级设置")
                        .font(.system(size: 14.5, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Spacer()
                    Text("公共节点 · 自定义中继 · 网络名/密钥")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                }
            }
        }
        .rdCard()
    }

    // MARK: - DirectP2P Collapsible EasyTier Details & Peer Topology

    private var directP2PDetailsCard: some View {
        VStack(alignment: .leading, spacing: 0) {
            DisclosureGroup(isExpanded: $isDirectP2PDetailsExpanded) {
                VStack(alignment: .leading, spacing: 12) {
                    Divider().overlay(palette.line).padding(.top, 8)

                    HStack {
                        Text(vm.easyTierStatus.detailMessage ?? "正在检测 EasyTier 状态…")
                            .font(.system(size: 12))
                            .foregroundStyle(vm.easyTierStatus.needsElevationWarning ? palette.warning : palette.muted)
                        Spacer()
                        RDStatusBadge(
                            vm.easyTierStatus.running ? (vm.easyTierStatus.managedByService ? "守护托管运行中" : "运行中") : "未启动",
                            tone: vm.easyTierStatus.running ? .ready : .neutral
                        )
                    }

                    if vm.easyTierPeerRows.isEmpty {
                        Text("暂未检测到在线节点。")
                            .font(.system(size: 12))
                            .foregroundStyle(palette.muted)
                            .padding(.vertical, 4)
                    } else {
                        peerTopologyRowsView
                    }
                }
            } label: {
                HStack {
                    Text("节点与连接详情")
                        .font(.system(size: 14.5, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Spacer()
                    Text("EasyTier · \(vm.easyTierPeerRows.count) 个节点")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                }
            }
        }
        .rdCard()
    }

    // MARK: - Account Cloud Sync Card

    private var accountCloudSyncCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("账号同步")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("登录同账号后自动分配固定虚拟 IP、同步设备状态并支持自动配对")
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
                    Task {
                        if vm.isDirectP2PMode {
                            await vm.refreshDirectP2PNow()
                        } else {
                            await vm.refreshEasyTierStatus()
                        }
                    }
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

            if !vm.isDirectP2PMode {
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
                        Toggle("自动分配虚拟 IP", isOn: $vm.manualEasyTierAutoAssign)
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
                peerTopologyRowsView
            }
        }
        .rdCard()
    }

    private var peerTopologyRowsView: some View {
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

// MARK: - CoreImage QR Code Generator, Decoder & PNG Saver

internal enum MacDirectP2PQRCodeHelper {
    private static let ciContext = CIContext(options: nil)

    static func renderQRCodeImage(for text: String, targetSize: CGFloat = 248) -> NSImage? {
        guard !text.isEmpty,
              let data = text.data(using: .utf8),
              let filter = CIFilter(name: "CIQRCodeGenerator") else {
            return nil
        }
        filter.setValue(data, forKey: "inputMessage")
        filter.setValue("M", forKey: "inputCorrectionLevel")
        guard let outputImage = filter.outputImage else { return nil }
        let extent = outputImage.extent.integral
        guard extent.width > 0, extent.height > 0 else { return nil }
        let scale = max(1.0, floor(targetSize / max(extent.width, extent.height)))
        let transformed = outputImage.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
        guard let cgImage = ciContext.createCGImage(transformed, from: transformed.extent) else {
            return nil
        }
        return NSImage(cgImage: cgImage, size: NSSize(width: transformed.extent.width, height: transformed.extent.height))
    }

    static func renderExportableQRCodePngData(for text: String, targetQrSize: CGFloat = 512, quietZone: CGFloat = 44) -> Data? {
        guard let qrImage = renderQRCodeImage(for: text, targetSize: targetQrSize) else {
            return nil
        }
        let canvasWidth = Int((qrImage.size.width + quietZone * 2).rounded())
        let canvasHeight = Int((qrImage.size.height + quietZone * 2).rounded())
        guard canvasWidth > 0, canvasHeight > 0,
              let rep = NSBitmapImageRep(
                  bitmapDataPlanes: nil,
                  pixelsWide: canvasWidth,
                  pixelsHigh: canvasHeight,
                  bitsPerSample: 8,
                  samplesPerPixel: 4,
                  hasAlpha: true,
                  isPlanar: false,
                  colorSpaceName: .deviceRGB,
                  bytesPerRow: 0,
                  bitsPerPixel: 0
              ) else {
            return nil
        }

        NSGraphicsContext.saveGraphicsState()
        defer { NSGraphicsContext.restoreGraphicsState() }
        guard let ctx = NSGraphicsContext(bitmapImageRep: rep) else { return nil }
        NSGraphicsContext.current = ctx
        ctx.imageInterpolation = .none

        NSColor.white.setFill()
        NSBezierPath.fill(NSRect(x: 0, y: 0, width: canvasWidth, height: canvasHeight))
        qrImage.draw(
            in: NSRect(x: quietZone, y: quietZone, width: qrImage.size.width, height: qrImage.size.height),
            from: NSRect(origin: .zero, size: qrImage.size),
            operation: .sourceOver,
            fraction: 1.0
        )

        return rep.representation(using: .png, properties: [:])
    }

    static func readImageFromPasteboard() -> NSImage? {
        let pb = NSPasteboard.general
        if let image = NSImage(pasteboard: pb) {
            return image
        }
        if let pngData = pb.data(forType: .png), let image = NSImage(data: pngData) {
            return image
        }
        if let tiffData = pb.data(forType: .tiff), let image = NSImage(data: tiffData) {
            return image
        }
        return nil
    }

    static func decodeQRCode(from url: URL) -> String? {
        if let ciImage = CIImage(contentsOf: url),
           let decoded = decodeQRCode(from: ciImage) {
            return decoded
        }
        if let nsImage = NSImage(contentsOf: url) {
            return decodeQRCode(from: nsImage)
        }
        return nil
    }

    static func decodeQRCode(from image: NSImage) -> String? {
        if let cgImage = image.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            return decodeQRCode(from: CIImage(cgImage: cgImage))
        }
        if let tiffData = image.tiffRepresentation,
           let ciImage = CIImage(data: tiffData) {
            return decodeQRCode(from: ciImage)
        }
        return nil
    }

    static func decodeQRCode(from ciImage: CIImage) -> String? {
        guard let detector = CIDetector(
            ofType: CIDetectorTypeQRCode,
            context: ciContext,
            options: [CIDetectorAccuracy: CIDetectorAccuracyHigh]
        ) else {
            return nil
        }

        let messages = detector.features(in: ciImage)
            .compactMap { ($0 as? CIQRCodeFeature)?.messageString?.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }

        if let invite = messages.first(where: { $0.lowercased().hasPrefix(DirectP2PInviteUri.uriPrefix) }) {
            return invite
        }
        return messages.first
    }

    @MainActor
    static func saveQRCodeImageWithPanel(for uri: String, suggestedFileName: String) -> (saved: Bool, error: String?) {
        guard let pngData = renderExportableQRCodePngData(for: uri) else {
            return (false, "无法生成二维码图片。")
        }

        let panel = NSSavePanel()
        panel.title = "保存 P2P 组网二维码"
        panel.allowedContentTypes = [.png]
        panel.nameFieldStringValue = suggestedFileName
        panel.canCreateDirectories = true

        guard panel.runModal() == .OK, let url = panel.url else {
            return (false, nil)
        }

        do {
            try pngData.write(to: url, options: .atomic)
            return (true, nil)
        } catch {
            return (false, "保存二维码失败：\(error.localizedDescription)")
        }
    }
}

// MARK: - Native CoreImage DirectP2P QR Code Sheet

private struct DirectP2PQRCodeSheet: View {
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    let plainUri: String
    let maskedUri: String
    let networkName: String
    let label: String?
    let hostName: String
    let onCopy: () -> Void
    let onSaved: (String, Bool) -> Void

    @State private var copied: Bool = false

    private var qrImage: NSImage? {
        MacDirectP2PQRCodeHelper.renderQRCodeImage(for: plainUri, targetSize: 260)
    }

    var body: some View {
        VStack(spacing: 16) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("P2P 直连组网二维码")
                        .font(.system(size: 17, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text(label.flatMap { $0.isEmpty ? nil : "\($0) · \(networkName)" } ?? networkName)
                        .font(.system(size: 11.5, design: .monospaced))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Button("关闭") { dismiss() }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
            }

            if let qrImage {
                VStack(spacing: 10) {
                    Image(nsImage: qrImage)
                        .interpolation(.none)
                        .resizable()
                        .scaledToFit()
                        .frame(width: 248, height: 248)
                        .padding(14)
                        .background(Color.white)
                        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                        .overlay(
                            RoundedRectangle(cornerRadius: 14, style: .continuous)
                                .strokeBorder(Color.black.opacity(0.08), lineWidth: 1)
                        )
                    Text("其他设备扫码后将自动加入组网并连接「\(hostName)」")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                        .multilineTextAlignment(.center)
                }
            } else {
                Text("无法生成二维码，请先创建或导入组网口令。")
                    .font(.system(size: 12.5))
                    .foregroundStyle(palette.danger)
                    .padding(.vertical, 32)
            }

            HStack(spacing: 8) {
                Text(maskedUri)
                    .font(.system(size: 11.5, design: .monospaced))
                    .foregroundStyle(palette.muted)
                    .lineLimit(1)
                    .textSelection(.disabled)
                    .frame(maxWidth: .infinity, alignment: .leading)

                Button {
                    let safeHost = hostName
                        .replacingOccurrences(of: "/", with: "-")
                        .replacingOccurrences(of: ":", with: "-")
                    let result = MacDirectP2PQRCodeHelper.saveQRCodeImageWithPanel(
                        for: plainUri,
                        suggestedFileName: "RemoteDesk-P2P-\(safeHost).png"
                    )
                    if result.saved {
                        onSaved("已保存 P2P 组网二维码图片。", false)
                    } else if let err = result.error {
                        onSaved(err, true)
                    }
                } label: {
                    Label("保存图片", systemImage: "square.and.arrow.down")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))
                .disabled(plainUri.isEmpty)

                Button {
                    onCopy()
                    copied = true
                } label: {
                    Label(copied ? "已复制" : "复制口令", systemImage: copied ? "checkmark" : "doc.on.doc")
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 6))
            }
            .rdSubtleCard(padding: 10, cornerRadius: 10)

            HStack(spacing: 7) {
                Image(systemName: "exclamationmark.shield.fill")
                    .font(.system(size: 12))
                    .foregroundStyle(palette.warning)
                Text("安全提示：二维码等同本机控制权限，请仅限本人设备使用。")
                    .font(.system(size: 11))
                    .foregroundStyle(palette.muted)
                    .lineLimit(1)
                Spacer(minLength: 0)
            }
            .padding(10)
            .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(palette.warningSoft))
        }
        .padding(20)
        .frame(width: 440)
        .background(palette.card)
    }
}

// MARK: - macOS Self-Hosted Networking Help & AI Agent Prompts Sheet

internal struct MacNetworkHelpSheet: View {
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
