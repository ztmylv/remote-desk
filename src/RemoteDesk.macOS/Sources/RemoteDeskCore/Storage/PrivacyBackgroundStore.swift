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
    public static let supportedExtensions = ["png", "jpg", "jpeg", "bmp", "webp", "gif"]
    public static let errorUnsupportedHost = "UNSUPPORTED_HOST"
    public static let errorLinuxUnsupported = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED"
    public static let errorFileTooLarge = "FILE_TOO_LARGE"
    public static let errorInvalidFormat = "INVALID_IMAGE_FORMAT"
    public static let errorInvalidFitMode = "INVALID_FIT_MODE"
    public static let errorNoBackground = "NO_BACKGROUND"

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
    public func clear() -> AgentPrivacyBackgroundResultDto {
        lock.lock()
        defer { lock.unlock() }

        let fm = FileManager.default
        if fm.fileExists(atPath: metadataURL.path) {
            try? fm.removeItem(at: metadataURL)
        }
        removeStaleImageFilesLocked(keeping: nil)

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

    // MARK: - Helpers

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
