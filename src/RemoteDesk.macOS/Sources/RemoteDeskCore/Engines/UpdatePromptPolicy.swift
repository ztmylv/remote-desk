import Foundation

// MARK: - Three-State Update Prompt Policy

/// Trigger source for evaluating whether an update prompt should be presented.
public enum UpdatePromptTrigger: String, Equatable, Sendable {
    /// Automatic check shortly after app launch.
    case startupAuto
    /// Periodic background check (every 6 hours on desktop).
    case periodicAuto
    /// Explicit user-initiated "Check for Updates" button.
    case manual
    /// Deferred update re-evaluated after leaving remote session or returning to foreground.
    case pendingResume
}

/// User decision inside the unified update prompt.
public enum UpdatePromptAction: String, Equatable, Sendable {
    /// Start platform upgrade flow ("立即更新" / "前往发布页").
    case updateNow
    /// Dismiss for current app session only; re-prompt on next launch ("暂不更新").
    case remindLater
    /// Persist ignored version until a newer semantic version is released ("忽略此版本").
    case ignoreVersion
}

/// Result of evaluating whether to display the update prompt, defer with badge, or suppress.
public enum UpdatePromptDecision: Equatable, Sendable {
    /// No update available or invalid version string.
    case none
    /// Present the update prompt immediately.
    case showDialog
    /// Do not interrupt active remote session or steal focus; cache release and show badge.
    case deferWithBadge
    /// Suppressed because the user explicitly ignored this version (or a newer one).
    case suppressedIgnored
    /// Suppressed because the user chose "暂不更新" during the current app session.
    case suppressedSessionDismissed
    /// Suppressed because automatic update checks are disabled in settings.
    case suppressedAutoCheckDisabled
}

/// Shared five-platform update prompt policy (macOS + iOS, aligned with Windows/Ubuntu/Android).
///
/// Rules:
/// 1. Background checks NEVER silently download installers or force-apply updates.
/// 2. Manual checks ignore `autoCheckUpdates`, `ignoredUpdateVersion`, and `dismissedSessionVersion`.
/// 3. "暂不更新" suppresses only for the current session; next launch re-prompts (and a higher version re-prompts even within the same session).
/// 4. "忽略此版本" persists `ignoredUpdateVersion` and suppresses auto-prompts & badges until a higher semantic version is published.
/// 5. While in a remote session or when the app is minimized/backgrounded, auto-checks defer with a badge instead of interrupting.
public enum UpdatePromptPolicy {
    /// Periodic desktop background check interval (6 hours).
    public static let periodicCheckInterval: TimeInterval = 6 * 60 * 60

    /// Non-blocking startup delay before automatic release check (2.5 seconds).
    public static let startupCheckDelayNanoseconds: UInt64 = 2_500_000_000

    /// Normalizes a version/tag string by trimming whitespace and stripping a leading `v`/`V` before digits.
    public static func normalizeVersion(_ raw: String?) -> String? {
        guard let raw else { return nil }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !DeviceProfile.containsControlCharacter(trimmed) else { return nil }
        if trimmed.count > 1,
           (trimmed.first == "v" || trimmed.first == "V"),
           let second = trimmed.dropFirst().first?.asciiValue,
           second >= 0x30 && second <= 0x39 {
            return String(trimmed.dropFirst())
        }
        return trimmed
    }

    /// Returns `true` when `latestVersion` is equal to or older than `ignoredVersion`.
    /// A higher semantic version automatically lifts the ignore rule.
    public static func isVersionIgnored(latestVersion: String?, ignoredVersion: String?) -> Bool {
        matchesOrOlderThanRecordedVersion(latestVersion: latestVersion, recordedVersion: ignoredVersion)
    }

    /// Returns `true` when `latestVersion` was already dismissed with "暂不更新" during the current app session.
    /// A higher semantic version still prompts even within the same session.
    public static func isVersionDismissedForSession(latestVersion: String?, dismissedSessionVersion: String?) -> Bool {
        matchesOrOlderThanRecordedVersion(latestVersion: latestVersion, recordedVersion: dismissedSessionVersion)
    }

    /// Evaluates whether an update prompt should be shown, deferred with badge, or suppressed.
    public static func evaluate(
        isUpdateAvailable: Bool,
        latestVersion: String?,
        trigger: UpdatePromptTrigger,
        autoCheckUpdates: Bool,
        ignoredUpdateVersion: String?,
        dismissedSessionVersion: String?,
        isInRemoteSession: Bool,
        isAppInBackgroundOrMinimized: Bool
    ) -> UpdatePromptDecision {
        guard isUpdateAvailable, let normalizedLatest = normalizeVersion(latestVersion), !normalizedLatest.isEmpty else {
            return .none
        }

        if trigger == .manual {
            return .showDialog
        }

        if !autoCheckUpdates {
            return .suppressedAutoCheckDisabled
        }

        if isVersionIgnored(latestVersion: normalizedLatest, ignoredVersion: ignoredUpdateVersion) {
            return .suppressedIgnored
        }

        if isVersionDismissedForSession(latestVersion: normalizedLatest, dismissedSessionVersion: dismissedSessionVersion) {
            return .suppressedSessionDismissed
        }

        if isInRemoteSession || isAppInBackgroundOrMinimized {
            return .deferWithBadge
        }

        return .showDialog
    }

    /// Convenience overload accepting a `ReleaseCheckResult`.
    public static func evaluate(
        release: ReleaseCheckResult,
        trigger: UpdatePromptTrigger,
        autoCheckUpdates: Bool,
        ignoredUpdateVersion: String?,
        dismissedSessionVersion: String?,
        isInRemoteSession: Bool,
        isAppInBackgroundOrMinimized: Bool
    ) -> UpdatePromptDecision {
        evaluate(
            isUpdateAvailable: release.isUpdateAvailable,
            latestVersion: release.latestVersion.isEmpty ? release.tagName : release.latestVersion,
            trigger: trigger,
            autoCheckUpdates: autoCheckUpdates,
            ignoredUpdateVersion: ignoredUpdateVersion,
            dismissedSessionVersion: dismissedSessionVersion,
            isInRemoteSession: isInRemoteSession,
            isAppInBackgroundOrMinimized: isAppInBackgroundOrMinimized
        )
    }

    /// Whether the sidebar/tab/settings update badge should be lit for the latest known release.
    /// Ignored versions hide the badge until a higher semantic version is detected.
    public static func shouldShowUpdateBadge(
        release: ReleaseCheckResult?,
        ignoredUpdateVersion: String?
    ) -> Bool {
        guard let release, release.isUpdateAvailable else { return false }
        let version = release.latestVersion.isEmpty ? release.tagName : release.latestVersion
        guard let normalized = normalizeVersion(version), !normalized.isEmpty else { return false }
        return !isVersionIgnored(latestVersion: normalized, ignoredVersion: ignoredUpdateVersion)
    }

    private static func matchesOrOlderThanRecordedVersion(latestVersion: String?, recordedVersion: String?) -> Bool {
        guard let latestNorm = normalizeVersion(latestVersion),
              let recordedNorm = normalizeVersion(recordedVersion) else {
            return false
        }
        if let latestSem = AppUpdateService.parseSemVersion(latestNorm),
           let recordedSem = AppUpdateService.parseSemVersion(recordedNorm) {
            return latestSem <= recordedSem
        }
        return latestNorm.caseInsensitiveCompare(recordedNorm) == .orderedSame
    }
}

// MARK: - Lightweight Markdown Release Notes Parser

/// Visual callout style for GitHub-style alerts and blockquotes.
public enum ReleaseNoteCalloutKind: String, Equatable, Sendable {
    case note
    case tip
    case important
    case warning
    case caution

    public var defaultTitle: String {
        switch self {
        case .note: return "说明"
        case .tip: return "提示"
        case .important: return "重要"
        case .warning: return "注意"
        case .caution: return "警示"
        }
    }
}

/// Inline styled segment inside a release note line.
public enum ReleaseNoteInlineSpan: Equatable, Sendable {
    case text(String)
    case bold(String)
    case code(String)

    public var plainText: String {
        switch self {
        case .text(let s), .bold(let s), .code(let s):
            return s
        }
    }
}

/// Structured block produced by `ReleaseNotesMarkdownParser` for native SwiftUI rendering.
public enum ReleaseNoteBlockKind: Equatable, Sendable {
    case heading(level: Int, text: String)
    case bullet(indent: Int, spans: [ReleaseNoteInlineSpan])
    case numbered(index: Int, spans: [ReleaseNoteInlineSpan])
    case callout(kind: ReleaseNoteCalloutKind, title: String?, spans: [ReleaseNoteInlineSpan])
    case paragraph(spans: [ReleaseNoteInlineSpan])
    case divider
}

public struct ReleaseNoteBlock: Equatable, Sendable, Identifiable {
    public let id: Int
    public let kind: ReleaseNoteBlockKind

    public init(id: Int, kind: ReleaseNoteBlockKind) {
        self.id = id
        self.kind = kind
    }

    public var plainText: String {
        switch kind {
        case .heading(_, let text):
            return text
        case .bullet(_, let spans):
            return spans.map(\.plainText).joined()
        case .numbered(let index, let spans):
            return "\(index). \(spans.map(\.plainText).joined())"
        case .callout(_, let title, let spans):
            let body = spans.map(\.plainText).joined()
            if let title, !title.isEmpty {
                return "\(title)：\(body)"
            }
            return body
        case .paragraph(let spans):
            return spans.map(\.plainText).joined()
        case .divider:
            return ""
        }
    }
}

/// Lightweight GitHub Release Markdown parser that strips raw syntax clutter and extracts
/// headings, bullet/numbered items, callout tips, and paragraphs for clean native SwiftUI layout.
public enum ReleaseNotesMarkdownParser {
    public static func parse(_ rawMarkdown: String) -> [ReleaseNoteBlock] {
        let strippedComments = stripHtmlComments(rawMarkdown)
        let normalized = strippedComments
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")

        let lines = normalized.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        var blocks: [ReleaseNoteBlock] = []
        var nextId = 0

        func appendBlock(_ kind: ReleaseNoteBlockKind) {
            blocks.append(ReleaseNoteBlock(id: nextId, kind: kind))
            nextId += 1
        }

        var paragraphBuffer: [String] = []
        var inCodeFence = false
        var codeBuffer: [String] = []

        func flushParagraph() {
            guard !paragraphBuffer.isEmpty else { return }
            let joined = paragraphBuffer.joined(separator: " ").trimmingCharacters(in: .whitespacesAndNewlines)
            paragraphBuffer.removeAll(keepingCapacity: true)
            guard !joined.isEmpty else { return }
            let spans = parseInlineSpans(joined)
            if !spans.isEmpty {
                appendBlock(.paragraph(spans: spans))
            }
        }

        func flushCodeBlock() {
            guard !codeBuffer.isEmpty else { return }
            let joined = codeBuffer.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
            codeBuffer.removeAll(keepingCapacity: true)
            guard !joined.isEmpty else { return }
            appendBlock(.callout(kind: .note, title: nil, spans: [.code(joined)]))
        }

        var i = 0
        while i < lines.count {
            let rawLine = lines[i]
            let trimmed = rawLine.trimmingCharacters(in: .whitespaces)

            // Fenced code blocks (``` or ~~~)
            if trimmed.hasPrefix("```") || trimmed.hasPrefix("~~~") {
                flushParagraph()
                if inCodeFence {
                    flushCodeBlock()
                    inCodeFence = false
                } else {
                    inCodeFence = true
                }
                i += 1
                continue
            }

            if inCodeFence {
                codeBuffer.append(rawLine)
                i += 1
                continue
            }

            // Blank line ends paragraph
            if trimmed.isEmpty {
                flushParagraph()
                i += 1
                continue
            }

            // Horizontal rules (---, ***, ___)
            if isHorizontalRule(trimmed) {
                flushParagraph()
                if blocks.last?.kind != .divider && !blocks.isEmpty {
                    appendBlock(.divider)
                }
                i += 1
                continue
            }

            // ATX Headings (# / ## / ### / ####)
            if let (level, headingText) = parseHeading(trimmed) {
                flushParagraph()
                let cleanHeading = cleanInlineSyntaxToPlain(headingText)
                if !cleanHeading.isEmpty {
                    appendBlock(.heading(level: min(max(level, 1), 3), text: cleanHeading))
                }
                i += 1
                continue
            }

            // Blockquote / GitHub alert callout (> [!TIP] / > text)
            if trimmed.hasPrefix(">") {
                flushParagraph()
                var quoteLines: [String] = []
                while i < lines.count {
                    let candidate = lines[i].trimmingCharacters(in: .whitespaces)
                    guard candidate.hasPrefix(">") else { break }
                    var content = String(candidate.dropFirst())
                    if content.hasPrefix(" ") {
                        content.removeFirst()
                    }
                    quoteLines.append(content.trimmingCharacters(in: .whitespaces))
                    i += 1
                }
                if let callout = buildCalloutBlock(from: quoteLines) {
                    appendBlock(callout)
                }
                continue
            }

            // Unordered list items (-, *, +)
            if let (indent, itemText) = parseUnorderedListItem(rawLine) {
                flushParagraph()
                let spans = parseInlineSpans(itemText)
                if !spans.isEmpty {
                    appendBlock(.bullet(indent: indent, spans: spans))
                }
                i += 1
                continue
            }

            // Ordered list items (1. item / 1) item)
            if let (number, itemText) = parseOrderedListItem(trimmed) {
                flushParagraph()
                let spans = parseInlineSpans(itemText)
                if !spans.isEmpty {
                    appendBlock(.numbered(index: number, spans: spans))
                }
                i += 1
                continue
            }

            // Regular paragraph text line
            paragraphBuffer.append(trimmed)
            i += 1
        }

        flushParagraph()
        if inCodeFence {
            flushCodeBlock()
        }

        // Remove trailing divider if present
        while blocks.last?.kind == .divider {
            blocks.removeLast()
        }

        return blocks
    }

    /// Produces a clean plain-text preview without raw Markdown syntax clutter.
    public static func plainTextSummary(_ rawMarkdown: String, maxLines: Int = 6) -> String {
        let blocks = parse(rawMarkdown)
        guard !blocks.isEmpty else { return "" }
        var output: [String] = []
        for block in blocks {
            guard output.count < maxLines else { break }
            switch block.kind {
            case .heading(_, let text):
                output.append(text)
            case .bullet(let indent, let spans):
                let prefix = indent > 0 ? "  ◦ " : "• "
                output.append(prefix + spans.map(\.plainText).joined())
            case .numbered(let index, let spans):
                output.append("\(index). " + spans.map(\.plainText).joined())
            case .callout(let kind, let title, let spans):
                let label = title ?? kind.defaultTitle
                output.append("[\(label)] " + spans.map(\.plainText).joined())
            case .paragraph(let spans):
                output.append(spans.map(\.plainText).joined())
            case .divider:
                continue
            }
        }
        return output.joined(separator: "\n")
    }

    /// Parses inline Markdown (`**bold**`, `__bold__`, `` `code` ``, `[label](url)`, `~~strike~~`)
    /// into clean styled spans without raw markup markers.
    public static func parseInlineSpans(_ raw: String) -> [ReleaseNoteInlineSpan] {
        let preprocessed = preprocessInlineLinksAndImages(raw)
        let chars = Array(preprocessed)
        var spans: [ReleaseNoteInlineSpan] = []
        var currentText = ""

        func flushText() {
            guard !currentText.isEmpty else { return }
            appendSpan(.text(currentText), to: &spans)
            currentText = ""
        }

        var idx = 0
        while idx < chars.count {
            let ch = chars[idx]

            // Inline code: `code`
            if ch == "`" {
                if let closeIdx = findClosingChar("`", in: chars, from: idx + 1) {
                    let content = String(chars[(idx + 1)..<closeIdx])
                    if !content.isEmpty {
                        flushText()
                        appendSpan(.code(content), to: &spans)
                        idx = closeIdx + 1
                        continue
                    }
                }
            }

            // Bold: **text** or __text__
            if (ch == "*" || ch == "_"), idx + 1 < chars.count, chars[idx + 1] == ch {
                if let closeIdx = findClosingDoubleChar(ch, in: chars, from: idx + 2) {
                    let content = String(chars[(idx + 2)..<closeIdx])
                    if !content.isEmpty {
                        flushText()
                        appendSpan(.bold(content), to: &spans)
                        idx = closeIdx + 2
                        continue
                    }
                }
            }

            // Strikethrough: ~~text~~ -> render clean text without ~~
            if ch == "~", idx + 1 < chars.count, chars[idx + 1] == "~" {
                if let closeIdx = findClosingDoubleChar("~", in: chars, from: idx + 2) {
                    let content = String(chars[(idx + 2)..<closeIdx])
                    if !content.isEmpty {
                        currentText.append(content)
                        idx = closeIdx + 2
                        continue
                    }
                }
            }

            // Escaped Markdown punctuation (\*, \_, \`, \#, \[)
            if ch == "\\", idx + 1 < chars.count {
                let next = chars[idx + 1]
                if "*_`#[]()~>+-\\".contains(next) {
                    currentText.append(next)
                    idx += 2
                    continue
                }
            }

            currentText.append(ch)
            idx += 1
        }

        flushText()
        return spans
    }

    // MARK: - Internal Helpers

    private static func appendSpan(_ span: ReleaseNoteInlineSpan, to spans: inout [ReleaseNoteInlineSpan]) {
        if case .text(let newText) = span,
           let last = spans.last,
           case .text(let prevText) = last {
            spans[spans.count - 1] = .text(prevText + newText)
        } else {
            spans.append(span)
        }
    }

    private static func stripHtmlComments(_ input: String) -> String {
        var result = input
        while let start = result.range(of: "<!--"),
              let end = result.range(of: "-->", range: start.upperBound..<result.endIndex) {
            result.removeSubrange(start.lowerBound..<end.upperBound)
        }
        return result
    }

    private static func isHorizontalRule(_ trimmed: String) -> Bool {
        let compact = trimmed.filter { !$0.isWhitespace }
        guard compact.count >= 3 else { return false }
        return compact.allSatisfy { $0 == "-" } ||
               compact.allSatisfy { $0 == "*" } ||
               compact.allSatisfy { $0 == "_" }
    }

    private static func parseHeading(_ trimmed: String) -> (Int, String)? {
        guard trimmed.hasPrefix("#") else { return nil }
        var level = 0
        var idx = trimmed.startIndex
        while idx < trimmed.endIndex, trimmed[idx] == "#", level < 6 {
            level += 1
            idx = trimmed.index(after: idx)
        }
        guard level >= 1, idx < trimmed.endIndex, trimmed[idx] == " " else { return nil }
        var title = String(trimmed[idx...]).trimmingCharacters(in: .whitespaces)
        while title.hasSuffix("#") {
            title.removeLast()
        }
        title = title.trimmingCharacters(in: .whitespaces)
        return title.isEmpty ? nil : (level, title)
    }

    private static func parseUnorderedListItem(_ rawLine: String) -> (Int, String)? {
        var leadingSpaces = 0
        var idx = rawLine.startIndex
        while idx < rawLine.endIndex {
            let ch = rawLine[idx]
            if ch == " " {
                leadingSpaces += 1
            } else if ch == "\t" {
                leadingSpaces += 2
            } else {
                break
            }
            idx = rawLine.index(after: idx)
        }
        guard idx < rawLine.endIndex else { return nil }
        let marker = rawLine[idx]
        guard marker == "-" || marker == "*" || marker == "+" else { return nil }
        let afterMarker = rawLine.index(after: idx)
        guard afterMarker < rawLine.endIndex, rawLine[afterMarker] == " " else { return nil }

        var content = String(rawLine[rawLine.index(after: afterMarker)...]).trimmingCharacters(in: .whitespaces)
        // Strip Markdown task list checkbox markers cleanly
        if content.hasPrefix("[x] ") || content.hasPrefix("[X] ") {
            content = "✓ " + String(content.dropFirst(4))
        } else if content.hasPrefix("[ ] ") {
            content = String(content.dropFirst(4))
        }
        guard !content.isEmpty else { return nil }
        let indent = leadingSpaces >= 2 ? 1 : 0
        return (indent, content)
    }

    private static func parseOrderedListItem(_ trimmed: String) -> (Int, String)? {
        var idx = trimmed.startIndex
        var digits = ""
        while idx < trimmed.endIndex, let scalar = trimmed[idx].unicodeScalars.first,
              trimmed[idx].unicodeScalars.count == 1,
              scalar.value >= 0x30 && scalar.value <= 0x39,
              digits.count < 4 {
            digits.append(trimmed[idx])
            idx = trimmed.index(after: idx)
        }
        guard !digits.isEmpty, let number = Int(digits), idx < trimmed.endIndex else { return nil }
        let sep = trimmed[idx]
        guard sep == "." || sep == ")" else { return nil }
        let afterSep = trimmed.index(after: idx)
        guard afterSep < trimmed.endIndex, trimmed[afterSep] == " " else { return nil }
        let content = String(trimmed[trimmed.index(after: afterSep)...]).trimmingCharacters(in: .whitespaces)
        return content.isEmpty ? nil : (number, content)
    }

    private static func buildCalloutBlock(from quoteLines: [String]) -> ReleaseNoteBlockKind? {
        let nonEmpty = quoteLines.filter { !$0.isEmpty }
        guard !nonEmpty.isEmpty else { return nil }

        var kind: ReleaseNoteCalloutKind = .note
        var explicitTitle: String? = nil
        var bodyLines = nonEmpty

        let firstUpper = nonEmpty[0].uppercased()
        let alertMarkers: [(String, ReleaseNoteCalloutKind)] = [
            ("[!NOTE]", .note),
            ("[!TIP]", .tip),
            ("[!IMPORTANT]", .important),
            ("[!WARNING]", .warning),
            ("[!CAUTION]", .caution),
        ]

        for (marker, detectedKind) in alertMarkers {
            if firstUpper.hasPrefix(marker) {
                kind = detectedKind
                explicitTitle = detectedKind.defaultTitle
                let remainder = String(nonEmpty[0].dropFirst(marker.count)).trimmingCharacters(in: .whitespaces)
                if remainder.isEmpty {
                    bodyLines.removeFirst()
                } else {
                    bodyLines[0] = remainder
                }
                break
            }
        }

        let joined = bodyLines.joined(separator: " ").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !joined.isEmpty else { return nil }
        let spans = parseInlineSpans(joined)
        return spans.isEmpty ? nil : .callout(kind: kind, title: explicitTitle, spans: spans)
    }

    private static func preprocessInlineLinksAndImages(_ raw: String) -> String {
        let chars = Array(raw)
        var out = ""
        out.reserveCapacity(chars.count)
        var i = 0

        while i < chars.count {
            let isImage = (chars[i] == "!" && i + 1 < chars.count && chars[i + 1] == "[")
            let isLink = (chars[i] == "[")

            if isImage || isLink {
                let labelStart = isImage ? i + 2 : i + 1
                if let closeBracket = findClosingChar("]", in: chars, from: labelStart),
                   closeBracket + 1 < chars.count,
                   chars[closeBracket + 1] == "(",
                   let closeParen = findClosingChar(")", in: chars, from: closeBracket + 2) {
                    let label = String(chars[labelStart..<closeBracket]).trimmingCharacters(in: .whitespaces)
                    if !label.isEmpty {
                        out.append(label)
                    }
                    i = closeParen + 1
                    continue
                }
            }

            out.append(chars[i])
            i += 1
        }
        return out
    }

    private static func cleanInlineSyntaxToPlain(_ raw: String) -> String {
        parseInlineSpans(raw).map(\.plainText).joined().trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func findClosingChar(_ target: Character, in chars: [Character], from start: Int) -> Int? {
        var j = start
        while j < chars.count {
            if chars[j] == target {
                return j
            }
            j += 1
        }
        return nil
    }

    private static func findClosingDoubleChar(_ target: Character, in chars: [Character], from start: Int) -> Int? {
        var j = start
        while j + 1 < chars.count {
            if chars[j] == target && chars[j + 1] == target {
                return j
            }
            j += 1
        }
        return nil
    }
}
