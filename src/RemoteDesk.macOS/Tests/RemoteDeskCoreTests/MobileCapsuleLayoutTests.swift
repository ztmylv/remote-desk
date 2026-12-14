import XCTest
@testable import RemoteDeskCore

final class MobileCapsuleLayoutTests: XCTestCase {
    // MARK: - 1. 4-Edge Snapping & Along-Edge Normalization

    func testSnapToNearestOfFourEdges() {
        let screen = MobileSize(width: 393, height: 852)
        let insets = MobileSafeInsets(top: 59, bottom: 34, leading: 0, trailing: 0)

        let topSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            point: MobilePoint(x: 196.5, y: 40),
            screenSize: screen,
            safeInsets: insets
        )
        XCTAssertEqual(topSnap.edge, .top)
        XCTAssertEqual(topSnap.alongEdgeFraction, 0.5, accuracy: 0.02)

        let bottomSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            point: MobilePoint(x: 280, y: 815),
            screenSize: screen,
            safeInsets: insets
        )
        XCTAssertEqual(bottomSnap.edge, .bottom)
        XCTAssertGreaterThan(bottomSnap.alongEdgeFraction, 0.65)

        let leftSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            point: MobilePoint(x: 30, y: 426),
            screenSize: screen,
            safeInsets: insets
        )
        XCTAssertEqual(leftSnap.edge, .left)
        XCTAssertEqual(leftSnap.alongEdgeFraction, 0.49, accuracy: 0.05)

        let rightSnap = MobileCapsuleLayoutPolicy.snapToNearestEdge(
            point: MobilePoint(x: 375, y: 300),
            screenSize: screen,
            safeInsets: insets
        )
        XCTAssertEqual(rightSnap.edge, .right)
        XCTAssertLessThan(rightSnap.alongEdgeFraction, 0.40)
    }

    func testDockStateClampsOutOfRangeAndNonFiniteFractions() {
        XCTAssertEqual(MobileCapsuleDockState(edge: .left, alongEdgeFraction: -0.5).alongEdgeFraction, 0.0)
        XCTAssertEqual(MobileCapsuleDockState(edge: .right, alongEdgeFraction: 2.3).alongEdgeFraction, 1.0)
        XCTAssertEqual(MobileCapsuleDockState(edge: .top, alongEdgeFraction: .nan).alongEdgeFraction, 0.5)
        XCTAssertEqual(MobileCapsuleDockState(edge: .bottom, alongEdgeFraction: .infinity).alongEdgeFraction, 0.5)
    }

    // MARK: - 2. Adaptive Capsule Dimensions (Horizontal vs Vertical, Awake vs Idle)

    func testCapsuleVisualSizeAdaptsToEdgeAndVisualState() {
        let topAwakeRtt = MobileCapsuleLayoutPolicy.capsuleVisualSize(edge: .top, visualState: .awake, hasRtt: true)
        let bottomAwakeNoRtt = MobileCapsuleLayoutPolicy.capsuleVisualSize(edge: .bottom, visualState: .awake, hasRtt: false)
        let leftAwakeRtt = MobileCapsuleLayoutPolicy.capsuleVisualSize(edge: .left, visualState: .awake, hasRtt: true)
        let rightAwakeNoRtt = MobileCapsuleLayoutPolicy.capsuleVisualSize(edge: .right, visualState: .awake, hasRtt: false)

        XCTAssertGreaterThan(topAwakeRtt.width, topAwakeRtt.height)
        XCTAssertGreaterThan(bottomAwakeNoRtt.width, bottomAwakeNoRtt.height)
        XCTAssertGreaterThan(leftAwakeRtt.height, leftAwakeRtt.width)
        XCTAssertGreaterThan(rightAwakeNoRtt.height, rightAwakeNoRtt.width)

        let topIdle = MobileCapsuleLayoutPolicy.capsuleVisualSize(edge: .top, visualState: .idle, hasRtt: true)
        let leftIdle = MobileCapsuleLayoutPolicy.capsuleVisualSize(edge: .left, visualState: .idle, hasRtt: true)

        XCTAssertGreaterThan(topIdle.width, topIdle.height)
        XCTAssertLessThanOrEqual(topIdle.height, 16.0)
        XCTAssertGreaterThan(leftIdle.height, leftIdle.width)
        XCTAssertLessThanOrEqual(leftIdle.width, 16.0)
    }

    // MARK: - 3. True Edge-Hugging & Cutout / Home-Indicator Avoidance

    func testTrueEdgeHuggingInPortraitDynamicIslandPhone() {
        let screen = MobileSize(width: 393, height: 852)
        let insets = MobileSafeInsets(top: 59, bottom: 34, leading: 0, trailing: 0)

        // Left edge hugs physical screen edge tightly (NOT pushed 86pt inward!)
        let leftAwake = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .left, alongEdgeFraction: 0.5),
            visualState: .awake,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .portrait
        )
        XCTAssertEqual(leftAwake.minX, MobileCapsuleLayoutPolicy.awakeEdgeMargin, accuracy: 0.1)

        let leftIdle = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .left, alongEdgeFraction: 0.5),
            visualState: .idle,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .portrait
        )
        XCTAssertEqual(leftIdle.minX, MobileCapsuleLayoutPolicy.idleEdgeMargin, accuracy: 0.1)

        // Right edge hugs physical screen edge tightly
        let rightIdle = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .right, alongEdgeFraction: 0.5),
            visualState: .idle,
            hasRtt: false,
            screenSize: screen,
            safeInsets: insets,
            orientation: .portrait
        )
        XCTAssertEqual(screen.width - rightIdle.maxX, MobileCapsuleLayoutPolicy.idleEdgeMargin, accuracy: 0.1)

        // Top edge clears top Dynamic Island safe area
        let topAwake = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .top, alongEdgeFraction: 0.5),
            visualState: .awake,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .portrait
        )
        XCTAssertGreaterThanOrEqual(topAwake.minY, insets.top)

        // Bottom edge clears bottom home indicator
        let bottomAwake = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .bottom, alongEdgeFraction: 0.5),
            visualState: .awake,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .portrait
        )
        XCTAssertLessThanOrEqual(bottomAwake.maxY, screen.height - insets.bottom)
    }

    func testLandscapeEdgeHuggingClearsCutoutOnlyOnCutoutSideBand() {
        let screen = MobileSize(width: 852, height: 393)
        let insets = MobileSafeInsets(top: 0, bottom: 21, leading: 59, trailing: 59)

        // LandscapeRight -> Dynamic Island is on LEFT edge
        // Right edge has NO physical cutout -> hugs physical bezel tightly!
        let rightIdle = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .right, alongEdgeFraction: 0.5),
            visualState: .idle,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(screen.width - rightIdle.maxX, MobileCapsuleLayoutPolicy.idleEdgeMargin, accuracy: 0.1)

        // Top edge in landscape has 0 top safe inset -> hugs physical top bezel!
        let topIdle = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .top, alongEdgeFraction: 0.5),
            visualState: .idle,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(topIdle.minY, MobileCapsuleLayoutPolicy.idleEdgeMargin, accuracy: 0.1)

        // Left edge centered (overlapping vertical Dynamic Island band) -> clears cutout!
        let leftMiddle = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .left, alongEdgeFraction: 0.5),
            visualState: .awake,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertGreaterThanOrEqual(leftMiddle.minX, insets.leading)

        // Left edge docked near upper corner (outside cutout band) -> hugs physical left bezel!
        let leftTopCorner = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .left, alongEdgeFraction: 0.0),
            visualState: .idle,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(leftTopCorner.minX, MobileCapsuleLayoutPolicy.idleEdgeMargin, accuracy: 0.1)

        // LandscapeLeft -> Dynamic Island is on RIGHT edge -> right middle clears cutout, left hugs edge
        let rightMiddleLandscapeLeft = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .right, alongEdgeFraction: 0.5),
            visualState: .awake,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeLeft
        )
        XCTAssertLessThanOrEqual(rightMiddleLandscapeLeft.maxX, screen.width - insets.trailing)

        let leftMiddleLandscapeLeft = MobileCapsuleLayoutPolicy.capsuleFrame(
            dockState: MobileCapsuleDockState(edge: .left, alongEdgeFraction: 0.5),
            visualState: .idle,
            hasRtt: true,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeLeft
        )
        XCTAssertEqual(leftMiddleLandscapeLeft.minX, MobileCapsuleLayoutPolicy.idleEdgeMargin, accuracy: 0.1)
    }

    // MARK: - 4. Context-Aware Expanded Control Bar Layout

    func testExpandedPanelLayoutForAllFourEdges() {
        let screen = MobileSize(width: 852, height: 393)
        let insets = MobileSafeInsets(top: 0, bottom: 21, leading: 59, trailing: 59)

        let topLayout = MobileCapsuleLayoutPolicy.expandedPanelLayout(
            anchorEdge: .top,
            alongEdgeFraction: 0.5,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(topLayout.layoutKind, .horizontalBar)
        XCTAssertEqual(topLayout.anchorEdge, .top)
        XCTAssertLessThan(topLayout.frame.minY, 30)

        let bottomLayout = MobileCapsuleLayoutPolicy.expandedPanelLayout(
            anchorEdge: .bottom,
            alongEdgeFraction: 0.5,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(bottomLayout.layoutKind, .horizontalBar)
        XCTAssertEqual(bottomLayout.anchorEdge, .bottom)
        XCTAssertLessThanOrEqual(bottomLayout.frame.maxY, screen.height - insets.bottom)

        let leftLayout = MobileCapsuleLayoutPolicy.expandedPanelLayout(
            anchorEdge: .left,
            alongEdgeFraction: 0.5,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(leftLayout.layoutKind, .sideDrawer)
        XCTAssertEqual(leftLayout.anchorEdge, .left)
        // Clears Dynamic Island on left edge in landscapeRight
        XCTAssertGreaterThanOrEqual(leftLayout.frame.minX, insets.leading)
        XCTAssertGreaterThanOrEqual(leftLayout.frame.minY, 10)
        XCTAssertLessThanOrEqual(leftLayout.frame.maxY, screen.height - insets.bottom)

        let rightLayout = MobileCapsuleLayoutPolicy.expandedPanelLayout(
            anchorEdge: .right,
            alongEdgeFraction: 0.85,
            screenSize: screen,
            safeInsets: insets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(rightLayout.layoutKind, .sideDrawer)
        XCTAssertEqual(rightLayout.anchorEdge, .right)
        // Right edge has no cutout in landscapeRight -> docks cleanly near right bezel
        XCTAssertGreaterThan(rightLayout.frame.maxX, screen.width - 24)
        XCTAssertLessThanOrEqual(rightLayout.frame.maxY, screen.height - insets.bottom)
    }

    // MARK: - 5. Dynamic Island Hardware Detection & Fallback

    func testDynamicIslandMachineIdentifierDetection() {
        // Supported Dynamic Island models
        for id in [
            "iPhone15,2", "iPhone15,3", // 14 Pro / Pro Max
            "iPhone15,4", "iPhone15,5", // 15 / 15 Plus
            "iPhone16,1", "iPhone16,2", // 15 Pro / Pro Max
            "iPhone17,1", "iPhone17,2", "iPhone17,3", "iPhone17,4", // 16 series
            "iPhone18,1", "iPhone18,2", "iPhone18,3", "iPhone18,4", // 17 / Air / Pro series
            "iPhone19,1", // Future generation
        ] {
            XCTAssertTrue(
                MobileCapsuleLayoutPolicy.isDynamicIslandMachineIdentifier(id),
                "Expected \(id) to support Dynamic Island"
            )
        }

        // Unsupported models (older notched iPhones, iPhone 16e, SE, iPad, Mac)
        for id in [
            "iPhone14,2", "iPhone14,5", "iPhone14,6", "iPhone14,7", "iPhone14,8",
            "iPhone13,1", "iPhone12,1",
            "iPhone17,5", // iPhone 16e explicitly excluded
            "iPad14,3", "iPad16,6",
            "x86_64", "arm64", "",
        ] {
            XCTAssertFalse(
                MobileCapsuleLayoutPolicy.isDynamicIslandMachineIdentifier(id),
                "Expected \(id) NOT to match Dynamic Island hardware ID"
            )
        }
    }

    func testSupportsDynamicIslandCombinesIdiomModelAndSafeAreaHeuristic() {
        // iPad always false even if insets are large
        XCTAssertFalse(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "iPad14,3",
            isPhoneIdiom: false,
            safeInsets: MobileSafeInsets(top: 64, bottom: 20)
        ))

        // iPhone 16e explicitly excluded even if safe area were high
        XCTAssertFalse(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "iPhone17,5",
            isPhoneIdiom: true,
            safeInsets: MobileSafeInsets(top: 59, bottom: 34)
        ))

        // Notched iPhone 14 (top = 47pt) -> false
        XCTAssertFalse(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "iPhone14,7",
            isPhoneIdiom: true,
            safeInsets: MobileSafeInsets(top: 47, bottom: 34)
        ))

        // Unknown future phone identifier with >= 54pt safe area -> true via heuristic
        XCTAssertTrue(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "UnknownPhone",
            isPhoneIdiom: true,
            safeInsets: MobileSafeInsets(top: 59, bottom: 34)
        ))

        // Landscape heuristic (>= 54pt leading/trailing)
        XCTAssertTrue(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "UnknownPhone",
            isPhoneIdiom: true,
            safeInsets: MobileSafeInsets(top: 0, bottom: 21, leading: 59, trailing: 59)
        ))

        // Simulator reads simulatorModelIdentifier
        XCTAssertTrue(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "arm64",
            isPhoneIdiom: true,
            safeInsets: .zero,
            isSimulator: true,
            simulatorModelIdentifier: "iPhone16,1"
        ))
        XCTAssertFalse(MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: "arm64",
            isPhoneIdiom: true,
            safeInsets: MobileSafeInsets(top: 47, bottom: 34),
            isSimulator: true,
            simulatorModelIdentifier: "iPhone17,5"
        ))

        // Effective mode fallback
        XCTAssertEqual(
            MobileCapsuleLayoutPolicy.resolveEffectiveDisplayMode(preferred: .dynamicIsland, supportsDynamicIsland: false),
            .floatingCapsule
        )
        XCTAssertEqual(
            MobileCapsuleLayoutPolicy.resolveEffectiveDisplayMode(preferred: .dynamicIsland, supportsDynamicIsland: true),
            .dynamicIsland
        )
        XCTAssertEqual(
            MobileCapsuleLayoutPolicy.resolveEffectiveDisplayMode(preferred: .floatingCapsule, supportsDynamicIsland: true),
            .floatingCapsule
        )
    }

    // MARK: - 6. Dynamic Island Cutout Pill Frame Geometry

    func testDynamicIslandPillRectPortraitAndLandscape() {
        // Portrait iPhone 15 Pro (393x852, top=59)
        let portraitPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: MobileSize(width: 393, height: 852),
            safeInsets: MobileSafeInsets(top: 59, bottom: 34),
            orientation: .portrait
        )
        XCTAssertEqual(portraitPill.width, 126.0, accuracy: 0.1)
        XCTAssertEqual(portraitPill.height, 37.0, accuracy: 0.1)
        XCTAssertEqual(portraitPill.midX, 393.0 * 0.5, accuracy: 0.1)
        XCTAssertEqual(portraitPill.minY, 11.0, accuracy: 0.1)

        // Portrait iPhone 16 Pro (402x874, top=62) -> slightly deeper bezel inset (~12.5pt)
        let portrait16ProPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: MobileSize(width: 402, height: 874),
            safeInsets: MobileSafeInsets(top: 62, bottom: 34),
            orientation: .portrait
        )
        XCTAssertEqual(portrait16ProPill.minY, 12.5, accuracy: 0.1)

        // LandscapeRight (852x393, island on LEFT edge)
        let landRightPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: MobileSize(width: 852, height: 393),
            safeInsets: MobileSafeInsets(top: 0, bottom: 21, leading: 59, trailing: 59),
            orientation: .landscapeRight
        )
        XCTAssertEqual(landRightPill.width, 37.0, accuracy: 0.1)
        XCTAssertEqual(landRightPill.height, 126.0, accuracy: 0.1)
        XCTAssertEqual(landRightPill.minX, 11.0, accuracy: 0.1)
        XCTAssertEqual(landRightPill.midY, 393.0 * 0.5, accuracy: 0.1)

        // LandscapeLeft (852x393, island on RIGHT edge)
        let landLeftPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: MobileSize(width: 852, height: 393),
            safeInsets: MobileSafeInsets(top: 0, bottom: 21, leading: 59, trailing: 59),
            orientation: .landscapeLeft
        )
        XCTAssertEqual(landLeftPill.width, 37.0, accuracy: 0.1)
        XCTAssertEqual(landLeftPill.height, 126.0, accuracy: 0.1)
        XCTAssertEqual(landLeftPill.maxX, 852.0 - 11.0, accuracy: 0.1)
        XCTAssertEqual(landLeftPill.midY, 393.0 * 0.5, accuracy: 0.1)
    }

    // MARK: - 7. Dynamic Island Asymmetrically Expanded Hit Rect & Long-Press Timing

    func testDynamicIslandLongPressThresholdAndDriftTolerance() {
        XCTAssertEqual(MobileCapsuleLayoutPolicy.dynamicIslandLongPressSeconds, 0.25, accuracy: 0.001)
        XCTAssertEqual(MobileCapsuleLayoutPolicy.dynamicIslandHitInwardPadding, 32.0, accuracy: 0.001)
        XCTAssertEqual(MobileCapsuleLayoutPolicy.dynamicIslandHitLateralPadding, 30.0, accuracy: 0.001)
        XCTAssertEqual(MobileCapsuleLayoutPolicy.dynamicIslandPressDriftCancelThreshold, 52.0, accuracy: 0.001)
    }

    func testDynamicIslandHitRectExpandsInwardFromCutoutAcrossOrientations() {
        // Portrait iPhone 15 Pro (393x852, top=59) -> top bezel y=0 down to pill.maxY + 32, width = pill + 60
        let portraitScreen = MobileSize(width: 393, height: 852)
        let portraitInsets = MobileSafeInsets(top: 59, bottom: 34)
        let portraitPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: portraitScreen,
            safeInsets: portraitInsets,
            orientation: .portrait
        )
        let portraitHit = MobileCapsuleLayoutPolicy.dynamicIslandHitRect(
            screenSize: portraitScreen,
            safeInsets: portraitInsets,
            orientation: .portrait
        )
        XCTAssertEqual(portraitHit.minY, 0.0, accuracy: 0.1)
        XCTAssertEqual(portraitHit.maxY, portraitPill.maxY + 32.0, accuracy: 0.1)
        XCTAssertEqual(portraitHit.width, portraitPill.width + 60.0, accuracy: 0.1)
        XCTAssertEqual(portraitHit.midX, portraitScreen.width * 0.5, accuracy: 0.1)
        XCTAssertGreaterThan(portraitHit.maxY, portraitInsets.top)

        // LandscapeRight (852x393, island on LEFT edge) -> left bezel x=0 rightward to pill.maxX + 32, height = pill + 60
        let landScreen = MobileSize(width: 852, height: 393)
        let landInsets = MobileSafeInsets(top: 0, bottom: 21, leading: 59, trailing: 59)
        let landRightPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: landScreen,
            safeInsets: landInsets,
            orientation: .landscapeRight
        )
        let landRightHit = MobileCapsuleLayoutPolicy.dynamicIslandHitRect(
            screenSize: landScreen,
            safeInsets: landInsets,
            orientation: .landscapeRight
        )
        XCTAssertEqual(landRightHit.minX, 0.0, accuracy: 0.1)
        XCTAssertEqual(landRightHit.maxX, landRightPill.maxX + 32.0, accuracy: 0.1)
        XCTAssertEqual(landRightHit.height, landRightPill.height + 60.0, accuracy: 0.1)
        XCTAssertEqual(landRightHit.midY, landScreen.height * 0.5, accuracy: 0.1)
        XCTAssertGreaterThan(landRightHit.maxX, landInsets.leading)

        // LandscapeLeft (852x393, island on RIGHT edge) -> pill.minX - 32 rightward to screen.width, height = pill + 60
        let landLeftPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: landScreen,
            safeInsets: landInsets,
            orientation: .landscapeLeft
        )
        let landLeftHit = MobileCapsuleLayoutPolicy.dynamicIslandHitRect(
            screenSize: landScreen,
            safeInsets: landInsets,
            orientation: .landscapeLeft
        )
        XCTAssertEqual(landLeftHit.minX, landLeftPill.minX - 32.0, accuracy: 0.1)
        XCTAssertEqual(landLeftHit.maxX, landScreen.width, accuracy: 0.1)
        XCTAssertEqual(landLeftHit.height, landLeftPill.height + 60.0, accuracy: 0.1)
        XCTAssertEqual(landLeftHit.midY, landScreen.height * 0.5, accuracy: 0.1)
        XCTAssertLessThan(landLeftHit.minX, landScreen.width - landInsets.trailing)

        // PortraitUpsideDown (island on BOTTOM edge) -> pill.minY - 32 downward to screen.height, width = pill + 60
        let upsideDownInsets = MobileSafeInsets(top: 34, bottom: 59)
        let upsideDownPill = MobileCapsuleLayoutPolicy.dynamicIslandPillRect(
            screenSize: portraitScreen,
            safeInsets: upsideDownInsets,
            orientation: .portraitUpsideDown
        )
        let upsideDownHit = MobileCapsuleLayoutPolicy.dynamicIslandHitRect(
            screenSize: portraitScreen,
            safeInsets: upsideDownInsets,
            orientation: .portraitUpsideDown
        )
        XCTAssertEqual(upsideDownHit.minY, upsideDownPill.minY - 32.0, accuracy: 0.1)
        XCTAssertEqual(upsideDownHit.maxY, portraitScreen.height, accuracy: 0.1)
        XCTAssertEqual(upsideDownHit.width, upsideDownPill.width + 60.0, accuracy: 0.1)

        // Clamping on compact bounds never exceeds screen dimensions
        let tinyScreen = MobileSize(width: 140, height: 60)
        let clampedHit = MobileCapsuleLayoutPolicy.dynamicIslandHitRect(
            screenSize: tinyScreen,
            safeInsets: .zero,
            orientation: .portrait
        )
        XCTAssertGreaterThanOrEqual(clampedHit.minX, 0.0)
        XCTAssertGreaterThanOrEqual(clampedHit.minY, 0.0)
        XCTAssertLessThanOrEqual(clampedHit.maxX, tinyScreen.width)
        XCTAssertLessThanOrEqual(clampedHit.maxY, tinyScreen.height)
    }
}
