import Foundation

public struct PublicRelayPeerEntry: Codable, Equatable, Sendable {
    public let url: String
    public let label: String
    public let region: String?
    public let enabledByDefault: Bool

    public init(
        url: String,
        label: String,
        region: String? = nil,
        enabledByDefault: Bool = true
    ) {
        self.url = url
        self.label = label
        self.region = region
        self.enabledByDefault = enabledByDefault
    }

    enum CodingKeys: String, CodingKey {
        case url
        case label
        case region
        case enabledByDefault
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.url = try c.decode(String.self, forKey: .url)
        self.label = try c.decodeIfPresent(String.self, forKey: .label) ?? self.url
        self.region = try c.decodeIfPresent(String.self, forKey: .region)
        self.enabledByDefault = try c.decodeIfPresent(Bool.self, forKey: .enabledByDefault) ?? true
    }
}

public struct PublicRelayCache: Codable, Equatable, Sendable {
    public let peers: [PublicRelayPeerEntry]
    public let fetchedAtUtc: Int64
    public let sourceUrl: String?

    public init(
        peers: [PublicRelayPeerEntry],
        fetchedAtUtc: Int64,
        sourceUrl: String? = nil
    ) {
        self.peers = peers
        self.fetchedAtUtc = fetchedAtUtc
        self.sourceUrl = sourceUrl
    }
}

public struct PublicRelayRefreshResult: Equatable, Sendable {
    public let succeeded: Bool
    public let usedFallback: Bool
    public let peers: [PublicRelayPeerEntry]
    public let fetchedAtUtc: Int64
    public let sourceUrl: String?
    public let errorMessage: String?

    public init(
        succeeded: Bool,
        usedFallback: Bool,
        peers: [PublicRelayPeerEntry],
        fetchedAtUtc: Int64,
        sourceUrl: String?,
        errorMessage: String? = nil
    ) {
        self.succeeded = succeeded
        self.usedFallback = usedFallback
        self.peers = peers
        self.fetchedAtUtc = fetchedAtUtc
        self.sourceUrl = sourceUrl
        self.errorMessage = errorMessage
    }
}

public enum PublicRelayCatalog {
    public static let catalogVersion = 1
    public static let defaultCatalogBranch = "main"
    public static let defaultCatalogRelativePath = "docs/public-peers.json"

    private static let maxRemotePeers = 16
    private static let maxRemotePayloadBytes = 64 * 1024
    private static let maxLabelLength = 64
    private static let maxRegionLength = 16
    private static let defaultFetchTimeout: TimeInterval = 8.0

    private static let sharedSession: URLSession = {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = defaultFetchTimeout
        cfg.timeoutIntervalForResource = defaultFetchTimeout
        return URLSession(configuration: cfg)
    }()

    public static let builtinPeers: [PublicRelayPeerEntry] = [
        PublicRelayPeerEntry(
            url: "tcp://public.easytier.cn:11010",
            label: "EasyTier 官方公共节点 (TCP)",
            region: "CN",
            enabledByDefault: true
        ),
        PublicRelayPeerEntry(
            url: "udp://public.easytier.cn:11010",
            label: "EasyTier 官方公共节点 (UDP)",
            region: "CN",
            enabledByDefault: true
        ),
        PublicRelayPeerEntry(
            url: "tcp://public.easytier.top:11010",
            label: "EasyTier 备用公共节点 (TCP)",
            region: "CN",
            enabledByDefault: true
        ),
    ]

    public static let builtinPeerUrls: [String] = builtinPeers.map(\.url)

    private struct RemoteCatalogDocument: Decodable {
        let version: Int?
        let updatedAt: String?
        let peers: [RemoteCatalogPeerItem?]?
    }

    private struct RemoteCatalogPeerItem: Decodable {
        let url: String?
        let label: String?
        let region: String?
        let enabledByDefault: Bool?
    }

    public static func buildRemoteCatalogUrls(
        updateRepository: String? = nil,
        downloadMirrorPrefix: String? = nil
    ) -> [String] {
        let normalizedRepo = (try? AppUpdateService.normalizeRepository(updateRepository))
            ?? AppUpdateService.defaultRepository

        let rawUrl = "https://raw.githubusercontent.com/\(normalizedRepo)/\(defaultCatalogBranch)/\(defaultCatalogRelativePath)"
        let githubRawUrl = "https://github.com/\(normalizedRepo)/raw/\(defaultCatalogBranch)/\(defaultCatalogRelativePath)"

        var candidates: [String] = []
        candidates.reserveCapacity(3)
        var seen = Set<String>()

        func addCandidate(_ url: String?) {
            guard let url, !url.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
            if seen.insert(url.lowercased()).inserted {
                candidates.append(url)
            }
        }

        if let prefix = downloadMirrorPrefix, !prefix.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let mirroredRaw = applyMirrorForRawOrGitHub(rawUrl, mirrorPrefix: prefix)
            if mirroredRaw.caseInsensitiveCompare(rawUrl) != .orderedSame {
                addCandidate(mirroredRaw)
            }

            let mirroredGithub = EngineCatalog.applyMirror(githubRawUrl, mirrorPrefix: prefix)
            if mirroredGithub.caseInsensitiveCompare(githubRawUrl) != .orderedSame {
                addCandidate(mirroredGithub)
            }
        }

        addCandidate(rawUrl)
        return candidates
    }

    public static func parseRemoteCatalogJson(_ json: String) -> [PublicRelayPeerEntry] {
        guard !json.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              let data = json.data(using: .utf8) else {
            return []
        }

        guard let document = try? JSONDecoder().decode(RemoteCatalogDocument.self, from: data) else {
            return []
        }

        if let version = document.version, version != catalogVersion {
            return []
        }

        guard let rawPeers = document.peers, !rawPeers.isEmpty else {
            return []
        }

        var result: [PublicRelayPeerEntry] = []
        result.reserveCapacity(min(rawPeers.count, maxRemotePeers))
        var seen = Set<String>()

        for maybeItem in rawPeers {
            guard let item = maybeItem,
                  let rawUrl = item.url?.trimmingCharacters(in: .whitespacesAndNewlines),
                  !rawUrl.isEmpty else {
                continue
            }

            guard let validatedUrl = try? EasyTierConfig.validatePeerUrl(rawUrl),
                  !validatedUrl.isEmpty,
                  seen.insert(validatedUrl.lowercased()).inserted else {
                continue
            }

            let label = sanitizeText(item.label, maxLength: maxLabelLength) ?? validatedUrl
            let region = sanitizeText(item.region, maxLength: maxRegionLength)
            let enabledByDefault = item.enabledByDefault ?? true

            result.append(PublicRelayPeerEntry(
                url: validatedUrl,
                label: label,
                region: region,
                enabledByDefault: enabledByDefault
            ))

            if result.count >= maxRemotePeers {
                break
            }
        }

        return result
    }

    public static func fetchRemotePeers(
        updateRepository: String? = nil,
        downloadMirrorPrefix: String? = nil,
        urlSession: URLSession? = nil
    ) async -> PublicRelayRefreshResult {
        let now = Int64(Date().timeIntervalSince1970)
        let session = urlSession ?? sharedSession
        let candidateUrls = buildRemoteCatalogUrls(
            updateRepository: updateRepository,
            downloadMirrorPrefix: downloadMirrorPrefix
        )
        var lastError: String? = nil

        for urlString in candidateUrls {
            if Task.isCancelled {
                break
            }
            guard let url = URL(string: urlString) else {
                lastError = "无效的公共节点清单地址。"
                continue
            }

            var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: defaultFetchTimeout)
            request.httpMethod = "GET"
            request.setValue("application/json", forHTTPHeaderField: "Accept")
            request.setValue("RemoteDesk/1.0", forHTTPHeaderField: "User-Agent")

            do {
                let (data, response) = try await session.data(for: request)
                guard let http = response as? HTTPURLResponse else {
                    lastError = "远程节点清单返回了无效的 HTTP 响应。"
                    continue
                }
                guard (200...299).contains(http.statusCode) else {
                    lastError = "HTTP \(http.statusCode)"
                    continue
                }
                if data.count > maxRemotePayloadBytes {
                    lastError = "远程节点清单体积超出限制。"
                    continue
                }
                guard let body = String(data: data, encoding: .utf8) else {
                    lastError = "远程节点清单不是有效的 UTF-8 文本。"
                    continue
                }

                let parsed = parseRemoteCatalogJson(body)
                if parsed.isEmpty {
                    lastError = "远程节点清单未包含有效的公共引导节点。"
                    continue
                }

                return PublicRelayRefreshResult(
                    succeeded: true,
                    usedFallback: false,
                    peers: parsed,
                    fetchedAtUtc: now,
                    sourceUrl: urlString,
                    errorMessage: nil
                )
            } catch let urlError as URLError where urlError.code == .timedOut {
                lastError = "拉取公共节点清单超时。"
            } catch is CancellationError {
                break
            } catch {
                lastError = "网络请求失败：\(error.localizedDescription)"
            }
        }

        let fallbackMessage: String
        if let lastError, !lastError.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            fallbackMessage = "刷新公共节点失败（\(lastError)），已回退内置节点。"
        } else {
            fallbackMessage = "无法获取远程公共节点清单，已回退内置节点。"
        }

        return PublicRelayRefreshResult(
            succeeded: false,
            usedFallback: true,
            peers: builtinPeers,
            fetchedAtUtc: now,
            sourceUrl: nil,
            errorMessage: fallbackMessage
        )
    }

    public static func mergeEffectivePeerUrls(
        config: DirectP2PConfig,
        cache: PublicRelayCache? = nil,
        maxCount: Int = EasyTierConfig.maxEffectivePeerUrls
    ) -> [String] {
        let cachedUrls = cache?.peers
            .filter(\.enabledByDefault)
            .map(\.url)

        return mergeEffectivePeerUrls(
            useBuiltinPublicPeers: config.useBuiltinPublicPeers,
            customPeerUrls: config.peerUrls,
            cachedRemotePublicPeerUrls: cachedUrls,
            maxCount: maxCount
        )
    }

    public static func mergeEffectivePeerUrls(
        useBuiltinPublicPeers: Bool,
        customPeerUrls: [String]? = nil,
        cachedRemotePublicPeerUrls: [String]? = nil,
        maxCount: Int = EasyTierConfig.maxEffectivePeerUrls
    ) -> [String] {
        let cap = min(max(maxCount, 1), EasyTierConfig.maxEffectivePeerUrls)
        var result: [String] = []
        result.reserveCapacity(cap)
        var seen = Set<String>()

        func appendValid(_ source: [String]?) {
            guard let source, result.count < cap else { return }
            for raw in source {
                if result.count >= cap { break }
                let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !trimmed.isEmpty else { continue }
                if let validated = try? EasyTierConfig.validatePeerUrl(trimmed),
                   !validated.isEmpty,
                   seen.insert(validated.lowercased()).inserted {
                    result.append(validated)
                }
            }
        }

        // Custom / user-pinned peers always take highest priority.
        appendValid(customPeerUrls)

        if useBuiltinPublicPeers {
            appendValid(cachedRemotePublicPeerUrls)
            appendValid(builtinPeerUrls)
        }

        return result
    }

    public static func isKnownPublicPeerUrl(_ url: String?, cache: PublicRelayCache? = nil) -> Bool {
        guard let url else { return false }
        let trimmed = url.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return false }

        if builtinPeers.contains(where: { $0.url.caseInsensitiveCompare(trimmed) == .orderedSame }) {
            return true
        }

        if let cachedPeers = cache?.peers,
           cachedPeers.contains(where: { $0.url.caseInsensitiveCompare(trimmed) == .orderedSame }) {
            return true
        }

        return false
    }

    public static func usesPublicRelayPeers(config: DirectP2PConfig?, cache: PublicRelayCache? = nil) -> Bool {
        guard let config else { return false }

        if config.useBuiltinPublicPeers {
            return true
        }

        guard let peerUrls = config.peerUrls, !peerUrls.isEmpty else {
            return false
        }

        return peerUrls.contains { isKnownPublicPeerUrl($0, cache: cache) }
    }

    public static func getActivePublicPeers(cache: PublicRelayCache?) -> [PublicRelayPeerEntry] {
        if let cached = cache?.peers, !cached.isEmpty {
            return cached
        }
        return builtinPeers
    }

    // MARK: - Internal / Private Helpers

    internal static func applyMirrorForRawOrGitHub(_ url: String, mirrorPrefix: String?) -> String {
        guard !url.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              let rawPrefix = mirrorPrefix?.trimmingCharacters(in: .whitespacesAndNewlines),
              !rawPrefix.isEmpty else {
            return url
        }

        guard let sourceComps = URLComponents(string: url),
              sourceComps.scheme?.lowercased() == "https",
              let sourceHost = sourceComps.host?.lowercased(),
              sourceComps.port == nil,
              sourceComps.user == nil,
              sourceComps.password == nil else {
            return url
        }

        let isAllowedSourceHost = sourceHost == "github.com" || sourceHost == "raw.githubusercontent.com"
        guard isAllowedSourceHost else {
            return url
        }

        if rawPrefix.contains(where: { $0.isWhitespace }) || DeviceProfile.containsControlCharacter(rawPrefix) {
            return url
        }

        guard let mirrorComps = URLComponents(string: rawPrefix),
              mirrorComps.scheme?.lowercased() == "https",
              let mirrorHost = mirrorComps.host, !mirrorHost.isEmpty,
              mirrorComps.user == nil,
              mirrorComps.password == nil,
              mirrorComps.query == nil,
              mirrorComps.fragment == nil,
              mirrorHost.lowercased() != "github.com",
              mirrorHost.lowercased() != "raw.githubusercontent.com" else {
            return url
        }

        let isValidMirrorHost = DeviceProfile.isValidIPv4(mirrorHost)
            || DeviceProfile.isValidIPv6(mirrorHost)
            || DeviceProfile.isValidHostname(mirrorHost)
        guard isValidMirrorHost else {
            return url
        }

        let normalizedPrefix = rawPrefix.hasSuffix("/") ? rawPrefix : rawPrefix + "/"
        let rewritten = normalizedPrefix + url
        guard let rewrittenComps = URLComponents(string: rewritten),
              rewrittenComps.scheme?.lowercased() == "https",
              rewrittenComps.host?.lowercased() == mirrorHost.lowercased() else {
            return url
        }

        return rewritten
    }

    private static func sanitizeText(_ raw: String?, maxLength: Int) -> String? {
        guard let raw, !raw.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return nil
        }

        let strippedScalars = raw.trimmingCharacters(in: .whitespacesAndNewlines).unicodeScalars.filter { scalar in
            let v = scalar.value
            return !(v < 0x20 || (v >= 0x7F && v <= 0x9F))
        }
        let cleaned = String(String.UnicodeScalarView(strippedScalars)).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cleaned.isEmpty else { return nil }
        return cleaned.count > maxLength ? String(cleaned.prefix(maxLength)) : cleaned
    }
}
