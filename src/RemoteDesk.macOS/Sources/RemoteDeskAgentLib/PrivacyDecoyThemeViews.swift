import Foundation
import SwiftUI
import RemoteDeskCore

/// Pure SwiftUI native dynamic decoy backdrop rendered on macOS host physical displays
/// inside `NSWindow` (`sharingType = .none`, `ignoresMouseEvents = true`, non-activating).
/// Zero WebView dependencies and ultra-low CPU/GPU footprint (1 Hz – 10 Hz) so Sunshine encoding is unaffected.
public struct PrivacyDecoyCurtainView: View {
    public let config: PrivacyBackdropConfig

    public init(config: PrivacyBackdropConfig) {
        self.config = config.normalized()
    }

    public var body: some View {
        Group {
            switch PrivacyThemeIds.normalizeThemeIdOrDefault(config.themeId) {
            case PrivacyThemeIds.systemUpdate:
                SystemUpdateDecoyView(config: config)
            case PrivacyThemeIds.geekTerminal:
                GeekTerminalDecoyView(config: config)
            case PrivacyThemeIds.pomodoroBoard:
                PomodoroBoardDecoyView(config: config)
            default:
                ClockBadgeDecoyView(config: config)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .ignoresSafeArea()
    }
}

// MARK: - 1. Minimalist Clock & Electronic Badge (1 Hz)

private struct ClockBadgeDecoyView: View {
    let config: PrivacyBackdropConfig

    private var is12Hour: Bool {
        config.subMode?.lowercased() == PrivacyThemeIds.clockSubMode12H
    }

    private var resolvedTitle: String {
        config.title ?? PrivacyThemeIds.defaultTitle(for: PrivacyThemeIds.clockBadge)
    }

    private var resolvedSubtitle: String {
        config.subtitle ?? PrivacyThemeIds.defaultSubtitle(for: PrivacyThemeIds.clockBadge)
    }

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1.0)) { context in
            let now = context.date
            ZStack {
                LinearGradient(
                    colors: [
                        Color(red: 0.04, green: 0.05, blue: 0.08),
                        Color(red: 0.06, green: 0.08, blue: 0.13),
                        Color(red: 0.03, green: 0.04, blue: 0.07),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )

                VStack(spacing: 24) {
                    HStack(spacing: 10) {
                        Circle()
                            .fill(Color(red: 0.20, green: 0.84, blue: 0.45))
                            .frame(width: 9, height: 9)
                        Text(resolvedTitle)
                            .font(.system(size: 20, weight: .semibold))
                            .foregroundStyle(Color.white.opacity(0.92))
                    }
                    .padding(.horizontal, 22)
                    .padding(.vertical, 10)
                    .background(
                        Capsule(style: .continuous)
                            .fill(Color.white.opacity(0.08))
                    )
                    .overlay(
                        Capsule(style: .continuous)
                            .strokeBorder(Color.white.opacity(0.14), lineWidth: 1)
                    )

                    Text(Self.formatClock(now, is12Hour: is12Hour))
                        .font(.system(size: 124, weight: .thin, design: .rounded))
                        .monospacedDigit()
                        .foregroundStyle(Color.white.opacity(0.96))
                        .minimumScaleFactor(0.35)
                        .lineLimit(1)

                    Text(Self.formatDate(now))
                        .font(.system(size: 22, weight: .regular))
                        .foregroundStyle(Color.white.opacity(0.62))

                    if !resolvedSubtitle.isEmpty {
                        Text(resolvedSubtitle)
                            .font(.system(size: 17, weight: .medium))
                            .foregroundStyle(Color.white.opacity(0.72))
                            .multilineTextAlignment(.center)
                            .padding(.top, 8)
                            .frame(maxWidth: 640)
                    }
                }
                .padding(48)
            }
        }
    }

    private static func formatClock(_ date: Date, is12Hour: Bool) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = is12Hour ? "hh:mm:ss a" : "HH:mm:ss"
        return formatter.string(from: date)
    }

    private static func formatDate(_ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "zh_CN")
        formatter.dateFormat = "yyyy年M月d日 EEEE"
        return formatter.string(from: date)
    }
}

// MARK: - 2. Soft System Update Decoy (4 FPS)

private struct SystemUpdateDecoyView: View {
    let config: PrivacyBackdropConfig
    @State private var startedAt = Date()

    private var isWindowsStyle: Bool {
        config.subMode?.lowercased() == PrivacyThemeIds.systemUpdateSubModeWindows
    }

    private var resolvedTitle: String {
        if let custom = config.title { return custom }
        return isWindowsStyle ? "正在处理更新" : "正在安装 macOS 系统更新…"
    }

    private var resolvedSubtitle: String {
        if let custom = config.subtitle { return custom }
        return isWindowsStyle
            ? "请不要关闭计算机，这需要一些时间。"
            : "你的电脑可能会重新启动数次，请保持电源连接。"
    }

    var body: some View {
        TimelineView(.periodic(from: .now, by: 0.25)) { context in
            let elapsed = max(0, context.date.timeIntervalSince(startedAt))
            let slowPercent = Self.computeProgressPercent(elapsed: elapsed)

            if isWindowsStyle {
                windowsUpdateBody(elapsed: elapsed, percent: slowPercent)
            } else {
                macOSUpdateBody(elapsed: elapsed, percent: slowPercent)
            }
        }
    }

    @ViewBuilder
    private func macOSUpdateBody(elapsed: TimeInterval, percent: Int) -> some View {
        ZStack {
            Color.black

            VStack(spacing: 30) {
                Image(systemName: "laptopcomputer")
                    .font(.system(size: 72, weight: .ultraLight))
                    .foregroundStyle(Color.white.opacity(0.90))

                ZStack(alignment: .leading) {
                    Capsule(style: .continuous)
                        .fill(Color.white.opacity(0.18))
                        .frame(width: 300, height: 6)

                    Capsule(style: .continuous)
                        .fill(Color.white.opacity(0.92))
                        .frame(width: max(22, 300 * CGFloat(percent) / 100.0), height: 6)
                }

                VStack(spacing: 10) {
                    Text(resolvedTitle)
                        .font(.system(size: 19, weight: .medium))
                        .foregroundStyle(Color.white.opacity(0.92))
                    Text("\(resolvedSubtitle)（已完成 \(percent)%）")
                        .font(.system(size: 14))
                        .foregroundStyle(Color.white.opacity(0.56))
                        .monospacedDigit()
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: 520)
                }
            }
            .padding(48)
        }
    }

    @ViewBuilder
    private func windowsUpdateBody(elapsed: TimeInterval, percent: Int) -> some View {
        ZStack {
            Color(red: 0.0, green: 0.25, blue: 0.48)

            VStack(spacing: 24) {
                Canvas { ctx, size in
                    let center = CGPoint(x: size.width / 2, y: size.height / 2)
                    let radius = min(size.width, size.height) * 0.38
                    let baseAngle = elapsed * 2.4
                    for idx in 0..<6 {
                        let phase = baseAngle - Double(idx) * 0.42
                        let x = center.x + CGFloat(cos(phase)) * radius
                        let y = center.y + CGFloat(sin(phase)) * radius
                        let dotSize: CGFloat = 6.5 - CGFloat(idx) * 0.5
                        let rect = CGRect(x: x - dotSize / 2, y: y - dotSize / 2, width: dotSize, height: dotSize)
                        let opacity = max(0.2, 1.0 - Double(idx) * 0.14)
                        ctx.fill(Path(ellipseIn: rect), with: .color(.white.opacity(opacity)))
                    }
                }
                .frame(width: 56, height: 56)

                Text("\(resolvedTitle)  已完成 \(percent)%")
                    .font(.system(size: 24, weight: .light))
                    .foregroundStyle(Color.white)
                    .monospacedDigit()

                Text(resolvedSubtitle)
                    .font(.system(size: 16, weight: .regular))
                    .foregroundStyle(Color.white.opacity(0.84))
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 540)
            }
            .padding(48)
        }
    }

    private static func computeProgressPercent(elapsed: TimeInterval) -> Int {
        // Gentle asymptotic curve from 12% up to 96%, cycling softly over ~35 minutes
        let cycle = elapsed.truncatingRemainder(dividingBy: 2100.0)
        let ratio = min(1.0, cycle / 1800.0)
        let eased = 1.0 - pow(1.0 - ratio, 1.8)
        return min(96, max(12, Int((12.0 + eased * 84.0).rounded())))
    }
}

// MARK: - 3. Geek Build Terminal & Low-Brightness Matrix Rain (10 FPS)

private struct GeekTerminalDecoyView: View {
    let config: PrivacyBackdropConfig
    @State private var startedAt = Date()

    private var isMatrixRain: Bool {
        config.subMode?.lowercased() == PrivacyThemeIds.geekSubModeMatrixRain
    }

    private var resolvedTitle: String {
        config.title ?? PrivacyThemeIds.defaultTitle(for: PrivacyThemeIds.geekTerminal)
    }

    private var resolvedSubtitle: String {
        config.subtitle ?? PrivacyThemeIds.defaultSubtitle(for: PrivacyThemeIds.geekTerminal)
    }

    var body: some View {
        TimelineView(.periodic(from: .now, by: 0.1)) { context in
            let elapsed = max(0, context.date.timeIntervalSince(startedAt))
            if isMatrixRain {
                matrixRainView(elapsed: elapsed)
            } else {
                buildLogTerminalView(elapsed: elapsed)
            }
        }
    }

    @ViewBuilder
    private func buildLogTerminalView(elapsed: TimeInterval) -> some View {
        let tick = Int(elapsed * 2.2)
        let visibleCount = 24
        let startIndex = max(0, tick - visibleCount + 8)
        let cursorVisible = Int(elapsed * 2.0) % 2 == 0

        ZStack(alignment: .topLeading) {
            Color(red: 0.04, green: 0.055, blue: 0.08)

            VStack(alignment: .leading, spacing: 0) {
                HStack(spacing: 8) {
                    Circle().fill(Color(red: 0.95, green: 0.36, blue: 0.33)).frame(width: 10, height: 10)
                    Circle().fill(Color(red: 0.98, green: 0.75, blue: 0.22)).frame(width: 10, height: 10)
                    Circle().fill(Color(red: 0.25, green: 0.80, blue: 0.38)).frame(width: 10, height: 10)
                    Text(resolvedTitle)
                        .font(.system(size: 13, weight: .semibold, design: .monospaced))
                        .foregroundStyle(Color.white.opacity(0.76))
                        .padding(.leading, 8)
                    Spacer()
                    Text(resolvedSubtitle)
                        .font(.system(size: 12, design: .monospaced))
                        .foregroundStyle(Color(red: 0.38, green: 0.84, blue: 0.60).opacity(0.85))
                }
                .padding(.horizontal, 20)
                .padding(.vertical, 12)
                .background(Color.white.opacity(0.05))

                VStack(alignment: .leading, spacing: 6) {
                    ForEach(startIndex..<(startIndex + visibleCount), id: \.self) { idx in
                        let entry = Self.logLine(for: idx)
                        Text(entry.text)
                            .font(.system(size: 13.5, weight: .regular, design: .monospaced))
                            .foregroundStyle(entry.color)
                            .lineLimit(1)
                    }

                    HStack(spacing: 4) {
                        Text("worker@compute:~/workspace $")
                            .font(.system(size: 13.5, weight: .semibold, design: .monospaced))
                            .foregroundStyle(Color(red: 0.35, green: 0.86, blue: 0.56))
                        Rectangle()
                            .fill(Color(red: 0.35, green: 0.86, blue: 0.56).opacity(cursorVisible ? 0.9 : 0.1))
                            .frame(width: 9, height: 15)
                    }
                    .padding(.top, 6)
                }
                .padding(24)

                Spacer(minLength: 0)
            }
        }
    }

    @ViewBuilder
    private func matrixRainView(elapsed: TimeInterval) -> some View {
        ZStack {
            Color(red: 0.015, green: 0.03, blue: 0.02)

            Canvas { context, size in
                let colWidth: CGFloat = 24
                let rowHeight: CGFloat = 22
                let cols = max(1, Int(size.width / colWidth))
                let rows = max(1, Int(size.height / rowHeight)) + 4
                let glyphs = Self.matrixGlyphs

                for col in 0..<cols {
                    let seed = (col * 37 + 13) % 97
                    let speed = 5.5 + Double(seed % 7) * 1.15
                    let trailLen = 8 + (seed % 10)
                    let headRow = Int((elapsed * speed + Double(seed * 3)).truncatingRemainder(dividingBy: Double(rows + trailLen)))

                    for offset in 0..<trailLen {
                        let r = headRow - offset
                        guard r >= 0 && r < rows else { continue }
                        let glyphIdx = abs((col * 17 + r * 31 + Int(elapsed * 4.0)) % glyphs.count)
                        let ch = glyphs[glyphIdx]
                        let alpha = offset == 0 ? 0.78 : max(0.05, 0.52 * (1.0 - Double(offset) / Double(trailLen)))
                        let color = offset == 0
                            ? Color(red: 0.72, green: 0.98, blue: 0.80, opacity: alpha)
                            : Color(red: 0.14, green: 0.72, blue: 0.36, opacity: alpha)
                        let pt = CGPoint(x: CGFloat(col) * colWidth + colWidth * 0.5, y: CGFloat(r) * rowHeight + rowHeight * 0.5)
                        context.draw(
                            Text(ch).font(.system(size: 14, weight: offset == 0 ? .bold : .regular, design: .monospaced)).foregroundColor(color),
                            at: pt
                        )
                    }
                }
            }

            if config.title != nil || config.subtitle != nil {
                VStack(spacing: 6) {
                    Text(resolvedTitle)
                        .font(.system(size: 18, weight: .semibold, design: .monospaced))
                        .foregroundStyle(Color(red: 0.55, green: 0.95, blue: 0.68).opacity(0.88))
                    Text(resolvedSubtitle)
                        .font(.system(size: 13, design: .monospaced))
                        .foregroundStyle(Color.white.opacity(0.55))
                }
                .padding(.horizontal, 24)
                .padding(.vertical, 14)
                .background(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(Color.black.opacity(0.68))
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .strokeBorder(Color(red: 0.22, green: 0.78, blue: 0.44).opacity(0.32), lineWidth: 1)
                )
            }
        }
    }

    private static let matrixGlyphs: [String] = [
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
        "A", "B", "C", "D", "E", "F", "X", "Z", ":", "+", "-", "*", "=", "<", ">",
    ]

    private static let buildModules: [String] = [
        "MetalShaderKernel.metal",
        "VideoToolboxDecoder.mm",
        "AudioToolboxResampler.cpp",
        "H265NalUnitParser.cpp",
        "ReplayRingBuffer.cpp",
        "CryptoSessionCipher.swift",
        "TensorAttentionBlock.cu",
        "FlashKVCachePool.cc",
    ]

    private static func logLine(for index: Int) -> (text: String, color: Color) {
        let step = index + 1
        let mod = buildModules[index % buildModules.count]
        switch index % 5 {
        case 0:
            let pct = (step * 7) % 100
            return (
                String(format: "[%02d%%]", pct) + " Building CXX object core/CMakeFiles/\(mod) ...",
                Color.white.opacity(0.76)
            )
        case 1:
            let loss = max(0.012, 0.48 / Double(1 + (step % 40)))
            let tok = 1280 + (step * 37) % 640
            return (
                String(format: "[train] step=%05d  loss=%.4f  lr=1.50e-4  throughput=%d tok/s  gpu_mem=68%%", step, loss, tok),
                Color(red: 0.36, green: 0.85, blue: 0.56).opacity(0.90)
            )
        case 2:
            let ms = 12 + (step * 13) % 85
            return (
                "[ok]    Verified checksum & linked \(mod) (\(ms) ms)",
                Color(red: 0.45, green: 0.74, blue: 0.98).opacity(0.86)
            )
        case 3:
            let h1 = UInt32(truncatingIfNeeded: step &* 2654435761)
            let h2 = UInt32(truncatingIfNeeded: step &* 40503)
            return (
                "[cache] Reusing compiled IR artifact sha256:\(String(format: "%08x%08x", h1, h2))",
                Color.white.opacity(0.54)
            )
        default:
            let temp = 54 + (step % 9)
            return (
                "[stat]  Compute queue healthy · temp=\(temp)°C · zero frame drops · checkpoint synced",
                Color(red: 0.96, green: 0.78, blue: 0.36).opacity(0.82)
            )
        }
    }
}

// MARK: - 4. Focus Pomodoro / Countdown Board (1 Hz)

private struct PomodoroBoardDecoyView: View {
    let config: PrivacyBackdropConfig
    @State private var fallbackStart = Date()

    private var totalSeconds: Int {
        max(60, config.countdownMinutes * 60)
    }

    private var statusBadgeText: String {
        PrivacyThemeIds.pomodoroStatusLabel(for: config.subMode)
    }

    private var resolvedTitle: String {
        config.title ?? PrivacyThemeIds.defaultTitle(for: PrivacyThemeIds.pomodoroBoard)
    }

    private var resolvedSubtitle: String {
        config.subtitle ?? PrivacyThemeIds.defaultSubtitle(for: PrivacyThemeIds.pomodoroBoard)
    }

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1.0)) { context in
            let startDate: Date = {
                if let utc = config.countdownStartedAtUtc, utc > 0 {
                    return Date(timeIntervalSince1970: TimeInterval(utc))
                }
                return fallbackStart
            }()
            let elapsed = max(0, Int(context.date.timeIntervalSince(startDate)))
            let remaining = max(0, totalSeconds - elapsed)
            let progress = totalSeconds > 0 ? Double(remaining) / Double(totalSeconds) : 0.0

            ZStack {
                LinearGradient(
                    colors: [
                        Color(red: 0.06, green: 0.05, blue: 0.09),
                        Color(red: 0.09, green: 0.06, blue: 0.12),
                        Color(red: 0.04, green: 0.04, blue: 0.07),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )

                VStack(spacing: 28) {
                    Text(statusBadgeText)
                        .font(.system(size: 16, weight: .semibold))
                        .foregroundStyle(Color(red: 1.0, green: 0.62, blue: 0.35))
                        .padding(.horizontal, 18)
                        .padding(.vertical, 7)
                        .background(
                            Capsule(style: .continuous)
                                .fill(Color(red: 1.0, green: 0.45, blue: 0.25).opacity(0.16))
                        )
                        .overlay(
                            Capsule(style: .continuous)
                                .strokeBorder(Color(red: 1.0, green: 0.55, blue: 0.32).opacity(0.40), lineWidth: 1)
                        )

                    ZStack {
                        Circle()
                            .stroke(Color.white.opacity(0.10), lineWidth: 12)
                            .frame(width: 280, height: 280)

                        Circle()
                            .trim(from: 0, to: CGFloat(progress))
                            .stroke(
                                LinearGradient(
                                    colors: [
                                        Color(red: 1.0, green: 0.42, blue: 0.32),
                                        Color(red: 1.0, green: 0.68, blue: 0.28),
                                    ],
                                    startPoint: .topLeading,
                                    endPoint: .bottomTrailing
                                ),
                                style: StrokeStyle(lineWidth: 12, lineCap: .round)
                            )
                            .rotationEffect(.degrees(-90))
                            .frame(width: 280, height: 280)

                        VStack(spacing: 6) {
                            Text(Self.formatCountdown(remainingSeconds: remaining))
                                .font(.system(size: 62, weight: .light, design: .rounded))
                                .monospacedDigit()
                                .foregroundStyle(Color.white.opacity(0.96))
                            Text(remaining > 0 ? "剩余专注时间" : "本轮计时已完成")
                                .font(.system(size: 13.5, weight: .medium))
                                .foregroundStyle(Color.white.opacity(0.56))
                        }
                    }

                    VStack(spacing: 8) {
                        Text(resolvedTitle)
                            .font(.system(size: 22, weight: .semibold))
                            .foregroundStyle(Color.white.opacity(0.92))
                        if !resolvedSubtitle.isEmpty {
                            Text(resolvedSubtitle)
                                .font(.system(size: 15))
                                .foregroundStyle(Color.white.opacity(0.64))
                                .multilineTextAlignment(.center)
                                .frame(maxWidth: 540)
                        }
                    }
                }
                .padding(48)
            }
        }
    }

    private static func formatCountdown(remainingSeconds: Int) -> String {
        let h = remainingSeconds / 3600
        let m = (remainingSeconds % 3600) / 60
        let s = remainingSeconds % 60
        if h > 0 {
            return String(format: "%02d:%02d:%02d", h, m, s)
        }
        return String(format: "%02d:%02d", m, s)
    }
}
