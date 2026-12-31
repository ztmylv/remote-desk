import SwiftUI
import UIKit
import Photos
import PhotosUI
import UniformTypeIdentifiers
import RemoteDeskCore

public enum IOSLiteConsoleTab: String, CaseIterable, Identifiable, Sendable {
    case dashboard
    case files
    case processes
    case terminal

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .dashboard: return "仪表盘"
        case .files: return "文件"
        case .processes: return "进程"
        case .terminal: return "终端"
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

public enum IOSProcessSortMode: String, CaseIterable, Identifiable, Sendable {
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

private struct PickedMediaFile: Transferable, Sendable {
    let url: URL

    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(importedContentType: .item) { received in
            let fm = FileManager.default
            let dir = fm.temporaryDirectory
                .appendingPathComponent("RemoteDesk-PickedMedia", isDirectory: true)
                .appendingPathComponent(UUID().uuidString, isDirectory: true)
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
            let name = received.file.lastPathComponent.isEmpty ? "media.bin" : received.file.lastPathComponent
            let dest = dir.appendingPathComponent(name)
            try fm.copyItem(at: received.file, to: dest)
            return PickedMediaFile(url: dest)
        }
    }
}

private struct IOSActivityShareSheet: UIViewControllerRepresentable {
    let items: [Any]

    func makeUIViewController(context: Context) -> UIActivityViewController {
        UIActivityViewController(activityItems: items, applicationActivities: nil)
    }

    func updateUIViewController(_ uiViewController: UIActivityViewController, context: Context) {}
}

private struct IdentifiableShareURL: Identifiable {
    let id = UUID()
    let url: URL
}

public struct LiteConsoleSheetView: View {
    public let target: IOSLiteConsoleTarget

    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.palette) private var palette
    @Environment(\.layoutMetrics) private var metrics

    private let peerClient = AgentPeerClient()

    @State private var selectedTab: IOSLiteConsoleTab = .dashboard
    @State private var peerInfo: AgentPeerInfoDto?
    @State private var bannerText: String?
    @State private var bannerIsError: Bool = false

    // Security PIN Gate
    @State private var consoleToken: String?
    @State private var isUnlocked: Bool = false
    @State private var pinInput: String = ""
    @State private var isAuthenticating: Bool = false
    @State private var authError: String?

    // Live Metrics & Thumbnail (pauses when scenePhase != .active or dismissed)
    @State private var metricsSnapshot: HardwareMetricsSnapshot?
    @State private var thumbnailImage: UIImage?
    @State private var thumbnailBlockedReason: String?
    @State private var thumbnailMessage: String?
    @State private var pollTask: Task<Void, Never>?

    // Bidirectional File Manager
    @State private var currentPath: String = ""
    @State private var parentPath: String?
    @State private var fileRoots: [AgentFileLocationDto] = []
    @State private var fileQuickLinks: [AgentFileLocationDto] = []
    @State private var fileEntries: [AgentFileEntryDto] = []
    @State private var isLoadingFiles: Bool = false
    @State private var fileError: String?
    @State private var isPresentingFileImporter: Bool = false
    @State private var selectedPhotoItem: PhotosPickerItem?
    @State private var transferTitle: String?
    @State private var transferProgress: LiteConsoleTransferProgress?
    @State private var transferTask: Task<Void, Never>?
    @State private var shareDownloadedFile: IdentifiableShareURL?

    // Process Manager
    @State private var processes: [AgentProcessInfoDto] = []
    @State private var processSearch: String = ""
    @State private var processSort: IOSProcessSortMode = .cpu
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

    public init(target: IOSLiteConsoleTarget) {
        self.target = target
        _peerInfo = State(initialValue: target.peerInfo)
        _metricsSnapshot = State(initialValue: target.initialMetrics)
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
        NavigationStack {
            VStack(spacing: 0) {
                Picker("模块", selection: $selectedTab) {
                    ForEach(IOSLiteConsoleTab.allCases) { tab in
                        Text(tab.title).tag(tab)
                    }
                }
                .pickerStyle(.segmented)
                .padding(.horizontal, 16)
                .padding(.vertical, 10)
                .background(palette.groupedBackground)

                if let bannerText {
                    HStack(spacing: 8) {
                        Image(systemName: bannerIsError ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                            .foregroundStyle(bannerIsError ? palette.warning : palette.ready)
                        Text(bannerText)
                            .font(.caption)
                            .foregroundStyle(palette.ink)
                        Spacer()
                        Button {
                            self.bannerText = nil
                        } label: {
                            Image(systemName: "xmark")
                                .font(.caption2.weight(.bold))
                                .foregroundStyle(palette.muted)
                        }
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)
                    .background(bannerIsError ? palette.warningSoft : palette.readySoft)
                }

                if selectedTab != .dashboard && !isUnlocked {
                    pinGateView
                } else {
                    tabContent
                }
            }
            .background(palette.groupedBackground.ignoresSafeArea())
            .navigationTitle(target.deviceName)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    RDStatusBadge(target.linkHint, tone: .accent)
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button("完成") {
                        stopAllTasks()
                        dismiss()
                    }
                }
            }
        }
        .onAppear {
            if scenePhase == .active {
                startPolling()
            }
        }
        .onDisappear {
            stopAllTasks()
        }
        .onChange(of: scenePhase) { phase in
            if phase == .active {
                startPolling()
            } else {
                stopPolling()
            }
        }
        .onChange(of: selectedTab) { newTab in
            guard isUnlocked else { return }
            if newTab == .files && fileEntries.isEmpty && !isLoadingFiles {
                Task { await loadFiles(path: currentPath.isEmpty ? nil : currentPath) }
            } else if newTab == .processes && processes.isEmpty && !isLoadingProcesses {
                Task { await loadProcesses() }
            }
        }
        .onChange(of: selectedPhotoItem) { newItem in
            guard let newItem else { return }
            selectedPhotoItem = nil
            Task { await handlePickedPhotoItem(newItem) }
        }
        .fileImporter(
            isPresented: $isPresentingFileImporter,
            allowedContentTypes: [.item],
            allowsMultipleSelection: false
        ) { result in
            switch result {
            case .success(let urls):
                if let first = urls.first {
                    Task { await handleImportedDocument(first) }
                }
            case .failure(let err):
                showBanner("选择文件失败：\(err.localizedDescription)", isError: true)
            }
        }
        .sheet(item: $shareDownloadedFile) { item in
            IOSActivityShareSheet(items: [item.url])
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
            Text("确定要结束「\(proc.name)」(PID \(proc.pid)) 吗？")
        }
    }

    // MARK: - PIN Gate

    private var pinGateView: some View {
        ScrollView {
            VStack(spacing: 16) {
                Image(systemName: "lock.shield.fill")
                    .font(.system(size: 42))
                    .foregroundStyle(palette.warning)
                    .padding(.top, 36)

                Text("输入独立安全密码解锁轻控制台")
                    .font(.headline)
                    .foregroundStyle(palette.ink)

                Text("目标主机启用了安全密码。解锁后将签发 30 分钟设备绑定令牌，用于文件管理、进程管理和微型终端。")
                    .font(.footnote)
                    .foregroundStyle(palette.muted)
                    .multilineTextAlignment(.center)

                SecureField("输入目标主机独立安全密码", text: $pinInput)
                    .textFieldStyle(.roundedBorder)
                    .submitLabel(.done)
                    .onSubmit { Task { await unlockWithPin() } }

                if let authError {
                    Text(authError)
                        .font(.caption)
                        .foregroundStyle(palette.danger)
                }

                Button {
                    Task { await unlockWithPin() }
                } label: {
                    HStack {
                        if isAuthenticating {
                            ProgressView().tint(.white)
                        }
                        Text("验证并解锁")
                            .fontWeight(.semibold)
                    }
                    .frame(maxWidth: .infinity)
                }
                .rdGlassProminentButton(tint: palette.accent)
                .disabled(isAuthenticating || pinInput.isEmpty)
            }
            .padding(24)
            .rdContentCard(padding: 20)
            .padding(16)
        }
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
                LazyVGrid(
                    columns: [GridItem(.flexible(), spacing: 10), GridItem(.flexible(), spacing: 10)],
                    spacing: 10
                ) {
                    metricTile(
                        title: "CPU",
                        value: metricsSnapshot?.cpuPercent.map { String(format: "%.1f%%", $0) } ?? "--",
                        detail: "2 秒直连刷新",
                        fraction: (metricsSnapshot?.cpuPercent ?? 0) / 100.0,
                        tint: palette.accent
                    )
                    metricTile(
                        title: "内存",
                        value: metricsSnapshot?.memoryPercent.map { String(format: "%.1f%%", $0) } ?? "--",
                        detail: formatMemoryText(used: metricsSnapshot?.memoryUsedMb, total: metricsSnapshot?.memoryTotalMb),
                        fraction: (metricsSnapshot?.memoryPercent ?? 0) / 100.0,
                        tint: palette.ready
                    )
                    metricTile(
                        title: "GPU",
                        value: metricsSnapshot?.gpuPercent.map { String(format: "%.1f%%", $0) }
                            ?? metricsSnapshot?.gpuTempC.map { String(format: "%.0f°C", $0) }
                            ?? "--",
                        detail: formatGpuText(metricsSnapshot),
                        fraction: (metricsSnapshot?.gpuPercent ?? 0) / 100.0,
                        tint: palette.purple
                    )
                    VStack(alignment: .leading, spacing: 8) {
                        Text("快捷工具")
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(palette.muted)
                        Button {
                            Task { await sendClipboardTextToHost() }
                        } label: {
                            Label("发送剪贴板", systemImage: "doc.on.clipboard")
                                .font(.caption.weight(.semibold))
                                .frame(maxWidth: .infinity)
                        }
                        .rdGlassButton()
                        .controlSize(.small)
                        Text("一键推送本机文本到电脑")
                            .font(.caption2)
                            .foregroundStyle(palette.muted)
                            .lineLimit(1)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .rdContentCard(padding: 12)
                }

                // Privacy-gated live thumbnail
                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("防窥门控桌面预览")
                                .font(.subheadline.weight(.semibold))
                                .foregroundStyle(palette.ink)
                            Text("前台展示时每 2 秒刷新；退后台、防窥或锁屏自动停止/拒绝")
                                .font(.caption2)
                                .foregroundStyle(palette.muted)
                        }
                        Spacer()
                        Button {
                            Task { await pollOnce() }
                        } label: {
                            Image(systemName: "arrow.clockwise")
                        }
                        .rdGlassButton()
                        .controlSize(.small)
                    }

                    ZStack {
                        RoundedRectangle(cornerRadius: 12, style: .continuous)
                            .fill(palette.elevatedBackground)
                            .frame(height: 210)

                        if let blocked = thumbnailBlockedReason {
                            VStack(spacing: 8) {
                                Image(systemName: blocked == ThumbnailBlockedReasons.privacyActive ? "eye.slash.fill" : "lock.fill")
                                    .font(.title)
                                    .foregroundStyle(palette.warning)
                                Text(thumbnailMessage ?? "被控端当前拒绝提供桌面缩略图。")
                                    .font(.caption)
                                    .foregroundStyle(palette.ink)
                                    .multilineTextAlignment(.center)
                                    .padding(.horizontal, 16)
                            }
                        } else if let img = thumbnailImage {
                            Image(uiImage: img)
                                .resizable()
                                .aspectRatio(contentMode: .fit)
                                .frame(maxHeight: 204)
                                .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
                        } else {
                            VStack(spacing: 8) {
                                ProgressView()
                                Text(thumbnailMessage ?? "正在获取实时缩略图…")
                                    .font(.caption)
                                    .foregroundStyle(palette.muted)
                            }
                        }
                    }
                }
                .rdContentCard(padding: 14)
            }
            .padding(16)
        }
    }

    @ViewBuilder
    private func metricTile(
        title: String,
        value: String,
        detail: String,
        fraction: Double,
        tint: Color
    ) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title)
                .font(.caption.weight(.semibold))
                .foregroundStyle(palette.muted)
            Text(value)
                .font(.title2.weight(.bold).monospacedDigit())
                .foregroundStyle(palette.ink)
            ProgressView(value: min(max(fraction, 0.0), 1.0))
                .tint(tint)
            Text(detail)
                .font(.caption2)
                .foregroundStyle(palette.muted)
                .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .rdContentCard(padding: 12)
    }

    // MARK: - Files Tab

    private var filesTab: some View {
        VStack(spacing: 0) {
            if !filesEnabled {
                featureDisabledCard(title: "远程文件管理未开启", detail: "被控端关闭了远程文件管理开关。")
            } else {
                // Action toolbar: PhotosPicker + FileImporter + Up + Refresh
                RDGlassContainer(spacing: 8) {
                    HStack(spacing: 8) {
                        Button {
                            if let parent = parentPath {
                                Task { await loadFiles(path: parent) }
                            }
                        } label: {
                            Image(systemName: "arrow.up")
                        }
                        .rdGlassButton()
                        .disabled(parentPath == nil || isLoadingFiles)

                        PhotosPicker(
                            selection: $selectedPhotoItem,
                            matching: .any(of: [.images, .videos]),
                            photoLibrary: .shared()
                        ) {
                            Label("传相册原图", systemImage: "photo.on.rectangle")
                                .font(.caption.weight(.semibold))
                        }
                        .rdGlassProminentButton(tint: palette.accent)
                        .disabled(transferTask != nil)

                        Button {
                            isPresentingFileImporter = true
                        } label: {
                            Label("传文件", systemImage: "doc.badge.plus")
                                .font(.caption.weight(.semibold))
                        }
                        .rdGlassButton()
                        .disabled(transferTask != nil)

                        Spacer()

                        Button {
                            Task { await loadFiles(path: currentPath.isEmpty ? nil : currentPath) }
                        } label: {
                            Image(systemName: "arrow.clockwise")
                        }
                        .rdGlassButton()
                        .disabled(isLoadingFiles)
                    }
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 8)

                // Quick locations chips
                if !fileQuickLinks.isEmpty || !fileRoots.isEmpty {
                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 6) {
                            ForEach(fileQuickLinks + fileRoots) { loc in
                                Button {
                                    Task { await loadFiles(path: loc.path) }
                                } label: {
                                    Text(loc.name)
                                        .font(.caption.weight(.medium))
                                        .padding(.horizontal, 10)
                                        .padding(.vertical, 5)
                                        .background(
                                            Capsule().fill(currentPath == loc.path ? palette.accentSoft : palette.cardBackground)
                                        )
                                        .foregroundStyle(currentPath == loc.path ? palette.accent : palette.ink)
                                }
                            }
                        }
                        .padding(.horizontal, 16)
                        .padding(.bottom, 6)
                    }
                }

                // Current path bar
                Text(currentPath.isEmpty ? "默认主目录" : currentPath)
                    .font(.caption2.monospaced())
                    .foregroundStyle(palette.muted)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 16)
                    .padding(.bottom, 6)

                if let transferTitle, let prog = transferProgress {
                    VStack(alignment: .leading, spacing: 6) {
                        HStack {
                            Text("\(transferTitle) · \(Int(prog.fraction * 100))%")
                                .font(.caption.weight(.semibold))
                                .foregroundStyle(palette.ink)
                                .lineLimit(1)
                            Spacer()
                            Button("取消") {
                                transferTask?.cancel()
                                transferTask = nil
                            }
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(palette.danger)
                        }
                        ProgressView(value: prog.fraction)
                            .tint(palette.accent)
                        Text("\(Self.formatBytes(prog.bytesTransferred)) / \(Self.formatBytes(prog.totalBytes))")
                            .font(.caption2.monospaced())
                            .foregroundStyle(palette.muted)
                    }
                    .padding(12)
                    .background(palette.accentSoft)
                    .padding(.horizontal, 16)
                    .padding(.bottom, 8)
                }

                if isLoadingFiles && fileEntries.isEmpty {
                    Spacer()
                    ProgressView("正在加载目录…")
                    Spacer()
                } else if let fileError {
                    Spacer()
                    VStack(spacing: 10) {
                        Text(fileError)
                            .font(.footnote)
                            .foregroundStyle(palette.warning)
                            .multilineTextAlignment(.center)
                        Button("重试") {
                            Task { await loadFiles(path: currentPath.isEmpty ? nil : currentPath) }
                        }
                        .rdGlassButton()
                    }
                    .padding(20)
                    Spacer()
                } else {
                    List(fileEntries) { entry in
                        HStack(spacing: 12) {
                            Image(systemName: entry.isDirectory ? "folder.fill" : "doc.text.fill")
                                .foregroundStyle(entry.isDirectory ? palette.accent : palette.muted)
                                .frame(width: 22)

                            VStack(alignment: .leading, spacing: 2) {
                                Text(entry.name)
                                    .font(.subheadline.weight(entry.isDirectory ? .semibold : .regular))
                                    .foregroundStyle(palette.ink)
                                    .lineLimit(1)
                                if !entry.isDirectory {
                                    Text(Self.formatBytes(entry.sizeBytes))
                                        .font(.caption2.monospaced())
                                        .foregroundStyle(palette.muted)
                                }
                            }

                            Spacer()

                            if entry.isDirectory {
                                Image(systemName: "chevron.right")
                                    .font(.caption)
                                    .foregroundStyle(palette.muted)
                            } else {
                                Button {
                                    downloadRemoteFile(entry)
                                } label: {
                                    Image(systemName: "arrow.down.circle")
                                        .font(.title3)
                                        .foregroundStyle(palette.accent)
                                }
                                .buttonStyle(.plain)
                                .disabled(transferTask != nil)
                            }
                        }
                        .contentShape(Rectangle())
                        .onTapGesture {
                            if entry.isDirectory {
                                Task { await loadFiles(path: entry.path) }
                            }
                        }
                    }
                    .listStyle(.insetGrouped)
                }
            }
        }
    }

    // MARK: - Processes Tab

    private var processesTab: some View {
        VStack(spacing: 0) {
            if !processesEnabled {
                featureDisabledCard(title: "远程进程管理未开启", detail: "被控端关闭了远程进程管理开关。")
            } else {
                VStack(spacing: 8) {
                    HStack(spacing: 8) {
                        TextField("搜索进程名或 PID…", text: $processSearch)
                            .textFieldStyle(.roundedBorder)
                            .autocorrectionDisabled()
                            .textInputAutocapitalization(.never)
                        Button {
                            Task { await loadProcesses() }
                        } label: {
                            Image(systemName: "arrow.clockwise")
                        }
                        .rdGlassButton()
                        .disabled(isLoadingProcesses)
                    }

                    Picker("排序", selection: $processSort) {
                        ForEach(IOSProcessSortMode.allCases) { mode in
                            Text(mode.rawValue).tag(mode)
                        }
                    }
                    .pickerStyle(.segmented)
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 8)

                if isLoadingProcesses && processes.isEmpty {
                    Spacer()
                    ProgressView("正在加载进程列表…")
                    Spacer()
                } else if let processError {
                    Spacer()
                    VStack(spacing: 10) {
                        Text(processError)
                            .font(.footnote)
                            .foregroundStyle(palette.warning)
                        Button("重试") { Task { await loadProcesses() } }
                            .rdGlassButton()
                    }
                    Spacer()
                } else {
                    List(filteredProcesses) { proc in
                        processRow(proc)
                    }
                    .listStyle(.insetGrouped)
                }
            }
        }
    }

    @ViewBuilder
    private func processRow(_ proc: AgentProcessInfoDto) -> some View {
        let gpuText = LiteConsolePolicy.formatProcessGpuUsage(
            gpuPercent: proc.gpuPercent,
            gpuMemoryMb: proc.gpuMemoryMb,
            includePrefix: true
        )
        let hasGpuData = gpuText != "-"
        let isHighGpu = (proc.gpuPercent ?? 0) >= 50.0
        let isActiveGpu = (proc.gpuPercent ?? 0) > 0.0 || (proc.gpuMemoryMb ?? 0) > 0.0
        let metricsSubtitle = hasGpuData
            ? "PID \(proc.pid) · CPU \(String(format: "%.1f%%", proc.cpuPercent)) · \(String(format: "%.1f MB", proc.memoryMb))"
            : "PID \(proc.pid) · CPU \(String(format: "%.1f%%", proc.cpuPercent)) · \(String(format: "%.1f MB", proc.memoryMb)) · GPU -"

        HStack(spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 6) {
                    Text(proc.name)
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(palette.ink)
                        .lineLimit(1)
                    if proc.isProtected {
                        RDStatusBadge("保护", tone: .warning)
                    }
                }
                Text(metricsSubtitle)
                    .font(.caption2.monospaced())
                    .foregroundStyle(palette.muted)
                    .lineLimit(1)
                if hasGpuData {
                    RDStatusBadge(
                        gpuText,
                        tone: isHighGpu ? .warning : (isActiveGpu ? .purple : .neutral)
                    )
                }
            }

            Spacer()

            Button("终止") {
                pendingKillProcess = proc
            }
            .font(.caption.weight(.semibold))
            .foregroundStyle(proc.isProtected ? palette.muted : palette.danger)
            .disabled(proc.isProtected)
        }
    }

    // MARK: - Mini Terminal Tab

    private var terminalTab: some View {
        VStack(spacing: 0) {
            if !terminalEnabled {
                featureDisabledCard(
                    title: "微型交互终端未开启",
                    detail: "微型终端默认关闭。请在被控电脑 RemoteDesk「本机被控」中开启「微型交互终端」开关。"
                )
            } else {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        if terminalConnected {
                            Button("断开") {
                                disconnectTerminal()
                            }
                            .rdGlassButton(tint: palette.danger)
                            .controlSize(.small)
                        } else {
                            Button("连接终端") {
                                connectTerminal()
                            }
                            .rdGlassProminentButton(tint: palette.accent)
                            .controlSize(.small)
                        }

                        quickChip("nvidia-smi") { sendTerminalCommand("nvidia-smi\r") }
                        quickChip("git status") { sendTerminalCommand("git status\r") }
                        quickChip("df -h") { sendTerminalCommand("df -h\r") }
                        quickChip("Ctrl+C") {
                            Task { await terminalClient?.sendSignal("SIGINT") }
                        }
                        quickChip("清屏") {
                            terminalOutput = ""
                        }
                    }
                    .padding(.horizontal, 16)
                    .padding(.vertical, 8)
                }

                if let terminalError {
                    Text(terminalError)
                        .font(.caption)
                        .foregroundStyle(palette.warning)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 16)
                        .padding(.vertical, 6)
                        .background(palette.warningSoft)
                }

                ScrollViewReader { proxy in
                    ScrollView {
                        Text(terminalOutput.isEmpty ? "点击「连接终端」通过 TCP 47999 WebSocket 打开远程 Shell…" : terminalOutput)
                            .font(.system(size: 12, design: .monospaced))
                            .foregroundStyle(Color(hex: 0xE6EDF3))
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .textSelection(.enabled)
                            .padding(12)
                            .id("ios_term_bottom")
                    }
                    .background(Color(hex: 0x0D1117))
                    .onChange(of: terminalOutput) { _ in
                        proxy.scrollTo("ios_term_bottom", anchor: .bottom)
                    }
                }

                HStack(spacing: 8) {
                    TextField("输入终端命令…", text: $terminalCommandInput)
                        .textFieldStyle(.roundedBorder)
                        .font(.system(size: 13, design: .monospaced))
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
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
                    .rdGlassProminentButton(tint: palette.accent)
                    .controlSize(.small)
                    .disabled(!terminalConnected)
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 10)
                .background(palette.cardBackground)
            }
        }
    }

    @ViewBuilder
    private func quickChip(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action)
            .font(.caption.monospaced())
            .rdGlassButton()
            .controlSize(.small)
            .disabled(!terminalConnected && title != "清屏")
    }

    @ViewBuilder
    private func featureDisabledCard(title: String, detail: String) -> some View {
        VStack(spacing: 12) {
            Spacer()
            Image(systemName: "hand.raised.slash.fill")
                .font(.largeTitle)
                .foregroundStyle(palette.muted)
            Text(title)
                .font(.headline)
                .foregroundStyle(palette.ink)
            Text(detail)
                .font(.footnote)
                .foregroundStyle(palette.muted)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 24)
            Spacer()
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    // MARK: - Networking & Lifecycle

    private func startPolling() {
        guard pollTask == nil else { return }
        pollTask = Task {
            while !Task.isCancelled {
                await pollOnce()
                try? await Task.sleep(nanoseconds: 2_000_000_000)
            }
        }
    }

    private func stopPolling() {
        pollTask?.cancel()
        pollTask = nil
    }

    private func stopAllTasks() {
        stopPolling()
        transferTask?.cancel()
        transferTask = nil
        disconnectTerminal()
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
            metricsSnapshot = m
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
            if thumbRes.ok, let bytes = thumbRes.jpegBytes, let img = UIImage(data: bytes) {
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
            showBanner("已解锁轻控制台。", isError: false)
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

    private func sendClipboardTextToHost() async {
        guard let text = UIPasteboard.general.string, !text.isEmpty else {
            showBanner("iOS 剪贴板当前没有可发送的文本。", isError: true)
            return
        }
        let res = await peerClient.setClipboard(
            targetHost: target.targetHost,
            agentPort: target.agentPort,
            agentAuthKey: target.agentAuthKey,
            payload: AgentClipboardSetRequestDto(kind: "text", text: text)
        )
        showBanner(res.message ?? (res.ok ? "已推送剪贴板文本。" : "推送剪贴板失败。"), isError: !res.ok)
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

    private func handlePickedPhotoItem(_ item: PhotosPickerItem) async {
        do {
            guard let picked = try await item.loadTransferable(type: PickedMediaFile.self) else {
                showBanner("未能读取所选相册原文件。", isError: true)
                return
            }
            startChunkedUpload(localURL: picked.url, deleteAfter: true)
        } catch {
            showBanner("读取相册项目失败：\(error.localizedDescription)", isError: true)
        }
    }

    private func handleImportedDocument(_ url: URL) async {
        let accessed = url.startAccessingSecurityScopedResource()
        defer {
            if accessed { url.stopAccessingSecurityScopedResource() }
        }
        do {
            let fm = FileManager.default
            let dir = fm.temporaryDirectory
                .appendingPathComponent("RemoteDesk-ImportUpload", isDirectory: true)
                .appendingPathComponent(UUID().uuidString, isDirectory: true)
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
            let staged = dir.appendingPathComponent(url.lastPathComponent)
            try fm.copyItem(at: url, to: staged)
            startChunkedUpload(localURL: staged, deleteAfter: true)
        } catch {
            showBanner("导入本地文件失败：\(error.localizedDescription)", isError: true)
        }
    }

    private func startChunkedUpload(localURL: URL, deleteAfter: Bool) {
        let destDir = currentPath.isEmpty ? nil : currentPath
        transferTitle = "上传 \(localURL.lastPathComponent)"
        transferProgress = LiteConsoleTransferProgress(bytesTransferred: 0, totalBytes: 1)

        transferTask = Task {
            defer {
                if deleteAfter {
                    try? FileManager.default.removeItem(at: localURL.deletingLastPathComponent())
                }
            }
            let res = await peerClient.uploadFileChunked(
                targetHost: target.targetHost,
                agentPort: target.agentPort,
                agentAuthKey: target.agentAuthKey,
                localFileURL: localURL,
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
                showBanner("已上传至 \(res.savedPath ?? res.fileName ?? localURL.lastPathComponent)", isError: false)
                await loadFiles(path: currentPath.isEmpty ? nil : currentPath)
            } else {
                handleTokenExpiryIfNeeded(res.errorCode ?? res.error)
                showBanner(res.message ?? "上传失败。", isError: true)
            }
        }
    }

    private func downloadRemoteFile(_ entry: AgentFileEntryDto) {
        let fm = FileManager.default
        let downloadDir = fm.temporaryDirectory.appendingPathComponent("RemoteDesk-Downloads", isDirectory: true)
        let destURL = downloadDir.appendingPathComponent(entry.name)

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

            if res.ok, let saved = res.savedURL {
                showBanner("下载完成，可保存到「文件」或分享。", isError: false)
                shareDownloadedFile = IdentifiableShareURL(url: saved)
            } else {
                handleTokenExpiryIfNeeded(res.errorCode)
                showBanner(res.message ?? "下载失败。", isError: true)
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
            showBanner(res.message ?? "已终止进程 \(proc.name)。", isError: false)
            await loadProcesses()
        } else {
            handleTokenExpiryIfNeeded(res.errorCode ?? res.error)
            showBanner(res.message ?? "终止进程失败。", isError: true)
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
                cols: 96,
                rows: 28,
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
                            if terminalOutput.count > 80_000 {
                                terminalOutput = String(terminalOutput.suffix(50_000))
                            }
                        }
                    case TerminalMessageTypes.exit:
                        terminalOutput.append("\n[进程已退出，退出码 \(msg.exitCode ?? 0)]\n")
                        terminalConnected = false
                    case TerminalMessageTypes.error:
                        terminalError = msg.message ?? "终端连接中断。"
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

    private func showBanner(_ text: String, isError: Bool) {
        bannerText = text
        bannerIsError = isError
    }

    private func formatMemoryText(used: Int64?, total: Int64?) -> String {
        guard let used, let total, total > 0 else { return "物理内存" }
        return String(format: "%.1f / %.1f GB", Double(used) / 1024.0, Double(total) / 1024.0)
    }

    private func formatGpuText(_ m: HardwareMetricsSnapshot?) -> String {
        var parts: [String] = []
        if let temp = m?.gpuTempC {
            parts.append(String(format: "%.0f°C", temp))
        }
        if let name = m?.gpuName, !name.isEmpty {
            parts.append(name)
        }
        return parts.isEmpty ? "显卡状态" : parts.joined(separator: " · ")
    }

    private static func formatBytes(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: max(0, bytes), countStyle: .file)
    }
}
