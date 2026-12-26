import Foundation

// MARK: - Privacy 2.0 Constants & Theme IDs (100% C# Wire Parity)

public enum PrivacyBackgroundConstants {
    public static let maxFileSizeBytes: Int64 = 20 * 1024 * 1024
    public static let fitModeCover = "cover"
    public static let fitModeContain = "contain"
    public static let defaultFitMode = fitModeCover
    public static let metadataFileName = "privacy-background-meta.json"
    public static let backdropConfigFileName = "privacy-backdrop-config.json"
    public static let dataFilePrefix = "privacy-background"

    public static let defaultCountdownMinutes = 25
    public static let minCountdownMinutes = 1
    public static let maxCountdownMinutes = 1440
    public static let maxTitleLength = 120
    public static let maxSubtitleLength = 200
    public static let maxSubModeLength = 32

    public static let errorUnsupportedHost = "UNSUPPORTED_HOST"
    public static let errorLinuxUnsupported = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED"
    public static let errorFileTooLarge = "FILE_TOO_LARGE"
    public static let errorInvalidFormat = "INVALID_IMAGE_FORMAT"
    public static let errorInvalidFitMode = "INVALID_FIT_MODE"
    public static let errorNoBackground = "NO_BACKGROUND"
    public static let errorInvalidBackdropMode = "INVALID_BACKDROP_MODE"
    public static let errorInvalidThemeId = "INVALID_PRIVACY_THEME"
    public static let errorInvalidSubMode = "INVALID_PRIVACY_SUBMODE"
    public static let errorInvalidCountdown = "INVALID_COUNTDOWN_MINUTES"
}

public enum PrivacyThemeIds {
    public static let clockBadge = "clock_badge"
    public static let systemUpdate = "system_update"
    public static let geekTerminal = "geek_terminal"
    public static let pomodoroBoard = "pomodoro_board"

    public static let all: [String] = [
        clockBadge,
        systemUpdate,
        geekTerminal,
        pomodoroBoard,
    ]

    public static let geekSubModeBuildLog = "build_log"
    public static let geekSubModeMatrixRain = "matrix_rain"

    public static let systemUpdateSubModeAuto = "auto"
    public static let systemUpdateSubModeWindows = "windows"
    public static let systemUpdateSubModeMacOS = "macos"

    public static let clockSubMode24H = "24h"
    public static let clockSubMode12H = "12h"

    public static let pomodoroSubModeFocus = "focus"
    public static let pomodoroSubModeAway = "away"
    public static let pomodoroSubModeMeeting = "meeting"

    public static func tryNormalizeThemeId(_ raw: String?) -> String? {
        guard let raw else { return clockBadge }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { return clockBadge }
        let lower = trimmed.lowercased()
        for known in all where lower == known {
            return known
        }
        return nil
    }

    public static func normalizeThemeIdOrDefault(_ raw: String?) -> String {
        tryNormalizeThemeId(raw) ?? clockBadge
    }

    public static func tryNormalizeSubMode(themeId: String, raw: String?) -> (valid: Bool, normalized: String?) {
        guard let raw else { return (true, nil) }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { return (true, nil) }
        if trimmed.count > PrivacyBackgroundConstants.maxSubModeLength {
            return (false, nil)
        }
        if trimmed.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) {
            return (false, nil)
        }

        let lower = trimmed.lowercased()
        switch normalizeThemeIdOrDefault(themeId) {
        case geekTerminal:
            if lower == geekSubModeBuildLog || lower == geekSubModeMatrixRain {
                return (true, lower)
            }
            return (false, nil)

        case systemUpdate:
            if lower == systemUpdateSubModeAuto || lower == systemUpdateSubModeWindows || lower == systemUpdateSubModeMacOS {
                return (true, lower)
            }
            return (false, nil)

        case clockBadge:
            if lower == clockSubMode24H || lower == clockSubMode12H {
                return (true, lower)
            }
            return (false, nil)

        case pomodoroBoard:
            if lower == pomodoroSubModeFocus || lower == pomodoroSubModeAway || lower == pomodoroSubModeMeeting {
                return (true, lower)
            }
            return (true, trimmed)

        default:
            return (false, nil)
        }
    }

    public static func normalizeSubModeOrDefault(themeId: String, raw: String?) -> String? {
        let res = tryNormalizeSubMode(themeId: themeId, raw: raw)
        return res.valid ? res.normalized : nil
    }

    public static func displayName(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return "极简时钟铭牌"
        case systemUpdate: return "系统更新伪装"
        case geekTerminal: return "极客终端 / 数字雨"
        case pomodoroBoard: return "专注番茄看板"
        default: return "极简时钟铭牌"
        }
    }

    public static func shortDisplayName(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return "时钟铭牌"
        case systemUpdate: return "系统更新"
        case geekTerminal: return "极客终端"
        case pomodoroBoard: return "番茄专注"
        default: return "时钟铭牌"
        }
    }

    public static func subtitleHint(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return "1 Hz 大时钟与离开提示牌"
        case systemUpdate: return "柔和 macOS / Windows 更新动画"
        case geekTerminal: return "10 FPS 轻量编译日志 / 数字雨"
        case pomodoroBoard: return "1 Hz 圆环倒计时与状态标签"
        default: return ""
        }
    }

    public static func systemImage(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return "clock.fill"
        case systemUpdate: return "gear.badge"
        case geekTerminal: return "terminal.fill"
        case pomodoroBoard: return "timer"
        default: return "eye.slash.fill"
        }
    }

    public static func subModeChoices(for themeId: String) -> [(id: String, label: String)] {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge:
            return [(clockSubMode24H, "24 小时制"), (clockSubMode12H, "12 小时制")]
        case systemUpdate:
            return [(systemUpdateSubModeAuto, "自动匹配系统"), (systemUpdateSubModeMacOS, "macOS 风格"), (systemUpdateSubModeWindows, "Windows 风格")]
        case geekTerminal:
            return [(geekSubModeBuildLog, "编译 / 训练日志"), (geekSubModeMatrixRain, "低亮数字雨")]
        case pomodoroBoard:
            return [(pomodoroSubModeFocus, "专注中"), (pomodoroSubModeAway, "外出中"), (pomodoroSubModeMeeting, "会议中")]
        default:
            return []
        }
    }

    public static func defaultSubMode(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return clockSubMode24H
        case systemUpdate: return systemUpdateSubModeAuto
        case geekTerminal: return geekSubModeBuildLog
        case pomodoroBoard: return pomodoroSubModeFocus
        default: return clockSubMode24H
        }
    }

    public static func defaultTitle(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return "远程计算运行中"
        case systemUpdate: return "正在安装系统更新…"
        case geekTerminal: return "remotedesk-worker — build & train"
        case pomodoroBoard: return "专注番茄倒计时"
        default: return "远程计算运行中"
        }
    }

    public static func defaultSubtitle(for themeId: String) -> String {
        switch normalizeThemeIdOrDefault(themeId) {
        case clockBadge: return "离开座位中，请勿断电或操作本机"
        case systemUpdate: return "请保持电源连接，这可能需要几分钟时间"
        case geekTerminal: return "Metal / CUDA Pipeline Active"
        case pomodoroBoard: return "正在远程处理任务，请稍候"
        default: return "请勿操作本机"
        }
    }

    public static func pomodoroStatusLabel(for subMode: String?) -> String {
        guard let raw = subMode?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else {
            return "专注中"
        }
        switch raw.lowercased() {
        case pomodoroSubModeFocus: return "专注中"
        case pomodoroSubModeAway: return "外出中"
        case pomodoroSubModeMeeting: return "会议中"
        default: return raw
        }
    }
}

// MARK: - PrivacyBackdropMode (C# PrivacyBackdropModeJsonConverter Parity)

public enum PrivacyBackdropMode: String, Codable, CaseIterable, Equatable, Hashable, Sendable {
    case solidBlack = "SolidBlack"
    case customMedia = "CustomMedia"
    case builtInTheme = "BuiltInTheme"

    public var displayName: String {
        switch self {
        case .solidBlack: return "默认纯黑"
        case .customMedia: return "自定义图 / GIF"
        case .builtInTheme: return "动态伪装皮肤"
        }
    }

    public var intValue: Int {
        switch self {
        case .solidBlack: return 0
        case .customMedia: return 1
        case .builtInTheme: return 2
        }
    }

    public static func parse(_ raw: String?) -> PrivacyBackdropMode? {
        guard let raw else { return nil }
        let normalized = raw
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "_", with: "")
            .replacingOccurrences(of: "-", with: "")
            .lowercased()
        switch normalized {
        case "solidblack": return .solidBlack
        case "custommedia": return .customMedia
        case "builtintheme": return .builtInTheme
        default: return nil
        }
    }

    public static func fromInt(_ value: Int) -> PrivacyBackdropMode? {
        switch value {
        case 0: return .solidBlack
        case 1: return .customMedia
        case 2: return .builtInTheme
        default: return nil
        }
    }

    public init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if let intVal = try? container.decode(Int.self) {
            if let parsed = Self.fromInt(intVal) {
                self = parsed
                return
            }
            throw DecodingError.dataCorruptedError(
                in: container,
                debugDescription: "无效的防窥遮罩模式数值：\(intVal)"
            )
        }
        if let rawStr = try? container.decode(String.self) {
            if let parsed = Self.parse(rawStr) {
                self = parsed
                return
            }
            throw DecodingError.dataCorruptedError(
                in: container,
                debugDescription: "无效的防窥遮罩模式（仅支持 SolidBlack、CustomMedia、BuiltInTheme）：\(rawStr)"
            )
        }
        throw DecodingError.dataCorruptedError(
            in: container,
            debugDescription: "无效的防窥遮罩模式类型。"
        )
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        try container.encode(rawValue)
    }
}

// MARK: - PrivacyBackdropConfig

public struct PrivacyBackdropConfig: Codable, Equatable, Sendable {
    public var mode: PrivacyBackdropMode
    public var themeId: String
    public var title: String?
    public var subtitle: String?
    public var countdownMinutes: Int
    public var countdownStartedAtUtc: Int64?
    public var subMode: String?
    public var autoLockOnForceDismiss: Bool
    public var intrusionAlertEnabled: Bool
    public var updatedUtc: Int64

    public init(
        mode: PrivacyBackdropMode = .solidBlack,
        themeId: String = PrivacyThemeIds.clockBadge,
        title: String? = nil,
        subtitle: String? = nil,
        countdownMinutes: Int = PrivacyBackgroundConstants.defaultCountdownMinutes,
        countdownStartedAtUtc: Int64? = nil,
        subMode: String? = nil,
        autoLockOnForceDismiss: Bool = false,
        intrusionAlertEnabled: Bool = true,
        updatedUtc: Int64 = 0
    ) {
        self.mode = mode
        self.themeId = themeId
        self.title = title
        self.subtitle = subtitle
        self.countdownMinutes = countdownMinutes
        self.countdownStartedAtUtc = countdownStartedAtUtc
        self.subMode = subMode
        self.autoLockOnForceDismiss = autoLockOnForceDismiss
        self.intrusionAlertEnabled = intrusionAlertEnabled
        self.updatedUtc = updatedUtc
    }

    enum CodingKeys: String, CodingKey {
        case mode
        case themeId
        case title
        case subtitle
        case countdownMinutes
        case countdownStartedAtUtc
        case subMode
        case autoLockOnForceDismiss
        case intrusionAlertEnabled
        case updatedUtc
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.mode = try c.decodeIfPresent(PrivacyBackdropMode.self, forKey: .mode) ?? .solidBlack
        self.themeId = try c.decodeIfPresent(String.self, forKey: .themeId) ?? PrivacyThemeIds.clockBadge
        self.title = try c.decodeIfPresent(String.self, forKey: .title)
        self.subtitle = try c.decodeIfPresent(String.self, forKey: .subtitle)
        self.countdownMinutes = try c.decodeIfPresent(Int.self, forKey: .countdownMinutes) ?? PrivacyBackgroundConstants.defaultCountdownMinutes
        self.countdownStartedAtUtc = try c.decodeIfPresent(Int64.self, forKey: .countdownStartedAtUtc)
        self.subMode = try c.decodeIfPresent(String.self, forKey: .subMode)
        self.autoLockOnForceDismiss = try c.decodeIfPresent(Bool.self, forKey: .autoLockOnForceDismiss) ?? false
        self.intrusionAlertEnabled = try c.decodeIfPresent(Bool.self, forKey: .intrusionAlertEnabled) ?? true
        self.updatedUtc = try c.decodeIfPresent(Int64.self, forKey: .updatedUtc) ?? 0
    }

    public static func sanitizeText(_ value: String?, maxLength: Int) -> String? {
        guard let value else { return nil }
        let trimmedInput = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedInput.isEmpty, maxLength > 0 else { return nil }

        var output = String()
        output.reserveCapacity(min(trimmedInput.count, maxLength))
        var prevSpace = false
        for ch in trimmedInput {
            if output.count >= maxLength { break }
            let isControl = ch.unicodeScalars.allSatisfy { CharacterSet.controlCharacters.contains($0) }
            if isControl {
                if (ch == "\r" || ch == "\n" || ch == "\t") && !output.isEmpty && !prevSpace {
                    output.append(" ")
                    prevSpace = true
                }
                continue
            }
            output.append(ch)
            prevSpace = (ch == " ")
        }

        let finalStr = output.trimmingCharacters(in: .whitespacesAndNewlines)
        return finalStr.isEmpty ? nil : finalStr
    }

    public func normalized() -> PrivacyBackdropConfig {
        let normThemeId = PrivacyThemeIds.normalizeThemeIdOrDefault(themeId)
        let rawMinutes = countdownMinutes <= 0 ? PrivacyBackgroundConstants.defaultCountdownMinutes : countdownMinutes
        let clampedMinutes = min(
            max(rawMinutes, PrivacyBackgroundConstants.minCountdownMinutes),
            PrivacyBackgroundConstants.maxCountdownMinutes
        )
        let started: Int64? = (countdownStartedAtUtc ?? 0) > 0 ? countdownStartedAtUtc : nil
        return PrivacyBackdropConfig(
            mode: mode,
            themeId: normThemeId,
            title: Self.sanitizeText(title, maxLength: PrivacyBackgroundConstants.maxTitleLength),
            subtitle: Self.sanitizeText(subtitle, maxLength: PrivacyBackgroundConstants.maxSubtitleLength),
            countdownMinutes: clampedMinutes,
            countdownStartedAtUtc: started,
            subMode: PrivacyThemeIds.normalizeSubModeOrDefault(themeId: normThemeId, raw: subMode),
            autoLockOnForceDismiss: autoLockOnForceDismiss,
            intrusionAlertEnabled: intrusionAlertEnabled,
            updatedUtc: updatedUtc
        )
    }
}

// MARK: - SSE Event & Intrusion DTOs (Exact C# AgentProtocol.cs Parity)

public enum AgentEventTypes {
    public static let physicalInputDetected = "physical_input_detected"
    public static let privacyForceDismissed = "privacy_force_dismissed"
}

public enum PrivacyIntrusionInputKinds {
    public static let mouse = "mouse"
    public static let keyboard = "keyboard"
    public static let hotkey = "hotkey"

    public static func displayName(for kind: String) -> String {
        switch kind.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
        case mouse: return "鼠标"
        case keyboard: return "键盘"
        case hotkey: return "紧急快捷键"
        default: return "外设"
        }
    }
}

public struct PrivacyIntrusionEventDto: Codable, Equatable, Sendable {
    public var eventType: String
    public var inputKind: String
    public var autoLocked: Bool
    public var occurredAtUtc: Int64
    public var privacyEnabled: Bool?
    public var message: String?

    public init(
        eventType: String,
        inputKind: String,
        autoLocked: Bool = false,
        occurredAtUtc: Int64 = Int64(Date().timeIntervalSince1970),
        privacyEnabled: Bool? = nil,
        message: String? = nil
    ) {
        self.eventType = eventType
        self.inputKind = inputKind
        self.autoLocked = autoLocked
        self.occurredAtUtc = occurredAtUtc
        self.privacyEnabled = privacyEnabled
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case eventType, inputKind, autoLocked, occurredAtUtc, privacyEnabled, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.eventType = try c.decodeIfPresent(String.self, forKey: .eventType) ?? ""
        self.inputKind = try c.decodeIfPresent(String.self, forKey: .inputKind) ?? ""
        self.autoLocked = try c.decodeIfPresent(Bool.self, forKey: .autoLocked) ?? false
        self.occurredAtUtc = try c.decodeIfPresent(Int64.self, forKey: .occurredAtUtc) ?? 0
        self.privacyEnabled = try c.decodeIfPresent(Bool.self, forKey: .privacyEnabled)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct AgentEventEnvelopeDto: Codable, Equatable, Sendable {
    public var sequence: Int64
    public var eventType: String
    public var occurredAtUtc: Int64
    public var deviceKey: String?
    public var intrusion: PrivacyIntrusionEventDto?
    public var payloadJson: String?

    public init(
        sequence: Int64,
        eventType: String,
        occurredAtUtc: Int64,
        deviceKey: String? = nil,
        intrusion: PrivacyIntrusionEventDto? = nil,
        payloadJson: String? = nil
    ) {
        self.sequence = sequence
        self.eventType = eventType
        self.occurredAtUtc = occurredAtUtc
        self.deviceKey = deviceKey
        self.intrusion = intrusion
        self.payloadJson = payloadJson
    }

    enum CodingKeys: String, CodingKey {
        case sequence, eventType, occurredAtUtc, deviceKey, intrusion, payloadJson
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.sequence = try c.decodeIfPresent(Int64.self, forKey: .sequence) ?? 0
        self.eventType = try c.decodeIfPresent(String.self, forKey: .eventType) ?? ""
        self.occurredAtUtc = try c.decodeIfPresent(Int64.self, forKey: .occurredAtUtc) ?? 0
        self.deviceKey = try c.decodeIfPresent(String.self, forKey: .deviceKey)
        self.intrusion = try c.decodeIfPresent(PrivacyIntrusionEventDto.self, forKey: .intrusion)
        self.payloadJson = try c.decodeIfPresent(String.self, forKey: .payloadJson)
    }
}

// MARK: - Privacy Theme & Security HTTP DTOs

public struct PrivacyThemeConfigDto: Codable, Equatable, Sendable {
    public var supported: Bool
    public var mode: PrivacyBackdropMode
    public var themeId: String
    public var title: String?
    public var subtitle: String?
    public var countdownMinutes: Int
    public var countdownStartedAtUtc: Int64?
    public var subMode: String?
    public var hasCustomMedia: Bool
    public var updatedUtc: Int64
    public var error: String?
    public var message: String?

    public init(
        supported: Bool,
        mode: PrivacyBackdropMode = .solidBlack,
        themeId: String = PrivacyThemeIds.clockBadge,
        title: String? = nil,
        subtitle: String? = nil,
        countdownMinutes: Int = PrivacyBackgroundConstants.defaultCountdownMinutes,
        countdownStartedAtUtc: Int64? = nil,
        subMode: String? = nil,
        hasCustomMedia: Bool = false,
        updatedUtc: Int64 = 0,
        error: String? = nil,
        message: String? = nil
    ) {
        self.supported = supported
        self.mode = mode
        self.themeId = themeId
        self.title = title
        self.subtitle = subtitle
        self.countdownMinutes = countdownMinutes
        self.countdownStartedAtUtc = countdownStartedAtUtc
        self.subMode = subMode
        self.hasCustomMedia = hasCustomMedia
        self.updatedUtc = updatedUtc
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case supported, mode, themeId, title, subtitle, countdownMinutes
        case countdownStartedAtUtc, subMode, hasCustomMedia, updatedUtc, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.supported = try c.decodeIfPresent(Bool.self, forKey: .supported) ?? false
        self.mode = try c.decodeIfPresent(PrivacyBackdropMode.self, forKey: .mode) ?? .solidBlack
        self.themeId = try c.decodeIfPresent(String.self, forKey: .themeId) ?? PrivacyThemeIds.clockBadge
        self.title = try c.decodeIfPresent(String.self, forKey: .title)
        self.subtitle = try c.decodeIfPresent(String.self, forKey: .subtitle)
        self.countdownMinutes = try c.decodeIfPresent(Int.self, forKey: .countdownMinutes) ?? PrivacyBackgroundConstants.defaultCountdownMinutes
        self.countdownStartedAtUtc = try c.decodeIfPresent(Int64.self, forKey: .countdownStartedAtUtc)
        self.subMode = try c.decodeIfPresent(String.self, forKey: .subMode)
        self.hasCustomMedia = try c.decodeIfPresent(Bool.self, forKey: .hasCustomMedia) ?? false
        self.updatedUtc = try c.decodeIfPresent(Int64.self, forKey: .updatedUtc) ?? 0
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }

    public func toBackdropConfig(
        autoLockOnForceDismiss: Bool = false,
        intrusionAlertEnabled: Bool = true
    ) -> PrivacyBackdropConfig {
        PrivacyBackdropConfig(
            mode: mode,
            themeId: themeId,
            title: title,
            subtitle: subtitle,
            countdownMinutes: countdownMinutes,
            countdownStartedAtUtc: countdownStartedAtUtc,
            subMode: subMode,
            autoLockOnForceDismiss: autoLockOnForceDismiss,
            intrusionAlertEnabled: intrusionAlertEnabled,
            updatedUtc: updatedUtc
        ).normalized()
    }
}

public struct PrivacyThemeUpdateRequestDto: Codable, Equatable, Sendable {
    public var mode: PrivacyBackdropMode?
    public var themeId: String?
    public var title: String?
    public var subtitle: String?
    public var countdownMinutes: Int?
    public var countdownStartedAtUtc: Int64?
    public var subMode: String?
    public var resetCountdown: Bool

    public init(
        mode: PrivacyBackdropMode? = nil,
        themeId: String? = nil,
        title: String? = nil,
        subtitle: String? = nil,
        countdownMinutes: Int? = nil,
        countdownStartedAtUtc: Int64? = nil,
        subMode: String? = nil,
        resetCountdown: Bool = false
    ) {
        self.mode = mode
        self.themeId = themeId
        self.title = title
        self.subtitle = subtitle
        self.countdownMinutes = countdownMinutes
        self.countdownStartedAtUtc = countdownStartedAtUtc
        self.subMode = subMode
        self.resetCountdown = resetCountdown
    }

    enum CodingKeys: String, CodingKey {
        case mode, themeId, title, subtitle, countdownMinutes
        case countdownStartedAtUtc, subMode, resetCountdown
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.mode = try c.decodeIfPresent(PrivacyBackdropMode.self, forKey: .mode)
        self.themeId = try c.decodeIfPresent(String.self, forKey: .themeId)
        self.title = try c.decodeIfPresent(String.self, forKey: .title)
        self.subtitle = try c.decodeIfPresent(String.self, forKey: .subtitle)
        self.countdownMinutes = try c.decodeIfPresent(Int.self, forKey: .countdownMinutes)
        self.countdownStartedAtUtc = try c.decodeIfPresent(Int64.self, forKey: .countdownStartedAtUtc)
        self.subMode = try c.decodeIfPresent(String.self, forKey: .subMode)
        self.resetCountdown = try c.decodeIfPresent(Bool.self, forKey: .resetCountdown) ?? false
    }
}

public struct PrivacyThemeResultDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var theme: PrivacyThemeConfigDto?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        theme: PrivacyThemeConfigDto? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.theme = theme
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, theme, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.theme = try c.decodeIfPresent(PrivacyThemeConfigDto.self, forKey: .theme)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct PrivacySecuritySettingsDto: Codable, Equatable, Sendable {
    public var supported: Bool
    public var autoLockOnForceDismiss: Bool
    public var intrusionAlertEnabled: Bool
    public var updatedUtc: Int64
    public var error: String?
    public var message: String?

    public init(
        supported: Bool,
        autoLockOnForceDismiss: Bool = false,
        intrusionAlertEnabled: Bool = true,
        updatedUtc: Int64 = 0,
        error: String? = nil,
        message: String? = nil
    ) {
        self.supported = supported
        self.autoLockOnForceDismiss = autoLockOnForceDismiss
        self.intrusionAlertEnabled = intrusionAlertEnabled
        self.updatedUtc = updatedUtc
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case supported, autoLockOnForceDismiss, intrusionAlertEnabled, updatedUtc, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.supported = try c.decodeIfPresent(Bool.self, forKey: .supported) ?? false
        self.autoLockOnForceDismiss = try c.decodeIfPresent(Bool.self, forKey: .autoLockOnForceDismiss) ?? false
        self.intrusionAlertEnabled = try c.decodeIfPresent(Bool.self, forKey: .intrusionAlertEnabled) ?? true
        self.updatedUtc = try c.decodeIfPresent(Int64.self, forKey: .updatedUtc) ?? 0
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

public struct PrivacySecurityUpdateRequestDto: Codable, Equatable, Sendable {
    public var autoLockOnForceDismiss: Bool?
    public var intrusionAlertEnabled: Bool?

    public init(
        autoLockOnForceDismiss: Bool? = nil,
        intrusionAlertEnabled: Bool? = nil
    ) {
        self.autoLockOnForceDismiss = autoLockOnForceDismiss
        self.intrusionAlertEnabled = intrusionAlertEnabled
    }
}

public struct PrivacySecurityResultDto: Codable, Equatable, Sendable {
    public var ok: Bool
    public var settings: PrivacySecuritySettingsDto?
    public var error: String?
    public var message: String?

    public init(
        ok: Bool,
        settings: PrivacySecuritySettingsDto? = nil,
        error: String? = nil,
        message: String? = nil
    ) {
        self.ok = ok
        self.settings = settings
        self.error = error
        self.message = message
    }

    enum CodingKeys: String, CodingKey {
        case ok, settings, error, message
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.ok = try c.decodeIfPresent(Bool.self, forKey: .ok) ?? false
        self.settings = try c.decodeIfPresent(PrivacySecuritySettingsDto.self, forKey: .settings)
        self.error = try c.decodeIfPresent(String.self, forKey: .error)
        self.message = try c.decodeIfPresent(String.self, forKey: .message)
    }
}

// MARK: - Pure SSE Frame Parser for `/agent/v1/events`

public enum AgentSseFrame: Equatable, Sendable {
    case event(AgentEventEnvelopeDto)
    case heartbeat(String)
    case comment(String)
}

/// Stateful line-by-line Server-Sent Events parser matching C# `AgentPeerClient.SubscribeEventsAsync`.
/// Call `feedLine(_:)` for every line (including empty lines separating SSE events).
public struct AgentSseEventParser: Sendable {
    private var dataLines: [String] = []

    public init() {}

    public mutating func reset() {
        dataLines.removeAll(keepingCapacity: true)
    }

    public mutating func feedLine(_ rawLine: String) -> AgentSseFrame? {
        let line: String
        if rawLine.hasSuffix("\r") {
            line = String(rawLine.dropLast())
        } else {
            line = rawLine
        }

        if line.isEmpty {
            return dispatchPendingData()
        }

        if line.first == ":" {
            let comment = String(line.dropFirst()).trimmingCharacters(in: .whitespaces)
            if comment.lowercased().hasPrefix("heartbeat") {
                return .heartbeat(comment)
            }
            return .comment(comment)
        }

        if line.count >= 5 && line.prefix(5).lowercased() == "data:" {
            let afterColon = line.index(line.startIndex, offsetBy: 5)
            let valueStart: String.Index
            if afterColon < line.endIndex && line[afterColon] == " " {
                valueStart = line.index(after: afterColon)
            } else {
                valueStart = afterColon
            }
            dataLines.append(String(line[valueStart...]))
        }

        return nil
    }

    public mutating func flush() -> AgentSseFrame? {
        dispatchPendingData()
    }

    private mutating func dispatchPendingData() -> AgentSseFrame? {
        guard !dataLines.isEmpty else { return nil }
        let payload = dataLines.joined(separator: "\n")
        dataLines.removeAll(keepingCapacity: true)
        guard let data = payload.data(using: .utf8),
              let envelope = try? JSONDecoder().decode(AgentEventEnvelopeDto.self, from: data) else {
            return nil
        }
        return .event(envelope)
    }
}
