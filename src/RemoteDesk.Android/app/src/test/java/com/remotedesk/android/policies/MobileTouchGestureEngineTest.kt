package com.remotedesk.android.policies

import com.remotedesk.android.ui.viewmodel.AndroidTouchMode
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class MobileTouchGestureEngineTest {

    private sealed interface RecordedEvent {
        data class MousePos(val x: Short, val y: Short, val refW: Short, val refH: Short) : RecordedEvent
        data class MouseBtn(val pressed: Boolean, val button: Int) : RecordedEvent
        data class ScrollV(val delta: Short) : RecordedEvent
        data class ScrollH(val delta: Short) : RecordedEvent
        data class Viewport(val state: ViewportTransformState) : RecordedEvent
        data object Haptic : RecordedEvent
        data class Feedback(val event: TouchFeedbackEvent) : RecordedEvent
        data class Fling(val active: Boolean) : RecordedEvent
    }

    private class RecordingSink : TouchInputSink {
        val events = mutableListOf<RecordedEvent>()
        var scheduledLongPressToken: Int? = null
        var longPressCancelledCount: Int = 0
        var lastCursorStreamX: Float = 0f
        var lastCursorStreamY: Float = 0f
        var lastCursorDragging: Boolean = false

        override fun sendMousePosition(x: Short, y: Short, refWidth: Short, refHeight: Short) {
            events.add(RecordedEvent.MousePos(x, y, refWidth, refHeight))
        }

        override fun sendMouseButton(pressed: Boolean, button: Int) {
            events.add(RecordedEvent.MouseBtn(pressed, button))
        }

        override fun sendScrollV(highResDelta: Short) {
            events.add(RecordedEvent.ScrollV(highResDelta))
        }

        override fun sendScrollH(highResDelta: Short) {
            events.add(RecordedEvent.ScrollH(highResDelta))
        }

        override fun onViewportChanged(transform: ViewportTransformState) {
            events.add(RecordedEvent.Viewport(transform))
        }

        override fun onVirtualCursorChanged(
            streamX: Float,
            streamY: Float,
            viewX: Float,
            viewY: Float,
            isDragging: Boolean,
        ) {
            lastCursorStreamX = streamX
            lastCursorStreamY = streamY
            lastCursorDragging = isDragging
        }

        override fun onHapticFeedback() {
            events.add(RecordedEvent.Haptic)
        }

        override fun onVisualFeedback(event: TouchFeedbackEvent) {
            events.add(RecordedEvent.Feedback(event))
        }

        override fun onFlingStateChanged(active: Boolean) {
            events.add(RecordedEvent.Fling(active))
        }

        override fun scheduleLongPress(delayMs: Long, token: Int) {
            scheduledLongPressToken = token
        }

        override fun cancelLongPress() {
            scheduledLongPressToken = null
            longPressCancelledCount++
        }

        fun buttonEvents(): List<RecordedEvent.MouseBtn> = events.filterIsInstance<RecordedEvent.MouseBtn>()
        fun scrollVTotal(): Int = events.filterIsInstance<RecordedEvent.ScrollV>().sumOf { it.delta.toInt() }
        fun scrollHTotal(): Int = events.filterIsInstance<RecordedEvent.ScrollH>().sumOf { it.delta.toInt() }
        fun mousePositions(): List<RecordedEvent.MousePos> = events.filterIsInstance<RecordedEvent.MousePos>()
        fun clear() = events.clear()
    }

    private fun createEngine(
        mode: TouchInputMode,
        hostW: Int = 1920,
        hostH: Int = 1080,
        streamW: Int = 1920,
        streamH: Int = 1080,
        density: Float = 2.0f,
    ): Pair<MobileTouchGestureEngine, RecordingSink> {
        val sink = RecordingSink()
        val engine = MobileTouchGestureEngine(sink = sink, initialMode = mode)
        engine.updateMetrics(hostW, hostH, streamW, streamH, density)
        sink.clear()
        return engine to sink
    }

    @Test
    fun directTouchSingleSwipeScrollsNaturallyWithoutPressingLeftButton() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Finger lands at (500, 300) and swipes downward (y increases -> natural scrollV > 0).
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 300f)), 100L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 340f)), 116L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 400f)), 132L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 400f)), 140L)

        // Crucial: NO left mouse button press!
        assertTrue("Browser downward swipe must never press mouse buttons", sink.buttonEvents().isEmpty())
        assertFalse(engine.isLeftButtonPressed)

        // Remote cursor was positioned at landing point (500, 300) before scrolling.
        val posEvents = sink.mousePositions()
        assertEquals(1, posEvents.size)
        assertEquals(500, posEvents[0].x.toInt())
        assertEquals(300, posEvents[0].y.toInt())

        // Positive scrollV emitted and momentum fling started.
        assertTrue(sink.scrollVTotal() > 0)
        assertEquals(0, sink.scrollHTotal())
        assertTrue(engine.isFlinging)
    }

    @Test
    fun directTouchTapThenQuickSwipeStillScrollsAndDoesNotSelectText() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Tap once (e.g. focus browser window).
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 600f, 400f)), 100L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 600f, 400f)), 140L)
        assertEquals(2, sink.buttonEvents().size) // press + release
        sink.clear()

        // 120ms later (inside double-tap window!), swipe downward to scroll.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 605f, 405f)), 260L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 605f, 465f)), 280L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 605f, 465f)), 296L)

        assertTrue("Tap + immediate swipe must scroll, NOT drag-select text", sink.buttonEvents().isEmpty())
        assertTrue(sink.scrollVTotal() > 0)
    }

    @Test
    fun directTouchZeroDelayTapAndSnappedDoubleClick() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // First tap at (400, 300) fires immediately on UP.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 400f, 300f)), 100L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 400f, 300f)), 140L)

        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_LEFT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT),
            ),
            sink.buttonEvents(),
        )

        // Second tap 150ms later, shifted by 10dp (20px @ density 2) -> snaps to (400, 300) and sends 2nd click.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 420f, 310f)), 290L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 420f, 310f)), 330L)

        assertEquals(4, sink.buttonEvents().size)
        val positions = sink.mousePositions()
        assertEquals(2, positions.size)
        assertEquals(positions[0].x, positions[1].x)
        assertEquals(positions[0].y, positions[1].y)
    }

    @Test
    fun directTouchFlingBrakeDoesNotEmitAccidentalLeftClick() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Fast upward flick starts fling.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 600f)), 100L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 520f)), 116L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 440f)), 132L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 440f)), 140L)
        assertTrue(engine.isFlinging)
        sink.clear()

        // Tap during fling brakes momentum without sending left click.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 440f)), 200L)
        assertFalse(engine.isFlinging)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 440f)), 230L)
        assertTrue("Braking a fling must not trigger a click", sink.buttonEvents().isEmpty())
    }

    @Test
    fun directTouchLongPressLiftIsRightClickAndLongPressDragIsLeftDrag() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Case 1: Long press then lift without moving -> Right Click.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 700f, 500f)), 100L)
        val token1 = sink.scheduledLongPressToken
        assertNotNull(token1)
        engine.onLongPressTimeout(token1!!)
        assertTrue(sink.events.contains(RecordedEvent.Haptic))
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 702f, 502f)), 520L)

        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_RIGHT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_RIGHT),
            ),
            sink.buttonEvents(),
        )

        // Case 2: Long press then drag > 6dp -> Left Button Drag!
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 700f, 500f)), 1000L)
        val token2 = sink.scheduledLongPressToken!!
        engine.onLongPressTimeout(token2)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 760f, 520f)), 1420L)
        assertTrue(engine.isLeftButtonPressed)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 820f, 540f)), 1440L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 820f, 540f)), 1460L)

        assertFalse(engine.isLeftButtonPressed)
        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_LEFT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT),
            ),
            sink.buttonEvents(),
        )
        assertEquals(0, sink.scrollVTotal())
    }

    @Test
    fun directTouchTwoFingerTapIsRightClickAndPinchZoomsAndMapsClickAccurately() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Quick 2-finger tap -> Right Click at midpoint (600, 400).
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 400f)), 100L)
        engine.onTouchEvent(
            TouchEventAction.POINTER_DOWN,
            listOf(TouchPointer(0, 500f, 400f), TouchPointer(1, 700f, 400f)),
            120L,
        )
        engine.onTouchEvent(
            TouchEventAction.POINTER_UP,
            listOf(TouchPointer(0, 500f, 400f), TouchPointer(1, 700f, 400f)),
            200L,
            actionPointerId = 1,
        )
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 400f)), 220L)

        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_RIGHT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_RIGHT),
            ),
            sink.buttonEvents(),
        )
        assertEquals(600, sink.mousePositions().last().x.toInt())
        assertEquals(400, sink.mousePositions().last().y.toInt())

        // Pinch zoom to 2.0x centered at screen center (960, 540).
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 860f, 540f)), 500L)
        engine.onTouchEvent(
            TouchEventAction.POINTER_DOWN,
            listOf(TouchPointer(0, 860f, 540f), TouchPointer(1, 1060f, 540f)),
            510L,
        )
        engine.onTouchEvent(
            TouchEventAction.MOVE,
            listOf(TouchPointer(0, 760f, 540f), TouchPointer(1, 1160f, 540f)),
            540L,
        )
        engine.onTouchEvent(
            TouchEventAction.POINTER_UP,
            listOf(TouchPointer(0, 760f, 540f), TouchPointer(1, 1160f, 540f)),
            560L,
            actionPointerId = 1,
        )
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 760f, 540f)), 580L)

        assertEquals(2.0f, engine.viewport.zoomScale, 0.05f)
        assertEquals(0, sink.scrollVTotal())
        assertTrue(sink.buttonEvents().isEmpty())

        // Tap at view (1160, 540) when zoomed 2x around center (960, 540):
        // unzoomedX = 1060 -> round(1060 / 1920 * 1919) = 1059, unzoomedY = 540 -> round(540 / 1080 * 1079) = 540.
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 1160f, 540f)), 700L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 1160f, 540f)), 740L)
        assertEquals(1059, sink.mousePositions().last().x.toInt())
        assertEquals(540, sink.mousePositions().last().y.toInt())
    }

    @Test
    fun trackpadIsotropicScalingVelocityAccelerationAndContinuation() {
        // Portrait phone (1080x2400) viewing 1920x1080 stream!
        val (engine, _) = createEngine(
            mode = TouchInputMode.TRACKPAD,
            hostW = 1080,
            hostH = 2400,
            streamW = 1920,
            streamH = 1080,
            density = 3.0f,
        )

        // Virtual cursor initializes centered on stream.
        assertEquals(959.5f, engine.virtualCursorX, 1.0f)
        assertEquals(539.5f, engine.virtualCursorY, 1.0f)

        // Move 30dp right at identical speed -> measure deltaX.
        engine.setVirtualCursorForTest(500f, 500f)
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 200f, 200f)), 100L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 290f, 200f)), 200L) // +30dp in 100ms
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 290f, 200f)), 210L)
        val dxStream = engine.virtualCursorX - 500f

        // Move 30dp down at identical speed -> measure deltaY.
        engine.setVirtualCursorForTest(500f, 500f)
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 200f, 200f)), 400L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 200f, 290f)), 500L) // +30dp in 100ms
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 200f, 290f)), 510L)
        val dyStream = engine.virtualCursorY - 500f

        assertEquals("Portrait trackpad must move isotropically in X and Y", dxStream, dyStream, 0.5f)

        // Acceleration check: slow 10dp in 200ms vs fast 60dp in 20ms.
        val slowAccel = engine.computeTrackpadAcceleration(50f)
        val fastAccel = engine.computeTrackpadAcceleration(1200f)
        assertTrue("Fast swipe acceleration ($fastAccel) must exceed slow ($slowAccel)", fastAccel > slowAccel * 3f)

        // Lifting and swiping again continues from previous cursor position without jumping.
        val cursorAfterFirst = engine.virtualCursorX
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 800f, 800f)), 700L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 860f, 800f)), 750L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 860f, 800f)), 760L)
        assertTrue(engine.virtualCursorX > cursorAfterFirst)
    }

    @Test
    fun trackpadDoubleTapHoldDragAndTwoFingerScrollVsPinchDisambiguation() {
        val (engine, sink) = createEngine(TouchInputMode.TRACKPAD)

        // First tap
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 400f, 400f)), 100L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 400f, 400f)), 140L)
        sink.clear()

        // Second tap down within double-tap window -> must NOT press left button yet on DOWN!
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 404f, 404f)), 240L)
        assertFalse(engine.isLeftButtonPressed)

        // Drag > 8dp -> engages left drag.
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 450f, 404f)), 260L)
        assertTrue(engine.isLeftButtonPressed)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 450f, 404f)), 280L)
        assertFalse(engine.isLeftButtonPressed)
        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_LEFT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT),
            ),
            sink.buttonEvents(),
        )

        // Two-finger parallel drag when unzoomed -> locks scroll, never zooms.
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 400f, 400f)), 500L)
        engine.onTouchEvent(
            TouchEventAction.POINTER_DOWN,
            listOf(TouchPointer(0, 400f, 400f), TouchPointer(1, 560f, 400f)),
            510L,
        )
        engine.onTouchEvent(
            TouchEventAction.MOVE,
            listOf(TouchPointer(0, 400f, 460f), TouchPointer(1, 560f, 460f)),
            540L,
        )
        engine.onTouchEvent(
            TouchEventAction.POINTER_UP,
            listOf(TouchPointer(0, 400f, 460f), TouchPointer(1, 560f, 460f)),
            560L,
            actionPointerId = 1,
        )
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 400f, 460f)), 580L)
        assertTrue(sink.scrollVTotal() > 0)
        assertEquals(1.0f, engine.viewport.zoomScale, 0.01f)
    }

    @Test
    fun modeSwitchCancelAndMultiTouchInterruptAlwaysReleaseLeftButtonAndStopFling() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Start long-press drag.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 500f)), 100L)
        engine.onLongPressTimeout(sink.scheduledLongPressToken!!)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 560f, 500f)), 520L)
        assertTrue(engine.isLeftButtonPressed)

        // Switching mode mid-drag releases BTN_LEFT immediately.
        engine.setMode(TouchInputMode.TRACKPAD)
        assertFalse(engine.isLeftButtonPressed)
        assertEquals(RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT), sink.buttonEvents().last())

        // Start another drag and interrupt with 2nd finger -> releases BTN_LEFT.
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 500f)), 1000L)
        engine.onLongPressTimeout(sink.scheduledLongPressToken!!)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 560f, 500f)), 1420L)
        assertTrue(engine.isLeftButtonPressed)
        engine.onTouchEvent(
            TouchEventAction.POINTER_DOWN,
            listOf(TouchPointer(0, 560f, 500f), TouchPointer(1, 700f, 500f)),
            1440L,
        )
        assertFalse(engine.isLeftButtonPressed)
        assertEquals(RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT), sink.buttonEvents().last())

        // ACTION_CANCEL during drag releases BTN_LEFT.
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 500f)), 2000L)
        val staleToken = sink.scheduledLongPressToken!!
        engine.onLongPressTimeout(staleToken)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 560f, 500f)), 2420L)
        assertTrue(engine.isLeftButtonPressed)
        engine.onTouchEvent(TouchEventAction.CANCEL, emptyList(), 2450L)
        assertFalse(engine.isLeftButtonPressed)
        assertEquals(RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT), sink.buttonEvents().last())

        // Stale long-press token after cancelActiveInteraction is ignored.
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 500f)), 3000L)
        val cancelledToken = sink.scheduledLongPressToken!!
        engine.cancelActiveInteraction()
        engine.onLongPressTimeout(cancelledToken)
        assertTrue(sink.events.none { it is RecordedEvent.Haptic })
    }

    @Test
    fun androidTouchModeDefaultsToTabletTouchWhilePreservingRawValues() {
        assertEquals(AndroidTouchMode.DIRECT_TOUCH, AndroidTouchMode.fromRaw(null))
        assertEquals(AndroidTouchMode.DIRECT_TOUCH, AndroidTouchMode.fromRaw("directTouch"))
        assertEquals(AndroidTouchMode.TRACKPAD, AndroidTouchMode.fromRaw("trackpad"))
        assertEquals("平板触控", AndroidTouchMode.DIRECT_TOUCH.displayName)
        assertEquals("触控板", AndroidTouchMode.TRACKPAD.displayName)
    }

    @Test
    fun highSpeedFlingBrakeAllowsLongPressAndLowSpeedTailTapStillClicks() {
        val (engine, sink) = createEngine(TouchInputMode.DIRECT_TOUCH)

        // Start fast fling (>= 100 dp/s).
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 600f)), 100L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 520f)), 116L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 440f)), 132L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 440f)), 140L)
        assertTrue(engine.isFlinging)
        sink.clear()

        // Touch down during high-speed fling -> brakes immediately AND schedules long press.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 440f)), 200L)
        assertFalse(engine.isFlinging)
        val lpToken = sink.scheduledLongPressToken
        assertNotNull("Brake touch must still arm long-press timer", lpToken)
        engine.onLongPressTimeout(lpToken!!)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 440f)), 600L)
        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_RIGHT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_RIGHT),
            ),
            sink.buttonEvents(),
        )

        // Now start another fling and decay it into the low-speed tail (< 100 dp/s, still flinging).
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 600f)), 1000L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 560f)), 1016L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 500f, 520f)), 1032L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 520f)), 1040L)
        assertTrue(engine.isFlinging)
        // Step 0.75s (45 frames @ 60Hz): ~1667 dp/s * exp(-4.5 * 0.75) ~= 57 dp/s (in low-speed tail: 25 < v < 100).
        repeat(45) { engine.onFlingFrame(1f / 60f) }
        assertTrue("Should still be in low-speed fling tail", engine.isFlinging)
        sink.clear()

        // Tap during low-speed tail stops fling AND fires normal left click.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 500f, 500f)), 1700L)
        assertFalse(engine.isFlinging)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 500f, 500f)), 1730L)
        assertEquals(
            listOf(
                RecordedEvent.MouseBtn(true, MobileTouchGestureEngine.BTN_LEFT),
                RecordedEvent.MouseBtn(false, MobileTouchGestureEngine.BTN_LEFT),
            ),
            sink.buttonEvents(),
        )
    }

    @Test
    fun trackpadDoubleTapLiftClearsChainSoImmediateMoveDoesNotDrag() {
        val (engine, sink) = createEngine(TouchInputMode.TRACKPAD)

        // Tap 1
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 400f, 400f)), 100L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 400f, 400f)), 130L)
        // Tap 2 (normal double-click, lift without moving)
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 402f, 402f)), 220L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 402f, 402f)), 250L)
        assertEquals(4, sink.buttonEvents().size)
        sink.clear()

        // 100ms after double-click, swipe cursor -> must move cursor normally, NOT hold BTN_LEFT!
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 404f, 404f)), 350L)
        engine.onTouchEvent(TouchEventAction.MOVE, listOf(TouchPointer(0, 460f, 404f)), 380L)
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 460f, 404f)), 400L)
        assertFalse(engine.isLeftButtonPressed)
        assertTrue("Swipe right after trackpad double-click must not press BTN_LEFT", sink.buttonEvents().isEmpty())
    }

    @Test
    fun microPinchBelowEndResetThresholdSnapsBackToOneSoTrackpadScrollStaysUnlocked() {
        val (engine, sink) = createEngine(TouchInputMode.TRACKPAD)

        // Start pinch with span 400px -> widen by 10% (440px, triggers pinch at 1.1x) -> narrow back to 412px (1.03x < 1.04f) -> release.
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 760f, 540f)), 100L)
        engine.onTouchEvent(
            TouchEventAction.POINTER_DOWN,
            listOf(TouchPointer(0, 760f, 540f), TouchPointer(1, 1160f, 540f)),
            110L,
        )
        engine.onTouchEvent(
            TouchEventAction.MOVE,
            listOf(TouchPointer(0, 740f, 540f), TouchPointer(1, 1180f, 540f)),
            130L,
        )
        assertTrue(engine.viewport.zoomScale >= 1.08f)
        engine.onTouchEvent(
            TouchEventAction.MOVE,
            listOf(TouchPointer(0, 754f, 540f), TouchPointer(1, 1166f, 540f)),
            150L,
        )
        assertEquals(1.03f, engine.viewport.zoomScale, 0.005f)
        engine.onTouchEvent(
            TouchEventAction.POINTER_UP,
            listOf(TouchPointer(0, 754f, 540f), TouchPointer(1, 1166f, 540f)),
            170L,
            actionPointerId = 1,
        )
        engine.onTouchEvent(TouchEventAction.UP, listOf(TouchPointer(0, 754f, 540f)), 190L)

        // Must snap cleanly back to 1.0x!
        assertEquals(1.0f, engine.viewport.zoomScale, 0.001f)
        assertFalse(engine.viewport.isZoomed)

        // Subsequent two-finger parallel move in trackpad mode scrolls normally.
        sink.clear()
        engine.onTouchEvent(TouchEventAction.DOWN, listOf(TouchPointer(0, 400f, 400f)), 400L)
        engine.onTouchEvent(
            TouchEventAction.POINTER_DOWN,
            listOf(TouchPointer(0, 400f, 400f), TouchPointer(1, 560f, 400f)),
            410L,
        )
        engine.onTouchEvent(
            TouchEventAction.MOVE,
            listOf(TouchPointer(0, 400f, 460f), TouchPointer(1, 560f, 460f)),
            440L,
        )
        assertTrue(sink.scrollVTotal() > 0)
    }
}
