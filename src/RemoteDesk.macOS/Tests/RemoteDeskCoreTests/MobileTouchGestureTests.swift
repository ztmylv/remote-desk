import XCTest
@testable import RemoteDeskCore

final class MobileTouchGestureTests: XCTestCase {
    // MARK: - 1. Viewport Transform & Coordinate Mapping

    func testViewportTransformLetterboxInvertibilityAndNoDriftPinch() {
        let hostW = 390.0
        let hostH = 844.0
        let streamW = 1920
        let streamH = 1080

        // Portrait phone displaying 16:9 stream -> vertical letterbox
        let rect = MobileViewportTransform.computeLetterboxRect(
            hostWidth: hostW,
            hostHeight: hostH,
            streamWidth: Double(streamW),
            streamHeight: Double(streamH)
        )
        XCTAssertEqual(rect.drawWidth, 390.0, accuracy: 1e-6)
        XCTAssertEqual(rect.drawHeight, 390.0 * 9.0 / 16.0, accuracy: 1e-6)
        XCTAssertEqual(rect.offsetX, 0.0, accuracy: 1e-6)
        XCTAssertEqual(rect.offsetY, (844.0 - rect.drawHeight) * 0.5, accuracy: 1e-6)

        // At 2.0x in portrait: scaledW = 780 (> 390) so horizontal pan allowed up to 195pt;
        // scaledH = 438.75 (< 844) so vertical pan must clamp strictly to 0 (no dragging into black bars).
        let clampedPortrait2x = MobileViewportTransform.clampViewport(
            MobileViewportState(zoomScale: 2.0, panX: 500.0, panY: 200.0),
            hostWidth: hostW,
            hostHeight: hostH,
            streamWidth: Double(streamW),
            streamHeight: Double(streamH)
        )
        XCTAssertEqual(clampedPortrait2x.zoomScale, 2.0, accuracy: 1e-6)
        XCTAssertEqual(clampedPortrait2x.panX, 195.0, accuracy: 1e-6)
        XCTAssertEqual(clampedPortrait2x.panY, 0.0, accuracy: 1e-6)

        // At 4.0x in portrait: scaledH = 877.5 (> 844) so vertical pan is allowed up to 16.75pt.
        let clampedPortrait4x = MobileViewportTransform.clampViewport(
            MobileViewportState(zoomScale: 4.0, panX: 0.0, panY: 100.0),
            hostWidth: hostW,
            hostHeight: hostH,
            streamWidth: Double(streamW),
            streamHeight: Double(streamH)
        )
        XCTAssertEqual(clampedPortrait4x.panY, (rect.drawHeight * 4.0 - hostH) * 0.5, accuracy: 1e-6)

        // Exact 1:1 pan (ratio = 1.0) in landscape with zero drift (no +0.25/+0.5 overshoot)
        let landW = 960.0
        let landH = 540.0
        let startState = MobileViewportState(zoomScale: 2.0, panX: 10.0, panY: -20.0)
        let panned = MobileViewportTransform.applyPinchAndPan(
            startState: startState,
            startFocus: MobilePoint(x: 400.0, y: 250.0),
            currentFocus: MobilePoint(x: 460.0, y: 290.0),
            scaleFactor: 1.0,
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: Double(streamW),
            streamHeight: Double(streamH)
        )
        XCTAssertEqual(panned.zoomScale, 2.0, accuracy: 1e-6)
        XCTAssertEqual(panned.panX, 70.0, accuracy: 1e-6)
        XCTAssertEqual(panned.panY, 20.0, accuracy: 1e-6)

        // Focal-anchor pinch zoom: stream point under startFocus stays strictly under currentFocus
        let focusStart = MobilePoint(x: 320.0, y: 180.0)
        let focusEnd = MobilePoint(x: 360.0, y: 210.0)
        let beforeStream = MobileViewportTransform.viewPointToStream(
            focusStart,
            state: .identity,
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: streamW,
            streamHeight: streamH
        )
        let zoomed = MobileViewportTransform.applyPinchAndPan(
            startState: .identity,
            startFocus: focusStart,
            currentFocus: focusEnd,
            scaleFactor: 2.5,
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: Double(streamW),
            streamHeight: Double(streamH)
        )
        let afterStream = MobileViewportTransform.viewPointToStream(
            focusEnd,
            state: zoomed,
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: streamW,
            streamHeight: streamH
        )
        XCTAssertEqual(Int(afterStream.streamX), Int(beforeStream.streamX), accuracy: 1)
        XCTAssertEqual(Int(afterStream.streamY), Int(beforeStream.streamY), accuracy: 1)

        // Bidirectional round-trip accuracy under zoom + pan
        let testStreamPt = MobilePoint(x: 1340, y: 420)
        let mappedView = MobileViewportTransform.streamPointToView(
            testStreamPt,
            state: zoomed,
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: streamW,
            streamHeight: streamH
        )
        let roundTrip = MobileViewportTransform.viewPointToStream(
            mappedView,
            state: zoomed,
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: streamW,
            streamHeight: streamH
        )
        XCTAssertEqual(Int(roundTrip.streamX), 1340, accuracy: 1)
        XCTAssertEqual(Int(roundTrip.streamY), 420, accuracy: 1)

        // Zoom <= 1.01 snaps back to identity
        let reset = MobileViewportTransform.clampViewport(
            MobileViewportState(zoomScale: 1.005, panX: 40, panY: -30),
            hostWidth: landW,
            hostHeight: landH,
            streamWidth: Double(streamW),
            streamHeight: Double(streamH)
        )
        XCTAssertEqual(reset, .identity)
    }

    // MARK: - 2. Natural Scrolling, Axis Lock, Residual Accumulator & Inertia

    func testScrollEngineNaturalDirectionAxisLockAndAccumulator() {
        var engine = TouchScrollInertiaEngine()

        // Vertical dominant swipe (finger down dy > 0 -> natural scrollV > 0; small dx locked out)
        let first = engine.beginScroll(initialDx: 2.0, initialDy: 10.0, timestampSec: 1.0)
        XCTAssertEqual(engine.axisLock, .vertical)
        XCTAssertEqual(first.scrollV, 65) // 10 * 6.5
        XCTAssertEqual(first.scrollH, 0)

        // Small horizontal wobble stays suppressed while vertically locked
        let wobble = engine.pushDelta(dx: 5.0, dy: 0.1, timestampSec: 1.016)
        XCTAssertEqual(wobble.scrollH, 0)
        XCTAssertEqual(wobble.scrollV, 0) // 0.65 accumulated

        // Another tiny delta pushes residual accumulator over 1.0 -> emits 1
        let accumEmit = engine.pushDelta(dx: 0.0, dy: 0.1, timestampSec: 1.032)
        XCTAssertEqual(accumEmit.scrollV, 1) // 0.65 + 0.65 = 1.30 -> emit 1, keep 0.30

        // Horizontal dominant swipe (finger right dx > 0 -> natural scrollH < 0)
        let horiz = engine.beginScroll(initialDx: 12.0, initialDy: 2.0, timestampSec: 2.0)
        XCTAssertEqual(engine.axisLock, .horizontal)
        XCTAssertEqual(horiz.scrollV, 0)
        XCTAssertEqual(horiz.scrollH, -78) // -12 * 6.5

        // Diagonal swipe unlocks both axes
        let diag = engine.beginScroll(initialDx: 10.0, initialDy: -10.0, timestampSec: 3.0)
        XCTAssertEqual(engine.axisLock, .free)
        XCTAssertEqual(diag.scrollV, -65)
        XCTAssertEqual(diag.scrollH, -65)
    }

    func testScrollInertiaIsFrameRateIndependentAndSuppressesPausedRelease() {
        // Fast upward flick -> negative velocity -> inertia active
        var engine60 = TouchScrollInertiaEngine()
        _ = engine60.beginScroll(initialDx: 0, initialDy: -20, timestampSec: 1.000)
        _ = engine60.pushDelta(dx: 0, dy: -20, timestampSec: 1.016)
        _ = engine60.pushDelta(dx: 0, dy: -20, timestampSec: 1.032)
        let started60 = engine60.endScroll(timestampSec: 1.048)
        XCTAssertTrue(started60)
        XCTAssertTrue(engine60.isInertiaActive)

        var total60 = 0
        var steps = 0
        while engine60.isInertiaActive && steps < 600 {
            total60 += Int(engine60.stepInertia(dtSec: 1.0 / 60.0).scrollV)
            steps += 1
        }
        XCTAssertFalse(engine60.isInertiaActive)
        XCTAssertLessThan(total60, -500)

        // Same flick stepped at 120Hz must produce nearly identical total scroll distance
        var engine120 = TouchScrollInertiaEngine()
        _ = engine120.beginScroll(initialDx: 0, initialDy: -20, timestampSec: 1.000)
        _ = engine120.pushDelta(dx: 0, dy: -20, timestampSec: 1.016)
        _ = engine120.pushDelta(dx: 0, dy: -20, timestampSec: 1.032)
        XCTAssertTrue(engine120.endScroll(timestampSec: 1.048))

        var total120 = 0
        var steps120 = 0
        while engine120.isInertiaActive && steps120 < 1200 {
            total120 += Int(engine120.stepInertia(dtSec: 1.0 / 120.0).scrollV)
            steps120 += 1
        }
        XCTAssertEqual(Double(total120), Double(total60), accuracy: 30.0)

        // Pause > 75ms before lifting finger -> NO phantom fling
        var paused = TouchScrollInertiaEngine()
        _ = paused.beginScroll(initialDx: 0, initialDy: -30, timestampSec: 1.000)
        _ = paused.pushDelta(dx: 0, dy: -30, timestampSec: 1.016)
        XCTAssertFalse(paused.endScroll(timestampSec: 1.150))
        XCTAssertFalse(paused.isInertiaActive)

        // Slow single-step drag over 300ms -> NO phantom fling
        var slowSingle = TouchScrollInertiaEngine()
        _ = slowSingle.beginScroll(initialDx: 0, initialDy: -10, timestampSec: 1.300, startTimestampSec: 1.000)
        XCTAssertFalse(slowSingle.endScroll(timestampSec: 1.310))
        XCTAssertFalse(slowSingle.isInertiaActive)
    }

    // MARK: - 3. Tablet Mode (directTouch): Browser Swipe Scrolls, Never Drag-Selects

    func testDirectTouchSingleFingerSwipeScrollsAndNeverPressesLeftButton() {
        let engine = makeEngine(mode: .directTouch, hostW: 960, hostH: 540)

        // Browser downward swipe (finger down dy > 0)
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 480, y: 200)], timestampSec: 1.000)
        let move1 = engine.handlePointersMoved([MobileTouchPointer(id: 1, x: 480, y: 220)], timestampSec: 1.016)
        let move2 = engine.handlePointersMoved([MobileTouchPointer(id: 1, x: 480, y: 260)], timestampSec: 1.032)
        let end = engine.handlePointersEnded([MobileTouchPointer(id: 1, x: 480, y: 260)], timestampSec: 1.048)

        let allActions = move1 + move2 + end
        // Must position cursor at swipe origin ONCE before scrolling
        XCTAssertTrue(move1.contains(where: {
            if case .moveAbsolute(let sx, let sy, _, _) = $0 {
                return sx == 960 && sy == 400
            }
            return false
        }))
        // Must emit positive vertical scroll (natural direction)
        let totalScrollV = allActions.reduce(0) { acc, act in
            if case .scroll(let v, _) = act { return acc + Int(v) }
            return acc
        }
        XCTAssertGreaterThan(totalScrollV, 300)
        // Must NEVER press left mouse button (fixes browser text-selection bug!)
        XCTAssertFalse(allActions.contains(where: {
            if case .mouseButton = $0 { return true }
            return false
        }))
        XCTAssertFalse(engine.isLeftButtonDown)
        // Fast swipe starts inertia
        XCTAssertTrue(end.contains(.setInertiaRunning(true)))
        XCTAssertTrue(engine.isInertiaActive)
    }

    func testDirectTouchQuickTapFollowedBySwipeDoesNotTriggerDragSelection() {
        let engine = makeEngine(mode: .directTouch, hostW: 960, hostH: 540)

        // 1. Tap page to focus
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 300, y: 200)], timestampSec: 1.00)
        let tapUp = engine.handlePointersEnded([MobileTouchPointer(id: 1, x: 300, y: 200)], timestampSec: 1.05)
        XCTAssertTrue(tapUp.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertTrue(tapUp.contains(.mouseButton(button: .left, pressed: false)))

        // 2. Immediately swipe 100ms later (inside double-tap window) -> MUST scroll, NOT drag!
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 2, x: 300, y: 200)], timestampSec: 1.15)
        let move = engine.handlePointersMoved([MobileTouchPointer(id: 2, x: 300, y: 240)], timestampSec: 1.17)
        let up = engine.handlePointersEnded([MobileTouchPointer(id: 2, x: 300, y: 240)], timestampSec: 1.19)

        XCTAssertFalse((move + up).contains(where: {
            if case .mouseButton = $0 { return true }
            return false
        }))
        XCTAssertTrue(move.contains(where: {
            if case .scroll(let v, _) = $0 { return v > 0 }
            return false
        }))
    }

    func testDirectTouchDoubleTapSnapsAndHighSpeedInertiaBrakeSwallowsClick() {
        let engine = makeEngine(mode: .directTouch, hostW: 960, hostH: 540)

        // First tap at (200, 150) -> stream (400, 300)
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 200, y: 150)], timestampSec: 1.00)
        let tap1 = engine.handlePointersEnded([MobileTouchPointer(id: 1, x: 200, y: 150)], timestampSec: 1.04)
        XCTAssertTrue(tap1.contains(.moveAbsolute(streamX: 400, streamY: 300, refWidth: 1920, refHeight: 1080)))
        XCTAssertTrue(tap1.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertTrue(tap1.contains(.mouseButton(button: .left, pressed: false)))

        // Second tap 150ms later slightly shifted by 10pt -> snaps back to exact (400, 300) and fires full 2nd click
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 2, x: 208, y: 156)], timestampSec: 1.19)
        let tap2 = engine.handlePointersEnded([MobileTouchPointer(id: 2, x: 208, y: 156)], timestampSec: 1.23)
        XCTAssertTrue(tap2.contains(.moveAbsolute(streamX: 400, streamY: 300, refWidth: 1920, refHeight: 1080)))
        XCTAssertTrue(tap2.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertTrue(tap2.contains(.mouseButton(button: .left, pressed: false)))

        // Start fast inertia fling
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 3, x: 400, y: 300)], timestampSec: 2.000)
        _ = engine.handlePointersMoved([MobileTouchPointer(id: 3, x: 400, y: 260)], timestampSec: 2.016)
        _ = engine.handlePointersMoved([MobileTouchPointer(id: 3, x: 400, y: 220)], timestampSec: 2.032)
        _ = engine.handlePointersEnded([MobileTouchPointer(id: 3, x: 400, y: 220)], timestampSec: 2.048)
        XCTAssertTrue(engine.isInertiaActive)

        // Tap down to brake high-speed inertia -> brakes immediately and lifting finger does NOT send a left click
        let brakeDown = engine.handlePointersBegan([MobileTouchPointer(id: 4, x: 400, y: 220)], timestampSec: 2.070)
        XCTAssertTrue(brakeDown.contains(.setInertiaRunning(false)))
        XCTAssertFalse(engine.isInertiaActive)
        let brakeUp = engine.handlePointersEnded([MobileTouchPointer(id: 4, x: 400, y: 220)], timestampSec: 2.110)
        XCTAssertFalse(brakeUp.contains(where: {
            if case .mouseButton = $0 { return true }
            return false
        }))
    }

    func testDirectTouchLongPressRightClickVsDragAndTwoFingerGestures() {
        let engine = makeEngine(mode: .directTouch, hostW: 960, hostH: 540)

        // A) Long press (380ms) + release without moving -> right-click
        let beganA = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 300, y: 200)], timestampSec: 1.00)
        let tokenA = extractTimerToken(from: beganA)
        XCTAssertNotNil(tokenA)
        let armedA = engine.handleLongPressTimerFired(token: tokenA!)
        XCTAssertTrue(armedA.contains(.haptic(.medium)))
        XCTAssertTrue(armedA.contains(.visual(.longPressReady(point: MobilePoint(x: 300, y: 200)))))
        let upA = engine.handlePointersEnded([MobileTouchPointer(id: 1, x: 300, y: 200)], timestampSec: 1.45)
        XCTAssertTrue(upA.contains(.mouseButton(button: .right, pressed: true)))
        XCTAssertTrue(upA.contains(.mouseButton(button: .right, pressed: false)))
        XCTAssertFalse(upA.contains(.mouseButton(button: .left, pressed: true)))

        // B) Long press (380ms) + drag >= 6pt -> left-button drag, release on up
        let beganB = engine.handlePointersBegan([MobileTouchPointer(id: 2, x: 100, y: 100)], timestampSec: 2.00)
        let tokenB = extractTimerToken(from: beganB)!
        _ = engine.handleLongPressTimerFired(token: tokenB)
        let dragStart = engine.handlePointersMoved([MobileTouchPointer(id: 2, x: 112, y: 100)], timestampSec: 2.42)
        XCTAssertTrue(dragStart.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertTrue(engine.isLeftButtonDown)
        let dragEnd = engine.handlePointersEnded([MobileTouchPointer(id: 2, x: 200, y: 150)], timestampSec: 2.55)
        XCTAssertTrue(dragEnd.contains(.mouseButton(button: .left, pressed: false)))
        XCTAssertTrue(dragEnd.contains(.visual(.hideDragIndicator)))
        XCTAssertFalse(engine.isLeftButtonDown)

        // C) Second finger interrupting active drag releases left button safely
        let beganC = engine.handlePointersBegan([MobileTouchPointer(id: 3, x: 100, y: 100)], timestampSec: 3.00)
        _ = engine.handleLongPressTimerFired(token: extractTimerToken(from: beganC)!)
        _ = engine.handlePointersMoved([MobileTouchPointer(id: 3, x: 120, y: 100)], timestampSec: 3.42)
        XCTAssertTrue(engine.isLeftButtonDown)
        let secondFinger = engine.handlePointersBegan([MobileTouchPointer(id: 4, x: 250, y: 100)], timestampSec: 3.45)
        XCTAssertTrue(secondFinger.contains(.mouseButton(button: .left, pressed: false)))
        XCTAssertFalse(engine.isLeftButtonDown)
        _ = engine.handlePointersEnded([
            MobileTouchPointer(id: 3, x: 120, y: 100),
            MobileTouchPointer(id: 4, x: 250, y: 100),
        ], timestampSec: 3.50)

        // D) Two-finger quick tap -> right-click at centroid
        _ = engine.handlePointersBegan([
            MobileTouchPointer(id: 5, x: 300, y: 200),
            MobileTouchPointer(id: 6, x: 400, y: 200),
        ], timestampSec: 4.00)
        let twoUp = engine.handlePointersEnded([
            MobileTouchPointer(id: 5, x: 300, y: 200),
            MobileTouchPointer(id: 6, x: 400, y: 200),
        ], timestampSec: 4.10)
        XCTAssertTrue(twoUp.contains(.moveAbsolute(streamX: 700, streamY: 400, refWidth: 1920, refHeight: 1080)))
        XCTAssertTrue(twoUp.contains(.mouseButton(button: .right, pressed: true)))
        XCTAssertTrue(twoUp.contains(.mouseButton(button: .right, pressed: false)))

        // E) Two-finger pinch zoom -> updates viewport without emitting scroll or mouse button
        _ = engine.handlePointersBegan([
            MobileTouchPointer(id: 7, x: 400, y: 270),
            MobileTouchPointer(id: 8, x: 560, y: 270),
        ], timestampSec: 5.00)
        let pinchMove = engine.handlePointersMoved([
            MobileTouchPointer(id: 7, x: 320, y: 270),
            MobileTouchPointer(id: 8, x: 640, y: 270),
        ], timestampSec: 5.05)
        XCTAssertEqual(engine.viewport.zoomScale, 2.0, accuracy: 0.05)
        XCTAssertFalse(pinchMove.contains(where: {
            if case .scroll = $0 { return true }
            if case .mouseButton = $0 { return true }
            return false
        }))
    }

    // MARK: - 4. Trackpad Mode: Isotropic Scale, Acceleration, Double-Tap Drag & Two-Finger Disambiguation

    func testTrackpadIsotropicPortraitSpeedAccelerationAndPreservedCursor() {
        // Portrait phone controlling 1920x1080
        let engine = makeEngine(mode: .trackpad, hostW: 390, hostH: 844, streamW: 1920, streamH: 1080)
        XCTAssertEqual(engine.virtualCursorStreamPos.x, 960.0, accuracy: 1e-6)
        XCTAssertEqual(engine.virtualCursorStreamPos.y, 540.0, accuracy: 1e-6)

        // Equal horizontal and vertical swipes at same speed produce equal stream-pixel travel
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 100, y: 300)], timestampSec: 1.00)
        _ = engine.handlePointersMoved([MobileTouchPointer(id: 1, x: 120, y: 300)], timestampSec: 1.05)
        let dxTravel = engine.virtualCursorStreamPos.x - 960.0
        _ = engine.handlePointersEnded([MobileTouchPointer(id: 1, x: 120, y: 300)], timestampSec: 1.06)

        let startY = engine.virtualCursorStreamPos.y
        let preservedX = engine.virtualCursorStreamPos.x
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 2, x: 250, y: 500)], timestampSec: 1.20)
        _ = engine.handlePointersMoved([MobileTouchPointer(id: 2, x: 250, y: 520)], timestampSec: 1.25)
        let dyTravel = engine.virtualCursorStreamPos.y - startY
        // Lifting and swiping elsewhere continues from preserved X without jumping!
        XCTAssertEqual(engine.virtualCursorStreamPos.x, preservedX, accuracy: 1e-6)
        XCTAssertEqual(dxTravel, dyTravel, accuracy: 1e-3)
        _ = engine.handlePointersEnded([MobileTouchPointer(id: 2, x: 250, y: 520)], timestampSec: 1.26)

        // Pointer acceleration curve: slow gain (~0.6x) < fast gain (2.2x)
        let slowGain = MobileTouchGestureEngine.pointerAccelerationGain(speedPtPerSec: 30.0)
        let fastGain = MobileTouchGestureEngine.pointerAccelerationGain(speedPtPerSec: 1000.0)
        XCTAssertEqual(slowGain, 0.60, accuracy: 1e-6)
        XCTAssertEqual(fastGain, 2.20, accuracy: 1e-6)
    }

    func testTrackpadDoubleTapDragAndTwoFingerDisambiguation() {
        let engine = makeEngine(mode: .trackpad, hostW: 960, hostH: 540)

        // Tap 1 -> 0ms left click
        _ = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 300, y: 300)], timestampSec: 1.00)
        let tap1Up = engine.handlePointersEnded([MobileTouchPointer(id: 1, x: 300, y: 300)], timestampSec: 1.04)
        XCTAssertTrue(tap1Up.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertTrue(tap1Up.contains(.mouseButton(button: .left, pressed: false)))

        // Tap 2 DOWN -> must NOT press left button yet
        let tap2Down = engine.handlePointersBegan([MobileTouchPointer(id: 2, x: 304, y: 302)], timestampSec: 1.16)
        XCTAssertFalse(tap2Down.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertFalse(engine.isLeftButtonDown)

        // Moving > touchSlop engages drag
        let dragMove = engine.handlePointersMoved([MobileTouchPointer(id: 2, x: 340, y: 302)], timestampSec: 1.20)
        XCTAssertTrue(dragMove.contains(.mouseButton(button: .left, pressed: true)))
        XCTAssertTrue(engine.isLeftButtonDown)
        let dragUp = engine.handlePointersEnded([MobileTouchPointer(id: 2, x: 360, y: 302)], timestampSec: 1.24)
        XCTAssertTrue(dragUp.contains(.mouseButton(button: .left, pressed: false)))
        XCTAssertFalse(engine.isLeftButtonDown)

        // Two-finger parallel scroll when unzoomed -> locks scroll, never zooms even if span wobbles later
        _ = engine.handlePointersBegan([
            MobileTouchPointer(id: 10, x: 400, y: 200),
            MobileTouchPointer(id: 11, x: 500, y: 200),
        ], timestampSec: 2.00)
        let scrollLock = engine.handlePointersMoved([
            MobileTouchPointer(id: 10, x: 400, y: 220),
            MobileTouchPointer(id: 11, x: 500, y: 220),
        ], timestampSec: 2.02)
        XCTAssertTrue(scrollLock.contains(where: {
            if case .scroll(let v, _) = $0 { return v > 0 }
            return false
        }))
        // Span changes wildly mid-scroll -> must stay locked in scroll and NOT zoom!
        let scrollWobble = engine.handlePointersMoved([
            MobileTouchPointer(id: 10, x: 350, y: 250),
            MobileTouchPointer(id: 11, x: 550, y: 250),
        ], timestampSec: 2.04)
        XCTAssertEqual(engine.viewport.zoomScale, 1.0, accuracy: 1e-6)
        XCTAssertFalse(scrollWobble.contains(where: {
            if case .viewportChanged = $0 { return true }
            return false
        }))
        _ = engine.handlePointersEnded([
            MobileTouchPointer(id: 10, x: 350, y: 250),
            MobileTouchPointer(id: 11, x: 550, y: 250),
        ], timestampSec: 2.15) // paused -> no inertia

        // Two-finger pinch span change >= 18pt / 8% -> locks pinchPan, NEVER emits scroll
        _ = engine.handlePointersBegan([
            MobileTouchPointer(id: 12, x: 400, y: 270),
            MobileTouchPointer(id: 13, x: 500, y: 270),
        ], timestampSec: 3.00)
        let pinchLock = engine.handlePointersMoved([
            MobileTouchPointer(id: 12, x: 350, y: 270),
            MobileTouchPointer(id: 13, x: 550, y: 270),
        ], timestampSec: 3.04)
        XCTAssertEqual(engine.viewport.zoomScale, 2.0, accuracy: 0.05)
        XCTAssertFalse(pinchLock.contains(where: {
            if case .scroll = $0 { return true }
            return false
        }))
        _ = engine.handlePointersEnded([
            MobileTouchPointer(id: 12, x: 350, y: 270),
            MobileTouchPointer(id: 13, x: 550, y: 270),
        ], timestampSec: 3.08)

        // When zoomed (> 1.02), two-finger parallel move pans viewport instead of scrolling
        _ = engine.handlePointersBegan([
            MobileTouchPointer(id: 14, x: 400, y: 270),
            MobileTouchPointer(id: 15, x: 500, y: 270),
        ], timestampSec: 4.00)
        let zoomedPan = engine.handlePointersMoved([
            MobileTouchPointer(id: 14, x: 450, y: 270),
            MobileTouchPointer(id: 15, x: 550, y: 270),
        ], timestampSec: 4.04)
        XCTAssertTrue(zoomedPan.contains(where: {
            if case .viewportChanged(let vp) = $0 { return vp.panX > 0 }
            return false
        }))
        XCTAssertFalse(zoomedPan.contains(where: {
            if case .scroll = $0 { return true }
            return false
        }))
    }

    // MARK: - 5. Safety Cleanup, Stale Timer Protection & Mode RawValue Compatibility

    func testCancelAllInteractionsReleasesButtonsAndIgnoresStaleTimers() {
        XCTAssertEqual(MobileTouchMode.directTouch.rawValue, "directTouch")
        XCTAssertEqual(MobileTouchMode.trackpad.rawValue, "trackpad")
        XCTAssertEqual(MobileTouchMode.directTouch.displayName, "平板触控")
        XCTAssertEqual(MobileTouchMode.trackpad.displayName, "触控板")

        let engine = makeEngine(mode: .directTouch, hostW: 960, hostH: 540)
        let began = engine.handlePointersBegan([MobileTouchPointer(id: 1, x: 200, y: 200)], timestampSec: 1.0)
        let token = extractTimerToken(from: began)!
        _ = engine.handleLongPressTimerFired(token: token)
        _ = engine.handlePointersMoved([MobileTouchPointer(id: 1, x: 220, y: 200)], timestampSec: 1.45)
        XCTAssertTrue(engine.isLeftButtonDown)

        // Switching mode mid-drag releases left button exactly once
        let switchActions = engine.setTouchMode(.trackpad)
        XCTAssertTrue(switchActions.contains(.mouseButton(button: .left, pressed: false)))
        XCTAssertTrue(switchActions.contains(.visual(.hideDragIndicator)))
        XCTAssertFalse(engine.isLeftButtonDown)

        // Repeated cancelAllInteractions is idempotent (no duplicate release)
        let secondCancel = engine.cancelAllInteractions()
        XCTAssertFalse(secondCancel.contains(.mouseButton(button: .left, pressed: false)))

        // Stale timer token after cancellation is ignored
        let pending = engine.handlePointersBegan([MobileTouchPointer(id: 2, x: 300, y: 300)], timestampSec: 2.0)
        let staleToken = extractTimerToken(from: pending)!
        _ = engine.cancelAllInteractions()
        XCTAssertTrue(engine.handleLongPressTimerFired(token: staleToken).isEmpty)
    }

    // MARK: - Helpers

    private func makeEngine(
        mode: MobileTouchMode,
        hostW: Double,
        hostH: Double,
        streamW: Int = 1920,
        streamH: Int = 1080
    ) -> MobileTouchGestureEngine {
        let engine = MobileTouchGestureEngine(touchMode: mode, trackpadSensitivity: 1.25)
        _ = engine.updateGeometry(hostWidth: hostW, hostHeight: hostH, streamWidth: streamW, streamHeight: streamH)
        return engine
    }

    private func extractTimerToken(from actions: [MobileTouchAction]) -> UInt64? {
        for act in actions {
            if case .scheduleLongPressTimer(let token, _) = act {
                return token
            }
        }
        return nil
    }
}
