package com.remotedesk.android.policies

import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.hypot

enum class ScrollAxisLock {
    UNDECIDED,
    VERTICAL,
    HORIZONTAL,
    FREE,
}

data class ScrollEmission(
    val scrollV: Short = 0,
    val scrollH: Short = 0,
) {
    val isNonZero: Boolean
        get() = scrollV.toInt() != 0 || scrollH.toInt() != 0
}

/**
 * Pure-Kotlin natural scroll + axis-lock + residual accumulator + exponential momentum engine.
 * All inputs are normalized in logical dp (density-independent pixels) so behavior matches iOS pt.
 */
class TouchScrollInertiaEngine(
    private val scrollUnitsPerDp: Float = DEFAULT_SCROLL_UNITS_PER_DP,
    private val axisLockRatio: Float = DEFAULT_AXIS_LOCK_RATIO,
    private val axisLockMinTravelDp: Float = DEFAULT_AXIS_LOCK_MIN_TRAVEL_DP,
    private val velocityWindowMs: Long = DEFAULT_VELOCITY_WINDOW_MS,
    private val staleMoveThresholdMs: Long = DEFAULT_STALE_MOVE_THRESHOLD_MS,
    private val minFlingVelocityDpPerSec: Float = DEFAULT_MIN_FLING_VELOCITY_DP_PER_SEC,
    private val highSpeedBrakeVelocityDpPerSec: Float = DEFAULT_HIGH_SPEED_BRAKE_VELOCITY_DP_PER_SEC,
    private val stopFlingVelocityDpPerSec: Float = DEFAULT_STOP_FLING_VELOCITY_DP_PER_SEC,
    private val maxFlingVelocityDpPerSec: Float = DEFAULT_MAX_FLING_VELOCITY_DP_PER_SEC,
    private val decayRatePerSec: Float = DEFAULT_DECAY_RATE_PER_SEC,
) {
    private data class VelocitySample(
        val timeMs: Long,
        val dxDp: Float,
        val dyDp: Float,
    )

    private val samples = ArrayDeque<VelocitySample>()

    private var residualV: Float = 0f
    private var residualH: Float = 0f
    private var accumAbsDxDp: Float = 0f
    private var accumAbsDyDp: Float = 0f

    var axisLock: ScrollAxisLock = ScrollAxisLock.UNDECIDED
        private set

    var isFlinging: Boolean = false
        private set

    var velocityXDpPerSec: Float = 0f
        private set

    var velocityYDpPerSec: Float = 0f
        private set

    val currentSpeedDpPerSec: Float
        get() = if (isFlinging) hypot(velocityXDpPerSec, velocityYDpPerSec) else 0f

    val isHighSpeedFlinging: Boolean
        get() = isFlinging && currentSpeedDpPerSec >= highSpeedBrakeVelocityDpPerSec

    fun beginGesture() {
        stopFling()
        samples.clear()
        residualV = 0f
        residualH = 0f
        accumAbsDxDp = 0f
        accumAbsDyDp = 0f
        axisLock = ScrollAxisLock.UNDECIDED
    }

    /**
     * Feeds a finger displacement in dp.
     * Natural scrolling mapping:
     * - finger moves down (dyDp > 0) -> scrollV > 0 (content moves down / scrolls up)
     * - finger moves up (dyDp < 0) -> scrollV < 0 (content moves up / scrolls down)
     * - finger moves right (dxDp > 0) -> scrollH < 0 (content moves right / scrolls left)
     * - finger moves left (dxDp < 0) -> scrollH > 0 (content moves left / scrolls right)
     */
    fun onDragDelta(dxDp: Float, dyDp: Float, timeMs: Long): ScrollEmission {
        if (!dxDp.isFinite() || !dyDp.isFinite()) {
            return ScrollEmission()
        }

        accumAbsDxDp += abs(dxDp)
        accumAbsDyDp += abs(dyDp)

        if (axisLock == ScrollAxisLock.UNDECIDED &&
            hypot(accumAbsDxDp, accumAbsDyDp) >= axisLockMinTravelDp
        ) {
            axisLock = when {
                accumAbsDyDp >= axisLockRatio * accumAbsDxDp -> ScrollAxisLock.VERTICAL
                accumAbsDxDp >= axisLockRatio * accumAbsDyDp -> ScrollAxisLock.HORIZONTAL
                else -> ScrollAxisLock.FREE
            }
        }

        val (effDx, effDy) = when (axisLock) {
            ScrollAxisLock.VERTICAL -> 0f to dyDp
            ScrollAxisLock.HORIZONTAL -> dxDp to 0f
            ScrollAxisLock.FREE -> dxDp to dyDp
            ScrollAxisLock.UNDECIDED -> {
                val absDx = abs(dxDp)
                val absDy = abs(dyDp)
                when {
                    absDy >= axisLockRatio * absDx -> 0f to dyDp
                    absDx >= axisLockRatio * absDy -> dxDp to 0f
                    else -> dxDp to dyDp
                }
            }
        }

        samples.addLast(VelocitySample(timeMs = timeMs, dxDp = effDx, dyDp = effDy))
        pruneSamples(timeMs)

        return accumulateAndEmit(effDx, effDy)
    }

    /**
     * Computes release velocity from samples within [velocityWindowMs] and starts momentum if fast enough.
     * Returns true if momentum fling started.
     */
    fun endGestureAndMaybeStartFling(endTimeMs: Long): Boolean {
        pruneSamples(endTimeMs)
        if (samples.isEmpty()) {
            stopFling()
            return false
        }

        val lastSample = samples.last()
        if (endTimeMs - lastSample.timeMs > staleMoveThresholdMs) {
            stopFling()
            return false
        }

        var sumDx = 0f
        var sumDy = 0f
        for (sample in samples) {
            sumDx += sample.dxDp
            sumDy += sample.dyDp
        }

        val spanMs = if (samples.size >= 2) {
            (endTimeMs - samples.first().timeMs).coerceAtLeast(MIN_VELOCITY_SPAN_MS)
        } else {
            MIN_VELOCITY_SPAN_MS
        }
        val spanSec = spanMs.toFloat() / 1000f

        var vx = sumDx / spanSec
        var vy = sumDy / spanSec

        when (axisLock) {
            ScrollAxisLock.VERTICAL -> vx = 0f
            ScrollAxisLock.HORIZONTAL -> vy = 0f
            ScrollAxisLock.FREE, ScrollAxisLock.UNDECIDED -> Unit
        }

        val speed = hypot(vx, vy)
        if (!speed.isFinite() || speed < minFlingVelocityDpPerSec) {
            stopFling()
            return false
        }

        if (speed > maxFlingVelocityDpPerSec) {
            val scale = maxFlingVelocityDpPerSec / speed
            vx *= scale
            vy *= scale
        }

        velocityXDpPerSec = vx
        velocityYDpPerSec = vy
        isFlinging = true
        samples.clear()
        return true
    }

    /**
     * Advances inertial scrolling by [dtSec] seconds using exponential decay v *= exp(-decayRate * dt).
     */
    fun stepFling(dtSec: Float): ScrollEmission {
        if (!isFlinging || !dtSec.isFinite() || dtSec <= 0f) {
            return ScrollEmission()
        }

        val clampedDt = dtSec.coerceIn(0.001f, MAX_STEP_DT_SEC)
        val decay = exp(-decayRatePerSec.toDouble() * clampedDt.toDouble()).toFloat()
        val factor = if (decayRatePerSec > 0f) {
            (1f - decay) / decayRatePerSec
        } else {
            clampedDt
        }
        val dxDp = velocityXDpPerSec * factor
        val dyDp = velocityYDpPerSec * factor

        velocityXDpPerSec *= decay
        velocityYDpPerSec *= decay

        val emission = accumulateAndEmit(dxDp, dyDp)

        val remainingSpeed = hypot(velocityXDpPerSec, velocityYDpPerSec)
        if (!remainingSpeed.isFinite() || remainingSpeed < stopFlingVelocityDpPerSec) {
            isFlinging = false
            velocityXDpPerSec = 0f
            velocityYDpPerSec = 0f
        }

        return emission
    }

    fun stopFling() {
        isFlinging = false
        velocityXDpPerSec = 0f
        velocityYDpPerSec = 0f
        residualV = 0f
        residualH = 0f
        samples.clear()
    }

    private fun pruneSamples(nowMs: Long) {
        val cutoff = nowMs - velocityWindowMs
        while (samples.isNotEmpty() && samples.first().timeMs < cutoff) {
            samples.removeFirst()
        }
    }

    private fun accumulateAndEmit(dxDp: Float, dyDp: Float): ScrollEmission {
        residualV += dyDp * scrollUnitsPerDp
        residualH += -dxDp * scrollUnitsPerDp

        val emitV = residualV.toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
        residualV -= emitV.toFloat()

        val emitH = residualH.toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
        residualH -= emitH.toFloat()

        return ScrollEmission(
            scrollV = emitV.toShort(),
            scrollH = emitH.toShort(),
        )
    }

    companion object {
        const val DEFAULT_SCROLL_UNITS_PER_DP: Float = 6.5f
        const val DEFAULT_AXIS_LOCK_RATIO: Float = 1.5f
        const val DEFAULT_AXIS_LOCK_MIN_TRAVEL_DP: Float = 6.0f
        const val DEFAULT_VELOCITY_WINDOW_MS: Long = 90L
        const val DEFAULT_STALE_MOVE_THRESHOLD_MS: Long = 65L
        const val DEFAULT_MIN_FLING_VELOCITY_DP_PER_SEC: Float = 180.0f
        const val DEFAULT_HIGH_SPEED_BRAKE_VELOCITY_DP_PER_SEC: Float = 100.0f
        const val DEFAULT_STOP_FLING_VELOCITY_DP_PER_SEC: Float = 25.0f
        const val DEFAULT_MAX_FLING_VELOCITY_DP_PER_SEC: Float = 6000.0f
        const val DEFAULT_DECAY_RATE_PER_SEC: Float = 4.5f
        private const val MIN_VELOCITY_SPAN_MS: Long = 16L
        private const val MAX_STEP_DT_SEC: Float = 0.05f
    }
}
