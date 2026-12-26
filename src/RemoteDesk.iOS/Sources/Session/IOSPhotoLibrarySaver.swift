import Foundation
import Photos
import UIKit

public enum IOSPhotoSaveResult: Equatable, Sendable {
    case saved
    case permissionDenied
    case failed(String)
}

/// Saves lossless PNG screenshots and zero-reencode MP4 replays/recordings into the iOS Photos library
/// using `.addOnly` authorization and always cleans up temporary export files afterward.
public enum IOSPhotoLibrarySaver {
    public static func saveImageFile(at url: URL, deleteSourceAfter: Bool = true) async -> IOSPhotoSaveResult {
        defer {
            if deleteSourceAfter {
                try? FileManager.default.removeItem(at: url)
            }
        }
        guard FileManager.default.fileExists(atPath: url.path) else {
            return .failed("找不到待保存的截图文件。")
        }

        let authorized = await requestAddOnlyAuthorization()
        guard authorized else {
            return .permissionDenied
        }

        do {
            try await PHPhotoLibrary.shared().performChanges {
                _ = PHAssetChangeRequest.creationRequestForAssetFromImage(atFileURL: url)
            }
            return .saved
        } catch {
            return .failed("保存截图到系统相册失败：\(error.localizedDescription)")
        }
    }

    public static func saveVideoFile(at url: URL, deleteSourceAfter: Bool = true) async -> IOSPhotoSaveResult {
        defer {
            if deleteSourceAfter {
                try? FileManager.default.removeItem(at: url)
            }
        }
        guard FileManager.default.fileExists(atPath: url.path) else {
            return .failed("找不到待保存的视频文件。")
        }

        let authorized = await requestAddOnlyAuthorization()
        guard authorized else {
            return .permissionDenied
        }

        do {
            try await PHPhotoLibrary.shared().performChanges {
                _ = PHAssetChangeRequest.creationRequestForAssetFromVideo(atFileURL: url)
            }
            return .saved
        } catch {
            return .failed("保存视频到系统相册失败：\(error.localizedDescription)")
        }
    }

    public static func requestAddOnlyAuthorization() async -> Bool {
        let current = PHPhotoLibrary.authorizationStatus(for: .addOnly)
        switch current {
        case .authorized, .limited:
            return true
        case .notDetermined:
            let next = await PHPhotoLibrary.requestAuthorization(for: .addOnly)
            return next == .authorized || next == .limited
        case .denied, .restricted:
            return false
        @unknown default:
            return false
        }
    }

    @MainActor
    public static func openAppSettings() {
        guard let url = URL(string: UIApplication.openSettingsURLString) else { return }
        UIApplication.shared.open(url)
    }
}
