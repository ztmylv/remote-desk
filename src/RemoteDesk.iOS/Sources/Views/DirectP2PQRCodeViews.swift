import SwiftUI
import UIKit
import CoreImage
import AVFoundation
import PhotosUI
import RemoteDeskCore

// MARK: - CoreImage QR Code Generator & Decoder

public enum DirectP2PQRCodeGenerator {
    private static let context = CIContext(options: nil)

    /// Generates a crisp nearest-neighbor-scaled QR code `UIImage` for `payload`.
    /// Never logs or persists the payload.
    public static func generateImage(from payload: String, scale: CGFloat = 10.0) -> UIImage? {
        guard !payload.isEmpty,
              let data = payload.data(using: .utf8),
              let filter = CIFilter(name: "CIQRCodeGenerator") else {
            return nil
        }
        filter.setValue(data, forKey: "inputMessage")
        filter.setValue("M", forKey: "inputCorrectionLevel")

        guard let output = filter.outputImage else { return nil }
        let clampedScale = max(2.0, min(scale, 24.0))
        let scaled = output.transformed(by: CGAffineTransform(scaleX: clampedScale, y: clampedScale))
        guard let cgImage = context.createCGImage(scaled, from: scaled.extent) else {
            return nil
        }
        return UIImage(cgImage: cgImage)
    }

    /// Decodes a QR code string from a `UIImage` using CoreImage `CIDetector`.
    public static func decodeQRCode(from image: UIImage) -> String? {
        let ciImage: CIImage?
        if let cgImage = image.cgImage {
            ciImage = CIImage(cgImage: cgImage)
        } else if let existing = image.ciImage {
            ciImage = existing
        } else if let pngData = image.pngData() {
            ciImage = CIImage(data: pngData)
        } else {
            ciImage = nil
        }
        guard let ciImage else { return nil }
        guard let detector = CIDetector(
            ofType: CIDetectorTypeQRCode,
            context: context,
            options: [CIDetectorAccuracy: CIDetectorAccuracyHigh]
        ) else {
            return nil
        }
        let messages = detector.features(in: ciImage)
            .compactMap { ($0 as? CIQRCodeFeature)?.messageString?.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
        if let invite = messages.first(where: { $0.lowercased().hasPrefix(DirectP2PInviteUri.uriPrefix) }) {
            return invite
        }
        return messages.first
    }
}

// MARK: - QR Code Display Sheet

public struct DirectP2PQRCodeSheet: View {
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    public let inviteUri: String
    public let maskedUri: String
    public let networkLabel: String?
    public let onCopyUri: () -> Void

    @State private var revealPlainUri: Bool = false
    @State private var copiedFeedback: Bool = false

    public init(
        inviteUri: String,
        maskedUri: String,
        networkLabel: String? = nil,
        onCopyUri: @escaping () -> Void
    ) {
        self.inviteUri = inviteUri
        self.maskedUri = maskedUri
        self.networkLabel = networkLabel
        self.onCopyUri = onCopyUri
    }

    public var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 18) {
                    if let label = networkLabel, !label.isEmpty {
                        HStack(spacing: 6) {
                            Image(systemName: "network")
                                .foregroundStyle(palette.accent)
                            Text(label)
                                .font(.headline)
                                .foregroundStyle(palette.ink)
                        }
                    }

                    // Always render QR code on a crisp opaque white quiet-zone card so cameras
                    // scan reliably regardless of Light/Dark Mode.
                    Group {
                        if let qrImage = DirectP2PQRCodeGenerator.generateImage(from: inviteUri, scale: 12.0) {
                            Image(uiImage: qrImage)
                                .interpolation(.none)
                                .resizable()
                                .scaledToFit()
                                .frame(width: 228, height: 228)
                                .padding(18)
                                .background(Color.white, in: RoundedRectangle(cornerRadius: 20, style: .continuous))
                                .overlay(
                                    RoundedRectangle(cornerRadius: 20, style: .continuous)
                                        .strokeBorder(Color.black.opacity(0.08), lineWidth: 1)
                                )
                                .shadow(color: Color.black.opacity(0.08), radius: 10, x: 0, y: 4)
                                .accessibilityLabel("P2P 组网口令二维码")
                        } else {
                            VStack(spacing: 10) {
                                Image(systemName: "qrcode")
                                    .font(.system(size: 40))
                                    .foregroundStyle(palette.muted)
                                Text("无法生成二维码，请直接复制组网口令。")
                                    .font(.footnote)
                                    .foregroundStyle(palette.muted)
                            }
                            .frame(width: 240, height: 240)
                            .rdContentCard(padding: 16)
                        }
                    }

                    Text("使用另一台设备上的 RemoteDesk 扫码即可加入同一 P2P 网络")
                        .font(.subheadline)
                        .foregroundStyle(palette.muted)
                        .multilineTextAlignment(.center)
                        .padding(.horizontal, 12)

                    // Masked / Revealed URI Box (prevent copying masked •••• text)
                    VStack(alignment: .leading, spacing: 8) {
                        HStack {
                            Text("组网口令")
                                .font(.caption.weight(.semibold))
                                .foregroundStyle(palette.muted)
                            Spacer()
                            Button {
                                revealPlainUri.toggle()
                            } label: {
                                Label(
                                    revealPlainUri ? "隐藏明文" : "显示明文",
                                    systemImage: revealPlainUri ? "eye.slash" : "eye"
                                )
                                .font(.caption.weight(.medium))
                            }
                            .buttonStyle(.plain)
                            .foregroundStyle(palette.accent)
                        }

                        if revealPlainUri {
                            Text(inviteUri)
                                .font(.caption.monospaced())
                                .foregroundStyle(palette.ink)
                                .lineLimit(6)
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                        } else {
                            Text(maskedUri)
                                .font(.caption.monospaced())
                                .foregroundStyle(palette.ink)
                                .lineLimit(2)
                                .textSelection(.disabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .contextMenu {
                                    Button("复制完整组网口令") {
                                        onCopyUri()
                                    }
                                }
                        }
                    }
                    .rdContentCard(padding: 14, cornerRadius: 16)

                    // Single-line Security Notice
                    HStack(spacing: 8) {
                        Image(systemName: "exclamationmark.shield.fill")
                            .font(.subheadline)
                            .foregroundStyle(palette.warning)
                        Text("安全提示：口令等同控制权限，请仅限本人设备使用。")
                            .font(.caption)
                            .foregroundStyle(palette.ink)
                            .lineLimit(1)
                    }
                    .padding(11)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(palette.warningSoft, in: RoundedRectangle(cornerRadius: 12, style: .continuous))

                    RDGlassContainer(spacing: 10) {
                        Button {
                            onCopyUri()
                            copiedFeedback = true
                            Task { @MainActor in
                                try? await Task.sleep(nanoseconds: 2_000_000_000)
                                copiedFeedback = false
                            }
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: copiedFeedback ? "checkmark" : "doc.on.doc")
                                    .imageScale(.small)
                                Text(copiedFeedback ? "已复制组网口令" : "复制组网口令")
                                    .font(.subheadline.weight(.semibold))
                            }
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassProminentButton(tint: copiedFeedback ? palette.ready : palette.accent)
                        .controlSize(.regular)
                    }
                }
                .padding(20)
            }
            .background(palette.groupedBackground.ignoresSafeArea())
            .navigationTitle("组网二维码")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("完成") { dismiss() }
                        .fontWeight(.semibold)
                }
            }
        }
        .presentationDetents([.large])
    }
}

// MARK: - QR Code Scanner Sheet

public struct DirectP2PQRScannerSheet: View {
    @Environment(\.palette) private var palette
    @Environment(\.dismiss) private var dismiss

    /// Returns `nil` when the scanned URI was valid and imported; returns an error description otherwise.
    public let onScannedUri: @MainActor (String) -> String?
    public let onFallbackToPaste: @MainActor () -> Void

    @State private var authorizationStatus: AVAuthorizationStatus = AVCaptureDevice.authorizationStatus(for: .video)
    @State private var cameraAvailable: Bool = AVCaptureDevice.default(for: .video) != nil
    @State private var torchEnabled: Bool = false
    @State private var hasTorch: Bool = AVCaptureDevice.default(for: .video)?.hasTorch ?? false
    @State private var scanErrorMessage: String?
    @State private var isScannerPaused: Bool = false
    @State private var errorCooldownTask: Task<Void, Never>?
    @State private var selectedPhotoItem: PhotosPickerItem?
    @State private var isDecodingPhoto: Bool = false

    public init(
        onScannedUri: @escaping @MainActor (String) -> String?,
        onFallbackToPaste: @escaping @MainActor () -> Void
    ) {
        self.onScannedUri = onScannedUri
        self.onFallbackToPaste = onFallbackToPaste
    }

    public var body: some View {
        NavigationStack {
            Group {
                if !cameraAvailable {
                    cameraUnavailableFallback(
                        title: "当前设备无可用相机",
                        message: "无法开启摄像头扫码，您可以直接复制另一台设备的组网口令并粘贴导入。"
                    )
                } else {
                    switch authorizationStatus {
                    case .authorized:
                        liveScannerContent
                    case .notDetermined:
                        requestingPermissionView
                    case .denied, .restricted:
                        cameraUnavailableFallback(
                            title: "未获得相机权限",
                            message: "请在系统设置中允许 RemoteDesk 访问相机以扫描 P2P 组网二维码，或直接改为粘贴组网口令导入。",
                            showOpenSettings: true
                        )
                    @unknown default:
                        cameraUnavailableFallback(
                            title: "无法访问相机",
                            message: "您可以改为粘贴组网口令导入配置。"
                        )
                    }
                }
            }
            .navigationTitle("扫码加入组网")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消") { dismiss() }
                }
                ToolbarItemGroup(placement: .topBarTrailing) {
                    PhotosPicker(selection: $selectedPhotoItem, matching: .images) {
                        Image(systemName: "photo.on.rectangle")
                    }
                    .accessibilityLabel("从相册识别二维码")

                    if cameraAvailable && authorizationStatus == .authorized && hasTorch {
                        Button {
                            torchEnabled.toggle()
                        } label: {
                            Image(systemName: torchEnabled ? "flashlight.on.fill" : "flashlight.off.fill")
                        }
                        .accessibilityLabel(torchEnabled ? "关闭手电筒" : "开启手电筒")
                    }
                }
            }
        }
        .onChange(of: selectedPhotoItem) { newItem in
            guard let newItem else { return }
            selectedPhotoItem = nil
            Task { @MainActor in
                await decodeQRCodeFromPickedPhoto(newItem)
            }
        }
        .onAppear {
            refreshCameraState()
        }
        .onDisappear {
            errorCooldownTask?.cancel()
            errorCooldownTask = nil
            torchEnabled = false
        }
    }

    private var requestingPermissionView: some View {
        VStack(spacing: 14) {
            ProgressView()
                .controlSize(.large)
            Text("正在请求相机权限…")
                .font(.subheadline)
                .foregroundStyle(palette.muted)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(palette.groupedBackground.ignoresSafeArea())
        .task {
            let granted = await AVCaptureDevice.requestAccess(for: .video)
            authorizationStatus = granted ? .authorized : .denied
            cameraAvailable = AVCaptureDevice.default(for: .video) != nil
            hasTorch = AVCaptureDevice.default(for: .video)?.hasTorch ?? false
        }
    }

    private var liveScannerContent: some View {
        ZStack {
            DirectP2PQRScannerCameraView(
                torchEnabled: torchEnabled,
                isPaused: isScannerPaused,
                onCodeDetected: { rawValue in
                    handleDetectedCode(rawValue)
                },
                onCameraSetupFailed: { reason in
                    cameraAvailable = false
                    scanErrorMessage = reason
                }
            )
            .ignoresSafeArea()

            // Viewfinder Overlay
            VStack(spacing: 20) {
                Spacer()

                ZStack {
                    RoundedRectangle(cornerRadius: 24, style: .continuous)
                        .strokeBorder(
                            scanErrorMessage == nil ? Color.white.opacity(0.92) : Color(uiColor: .systemOrange),
                            lineWidth: 2.5
                        )
                        .frame(width: 248, height: 248)
                        .background(Color.clear)

                    VStack {
                        HStack {
                            reticleCorner(rotation: 0)
                            Spacer()
                            reticleCorner(rotation: 90)
                        }
                        Spacer()
                        HStack {
                            reticleCorner(rotation: 270)
                            Spacer()
                            reticleCorner(rotation: 180)
                        }
                    }
                    .frame(width: 248, height: 248)
                }

                VStack(spacing: 10) {
                    if let error = scanErrorMessage {
                        HStack(spacing: 6) {
                            Image(systemName: "exclamationmark.triangle.fill")
                                .foregroundStyle(Color(uiColor: .systemOrange))
                            Text(error)
                                .font(.footnote.weight(.medium))
                                .foregroundStyle(.white)
                                .multilineTextAlignment(.center)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 9)
                        .background(Color.black.opacity(0.76), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
                        .padding(.horizontal, 24)
                    } else {
                        Text("将另一台设备的 RemoteDesk 组网二维码放入框内")
                            .font(.subheadline.weight(.medium))
                            .foregroundStyle(.white)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 8)
                            .background(Color.black.opacity(0.55), in: Capsule(style: .continuous))
                    }

                    HStack(spacing: 10) {
                        PhotosPicker(selection: $selectedPhotoItem, matching: .images) {
                            HStack(spacing: 6) {
                                if isDecodingPhoto {
                                    ProgressView()
                                        .controlSize(.small)
                                        .tint(.white)
                                } else {
                                    Image(systemName: "photo")
                                        .imageScale(.small)
                                }
                                Text("从相册识图")
                                    .font(.subheadline.weight(.semibold))
                            }
                            .foregroundStyle(.white)
                            .padding(.horizontal, 16)
                            .padding(.vertical, 10)
                            .background(Color.black.opacity(0.62), in: Capsule(style: .continuous))
                            .overlay(Capsule(style: .continuous).strokeBorder(Color.white.opacity(0.24), lineWidth: 0.8))
                        }

                        Button {
                            dismiss()
                            onFallbackToPaste()
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: "doc.on.clipboard")
                                    .imageScale(.small)
                                Text("粘贴口令")
                                    .font(.subheadline.weight(.semibold))
                            }
                            .foregroundStyle(.white)
                            .padding(.horizontal, 16)
                            .padding(.vertical, 10)
                            .background(Color.black.opacity(0.62), in: Capsule(style: .continuous))
                            .overlay(Capsule(style: .continuous).strokeBorder(Color.white.opacity(0.24), lineWidth: 0.8))
                        }
                        .buttonStyle(.plain)
                    }
                }

                Spacer()
            }
            .padding(.bottom, 24)
        }
        .background(Color.black.ignoresSafeArea())
    }

    private func reticleCorner(rotation: Double) -> some View {
        Path { path in
            path.move(to: CGPoint(x: 0, y: 20))
            path.addLine(to: CGPoint(x: 0, y: 0))
            path.addLine(to: CGPoint(x: 20, y: 0))
        }
        .stroke(Color(uiColor: .systemBlue), style: StrokeStyle(lineWidth: 4, lineCap: .round, lineJoin: .round))
        .frame(width: 22, height: 22)
        .rotationEffect(.degrees(rotation))
        .padding(8)
    }

    private func cameraUnavailableFallback(
        title: String,
        message: String,
        showOpenSettings: Bool = false
    ) -> some View {
        VStack(spacing: 16) {
            RDIconWell(systemName: "camera.viewfinder", tint: palette.warning, size: 56)

            Text(title)
                .font(.title3.weight(.semibold))
                .foregroundStyle(palette.ink)

            Text(message)
                .font(.subheadline)
                .foregroundStyle(palette.muted)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 20)

            RDGlassContainer(spacing: 10) {
                VStack(spacing: 10) {
                    PhotosPicker(selection: $selectedPhotoItem, matching: .images) {
                        HStack(spacing: 6) {
                            if isDecodingPhoto {
                                ProgressView()
                                    .controlSize(.small)
                            } else {
                                Image(systemName: "photo")
                                    .imageScale(.small)
                            }
                            Text("从相册选择二维码图片")
                                .font(.subheadline.weight(.semibold))
                        }
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassProminentButton(tint: palette.accent)
                    .controlSize(.regular)

                    Button {
                        dismiss()
                        onFallbackToPaste()
                    } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "doc.on.clipboard")
                                .imageScale(.small)
                            Text("粘贴组网口令导入")
                                .font(.subheadline.weight(.semibold))
                        }
                        .frame(maxWidth: .infinity)
                    }
                    .rdGlassButton(tint: palette.accent)
                    .controlSize(.regular)

                    if let error = scanErrorMessage {
                        Text(error)
                            .font(.caption)
                            .foregroundStyle(palette.danger)
                            .multilineTextAlignment(.center)
                    }

                    if showOpenSettings, let settingsURL = URL(string: UIApplication.openSettingsURLString) {
                        Button {
                            UIApplication.shared.open(settingsURL)
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: "gearshape")
                                    .imageScale(.small)
                                Text("前往系统设置开启相机")
                                    .font(.subheadline.weight(.medium))
                            }
                            .frame(maxWidth: .infinity)
                        }
                        .rdGlassButton()
                        .controlSize(.regular)
                    }
                }
            }
            .padding(.horizontal, 24)
            .padding(.top, 4)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(palette.groupedBackground.ignoresSafeArea())
    }

    private func refreshCameraState() {
        authorizationStatus = AVCaptureDevice.authorizationStatus(for: .video)
        let device = AVCaptureDevice.default(for: .video)
        cameraAvailable = device != nil
        hasTorch = device?.hasTorch ?? false
    }

    @MainActor
    private func decodeQRCodeFromPickedPhoto(_ item: PhotosPickerItem) async {
        isDecodingPhoto = true
        defer { isDecodingPhoto = false }

        guard let data = try? await item.loadTransferable(type: Data.self),
              let image = UIImage(data: data) else {
            showTransientScanError("无法读取所选图片，请重新选择。")
            return
        }

        guard let decoded = DirectP2PQRCodeGenerator.decodeQRCode(from: image) else {
            showTransientScanError("未在图片中识别到有效二维码，请换一张更清晰的二维码图片。")
            return
        }

        handleDetectedCode(decoded)
    }

    @MainActor
    private func showTransientScanError(_ message: String) {
        let haptic = UINotificationFeedbackGenerator()
        haptic.notificationOccurred(.warning)
        scanErrorMessage = message
        errorCooldownTask?.cancel()
        errorCooldownTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 2_400_000_000)
            guard !Task.isCancelled else { return }
            scanErrorMessage = nil
            isScannerPaused = false
        }
    }

    @MainActor
    private func handleDetectedCode(_ rawValue: String) {
        guard !isScannerPaused else { return }
        isScannerPaused = true

        let haptic = UINotificationFeedbackGenerator()
        if let err = onScannedUri(rawValue) {
            haptic.notificationOccurred(.warning)
            scanErrorMessage = err
            errorCooldownTask?.cancel()
            errorCooldownTask = Task { @MainActor in
                try? await Task.sleep(nanoseconds: 1_800_000_000)
                guard !Task.isCancelled else { return }
                scanErrorMessage = nil
                isScannerPaused = false
            }
        } else {
            haptic.notificationOccurred(.success)
            dismiss()
        }
    }
}

// MARK: - AVFoundation Camera Capture Bridge

private struct DirectP2PQRScannerCameraView: UIViewControllerRepresentable {
    let torchEnabled: Bool
    let isPaused: Bool
    let onCodeDetected: @MainActor (String) -> Void
    let onCameraSetupFailed: @MainActor (String) -> Void

    func makeUIViewController(context: Context) -> QRScannerCameraViewController {
        let vc = QRScannerCameraViewController()
        vc.onCodeDetected = onCodeDetected
        vc.onCameraSetupFailed = onCameraSetupFailed
        return vc
    }

    func updateUIViewController(_ uiViewController: QRScannerCameraViewController, context: Context) {
        uiViewController.onCodeDetected = onCodeDetected
        uiViewController.onCameraSetupFailed = onCameraSetupFailed
        uiViewController.setPaused(isPaused)
        uiViewController.setTorchEnabled(torchEnabled)
    }

    static func dismantleUIViewController(_ uiViewController: QRScannerCameraViewController, coordinator: ()) {
        uiViewController.stopCaptureSession()
    }
}

private final class QRScannerSessionBox: @unchecked Sendable {
    let queue = DispatchQueue(label: "com.remotedesk.ios.directp2p.qrscanner")
    let captureSession = AVCaptureSession()
    private let lock = NSLock()
    private var _isConfigured = false
    private var _isPaused = false

    var isConfigured: Bool {
        get { lock.lock(); defer { lock.unlock() }; return _isConfigured }
        set { lock.lock(); defer { lock.unlock() }; _isConfigured = newValue }
    }

    var isPaused: Bool {
        get { lock.lock(); defer { lock.unlock() }; return _isPaused }
        set { lock.lock(); defer { lock.unlock() }; _isPaused = newValue }
    }
}

private final class QRScannerCameraViewController: UIViewController, AVCaptureMetadataOutputObjectsDelegate {
    var onCodeDetected: (@MainActor (String) -> Void)?
    var onCameraSetupFailed: (@MainActor (String) -> Void)?

    private nonisolated let box = QRScannerSessionBox()
    private var previewLayer: AVCaptureVideoPreviewLayer?

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black

        let layer = AVCaptureVideoPreviewLayer(session: box.captureSession)
        layer.videoGravity = .resizeAspectFill
        layer.frame = view.bounds
        view.layer.addSublayer(layer)
        previewLayer = layer

        configureAndStartSession()
    }

    override func viewDidLayoutSubviews() {
        super.viewDidLayoutSubviews()
        previewLayer?.frame = view.bounds
        updatePreviewOrientation()
    }

    override func viewWillAppear(_ animated: Bool) {
        super.viewWillAppear(animated)
        let box = self.box
        box.queue.async {
            guard box.isConfigured, !box.captureSession.isRunning else { return }
            box.captureSession.startRunning()
        }
    }

    override func viewWillDisappear(_ animated: Bool) {
        super.viewWillDisappear(animated)
        setTorchEnabled(false)
        stopCaptureSession()
    }

    func setPaused(_ paused: Bool) {
        box.isPaused = paused
    }

    func setTorchEnabled(_ enabled: Bool) {
        box.queue.async {
            guard let device = AVCaptureDevice.default(for: .video), device.hasTorch else { return }
            do {
                try device.lockForConfiguration()
                device.torchMode = enabled ? .on : .off
                device.unlockForConfiguration()
            } catch {
                // Ignore transient torch lock errors.
            }
        }
    }

    func stopCaptureSession() {
        let box = self.box
        box.queue.async {
            guard box.captureSession.isRunning else { return }
            box.captureSession.stopRunning()
        }
    }

    private func configureAndStartSession() {
        let box = self.box
        box.queue.async { [weak self] in
            guard let self else { return }
            guard let videoDevice = AVCaptureDevice.default(for: .video) else {
                Task { @MainActor [weak self] in
                    self?.onCameraSetupFailed?("未检测到可用摄像头。")
                }
                return
            }

            do {
                let videoInput = try AVCaptureDeviceInput(device: videoDevice)
                box.captureSession.beginConfiguration()
                defer { box.captureSession.commitConfiguration() }

                guard box.captureSession.canAddInput(videoInput) else {
                    Task { @MainActor [weak self] in
                        self?.onCameraSetupFailed?("无法初始化摄像头输入。")
                    }
                    return
                }
                box.captureSession.addInput(videoInput)

                let metadataOutput = AVCaptureMetadataOutput()
                guard box.captureSession.canAddOutput(metadataOutput) else {
                    Task { @MainActor [weak self] in
                        self?.onCameraSetupFailed?("无法初始化二维码识别输出。")
                    }
                    return
                }
                box.captureSession.addOutput(metadataOutput)
                metadataOutput.setMetadataObjectsDelegate(self, queue: box.queue)
                if metadataOutput.availableMetadataObjectTypes.contains(.qr) {
                    metadataOutput.metadataObjectTypes = [.qr]
                }
                box.isConfigured = true
            } catch {
                let msg = error.localizedDescription
                Task { @MainActor [weak self] in
                    self?.onCameraSetupFailed?("相机启动失败：\(msg)")
                }
                return
            }

            box.captureSession.startRunning()
            Task { @MainActor [weak self] in
                self?.updatePreviewOrientation()
            }
        }
    }

    private func updatePreviewOrientation() {
        guard let connection = previewLayer?.connection else { return }
        let orientation = view.window?.windowScene?.interfaceOrientation ?? .portrait
        if #available(iOS 17.0, *) {
            let angle: CGFloat
            switch orientation {
            case .landscapeLeft: angle = 180
            case .landscapeRight: angle = 0
            case .portraitUpsideDown: angle = 270
            default: angle = 90
            }
            if connection.isVideoRotationAngleSupported(angle) {
                connection.videoRotationAngle = angle
            }
        } else if connection.isVideoOrientationSupported {
            switch orientation {
            case .landscapeLeft: connection.videoOrientation = .landscapeLeft
            case .landscapeRight: connection.videoOrientation = .landscapeRight
            case .portraitUpsideDown: connection.videoOrientation = .portraitUpsideDown
            default: connection.videoOrientation = .portrait
            }
        }
    }

    nonisolated func metadataOutput(
        _ output: AVCaptureMetadataOutput,
        didOutput metadataObjects: [AVMetadataObject],
        from connection: AVCaptureConnection
    ) {
        guard !box.isPaused else { return }
        guard let readable = metadataObjects.first as? AVMetadataMachineReadableCodeObject,
              readable.type == .qr,
              let raw = readable.stringValue,
              !raw.isEmpty else {
            return
        }

        Task { @MainActor [weak self] in
            self?.onCodeDetected?(raw)
        }
    }
}
