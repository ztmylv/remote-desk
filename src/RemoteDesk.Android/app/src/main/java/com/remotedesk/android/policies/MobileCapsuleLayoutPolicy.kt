package com.remotedesk.android.policies

import kotlin.math.abs
import kotlin.math.roundToInt

enum class CapsuleEdge(val rawValue: String) {
    TOP("top"),
    BOTTOM("bottom"),
    LEFT("left"),
    RIGHT("right");

    val isHorizontal: Boolean
        get() = this == TOP || this == BOTTOM

    val isVertical: Boolean
        get() = this == LEFT || this == RIGHT

    companion object {
        fun fromRaw(raw: String?): CapsuleEdge {
            val trimmed = raw?.trim() ?: return TOP
            return entries.firstOrNull { it.rawValue.equals(trimmed, ignoreCase = true) } ?: TOP
        }
    }
}

enum class CapsuleVisualState {
    ACTIVE,
    IDLE,
}

enum class ExpandedPanelLayoutMode {
    HORIZONTAL_TOP,
    HORIZONTAL_BOTTOM,
    SIDE_DRAWER_LEFT,
    SIDE_DRAWER_RIGHT;

    val isSideDrawer: Boolean
        get() = this == SIDE_DRAWER_LEFT || this == SIDE_DRAWER_RIGHT

    val isHorizontal: Boolean
        get() = this == HORIZONTAL_TOP || this == HORIZONTAL_BOTTOM
}

data class CapsuleDockState(
    val edge: CapsuleEdge = CapsuleEdge.TOP,
    val alongEdgeFraction: Float = 0.5f,
) {
    fun normalized(): CapsuleDockState {
        val safeFraction = if (alongEdgeFraction.isFinite()) {
            alongEdgeFraction.coerceIn(0f, 1f)
        } else {
            0.5f
        }
        return CapsuleDockState(edge = edge, alongEdgeFraction = safeFraction)
    }

    fun serialize(): String {
        val norm = normalized()
        val permille = (norm.alongEdgeFraction * 1000f).roundToInt().coerceIn(0, 1000)
        return "${norm.edge.rawValue}:$permille"
    }

    companion object {
        val Default = CapsuleDockState(edge = CapsuleEdge.TOP, alongEdgeFraction = 0.5f)

        fun deserialize(raw: String?): CapsuleDockState {
            if (raw.isNullOrBlank()) return Default
            val parts = raw.trim().split(":", limit = 2)
            val edge = CapsuleEdge.fromRaw(parts.getOrNull(0))
            val fraction = parts.getOrNull(1)?.trim()?.let { token ->
                val asInt = token.toIntOrNull()
                if (asInt != null && !token.contains('.')) {
                    (asInt / 1000f).coerceIn(0f, 1f)
                } else {
                    token.toFloatOrNull()?.takeIf { it.isFinite() }?.coerceIn(0f, 1f)
                }
            } ?: 0.5f
            return CapsuleDockState(edge = edge, alongEdgeFraction = fraction)
        }

        fun fromPersistedFields(edgeRaw: String?, alongEdgeFraction: Float?): CapsuleDockState {
            val edge = CapsuleEdge.fromRaw(edgeRaw)
            val safeFraction = alongEdgeFraction?.takeIf { it.isFinite() }?.coerceIn(0f, 1f) ?: 0.5f
            return CapsuleDockState(edge = edge, alongEdgeFraction = safeFraction)
        }
    }
}

data class CapsuleSafeInsets(
    val left: Float = 0f,
    val top: Float = 0f,
    val right: Float = 0f,
    val bottom: Float = 0f,
) {
    fun sanitized(): CapsuleSafeInsets = CapsuleSafeInsets(
        left = if (left.isFinite()) left.coerceAtLeast(0f) else 0f,
        top = if (top.isFinite()) top.coerceAtLeast(0f) else 0f,
        right = if (right.isFinite()) right.coerceAtLeast(0f) else 0f,
        bottom = if (bottom.isFinite()) bottom.coerceAtLeast(0f) else 0f,
    )
}

data class CapsuleSize(
    val width: Float,
    val height: Float,
)

data class CapsuleRect(
    val x: Float,
    val y: Float,
    val width: Float,
    val height: Float,
) {
    val centerX: Float get() = x + width * 0.5f
    val centerY: Float get() = y + height * 0.5f
    val right: Float get() = x + width
    val bottom: Float get() = y + height
}

data class ExpandedPanelPlacement(
    val mode: ExpandedPanelLayoutMode,
    val x: Float,
    val y: Float,
    val maxWidth: Float,
    val maxHeight: Float,
)

object MobileCapsuleLayoutPolicy {
    const val IDLE_TIMEOUT_MS: Long = 3_000L

    const val ACTIVE_HORIZONTAL_WIDTH_WITH_RTT_DP = 76f
    const val ACTIVE_HORIZONTAL_WIDTH_NO_RTT_DP = 44f
    const val ACTIVE_HORIZONTAL_HEIGHT_DP = 28f

    const val ACTIVE_VERTICAL_WIDTH_WITH_RTT_DP = 32f
    const val ACTIVE_VERTICAL_WIDTH_NO_RTT_DP = 28f
    const val ACTIVE_VERTICAL_HEIGHT_WITH_RTT_DP = 58f
    const val ACTIVE_VERTICAL_HEIGHT_NO_RTT_DP = 44f

    const val IDLE_HANDLE_LONG_DP = 56f
    const val IDLE_HANDLE_THICK_DP = 14f

    const val ACTIVE_EDGE_GAP_DP = 4f
    const val IDLE_EDGE_GAP_DP = 0f
    const val ALONG_EDGE_MARGIN_DP = 12f
    const val MIN_TOUCH_TARGET_DP = 32f

    const val EXPANDED_PANEL_MARGIN_DP = 8f
    const val HORIZONTAL_PANEL_MAX_WIDTH_DP = 460f
    const val HORIZONTAL_PANEL_ESTIMATED_HEIGHT_DP = 132f
    const val SIDE_DRAWER_MAX_WIDTH_DP = 248f
    const val SIDE_DRAWER_ESTIMATED_HEIGHT_DP = 336f

    fun collapsedSize(
        edge: CapsuleEdge,
        visualState: CapsuleVisualState,
        hasRtt: Boolean,
        density: Float = 1f,
    ): CapsuleSize {
        val d = sanitizeDensity(density)
        return when (visualState) {
            CapsuleVisualState.IDLE -> {
                if (edge.isHorizontal) {
                    CapsuleSize(
                        width = IDLE_HANDLE_LONG_DP * d,
                        height = IDLE_HANDLE_THICK_DP * d,
                    )
                } else {
                    CapsuleSize(
                        width = IDLE_HANDLE_THICK_DP * d,
                        height = IDLE_HANDLE_LONG_DP * d,
                    )
                }
            }
            CapsuleVisualState.ACTIVE -> {
                if (edge.isHorizontal) {
                    val w = if (hasRtt) ACTIVE_HORIZONTAL_WIDTH_WITH_RTT_DP else ACTIVE_HORIZONTAL_WIDTH_NO_RTT_DP
                    CapsuleSize(width = w * d, height = ACTIVE_HORIZONTAL_HEIGHT_DP * d)
                } else {
                    val w = if (hasRtt) ACTIVE_VERTICAL_WIDTH_WITH_RTT_DP else ACTIVE_VERTICAL_WIDTH_NO_RTT_DP
                    val h = if (hasRtt) ACTIVE_VERTICAL_HEIGHT_WITH_RTT_DP else ACTIVE_VERTICAL_HEIGHT_NO_RTT_DP
                    CapsuleSize(width = w * d, height = h * d)
                }
            }
        }
    }

    fun computeCollapsedRect(
        dock: CapsuleDockState,
        visualState: CapsuleVisualState,
        hasRtt: Boolean,
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets = CapsuleSafeInsets(),
        density: Float = 1f,
    ): CapsuleRect {
        val d = sanitizeDensity(density)
        val normDock = dock.normalized()
        val bounds = computeSafeBounds(containerWidth, containerHeight, safeInsets)
        val preferred = collapsedSize(normDock.edge, visualState, hasRtt, d)
        val effW = preferred.width.coerceAtMost(bounds.width).coerceAtLeast(1f)
        val effH = preferred.height.coerceAtMost(bounds.height).coerceAtLeast(1f)
        val edgeGap = (if (visualState == CapsuleVisualState.IDLE) IDLE_EDGE_GAP_DP else ACTIVE_EDGE_GAP_DP) * d
        val alongMargin = ALONG_EDGE_MARGIN_DP * d

        return when (normDock.edge) {
            CapsuleEdge.TOP -> {
                val maxY = (bounds.bottom - effH).coerceAtLeast(bounds.top)
                val y = (bounds.top + edgeGap).coerceIn(bounds.top, maxY)
                val (minX, maxX) = alongRange(bounds.left, bounds.right, effW, alongMargin)
                val x = minX + normDock.alongEdgeFraction * (maxX - minX)
                CapsuleRect(x = x, y = y, width = effW, height = effH)
            }
            CapsuleEdge.BOTTOM -> {
                val maxY = (bounds.bottom - effH).coerceAtLeast(bounds.top)
                val y = (bounds.bottom - edgeGap - effH).coerceIn(bounds.top, maxY)
                val (minX, maxX) = alongRange(bounds.left, bounds.right, effW, alongMargin)
                val x = minX + normDock.alongEdgeFraction * (maxX - minX)
                CapsuleRect(x = x, y = y, width = effW, height = effH)
            }
            CapsuleEdge.LEFT -> {
                val maxX = (bounds.right - effW).coerceAtLeast(bounds.left)
                val x = (bounds.left + edgeGap).coerceIn(bounds.left, maxX)
                val (minY, maxY) = alongRange(bounds.top, bounds.bottom, effH, alongMargin)
                val y = minY + normDock.alongEdgeFraction * (maxY - minY)
                CapsuleRect(x = x, y = y, width = effW, height = effH)
            }
            CapsuleEdge.RIGHT -> {
                val maxX = (bounds.right - effW).coerceAtLeast(bounds.left)
                val x = (bounds.right - edgeGap - effW).coerceIn(bounds.left, maxX)
                val (minY, maxY) = alongRange(bounds.top, bounds.bottom, effH, alongMargin)
                val y = minY + normDock.alongEdgeFraction * (maxY - minY)
                CapsuleRect(x = x, y = y, width = effW, height = effH)
            }
        }
    }

    fun clampDragRect(
        rawX: Float,
        rawY: Float,
        width: Float,
        height: Float,
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets = CapsuleSafeInsets(),
    ): CapsuleRect {
        val bounds = computeSafeBounds(containerWidth, containerHeight, safeInsets)
        val effW = (if (width.isFinite()) width else 1f).coerceIn(1f, bounds.width)
        val effH = (if (height.isFinite()) height else 1f).coerceIn(1f, bounds.height)
        val maxX = (bounds.right - effW).coerceAtLeast(bounds.left)
        val maxY = (bounds.bottom - effH).coerceAtLeast(bounds.top)
        val safeX = if (rawX.isFinite()) rawX else bounds.left
        val safeY = if (rawY.isFinite()) rawY else bounds.top
        return CapsuleRect(
            x = safeX.coerceIn(bounds.left, maxX),
            y = safeY.coerceIn(bounds.top, maxY),
            width = effW,
            height = effH,
        )
    }

    fun snapToNearestEdge(
        centerX: Float,
        centerY: Float,
        hasRtt: Boolean,
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets = CapsuleSafeInsets(),
        density: Float = 1f,
    ): CapsuleDockState {
        val d = sanitizeDensity(density)
        val bounds = computeSafeBounds(containerWidth, containerHeight, safeInsets)
        val clampedCenterX = (if (centerX.isFinite()) centerX else bounds.centerX).coerceIn(bounds.left, bounds.right)
        val clampedCenterY = (if (centerY.isFinite()) centerY else bounds.centerY).coerceIn(bounds.top, bounds.bottom)

        val distTop = abs(clampedCenterY - bounds.top)
        val distBottom = abs(bounds.bottom - clampedCenterY)
        val distLeft = abs(clampedCenterX - bounds.left)
        val distRight = abs(bounds.right - clampedCenterX)

        val minDist = minOf(distTop, distBottom, distLeft, distRight)
        val edge = when {
            distTop == minDist -> CapsuleEdge.TOP
            distBottom == minDist -> CapsuleEdge.BOTTOM
            distLeft == minDist -> CapsuleEdge.LEFT
            else -> CapsuleEdge.RIGHT
        }

        val activeSize = collapsedSize(edge, CapsuleVisualState.ACTIVE, hasRtt, d)
        val alongMargin = ALONG_EDGE_MARGIN_DP * d

        val fraction = if (edge.isHorizontal) {
            val effW = activeSize.width.coerceAtMost(bounds.width).coerceAtLeast(1f)
            val (minX, maxX) = alongRange(bounds.left, bounds.right, effW, alongMargin)
            val minCenter = minX + effW * 0.5f
            val maxCenter = maxX + effW * 0.5f
            val span = maxCenter - minCenter
            if (span > 0.5f) {
                ((clampedCenterX - minCenter) / span).coerceIn(0f, 1f)
            } else {
                0.5f
            }
        } else {
            val effH = activeSize.height.coerceAtMost(bounds.height).coerceAtLeast(1f)
            val (minY, maxY) = alongRange(bounds.top, bounds.bottom, effH, alongMargin)
            val minCenter = minY + effH * 0.5f
            val maxCenter = maxY + effH * 0.5f
            val span = maxCenter - minCenter
            if (span > 0.5f) {
                ((clampedCenterY - minCenter) / span).coerceIn(0f, 1f)
            } else {
                0.5f
            }
        }

        return CapsuleDockState(edge = edge, alongEdgeFraction = fraction)
    }

    fun computeTouchTargetRect(
        visualRect: CapsuleRect,
        edge: CapsuleEdge,
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets = CapsuleSafeInsets(),
        density: Float = 1f,
    ): CapsuleRect {
        val d = sanitizeDensity(density)
        val bounds = computeSafeBounds(containerWidth, containerHeight, safeInsets)
        val minExtent = MIN_TOUCH_TARGET_DP * d
        val targetW = maxOf(visualRect.width, minExtent).coerceAtMost(bounds.width).coerceAtLeast(1f)
        val targetH = maxOf(visualRect.height, minExtent).coerceAtMost(bounds.height).coerceAtLeast(1f)
        val maxX = (bounds.right - targetW).coerceAtLeast(bounds.left)
        val maxY = (bounds.bottom - targetH).coerceAtLeast(bounds.top)

        val x = when (edge) {
            CapsuleEdge.LEFT -> visualRect.x.coerceIn(bounds.left, maxX)
            CapsuleEdge.RIGHT -> (visualRect.right - targetW).coerceIn(bounds.left, maxX)
            CapsuleEdge.TOP, CapsuleEdge.BOTTOM -> (visualRect.centerX - targetW * 0.5f).coerceIn(bounds.left, maxX)
        }
        val y = when (edge) {
            CapsuleEdge.TOP -> visualRect.y.coerceIn(bounds.top, maxY)
            CapsuleEdge.BOTTOM -> (visualRect.bottom - targetH).coerceIn(bounds.top, maxY)
            CapsuleEdge.LEFT, CapsuleEdge.RIGHT -> (visualRect.centerY - targetH * 0.5f).coerceIn(bounds.top, maxY)
        }
        return CapsuleRect(x = x, y = y, width = targetW, height = targetH)
    }

    fun expandedPanelLayoutMode(edge: CapsuleEdge): ExpandedPanelLayoutMode = when (edge) {
        CapsuleEdge.TOP -> ExpandedPanelLayoutMode.HORIZONTAL_TOP
        CapsuleEdge.BOTTOM -> ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM
        CapsuleEdge.LEFT -> ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT
        CapsuleEdge.RIGHT -> ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT
    }

    fun estimateExpandedPanelSize(
        edge: CapsuleEdge,
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets = CapsuleSafeInsets(),
        density: Float = 1f,
    ): CapsuleSize {
        val d = sanitizeDensity(density)
        val bounds = computeSafeBounds(containerWidth, containerHeight, safeInsets)
        val marginX = (EXPANDED_PANEL_MARGIN_DP * d).coerceAtMost(bounds.width * 0.2f)
        val marginY = (EXPANDED_PANEL_MARGIN_DP * d).coerceAtMost(bounds.height * 0.2f)
        val availW = (bounds.width - marginX * 2f).coerceAtLeast(1f)
        val availH = (bounds.height - marginY * 2f).coerceAtLeast(1f)
        return if (edge.isHorizontal) {
            CapsuleSize(
                width = (HORIZONTAL_PANEL_MAX_WIDTH_DP * d).coerceAtMost(availW),
                height = (HORIZONTAL_PANEL_ESTIMATED_HEIGHT_DP * d).coerceAtMost(availH),
            )
        } else {
            CapsuleSize(
                width = (SIDE_DRAWER_MAX_WIDTH_DP * d).coerceAtMost(availW),
                height = (SIDE_DRAWER_ESTIMATED_HEIGHT_DP * d).coerceAtMost(availH),
            )
        }
    }

    fun computeExpandedPanelPlacement(
        dock: CapsuleDockState,
        hasRtt: Boolean,
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets = CapsuleSafeInsets(),
        panelWidth: Float,
        panelHeight: Float,
        density: Float = 1f,
    ): ExpandedPanelPlacement {
        val d = sanitizeDensity(density)
        val normDock = dock.normalized()
        val mode = expandedPanelLayoutMode(normDock.edge)
        val bounds = computeSafeBounds(containerWidth, containerHeight, safeInsets)
        val marginX = (EXPANDED_PANEL_MARGIN_DP * d).coerceAtMost(bounds.width * 0.2f)
        val marginY = (EXPANDED_PANEL_MARGIN_DP * d).coerceAtMost(bounds.height * 0.2f)

        val availW = (bounds.width - marginX * 2f).coerceAtLeast(1f)
        val availH = (bounds.height - marginY * 2f).coerceAtLeast(1f)
        val maxWidth = if (mode.isHorizontal) {
            (HORIZONTAL_PANEL_MAX_WIDTH_DP * d).coerceAtMost(availW)
        } else {
            (SIDE_DRAWER_MAX_WIDTH_DP * d).coerceAtMost(availW)
        }
        val maxHeight = availH

        val effW = (if (panelWidth.isFinite() && panelWidth > 0f) panelWidth else maxWidth)
            .coerceIn(1f, maxWidth)
        val effH = (if (panelHeight.isFinite() && panelHeight > 0f) panelHeight else maxHeight)
            .coerceIn(1f, maxHeight)

        val anchor = computeCollapsedRect(
            dock = normDock,
            visualState = CapsuleVisualState.ACTIVE,
            hasRtt = hasRtt,
            containerWidth = containerWidth,
            containerHeight = containerHeight,
            safeInsets = safeInsets,
            density = d,
        )

        val minX = bounds.left + marginX
        val maxX = (bounds.right - marginX - effW).coerceAtLeast(minX)
        val minY = bounds.top + marginY
        val maxY = (bounds.bottom - marginY - effH).coerceAtLeast(minY)

        return when (mode) {
            ExpandedPanelLayoutMode.HORIZONTAL_TOP -> ExpandedPanelPlacement(
                mode = mode,
                x = (anchor.centerX - effW * 0.5f).coerceIn(minX, maxX),
                y = minY,
                maxWidth = maxWidth,
                maxHeight = maxHeight,
            )
            ExpandedPanelLayoutMode.HORIZONTAL_BOTTOM -> ExpandedPanelPlacement(
                mode = mode,
                x = (anchor.centerX - effW * 0.5f).coerceIn(minX, maxX),
                y = maxY,
                maxWidth = maxWidth,
                maxHeight = maxHeight,
            )
            ExpandedPanelLayoutMode.SIDE_DRAWER_LEFT -> ExpandedPanelPlacement(
                mode = mode,
                x = minX,
                y = (anchor.centerY - effH * 0.5f).coerceIn(minY, maxY),
                maxWidth = maxWidth,
                maxHeight = maxHeight,
            )
            ExpandedPanelLayoutMode.SIDE_DRAWER_RIGHT -> ExpandedPanelPlacement(
                mode = mode,
                x = maxX,
                y = (anchor.centerY - effH * 0.5f).coerceIn(minY, maxY),
                maxWidth = maxWidth,
                maxHeight = maxHeight,
            )
        }
    }

    private data class SafeBounds(
        val left: Float,
        val top: Float,
        val right: Float,
        val bottom: Float,
    ) {
        val width: Float get() = (right - left).coerceAtLeast(1f)
        val height: Float get() = (bottom - top).coerceAtLeast(1f)
        val centerX: Float get() = left + width * 0.5f
        val centerY: Float get() = top + height * 0.5f
    }

    private fun computeSafeBounds(
        containerWidth: Float,
        containerHeight: Float,
        safeInsets: CapsuleSafeInsets,
    ): SafeBounds {
        val w = (if (containerWidth.isFinite()) containerWidth else 1f).coerceAtLeast(1f)
        val h = (if (containerHeight.isFinite()) containerHeight else 1f).coerceAtLeast(1f)
        val insets = safeInsets.sanitized()
        val left = insets.left.coerceAtMost(w - 1f).coerceAtLeast(0f)
        val right = (w - insets.right).coerceAtLeast(left + 1f).coerceAtMost(w)
        val top = insets.top.coerceAtMost(h - 1f).coerceAtLeast(0f)
        val bottom = (h - insets.bottom).coerceAtLeast(top + 1f).coerceAtMost(h)
        return SafeBounds(left = left, top = top, right = right, bottom = bottom)
    }

    private fun alongRange(
        start: Float,
        end: Float,
        extent: Float,
        margin: Float,
    ): Pair<Float, Float> {
        val slack = ((end - start) - extent).coerceAtLeast(0f)
        val effMargin = margin.coerceAtLeast(0f).coerceAtMost(slack * 0.5f)
        val minVal = start + effMargin
        val maxVal = (end - effMargin - extent).coerceAtLeast(minVal)
        return minVal to maxVal
    }

    private fun sanitizeDensity(density: Float): Float =
        if (density.isFinite() && density > 0f) density else 1f
}
