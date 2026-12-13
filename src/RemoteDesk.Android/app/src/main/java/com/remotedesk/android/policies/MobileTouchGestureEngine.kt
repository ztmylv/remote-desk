package com.remotedesk.android.policies

import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.roundToInt

enum class TouchInputMode {
    DIRECT_TOUCH,
    TRACKPAD,
}

enum class TouchEventAction {
    DOWN,
    POINTER_DOWN,
    MOVE,
    POINTER_UP,
    UP,
    CANCEL,
}

data class TouchPointer(
    val id: Int,
    val x: Float,
    val y: Float,
)

data class TouchGestureConfig(
    val touchSlopDp: Float = 8.0f,
    val dragSlopDp: Float = 6.0f,
    val longPressMs: Long = 380L,
    val doubleTapMs: Long = 320L,
    val doubleTapSnapRadiusDp: Float = 24.0f,
    val twoFingerTapMs: Long = 280L,
    val twoFingerTapSlopDp: Float = 12.0f,
    val pinchSpanRatioThreshold: Float = 0.08f,
    val pinchSpanDeltaDpThreshold: Float = 18.0f,
    val trackpadSensitivity: Float = 1.25f,
    val trackpadSlowSpeedDpPerSec: Float = 80.0f,
    val trackpadFastSpeedDpPerSec: Float = 900.0f,
    val trackpadMinAccel: Float = 0.6f,
    val trackpadMaxAccel: Float = 2.2f,
)

sealed interface TouchFeedbackEvent {
    data class TapRipple(val x: Float, val y: Float, val isRightClick: Boolean) : TouchFeedbackEvent
    data class LongPressArmed(val x: Float, val y: Float) : TouchFeedbackEvent
    data class DragActive(val x: Float, val y: Float) : TouchFeedbackEvent
    data object DragEnded : TouchFeedbackEvent
    data object Clear : TouchFeedbackEvent
}

interface TouchInputSink {
    fun sendMousePosition(x: Short, y: Short, refWidth: Short, refHeight: Short)
    fun sendMouseButton(pressed: Boolean, button: Int)
    fun sendScrollV(highResDelta: Short)
    fun sendScrollH(highResDelta: Short)
    fun onViewportChanged(transform: ViewportTransformState)
    fun onVirtualCursorChanged(streamX: Float, streamY: Float, viewX: Float, viewY: Float, isDragging: Boolean)
    fun onHapticFeedback()
    fun onVisualFeedback(event: TouchFeedbackEvent)
    fun onFlingStateChanged(active: Boolean)
    fun scheduleLongPress(delayMs: Long, token: Int)
    fun cancelLongPress()
}

/**
 * Pure-Kotlin dual-mode mobile touch gesture state machine implementing the unified
 * Tablet Touch (DIRECT_TOUCH) and Trackpad (TRACKPAD) interaction contract.
 */
class MobileTouchGestureEngine(
    private val sink: TouchInputSink,
    initialMode: TouchInputMode = TouchInputMode.DIRECT_TOUCH,
    private var config: TouchGestureConfig = TouchGestureConfig(),
    private val scrollEngine: TouchScrollInertiaEngine = TouchScrollInertiaEngine(),
) {
    private enum class GestureState {
        IDLE,
        SINGLE_PENDING,
        LONG_PRESS_ARMED,
        DIRECT_SCROLLING,
        TRACKPAD_MOVING,
        LEFT_DRAGGING,
        MULTI_PENDING,
        MULTI_PINCH_PAN,
        MULTI_SCROLL,
        MULTI_COOLDOWN,
    }

    var mode: TouchInputMode = initialMode
        private set

    var hostWidth: Int = 1080
        private set

    var hostHeight: Int = 1920
        private set

    var streamWidth: Int = 1920
        private set

    var streamHeight: Int = 1080
        private set

    var density: Float = 2.0f
        private set

    var viewport: ViewportTransformState = ViewportTransformState()
        private set

    var virtualCursorX: Float = 960f
        private set

    var virtualCursorY: Float = 540f
        private set

    var isLeftButtonPressed: Boolean = false
        private set

    val isFlinging: Boolean
        get() = scrollEngine.isFlinging

    private var state: GestureState = GestureState.IDLE
    private var hasUserMovedVirtualCursor: Boolean = false

    private var activePointerId: Int = -1
    private var singleDownX: Float = 0f
    private var singleDownY: Float = 0f
    private var singlePrevX: Float = 0f
    private var singlePrevY: Float = 0f
    private var singlePrevTimeMs: Long = 0L

    private var longPressAnchorX: Float = 0f
    private var longPressAnchorY: Float = 0f
    private var activeLongPressToken: Int = 0

    // Double-tap tracking (direct touch snaps coordinates; trackpad also supports tap-and-hold drag).
    private var lastDirectTapTimeMs: Long = 0L
    private var lastDirectTapX: Float = 0f
    private var lastDirectTapY: Float = 0f

    private var lastTrackpadTapTimeMs: Long = 0L
    private var lastTrackpadTapX: Float = 0f
    private var lastTrackpadTapY: Float = 0f
    private var isPotentialTrackpadDoubleTapDrag: Boolean = false
    private var swallowedFlingClick: Boolean = false

    // Two-finger tracking.
    private var twoFingerDownTimeMs: Long = 0L
    private var twoFingerStartCenterX: Float = 0f
    private var twoFingerStartCenterY: Float = 0f
    private var twoFingerPrevCenterX: Float = 0f
    private var twoFingerPrevCenterY: Float = 0f
    private var twoFingerStartSpan: Float = 0f
    private var twoFingerPrevSpan: Float = 0f
    private var twoFingerMoved: Boolean = false

    fun updateConfig(newConfig: TouchGestureConfig) {
        config = newConfig
    }

    fun setTrackpadSensitivity(sensitivity: Float) {
        config = config.copy(trackpadSensitivity = sensitivity.coerceIn(0.4f, 3.0f))
    }

    fun setMode(newMode: TouchInputMode) {
        if (mode == newMode) return
        cancelActiveInteraction()
        mode = newMode
        notifyVirtualCursor()
    }

    fun updateMetrics(
        hostWidth: Int,
        hostHeight: Int,
        streamWidth: Int,
        streamHeight: Int,
        density: Float,
    ) {
        val safeHostW = hostWidth.coerceAtLeast(1)
        val safeHostH = hostHeight.coerceAtLeast(1)
        val safeStreamW = streamWidth.coerceAtLeast(1)
        val safeStreamH = streamHeight.coerceAtLeast(1)
        val safeDensity = if (density.isFinite() && density > 0f) density else 1.0f

        val prevStreamW = this.streamWidth
        val prevStreamH = this.streamHeight

        this.hostWidth = safeHostW
        this.hostHeight = safeHostH
        this.streamWidth = safeStreamW
        this.streamHeight = safeStreamH
        this.density = safeDensity

        if (!hasUserMovedVirtualCursor) {
            virtualCursorX = (safeStreamW - 1) * 0.5f
            virtualCursorY = (safeStreamH - 1) * 0.5f
        } else if (prevStreamW != safeStreamW || prevStreamH != safeStreamH) {
            val nx = virtualCursorX / (prevStreamW - 1).coerceAtLeast(1).toFloat()
            val ny = virtualCursorY / (prevStreamH - 1).coerceAtLeast(1).toFloat()
            virtualCursorX = nx * (safeStreamW - 1).coerceAtLeast(0).toFloat()
            virtualCursorY = ny * (safeStreamH - 1).coerceAtLeast(0).toFloat()
            clampVirtualCursor()
        }

        val clampedViewport = MobileViewportTransform.clampPan(
            state = viewport,
            hostWidth = safeHostW,
            hostHeight = safeHostH,
            streamWidth = safeStreamW,
            streamHeight = safeStreamH,
        )
        if (clampedViewport != viewport) {
            viewport = clampedViewport
            sink.onViewportChanged(viewport)
        }
        notifyVirtualCursor()
    }

    fun resetZoom() {
        val reset = ViewportTransformState()
        if (viewport != reset) {
            viewport = reset
            sink.onViewportChanged(viewport)
            notifyVirtualCursor()
        }
    }

    fun setVirtualCursorForTest(x: Float, y: Float) {
        virtualCursorX = x
        virtualCursorY = y
        hasUserMovedVirtualCursor = true
        clampVirtualCursor()
        notifyVirtualCursor()
    }

    fun onTouchEvent(
        action: TouchEventAction,
        pointers: List<TouchPointer>,
        timeMs: Long,
        actionPointerId: Int = -1,
    ) {
        when (action) {
            TouchEventAction.DOWN -> {
                val p = pointers.firstOrNull() ?: return
                handleSingleDown(p, timeMs)
            }
            TouchEventAction.POINTER_DOWN -> {
                handlePointerDown(pointers, timeMs)
            }
            TouchEventAction.MOVE -> {
                handleMove(pointers, timeMs)
            }
            TouchEventAction.POINTER_UP -> {
                handlePointerUp(pointers, actionPointerId, timeMs)
            }
            TouchEventAction.UP -> {
                handleUp(pointers, timeMs)
            }
            TouchEventAction.CANCEL -> {
                cancelActiveInteraction()
            }
        }
    }

    fun onLongPressTimeout(token: Int) {
        if (token != activeLongPressToken || state != GestureState.SINGLE_PENDING) return
        swallowedFlingClick = false
        state = GestureState.LONG_PRESS_ARMED
        longPressAnchorX = singlePrevX
        longPressAnchorY = singlePrevY
        sink.onHapticFeedback()
        val feedbackPoint = currentFeedbackPoint(longPressAnchorX, longPressAnchorY)
        sink.onVisualFeedback(TouchFeedbackEvent.LongPressArmed(feedbackPoint.x, feedbackPoint.y))
    }

    fun onFlingFrame(dtSec: Float) {
        if (!scrollEngine.isFlinging) {
            sink.onFlingStateChanged(false)
            return
        }
        val emission = scrollEngine.stepFling(dtSec)
        emitScroll(emission)
        if (!scrollEngine.isFlinging) {
            sink.onFlingStateChanged(false)
        }
    }

    fun cancelActiveInteraction() {
        val wasPinching = (state == GestureState.MULTI_PINCH_PAN)
        cancelLongPressTimer()
        stopFlingIfActive()
        releaseLeftButtonIfPressed()
        state = GestureState.IDLE
        activePointerId = -1
        isPotentialTrackpadDoubleTapDrag = false
        swallowedFlingClick = false
        twoFingerMoved = false
        if (wasPinching) {
            snapZoomIfNearOne()
        }
        sink.onVisualFeedback(TouchFeedbackEvent.Clear)
        notifyVirtualCursor()
    }

    private fun handleSingleDown(pointer: TouchPointer, timeMs: Long) {
        cancelLongPressTimer()
        releaseLeftButtonIfPressed()
        activePointerId = pointer.id
        singleDownX = pointer.x
        singleDownY = pointer.y
        singlePrevX = pointer.x
        singlePrevY = pointer.y
        singlePrevTimeMs = timeMs
        isPotentialTrackpadDoubleTapDrag = false

        val wasHighSpeedFling = scrollEngine.isHighSpeedFlinging
        stopFlingIfActive()
        swallowedFlingClick = wasHighSpeedFling

        if (mode == TouchInputMode.TRACKPAD && !wasHighSpeedFling) {
            val withinTime = (timeMs - lastTrackpadTapTimeMs) in 0L..config.doubleTapMs
            val withinRadius = distDp(pointer.x, pointer.y, lastTrackpadTapX, lastTrackpadTapY) <= config.doubleTapSnapRadiusDp
            isPotentialTrackpadDoubleTapDrag = withinTime && withinRadius
        }

        state = GestureState.SINGLE_PENDING
        scheduleLongPressTimer()
    }

    private fun handlePointerDown(pointers: List<TouchPointer>, timeMs: Long) {
        cancelLongPressTimer()
        stopFlingIfActive()
        if (isLeftButtonPressed) {
            releaseLeftButtonIfPressed()
            sink.onVisualFeedback(TouchFeedbackEvent.DragEnded)
        } else if (state == GestureState.LONG_PRESS_ARMED) {
            sink.onVisualFeedback(TouchFeedbackEvent.Clear)
        }

        if (pointers.size == 2) {
            initTwoFingerSession(pointers[0], pointers[1], timeMs)
            state = GestureState.MULTI_PENDING
        } else if (pointers.size > 2) {
            // 3+ fingers: suppress gesture until lifted cleanly.
            state = GestureState.MULTI_COOLDOWN
        }
    }

    private fun handleMove(pointers: List<TouchPointer>, timeMs: Long) {
        if (pointers.isEmpty()) return

        if (pointers.size == 2 && (state == GestureState.MULTI_PENDING ||
                state == GestureState.MULTI_PINCH_PAN ||
                state == GestureState.MULTI_SCROLL)
        ) {
            handleTwoFingerMove(pointers[0], pointers[1], timeMs)
            return
        }

        if (pointers.size != 1) return
        val pointer = pointers.firstOrNull { it.id == activePointerId } ?: pointers[0]
        activePointerId = pointer.id

        when (state) {
            GestureState.SINGLE_PENDING -> handleSinglePendingMove(pointer, timeMs)
            GestureState.LONG_PRESS_ARMED -> handleLongPressArmedMove(pointer, timeMs)
            GestureState.DIRECT_SCROLLING -> handleDirectScrollMove(pointer, timeMs)
            GestureState.TRACKPAD_MOVING -> handleTrackpadMove(pointer, timeMs)
            GestureState.LEFT_DRAGGING -> handleLeftDraggingMove(pointer, timeMs)
            GestureState.IDLE,
            GestureState.MULTI_PENDING,
            GestureState.MULTI_PINCH_PAN,
            GestureState.MULTI_SCROLL,
            GestureState.MULTI_COOLDOWN,
            -> Unit
        }
    }

    private fun handlePointerUp(pointers: List<TouchPointer>, actionPointerId: Int, timeMs: Long) {
        if (pointers.size == 2) {
            when (state) {
                GestureState.MULTI_PENDING -> {
                    val elapsed = timeMs - twoFingerDownTimeMs
                    if (!twoFingerMoved && elapsed in 0L..config.twoFingerTapMs) {
                        performRightClickAt(twoFingerStartCenterX, twoFingerStartCenterY)
                    }
                }
                GestureState.MULTI_SCROLL -> {
                    if (scrollEngine.endGestureAndMaybeStartFling(timeMs)) {
                        sink.onFlingStateChanged(true)
                    }
                }
                GestureState.MULTI_PINCH_PAN -> {
                    snapZoomIfNearOne()
                }
                else -> Unit
            }
            state = GestureState.MULTI_COOLDOWN
        } else if (pointers.size > 2) {
            val remaining = pointers.filter { it.id != actionPointerId }
            if (remaining.size == 2 && state == GestureState.MULTI_COOLDOWN) {
                initTwoFingerSession(remaining[0], remaining[1], timeMs)
            }
        }
    }

    private fun handleUp(pointers: List<TouchPointer>, timeMs: Long) {
        cancelLongPressTimer()
        val pointer = pointers.firstOrNull { it.id == activePointerId } ?: pointers.firstOrNull()
        val upX = pointer?.x ?: singlePrevX
        val upY = pointer?.y ?: singlePrevY

        when (state) {
            GestureState.SINGLE_PENDING -> {
                if (swallowedFlingClick) {
                    // High-speed momentum brake tap intentionally swallows the click.
                } else if (mode == TouchInputMode.DIRECT_TOUCH) {
                    val withinTime = (timeMs - lastDirectTapTimeMs) in 0L..config.doubleTapMs
                    val withinSnap = distDp(singleDownX, singleDownY, lastDirectTapX, lastDirectTapY) <= config.doubleTapSnapRadiusDp
                    val clickX = if (withinTime && withinSnap) lastDirectTapX else singleDownX
                    val clickY = if (withinTime && withinSnap) lastDirectTapY else singleDownY
                    lastDirectTapTimeMs = timeMs
                    lastDirectTapX = clickX
                    lastDirectTapY = clickY
                    performLeftClickAt(clickX, clickY)
                } else {
                    if (isPotentialTrackpadDoubleTapDrag) {
                        lastTrackpadTapTimeMs = 0L
                    } else {
                        lastTrackpadTapTimeMs = timeMs
                        lastTrackpadTapX = singleDownX
                        lastTrackpadTapY = singleDownY
                    }
                    performLeftClickAt(upX, upY)
                }
            }
            GestureState.LONG_PRESS_ARMED -> {
                performRightClickAt(longPressAnchorX, longPressAnchorY)
            }
            GestureState.LEFT_DRAGGING -> {
                releaseLeftButtonIfPressed()
                sink.onVisualFeedback(TouchFeedbackEvent.DragEnded)
                notifyVirtualCursor()
            }
            GestureState.DIRECT_SCROLLING -> {
                if (scrollEngine.endGestureAndMaybeStartFling(timeMs)) {
                    sink.onFlingStateChanged(true)
                }
            }
            GestureState.MULTI_PINCH_PAN -> {
                snapZoomIfNearOne()
            }
            GestureState.MULTI_SCROLL -> {
                if (scrollEngine.endGestureAndMaybeStartFling(timeMs)) {
                    sink.onFlingStateChanged(true)
                }
            }
            GestureState.TRACKPAD_MOVING,
            GestureState.MULTI_PENDING,
            GestureState.MULTI_COOLDOWN,
            GestureState.IDLE,
            -> Unit
        }

        state = GestureState.IDLE
        activePointerId = -1
        isPotentialTrackpadDoubleTapDrag = false
        swallowedFlingClick = false
        twoFingerMoved = false
    }

    private fun handleSinglePendingMove(pointer: TouchPointer, timeMs: Long) {
        val travelDp = distDp(pointer.x, pointer.y, singleDownX, singleDownY)
        if (travelDp < config.touchSlopDp) {
            singlePrevX = pointer.x
            singlePrevY = pointer.y
            singlePrevTimeMs = timeMs
            return
        }

        cancelLongPressTimer()
        swallowedFlingClick = false
        if (mode == TouchInputMode.DIRECT_TOUCH) {
            startDirectScroll(pointer, timeMs)
        } else if (isPotentialTrackpadDoubleTapDrag) {
            state = GestureState.LEFT_DRAGGING
            sendCurrentVirtualCursorPosition()
            pressLeftButton()
            advanceTrackpadCursor(pointer.x - singlePrevX, pointer.y - singlePrevY, timeMs - singlePrevTimeMs)
            singlePrevX = pointer.x
            singlePrevY = pointer.y
            singlePrevTimeMs = timeMs
            val pt = currentVirtualCursorViewPoint()
            sink.onVisualFeedback(TouchFeedbackEvent.DragActive(pt.x, pt.y))
        } else {
            state = GestureState.TRACKPAD_MOVING
            advanceTrackpadCursor(pointer.x - singlePrevX, pointer.y - singlePrevY, timeMs - singlePrevTimeMs)
            singlePrevX = pointer.x
            singlePrevY = pointer.y
            singlePrevTimeMs = timeMs
        }
    }

    private fun handleLongPressArmedMove(pointer: TouchPointer, timeMs: Long) {
        val travelDp = distDp(pointer.x, pointer.y, longPressAnchorX, longPressAnchorY)
        if (travelDp < config.dragSlopDp) {
            return
        }

        state = GestureState.LEFT_DRAGGING
        if (mode == TouchInputMode.DIRECT_TOUCH) {
            sendAbsoluteCursorPosition(longPressAnchorX, longPressAnchorY)
            pressLeftButton()
            sendAbsoluteCursorPosition(pointer.x, pointer.y)
            sink.onVisualFeedback(TouchFeedbackEvent.DragActive(pointer.x, pointer.y))
        } else {
            sendCurrentVirtualCursorPosition()
            pressLeftButton()
            advanceTrackpadCursor(pointer.x - longPressAnchorX, pointer.y - longPressAnchorY, timeMs - singlePrevTimeMs)
            val pt = currentVirtualCursorViewPoint()
            sink.onVisualFeedback(TouchFeedbackEvent.DragActive(pt.x, pt.y))
        }
        singlePrevX = pointer.x
        singlePrevY = pointer.y
        singlePrevTimeMs = timeMs
    }

    private fun startDirectScroll(pointer: TouchPointer, timeMs: Long) {
        state = GestureState.DIRECT_SCROLLING
        // Position remote cursor at finger landing point so wheel events hit the target scrollable pane.
        sendAbsoluteCursorPosition(singleDownX, singleDownY)
        scrollEngine.beginGesture()
        val dxDp = (pointer.x - singleDownX) / density
        val dyDp = (pointer.y - singleDownY) / density
        emitScroll(scrollEngine.onDragDelta(dxDp, dyDp, timeMs))
        singlePrevX = pointer.x
        singlePrevY = pointer.y
        singlePrevTimeMs = timeMs
    }

    private fun handleDirectScrollMove(pointer: TouchPointer, timeMs: Long) {
        val dxDp = (pointer.x - singlePrevX) / density
        val dyDp = (pointer.y - singlePrevY) / density
        singlePrevX = pointer.x
        singlePrevY = pointer.y
        singlePrevTimeMs = timeMs
        emitScroll(scrollEngine.onDragDelta(dxDp, dyDp, timeMs))
    }

    private fun handleTrackpadMove(pointer: TouchPointer, timeMs: Long) {
        val dx = pointer.x - singlePrevX
        val dy = pointer.y - singlePrevY
        val dtMs = timeMs - singlePrevTimeMs
        singlePrevX = pointer.x
        singlePrevY = pointer.y
        singlePrevTimeMs = timeMs
        advanceTrackpadCursor(dx, dy, dtMs)
    }

    private fun handleLeftDraggingMove(pointer: TouchPointer, timeMs: Long) {
        if (mode == TouchInputMode.DIRECT_TOUCH) {
            singlePrevX = pointer.x
            singlePrevY = pointer.y
            singlePrevTimeMs = timeMs
            sendAbsoluteCursorPosition(pointer.x, pointer.y)
            sink.onVisualFeedback(TouchFeedbackEvent.DragActive(pointer.x, pointer.y))
        } else {
            val dx = pointer.x - singlePrevX
            val dy = pointer.y - singlePrevY
            val dtMs = timeMs - singlePrevTimeMs
            singlePrevX = pointer.x
            singlePrevY = pointer.y
            singlePrevTimeMs = timeMs
            advanceTrackpadCursor(dx, dy, dtMs)
            val pt = currentVirtualCursorViewPoint()
            sink.onVisualFeedback(TouchFeedbackEvent.DragActive(pt.x, pt.y))
        }
    }

    private fun initTwoFingerSession(p0: TouchPointer, p1: TouchPointer, timeMs: Long) {
        val cx = (p0.x + p1.x) * 0.5f
        val cy = (p0.y + p1.y) * 0.5f
        val span = hypot(p1.x - p0.x, p1.y - p0.y).coerceAtLeast(1f)
        twoFingerDownTimeMs = timeMs
        twoFingerStartCenterX = cx
        twoFingerStartCenterY = cy
        twoFingerPrevCenterX = cx
        twoFingerPrevCenterY = cy
        twoFingerStartSpan = span
        twoFingerPrevSpan = span
        twoFingerMoved = false
    }

    private fun handleTwoFingerMove(p0: TouchPointer, p1: TouchPointer, timeMs: Long) {
        val cx = (p0.x + p1.x) * 0.5f
        val cy = (p0.y + p1.y) * 0.5f
        val span = hypot(p1.x - p0.x, p1.y - p0.y).coerceAtLeast(1f)

        val centerMoveDp = distDp(cx, cy, twoFingerStartCenterX, twoFingerStartCenterY)
        val spanDeltaDp = abs(span - twoFingerStartSpan) / density
        val spanRatio = span / twoFingerStartSpan.coerceAtLeast(1f)
        val isPinchTrigger = abs(spanRatio - 1f) >= config.pinchSpanRatioThreshold ||
            spanDeltaDp >= config.pinchSpanDeltaDpThreshold

        if (centerMoveDp > config.twoFingerTapSlopDp || isPinchTrigger) {
            twoFingerMoved = true
        }

        if (state == GestureState.MULTI_PENDING) {
            if (mode == TouchInputMode.DIRECT_TOUCH) {
                if (isPinchTrigger || centerMoveDp >= config.touchSlopDp) {
                    state = GestureState.MULTI_PINCH_PAN
                    // Reset prev anchors to start so the initial threshold transition is smooth.
                    twoFingerPrevCenterX = twoFingerStartCenterX
                    twoFingerPrevCenterY = twoFingerStartCenterY
                    twoFingerPrevSpan = twoFingerStartSpan
                }
            } else {
                // TRACKPAD disambiguation: lock once per two-finger gesture.
                if (isPinchTrigger) {
                    state = GestureState.MULTI_PINCH_PAN
                    twoFingerPrevCenterX = twoFingerStartCenterX
                    twoFingerPrevCenterY = twoFingerStartCenterY
                    twoFingerPrevSpan = twoFingerStartSpan
                } else if (centerMoveDp >= config.touchSlopDp) {
                    if (viewport.isZoomed) {
                        state = GestureState.MULTI_PINCH_PAN
                        twoFingerPrevCenterX = twoFingerStartCenterX
                        twoFingerPrevCenterY = twoFingerStartCenterY
                        twoFingerPrevSpan = twoFingerStartSpan
                    } else {
                        state = GestureState.MULTI_SCROLL
                        sendCurrentVirtualCursorPosition()
                        scrollEngine.beginGesture()
                        twoFingerPrevCenterX = twoFingerStartCenterX
                        twoFingerPrevCenterY = twoFingerStartCenterY
                    }
                }
            }
        }

        when (state) {
            GestureState.MULTI_PINCH_PAN -> {
                val factor = span / twoFingerPrevSpan.coerceAtLeast(1f)
                val updated = MobileViewportTransform.applyPinchAndPan(
                    current = viewport,
                    prevFocusX = twoFingerPrevCenterX,
                    prevFocusY = twoFingerPrevCenterY,
                    currFocusX = cx,
                    currFocusY = cy,
                    scaleFactor = factor,
                    hostWidth = hostWidth,
                    hostHeight = hostHeight,
                    streamWidth = streamWidth,
                    streamHeight = streamHeight,
                )
                twoFingerPrevCenterX = cx
                twoFingerPrevCenterY = cy
                twoFingerPrevSpan = span
                if (updated != viewport) {
                    viewport = updated
                    sink.onViewportChanged(viewport)
                    notifyVirtualCursor()
                }
            }
            GestureState.MULTI_SCROLL -> {
                val dxDp = (cx - twoFingerPrevCenterX) / density
                val dyDp = (cy - twoFingerPrevCenterY) / density
                twoFingerPrevCenterX = cx
                twoFingerPrevCenterY = cy
                twoFingerPrevSpan = span
                emitScroll(scrollEngine.onDragDelta(dxDp, dyDp, timeMs))
            }
            else -> {
                twoFingerPrevCenterX = cx
                twoFingerPrevCenterY = cy
                twoFingerPrevSpan = span
            }
        }
    }

    private fun advanceTrackpadCursor(dxPx: Float, dyPx: Float, dtMs: Long) {
        if (dxPx == 0f && dyPx == 0f) return
        val dxDp = dxPx / density
        val dyDp = dyPx / density
        val distDp = hypot(dxDp, dyDp)
        val dtSec = (dtMs.coerceIn(4L, 100L)).toFloat() / 1000f
        val speedDpPerSec = distDp / dtSec

        val accel = computeTrackpadAcceleration(speedDpPerSec)
        val rect = MobileViewportTransform.computeLetterboxRect(
            hostWidth = hostWidth,
            hostHeight = hostHeight,
            streamWidth = streamWidth,
            streamHeight = streamHeight,
        )
        // Uniform isotropic scale: stream pixels per displayed video dp (identical for X and Y in all orientations).
        val drawWidthDp = (rect.drawWidth.coerceAtLeast(1).toFloat() / density).coerceAtLeast(1f)
        val baseStreamPerDp = streamWidth.toFloat() / drawWidthDp
        val gain = (baseStreamPerDp * config.trackpadSensitivity * accel) / viewport.zoomScale.coerceAtLeast(1.0f)

        virtualCursorX += dxDp * gain
        virtualCursorY += dyDp * gain
        hasUserMovedVirtualCursor = true
        clampVirtualCursor()
        notifyVirtualCursor()
        sendCurrentVirtualCursorPosition()
    }

    internal fun computeTrackpadAcceleration(speedDpPerSec: Float): Float {
        val slow = config.trackpadSlowSpeedDpPerSec
        val fast = config.trackpadFastSpeedDpPerSec
        if (speedDpPerSec <= slow) return config.trackpadMinAccel
        if (speedDpPerSec >= fast) return config.trackpadMaxAccel
        val t = ((speedDpPerSec - slow) / (fast - slow)).coerceIn(0f, 1f)
        val smooth = t * t * (3f - 2f * t)
        return config.trackpadMinAccel + (config.trackpadMaxAccel - config.trackpadMinAccel) * smooth
    }

    private fun performLeftClickAt(viewX: Float, viewY: Float) {
        if (mode == TouchInputMode.DIRECT_TOUCH) {
            sendAbsoluteCursorPosition(viewX, viewY)
            sink.onVisualFeedback(TouchFeedbackEvent.TapRipple(viewX, viewY, isRightClick = false))
        } else {
            sendCurrentVirtualCursorPosition()
            val pt = currentVirtualCursorViewPoint()
            sink.onVisualFeedback(TouchFeedbackEvent.TapRipple(pt.x, pt.y, isRightClick = false))
        }
        sink.sendMouseButton(pressed = true, button = BTN_LEFT)
        sink.sendMouseButton(pressed = false, button = BTN_LEFT)
    }

    private fun performRightClickAt(viewX: Float, viewY: Float) {
        if (mode == TouchInputMode.DIRECT_TOUCH) {
            sendAbsoluteCursorPosition(viewX, viewY)
            sink.onVisualFeedback(TouchFeedbackEvent.TapRipple(viewX, viewY, isRightClick = true))
        } else {
            sendCurrentVirtualCursorPosition()
            val pt = currentVirtualCursorViewPoint()
            sink.onVisualFeedback(TouchFeedbackEvent.TapRipple(pt.x, pt.y, isRightClick = true))
        }
        sink.sendMouseButton(pressed = true, button = BTN_RIGHT)
        sink.sendMouseButton(pressed = false, button = BTN_RIGHT)
    }

    private fun pressLeftButton() {
        if (!isLeftButtonPressed) {
            isLeftButtonPressed = true
            sink.sendMouseButton(pressed = true, button = BTN_LEFT)
            notifyVirtualCursor()
        }
    }

    private fun releaseLeftButtonIfPressed() {
        if (isLeftButtonPressed) {
            isLeftButtonPressed = false
            sink.sendMouseButton(pressed = false, button = BTN_LEFT)
        }
    }

    private fun sendAbsoluteCursorPosition(viewX: Float, viewY: Float) {
        val (sx, sy) = MobileViewportTransform.mapViewToStream(
            viewX = viewX,
            viewY = viewY,
            transform = viewport,
            hostWidth = hostWidth,
            hostHeight = hostHeight,
            streamWidth = streamWidth,
            streamHeight = streamHeight,
        )
        virtualCursorX = sx.toFloat()
        virtualCursorY = sy.toFloat()
        hasUserMovedVirtualCursor = true
        sink.sendMousePosition(
            x = sx,
            y = sy,
            refWidth = streamWidth.coerceAtMost(Short.MAX_VALUE.toInt()).toShort(),
            refHeight = streamHeight.coerceAtMost(Short.MAX_VALUE.toInt()).toShort(),
        )
    }

    private fun sendCurrentVirtualCursorPosition() {
        val refW = streamWidth.coerceAtLeast(1).coerceAtMost(Short.MAX_VALUE.toInt()).toShort()
        val refH = streamHeight.coerceAtLeast(1).coerceAtMost(Short.MAX_VALUE.toInt()).toShort()
        val x = virtualCursorX.roundToInt().coerceIn(0, (refW - 1).coerceAtLeast(0)).toShort()
        val y = virtualCursorY.roundToInt().coerceIn(0, (refH - 1).coerceAtLeast(0)).toShort()
        sink.sendMousePosition(x = x, y = y, refWidth = refW, refHeight = refH)
    }

    private fun emitScroll(emission: ScrollEmission) {
        if (emission.scrollV.toInt() != 0) {
            sink.sendScrollV(emission.scrollV)
        }
        if (emission.scrollH.toInt() != 0) {
            sink.sendScrollH(emission.scrollH)
        }
    }

    private fun snapZoomIfNearOne() {
        if (viewport.zoomScale < MobileViewportTransform.END_PINCH_RESET_ZOOM) {
            resetZoom()
        }
    }

    private fun stopFlingIfActive() {
        val wasFlinging = scrollEngine.isFlinging
        scrollEngine.stopFling()
        if (wasFlinging) {
            sink.onFlingStateChanged(false)
        }
    }

    private fun scheduleLongPressTimer() {
        activeLongPressToken += 1
        sink.scheduleLongPress(config.longPressMs, activeLongPressToken)
    }

    private fun cancelLongPressTimer() {
        activeLongPressToken += 1
        sink.cancelLongPress()
    }

    private fun clampVirtualCursor() {
        val maxX = (streamWidth - 1).coerceAtLeast(0).toFloat()
        val maxY = (streamHeight - 1).coerceAtLeast(0).toFloat()
        virtualCursorX = virtualCursorX.coerceIn(0f, maxX)
        virtualCursorY = virtualCursorY.coerceIn(0f, maxY)
    }

    private fun currentVirtualCursorViewPoint(): FloatPoint = MobileViewportTransform.mapStreamToView(
        streamX = virtualCursorX,
        streamY = virtualCursorY,
        transform = viewport,
        hostWidth = hostWidth,
        hostHeight = hostHeight,
        streamWidth = streamWidth,
        streamHeight = streamHeight,
    )

    private fun currentFeedbackPoint(directX: Float, directY: Float): FloatPoint =
        if (mode == TouchInputMode.DIRECT_TOUCH) {
            FloatPoint(directX, directY)
        } else {
            currentVirtualCursorViewPoint()
        }

    private fun notifyVirtualCursor() {
        val pt = currentVirtualCursorViewPoint()
        sink.onVirtualCursorChanged(
            streamX = virtualCursorX,
            streamY = virtualCursorY,
            viewX = pt.x,
            viewY = pt.y,
            isDragging = isLeftButtonPressed,
        )
    }

    private fun distDp(x1: Float, y1: Float, x2: Float, y2: Float): Float =
        hypot(x1 - x2, y1 - y2) / density

    companion object {
        const val BTN_LEFT: Int = 0x01
        const val BTN_RIGHT: Int = 0x03
    }
}
