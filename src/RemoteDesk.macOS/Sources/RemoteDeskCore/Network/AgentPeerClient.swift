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

    // MARK: - Helpers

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

        guard let url = URL(string: baseUrl + path) else {
            throw RemoteDeskError.validationError("无效的节点接口 URL：\(baseUrl + path)")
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
