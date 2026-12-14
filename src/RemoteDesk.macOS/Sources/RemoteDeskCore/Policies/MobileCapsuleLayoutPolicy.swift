import Foundation

// MARK: - Session Status Display & Capsule Geometry Models

public enum MobileSessionStatusDisplayMode: String, CaseIterable, Identifiable, Sendable {
    case floatingCapsule = "floatingCapsule"
    case dynamicIsland = "dynamicIsland"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .floatingCapsule: return "悬浮胶囊"
        case .dynamicIsland: return "灵动岛"
        }
    }
}

public enum MobileCapsuleEdge: String, CaseIterable, Equatable, Sendable {
    case top = "top"
    case bottom = "bottom"
    case left = "left"
    case right = "right"

    public var isHorizontal: Bool {
        self == .top || self == .bottom
    }

    public var isVertical: Bool {
        self == .left || self == .right
    }
}

public enum MobileCapsuleVisualState: String, Equatable, Sendable {
    case awake
    case idle
}

public enum MobileInterfaceOrientation: String, Equatable, Sendable {
    case portrait
    case portraitUpsideDown
    /// Home / USB-C edge is on the left; hardware camera / Dynamic Island is on the RIGHT edge.
    case landscapeLeft
    /// Home / USB-C edge is on the right; hardware camera / Dynamic Island is on the LEFT edge.
    case landscapeRight
    case unknown
}

public struct MobileSafeInsets: Equatable, Sendable {
    public var top: Double
    public var bottom: Double
    public var leading: Double
    public var trailing: Double

    public static let zero = MobileSafeInsets(top: 0, bottom: 0, leading: 0, trailing: 0)

    public init(top: Double = 0, bottom: Double = 0, leading: Double = 0, trailing: Double = 0) {
        self.top = max(0, top.isFinite ? top : 0)
        self.bottom = max(0, bottom.isFinite ? bottom : 0)
        self.leading = max(0, leading.isFinite ? leading : 0)
        self.trailing = max(0, trailing.isFinite ? trailing : 0)
    }
}

public struct MobileSize: Equatable, Sendable {
    public var width: Double
    public var height: Double

    public static let zero = MobileSize(width: 0, height: 0)

    public init(width: Double, height: Double) {
        self.width = max(0, width.isFinite ? width : 0)
        self.height = max(0, height.isFinite ? height : 0)
    }
}

public struct MobileRect: Equatable, Sendable {
    public var x: Double
    public var y: Double
    public var width: Double
    public var height: Double

    public static let zero = MobileRect(x: 0, y: 0, width: 0, height: 0)

    public init(x: Double, y: Double, width: Double, height: Double) {
        self.x = x.isFinite ? x : 0
        self.y = y.isFinite ? y : 0
        self.width = max(0, width.isFinite ? width : 0)
        self.height = max(0, height.isFinite ? height : 0)
    }

    public var minX: Double { x }
    public var maxX: Double { x + width }
    public var midX: Double { x + width * 0.5 }
    public var minY: Double { y }
    public var maxY: Double { y + height }
    public var midY: Double { y + height * 0.5 }
    public var center: MobilePoint { MobilePoint(x: midX, y: midY) }
}

public struct MobileCapsuleDockState: Equatable, Sendable {
    public var edge: MobileCapsuleEdge
    /// Normalized position along the docked edge in [0, 1] (X fraction for top/bottom, Y fraction for left/right).
    public var alongEdgeFraction: Double

    public static let defaultState = MobileCapsuleDockState(edge: .top, alongEdgeFraction: 0.5)

    public init(edge: MobileCapsuleEdge = .top, alongEdgeFraction: Double = 0.5) {
        self.edge = edge
        self.alongEdgeFraction = Self.clampFraction(alongEdgeFraction)
    }

    public static func clampFraction(_ value: Double) -> Double {
        guard value.isFinite else { return 0.5 }
        return min(max(value, 0.0), 1.0)
    }
}

public enum MobileExpandedPanelLayoutKind: Equatable, Sendable {
    case horizontalBar
    case sideDrawer
}

public struct MobileExpandedPanelLayout: Equatable, Sendable {
    public let anchorEdge: MobileCapsuleEdge
    public let layoutKind: MobileExpandedPanelLayoutKind
    public let frame: MobileRect

    public init(anchorEdge: MobileCapsuleEdge, layoutKind: MobileExpandedPanelLayoutKind, frame: MobileRect) {
        self.anchorEdge = anchorEdge
        self.layoutKind = layoutKind
        self.frame = frame
    }
}

// MARK: - Floating Capsule & Dynamic Island Pure Layout Policy

/// Pure-Swift layout and capability policy for the iOS/mobile session floating capsule,
/// 4-edge context-aware control bar expansion, and in-app Dynamic Island status mode.
/// Intentionally UIKit-free so it builds and tests natively on macOS and iOS.
public enum MobileCapsuleLayoutPolicy {
    // Timing constants
    public static let idleTimeoutSeconds: Double = 3.0
    public static let dynamicIslandLongPressSeconds: Double = 0.25
    public static let dynamicIslandQuickPeekSeconds: Double = 2.5
    public static let dynamicIslandRingSettleSeconds: Double = 3.0

    // Edge-hugging margins (points)
    public static let awakeEdgeMargin: Double = 6.0
    public static let idleEdgeMargin: Double = 2.0
    public static let alongEdgeCornerPadding: Double = 22.0
    public static let minimumTouchTargetSize: Double = 44.0

    // Dynamic Island physical cutout geometry (points)
    public static let dynamicIslandPillLength: Double = 126.0
    public static let dynamicIslandPillThickness: Double = 37.0
    public static let dynamicIslandMinBezelInset: Double = 11.0
    public static let dynamicIslandMaxBezelInset: Double = 16.0
    public static let dynamicIslandSafeAreaThreshold: Double = 54.0
    public static let cutoutOverlapPadding: Double = 8.0
    public static let dynamicIslandHitInwardPadding: Double = 32.0
    public static let dynamicIslandHitLateralPadding: Double = 30.0
    public static let dynamicIslandPressDriftCancelThreshold: Double = 52.0

    // Known Dynamic Island hardware machine identifiers (`utsname.machine`)
    private static let explicitDynamicIslandIdentifiers: Set<String> = [
        // iPhone 14 Pro / 14 Pro Max
        "iPhone15,2", "iPhone15,3",
        // iPhone 15 / 15 Plus / 15 Pro / 15 Pro Max
        "iPhone15,4", "iPhone15,5", "iPhone16,1", "iPhone16,2",
        // iPhone 16 Pro / 16 Pro Max / 16 / 16 Plus (explicitly excludes iPhone 16e = iPhone17,5)
        "iPhone17,1", "iPhone17,2", "iPhone17,3", "iPhone17,4",
    ]

    /// Explicitly known non-Dynamic-Island models in generations that otherwise include Dynamic Island.
    private static let explicitNonDynamicIslandIdentifiers: Set<String> = [
        "iPhone17,5", // iPhone 16e (notch)
    ]

    // MARK: - Dynamic Island Hardware Detection

    /// Checks whether a hardware machine identifier (`utsname.machine`, e.g. `"iPhone16,1"`)
    /// corresponds to an iPhone with a physical Dynamic Island.
    public static func isDynamicIslandMachineIdentifier(_ identifier: String) -> Bool {
        let trimmed = identifier.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return false }
        if explicitNonDynamicIslandIdentifiers.contains(trimmed) {
            return false
        }
        if explicitDynamicIslandIdentifiers.contains(trimmed) {
            return true
        }
        // iPhone 17 / Air / Pro series (iPhone18,*) and newer generations
        guard trimmed.hasPrefix("iPhone") else { return false }
        let suffix = trimmed.dropFirst("iPhone".count)
        let parts = suffix.split(separator: ",", maxSplits: 1, omittingEmptySubsequences: false)
        guard let majorStr = parts.first, let major = Int(majorStr) else { return false }
        return major >= 18
    }

    /// Resolves whether the current device supports the in-app Dynamic Island status mode,
    /// combining hardware model identification and runtime safe-area cutout heuristics.
    public static func supportsDynamicIsland(
        machineIdentifier: String,
        isPhoneIdiom: Bool,
        safeInsets: MobileSafeInsets,
        isSimulator: Bool = false,
        simulatorModelIdentifier: String? = nil
    ) -> Bool {
        guard isPhoneIdiom else { return false }

        let trimmedMachine = machineIdentifier.trimmingCharacters(in: .whitespacesAndNewlines)
        let effectiveId: String
        if isSimulator, let simId = simulatorModelIdentifier?.trimmingCharacters(in: .whitespacesAndNewlines), !simId.isEmpty {
            effectiveId = simId
        } else {
            effectiveId = trimmedMachine
        }

        if explicitNonDynamicIslandIdentifiers.contains(effectiveId) {
            return false
        }
        if isDynamicIslandMachineIdentifier(effectiveId) {
            return true
        }

        // Runtime safe-area heuristic: Dynamic Island iPhones have >= 59pt top inset in portrait
        // (or >= 59pt leading/trailing in landscape), whereas notched iPhones have 44-50pt.
        return safeInsets.top >= dynamicIslandSafeAreaThreshold
            || safeInsets.leading >= dynamicIslandSafeAreaThreshold
            || safeInsets.trailing >= dynamicIslandSafeAreaThreshold
    }

    /// Resolves the effective display mode, automatically falling back to `.floatingCapsule`
    /// on devices without a physical Dynamic Island.
    public static func resolveEffectiveDisplayMode(
        preferred: MobileSessionStatusDisplayMode,
        supportsDynamicIsland: Bool
    ) -> MobileSessionStatusDisplayMode {
        if preferred == .dynamicIsland && supportsDynamicIsland {
            return .dynamicIsland
        }
        return .floatingCapsule
    }

    // MARK: - Dynamic Island Cutout Geometry

    /// Determines which physical screen edge hosts the top hardware cutout (Dynamic Island / notch)
    /// for the given interface orientation.
    public static func resolveCutoutEdge(
        orientation: MobileInterfaceOrientation,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> MobileCapsuleEdge? {
        let hasAnyCutoutInset = safeInsets.top >= 30.0
            || safeInsets.leading >= 30.0
            || safeInsets.trailing >= 30.0
            || safeInsets.bottom >= 40.0

        switch orientation {
        case .portrait:
            return safeInsets.top >= 30.0 ? .top : nil
        case .portraitUpsideDown:
            return safeInsets.bottom >= 40.0 ? .bottom : nil
        case .landscapeRight:
            return (safeInsets.leading >= 30.0 || safeInsets.trailing >= 30.0) ? .left : nil
        case .landscapeLeft:
            return (safeInsets.leading >= 30.0 || safeInsets.trailing >= 30.0) ? .right : nil
        case .unknown:
            guard hasAnyCutoutInset else { return nil }
            if screenSize.width > screenSize.height {
                if safeInsets.trailing > safeInsets.leading + 1.0 {
                    return .right
                }
                return .left
            }
            return safeInsets.top >= 30.0 ? .top : nil
        }
    }

    /// Determines which physical screen edge hosts the Dynamic Island pill in the given orientation.
    /// Always returns a valid edge when Dynamic Island mode is active.
    public static func resolveDynamicIslandEdge(
        orientation: MobileInterfaceOrientation,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> MobileCapsuleEdge {
        switch orientation {
        case .portrait:
            return .top
        case .portraitUpsideDown:
            return .bottom
        case .landscapeRight:
            return .left
        case .landscapeLeft:
            return .right
        case .unknown:
            if screenSize.width > screenSize.height {
                if safeInsets.trailing > safeInsets.leading + 1.0 {
                    return .right
                }
                return .left
            }
            return .top
        }
    }

    /// Computes the physical Dynamic Island pill rect in full-screen coordinates (origin at top-left bezel).
    public static func dynamicIslandPillRect(
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets,
        orientation: MobileInterfaceOrientation
    ) -> MobileRect {
        let edge = resolveDynamicIslandEdge(
            orientation: orientation,
            screenSize: screenSize,
            safeInsets: safeInsets
        )
        let w = max(1.0, screenSize.width)
        let h = max(1.0, screenSize.height)

        func bezelInset(for safeInset: Double) -> Double {
            guard safeInset >= dynamicIslandSafeAreaThreshold else {
                return dynamicIslandMinBezelInset
            }
            let centered = (safeInset - dynamicIslandPillThickness) * 0.5
            return min(max(centered, dynamicIslandMinBezelInset), dynamicIslandMaxBezelInset)
        }

        switch edge {
        case .top:
            let inset = bezelInset(for: safeInsets.top)
            return MobileRect(
                x: (w - dynamicIslandPillLength) * 0.5,
                y: inset,
                width: dynamicIslandPillLength,
                height: dynamicIslandPillThickness
            )
        case .bottom:
            let inset = bezelInset(for: safeInsets.bottom)
            return MobileRect(
                x: (w - dynamicIslandPillLength) * 0.5,
                y: max(0, h - inset - dynamicIslandPillThickness),
                width: dynamicIslandPillLength,
                height: dynamicIslandPillThickness
            )
        case .left:
            let inset = bezelInset(for: safeInsets.leading)
            return MobileRect(
                x: inset,
                y: (h - dynamicIslandPillLength) * 0.5,
                width: dynamicIslandPillThickness,
                height: dynamicIslandPillLength
            )
        case .right:
            let inset = bezelInset(for: safeInsets.trailing)
            return MobileRect(
                x: max(0, w - inset - dynamicIslandPillThickness),
                y: (h - dynamicIslandPillLength) * 0.5,
                width: dynamicIslandPillThickness,
                height: dynamicIslandPillLength
            )
        }
    }

    /// Computes an asymmetrically inward-expanded touch hit rect around the physical Dynamic Island
    /// cutout in full-screen coordinates. Because the black cutout glass has no capacitive sensor,
    /// touches register on the active screen pixels bordering the cutout; extending from the outer
    /// bezel through `+dynamicIslandHitInwardPadding` (32pt) into the active screen and
    /// `+dynamicIslandHitLateralPadding` (30pt) on each lateral side makes finger presses reliable.
    public static func dynamicIslandHitRect(
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets,
        orientation: MobileInterfaceOrientation
    ) -> MobileRect {
        let w = max(1.0, screenSize.width)
        let h = max(1.0, screenSize.height)
        let edge = resolveDynamicIslandEdge(
            orientation: orientation,
            screenSize: screenSize,
            safeInsets: safeInsets
        )
        let pillRect = dynamicIslandPillRect(
            screenSize: screenSize,
            safeInsets: safeInsets,
            orientation: orientation
        )

        let minX: Double
        let maxX: Double
        let minY: Double
        let maxY: Double

        switch edge {
        case .top:
            minX = max(0.0, pillRect.minX - dynamicIslandHitLateralPadding)
            maxX = min(w, pillRect.maxX + dynamicIslandHitLateralPadding)
            minY = 0.0
            maxY = min(h, pillRect.maxY + dynamicIslandHitInwardPadding)
        case .bottom:
            minX = max(0.0, pillRect.minX - dynamicIslandHitLateralPadding)
            maxX = min(w, pillRect.maxX + dynamicIslandHitLateralPadding)
            minY = max(0.0, pillRect.minY - dynamicIslandHitInwardPadding)
            maxY = h
        case .left:
            minX = 0.0
            maxX = min(w, pillRect.maxX + dynamicIslandHitInwardPadding)
            minY = max(0.0, pillRect.minY - dynamicIslandHitLateralPadding)
            maxY = min(h, pillRect.maxY + dynamicIslandHitLateralPadding)
        case .right:
            minX = max(0.0, pillRect.minX - dynamicIslandHitInwardPadding)
            maxX = w
            minY = max(0.0, pillRect.minY - dynamicIslandHitLateralPadding)
            maxY = min(h, pillRect.maxY + dynamicIslandHitLateralPadding)
        }

        return MobileRect(
            x: minX,
            y: minY,
            width: max(0.0, maxX - minX),
            height: max(0.0, maxY - minY)
        )
    }

    // MARK: - Floating Capsule Sizing & 4-Edge Snapping

    /// Returns the visual dimensions of the collapsed capsule for a given edge and awake/idle state.
    /// Horizontal on top/bottom edges; vertical on left/right edges.
    public static func capsuleVisualSize(
        edge: MobileCapsuleEdge,
        visualState: MobileCapsuleVisualState,
        hasRtt: Bool
    ) -> MobileSize {
        switch (edge.isVertical, visualState) {
        case (false, .awake):
            return hasRtt ? MobileSize(width: 74.0, height: 28.0) : MobileSize(width: 40.0, height: 28.0)
        case (true, .awake):
            return hasRtt ? MobileSize(width: 34.0, height: 62.0) : MobileSize(width: 28.0, height: 40.0)
        case (false, .idle):
            return MobileSize(width: 48.0, height: 14.0)
        case (true, .idle):
            return MobileSize(width: 14.0, height: 48.0)
        }
    }

    /// Snaps a dragged point (in full-screen coordinates) to the nearest of the 4 screen edges
    /// and returns the resulting persisted `MobileCapsuleDockState`.
    public static func snapToNearestEdge(
        point: MobilePoint,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets
    ) -> MobileCapsuleDockState {
        let w = max(1.0, screenSize.width)
        let h = max(1.0, screenSize.height)
        let clampedX = min(max(point.x.isFinite ? point.x : w * 0.5, 0.0), w)
        let clampedY = min(max(point.y.isFinite ? point.y : 0.0, 0.0), h)

        let distTop = clampedY
        let distBottom = max(0.0, h - clampedY)
        let distLeft = clampedX
        let distRight = max(0.0, w - clampedX)

        // Compare distances to all 4 edges (tie-break: top -> bottom -> left -> right)
        var bestEdge: MobileCapsuleEdge = .top
        var bestDist = distTop
        if distBottom < bestDist {
            bestDist = distBottom
            bestEdge = .bottom
        }
        if distLeft < bestDist {
            bestDist = distLeft
            bestEdge = .left
        }
        if distRight < bestDist {
            bestEdge = .right
        }

        let alongFraction: Double
        switch bestEdge {
        case .top, .bottom:
            alongFraction = computeAlongFraction(
                coordinate: clampedX,
                totalSpan: w,
                leadingMargin: max(safeInsets.leading, alongEdgeCornerPadding),
                trailingMargin: max(safeInsets.trailing, alongEdgeCornerPadding)
            )
        case .left, .right:
            alongFraction = computeAlongFraction(
                coordinate: clampedY,
                totalSpan: h,
                leadingMargin: max(safeInsets.top, alongEdgeCornerPadding),
                trailingMargin: max(safeInsets.bottom, alongEdgeCornerPadding)
            )
        }

        return MobileCapsuleDockState(edge: bestEdge, alongEdgeFraction: alongFraction)
    }

    /// Computes the true edge-hugging full-screen frame for the collapsed capsule,
    /// avoiding direct overlap with hardware cutouts (Dynamic Island / notch) and the bottom home indicator.
    public static func capsuleFrame(
        dockState: MobileCapsuleDockState,
        visualState: MobileCapsuleVisualState,
        hasRtt: Bool,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets,
        orientation: MobileInterfaceOrientation
    ) -> MobileRect {
        let w = max(1.0, screenSize.width)
        let h = max(1.0, screenSize.height)
        let size = capsuleVisualSize(edge: dockState.edge, visualState: visualState, hasRtt: hasRtt)
        let edgeMargin = (visualState == .idle) ? idleEdgeMargin : awakeEdgeMargin
        let cutoutEdge = resolveCutoutEdge(orientation: orientation, screenSize: screenSize, safeInsets: safeInsets)

        switch dockState.edge {
        case .top:
            let minX = max(safeInsets.leading, alongEdgeCornerPadding)
            let maxX = max(minX, w - max(safeInsets.trailing, alongEdgeCornerPadding) - size.width)
            let x = minX + (maxX - minX) * dockState.alongEdgeFraction
            let topBase = safeInsets.top > 0 ? safeInsets.top : 0.0
            let y = min(topBase + edgeMargin, max(0, h - size.height))
            return MobileRect(x: x, y: y, width: size.width, height: size.height)

        case .bottom:
            let minX = max(safeInsets.leading, alongEdgeCornerPadding)
            let maxX = max(minX, w - max(safeInsets.trailing, alongEdgeCornerPadding) - size.width)
            let x = minX + (maxX - minX) * dockState.alongEdgeFraction
            let bottomBase = safeInsets.bottom > 0 ? safeInsets.bottom : 0.0
            let y = max(0, h - bottomBase - edgeMargin - size.height)
            return MobileRect(x: x, y: y, width: size.width, height: size.height)

        case .left:
            let minY = max(safeInsets.top, alongEdgeCornerPadding)
            let maxY = max(minY, h - max(safeInsets.bottom, alongEdgeCornerPadding) - size.height)
            let y = minY + (maxY - minY) * dockState.alongEdgeFraction
            var leftBase = 0.0
            if cutoutEdge == .left, overlapsVerticalCutoutBand(y: y, height: size.height, screenHeight: h) {
                leftBase = safeInsets.leading
            }
            let x = min(leftBase + edgeMargin, max(0, w - size.width))
            return MobileRect(x: x, y: y, width: size.width, height: size.height)

        case .right:
            let minY = max(safeInsets.top, alongEdgeCornerPadding)
            let maxY = max(minY, h - max(safeInsets.bottom, alongEdgeCornerPadding) - size.height)
            let y = minY + (maxY - minY) * dockState.alongEdgeFraction
            var rightBase = 0.0
            if cutoutEdge == .right, overlapsVerticalCutoutBand(y: y, height: size.height, screenHeight: h) {
                rightBase = safeInsets.trailing
            }
            let x = max(0, w - rightBase - edgeMargin - size.width)
            return MobileRect(x: x, y: y, width: size.width, height: size.height)
        }
    }

    // MARK: - Context-Aware 4-Edge Expanded Control Bar Layout

    /// Computes the context-aware frame and layout kind for the expanded control bar:
    /// - `top`: downward horizontal 2-row panel anchored below top safe area
    /// - `bottom`: upward horizontal 2-row panel anchored above bottom safe area / home indicator
    /// - `left`: rightward compact 2-column side drawer vertically near the capsule Y coordinate
    /// - `right`: leftward compact 2-column side drawer vertically near the capsule Y coordinate
    public static func expandedPanelLayout(
        anchorEdge: MobileCapsuleEdge,
        alongEdgeFraction: Double,
        screenSize: MobileSize,
        safeInsets: MobileSafeInsets,
        orientation: MobileInterfaceOrientation,
        estimatedHorizontalBarHeight: Double = 148.0,
        estimatedSideDrawerHeight: Double = 324.0
    ) -> MobileExpandedPanelLayout {
        let w = max(1.0, screenSize.width)
        let h = max(1.0, screenSize.height)
        let fraction = MobileCapsuleDockState.clampFraction(alongEdgeFraction)
        let cutoutEdge = resolveCutoutEdge(orientation: orientation, screenSize: screenSize, safeInsets: safeInsets)

        switch anchorEdge {
        case .top:
            let sideMargin = max(max(safeInsets.leading, safeInsets.trailing), 12.0)
            let panelWidth = min(560.0, max(260.0, w - sideMargin * 2.0))
            let topY = max(safeInsets.top, 6.0) + 8.0
            let maxHeight = max(120.0, h - topY - max(safeInsets.bottom, 10.0) - 8.0)
            let panelHeight = min(estimatedHorizontalBarHeight, maxHeight)
            let x = max(sideMargin, (w - panelWidth) * 0.5)
            return MobileExpandedPanelLayout(
                anchorEdge: .top,
                layoutKind: .horizontalBar,
                frame: MobileRect(x: x, y: topY, width: panelWidth, height: panelHeight)
            )

        case .bottom:
            let sideMargin = max(max(safeInsets.leading, safeInsets.trailing), 12.0)
            let panelWidth = min(560.0, max(260.0, w - sideMargin * 2.0))
            let bottomMargin = max(safeInsets.bottom, 10.0) + 8.0
            let topBound = max(safeInsets.top, 6.0) + 8.0
            let maxHeight = max(120.0, h - topBound - bottomMargin)
            let panelHeight = min(estimatedHorizontalBarHeight, maxHeight)
            let x = max(sideMargin, (w - panelWidth) * 0.5)
            let y = max(topBound, h - bottomMargin - panelHeight)
            return MobileExpandedPanelLayout(
                anchorEdge: .bottom,
                layoutKind: .horizontalBar,
                frame: MobileRect(x: x, y: y, width: panelWidth, height: panelHeight)
            )

        case .left:
            let topBound = max(safeInsets.top, 10.0) + 6.0
            let bottomBound = max(topBound + 120.0, h - max(safeInsets.bottom, 10.0) - 6.0)
            let maxHeight = max(120.0, bottomBound - topBound)
            let drawerHeight = min(estimatedSideDrawerHeight, maxHeight)
            let leadingBase = (cutoutEdge == .left) ? safeInsets.leading : 0.0
            let x = max(leadingBase + 8.0, 10.0)
            let availableW = max(180.0, w - x - max(safeInsets.trailing, 12.0) - 12.0)
            let drawerWidth = min(244.0, min(availableW, max(204.0, w * 0.44)))
            let targetCenterY = topBound + (bottomBound - topBound) * fraction
            let y = min(max(targetCenterY - drawerHeight * 0.5, topBound), max(topBound, bottomBound - drawerHeight))
            return MobileExpandedPanelLayout(
                anchorEdge: .left,
                layoutKind: .sideDrawer,
                frame: MobileRect(x: x, y: y, width: drawerWidth, height: drawerHeight)
            )

        case .right:
            let topBound = max(safeInsets.top, 10.0) + 6.0
            let bottomBound = max(topBound + 120.0, h - max(safeInsets.bottom, 10.0) - 6.0)
            let maxHeight = max(120.0, bottomBound - topBound)
            let drawerHeight = min(estimatedSideDrawerHeight, maxHeight)
            let trailingBase = (cutoutEdge == .right) ? safeInsets.trailing : 0.0
            let rightInset = max(trailingBase + 8.0, 10.0)
            let availableW = max(180.0, w - rightInset - max(safeInsets.leading, 12.0) - 12.0)
            let drawerWidth = min(244.0, min(availableW, max(204.0, w * 0.44)))
            let x = max(max(safeInsets.leading, 12.0), w - rightInset - drawerWidth)
            let targetCenterY = topBound + (bottomBound - topBound) * fraction
            let y = min(max(targetCenterY - drawerHeight * 0.5, topBound), max(topBound, bottomBound - drawerHeight))
            return MobileExpandedPanelLayout(
                anchorEdge: .right,
                layoutKind: .sideDrawer,
                frame: MobileRect(x: x, y: y, width: drawerWidth, height: drawerHeight)
            )
        }
    }

    // MARK: - Private Helpers

    private static func computeAlongFraction(
        coordinate: Double,
        totalSpan: Double,
        leadingMargin: Double,
        trailingMargin: Double
    ) -> Double {
        let usableSpan = totalSpan - leadingMargin - trailingMargin
        guard usableSpan > 1.0 else { return 0.5 }
        let normalized = (coordinate - leadingMargin) / usableSpan
        return MobileCapsuleDockState.clampFraction(normalized)
    }

    private static func overlapsVerticalCutoutBand(y: Double, height: Double, screenHeight: Double) -> Bool {
        // Cutout sits centered vertically along the short edge in landscape (~126pt for Dynamic Island,
        // ~160pt for older notches); add padding so the capsule clears the physical cutout cleanly.
        let bandHalfHeight = max(dynamicIslandPillLength * 0.5, 80.0) + cutoutOverlapPadding
        let center = screenHeight * 0.5
        let cutoutMinY = center - bandHalfHeight
        let cutoutMaxY = center + bandHalfHeight
        let capsuleMinY = y
        let capsuleMaxY = y + height
        return capsuleMaxY > cutoutMinY && capsuleMinY < cutoutMaxY
    }
}
