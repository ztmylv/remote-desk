import Foundation

public struct TouchScrollConfig: Equatable, Sendable {
    /// High-resolution Moonlight wheel units per logical point (dp/pt).
    public var scrollUnitsPerPoint: Double
    /// Ratio threshold to lock scrolling to primary axis (e.g. |dy| >= 1.5 * |dx| -> vertical).
    public var axisLockRatio: Double
    /// Sliding window (seconds) used to estimate finger release velocity.
    public var velocityWindowSec: Double
    /// If finger paused longer than this before lifting, suppress fling inertia.
    public var releasePauseCutoffSec: Double
    /// Minimum release speed (pt/s) required to start inertia scrolling.
    public var minFlingVelocityPtPerSec: Double
    /// Maximum release speed (pt/s) to cap extreme flick spikes.
    public var maxFlingVelocityPtPerSec: Double
    /// Exponential decay coefficient k in `v(t) = v0 * exp(-k * t)`.
    public var decelerationRate: Double
    /// Speed threshold (pt/s) below which inertia stops cleanly.
    public var stopVelocityPtPerSec: Double
    /// Speed threshold (pt/s) above which a tap down is considered an inertia-braking tap
    /// and should not emit an accidental left click on release.
    public var highSpeedBrakeVelocityPtPerSec: Double

    public init(
        scrollUnitsPerPoint: Double = 6.5,
        axisLockRatio: Double = 1.5,
        velocityWindowSec: Double = 0.09,
        releasePauseCutoffSec: Double = 0.075,
        minFlingVelocityPtPerSec: Double = 180.0,
        maxFlingVelocityPtPerSec: Double = 4500.0,
        decelerationRate: Double = 4.5,
        stopVelocityPtPerSec: Double = 25.0,
        highSpeedBrakeVelocityPtPerSec: Double = 100.0
    ) {
        self.scrollUnitsPerPoint = scrollUnitsPerPoint
        self.axisLockRatio = axisLockRatio
        self.velocityWindowSec = velocityWindowSec
        self.releasePauseCutoffSec = releasePauseCutoffSec
        self.minFlingVelocityPtPerSec = minFlingVelocityPtPerSec
        self.maxFlingVelocityPtPerSec = maxFlingVelocityPtPerSec
        self.decelerationRate = decelerationRate
        self.stopVelocityPtPerSec = stopVelocityPtPerSec
        self.highSpeedBrakeVelocityPtPerSec = highSpeedBrakeVelocityPtPerSec
    }
}

public enum ScrollAxisLock: Equatable, Sendable {
    case undecided
    case vertical
    case horizontal
    case free
}

public struct ScrollDeltaOutput: Equatable, Sendable {
    public let scrollV: Int16
    public let scrollH: Int16

    public static let zero = ScrollDeltaOutput(scrollV: 0, scrollH: 0)

    public var isZero: Bool {
        scrollV == 0 && scrollH == 0
    }

    public init(scrollV: Int16, scrollH: Int16) {
        self.scrollV = scrollV
        self.scrollH = scrollH
    }
}

/// Natural-direction scrolling engine with fractional residual accumulation, primary-axis soft lock,
/// release velocity estimation, and frame-rate-independent exponential inertia deceleration.
public struct TouchScrollInertiaEngine: Sendable {
    private struct VelocitySample: Sendable {
        let timestampSec: Double
        let dx: Double
        let dy: Double
    }

    public var config: TouchScrollConfig

    public private(set) var axisLock: ScrollAxisLock = .undecided
    public private(set) var velocityX: Double = 0.0
    public private(set) var velocityY: Double = 0.0
    public private(set) var isInertiaActive: Bool = false

    private var accumV: Double = 0.0
    private var accumH: Double = 0.0
    private var samples: [VelocitySample] = []
    private var scrollStartTimestampSec: Double?

    public init(config: TouchScrollConfig = TouchScrollConfig()) {
        self.config = config
    }

    public var currentSpeedPtPerSec: Double {
        hypot(velocityX, velocityY)
    }

    public var isHighSpeedInertiaActive: Bool {
        isInertiaActive && currentSpeedPtPerSec >= config.highSpeedBrakeVelocityPtPerSec
    }

    public mutating func reset() {
        axisLock = .undecided
        velocityX = 0.0
        velocityY = 0.0
        isInertiaActive = false
        accumV = 0.0
        accumH = 0.0
        samples.removeAll(keepingCapacity: true)
        scrollStartTimestampSec = nil
    }

    public mutating func stopInertia() {
        velocityX = 0.0
        velocityY = 0.0
        isInertiaActive = false
        accumV = 0.0
        accumH = 0.0
    }

    /// Starts a new scroll gesture, decides the axis soft lock from the initial movement vector,
    /// and converts that initial movement into natural-direction wheel deltas.
    public mutating func beginScroll(
        initialDx: Double,
        initialDy: Double,
        timestampSec: Double,
        startTimestampSec: Double? = nil
    ) -> ScrollDeltaOutput {
        reset()
        scrollStartTimestampSec = startTimestampSec ?? timestampSec
        let absDx = abs(initialDx)
        let absDy = abs(initialDy)
        if absDy >= config.axisLockRatio * absDx {
            axisLock = .vertical
        } else if absDx >= config.axisLockRatio * absDy {
            axisLock = .horizontal
        } else {
            axisLock = .free
        }
        return pushDelta(dx: initialDx, dy: initialDy, timestampSec: timestampSec)
    }

    /// Processes an incremental pointer delta (in logical points) during an active scroll gesture.
    public mutating func pushDelta(
        dx: Double,
        dy: Double,
        timestampSec: Double
    ) -> ScrollDeltaOutput {
        let safeDx = dx.isFinite ? dx : 0.0
        let safeDy = dy.isFinite ? dy : 0.0

        let effDx: Double
        let effDy: Double
        switch axisLock {
        case .vertical:
            effDx = 0.0
            effDy = safeDy
        case .horizontal:
            effDx = safeDx
            effDy = 0.0
        case .free, .undecided:
            effDx = safeDx
            effDy = safeDy
        }

        samples.append(VelocitySample(timestampSec: timestampSec, dx: effDx, dy: effDy))
        pruneSamples(before: timestampSec - config.velocityWindowSec)

        return accumulateAndEmit(dx: effDx, dy: effDy)
    }

    /// Ends the active finger scroll and optionally starts exponential deceleration inertia.
    /// Returns `true` if inertia became active.
    public mutating func endScroll(timestampSec: Double) -> Bool {
        pruneSamples(before: timestampSec - config.velocityWindowSec)
        guard let first = samples.first, let last = samples.last else {
            isInertiaActive = false
            velocityX = 0.0
            velocityY = 0.0
            return false
        }

        // If user paused their finger before lifting, do not launch a phantom fling.
        if (timestampSec - last.timestampSec) > config.releasePauseCutoffSec {
            samples.removeAll(keepingCapacity: true)
            isInertiaActive = false
            velocityX = 0.0
            velocityY = 0.0
            return false
        }

        var sumDx = 0.0
        var sumDy = 0.0
        for s in samples {
            sumDx += s.dx
            sumDy += s.dy
        }
        let originTs: Double
        if samples.count == 1, let startTs = scrollStartTimestampSec {
            originTs = min(first.timestampSec, startTs)
        } else {
            originTs = first.timestampSec
        }
        samples.removeAll(keepingCapacity: true)

        let rawSpan = max(timestampSec - originTs, last.timestampSec - originTs)
        let span = max(0.016, min(config.velocityWindowSec, rawSpan))
        var vx = sumDx / span
        var vy = sumDy / span

        switch axisLock {
        case .vertical:
            vx = 0.0
        case .horizontal:
            vy = 0.0
        case .free, .undecided:
            break
        }

        let speed = hypot(vx, vy)
        guard speed >= config.minFlingVelocityPtPerSec else {
            isInertiaActive = false
            velocityX = 0.0
            velocityY = 0.0
            return false
        }

        if speed > config.maxFlingVelocityPtPerSec {
            let scale = config.maxFlingVelocityPtPerSec / speed
            vx *= scale
            vy *= scale
        }

        velocityX = vx
        velocityY = vy
        isInertiaActive = true
        return true
    }

    /// Advances active inertia by `dtSec` using exact analytical exponential integration so total
    /// travel distance is frame-rate independent across 60Hz and 120Hz displays.
    public mutating func stepInertia(dtSec: Double) -> ScrollDeltaOutput {
        guard isInertiaActive, dtSec.isFinite, dtSec > 0.0 else {
            return .zero
        }
        let dt = min(dtSec, 0.05)
        let k = max(config.decelerationRate, 0.1)
        let decay = exp(-k * dt)
        let factor = (1.0 - decay) / k

        let dx = velocityX * factor
        let dy = velocityY * factor

        velocityX *= decay
        velocityY *= decay

        let output = accumulateAndEmit(dx: dx, dy: dy)

        if hypot(velocityX, velocityY) < config.stopVelocityPtPerSec {
            velocityX = 0.0
            velocityY = 0.0
            isInertiaActive = false
            accumV = 0.0
            accumH = 0.0
        }

        return output
    }

    private mutating func pruneSamples(before cutoff: Double) {
        if let firstValidIndex = samples.firstIndex(where: { $0.timestampSec >= cutoff }) {
            if firstValidIndex > 0 {
                samples.removeFirst(firstValidIndex)
            }
        } else {
            samples.removeAll(keepingCapacity: true)
        }
    }

    private mutating func accumulateAndEmit(dx: Double, dy: Double) -> ScrollDeltaOutput {
        // Natural scrolling:
        // - Finger slides DOWN (dy > 0) -> content moves down -> positive vertical wheel delta.
        // - Finger slides UP (dy < 0) -> content moves up -> negative vertical wheel delta.
        // - Finger slides RIGHT (dx > 0) -> content moves right -> negative horizontal wheel delta.
        // - Finger slides LEFT (dx < 0) -> content moves left -> positive horizontal wheel delta.
        accumV += dy * config.scrollUnitsPerPoint
        accumH += (-dx) * config.scrollUnitsPerPoint

        let emitV = extractClampedInt16(from: &accumV)
        let emitH = extractClampedInt16(from: &accumH)
        return ScrollDeltaOutput(scrollV: emitV, scrollH: emitH)
    }

    private func extractClampedInt16(from accumulator: inout Double) -> Int16 {
        guard accumulator.isFinite else {
            accumulator = 0.0
            return 0
        }
        let whole = Int(accumulator) // truncates toward zero, preserving fractional remainder
        guard whole != 0 else { return 0 }
        let clamped = Int(Int16(clamping: whole))
        accumulator -= Double(clamped)
        return Int16(clamped)
    }
}
