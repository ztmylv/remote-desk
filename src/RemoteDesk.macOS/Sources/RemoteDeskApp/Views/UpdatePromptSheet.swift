import SwiftUI
import RemoteDeskCore

/// Native macOS update prompt sheet presenting version diff, release metadata,
/// lightweight Markdown release notes, in-place download progress with mirror fallback,
/// and three-state actions ("立即更新" / "暂不更新" / "忽略此版本").
public struct UpdatePromptSheet: View {
    @EnvironmentObject private var vm: AppViewModel
    @Environment(\.palette) private var palette

    public init() {}

    private var release: ReleaseCheckResult? {
        vm.updatePromptRelease ?? vm.latestReleaseResult
    }

    public var body: some View {
        Group {
            if let release {
                sheetContent(for: release)
            } else {
                VStack(spacing: 12) {
                    Text("暂无可用更新信息")
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Button("关闭") {
                        vm.isPresentingUpdatePrompt = false
                    }
                    .buttonStyle(RDQuietButtonStyle())
                }
                .padding(24)
            }
        }
        .frame(width: 560)
        .background(palette.windowSurface)
        .interactiveDismissDisabled(vm.isDownloadingUpdate)
    }

    @ViewBuilder
    private func sheetContent(for release: ReleaseCheckResult) -> some View {
        let blocks = ReleaseNotesMarkdownParser.parse(release.releaseNotes)
        let isDownloaded = vm.hasDownloadedInstallerForPrompt

        VStack(alignment: .leading, spacing: 0) {
            // Header
            HStack(alignment: .top, spacing: 14) {
                ZStack {
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(
                            LinearGradient(
                                colors: [palette.accentGradientTop, palette.accentGradientBottom],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            )
                        )
                        .frame(width: 44, height: 44)
                        .shadow(color: palette.accent.opacity(0.25), radius: 6, x: 0, y: 2)

                    Image(systemName: isDownloaded ? "checkmark.circle.fill" : "arrow.down.circle.fill")
                        .font(.system(size: 20, weight: .semibold))
                        .foregroundStyle(.white)
                }

                VStack(alignment: .leading, spacing: 6) {
                    HStack(spacing: 8) {
                        Text(isDownloaded ? "更新安装包已就绪" : "发现 RemoteDesk 新版本")
                            .font(.system(size: 16.5, weight: .bold))
                            .foregroundStyle(palette.ink)
                        if !release.releaseName.isEmpty,
                           release.releaseName.caseInsensitiveCompare(release.tagName) != .orderedSame,
                           release.releaseName.caseInsensitiveCompare("v\(release.latestVersion)") != .orderedSame {
                            Text(release.releaseName)
                                .font(.system(size: 12, weight: .medium))
                                .foregroundStyle(palette.muted)
                                .lineLimit(1)
                        }
                    }

                    // Version comparison & metadata pills
                    HStack(spacing: 8) {
                        HStack(spacing: 5) {
                            Text("v\(release.currentVersion)")
                                .font(.system(size: 11.5, weight: .medium, design: .monospaced))
                                .foregroundStyle(palette.muted)
                            Image(systemName: "arrow.right")
                                .font(.system(size: 10, weight: .bold))
                                .foregroundStyle(palette.accent)
                            Text("v\(release.latestVersion)")
                                .font(.system(size: 11.5, weight: .bold, design: .monospaced))
                                .foregroundStyle(palette.accent)
                        }
                        .padding(.horizontal, 9)
                        .padding(.vertical, 3.5)
                        .background(Capsule(style: .continuous).fill(palette.accentSoft))
                        .overlay(
                            Capsule(style: .continuous)
                                .strokeBorder(palette.accentBorder, lineWidth: 1)
                        )

                        if let dateText = release.formattedPublishedDate() {
                            metaBadge(icon: "calendar", text: dateText)
                        }

                        if let asset = release.setupAsset, asset.sizeBytes > 0 {
                            metaBadge(icon: "internaldrive", text: asset.formattedSize)
                        }

                        if release.setupChecksumAsset != nil {
                            RDStatusBadge("SHA-256 校验", tone: .ready)
                        }
                    }
                }

                Spacer(minLength: 4)
            }
            .padding(.horizontal, 20)
            .padding(.top, 20)
            .padding(.bottom, 14)

            Divider()
                .overlay(palette.line)

            // Release Notes Body
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    Text("更新内容")
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(palette.muted)
                    Spacer()
                    Button {
                        vm.openUpdateReleasePage(url: release.releasePageUrl)
                    } label: {
                        HStack(spacing: 4) {
                            Text("查看完整发布页")
                            Image(systemName: "arrow.up.right.square")
                                .font(.system(size: 11))
                        }
                        .font(.system(size: 12, weight: .medium))
                        .foregroundStyle(palette.accent)
                    }
                    .buttonStyle(.plain)
                }

                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        if blocks.isEmpty {
                            Text("本次版本未附带详细更新说明，可点击右上角「查看完整发布页」了解完整变更。")
                                .font(.system(size: 12.5))
                                .foregroundStyle(palette.muted)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        } else {
                            ForEach(blocks) { block in
                                releaseNoteBlockView(block)
                            }
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(14)
                    .textSelection(.enabled)
                }
                .frame(minHeight: 170, maxHeight: 260)
                .background(
                    RoundedRectangle(cornerRadius: 11, style: .continuous)
                        .fill(palette.card)
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 11, style: .continuous)
                        .strokeBorder(palette.cardBorder, lineWidth: 1)
                )

                // In-place download progress, error, or completion card
                if vm.isDownloadingUpdate {
                    downloadingCard
                } else if let err = vm.updateDownloadError, !err.isEmpty {
                    downloadErrorCard(message: err)
                } else if isDownloaded {
                    downloadCompletedCard
                }
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 14)

            Divider()
                .overlay(palette.line)

            // Footer Three-State Action Bar
            footerBar(for: release, isDownloaded: isDownloaded)
                .padding(.horizontal, 20)
                .padding(.vertical, 14)
        }
    }

    @ViewBuilder
    private func metaBadge(icon: String, text: String) -> some View {
        HStack(spacing: 4) {
            Image(systemName: icon)
                .font(.system(size: 10, weight: .medium))
            Text(text)
                .font(.system(size: 11, weight: .medium, design: .monospaced))
        }
        .foregroundStyle(palette.muted)
        .padding(.horizontal, 8)
        .padding(.vertical, 3.5)
        .background(Capsule(style: .continuous).fill(palette.surfaceSubtle))
    }

    @ViewBuilder
    private var downloadingCard: some View {
        let prog = vm.updateDownloadProgress
        VStack(alignment: .leading, spacing: 7) {
            HStack(spacing: 8) {
                ProgressView()
                    .controlSize(.small)
                Text(prog?.stage ?? "正在下载更新安装包…")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(palette.ink)
                    .lineLimit(1)
                Spacer()
                if let pct = prog?.percentage {
                    Text(String(format: "%.1f%%", pct))
                        .font(.system(size: 12, weight: .semibold, design: .monospaced))
                        .foregroundStyle(palette.accent)
                }
            }

            if let pct = prog?.percentage {
                ProgressView(value: pct, total: 100)
                    .tint(palette.accent)
            } else {
                ProgressView()
                    .progressViewStyle(.linear)
                    .tint(palette.accent)
            }

            if let prog {
                HStack {
                    if let total = prog.totalBytes, total > 0 {
                        Text("\(ReleaseAssetInfo.formatByteCount(prog.bytesReceived)) / \(ReleaseAssetInfo.formatByteCount(total))")
                            .font(.system(size: 11, design: .monospaced))
                            .foregroundStyle(palette.muted)
                    } else if prog.bytesReceived > 0 {
                        Text("已接收 \(ReleaseAssetInfo.formatByteCount(prog.bytesReceived))")
                            .font(.system(size: 11, design: .monospaced))
                            .foregroundStyle(palette.muted)
                    }
                    Spacer()
                    if let mirror = vm.settings.downloadMirrorPrefix, !mirror.isEmpty {
                        Text("已启用镜像加速（失败自动回退直连）")
                            .font(.system(size: 10.5))
                            .foregroundStyle(palette.muted)
                    }
                }
            }
        }
        .rdSubtleCard(padding: 12, cornerRadius: 10)
    }

    @ViewBuilder
    private func downloadErrorCard(message: String) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "exclamationmark.triangle.fill")
                .font(.system(size: 14))
                .foregroundStyle(palette.danger)
                .padding(.top, 1)
            VStack(alignment: .leading, spacing: 3) {
                Text("下载未完成")
                    .font(.system(size: 12.5, weight: .semibold))
                    .foregroundStyle(palette.danger)
                Text(message)
                    .font(.system(size: 11.5))
                    .foregroundStyle(palette.ink)
            }
            Spacer()
        }
        .padding(12)
        .background(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(palette.dangerSoft)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(palette.danger.opacity(0.25), lineWidth: 1)
        )
    }

    @ViewBuilder
    private var downloadCompletedCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Image(systemName: "checkmark.seal.fill")
                    .font(.system(size: 15))
                    .foregroundStyle(palette.ready)
                Text(vm.downloadedInstallerURL?.lastPathComponent ?? "更新安装包")
                    .font(.system(size: 12.5, weight: .semibold, design: .monospaced))
                    .foregroundStyle(palette.ink)
                    .lineLimit(1)
                Spacer()
                if vm.downloadedInstallerVerifiedSha256 {
                    RDStatusBadge("SHA-256 已通过", tone: .ready)
                }
            }

            if let guide = vm.updateInstallGuideMessage, !guide.isEmpty {
                Text(guide)
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
                    .fixedSize(horizontal: false, vertical: true)
            }

            HStack(spacing: 8) {
                Button {
                    vm.openAndMountDownloadedInstaller()
                } label: {
                    Label("打开 / 挂载安装包", systemImage: "opticaldiscdrive")
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 6))

                Button {
                    vm.openDownloadedInstaller()
                } label: {
                    Label("在 Finder 中显示", systemImage: "folder")
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))
            }
        }
        .padding(12)
        .background(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(palette.readySoft)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(palette.ready.opacity(0.28), lineWidth: 1)
        )
    }

    @ViewBuilder
    private func footerBar(for release: ReleaseCheckResult, isDownloaded: Bool) -> some View {
        HStack(spacing: 10) {
            if !vm.isDownloadingUpdate && !isDownloaded {
                Button("忽略此版本") {
                    vm.ignoreCurrentUpdateVersion()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 7))
                .help("忽略 v\(release.latestVersion)，直到发布更高版本时恢复提醒")
            }

            Spacer()

            if vm.isDownloadingUpdate {
                Button("取消下载") {
                    vm.cancelUpdateDownload()
                }
                .buttonStyle(RDDangerButtonStyle(horizontalPadding: 14, verticalPadding: 7))
            } else if isDownloaded {
                Button("完成") {
                    vm.isPresentingUpdatePrompt = false
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 14, verticalPadding: 7))
            } else {
                Button("暂不更新") {
                    vm.remindLaterForUpdate()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 14, verticalPadding: 7))
                .help("关闭本次提醒，下次启动应用时再次提示")

                if release.setupAsset != nil {
                    Button {
                        vm.startUpdateDownloadFromPrompt()
                    } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "arrow.down.circle.fill")
                                .font(.system(size: 12.5))
                            Text(vm.updateDownloadError != nil ? "重试下载" : "立即更新")
                        }
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 16, verticalPadding: 7))
                } else {
                    Button {
                        vm.openUpdateReleasePage(url: release.releasePageUrl)
                    } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "safari")
                                .font(.system(size: 12.5))
                            Text("前往发布页")
                        }
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 16, verticalPadding: 7))
                }
            }
        }
    }

    // MARK: - Lightweight Markdown Block Rendering

    @ViewBuilder
    private func releaseNoteBlockView(_ block: ReleaseNoteBlock) -> some View {
        switch block.kind {
        case .heading(let level, let text):
            Text(text)
                .font(.system(size: level == 1 ? 14.5 : (level == 2 ? 13.5 : 12.5), weight: .bold))
                .foregroundStyle(palette.ink)
                .padding(.top, level == 1 ? 4 : 6)

        case .bullet(let indent, let spans):
            HStack(alignment: .firstTextBaseline, spacing: 7) {
                Text(indent > 0 ? "◦" : "•")
                    .font(.system(size: 12.5, weight: .bold))
                    .foregroundStyle(palette.accent)
                Text(makeAttributedString(from: spans))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.leading, indent > 0 ? 14 : 2)

        case .numbered(let index, let spans):
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text("\(index).")
                    .font(.system(size: 12, weight: .semibold, design: .monospaced))
                    .foregroundStyle(palette.accent)
                Text(makeAttributedString(from: spans))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.leading, 2)

        case .callout(let kind, let title, let spans):
            calloutBlockView(kind: kind, title: title, spans: spans)

        case .paragraph(let spans):
            Text(makeAttributedString(from: spans))
                .fixedSize(horizontal: false, vertical: true)

        case .divider:
            Divider()
                .overlay(palette.line)
                .padding(.vertical, 2)
        }
    }

    @ViewBuilder
    private func calloutBlockView(
        kind: ReleaseNoteCalloutKind,
        title: String?,
        spans: [ReleaseNoteInlineSpan]
    ) -> some View {
        let (tint, bg, icon): (Color, Color, String) = {
            switch kind {
            case .note: return (palette.accent, palette.accentSoft, "info.circle.fill")
            case .tip: return (palette.ready, palette.readySoft, "lightbulb.fill")
            case .important: return (palette.purple, palette.purpleSoft, "exclamationmark.circle.fill")
            case .warning: return (palette.warning, palette.warningSoft, "exclamationmark.triangle.fill")
            case .caution: return (palette.danger, palette.dangerSoft, "exclamationmark.octagon.fill")
            }
        }()

        HStack(alignment: .top, spacing: 8) {
            Image(systemName: icon)
                .font(.system(size: 12.5))
                .foregroundStyle(tint)
                .padding(.top, 1.5)
            VStack(alignment: .leading, spacing: 2) {
                if let title, !title.isEmpty {
                    Text(title)
                        .font(.system(size: 11.5, weight: .bold))
                        .foregroundStyle(tint)
                }
                Text(makeAttributedString(from: spans))
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 10)
        .padding(.vertical, 8)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(bg)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .strokeBorder(tint.opacity(0.22), lineWidth: 1)
        )
    }

    private func makeAttributedString(from spans: [ReleaseNoteInlineSpan]) -> AttributedString {
        let baseFont = Font.system(size: 12.5)
        let boldFont = Font.system(size: 12.5, weight: .semibold)
        let codeFont = Font.system(size: 11.5, weight: .medium, design: .monospaced)

        var output = AttributedString()
        for span in spans {
            switch span {
            case .text(let s):
                var part = AttributedString(s)
                part.font = baseFont
                part.foregroundColor = palette.ink.opacity(0.92)
                output.append(part)
            case .bold(let s):
                var part = AttributedString(s)
                part.font = boldFont
                part.foregroundColor = palette.ink
                output.append(part)
            case .code(let s):
                var part = AttributedString(" \(s) ")
                part.font = codeFont
                part.foregroundColor = palette.accent
                part.backgroundColor = palette.surfaceSubtle
                output.append(part)
            }
        }
        return output
    }
}
