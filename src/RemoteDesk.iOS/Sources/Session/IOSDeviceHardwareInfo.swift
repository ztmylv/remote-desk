import UIKit
import RemoteDeskCore

/// Thin UIKit/Darwin bridge for hardware model detection, active window safe-area insets,
/// and live `UIWindowScene.interfaceOrientation`, delegating all policy decisions to `RemoteDeskCore`.
@MainActor
public enum IOSDeviceHardwareInfo {
    /// Returns the raw hardware machine identifier from `uname()` (e.g. `"iPhone16,1"`).
    public static let machineIdentifier: String = {
        var systemInfo = utsname()
        uname(&systemInfo)
        return withUnsafePointer(to: &systemInfo.machine) { ptr in
            ptr.withMemoryRebound(to: CChar.self, capacity: Int(_SYS_NAMELEN)) { cStr in
                String(cString: cStr)
            }
        }
    }()

    public static var isSimulator: Bool {
        #if targetEnvironment(simulator)
        return true
        #else
        return false
        #endif
    }

    public static var simulatorModelIdentifier: String? {
        #if targetEnvironment(simulator)
        return ProcessInfo.processInfo.environment["SIMULATOR_MODEL_IDENTIFIER"]
        #else
        return nil
        #endif
    }

    public static var isPhoneIdiom: Bool {
        UIDevice.current.userInterfaceIdiom == .phone
    }

    /// Reads the current active key window's safe-area insets (physical hardware cutout & home bar).
    public static func currentWindowSafeInsets() -> MobileSafeInsets {
        for scene in UIApplication.shared.connectedScenes {
            guard let windowScene = scene as? UIWindowScene else { continue }
            if let keyWindow = windowScene.windows.first(where: { $0.isKeyWindow }) ?? windowScene.windows.first {
                let insets = keyWindow.safeAreaInsets
                return MobileSafeInsets(
                    top: Double(insets.top),
                    bottom: Double(insets.bottom),
                    leading: Double(insets.left),
                    trailing: Double(insets.right)
                )
            }
        }
        return .zero
    }

    /// Reads the live interface orientation of the active `UIWindowScene`.
    public static func currentInterfaceOrientation() -> MobileInterfaceOrientation {
        for scene in UIApplication.shared.connectedScenes {
            guard let windowScene = scene as? UIWindowScene else { continue }
            switch windowScene.interfaceOrientation {
            case .portrait:
                return .portrait
            case .portraitUpsideDown:
                return .portraitUpsideDown
            case .landscapeLeft:
                return .landscapeLeft
            case .landscapeRight:
                return .landscapeRight
            case .unknown:
                return .unknown
            @unknown default:
                return .unknown
            }
        }
        return .unknown
    }

    /// Evaluates whether this iOS device has a physical Dynamic Island.
    public static func supportsDynamicIsland(safeInsets: MobileSafeInsets? = nil) -> Bool {
        let resolvedInsets = safeInsets ?? currentWindowSafeInsets()
        return MobileCapsuleLayoutPolicy.supportsDynamicIsland(
            machineIdentifier: machineIdentifier,
            isPhoneIdiom: isPhoneIdiom,
            safeInsets: resolvedInsets,
            isSimulator: isSimulator,
            simulatorModelIdentifier: simulatorModelIdentifier
        )
    }
}
