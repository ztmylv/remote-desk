import SwiftUI

@main
public struct RemoteDeskIOSApp: App {
    @UIApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var vm = MobileAppViewModel()
    @Environment(\.scenePhase) private var scenePhase

    public init() {}

    public var body: some Scene {
        WindowGroup {
            MainTabView()
                .environmentObject(vm)
                .onOpenURL { url in
                    vm.handleIncomingOpenURL(url)
                }
                .task {
                    await vm.handleInitialSceneReady()
                }
                .fullScreenCover(item: $vm.activeSessionLaunch) { launch in
                    RemoteSessionView(
                        launch: launch,
                        initialTouchMode: vm.defaultTouchMode,
                        trackpadSensitivity: vm.trackpadSensitivity,
                        initialHudVisible: vm.hudVisibleByDefault,
                        preferLandscape: vm.preferLandscapeSession,
                        autoMatchResolution: vm.settings.autoMatchResolution,
                        autoSyncClipboard: vm.settings.autoSyncClipboard,
                        replayBufferEnabled: vm.settings.replayBufferEnabled,
                        replayDurationSeconds: vm.settings.replayDurationSeconds,
                        replayMaxMemoryMb: vm.settings.replayMaxMemoryMb,
                        statusDisplayMode: vm.sessionStatusDisplayMode,
                        supportsDynamicIsland: vm.supportsDynamicIsland,
                        initialCapsuleDockState: vm.capsuleDockState,
                        onCapsuleDockStateChanged: { dockState in
                            vm.updateCapsuleDockState(dockState)
                        },
                        onStreamOptionsChanged: { updated in
                            vm.updateDefaultStreamOptions(updated)
                        },
                        onSessionPrefsChanged: { autoMatch, autoClip in
                            vm.updateSessionPreferences(autoMatch: autoMatch, autoClipboard: autoClip)
                        },
                        onReplayPrefsChanged: { enabled, durationSec, maxMemMb in
                            vm.updateReplayPreferences(
                                enabled: enabled,
                                durationSeconds: durationSec,
                                maxMemoryMb: maxMemMb
                            )
                        }
                    )
                }
        }
        .onChange(of: scenePhase) { phase in
            switch phase {
            case .active:
                if OrientationManager.shared.isSessionActive {
                    IOSAudioSessionConfigurator.configureLowLatencyPlayback()
                }
                vm.handleSceneDidBecomeActive()
            case .background:
                vm.handleSceneDidEnterBackground()
            case .inactive:
                break
            @unknown default:
                break
            }
        }
    }
}
