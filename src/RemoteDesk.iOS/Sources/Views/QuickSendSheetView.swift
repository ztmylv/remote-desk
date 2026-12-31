import SwiftUI
import RemoteDeskCore

/// Zero-`.appex` iOS Quick Send sheet triggered by system "Open in / Copy to RemoteDesk"
/// (`.onOpenURL` via `CFBundleDocumentTypes`) or in-app quick transfer.
public struct QuickSendSheetView: View {
    public let pendingFile: IOSPendingQuickSendFile

    @EnvironmentObject private var vm: MobileAppViewModel
    @Environment(\.dismiss) private var dismiss
    @Environment(\.palette) private var palette

    @State private var selectedDevice: UnifiedDeviceItem?
    @State private var pinInput: String = ""
    @State private var needsPin: Bool = false
    @State private var isUploading: Bool = false
    @State private var progress: LiteConsoleTransferProgress?
    @State private var statusMessage: String?
    @State private var isError: Bool = false
    @State private var uploadTask: Task<Void, Never>?

    public init(pendingFile: IOSPendingQuickSendFile) {
        self.pendingFile = pendingFile
    }

    private var candidateDevices: [UnifiedDeviceItem] {
        let online = vm.unifiedDevices.filter { $0.isOnline }
        return online.isEmpty ? vm.unifiedDevices : online
    }

    public var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    // File Summary Card
                    HStack(spacing: 12) {
                        RDIconWell(systemName: "arrow.up.doc.fill", tint: palette.accent, size: 44)
                        VStack(alignment: .leading, spacing: 3) {
                            Text(pendingFile.fileName)
                                .font(.headline)
                                .foregroundStyle(palette.ink)
                                .lineLimit(2)
                            Text(ByteCountFormatter.string(fromByteCount: max(0, pendingFile.sizeBytes), countStyle: .file))
                                .font(.caption.monospaced())
                                .foregroundStyle(palette.muted)
                        }
                        Spacer()
                    }
                    .rdContentCard(padding: 14)

                    if let statusMessage {
                        HStack(spacing: 8) {
                            Image(systemName: isError ? "exclamationmark.triangle.fill" : "checkmark.circle.fill")
                                .foregroundStyle(isError ? palette.warning : palette.ready)
                            Text(statusMessage)
                                .font(.footnote)
                                .foregroundStyle(palette.ink)
                        }
                        .padding(12)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(
                            RoundedRectangle(cornerRadius: 12, style: .continuous)
                                .fill(isError ? palette.warningSoft : palette.readySoft)
                        )
                    }

                    if isUploading, let progress {
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                Text("正在 4 MiB 分片断点续传… \(Int(progress.fraction * 100))%")
                                    .font(.subheadline.weight(.semibold))
                                    .foregroundStyle(palette.ink)
                                Spacer()
                                Button("取消") {
                                    uploadTask?.cancel()
                                    uploadTask = nil
                                    isUploading = false
                                }
                                .font(.caption.weight(.semibold))
                                .foregroundStyle(palette.danger)
                            }
                            ProgressView(value: progress.fraction)
                                .tint(palette.accent)
                            Text("\(ByteCountFormatter.string(fromByteCount: progress.bytesTransferred, countStyle: .file)) / \(ByteCountFormatter.string(fromByteCount: progress.totalBytes, countStyle: .file))")
                                .font(.caption2.monospaced())
                                .foregroundStyle(palette.muted)
                        }
                        .rdContentCard(padding: 14)
                    }

                    if needsPin {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("目标电脑需要独立安全密码")
                                .font(.subheadline.weight(.semibold))
                                .foregroundStyle(palette.ink)
                            SecureField("输入目标电脑独立安全密码", text: $pinInput)
                                .textFieldStyle(.roundedBorder)
                            if let dev = selectedDevice {
                                Button("验证并继续快传") {
                                    startSend(to: dev)
                                }
                                .rdGlassProminentButton(tint: palette.accent)
                                .disabled(isUploading || pinInput.isEmpty)
                            }
                        }
                        .rdContentCard(padding: 14)
                    }

                    // Target Device Picker
                    VStack(alignment: .leading, spacing: 10) {
                        Text("选择接收电脑")
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(palette.muted)

                        if candidateDevices.isEmpty {
                            Text("暂无在线电脑，请先在「网络与账号」登录云同步或在「设备」页添加主机。")
                                .font(.footnote)
                                .foregroundStyle(palette.muted)
                                .rdContentCard(padding: 14)
                        } else {
                            ForEach(candidateDevices) { dev in
                                Button {
                                    selectedDevice = dev
                                    needsPin = false
                                    startSend(to: dev)
                                } label: {
                                    HStack(spacing: 12) {
                                        Circle()
                                            .fill(dev.isOnline ? palette.ready : palette.muted.opacity(0.4))
                                            .frame(width: 9, height: 9)
                                        VStack(alignment: .leading, spacing: 3) {
                                            HStack(spacing: 6) {
                                                Text(dev.displayName)
                                                    .font(.subheadline.weight(.semibold))
                                                    .foregroundStyle(palette.ink)
                                                if dev.securityPinRequired {
                                                    Image(systemName: "lock.shield.fill")
                                                        .font(.caption2)
                                                        .foregroundStyle(palette.warning)
                                                }
                                            }
                                            Text(dev.targetSubtitle)
                                                .font(.caption2.monospaced())
                                                .foregroundStyle(palette.muted)
                                                .lineLimit(1)
                                        }
                                        Spacer()
                                        RDStatusBadge(dev.linkBadgeText, tone: dev.linkBadgeTone)
                                        Image(systemName: "paperplane.fill")
                                            .foregroundStyle(palette.accent)
                                    }
                                    .rdContentCard(padding: 12)
                                }
                                .buttonStyle(.plain)
                                .disabled(isUploading)
                            }
                        }
                    }
                }
                .padding(16)
            }
            .background(palette.groupedBackground.ignoresSafeArea())
            .navigationTitle("快传到在线电脑")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("关闭") {
                        uploadTask?.cancel()
                        vm.clearPendingQuickSend()
                        dismiss()
                    }
                }
            }
        }
    }

    private func startSend(to device: UnifiedDeviceItem) {
        uploadTask?.cancel()
        isUploading = true
        statusMessage = nil
        isError = false
        progress = LiteConsoleTransferProgress(bytesTransferred: 0, totalBytes: max(1, pendingFile.sizeBytes))

        let pin = pinInput.isEmpty ? nil : pinInput
        uploadTask = Task {
            let res = await vm.quickSendFile(pendingFile, to: device, securityPin: pin) { prog in
                Task { @MainActor in
                    progress = prog
                }
            }
            isUploading = false
            uploadTask = nil
            statusMessage = res.message
            isError = !res.ok
            if res.needsPin {
                needsPin = true
            } else if res.ok {
                needsPin = false
            }
        }
    }
}
