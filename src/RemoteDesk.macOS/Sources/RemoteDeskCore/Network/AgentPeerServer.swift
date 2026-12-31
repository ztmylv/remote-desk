import Foundation
import CryptoKit
import Darwin

public struct AgentPeerServerState: Equatable, Sendable {
    public var deviceKey: String
    public var hostname: String
    public var sunshineReady: Bool
    public var sunshinePort: Int
    public var agentAuthKey: String?
    public var securityPinRequired: Bool
    public var securityPinSalt: String?
    public var securityPinHash: String?
    public var agentVersion: String?
    public var liteConsoleFilesEnabled: Bool
    public var liteConsoleProcessesEnabled: Bool
    public var liteConsoleTerminalEnabled: Bool
    public var liveThumbnailEnabled: Bool

    public init(
        deviceKey: String,
        hostname: String,
        sunshineReady: Bool,
        sunshinePort: Int = 47989,
        agentAuthKey: String?,
        securityPinRequired: Bool = false,
        securityPinSalt: String? = nil,
        securityPinHash: String? = nil,
        agentVersion: String? = AgentIpcConstants.agentVersion,
        liteConsoleFilesEnabled: Bool = LiteConsolePolicy.defaultFilesEnabled,
        liteConsoleProcessesEnabled: Bool = LiteConsolePolicy.defaultProcessesEnabled,
        liteConsoleTerminalEnabled: Bool = LiteConsolePolicy.defaultTerminalEnabled,
        liveThumbnailEnabled: Bool = LiteConsolePolicy.defaultLiveThumbnailEnabled
    ) {
        self.deviceKey = deviceKey
        self.hostname = hostname
        self.sunshineReady = sunshineReady
        self.sunshinePort = sunshinePort
        self.agentAuthKey = agentAuthKey
        self.securityPinRequired = securityPinRequired
        self.securityPinSalt = securityPinSalt
        self.securityPinHash = securityPinHash
        self.agentVersion = agentVersion
        self.liteConsoleFilesEnabled = liteConsoleFilesEnabled
        self.liteConsoleProcessesEnabled = liteConsoleProcessesEnabled
        self.liteConsoleTerminalEnabled = liteConsoleTerminalEnabled
        self.liveThumbnailEnabled = liveThumbnailEnabled
    }
}

public struct AgentPeerFeatureHandlers: Sendable {
    public var getClipboard: (@Sendable () async -> AgentClipboardDto)?
    public var setClipboard: (@Sendable (AgentClipboardSetRequestDto) async -> AgentClipboardSetResponseDto)?
    public var resolveUploadDirectory: (@Sendable () async -> URL)?
    public var getDisplayState: (@Sendable () async -> AgentDisplayStateDto)?
    public var applyDisplayMode: (@Sendable (AgentDisplayApplyRequestDto) async -> AgentDisplayApplyResultDto)?
    public var restoreDisplayMode: (@Sendable () async -> AgentDisplayApplyResultDto)?
    public var setPrivacyScreen: (@Sendable (Bool) async -> AgentPrivacyResultDto)?
    public var getPrivacyBackground: (@Sendable () async -> AgentPrivacyBackgroundInfoDto)?
    public var setPrivacyBackground: (@Sendable (_ fileName: String, _ data: Data, _ sha256: String, _ fitMode: String) async -> AgentPrivacyBackgroundResultDto)?
    public var clearPrivacyBackground: (@Sendable () async -> AgentPrivacyBackgroundResultDto)?
    public var getPrivacyTheme: (@Sendable () async -> PrivacyThemeConfigDto)?
    public var setPrivacyTheme: (@Sendable (PrivacyThemeUpdateRequestDto) async -> PrivacyThemeResultDto)?
    public var getPrivacySecurity: (@Sendable () async -> PrivacySecuritySettingsDto)?
    public var setPrivacySecurity: (@Sendable (PrivacySecurityUpdateRequestDto) async -> PrivacySecurityResultDto)?
    public var executePowerAction: (@Sendable (String) async -> AgentPowerResultDto)?
    public var onSessionEnded: (@Sendable (String) async -> Void)?
    public var liteConsoleBackend: (any AgentLiteConsoleBackendProtocol)?

    public init(
        getClipboard: (@Sendable () async -> AgentClipboardDto)? = nil,
        setClipboard: (@Sendable (AgentClipboardSetRequestDto) async -> AgentClipboardSetResponseDto)? = nil,
        resolveUploadDirectory: (@Sendable () async -> URL)? = nil,
        getDisplayState: (@Sendable () async -> AgentDisplayStateDto)? = nil,
        applyDisplayMode: (@Sendable (AgentDisplayApplyRequestDto) async -> AgentDisplayApplyResultDto)? = nil,
        restoreDisplayMode: (@Sendable () async -> AgentDisplayApplyResultDto)? = nil,
        setPrivacyScreen: (@Sendable (Bool) async -> AgentPrivacyResultDto)? = nil,
        getPrivacyBackground: (@Sendable () async -> AgentPrivacyBackgroundInfoDto)? = nil,
        setPrivacyBackground: (@Sendable (_ fileName: String, _ data: Data, _ sha256: String, _ fitMode: String) async -> AgentPrivacyBackgroundResultDto)? = nil,
        clearPrivacyBackground: (@Sendable () async -> AgentPrivacyBackgroundResultDto)? = nil,
        getPrivacyTheme: (@Sendable () async -> PrivacyThemeConfigDto)? = nil,
        setPrivacyTheme: (@Sendable (PrivacyThemeUpdateRequestDto) async -> PrivacyThemeResultDto)? = nil,
        getPrivacySecurity: (@Sendable () async -> PrivacySecuritySettingsDto)? = nil,
        setPrivacySecurity: (@Sendable (PrivacySecurityUpdateRequestDto) async -> PrivacySecurityResultDto)? = nil,
        executePowerAction: (@Sendable (String) async -> AgentPowerResultDto)? = nil,
        onSessionEnded: (@Sendable (String) async -> Void)? = nil,
        liteConsoleBackend: (any AgentLiteConsoleBackendProtocol)? = nil
    ) {
        self.getClipboard = getClipboard
        self.setClipboard = setClipboard
        self.resolveUploadDirectory = resolveUploadDirectory
        self.getDisplayState = getDisplayState
        self.applyDisplayMode = applyDisplayMode
        self.restoreDisplayMode = restoreDisplayMode
        self.setPrivacyScreen = setPrivacyScreen
        self.getPrivacyBackground = getPrivacyBackground
        self.setPrivacyBackground = setPrivacyBackground
        self.clearPrivacyBackground = clearPrivacyBackground
        self.getPrivacyTheme = getPrivacyTheme
        self.setPrivacyTheme = setPrivacyTheme
        self.getPrivacySecurity = getPrivacySecurity
        self.setPrivacySecurity = setPrivacySecurity
        self.executePowerAction = executePowerAction
        self.onSessionEnded = onSessionEnded
        self.liteConsoleBackend = liteConsoleBackend
    }
}

public typealias AgentSubmitPinHandler = @Sendable (_ pin: String, _ clientName: String, _ remoteIp: String?) async -> (success: Bool, message: String, errorCode: String?)

/// Lightweight HTTP/1.1 TCP server implementing all `/agent/v1/*` endpoints with HMAC-SHA256
/// verification, replay protection, and streaming file upload (<= 200MB) with SHA-256 check.
public final class AgentPeerServer: @unchecked Sendable {
    private static let maxHeaderBytes = 8192
    private static let maxBodyBytes = 32 * 1024
    private static let maxClipboardBodyBytes = 12 * 1024 * 1024
    private static let maxUploadBytes: Int64 = 200 * 1024 * 1024
    private static let maxEventSubscribers = 16
    private static let eventSubscriberQueueCapacity = 64
    private static let maxTerminalSessions = 4
    private static let emptyBodySha256Hex = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"

    private struct EventSubscriberEntry: Sendable {
        let id: UUID
        let fd: Int32
        let continuation: AsyncStream<AgentEventEnvelopeDto>.Continuation
    }

    private let getState: @Sendable () -> AgentPeerServerState
    private let submitPinCallback: AgentSubmitPinHandler
    private let featureHandlers: AgentPeerFeatureHandlers
    public let sessionTracker: PeerSessionLeaseTracker
    public let consoleAuth: ConsoleAuthManager
    public let chunkedUploadManager: ChunkedUploadManager
    private let hmacAuth = AgentHmacAuth()

    private let stateLock = NSLock()
    private var listenFd: Int32 = -1
    private var _boundPort: Int = 0
    private var isRunning = false
    private var eventSubscribers: [UUID: EventSubscriberEntry] = [:]
    private var eventSequence: Int64 = 0
    private var activeTerminalSessions: Int = 0
    private var _eventHeartbeatInterval: TimeInterval = 15.0
    private let acceptQueue = DispatchQueue(label: "com.remotedesk.agentpeerserver.accept", qos: .userInitiated)

    public var boundPort: Int {
        stateLock.lock()
        defer { stateLock.unlock() }
        return _boundPort
    }

    public var eventSubscriberCount: Int {
        stateLock.lock()
        defer { stateLock.unlock() }
        return eventSubscribers.count
    }

    public var eventHeartbeatInterval: TimeInterval {
        get {
            stateLock.lock()
            defer { stateLock.unlock() }
            return _eventHeartbeatInterval
        }
        set {
            stateLock.lock()
            _eventHeartbeatInterval = max(0.05, newValue)
            stateLock.unlock()
        }
    }

    @discardableResult
    public func publishEvent(
        eventType: String,
        intrusion: PrivacyIntrusionEventDto? = nil,
        payloadJson: String? = nil,
        occurredAtUtc: Int64? = nil
    ) -> AgentEventEnvelopeDto {
        let sanitizedType = eventType
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "\r", with: "")
            .replacingOccurrences(of: "\n", with: "")
        let resolvedType = sanitizedType.isEmpty ? "event" : sanitizedType
        let state = getState()
        let ts = (occurredAtUtc ?? 0) > 0 ? occurredAtUtc! : Int64(Date().timeIntervalSince1970)

        let (seq, subscribers): (Int64, [EventSubscriberEntry]) = stateLock.withLock {
            eventSequence += 1
            return (eventSequence, Array(eventSubscribers.values))
        }

        let envelope = AgentEventEnvelopeDto(
            sequence: seq,
            eventType: resolvedType,
            occurredAtUtc: ts,
            deviceKey: state.deviceKey,
            intrusion: intrusion,
            payloadJson: payloadJson
        )
        for sub in subscribers {
            _ = sub.continuation.yield(envelope)
        }
        return envelope
    }

    @discardableResult
    public func publishPrivacyIntrusionEvent(_ intrusion: PrivacyIntrusionEventDto) -> AgentEventEnvelopeDto {
        publishEvent(
            eventType: intrusion.eventType,
            intrusion: intrusion,
            payloadJson: nil,
            occurredAtUtc: intrusion.occurredAtUtc
        )
    }

    public init(
        getState: @escaping @Sendable () -> AgentPeerServerState,
        submitPinCallback: @escaping AgentSubmitPinHandler,
        featureHandlers: AgentPeerFeatureHandlers = AgentPeerFeatureHandlers(),
        sessionTracker: PeerSessionLeaseTracker = PeerSessionLeaseTracker(),
        consoleAuth: ConsoleAuthManager = ConsoleAuthManager(),
        chunkedUploadManager: ChunkedUploadManager = ChunkedUploadManager()
    ) {
        self.getState = getState
        self.submitPinCallback = submitPinCallback
        self.featureHandlers = featureHandlers
        self.sessionTracker = sessionTracker
        self.consoleAuth = consoleAuth
        self.chunkedUploadManager = chunkedUploadManager
    }

    deinit {
        stop()
    }

    public func start(bindHost: String = "0.0.0.0", port: Int = AgentIpcConstants.defaultAgentPort) throws {
        stateLock.lock()
        if isRunning {
            stateLock.unlock()
            return
        }

        let isIPv6 = bindHost.contains(":")
        let fd = Darwin.socket(isIPv6 ? AF_INET6 : AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else {
            stateLock.unlock()
            throw RemoteDeskError.networkError("创建 AgentPeerServer TCP 套接字失败（errno \(errno)）。")
        }

        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))

        let bindResult: Int32
        if isIPv6 {
            var addr = sockaddr_in6()
            addr.sin6_len = UInt8(MemoryLayout<sockaddr_in6>.size)
            addr.sin6_family = sa_family_t(AF_INET6)
            addr.sin6_port = UInt16(port).bigEndian
            _ = bindHost.withCString { inet_pton(AF_INET6, $0, &addr.sin6_addr) }
            bindResult = withUnsafePointer(to: &addr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in6>.size))
                }
            }
        } else {
            var addr = sockaddr_in()
            addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
            addr.sin_family = sa_family_t(AF_INET)
            addr.sin_port = UInt16(port).bigEndian
            if bindHost == "0.0.0.0" {
                addr.sin_addr = in_addr(s_addr: INADDR_ANY.bigEndian)
            } else {
                _ = bindHost.withCString { inet_pton(AF_INET, $0, &addr.sin_addr) }
            }
            bindResult = withUnsafePointer(to: &addr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }

        guard bindResult == 0 else {
            let err = errno
            Darwin.close(fd)
            stateLock.unlock()
            throw RemoteDeskError.networkError("绑定端口 \(bindHost):\(port) 失败（errno \(err)）。")
        }

        guard Darwin.listen(fd, 64) == 0 else {
            let err = errno
            Darwin.close(fd)
            stateLock.unlock()
            throw RemoteDeskError.networkError("监听端口 \(port) 失败（errno \(err)）。")
        }

        // Retrieve actual bound port (crucial when port == 0).
        var actualPort = port
        if isIPv6 {
            var sin6 = sockaddr_in6()
            var len = socklen_t(MemoryLayout<sockaddr_in6>.size)
            if withUnsafeMutablePointer(to: &sin6, {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    getsockname(fd, $0, &len)
                }
            }) == 0 {
                actualPort = Int(UInt16(bigEndian: sin6.sin6_port))
            }
        } else {
            var sin = sockaddr_in()
            var len = socklen_t(MemoryLayout<sockaddr_in>.size)
            if withUnsafeMutablePointer(to: &sin, {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    getsockname(fd, $0, &len)
                }
            }) == 0 {
                actualPort = Int(UInt16(bigEndian: sin.sin_port))
            }
        }

        listenFd = fd
        _boundPort = actualPort
        isRunning = true
        stateLock.unlock()

        acceptQueue.async { [weak self] in
            self?.acceptLoop(listenFd: fd)
        }
    }

    public func stop() {
        stateLock.lock()
        let fd = listenFd
        listenFd = -1
        _boundPort = 0
        isRunning = false
        let activeSubs = Array(eventSubscribers.values)
        eventSubscribers.removeAll()
        stateLock.unlock()

        for sub in activeSubs {
            sub.continuation.finish()
            Darwin.shutdown(sub.fd, SHUT_RDWR)
        }

        if fd >= 0 {
            Darwin.shutdown(fd, SHUT_RDWR)
            Darwin.close(fd)
        }
    }

    private func acceptLoop(listenFd: Int32) {
        while true {
            var clientAddr = sockaddr_storage()
            var clientLen = socklen_t(MemoryLayout<sockaddr_storage>.size)
            let clientFd = withUnsafeMutablePointer(to: &clientAddr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    Darwin.accept(listenFd, $0, &clientLen)
                }
            }

            if clientFd < 0 {
                stateLock.lock()
                let stillRunning = isRunning
                stateLock.unlock()
                if !stillRunning { break }
                if errno == EINTR { continue }
                break
            }

            var noSigPipe: Int32 = 1
            setsockopt(clientFd, SOL_SOCKET, SO_NOSIGPIPE, &noSigPipe, socklen_t(MemoryLayout<Int32>.size))
            var tv = timeval(tv_sec: 120, tv_usec: 0)
            setsockopt(clientFd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
            setsockopt(clientFd, SOL_SOCKET, SO_SNDTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

            let remoteIp = extractIpString(from: &clientAddr)
            Task.detached { [weak self] in
                defer { Darwin.close(clientFd) }
                await self?.handleConnection(fd: clientFd, remoteIp: remoteIp)
            }
        }
    }

    private func handleConnection(fd: Int32, remoteIp: String?) async {
        let reader = SocketBufferedReader(fd: fd)
        guard let headerData = reader.readUntilCRLFCRLF(maxBytes: Self.maxHeaderBytes), !headerData.isEmpty,
              let headerText = String(data: headerData, encoding: .utf8) ?? String(data: headerData, encoding: .ascii) else {
            return
        }

        let lines = headerText.components(separatedBy: "\r\n")
        guard let requestLine = lines.first, !requestLine.isEmpty else {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: ErrorPayload(error: "BAD_REQUEST", message: "无效的 HTTP 请求。"))
            return
        }

        let parts = requestLine.split(separator: " ", maxSplits: 2, omittingEmptySubsequences: true)
        guard parts.count >= 2 else {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: ErrorPayload(error: "BAD_REQUEST", message: "请求行格式无效。"))
            return
        }

        let method = String(parts[0]).uppercased()
        let rawTarget = String(parts[1])
        let path: String
        let queryParams: [String: String]
        if let qIdx = rawTarget.firstIndex(of: "?") {
            path = String(rawTarget[..<qIdx])
            queryParams = Self.parseQueryParams(String(rawTarget[rawTarget.index(after: qIdx)...]))
        } else {
            path = rawTarget
            queryParams = [:]
        }

        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            if line.isEmpty { continue }
            guard let colon = line.firstIndex(of: ":") else { continue }
            let key = String(line[..<colon]).trimmingCharacters(in: .whitespaces).lowercased()
            let val = String(line[line.index(after: colon)...]).trimmingCharacters(in: .whitespaces)
            headers[key] = val
        }

        let state = getState()
        guard let authKey = state.agentAuthKey, !authKey.isEmpty else {
            writeJsonResponse(fd: fd, status: 401, reason: "Unauthorized", payload: ErrorPayload(error: "AGENT_UNCONFIGURED", message: "被控节点尚未绑定同账号认证密钥。"))
            return
        }

        if method == "GET" && path == "/agent/v1/events" {
            await handleEventStream(fd: fd, headers: headers, authKey: authKey, path: path)
            return
        }

        if method == "GET" && path == "/agent/v1/terminal/ws" {
            await handleTerminalWebSocket(
                fd: fd,
                reader: reader,
                headers: headers,
                queryParams: queryParams,
                authKey: authKey,
                state: state
            )
            return
        }

        if method == "POST" && path == "/agent/v1/files/upload" {
            await handleFileUpload(fd: fd, reader: reader, headers: headers, authKey: authKey, path: path)
            return
        }

        if method == "PUT" && path == "/agent/v1/files/upload/chunk" {
            await handleChunkedUploadChunk(
                fd: fd,
                reader: reader,
                headers: headers,
                queryParams: queryParams,
                authKey: authKey,
                state: state
            )
            return
        }

        if method == "POST" && path == "/agent/v1/privacy/background" {
            await handlePrivacyBackgroundUpload(fd: fd, reader: reader, headers: headers, authKey: authKey, path: path)
            return
        }

        let maxAllowedBody = (method == "POST" && path == "/agent/v1/clipboard")
            ? Self.maxClipboardBodyBytes
            : Self.maxBodyBytes

        var contentLength = 0
        if let rawLen = headers["content-length"] {
            guard let parsedLen = Int(rawLen), parsedLen >= 0, parsedLen <= maxAllowedBody else {
                writeJsonResponse(fd: fd, status: 413, reason: "Payload Too Large", payload: ErrorPayload(error: "PAYLOAD_TOO_LARGE", message: "请求体过大或长度无效。"))
                return
            }
            contentLength = parsedLen
        }

        let body: Data
        if contentLength > 0 {
            guard let exact = reader.readExact(count: contentLength) else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: ErrorPayload(error: "INCOMPLETE_BODY", message: "请求体读取不完整。"))
                return
            }
            body = exact
        } else {
            body = Data()
        }

        guard verifyHeaders(headers: headers, authKey: authKey, method: method, path: path, bodyHashHex: nil, body: body) else {
            writeJsonResponse(fd: fd, status: 401, reason: "Unauthorized", payload: ErrorPayload(error: "INVALID_SIGNATURE", message: "同账号签名校验失败或已过期。"))
            return
        }

        let decoder = JSONDecoder()

        if method == "GET" && (path == "/agent/v1/info" || path == "/agent/v1/status") {
            let snap = sessionTracker.getSnapshot()
            let info = AgentPeerInfoDto(
                deviceKey: state.deviceKey,
                hostname: state.hostname,
                sunshineReady: state.sunshineReady,
                sunshinePort: state.sunshinePort,
                securityPinRequired: state.securityPinRequired,
                agentVersion: state.agentVersion ?? AgentIpcConstants.agentVersion,
                isBeingControlled: snap.isBeingControlled,
                isControllingOther: snap.isControllingOther,
                controlledByName: snap.controlledByName,
                supportsLiteConsole: true,
                liteConsoleFilesEnabled: state.liteConsoleFilesEnabled,
                liteConsoleProcessesEnabled: state.liteConsoleProcessesEnabled,
                liteConsoleTerminalEnabled: state.liteConsoleTerminalEnabled,
                liveThumbnailEnabled: state.liveThumbnailEnabled,
                consolePinRequired: state.securityPinRequired
            )
            writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: info)
            return
        }

        if method == "POST" && path == "/agent/v1/session/claim" {
            guard let req = try? decoder.decode(AgentSessionClaimRequestDto.self, from: body),
                  !req.sessionId.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentSessionClaimResponseDto(ok: false, error: "INVALID_SESSION", message: "远控会话标识无效。"))
                return
            }
            let decision = sessionTracker.tryClaim(
                sessionId: req.sessionId,
                controllerDeviceKey: req.controllerDeviceKey,
                controllerName: req.controllerName
            )
            writeJsonResponse(
                fd: fd,
                status: decision.ok ? 200 : 409,
                reason: decision.ok ? "OK" : "Conflict",
                payload: AgentSessionClaimResponseDto(ok: decision.ok, error: decision.errorCode, message: decision.message)
            )
            return
        }

        if method == "POST" && path == "/agent/v1/session/release" {
            var releasedSessionId: String? = nil
            if let req = try? decoder.decode(AgentSessionReleaseRequestDto.self, from: body) {
                let sid = req.sessionId.trimmingCharacters(in: .whitespacesAndNewlines)
                if sessionTracker.release(sessionId: sid) {
                    releasedSessionId = sid
                }
            }
            if let releasedSessionId, !sessionTracker.getSnapshot().isBeingControlled {
                if let onEnded = featureHandlers.onSessionEnded {
                    await onEnded(releasedSessionId)
                } else {
                    if let setPrivacy = featureHandlers.setPrivacyScreen {
                        _ = await setPrivacy(false)
                    }
                    if let restoreDisplay = featureHandlers.restoreDisplayMode {
                        _ = await restoreDisplay()
                    }
                }
            }
            writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: AgentSessionClaimResponseDto(ok: true, error: nil, message: "已释放远控会话。"))
            return
        }

        if method == "POST" && path == "/agent/v1/pair" {
            let snap = sessionTracker.getSnapshot()
            if snap.isControllingOther {
                writeJsonResponse(fd: fd, status: 409, reason: "Conflict", payload: AgentPairResponseDto(ok: false, error: "HOST_IS_CONTROLLING", message: "目标设备当前正在远控其他设备，暂不可被远控。"))
                return
            }
            if snap.isBeingControlled {
                writeJsonResponse(fd: fd, status: 409, reason: "Conflict", payload: AgentPairResponseDto(ok: false, error: "HOST_BEING_CONTROLLED", message: "目标设备当前正被「\(snap.controlledByName ?? "其他设备")」远控，暂不可配对或连接。"))
                return
            }

            guard let pairReq = try? decoder.decode(AgentPairRequestDto.self, from: body) else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentPairResponseDto(ok: false, error: "INVALID_PIN", message: "PIN 码必须为 4 位数字。"))
                return
            }
            let trimmedPin = pairReq.pin.trimmingCharacters(in: .whitespacesAndNewlines)
            guard trimmedPin.count == 4 && trimmedPin.unicodeScalars.allSatisfy({ $0.value >= 0x30 && $0.value <= 0x39 }) else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentPairResponseDto(ok: false, error: "INVALID_PIN", message: "PIN 码必须为 4 位数字。"))
                return
            }

            if state.securityPinRequired {
                guard let providedSecPin = pairReq.securityPin, !providedSecPin.isEmpty else {
                    writeJsonResponse(fd: fd, status: 403, reason: "Forbidden", payload: AgentPairResponseDto(ok: false, error: "SECURITY_PIN_REQUIRED", message: "目标电脑已开启独立安全密码验证，请输入安全密码。"))
                    return
                }
                guard SecurityPinHasher.verifyPin(providedSecPin, saltHex: state.securityPinSalt, expectedHashHex: state.securityPinHash) else {
                    writeJsonResponse(fd: fd, status: 403, reason: "Forbidden", payload: AgentPairResponseDto(ok: false, error: "INVALID_SECURITY_PIN", message: "独立安全密码错误，请核对后重试。"))
                    return
                }
            }

            let (ok, msg, errCode) = await submitPinCallback(trimmedPin, pairReq.clientName, remoteIp)
            if ok {
                writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: AgentPairResponseDto(ok: true, error: nil, message: msg))
            } else {
                writeJsonResponse(fd: fd, status: 502, reason: "Bad Gateway", payload: AgentPairResponseDto(ok: false, error: errCode ?? "SUNSHINE_PAIR_FAILED", message: msg))
            }
            return
        }

        if method == "GET" && path == "/agent/v1/clipboard" {
            guard let handler = featureHandlers.getClipboard else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: ErrorPayload(error: "NOT_IMPLEMENTED", message: "当前节点未启用剪贴板协同。"))
                return
            }
            let clip = await handler()
            writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: clip)
            return
        }

        if method == "POST" && path == "/agent/v1/clipboard" {
            guard let handler = featureHandlers.setClipboard else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: AgentClipboardSetResponseDto(ok: false, error: "NOT_IMPLEMENTED", message: "当前节点未启用剪贴板协同。"))
                return
            }
            guard let clipReq = try? decoder.decode(AgentClipboardSetRequestDto.self, from: body),
                  clipReq.kind == "text" || clipReq.kind == "image" else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentClipboardSetResponseDto(ok: false, error: "INVALID_CLIPBOARD", message: "无效的剪贴板数据类型。"))
                return
            }
            let res = await handler(clipReq)
            writeJsonResponse(fd: fd, status: res.ok ? 200 : 400, reason: res.ok ? "OK" : "Bad Request", payload: res)
            return
        }

        if method == "GET" && path == "/agent/v1/display" {
            guard let handler = featureHandlers.getDisplayState else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: ErrorPayload(error: "NOT_IMPLEMENTED", message: "当前节点不支持显示器控制。"))
                return
            }
            let display = await handler()
            writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: display)
            return
        }

        if method == "POST" && path == "/agent/v1/display/apply" {
            guard let handler = featureHandlers.applyDisplayMode else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: AgentDisplayApplyResultDto(ok: false, changed: false, error: "NOT_IMPLEMENTED", message: "当前节点不支持分辨率自动匹配。"))
                return
            }
            guard let req = try? decoder.decode(AgentDisplayApplyRequestDto.self, from: body),
                  req.width > 0 && req.height > 0 && req.refreshRate > 0 else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentDisplayApplyResultDto(ok: false, changed: false, error: "INVALID_DISPLAY_MODE", message: "分辨率或刷新率参数无效。"))
                return
            }
            let res = await handler(req)
            writeJsonResponse(fd: fd, status: res.ok ? 200 : 500, reason: res.ok ? "OK" : "Internal Server Error", payload: res)
            return
        }

        if method == "POST" && path == "/agent/v1/display/restore" {
            guard let handler = featureHandlers.restoreDisplayMode else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: AgentDisplayApplyResultDto(ok: false, changed: false, error: "NOT_IMPLEMENTED", message: "当前节点不支持分辨率还原。"))
                return
            }
            let res = await handler()
            writeJsonResponse(fd: fd, status: res.ok ? 200 : 500, reason: res.ok ? "OK" : "Internal Server Error", payload: res)
            return
        }

        if method == "POST" && path == "/agent/v1/privacy" {
            guard let handler = featureHandlers.setPrivacyScreen else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: AgentPrivacyResultDto(ok: false, enabled: false, error: "NOT_IMPLEMENTED", message: "当前节点不支持防窥黑屏。"))
                return
            }
            guard let req = try? decoder.decode(AgentPrivacyRequestDto.self, from: body) else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentPrivacyResultDto(ok: false, enabled: false, error: "INVALID_REQUEST", message: "防窥黑屏参数无效。"))
                return
            }
            let res = await handler(req.enabled)
            writeJsonResponse(fd: fd, status: res.ok ? 200 : 400, reason: res.ok ? "OK" : "Bad Request", payload: res)
            return
        }

        if method == "GET" && path == "/agent/v1/privacy/background" {
            guard let handler = featureHandlers.getPrivacyBackground else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentPrivacyBackgroundInfoDto(
                        supported: false,
                        hasBackground: false,
                        error: "NOT_IMPLEMENTED",
                        message: "当前节点不支持自定义防窥背景。"
                    )
                )
                return
            }
            let info = await handler()
            let status: Int
            let reason: String
            if info.supported {
                status = 200
                reason = "OK"
            } else if info.error == PrivacyBackgroundStore.errorLinuxUnsupported || info.error == "NOT_IMPLEMENTED" {
                status = 501
                reason = "Not Implemented"
            } else {
                status = 200
                reason = "OK"
            }
            writeJsonResponse(fd: fd, status: status, reason: reason, payload: info)
            return
        }

        if method == "DELETE" && path == "/agent/v1/privacy/background" {
            guard let handler = featureHandlers.clearPrivacyBackground else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentPrivacyBackgroundResultDto(
                        ok: false,
                        hasBackground: false,
                        error: "NOT_IMPLEMENTED",
                        message: "当前节点不支持自定义防窥背景。"
                    )
                )
                return
            }
            let res = await handler()
            let (status, reason) = Self.mapPrivacyBackgroundStatusCode(res)
            writeJsonResponse(fd: fd, status: status, reason: reason, payload: res)
            return
        }

        if method == "GET" && path == "/agent/v1/privacy/theme" {
            guard let handler = featureHandlers.getPrivacyTheme else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: PrivacyThemeConfigDto(
                        supported: false,
                        error: "NOT_IMPLEMENTED",
                        message: "当前节点不支持动态伪装主题配置。"
                    )
                )
                return
            }
            let theme = await handler()
            writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: theme)
            return
        }

        if method == "PUT" && path == "/agent/v1/privacy/theme" {
            guard let handler = featureHandlers.setPrivacyTheme else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: PrivacyThemeResultDto(
                        ok: false,
                        theme: nil,
                        error: "NOT_IMPLEMENTED",
                        message: "当前节点不支持动态伪装主题配置。"
                    )
                )
                return
            }
            guard let req = try? decoder.decode(PrivacyThemeUpdateRequestDto.self, from: body) else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: PrivacyThemeResultDto(
                        ok: false,
                        theme: nil,
                        error: "INVALID_REQUEST",
                        message: "防窥主题配置 JSON 无效或包含不支持的模式值。"
                    )
                )
                return
            }
            let res = await handler(req)
            let (status, reason) = Self.mapPrivacyFeatureStatusCode(ok: res.ok, error: res.error)
            writeJsonResponse(fd: fd, status: status, reason: reason, payload: res)
            return
        }

        if method == "GET" && path == "/agent/v1/privacy/security" {
            guard let handler = featureHandlers.getPrivacySecurity else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: PrivacySecuritySettingsDto(
                        supported: false,
                        error: "NOT_IMPLEMENTED",
                        message: "当前节点不支持防窥入侵安全设置。"
                    )
                )
                return
            }
            let settings = await handler()
            writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: settings)
            return
        }

        if method == "PUT" && path == "/agent/v1/privacy/security" {
            guard let handler = featureHandlers.setPrivacySecurity else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: PrivacySecurityResultDto(
                        ok: false,
                        settings: nil,
                        error: "NOT_IMPLEMENTED",
                        message: "当前节点不支持防窥入侵安全设置。"
                    )
                )
                return
            }
            guard let req = try? decoder.decode(PrivacySecurityUpdateRequestDto.self, from: body) else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: PrivacySecurityResultDto(
                        ok: false,
                        settings: nil,
                        error: "INVALID_REQUEST",
                        message: "防窥安全设置 JSON 无效。"
                    )
                )
                return
            }
            let res = await handler(req)
            let (status, reason) = Self.mapPrivacyFeatureStatusCode(ok: res.ok, error: res.error)
            writeJsonResponse(fd: fd, status: status, reason: reason, payload: res)
            return
        }

        if method == "POST" && path == "/agent/v1/power" {
            let req = try? decoder.decode(AgentPowerRequestDto.self, from: body)
            let action = req?.action.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
            guard ["lock", "restart", "shutdown", "cancel_shutdown"].contains(action) else {
                writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentPowerResultDto(ok: false, action: req?.action ?? "", error: "INVALID_POWER_ACTION", message: "不支持的电源操作类型。"))
                return
            }
            guard let handler = featureHandlers.executePowerAction else {
                writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: AgentPowerResultDto(ok: false, action: action, error: "NOT_IMPLEMENTED", message: "当前节点未启用远程电源控制。"))
                return
            }
            let res = await handler(action)
            writeJsonResponse(fd: fd, status: res.ok ? 200 : 500, reason: res.ok ? "OK" : "Internal Server Error", payload: res)
            return
        }

        // MARK: - Phase 2 Lite Console Routes

        if method == "POST" && path == "/agent/v1/console/auth" {
            let req = try? decoder.decode(AgentConsoleAuthRequestDto.self, from: body)
            let (status, resp) = consoleAuth.authenticate(
                securityPinRequired: state.securityPinRequired,
                securityPinSalt: state.securityPinSalt,
                securityPinHash: state.securityPinHash,
                request: req
            )
            writeJsonResponse(fd: fd, status: status, reason: Self.httpReason(for: status), payload: resp)
            return
        }

        if method == "GET" && path == "/agent/v1/metrics" {
            guard let backend = featureHandlers.liteConsoleBackend else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentMetricsResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.notImplemented,
                        error: LiteConsoleErrorCodes.notImplemented,
                        message: "当前节点未实现实时硬件指标采集。"
                    )
                )
                return
            }
            var res = await backend.getMetrics()
            if res.ok {
                res.metrics = LiteConsolePolicy.sanitizeHardwareMetrics(res.metrics)
                writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: res)
            } else {
                let code = Self.statusCodeForLiteConsoleError(res.errorCode ?? res.error, fallback: 500)
                writeJsonResponse(fd: fd, status: code, reason: Self.httpReason(for: code), payload: res)
            }
            return
        }

        if method == "GET" && path == "/agent/v1/preview/thumbnail" {
            if !state.liveThumbnailEnabled {
                writeJsonResponse(
                    fd: fd,
                    status: 423,
                    reason: "Locked",
                    payload: AgentThumbnailBlockedDto(
                        blockedReason: ThumbnailBlockedReasons.disabled,
                        message: "被控端已关闭桌面实时缩略图。"
                    )
                )
                return
            }
            guard let backend = featureHandlers.liteConsoleBackend else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentLiteConsoleErrorDto(
                        errorCode: LiteConsoleErrorCodes.notImplemented,
                        message: "当前节点未实现桌面实时缩略图。"
                    )
                )
                return
            }
            let maxWidth = LiteConsolePolicy.normalizeThumbnailMaxWidth(queryParams["maxWidth"].flatMap(Int.init))
            let quality = LiteConsolePolicy.normalizeThumbnailQuality(queryParams["quality"].flatMap(Int.init))
            let result = await backend.captureThumbnail(maxWidth: maxWidth, quality: quality)
            if let reason = result.blockedReason {
                writeJsonResponse(
                    fd: fd,
                    status: 423,
                    reason: "Locked",
                    payload: AgentThumbnailBlockedDto(
                        blockedReason: reason,
                        message: result.message ?? "当前无法截取桌面实时缩略图。"
                    )
                )
                return
            }
            if result.ok, let jpeg = result.jpegBytes, !jpeg.isEmpty {
                let header = "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: image/jpeg\r\n" +
                    "Cache-Control: no-store\r\n" +
                    "\(LiteConsoleHeaders.thumbnailWidth): \(result.width)\r\n" +
                    "\(LiteConsoleHeaders.thumbnailHeight): \(result.height)\r\n" +
                    "Content-Length: \(jpeg.count)\r\n" +
                    "Connection: close\r\n\r\n"
                var full = Data(header.utf8)
                full.append(jpeg)
                writeAll(fd: fd, data: full)
                return
            }
            let code = Self.statusCodeForLiteConsoleError(result.errorCode, fallback: 500)
            writeJsonResponse(
                fd: fd,
                status: code,
                reason: Self.httpReason(for: code),
                payload: AgentLiteConsoleErrorDto(
                    errorCode: result.errorCode ?? "THUMBNAIL_FAILED",
                    message: result.message ?? "截取桌面实时缩略图失败。"
                )
            )
            return
        }

        if method == "GET" && path == "/agent/v1/files/list" {
            guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleFilesEnabled, featureName: "远程文件管理") else { return }
            guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }
            guard let backend = featureHandlers.liteConsoleBackend else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentFileListResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.notImplemented,
                        error: LiteConsoleErrorCodes.notImplemented,
                        message: "当前节点未实现远程文件浏览。"
                    )
                )
                return
            }
            let pathCheck = LiteConsolePolicy.validateRequestedPath(queryParams["path"])
            guard pathCheck.ok else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: AgentFileListResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.invalidPath,
                        error: LiteConsoleErrorCodes.invalidPath,
                        message: pathCheck.error ?? "目录路径无效。"
                    )
                )
                return
            }
            let res = await backend.listFiles(path: pathCheck.normalizedPath)
            let code = res.ok ? 200 : Self.statusCodeForLiteConsoleError(res.errorCode ?? res.error, fallback: 500)
            writeJsonResponse(fd: fd, status: code, reason: Self.httpReason(for: code), payload: res)
            return
        }

        if method == "POST" && path == "/agent/v1/files/upload/init" {
            guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleFilesEnabled, featureName: "远程文件管理") else { return }
            guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }
            let req = try? decoder.decode(AgentChunkedUploadInitRequestDto.self, from: body)
            let defaultDir: String
            if let resolver = featureHandlers.resolveUploadDirectory {
                defaultDir = await resolver().path
            } else {
                defaultDir = AgentIpcConstants.getDefaultDownloadsReceiveDirectory().path
            }
            let (status, resp) = chunkedUploadManager.initUpload(request: req, defaultDestinationDir: defaultDir)
            writeJsonResponse(fd: fd, status: status, reason: Self.httpReason(for: status), payload: resp)
            return
        }

        if method == "POST" && path == "/agent/v1/files/upload/commit" {
            guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleFilesEnabled, featureName: "远程文件管理") else { return }
            guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }
            guard let req = try? decoder.decode(AgentChunkedUploadCommitRequestDto.self, from: body),
                  !req.uploadId.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: AgentChunkedUploadCommitResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.invalidRequest,
                        error: LiteConsoleErrorCodes.invalidRequest,
                        message: "缺少有效的 uploadId。"
                    )
                )
                return
            }
            guard let backend = featureHandlers.liteConsoleBackend else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentChunkedUploadCommitResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.notImplemented,
                        error: LiteConsoleErrorCodes.notImplemented,
                        message: "当前节点未实现分片文件落盘。"
                    )
                )
                return
            }
            let assembly = chunkedUploadManager.assembleAndVerify(uploadId: req.uploadId)
            guard assembly.ok, let assembledURL = assembly.assembledFileURL, let meta = assembly.meta else {
                let code = assembly.statusCode
                writeJsonResponse(
                    fd: fd,
                    status: code,
                    reason: Self.httpReason(for: code),
                    payload: AgentChunkedUploadCommitResponseDto(
                        ok: false,
                        errorCode: assembly.errorCode,
                        error: assembly.errorCode,
                        message: assembly.message
                    )
                )
                return
            }
            let commitRes = await backend.commitUploadedFile(
                stagedFilePath: assembledURL.path,
                destinationDir: meta.destinationDir,
                sanitizedFileName: meta.sanitizedFileName,
                sha256Hex: meta.sha256,
                sizeBytes: meta.totalBytes,
                overwrite: meta.overwrite
            )
            if commitRes.ok {
                chunkedUploadManager.cleanupUpload(uploadId: meta.uploadId)
                writeJsonResponse(fd: fd, status: 200, reason: "OK", payload: commitRes)
            } else {
                try? FileManager.default.removeItem(at: assembledURL)
                let code = Self.statusCodeForLiteConsoleError(commitRes.errorCode ?? commitRes.error, fallback: 500)
                writeJsonResponse(fd: fd, status: code, reason: Self.httpReason(for: code), payload: commitRes)
            }
            return
        }

        if method == "GET" && path == "/agent/v1/files/download" {
            guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleFilesEnabled, featureName: "远程文件管理") else { return }
            guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }
            await handleFileDownload(fd: fd, headers: headers, queryParams: queryParams)
            return
        }

        if method == "GET" && path == "/agent/v1/processes" {
            guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleProcessesEnabled, featureName: "远程进程管理") else { return }
            guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }
            guard let backend = featureHandlers.liteConsoleBackend else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentProcessListResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.notImplemented,
                        error: LiteConsoleErrorCodes.notImplemented,
                        message: "当前节点未实现远程进程列表。"
                    )
                )
                return
            }
            let res = await backend.listProcesses()
            let code = res.ok ? 200 : Self.statusCodeForLiteConsoleError(res.errorCode ?? res.error, fallback: 500)
            writeJsonResponse(fd: fd, status: code, reason: Self.httpReason(for: code), payload: res)
            return
        }

        if method == "POST" && path == "/agent/v1/processes/kill" {
            guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleProcessesEnabled, featureName: "远程进程管理") else { return }
            guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }
            guard let req = try? decoder.decode(AgentProcessKillRequestDto.self, from: body) else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: AgentProcessKillResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.invalidRequest,
                        error: LiteConsoleErrorCodes.invalidRequest,
                        message: "终止进程请求参数无效。"
                    )
                )
                return
            }
            if LiteConsolePolicy.isProtectedPid(req.pid, selfPid: Int(getpid())) {
                writeJsonResponse(
                    fd: fd,
                    status: 403,
                    reason: "Forbidden",
                    payload: AgentProcessKillResponseDto(
                        ok: false,
                        pid: req.pid,
                        errorCode: LiteConsoleErrorCodes.protectedProcess,
                        error: LiteConsoleErrorCodes.protectedProcess,
                        message: "禁止终止受保护的系统或远控核心进程（PID \(req.pid)）。"
                    )
                )
                return
            }
            guard let backend = featureHandlers.liteConsoleBackend else {
                writeJsonResponse(
                    fd: fd,
                    status: 501,
                    reason: "Not Implemented",
                    payload: AgentProcessKillResponseDto(
                        ok: false,
                        pid: req.pid,
                        errorCode: LiteConsoleErrorCodes.notImplemented,
                        error: LiteConsoleErrorCodes.notImplemented,
                        message: "当前节点未实现远程进程终止。"
                    )
                )
                return
            }
            let res = await backend.killProcess(pid: req.pid, force: req.force)
            let code = res.ok ? 200 : Self.statusCodeForLiteConsoleError(res.errorCode ?? res.error, fallback: 500)
            writeJsonResponse(fd: fd, status: code, reason: Self.httpReason(for: code), payload: res)
            return
        }

        writeJsonResponse(fd: fd, status: 404, reason: "Not Found", payload: ErrorPayload(error: "NOT_FOUND", message: "未知的节点控制接口。"))
    }

    private func handleFileUpload(
        fd: Int32,
        reader: SocketBufferedReader,
        headers: [String: String],
        authKey: String,
        path: String
    ) async {
        guard let rawLen = headers["content-length"],
              let contentLength = Int64(rawLen), contentLength >= 0 else {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentFileUploadResultDto(ok: false, error: "INVALID_LENGTH", message: "缺少有效的 Content-Length 请求头。"))
            return
        }

        if contentLength > Self.maxUploadBytes {
            writeJsonResponse(fd: fd, status: 413, reason: "Payload Too Large", payload: AgentFileUploadResultDto(ok: false, error: "FILE_TOO_LARGE", message: "单文件大小不能超过 200 MB。"))
            return
        }

        guard let encodedName = headers[AgentHmacAuth.headerFileName.lowercased()],
              let rawDeclaredSha = headers[AgentHmacAuth.headerFileSha256.lowercased()] else {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentFileUploadResultDto(ok: false, error: "MISSING_FILE_HEADERS", message: "缺少文件名或 SHA-256 校验头。"))
            return
        }

        let sanitizedName: String
        do {
            guard let nameBytes = Data(base64Encoded: encodedName.trimmingCharacters(in: .whitespacesAndNewlines)),
                  let decodedName = String(data: nameBytes, encoding: .utf8) else {
                throw RemoteDeskError.validationError("文件名 Base64 无效。")
            }
            sanitizedName = try FileTransferPathHelper.sanitizeFileName(decodedName)
        } catch {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentFileUploadResultDto(ok: false, error: "INVALID_FILENAME", message: "文件名编码或路径格式无效。"))
            return
        }

        let declaredSha256 = rawDeclaredSha.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard CryptoHexHelpers.isLowerHex(declaredSha256, expectedLength: 64) else {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentFileUploadResultDto(ok: false, error: "INVALID_SHA256", message: "SHA-256 摘要格式无效。"))
            return
        }

        // Authenticate against declared body SHA-256 BEFORE writing any bytes to disk.
        guard verifyHeaders(headers: headers, authKey: authKey, method: "POST", path: path, bodyHashHex: declaredSha256, body: nil) else {
            writeJsonResponse(fd: fd, status: 401, reason: "Unauthorized", payload: AgentFileUploadResultDto(ok: false, error: "INVALID_SIGNATURE", message: "文件上传签名校验失败。"))
            return
        }

        guard let resolveDir = featureHandlers.resolveUploadDirectory else {
            writeJsonResponse(fd: fd, status: 501, reason: "Not Implemented", payload: AgentFileUploadResultDto(ok: false, error: "NOT_IMPLEMENTED", message: "当前节点未配置文件接收目录。"))
            return
        }

        let uploadDir = await resolveDir()
        let fm = FileManager.default
        do {
            try fm.createDirectory(at: uploadDir, withIntermediateDirectories: true)
        } catch {
            writeJsonResponse(fd: fd, status: 500, reason: "Internal Server Error", payload: AgentFileUploadResultDto(ok: false, error: "IO_ERROR", message: "无法创建文件接收目录。"))
            return
        }

        let tempURL = uploadDir.appendingPathComponent(".rd-upload-\(UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()).tmp")
        defer { try? fm.removeItem(at: tempURL) }

        guard fm.createFile(atPath: tempURL.path, contents: nil, attributes: nil),
              let fileHandle = try? FileHandle(forWritingTo: tempURL) else {
            writeJsonResponse(fd: fd, status: 500, reason: "Internal Server Error", payload: AgentFileUploadResultDto(ok: false, error: "IO_ERROR", message: "无法创建临时上传文件。"))
            return
        }

        var hasher = SHA256()
        var remaining = contentLength
        var incomplete = false

        do {
            while remaining > 0 {
                let toRead = Int(min(Int64(64 * 1024), remaining))
                guard let chunk = reader.readChunk(maxCount: toRead), !chunk.isEmpty else {
                    incomplete = true
                    break
                }
                hasher.update(data: chunk)
                try fileHandle.write(contentsOf: chunk)
                remaining -= Int64(chunk.count)
            }
            try fileHandle.synchronize()
            try fileHandle.close()
        } catch {
            try? fileHandle.close()
            writeJsonResponse(fd: fd, status: 500, reason: "Internal Server Error", payload: AgentFileUploadResultDto(ok: false, error: "IO_ERROR", message: "写入上传文件失败。"))
            return
        }

        if incomplete {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentFileUploadResultDto(ok: false, error: "INCOMPLETE_BODY", message: "文件传输中断，接收字节数不足。"))
            return
        }

        let actualShaData = Data(hasher.finalize())
        guard let expectedShaData = CryptoHexHelpers.fromHex(declaredSha256),
              CryptoHexHelpers.constantTimeEqual(actualShaData, expectedShaData) else {
            writeJsonResponse(fd: fd, status: 400, reason: "Bad Request", payload: AgentFileUploadResultDto(ok: false, error: "CHECKSUM_MISMATCH", message: "文件 SHA-256 校验不一致，已丢弃损坏文件。"))
            return
        }

        do {
            let finalURL = try FileTransferPathHelper.resolveUniqueTargetURL(in: uploadDir, sanitizedFileName: sanitizedName)
            try fm.moveItem(at: tempURL, to: finalURL)
            let actualShaHex = CryptoHexHelpers.toLowerHex(actualShaData)
            writeJsonResponse(
                fd: fd,
                status: 200,
                reason: "OK",
                payload: AgentFileUploadResultDto(
                    ok: true,
                    fileName: finalURL.lastPathComponent,
                    savedPath: finalURL.path,
                    sizeBytes: contentLength,
                    sha256: actualShaHex,
                    error: nil,
                    message: "文件已保存至 \(finalURL.path)"
                )
            )
        } catch {
            writeJsonResponse(fd: fd, status: 500, reason: "Internal Server Error", payload: AgentFileUploadResultDto(ok: false, error: "MOVE_FAILED", message: "保存文件失败：\(error.localizedDescription)"))
        }
    }

    private func handlePrivacyBackgroundUpload(
        fd: Int32,
        reader: SocketBufferedReader,
        headers: [String: String],
        authKey: String,
        path: String
    ) async {
        guard let rawLen = headers["content-length"],
              let contentLength = Int64(rawLen), contentLength >= 0 else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, error: "INVALID_LENGTH", message: "缺少有效的 Content-Length 请求头。")
            )
            return
        }

        if contentLength > PrivacyBackgroundStore.maxFileSizeBytes {
            writeJsonResponse(
                fd: fd,
                status: 413,
                reason: "Payload Too Large",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, error: PrivacyBackgroundStore.errorFileTooLarge, message: "防窥背景图片不能超过 20 MB。")
            )
            return
        }

        guard let rawDeclaredSha = headers[AgentHmacAuth.headerFileSha256.lowercased()] else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, error: "MISSING_FILE_HEADERS", message: "缺少 SHA-256 校验头。")
            )
            return
        }

        let declaredSha256 = rawDeclaredSha.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard CryptoHexHelpers.isLowerHex(declaredSha256, expectedLength: 64) else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, error: "INVALID_SHA256", message: "SHA-256 摘要格式无效。")
            )
            return
        }

        let rawFit = headers[AgentHmacAuth.headerPrivacyFit.lowercased()]
        let hasFitHeader = !(rawFit?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ?? true)
        guard let fitMode = PrivacyBackgroundStore.tryNormalizeFitMode(rawFit) else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, error: PrivacyBackgroundStore.errorInvalidFitMode, message: "填充模式无效，仅支持 cover 或 contain。")
            )
            return
        }

        var sanitizedName = ""
        if let rawEncodedName = headers[AgentHmacAuth.headerFileName.lowercased()],
           !rawEncodedName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            do {
                let decodedName = Self.decodeFileNameHeader(rawEncodedName)
                sanitizedName = try FileTransferPathHelper.sanitizeFileName(decodedName)
            } catch {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, fitMode: fitMode, error: "INVALID_FILENAME", message: "文件名编码或路径格式无效。")
                )
                return
            }
        } else if !(contentLength == 0 && hasFitHeader) {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, fitMode: fitMode, error: "MISSING_FILE_HEADERS", message: "缺少文件名校验头。")
            )
            return
        }

        guard verifyHeaders(headers: headers, authKey: authKey, method: "POST", path: path, bodyHashHex: declaredSha256, body: nil) else {
            writeJsonResponse(
                fd: fd,
                status: 401,
                reason: "Unauthorized",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, fitMode: fitMode, error: "INVALID_SIGNATURE", message: "防窥背景上传签名校验失败。")
            )
            return
        }

        guard let handler = featureHandlers.setPrivacyBackground else {
            writeJsonResponse(
                fd: fd,
                status: 501,
                reason: "Not Implemented",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, fitMode: fitMode, error: "NOT_IMPLEMENTED", message: "当前节点不支持自定义防窥背景。")
            )
            return
        }

        let totalBytes = Int(contentLength)
        var payload = Data()
        payload.reserveCapacity(totalBytes)
        var hasher = SHA256()
        var remaining = totalBytes

        while remaining > 0 {
            let toRead = min(64 * 1024, remaining)
            guard let chunk = reader.readChunk(maxCount: toRead), !chunk.isEmpty else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, fitMode: fitMode, error: "INCOMPLETE_BODY", message: "防窥背景传输中断，接收字节数不足。")
                )
                return
            }
            hasher.update(data: chunk)
            payload.append(chunk)
            remaining -= chunk.count
        }

        let actualShaData = Data(hasher.finalize())
        guard let expectedShaData = CryptoHexHelpers.fromHex(declaredSha256),
              CryptoHexHelpers.constantTimeEqual(actualShaData, expectedShaData) else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentPrivacyBackgroundResultDto(ok: false, hasBackground: false, fitMode: fitMode, error: "CHECKSUM_MISMATCH", message: "防窥背景 SHA-256 校验不一致。")
            )
            return
        }

        let actualShaHex = CryptoHexHelpers.toLowerHex(actualShaData)
        let res = await handler(sanitizedName, payload, actualShaHex, fitMode)
        let (status, reason) = Self.mapPrivacyBackgroundStatusCode(res)
        writeJsonResponse(fd: fd, status: status, reason: reason, payload: res)
    }

    private static func decodeFileNameHeader(_ rawValue: String) -> String {
        let trimmed = rawValue.trimmingCharacters(in: .whitespacesAndNewlines)
        if let bytes = Data(base64Encoded: trimmed),
           let decoded = String(data: bytes, encoding: .utf8),
           !decoded.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
           !decoded.contains("\u{FFFD}") {
            return decoded
        }
        return trimmed.removingPercentEncoding ?? trimmed
    }

    private static func mapPrivacyBackgroundStatusCode(_ res: AgentPrivacyBackgroundResultDto) -> (Int, String) {
        mapPrivacyFeatureStatusCode(ok: res.ok, error: res.error)
    }

    private static func mapPrivacyFeatureStatusCode(ok: Bool, error: String?) -> (Int, String) {
        if ok {
            return (200, "OK")
        }
        switch error {
        case PrivacyBackgroundStore.errorLinuxUnsupported, PrivacyBackgroundStore.errorUnsupportedHost, "NOT_IMPLEMENTED":
            return (501, "Not Implemented")
        case PrivacyBackgroundStore.errorFileTooLarge:
            return (413, "Payload Too Large")
        default:
            return (400, "Bad Request")
        }
    }

    private func handleEventStream(
        fd: Int32,
        headers: [String: String],
        authKey: String,
        path: String
    ) async {
        guard verifyHeaders(headers: headers, authKey: authKey, method: "GET", path: path, bodyHashHex: nil, body: Data()) else {
            writeJsonResponse(
                fd: fd,
                status: 401,
                reason: "Unauthorized",
                payload: ErrorPayload(error: "INVALID_SIGNATURE", message: "同账号签名校验失败或已过期。")
            )
            return
        }

        let subscriberId = UUID()
        var tempContinuation: AsyncStream<AgentEventEnvelopeDto>.Continuation?
        let stream = AsyncStream<AgentEventEnvelopeDto>(
            bufferingPolicy: .bufferingNewest(Self.eventSubscriberQueueCapacity)
        ) { cont in
            tempContinuation = cont
        }
        guard let continuation = tempContinuation else { return }

        let registered: Bool = stateLock.withLock {
            guard isRunning, eventSubscribers.count < Self.maxEventSubscribers else {
                return false
            }
            eventSubscribers[subscriberId] = EventSubscriberEntry(
                id: subscriberId,
                fd: fd,
                continuation: continuation
            )
            return true
        }

        guard registered else {
            continuation.finish()
            writeJsonResponse(
                fd: fd,
                status: 503,
                reason: "Service Unavailable",
                payload: ErrorPayload(error: "TOO_MANY_SUBSCRIBERS", message: "实时事件流订阅连接数已达上限。")
            )
            return
        }

        defer {
            stateLock.withLock {
                _ = eventSubscribers.removeValue(forKey: subscriberId)
            }
            continuation.finish()
        }

        var sndTimeout = timeval(tv_sec: 15, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &sndTimeout, socklen_t(MemoryLayout<timeval>.size))

        let writeLock = NSLock()
        let initialHeader =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: text/event-stream; charset=utf-8\r\n" +
            "Cache-Control: no-cache, no-store\r\n" +
            "Connection: keep-alive\r\n" +
            "X-Accel-Buffering: no\r\n\r\n" +
            ": connected\n\n"

        let wroteInitial: Bool = writeLock.withLock {
            writeAll(fd: fd, data: Data(initialHeader.utf8))
        }
        guard wroteInitial else { return }

        let heartbeatTask = Task.detached { [weak self] in
            var lastHeartbeat = Date()
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 150_000_000)
                guard let self, !Task.isCancelled else { break }

                if Self.isSocketDisconnected(fd: fd) {
                    continuation.finish()
                    break
                }

                let interval = self.eventHeartbeatInterval
                if Date().timeIntervalSince(lastHeartbeat) >= interval {
                    guard !Task.isCancelled else { break }
                    lastHeartbeat = Date()
                    let ping = ": heartbeat \(Int64(Date().timeIntervalSince1970))\n\n"
                    let ok = writeLock.withLock {
                        self.writeAll(fd: fd, data: Data(ping.utf8))
                    }
                    if !ok {
                        continuation.finish()
                        break
                    }
                }
            }
        }

        for await envelope in stream {
            let frameData = Self.formatSseFrame(envelope)
            let ok = writeLock.withLock {
                writeAll(fd: fd, data: frameData)
            }
            if !ok {
                break
            }
        }

        // Always wait for heartbeatTask to stop touching `fd` before handleConnection closes it.
        heartbeatTask.cancel()
        await heartbeatTask.value
    }

    private static func formatSseFrame(_ envelope: AgentEventEnvelopeDto) -> Data {
        let eventName = envelope.eventType
            .replacingOccurrences(of: "\r", with: "")
            .replacingOccurrences(of: "\n", with: "")
        let resolvedName = eventName.isEmpty ? "event" : eventName
        let jsonData = (try? JSONEncoder().encode(envelope)) ?? Data("{}".utf8)
        let json = String(data: jsonData, encoding: .utf8) ?? "{}"
        return Data("id: \(envelope.sequence)\nevent: \(resolvedName)\ndata: \(json)\n\n".utf8)
    }

    private static func isSocketDisconnected(fd: Int32) -> Bool {
        var pfd = pollfd(fd: fd, events: Int16(POLLIN | POLLHUP | POLLERR), revents: 0)
        let rc = Darwin.poll(&pfd, 1, 0)
        if rc < 0 {
            return errno != EINTR
        }
        if rc == 0 {
            return false
        }
        if (pfd.revents & Int16(POLLERR | POLLNVAL)) != 0 {
            return true
        }
        if (pfd.revents & Int16(POLLHUP | POLLIN)) != 0 {
            var byte: UInt8 = 0
            let peek = Darwin.recv(fd, &byte, 1, MSG_PEEK | MSG_DONTWAIT)
            if peek == 0 {
                return true
            }
            if peek < 0 && errno != EAGAIN && errno != EWOULDBLOCK && errno != EINTR {
                return true
            }
        }
        return false
    }

    private func verifyHeaders(
        headers: [String: String],
        authKey: String,
        method: String,
        path: String,
        bodyHashHex: String?,
        body: Data?
    ) -> Bool {
        guard let rawTs = headers[AgentHmacAuth.headerTimestamp.lowercased()],
              let ts = Int64(rawTs),
              let nonce = headers[AgentHmacAuth.headerNonce.lowercased()],
              let sig = headers[AgentHmacAuth.headerSignature.lowercased()] else {
            return false
        }

        if let bodyHashHex {
            return hmacAuth.verifySignatureFromBodyHash(
                authKey: authKey,
                method: method,
                path: path,
                timestamp: ts,
                nonce: nonce,
                bodySha256Hex: bodyHashHex,
                providedSignatureHex: sig
            )
        }
        return hmacAuth.verifySignature(
            authKey: authKey,
            method: method,
            path: path,
            timestamp: ts,
            nonce: nonce,
            body: body ?? Data(),
            providedSignatureHex: sig
        )
    }

    private struct ErrorPayload: Encodable {
        let error: String
        let message: String
    }

    // MARK: - Phase 2 Lite Console Handlers

    private func enforceLiteConsoleFeature(fd: Int32, enabled: Bool, featureName: String) -> Bool {
        if enabled { return true }
        writeJsonResponse(
            fd: fd,
            status: 403,
            reason: "Forbidden",
            payload: AgentLiteConsoleErrorDto(
                errorCode: LiteConsoleErrorCodes.featureDisabled,
                message: "被控端已关闭「\(featureName)」开关。"
            )
        )
        return false
    }

    private func enforceConsoleToken(
        fd: Int32,
        headers: [String: String],
        queryParams: [String: String],
        state: AgentPeerServerState
    ) -> Bool {
        let token = headers[LiteConsoleHeaders.consoleToken.lowercased()] ?? queryParams["consoleToken"]
        let deviceKey = headers[LiteConsoleHeaders.deviceKey.lowercased()] ?? queryParams["deviceKey"]
        let check = consoleAuth.validate(
            securityPinRequired: state.securityPinRequired,
            currentSecurityPinHash: state.securityPinHash,
            providedToken: token,
            controllerDeviceKey: deviceKey
        )
        if check.allowed { return true }
        writeJsonResponse(
            fd: fd,
            status: 401,
            reason: "Unauthorized",
            payload: AgentLiteConsoleErrorDto(
                errorCode: check.errorCode ?? LiteConsoleErrorCodes.consoleTokenInvalid,
                message: check.message ?? "轻控制台安全验证失败。"
            )
        )
        return false
    }

    private func handleChunkedUploadChunk(
        fd: Int32,
        reader: SocketBufferedReader,
        headers: [String: String],
        queryParams: [String: String],
        authKey: String,
        state: AgentPeerServerState
    ) async {
        guard let rawLen = headers["content-length"], let contentLength = Int(rawLen), contentLength >= 0 else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentChunkedUploadChunkResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.invalidChunk,
                    error: LiteConsoleErrorCodes.invalidChunk,
                    message: "缺少有效的 Content-Length 请求头。"
                )
            )
            return
        }

        if contentLength > LiteConsolePolicy.maxChunkSizeBytes {
            writeJsonResponse(
                fd: fd,
                status: 413,
                reason: "Payload Too Large",
                payload: AgentChunkedUploadChunkResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.payloadTooLarge,
                    error: LiteConsoleErrorCodes.payloadTooLarge,
                    message: "单个分片大小不能超过 4 MiB。"
                )
            )
            return
        }

        let chunkData: Data
        if contentLength > 0 {
            guard let exact = reader.readExact(count: contentLength) else {
                writeJsonResponse(
                    fd: fd,
                    status: 400,
                    reason: "Bad Request",
                    payload: AgentChunkedUploadChunkResponseDto(
                        ok: false,
                        errorCode: LiteConsoleErrorCodes.invalidChunk,
                        error: LiteConsoleErrorCodes.invalidChunk,
                        message: "分片数据读取不完整。"
                    )
                )
                return
            }
            chunkData = exact
        } else {
            chunkData = Data()
        }

        guard verifyHeaders(
            headers: headers,
            authKey: authKey,
            method: "PUT",
            path: "/agent/v1/files/upload/chunk",
            bodyHashHex: nil,
            body: chunkData
        ) else {
            writeJsonResponse(
                fd: fd,
                status: 401,
                reason: "Unauthorized",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.invalidSignature,
                    message: "同账号签名校验失败或已过期。"
                )
            )
            return
        }

        guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleFilesEnabled, featureName: "远程文件管理") else { return }
        guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }

        guard let uploadId = queryParams["uploadId"],
              let rawIdx = queryParams["index"],
              let index = Int(rawIdx) else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentChunkedUploadChunkResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.invalidChunk,
                    error: LiteConsoleErrorCodes.invalidChunk,
                    message: "缺少有效的 uploadId 或 index 查询参数。"
                )
            )
            return
        }

        let expectedChunkSha = headers[LiteConsoleHeaders.chunkSha256.lowercased()]
        let outcome = chunkedUploadManager.writeChunk(
            uploadId: uploadId,
            index: index,
            data: chunkData,
            expectedChunkSha256: expectedChunkSha
        )

        writeJsonResponse(
            fd: fd,
            status: outcome.statusCode,
            reason: Self.httpReason(for: outcome.statusCode),
            payload: AgentChunkedUploadChunkResponseDto(
                ok: outcome.ok,
                uploadId: uploadId,
                index: index,
                receivedBytes: outcome.receivedBytes,
                errorCode: outcome.errorCode,
                error: outcome.errorCode,
                message: outcome.message
            )
        )
    }

    private func handleFileDownload(
        fd: Int32,
        headers: [String: String],
        queryParams: [String: String]
    ) async {
        guard let backend = featureHandlers.liteConsoleBackend else {
            writeJsonResponse(
                fd: fd,
                status: 501,
                reason: "Not Implemented",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.notImplemented,
                    message: "当前节点未实现远程文件下载。"
                )
            )
            return
        }

        let pathCheck = LiteConsolePolicy.validateRequestedPath(queryParams["path"])
        guard pathCheck.ok, let targetPath = pathCheck.normalizedPath, !targetPath.isEmpty else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.invalidPath,
                    message: pathCheck.error ?? "缺少有效的下载文件路径。"
                )
            )
            return
        }

        let descriptor = await backend.openFileForDownload(path: targetPath)
        guard descriptor.ok, (descriptor.fileURL != nil || descriptor.readRange != nil) else {
            let code = Self.statusCodeForLiteConsoleError(descriptor.errorCode, fallback: 404)
            writeJsonResponse(
                fd: fd,
                status: code,
                reason: Self.httpReason(for: code),
                payload: AgentLiteConsoleErrorDto(
                    errorCode: descriptor.errorCode ?? LiteConsoleErrorCodes.fileNotFound,
                    message: descriptor.message ?? "无法打开目标文件进行下载。"
                )
            )
            return
        }

        let totalBytes = descriptor.sizeBytes
        let fallbackName = descriptor.fileURL?.lastPathComponent ?? URL(fileURLWithPath: targetPath).lastPathComponent
        let fileName = descriptor.fileName ?? (fallbackName.isEmpty ? "download.bin" : fallbackName)
        let disposition = Self.buildContentDisposition(fileName: fileName)
        let contentType = descriptor.contentType ?? "application/octet-stream"

        let rangeHeader = headers["range"]
        var startOffset: Int64 = 0
        var bytesToSend: Int64 = totalBytes
        var statusLine = "HTTP/1.1 200 OK"
        var contentRangeLine = ""

        if let rangeHeader, !rangeHeader.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            guard let parsedRange = LiteConsolePolicy.parseHttpRange(rangeHeader, totalBytes: totalBytes) else {
                let errPayload = AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.rangeNotSatisfiable,
                    message: "请求的 Range 超出文件长度范围。"
                )
                let jsonBytes = (try? JSONEncoder().encode(errPayload)) ?? Data("{}".utf8)
                let hdr = "HTTP/1.1 416 Range Not Satisfiable\r\n" +
                    "Content-Type: application/json; charset=utf-8\r\n" +
                    "Content-Range: bytes */\(totalBytes)\r\n" +
                    "Content-Length: \(jsonBytes.count)\r\n" +
                    "Connection: close\r\n\r\n"
                var full = Data(hdr.utf8)
                full.append(jsonBytes)
                writeAll(fd: fd, data: full)
                return
            }
            startOffset = parsedRange.start
            bytesToSend = parsedRange.length
            statusLine = "HTTP/1.1 206 Partial Content"
            contentRangeLine = "Content-Range: bytes \(parsedRange.start)-\(parsedRange.end)/\(totalBytes)\r\n"
        }

        let headerText = "\(statusLine)\r\n" +
            "Content-Type: \(contentType)\r\n" +
            "Accept-Ranges: bytes\r\n" +
            contentRangeLine +
            "Content-Length: \(bytesToSend)\r\n" +
            "\(LiteConsoleHeaders.fileSize): \(totalBytes)\r\n" +
            "Content-Disposition: \(disposition)\r\n" +
            "Connection: close\r\n\r\n"

        if let readRange = descriptor.readRange {
            // Pre-fetch the first chunk when bytesToSend > 0 so permission/bridge errors
            // still return a clean JSON 403 before HTTP 200/206 headers are emitted.
            var firstBlock: Data? = nil
            if bytesToSend > 0 {
                let firstLen = Int(min(bytesToSend, 512 * 1024))
                do {
                    firstBlock = try await readRange(startOffset, firstLen)
                } catch {
                    writeJsonResponse(
                        fd: fd,
                        status: 403,
                        reason: "Forbidden",
                        payload: AgentLiteConsoleErrorDto(
                            errorCode: LiteConsoleErrorCodes.accessDenied,
                            message: "无权读取目标文件：\(error.localizedDescription)"
                        )
                    )
                    return
                }
            }

            guard writeAll(fd: fd, data: Data(headerText.utf8)) else { return }

            var currentOffset = startOffset
            var remaining = bytesToSend
            if let firstBlock, !firstBlock.isEmpty {
                let toWrite = Int(min(remaining, Int64(firstBlock.count)))
                let slice = toWrite == firstBlock.count ? firstBlock : firstBlock.prefix(toWrite)
                if !writeAll(fd: fd, data: Data(slice)) {
                    return
                }
                currentOffset += Int64(toWrite)
                remaining -= Int64(toWrite)
            }

            while remaining > 0 {
                let chunkLen = Int(min(remaining, 512 * 1024))
                guard let block = try? await readRange(currentOffset, chunkLen), !block.isEmpty else {
                    break
                }
                let toWrite = Int(min(remaining, Int64(block.count)))
                let slice = toWrite == block.count ? block : block.prefix(toWrite)
                if !writeAll(fd: fd, data: Data(slice)) {
                    break
                }
                currentOffset += Int64(toWrite)
                remaining -= Int64(toWrite)
            }
            return
        }

        guard let fileURL = descriptor.fileURL, let handle = try? FileHandle(forReadingFrom: fileURL) else {
            writeJsonResponse(
                fd: fd,
                status: 403,
                reason: "Forbidden",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.accessDenied,
                    message: "无权读取目标文件。"
                )
            )
            return
        }
        defer { try? handle.close() }

        if startOffset > 0 {
            do {
                try handle.seek(toOffset: UInt64(startOffset))
            } catch {
                writeJsonResponse(
                    fd: fd,
                    status: 500,
                    reason: "Internal Server Error",
                    payload: AgentLiteConsoleErrorDto(
                        errorCode: "FILE_READ_ERROR",
                        message: "文件定位失败。"
                    )
                )
                return
            }
        }

        guard writeAll(fd: fd, data: Data(headerText.utf8)) else { return }

        var remaining = bytesToSend
        while remaining > 0 {
            let chunkLen = Int(min(remaining, 64 * 1024))
            guard let block = try? handle.read(upToCount: chunkLen), !block.isEmpty else {
                break
            }
            if !writeAll(fd: fd, data: block) {
                break
            }
            remaining -= Int64(block.count)
        }
    }

    private func handleTerminalWebSocket(
        fd: Int32,
        reader: SocketBufferedReader,
        headers: [String: String],
        queryParams: [String: String],
        authKey: String,
        state: AgentPeerServerState
    ) async {
        // Verify HMAC FIRST (headers OR query params: ts, nonce, sig) so unauthenticated LAN
        // callers receive 401 and cannot probe whether the terminal toggle is enabled.
        let tsStr = headers[AgentHmacAuth.headerTimestamp.lowercased()] ?? queryParams["ts"]
        let nonce = headers[AgentHmacAuth.headerNonce.lowercased()] ?? queryParams["nonce"]
        let sig = headers[AgentHmacAuth.headerSignature.lowercased()] ?? queryParams["sig"]
        guard let tsStr, let ts = Int64(tsStr),
              hmacAuth.verifySignatureFromBodyHash(
                authKey: authKey,
                method: "GET",
                path: "/agent/v1/terminal/ws",
                timestamp: ts,
                nonce: nonce,
                bodySha256Hex: Self.emptyBodySha256Hex,
                providedSignatureHex: sig
              ) else {
            writeJsonResponse(
                fd: fd,
                status: 401,
                reason: "Unauthorized",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.invalidSignature,
                    message: "WebSocket 终端 HMAC 签名校验失败或已过期。"
                )
            )
            return
        }

        guard enforceLiteConsoleFeature(fd: fd, enabled: state.liteConsoleTerminalEnabled, featureName: "轻控制台微型终端") else {
            return
        }

        guard enforceConsoleToken(fd: fd, headers: headers, queryParams: queryParams, state: state) else { return }

        guard let backend = featureHandlers.liteConsoleBackend else {
            writeJsonResponse(
                fd: fd,
                status: 501,
                reason: "Not Implemented",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.notImplemented,
                    message: "当前节点未实现轻控制台微型终端。"
                )
            )
            return
        }

        guard let wsKey = AgentWebSocketFrame.validateUpgradeHeaders(headers) else {
            writeJsonResponse(
                fd: fd,
                status: 400,
                reason: "Bad Request",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.badRequest,
                    message: "无效的 WebSocket 握手请求头。"
                )
            )
            return
        }

        let acquiredSlot: Bool = stateLock.withLock {
            if activeTerminalSessions >= Self.maxTerminalSessions {
                return false
            }
            activeTerminalSessions += 1
            return true
        }
        guard acquiredSlot else {
            writeJsonResponse(
                fd: fd,
                status: 503,
                reason: "Service Unavailable",
                payload: AgentLiteConsoleErrorDto(
                    errorCode: LiteConsoleErrorCodes.tooManySessions,
                    message: "微型终端并发会话数已达上限。"
                )
            )
            return
        }
        defer {
            stateLock.withLock {
                activeTerminalSessions = max(0, activeTerminalSessions - 1)
            }
        }

        let (cols, rows) = LiteConsolePolicy.normalizeTerminalSize(
            cols: queryParams["cols"].flatMap(Int.init),
            rows: queryParams["rows"].flatMap(Int.init)
        )

        let openRes = await backend.openTerminalSession(cols: cols, rows: rows)
        guard openRes.ok, let session = openRes.session else {
            let code = Self.statusCodeForLiteConsoleError(openRes.errorCode, fallback: 500)
            writeJsonResponse(
                fd: fd,
                status: code,
                reason: Self.httpReason(for: code),
                payload: AgentLiteConsoleErrorDto(
                    errorCode: openRes.errorCode ?? LiteConsoleErrorCodes.terminalError,
                    message: openRes.message ?? "启动远程终端会话失败。"
                )
            )
            return
        }

        // Disable short receive timeout for interactive terminal socket.
        var noTimeout = timeval(tv_sec: 0, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &noTimeout, socklen_t(MemoryLayout<timeval>.size))

        let writeLock = NSLock()
        let upgradeData = AgentWebSocketFrame.buildUpgradeResponse(secWebSocketKey: wsKey)
        guard writeLock.withLock({ writeAll(fd: fd, data: upgradeData) }) else {
            await session.close()
            return
        }

        let sendJsonFrame: @Sendable (AgentTerminalMessageDto) -> Bool = { [weak self] msg in
            guard let self,
                  let data = try? JSONEncoder().encode(msg),
                  let text = String(data: data, encoding: .utf8) else {
                return false
            }
            let frame = AgentWebSocketFrame.buildTextFrame(text, mask: false)
            return writeLock.withLock {
                self.writeAll(fd: fd, data: frame)
            }
        }

        _ = sendJsonFrame(AgentTerminalMessageDto(
            type: TerminalMessageTypes.ready,
            cols: session.cols,
            rows: session.rows,
            shell: session.shellName
        ))

        let writerTask = Task.detached { [weak self] in
            for await msg in session.outputStream {
                if Task.isCancelled { break }
                if !sendJsonFrame(msg) { break }
                if msg.type == TerminalMessageTypes.exit {
                    let closeFrame = AgentWebSocketFrame.buildCloseFrame(code: 1000, reason: "shell_exit", mask: false)
                    _ = writeLock.withLock {
                        self?.writeAll(fd: fd, data: closeFrame) ?? false
                    }
                    Darwin.shutdown(fd, SHUT_RDWR)
                    break
                }
            }
        }

        let decoder = JSONDecoder()
        while !Task.isCancelled {
            let maybeMessage: AgentWebSocketMessage?
            do {
                maybeMessage = try AgentWebSocketFrame.readMessage(
                    readExact: { count in reader.readExact(count: count) },
                    requireMasked: true
                )
            } catch {
                break
            }
            guard let msg = maybeMessage else { break }

            switch msg.opcode {
            case .ping:
                let pong = AgentWebSocketFrame.buildFrame(opcode: .pong, payload: msg.payload, mask: false)
                _ = writeLock.withLock { writeAll(fd: fd, data: pong) }

            case .pong:
                break

            case .close:
                let closeAck = AgentWebSocketFrame.buildCloseFrame(code: 1000, reason: "bye", mask: false)
                _ = writeLock.withLock { writeAll(fd: fd, data: closeAck) }
                break

            case .text:
                guard let dto = try? decoder.decode(AgentTerminalMessageDto.self, from: msg.payload) else {
                    continue
                }
                switch dto.type {
                case TerminalMessageTypes.input:
                    if let inputData = dto.data {
                        await session.sendInput(inputData)
                    }
                case TerminalMessageTypes.resize:
                    let (newCols, newRows) = LiteConsolePolicy.normalizeTerminalSize(cols: dto.cols, rows: dto.rows)
                    await session.resize(cols: newCols, rows: newRows)
                case TerminalMessageTypes.signal:
                    if let sigName = dto.signal {
                        await session.sendSignal(sigName)
                    }
                case TerminalMessageTypes.close:
                    await session.close()
                    let closeFrame = AgentWebSocketFrame.buildCloseFrame(code: 1000, reason: "closed", mask: false)
                    _ = writeLock.withLock { writeAll(fd: fd, data: closeFrame) }
                    writerTask.cancel()
                    await writerTask.value
                    return
                default:
                    break
                }

            default:
                break
            }

            if msg.opcode == .close {
                break
            }
        }

        await session.close()
        writerTask.cancel()
        await writerTask.value
    }

    private static func parseQueryParams(_ query: String) -> [String: String] {
        var result: [String: String] = [:]
        for pair in query.split(separator: "&", omittingEmptySubsequences: true) {
            let parts = pair.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            let rawKey = String(parts[0]).replacingOccurrences(of: "+", with: " ")
            let key = rawKey.removingPercentEncoding ?? rawKey
            let rawVal = parts.count > 1 ? String(parts[1]).replacingOccurrences(of: "+", with: " ") : ""
            let val = rawVal.removingPercentEncoding ?? rawVal
            if !key.isEmpty {
                result[key] = val
            }
        }
        return result
    }

    private static func buildContentDisposition(fileName: String) -> String {
        let asciiFallback = String(fileName.unicodeScalars.map { scalar -> Character in
            if scalar.value >= 0x20 && scalar.value < 0x7F && scalar != "\"" && scalar != "\\" {
                return Character(scalar)
            }
            return "_"
        })
        let safeFallback = asciiFallback.isEmpty ? "download.bin" : asciiFallback
        var allowed = CharacterSet.urlQueryAllowed
        allowed.remove(charactersIn: ":/?#[]@!$&'()*+,;=% ")
        let escaped = fileName.addingPercentEncoding(withAllowedCharacters: allowed) ?? safeFallback
        return "attachment; filename=\"\(safeFallback)\"; filename*=UTF-8''\(escaped)"
    }

    private static func statusCodeForLiteConsoleError(_ errorCode: String?, fallback: Int) -> Int {
        switch errorCode {
        case LiteConsoleErrorCodes.badRequest,
             LiteConsoleErrorCodes.invalidRequest,
             LiteConsoleErrorCodes.invalidPath,
             LiteConsoleErrorCodes.invalidChunk,
             LiteConsoleErrorCodes.chunkChecksumMismatch,
             LiteConsoleErrorCodes.checksumMismatch:
            return 400
        case LiteConsoleErrorCodes.invalidSignature,
             LiteConsoleErrorCodes.agentUnconfigured,
             LiteConsoleErrorCodes.consolePinRequired,
             LiteConsoleErrorCodes.consoleTokenInvalid,
             LiteConsoleErrorCodes.invalidSecurityPin:
            return 401
        case LiteConsoleErrorCodes.featureDisabled,
             LiteConsoleErrorCodes.protectedProcess,
             LiteConsoleErrorCodes.accessDenied:
            return 403
        case LiteConsoleErrorCodes.notFound,
             LiteConsoleErrorCodes.pathNotFound,
             LiteConsoleErrorCodes.fileNotFound,
             LiteConsoleErrorCodes.uploadNotFound,
             LiteConsoleErrorCodes.processNotFound:
            return 404
        case LiteConsoleErrorCodes.uploadIncomplete:
            return 409
        case LiteConsoleErrorCodes.payloadTooLarge:
            return 413
        case LiteConsoleErrorCodes.rangeNotSatisfiable:
            return 416
        case LiteConsoleErrorCodes.thumbnailBlocked:
            return 423
        case LiteConsoleErrorCodes.notImplemented:
            return 501
        case LiteConsoleErrorCodes.tooManySessions:
            return 503
        default:
            return fallback
        }
    }

    private static func httpReason(for status: Int) -> String {
        switch status {
        case 200: return "OK"
        case 206: return "Partial Content"
        case 400: return "Bad Request"
        case 401: return "Unauthorized"
        case 403: return "Forbidden"
        case 404: return "Not Found"
        case 409: return "Conflict"
        case 413: return "Payload Too Large"
        case 416: return "Range Not Satisfiable"
        case 423: return "Locked"
        case 500: return "Internal Server Error"
        case 501: return "Not Implemented"
        case 503: return "Service Unavailable"
        default: return "Error"
        }
    }

    private func writeJsonResponse<T: Encodable>(fd: Int32, status: Int, reason: String, payload: T) {
        let jsonBytes = (try? JSONEncoder().encode(payload)) ?? Data("{}".utf8)
        let header = "HTTP/1.1 \(status) \(reason)\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            "Content-Length: \(jsonBytes.count)\r\n" +
            "Connection: close\r\n\r\n"
        var full = Data(header.utf8)
        full.append(jsonBytes)
        writeAll(fd: fd, data: full)
    }

    @discardableResult
    private func writeAll(fd: Int32, data: Data) -> Bool {
        data.withUnsafeBytes { rawBuf in
            guard let base = rawBuf.baseAddress else { return true }
            var sent = 0
            while sent < data.count {
                let n = Darwin.send(fd, base.advanced(by: sent), data.count - sent, 0)
                if n <= 0 {
                    if n < 0 && errno == EINTR { continue }
                    return false
                }
                sent += n
            }
            return true
        }
    }

    private func extractIpString(from storage: inout sockaddr_storage) -> String? {
        var buf = [CChar](repeating: 0, count: Int(INET6_ADDRSTRLEN))
        if storage.ss_family == sa_family_t(AF_INET) {
            return withUnsafePointer(to: &storage) {
                $0.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { sin in
                    var addr = sin.pointee.sin_addr
                    return inet_ntop(AF_INET, &addr, &buf, socklen_t(buf.count)).map { String(cString: $0) }
                }
            }
        } else if storage.ss_family == sa_family_t(AF_INET6) {
            return withUnsafePointer(to: &storage) {
                $0.withMemoryRebound(to: sockaddr_in6.self, capacity: 1) { sin6 in
                    var addr = sin6.pointee.sin6_addr
                    return inet_ntop(AF_INET6, &addr, &buf, socklen_t(buf.count)).map { String(cString: $0) }
                }
            }
        }
        return nil
    }
}

private final class SocketBufferedReader {
    private let fd: Int32
    private var buffer = Data()
    private var offset = 0

    init(fd: Int32) {
        self.fd = fd
    }

    func readUntilCRLFCRLF(maxBytes: Int) -> Data? {
        let delimiter = Data([0x0D, 0x0A, 0x0D, 0x0A])
        while true {
            if let range = buffer.range(of: delimiter, options: [], in: offset..<buffer.count) {
                let header = buffer.subdata(in: offset..<range.lowerBound)
                offset = range.upperBound
                compactIfNeeded()
                return header
            }
            if buffer.count - offset >= maxBytes {
                return nil
            }
            guard fillBuffer(maxRead: min(4096, maxBytes - (buffer.count - offset))) else {
                return nil
            }
        }
    }

    func readExact(count: Int) -> Data? {
        var result = Data(capacity: count)
        while result.count < count {
            let needed = count - result.count
            guard let chunk = readChunk(maxCount: needed), !chunk.isEmpty else {
                return nil
            }
            result.append(chunk)
        }
        return result
    }

    func readChunk(maxCount: Int) -> Data? {
        if offset < buffer.count {
            let available = buffer.count - offset
            let take = min(available, maxCount)
            let chunk = buffer.subdata(in: offset..<(offset + take))
            offset += take
            compactIfNeeded()
            return chunk
        }
        var tmp = [UInt8](repeating: 0, count: min(maxCount, 64 * 1024))
        while true {
            let n = Darwin.recv(fd, &tmp, tmp.count, 0)
            if n > 0 {
                return Data(tmp[0..<n])
            }
            if n < 0 && errno == EINTR { continue }
            return nil
        }
    }

    private func fillBuffer(maxRead: Int) -> Bool {
        var tmp = [UInt8](repeating: 0, count: max(1, maxRead))
        while true {
            let n = Darwin.recv(fd, &tmp, tmp.count, 0)
            if n > 0 {
                buffer.append(contentsOf: tmp[0..<n])
                return true
            }
            if n < 0 && errno == EINTR { continue }
            return false
        }
    }

    private func compactIfNeeded() {
        if offset > 0 && offset == buffer.count {
            buffer.removeAll(keepingCapacity: true)
            offset = 0
        } else if offset > 8192 {
            buffer.removeSubrange(0..<offset)
            offset = 0
        }
    }
}
