package com.remotedesk.android.policies

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class TouchScrollInertiaEngineTest {

    @Test
    fun naturalScrollSignAndResidualAccumulatorPreserveSlowMovements() {
        val engine = TouchScrollInertiaEngine()
        engine.beginGesture()

        // Slow vertical downward movements (0.1dp each * 10 steps = 1.0dp -> 6.5 scroll units -> 6 emitted).
        var totalV = 0
        var totalH = 0
        for (i in 1..10) {
            val e = engine.onDragDelta(dxDp = 0f, dyDp = 0.1f, timeMs = i * 16L)
            totalV += e.scrollV.toInt()
            totalH += e.scrollH.toInt()
        }
        assertEquals(6, totalV)
        assertEquals(0, totalH)

        // Next 0.1dp adds 0.65 to residual 0.50 -> 1.15 -> emits 1 more!
        val next = engine.onDragDelta(dxDp = 0f, dyDp = 0.1f, timeMs = 176L)
        assertEquals(1, next.scrollV.toInt())

        // Horizontal right swipe (dx > 0) produces negative scrollH (natural scroll).
        engine.beginGesture()
        val horiz = engine.onDragDelta(dxDp = 10f, dyDp = 0f, timeMs = 200L)
        assertEquals(0, horiz.scrollV.toInt())
        assertEquals(-65, horiz.scrollH.toInt())
    }

    @Test
    fun axisLockSuppressesMinorAxisJitter() {
        val engine = TouchScrollInertiaEngine()
        engine.beginGesture()

        // Vertical swipe with small horizontal wobble.
        var totalH = 0
        var totalV = 0
        for (i in 1..5) {
            val e = engine.onDragDelta(dxDp = 0.8f, dyDp = -4.0f, timeMs = i * 16L)
            totalV += e.scrollV.toInt()
            totalH += e.scrollH.toInt()
        }
        assertEquals(ScrollAxisLock.VERTICAL, engine.axisLock)
        assertTrue(totalV < 0)
        assertEquals(0, totalH)

        // Diagonal 45-degree swipe unlocks FREE mode.
        engine.beginGesture()
        val diag = engine.onDragDelta(dxDp = 10f, dyDp = 10f, timeMs = 100L)
        assertEquals(ScrollAxisLock.FREE, engine.axisLock)
        assertTrue(diag.scrollV > 0)
        assertTrue(diag.scrollH < 0)
    }

    @Test
    fun fastFlickStartsExponentialFlingAndSlowOrPausedLiftDoesNot() {
        val engine = TouchScrollInertiaEngine()
        engine.beginGesture()

        // Fast upward flick: -20dp every 16ms (~ -1250 dp/s)
        engine.onDragDelta(0f, -20f, 100L)
        engine.onDragDelta(0f, -20f, 116L)
        engine.onDragDelta(0f, -20f, 132L)
        val started = engine.endGestureAndMaybeStartFling(140L)
        assertTrue(started)
        assertTrue(engine.isFlinging)
        assertTrue(engine.velocityYDpPerSec < -500f)

        var flingScrollTotal = 0
        var frames = 0
        while (engine.isFlinging && frames < 300) {
            val e = engine.stepFling(1f / 60f)
            flingScrollTotal += e.scrollV.toInt()
            assertEquals(0, e.scrollH.toInt())
            frames++
        }
        assertFalse("Fling should decay and stop naturally", engine.isFlinging)
        assertTrue("Fling should emit negative scrollV for upward flick", flingScrollTotal < -100)

        // Pausing > 65ms before finger-up should NOT trigger fling.
        engine.beginGesture()
        engine.onDragDelta(0f, -30f, 500L)
        engine.onDragDelta(0f, -30f, 516L)
        assertFalse(engine.endGestureAndMaybeStartFling(620L))
        assertFalse(engine.isFlinging)
    }

    @Test
    fun analyticalFlingIntegrationMatchesAcross60HzAnd120HzAndTracksHighSpeedBrakeThreshold() {
        fun runFlingAtHz(hz: Int): Int {
            val engine = TouchScrollInertiaEngine()
            engine.beginGesture()
            engine.onDragDelta(0f, -24f, 100L)
            engine.onDragDelta(0f, -24f, 116L)
            engine.onDragDelta(0f, -24f, 132L)
            assertTrue(engine.endGestureAndMaybeStartFling(140L))
            assertTrue("Initial fast fling must be high-speed", engine.isHighSpeedFlinging)

            var sawLowSpeedTail = false
            var totalV = 0
            val dt = 1f / hz.toFloat()
            var steps = 0
            while (engine.isFlinging && steps < hz * 5) {
                if (!engine.isHighSpeedFlinging && engine.isFlinging) {
                    sawLowSpeedTail = true
                }
                totalV += engine.stepFling(dt).scrollV.toInt()
                steps++
            }
            assertTrue("Fling should pass through low-speed tail (<100 dp/s) before stopping", sawLowSpeedTail)
            return totalV
        }

        val total60 = runFlingAtHz(60)
        val total120 = runFlingAtHz(120)
        assertTrue(
            "60Hz ($total60) and 120Hz ($total120) analytical fling integrals must stay consistent",
            kotlin.math.abs(total60 - total120) <= 5,
        )
    }
}
