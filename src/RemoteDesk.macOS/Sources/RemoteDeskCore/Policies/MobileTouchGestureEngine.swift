import Foundation

// MARK: - Touch Interaction Mode

public enum MobileTouchMode: String, CaseIterable, Identifiable, Sendable {
    case directTouch = "directTouch"
    case trackpad = "trackpad"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .directTouch: return "平板触控"
        case .trackpad: return "触控板"
        }
    }

    public var iconName: String {
        switch self {
        case .directTouch: return "hand.tap.fill"
        case .trackpad: return "cursorarrow.motionlines"
        }
    }
}

// MARK: - Engine I/O Types

public enum MobileMouseButton: Int32, Equatable, Sendable {
    case left = 1
    case right = 3
}

public enum MobileHapticStyle: Equatable, Sendable {
    case light
    case medium
}

public enum MobileVisualFeedback: Equatable, Sendable {
    case tapRipple(point: MobilePoint, isRightClick: Bool)
    case longPressReady(point: MobilePoint)
    case dragIndicator(point: MobilePoint)
    case hideDragIndicator
}

public enum MobileTouchAction: Equatable, Sendable {
    case moveAbsolute(streamX: Int16, streamY: Int16, refWidth: Int16, refHeight: Int16)
    case mouseButton(button: MobileMouseButton, pressed: Bool)
    case scroll(vertical: Int16, horizontal: Int16)
    case viewportChanged(MobileViewportState)
    case virtualCursorMoved(streamPoint: MobilePoint, viewPoint: MobilePoint)
    case haptic(MobileHapticStyle)
    case visual(MobileVisualFeedback)
    case focusKeyboard
    case scheduleLongPressTimer(token: UInt64, delaySec: Double)
    case cancelLongPressTimer
    case setInertiaRunning(Bool)
}

public struct MobileTouchPointer: Equatable, Sendable {
    public let id: UInt64
    public let point: MobilePoint

    public init(id: UInt64, x: Double, y: Double) {
        self.id = id
        self.point = MobilePoint(x: x, y: y)
    }

    public init(id: UInt64, point: MobilePoint) {
        self.id = id
        self.point = point
    }
}

public struct MobileTouchConfig: Equatable, Sendable {
    public var touchSlopPt: Double
    public var longPressSec: Double
    public var dragSlopPt: Double
    public var doubleTapWindowSec: Double
    public var doubleTapSnapRadiusPt: Double
    public var twoFingerTapMaxSec: Double
    public var twoFingerTapMaxMovePt: Double
    public var trackpadPinchRatioThreshold: Double
    public var trackpadPinchSpanDeltaPt: Double
    public var trackpadZoomedThreshold: Double
    public var scrollConfig: TouchScrollConfig

    public init(
        touchSlopPt: Double = 8.0,
        longPressSec: Double = 0.38,
        dragSlopPt: Double = 6.0,
        doubleTapWindowSec: Double = 0.32,
        doubleTapSnapRadiusPt: Double = 24.0,
        twoFingerTapMaxSec: Double = 0.28,
        twoFingerTapMaxMovePt: Double = 12.0,
        trackpadPinchRatioThreshold: Double = 0.08,
        trackpadPinchSpanDeltaPt: Double = 18.0,
        trackpadZoomedThreshold: Double = 1.02,
        scrollConfig: TouchScrollConfig = TouchScrollConfig()
    ) {
        self.touchSlopPt = touchSlopPt
        self.longPressSec = longPressSec
        self.dragSlopPt = dragSlopPt
        self.doubleTapWindowSec = doubleTapWindowSec
        self.doubleTapSnapRadiusPt = doubleTapSnapRadiusPt
        self.twoFingerTapMaxSec = twoFingerTapMaxSec
        self.twoFingerTapMaxMovePt = twoFingerTapMaxMovePt
        self.trackpadPinchRatioThreshold = trackpadPinchRatioThreshold
        self.trackpadPinchSpanDeltaPt = trackpadPinchSpanDeltaPt
        self.trackpadZoomedThreshold = trackpadZoomedThreshold
        self.scrollConfig = scrollConfig
    }
}

// MARK: - Dual-Mode Mobile Touch State Machine

/// Pure-Swift, UIKit-free touch gesture engine implementing the cross-platform
/// "平板触控 (directTouch)" and "触控板 (trackpad)" specifications.
public final class MobileTouchGestureEngine {
    private enum TwoFingerSubMode: Equatable {
        case undecided
        case pinchPan
        case trackpadScroll
    }

    private struct TwoFingerState {
        let id1: UInt64
        let id2: UInt64
        let startP1: MobilePoint
        let startP2: MobilePoint
        let startCentroid: MobilePoint
        let startSpan: Double
        let startTime: Double
        var lastCentroid: MobilePoint
        var maxFingerTravel: Double
        var subMode: TwoFingerSubMode
        var anchorViewport: MobileViewportState
        var anchorCentroid: MobilePoint
        var anchorSpan: Double
    }

    private enum Phase {
        case idle
        case singlePending(
            pointerId: UInt64,
            startPoint: MobilePoint,
            lastPoint: MobilePoint,
            startTime: Double,
            lastTime: Double,
            longPressToken: UInt64,
            swallowedInertiaBrake: Bool,
            isTrackpadSecondTapCandidate: Bool
        )
        case directScrolling(pointerId: UInt64, lastPoint: MobilePoint)
        case longPressArmed(
            pointerId: UInt64,
            originPoint: MobilePoint,
            lastPoint: MobilePoint,
            lastTime: Double
        )
        case directDragging(pointerId: UInt64)
        case trackpadMoving(pointerId: UInt64, lastPoint: MobilePoint, lastTime: Double)
        case trackpadDragging(pointerId: UInt64, lastPoint: MobilePoint, lastTime: Double)
        case twoFinger(TwoFingerState)
        case suppressedUntilAllUp
    }

    public let config: MobileTouchConfig
    public private(set) var touchMode: MobileTouchMode
    public var trackpadSensitivity: Double
    public private(set) var hostWidth: Double = 1.0
    public private(set) var hostHeight: Double = 1.0
    public private(set) var streamWidth: Int = 1920
    public private(set) var streamHeight: Int = 1080

    public private(set) var viewport: MobileViewportState = .identity
    public private(set) var virtualCursorStreamPos: MobilePoint = MobilePoint(x: 960, y: 540)
    public private(set) var isLeftButtonDown: Bool = false

    private var hasInitializedVirtualCursor: Bool = false
    private var phase: Phase = .idle
    private var activePointers: [UInt64: MobilePoint] = [:]
    private var activePointerOrder: [UInt64] = []
    private var nextLongPressToken: UInt64 = 1
    private var scrollEngine: TouchScrollInertiaEngine

    private var lastDirectTap: (time: Double, point: MobilePoint)?
    private var lastTrackpadTap: (time: Double, point: MobilePoint)?

    public init(
        touchMode: MobileTouchMode = .directTouch,
        trackpadSensitivity: Double = 1.25,
        config: MobileTouchConfig = MobileTouchConfig()
    ) {
        self.touchMode = touchMode
        self.trackpadSensitivity = trackpadSensitivity
        self.config = config
        self.scrollEngine = TouchScrollInertiaEngine(config: config.scrollConfig)
    }

    public var isInertiaActive: Bool {
        scrollEngine.isInertiaActive
    }

    /// Nonlinear pointer acceleration curve:
    /// ~0.60x for slow fine-aiming (<= 60 pt/s), smoothly ramping up to 2.20x for fast cross-screen swipes (>= 900 pt/s).
    public static func pointerAccelerationGain(speedPtPerSec: Double) -> Double {
        let speed = max(0.0, speedPtPerSec.isFinite ? speedPtPerSec : 0.0)
        if speed <= 60.0 {
            return 0.60
        }
        let t = min(max((speed - 60.0) / (900.0 - 60.0), 0.0), 1.0)
        return 0.60 + (2.20 - 0.60) * pow(t, 1.15)
    }

    // MARK: - Configuration & Geometry Updates

    @discardableResult
    public func setTouchMode(_ newMode: MobileTouchMode) -> [MobileTouchAction] {
        guard newMode != touchMode else { return [] }
        let actions = cancelAllInteractions()
        touchMode = newMode
        return actions
    }

    @discardableResult
    public func updateGeometry(
        hostWidth: Double,
        hostHeight: Double,
        streamWidth: Int,
        streamHeight: Int
    ) -> [MobileTouchAction] {
        let safeHostW = max(1.0, hostWidth.isFinite ? hostWidth : 1.0)
        let safeHostH = max(1.0, hostHeight.isFinite ? hostHeight : 1.0)
        let safeStreamW = max(1, streamWidth)
        let safeStreamH = max(1, streamHeight)

        let streamChanged = (self.streamWidth != safeStreamW || self.streamHeight != safeStreamH)
        self.hostWidth = safeHostW
        self.hostHeight = safeHostH
        self.streamWidth = safeStreamW
        self.streamHeight = safeStreamH

        if !hasInitializedVirtualCursor {
            virtualCursorStreamPos = MobilePoint(
                x: Double(safeStreamW) * 0.5,
                y: Double(safeStreamH) * 0.5
            )
            hasInitializedVirtualCursor = true
        } else if streamChanged {
            clampVirtualCursor()
        }

        var actions: [MobileTouchAction] = []
        let clampedViewport = MobileViewportTransform.clampViewport(
            viewport,
            hostWidth: safeHostW,
            hostHeight: safeHostH,
            streamWidth: Double(safeStreamW),
            streamHeight: Double(safeStreamH)
        )
        if clampedViewport != viewport {
            viewport = clampedViewport
            actions.append(.viewportChanged(viewport))
        }
        actions.append(.virtualCursorMoved(streamPoint: virtualCursorStreamPos, viewPoint: currentVirtualCursorViewPoint()))
        return actions
    }

    @discardableResult
    public func resetZoom() -> [MobileTouchAction] {
        viewport = .identity
        return [
            .viewportChanged(viewport),
            .virtualCursorMoved(streamPoint: virtualCursorStreamPos, viewPoint: currentVirtualCursorViewPoint()),
        ]
    }

    public func currentVirtualCursorViewPoint() -> MobilePoint {
        MobileViewportTransform.streamPointToView(
            virtualCursorStreamPos,
            state: viewport,
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            streamWidth: streamWidth,
            streamHeight: streamHeight
        )
    }

    // MARK: - Pointer Event Entrypoints

    public func handlePointersBegan(
        _ pointers: [MobileTouchPointer],
        timestampSec: Double
    ) -> [MobileTouchAction] {
        guard !pointers.isEmpty else { return [] }
        var actions: [MobileTouchAction] = []

        // Any new touch immediately brakes active inertia scrolling.
        let wasHighSpeedInertia = scrollEngine.isHighSpeedInertiaActive
        if scrollEngine.isInertiaActive {
            scrollEngine.stopInertia()
            actions.append(.setInertiaRunning(false))
        }

        for p in pointers {
            if activePointers[p.id] == nil {
                activePointerOrder.append(p.id)
            }
            activePointers[p.id] = p.point
        }

        let count = activePointers.count
        if count >= 3 {
            actions.append(contentsOf: abortActiveGestureToSuppressed(resetSubThresholdZoom: true))
            return actions
        }

        if count == 2 {
            actions.append(contentsOf: enterTwoFingerMode(timestampSec: timestampSec))
            return actions
        }

        // count == 1
        guard case .idle = phase,
              let firstId = activePointerOrder.first,
              let startPoint = activePointers[firstId] else {
            return actions
        }

        let token = allocateLongPressToken()
        let isTrackpadSecondTap: Bool
        if touchMode == .trackpad,
           !wasHighSpeedInertia,
           let lastTap = lastTrackpadTap,
           (timestampSec - lastTap.time) <= config.doubleTapWindowSec,
           startPoint.distance(to: lastTap.point) <= config.doubleTapSnapRadiusPt {
            isTrackpadSecondTap = true
        } else {
            isTrackpadSecondTap = false
        }

        phase = .singlePending(
            pointerId: firstId,
            startPoint: startPoint,
            lastPoint: startPoint,
            startTime: timestampSec,
            lastTime: timestampSec,
            longPressToken: token,
            swallowedInertiaBrake: wasHighSpeedInertia,
            isTrackpadSecondTapCandidate: isTrackpadSecondTap
        )
        actions.append(.scheduleLongPressTimer(token: token, delaySec: config.longPressSec))
        return actions
    }

    public func handlePointersMoved(
        _ pointers: [MobileTouchPointer],
        timestampSec: Double
    ) -> [MobileTouchAction] {
        guard !pointers.isEmpty else { return [] }
        for p in pointers {
            if activePointers[p.id] != nil {
                activePointers[p.id] = p.point
            }
        }

        var actions: [MobileTouchAction] = []

        switch phase {
        case .idle, .suppressedUntilAllUp:
            break

        case let .singlePending(
            pointerId,
            startPoint,
            _,
            startTime,
            _,
            longPressToken,
            swallowedInertiaBrake,
            isTrackpadSecondTapCandidate
        ):
            guard let loc = activePointers[pointerId] else { break }
            let dist = loc.distance(to: startPoint)
            if dist < config.touchSlopPt {
                phase = .singlePending(
                    pointerId: pointerId,
                    startPoint: startPoint,
                    lastPoint: loc,
                    startTime: startTime,
                    lastTime: timestampSec,
                    longPressToken: longPressToken,
                    swallowedInertiaBrake: swallowedInertiaBrake,
                    isTrackpadSecondTapCandidate: isTrackpadSecondTapCandidate
                )
                break
            }

            // Exceeded touchSlop -> commit to mode-specific movement gesture and cancel long-press timer.
            invalidateLongPressToken()
            actions.append(.cancelLongPressTimer)

            switch touchMode {
            case .directTouch:
                // Tablet touch: 1-finger swipe = natural scrolling (NEVER left-button drag select!).
                lastDirectTap = nil
                actions.append(.focusKeyboard)
                actions.append(makeAbsoluteMoveAction(atViewPoint: startPoint))
                let delta = scrollEngine.beginScroll(
                    initialDx: loc.x - startPoint.x,
                    initialDy: loc.y - startPoint.y,
                    timestampSec: timestampSec,
                    startTimestampSec: startTime
                )
                if !delta.isZero {
                    actions.append(.scroll(vertical: delta.scrollV, horizontal: delta.scrollH))
                }
                phase = .directScrolling(pointerId: pointerId, lastPoint: loc)

            case .trackpad:
                if isTrackpadSecondTapCandidate {
                    // Double-tap-and-hold drag: left button presses ONLY once movement exceeds slop.
                    lastTrackpadTap = nil
                    actions.append(.focusKeyboard)
                    actions.append(makeVirtualCursorMoveAction())
                    actions.append(contentsOf: pressLeftButton())
                    let dt = max(0.004, min(0.1, timestampSec - startTime))
                    actions.append(contentsOf: advanceTrackpadCursor(
                        dx: loc.x - startPoint.x,
                        dy: loc.y - startPoint.y,
                        dtSec: dt
                    ))
                    actions.append(.visual(.dragIndicator(point: currentVirtualCursorViewPoint())))
                    phase = .trackpadDragging(pointerId: pointerId, lastPoint: loc, lastTime: timestampSec)
                } else {
                    lastTrackpadTap = nil
                    let dt = max(0.004, min(0.1, timestampSec - startTime))
                    actions.append(contentsOf: advanceTrackpadCursor(
                        dx: loc.x - startPoint.x,
                        dy: loc.y - startPoint.y,
                        dtSec: dt
                    ))
                    phase = .trackpadMoving(pointerId: pointerId, lastPoint: loc, lastTime: timestampSec)
                }
            }

        case let .directScrolling(pointerId, lastPoint):
            guard let loc = activePointers[pointerId] else { break }
            let delta = scrollEngine.pushDelta(
                dx: loc.x - lastPoint.x,
                dy: loc.y - lastPoint.y,
                timestampSec: timestampSec
            )
            if !delta.isZero {
                actions.append(.scroll(vertical: delta.scrollV, horizontal: delta.scrollH))
            }
            phase = .directScrolling(pointerId: pointerId, lastPoint: loc)

        case let .longPressArmed(pointerId, originPoint, lastPoint, lastTime):
            guard let loc = activePointers[pointerId] else { break }
            let dist = loc.distance(to: originPoint)
            if dist >= config.dragSlopPt {
                actions.append(.focusKeyboard)
                switch touchMode {
                case .directTouch:
                    actions.append(makeAbsoluteMoveAction(atViewPoint: originPoint))
                    actions.append(contentsOf: pressLeftButton())
                    actions.append(makeAbsoluteMoveAction(atViewPoint: loc))
                    actions.append(.visual(.dragIndicator(point: loc)))
                    phase = .directDragging(pointerId: pointerId)
                case .trackpad:
                    actions.append(makeVirtualCursorMoveAction())
                    actions.append(contentsOf: pressLeftButton())
                    let dt = max(0.004, min(0.1, timestampSec - lastTime))
                    actions.append(contentsOf: advanceTrackpadCursor(
                        dx: loc.x - lastPoint.x,
                        dy: loc.y - lastPoint.y,
                        dtSec: dt
                    ))
                    actions.append(.visual(.dragIndicator(point: currentVirtualCursorViewPoint())))
                    phase = .trackpadDragging(pointerId: pointerId, lastPoint: loc, lastTime: timestampSec)
                }
            } else {
                phase = .longPressArmed(
                    pointerId: pointerId,
                    originPoint: originPoint,
                    lastPoint: loc,
                    lastTime: timestampSec
                )
            }

        case let .directDragging(pointerId):
            guard let loc = activePointers[pointerId] else { break }
            actions.append(makeAbsoluteMoveAction(atViewPoint: loc))
            actions.append(.visual(.dragIndicator(point: loc)))

        case let .trackpadMoving(pointerId, lastPoint, lastTime):
            guard let loc = activePointers[pointerId] else { break }
            let dt = max(0.004, min(0.1, timestampSec - lastTime))
            actions.append(contentsOf: advanceTrackpadCursor(
                dx: loc.x - lastPoint.x,
                dy: loc.y - lastPoint.y,
                dtSec: dt
            ))
            phase = .trackpadMoving(pointerId: pointerId, lastPoint: loc, lastTime: timestampSec)

        case let .trackpadDragging(pointerId, lastPoint, lastTime):
            guard let loc = activePointers[pointerId] else { break }
            let dt = max(0.004, min(0.1, timestampSec - lastTime))
            actions.append(contentsOf: advanceTrackpadCursor(
                dx: loc.x - lastPoint.x,
                dy: loc.y - lastPoint.y,
                dtSec: dt
            ))
            actions.append(.visual(.dragIndicator(point: currentVirtualCursorViewPoint())))
            phase = .trackpadDragging(pointerId: pointerId, lastPoint: loc, lastTime: timestampSec)

        case var .twoFinger(tf):
            guard let p1 = activePointers[tf.id1], let p2 = activePointers[tf.id2] else { break }
            let centroid = MobilePoint(x: (p1.x + p2.x) * 0.5, y: (p1.y + p2.y) * 0.5)
            let span = max(1.0, p1.distance(to: p2))
            let travel = max(p1.distance(to: tf.startP1), p2.distance(to: tf.startP2))
            tf.maxFingerTravel = max(tf.maxFingerTravel, travel)

            let spanRatio = span / max(1.0, tf.startSpan)
            let spanDelta = abs(span - tf.startSpan)
            let centroidMove = centroid.distance(to: tf.startCentroid)

            let wasUndecided = (tf.subMode == .undecided)
            if wasUndecided {
                switch touchMode {
                case .directTouch:
                    if tf.maxFingerTravel >= config.touchSlopPt ||
                        abs(spanRatio - 1.0) >= 0.04 ||
                        spanDelta >= 10.0 {
                        tf.subMode = .pinchPan
                        tf.anchorViewport = viewport
                        tf.anchorCentroid = tf.startCentroid
                        tf.anchorSpan = tf.startSpan
                    }

                case .trackpad:
                    // Single-lock two-finger disambiguation: once locked, never switches mid-gesture.
                    if abs(spanRatio - 1.0) >= config.trackpadPinchRatioThreshold ||
                        spanDelta >= config.trackpadPinchSpanDeltaPt {
                        tf.subMode = .pinchPan
                        tf.anchorViewport = viewport
                        tf.anchorCentroid = tf.startCentroid
                        tf.anchorSpan = tf.startSpan
                    } else if centroidMove >= config.touchSlopPt {
                        if viewport.zoomScale > config.trackpadZoomedThreshold {
                            tf.subMode = .pinchPan
                            tf.anchorViewport = viewport
                            tf.anchorCentroid = tf.startCentroid
                            tf.anchorSpan = tf.startSpan
                        } else {
                            tf.subMode = .trackpadScroll
                            actions.append(.focusKeyboard)
                            actions.append(makeVirtualCursorMoveAction())
                            let delta = scrollEngine.beginScroll(
                                initialDx: centroid.x - tf.startCentroid.x,
                                initialDy: centroid.y - tf.startCentroid.y,
                                timestampSec: timestampSec,
                                startTimestampSec: tf.startTime
                            )
                            if !delta.isZero {
                                actions.append(.scroll(vertical: delta.scrollV, horizontal: delta.scrollH))
                            }
                        }
                    }
                }
            }

            if tf.subMode == .pinchPan {
                let scaleFactor = span / max(1.0, tf.anchorSpan)
                let updated = MobileViewportTransform.applyPinchAndPan(
                    startState: tf.anchorViewport,
                    startFocus: tf.anchorCentroid,
                    currentFocus: centroid,
                    scaleFactor: scaleFactor,
                    hostWidth: hostWidth,
                    hostHeight: hostHeight,
                    streamWidth: Double(streamWidth),
                    streamHeight: Double(streamHeight)
                )
                if updated != viewport {
                    viewport = updated
                    actions.append(.viewportChanged(viewport))
                    if touchMode == .trackpad {
                        actions.append(.virtualCursorMoved(
                            streamPoint: virtualCursorStreamPos,
                            viewPoint: currentVirtualCursorViewPoint()
                        ))
                    }
                }
            } else if tf.subMode == .trackpadScroll && !wasUndecided {
                let delta = scrollEngine.pushDelta(
                    dx: centroid.x - tf.lastCentroid.x,
                    dy: centroid.y - tf.lastCentroid.y,
                    timestampSec: timestampSec
                )
                if !delta.isZero {
                    actions.append(.scroll(vertical: delta.scrollV, horizontal: delta.scrollH))
                }
            }

            tf.lastCentroid = centroid
            phase = .twoFinger(tf)
        }

        return actions
    }

    public func handlePointersEnded(
        _ pointers: [MobileTouchPointer],
        timestampSec: Double
    ) -> [MobileTouchAction] {
        guard !pointers.isEmpty else { return [] }
        var actions: [MobileTouchAction] = []
        let endedIds = Set(pointers.map(\.id))

        // Update final coordinates before removing
        for p in pointers where activePointers[p.id] != nil {
            activePointers[p.id] = p.point
        }

        switch phase {
        case .idle:
            break

        case let .singlePending(
            pointerId,
            startPoint,
            _,
            _,
            _,
            _,
            swallowedInertiaBrake,
            isTrackpadSecondTapCandidate
        ):
            if endedIds.contains(pointerId) {
                invalidateLongPressToken()
                actions.append(.cancelLongPressTimer)

                if swallowedInertiaBrake {
                    // Tapping to brake high-speed inertia does not trigger an unintended click.
                    lastDirectTap = nil
                    lastTrackpadTap = nil
                } else {
                    actions.append(.focusKeyboard)
                    switch touchMode {
                    case .directTouch:
                        let clickPoint: MobilePoint
                        if let prev = lastDirectTap,
                           (timestampSec - prev.time) <= config.doubleTapWindowSec,
                           startPoint.distance(to: prev.point) <= config.doubleTapSnapRadiusPt {
                            clickPoint = prev.point
                            lastDirectTap = (timestampSec, clickPoint)
                        } else {
                            clickPoint = startPoint
                            lastDirectTap = (timestampSec, clickPoint)
                        }
                        actions.append(makeAbsoluteMoveAction(atViewPoint: clickPoint))
                        actions.append(.mouseButton(button: .left, pressed: true))
                        actions.append(.mouseButton(button: .left, pressed: false))
                        actions.append(.visual(.tapRipple(point: clickPoint, isRightClick: false)))

                    case .trackpad:
                        if isTrackpadSecondTapCandidate {
                            lastTrackpadTap = nil
                        } else {
                            lastTrackpadTap = (timestampSec, startPoint)
                        }
                        actions.append(makeVirtualCursorMoveAction())
                        actions.append(.mouseButton(button: .left, pressed: true))
                        actions.append(.mouseButton(button: .left, pressed: false))
                    }
                }
                phase = .idle
            }

        case let .directScrolling(pointerId, _):
            if endedIds.contains(pointerId) {
                if scrollEngine.endScroll(timestampSec: timestampSec) {
                    actions.append(.setInertiaRunning(true))
                }
                phase = .idle
            }

        case let .longPressArmed(pointerId, originPoint, _, _):
            if endedIds.contains(pointerId) {
                actions.append(.visual(.hideDragIndicator))
                actions.append(.focusKeyboard)
                switch touchMode {
                case .directTouch:
                    actions.append(makeAbsoluteMoveAction(atViewPoint: originPoint))
                    actions.append(.mouseButton(button: .right, pressed: true))
                    actions.append(.mouseButton(button: .right, pressed: false))
                    actions.append(.visual(.tapRipple(point: originPoint, isRightClick: true)))
                case .trackpad:
                    actions.append(makeVirtualCursorMoveAction())
                    actions.append(.mouseButton(button: .right, pressed: true))
                    actions.append(.mouseButton(button: .right, pressed: false))
                    actions.append(.visual(.tapRipple(point: currentVirtualCursorViewPoint(), isRightClick: true)))
                }
                phase = .idle
            }

        case let .directDragging(pointerId):
            if endedIds.contains(pointerId) {
                if let loc = activePointers[pointerId] {
                    actions.append(makeAbsoluteMoveAction(atViewPoint: loc))
                }
                actions.append(contentsOf: releaseLeftButtonIfNeeded())
                actions.append(.visual(.hideDragIndicator))
                phase = .idle
            }

        case let .trackpadMoving(pointerId, _, _):
            if endedIds.contains(pointerId) {
                phase = .idle
            }

        case let .trackpadDragging(pointerId, _, _):
            if endedIds.contains(pointerId) {
                actions.append(contentsOf: releaseLeftButtonIfNeeded())
                actions.append(.visual(.hideDragIndicator))
                phase = .idle
            }

        case let .twoFinger(tf):
            if endedIds.contains(tf.id1) || endedIds.contains(tf.id2) {
                switch tf.subMode {
                case .undecided:
                    let elapsed = timestampSec - tf.startTime
                    if elapsed <= config.twoFingerTapMaxSec &&
                        tf.maxFingerTravel <= config.twoFingerTapMaxMovePt {
                        actions.append(.haptic(.light))
                        actions.append(.focusKeyboard)
                        switch touchMode {
                        case .directTouch:
                            actions.append(makeAbsoluteMoveAction(atViewPoint: tf.startCentroid))
                            actions.append(.mouseButton(button: .right, pressed: true))
                            actions.append(.mouseButton(button: .right, pressed: false))
                            actions.append(.visual(.tapRipple(point: tf.startCentroid, isRightClick: true)))
                        case .trackpad:
                            actions.append(makeVirtualCursorMoveAction())
                            actions.append(.mouseButton(button: .right, pressed: true))
                            actions.append(.mouseButton(button: .right, pressed: false))
                            actions.append(.visual(.tapRipple(point: currentVirtualCursorViewPoint(), isRightClick: true)))
                        }
                    }
                case .pinchPan:
                    if viewport.zoomScale < MobileViewportState.endPinchResetThreshold {
                        viewport = .identity
                        actions.append(.viewportChanged(viewport))
                        if touchMode == .trackpad {
                            actions.append(.virtualCursorMoved(
                                streamPoint: virtualCursorStreamPos,
                                viewPoint: currentVirtualCursorViewPoint()
                            ))
                        }
                    }
                case .trackpadScroll:
                    if scrollEngine.endScroll(timestampSec: timestampSec) {
                        actions.append(.setInertiaRunning(true))
                    }
                }
                phase = .suppressedUntilAllUp
            }

        case .suppressedUntilAllUp:
            break
        }

        removeActivePointers(endedIds)
        if activePointers.isEmpty {
            phase = .idle
        }
        return actions
    }

    public func handlePointersCancelled(_ pointers: [MobileTouchPointer]) -> [MobileTouchAction] {
        let cancelledIds = Set(pointers.map(\.id))
        let actions = abortActiveGestureToSuppressed(resetSubThresholdZoom: true)
        removeActivePointers(cancelledIds)
        if activePointers.isEmpty {
            phase = .idle
        }
        return actions
    }

    /// Invoked when the scheduled long-press timer fires.
    public func handleLongPressTimerFired(token: UInt64) -> [MobileTouchAction] {
        guard case let .singlePending(
            pointerId,
            startPoint,
            lastPoint,
            _,
            lastTime,
            pendingToken,
            _,
            _
        ) = phase, pendingToken == token else {
            return []
        }

        lastDirectTap = nil
        lastTrackpadTap = nil
        phase = .longPressArmed(
            pointerId: pointerId,
            originPoint: startPoint,
            lastPoint: lastPoint,
            lastTime: lastTime
        )
        let indicatorPoint = (touchMode == .directTouch) ? startPoint : currentVirtualCursorViewPoint()
        return [
            .haptic(.medium),
            .visual(.longPressReady(point: indicatorPoint)),
        ]
    }

    /// Steps active inertial scrolling on each display-link frame (`dtSec`).
    public func stepInertia(dtSec: Double) -> [MobileTouchAction] {
        guard scrollEngine.isInertiaActive else {
            return [.setInertiaRunning(false)]
        }
        let delta = scrollEngine.stepInertia(dtSec: dtSec)
        var actions: [MobileTouchAction] = []
        if !delta.isZero {
            actions.append(.scroll(vertical: delta.scrollV, horizontal: delta.scrollH))
        }
        if !scrollEngine.isInertiaActive {
            actions.append(.setInertiaRunning(false))
        }
        return actions
    }

    /// Forcefully stops all active timers, inertia, drags, and releases any pressed mouse button.
    /// Must be called on mode switch, disconnect, focus loss, backgrounding, or modal/menu display.
    public func cancelAllInteractions() -> [MobileTouchAction] {
        var actions: [MobileTouchAction] = []

        invalidateLongPressToken()
        actions.append(.cancelLongPressTimer)

        if scrollEngine.isInertiaActive {
            scrollEngine.stopInertia()
            actions.append(.setInertiaRunning(false))
        } else {
            scrollEngine.reset()
        }

        actions.append(contentsOf: releaseLeftButtonIfNeeded())
        actions.append(.visual(.hideDragIndicator))

        if case .twoFinger(let tf) = phase,
           tf.subMode == .pinchPan,
           viewport.zoomScale < MobileViewportState.endPinchResetThreshold {
            viewport = .identity
            actions.append(.viewportChanged(viewport))
            if touchMode == .trackpad {
                actions.append(.virtualCursorMoved(
                    streamPoint: virtualCursorStreamPos,
                    viewPoint: currentVirtualCursorViewPoint()
                ))
            }
        }

        activePointers.removeAll(keepingCapacity: true)
        activePointerOrder.removeAll(keepingCapacity: true)
        lastDirectTap = nil
        lastTrackpadTap = nil
        phase = .idle
        return actions
    }

    // MARK: - Internal Helpers

    private func enterTwoFingerMode(timestampSec: Double) -> [MobileTouchAction] {
        let actions = abortActiveGestureToSuppressed(resetSubThresholdZoom: false)
        lastDirectTap = nil
        lastTrackpadTap = nil

        guard activePointerOrder.count >= 2,
              let p1 = activePointers[activePointerOrder[0]],
              let p2 = activePointers[activePointerOrder[1]] else {
            return actions
        }

        let id1 = activePointerOrder[0]
        let id2 = activePointerOrder[1]
        let centroid = MobilePoint(x: (p1.x + p2.x) * 0.5, y: (p1.y + p2.y) * 0.5)
        let span = max(1.0, p1.distance(to: p2))

        phase = .twoFinger(TwoFingerState(
            id1: id1,
            id2: id2,
            startP1: p1,
            startP2: p2,
            startCentroid: centroid,
            startSpan: span,
            startTime: timestampSec,
            lastCentroid: centroid,
            maxFingerTravel: 0.0,
            subMode: .undecided,
            anchorViewport: viewport,
            anchorCentroid: centroid,
            anchorSpan: span
        ))
        return actions
    }

    private func abortActiveGestureToSuppressed(resetSubThresholdZoom: Bool) -> [MobileTouchAction] {
        var actions: [MobileTouchAction] = []
        invalidateLongPressToken()
        actions.append(.cancelLongPressTimer)

        if scrollEngine.isInertiaActive {
            scrollEngine.stopInertia()
            actions.append(.setInertiaRunning(false))
        } else {
            scrollEngine.reset()
        }

        actions.append(contentsOf: releaseLeftButtonIfNeeded())

        switch phase {
        case .longPressArmed, .directDragging, .trackpadDragging:
            actions.append(.visual(.hideDragIndicator))
        case .twoFinger(let tf) where resetSubThresholdZoom && tf.subMode == .pinchPan:
            if viewport.zoomScale < MobileViewportState.endPinchResetThreshold {
                viewport = .identity
                actions.append(.viewportChanged(viewport))
                if touchMode == .trackpad {
                    actions.append(.virtualCursorMoved(
                        streamPoint: virtualCursorStreamPos,
                        viewPoint: currentVirtualCursorViewPoint()
                    ))
                }
            }
        default:
            break
        }

        phase = .suppressedUntilAllUp
        return actions
    }

    private func allocateLongPressToken() -> UInt64 {
        nextLongPressToken &+= 1
        if nextLongPressToken == 0 {
            nextLongPressToken = 1
        }
        return nextLongPressToken
    }

    private func invalidateLongPressToken() {
        nextLongPressToken &+= 1
    }

    private func pressLeftButton() -> [MobileTouchAction] {
        guard !isLeftButtonDown else { return [] }
        isLeftButtonDown = true
        return [.mouseButton(button: .left, pressed: true)]
    }

    private func releaseLeftButtonIfNeeded() -> [MobileTouchAction] {
        guard isLeftButtonDown else { return [] }
        isLeftButtonDown = false
        return [.mouseButton(button: .left, pressed: false)]
    }

    private func removeActivePointers(_ ids: Set<UInt64>) {
        for id in ids {
            activePointers.removeValue(forKey: id)
        }
        activePointerOrder.removeAll { ids.contains($0) }
    }

    private func clampVirtualCursor() {
        let maxX = Double(max(0, streamWidth - 1))
        let maxY = Double(max(0, streamHeight - 1))
        virtualCursorStreamPos.x = min(max(virtualCursorStreamPos.x, 0.0), maxX)
        virtualCursorStreamPos.y = min(max(virtualCursorStreamPos.y, 0.0), maxY)
    }

    private func advanceTrackpadCursor(dx: Double, dy: Double, dtSec: Double) -> [MobileTouchAction] {
        let rect = MobileViewportTransform.computeLetterboxRect(
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            streamWidth: Double(streamWidth),
            streamHeight: Double(streamHeight)
        )
        // Isotropic scale based on rendered video width (= refH / drawH) prevents portrait X/Y distortion.
        let baseStreamPerPt = Double(streamWidth) / max(rect.drawWidth, 1.0)
        let speedPtPerSec = hypot(dx, dy) / max(dtSec, 0.004)
        let accel = Self.pointerAccelerationGain(speedPtPerSec: speedPtPerSec)
        let sens = min(max(trackpadSensitivity, 0.25), 4.0)
        let effectiveScale = baseStreamPerPt * accel * sens / max(viewport.zoomScale, 1.0)

        virtualCursorStreamPos.x += dx * effectiveScale
        virtualCursorStreamPos.y += dy * effectiveScale
        clampVirtualCursor()

        return [
            makeVirtualCursorMoveAction(),
            .virtualCursorMoved(streamPoint: virtualCursorStreamPos, viewPoint: currentVirtualCursorViewPoint()),
        ]
    }

    private func makeAbsoluteMoveAction(atViewPoint viewPoint: MobilePoint) -> MobileTouchAction {
        let (sx, sy) = MobileViewportTransform.viewPointToStream(
            viewPoint,
            state: viewport,
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            streamWidth: streamWidth,
            streamHeight: streamHeight
        )
        virtualCursorStreamPos = MobilePoint(x: Double(sx), y: Double(sy))
        return .moveAbsolute(
            streamX: sx,
            streamY: sy,
            refWidth: Int16(min(streamWidth, Int(Int16.max))),
            refHeight: Int16(min(streamHeight, Int(Int16.max)))
        )
    }

    private func makeVirtualCursorMoveAction() -> MobileTouchAction {
        let sx = Int16(clamping: Int(virtualCursorStreamPos.x.rounded()))
        let sy = Int16(clamping: Int(virtualCursorStreamPos.y.rounded()))
        return .moveAbsolute(
            streamX: sx,
            streamY: sy,
            refWidth: Int16(min(streamWidth, Int(Int16.max))),
            refHeight: Int16(min(streamHeight, Int(Int16.max)))
        )
    }
}
