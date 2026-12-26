import SwiftUI
import UIKit
import RemoteDeskCore

/// Liquid Glass style iOS update prompt sheet presenting version diff, lightweight Markdown
/// release notes, unsigned `.ipa` sideload actions (open GitHub Release page / copy `.ipa`
/// download URL for AltStore, SideStore, or TrollStore), and three-state deferral/ignore actions.
public struct UpdatePromptSheet: View {
    @EnvironmentObject private var vm: MobileAppViewModel
    @Environment(\.palette) private var palette
    @Environment(\.layoutMetrics) private var metrics

    @State private var copiedIpaLink: Bool = false
    @State private var copyFeedbackToken: Int = 0

    public init() {}

    private var release: ReleaseCheckResult? {
        vm.updatePromptRelease ?? vm.latestReleaseResult
    }

    public var body: some View {
        NavigationStack {
            Group {
                if let release {
                    sheetBody(for: release)
                } else {
                    VStack(spacing: 14) {
                        RDIconWell(systemName: "checkmark.circle.fill", tint: palette.ready, size: 52)
                        Text("暂无可用更新信息")
                            .font(.headline)
                            .foregroundStyle(palette.ink)
                        Button("关闭") {
                            vm.isPresentingUpdatePrompt = false
                        }
                        .rdGlassButton(tint: palette.accent)
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .background(palette.groupedBackground)
                }
            }
            .navigationTitle("发现新版本")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button {
                        vm.remindLaterForUpdate()
                    } label: {
                        Image(systemName: "xmark")
                            .font(.subheadline.weight(.semibold))
                    }
                    .accessibilityLabel("暂不更新")
                }
            }
        }
        .presentationDetents([.large, .fraction(0.85)])
        .presentationDragIndicator(.visible)
        .task(id: copyFeedbackToken) {
            guard copyFeedbackToken > 0 else { return }
            do {
                try await Task.sleep(nanoseconds: 2_200_000_000)
                guard !Task.isCancelled else { return }
                copiedIpaLink = false
            } catch {
                // Cancelled on re-copy or sheet dismissal.
            }
        }
    }

    @ViewBuilder
    private func sheetBody(for release: ReleaseCheckResult) -> some View {
        let blocks = ReleaseNotesMarkdownParser.parse(release.releaseNotes)

        ScrollView {
            VStack(alignment: .leading, spacing: metrics.cardSpacing) {
                headerCard(for: release)
                sideloadGuidanceCard(for: release)
                releaseNotesCard(for: release, blocks: blocks)
                actionsSection(for: release)
            }
            .padding(.horizontal, metrics.horizontalPadding)
            .padding(.vertical, metrics.verticalPadding)
        }
        .background(palette.groupedBackground)
    }

    @ViewBuilder
    private func headerCard(for release: ReleaseCheckResult) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .center, spacing: 12) {
                RDIconWell(systemName: "arrow.down.app.fill", tint: palette.accent, size: 46)
                VStack(alignment: .leading, spacing: 4) {
                    Text(headerTitle(for: release))
                        .font(.headline)
                        .foregroundStyle(palette.ink)
                        .lineLimit(2)

                    HStack(spacing: 6) {
                        Text("v\(release.currentVersion)")
                            .font(.caption.weight(.medium).monospaced())
                            .foregroundStyle(palette.muted)
                        Image(systemName: "arrow.right")
                            .font(.caption2.weight(.bold))
                            .foregroundStyle(palette.accent)
                        Text("v\(release.latestVersion)")
                            .font(.caption.weight(.bold).monospaced())
                            .foregroundStyle(palette.accent)
                    }
                    .padding(.horizontal, 9)
                    .padding(.vertical, 3.5)
                    .background(palette.accentSoft, in: Capsule(style: .continuous))
                }
                Spacer(minLength: 0)
            }

            // Metadata pills
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 8) {
                    if let dateText = release.formattedPublishedDate() {
                        RDStatusBadge("发布于 \(dateText)", tone: .neutral)
                    }
                    if let ipa = release.iosAsset, ipa.sizeBytes > 0 {
                        RDStatusBadge("未签名 .ipa · \(ipa.formattedSize)", tone: .accent)
                    } else {
                        RDStatusBadge("GitHub Release", tone: .accent)
                    }
                    if release.iosChecksumAsset != nil {
                        RDStatusBadge("含 SHA-256 校验", tone: .ready)
                    }
                }
            }
        }
        .padding(metrics.cardPadding)
        .rdLiquidGlass(in: RoundedRectangle(cornerRadius: 24, style: .continuous))
    }

    @ViewBuilder
    private func sideloadGuidanceCard(for release: ReleaseCheckResult) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "shippingbox.and.arrow.backward.fill")
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(palette.accent)
                .padding(.top, 1)
            VStack(alignment: .leading, spacing: 3) {
                Text("侧载覆盖升级说明")
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(palette.ink)
                Text("iOS 版本采用未签名 .ipa 分发。可前往发布页下载，或复制 .ipa 链接后在 AltStore / SideStore / TrollStore 中直接导入覆盖安装，原有设备与设置不会丢失。")
                    .font(.caption)
                    .foregroundStyle(palette.muted)
                    .fixedSize(horizontal: false, vertical: true)
                if let ipa = release.iosAsset {
                    Text(ipa.name)
                        .font(.caption2.monospaced())
                        .foregroundStyle(palette.muted)
                        .lineLimit(1)
                        .padding(.top, 2)
                }
            }
            Spacer(minLength: 0)
        }
        .rdContentCard(padding: 14, cornerRadius: 18)
    }

    @ViewBuilder
    private func releaseNotesCard(for release: ReleaseCheckResult, blocks: [ReleaseNoteBlock]) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("更新内容")
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(palette.ink)
                Spacer()
                Button {
                    vm.openUpdateReleasePage(url: release.releasePageUrl)
                } label: {
                    HStack(spacing: 4) {
                        Text("完整发布页")
                        Image(systemName: "arrow.up.right.square")
                    }
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(palette.accent)
                }
                .buttonStyle(.plain)
            }

            Divider()

            if blocks.isEmpty {
                Text("本次版本未附带详细更新说明，可前往 GitHub 发布页查看完整变更记录。")
                    .font(.subheadline)
                    .foregroundStyle(palette.muted)
                    .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                VStack(alignment: .leading, spacing: 9) {
                    ForEach(blocks) { block in
                        releaseNoteBlockView(block)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .textSelection(.enabled)
            }
        }
        .rdContentCard(padding: metrics.cardPadding, cornerRadius: 22)
    }

    @ViewBuilder
    private func actionsSection(for release: ReleaseCheckResult) -> some View {
        RDGlassContainer(spacing: 10) {
            VStack(spacing: 10) {
                Button {
                    vm.openUpdateReleasePage(url: release.releasePageUrl)
                } label: {
                    Label("前往发布页", systemImage: "safari.fill")
                        .font(.subheadline.weight(.semibold))
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 4)
                }
                .rdGlassProminentButton(tint: palette.accent)
                .controlSize(.large)

                Button {
                    let ok = vm.copyIpaDownloadUrl(for: release)
                    if ok {
                        let generator = UINotificationFeedbackGenerator()
                        generator.notificationOccurred(.success)
                        copiedIpaLink = true
                        copyFeedbackToken += 1
                    }
                } label: {
                    Label(
                        copiedIpaLink
                            ? "已复制 .ipa 下载链接"
                            : (release.iosAsset != nil ? "复制 .ipa 下载链接" : "复制发布页链接"),
                        systemImage: copiedIpaLink ? "checkmark.circle.fill" : "doc.on.doc"
                    )
                    .font(.subheadline.weight(.semibold))
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 4)
                }
                .rdGlassButton(tint: copiedIpaLink ? palette.ready : palette.accent)
                .controlSize(.large)

                HStack(spacing: 10) {
                    Button {
                        vm.remindLaterForUpdate()
                    } label: {
                        Text("暂不更新")
                            .font(.subheadline.weight(.medium))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 2)
                    }
                    .rdGlassButton()
                    .controlSize(.regular)

                    Button {
                        vm.ignoreCurrentUpdateVersion()
                    } label: {
                        Text("忽略此版本")
                            .font(.subheadline.weight(.medium))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 2)
                    }
                    .rdGlassButton(tint: palette.muted)
                    .controlSize(.regular)
                }
            }
        }
        .padding(.top, 2)
    }

    // MARK: - Lightweight Markdown Block Rendering

    @ViewBuilder
    private func releaseNoteBlockView(_ block: ReleaseNoteBlock) -> some View {
        switch block.kind {
        case .heading(let level, let text):
            Text(text)
                .font(level == 1 ? .headline : .subheadline.weight(.bold))
                .foregroundStyle(palette.ink)
                .padding(.top, level == 1 ? 4 : 6)

        case .bullet(let indent, let spans):
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(indent > 0 ? "◦" : "•")
                    .font(.subheadline.weight(.bold))
                    .foregroundStyle(palette.accent)
                Text(makeAttributedString(from: spans))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.leading, indent > 0 ? 14 : 2)

        case .numbered(let index, let spans):
            HStack(alignment: .firstTextBaseline, spacing: 7) {
                Text("\(index).")
                    .font(.footnote.weight(.semibold).monospacedDigit())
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

        HStack(alignment: .top, spacing: 9) {
            Image(systemName: icon)
                .font(.footnote.weight(.semibold))
                .foregroundStyle(tint)
                .padding(.top, 2)
            VStack(alignment: .leading, spacing: 2) {
                if let title, !title.isEmpty {
                    Text(title)
                        .font(.caption.weight(.bold))
                        .foregroundStyle(tint)
                }
                Text(makeAttributedString(from: spans))
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
        .background(bg, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
    }

    private func makeAttributedString(from spans: [ReleaseNoteInlineSpan]) -> AttributedString {
        let baseFont = Font.subheadline
        let boldFont = Font.subheadline.weight(.semibold)
        let codeFont = Font.footnote.monospaced()

        var output = AttributedString()
        for span in spans {
            switch span {
            case .text(let s):
                var part = AttributedString(s)
                part.font = baseFont
                part.foregroundColor = palette.ink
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
                part.backgroundColor = palette.subtleFill
                output.append(part)
            }
        }
        return output
    }

    private func headerTitle(for release: ReleaseCheckResult) -> String {
        if !release.releaseName.isEmpty,
           release.releaseName.caseInsensitiveCompare(release.tagName) != .orderedSame,
           release.releaseName.caseInsensitiveCompare("v\(release.latestVersion)") != .orderedSame {
            return release.releaseName
        }
        return "RemoteDesk v\(release.latestVersion)"
    }
}
