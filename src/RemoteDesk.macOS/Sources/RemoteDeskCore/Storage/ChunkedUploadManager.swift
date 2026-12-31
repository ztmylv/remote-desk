import Foundation
import CryptoKit

public struct ChunkedUploadSessionMeta: Codable, Equatable, Sendable {
    public var uploadId: String
    public var destinationDir: String?
    public var sanitizedFileName: String
    public var totalBytes: Int64
    public var sha256: String
    public var chunkSize: Int
    public var totalChunks: Int
    public var overwrite: Bool
    public var createdAtUtc: Int64
    public var updatedAtUtc: Int64

    public init(
        uploadId: String,
        destinationDir: String?,
        sanitizedFileName: String,
        totalBytes: Int64,
        sha256: String,
        chunkSize: Int,
        totalChunks: Int,
        overwrite: Bool,
        createdAtUtc: Int64,
        updatedAtUtc: Int64
    ) {
        self.uploadId = uploadId
        self.destinationDir = destinationDir
        self.sanitizedFileName = sanitizedFileName
        self.totalBytes = totalBytes
        self.sha256 = sha256
        self.chunkSize = chunkSize
        self.totalChunks = totalChunks
        self.overwrite = overwrite
        self.createdAtUtc = createdAtUtc
        self.updatedAtUtc = updatedAtUtc
    }
}

public struct ChunkWriteOutcome: Equatable, Sendable {
    public let ok: Bool
    public let statusCode: Int
    public let receivedBytes: Int64
    public let actualChunkSha256: String?
    public let errorCode: String?
    public let message: String?

    public init(
        ok: Bool,
        statusCode: Int,
        receivedBytes: Int64 = 0,
        actualChunkSha256: String? = nil,
        errorCode: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.statusCode = statusCode
        self.receivedBytes = receivedBytes
        self.actualChunkSha256 = actualChunkSha256
        self.errorCode = errorCode
        self.message = message
    }
}

public struct ChunkedUploadAssemblyOutcome: Equatable, Sendable {
    public let ok: Bool
    public let statusCode: Int
    public let assembledFileURL: URL?
    public let meta: ChunkedUploadSessionMeta?
    public let errorCode: String?
    public let message: String?

    public init(
        ok: Bool,
        statusCode: Int,
        assembledFileURL: URL? = nil,
        meta: ChunkedUploadSessionMeta? = nil,
        errorCode: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.statusCode = statusCode
        self.assembledFileURL = assembledFileURL
        self.meta = meta
        self.errorCode = errorCode
        self.message = message
    }
}

/// Manages GB-scale resumable chunked uploads (default 4 MiB chunks) with deterministic
/// upload IDs, per-chunk staging files, optional per-chunk SHA-256 verification, full-file
/// SHA-256 verification via `CryptoKit` on commit, and automatic stale upload cleanup.
public final class ChunkedUploadManager: @unchecked Sendable {
    public static let defaultStaleTtlSeconds: Int64 = 24 * 60 * 60 // 24 hours

    public let stagingRootURL: URL
    private let staleTtlSeconds: Int64
    private let clockUtc: @Sendable () -> Int64
    private let lock = NSLock()
    private let encoder = JSONEncoder()
    private let decoder = JSONDecoder()

    public init(
        stagingRootURL: URL? = nil,
        staleTtlSeconds: Int64 = ChunkedUploadManager.defaultStaleTtlSeconds,
        clockUtc: (@Sendable () -> Int64)? = nil
    ) {
        if let stagingRootURL {
            self.stagingRootURL = stagingRootURL.standardizedFileURL
        } else {
            self.stagingRootURL = FileManager.default.temporaryDirectory
                .appendingPathComponent("RemoteDesk-ChunkedUploads", isDirectory: true)
                .standardizedFileURL
        }
        self.staleTtlSeconds = staleTtlSeconds > 0 ? staleTtlSeconds : Self.defaultStaleTtlSeconds
        self.clockUtc = clockUtc ?? { Int64(Date().timeIntervalSince1970) }
    }

    public static func computeDeterministicUploadId(
        destinationDir: String?,
        sanitizedFileName: String,
        totalBytes: Int64,
        normalizedSha256: String,
        chunkSize: Int
    ) -> String {
        let normDest = (destinationDir ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let canonical = "\(normDest)\n\(sanitizedFileName)\n\(totalBytes)\n\(normalizedSha256)\n\(chunkSize)"
        let hex = CryptoHexHelpers.sha256Hex(Data(canonical.utf8))
        return String(hex.prefix(32))
    }

    public static func isValidUploadId(_ uploadId: String?) -> Bool {
        guard let uploadId else { return false }
        return CryptoHexHelpers.isLowerHex(uploadId, expectedLength: 32)
    }

    public func initUpload(
        request: AgentChunkedUploadInitRequestDto?,
        defaultDestinationDir: String? = nil,
        alreadyExists: Bool = false
    ) -> (statusCode: Int, response: AgentChunkedUploadInitResponseDto) {
        guard let request else {
            return (400, AgentChunkedUploadInitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.invalidRequest,
                error: LiteConsoleErrorCodes.invalidRequest,
                message: "分片上传初始化请求无效。"
            ))
        }

        let sanitizedName: String
        do {
            sanitizedName = try FileTransferPathHelper.sanitizeFileName(request.fileName)
        } catch {
            return (400, AgentChunkedUploadInitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.invalidRequest,
                error: LiteConsoleErrorCodes.invalidRequest,
                message: error.localizedDescription
            ))
        }

        if request.totalBytes < 0 || request.totalBytes > LiteConsolePolicy.maxChunkedUploadBytes {
            return (413, AgentChunkedUploadInitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.payloadTooLarge,
                error: LiteConsoleErrorCodes.payloadTooLarge,
                message: "文件大小超出分片上传允许范围。"
            ))
        }

        guard let normalizedSha256 = LiteConsolePolicy.normalizeSha256Hex(request.sha256) else {
            return (400, AgentChunkedUploadInitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.invalidRequest,
                error: LiteConsoleErrorCodes.invalidRequest,
                message: "文件 SHA-256 摘要格式无效。"
            ))
        }

        let rawDest: String?
        if let dest = request.destinationDir?.trimmingCharacters(in: .whitespacesAndNewlines), !dest.isEmpty {
            rawDest = dest
        } else {
            rawDest = defaultDestinationDir
        }

        let pathCheck = LiteConsolePolicy.validateRequestedPath(rawDest)
        guard pathCheck.ok else {
            return (400, AgentChunkedUploadInitResponseDto(
                ok: false,
                errorCode: LiteConsoleErrorCodes.invalidPath,
                error: LiteConsoleErrorCodes.invalidPath,
                message: pathCheck.error ?? "目标目录路径无效。"
            ))
        }

        let chunkSize = LiteConsolePolicy.normalizeChunkSize(request.chunkSize)
        let totalChunks: Int
        if request.totalBytes == 0 {
            totalChunks = 0
        } else {
            totalChunks = Int((request.totalBytes + Int64(chunkSize) - 1) / Int64(chunkSize))
        }

        let uploadId = Self.computeDeterministicUploadId(
            destinationDir: pathCheck.normalizedPath,
            sanitizedFileName: sanitizedName,
            totalBytes: request.totalBytes,
            normalizedSha256: normalizedSha256,
            chunkSize: chunkSize
        )

        pruneStaleUploads()

        let now = clockUtc()
        let sessionDir = sessionDirURL(uploadId: uploadId)
        let chunksDir = sessionDir.appendingPathComponent("chunks", isDirectory: true)
        let metaURL = sessionDir.appendingPathComponent("meta.json")

        let receivedIndices: [Int]
        lock.lock()
        defer { lock.unlock() }
        do {
            try FileManager.default.createDirectory(at: chunksDir, withIntermediateDirectories: true)
            let existing = loadMetaLocked(metaURL: metaURL)
            let meta = ChunkedUploadSessionMeta(
                uploadId: uploadId,
                destinationDir: pathCheck.normalizedPath,
                sanitizedFileName: sanitizedName,
                totalBytes: request.totalBytes,
                sha256: normalizedSha256,
                chunkSize: chunkSize,
                totalChunks: totalChunks,
                overwrite: request.overwrite,
                createdAtUtc: existing?.createdAtUtc ?? now,
                updatedAtUtc: now
            )
            try saveMetaLocked(meta, to: metaURL)
            receivedIndices = scanReceivedChunksLocked(chunksDir: chunksDir, meta: meta)
        } catch {
            return (500, AgentChunkedUploadInitResponseDto(
                ok: false,
                errorCode: "STAGING_ERROR",
                error: "STAGING_ERROR",
                message: "初始化分片暂存目录失败：\(error.localizedDescription)"
            ))
        }

        return (200, AgentChunkedUploadInitResponseDto(
            ok: true,
            uploadId: uploadId,
            chunkSize: chunkSize,
            totalChunks: totalChunks,
            receivedChunkIndices: receivedIndices,
            alreadyExists: alreadyExists
        ))
    }

    public func getSessionMeta(uploadId: String?) -> ChunkedUploadSessionMeta? {
        guard let uploadId, Self.isValidUploadId(uploadId) else { return nil }
        let metaURL = sessionDirURL(uploadId: uploadId).appendingPathComponent("meta.json")
        lock.lock()
        defer { lock.unlock() }
        return loadMetaLocked(metaURL: metaURL)
    }

    public func expectedChunkLength(meta: ChunkedUploadSessionMeta, index: Int) -> Int64 {
        guard index >= 0 && index < meta.totalChunks else { return 0 }
        if index < meta.totalChunks - 1 {
            return Int64(meta.chunkSize)
        }
        let remainder = meta.totalBytes - Int64(index) * Int64(meta.chunkSize)
        return max(0, remainder)
    }

    public func writeChunk(
        uploadId: String?,
        index: Int,
        data: Data,
        expectedChunkSha256: String? = nil
    ) -> ChunkWriteOutcome {
        guard let uploadId, Self.isValidUploadId(uploadId) else {
            return ChunkWriteOutcome(
                ok: false,
                statusCode: 404,
                errorCode: LiteConsoleErrorCodes.uploadNotFound,
                message: "无效或不存在的分片上传会话。"
            )
        }

        guard let meta = getSessionMeta(uploadId: uploadId) else {
            return ChunkWriteOutcome(
                ok: false,
                statusCode: 404,
                errorCode: LiteConsoleErrorCodes.uploadNotFound,
                message: "找不到对应的分片上传会话。"
            )
        }

        guard index >= 0 && index < meta.totalChunks else {
            return ChunkWriteOutcome(
                ok: false,
                statusCode: 400,
                errorCode: LiteConsoleErrorCodes.invalidChunk,
                message: "分片索引 \(index) 超出范围（共 \(meta.totalChunks) 片）。"
            )
        }

        let expectedLen = expectedChunkLength(meta: meta, index: index)
        guard Int64(data.count) == expectedLen else {
            return ChunkWriteOutcome(
                ok: false,
                statusCode: 400,
                errorCode: LiteConsoleErrorCodes.invalidChunk,
                message: "分片 \(index) 大小不匹配（预期 \(expectedLen) 字节，实际 \(data.count) 字节）。"
            )
        }

        let normalizedExpectedSha: String?
        if let rawSha = expectedChunkSha256?.trimmingCharacters(in: .whitespacesAndNewlines), !rawSha.isEmpty {
            guard let valid = LiteConsolePolicy.normalizeSha256Hex(rawSha) else {
                return ChunkWriteOutcome(
                    ok: false,
                    statusCode: 400,
                    errorCode: LiteConsoleErrorCodes.invalidChunk,
                    message: "分片 SHA-256 校验头格式无效。"
                )
            }
            normalizedExpectedSha = valid
        } else {
            normalizedExpectedSha = nil
        }

        let actualSha = CryptoHexHelpers.sha256Hex(data)
        if let normalizedExpectedSha {
            if !CryptoHexHelpers.constantTimeEqual(Data(actualSha.utf8), Data(normalizedExpectedSha.utf8)) {
                return ChunkWriteOutcome(
                    ok: false,
                    statusCode: 400,
                    receivedBytes: Int64(data.count),
                    actualChunkSha256: actualSha,
                    errorCode: LiteConsoleErrorCodes.chunkChecksumMismatch,
                    message: "分片 \(index) SHA-256 校验失败。"
                )
            }
        }

        let sessionDir = sessionDirURL(uploadId: uploadId)
        let chunksDir = sessionDir.appendingPathComponent("chunks", isDirectory: true)
        let tempURL = chunksDir.appendingPathComponent(".chunk-\(String(format: "%08d", index))-\(UUID().uuidString).tmp")
        let finalURL = chunkFileURL(chunksDir: chunksDir, index: index)

        do {
            try FileManager.default.createDirectory(at: chunksDir, withIntermediateDirectories: true)
            try data.write(to: tempURL, options: .atomic)
            let fm = FileManager.default
            if fm.fileExists(atPath: finalURL.path) {
                _ = try fm.replaceItemAt(finalURL, withItemAt: tempURL)
            } else {
                try fm.moveItem(at: tempURL, to: finalURL)
            }
            touchSessionUpdatedAt(uploadId: uploadId)
            return ChunkWriteOutcome(
                ok: true,
                statusCode: 200,
                receivedBytes: Int64(data.count),
                actualChunkSha256: actualSha
            )
        } catch {
            try? FileManager.default.removeItem(at: tempURL)
            return ChunkWriteOutcome(
                ok: false,
                statusCode: 500,
                errorCode: "CHUNK_WRITE_FAILED",
                message: "写入分片失败：\(error.localizedDescription)"
            )
        }
    }

    public func assembleAndVerify(uploadId: String?) -> ChunkedUploadAssemblyOutcome {
        guard let uploadId, Self.isValidUploadId(uploadId) else {
            return ChunkedUploadAssemblyOutcome(
                ok: false,
                statusCode: 404,
                errorCode: LiteConsoleErrorCodes.uploadNotFound,
                message: "无效或不存在的分片上传会话。"
            )
        }

        guard let meta = getSessionMeta(uploadId: uploadId) else {
            return ChunkedUploadAssemblyOutcome(
                ok: false,
                statusCode: 404,
                errorCode: LiteConsoleErrorCodes.uploadNotFound,
                message: "找不到对应的分片上传会话。"
            )
        }

        let sessionDir = sessionDirURL(uploadId: uploadId)
        let chunksDir = sessionDir.appendingPathComponent("chunks", isDirectory: true)
        let fm = FileManager.default

        for idx in 0..<meta.totalChunks {
            let chunkURL = chunkFileURL(chunksDir: chunksDir, index: idx)
            guard let attrs = try? fm.attributesOfItem(atPath: chunkURL.path),
                  let size = (attrs[.size] as? NSNumber)?.int64Value,
                  size == expectedChunkLength(meta: meta, index: idx) else {
                return ChunkedUploadAssemblyOutcome(
                    ok: false,
                    statusCode: 409,
                    meta: meta,
                    errorCode: LiteConsoleErrorCodes.uploadIncomplete,
                    message: "分片 \(idx) 尚未上传完成或大小不匹配。"
                )
            }
        }

        let assembledURL = sessionDir.appendingPathComponent("assembled.bin")
        try? fm.removeItem(at: assembledURL)

        do {
            fm.createFile(atPath: assembledURL.path, contents: nil)
            let writer = try FileHandle(forWritingTo: assembledURL)
            defer { try? writer.close() }

            var hasher = SHA256()
            var assembledBytes: Int64 = 0

            for idx in 0..<meta.totalChunks {
                let chunkURL = chunkFileURL(chunksDir: chunksDir, index: idx)
                let reader = try FileHandle(forReadingFrom: chunkURL)
                defer { try? reader.close() }

                while true {
                    let block = try reader.read(upToCount: 64 * 1024) ?? Data()
                    if block.isEmpty { break }
                    hasher.update(data: block)
                    try writer.write(contentsOf: block)
                    assembledBytes += Int64(block.count)
                }
            }

            let actualSha = CryptoHexHelpers.toLowerHex(Data(hasher.finalize()))
            if assembledBytes != meta.totalBytes {
                try? fm.removeItem(at: assembledURL)
                return ChunkedUploadAssemblyOutcome(
                    ok: false,
                    statusCode: 409,
                    meta: meta,
                    errorCode: LiteConsoleErrorCodes.uploadIncomplete,
                    message: "合并后文件大小不匹配（预期 \(meta.totalBytes)，实际 \(assembledBytes)）。"
                )
            }

            guard CryptoHexHelpers.constantTimeEqual(Data(actualSha.utf8), Data(meta.sha256.utf8)) else {
                try? fm.removeItem(at: assembledURL)
                return ChunkedUploadAssemblyOutcome(
                    ok: false,
                    statusCode: 400,
                    meta: meta,
                    errorCode: LiteConsoleErrorCodes.checksumMismatch,
                    message: "合并后文件完整 SHA-256 校验失败。"
                )
            }

            return ChunkedUploadAssemblyOutcome(
                ok: true,
                statusCode: 200,
                assembledFileURL: assembledURL,
                meta: meta
            )
        } catch {
            try? fm.removeItem(at: assembledURL)
            return ChunkedUploadAssemblyOutcome(
                ok: false,
                statusCode: 500,
                meta: meta,
                errorCode: "ASSEMBLY_FAILED",
                message: "合并分片文件失败：\(error.localizedDescription)"
            )
        }
    }

    public func cleanupUpload(uploadId: String?) {
        guard let uploadId, Self.isValidUploadId(uploadId) else { return }
        let dir = sessionDirURL(uploadId: uploadId)
        try? FileManager.default.removeItem(at: dir)
    }

    public func pruneStaleUploads() {
        let now = clockUtc()
        let fm = FileManager.default
        guard let entries = try? fm.contentsOfDirectory(
            at: stagingRootURL,
            includingPropertiesForKeys: [.isDirectoryKey],
            options: [.skipsHiddenFiles]
        ) else {
            return
        }

        lock.lock()
        defer { lock.unlock() }
        for dir in entries {
            let metaURL = dir.appendingPathComponent("meta.json")
            if let meta = loadMetaLocked(metaURL: metaURL) {
                if now - meta.updatedAtUtc > staleTtlSeconds {
                    try? fm.removeItem(at: dir)
                }
            }
        }
    }

    // MARK: - Helpers

    private func sessionDirURL(uploadId: String) -> URL {
        stagingRootURL.appendingPathComponent(uploadId, isDirectory: true)
    }

    private func chunkFileURL(chunksDir: URL, index: Int) -> URL {
        chunksDir.appendingPathComponent(String(format: "chunk-%08d.part", index))
    }

    private func loadMetaLocked(metaURL: URL) -> ChunkedUploadSessionMeta? {
        guard let data = try? Data(contentsOf: metaURL) else { return nil }
        return try? decoder.decode(ChunkedUploadSessionMeta.self, from: data)
    }

    private func saveMetaLocked(_ meta: ChunkedUploadSessionMeta, to metaURL: URL) throws {
        let data = try encoder.encode(meta)
        try data.write(to: metaURL, options: .atomic)
    }

    private func touchSessionUpdatedAt(uploadId: String) {
        let metaURL = sessionDirURL(uploadId: uploadId).appendingPathComponent("meta.json")
        let now = clockUtc()
        lock.lock()
        defer { lock.unlock() }
        guard var meta = loadMetaLocked(metaURL: metaURL) else { return }
        meta.updatedAtUtc = now
        try? saveMetaLocked(meta, to: metaURL)
    }

    private func scanReceivedChunksLocked(chunksDir: URL, meta: ChunkedUploadSessionMeta) -> [Int] {
        let fm = FileManager.default
        var received: [Int] = []
        for idx in 0..<meta.totalChunks {
            let url = chunkFileURL(chunksDir: chunksDir, index: idx)
            if let attrs = try? fm.attributesOfItem(atPath: url.path),
               let size = (attrs[.size] as? NSNumber)?.int64Value,
               size == expectedChunkLength(meta: meta, index: idx) {
                received.append(idx)
            }
        }
        return received
    }
}
