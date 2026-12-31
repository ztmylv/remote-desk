import Foundation

// MARK: - Canonical Error Codes & Constants

public enum LiteConsoleErrorCodes {
    public static let badRequest = "BAD_REQUEST"
    public static let invalidRequest = "INVALID_REQUEST"
    public static let invalidPath = "INVALID_PATH"
    public static let invalidChunk = "INVALID_CHUNK"
    public static let chunkChecksumMismatch = "CHUNK_CHECKSUM_MISMATCH"
    public static let checksumMismatch = "CHECKSUM_MISMATCH"
    public static let invalidSignature = "INVALID_SIGNATURE"
    public static let agentUnconfigured = "AGENT_UNCONFIGURED"
    public static let consolePinRequired = "CONSOLE_PIN_REQUIRED"
    public static let consoleTokenInvalid = "CONSOLE_TOKEN_INVALID"
    public static let invalidSecurityPin = "INVALID_SECURITY_PIN"
    public static let featureDisabled = "FEATURE_DISABLED"
    public static let protectedProcess = "PROTECTED_PROCESS"
    public static let accessDenied = "ACCESS_DENIED"
    public static let notFound = "NOT_FOUND"
    public static let pathNotFound = "PATH_NOT_FOUND"
    public static let fileNotFound = "FILE_NOT_FOUND"
    public static let uploadNotFound = "UPLOAD_NOT_FOUND"
    public static let processNotFound = "PROCESS_NOT_FOUND"
    public static let uploadIncomplete = "UPLOAD_INCOMPLETE"
    public static let payloadTooLarge = "PAYLOAD_TOO_LARGE"
    public static let rangeNotSatisfiable = "RANGE_NOT_SATISFIABLE"
    public static let thumbnailBlocked = "THUMBNAIL_BLOCKED"
    public static let notImplemented = "NOT_IMPLEMENTED"
    public static let tooManySessions = "TOO_MANY_SESSIONS"
    public static let terminalError = "TERMINAL_ERROR"
}

public enum ThumbnailBlockedReasons {
    public static let privacyActive = "privacy_active"
    public static let desktopLocked = "desktop_locked"
    public static let noUserSession = "no_user_session"
    public static let disabled = "disabled"
}

public enum TerminalMessageTypes {
    // Client -> Host
    public static let input = "input"
    public static let resize = "resize"
    public static let signal = "signal"
    public static let close = "close"

    // Host -> Client
    public static let ready = "ready"
    public static let output = "output"
    public static let exit = "exit"
    public static let error = "error"
}

public enum LiteConsoleHeaders {
    public static let consoleToken = "X-RemoteDesk-Console-Token"
    public static let deviceKey = "X-RemoteDesk-Device-Key"
    public static let chunkSha256 = "X-RemoteDesk-Chunk-Sha256"
    public static let thumbnailWidth = "X-RemoteDesk-Thumbnail-Width"
    public static let thumbnailHeight = "X-RemoteDesk-Thumbnail-Height"
    public static let fileSize = "X-RemoteDesk-File-Size"
}

// MARK: - Hardware Metrics Radar

/// Lightweight hardware utilization metrics shared across Sync Server heartbeats
/// and direct Agent `/agent/v1/metrics` polling. All fields are optional/nullable
/// to preserve full backward compatibility across versions and platforms.
public struct HardwareMetricsSnapshot: Codable, Equatable, Sendable {
    public var cpuPercent: Double?
    public var memoryUsedMb: Int64?
    public var memoryTotalMb: Int64?
    public var memoryPercent: Double?
    public var gpuPercent: Double?
    public var gpuMemoryUsedMb: Int64?
    public var gpuMemoryTotalMb: Int64?
    public var gpuTempC: Double?
    public var gpuName: String?
    public var sampledAtUtc: Int64?

    public init(
        cpuPercent: Double? = nil,
        memoryUsedMb: Int64? = nil,
        memoryTotalMb: Int64? = nil,
        memoryPercent: Double? = nil,
        gpuPercent: Double? = nil,
        gpuMemoryUsedMb: Int64? = nil,
        gpuMemoryTotalMb: Int64? = nil,
        gpuTempC: Double? = nil,
        gpuName: String? = nil,
        sampledAtUtc: Int64? = nil
    ) {
        self.cpuPercent = cpuPercent
        self.memoryUsedMb = memoryUsedMb
        self.memoryTotalMb = memoryTotalMb
        self.memoryPercent = memoryPercent
        self.gpuPercent = gpuPercent
        self.gpuMemoryUsedMb = gpuMemoryUsedMb
        self.gpuMemoryTotalMb = gpuMemoryTotalMb
        self.gpuTempC = gpuTempC
        self.gpuName = gpuName
        self.sampledAtUtc = sampledAtUtc
    }

    public var hasDisplayableMetrics: Bool {
        cpuPercent != nil || memoryPercent != nil || memoryUsedMb != nil || gpuPercent != nil || gpuTempC != nil
    }
}

public struct AgentMetricsResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var metrics: HardwareMetricsSnapshot?
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        metrics: HardwareMetricsSnapshot? = nil,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.metrics = metrics
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, metrics, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.metrics = try c.decodeIfPresent(HardwareMetricsSnapshot.self, forKey: .metrics)
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

// MARK: - Privacy-Gated Desktop Thumbnail

public struct AgentThumbnailCaptureResult: Equatable, Sendable {
    public var ok: Bool
    public var jpegBytes: Data?
    public var width: Int
    public var height: Int
    public var blockedReason: String?
    public var errorCode: String?
    public var message: String?

    public init(
        ok: Bool,
        jpegBytes: Data? = nil,
        width: Int = 0,
        height: Int = 0,
        blockedReason: String? = nil,
        errorCode: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.jpegBytes = jpegBytes
        self.width = width
        self.height = height
        self.blockedReason = blockedReason
        self.errorCode = errorCode
        self.message = message
    }
}

public struct AgentThumbnailBlockedDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var errorCode: String
    public var error: String
    public var blockedReason: String
    public var message: String

    public init(
        ok: Bool = false,
        errorCode: String = LiteConsoleErrorCodes.thumbnailBlocked,
        error: String = LiteConsoleErrorCodes.thumbnailBlocked,
        blockedReason: String,
        message: String
    ) {
        self.ok = ok
        self.errorCode = errorCode
        self.error = error
        self.blockedReason = blockedReason
        self.message = message
    }
}

// MARK: - Console Security PIN Authentication

public struct AgentConsoleAuthRequestDto: Codable, Equatable, Sendable {
    public var securityPin: String?
    public var controllerDeviceKey: String
    public var controllerDeviceName: String?

    public init(
        securityPin: String? = nil,
        controllerDeviceKey: String,
        controllerDeviceName: String? = nil
    ) {
        self.securityPin = securityPin
        self.controllerDeviceKey = controllerDeviceKey
        self.controllerDeviceName = controllerDeviceName
    }
}

public struct AgentConsoleAuthResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var token: String?
    public var expiresAtUtc: Int64
    public var pinRequired: Bool
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        token: String? = nil,
        expiresAtUtc: Int64 = 0,
        pinRequired: Bool = false,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.token = token
        self.expiresAtUtc = expiresAtUtc
        self.pinRequired = pinRequired
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, token, expiresAtUtc, pinRequired, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.token = try c.decodeIfPresent(String.self, forKey: .token)
        self.expiresAtUtc = try c.decodeIfPresent(Int64.self, forKey: .expiresAtUtc) ?? 0
        self.pinRequired = try c.decodeIfPresent(Bool.self, forKey: .pinRequired) ?? false
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

// MARK: - Bidirectional File Manager & Chunked Uploads

public struct AgentFileLocationDto: Codable, Equatable, Sendable, Identifiable {
    public var name: String
    public var path: String
    public var kind: String

    public var id: String { "\(kind):\(path)" }

    public init(name: String, path: String, kind: String) {
        self.name = name
        self.path = path
        self.kind = kind
    }
}

public struct AgentFileEntryDto: Codable, Equatable, Sendable, Identifiable {
    public var name: String
    public var path: String
    public var isDirectory: Bool
    public var sizeBytes: Int64
    public var modifiedAtUtc: Int64
    public var isHidden: Bool

    public var id: String { path }

    public init(
        name: String,
        path: String,
        isDirectory: Bool,
        sizeBytes: Int64,
        modifiedAtUtc: Int64,
        isHidden: Bool = false
    ) {
        self.name = name
        self.path = path
        self.isDirectory = isDirectory
        self.sizeBytes = sizeBytes
        self.modifiedAtUtc = modifiedAtUtc
        self.isHidden = isHidden
    }

    enum CodingKeys: String, CodingKey {
        case name, path, isDirectory, sizeBytes, modifiedAtUtc, isHidden
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.name = try c.decode(String.self, forKey: .name)
        self.path = try c.decode(String.self, forKey: .path)
        self.isDirectory = try c.decodeIfPresent(Bool.self, forKey: .isDirectory) ?? false
        self.sizeBytes = try c.decodeIfPresent(Int64.self, forKey: .sizeBytes) ?? 0
        self.modifiedAtUtc = try c.decodeIfPresent(Int64.self, forKey: .modifiedAtUtc) ?? 0
        self.isHidden = try c.decodeIfPresent(Bool.self, forKey: .isHidden) ?? false
    }
}

public struct AgentFileListResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var currentPath: String?
    public var parentPath: String?
    public var roots: [AgentFileLocationDto]?
    public var quickLinks: [AgentFileLocationDto]?
    public var entries: [AgentFileEntryDto]?
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        currentPath: String? = nil,
        parentPath: String? = nil,
        roots: [AgentFileLocationDto]? = nil,
        quickLinks: [AgentFileLocationDto]? = nil,
        entries: [AgentFileEntryDto]? = nil,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.currentPath = currentPath
        self.parentPath = parentPath
        self.roots = roots
        self.quickLinks = quickLinks
        self.entries = entries
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, currentPath, parentPath, roots, quickLinks, entries, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.currentPath = try c.decodeIfPresent(String.self, forKey: .currentPath)
        self.parentPath = try c.decodeIfPresent(String.self, forKey: .parentPath)
        self.roots = try c.decodeIfPresent([AgentFileLocationDto].self, forKey: .roots)
        self.quickLinks = try c.decodeIfPresent([AgentFileLocationDto].self, forKey: .quickLinks)
        self.entries = try c.decodeIfPresent([AgentFileEntryDto].self, forKey: .entries)
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct AgentChunkedUploadInitRequestDto: Codable, Equatable, Sendable {
    public var destinationDir: String?
    public var fileName: String
    public var totalBytes: Int64
    public var sha256: String
    public var chunkSize: Int?
    public var overwrite: Bool

    public init(
        destinationDir: String? = nil,
        fileName: String,
        totalBytes: Int64,
        sha256: String,
        chunkSize: Int? = nil,
        overwrite: Bool = false
    ) {
        self.destinationDir = destinationDir
        self.fileName = fileName
        self.totalBytes = totalBytes
        self.sha256 = sha256
        self.chunkSize = chunkSize
        self.overwrite = overwrite
    }

    enum CodingKeys: String, CodingKey {
        case destinationDir, fileName, totalBytes, sha256, chunkSize, overwrite
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.destinationDir = try c.decodeIfPresent(String.self, forKey: .destinationDir)
        self.fileName = try c.decode(String.self, forKey: .fileName)
        self.totalBytes = try c.decode(Int64.self, forKey: .totalBytes)
        self.sha256 = try c.decode(String.self, forKey: .sha256)
        self.chunkSize = try c.decodeIfPresent(Int.self, forKey: .chunkSize)
        self.overwrite = try c.decodeIfPresent(Bool.self, forKey: .overwrite) ?? false
    }
}

public struct AgentChunkedUploadInitResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var uploadId: String?
    public var chunkSize: Int
    public var totalChunks: Int
    public var receivedChunkIndices: [Int]?
    public var alreadyExists: Bool
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        uploadId: String? = nil,
        chunkSize: Int = 0,
        totalChunks: Int = 0,
        receivedChunkIndices: [Int]? = nil,
        alreadyExists: Bool = false,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.uploadId = uploadId
        self.chunkSize = chunkSize
        self.totalChunks = totalChunks
        self.receivedChunkIndices = receivedChunkIndices
        self.alreadyExists = alreadyExists
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, uploadId, chunkSize, totalChunks, receivedChunkIndices, alreadyExists, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.uploadId = try c.decodeIfPresent(String.self, forKey: .uploadId)
        self.chunkSize = try c.decodeIfPresent(Int.self, forKey: .chunkSize) ?? 0
        self.totalChunks = try c.decodeIfPresent(Int.self, forKey: .totalChunks) ?? 0
        self.receivedChunkIndices = try c.decodeIfPresent([Int].self, forKey: .receivedChunkIndices)
        self.alreadyExists = try c.decodeIfPresent(Bool.self, forKey: .alreadyExists) ?? false
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct AgentChunkedUploadChunkResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var uploadId: String?
    public var index: Int
    public var receivedBytes: Int64
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        uploadId: String? = nil,
        index: Int = 0,
        receivedBytes: Int64 = 0,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.uploadId = uploadId
        self.index = index
        self.receivedBytes = receivedBytes
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, uploadId, index, receivedBytes, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.uploadId = try c.decodeIfPresent(String.self, forKey: .uploadId)
        self.index = try c.decodeIfPresent(Int.self, forKey: .index) ?? 0
        self.receivedBytes = try c.decodeIfPresent(Int64.self, forKey: .receivedBytes) ?? 0
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct AgentChunkedUploadCommitRequestDto: Codable, Equatable, Sendable {
    public var uploadId: String

    public init(uploadId: String) {
        self.uploadId = uploadId
    }
}

public struct AgentChunkedUploadCommitResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var savedPath: String?
    public var fileName: String?
    public var sizeBytes: Int64
    public var sha256: String?
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        savedPath: String? = nil,
        fileName: String? = nil,
        sizeBytes: Int64 = 0,
        sha256: String? = nil,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.savedPath = savedPath
        self.fileName = fileName
        self.sizeBytes = sizeBytes
        self.sha256 = sha256
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, savedPath, fileName, sizeBytes, sha256, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.savedPath = try c.decodeIfPresent(String.self, forKey: .savedPath)
        self.fileName = try c.decodeIfPresent(String.self, forKey: .fileName)
        self.sizeBytes = try c.decodeIfPresent(Int64.self, forKey: .sizeBytes) ?? 0
        self.sha256 = try c.decodeIfPresent(String.self, forKey: .sha256)
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public typealias AgentDownloadRangeReader = @Sendable (_ offset: Int64, _ length: Int) async throws -> Data

public struct AgentDownloadFileDescriptor: Equatable, Sendable {
    public var ok: Bool
    public var fileURL: URL?
    public var fileName: String?
    public var sizeBytes: Int64
    public var contentType: String?
    public var errorCode: String?
    public var message: String?
    /// Optional async range reader used when a root host daemon delegates file reads
    /// to an interactive user session bridge rather than opening files directly as root.
    public var readRange: AgentDownloadRangeReader?

    public init(
        ok: Bool,
        fileURL: URL? = nil,
        fileName: String? = nil,
        sizeBytes: Int64 = 0,
        contentType: String? = nil,
        errorCode: String? = nil,
        message: String? = nil,
        readRange: AgentDownloadRangeReader? = nil
    ) {
        self.ok = ok
        self.fileURL = fileURL
        self.fileName = fileName
        self.sizeBytes = sizeBytes
        self.contentType = contentType
        self.errorCode = errorCode
        self.message = message
        self.readRange = readRange
    }

    public static func == (lhs: AgentDownloadFileDescriptor, rhs: AgentDownloadFileDescriptor) -> Bool {
        lhs.ok == rhs.ok
            && lhs.fileURL == rhs.fileURL
            && lhs.fileName == rhs.fileName
            && lhs.sizeBytes == rhs.sizeBytes
            && lhs.contentType == rhs.contentType
            && lhs.errorCode == rhs.errorCode
            && lhs.message == rhs.message
    }
}

public struct LiteConsoleTransferProgress: Equatable, Sendable {
    public var bytesTransferred: Int64
    public var totalBytes: Int64
    public var currentChunk: Int
    public var totalChunks: Int

    public var fraction: Double {
        guard totalBytes > 0 else { return 1.0 }
        return min(max(Double(bytesTransferred) / Double(totalBytes), 0.0), 1.0)
    }

    public init(
        bytesTransferred: Int64,
        totalBytes: Int64,
        currentChunk: Int = 0,
        totalChunks: Int = 0
    ) {
        self.bytesTransferred = bytesTransferred
        self.totalBytes = totalBytes
        self.currentChunk = currentChunk
        self.totalChunks = totalChunks
    }
}

// MARK: - Process Manager

public struct AgentProcessInfoDto: Codable, Equatable, Sendable, Identifiable {
    public var pid: Int
    public var name: String
    public var cpuPercent: Double
    public var memoryMb: Double
    public var userName: String?
    public var isProtected: Bool
    public var gpuPercent: Double?
    public var gpuMemoryMb: Double?

    public var id: Int { pid }

    public init(
        pid: Int,
        name: String,
        cpuPercent: Double = 0,
        memoryMb: Double = 0,
        userName: String? = nil,
        isProtected: Bool = false,
        gpuPercent: Double? = nil,
        gpuMemoryMb: Double? = nil
    ) {
        self.pid = pid
        self.name = name
        self.cpuPercent = cpuPercent
        self.memoryMb = memoryMb
        self.userName = userName
        self.isProtected = isProtected
        self.gpuPercent = gpuPercent
        self.gpuMemoryMb = gpuMemoryMb
    }

    enum CodingKeys: String, CodingKey {
        case pid, name, cpuPercent, memoryMb, userName, isProtected, gpuPercent, gpuMemoryMb
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.pid = try c.decode(Int.self, forKey: .pid)
        self.name = try c.decode(String.self, forKey: .name)
        self.cpuPercent = try c.decodeIfPresent(Double.self, forKey: .cpuPercent) ?? 0
        self.memoryMb = try c.decodeIfPresent(Double.self, forKey: .memoryMb) ?? 0
        self.userName = try c.decodeIfPresent(String.self, forKey: .userName)
        self.isProtected = try c.decodeIfPresent(Bool.self, forKey: .isProtected) ?? false
        self.gpuPercent = try c.decodeIfPresent(Double.self, forKey: .gpuPercent)
        self.gpuMemoryMb = try c.decodeIfPresent(Double.self, forKey: .gpuMemoryMb)
    }
}

public struct AgentProcessListResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var processes: [AgentProcessInfoDto]?
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        processes: [AgentProcessInfoDto]? = nil,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.processes = processes
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, processes, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.processes = try c.decodeIfPresent([AgentProcessInfoDto].self, forKey: .processes)
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct AgentProcessKillRequestDto: Codable, Equatable, Sendable {
    public var pid: Int
    public var force: Bool

    public init(pid: Int, force: Bool = false) {
        self.pid = pid
        self.force = force
    }

    enum CodingKeys: String, CodingKey {
        case pid, force
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.pid = try c.decode(Int.self, forKey: .pid)
        self.force = try c.decodeIfPresent(Bool.self, forKey: .force) ?? false
    }
}

public struct AgentProcessKillResponseDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var pid: Int
    public var errorCode: String?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        pid: Int = 0,
        errorCode: String? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.pid = pid
        self.errorCode = errorCode
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, pid, errorCode, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.pid = try c.decodeIfPresent(Int.self, forKey: .pid) ?? 0
        self.errorCode = try c.decodeIfPresent(String.self, forKey: .errorCode)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

// MARK: - Mini Terminal WebSocket Protocol

public struct AgentTerminalMessageDto: Codable, Equatable, Sendable {
    public var type: String
    public var data: String?
    public var cols: Int?
    public var rows: Int?
    public var signal: String?
    public var shell: String?
    public var exitCode: Int?
    public var code: String?
    public var message: String?

    public init(
        type: String,
        data: String? = nil,
        cols: Int? = nil,
        rows: Int? = nil,
        signal: String? = nil,
        shell: String? = nil,
        exitCode: Int? = nil,
        code: String? = nil,
        message: String? = nil
    ) {
        self.type = type
        self.data = data
        self.cols = cols
        self.rows = rows
        self.signal = signal
        self.shell = shell
        self.exitCode = exitCode
        self.code = code
        self.message = message
    }
}

public protocol AgentTerminalSessionProtocol: AnyObject, Sendable {
    var shellName: String { get }
    var cols: Int { get }
    var rows: Int { get }
    var outputStream: AsyncStream<AgentTerminalMessageDto> { get }
    func sendInput(_ data: String) async
    func resize(cols: Int, rows: Int) async
    func sendSignal(_ signal: String) async
    func close() async
}

public struct AgentTerminalOpenResult: Sendable {
    public var ok: Bool
    public var session: (any AgentTerminalSessionProtocol)?
    public var errorCode: String?
    public var message: String?

    public init(
        ok: Bool,
        session: (any AgentTerminalSessionProtocol)? = nil,
        errorCode: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.session = session
        self.errorCode = errorCode
        self.message = message
    }
}

public struct AgentLiteConsoleErrorDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var errorCode: String
    public var error: String
    public var message: String

    public init(ok: Bool = false, errorCode: String, error: String? = nil, message: String) {
        self.ok = ok
        self.errorCode = errorCode
        self.error = error ?? errorCode
        self.message = message
    }
}

public struct AgentConsoleCredentials: Equatable, Sendable {
    public var consoleToken: String?
    public var controllerDeviceKey: String

    public init(consoleToken: String? = nil, controllerDeviceKey: String) {
        self.consoleToken = consoleToken
        self.controllerDeviceKey = controllerDeviceKey
    }
}

// MARK: - Optional Host Backend Plug-in

public protocol AgentLiteConsoleBackendProtocol: AnyObject, Sendable {
    func getMetrics() async -> AgentMetricsResponseDto
    func captureThumbnail(maxWidth: Int, quality: Int) async -> AgentThumbnailCaptureResult
    func listFiles(path: String?) async -> AgentFileListResponseDto
    func commitUploadedFile(
        stagedFilePath: String,
        destinationDir: String?,
        sanitizedFileName: String,
        sha256Hex: String,
        sizeBytes: Int64,
        overwrite: Bool
    ) async -> AgentChunkedUploadCommitResponseDto
    func openFileForDownload(path: String) async -> AgentDownloadFileDescriptor
    func listProcesses() async -> AgentProcessListResponseDto
    func killProcess(pid: Int, force: Bool) async -> AgentProcessKillResponseDto
    func openTerminalSession(cols: Int, rows: Int) async -> AgentTerminalOpenResult
}

public extension AgentLiteConsoleBackendProtocol {
    func getMetrics() async -> AgentMetricsResponseDto {
        AgentMetricsResponseDto(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            error: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现实时硬件指标采集。"
        )
    }

    func captureThumbnail(maxWidth: Int, quality: Int) async -> AgentThumbnailCaptureResult {
        AgentThumbnailCaptureResult(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现桌面微型缩略图。"
        )
    }

    func listFiles(path: String?) async -> AgentFileListResponseDto {
        AgentFileListResponseDto(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            error: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现远程文件浏览。"
        )
    }

    func commitUploadedFile(
        stagedFilePath: String,
        destinationDir: String?,
        sanitizedFileName: String,
        sha256Hex: String,
        sizeBytes: Int64,
        overwrite: Bool
    ) async -> AgentChunkedUploadCommitResponseDto {
        AgentChunkedUploadCommitResponseDto(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            error: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现分片文件落盘。"
        )
    }

    func openFileForDownload(path: String) async -> AgentDownloadFileDescriptor {
        AgentDownloadFileDescriptor(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现远程文件下载。"
        )
    }

    func listProcesses() async -> AgentProcessListResponseDto {
        AgentProcessListResponseDto(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            error: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现远程进程列表。"
        )
    }

    func killProcess(pid: Int, force: Bool) async -> AgentProcessKillResponseDto {
        AgentProcessKillResponseDto(
            ok: false,
            pid: pid,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            error: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现远程进程终止。"
        )
    }

    func openTerminalSession(cols: Int, rows: Int) async -> AgentTerminalOpenResult {
        AgentTerminalOpenResult(
            ok: false,
            errorCode: LiteConsoleErrorCodes.notImplemented,
            message: "当前节点未实现轻控制台微型终端。"
        )
    }
}
