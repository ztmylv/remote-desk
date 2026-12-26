import SwiftUI
import RemoteDeskCore

public struct EnginesSettingsView: View {
    @EnvironmentObject private var vm: AppViewModel
    @Environment(\.palette) private var palette

    public init() {}

    public var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                engineHubCard
                preferencesAndMirrorCard
                replayAndMediaCard
                appUpdateCard
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 16)
        }
    }

    // MARK: - Core Engines Hub

    private var engineHubCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 8) {
                        Text("核心运行引擎管理")
                            .font(.system(size: 16, weight: .bold))
                            .foregroundStyle(palette.ink)
                        RDStatusBadge("macOS \(MacCpuArchitecture.current.rawValue)", tone: .accent)
                    }
                    Text("一键从 GitHub 拉取适配当前 Mac 架构的发行版，或导入本地 .zip / .tar.gz / .dmg / 二进制部署 Sunshine 与 EasyTier")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Button {
                    vm.rescanAllEngines()
                    vm.refreshStreamCoreCapabilities()
                    vm.showBanner("已完成本机引擎与 StreamCore 状态扫描。", tone: .ready)
                } label: {
                    Label("重新检测", systemImage: "arrow.clockwise")
                }
                .buttonStyle(RDQuietButtonStyle())
            }

            engineCard(vm.sunshineEngineStatus)
            engineCard(vm.easyTierEngineStatus)
        }
        .rdCard()
    }

    @ViewBuilder
    private func engineCard(_ status: EngineStatus) -> some View {
        let kind = status.descriptor.kind
        let progress = vm.engineProgress[kind] ?? EngineCardProgressState()
        let stateLabel: String = {
            if progress.isInstalling { return "安装中…" }
            switch status.state {
            case .managedInstalled: return "托管已安装"
            case .systemInstalled: return "系统已安装"
            case .installing: return "安装中…"
            case .notInstalled: return "未安装"
            case .plannedPhase2: return "规划中"
            }
        }()
        let stateTone: RDStatusBadge.Tone = {
            if progress.isInstalling { return .accent }
            switch status.state {
            case .managedInstalled, .systemInstalled: return .ready
            case .installing: return .accent
            default: return .neutral
            }
        }()

        VStack(alignment: .leading, spacing: 8) {
            HStack {
                HStack(spacing: 8) {
                    Text(status.descriptor.displayName)
                        .font(.system(size: 14.5, weight: .bold))
                        .foregroundStyle(palette.ink)
                    RDStatusBadge(status.descriptor.roleTag, tone: .accent)
                    if let ver = status.installedVersion, !ver.isEmpty {
                        Text(ver)
                            .font(.system(size: 11.5, design: .monospaced))
                            .foregroundStyle(palette.muted)
                    }
                }
                Spacer()
                RDStatusBadge(stateLabel, tone: stateTone)
            }

            Text(status.descriptor.description)
                .font(.system(size: 12))
                .foregroundStyle(palette.muted)

            Text(status.executablePath ?? (status.detailMessage ?? "尚未安装"))
                .font(.system(size: 11, design: .monospaced))
                .foregroundStyle(palette.muted)
                .lineLimit(1)

            if progress.isInstalling {
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text(progress.stage)
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.ink)
                        Spacer()
                        if let pct = progress.percentage {
                            Text(String(format: "%.0f%%", pct))
                                .font(.system(size: 11.5, weight: .semibold, design: .monospaced))
                                .foregroundStyle(palette.accent)
                        }
                    }
                    if let pct = progress.percentage {
                        ProgressView(value: pct, total: 100)
                            .tint(palette.accent)
                    } else {
                        ProgressView()
                            .controlSize(.small)
                    }
                }
            }

            HStack(spacing: 8) {
                Button("一键安装 (GitHub)") {
                    Task { await vm.installEngineFromGitHub(kind) }
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 12, verticalPadding: 6))
                .disabled(progress.isInstalling)

                Button("导入本地包") {
                    vm.importEngineFromLocalFile(kind)
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))
                .disabled(progress.isInstalling)

                Button("指定可执行文件") {
                    vm.selectCustomEngineExecutable(kind)
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))

                if status.state == .managedInstalled {
                    Button("卸载托管版") {
                        vm.uninstallManagedEngine(kind)
                    }
                    .buttonStyle(RDDangerButtonStyle(horizontalPadding: 11, verticalPadding: 6))
                }

                Spacer()

                Button("打开发布页") {
                    vm.openEngineReleases(kind)
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 11, verticalPadding: 6))
            }
        }
        .rdSubtleCard(padding: 14, cornerRadius: 11)
    }

    // MARK: - Appearance, Session Preferences & Mirror Card

    private var preferencesAndMirrorCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("外观、远控偏好与下载镜像")
                .font(.system(size: 16, weight: .bold))
                .foregroundStyle(palette.ink)

            HStack(spacing: 12) {
                // Theme Mode Picker (Light / Dark / System)
                VStack(alignment: .leading, spacing: 6) {
                    Text("外观主题")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Text("Oink 浅色 / Graphite 深色 / 跟随系统")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                    Picker("", selection: $vm.themeMode) {
                        ForEach(AppThemeMode.allCases) { mode in
                            Text(mode.displayName).tag(mode)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                // Auto Match Resolution
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("自动匹配远程分辨率")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Text("连接前自动调整被控端分辨率")
                            .font(.system(size: 11))
                            .foregroundStyle(palette.muted)
                    }
                    Spacer()
                    Toggle("", isOn: Binding(
                        get: { vm.settings.autoMatchResolution },
                        set: { v in vm.updateSessionPreferences(autoMatch: v, autoClipboard: vm.settings.autoSyncClipboard) }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                // Bidirectional Clipboard
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("双向剪贴板同步")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Text("自动同步远控文本与截图")
                            .font(.system(size: 11))
                            .foregroundStyle(palette.muted)
                    }
                    Spacer()
                    Toggle("", isOn: Binding(
                        get: { vm.settings.autoSyncClipboard },
                        set: { v in vm.updateSessionPreferences(autoMatch: vm.settings.autoMatchResolution, autoClipboard: v) }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()
            }

            HStack(spacing: 8) {
                TextField("GitHub 加速镜像前缀（可选，例如 https://gh-proxy.com/）", text: $vm.mirrorPrefixInput)
                    .textFieldStyle(RDTextFieldStyle())
                Button("保存镜像") {
                    vm.saveMirrorPrefix()
                }
                .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))
                Button("清空") {
                    vm.clearMirrorPrefix()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
            }

            if let fb = vm.mirrorFeedback, !fb.isEmpty {
                Text(fb)
                    .font(.system(size: 12))
                    .foregroundStyle(palette.muted)
            }
        }
        .rdCard()
    }

    // MARK: - Instant Replay, Recording & Lossless Screenshot Card

    private var replayAndMediaCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("即时回放、手动录制与原画截图")
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(palette.ink)
                    Text("视频零重编码直封装 MP4（AudioToolbox 瞬时 Opus→AAC 转码），回放与录屏保存至 Movies/RemoteDesk，原画 PNG 截图保存至 Pictures/RemoteDesk")
                        .font(.system(size: 12))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                RDStatusBadge(
                    vm.settings.replayBufferEnabled ? "回放缓冲 · \(vm.settings.replayDurationSeconds)秒" : "按需录制",
                    tone: vm.settings.replayBufferEnabled ? .ready : .neutral
                )
            }

            HStack(spacing: 12) {
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("启用「时光倒流」即时回放缓冲")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Text("串流期间在内存中维护关键帧环形缓冲，随时一键回存精彩片段")
                            .font(.system(size: 11))
                            .foregroundStyle(palette.muted)
                    }
                    Spacer()
                    Toggle("", isOn: Binding(
                        get: { vm.settings.replayBufferEnabled },
                        set: { enabled in
                            vm.updateReplayPreferences(
                                enabled: enabled,
                                durationSeconds: vm.settings.replayDurationSeconds,
                                maxMemoryMb: vm.settings.replayMaxMemoryMb,
                                screenshotCopyToClipboard: vm.settings.screenshotCopyToClipboard
                            )
                        }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("原画截图自动复制到剪贴板")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Text("导出无损 PNG 后同步写入本机剪贴板，方便直接粘贴分享")
                            .font(.system(size: 11))
                            .foregroundStyle(palette.muted)
                    }
                    Spacer()
                    Toggle("", isOn: Binding(
                        get: { vm.settings.screenshotCopyToClipboard },
                        set: { copyClip in
                            vm.updateReplayPreferences(
                                enabled: vm.settings.replayBufferEnabled,
                                durationSeconds: vm.settings.replayDurationSeconds,
                                maxMemoryMb: vm.settings.replayMaxMemoryMb,
                                screenshotCopyToClipboard: copyClip
                            )
                        }
                    ))
                    .labelsHidden()
                    .toggleStyle(.switch)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()
            }

            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    Text("即时回放缓冲时长")
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Picker("", selection: Binding(
                        get: { vm.settings.replayDurationSeconds },
                        set: { dur in
                            vm.updateReplayPreferences(
                                enabled: vm.settings.replayBufferEnabled,
                                durationSeconds: dur,
                                maxMemoryMb: vm.settings.replayMaxMemoryMb,
                                screenshotCopyToClipboard: vm.settings.screenshotCopyToClipboard
                            )
                        }
                    )) {
                        Text("30 秒").tag(30)
                        Text("60 秒").tag(60)
                        Text("120 秒").tag(120)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()

                VStack(alignment: .leading, spacing: 6) {
                    Text("环形缓冲内存上限保护")
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Picker("", selection: Binding(
                        get: { vm.settings.replayMaxMemoryMb },
                        set: { mem in
                            vm.updateReplayPreferences(
                                enabled: vm.settings.replayBufferEnabled,
                                durationSeconds: vm.settings.replayDurationSeconds,
                                maxMemoryMb: mem,
                                screenshotCopyToClipboard: vm.settings.screenshotCopyToClipboard
                            )
                        }
                    )) {
                        ForEach([128, 256, 384, 512, 768, 1024], id: \.self) { mb in
                            Text("\(mb) MB").tag(mb)
                        }
                    }
                    .labelsHidden()
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()
            }
        }
        .rdCard()
    }

    // MARK: - GitHub Release Updater Card

    private var appUpdateCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                HStack(spacing: 10) {
                    Text("RemoteDesk \(AppViewModel.appVersion)")
                        .font(.system(size: 15, weight: .bold))
                        .foregroundStyle(palette.ink)
                    RDStatusBadge("GitHub Release (.dmg / .zip)", tone: .accent)
                    if vm.hasAvailableUpdateBadge, let rel = vm.latestReleaseResult {
                        RDStatusBadge("有新版 v\(rel.latestVersion)", tone: .ready, dotColor: palette.ready)
                    }
                }
                Spacer()
                HStack(spacing: 8) {
                    Button {
                        Task { await vm.checkForUpdates() }
                    } label: {
                        HStack(spacing: 6) {
                            if vm.isCheckingUpdate {
                                ProgressView().controlSize(.small).tint(.white)
                            }
                            Text("检查更新")
                        }
                    }
                    .buttonStyle(RDPrimaryButtonStyle(horizontalPadding: 14, verticalPadding: 7))
                    .disabled(vm.isCheckingUpdate || vm.isDownloadingUpdate)

                    if let rel = vm.latestReleaseResult, rel.isUpdateAvailable {
                        Button("查看更新详情") {
                            vm.presentUpdatePromptForLatestRelease()
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))

                        if rel.setupAsset != nil {
                            Button("下载更新") {
                                vm.startUpdateDownload(autoOpenWhenFinished: false)
                            }
                            .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                            .disabled(vm.isDownloadingUpdate)
                        }
                    }

                    if vm.downloadedInstallerURL != nil {
                        Button("打开安装包") {
                            vm.openAndMountDownloadedInstaller()
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))

                        Button("在 Finder 中显示") {
                            vm.openDownloadedInstaller()
                        }
                        .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                    }

                    Button("打开发布页") {
                        vm.openUpdateReleasePage()
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                }
            }

            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("启动及每 6 小时自动检查更新")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(palette.ink)
                    Text("后台仅比对版本并获取更新日志，绝不静默下载；远控中或最小化时不打扰，仅显示更新徽标")
                        .font(.system(size: 11))
                        .foregroundStyle(palette.muted)
                }
                Spacer()
                Toggle("", isOn: Binding(
                    get: { vm.settings.autoCheckUpdates },
                    set: { vm.setAutoCheckUpdates($0) }
                ))
                .labelsHidden()
                .toggleStyle(.switch)
            }
            .rdSubtleCard(padding: 11, cornerRadius: 10)

            if let ignored = vm.settings.ignoredUpdateVersion, !ignored.isEmpty {
                HStack(spacing: 8) {
                    Image(systemName: "bell.slash")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                    Text("已忽略 v\(ignored) 的自动更新提醒（发布更高版本时会自动恢复，或随时手动检查）")
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                    Spacer()
                    Button("恢复提醒") {
                        vm.clearIgnoredUpdateVersion()
                    }
                    .buttonStyle(RDQuietButtonStyle(horizontalPadding: 10, verticalPadding: 4))
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 6)
                .background(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(palette.surfaceSubtle)
                )
            }

            HStack(spacing: 8) {
                TextField("zhengbaiyang/remote-desk", text: $vm.updateRepoInput)
                    .textFieldStyle(RDTextFieldStyle())
                Button("保存仓库") {
                    vm.saveUpdateRepository()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
                Button("默认") {
                    vm.resetUpdateRepository()
                }
                .buttonStyle(RDQuietButtonStyle(horizontalPadding: 12, verticalPadding: 7))
            }

            Text(vm.updateStatusText)
                .font(.system(size: 12))
                .foregroundStyle(palette.muted)

            if vm.isDownloadingUpdate, let prog = vm.updateDownloadProgress {
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text(prog.stage)
                            .font(.system(size: 11.5))
                            .foregroundStyle(palette.ink)
                        Spacer()
                        if let pct = prog.percentage {
                            Text(String(format: "%.1f%%", pct))
                                .font(.system(size: 11.5, weight: .semibold, design: .monospaced))
                                .foregroundStyle(palette.accent)
                        }
                        Button("取消") {
                            vm.cancelUpdateDownload()
                        }
                        .buttonStyle(RDDangerButtonStyle(horizontalPadding: 9, verticalPadding: 3))
                    }
                    if let pct = prog.percentage {
                        ProgressView(value: pct, total: 100)
                            .tint(palette.accent)
                    } else {
                        ProgressView().controlSize(.small)
                    }
                }
            }

            if let rel = vm.latestReleaseResult, !rel.releaseNotes.isEmpty {
                let previewText = ReleaseNotesMarkdownParser.plainTextSummary(rel.releaseNotes, maxLines: 6)
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text("\(rel.releaseName) 更新说明")
                            .font(.system(size: 12.5, weight: .semibold))
                            .foregroundStyle(palette.ink)
                        Spacer()
                        if let dateText = rel.formattedPublishedDate() {
                            Text(dateText)
                                .font(.system(size: 11, design: .monospaced))
                                .foregroundStyle(palette.muted)
                        }
                    }
                    Text(previewText.isEmpty ? rel.releaseNotes : previewText)
                        .font(.system(size: 11.5))
                        .foregroundStyle(palette.muted)
                        .lineLimit(8)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .rdSubtleCard()
            }
        }
        .rdCard()
    }
}
