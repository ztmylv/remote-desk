import Foundation
import CoreGraphics
import ImageIO
import IOKit
import Metal
import UniformTypeIdentifiers
import Darwin
import RemoteDeskCore

// MARK: - macOS Hardware Metrics Sampler

/// Samples lightweight macOS CPU, RAM, and GPU metrics using Darwin Mach `host_statistics64`,
/// `ProcessInfo.physicalMemory`, `MTLCreateSystemDefaultDevice`, and IOKit `IOAccelerator`
/// `PerformanceStatistics`.
public final class MacHardwareMetricsSampler: @unchecked Sendable {
    private struct CpuTicks {
        let user: UInt64
        let system: UInt64
        let idle: UInt64
        let nice: UInt64

        var total: UInt64 { user &+ system &+ idle &+ nice }
        var busy: UInt64 { user &+ system &+ nice }
    }

    private let lock = NSLock()
    private var previousTicks: CpuTicks?

    public init() {}

    public func sample() -> HardwareMetricsSnapshot {
        let cpuPercent = sampleCpuPercent()
        let mem = sampleMemory()
        let gpu = sampleGpu()

        let raw = HardwareMetricsSnapshot(
            cpuPercent: cpuPercent,
            memoryUsedMb: mem.usedMb,
            memoryTotalMb: mem.totalMb,
            memoryPercent: mem.percent,
            gpuPercent: gpu.percent,
            gpuMemoryUsedMb: gpu.usedMb,
            gpuMemoryTotalMb: gpu.totalMb,
            gpuTempC: gpu.tempC,
            gpuName: gpu.name,
            sampledAtUtc: Int64(Date().timeIntervalSince1970)
        )
        return LiteConsolePolicy.sanitizeHardwareMetrics(raw) ?? raw
    }

    private func sampleCpuPercent() -> Double? {
        guard let current = readCpuTicks() else { return nil }
        let prev: CpuTicks? = lock.withLock {
            let old = previousTicks
            previousTicks = current
            return old
        }

        if let prev {
            let deltaTotal = current.total &- prev.total
            let deltaBusy = current.busy &- prev.busy
            if deltaTotal > 0 {
                return (Double(deltaBusy) / Double(deltaTotal)) * 100.0
            }
            return 0.0
        }

        // First call: take a short 50ms delta sample so initial dashboard view is populated.
        usleep(50_000)
        guard let second = readCpuTicks() else { return nil }
        lock.withLock {
            previousTicks = second
        }
        let deltaTotal = second.total &- current.total
        let deltaBusy = second.busy &- current.busy
        guard deltaTotal > 0 else { return 0.0 }
        return (Double(deltaBusy) / Double(deltaTotal)) * 100.0
    }

    private func readCpuTicks() -> CpuTicks? {
        var info = host_cpu_load_info_data_t()
        var count = mach_msg_type_number_t(
            MemoryLayout<host_cpu_load_info_data_t>.stride / MemoryLayout<integer_t>.stride
        )
        let host = mach_host_self()
        defer { mach_port_deallocate(mach_task_self_, host) }

        let kr: kern_return_t = withUnsafeMutablePointer(to: &info) { ptr in
            ptr.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { intPtr in
                host_statistics64(host, HOST_CPU_LOAD_INFO, intPtr, &count)
            }
        }
        guard kr == KERN_SUCCESS else { return nil }
        return CpuTicks(
            user: UInt64(info.cpu_ticks.0),
            system: UInt64(info.cpu_ticks.1),
            idle: UInt64(info.cpu_ticks.2),
            nice: UInt64(info.cpu_ticks.3)
        )
    }

    private func sampleMemory() -> (usedMb: Int64?, totalMb: Int64?, percent: Double?) {
        let totalBytes = ProcessInfo.processInfo.physicalMemory
        let totalMb = Int64(totalBytes / (1024 * 1024))

        var vmStats = vm_statistics64_data_t()
        var count = mach_msg_type_number_t(
            MemoryLayout<vm_statistics64_data_t>.stride / MemoryLayout<integer_t>.stride
        )
        let host = mach_host_self()
        defer { mach_port_deallocate(mach_task_self_, host) }

        let kr: kern_return_t = withUnsafeMutablePointer(to: &vmStats) { ptr in
            ptr.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { intPtr in
                host_statistics64(host, HOST_VM_INFO64, intPtr, &count)
            }
        }
        guard kr == KERN_SUCCESS else {
            return (nil, totalMb, nil)
        }

        let pageSize = UInt64(max(1, getpagesize()))
        let usedPages = UInt64(vmStats.active_count)
            &+ UInt64(vmStats.wire_count)
            &+ UInt64(vmStats.compressor_page_count)
        let usedBytes = min(totalBytes, usedPages &* pageSize)
        let usedMb = Int64(usedBytes / (1024 * 1024))
        let pct = totalBytes > 0 ? (Double(usedBytes) / Double(totalBytes)) * 100.0 : 0.0
        return (usedMb, totalMb, pct)
    }

    private func sampleGpu() -> (name: String?, percent: Double?, usedMb: Int64?, totalMb: Int64?, tempC: Double?) {
        var name: String? = nil
        var percent: Double? = nil
        var usedMb: Int64? = nil
        var totalMb: Int64? = nil
        var tempC: Double? = nil

        if let device = MTLCreateSystemDefaultDevice() {
            name = device.name
            let maxWorkingSet = device.recommendedMaxWorkingSetSize
            if maxWorkingSet > 0 {
                totalMb = Int64(maxWorkingSet / (1024 * 1024))
            }
            let currentAlloc = device.currentAllocatedSize
            if currentAlloc > 0 {
                usedMb = Int64(currentAlloc / (1024 * 1024))
            }
        }

        // Best-effort IOKit IOAccelerator PerformanceStatistics probe for real GPU utilization & VRAM.
        var iterator: io_iterator_t = 0
        let kr = IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &iterator)
        if kr == KERN_SUCCESS {
            defer { IOObjectRelease(iterator) }
            var service = IOIteratorNext(iterator)
            while service != 0 {
                defer {
                    IOObjectRelease(service)
                    service = IOIteratorNext(iterator)
                }
                if let cfProps = IORegistryEntryCreateCFProperty(
                    service,
                    "PerformanceStatistics" as CFString,
                    kCFAllocatorDefault,
                    0
                )?.takeRetainedValue() as? [String: Any] {
                    if percent == nil {
                        if let util = (cfProps["Device Utilization %"] as? NSNumber)?.doubleValue {
                            percent = util
                        } else if let util = (cfProps["Renderer Utilization %"] as? NSNumber)?.doubleValue {
                            percent = util
                        }
                    }
                    if let inUse = (cfProps["In use system memory"] as? NSNumber)?.int64Value, inUse > 0 {
                        usedMb = inUse / (1024 * 1024)
                    } else if let vramUsed = (cfProps["vramUsedBytes"] as? NSNumber)?.int64Value, vramUsed > 0 {
                        usedMb = vramUsed / (1024 * 1024)
                    }
                    if let temp = (cfProps["Temperature(C)"] as? NSNumber)?.doubleValue {
                        tempC = temp
                    }
                    if percent != nil { break }
                }
            }
        }

        return (name, percent, usedMb, totalMb, tempC)
    }
}

// MARK: - macOS POSIX openpty Interactive Terminal Session

public final class MacPtyTerminalSession: AgentTerminalSessionProtocol, @unchecked Sendable {
    // macOS Darwin TIOCSWINSZ = _IOW('t', 103, struct winsize) = 0x80087467
    private static let tiocswinsz: UInt = 0x80087467

    public let shellName: String
    public private(set) var cols: Int
    public private(set) var rows: Int
    public let outputStream: AsyncStream<AgentTerminalMessageDto>

    private let continuation: AsyncStream<AgentTerminalMessageDto>.Continuation
    private let lock = NSLock()
    private var masterFd: Int32
    private let process: Process
    private var isClosed = false
    private var readTask: Task<Void, Never>?

    public static func spawn(
        cols: Int,
        rows: Int,
        runAsConsoleUser: String? = nil
    ) -> AgentTerminalOpenResult {
        let (normCols, normRows) = LiteConsolePolicy.normalizeTerminalSize(cols: cols, rows: rows)

        var masterFd: Int32 = -1
        var slaveFd: Int32 = -1
        var ws = winsize(
            ws_row: UInt16(normRows),
            ws_col: UInt16(normCols),
            ws_xpixel: 0,
            ws_ypixel: 0
        )

        guard openpty(&masterFd, &slaveFd, nil, nil, &ws) == 0 else {
            return AgentTerminalOpenResult(
                ok: false,
                errorCode: LiteConsoleErrorCodes.terminalError,
                message: "创建 macOS PTY 失败（errno \(errno)）。"
            )
        }

        let proc = Process()
        let resolvedShellName: String

        if let consoleUser = runAsConsoleUser?.trimmingCharacters(in: .whitespacesAndNewlines),
           !consoleUser.isEmpty,
           geteuid() == 0 {
            // Drop root privileges into the active logged-in desktop user's login shell.
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/su")
            proc.arguments = ["-l", consoleUser]
            resolvedShellName = "zsh (\(consoleUser))"
            if let pw = getpwnam(consoleUser), let dirPtr = pw.pointee.pw_dir {
                let homePath = String(cString: dirPtr)
                if !homePath.isEmpty {
                    proc.currentDirectoryURL = URL(fileURLWithPath: homePath, isDirectory: true)
                }
            }
        } else {
            let envShell = ProcessInfo.processInfo.environment["SHELL"]
            let shellPath = (envShell?.isEmpty == false && FileManager.default.isExecutableFile(atPath: envShell!))
                ? envShell!
                : (FileManager.default.isExecutableFile(atPath: "/bin/zsh") ? "/bin/zsh" : "/bin/sh")
            proc.executableURL = URL(fileURLWithPath: shellPath)
            proc.arguments = ["-i"]
            resolvedShellName = URL(fileURLWithPath: shellPath).lastPathComponent
            proc.currentDirectoryURL = FileManager.default.homeDirectoryForCurrentUser
        }

        var env = ProcessInfo.processInfo.environment
        env["TERM"] = "xterm-256color"
        env["COLORTERM"] = "truecolor"
        if env["LANG"] == nil {
            env["LANG"] = "en_US.UTF-8"
        }
        if env["PATH"] == nil || env["PATH"]?.isEmpty == true {
            env["PATH"] = "/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin"
        }
        proc.environment = env

        let slaveHandle = FileHandle(fileDescriptor: slaveFd, closeOnDealloc: false)
        proc.standardInput = slaveHandle
        proc.standardOutput = slaveHandle
        proc.standardError = slaveHandle

        do {
            try proc.run()
        } catch {
            Darwin.close(slaveFd)
            Darwin.close(masterFd)
            return AgentTerminalOpenResult(
                ok: false,
                errorCode: LiteConsoleErrorCodes.terminalError,
                message: "启动交互式终端进程失败：\(error.localizedDescription)"
            )
        }

        // Parent closes its copy of slaveFd so EOF is detected cleanly when child exits.
        Darwin.close(slaveFd)

        let session = MacPtyTerminalSession(
            shellName: resolvedShellName,
            cols: normCols,
            rows: normRows,
            masterFd: masterFd,
            process: proc
        )
        return AgentTerminalOpenResult(ok: true, session: session)
    }

    private init(
        shellName: String,
        cols: Int,
        rows: Int,
        masterFd: Int32,
        process: Process
    ) {
        self.shellName = shellName
        self.cols = cols
        self.rows = rows
        self.masterFd = masterFd
        self.process = process

        var cont: AsyncStream<AgentTerminalMessageDto>.Continuation!
        self.outputStream = AsyncStream<AgentTerminalMessageDto>(bufferingPolicy: .bufferingNewest(256)) { c in
            cont = c
        }
        self.continuation = cont

        startReadLoop()
    }

    deinit {
        closeSync()
    }

    private func startReadLoop() {
        let fd = masterFd
        let proc = process
        let cont = continuation
        readTask = Task.detached { [weak self] in
            var buf = [UInt8](repeating: 0, count: 4096)
            while !Task.isCancelled {
                let n = Darwin.read(fd, &buf, buf.count)
                if n > 0 {
                    let text = String(decoding: buf[0..<n], as: UTF8.self)
                    cont.yield(AgentTerminalMessageDto(type: TerminalMessageTypes.output, data: text))
                } else if n < 0 && errno == EINTR {
                    continue
                } else {
                    break
                }
            }

            if proc.isRunning {
                proc.waitUntilExit()
            }
            let code = Int(proc.terminationStatus)
            cont.yield(AgentTerminalMessageDto(type: TerminalMessageTypes.exit, exitCode: code))
            cont.finish()
            self?.closeSync()
        }
    }

    public func sendInput(_ data: String) async {
        let bytes = Data(data.utf8)
        guard !bytes.isEmpty else { return }
        let fd: Int32 = lock.withLock { isClosed ? -1 : masterFd }
        guard fd >= 0 else { return }
        bytes.withUnsafeBytes { rawBuf in
            guard let base = rawBuf.baseAddress else { return }
            var written = 0
            while written < bytes.count {
                let n = Darwin.write(fd, base.advanced(by: written), bytes.count - written)
                if n <= 0 {
                    if n < 0 && errno == EINTR { continue }
                    break
                }
                written += n
            }
        }
    }

    public func resize(cols: Int, rows: Int) async {
        let (normCols, normRows) = LiteConsolePolicy.normalizeTerminalSize(cols: cols, rows: rows)
        let fd: Int32 = lock.withLock {
            self.cols = normCols
            self.rows = normRows
            return isClosed ? -1 : masterFd
        }
        guard fd >= 0 else { return }
        var ws = winsize(
            ws_row: UInt16(normRows),
            ws_col: UInt16(normCols),
            ws_xpixel: 0,
            ws_ypixel: 0
        )
        _ = ioctl(fd, Self.tiocswinsz, &ws)
    }

    public func sendSignal(_ signal: String) async {
        let norm = signal.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        switch norm {
        case "SIGINT":
            await sendInput("\u{03}")
        case "EOF":
            await sendInput("\u{04}")
        case "SIGTERM":
            let pid = process.processIdentifier
            if pid > 0 {
                _ = Darwin.kill(pid, SIGTERM)
            }
        default:
            break
        }
    }

    public func close() async {
        closeSync()
    }

    private func closeSync() {
        let fdToClose: Int32 = lock.withLock {
            if isClosed { return -1 }
            isClosed = true
            let fd = masterFd
            masterFd = -1
            return fd
        }
        if fdToClose >= 0 {
            Darwin.close(fdToClose)
        }
        if process.isRunning {
            let pid = process.processIdentifier
            if pid > 0 {
                _ = Darwin.kill(pid, SIGHUP)
                _ = Darwin.kill(pid, SIGTERM)
            }
            process.terminate()
        }
        readTask?.cancel()
        continuation.finish()
    }
}

// MARK: - Session Bridge IPC Payloads for Phase 2

public struct MacBridgeThumbnailRequestPayload: Codable, Equatable, Sendable {
    public var maxWidth: Int
    public var quality: Int

    public init(maxWidth: Int, quality: Int) {
        self.maxWidth = maxWidth
        self.quality = quality
    }
}

public struct MacBridgeThumbnailResponsePayload: Codable, Equatable, Sendable {
    public var ok: Bool
    public var jpegBase64: String?
    public var width: Int
    public var height: Int
    public var blockedReason: String?
    public var errorCode: String?
    public var message: String?

    public init(
        ok: Bool,
        jpegBase64: String? = nil,
        width: Int = 0,
        height: Int = 0,
        blockedReason: String? = nil,
        errorCode: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.jpegBase64 = jpegBase64
        self.width = width
        self.height = height
        self.blockedReason = blockedReason
        self.errorCode = errorCode
        self.message = message
    }
}

public struct MacBridgeFilesListPayload: Codable, Equatable, Sendable {
    public var path: String?

    public init(path: String? = nil) {
        self.path = path
    }
}

public struct MacBridgeCommitUploadPayload: Codable, Equatable, Sendable {
    public var stagedFilePath: String
    public var destinationDir: String?
    public var sanitizedFileName: String
    public var sha256Hex: String
    public var sizeBytes: Int64
    public var overwrite: Bool

    public init(
        stagedFilePath: String,
        destinationDir: String?,
        sanitizedFileName: String,
        sha256Hex: String,
        sizeBytes: Int64,
        overwrite: Bool
    ) {
        self.stagedFilePath = stagedFilePath
        self.destinationDir = destinationDir
        self.sanitizedFileName = sanitizedFileName
        self.sha256Hex = sha256Hex
        self.sizeBytes = sizeBytes
        self.overwrite = overwrite
    }
}

// MARK: - MacHostSystemOperations Lite Console Backend Conformance

extension MacHostSystemOperations: AgentLiteConsoleBackendProtocol {
    public var liteConsoleBackend: (any AgentLiteConsoleBackendProtocol)? {
        self
    }

    public func sampleHardwareMetrics() async -> HardwareMetricsSnapshot? {
        hardwareMetricsSampler.sample()
    }

    public func getMetrics() async -> AgentMetricsResponseDto {
        let snap = hardwareMetricsSampler.sample()
        return AgentMetricsResponseDto(ok: true, metrics: snap)
    }

    public func captureThumbnail(maxWidth: Int, quality: Int) async -> AgentThumbnailCaptureResult {
        let normW = LiteConsolePolicy.normalizeThumbnailMaxWidth(maxWidth)
        let normQ = LiteConsolePolicy.normalizeThumbnailQuality(quality)

        if isSystemService {
            let req = MacBridgeThumbnailRequestPayload(maxWidth: normW, quality: normQ)
            if let reqData = try? JSONEncoder().encode(req),
               let reqJson = String(data: reqData, encoding: .utf8),
               let bridged: MacBridgeThumbnailResponsePayload = await forwardToSessionBridge(
                command: AgentIpcConstants.commandThumbnailCapture,
                payloadJson: reqJson
               ) {
                let bytes = bridged.jpegBase64.flatMap { Data(base64Encoded: $0) }
                return AgentThumbnailCaptureResult(
                    ok: bridged.ok,
                    jpegBytes: bytes,
                    width: bridged.width,
                    height: bridged.height,
                    blockedReason: bridged.blockedReason,
                    errorCode: bridged.errorCode,
                    message: bridged.message
                )
            }
            return AgentThumbnailCaptureResult(
                ok: false,
                blockedReason: ThumbnailBlockedReasons.noUserSession,
                errorCode: LiteConsoleErrorCodes.thumbnailBlocked,
                message: "被控端当前无活跃的 Aqua 登录桌面会话，已拒绝截取缩略图。"
            )
        }

        // Mandatory Privacy & Lock Gate BEFORE touching any screen capture buffer!
        let (hasConsoleSession, isScreenLocked) = Self.probeAquaSessionLockState()
        let decision = LiteConsolePolicy.evaluateThumbnailGate(
            liveThumbnailEnabled: true,
            privacyScreenActive: isPrivacyCurtainEnabled,
            desktopLocked: isScreenLocked,
            hasInteractiveUserSession: hasConsoleSession
        )
        if !decision.allowed {
            return AgentThumbnailCaptureResult(
                ok: false,
                blockedReason: decision.blockedReason,
                errorCode: LiteConsoleErrorCodes.thumbnailBlocked,
                message: decision.message
            )
        }

        return captureLocalScaledJpegThumbnail(maxWidth: normW, quality: normQ)
    }

    public func listFiles(path: String?) async -> AgentFileListResponseDto {
        if isSystemService {
            let req = MacBridgeFilesListPayload(path: path)
            if let reqData = try? JSONEncoder().encode(req),
               let reqJson = String(data: reqData, encoding: .utf8),
               let bridged: AgentFileListResponsePayloadType = await forwardToSessionBridge(
                command: AgentIpcConstants.commandFilesList,
                payloadJson: reqJson
               ) {
                return bridged
            }
        }

        let fm = FileManager.default
        let homeURL: URL
        if isSystemService, let consoleUser = detectActiveConsoleUser(),
           let userHome = resolveHomeDirectory(forUser: consoleUser) {
            homeURL = userHome
        } else {
            homeURL = fm.homeDirectoryForCurrentUser
        }

        let targetURL: URL
        if let raw = path?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty {
            let expanded = (raw as NSString).expandingTildeInPath
            targetURL = URL(fileURLWithPath: expanded).standardizedFileURL
        } else {
            targetURL = homeURL.standardizedFileURL
        }

        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: targetURL.path, isDirectory: &isDir) else {
            return AgentFileListResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.pathNotFound,
                error: LiteConsoleErrorCodes.pathNotFound,
                message: "找不到目录：\(targetURL.path)"
            )
        }
        guard isDir.boolValue else {
            return AgentFileListResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.invalidPath,
                error: LiteConsoleErrorCodes.invalidPath,
                message: "指定路径不是目录。"
            )
        }

        var roots: [AgentFileLocationDto] = [
            AgentFileLocationDto(name: "/", path: "/", kind: "drive")
        ]
        if let volURLs = try? fm.contentsOfDirectory(
            at: URL(fileURLWithPath: "/Volumes", isDirectory: true),
            includingPropertiesForKeys: [.isDirectoryKey],
            options: [.skipsHiddenFiles]
        ) {
            for vol in volURLs.sorted(by: { $0.lastPathComponent.localizedCaseInsensitiveCompare($1.lastPathComponent) == .orderedAscending }) {
                roots.append(AgentFileLocationDto(name: vol.lastPathComponent, path: vol.path, kind: "volume"))
            }
        }

        var quickLinks: [AgentFileLocationDto] = [
            AgentFileLocationDto(name: "Home", path: homeURL.path, kind: "home")
        ]
        let standardDirs: [(String, String, String)] = [
            ("Desktop", "Desktop", "desktop"),
            ("Downloads", "Downloads", "downloads"),
            ("Documents", "Documents", "documents"),
        ]
        for (title, folder, kind) in standardDirs {
            let dirURL = homeURL.appendingPathComponent(folder, isDirectory: true)
            var d: ObjCBool = false
            if fm.fileExists(atPath: dirURL.path, isDirectory: &d), d.boolValue {
                quickLinks.append(AgentFileLocationDto(name: title, path: dirURL.path, kind: kind))
            }
        }

        do {
            let keys: [URLResourceKey] = [
                .isDirectoryKey,
                .fileSizeKey,
                .contentModificationDateKey,
                .isHiddenKey,
            ]
            let items = try fm.contentsOfDirectory(at: targetURL, includingPropertiesForKeys: keys, options: [])
            var entries: [AgentFileEntryDto] = []
            entries.reserveCapacity(items.count)

            for item in items {
                let vals = try? item.resourceValues(forKeys: Set(keys))
                let itemIsDir = vals?.isDirectory ?? false
                let size = itemIsDir ? Int64(0) : Int64(vals?.fileSize ?? 0)
                let modSec = Int64(vals?.contentModificationDate?.timeIntervalSince1970 ?? 0)
                let hidden = vals?.isHidden ?? item.lastPathComponent.hasPrefix(".")
                entries.append(AgentFileEntryDto(
                    name: item.lastPathComponent,
                    path: item.path,
                    isDirectory: itemIsDir,
                    sizeBytes: size,
                    modifiedAtUtc: modSec,
                    isHidden: hidden
                ))
            }

            entries.sort { a, b in
                if a.isDirectory != b.isDirectory {
                    return a.isDirectory && !b.isDirectory
                }
                return a.name.localizedCaseInsensitiveCompare(b.name) == .orderedAscending
            }

            let parentPath: String? = (targetURL.path == "/")
                ? nil
                : targetURL.deletingLastPathComponent().path

            return AgentFileListResponseDto(
                ok: true,
                currentPath: targetURL.path,
                parentPath: parentPath,
                roots: roots,
                quickLinks: quickLinks,
                entries: entries
            )
        } catch {
            return AgentFileListResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.accessDenied,
                error: LiteConsoleErrorCodes.accessDenied,
                message: "无法读取目录：\(error.localizedDescription)"
            )
        }
    }

    public func commitUploadedFile(
        stagedFilePath: String,
        destinationDir: String?,
        sanitizedFileName: String,
        sha256Hex: String,
        sizeBytes: Int64,
        overwrite: Bool
    ) async -> AgentChunkedUploadCommitResponseDto {
        if isSystemService {
            // Ensure Aqua user can read the staged assembled file before forwarding.
            _ = chmod(stagedFilePath, 0o644)
            let payload = MacBridgeCommitUploadPayload(
                stagedFilePath: stagedFilePath,
                destinationDir: destinationDir,
                sanitizedFileName: sanitizedFileName,
                sha256Hex: sha256Hex,
                sizeBytes: sizeBytes,
                overwrite: overwrite
            )
            if let data = try? JSONEncoder().encode(payload),
               let json = String(data: data, encoding: .utf8),
               let bridged: AgentChunkedUploadCommitResponseDto = await forwardToSessionBridge(
                command: AgentIpcConstants.commandFilesCommitUpload,
                payloadJson: json
               ) {
                return bridged
            }
        }

        let fm = FileManager.default
        let stagedURL = URL(fileURLWithPath: stagedFilePath)
        guard fm.fileExists(atPath: stagedURL.path) else {
            return AgentChunkedUploadCommitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.uploadNotFound,
                error: LiteConsoleErrorCodes.uploadNotFound,
                message: "找不到已合并的暂存上传文件。"
            )
        }

        let destDirURL: URL
        if let rawDest = destinationDir?.trimmingCharacters(in: .whitespacesAndNewlines), !rawDest.isEmpty {
            destDirURL = URL(fileURLWithPath: (rawDest as NSString).expandingTildeInPath, isDirectory: true)
        } else {
            destDirURL = await resolveUploadDirectory()
        }

        do {
            try fm.createDirectory(at: destDirURL, withIntermediateDirectories: true)
            let cleanLeaf = try FileTransferPathHelper.sanitizeFileName(sanitizedFileName)
            let targetURL: URL
            if overwrite {
                targetURL = destDirURL.appendingPathComponent(cleanLeaf)
            } else {
                targetURL = try FileTransferPathHelper.resolveUniqueTargetURL(in: destDirURL, sanitizedFileName: cleanLeaf)
            }

            let tempDest = destDirURL.appendingPathComponent(".\(targetURL.lastPathComponent).\(UUID().uuidString).tmp")
            defer { try? fm.removeItem(at: tempDest) }

            try fm.copyItem(at: stagedURL, to: tempDest)
            if fm.fileExists(atPath: targetURL.path) {
                _ = try fm.replaceItemAt(targetURL, withItemAt: tempDest)
            } else {
                try fm.moveItem(at: tempDest, to: targetURL)
            }

            return AgentChunkedUploadCommitResponseDto(
                ok: true,
                savedPath: targetURL.path,
                fileName: targetURL.lastPathComponent,
                sizeBytes: sizeBytes,
                sha256: sha256Hex,
                message: "文件已保存到「\(targetURL.path)」。"
            )
        } catch {
            return AgentChunkedUploadCommitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.accessDenied,
                error: LiteConsoleErrorCodes.accessDenied,
                message: "保存上传文件失败：\(error.localizedDescription)"
            )
        }
    }

    public func openFileForDownload(path: String) async -> AgentDownloadFileDescriptor {
        let fm = FileManager.default
        let expanded = (path as NSString).expandingTildeInPath
        let url = URL(fileURLWithPath: expanded).standardizedFileURL

        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: url.path, isDirectory: &isDir) else {
            return AgentDownloadFileDescriptor(
                ok: false,
                errorCode: LiteConsoleErrorCodes.fileNotFound,
                message: "找不到要下载的文件：\(url.path)"
            )
        }
        guard !isDir.boolValue else {
            return AgentDownloadFileDescriptor(
                ok: false,
                errorCode: LiteConsoleErrorCodes.invalidPath,
                message: "不支持直接下载目录，请选择具体文件。"
            )
        }
        guard fm.isReadableFile(atPath: url.path) else {
            return AgentDownloadFileDescriptor(
                ok: false,
                errorCode: LiteConsoleErrorCodes.accessDenied,
                message: "无权读取目标文件。"
            )
        }

        let size = ((try? fm.attributesOfItem(atPath: url.path))?[.size] as? NSNumber)?.int64Value ?? 0
        return AgentDownloadFileDescriptor(
            ok: true,
            fileURL: url,
            fileName: url.lastPathComponent,
            sizeBytes: size,
            contentType: "application/octet-stream"
        )
    }

    public func listProcesses() async -> AgentProcessListResponseDto {
        let res = commandRunner.run(
            executablePath: "/bin/ps",
            arguments: ["-axo", "pid=,pcpu=,rss=,user=,comm="],
            timeoutSeconds: 5.0
        )
        guard res.succeeded else {
            return AgentProcessListResponseDto(
                ok: false,
                errorCode: "PROCESS_LIST_FAILED",
                error: "PROCESS_LIST_FAILED",
                message: "获取系统进程列表失败。"
            )
        }

        let selfPid = Int(getpid())
        var processes: [AgentProcessInfoDto] = []
        for rawLine in res.stdout.split(separator: "\n") {
            let line = rawLine.trimmingCharacters(in: .whitespaces)
            if line.isEmpty { continue }
            let parts = line.split(maxSplits: 4, omittingEmptySubsequences: true, whereSeparator: { $0 == " " || $0 == "\t" })
            guard parts.count >= 5,
                  let pid = Int(parts[0]) else {
                continue
            }
            let cpu = Double(parts[1]) ?? 0.0
            let rssKb = Double(parts[2]) ?? 0.0
            let user = String(parts[3])
            let rawComm = String(parts[4]).trimmingCharacters(in: .whitespacesAndNewlines)
            let name = URL(fileURLWithPath: rawComm).lastPathComponent
            let resolvedName = name.isEmpty ? rawComm : name
            let memMb = ((rssKb / 1024.0) * 10.0).rounded() / 10.0
            let isProtected = LiteConsolePolicy.isProtectedProcess(name: resolvedName, pid: pid, selfPid: selfPid)
            processes.append(AgentProcessInfoDto(
                pid: pid,
                name: resolvedName,
                cpuPercent: (cpu * 10.0).rounded() / 10.0,
                memoryMb: memMb,
                userName: user,
                isProtected: isProtected
            ))
        }

        processes.sort { a, b in
            if a.cpuPercent != b.cpuPercent {
                return a.cpuPercent > b.cpuPercent
            }
            return a.memoryMb > b.memoryMb
        }
        return AgentProcessListResponseDto(ok: true, processes: processes)
    }

    public func killProcess(pid: Int, force: Bool) async -> AgentProcessKillResponseDto {
        let selfPid = Int(getpid())
        if LiteConsolePolicy.isProtectedPid(pid, selfPid: selfPid) {
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: LiteConsoleErrorCodes.protectedProcess,
                error: LiteConsoleErrorCodes.protectedProcess,
                message: "禁止终止受保护的系统或远控核心进程（PID \(pid)）。"
            )
        }

        let probe = commandRunner.run(
            executablePath: "/bin/ps",
            arguments: ["-p", "\(pid)", "-o", "comm="],
            timeoutSeconds: 3.0
        )
        let rawComm = probe.stdout.trimmingCharacters(in: .whitespacesAndNewlines)
        guard probe.succeeded, !rawComm.isEmpty else {
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: LiteConsoleErrorCodes.processNotFound,
                error: LiteConsoleErrorCodes.processNotFound,
                message: "找不到进程 PID \(pid)。"
            )
        }

        let procName = URL(fileURLWithPath: rawComm).lastPathComponent
        if LiteConsolePolicy.isProtectedProcess(name: procName, pid: pid, selfPid: selfPid) {
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: LiteConsoleErrorCodes.protectedProcess,
                error: LiteConsoleErrorCodes.protectedProcess,
                message: "禁止终止受保护的系统或远控核心进程（\(procName)）。"
            )
        }

        if isSystemService {
            let req = AgentProcessKillRequestDto(pid: pid, force: force)
            if let reqData = try? JSONEncoder().encode(req),
               let reqJson = String(data: reqData, encoding: .utf8),
               let bridged: AgentProcessKillResponseDto = await forwardToSessionBridge(
                command: AgentIpcConstants.commandProcessesKill,
                payloadJson: reqJson
               ) {
                return bridged
            }
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: LiteConsoleErrorCodes.accessDenied,
                error: LiteConsoleErrorCodes.accessDenied,
                message: "无活跃用户会话桥接，拒绝以系统权限终止进程。"
            )
        }

        let sig = force ? SIGKILL : SIGTERM
        if Darwin.kill(pid_t(pid), sig) == 0 {
            return AgentProcessKillResponseDto(ok: true, pid: pid, message: "已终止进程 \(procName) (PID \(pid))。")
        }
        let err = errno
        if err == ESRCH {
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: LiteConsoleErrorCodes.processNotFound,
                error: LiteConsoleErrorCodes.processNotFound,
                message: "进程 PID \(pid) 已不存在。"
            )
        }
        if err == EPERM {
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: LiteConsoleErrorCodes.accessDenied,
                error: LiteConsoleErrorCodes.accessDenied,
                message: "当前登录用户无权终止进程 \(procName) (PID \(pid))。"
            )
        }
        return AgentProcessKillResponseDto(
            ok: false,
            pid: pid,
            errorCode: "KILL_FAILED",
            error: "KILL_FAILED",
            message: "终止进程失败（errno \(err)）。"
        )
    }

    public func openTerminalSession(cols: Int, rows: Int) async -> AgentTerminalOpenResult {
        if isSystemService {
            guard let consoleUser = detectActiveConsoleUser() else {
                return AgentTerminalOpenResult(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.accessDenied,
                    message: "当前无活跃的登录桌面用户，无法启动交互式终端。"
                )
            }
            return MacPtyTerminalSession.spawn(cols: cols, rows: rows, runAsConsoleUser: consoleUser)
        }
        return MacPtyTerminalSession.spawn(cols: cols, rows: rows, runAsConsoleUser: nil)
    }

    // MARK: - Privacy / Lock Probe & Thumbnail Capture Helpers

    private typealias AgentFileListResponsePayloadType = AgentFileListResponseDto

    internal static func probeAquaSessionLockState() -> (hasConsoleSession: Bool, isScreenLocked: Bool) {
        guard let rawDict = CGSessionCopyCurrentDictionary() as? [String: Any] else {
            return (false, false)
        }

        let onConsole: Bool
        if let v = rawDict["kCGSSessionOnConsoleKey"] as? Bool {
            onConsole = v
        } else if let n = rawDict["kCGSSessionOnConsoleKey"] as? NSNumber {
            onConsole = n.boolValue
        } else {
            onConsole = true
        }

        let locked: Bool
        if let v = rawDict["CGSSessionScreenIsLocked"] as? Bool {
            locked = v
        } else if let n = rawDict["CGSSessionScreenIsLocked"] as? NSNumber {
            locked = n.boolValue
        } else {
            locked = false
        }

        return (onConsole, locked)
    }

    private func captureLocalScaledJpegThumbnail(maxWidth: Int, quality: Int) -> AgentThumbnailCaptureResult {
        let tmpURL = FileManager.default.temporaryDirectory
            .appendingPathComponent("rd-thumb-\(UUID().uuidString).jpg")
        defer { try? FileManager.default.removeItem(at: tmpURL) }

        let cap = commandRunner.run(
            executablePath: "/usr/sbin/screencapture",
            arguments: ["-x", "-m", "-t", "jpg", tmpURL.path],
            timeoutSeconds: 4.0
        )
        guard cap.succeeded, FileManager.default.fileExists(atPath: tmpURL.path) else {
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "CAPTURE_FAILED",
                message: "截取 macOS 桌面缩略图失败（请确认已授予屏幕录制权限）。"
            )
        }

        guard let source = CGImageSourceCreateWithURL(tmpURL as CFURL, nil) else {
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "ENCODE_FAILED",
                message: "解析桌面缩略图失败。"
            )
        }

        let thumbOpts: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: maxWidth,
        ]
        guard let cgThumb = CGImageSourceCreateThumbnailAtIndex(source, 0, thumbOpts as CFDictionary) else {
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "ENCODE_FAILED",
                message: "缩放桌面缩略图失败。"
            )
        }

        let outData = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(
            outData as CFMutableData,
            UTType.jpeg.identifier as CFString,
            1,
            nil
        ) else {
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "ENCODE_FAILED",
                message: "创建 JPEG 编码器失败。"
            )
        }
        let encOpts: [CFString: Any] = [
            kCGImageDestinationLossyCompressionQuality: Double(quality) / 100.0
        ]
        CGImageDestinationAddImage(dest, cgThumb, encOpts as CFDictionary)
        guard CGImageDestinationFinalize(dest) else {
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "ENCODE_FAILED",
                message: "编码 JPEG 缩略图失败。"
            )
        }

        return AgentThumbnailCaptureResult(
            ok: true,
            jpegBytes: outData as Data,
            width: cgThumb.width,
            height: cgThumb.height
        )
    }
}
