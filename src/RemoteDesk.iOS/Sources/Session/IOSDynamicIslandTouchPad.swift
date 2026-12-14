import SwiftUI
import UIKit
import RemoteDeskCore

/// Lightweight native UIKit touch pad positioned directly over the Dynamic Island hit zone.
///
/// Handling raw `UITouch` callbacks directly avoids SwiftUI `DragGesture(minimumDistance: 0)`
/// finger-down misses/delays near screen edges over `IOSMetalStreamView`. Touches inside this
/// view's exact `hitRect` frame are consumed exclusively here without passing through to the
/// Metal stream view underneath, while touches outside `hitRect` pass straight through.
public final class IOSDynamicIslandTouchPadUIView: UIView {
    public var driftCancelThreshold: Double = MobileCapsuleLayoutPolicy.dynamicIslandPressDriftCancelThreshold
    public var onPressBegan: (() -> Void)?
    public var onPressEnded: (() -> Void)?
    public var onPressCancelled: (() -> Void)?

    private weak var activeTouch: UITouch?
    private var initialWindowPoint: CGPoint?
    private var cancelledByDrift: Bool = false

    public override init(frame: CGRect) {
        super.init(frame: frame)
        configure()
    }

    @available(*, unavailable)
    public required init?(coder: NSCoder) {
        fatalError("init(coder:) not supported")
    }

    private func configure() {
        isUserInteractionEnabled = true
        isMultipleTouchEnabled = false
        isExclusiveTouch = true
        backgroundColor = .clear
    }

    public override func willMove(toWindow newWindow: UIWindow?) {
        super.willMove(toWindow: newWindow)
        if newWindow == nil, activeTouch != nil {
            let wasCancelled = cancelledByDrift
            clearTrackingState()
            if !wasCancelled {
                onPressCancelled?()
            }
        }
    }

    public override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let existing = activeTouch,
           existing.window == nil || existing.phase == .ended || existing.phase == .cancelled {
            clearTrackingState()
        }
        guard activeTouch == nil, let touch = touches.first else { return }

        activeTouch = touch
        initialWindowPoint = touch.location(in: window)
        cancelledByDrift = false
        onPressBegan?()
    }

    public override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let active = activeTouch,
              touches.contains(active),
              !cancelledByDrift,
              let start = initialWindowPoint else {
            return
        }

        let current = active.location(in: window)
        let drift = hypot(current.x - start.x, current.y - start.y)
        if Double(drift) > driftCancelThreshold {
            cancelledByDrift = true
            onPressCancelled?()
        }
    }

    public override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let active = activeTouch, touches.contains(active) else { return }
        let wasCancelled = cancelledByDrift
        clearTrackingState()
        if !wasCancelled {
            onPressEnded?()
        }
    }

    public override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let active = activeTouch, touches.contains(active) else { return }
        let wasCancelled = cancelledByDrift
        clearTrackingState()
        if !wasCancelled {
            onPressCancelled?()
        }
    }

    private func clearTrackingState() {
        activeTouch = nil
        initialWindowPoint = nil
        cancelledByDrift = false
    }
}

/// SwiftUI bridge for `IOSDynamicIslandTouchPadUIView`.
public struct IOSDynamicIslandTouchPad: UIViewRepresentable {
    public let driftCancelThreshold: Double
    public let onPressBegan: () -> Void
    public let onPressEnded: () -> Void
    public let onPressCancelled: () -> Void

    public init(
        driftCancelThreshold: Double = MobileCapsuleLayoutPolicy.dynamicIslandPressDriftCancelThreshold,
        onPressBegan: @escaping () -> Void,
        onPressEnded: @escaping () -> Void,
        onPressCancelled: @escaping () -> Void
    ) {
        self.driftCancelThreshold = driftCancelThreshold
        self.onPressBegan = onPressBegan
        self.onPressEnded = onPressEnded
        self.onPressCancelled = onPressCancelled
    }

    public func makeUIView(context: Context) -> IOSDynamicIslandTouchPadUIView {
        let view = IOSDynamicIslandTouchPadUIView(frame: .zero)
        view.driftCancelThreshold = driftCancelThreshold
        view.onPressBegan = onPressBegan
        view.onPressEnded = onPressEnded
        view.onPressCancelled = onPressCancelled
        return view
    }

    public func updateUIView(_ uiView: IOSDynamicIslandTouchPadUIView, context: Context) {
        uiView.driftCancelThreshold = driftCancelThreshold
        uiView.onPressBegan = onPressBegan
        uiView.onPressEnded = onPressEnded
        uiView.onPressCancelled = onPressCancelled
    }
}
