package com.remotedesk.android.policies

import kotlin.math.roundToInt

data class ViewportTransformState(
    val zoomScale: Float = 1.0f,
    val panOffsetX: Float = 0f,
    val panOffsetY: Float = 0f,
) {
    val isZoomed: Boolean
        get() = zoomScale > MobileViewportTransform.ZOOMED_THRESHOLD
}

data class FloatPoint(
    val x: Float,
    val y: Float,
)

/**
 * Pure-Kotlin viewport transform math shared by StreamSurfaceView and unit tests.
 * Keeps letterbox geometry, 1:1 focus-anchored pinch-zoom/pan, pan clamping,
 * and bidirectional view <-> stream coordinate mapping strictly consistent.
 */
object MobileViewportTransform {
    const val MIN_ZOOM: Float = 1.0f
    const val MAX_ZOOM: Float = 4.0f
    const val RESET_SNAP_ZOOM: Float = 1.01f
    const val ZOOMED_THRESHOLD: Float = 1.02f
    const val END_PINCH_RESET_ZOOM: Float = 1.04f

    fun computeLetterboxRect(
        hostWidth: Int,
        hostHeight: Int,
        streamWidth: Int,
        streamHeight: Int,
    ): ViewportRect = StreamViewportMapper.computeLetterboxRect(
        hostWidth = hostWidth,
        hostHeight = hostHeight,
        streamWidth = streamWidth,
        streamHeight = streamHeight,
    )

    fun surfaceCenter(rect: ViewportRect): FloatPoint = FloatPoint(
        x = rect.offsetX + rect.drawWidth * 0.5f,
        y = rect.offsetY + rect.drawHeight * 0.5f,
    )

    fun clampPan(
        state: ViewportTransformState,
        hostWidth: Int,
        hostHeight: Int,
        streamWidth: Int,
        streamHeight: Int,
    ): ViewportTransformState {
        val clampedZoom = state.zoomScale.coerceIn(MIN_ZOOM, MAX_ZOOM)
        if (clampedZoom <= RESET_SNAP_ZOOM || hostWidth <= 0 || hostHeight <= 0) {
            return ViewportTransformState(zoomScale = MIN_ZOOM, panOffsetX = 0f, panOffsetY = 0f)
        }

        val rect = computeLetterboxRect(hostWidth, hostHeight, streamWidth.coerceAtLeast(1), streamHeight.coerceAtLeast(1))
        val scaledDrawW = rect.drawWidth.toFloat() * clampedZoom
        val scaledDrawH = rect.drawHeight.toFloat() * clampedZoom
        val maxPanX = ((scaledDrawW - hostWidth.toFloat()) * 0.5f).coerceAtLeast(0f)
        val maxPanY = ((scaledDrawH - hostHeight.toFloat()) * 0.5f).coerceAtLeast(0f)

        return ViewportTransformState(
            zoomScale = clampedZoom,
            panOffsetX = state.panOffsetX.coerceIn(-maxPanX, maxPanX),
            panOffsetY = state.panOffsetY.coerceIn(-maxPanY, maxPanY),
        )
    }

    /**
     * Applies a 1:1 focus-anchored zoom + pan step.
     * The unzoomed content point under (prevFocusX, prevFocusY) lands exactly under (currFocusX, currFocusY).
     */
    fun applyPinchAndPan(
        current: ViewportTransformState,
        prevFocusX: Float,
        prevFocusY: Float,
        currFocusX: Float,
        currFocusY: Float,
        scaleFactor: Float,
        hostWidth: Int,
        hostHeight: Int,
        streamWidth: Int,
        streamHeight: Int,
    ): ViewportTransformState {
        if (hostWidth <= 0 || hostHeight <= 0) {
            return current
        }

        val prevScale = current.zoomScale.coerceIn(MIN_ZOOM, MAX_ZOOM)
        val safeFactor = if (scaleFactor.isFinite() && scaleFactor > 0f) scaleFactor else 1.0f
        val nextScale = (prevScale * safeFactor).coerceIn(MIN_ZOOM, MAX_ZOOM)
        if (nextScale <= RESET_SNAP_ZOOM) {
            return ViewportTransformState(zoomScale = MIN_ZOOM, panOffsetX = 0f, panOffsetY = 0f)
        }

        val rect = computeLetterboxRect(hostWidth, hostHeight, streamWidth.coerceAtLeast(1), streamHeight.coerceAtLeast(1))
        val center = surfaceCenter(rect)
        val ratio = nextScale / prevScale

        val anchorDx = prevFocusX - center.x - current.panOffsetX
        val anchorDy = prevFocusY - center.y - current.panOffsetY

        val nextPanX = (currFocusX - center.x) - anchorDx * ratio
        val nextPanY = (currFocusY - center.y) - anchorDy * ratio

        return clampPan(
            state = ViewportTransformState(
                zoomScale = nextScale,
                panOffsetX = nextPanX,
                panOffsetY = nextPanY,
            ),
            hostWidth = hostWidth,
            hostHeight = hostHeight,
            streamWidth = streamWidth,
            streamHeight = streamHeight,
        )
    }

    fun mapViewToStream(
        viewX: Float,
        viewY: Float,
        transform: ViewportTransformState,
        hostWidth: Int,
        hostHeight: Int,
        streamWidth: Int,
        streamHeight: Int,
    ): Pair<Short, Short> {
        val safeHostW = hostWidth.coerceAtLeast(1)
        val safeHostH = hostHeight.coerceAtLeast(1)
        val safeStreamW = streamWidth.coerceAtLeast(1)
        val safeStreamH = streamHeight.coerceAtLeast(1)

        val rect = computeLetterboxRect(safeHostW, safeHostH, safeStreamW, safeStreamH)
        val center = surfaceCenter(rect)
        val scale = transform.zoomScale.coerceIn(MIN_ZOOM, MAX_ZOOM)

        val unzoomedX = (viewX - center.x - transform.panOffsetX) / scale + center.x
        val unzoomedY = (viewY - center.y - transform.panOffsetY) / scale + center.y

        val relX = (unzoomedX - rect.offsetX.toFloat()).coerceIn(0f, rect.drawWidth.toFloat())
        val relY = (unzoomedY - rect.offsetY.toFloat()).coerceIn(0f, rect.drawHeight.toFloat())

        val maxStreamX = (safeStreamW - 1).coerceAtLeast(0)
        val maxStreamY = (safeStreamH - 1).coerceAtLeast(0)
        val sx = if (rect.drawWidth > 0) {
            ((relX.toDouble() / rect.drawWidth.toDouble()) * maxStreamX.toDouble()).roundToInt().coerceIn(0, maxStreamX)
        } else {
            0
        }
        val sy = if (rect.drawHeight > 0) {
            ((relY.toDouble() / rect.drawHeight.toDouble()) * maxStreamY.toDouble()).roundToInt().coerceIn(0, maxStreamY)
        } else {
            0
        }
        return sx.toShort() to sy.toShort()
    }

    fun mapStreamToView(
        streamX: Float,
        streamY: Float,
        transform: ViewportTransformState,
        hostWidth: Int,
        hostHeight: Int,
        streamWidth: Int,
        streamHeight: Int,
    ): FloatPoint {
        val safeHostW = hostWidth.coerceAtLeast(1)
        val safeHostH = hostHeight.coerceAtLeast(1)
        val safeStreamW = streamWidth.coerceAtLeast(1)
        val safeStreamH = streamHeight.coerceAtLeast(1)

        val rect = computeLetterboxRect(safeHostW, safeHostH, safeStreamW, safeStreamH)
        val center = surfaceCenter(rect)
        val scale = transform.zoomScale.coerceIn(MIN_ZOOM, MAX_ZOOM)

        val maxStreamX = (safeStreamW - 1).coerceAtLeast(1).toFloat()
        val maxStreamY = (safeStreamH - 1).coerceAtLeast(1).toFloat()
        val normX = (streamX / maxStreamX).coerceIn(0f, 1f)
        val normY = (streamY / maxStreamY).coerceIn(0f, 1f)

        val baseX = rect.offsetX.toFloat() + normX * rect.drawWidth.toFloat()
        val baseY = rect.offsetY.toFloat() + normY * rect.drawHeight.toFloat()

        return FloatPoint(
            x = (baseX - center.x) * scale + center.x + transform.panOffsetX,
            y = (baseY - center.y) * scale + center.y + transform.panOffsetY,
        )
    }
}
