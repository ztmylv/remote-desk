import Foundation

public struct MobilePoint: Equatable, Sendable {
    public var x: Double
    public var y: Double

    public static let zero = MobilePoint(x: 0, y: 0)

    public init(x: Double, y: Double) {
        self.x = x
        self.y = y
    }

    public func distance(to other: MobilePoint) -> Double {
        hypot(x - other.x, y - other.y)
    }
}

public struct MobileLetterboxRect: Equatable, Sendable {
    public let offsetX: Double
    public let offsetY: Double
    public let drawWidth: Double
    public let drawHeight: Double

    public init(offsetX: Double, offsetY: Double, drawWidth: Double, drawHeight: Double) {
        self.offsetX = offsetX
        self.offsetY = offsetY
        self.drawWidth = drawWidth
        self.drawHeight = drawHeight
    }
}

public struct MobileViewportState: Equatable, Sendable {
    public static let minZoom: Double = 1.0
    public static let maxZoom: Double = 4.0
    public static let resetZoomThreshold: Double = 1.01
    public static let endPinchResetThreshold: Double = 1.04

    public var zoomScale: Double
    public var panX: Double
    public var panY: Double

    public static let identity = MobileViewportState(zoomScale: 1.0, panX: 0.0, panY: 0.0)

    public init(zoomScale: Double = 1.0, panX: Double = 0.0, panY: Double = 0.0) {
        self.zoomScale = zoomScale
        self.panX = panX
        self.panY = panY
    }

    public var isZoomed: Bool {
        zoomScale > Self.resetZoomThreshold
    }
}

public struct MobileMetalVertexUniforms: Equatable, Sendable {
    public let scaleX: Float
    public let scaleY: Float
    public let offsetX: Float
    public let offsetY: Float

    public init(scaleX: Float, scaleY: Float, offsetX: Float, offsetY: Float) {
        self.scaleX = scaleX
        self.scaleY = scaleY
        self.offsetX = offsetX
        self.offsetY = offsetY
    }
}

/// Pure-Swift floating-point viewport math shared between Metal rendering and touch hit-testing.
/// Guarantees exact invertibility between rendered video coordinates and touch coordinates across
/// orientation changes, aspect ratios, zoom, and pan.
public enum MobileViewportTransform {
    public static func computeLetterboxRect(
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Double,
        streamHeight: Double
    ) -> MobileLetterboxRect {
        let safeHostW = max(1.0, hostWidth.isFinite ? hostWidth : 1.0)
        let safeHostH = max(1.0, hostHeight.isFinite ? hostHeight : 1.0)
        let safeStreamW = max(1.0, streamWidth.isFinite ? streamWidth : 1.0)
        let safeStreamH = max(1.0, streamHeight.isFinite ? streamHeight : 1.0)

        let hostAspect = safeHostW / safeHostH
        let streamAspect = safeStreamW / safeStreamH

        let drawW: Double
        let drawH: Double
        if hostAspect > streamAspect {
            drawH = safeHostH
            drawW = min(max(safeHostH * streamAspect, 1.0), safeHostW)
        } else if hostAspect < streamAspect {
            drawW = safeHostW
            drawH = min(max(safeHostW / streamAspect, 1.0), safeHostH)
        } else {
            drawW = safeHostW
            drawH = safeHostH
        }

        let offX = (safeHostW - drawW) * 0.5
        let offY = (safeHostH - drawH) * 0.5
        return MobileLetterboxRect(offsetX: offX, offsetY: offY, drawWidth: drawW, drawHeight: drawH)
    }

    /// Clamps zoom to [1.0, 4.0] and clamps pan strictly to the rendered letterboxed video extent
    /// (`drawWidth * zoomScale`, `drawHeight * zoomScale`) so users never drag past edges into black bars.
    public static func clampViewport(
        _ state: MobileViewportState,
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Double,
        streamHeight: Double
    ) -> MobileViewportState {
        let rawZoom = state.zoomScale.isFinite ? state.zoomScale : 1.0
        if rawZoom <= MobileViewportState.resetZoomThreshold {
            return .identity
        }

        let zoom = min(max(rawZoom, MobileViewportState.minZoom), MobileViewportState.maxZoom)
        let safeHostW = max(1.0, hostWidth.isFinite ? hostWidth : 1.0)
        let safeHostH = max(1.0, hostHeight.isFinite ? hostHeight : 1.0)
        let rect = computeLetterboxRect(
            hostWidth: safeHostW,
            hostHeight: safeHostH,
            streamWidth: streamWidth,
            streamHeight: streamHeight
        )

        let scaledW = rect.drawWidth * zoom
        let scaledH = rect.drawHeight * zoom
        let maxPanX = max(0.0, (scaledW - safeHostW) * 0.5)
        let maxPanY = max(0.0, (scaledH - safeHostH) * 0.5)

        let rawPanX = state.panX.isFinite ? state.panX : 0.0
        let rawPanY = state.panY.isFinite ? state.panY : 0.0
        let clampedPanX = min(max(rawPanX, -maxPanX), maxPanX)
        let clampedPanY = min(max(rawPanY, -maxPanY), maxPanY)
        return MobileViewportState(zoomScale: zoom, panX: clampedPanX, panY: clampedPanY)
    }

    /// 1:1 focal-anchor locked pinch-zoom + two-finger pan transform.
    /// Keeps the content point under `startFocus` strictly pinned to `currentFocus` without drift.
    public static func applyPinchAndPan(
        startState: MobileViewportState,
        startFocus: MobilePoint,
        currentFocus: MobilePoint,
        scaleFactor: Double,
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Double,
        streamHeight: Double
    ) -> MobileViewportState {
        let safeScaleFactor = (scaleFactor.isFinite && scaleFactor > 0.0) ? scaleFactor : 1.0
        let startZoom = max(startState.zoomScale.isFinite ? startState.zoomScale : 1.0, MobileViewportState.minZoom)
        let targetZoom = min(max(startZoom * safeScaleFactor, MobileViewportState.minZoom), MobileViewportState.maxZoom)
        let ratio = targetZoom / startZoom

        let cx = max(1.0, hostWidth) * 0.5
        let cy = max(1.0, hostHeight) * 0.5
        let anchorDx = startFocus.x - cx - startState.panX
        let anchorDy = startFocus.y - cy - startState.panY

        let newPanX = (currentFocus.x - cx) - anchorDx * ratio
        let newPanY = (currentFocus.y - cy) - anchorDy * ratio

        return clampViewport(
            MobileViewportState(zoomScale: targetZoom, panX: newPanX, panY: newPanY),
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            streamWidth: streamWidth,
            streamHeight: streamHeight
        )
    }

    /// Converts a view-space point (logical points) back into unzoomed view-space coordinates.
    public static func unzoomedViewPoint(
        from viewPoint: MobilePoint,
        state: MobileViewportState,
        hostWidth: Double,
        hostHeight: Double
    ) -> MobilePoint {
        let cx = max(1.0, hostWidth) * 0.5
        let cy = max(1.0, hostHeight) * 0.5
        let zoom = max(state.zoomScale.isFinite ? state.zoomScale : 1.0, 1.0)
        let ux = (viewPoint.x - cx - state.panX) / zoom + cx
        let uy = (viewPoint.y - cy - state.panY) / zoom + cy
        return MobilePoint(x: ux, y: uy)
    }

    /// Maps a view-space point (logical points) to clamped remote stream pixel coordinates.
    public static func viewPointToStream(
        _ viewPoint: MobilePoint,
        state: MobileViewportState,
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Int,
        streamHeight: Int
    ) -> (streamX: Int16, streamY: Int16) {
        let refW = max(1, streamWidth)
        let refH = max(1, streamHeight)
        let rect = computeLetterboxRect(
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            streamWidth: Double(refW),
            streamHeight: Double(refH)
        )
        let unzoomed = unzoomedViewPoint(
            from: viewPoint,
            state: state,
            hostWidth: hostWidth,
            hostHeight: hostHeight
        )

        let relX = min(max(unzoomed.x - rect.offsetX, 0.0), rect.drawWidth)
        let relY = min(max(unzoomed.y - rect.offsetY, 0.0), rect.drawHeight)

        let normX = relX / max(rect.drawWidth, 1e-6)
        let normY = relY / max(rect.drawHeight, 1e-6)

        let maxX = max(0, refW - 1)
        let maxY = max(0, refH - 1)
        let sx = min(max(Int((normX * Double(refW)).rounded()), 0), maxX)
        let sy = min(max(Int((normY * Double(refH)).rounded()), 0), maxY)
        return (Int16(clamping: sx), Int16(clamping: sy))
    }

    /// Maps a remote stream pixel coordinate into view-space logical points (exact inverse of `viewPointToStream`).
    public static func streamPointToView(
        _ streamPoint: MobilePoint,
        state: MobileViewportState,
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Int,
        streamHeight: Int
    ) -> MobilePoint {
        let refW = max(1, streamWidth)
        let refH = max(1, streamHeight)
        let rect = computeLetterboxRect(
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            streamWidth: Double(refW),
            streamHeight: Double(refH)
        )
        let baseX = rect.offsetX + (streamPoint.x / Double(refW)) * rect.drawWidth
        let baseY = rect.offsetY + (streamPoint.y / Double(refH)) * rect.drawHeight

        let cx = max(1.0, hostWidth) * 0.5
        let cy = max(1.0, hostHeight) * 0.5
        let zoom = max(state.zoomScale.isFinite ? state.zoomScale : 1.0, 1.0)
        let vx = (baseX - cx) * zoom + cx + state.panX
        let vy = (baseY - cy) * zoom + cy + state.panY
        return MobilePoint(x: vx, y: vy)
    }

    /// Computes normalized NDC vertex uniforms for the Metal fullscreen quad using the exact same
    /// floating-point letterbox and zoom/pan math as touch coordinate mapping.
    public static func computeMetalVertexUniforms(
        state: MobileViewportState,
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Double,
        streamHeight: Double
    ) -> MobileMetalVertexUniforms {
        let safeHostW = max(1.0, hostWidth.isFinite ? hostWidth : 1.0)
        let safeHostH = max(1.0, hostHeight.isFinite ? hostHeight : 1.0)
        let rect = computeLetterboxRect(
            hostWidth: safeHostW,
            hostHeight: safeHostH,
            streamWidth: streamWidth,
            streamHeight: streamHeight
        )
        let zoom = max(state.zoomScale.isFinite ? state.zoomScale : 1.0, 1.0)
        let scaleX = (rect.drawWidth / safeHostW) * zoom
        let scaleY = (rect.drawHeight / safeHostH) * zoom
        let offsetX = (state.panX * 2.0) / safeHostW
        let offsetY = -(state.panY * 2.0) / safeHostH
        return MobileMetalVertexUniforms(
            scaleX: Float(scaleX),
            scaleY: Float(scaleY),
            offsetX: Float(offsetX),
            offsetY: Float(offsetY)
        )
    }
}
