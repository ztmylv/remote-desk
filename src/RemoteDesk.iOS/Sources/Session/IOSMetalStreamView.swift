import SwiftUI
import UIKit
import Metal
import MetalKit
import CoreGraphics
import CoreVideo
import RemoteDeskCore

// MARK: - Touch Interaction Mode

/// Alias to the shared pure-Swift `MobileTouchMode` in `RemoteDeskCore`.
/// Preserves persisted `rawValue`s (`"directTouch"` / `"trackpad"`) while unifying
/// display names (`"平板触控"` / `"触控板"`) across iOS and Android.
public typealias IOSTouchMode = MobileTouchMode

// MARK: - Runtime Metal Shader Source (BGRA8Unorm + AMD FidelityFX CAS + Zoom/Pan Quad)

private let kIOSMetalCasShaderSource = """
#include <metal_stdlib>
using namespace metal;

struct VertexOut {
    float4 position [[position]];
    float2 texCoord;
};

struct VertexUniforms {
    float2 scale;
    float2 offset;
};

struct CasUniforms {
    float sharpness;
    float invTexW;
    float invTexH;
    float isFullRange;
};

vertex VertexOut rd_fullscreen_vertex(
    uint vid [[vertex_id]],
    constant VertexUniforms& vu [[buffer(0)]]
) {
    constexpr float2 corners[4] = {
        float2(-1.0, -1.0),
        float2( 1.0, -1.0),
        float2(-1.0,  1.0),
        float2( 1.0,  1.0)
    };
    constexpr float2 uvs[4] = {
        float2(0.0, 1.0),
        float2(1.0, 1.0),
        float2(0.0, 0.0),
        float2(1.0, 0.0)
    };
    VertexOut out;
    out.position = float4(vu.offset + corners[vid] * vu.scale, 0.0, 1.0);
    out.texCoord = uvs[vid];
    return out;
}

fragment float4 rd_cas_fragment(
    VertexOut in [[stage_in]],
    texture2d<float> frameTex [[texture(0)]],
    constant CasUniforms& u [[buffer(0)]]
) {
    constexpr sampler s(mag_filter::linear, min_filter::linear, address::clamp_to_edge);
    float3 e = frameTex.sample(s, in.texCoord).rgb;
    float sharp = clamp(u.sharpness, 0.0, 1.0);
    if (sharp <= 0.001) {
        return float4(e, 1.0);
    }

    float2 d = float2(u.invTexW, u.invTexH);
    float3 b = frameTex.sample(s, in.texCoord + float2( 0.0, -d.y)).rgb;
    float3 dL = frameTex.sample(s, in.texCoord + float2(-d.x,  0.0)).rgb;
    float3 f = frameTex.sample(s, in.texCoord + float2( d.x,  0.0)).rgb;
    float3 h = frameTex.sample(s, in.texCoord + float2( 0.0,  d.y)).rgb;

    // FidelityFX CAS adaptive contrast sharpening weight
    float3 mn = min(min(min(dL, e), min(f, b)), h);
    float3 mx = max(max(max(dL, e), max(f, b)), h);
    float3 invMx = 1.0 / max(mx, float3(1e-5));
    float3 amp = saturate(min(mn, 1.0 - mx) * invMx);
    amp = sqrt(amp);

    float peak = -1.0 / mix(8.0, 5.0, sharp);
    float3 w = amp * peak;
    float3 rcpWeight = 1.0 / (1.0 + 4.0 * w);
    float3 outColor = saturate((e + (b + dL + f + h) * w) * rcpWeight);
    return float4(outColor, 1.0);
}

inline float3 rd_nv12_sample_rgb(
    texture2d<float> yTex,
    texture2d<float> uvTex,
    sampler s,
    float2 uv,
    float isFullRange
) {
    float yRaw = yTex.sample(s, uv).r;
    float2 uvRaw = uvTex.sample(s, uv).rg;
    float y;
    float cb;
    float cr;
    if (isFullRange > 0.5) {
        y = yRaw;
        cb = uvRaw.x - 0.5;
        cr = uvRaw.y - 0.5;
    } else {
        y = (yRaw - (16.0 / 255.0)) * (255.0 / 219.0);
        cb = (uvRaw.x - (128.0 / 255.0)) * (255.0 / 224.0);
        cr = (uvRaw.y - (128.0 / 255.0)) * (255.0 / 224.0);
    }
    float r = y + 1.5748 * cr;
    float g = y - 0.187324 * cb - 0.468124 * cr;
    float b = y + 1.8556 * cb;
    return saturate(float3(r, g, b));
}

fragment float4 rd_nv12_cas_fragment(
    VertexOut in [[stage_in]],
    texture2d<float> yTex [[texture(0)]],
    texture2d<float> uvTex [[texture(1)]],
    constant CasUniforms& u [[buffer(0)]]
) {
    constexpr sampler s(mag_filter::linear, min_filter::linear, address::clamp_to_edge);
    float3 e = rd_nv12_sample_rgb(yTex, uvTex, s, in.texCoord, u.isFullRange);
    float sharp = clamp(u.sharpness, 0.0, 1.0);
    if (sharp <= 0.001) {
        return float4(e, 1.0);
    }

    float2 d = float2(u.invTexW, u.invTexH);
    float3 b = rd_nv12_sample_rgb(yTex, uvTex, s, in.texCoord + float2( 0.0, -d.y), u.isFullRange);
    float3 dL = rd_nv12_sample_rgb(yTex, uvTex, s, in.texCoord + float2(-d.x,  0.0), u.isFullRange);
    float3 f = rd_nv12_sample_rgb(yTex, uvTex, s, in.texCoord + float2( d.x,  0.0), u.isFullRange);
    float3 h = rd_nv12_sample_rgb(yTex, uvTex, s, in.texCoord + float2( 0.0,  d.y), u.isFullRange);

    float3 mn = min(min(min(dL, e), min(f, b)), h);
    float3 mx = max(max(max(dL, e), max(f, b)), h);
    float3 invMx = 1.0 / max(mx, float3(1e-5));
    float3 amp = saturate(min(mn, 1.0 - mx) * invMx);
    amp = sqrt(amp);

    float peak = -1.0 / mix(8.0, 5.0, sharp);
    float3 w = amp * peak;
    float3 rcpWeight = 1.0 / (1.0 + 4.0 * w);
    float3 outColor = saturate((e + (b + dL + f + h) * w) * rcpWeight);
    return float4(outColor, 1.0);
}
"""

private struct IOSVertexUniforms {
    var scaleX: Float
    var scaleY: Float
    var offsetX: Float
    var offsetY: Float
}

private struct IOSCasUniforms {
    var sharpness: Float
    var invTexW: Float
    var invTexH: Float
    var isFullRange: Float
}

// MARK: - Hidden IME Proxy UITextField

private final class RemoteImeTextField: UITextField {
    var onDeleteBackwardEmpty: (() -> Void)?

    override func deleteBackward() {
        let hasMarked = markedTextRange != nil
        let currentText = text ?? ""
        if !hasMarked && currentText.count <= 1 {
            onDeleteBackwardEmpty?()
            text = " "
            return
        }
        super.deleteBackward()
    }
}

// MARK: - Weak CADisplayLink Proxy (avoids retain cycle during inertia scrolling)

private final class InertiaDisplayLinkProxy: NSObject {
    weak var target: IOSMetalStreamUIView?

    init(target: IOSMetalStreamUIView) {
        self.target = target
    }

    @objc func handleTick(_ link: CADisplayLink) {
        target?.handleInertiaDisplayLinkTick(link)
    }
}

// MARK: - Native UIKit MTKView + Tablet Touch / Trackpad / IME / Hardware Keyboard

public final class IOSMetalStreamUIView: MTKView, MTKViewDelegate, UITextFieldDelegate {
    public weak var session: NativeStreamSession? {
        didSet {
            if oldValue !== session {
                cancelActiveTouchInteraction(releasingOn: oldValue)
            }
            lastCopiedFrameIndex = 0
            needsRedraw = true
            if session == nil {
                hasValidFrame = false
                activeYTexture = nil
                activeUvTexture = nil
                activeYCvTex = nil
                activeUvCvTex = nil
                isNv12Frame = false
                videoTexWidth = 0
                videoTexHeight = 0
            }
        }
    }

    public var streamWidth: Int = 1920 {
        didSet { syncEngineGeometry() }
    }
    public var streamHeight: Int = 1080 {
        didSet { syncEngineGeometry() }
    }
    public var sharpeningNormalized: Float = 0.30 {
        didSet { needsRedraw = true }
    }

    public var touchMode: IOSTouchMode = .directTouch {
        didSet {
            if oldValue != touchMode {
                let actions = gestureEngine.setTouchMode(touchMode)
                touchIdMap.removeAll(keepingCapacity: true)
                executeTouchActions(actions, on: session)
            }
            updateVirtualCursorVisibility()
        }
    }
    public var trackpadSensitivity: CGFloat = 1.25 {
        didSet {
            gestureEngine.trackpadSensitivity = Double(trackpadSensitivity)
        }
    }
    public var stickyModifiers: IOSStickyModifiers = IOSStickyModifiers()

    public var onZoomChanged: ((CGFloat) -> Void)?
    public var onImeActiveChanged: ((Bool) -> Void)?
    public var onStickyModifiersConsumed: ((IOSStickyModifiers) -> Void)?
    public var onRequestShortcutPanel: (() -> Void)?

    // Metal pipeline
    private var commandQueue: MTLCommandQueue?
    private var pipelineState: MTLRenderPipelineState?
    private var nv12PipelineState: MTLRenderPipelineState?
    private var textureCache: CVMetalTextureCache?
    private var videoTexture: MTLTexture?
    private var activeYTexture: MTLTexture?
    private var activeUvTexture: MTLTexture?
    private var activeYCvTex: CVMetalTexture?
    private var activeUvCvTex: CVMetalTexture?
    private var activeIsFullRange: Bool = true
    private var isNv12Frame: Bool = false
    private var videoTexWidth: Int = 0
    private var videoTexHeight: Int = 0
    private var stagingBGRA: [UInt8] = []
    private var lastCopiedFrameIndex: UInt64 = 0
    private var hasValidFrame: Bool = false
    private var needsRedraw: Bool = true

    // Viewport zoom & pan (backed by pure-Swift gesture engine)
    public var zoomScale: CGFloat { CGFloat(gestureEngine.viewport.zoomScale) }
    public var panOffset: CGSize { CGSize(width: gestureEngine.viewport.panX, height: gestureEngine.viewport.panY) }

    // Unified pure-Swift touch gesture state machine & inertia driver
    private let gestureEngine = MobileTouchGestureEngine(touchMode: .directTouch, trackpadSensitivity: 1.25)
    private var touchIdMap: [ObjectIdentifier: UInt64] = [:]
    private var nextTouchPointerId: UInt64 = 1
    private var longPressWorkItem: DispatchWorkItem?
    private var inertiaDisplayLink: CADisplayLink?
    private var lastInertiaTimestamp: CFTimeInterval = 0

    // Visual feedback & haptics
    private let virtualCursorLayer = CAShapeLayer()
    private let dragIndicatorLayer = CAShapeLayer()
    private let lightHaptic = UIImpactFeedbackGenerator(style: .light)
    private let mediumHaptic = UIImpactFeedbackGenerator(style: .medium)

    private enum DragIndicatorStyle {
        case longPressReady
        case dragging
    }

    // Software IME keyboard proxy
    private let imeField = RemoteImeTextField(frame: CGRect(x: -20, y: -20, width: 2, height: 2))
    private static let sentinelPrefix = " "
    private var isResettingImeText = false

    public init(frame frameRect: CGRect) {
        let mtlDevice = MTLCreateSystemDefaultDevice()
        super.init(frame: frameRect, device: mtlDevice)
        configureMetal()
        configureVirtualCursorOverlay()
        configureDragIndicatorOverlay()
        configureImeProxy()
    }

    deinit {
        longPressWorkItem?.cancel()
        inertiaDisplayLink?.invalidate()
    }

    @available(*, unavailable)
    public required init(coder: NSCoder) {
        fatalError("init(coder:) not supported")
    }

    public override var canBecomeFirstResponder: Bool { true }

    public override func willMove(toWindow newWindow: UIWindow?) {
        super.willMove(toWindow: newWindow)
        if newWindow == nil {
            cancelActiveTouchInteraction()
        }
    }

    public override func layoutSubviews() {
        super.layoutSubviews()
        syncEngineGeometry()
        needsRedraw = true
    }

    private func configureMetal() {
        backgroundColor = .black
        clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 1)
        colorPixelFormat = .bgra8Unorm
        framebufferOnly = true
        enableSetNeedsDisplay = false
        isPaused = false
        preferredFramesPerSecond = 120
        isMultipleTouchEnabled = true
        delegate = self

        guard let dev = device else { return }
        commandQueue = dev.makeCommandQueue()
        var cache: CVMetalTextureCache?
        if CVMetalTextureCacheCreate(kCFAllocatorDefault, nil, dev, nil, &cache) == kCVReturnSuccess {
            textureCache = cache
        }

        do {
            let library = try dev.makeLibrary(source: kIOSMetalCasShaderSource, options: nil)
            if let vFn = library.makeFunction(name: "rd_fullscreen_vertex"),
               let fFn = library.makeFunction(name: "rd_cas_fragment") {
                let desc = MTLRenderPipelineDescriptor()
                desc.vertexFunction = vFn
                desc.fragmentFunction = fFn
                desc.colorAttachments[0].pixelFormat = colorPixelFormat
                pipelineState = try dev.makeRenderPipelineState(descriptor: desc)
            }
            if let vFn = library.makeFunction(name: "rd_fullscreen_vertex"),
               let nv12Fn = library.makeFunction(name: "rd_nv12_cas_fragment") {
                let nv12Desc = MTLRenderPipelineDescriptor()
                nv12Desc.vertexFunction = vFn
                nv12Desc.fragmentFunction = nv12Fn
                nv12Desc.colorAttachments[0].pixelFormat = colorPixelFormat
                nv12PipelineState = try dev.makeRenderPipelineState(descriptor: nv12Desc)
            }
        } catch {
            pipelineState = nil
            nv12PipelineState = nil
        }
    }

    private func configureVirtualCursorOverlay() {
        let arrow = UIBezierPath()
        arrow.move(to: CGPoint(x: 0, y: 0))
        arrow.addLine(to: CGPoint(x: 0, y: 18))
        arrow.addLine(to: CGPoint(x: 4.5, y: 14))
        arrow.addLine(to: CGPoint(x: 8.2, y: 21))
        arrow.addLine(to: CGPoint(x: 10.6, y: 19.8))
        arrow.addLine(to: CGPoint(x: 7.0, y: 12.8))
        arrow.addLine(to: CGPoint(x: 12.5, y: 12.5))
        arrow.close()

        virtualCursorLayer.path = arrow.cgPath
        virtualCursorLayer.fillColor = UIColor.white.cgColor
        virtualCursorLayer.strokeColor = UIColor.black.cgColor
        virtualCursorLayer.lineWidth = 1.4
        virtualCursorLayer.shadowColor = UIColor.black.cgColor
        virtualCursorLayer.shadowOpacity = 0.45
        virtualCursorLayer.shadowRadius = 2.0
        virtualCursorLayer.shadowOffset = CGSize(width: 0, height: 1)
        virtualCursorLayer.bounds = CGRect(x: 0, y: 0, width: 14, height: 22)
        virtualCursorLayer.anchorPoint = CGPoint(x: 0, y: 0)
        layer.addSublayer(virtualCursorLayer)
        updateVirtualCursorVisibility()
    }

    private func configureDragIndicatorOverlay() {
        let size: CGFloat = 22
        dragIndicatorLayer.bounds = CGRect(x: 0, y: 0, width: size, height: size)
        dragIndicatorLayer.anchorPoint = CGPoint(x: 0.5, y: 0.5)
        dragIndicatorLayer.path = UIBezierPath(ovalIn: dragIndicatorLayer.bounds).cgPath
        dragIndicatorLayer.fillColor = UIColor.systemBlue.withAlphaComponent(0.22).cgColor
        dragIndicatorLayer.strokeColor = UIColor.white.withAlphaComponent(0.88).cgColor
        dragIndicatorLayer.lineWidth = 1.8
        dragIndicatorLayer.shadowColor = UIColor.black.cgColor
        dragIndicatorLayer.shadowOpacity = 0.35
        dragIndicatorLayer.shadowRadius = 3.0
        dragIndicatorLayer.shadowOffset = .zero
        dragIndicatorLayer.isHidden = true
        layer.addSublayer(dragIndicatorLayer)
    }

    private func configureImeProxy() {
        imeField.alpha = 0.01
        imeField.backgroundColor = .clear
        imeField.textColor = .clear
        imeField.tintColor = .clear
        imeField.autocorrectionType = .default
        imeField.autocapitalizationType = .none
        imeField.spellCheckingType = .no
        imeField.smartQuotesType = .no
        imeField.smartDashesType = .no
        imeField.returnKeyType = .default
        imeField.text = Self.sentinelPrefix
        imeField.delegate = self
        imeField.addTarget(self, action: #selector(imeEditingChanged), for: .editingChanged)
        imeField.addTarget(self, action: #selector(imeEditingDidEnd), for: .editingDidEnd)
        imeField.onDeleteBackwardEmpty = { [weak self] in
            self?.sendBackspaceKey()
        }
        imeField.inputAccessoryView = makeImeAccessoryToolbar()
        addSubview(imeField)
    }

    private func makeImeAccessoryToolbar() -> UIToolbar {
        let toolbar = UIToolbar(frame: CGRect(x: 0, y: 0, width: 320, height: 40))
        toolbar.barStyle = .black
        toolbar.isTranslucent = true
        toolbar.tintColor = .white

        let shortcutBtn = UIBarButtonItem(
            title: "快捷键盘",
            style: .plain,
            target: self,
            action: #selector(handleImeAccessorySwitchToShortcutPanel)
        )
        let flex = UIBarButtonItem(barButtonSystemItem: .flexibleSpace, target: nil, action: nil)
        let dismissBtn = UIBarButtonItem(
            title: "收起键盘",
            style: .done,
            target: self,
            action: #selector(handleImeAccessoryDismissKeyboard)
        )
        toolbar.items = [shortcutBtn, flex, dismissBtn]
        toolbar.sizeToFit()
        return toolbar
    }

    @objc private func handleImeAccessorySwitchToShortcutPanel() {
        onRequestShortcutPanel?()
    }

    @objc private func handleImeAccessoryDismissKeyboard() {
        setImeKeyboardVisible(false)
    }

    // MARK: - Public Controls

    public func currentPixelSize() -> (width: Int, height: Int) {
        let scale = window?.screen.scale ?? UIScreen.main.scale
        let w = max(1, Int((bounds.width * scale).rounded()))
        let h = max(1, Int((bounds.height * scale).rounded()))
        return (w, h)
    }

    public func resetZoom() {
        let actions = gestureEngine.resetZoom()
        executeTouchActions(actions, on: session)
    }

    public func setImeKeyboardVisible(_ visible: Bool) {
        if visible {
            imeField.text = Self.sentinelPrefix
            imeField.becomeFirstResponder()
            onImeActiveChanged?(true)
        } else {
            imeField.resignFirstResponder()
            becomeFirstResponder()
            onImeActiveChanged?(false)
        }
    }

    public func focusHardwareKeyboard() {
        if !imeField.isFirstResponder {
            becomeFirstResponder()
        }
    }

    // MARK: - MTKViewDelegate

    public func mtkView(_ view: MTKView, drawableSizeWillChange size: CGSize) {
        let w = max(1, Int(size.width.rounded()))
        let h = max(1, Int(size.height.rounded()))
        needsRedraw = true
        session?.resize(pixelWidth: w, pixelHeight: h)
        DispatchQueue.main.async { [weak self] in
            self?.syncEngineGeometry()
        }
    }

    public func draw(in view: MTKView) {
        let gotNewFrame = pullLatestFrameIfAvailable()
        if !gotNewFrame && !needsRedraw && hasValidFrame {
            return
        }

        guard let drawable = currentDrawable,
              let rpd = currentRenderPassDescriptor,
              let queue = commandQueue,
              let cmdBuf = queue.makeCommandBuffer(),
              let encoder = cmdBuf.makeRenderCommandEncoder(descriptor: rpd) else {
            return
        }

        if hasValidFrame, videoTexWidth > 0, videoTexHeight > 0 {
            let activePipeline: MTLRenderPipelineState?
            if isNv12Frame {
                activePipeline = (activeYTexture != nil && activeUvTexture != nil) ? nv12PipelineState : nil
            } else {
                activePipeline = (videoTexture != nil) ? pipelineState : nil
            }

            if let pipeline = activePipeline {
                let drawW = max(1, Int(drawableSize.width.rounded()))
                let drawH = max(1, Int(drawableSize.height.rounded()))
                encoder.setViewport(MTLViewport(
                    originX: 0,
                    originY: 0,
                    width: Double(drawW),
                    height: Double(drawH),
                    znear: 0.0,
                    zfar: 1.0
                ))
                encoder.setRenderPipelineState(pipeline)

                let hostW = bounds.width > 0 ? Double(bounds.width) : Double(drawW)
                let hostH = bounds.height > 0 ? Double(bounds.height) : Double(drawH)
                let uniforms = MobileViewportTransform.computeMetalVertexUniforms(
                    state: gestureEngine.viewport,
                    hostWidth: hostW,
                    hostHeight: hostH,
                    streamWidth: Double(max(1, videoTexWidth)),
                    streamHeight: Double(max(1, videoTexHeight))
                )
                var vUniforms = IOSVertexUniforms(
                    scaleX: uniforms.scaleX,
                    scaleY: uniforms.scaleY,
                    offsetX: uniforms.offsetX,
                    offsetY: uniforms.offsetY
                )
                encoder.setVertexBytes(&vUniforms, length: MemoryLayout<IOSVertexUniforms>.stride, index: 0)

                if isNv12Frame {
                    encoder.setFragmentTexture(activeYTexture, index: 0)
                    encoder.setFragmentTexture(activeUvTexture, index: 1)
                } else {
                    encoder.setFragmentTexture(videoTexture, index: 0)
                }
                var cUniforms = IOSCasUniforms(
                    sharpness: min(max(sharpeningNormalized, 0.0), 1.0),
                    invTexW: 1.0 / Float(max(1, videoTexWidth)),
                    invTexH: 1.0 / Float(max(1, videoTexHeight)),
                    isFullRange: activeIsFullRange ? 1.0 : 0.0
                )
                encoder.setFragmentBytes(&cUniforms, length: MemoryLayout<IOSCasUniforms>.stride, index: 0)
                encoder.drawPrimitives(type: .triangleStrip, vertexStart: 0, vertexCount: 4)
            }
        }

        encoder.endEncoding()
        cmdBuf.present(drawable)
        cmdBuf.commit()
        needsRedraw = false
    }

    @discardableResult
    private func pullLatestFrameIfAvailable() -> Bool {
        guard let session, session.isStarted, let dev = device else { return false }

        // Fast zero-copy path: bind VideoToolbox CVPixelBuffer directly via CVMetalTextureCache
        if let cache = textureCache,
           let acquired = session.acquireLatestPixelBuffer(after: lastCopiedFrameIndex) {
            let pb = acquired.pixelBuffer
            let info = acquired.info
            let w = CVPixelBufferGetWidth(pb)
            let h = CVPixelBufferGetHeight(pb)
            guard w > 0, h > 0 else { return false }

            let planeCount = CVPixelBufferGetPlaneCount(pb)
            if planeCount >= 2 {
                let yW = CVPixelBufferGetWidthOfPlane(pb, 0)
                let yH = CVPixelBufferGetHeightOfPlane(pb, 0)
                let uvW = CVPixelBufferGetWidthOfPlane(pb, 1)
                let uvH = CVPixelBufferGetHeightOfPlane(pb, 1)
                var yCvTex: CVMetalTexture?
                var uvCvTex: CVMetalTexture?
                let rcY = CVMetalTextureCacheCreateTextureFromImage(
                    kCFAllocatorDefault,
                    cache,
                    pb,
                    nil,
                    .r8Unorm,
                    yW,
                    yH,
                    0,
                    &yCvTex
                )
                let rcUv = CVMetalTextureCacheCreateTextureFromImage(
                    kCFAllocatorDefault,
                    cache,
                    pb,
                    nil,
                    .rg8Unorm,
                    uvW,
                    uvH,
                    1,
                    &uvCvTex
                )
                if rcY == kCVReturnSuccess, rcUv == kCVReturnSuccess,
                   let yCv = yCvTex, let uvCv = uvCvTex,
                   let yMtl = CVMetalTextureGetTexture(yCv),
                   let uvMtl = CVMetalTextureGetTexture(uvCv) {
                    activeYCvTex = yCv
                    activeUvCvTex = uvCv
                    activeYTexture = yMtl
                    activeUvTexture = uvMtl
                    videoTexture = nil
                    isNv12Frame = true
                    activeIsFullRange = CVPixelBufferGetPixelFormatType(pb) == kCVPixelFormatType_420YpCbCr8BiPlanarFullRange
                    updateStreamDimensionsIfNeeded(w: w, h: h)
                    lastCopiedFrameIndex = info.frameIndex
                    hasValidFrame = true
                    needsRedraw = true
                    return true
                }
            } else {
                var bgraCvTex: CVMetalTexture?
                let rc = CVMetalTextureCacheCreateTextureFromImage(
                    kCFAllocatorDefault,
                    cache,
                    pb,
                    nil,
                    .bgra8Unorm,
                    w,
                    h,
                    0,
                    &bgraCvTex
                )
                if rc == kCVReturnSuccess,
                   let cv = bgraCvTex,
                   let mtl = CVMetalTextureGetTexture(cv) {
                    activeYCvTex = cv
                    activeUvCvTex = nil
                    activeYTexture = nil
                    activeUvTexture = nil
                    videoTexture = mtl
                    isNv12Frame = false
                    updateStreamDimensionsIfNeeded(w: w, h: h)
                    lastCopiedFrameIndex = info.frameIndex
                    hasValidFrame = true
                    needsRedraw = true
                    return true
                }
            }
        }

        // Legacy BGRA copy fallback (only used if zero-copy symbol is unavailable)
        let targetW = max(streamWidth, videoTexWidth > 0 ? videoTexWidth : 1920)
        let targetH = max(streamHeight, videoTexHeight > 0 ? videoTexHeight : 1080)
        let minCap = max(targetW * targetH * 4, 3840 * 2160 * 4)
        if stagingBGRA.count < minCap {
            stagingBGRA = [UInt8](repeating: 0, count: minCap)
        }

        let (copied, info) = stagingBGRA.withUnsafeMutableBufferPointer { buf -> (Int32, VideoFrameInfo) in
            guard let base = buf.baseAddress else { return (0, VideoFrameInfo()) }
            return session.copyLatestFrame(
                lastSeenFrameIndex: lastCopiedFrameIndex,
                destinationBGRA: base,
                capacityBytes: Int32(min(buf.count, Int(Int32.max)))
            )
        }

        guard copied > 0, info.width > 0, info.height > 0, info.frameIndex != lastCopiedFrameIndex else {
            return false
        }

        let w = Int(info.width)
        let h = Int(info.height)
        let strideBytes = info.stride > 0 ? Int(info.stride) : (w * 4)
        guard strideBytes * h <= stagingBGRA.count else { return false }

        if videoTexture == nil || isNv12Frame || videoTexWidth != w || videoTexHeight != h {
            let desc = MTLTextureDescriptor.texture2DDescriptor(
                pixelFormat: .bgra8Unorm,
                width: w,
                height: h,
                mipmapped: false
            )
            desc.usage = [.shaderRead]
            videoTexture = dev.makeTexture(descriptor: desc)
            isNv12Frame = false
            activeYTexture = nil
            activeUvTexture = nil
            activeYCvTex = nil
            activeUvCvTex = nil
            updateStreamDimensionsIfNeeded(w: w, h: h)
        }

        if let tex = videoTexture {
            stagingBGRA.withUnsafeBytes { raw in
                guard let base = raw.baseAddress else { return }
                tex.replace(
                    region: MTLRegionMake2D(0, 0, w, h),
                    mipmapLevel: 0,
                    withBytes: base,
                    bytesPerRow: strideBytes
                )
            }
            lastCopiedFrameIndex = info.frameIndex
            hasValidFrame = true
            needsRedraw = true
            return true
        }
        return false
    }

    private func updateStreamDimensionsIfNeeded(w: Int, h: Int) {
        if videoTexWidth != w || videoTexHeight != h {
            videoTexWidth = w
            videoTexHeight = h
            streamWidth = w
            streamHeight = h
            syncEngineGeometry()
        }
    }

    // MARK: - Geometry, Visual Feedback & Touch Engine Bridge

    private func effectiveStreamSize() -> (w: Int, h: Int) {
        let w = max(1, videoTexWidth > 0 ? videoTexWidth : streamWidth)
        let h = max(1, videoTexHeight > 0 ? videoTexHeight : streamHeight)
        return (w, h)
    }

    private func syncEngineGeometry() {
        guard bounds.width > 0, bounds.height > 0 else { return }
        let (refW, refH) = effectiveStreamSize()
        let actions = gestureEngine.updateGeometry(
            hostWidth: Double(bounds.width),
            hostHeight: Double(bounds.height),
            streamWidth: refW,
            streamHeight: refH
        )
        executeTouchActions(actions, on: session)
    }

    private func updateVirtualCursorVisibility() {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        virtualCursorLayer.isHidden = (touchMode != .trackpad)
        CATransaction.commit()
        let viewPt = gestureEngine.currentVirtualCursorViewPoint()
        updateVirtualCursorLayerPosition(CGPoint(x: viewPt.x, y: viewPt.y))
    }

    private func updateVirtualCursorLayerPosition(_ point: CGPoint) {
        guard touchMode == .trackpad, bounds.width > 0, bounds.height > 0 else { return }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        virtualCursorLayer.position = point
        CATransaction.commit()
    }

    private func showDragIndicator(at point: CGPoint, style: DragIndicatorStyle) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        let size: CGFloat = (style == .longPressReady) ? 34 : 24
        dragIndicatorLayer.bounds = CGRect(x: 0, y: 0, width: size, height: size)
        dragIndicatorLayer.path = UIBezierPath(ovalIn: dragIndicatorLayer.bounds).cgPath
        switch style {
        case .longPressReady:
            dragIndicatorLayer.fillColor = UIColor.systemOrange.withAlphaComponent(0.20).cgColor
            dragIndicatorLayer.strokeColor = UIColor.systemOrange.withAlphaComponent(0.95).cgColor
            dragIndicatorLayer.lineWidth = 2.4
        case .dragging:
            dragIndicatorLayer.fillColor = UIColor.systemBlue.withAlphaComponent(0.24).cgColor
            dragIndicatorLayer.strokeColor = UIColor.white.withAlphaComponent(0.92).cgColor
            dragIndicatorLayer.lineWidth = 2.0
        }
        dragIndicatorLayer.position = point
        dragIndicatorLayer.isHidden = false
        CATransaction.commit()
    }

    private func hideDragIndicator() {
        guard !dragIndicatorLayer.isHidden else { return }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        dragIndicatorLayer.isHidden = true
        CATransaction.commit()
    }

    private func showTouchRipple(at point: CGPoint, isRightClick: Bool) {
        let diameter: CGFloat = isRightClick ? 40 : 32
        let ripple = CAShapeLayer()
        ripple.bounds = CGRect(x: 0, y: 0, width: diameter, height: diameter)
        ripple.position = point
        ripple.path = UIBezierPath(ovalIn: ripple.bounds).cgPath
        let tint: UIColor = isRightClick ? .systemOrange : .white
        ripple.fillColor = tint.withAlphaComponent(isRightClick ? 0.22 : 0.16).cgColor
        ripple.strokeColor = tint.withAlphaComponent(0.88).cgColor
        ripple.lineWidth = isRightClick ? 2.2 : 1.6
        ripple.opacity = 0
        layer.addSublayer(ripple)

        let duration: CFTimeInterval = isRightClick ? 0.30 : 0.22
        let scaleAnim = CABasicAnimation(keyPath: "transform.scale")
        scaleAnim.fromValue = 0.45
        scaleAnim.toValue = isRightClick ? 1.55 : 1.35

        let opacityAnim = CABasicAnimation(keyPath: "opacity")
        opacityAnim.fromValue = 0.95
        opacityAnim.toValue = 0.0

        let group = CAAnimationGroup()
        group.animations = [scaleAnim, opacityAnim]
        group.duration = duration
        group.timingFunction = CAMediaTimingFunction(name: .easeOut)
        group.fillMode = .forwards
        group.isRemovedOnCompletion = false

        CATransaction.begin()
        CATransaction.setCompletionBlock {
            ripple.removeFromSuperlayer()
        }
        ripple.add(group, forKey: "rd_touch_ripple")
        CATransaction.commit()
    }

    public func cancelActiveTouchInteraction(releasingOn targetSessionOverride: NativeStreamSession? = nil) {
        let targetSession = targetSessionOverride ?? session
        let actions = gestureEngine.cancelAllInteractions()
        touchIdMap.removeAll(keepingCapacity: true)
        executeTouchActions(actions, on: targetSession)
        stopInertiaDisplayLink()
    }

    private func pointerId(for touch: UITouch) -> UInt64 {
        let key = ObjectIdentifier(touch)
        if let existing = touchIdMap[key] {
            return existing
        }
        let assigned = nextTouchPointerId
        nextTouchPointerId &+= 1
        if nextTouchPointerId == 0 {
            nextTouchPointerId = 1
        }
        touchIdMap[key] = assigned
        return assigned
    }

    private func makeTouchPointers(from touches: Set<UITouch>) -> [MobileTouchPointer] {
        var result: [MobileTouchPointer] = []
        result.reserveCapacity(touches.count)
        for touch in touches {
            let loc = touch.location(in: self)
            let id = pointerId(for: touch)
            result.append(MobileTouchPointer(id: id, x: Double(loc.x), y: Double(loc.y)))
        }
        return result
    }

    private func executeTouchActions(_ actions: [MobileTouchAction], on targetSession: NativeStreamSession?) {
        let activeSess = (targetSession?.isStarted == true) ? targetSession : nil
        for action in actions {
            switch action {
            case let .moveAbsolute(streamX, streamY, refWidth, refHeight):
                activeSess?.sendMousePosition(x: streamX, y: streamY, refWidth: refWidth, refHeight: refHeight)

            case let .mouseButton(button, pressed):
                let act = pressed ? StreamCoreBridge.btnActionPress : StreamCoreBridge.btnActionRelease
                activeSess?.sendMouseButton(action: act, button: button.rawValue)

            case let .scroll(vertical, horizontal):
                if vertical != 0 {
                    activeSess?.sendScrollV(vertical)
                }
                if horizontal != 0 {
                    activeSess?.sendScrollH(horizontal)
                }

            case let .viewportChanged(vp):
                needsRedraw = true
                onZoomChanged?(CGFloat(vp.zoomScale))

            case let .virtualCursorMoved(_, viewPoint):
                updateVirtualCursorLayerPosition(CGPoint(x: viewPoint.x, y: viewPoint.y))

            case let .haptic(style):
                switch style {
                case .light:
                    lightHaptic.impactOccurred()
                case .medium:
                    mediumHaptic.impactOccurred()
                }

            case let .visual(feedback):
                switch feedback {
                case let .tapRipple(point, isRightClick):
                    showTouchRipple(at: CGPoint(x: point.x, y: point.y), isRightClick: isRightClick)
                case let .longPressReady(point):
                    showDragIndicator(at: CGPoint(x: point.x, y: point.y), style: .longPressReady)
                case let .dragIndicator(point):
                    showDragIndicator(at: CGPoint(x: point.x, y: point.y), style: .dragging)
                case .hideDragIndicator:
                    hideDragIndicator()
                }

            case .focusKeyboard:
                focusHardwareKeyboard()

            case let .scheduleLongPressTimer(token, delaySec):
                longPressWorkItem?.cancel()
                let workItem = DispatchWorkItem { [weak self] in
                    self?.handleLongPressTimer(token: token)
                }
                longPressWorkItem = workItem
                DispatchQueue.main.asyncAfter(deadline: .now() + delaySec, execute: workItem)

            case .cancelLongPressTimer:
                longPressWorkItem?.cancel()
                longPressWorkItem = nil

            case let .setInertiaRunning(running):
                if running {
                    startInertiaDisplayLink()
                } else {
                    stopInertiaDisplayLink()
                }
            }
        }
    }

    private func handleLongPressTimer(token: UInt64) {
        let actions = gestureEngine.handleLongPressTimerFired(token: token)
        executeTouchActions(actions, on: session)
    }

    private func startInertiaDisplayLink() {
        guard inertiaDisplayLink == nil else { return }
        let proxy = InertiaDisplayLinkProxy(target: self)
        let link = CADisplayLink(target: proxy, selector: #selector(InertiaDisplayLinkProxy.handleTick(_:)))
        link.preferredFrameRateRange = CAFrameRateRange(minimum: 60, maximum: 120, preferred: 120)
        lastInertiaTimestamp = 0
        link.add(to: .main, forMode: .common)
        inertiaDisplayLink = link
    }

    private func stopInertiaDisplayLink() {
        inertiaDisplayLink?.invalidate()
        inertiaDisplayLink = nil
        lastInertiaTimestamp = 0
    }

    fileprivate func handleInertiaDisplayLinkTick(_ link: CADisplayLink) {
        let now = link.timestamp
        let dt = (lastInertiaTimestamp > 0 && now > lastInertiaTimestamp) ? (now - lastInertiaTimestamp) : (1.0 / 60.0)
        lastInertiaTimestamp = now
        let actions = gestureEngine.stepInertia(dtSec: dt)
        executeTouchActions(actions, on: session)
    }

    // MARK: - Unified UITouch Pipeline

    public override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        super.touchesBegan(touches, with: event)
        syncEngineGeometryIfNeeded()
        let pointers = makeTouchPointers(from: touches)
        let actions = gestureEngine.handlePointersBegan(pointers, timestampSec: CACurrentMediaTime())
        executeTouchActions(actions, on: session)
    }

    public override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        super.touchesMoved(touches, with: event)
        let pointers = makeTouchPointers(from: touches)
        let actions = gestureEngine.handlePointersMoved(pointers, timestampSec: CACurrentMediaTime())
        executeTouchActions(actions, on: session)
    }

    public override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        super.touchesEnded(touches, with: event)
        let pointers = makeTouchPointers(from: touches)
        let actions = gestureEngine.handlePointersEnded(pointers, timestampSec: CACurrentMediaTime())
        for touch in touches {
            touchIdMap.removeValue(forKey: ObjectIdentifier(touch))
        }
        executeTouchActions(actions, on: session)
    }

    public override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        super.touchesCancelled(touches, with: event)
        let pointers = makeTouchPointers(from: touches)
        let actions = gestureEngine.handlePointersCancelled(pointers)
        for touch in touches {
            touchIdMap.removeValue(forKey: ObjectIdentifier(touch))
        }
        executeTouchActions(actions, on: session)
    }

    private func syncEngineGeometryIfNeeded() {
        let (refW, refH) = effectiveStreamSize()
        if bounds.width > 0, bounds.height > 0,
           (abs(gestureEngine.hostWidth - Double(bounds.width)) > 0.5 ||
            abs(gestureEngine.hostHeight - Double(bounds.height)) > 0.5 ||
            gestureEngine.streamWidth != refW ||
            gestureEngine.streamHeight != refH) {
            syncEngineGeometry()
        }
    }

    // MARK: - Hardware Keyboard (UIKey)

    public override func pressesBegan(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        var handled = false
        for press in presses {
            if let key = press.key, let mapped = IOSKeyMapper.mapKey(key) {
                let mods = IOSKeyMapper.moonlightModifiers(from: key.modifierFlags, isExtended: mapped.isExtended)
                session?.sendKeyEvent(vkCode: mapped.moonlightKeyCode, keyAction: StreamCoreBridge.keyDown, modifiers: mods)
                handled = true
            }
        }
        if !handled {
            super.pressesBegan(presses, with: event)
        }
    }

    public override func pressesEnded(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        var handled = false
        for press in presses {
            if let key = press.key, let mapped = IOSKeyMapper.mapKey(key) {
                let mods = IOSKeyMapper.moonlightModifiers(from: key.modifierFlags, isExtended: mapped.isExtended)
                session?.sendKeyEvent(vkCode: mapped.moonlightKeyCode, keyAction: StreamCoreBridge.keyUp, modifiers: mods)
                handled = true
            }
        }
        if !handled {
            super.pressesEnded(presses, with: event)
        }
    }

    public override func pressesCancelled(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        pressesEnded(presses, with: event)
    }

    // MARK: - Software IME Proxy Handlers

    @objc private func imeEditingChanged() {
        guard !isResettingImeText else { return }
        guard imeField.markedTextRange == nil else { return }
        let raw = imeField.text ?? ""
        let committed: String
        if raw.hasPrefix(Self.sentinelPrefix) {
            committed = String(raw.dropFirst(Self.sentinelPrefix.count))
        } else {
            committed = raw
        }

        isResettingImeText = true
        imeField.text = Self.sentinelPrefix
        isResettingImeText = false

        guard !committed.isEmpty else { return }
        var sticky = stickyModifiers
        IOSKeyMapper.sendTextWithStickyModifiers(session: session, text: committed, sticky: &sticky)
        if sticky != stickyModifiers {
            stickyModifiers = sticky
            onStickyModifiersConsumed?(sticky)
        }
    }

    @objc private func imeEditingDidEnd() {
        onImeActiveChanged?(false)
    }

    public func textFieldShouldReturn(_ textField: UITextField) -> Bool {
        var sticky = stickyModifiers
        IOSKeyMapper.sendVirtualKeyWithStickyModifiers(session: session, vkCode: 0x0D, isExtended: false, sticky: &sticky)
        if sticky != stickyModifiers {
            stickyModifiers = sticky
            onStickyModifiersConsumed?(sticky)
        }
        return false
    }

    private func sendBackspaceKey() {
        var sticky = stickyModifiers
        IOSKeyMapper.sendVirtualKeyWithStickyModifiers(session: session, vkCode: 0x08, isExtended: false, sticky: &sticky)
        if sticky != stickyModifiers {
            stickyModifiers = sticky
            onStickyModifiersConsumed?(sticky)
        }
    }
}

// MARK: - SwiftUI Bridge

public struct IOSMetalStreamView: UIViewRepresentable {
    public let session: NativeStreamSession?
    public let streamWidth: Int
    public let streamHeight: Int
    public let sharpeningPercent: Int
    public let touchMode: IOSTouchMode
    public let trackpadSensitivity: CGFloat
    public let stickyModifiers: IOSStickyModifiers
    public let onViewCreated: (IOSMetalStreamUIView) -> Void

    public init(
        session: NativeStreamSession?,
        streamWidth: Int,
        streamHeight: Int,
        sharpeningPercent: Int,
        touchMode: IOSTouchMode,
        trackpadSensitivity: CGFloat = 1.25,
        stickyModifiers: IOSStickyModifiers,
        onViewCreated: @escaping (IOSMetalStreamUIView) -> Void
    ) {
        self.session = session
        self.streamWidth = streamWidth
        self.streamHeight = streamHeight
        self.sharpeningPercent = sharpeningPercent
        self.touchMode = touchMode
        self.trackpadSensitivity = trackpadSensitivity
        self.stickyModifiers = stickyModifiers
        self.onViewCreated = onViewCreated
    }

    public func makeUIView(context: Context) -> IOSMetalStreamUIView {
        let view = IOSMetalStreamUIView(frame: .zero)
        view.session = session
        view.streamWidth = streamWidth
        view.streamHeight = streamHeight
        view.sharpeningNormalized = Float(sharpeningPercent) / 100.0
        view.touchMode = touchMode
        view.trackpadSensitivity = trackpadSensitivity
        view.stickyModifiers = stickyModifiers
        DispatchQueue.main.async {
            onViewCreated(view)
        }
        return view
    }

    public func updateUIView(_ uiView: IOSMetalStreamUIView, context: Context) {
        if uiView.session !== session {
            uiView.session = session
        }
        if uiView.streamWidth != streamWidth || uiView.streamHeight != streamHeight {
            uiView.streamWidth = streamWidth
            uiView.streamHeight = streamHeight
        }
        uiView.sharpeningNormalized = Float(sharpeningPercent) / 100.0
        if uiView.touchMode != touchMode {
            uiView.touchMode = touchMode
        }
        if abs(uiView.trackpadSensitivity - trackpadSensitivity) > 0.001 {
            uiView.trackpadSensitivity = trackpadSensitivity
        }
        if uiView.stickyModifiers != stickyModifiers {
            uiView.stickyModifiers = stickyModifiers
        }
    }
}
