import Foundation
import Darwin

public enum PrivacyBackgroundFitMode: String, Codable, CaseIterable, Sendable {
    case cover = "cover"
    case contain = "contain"

    public var displayName: String {
        switch self {
        case .cover: return "铺满裁剪"
        case .contain: return "完整居中"
        }
    }

    public static func normalize(_ raw: String?) -> String {
        let trimmed = raw?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        return trimmed == PrivacyBackgroundFitMode.contain.rawValue
            ? PrivacyBackgroundFitMode.contain.rawValue
            : PrivacyBackgroundFitMode.cover.rawValue
    }
}

public struct PrivacyBackgroundFormat: Equatable, Sendable {
    public let mimeType: String
    public let fileExtension: String
    public let isAnimated: Bool

    public init(mimeType: String, fileExtension: String, isAnimated: Bool) {
        self.mimeType = mimeType
        self.fileExtension = fileExtension
        self.isAnimated = isAnimated
    }
}

public struct PrivacyBackgroundMetadata: Codable, Equatable, Sendable {
    public var fileName: String
    public var storedFileName: String
    public var mimeType: String
    public var fitMode: String
    public var sizeBytes: Int64
    public var sha256: String
    public var isAnimated: Bool
    public var updatedAtUtc: Int64

    public init(
        fileName: String,
        storedFileName: String,
        mimeType: String,
        fitMode: String,
        sizeBytes: Int64,
        sha256: String,
        isAnimated: Bool,
        updatedAtUtc: Int64 = Int64(Date().timeIntervalSince1970)
    ) {
        self.fileName = fileName
        self.storedFileName = storedFileName
        self.mimeType = mimeType
        self.fitMode = PrivacyBackgroundFitMode.normalize(fitMode)
        self.sizeBytes = sizeBytes
        self.sha256 = sha256
        self.isAnimated = isAnimated
        self.updatedAtUtc = updatedAtUtc
    }
}

public struct LoadedPrivacyBackground: Equatable, Sendable {
    public let metadata: PrivacyBackgroundMetadata
    public let fileURL: URL
    public let data: Data

    public init(metadata: PrivacyBackgroundMetadata, fileURL: URL, data: Data) {
        self.metadata = metadata
        self.fileURL = fileURL
        self.data = data
    }
}

/// Validates and persists host custom privacy curtain background images / GIFs
/// (`privacy-background-meta.json` + `privacy-background.<ext>`).
public final class PrivacyBackgroundStore: @unchecked Sendable {
    public static let maxFileSizeBytes: Int64 = 20 * 1024 * 1024
    public static let metadataFileName = "privacy-background-meta.json"
    public static let backdropConfigFileName = PrivacyBackgroundConstants.backdropConfigFileName
    public static let supportedExtensions = ["png", "jpg", "jpeg", "bmp", "webp", "gif"]
    public static let errorUnsupportedHost = "UNSUPPORTED_HOST"
    public static let errorLinuxUnsupported = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED"
    public static let errorFileTooLarge = "FILE_TOO_LARGE"
    public static let errorInvalidFormat = "INVALID_IMAGE_FORMAT"
    public static let errorInvalidFitMode = "INVALID_FIT_MODE"
    public static let errorNoBackground = "NO_BACKGROUND"
    public static let errorInvalidBackdropMode = PrivacyBackgroundConstants.errorInvalidBackdropMode
    public static let errorInvalidThemeId = PrivacyBackgroundConstants.errorInvalidThemeId
    public static let errorInvalidSubMode = PrivacyBackgroundConstants.errorInvalidSubMode
    public static let errorInvalidCountdown = PrivacyBackgroundConstants.errorInvalidCountdown

    private static let pngMagic: [UInt8] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]
    private static let jpegMagic: [UInt8] = [0xFF, 0xD8, 0xFF]
    private static let bmpMagic: [UInt8] = [0x42, 0x4D]
    private static let riffMagic: [UInt8] = [0x52, 0x49, 0x46, 0x46] // "RIFF"
    private static let webpMagic: [UInt8] = [0x57, 0x45, 0x42, 0x50] // "WEBP"
    private static let gif87aMagic: [UInt8] = [0x47, 0x49, 0x46, 0x38, 0x37, 0x61] // "GIF87a"
    private static let gif89aMagic: [UInt8] = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61] // "GIF89a"

    public let directory: URL
    private let makeWorldReadable: Bool
    private let lock = NSLock()
    private let encoder: JSONEncoder = {
        let enc = JSONEncoder()
        enc.outputFormatting = [.prettyPrinted, .sortedKeys]
        return enc
    }()
    private let decoder = JSONDecoder()

    public var metadataURL: URL {
        directory.appendingPathComponent(Self.metadataFileName)
    }

    public var backdropConfigURL: URL {
        directory.appendingPathComponent(Self.backdropConfigFileName)
    }

    public init(directory: URL, makeWorldReadable: Bool = false) {
        self.directory = directory
        self.makeWorldReadable = makeWorldReadable
    }

    /// Detects supported image format strictly from magic bytes (PNG, JPEG, BMP, WebP, GIF).
    public static func detectFormat(data: Data) -> PrivacyBackgroundFormat? {
        if data.count >= pngMagic.count && data.prefix(pngMagic.count).elementsEqual(pngMagic) {
            return PrivacyBackgroundFormat(mimeType: "image/png", fileExtension: "png", isAnimated: false)
        }
        if data.count >= jpegMagic.count && data.prefix(jpegMagic.count).elementsEqual(jpegMagic) {
            return PrivacyBackgroundFormat(mimeType: "image/jpeg", fileExtension: "jpg", isAnimated: false)
        }
        if data.count >= bmpMagic.count && data.prefix(bmpMagic.count).elementsEqual(bmpMagic) {
            return PrivacyBackgroundFormat(mimeType: "image/bmp", fileExtension: "bmp", isAnimated: false)
        }
        if data.count >= 12 {
            let start = data.startIndex
            let head = data[start..<data.index(start, offsetBy: 4)]
            let tag = data[data.index(start, offsetBy: 8)..<data.index(start, offsetBy: 12)]
            if head.elementsEqual(riffMagic) && tag.elementsEqual(webpMagic) {
                return PrivacyBackgroundFormat(mimeType: "image/webp", fileExtension: "webp", isAnimated: false)
            }
        }
        if data.count >= 6 {
            let head = data.prefix(6)
            if head.elementsEqual(gif87aMagic) || head.elementsEqual(gif89aMagic) {
                return PrivacyBackgroundFormat(mimeType: "image/gif", fileExtension: "gif", isAnimated: true)
            }
        }
        return nil
    }

    public static func normalizeFitMode(_ raw: String?) -> String {
        PrivacyBackgroundFitMode.normalize(raw)
    }

    /// Returns normalized `"cover"` or `"contain"`, or `nil` when a non-empty unsupported fit mode is supplied.
    public static func tryNormalizeFitMode(_ raw: String?) -> String? {
        let trimmed = raw?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        if trimmed.isEmpty || trimmed == PrivacyBackgroundFitMode.cover.rawValue {
            return PrivacyBackgroundFitMode.cover.rawValue
        }
        if trimmed == PrivacyBackgroundFitMode.contain.rawValue {
            return PrivacyBackgroundFitMode.contain.rawValue
        }
        return nil
    }

    public func getInfo() -> AgentPrivacyBackgroundInfoDto {
        lock.lock()
        defer { lock.unlock() }

        guard let meta = readMetadataLocked() else {
            return AgentPrivacyBackgroundInfoDto(
                supported: true,
                hasBackground: false,
                fitMode: PrivacyBackgroundFitMode.cover.rawValue
            )
        }

        let imageURL = directory.appendingPathComponent(meta.storedFileName)
        guard FileManager.default.fileExists(atPath: imageURL.path) else {
            return AgentPrivacyBackgroundInfoDto(
                supported: true,
                hasBackground: false,
                fitMode: PrivacyBackgroundFitMode.cover.rawValue
            )
        }

        return AgentPrivacyBackgroundInfoDto(
            supported: true,
            hasBackground: true,
            fileName: meta.fileName,
            mimeType: meta.mimeType,
            fitMode: Self.normalizeFitMode(meta.fitMode),
            sizeBytes: meta.sizeBytes,
            sha256: meta.sha256,
            isAnimated: meta.isAnimated,
            error: nil,
            message: nil
        )
    }

    public func load() -> LoadedPrivacyBackground? {
        lock.lock()
        defer { lock.unlock() }

        guard let meta = readMetadataLocked() else { return nil }
        let imageURL = directory.appendingPathComponent(meta.storedFileName)
        guard FileManager.default.fileExists(atPath: imageURL.path),
              let data = try? Data(contentsOf: imageURL),
              !data.isEmpty,
              Int64(data.count) <= Self.maxFileSizeBytes,
              Self.detectFormat(data: data) != nil else {
            return nil
        }

        return LoadedPrivacyBackground(metadata: meta, fileURL: imageURL, data: data)
    }

    public func storedImageURL() -> URL? {
        lock.lock()
        defer { lock.unlock() }

        guard let meta = readMetadataLocked() else { return nil }
        let imageURL = directory.appendingPathComponent(meta.storedFileName)
        return FileManager.default.fileExists(atPath: imageURL.path) ? imageURL : nil
    }

    @discardableResult
    public func save(
        fileName: String,
        data: Data,
        declaredSha256: String? = nil,
        fitMode: String? = nil
    ) -> (result: AgentPrivacyBackgroundResultDto, storedURL: URL?) {
        guard !data.isEmpty else {
            return (
                AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: Self.normalizeFitMode(fitMode),
                    error: Self.errorInvalidFormat,
                    message: "防窥背景图片内容为空。"
                ),
                nil
            )
        }

        let sizeBytes = Int64(data.count)
        guard sizeBytes <= Self.maxFileSizeBytes else {
            return (
                AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: Self.normalizeFitMode(fitMode),
                    error: Self.errorFileTooLarge,
                    message: "防窥背景文件不能超过 20 MB。"
                ),
                nil
            )
        }

        guard let normalizedFit = Self.tryNormalizeFitMode(fitMode) else {
            return (
                AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: PrivacyBackgroundFitMode.cover.rawValue,
                    error: Self.errorInvalidFitMode,
                    message: "填充模式无效，仅支持 cover 或 contain。"
                ),
                nil
            )
        }

        guard let format = Self.detectFormat(data: data) else {
            return (
                AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: normalizedFit,
                    error: Self.errorInvalidFormat,
                    message: "仅支持 PNG、JPEG、BMP、WebP 或 GIF 格式的图片/动图。"
                ),
                nil
            )
        }

        let actualSha256 = CryptoHexHelpers.sha256Hex(data)
        if let declared = declaredSha256?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(),
           !declared.isEmpty {
            guard let expectedData = CryptoHexHelpers.fromHex(declared),
                  let actualData = CryptoHexHelpers.fromHex(actualSha256),
                  CryptoHexHelpers.constantTimeEqual(expectedData, actualData) else {
                return (
                    AgentPrivacyBackgroundResultDto(
                        ok: false,
                        hasBackground: false,
                        fitMode: Self.normalizeFitMode(fitMode),
                        error: "CHECKSUM_MISMATCH",
                        message: "防窥背景文件 SHA-256 校验不一致。"
                    ),
                    nil
                )
            }
        }

        let cleanName: String
        if let sanitized = try? FileTransferPathHelper.sanitizeFileName(fileName), !sanitized.isEmpty {
            cleanName = sanitized
        } else {
            cleanName = "privacy-background.\(format.fileExtension)"
        }

        let storedFileName = "privacy-background.\(format.fileExtension)"
        let targetURL = directory.appendingPathComponent(storedFileName)
        let metadata = PrivacyBackgroundMetadata(
            fileName: cleanName,
            storedFileName: storedFileName,
            mimeType: format.mimeType,
            fitMode: normalizedFit,
            sizeBytes: sizeBytes,
            sha256: actualSha256,
            isAnimated: format.isAnimated
        )

        lock.lock()
        defer { lock.unlock() }

        do {
            let fm = FileManager.default
            try fm.createDirectory(at: directory, withIntermediateDirectories: true)
            if makeWorldReadable {
                _ = chmod(directory.path, 0o755)
            }

            // Write image file atomically first so readers never see partial bytes.
            try data.write(to: targetURL, options: .atomic)
            if makeWorldReadable {
                _ = chmod(targetURL.path, 0o644)
            }

            // Write metadata atomically.
            let metaBytes = try encoder.encode(metadata)
            try metaBytes.write(to: metadataURL, options: .atomic)
            if makeWorldReadable {
                _ = chmod(metadataURL.path, 0o644)
            }

            // Clean up any stale background files with different extensions.
            removeStaleImageFilesLocked(keeping: storedFileName)

            // If a v2.3+ backdrop config already exists and was set to another mode,
            // seamlessly switch active mode to CustomMedia while preserving theme & security settings.
            if var existingBackdrop = tryLoadExplicitBackdropConfigLocked(),
               existingBackdrop.mode != .customMedia {
                existingBackdrop.mode = .customMedia
                existingBackdrop.updatedUtc = Self.nextTimestampUtc(previousUpdatedUtc: existingBackdrop.updatedUtc)
                try? writeBackdropConfigLocked(existingBackdrop)
            }

            let dto = AgentPrivacyBackgroundResultDto(
                ok: true,
                hasBackground: true,
                fileName: metadata.fileName,
                mimeType: metadata.mimeType,
                fitMode: metadata.fitMode,
                sizeBytes: metadata.sizeBytes,
                sha256: metadata.sha256,
                isAnimated: metadata.isAnimated,
                error: nil,
                message: "已更新自定义防窥背景（\(metadata.fileName)）。"
            )
            return (dto, targetURL)
        } catch {
            return (
                AgentPrivacyBackgroundResultDto(
                    ok: false,
                    hasBackground: false,
                    fitMode: normalizedFit,
                    error: "IO_ERROR",
                    message: "保存防窥背景失败：\(error.localizedDescription)"
                ),
                nil
            )
        }
    }

    @discardableResult
    public func updateFitMode(_ fitMode: String) -> AgentPrivacyBackgroundResultDto {
        let normalizedFit = Self.normalizeFitMode(fitMode)

        lock.lock()
        defer { lock.unlock() }

        guard var meta = readMetadataLocked() else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: normalizedFit,
                error: "NO_BACKGROUND",
                message: "当前未设置自定义防窥背景。"
            )
        }

        let imageURL = directory.appendingPathComponent(meta.storedFileName)
        guard FileManager.default.fileExists(atPath: imageURL.path) else {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: false,
                fitMode: normalizedFit,
                error: "NO_BACKGROUND",
                message: "当前未设置自定义防窥背景。"
            )
        }

        meta.fitMode = normalizedFit
        meta.updatedAtUtc = Int64(Date().timeIntervalSince1970)
        do {
            let metaBytes = try encoder.encode(meta)
            try metaBytes.write(to: metadataURL, options: .atomic)
            if makeWorldReadable {
                _ = chmod(metadataURL.path, 0o644)
            }
            return AgentPrivacyBackgroundResultDto(
                ok: true,
                hasBackground: true,
                fileName: meta.fileName,
                mimeType: meta.mimeType,
                fitMode: meta.fitMode,
                sizeBytes: meta.sizeBytes,
                sha256: meta.sha256,
                isAnimated: meta.isAnimated,
                error: nil,
                message: "已切换防窥背景填充模式。"
            )
        } catch {
            return AgentPrivacyBackgroundResultDto(
                ok: false,
                hasBackground: true,
                fileName: meta.fileName,
                mimeType: meta.mimeType,
                fitMode: meta.fitMode,
                sizeBytes: meta.sizeBytes,
                sha256: meta.sha256,
                isAnimated: meta.isAnimated,
                error: "IO_ERROR",
                message: "保存填充模式失败：\(error.localizedDescription)"
            )
        }
    }

    @discardableResult
    public func clear(resetBackdropModeIfCustom: Bool = true) -> AgentPrivacyBackgroundResultDto {
        lock.lock()
        defer { lock.unlock() }

        let fm = FileManager.default
        if fm.fileExists(atPath: metadataURL.path) {
            try? fm.removeItem(at: metadataURL)
        }
        removeStaleImageFilesLocked(keeping: nil)

        if resetBackdropModeIfCustom,
           var existingBackdrop = tryLoadExplicitBackdropConfigLocked(),
           existingBackdrop.mode == .customMedia {
            existingBackdrop.mode = .solidBlack
            existingBackdrop.updatedUtc = Self.nextTimestampUtc(previousUpdatedUtc: existingBackdrop.updatedUtc)
            try? writeBackdropConfigLocked(existingBackdrop)
        }

        return AgentPrivacyBackgroundResultDto(
            ok: true,
            hasBackground: false,
            fileName: nil,
            mimeType: nil,
            fitMode: PrivacyBackgroundFitMode.cover.rawValue,
            sizeBytes: 0,
            sha256: nil,
            isAnimated: false,
            error: nil,
            message: "已恢复默认纯黑防窥背景。"
        )
    }

    // MARK: - Privacy 2.0 Backdrop Theme & Security Config

    public func tryLoadExplicitBackdropConfig() -> PrivacyBackdropConfig? {
        lock.lock()
        defer { lock.unlock() }
        return tryLoadExplicitBackdropConfigLocked()
    }

    public func loadBackdropConfig() -> PrivacyBackdropConfig {
        lock.lock()
        defer { lock.unlock() }
        return loadBackdropConfigLocked()
    }

    @discardableResult
    public func saveBackdropConfig(_ config: PrivacyBackdropConfig) -> (ok: Bool, config: PrivacyBackdropConfig, error: String?, message: String?) {
        lock.lock()
        defer { lock.unlock() }

        let existing = tryLoadExplicitBackdropConfigLocked()
        var toWrite = config.normalized()
        let prevUpdated = existing?.updatedUtc ?? 0
        if toWrite.updatedUtc > 0 {
            toWrite.updatedUtc = max(toWrite.updatedUtc, prevUpdated + 1)
        } else {
            toWrite.updatedUtc = Self.nextTimestampUtc(previousUpdatedUtc: prevUpdated)
        }

        do {
            try writeBackdropConfigLocked(toWrite)
            return (true, toWrite, nil, "已保存防窥配置。")
        } catch {
            return (false, toWrite, "STORE_WRITE_FAILED", "保存防窥配置失败：\(error.localizedDescription)")
        }
    }

    public func getThemeConfigDto(supported: Bool = true) -> PrivacyThemeConfigDto {
        guard supported else {
            return PrivacyThemeConfigDto(
                supported: false,
                error: Self.errorUnsupportedHost,
                message: "当前节点不支持动态伪装主题配置。"
            )
        }
        lock.lock()
        defer { lock.unlock() }
        let cfg = loadBackdropConfigLocked()
        let hasMedia = hasStoredMediaLocked()
        return Self.toThemeConfigDto(cfg, hasCustomMedia: hasMedia, supported: true)
    }

    @discardableResult
    public func updateThemeConfig(_ req: PrivacyThemeUpdateRequestDto) -> PrivacyThemeResultDto {
        lock.lock()
        defer { lock.unlock() }

        let current = loadBackdropConfigLocked()
        let applied = Self.applyThemeUpdate(current: current, request: req)
        guard applied.ok else {
            return PrivacyThemeResultDto(ok: false, theme: nil, error: applied.error, message: applied.message)
        }

        do {
            try writeBackdropConfigLocked(applied.updated)
            let hasMedia = hasStoredMediaLocked()
            return PrivacyThemeResultDto(
                ok: true,
                theme: Self.toThemeConfigDto(applied.updated, hasCustomMedia: hasMedia, supported: true),
                error: nil,
                message: "已更新防窥伪装配置。"
            )
        } catch {
            return PrivacyThemeResultDto(
                ok: false,
                theme: nil,
                error: "STORE_WRITE_FAILED",
                message: "保存防窥主题配置失败：\(error.localizedDescription)"
            )
        }
    }

    public func getSecuritySettingsDto(supported: Bool = true) -> PrivacySecuritySettingsDto {
        guard supported else {
            return PrivacySecuritySettingsDto(
                supported: false,
                error: Self.errorUnsupportedHost,
                message: "当前节点不支持防窥入侵安全设置。"
            )
        }
        lock.lock()
        defer { lock.unlock() }
        let cfg = loadBackdropConfigLocked()
        return Self.toSecuritySettingsDto(cfg, supported: true)
    }

    @discardableResult
    public func updateSecuritySettings(_ req: PrivacySecurityUpdateRequestDto) -> PrivacySecurityResultDto {
        lock.lock()
        defer { lock.unlock() }

        let current = loadBackdropConfigLocked()
        let next = Self.applySecurityUpdate(current: current, request: req)

        do {
            try writeBackdropConfigLocked(next)
            return PrivacySecurityResultDto(
                ok: true,
                settings: Self.toSecuritySettingsDto(next, supported: true),
                error: nil,
                message: "已更新防窥安全设置。"
            )
        } catch {
            return PrivacySecurityResultDto(
                ok: false,
                settings: nil,
                error: "STORE_WRITE_FAILED",
                message: "保存防窥安全设置失败：\(error.localizedDescription)"
            )
        }
    }

    public static func toThemeConfigDto(
        _ config: PrivacyBackdropConfig,
        hasCustomMedia: Bool,
        supported: Bool = true
    ) -> PrivacyThemeConfigDto {
        let norm = config.normalized()
        return PrivacyThemeConfigDto(
            supported: supported,
            mode: norm.mode,
            themeId: norm.themeId,
            title: norm.title,
            subtitle: norm.subtitle,
            countdownMinutes: norm.countdownMinutes,
            countdownStartedAtUtc: norm.countdownStartedAtUtc,
            subMode: norm.subMode,
            hasCustomMedia: hasCustomMedia,
            updatedUtc: norm.updatedUtc
        )
    }

    public static func toSecuritySettingsDto(
        _ config: PrivacyBackdropConfig,
        supported: Bool = true
    ) -> PrivacySecuritySettingsDto {
        let norm = config.normalized()
        return PrivacySecuritySettingsDto(
            supported: supported,
            autoLockOnForceDismiss: norm.autoLockOnForceDismiss,
            intrusionAlertEnabled: norm.intrusionAlertEnabled,
            updatedUtc: norm.updatedUtc
        )
    }

    public static func applyThemeUpdate(
        current: PrivacyBackdropConfig,
        request req: PrivacyThemeUpdateRequestDto,
        nowUnixSeconds: Int64? = nil
    ) -> (ok: Bool, updated: PrivacyBackdropConfig, error: String?, message: String?) {
        let normCurrent = current.normalized()
        let nextMode = req.mode ?? normCurrent.mode

        var nextThemeId = normCurrent.themeId
        if let rawThemeId = req.themeId {
            let trimmed = rawThemeId.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, let resolvedThemeId = PrivacyThemeIds.tryNormalizeThemeId(trimmed) else {
                return (
                    false,
                    normCurrent,
                    Self.errorInvalidThemeId,
                    "不支持的防窥伪装主题 ID，仅支持 clock_badge、system_update、geek_terminal、pomodoro_board。"
                )
            }
            nextThemeId = resolvedThemeId
        }

        var nextCountdown = normCurrent.countdownMinutes
        if let requestedMinutes = req.countdownMinutes {
            guard requestedMinutes >= PrivacyBackgroundConstants.minCountdownMinutes &&
                  requestedMinutes <= PrivacyBackgroundConstants.maxCountdownMinutes else {
                return (
                    false,
                    normCurrent,
                    Self.errorInvalidCountdown,
                    "倒计时分钟数必须在 \(PrivacyBackgroundConstants.minCountdownMinutes) 到 \(PrivacyBackgroundConstants.maxCountdownMinutes) 分钟之间。"
                )
            }
            nextCountdown = requestedMinutes
        }

        let nextSubMode: String?
        if let rawSubMode = req.subMode {
            if rawSubMode.isEmpty {
                nextSubMode = nil
            } else {
                let parsed = PrivacyThemeIds.tryNormalizeSubMode(themeId: nextThemeId, raw: rawSubMode)
                guard parsed.valid else {
                    return (
                        false,
                        normCurrent,
                        Self.errorInvalidSubMode,
                        "主题「\(nextThemeId)」不支持子模式「\(rawSubMode)」。"
                    )
                }
                nextSubMode = parsed.normalized
            }
        } else if nextThemeId != normCurrent.themeId {
            nextSubMode = nil
        } else {
            nextSubMode = normCurrent.subMode
        }

        let nextTitle = req.title == nil
            ? normCurrent.title
            : PrivacyBackdropConfig.sanitizeText(req.title, maxLength: PrivacyBackgroundConstants.maxTitleLength)
        let nextSubtitle = req.subtitle == nil
            ? normCurrent.subtitle
            : PrivacyBackdropConfig.sanitizeText(req.subtitle, maxLength: PrivacyBackgroundConstants.maxSubtitleLength)

        let now = nowUnixSeconds ?? Int64(Date().timeIntervalSince1970)
        var nextStartedAt = normCurrent.countdownStartedAtUtc
        if let explicitStart = req.countdownStartedAtUtc {
            nextStartedAt = explicitStart > 0 ? explicitStart : nil
        } else if req.resetCountdown ||
                  (nextMode == .builtInTheme &&
                   nextThemeId == PrivacyThemeIds.pomodoroBoard &&
                   (normCurrent.countdownStartedAtUtc == nil ||
                    req.countdownMinutes != nil ||
                    normCurrent.themeId != PrivacyThemeIds.pomodoroBoard ||
                    normCurrent.mode != .builtInTheme)) {
            nextStartedAt = now
        }

        let updated = PrivacyBackdropConfig(
            mode: nextMode,
            themeId: nextThemeId,
            title: nextTitle,
            subtitle: nextSubtitle,
            countdownMinutes: nextCountdown,
            countdownStartedAtUtc: nextStartedAt,
            subMode: nextSubMode,
            autoLockOnForceDismiss: normCurrent.autoLockOnForceDismiss,
            intrusionAlertEnabled: normCurrent.intrusionAlertEnabled,
            updatedUtc: max(now, normCurrent.updatedUtc + 1)
        ).normalized()
        return (true, updated, nil, nil)
    }

    public static func applySecurityUpdate(
        current: PrivacyBackdropConfig,
        request req: PrivacySecurityUpdateRequestDto,
        nowUnixSeconds: Int64? = nil
    ) -> PrivacyBackdropConfig {
        let normCurrent = current.normalized()
        let now = nowUnixSeconds ?? Int64(Date().timeIntervalSince1970)
        return PrivacyBackdropConfig(
            mode: normCurrent.mode,
            themeId: normCurrent.themeId,
            title: normCurrent.title,
            subtitle: normCurrent.subtitle,
            countdownMinutes: normCurrent.countdownMinutes,
            countdownStartedAtUtc: normCurrent.countdownStartedAtUtc,
            subMode: normCurrent.subMode,
            autoLockOnForceDismiss: req.autoLockOnForceDismiss ?? normCurrent.autoLockOnForceDismiss,
            intrusionAlertEnabled: req.intrusionAlertEnabled ?? normCurrent.intrusionAlertEnabled,
            updatedUtc: max(now, normCurrent.updatedUtc + 1)
        ).normalized()
    }

    // MARK: - Helpers

    private func hasStoredMediaLocked() -> Bool {
        guard let meta = readMetadataLocked() else { return false }
        let imageURL = directory.appendingPathComponent(meta.storedFileName)
        return FileManager.default.fileExists(atPath: imageURL.path)
    }

    private func tryLoadExplicitBackdropConfigLocked() -> PrivacyBackdropConfig? {
        guard FileManager.default.fileExists(atPath: backdropConfigURL.path),
              let data = try? Data(contentsOf: backdropConfigURL),
              let cfg = try? decoder.decode(PrivacyBackdropConfig.self, from: data) else {
            return nil
        }
        return cfg.normalized()
    }

    private func loadBackdropConfigLocked() -> PrivacyBackdropConfig {
        if let explicit = tryLoadExplicitBackdropConfigLocked() {
            return explicit
        }
        let hasMedia = hasStoredMediaLocked()
        return PrivacyBackdropConfig(
            mode: hasMedia ? .customMedia : .solidBlack
        ).normalized()
    }

    private func writeBackdropConfigLocked(_ config: PrivacyBackdropConfig) throws {
        let fm = FileManager.default
        try fm.createDirectory(at: directory, withIntermediateDirectories: true)
        if makeWorldReadable {
            _ = chmod(directory.path, 0o755)
        }
        let bytes = try encoder.encode(config)
        try bytes.write(to: backdropConfigURL, options: .atomic)
        if makeWorldReadable {
            _ = chmod(backdropConfigURL.path, 0o644)
        }
    }

    private static func nextTimestampUtc(previousUpdatedUtc: Int64) -> Int64 {
        let now = Int64(Date().timeIntervalSince1970)
        return previousUpdatedUtc >= now ? previousUpdatedUtc + 1 : now
    }

    private func readMetadataLocked() -> PrivacyBackgroundMetadata? {
        guard FileManager.default.fileExists(atPath: metadataURL.path),
              let data = try? Data(contentsOf: metadataURL),
              let meta = try? decoder.decode(PrivacyBackgroundMetadata.self, from: data) else {
            return nil
        }
        return meta
    }

    private func removeStaleImageFilesLocked(keeping keptName: String?) {
        let fm = FileManager.default
        for ext in Self.supportedExtensions {
            let candidate = "privacy-background.\(ext)"
            if candidate == keptName { continue }
            let url = directory.appendingPathComponent(candidate)
            if fm.fileExists(atPath: url.path) {
                try? fm.removeItem(at: url)
            }
        }
    }
}
