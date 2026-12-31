import SwiftUI
import AppKit
import RemoteDeskCore

public struct MacLiteConsoleTarget: Identifiable, Sendable {
    public let id: String = UUID().uuidString
    public let deviceName: String
    public let deviceKey: String?
    public let targetHost: String
    public let agentPort: Int
    public let agentAuthKey: String
    public let controllerDeviceKey: String
    public let controllerDeviceName: String
    public let peerInfo: AgentPeerInfoDto?
    public let initialMetrics: HardwareMetricsSnapshot?

    public init(
        deviceName: String,
        deviceKey: String?,
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        controllerDeviceKey: String,
        controllerDeviceName: String,
        peerInfo: AgentPeerInfoDto?,
        initialMetrics: HardwareMetricsSnapshot?
    ) {
        self.deviceName = deviceName
        self.deviceKey = deviceKey
        self.targetHost = targetHost
        self.agentPort = agentPort
        self.agentAuthKey = agentAuthKey
        self.controllerDeviceKey = controllerDeviceKey
        self.controllerDeviceName = controllerDeviceName
        self.peerInfo = peerInfo
        self.initialMetrics = initialMetrics
    }
}

public enum MacLiteConsoleTab: String, CaseIterable, Identifiable {
    case dashboard
    case files
    case processes
    case terminal

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .dashboard: return "实时仪表盘"
        case .files: return "文件管理"
        case .processes: return "进程管理"
        case .terminal: return "微型终端"
        }
    }

    public var symbol: String {
        switch self {
        case .dashboard: return "gauge.with.dots.needle.67percent"
        case .files: return "folder"
        case .processes: return "cpu"
        case .terminal: return "terminal"
        }
    }
}

public enum MacProcessSortMode: String, CaseIterable, Identifiable, Sendable {
    case cpu = "CPU"
    case gpu = "GPU"
    case memory = "内存"
    case name = "名称"

    public var id: String { rawValue }

    public var policyOption: ProcessSortOption {
        switch self {
        case .cpu: return .cpu
        case .gpu: return .gpu
        case .memory: return .memory
        case .name: return .name
        }
    }
}

public struct LiteConsoleView: View {
    public let target: MacLiteConsoleTarget
    @Environment(\.dismiss) private var dismiss
    @Environment(\.palette) private var palette

    private let peerClient = AgentPeerClient()

    @State private var selectedTab: MacLiteConsoleTab = .dashboard
    @State private var peerInfo: AgentPeerInfoDto?
    @State private var statusBanner: String?
    @State private var statusBannerIsError: Bool = false

    // Security PIN Gate
    @State private var consoleToken: String?
    @State private var isUnlocked: Bool = false
    @State private var pinInput: String = ""
    @State private var isAuthenticating: Bool = false
    @State private var authError: String?

    // Live Metrics & Thumbnail
    @State private var metrics: HardwareMetricsSnapshot?
    @State private var thumbnailImage: NSImage?
    @State private var thumbnailBlockedReason: String?
    @State private var thumbnailMessage: String?
    @State private var pollTask: Task<Void, Never>?

    // File Manager
    @State private var currentPath: String = ""
    @State private var parentPath: String?
    @State private var fileRoots: [AgentFileLocationDto] = []
    @State private var fileQuickLinks: [AgentFileLocationDto] = []
    @State private var fileEntries: [AgentFileEntryDto] = []
    @State private var isLoadingFiles: Bool = false
    @State private var fileError: String?
    @State private var transferTitle: String?
    @State private var transferProgress: LiteConsoleTransferProgress?
    @State private var transferTask: Task<Void, Never>?

    // Process Manager
    @State private var processes: [AgentProcessInfoDto] = []
    @State private var processSearch: String = ""
    @State private var processSort: MacProcessSortMode = .cpu
    @State private var isLoadingProcesses: Bool = false
    @State private var processError: String?
    @State private var pendingKillProcess: AgentProcessInfoDto?

    // Mini Terminal
    @State private var terminalClient: AgentTerminalWebSocketClient?
    @State private var terminalListenTask: Task<Void, Never>?
    @State private var terminalConnected: Bool = false
    @State private var terminalShellName: String = ""
    @State private var terminalOutput: String = ""
    @State private var terminalCommandInput: String = ""
    @State private var terminalError: String?

    public init(target: MacLiteConsoleTarget) {
        self.target = target
        _peerInfo = State(initialValue: target.peerInfo)
        _metrics = State(initialValue: target.initialMetrics)
        let pinReq = target.peerInfo?.consolePinRequired ?? target.peerInfo?.securityPinRequired ?? false
        _isUnlocked = State(initialValue: !pinReq)
    }

    private var consoleCredentials: AgentConsoleCredentials {
        AgentConsoleCredentials(
            consoleToken: consoleToken,
            controllerDeviceKey: target.controllerDeviceKey
        )
    }

    private var isPinRequired: Bool {
        peerInfo?.consolePinRequired ?? peerInfo?.securityPinRequired ?? false
    }

    private var filesEnabled: Bool {
        peerInfo?.liteConsoleFilesEnabled ?? true
    }

    private var processesEnabled: Bool {
        peerInfo?.liteConsoleProcessesEnabled ?? true
    }

    private var terminalEnabled: Bool {
        peerInfo?.liteConsoleTerminalEnabled ?? false
    }

    private var filteredProcesses: [AgentProcessInfoDto] {
        let q = processSearch.trimmingCharacters(in: .whitespacesAndNewlines)
        let filtered = q.isEmpty
            ? processes
            : processes.filter {
                $0.name.localizedCaseInsensitiveContains(q)
                    || String($0.pid).contains(q)
                    || ($0.userName?.localizedCaseInsensitiveContains(q) == true)
            }
        return LiteConsolePolicy.sortProcesses(filtered, by: processSort.policyOption)
    }

    public var body: some View {
        VStack(spacing: 0) {
            headerBar
            Divider()

            if let msg = statusBanner {
                HStack(spacing: 8) {
                    Image(systemName: statusBannerIsError ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                        .foregroundStyle(statusBannerIsError ? palette.warning : palette.ready)
                    Text(msg)
                        .font(.system(size: 12))
                        .foregroundStyle(palette.ink)
                    Spacer()
                    Button("关闭") { statusBanner = nil }
                        .buttonStyle(.plain)
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 8)
                .background(statusBannerIsError ? palette.warningSoft : palette.readySoft)
            }

            if selectedTab != .dashboard && !isUnlocked {
                pinGateView
            } else {
                tabContent
            }
        }
        .frame(minWidth: 880, minHeight: 600)
        .background(palette.windowSurface)
        .onAppear {
            startLivePolling()
        }
        .onDisappear {
            stopAllBackgroundTasks()
        }
        .onChange(of: selectedTab) { newTab in
            guard isUnlocked else { return }
            if newTab == .files && fileEntries.isEmpty && !isLoadingFiles {
                Task { await loadFiles(path: currentPath.isEmpty ? nil : currentPath) }
            } else if newTab == .processes && processes.isEmpty && !isLoadingProcesses {
                Task { await loadProcesses() }
            }
        }
        .alert(
            "确认终止远程进程",
            isPresented: Binding(
                get: { pendingKillProcess != nil },
                set: { if !$0 { pendingKillProcess = nil } }
            ),
            presenting: pendingKillProcess
        ) { proc in
            Button("温和终止 (SIGTERM)") {
                Task { await performKill(proc, force: false) }
            }
            Button("强制结束 (SIGKILL)", role: .destructive) {
                Task { await performKill(proc, force: true) }
            }
            Button("取消", role: .cancel) {
                pendingKillProcess = nil
            }
        } message: { proc in
            Text("确定要结束「\(proc.name)」(PID \(proc.pid)) 吗？未保存的数据可能会丢失。")
        }
    }

    // MARK: - Header & Tabs

    private var headerBar: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 8) {
                    Text("轻控制台 · \(target.deviceName)")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    RDStatusBadge(target.targetHost, tone: .accent)
                    if isPinRequired {
                        RDStatusBadge(isUnlocked ? "PIN 已解锁" : "需 PIN 验证", tone: isUnlocked ? .ready : .warning)
                    }
                }
                Text("直连 TCP \(target.agentPort) · 实时仪表盘 / 断点续传文件 / 进程 / 微型终端")
                    .font(.system(size: 11))
                    .foregroundStyle(palette.muted)
            }

            Spacer()

            HStack(spacing: 4) {
                ForEach(MacLiteConsoleTab.allCases) { tab in
                    Button {
                        selectedTab = tab
                    } label: {
                        Label(tab.title, systemImage: tab.symbol)
                            .font(.system(size: 12, weight: selectedTab == tab ? .semibold : .regular))
                            .foregroundStyle(selectedTab == tab ? palette.accent : palette.ink)
                            .padding(.horizontal, 10)
                            .padding(.vertical, 6)
                            .background(
                                RoundedRectangle(cornerRadius: 8, style: .continuous)
                                    .fill(selectedTab == tab ? palette.accentSoft : Color.clear)
                            )
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(3)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(palette.surfaceSubtle))

            Button("关闭") {
                stopAllBackgroundTasks()
                dismiss()
            }
            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 6))
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(palette.card)
    }

    // MARK: - PIN Gate

    private var pinGateView: some View {
        VStack(spacing: 14) {
            Spacer()
            Image(systemName: "lock.shield.fill")
                .font(.system(size: 40))
                .foregroundStyle(palette.warning)
            Text("需要独立安全密码解锁轻控制台")
                .font(.system(size: 17, weight: .bold))
                .foregroundStyle(palette.ink)
            Text("目标设备已开启独立安全密码。验证后将签发 30 分钟设备绑定访问令牌，用于访问远程文件、进程与微型终端。")
                .font(.system(size: 12.5))
                .foregroundStyle(palette.muted)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)

            HStack(spacing: 8) {
                SecureField("输入目标主机的独立安全密码", text: $pinInput)
                    .textFieldStyle(RDTextFieldStyle())
                    .frame(width: 260)
                    .onSubmit { Task { await unlockWithPin() } }

                Button {
                    Task { await unlockWithPin() }
                } label: {
                    if isAuthenticating {
                        ProgressView().controlSize(.small).tint(.white)
                    } else {
                        Text("解锁控制台")
                    }
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 16, verticalPadding: 8))
                .disabled(isAuthenticating || pinInput.isEmpty)
            }

            if let authError {
                Text(authError)
                    .font(.system(size: 12))
                    .foregroundStyle(palette.danger)
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .padding(24)
    }

    // MARK: - Tab Content

    @ViewBuilder
    private var tabContent: some View {
        switch selectedTab {
        case .dashboard:
            dashboardTab
        case .files:
            filesTab
        case .processes:
            processesTab
        case .terminal:
            terminalTab
        }
    }

    // MARK: - Dashboard Tab

    private var dashboardTab: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                HStack(spacing: 12) {
                    metricCard(
                        title: "CPU 利用率",
                        value: metrics?.cpuPercent.map { String(format: "%.1f%%", $0) } ?? "--",
                        subtitle: "每 2 秒直连刷新",
                        fraction: (metrics?.cpuPercent ?? 0) / 100.0,
                        tint: palette.accent
                    )
                    metricCard(
                        title: "内存占用",
                        value: metrics?.memoryPercent.map { String(format: "%.1f%%", $0) } ?? "--",
                        subtitle: formatMemorySubtitle(used: metrics?.memoryUsedMb, total: metrics?.memoryTotalMb),
                        fraction: (metrics?.memoryPercent ?? 0) / 100.0,
                        tint: palette.ready
                    )
                    metricCard(
                        title: "GPU 负载",
                        value: metrics?.gpuPercent.map { String(format: "%.1f%%", $0) } ?? (metrics?.gpuTempC.map { String(format: "%.0f°C", $0) } ?? "--"),
                        subtitle: formatGpuSubtitle(metrics),
                        fraction: (metrics?.gpuPercent ?? 0) / 100.0,
                        tint: palette.purple
                    )
                }

                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("防窥门控桌面缩略图")
                                .font(.system(size: 14, weight: .semibold))
                                .foregroundStyle(palette.ink)
                            Text("仅在窗口打开期间每 2 秒直连拉取；当被控端处于防窥模式或锁屏状态时自动拒绝（HTTP 423）。")
                                .font(.system(size: 11.5))
                                .foregroundStyle(palette.muted)
                        }
                        Spacer()
                        Button("立即刷新") {
                            Task { await pollOnce() }
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                    }

                    ZStack {
                        RoundedRectangle(cornerRadius: 12, style: .continuous)
                            .fill(palette.surfaceElevated)
                            .frame(height: 300)

                        if let blocked = thumbnailBlockedReason {
                            VStack(spacing: 8) {
                                Image(systemName: blocked == ThumbnailBlockedReasons.privacyActive ? "eye.slash.fill" : "lock.fill")
                                    .font(.system(size: 32))
                                    .foregroundStyle(palette.warning)
                                Text(thumbnailMessage ?? "被控端已拒绝截取桌面缩略图（\(blocked)）。")
                                    .font(.system(size: 13, weight: .medium))
                                    .foregroundStyle(palette.ink)
                            }
                            .padding(20)
                        } else if let img = thumbnailImage {
                            Image(nsImage: img)
                                .resizable()
                                .aspectRatio(contentMode: .fit)
                                .frame(maxHeight: 290)
                                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                        } else {
                            VStack(spacing: 8) {
                                ProgressView()
                                Text(thumbnailMessage ?? "正在获取实时缩略图…")
                                    .font(.system(size: 12))
                                    .foregroundStyle(palette.muted)
                            }
                        }
                    }
                }
                .rdCard()
            }
            .padding(16)
        }
    }

    @ViewBuilder
    private func metricCard(
        title: String,
        value: String,
        subtitle: String,
        fraction: Double,
        tint: Color
    ) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(palette.muted)
            Text(value)
                .font(.system(size: 24, weight: .bold, design: .rounded))
                .foregroundStyle(palette.ink)
            ProgressView(value: min(max(fraction, 0.0), 1.0))
                .tint(tint)
            Text(subtitle)
                .font(.system(size: 11))
                .foregroundStyle(palette.muted)
                .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .rdCard()
    }

    // MARK: - Files Tab

    private var filesTab: some View {
        VStack(spacing: 0) {
            if !filesEnabled {
                featureDisabledView(title: "远程文件管理未开启", detail: "被控端在「本机被控」中关闭了远程文件管理开关。")
            } else {
                HStack(spacing: 8) {
                    Button {
                        if let parent = parentPath {
                            Task { await loadFiles(path: parent) }
                        }
                    } label: {
                        Image(systemName: "arrow.up")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 5))
                    .disabled(parentPath == nil || isLoadingFiles)

                    Text(currentPath.isEmpty ? "默认主目录" : currentPath)
                        .font(.system(size: 12, design: .monospaced))
                        .foregroundStyle(palette.ink)
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 10)
                        .padding(.vertical, 5)
                        .background(RoundedRectangle(cornerRadius: 6).fill(palette.surfaceElevated))

                    Button {
                        Task { await loadFiles(path: currentPath.isEmpty ? nil : currentPath) }
                    } label: {
                        Label("刷新", systemImage: "arrow.clockwise")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                    .disabled(isLoadingFiles)

                    Button {
                        pickAndUploadLocalFile()
                    } label: {
                        Label("上传文件 (断点续传)", systemImage: "arrow.up.doc")
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 6))
                    .disabled(transferTask != nil)
                }
                .padding(12)
                .background(palette.card)

                if let transferTitle, let prog = transferProgress {
                    HStack(spacing: 10) {
                        ProgressView(value: prog.fraction)
                            .frame(width: 180)
                        Text("\(transferTitle) · \(Int(prog.fraction * 100))% (\(Self.formatBytes(prog.bytesTransferred)) / \(Self.formatBytes(prog.totalBytes)))")
                            .font(.system(size: 11.5, design: .monospaced))
                            .foregroundStyle(palette.ink)
                        Spacer()
                        Button("取消") {
                            transferTask?.cancel()
                            transferTask = nil
                        }
                        .buttonStyle(RDDangerButtonStyle(horizontalPadding: 10, verticalPadding: 4))
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)
                    .background(palette.accentSoft)
                }

                Divider()

                HStack(spacing: 0) {
                    // Quick links & roots sidebar
                    ScrollView {
                        VStack(alignment: .leading, spacing: 6) {
                            if !fileQuickLinks.isEmpty {
                                Text("常用位置")
                                    .font(.system(size: 11, weight: .semibold))
                                    .foregroundStyle(palette.muted)
                                    .padding(.horizontal, 8)
                                ForEach(fileQuickLinks) { loc in
                                    locationButton(loc, icon: "folder.fill")
                                }
                            }
                            if !fileRoots.isEmpty {
                                Text("磁盘 / 卷")
                                    .font(.system(size: 11, weight: .semibold))
                                    .foregroundStyle(palette.muted)
                                    .padding(.horizontal, 8)
                                    .padding(.top, 6)
                                ForEach(fileRoots) { loc in
                                    locationButton(loc, icon: "externaldrive.fill")
                                }
                            }
                        }
                        .padding(10)
                    }
                    .frame(width: 180)
                    .background(palette.rail)

                    Divider()

                    // Directory entries
                    if isLoadingFiles {
                        VStack {
                            Spacer()
                            ProgressView("正在加载远程目录…")
                            Spacer()
                        }
                        .frame(maxWidth: .infinity)
                    } else if let fileError {
                        VStack(spacing: 8) {
                            Spacer()
                            Image(systemName: "exclamationmark.triangle")
                                .font(.system(size: 28))
                                .foregroundStyle(palette.warning)
                            Text(fileError)
                                .font(.system(size: 12.5))
                                .foregroundStyle(palette.muted)
                            Button("重试") {
                                Task { await loadFiles(path: currentPath.isEmpty ? nil : currentPath) }
                            }
                            .buttonStyle(RDQuietButtonStyle())
                            Spacer()
                        }
                        .frame(maxWidth: .infinity)
                    } else {
                        List(fileEntries) { entry in
                            HStack(spacing: 10) {
                                Image(systemName: entry.isDirectory ? "folder.fill" : "doc.text")
                                    .foregroundStyle(entry.isDirectory ? palette.accent : palette.muted)
                                    .frame(width: 18)

                                Text(entry.name)
                                    .font(.system(size: 12.5, weight: entry.isDirectory ? .medium : .regular))
                                    .foregroundStyle(palette.ink)
                                    .lineLimit(1)

                                Spacer()

                                if !entry.isDirectory {
                                    Text(Self.formatBytes(entry.sizeBytes))
                                        .font(.system(size: 11, design: .monospaced))
                                        .foregroundStyle(palette.muted)
                                }

                                if entry.isDirectory {
                                    Button("打开") {
                                        Task { await loadFiles(path: entry.path) }
                                    }
                                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 3))
                                } else {
                                    Button("下载") {
                                        pickAndDownloadRemoteFile(entry)
                                    }
                                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 3))
                                    .disabled(transferTask != nil)
                                }
                            }
                            .contentShape(Rectangle())
                            .onTapGesture(count: 2) {
                                if entry.isDirectory {
                                    Task { await loadFiles(path: entry.path) }
                                }
                            }
                        }
                        .listStyle(.inset)
                    }
                }
            }
        }
    }

    @ViewBuilder
    private func locationButton(_ loc: AgentFileLocationDto, icon: String) -> some View {
        Button {
            Task { await loadFiles(path: loc.path) }
        } label: {
            HStack(spacing: 6) {
                Image(systemName: icon)
                    .font(.system(size: 11))
                    .foregroundStyle(palette.accent)
                Text(loc.name)
                    .font(.system(size: 12))
                    .foregroundStyle(palette.ink)
                    .lineLimit(1)
                Spacer()
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 5)
            .background(
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(currentPath == loc.path ? palette.deviceSelected : Color.clear)
            )
        }
        .buttonStyle(.plain)
    }

    // MARK: - Processes Tab

    private var processesTab: some View {
        VStack(spacing: 0) {
            if !processesEnabled {
                featureDisabledView(title: "远程进程管理未开启", detail: "被控端在「本机被控」中关闭了远程进程管理开关。")
            } else {
                HStack(spacing: 10) {
                    TextField("搜索进程名、PID 或用户…", text: $processSearch)
                        .textFieldStyle(RDTextFieldStyle())
                        .frame(maxWidth: 280)

                    Picker("排序", selection: $processSort) {
                        ForEach(MacProcessSortMode.allCases) { mode in
                            Text(mode.rawValue).tag(mode)
                        }
                    }
                    .pickerStyle(.segmented)
                    .frame(width: 240)
                    .help("按 CPU、GPU、内存或名称排序")

                    Spacer()

                    Text("共 \(filteredProcesses.count) 个进程")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)

                    Button {
                        Task { await loadProcesses() }
                    } label: {
                        Label("刷新", systemImage: "arrow.clockwise")
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                    .disabled(isLoadingProcesses)
                }
                .padding(12)
                .background(palette.card)

                Divider()

                if isLoadingProcesses && processes.isEmpty {
                    VStack {
                        Spacer()
                        ProgressView("正在读取远程进程列表…")
                        Spacer()
                    }
                } else if let processError {
                    VStack(spacing: 8) {
                        Spacer()
                        Text(processError)
                            .font(.system(size: 12.5))
                            .foregroundStyle(palette.warning)
                        Button("重试") { Task { await loadProcesses() } }
                            .buttonStyle(RDQuietButtonStyle())
                        Spacer()
                    }
                } else {
                    List(filteredProcesses) { proc in
                        processRow(proc)
                    }
                    .listStyle(.inset)
                }
            }
        }
    }

    @ViewBuilder
    private func processRow(_ proc: AgentProcessInfoDto) -> some View {
        HStack(spacing: 10) {
            Text("\(proc.pid)")
                .font(.system(size: 11.5, design: .monospaced))
                .foregroundStyle(palette.muted)
                .frame(width: 60, alignment: .leading)

            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(proc.name)
                        .font(.system(size: 12.5, weight: .medium))
                        .foregroundStyle(palette.ink)
                        .lineLimit(1)
                    if proc.isProtected {
                        RDStatusBadge("系统保护", tone: .warning)
                    }
                }
                if let user = proc.userName {
                    Text(user)
                        .font(.system(size: 10.5))
                        .foregroundStyle(palette.muted)
                }
            }

            Spacer()

            Text(String(format: "CPU %.1f%%", proc.cpuPercent))
                .font(.system(size: 11.5, design: .monospaced))
                .foregroundStyle(proc.cpuPercent >= 50 ? palette.warning : palette.ink)
                .frame(width: 85, alignment: .trailing)

            gpuUsageCell(for: proc)

            Text(String(format: "%.1f MB", proc.memoryMb))
                .font(.system(size: 11.5, design: .monospaced))
                .foregroundStyle(palette.muted)
                .frame(width: 85, alignment: .trailing)

            Button("终止") {
                pendingKillProcess = proc
            }
            .buttonStyle(RDDangerButtonStyle(horizontalPadding: 9, verticalPadding: 4))
            .disabled(proc.isProtected)
        }
    }

    @ViewBuilder
    private func gpuUsageCell(for proc: AgentProcessInfoDto) -> some View {
        let gpuText = LiteConsolePolicy.formatProcessGpuUsage(
            gpuPercent: proc.gpuPercent,
            gpuMemoryMb: proc.gpuMemoryMb,
            includePrefix: true
        )
        let isHighGpu = (proc.gpuPercent ?? 0) >= 50.0
        let isActiveGpu = (proc.gpuPercent ?? 0) > 0.0 || (proc.gpuMemoryMb ?? 0) > 0.0
        Group {
            if gpuText != "-" {
                RDStatusBadge(gpuText, tone: isHighGpu ? .warning : (isActiveGpu ? .purple : .neutral))
            } else {
                Text("-")
                    .font(.system(size: 11.5, design: .monospaced))
                    .foregroundStyle(palette.muted)
            }
        }
        .frame(minWidth: 125, alignment: .trailing)
    }

    // MARK: - Mini Terminal Tab

    private var terminalTab: some View {
        VStack(spacing: 0) {
            if !terminalEnabled {
                featureDisabledView(
                    title: "微型交互终端未开启",
                    detail: "出于安全最小权限原则，微型终端默认关闭。请在目标主机 RemoteDesk「本机被控」中手动开启「微型交互终端」开关。"
                )
            } else {
                HStack(spacing: 8) {
                    RDStatusBadge(
                        terminalConnected ? "已连接\(terminalShellName.isEmpty ? "" : " · \(terminalShellName)")" : "未连接",
                        tone: terminalConnected ? .ready : .neutral
                    )

                    if terminalConnected {
                        Button("断开") {
                            disconnectTerminal()
                        }
                        .buttonStyle(RDDangerButtonStyle(horizontalPadding: 10, verticalPadding: 5))
                    } else {
                        Button("连接终端 (WS)") {
                            connectTerminal()
                        }
                        .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 5))
                    }

                    Divider().frame(height: 18)

                    quickCmdButton("nvidia-smi") { sendTerminalCommand("nvidia-smi\r") }
                    quickCmdButton("git status") { sendTerminalCommand("git status\r") }
                    quickCmdButton("df -h") { sendTerminalCommand("df -h\r") }
                    quickCmdButton("Ctrl+C") {
                        Task { await terminalClient?.sendSignal("SIGINT") }
                    }
                    quickCmdButton("清屏") {
                        terminalOutput = ""
                    }

                    Spacer()
                }
                .padding(10)
                .background(palette.card)

                if let terminalError {
                    Text(terminalError)
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.warning)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 6)
                        .background(palette.warningSoft)
                }

                ScrollViewReader { proxy in
                    ScrollView {
                        Text(terminalOutput.isEmpty ? "点击上方「连接终端 (WS)」启动远程 PTY 会话…" : terminalOutput)
                            .font(.system(size: 12, design: .monospaced))
                            .foregroundStyle(Color(hex: 0xE6EDF3))
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .textSelection(.enabled)
                            .padding(12)
                            .id("terminal_bottom")
                    }
                    .background(Color(hex: 0x0D1117))
                    .onChange(of: terminalOutput) { _ in
                        proxy.scrollTo("terminal_bottom", anchor: .bottom)
                    }
                }

                HStack(spacing: 8) {
                    TextField("输入命令后回车发送…", text: $terminalCommandInput)
                        .textFieldStyle(RDTextFieldStyle())
                        .font(.system(size: 12.5, design: .monospaced))
                        .disabled(!terminalConnected)
                        .onSubmit {
                            let cmd = terminalCommandInput
                            terminalCommandInput = ""
                            sendTerminalCommand(cmd + "\r")
                        }
                    Button("发送") {
                        let cmd = terminalCommandInput
                        terminalCommandInput = ""
                        sendTerminalCommand(cmd + "\r")
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))
                    .disabled(!terminalConnected)
                }
                .padding(10)
                .background(palette.card)
            }
        }
    }

    @ViewBuilder
    private func quickCmdButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action)
            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 8, verticalPadding: 4))
            .disabled(!terminalConnected && title != "清屏")
    }

    @ViewBuilder
    private func featureDisabledView(title: String, detail: String) -> some View {
        VStack(spacing: 10) {
            Spacer()
            Image(systemName: "hand.raised.slash.fill")
                .font(.system(size: 36))
                .foregroundStyle(palette.muted)
            Text(title)
                .font(.system(size: 16, weight: .bold))
                .foregroundStyle(palette.ink)
            Text(detail)
                .font(.system(size: 12.5))
                .foregroundStyle(palette.muted)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)
            Spacer()
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    // MARK: - Actions & Networking

    private func startLivePolling() {
        pollTask?.cancel()
        pollTask = Task {
            while !Task.isCancelled {
                await pollOnce()
                try? await Task.sleep(nanoseconds: 2_000_000_000)
            }
        }
    }

    private func pollOnce() async {
        let infoRes = await peerClient.getInfo(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            timeoutOverride: 4.0
        )
        if infoRes.ok, let info = infoRes.info {
            peerInfo = info
            let needsPin = info.consolePinRequired ?? info.securityPinRequired
            if !needsPin {
                isUnlocked = true
            }
        }

        let metricsRes = await peerClient.getMetrics(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            timeoutOverride: 4.0
        )
        if metricsRes.ok, let m = metricsRes.metrics {
            metrics = m
        }

        if selectedTab == .dashboard {
            let thumbRes = await peerClient.getThumbnail(
                targetHost: target.targetHost,
                agentPort: target.agentPort,
                agentAuthKey: target.agentAuthKey,
                maxWidth: 480,
                quality: 65,
                timeoutOverride: 5.0
            )
            if thumbRes.ok, let bytes = thumbRes.jpegBytes, let img = NSImage(data: bytes) {
                thumbnailImage = img
                thumbnailBlockedReason = nil
                thumbnailMessage = nil
            } else if let blocked = thumbRes.blockedReason {
                thumbnailImage = nil
                thumbnailBlockedReason = blocked
                thumbnailMessage = thumbRes.message
            } else {
                thumbnailBlockedReason = nil
                thumbnailMessage = thumbRes.message
            }
        }
    }

    private func unlockWithPin() async {
        isAuthenticating = true
        authError = nil
        defer { isAuthenticating = false }

        let res = await peerClient.authenticateConsole(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            securityPin: pinInput,
            controllerDeviceKey: target.controllerDeviceKey,
            controllerDeviceName: target.controllerDeviceName
        )
        if res.ok {
            consoleToken = res.token
            isUnlocked = true
            pinInput = ""
            showStatus("轻控制台安全验证已通过。", isError: false)
            if selectedTab == .files {
                await loadFiles(path: currentPath.isEmpty ? nil : currentPath)
            } else if selectedTab == .processes {
                await loadProcesses()
            }
        } else {
            authError = res.message ?? "安全密码验证失败。"
        }
    }

    private func handleTokenExpiryIfNeeded(_ errorCode: String?) {
        if errorCode == LiteConsoleErrorCodes.consolePinRequired
            || errorCode == LiteConsoleErrorCodes.consoleTokenInvalid {
            consoleToken = nil
            isUnlocked = false
            authError = "轻控制台令牌已失效，请重新验证安全密码。"
        }
    }

    private func loadFiles(path: String?) async {
        isLoadingFiles = true
        fileError = nil
        defer { isLoadingFiles = false }

        let res = await peerClient.listFiles(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            path: path,
            credentials: consoleCredentials
        )
        if res.ok {
            currentPath = res.currentPath ?? ""
            parentPath = res.parentPath
            fileRoots = res.roots ?? []
            fileQuickLinks = res.quickLinks ?? []
            fileEntries = res.entries ?? []
        } else {
            handleTokenExpiryIfNeeded(res.errorCode ?? res.error)
            fileError = res.message ?? "读取远程目录失败。"
        }
    }

    private func pickAndUploadLocalFile() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let fileURL = panel.url else { return }

        let destDir = currentPath.isEmpty ? nil : currentPath
        transferTitle = "上传 \(fileURL.lastPathComponent)"
        transferProgress = LiteConsoleTransferProgress(bytesTransferred: 0, totalBytes: 1)

        transferTask = Task {
            let res = await peerClient.uploadFileChunked(
                targetHost: target.targetHost,
                agentPort: target.agentPort,
                agentAuthKey: target.agentAuthKey,
                localFileURL: fileURL,
                destinationDir: destDir,
                credentials: consoleCredentials
            ) { prog in
                Task { @MainActor in
                    transferProgress = prog
                }
            }
            transferTask = nil
            transferTitle = nil
            transferProgress = nil
            if res.ok {
                showStatus("已上传至 \(res.savedPath ?? res.fileName ?? fileURL.lastPathComponent)", isError: false)
                await loadFiles(path: currentPath.isEmpty ? nil : currentPath)
            } else {
                handleTokenExpiryIfNeeded(res.errorCode ?? res.error)
                showStatus(res.message ?? "上传失败。", isError: true)
            }
        }
    }

    private func pickAndDownloadRemoteFile(_ entry: AgentFileEntryDto) {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = entry.name
        guard panel.runModal() == .OK, let destURL = panel.url else { return }

        transferTitle = "下载 \(entry.name)"
        transferProgress = LiteConsoleTransferProgress(bytesTransferred: 0, totalBytes: max(1, entry.sizeBytes))

        transferTask = Task {
            let res = await peerClient.downloadFile(
                targetHost: target.targetHost,
                agentPort: target.agentPort,
                agentAuthKey: target.agentAuthKey,
                remotePath: entry.path,
                destinationURL: destURL,
                credentials: consoleCredentials
            ) { prog in
                Task { @MainActor in
                    transferProgress = prog
                }
            }
            transferTask = nil
            transferTitle = nil
            transferProgress = nil
            if res.ok {
                showStatus("已下载到 \(destURL.path)", isError: false)
            } else {
                handleTokenExpiryIfNeeded(res.errorCode)
                showStatus(res.message ?? "下载失败。", isError: true)
            }
        }
    }

    private func loadProcesses() async {
        isLoadingProcesses = true
        processError = nil
        defer { isLoadingProcesses = false }

        let res = await peerClient.listProcesses(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            credentials: consoleCredentials
        )
        if res.ok {
            processes = res.processes ?? []
        } else {
            handleTokenExpiryIfNeeded(res.errorCode ?? res.error)
            processError = res.message ?? "获取进程列表失败。"
        }
    }

    private func performKill(_ proc: AgentProcessInfoDto, force: Bool) async {
        pendingKillProcess = nil
        let res = await peerClient.killProcess(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            pid: proc.pid,
            force: force,
            credentials: consoleCredentials
        )
        if res.ok {
            showStatus(res.message ?? "已终止进程 \(proc.name)。", isError: false)
            await loadProcesses()
        } else {
            handleTokenExpiryIfNeeded(res.errorCode ?? res.error)
            showStatus(res.message ?? "终止进程失败。", isError: true)
        }
    }

    private func connectTerminal() {
        disconnectTerminal()
        terminalError = nil
        do {
            let client = try peerClient.openTerminalWebSocket(
                targetHost: target.targetHost,
                agentPort: target.agentPort,
                agentAuthKey: target.agentAuthKey,
                cols: 120,
                rows: 32,
                credentials: consoleCredentials
            )
            terminalClient = client
            client.connect()
            terminalConnected = true

            terminalListenTask = Task {
                for await msg in client.messages {
                    switch msg.type {
                    case TerminalMessageTypes.ready:
                        terminalShellName = msg.shell ?? "shell"
                    case TerminalMessageTypes.output:
                        if let chunk = msg.data {
                            terminalOutput.append(chunk)
                            if terminalOutput.count > 120_000 {
                                terminalOutput = String(terminalOutput.suffix(80_000))
                            }
                        }
                    case TerminalMessageTypes.exit:
                        terminalOutput.append("\n[进程已退出，退出码 \(msg.exitCode ?? 0)]\n")
                        terminalConnected = false
                    case TerminalMessageTypes.error:
                        terminalError = msg.message ?? "终端连接出错。"
                        terminalConnected = false
                    default:
                        break
                    }
                }
                terminalConnected = false
            }
        } catch {
            terminalError = error.localizedDescription
        }
    }

    private func sendTerminalCommand(_ text: String) {
        guard let client = terminalClient else { return }
        Task {
            await client.sendInput(text)
        }
    }

    private func disconnectTerminal() {
        terminalListenTask?.cancel()
        terminalListenTask = nil
        terminalClient?.close()
        terminalClient = nil
        terminalConnected = false
    }

    private func stopAllBackgroundTasks() {
        pollTask?.cancel()
        pollTask = nil
        transferTask?.cancel()
        transferTask = nil
        disconnectTerminal()
    }

    private func showStatus(_ message: String, isError: Bool) {
        statusBanner = message
        statusBannerIsError = isError
    }

    private func formatMemorySubtitle(used: Int64?, total: Int64?) -> String {
        guard let used, let total, total > 0 else { return "物理内存用量" }
        return String(format: "%.1f / %.1f GB", Double(used) / 1024.0, Double(total) / 1024.0)
    }

    private func formatGpuSubtitle(_ m: HardwareMetricsSnapshot?) -> String {
        var parts: [String] = []
        if let name = m?.gpuName, !name.isEmpty {
            parts.append(name)
        }
        if let temp = m?.gpuTempC {
            parts.append(String(format: "%.0f°C", temp))
        }
        if let used = m?.gpuMemoryUsedMb, let total = m?.gpuMemoryTotalMb, total > 0 {
            parts.append("\(used)/\(total) MB")
        }
        return parts.isEmpty ? "显卡状态" : parts.joined(separator: " · ")
    }

    private static func formatBytes(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: max(0, bytes), countStyle: .file)
    }
}
