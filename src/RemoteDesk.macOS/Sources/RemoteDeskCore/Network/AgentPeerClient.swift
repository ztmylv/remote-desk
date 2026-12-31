import Foundation
import CryptoKit

public final class AgentPeerClient: @unchecked Sendable {
    public static let maxUploadBytes: Int64 = 200 * 1024 * 1024
    private static let defaultRequestTimeout: TimeInterval = 8.0
    private static let defaultUploadTimeout: TimeInterval = 120.0

    private let session: URLSession
    private let sseSession: URLSession
    private let ownsSession: Bool
    private let encoder = JSONEncoder()
    private let decoder = JSONDecoder()

    public init(urlSession: URLSession? = nil) {
        if let urlSession {
            self.session = urlSession
            self.sseSession = urlSession
            self.ownsSession = false
        } else {
            let config = URLSessionConfiguration.ephemeral
            config.connectionProxyDictionary = [:]
            config.timeoutIntervalForRequest = Self.defaultUploadTimeout
            config.timeoutIntervalForResource = Self.defaultUploadTimeout
            self.session = URLSession(configuration: config)

            let sseConfig = URLSessionConfiguration.ephemeral
            sseConfig.connectionProxyDictionary = [:]
            sseConfig.timeoutIntervalForRequest = 60.0
            sseConfig.timeoutIntervalForResource = 60.0 * 60.0 * 24.0 * 7.0
            self.sseSession = URLSession(configuration: sseConfig)
            self.ownsSession = true
        }
    }

    deinit {
        if ownsSession {
            session.invalidateAndCancel()
            sseSession.invalidateAndCancel()
        }
    }

    public func getInfo(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        timeoutOverride: TimeInterval? = nil
    ) async -> (ok: Bool, info: AgentPeerInfoDto?, error: String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/info"
            let req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: path,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: timeoutOverride ?? Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            guard let http = resp as? HTTPURLResponse else {
                return (false, nil, "目标节点返回了无效的 HTTP 响应。")
            }
            guard (200...299).contains(http.statusCode) else {
                return (false, nil, extractErrorMessage(from: data, statusCode: http.statusCode))
            }
            if let info = try? decoder.decode(AgentPeerInfoDto.self, from: data) {
                return (true, info, nil)
            }
            return (false, nil, "目标节点返回了无效的状态响应。")
        } catch let err as URLError where err.code == .timedOut {
            return (false, nil, "无法连接目标节点控制服务（连接超时）。")
        } catch {
            return (false, nil, "无法连接目标节点控制服务（\(error.localizedDescription)）。")
        }
    }

    public func submitPairPin(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        pin: String,
        clientName: String,
        securityPin: String? = nil
    ) async -> AgentPairResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/pair"
            let bodyData = try encoder.encode(AgentPairRequestDto(pin: pin, clientName: clientName, securityPin: securityPin))
            let req = try buildSignedRequest(
                method: "POST",
                baseUrl: baseUrl,
                path: path,
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: 22.0
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if let parsed = try? decoder.decode(AgentPairResponseDto.self, from: data) {
                return parsed
            }
            if (200...299).contains(statusCode) {
                return AgentPairResponseDto(ok: true, error: nil, message: "配对请求已完成。")
            }
            return AgentPairResponseDto(ok: false, error: "HTTP_\(statusCode)", message: "目标节点返回错误（HTTP \(statusCode)）。")
        } catch {
            return AgentPairResponseDto(ok: false, error: "NETWORK_ERROR", message: "无法连接到目标节点的自动配对服务：\(error.localizedDescription)")
        }
    }

    public func claimSession(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        sessionId: String,
        controllerDeviceKey: String,
        controllerName: String,
        timeoutOverride: TimeInterval? = nil
    ) async -> AgentSessionClaimResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/session/claim"
            let bodyData = try encoder.encode(AgentSessionClaimRequestDto(
                sessionId: sessionId,
                controllerDeviceKey: controllerDeviceKey,
                controllerName: controllerName
            ))
            let req = try buildSignedRequest(
                method: "POST",
                baseUrl: baseUrl,
                path: path,
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: timeoutOverride ?? Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if statusCode == 404 {
                return AgentSessionClaimResponseDto(ok: true, error: nil, message: nil, unsupported: true)
            }
            let parsed = try? decoder.decode(AgentSessionClaimResponseDto.self, from: data)
            if statusCode == 409 {
                return AgentSessionClaimResponseDto(
                    ok: false,
                    error: parsed?.error ?? "HOST_BUSY",
                    message: parsed?.message ?? "目标设备当前处于远控占用状态。"
                )
            }
            if !(200...299).contains(statusCode) {
                return AgentSessionClaimResponseDto(
                    ok: false,
                    error: parsed?.error ?? "HTTP_\(statusCode)",
                    message: parsed?.message ?? extractErrorMessage(from: data, statusCode: statusCode)
                )
            }
            return parsed ?? AgentSessionClaimResponseDto(ok: true)
        } catch {
            return AgentSessionClaimResponseDto(ok: false, error: "NETWORK_ERROR", message: "无法确认目标设备会话状态：\(error.localizedDescription)")
        }
    }

    public func releaseSession(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        sessionId: String
    ) async {
        _ = await sendSignedJson(
            method: "POST",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/session/release",
            payload: AgentSessionReleaseRequestDto(sessionId: sessionId),
            agentAuthKey: agentAuthKey,
            timeout: 4.0,
            responseType: AgentSessionClaimResponseDto.self
        )
    }

    public func getClipboard(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String
    ) async -> (ok: Bool, clipboard: AgentClipboardDto?, error: String?) {
        let result: (Bool, AgentClipboardDto?, String?) = await sendSignedJson(
            method: "GET",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/clipboard",
            payload: Optional<EmptyBody>.none,
            agentAuthKey: agentAuthKey,
            timeout: Self.defaultRequestTimeout,
            responseType: AgentClipboardDto.self
        )
        return result
    }

    public func setClipboard(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        payload: AgentClipboardSetRequestDto
    ) async -> AgentClipboardSetResponseDto {
        let (ok, data, err) = await sendSignedJson(
            method: "POST",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/clipboard",
            payload: payload,
            agentAuthKey: agentAuthKey,
            timeout: 15.0,
            responseType: AgentClipboardSetResponseDto.self
        )
        return data ?? AgentClipboardSetResponseDto(ok: ok, sha256: nil, error: ok ? nil : "NETWORK_ERROR", message: err)
    }

    public func uploadFile(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        localFileURL: URL,
        progress: (@Sendable (Double) -> Void)? = nil
    ) async -> AgentFileUploadResultDto {
        let fm = FileManager.default
        guard fm.fileExists(atPath: localFileURL.path) else {
            return AgentFileUploadResultDto(ok: false, error: "FILE_NOT_FOUND", message: "找不到要发送的本地文件。")
        }

        do {
            let attrs = try fm.attributesOfItem(atPath: localFileURL.path)
            let fileSize = (attrs[.size] as? NSNumber)?.int64Value ?? 0
            if fileSize > Self.maxUploadBytes {
                return AgentFileUploadResultDto(ok: false, error: "FILE_TOO_LARGE", message: "单次发送文件不能超过 200 MB。")
            }

            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/files/upload"
            let sanitizedLeaf = try FileTransferPathHelper.sanitizeFileName(localFileURL.lastPathComponent)
            let encodedName = Data(sanitizedLeaf.utf8).base64EncodedString()

            // Streaming SHA-256 computation so large files don't blow memory.
            let sha256Hex = try computeStreamingSha256(fileURL: localFileURL)

            let ts = Int64(Date().timeIntervalSince1970)
            let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
            let sig = AgentHmacAuth.computeSignatureFromBodyHash(
                authKey: agentAuthKey,
                method: "POST",
                path: path,
                timestamp: ts,
                nonce: nonce,
                bodySha256Hex: sha256Hex
            )

            guard let url = URL(string: baseUrl + path) else {
                return AgentFileUploadResultDto(ok: false, error: "INVALID_URL", message: "上传目标地址无效。")
            }

            var req = URLRequest(url: url, timeoutInterval: Self.defaultUploadTimeout)
            req.httpMethod = "POST"
            req.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
            req.setValue("\(fileSize)", forHTTPHeaderField: "Content-Length")
            req.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
            req.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
            req.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
            req.setValue(encodedName, forHTTPHeaderField: AgentHmacAuth.headerFileName)
            req.setValue(sha256Hex, forHTTPHeaderField: AgentHmacAuth.headerFileSha256)

            progress?(0)
            let (data, resp) = try await session.upload(for: req, fromFile: localFileURL)
            progress?(100)

            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if let parsed = try? decoder.decode(AgentFileUploadResultDto.self, from: data) {
                return parsed
            }
            if (200...299).contains(statusCode) {
                return AgentFileUploadResultDto(ok: true, fileName: sanitizedLeaf, sizeBytes: fileSize, sha256: sha256Hex)
            }
            return AgentFileUploadResultDto(
                ok: false,
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return AgentFileUploadResultDto(ok: false, error: "UPLOAD_FAILED", message: "发送文件失败：\(error.localizedDescription)")
        }
    }

    public func getDisplayState(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String
    ) async -> (ok: Bool, display: AgentDisplayStateDto?, error: String?) {
        func probe() async -> (ok: Bool, display: AgentDisplayStateDto?, error: String?) {
            await sendSignedJson(
                method: "GET",
                targetHost: targetHost,
                agentPort: agentPort,
                path: "/agent/v1/display",
                payload: Optional<EmptyBody>.none,
                agentAuthKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout,
                responseType: AgentDisplayStateDto.self
            )
        }
        let first = await probe()
        // The Windows bridge can return an empty display while starting up.
        guard first.ok, let display = first.display, display.privacyEnabled == nil,
              display.supported.isEmpty else { return first }
        do { try await Task.sleep(nanoseconds: 200_000_000) }
        catch { return first }
        return await probe()
    }

    public func applyDisplayMode(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        width: Int,
        height: Int,
        refreshRate: Int,
        sessionId: String? = nil,
        timeoutOverride: TimeInterval? = nil
    ) async -> AgentDisplayApplyResultDto {
        let (ok, data, err) = await sendSignedJson(
            method: "POST",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/display/apply",
            payload: AgentDisplayApplyRequestDto(width: width, height: height, refreshRate: refreshRate, sessionId: sessionId),
            agentAuthKey: agentAuthKey,
            timeout: timeoutOverride ?? Self.defaultRequestTimeout,
            responseType: AgentDisplayApplyResultDto.self
        )
        return data ?? AgentDisplayApplyResultDto(ok: ok, changed: false, error: ok ? nil : "NETWORK_ERROR", message: err)
    }

    public func restoreDisplayMode(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        timeoutOverride: TimeInterval? = nil
    ) async -> AgentDisplayApplyResultDto {
        let (ok, data, err) = await sendSignedJson(
            method: "POST",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/display/restore",
            payload: EmptyBody(),
            agentAuthKey: agentAuthKey,
            timeout: timeoutOverride ?? Self.defaultRequestTimeout,
            responseType: AgentDisplayApplyResultDto.self
        )
        return data ?? AgentDisplayApplyResultDto(ok: ok, changed: false, error: ok ? nil : "NETWORK_ERROR", message: err)
    }

    public func setPrivacyScreen(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        enabled: Bool
    ) async -> AgentPrivacyResultDto {
        let (ok, data, err) = await sendSignedJson(
            method: "POST",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/privacy",
            payload: AgentPrivacyRequestDto(enabled: enabled),
            agentAuthKey: agentAuthKey,
            timeout: Self.defaultRequestTimeout,
            responseType: AgentPrivacyResultDto.self
        )
        return data ?? AgentPrivacyResultDto(ok: ok, enabled: enabled, error: ok ? nil : "NETWORK_ERROR", message: err)
    }

    public func getPrivacyBackground(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String
    ) async -> (ok: Bool, info: AgentPrivacyBackgroundInfoDto?, error: String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/background"
            let req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: path,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            let parsed = try? decoder.decode(AgentPrivacyBackgroundInfoDto.self, from: data)

            if statusCode == 404 {
                let msg = "目标节点版本较旧，不支持自定义防窥背景。"
                return (
                    false,
                    AgentPrivacyBackgroundInfoDto(
                        supported: false,
                        hasBackground: false,
                        error: PrivacyBackgroundStore.errorUnsupportedHost,
                        message: msg
                    ),
                    msg
                )
            }

            if !(200...299).contains(statusCode) {
                let err = parsed?.message ?? extractErrorMessage(from: data, statusCode: statusCode)
                return (
                    false,
                    parsed ?? AgentPrivacyBackgroundInfoDto(
                        supported: false,
                        hasBackground: false,
                        error: "HTTP_\(statusCode)",
                        message: err
                    ),
                    err
                )
            }

            if let parsed {
                return (true, parsed, nil)
            }
            return (false, nil, "目标节点返回了无效的防窥背景状态。")
        } catch {
            return (false, nil, "查询目标节点防窥背景失败：\(error.localizedDescription)")
        }
    }

    public func setPrivacyBackground(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        localFileURL: URL,
        fitMode: String = PrivacyBackgroundFitMode.cover.rawValue
    ) async -> AgentPrivacyBackgroundResultDto {
        let fm = FileManager.default
        guard fm.fileExists(atPath: localFileURL.path) else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: PrivacyBackgroundStore.normalizeFitMode(fitMode),
                error: "FILE_NOT_FOUND",
                message: "找不到要上传的防窥背景图片。"
            )
        }
        do {
            let attrs = try fm.attributesOfItem(atPath: localFileURL.path)
            let fileSize = (attrs[.size] as? NSNumber)?.int64Value ?? 0
            if fileSize <= 0 {
                return AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: PrivacyBackgroundStore.normalizeFitMode(fitMode),
                    error: PrivacyBackgroundStore.errorInvalidFormat,
                    message: "图片文件为空。"
                )
            }
            if fileSize > PrivacyBackgroundStore.maxFileSizeBytes {
                return AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: PrivacyBackgroundStore.normalizeFitMode(fitMode),
                    error: PrivacyBackgroundStore.errorFileTooLarge,
                    message: "防窥背景图片不能超过 20 MB。"
                )
            }
            let bytes = try Data(contentsOf: localFileURL)
            return await setPrivacyBackground(
                targetHost: targetHost,
                agentPort: agentPort,
                agentAuthKey: agentAuthKey,
                fileName: localFileURL.lastPathComponent,
                data: bytes,
                fitMode: fitMode
            )
        } catch {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: PrivacyBackgroundStore.normalizeFitMode(fitMode),
                error: "UPLOAD_FAILED",
                message: "读取防窥背景图片失败：\(error.localizedDescription)"
            )
        }
    }

    public func setPrivacyBackground(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        fileName: String,
        data: Data,
        fitMode: String = PrivacyBackgroundFitMode.cover.rawValue
    ) async -> AgentPrivacyBackgroundResultDto {
        guard !data.isEmpty else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: PrivacyBackgroundStore.normalizeFitMode(fitMode),
                error: PrivacyBackgroundStore.errorInvalidFormat,
                message: "图片数据为空。"
            )
        }

        guard Int64(data.count) <= PrivacyBackgroundStore.maxFileSizeBytes else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: PrivacyBackgroundStore.normalizeFitMode(fitMode),
                error: PrivacyBackgroundStore.errorFileTooLarge,
                message: "防窥背景图片不能超过 20 MB。"
            )
        }

        guard let normalizedFit = PrivacyBackgroundStore.tryNormalizeFitMode(fitMode) else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                error: PrivacyBackgroundStore.errorInvalidFitMode,
                message: "填充模式无效，仅支持 cover 或 contain。"
            )
        }

        guard PrivacyBackgroundStore.detectFormat(data: data) != nil else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: normalizedFit,
                error: PrivacyBackgroundStore.errorInvalidFormat,
                message: "不支持的图片格式，仅支持 PNG、JPEG、BMP、WebP 与 GIF。"
            )
        }

        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/background"
            let sanitizedLeaf = try FileTransferPathHelper.sanitizeFileName(fileName)
            let encodedName = Data(sanitizedLeaf.utf8).base64EncodedString()
            let sha256Hex = CryptoHexHelpers.sha256Hex(data)

            let ts = Int64(Date().timeIntervalSince1970)
            let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
            let sig = AgentHmacAuth.computeSignatureFromBodyHash(
                authKey: agentAuthKey,
                method: "POST",
                path: path,
                timestamp: ts,
                nonce: nonce,
                bodySha256Hex: sha256Hex
            )

            guard let url = URL(string: baseUrl + path) else {
                return AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: normalizedFit,
                    error: "INVALID_URL",
                    message: "防窥背景上传地址无效。"
                )
            }

            var req = URLRequest(url: url, timeoutInterval: Self.defaultUploadTimeout)
            req.httpMethod = "POST"
            req.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
            req.setValue("\(data.count)", forHTTPHeaderField: "Content-Length")
            req.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
            req.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
            req.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
            req.setValue(encodedName, forHTTPHeaderField: AgentHmacAuth.headerFileName)
            req.setValue(sha256Hex, forHTTPHeaderField: AgentHmacAuth.headerFileSha256)
            req.setValue(normalizedFit, forHTTPHeaderField: AgentHmacAuth.headerPrivacyFit)

            let (respData, resp) = try await session.upload(for: req, from: data)
            return parsePrivacyBackgroundResponse(data: respData, resp: resp)
        } catch {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: normalizedFit,
                error: "UPLOAD_FAILED",
                message: "上传防窥背景失败：\(error.localizedDescription)"
            )
        }
    }

    public func setPrivacyBackgroundFitMode(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        fitMode: String
    ) async -> AgentPrivacyBackgroundResultDto {
        guard let normalizedFit = PrivacyBackgroundStore.tryNormalizeFitMode(fitMode) else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                error: PrivacyBackgroundStore.errorInvalidFitMode,
                message: "填充模式无效，仅支持 cover 或 contain。"
            )
        }

        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/background"
            let emptySha = CryptoHexHelpers.sha256Hex(Data())
            let ts = Int64(Date().timeIntervalSince1970)
            let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
            let sig = AgentHmacAuth.computeSignatureFromBodyHash(
                authKey: agentAuthKey,
                method: "POST",
                path: path,
                timestamp: ts,
                nonce: nonce,
                bodySha256Hex: emptySha
            )

            guard let url = URL(string: baseUrl + path) else {
                return AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: normalizedFit,
                    error: "INVALID_URL",
                    message: "目标节点地址无效。"
                )
            }

            var req = URLRequest(url: url, timeoutInterval: Self.defaultRequestTimeout)
            req.httpMethod = "POST"
            req.httpBody = Data()
            req.setValue("0", forHTTPHeaderField: "Content-Length")
            req.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
            req.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
            req.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
            req.setValue(emptySha, forHTTPHeaderField: AgentHmacAuth.headerFileSha256)
            req.setValue(normalizedFit, forHTTPHeaderField: AgentHmacAuth.headerPrivacyFit)

            let (respData, resp) = try await session.data(for: req)
            return parsePrivacyBackgroundResponse(data: respData, resp: resp)
        } catch {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: normalizedFit,
                error: "NETWORK_ERROR",
                message: "更新防窥背景填充模式失败：\(error.localizedDescription)"
            )
        }
    }

    public func clearPrivacyBackground(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String
    ) async -> AgentPrivacyBackgroundResultDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/background"
            let req = try buildSignedRequest(
                method: "DELETE",
                baseUrl: baseUrl,
                path: path,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (respData, resp) = try await session.data(for: req)
            return parsePrivacyBackgroundResponse(data: respData, resp: resp)
        } catch {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                error: "NETWORK_ERROR",
                message: "清除防窥背景失败：\(error.localizedDescription)"
            )
        }
    }

    private func parsePrivacyBackgroundResponse(data: Data, resp: URLResponse) -> AgentPrivacyBackgroundResultDto {
        let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
        if statusCode == 404 {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                error: PrivacyBackgroundStore.errorUnsupportedHost,
                message: "目标节点版本较旧，不支持自定义防窥背景。"
            )
        }
        if let parsed = try? decoder.decode(AgentPrivacyBackgroundResultDto.self, from: data) {
            return parsed
        }
        if (200...299).contains(statusCode) {
            return AgentPrivacyBackgroundResultDto(ok: true, hasBackground: false)
        }
        return AgentPrivacyBackgroundResultDto(
            ok: false,
            hasBackground: false,
            error: "HTTP_\(statusCode)",
            message: extractErrorMessage(from: data, statusCode: statusCode)
        )
    }

    public func executePowerAction(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        action: String
    ) async -> AgentPowerResultDto {
        let (ok, data, err) = await sendSignedJson(
            method: "POST",
            targetHost: targetHost,
            agentPort: agentPort,
            path: "/agent/v1/power",
            payload: AgentPowerRequestDto(action: action),
            agentAuthKey: agentAuthKey,
            timeout: Self.defaultRequestTimeout,
            responseType: AgentPowerResultDto.self
        )
        return data ?? AgentPowerResultDto(ok: ok, action: action, error: ok ? nil : "NETWORK_ERROR", message: err)
    }

    // MARK: - Privacy 2.0 Theme, Security & Real-Time SSE Events

    public func getPrivacyTheme(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String
    ) async -> (ok: Bool, theme: PrivacyThemeConfigDto?, error: String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/theme"
            let req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: path,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            let parsed = try? decoder.decode(PrivacyThemeConfigDto.self, from: data)

            if statusCode == 404 {
                let msg = "目标节点版本较旧，不支持动态防窥主题配置。"
                return (
                    false,
                    PrivacyThemeConfigDto(
                        supported: false,
                        error: PrivacyBackgroundConstants.errorUnsupportedHost,
                        message: msg
                    ),
                    msg
                )
            }

            if !(200...299).contains(statusCode) {
                let err = parsed?.message ?? extractErrorMessage(from: data, statusCode: statusCode)
                return (
                    false,
                    parsed ?? PrivacyThemeConfigDto(
                        supported: false,
                        error: "HTTP_\(statusCode)",
                        message: err
                    ),
                    err
                )
            }

            if let parsed {
                return (true, parsed, nil)
            }
            return (false, nil, "目标节点返回了无效的防窥主题配置。")
        } catch {
            return (false, nil, "查询目标节点防窥主题配置失败：\(error.localizedDescription)")
        }
    }

    public func setPrivacyTheme(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        request: PrivacyThemeUpdateRequestDto
    ) async -> PrivacyThemeResultDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/theme"
            let bodyData = try encoder.encode(request)
            let req = try buildSignedRequest(
                method: "PUT",
                baseUrl: baseUrl,
                path: path,
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0

            if statusCode == 404 {
                return PrivacyThemeResultDto(
                    ok: false,
                    theme: nil,
                    error: PrivacyBackgroundConstants.errorUnsupportedHost,
                    message: "目标节点版本较旧，不支持动态防窥主题配置。"
                )
            }

            if let parsed = try? decoder.decode(PrivacyThemeResultDto.self, from: data) {
                return parsed
            }
            if (200...299).contains(statusCode) {
                return PrivacyThemeResultDto(ok: true)
            }
            return PrivacyThemeResultDto(
                ok: false,
                theme: nil,
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return PrivacyThemeResultDto(
                ok: false,
                theme: nil,
                error: "NETWORK_ERROR",
                message: "更新防窥主题配置失败：\(error.localizedDescription)"
            )
        }
    }

    public func getPrivacySecurity(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String
    ) async -> (ok: Bool, settings: PrivacySecuritySettingsDto?, error: String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/security"
            let req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: path,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            let parsed = try? decoder.decode(PrivacySecuritySettingsDto.self, from: data)

            if statusCode == 404 {
                let msg = "目标节点版本较旧，不支持防窥入侵安全设置。"
                return (
                    false,
                    PrivacySecuritySettingsDto(
                        supported: false,
                        error: PrivacyBackgroundConstants.errorUnsupportedHost,
                        message: msg
                    ),
                    msg
                )
            }

            if !(200...299).contains(statusCode) {
                let err = parsed?.message ?? extractErrorMessage(from: data, statusCode: statusCode)
                return (
                    false,
                    parsed ?? PrivacySecuritySettingsDto(
                        supported: false,
                        error: "HTTP_\(statusCode)",
                        message: err
                    ),
                    err
                )
            }

            if let parsed {
                return (true, parsed, nil)
            }
            return (false, nil, "目标节点返回了无效的防窥安全设置。")
        } catch {
            return (false, nil, "查询目标节点防窥安全设置失败：\(error.localizedDescription)")
        }
    }

    public func setPrivacySecurity(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        request: PrivacySecurityUpdateRequestDto
    ) async -> PrivacySecurityResultDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/privacy/security"
            let bodyData = try encoder.encode(request)
            let req = try buildSignedRequest(
                method: "PUT",
                baseUrl: baseUrl,
                path: path,
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0

            if statusCode == 404 {
                return PrivacySecurityResultDto(
                    ok: false,
                    settings: nil,
                    error: PrivacyBackgroundConstants.errorUnsupportedHost,
                    message: "目标节点版本较旧，不支持防窥入侵安全设置。"
                )
            }

            if let parsed = try? decoder.decode(PrivacySecurityResultDto.self, from: data) {
                return parsed
            }
            if (200...299).contains(statusCode) {
                return PrivacySecurityResultDto(ok: true)
            }
            return PrivacySecurityResultDto(
                ok: false,
                settings: nil,
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return PrivacySecurityResultDto(
                ok: false,
                settings: nil,
                error: "NETWORK_ERROR",
                message: "更新防窥安全设置失败：\(error.localizedDescription)"
            )
        }
    }

    /// Subscribes to the host agent's HMAC-authenticated `GET /agent/v1/events` SSE stream.
    /// Reads raw bytes (preserving empty separator lines) and tears down cleanly on Task cancellation.
    public func subscribeEvents(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        onEvent: @escaping @Sendable (AgentEventEnvelopeDto) async -> Void,
        onConnected: (@Sendable () -> Void)? = nil,
        onHeartbeat: (@Sendable (String) -> Void)? = nil,
        connectTimeoutOverride: TimeInterval? = nil
    ) async -> (ok: Bool, statusCode: Int, error: String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let path = "/agent/v1/events"
            var req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: path,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: connectTimeoutOverride ?? 60.0
            )
            req.setValue("text/event-stream", forHTTPHeaderField: "Accept")
            req.setValue("no-cache", forHTTPHeaderField: "Cache-Control")

            let (asyncBytes, resp) = try await sseSession.bytes(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if !(200...299).contains(statusCode) {
                var errBytes = Data()
                for try await byte in asyncBytes {
                    errBytes.append(byte)
                    if errBytes.count >= 4096 { break }
                }
                return (false, statusCode, extractErrorMessage(from: errBytes, statusCode: statusCode))
            }

            onConnected?()

            var parser = AgentSseEventParser()
            var lineBuffer: [UInt8] = []
            lineBuffer.reserveCapacity(512)
            let maxLineBytes = 256 * 1024

            for try await byte in asyncBytes {
                if Task.isCancelled {
                    return (true, statusCode, nil)
                }

                if byte == 0x0A { // '\n'
                    if lineBuffer.last == 0x0D { // '\r'
                        lineBuffer.removeLast()
                    }
                    let line = String(decoding: lineBuffer, as: UTF8.self)
                    lineBuffer.removeAll(keepingCapacity: true)

                    if let frame = parser.feedLine(line) {
                        switch frame {
                        case .event(let envelope):
                            await onEvent(envelope)
                        case .heartbeat(let comment):
                            onHeartbeat?(comment)
                        case .comment:
                            break
                        }
                    }
                } else if lineBuffer.count < maxLineBytes {
                    lineBuffer.append(byte)
                }
            }

            if !lineBuffer.isEmpty {
                let tail = String(decoding: lineBuffer, as: UTF8.self)
                if let frame = parser.feedLine(tail), case .event(let env) = frame {
                    await onEvent(env)
                }
            }
            if let flushed = parser.flush(), case .event(let env) = flushed {
                await onEvent(env)
            }

            return (true, statusCode, nil)
        } catch is CancellationError {
            return (true, 200, nil)
        } catch let urlErr as URLError where urlErr.code == .cancelled {
            return (true, 200, nil)
        } catch {
            if Task.isCancelled {
                return (true, 200, nil)
            }
            return (false, 0, "实时事件流连接中断：\(error.localizedDescription)")
        }
    }

    // MARK: - Phase 2 Lite Console Endpoints

    public func getMetrics(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        timeoutOverride: TimeInterval? = nil
    ) async -> AgentMetricsResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: "/agent/v1/metrics",
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: timeoutOverride ?? Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if statusCode == 404 {
                return AgentMetricsResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.notFound,
                    error: LiteConsoleErrorCodes.notFound,
                    message: "目标节点版本较旧，不支持实时硬件指标。"
                )
            }
            if let parsed = try? decoder.decode(AgentMetricsResponseDto.self, from: data) {
                return parsed
            }
            return AgentMetricsResponseDto(
                ok: false,
                errorCode: "HTTP_\(statusCode)",
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return AgentMetricsResponseDto(
                ok: false,
                errorCode: "NETWORK_ERROR",
                error: "NETWORK_ERROR",
                message: "获取实时硬件指标失败：\(error.localizedDescription)"
            )
        }
    }

    public func getThumbnail(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        maxWidth: Int = LiteConsolePolicy.defaultThumbnailMaxWidth,
        quality: Int = LiteConsolePolicy.defaultThumbnailQuality,
        timeoutOverride: TimeInterval? = nil
    ) async -> AgentThumbnailCaptureResult {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let w = LiteConsolePolicy.normalizeThumbnailMaxWidth(maxWidth)
            let q = LiteConsolePolicy.normalizeThumbnailQuality(quality)
            let req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: "/agent/v1/preview/thumbnail",
                query: "maxWidth=\(w)&quality=\(q)",
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: timeoutOverride ?? Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            guard let http = resp as? HTTPURLResponse else {
                return AgentThumbnailCaptureResult(ok: false, errorCode: "INVALID_RESPONSE", message: "无效的缩略图响应。")
            }
            if (200...299).contains(http.statusCode) {
                let width = Int(http.value(forHTTPHeaderField: LiteConsoleHeaders.thumbnailWidth) ?? "") ?? 0
                let height = Int(http.value(forHTTPHeaderField: LiteConsoleHeaders.thumbnailHeight) ?? "") ?? 0
                return AgentThumbnailCaptureResult(ok: true, jpegBytes: data, width: width, height: height)
            }
            if http.statusCode == 423 || http.statusCode == 409 {
                if let blocked = try? decoder.decode(AgentThumbnailBlockedDto.self, from: data) {
                    return AgentThumbnailCaptureResult(
                        ok: false,
                        blockedReason: blocked.blockedReason,
                        errorCode: blocked.errorCode,
                        message: blocked.message
                    )
                }
                return AgentThumbnailCaptureResult(
                    ok: false,
                    blockedReason: ThumbnailBlockedReasons.privacyActive,
                    errorCode: LiteConsoleErrorCodes.thumbnailBlocked,
                    message: "被控端当前拒绝提供桌面缩略图。"
                )
            }
            if http.statusCode == 404 {
                return AgentThumbnailCaptureResult(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.notFound,
                    message: "目标节点版本较旧，不支持桌面实时缩略图。"
                )
            }
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "HTTP_\(http.statusCode)",
                message: extractErrorMessage(from: data, statusCode: http.statusCode)
            )
        } catch {
            return AgentThumbnailCaptureResult(
                ok: false,
                errorCode: "NETWORK_ERROR",
                message: "拉取桌面缩略图失败：\(error.localizedDescription)"
            )
        }
    }

    public func authenticateConsole(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        securityPin: String?,
        controllerDeviceKey: String,
        controllerDeviceName: String? = nil
    ) async -> AgentConsoleAuthResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let payload = AgentConsoleAuthRequestDto(
                securityPin: securityPin,
                controllerDeviceKey: controllerDeviceKey,
                controllerDeviceName: controllerDeviceName
            )
            let bodyData = try encoder.encode(payload)
            let req = try buildSignedRequest(
                method: "POST",
                baseUrl: baseUrl,
                path: "/agent/v1/console/auth",
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if statusCode == 404 {
                return AgentConsoleAuthResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.notFound,
                    error: LiteConsoleErrorCodes.notFound,
                    message: "目标节点版本较旧，不支持轻控制台。"
                )
            }
            if let parsed = try? decoder.decode(AgentConsoleAuthResponseDto.self, from: data) {
                return parsed
            }
            return AgentConsoleAuthResponseDto(
                ok: false,
                errorCode: "HTTP_\(statusCode)",
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return AgentConsoleAuthResponseDto(
                ok: false,
                errorCode: "NETWORK_ERROR",
                error: "NETWORK_ERROR",
                message: "轻控制台安全认证请求失败：\(error.localizedDescription)"
            )
        }
    }

    public func listFiles(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        path: String? = nil,
        credentials: AgentConsoleCredentials? = nil
    ) async -> AgentFileListResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let query: String?
            if let path, !path.isEmpty {
                query = "path=\(Self.percentEncodeQueryValue(path))"
            } else {
                query = nil
            }
            var req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: "/agent/v1/files/list",
                query: query,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            applyConsoleCredentials(&req, credentials: credentials)
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if statusCode == 404 && (try? decoder.decode(AgentFileListResponseDto.self, from: data)) == nil {
                return AgentFileListResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.notFound,
                    error: LiteConsoleErrorCodes.notFound,
                    message: "目标节点版本较旧，不支持远程文件管理。"
                )
            }
            if let parsed = try? decoder.decode(AgentFileListResponseDto.self, from: data) {
                return parsed
            }
            return AgentFileListResponseDto(
                ok: false,
                errorCode: "HTTP_\(statusCode)",
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return AgentFileListResponseDto(
                ok: false,
                errorCode: "NETWORK_ERROR",
                error: "NETWORK_ERROR",
                message: "浏览远程目录失败：\(error.localizedDescription)"
            )
        }
    }

    public func uploadFileChunked(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        localFileURL: URL,
        destinationDir: String? = nil,
        fileNameOverride: String? = nil,
        chunkSize: Int = LiteConsolePolicy.defaultChunkSizeBytes,
        overwrite: Bool = false,
        credentials: AgentConsoleCredentials? = nil,
        progress: (@Sendable (LiteConsoleTransferProgress) -> Void)? = nil
    ) async -> AgentChunkedUploadCommitResponseDto {
        let fm = FileManager.default
        guard fm.fileExists(atPath: localFileURL.path) else {
            return AgentChunkedUploadCommitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.fileNotFound,
                error: LiteConsoleErrorCodes.fileNotFound,
                message: "找不到要上传的本地文件。"
            )
        }

        do {
            let attrs = try fm.attributesOfItem(atPath: localFileURL.path)
            let totalBytes = (attrs[.size] as? NSNumber)?.int64Value ?? 0
            if totalBytes > LiteConsolePolicy.maxChunkedUploadBytes {
                return AgentChunkedUploadCommitResponseDto(
                    ok: false,
                    errorCode: LiteConsoleErrorCodes.payloadTooLarge,
                    error: LiteConsoleErrorCodes.payloadTooLarge,
                    message: "文件大小超过 64 GiB 限制。"
                )
            }

            let rawName = (fileNameOverride?.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty == false)
                ? fileNameOverride!
                : localFileURL.lastPathComponent
            let sanitizedLeaf = try FileTransferPathHelper.sanitizeFileName(rawName)
            let fullSha256 = try computeStreamingSha256(fileURL: localFileURL)
            let resolvedChunkSize = LiteConsolePolicy.normalizeChunkSize(chunkSize)

            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let initBody = try encoder.encode(AgentChunkedUploadInitRequestDto(
                destinationDir: destinationDir,
                fileName: sanitizedLeaf,
                totalBytes: totalBytes,
                sha256: fullSha256,
                chunkSize: resolvedChunkSize,
                overwrite: overwrite
            ))
            var initReq = try buildSignedRequest(
                method: "POST",
                baseUrl: baseUrl,
                path: "/agent/v1/files/upload/init",
                bodyData: initBody,
                authKey: agentAuthKey,
                timeout: 15.0
            )
            applyConsoleCredentials(&initReq, credentials: credentials)

            let (initData, initResp) = try await session.data(for: initReq)
            let initStatus = (initResp as? HTTPURLResponse)?.statusCode ?? 0
            guard let initParsed = try? decoder.decode(AgentChunkedUploadInitResponseDto.self, from: initData),
                  (200...299).contains(initStatus),
                  initParsed.ok,
                  let uploadId = initParsed.uploadId else {
                let parsedErr = try? decoder.decode(AgentChunkedUploadInitResponseDto.self, from: initData)
                return AgentChunkedUploadCommitResponseDto(
                    ok: false,
                    errorCode: parsedErr?.errorCode ?? parsedErr?.error ?? "HTTP_\(initStatus)",
                    error: parsedErr?.error ?? "HTTP_\(initStatus)",
                    message: parsedErr?.message ?? extractErrorMessage(from: initData, statusCode: initStatus)
                )
            }

            let actualChunkSize = max(LiteConsolePolicy.minChunkSizeBytes, initParsed.chunkSize)
            let totalChunks = initParsed.totalChunks
            let receivedSet = Set(initParsed.receivedChunkIndices ?? [])

            var transferredBytes: Int64 = 0
            for idx in receivedSet where idx >= 0 && idx < totalChunks {
                let isLast = idx == totalChunks - 1
                let len = isLast ? (totalBytes - Int64(idx) * Int64(actualChunkSize)) : Int64(actualChunkSize)
                transferredBytes += max(0, len)
            }
            progress?(LiteConsoleTransferProgress(
                bytesTransferred: transferredBytes,
                totalBytes: totalBytes,
                currentChunk: receivedSet.count,
                totalChunks: totalChunks
            ))

            if totalChunks > 0 {
                let handle = try FileHandle(forReadingFrom: localFileURL)
                defer { try? handle.close() }

                for idx in 0..<totalChunks {
                    if Task.isCancelled {
                        return AgentChunkedUploadCommitResponseDto(
                            ok: false,
                            errorCode: "CANCELLED",
                            error: "CANCELLED",
                            message: "上传已取消（保留已传分片，下次可断点续传）。"
                        )
                    }
                    if receivedSet.contains(idx) { continue }

                    let offset = UInt64(idx) * UInt64(actualChunkSize)
                    let expectedLen = Int(min(Int64(actualChunkSize), totalBytes - Int64(offset)))
                    try handle.seek(toOffset: offset)
                    let chunkData = try handle.read(upToCount: expectedLen) ?? Data()
                    let chunkSha = CryptoHexHelpers.sha256Hex(chunkData)

                    let ts = Int64(Date().timeIntervalSince1970)
                    let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
                    let path = "/agent/v1/files/upload/chunk"
                    let sig = AgentHmacAuth.computeSignatureFromBodyHash(
                        authKey: agentAuthKey,
                        method: "PUT",
                        path: path,
                        timestamp: ts,
                        nonce: nonce,
                        bodySha256Hex: chunkSha
                    )

                    let query = "uploadId=\(Self.percentEncodeQueryValue(uploadId))&index=\(idx)"
                    guard let url = URL(string: "\(baseUrl)\(path)?\(query)") else {
                        throw RemoteDeskError.validationError("无效的分片上传 URL。")
                    }

                    var putReq = URLRequest(url: url, timeoutInterval: Self.defaultUploadTimeout)
                    putReq.httpMethod = "PUT"
                    putReq.setValue("application/octet-stream", forHTTPHeaderField: "Content-Type")
                    putReq.setValue("\(chunkData.count)", forHTTPHeaderField: "Content-Length")
                    putReq.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
                    putReq.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
                    putReq.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
                    putReq.setValue(chunkSha, forHTTPHeaderField: LiteConsoleHeaders.chunkSha256)
                    applyConsoleCredentials(&putReq, credentials: credentials)

                    let (chunkRespData, chunkResp) = try await session.upload(for: putReq, from: chunkData)
                    let chunkStatus = (chunkResp as? HTTPURLResponse)?.statusCode ?? 0
                    let parsedChunk = try? decoder.decode(AgentChunkedUploadChunkResponseDto.self, from: chunkRespData)
                    guard (200...299).contains(chunkStatus), parsedChunk?.ok == true else {
                        return AgentChunkedUploadCommitResponseDto(
                            ok: false,
                            errorCode: parsedChunk?.errorCode ?? parsedChunk?.error ?? "HTTP_\(chunkStatus)",
                            error: parsedChunk?.error ?? "HTTP_\(chunkStatus)",
                            message: parsedChunk?.message ?? extractErrorMessage(from: chunkRespData, statusCode: chunkStatus)
                        )
                    }

                    transferredBytes += Int64(chunkData.count)
                    progress?(LiteConsoleTransferProgress(
                        bytesTransferred: transferredBytes,
                        totalBytes: totalBytes,
                        currentChunk: idx + 1,
                        totalChunks: totalChunks
                    ))
                }
            }

            let commitBody = try encoder.encode(AgentChunkedUploadCommitRequestDto(uploadId: uploadId))
            var commitReq = try buildSignedRequest(
                method: "POST",
                baseUrl: baseUrl,
                path: "/agent/v1/files/upload/commit",
                bodyData: commitBody,
                authKey: agentAuthKey,
                timeout: Self.defaultUploadTimeout
            )
            applyConsoleCredentials(&commitReq, credentials: credentials)

            let (commitData, commitResp) = try await session.data(for: commitReq)
            let commitStatus = (commitResp as? HTTPURLResponse)?.statusCode ?? 0
            if let parsed = try? decoder.decode(AgentChunkedUploadCommitResponseDto.self, from: commitData) {
                return parsed
            }
            return AgentChunkedUploadCommitResponseDto(
                ok: false,
                errorCode: "HTTP_\(commitStatus)",
                error: "HTTP_\(commitStatus)",
                message: extractErrorMessage(from: commitData, statusCode: commitStatus)
            )
        } catch is CancellationError {
            return AgentChunkedUploadCommitResponseDto(
                ok: false,
                errorCode: "CANCELLED",
                error: "CANCELLED",
                message: "上传已取消。"
            )
        } catch {
            return AgentChunkedUploadCommitResponseDto(
                ok: false,
                errorCode: "UPLOAD_FAILED",
                error: "UPLOAD_FAILED",
                message: "分片上传失败：\(error.localizedDescription)"
            )
        }
    }

    public func downloadFile(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        remotePath: String,
        destinationURL: URL,
        credentials: AgentConsoleCredentials? = nil,
        progress: (@Sendable (LiteConsoleTransferProgress) -> Void)? = nil
    ) async -> (ok: Bool, savedURL: URL?, sizeBytes: Int64, errorCode: String?, message: String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let fm = FileManager.default
            try fm.createDirectory(at: destinationURL.deletingLastPathComponent(), withIntermediateDirectories: true)

            let partURL = URL(fileURLWithPath: destinationURL.path + ".rdpart")
            var existingBytes: Int64 = 0
            if fm.fileExists(atPath: partURL.path),
               let attrs = try? fm.attributesOfItem(atPath: partURL.path),
               let size = (attrs[.size] as? NSNumber)?.int64Value, size > 0 {
                existingBytes = size
            }

            let query = "path=\(Self.percentEncodeQueryValue(remotePath))"
            var req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: "/agent/v1/files/download",
                query: query,
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultUploadTimeout
            )
            applyConsoleCredentials(&req, credentials: credentials)
            if existingBytes > 0 {
                req.setValue("bytes=\(existingBytes)-", forHTTPHeaderField: "Range")
            }

            let (asyncBytes, resp) = try await session.bytes(for: req)
            guard let http = resp as? HTTPURLResponse else {
                return (false, nil, 0, "INVALID_RESPONSE", "无效的下载响应。")
            }

            if http.statusCode == 416 && existingBytes > 0 {
                // Stale partial file larger than remote file; clear and restart cleanly.
                try? fm.removeItem(at: partURL)
                return await downloadFile(
                    targetHost: targetHost,
                    agentPort: agentPort,
                    agentAuthKey: agentAuthKey,
                    remotePath: remotePath,
                    destinationURL: destinationURL,
                    credentials: credentials,
                    progress: progress
                )
            }

            guard http.statusCode == 200 || http.statusCode == 206 else {
                var errData = Data()
                for try await byte in asyncBytes {
                    errData.append(byte)
                    if errData.count >= 4096 { break }
                }
                let parsedErr = try? decoder.decode(AgentLiteConsoleErrorDto.self, from: errData)
                return (
                    false,
                    nil,
                    0,
                    parsedErr?.errorCode ?? "HTTP_\(http.statusCode)",
                    parsedErr?.message ?? extractErrorMessage(from: errData, statusCode: http.statusCode)
                )
            }

            let isPartial = http.statusCode == 206 && existingBytes > 0
            let headerFileSize = Int64(http.value(forHTTPHeaderField: LiteConsoleHeaders.fileSize) ?? "") ?? 0
            let contentLength = Int64(http.value(forHTTPHeaderField: "Content-Length") ?? "") ?? 0
            let totalBytes = headerFileSize > 0 ? headerFileSize : (isPartial ? existingBytes + contentLength : contentLength)

            if !isPartial {
                try? fm.removeItem(at: partURL)
                fm.createFile(atPath: partURL.path, contents: nil)
                existingBytes = 0
            } else if !fm.fileExists(atPath: partURL.path) {
                fm.createFile(atPath: partURL.path, contents: nil)
                existingBytes = 0
            }

            let handle = try FileHandle(forWritingTo: partURL)
            defer { try? handle.close() }
            if isPartial {
                _ = try handle.seekToEnd()
            }

            var received = existingBytes
            var buffer = Data()
            buffer.reserveCapacity(64 * 1024)
            var lastProgressEmit = Date()

            progress?(LiteConsoleTransferProgress(bytesTransferred: received, totalBytes: totalBytes))

            for try await byte in asyncBytes {
                if Task.isCancelled {
                    if !buffer.isEmpty {
                        try? handle.write(contentsOf: buffer)
                    }
                    return (false, nil, received, "CANCELLED", "下载已暂停（支持断点续传）。")
                }
                buffer.append(byte)
                if buffer.count >= 64 * 1024 {
                    try handle.write(contentsOf: buffer)
                    received += Int64(buffer.count)
                    buffer.removeAll(keepingCapacity: true)
                    let now = Date()
                    if now.timeIntervalSince(lastProgressEmit) >= 0.1 {
                        lastProgressEmit = now
                        progress?(LiteConsoleTransferProgress(bytesTransferred: received, totalBytes: totalBytes))
                    }
                }
            }

            if !buffer.isEmpty {
                try handle.write(contentsOf: buffer)
                received += Int64(buffer.count)
                buffer.removeAll(keepingCapacity: false)
            }
            try handle.close()

            if fm.fileExists(atPath: destinationURL.path) {
                _ = try fm.replaceItemAt(destinationURL, withItemAt: partURL)
            } else {
                try fm.moveItem(at: partURL, to: destinationURL)
            }

            progress?(LiteConsoleTransferProgress(bytesTransferred: received, totalBytes: max(totalBytes, received)))
            return (true, destinationURL, received, nil, "文件下载完成。")
        } catch is CancellationError {
            return (false, nil, 0, "CANCELLED", "下载已暂停。")
        } catch {
            return (false, nil, 0, "DOWNLOAD_FAILED", "下载文件失败：\(error.localizedDescription)")
        }
    }

    public func listProcesses(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        credentials: AgentConsoleCredentials? = nil
    ) async -> AgentProcessListResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            var req = try buildSignedRequest(
                method: "GET",
                baseUrl: baseUrl,
                path: "/agent/v1/processes",
                bodyData: Data(),
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            applyConsoleCredentials(&req, credentials: credentials)
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if let parsed = try? decoder.decode(AgentProcessListResponseDto.self, from: data) {
                return parsed
            }
            return AgentProcessListResponseDto(
                ok: false,
                errorCode: statusCode == 404 ? LiteConsoleErrorCodes.notFound : "HTTP_\(statusCode)",
                error: statusCode == 404 ? LiteConsoleErrorCodes.notFound : "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return AgentProcessListResponseDto(
                ok: false,
                errorCode: "NETWORK_ERROR",
                error: "NETWORK_ERROR",
                message: "获取进程列表失败：\(error.localizedDescription)"
            )
        }
    }

    public func killProcess(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        pid: Int,
        force: Bool = false,
        credentials: AgentConsoleCredentials? = nil
    ) async -> AgentProcessKillResponseDto {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let bodyData = try encoder.encode(AgentProcessKillRequestDto(pid: pid, force: force))
            var req = try buildSignedRequest(
                method: "POST",
                baseUrl: baseUrl,
                path: "/agent/v1/processes/kill",
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: Self.defaultRequestTimeout
            )
            applyConsoleCredentials(&req, credentials: credentials)
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            if let parsed = try? decoder.decode(AgentProcessKillResponseDto.self, from: data) {
                return parsed
            }
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: "HTTP_\(statusCode)",
                error: "HTTP_\(statusCode)",
                message: extractErrorMessage(from: data, statusCode: statusCode)
            )
        } catch {
            return AgentProcessKillResponseDto(
                ok: false,
                pid: pid,
                errorCode: "NETWORK_ERROR",
                error: "NETWORK_ERROR",
                message: "终止进程失败：\(error.localizedDescription)"
            )
        }
    }

    public func openTerminalWebSocket(
        targetHost: String,
        agentPort: Int,
        agentAuthKey: String,
        cols: Int = LiteConsolePolicy.defaultTerminalCols,
        rows: Int = LiteConsolePolicy.defaultTerminalRows,
        credentials: AgentConsoleCredentials? = nil
    ) throws -> AgentTerminalWebSocketClient {
        let formattedHost = try DeviceProfile.formatHostForUri(targetHost)
        let path = "/agent/v1/terminal/ws"
        let ts = Int64(Date().timeIntervalSince1970)
        let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
        let emptySha = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
        let sig = AgentHmacAuth.computeSignatureFromBodyHash(
            authKey: agentAuthKey,
            method: "GET",
            path: path,
            timestamp: ts,
            nonce: nonce,
            bodySha256Hex: emptySha
        )
        let (normCols, normRows) = LiteConsolePolicy.normalizeTerminalSize(cols: cols, rows: rows)
        var queryItems: [String] = [
            "cols=\(normCols)",
            "rows=\(normRows)",
            "ts=\(ts)",
            "nonce=\(Self.percentEncodeQueryValue(nonce))",
            "sig=\(sig)",
        ]
        if let creds = credentials {
            if let token = creds.consoleToken, !token.isEmpty {
                queryItems.append("consoleToken=\(Self.percentEncodeQueryValue(token))")
            }
            if !creds.controllerDeviceKey.isEmpty {
                queryItems.append("deviceKey=\(Self.percentEncodeQueryValue(creds.controllerDeviceKey))")
            }
        }

        let wsUrlString = "ws://\(formattedHost):\(agentPort)\(path)?\(queryItems.joined(separator: "&"))"
        guard let wsUrl = URL(string: wsUrlString) else {
            throw RemoteDeskError.validationError("无效的微型终端 WebSocket URL。")
        }

        var req = URLRequest(url: wsUrl, timeoutInterval: 15.0)
        req.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
        req.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
        req.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
        applyConsoleCredentials(&req, credentials: credentials)

        let task = sseSession.webSocketTask(with: req)
        return AgentTerminalWebSocketClient(task: task)
    }

    // MARK: - Helpers

    private func applyConsoleCredentials(_ request: inout URLRequest, credentials: AgentConsoleCredentials?) {
        guard let credentials else { return }
        if let token = credentials.consoleToken, !token.isEmpty {
            request.setValue(token, forHTTPHeaderField: LiteConsoleHeaders.consoleToken)
        }
        if !credentials.controllerDeviceKey.isEmpty {
            request.setValue(credentials.controllerDeviceKey, forHTTPHeaderField: LiteConsoleHeaders.deviceKey)
        }
    }

    private static func percentEncodeQueryValue(_ raw: String) -> String {
        var allowed = CharacterSet.urlQueryAllowed
        allowed.remove(charactersIn: "+&=%#?/")
        return raw.addingPercentEncoding(withAllowedCharacters: allowed) ?? raw
    }

    private struct EmptyBody: Encodable {}

    private func sendSignedJson<P: Encodable, R: Decodable>(
        method: String,
        targetHost: String,
        agentPort: Int,
        path: String,
        payload: P?,
        agentAuthKey: String,
        timeout: TimeInterval,
        responseType: R.Type
    ) async -> (Bool, R?, String?) {
        do {
            let baseUrl = try buildBaseUrl(targetHost: targetHost, agentPort: agentPort)
            let bodyData = try payload.map { try encoder.encode($0) } ?? Data()
            let req = try buildSignedRequest(
                method: method,
                baseUrl: baseUrl,
                path: path,
                bodyData: bodyData,
                authKey: agentAuthKey,
                timeout: timeout
            )
            let (data, resp) = try await session.data(for: req)
            let statusCode = (resp as? HTTPURLResponse)?.statusCode ?? 0
            let parsed = try? decoder.decode(R.self, from: data)
            if !(200...299).contains(statusCode) {
                return (false, parsed, extractErrorMessage(from: data, statusCode: statusCode))
            }
            if let parsed {
                return (true, parsed, nil)
            }
            return (false, nil, "目标节点返回了无效的响应数据。")
        } catch {
            return (false, nil, "请求节点接口失败：\(error.localizedDescription)")
        }
    }

    private func buildBaseUrl(targetHost: String, agentPort: Int) throws -> String {
        let formattedHost = try DeviceProfile.formatHostForUri(targetHost)
        return "http://\(formattedHost):\(agentPort)"
    }

    private func buildSignedRequest(
        method: String,
        baseUrl: String,
        path: String,
        query: String? = nil,
        bodyData: Data,
        authKey: String,
        timeout: TimeInterval
    ) throws -> URLRequest {
        let ts = Int64(Date().timeIntervalSince1970)
        let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
        let sig = AgentHmacAuth.computeSignature(
            authKey: authKey,
            method: method,
            path: path,
            timestamp: ts,
            nonce: nonce,
            body: bodyData
        )

        let fullUrlStr = (query?.isEmpty == false) ? "\(baseUrl)\(path)?\(query!)" : "\(baseUrl)\(path)"
        guard let url = URL(string: fullUrlStr) else {
            throw RemoteDeskError.validationError("无效的节点接口 URL：\(fullUrlStr)")
        }
        var req = URLRequest(url: url, timeoutInterval: timeout)
        req.httpMethod = method
        req.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
        req.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
        req.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
        if !bodyData.isEmpty {
            req.setValue("application/json", forHTTPHeaderField: "Content-Type")
            req.httpBody = bodyData
        }
        return req
    }

    private func extractErrorMessage(from data: Data, statusCode: Int) -> String {
        if let parsed = try? decoder.decode(AgentPairResponseDto.self, from: data),
           let msg = parsed.message, !msg.isEmpty {
            return msg
        }
        return "目标节点返回错误（HTTP \(statusCode)）。"
    }

    private func computeStreamingSha256(fileURL: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: fileURL)
        defer { try? handle.close() }
        var hasher = SHA256()
        while true {
            let chunk = try handle.read(upToCount: 64 * 1024) ?? Data()
            if chunk.isEmpty { break }
            hasher.update(data: chunk)
        }
        return CryptoHexHelpers.toLowerHex(Data(hasher.finalize()))
    }
}

/// WebSocket mini-terminal client backed by `URLSessionWebSocketTask` (macOS 13+ / iOS 16+).
public final class AgentTerminalWebSocketClient: @unchecked Sendable {
    private let task: URLSessionWebSocketTask
    private let encoder = JSONEncoder()
    private let decoder = JSONDecoder()
    private let lock = NSLock()
    private var isClosed = false
    private var receiveTask: Task<Void, Never>?

    public let messages: AsyncStream<AgentTerminalMessageDto>
    private let continuation: AsyncStream<AgentTerminalMessageDto>.Continuation

    public init(task: URLSessionWebSocketTask) {
        self.task = task
        var cont: AsyncStream<AgentTerminalMessageDto>.Continuation!
        self.messages = AsyncStream<AgentTerminalMessageDto>(bufferingPolicy: .bufferingNewest(256)) { c in
            cont = c
        }
        self.continuation = cont
    }

    deinit {
        close()
    }

    public func connect() {
        task.resume()
        receiveTask = Task.detached { [weak self] in
            guard let self else { return }
            while !Task.isCancelled {
                do {
                    let wsMsg = try await self.task.receive()
                    switch wsMsg {
                    case .string(let text):
                        if let data = text.data(using: .utf8),
                           let dto = try? self.decoder.decode(AgentTerminalMessageDto.self, from: data) {
                            self.continuation.yield(dto)
                            if dto.type == TerminalMessageTypes.exit {
                                self.continuation.finish()
                                return
                            }
                        }
                    case .data(let data):
                        if let dto = try? self.decoder.decode(AgentTerminalMessageDto.self, from: data) {
                            self.continuation.yield(dto)
                        }
                    @unknown default:
                        break
                    }
                } catch {
                    let closedAlready = self.lock.withLock { self.isClosed }
                    if !closedAlready {
                        self.continuation.yield(AgentTerminalMessageDto(
                            type: TerminalMessageTypes.error,
                            code: "WS_DISCONNECTED",
                            message: error.localizedDescription
                        ))
                    }
                    self.continuation.finish()
                    return
                }
            }
            self.continuation.finish()
        }
    }

    public func sendInput(_ data: String) async {
        await send(AgentTerminalMessageDto(type: TerminalMessageTypes.input, data: data))
    }

    public func resize(cols: Int, rows: Int) async {
        let (c, r) = LiteConsolePolicy.normalizeTerminalSize(cols: cols, rows: rows)
        await send(AgentTerminalMessageDto(type: TerminalMessageTypes.resize, cols: c, rows: r))
    }

    public func sendSignal(_ signal: String) async {
        await send(AgentTerminalMessageDto(type: TerminalMessageTypes.signal, signal: signal))
    }

    public func sendCloseAndDisconnect() async {
        await send(AgentTerminalMessageDto(type: TerminalMessageTypes.close))
        close()
    }

    public func close() {
        let shouldClose: Bool = lock.withLock {
            if isClosed { return false }
            isClosed = true
            return true
        }
        guard shouldClose else { return }
        receiveTask?.cancel()
        task.cancel(with: .normalClosure, reason: nil)
        continuation.finish()
    }

    private func send(_ msg: AgentTerminalMessageDto) async {
        guard let data = try? encoder.encode(msg),
              let text = String(data: data, encoding: .utf8) else {
            return
        }
        try? await task.send(.string(text))
    }
}
