import Foundation
import Darwin
#if canImport(CoreVideo)
import CoreVideo
#endif

public struct VideoFrameInfo: Equatable, Sendable {
    public var width: Int32
    public var height: Int32
    public var stride: Int32
    public var frameIndex: UInt64

    public init(width: Int32 = 0, height: Int32 = 0, stride: Int32 = 0, frameIndex: UInt64 = 0) {
        self.width = width
        self.height = height
        self.stride = stride
        self.frameIndex = frameIndex
    }
}

public enum RecorderEventType: Int32, Equatable, Sendable {
    case replaySaved = 1
    case recordingStopped = 2
    case screenshotSaved = 3
    case error = 4
}

public enum RecorderErrorCode: Int32, Equatable, Sendable {
    case ok = 0
    case invalidArg = -1
    case notStreaming = -2
    case noKeyframe = -3
    case alreadyRecording = -4
    case notRecording = -5
    case noFrame = -6
    case io = -7
    case codec = -8
    case busy = -9

    public var localizedDescription: String {
        switch self {
        case .ok: return "操作成功"
        case .invalidArg: return "录制/截图参数或保存路径无效"
        case .notStreaming: return "当前尚未建立活跃串流连接"
        case .noKeyframe: return "回放缓冲区尚未积累关键帧，请稍候片刻再试"
        case .alreadyRecording: return "当前已处于录制中"
        case .notRecording: return "当前未处于录制状态"
        case .noFrame: return "尚未收到可截图的视频帧"
        case .io: return "媒体文件写入失败，请检查磁盘空间与权限"
        case .codec: return "音视频封装或 AAC 转码失败"
        case .busy: return "正在导出其他媒体文件，请稍候"
        }
    }
}

public struct RecorderEvent: Equatable, Sendable {
    public var eventType: RecorderEventType
    public var errorCode: Int32
    public var outputPath: String
    public var message: String
    public var durationMs: UInt64
    public var fileSizeBytes: UInt64

    public var isSuccess: Bool {
        errorCode == RecorderErrorCode.ok.rawValue && eventType != .error
    }

    public init(
        eventType: RecorderEventType,
        errorCode: Int32 = 0,
        outputPath: String = "",
        message: String = "",
        durationMs: UInt64 = 0,
        fileSizeBytes: UInt64 = 0
    ) {
        self.eventType = eventType
        self.errorCode = errorCode
        self.outputPath = outputPath
        self.message = message
        self.durationMs = durationMs
        self.fileSizeBytes = fileSizeBytes
    }
}

public struct RecorderStatus: Equatable, Sendable {
    public var replayEnabled: Bool
    public var replayDurationSec: Int
    public var replayMaxMemoryMb: Int
    public var isRecording: Bool
    public var isExporting: Bool
    public var replayBufferedMs: UInt64
    public var replayMemoryBytes: UInt64
    public var recordingDurationMs: UInt64
    public var recordingBytes: UInt64

    public init(
        replayEnabled: Bool = false,
        replayDurationSec: Int = 60,
        replayMaxMemoryMb: Int = 384,
        isRecording: Bool = false,
        isExporting: Bool = false,
        replayBufferedMs: UInt64 = 0,
        replayMemoryBytes: UInt64 = 0,
        recordingDurationMs: UInt64 = 0,
        recordingBytes: UInt64 = 0
    ) {
        self.replayEnabled = replayEnabled
        self.replayDurationSec = replayDurationSec
        self.replayMaxMemoryMb = replayMaxMemoryMb
        self.isRecording = isRecording
        self.isExporting = isExporting
        self.replayBufferedMs = replayBufferedMs
        self.replayMemoryBytes = replayMemoryBytes
        self.recordingDurationMs = recordingDurationMs
        self.recordingBytes = recordingBytes
    }
}

public enum StreamCoreError: Error, LocalizedError, Equatable, Sendable {
    case libraryNotFound([String])
    case missingSymbol(String)
    case alreadyStarted
    case startFailed(Int32)

    public var errorDescription: String? {
        switch self {
        case .libraryNotFound(let searched):
            #if os(iOS)
            return "未在主程序符号表中找到 RemoteDesk.StreamCore 静态库符号（已探测：\(searched.joined(separator: ", "))）。"
            #else
            return "未找到 libRemoteDesk.StreamCore.dylib 原生串流库（已搜索：\(searched.joined(separator: ", "))）。"
            #endif
        case .missingSymbol(let sym):
            return "原生串流库缺少导出符号：\(sym)。"
        case .alreadyStarted:
            return "串流会话已经处于启动状态。"
        case .startFailed(let rc):
            return "启动原生串流核心失败（错误码 \(rc)）。"
        }
    }
}

/// Dynamic loader (`dlopen`/`dlsym`) for all 16 `rd_*` C ABI symbols exported by `libRemoteDesk.StreamCore.dylib`.
public final class StreamCoreBridge: @unchecked Sendable {
    public static let dylibFileName = "libRemoteDesk.StreamCore.dylib"
    public static let envLibraryPathKey = "REMOTEDESK_STREAMCORE_PATH"

    // Mouse / Key / Hotkey C ABI constants matching `stream_core_api.h`
    public static let btnActionPress: UInt8 = 0x07
    public static let btnActionRelease: UInt8 = 0x08
    public static let btnLeft: Int32 = 0x01
    public static let btnMiddle: Int32 = 0x02
    public static let btnRight: Int32 = 0x03
    public static let btnX1: Int32 = 0x04
    public static let btnX2: Int32 = 0x05

    public static let keyDown: Int8 = 0x03
    public static let keyUp: Int8 = 0x04

    public static let hotkeyCtrlAltDel: Int32 = 1
    public static let hotkeyWin: Int32 = 2
    public static let hotkeyWinD: Int32 = 3
    public static let hotkeyAltTab: Int32 = 4
    public static let hotkeyCtrlShiftEsc: Int32 = 5
    public static let hotkeyWinL: Int32 = 6

    // All 16 exported C symbol names from `stream_core_api.h`
    public static let requiredSymbols: [String] = [
        "rd_stream_query_supported_codecs",
        "rd_stream_start",
        "rd_stream_stop",
        "rd_stream_resize",
        "rd_stream_set_audio_muted",
        "rd_stream_set_sharpening",
        "rd_stream_set_frame_callback",
        "rd_stream_copy_latest_frame",
        "rd_input_mouse_position",
        "rd_input_mouse_move",
        "rd_input_mouse_button",
        "rd_input_scroll_v",
        "rd_input_scroll_h",
        "rd_input_key_event",
        "rd_input_utf8_text",
        "rd_input_send_hotkey",
    ]

    // All 7 v2.3 recorder / replay / screenshot C symbols from `stream_core_api.h`
    public static let recorderSymbols: [String] = [
        "rd_recorder_set_callback",
        "rd_recorder_set_replay_config",
        "rd_recorder_save_replay",
        "rd_recorder_start_recording",
        "rd_recorder_stop_recording",
        "rd_recorder_capture_screenshot",
        "rd_recorder_get_status",
    ]

    // C function pointer typedefs
    public typealias FnQuerySupportedCodecs = @convention(c) () -> UInt32
    public typealias FnStreamStart = @convention(c) (UnsafeRawPointer, UnsafeRawPointer) -> Int32
    public typealias FnStreamStop = @convention(c) () -> Void
    public typealias FnStreamResize = @convention(c) (Int32, Int32) -> Void
    public typealias FnStreamSetAudioMuted = @convention(c) (Int32) -> Void
    public typealias FnStreamSetSharpening = @convention(c) (Int32) -> Void
    public typealias FnStreamSetFrameCallback = @convention(c) (UnsafeMutableRawPointer?) -> Void
    public typealias FnStreamCopyLatestFrame = @convention(c) (UInt64, UnsafeMutablePointer<UInt8>?, Int32, UnsafeMutableRawPointer?) -> Int32
    public typealias FnStreamAcquireLatestPixelBuffer = @convention(c) (UInt64, UnsafeMutablePointer<UnsafeMutableRawPointer?>?, UnsafeMutableRawPointer?) -> Int32
    public typealias FnInputMousePosition = @convention(c) (Int16, Int16, Int16, Int16) -> Int32
    public typealias FnInputMouseMove = @convention(c) (Int16, Int16) -> Int32
    public typealias FnInputMouseButton = @convention(c) (UInt8, Int32) -> Int32
    public typealias FnInputScrollV = @convention(c) (Int16) -> Int32
    public typealias FnInputScrollH = @convention(c) (Int16) -> Int32
    public typealias FnInputKeyEvent = @convention(c) (Int16, CChar, CChar) -> Int32
    public typealias FnInputUtf8Text = @convention(c) (UnsafePointer<CChar>?, UInt32) -> Int32
    public typealias FnInputSendHotkey = @convention(c) (Int32) -> Int32
    public typealias FnRecorderSetCallback = @convention(c) (UnsafeMutableRawPointer?) -> Void
    public typealias FnRecorderSetReplayConfig = @convention(c) (Int32, Int32, Int32) -> Int32
    public typealias FnRecorderSaveReplay = @convention(c) (UnsafePointer<CChar>?) -> Int32
    public typealias FnRecorderStartRecording = @convention(c) (UnsafePointer<CChar>?) -> Int32
    public typealias FnRecorderStopRecording = @convention(c) () -> Int32
    public typealias FnRecorderCaptureScreenshot = @convention(c) (UnsafePointer<CChar>?) -> Int32
    public typealias FnRecorderGetStatus = @convention(c) (UnsafeMutableRawPointer?) -> Int32

    public static let shared = StreamCoreBridge()

    private let lock = NSLock()
    private var handle: UnsafeMutableRawPointer?
    private var loadedPath: String?

    private var fnQuerySupportedCodecs: FnQuerySupportedCodecs?
    private var fnStreamStart: FnStreamStart?
    private var fnStreamStop: FnStreamStop?
    private var fnStreamResize: FnStreamResize?
    private var fnStreamSetAudioMuted: FnStreamSetAudioMuted?
    private var fnStreamSetSharpening: FnStreamSetSharpening?
    private var fnStreamSetFrameCallback: FnStreamSetFrameCallback?
    private var fnStreamCopyLatestFrame: FnStreamCopyLatestFrame?
    private var fnStreamAcquireLatestPixelBuffer: FnStreamAcquireLatestPixelBuffer?
    private var fnInputMousePosition: FnInputMousePosition?
    private var fnInputMouseMove: FnInputMouseMove?
    private var fnInputMouseButton: FnInputMouseButton?
    private var fnInputScrollV: FnInputScrollV?
    private var fnInputScrollH: FnInputScrollH?
    private var fnInputKeyEvent: FnInputKeyEvent?
    private var fnInputUtf8Text: FnInputUtf8Text?
    private var fnInputSendHotkey: FnInputSendHotkey?
    private var fnRecorderSetCallback: FnRecorderSetCallback?
    private var fnRecorderSetReplayConfig: FnRecorderSetReplayConfig?
    private var fnRecorderSaveReplay: FnRecorderSaveReplay?
    private var fnRecorderStartRecording: FnRecorderStartRecording?
    private var fnRecorderStopRecording: FnRecorderStopRecording?
    private var fnRecorderCaptureScreenshot: FnRecorderCaptureScreenshot?
    private var fnRecorderGetStatus: FnRecorderGetStatus?

    public init() {}

    public static func candidateLibraryPaths(
        environment: [String: String] = ProcessInfo.processInfo.environment,
        executableURL: URL? = Bundle.main.executableURL,
        currentDirectoryURL: URL = URL(fileURLWithPath: FileManager.default.currentDirectoryPath, isDirectory: true)
    ) -> [String] {
        #if os(iOS)
        _ = environment
        _ = executableURL
        _ = currentDirectoryURL
        return []
        #else
        var candidates: [String] = []
        var seen = Set<String>()

        func add(_ path: String) {
            let trimmed = path.trimmingCharacters(in: .whitespacesAndNewlines)
            if !trimmed.isEmpty && seen.insert(trimmed).inserted {
                candidates.append(trimmed)
            }
        }

        if let envPath = environment[envLibraryPathKey], !envPath.isEmpty {
            add(envPath)
        }

        if let exeURL = executableURL {
            let exeDir = exeURL.deletingLastPathComponent()
            let frameworksDylib = exeDir
                .appendingPathComponent("../Frameworks/\(dylibFileName)")
                .standardizedFileURL.path
            add(frameworksDylib)
            add(exeDir.appendingPathComponent(dylibFileName).standardizedFileURL.path)
        }

        // Walk up from current directory looking for `native/out/macos-universal/libRemoteDesk.StreamCore.dylib`
        var dir = currentDirectoryURL.standardizedFileURL
        for _ in 0..<5 {
            add(dir.appendingPathComponent("native/out/macos-universal/\(dylibFileName)").standardizedFileURL.path)
            let parent = dir.deletingLastPathComponent()
            if parent.path == dir.path { break }
            dir = parent
        }

        add("@rpath/\(dylibFileName)")
        add(dylibFileName)
        return candidates
        #endif
    }

    public var isLoaded: Bool {
        lock.lock()
        defer { lock.unlock() }
        return handle != nil
    }

    public var isRecorderAvailable: Bool {
        lock.lock()
        defer { lock.unlock() }
        return handle != nil
            && fnRecorderSetCallback != nil
            && fnRecorderSetReplayConfig != nil
            && fnRecorderSaveReplay != nil
            && fnRecorderStartRecording != nil
            && fnRecorderStopRecording != nil
            && fnRecorderCaptureScreenshot != nil
            && fnRecorderGetStatus != nil
    }

    public var currentLoadedPath: String? {
        lock.lock()
        defer { lock.unlock() }
        return loadedPath
    }

    public func isAvailable() -> Bool {
        (try? ensureLoaded()) != nil
    }

    public func ensureLoaded(explicitPath: String? = nil) throws {
        lock.lock()
        defer { lock.unlock() }
        if handle != nil { return }

        #if os(iOS)
        _ = explicitPath
        // On iOS, StreamCore is statically linked into the main executable (-Wl,-force_load).
        // Never search for .dylib files; resolve exported rd_* C symbols from main binary / RTLD_DEFAULT.
        var candidateHandles: [(ptr: UnsafeMutableRawPointer, label: String, shouldClose: Bool)] = []
        if let mainHandle = dlopen(nil, RTLD_NOW) {
            candidateHandles.append((mainHandle, "dlopen(nil)", true))
        }
        if let rtldDefault = UnsafeMutableRawPointer(bitPattern: -2) {
            candidateHandles.append((rtldDefault, "RTLD_DEFAULT", false))
        }

        var lastError: Error?
        var probedLabels: [String] = []
        for candidate in candidateHandles {
            probedLabels.append(candidate.label)
            do {
                try resolveAllSymbols(from: candidate.ptr)
                handle = candidate.ptr
                loadedPath = candidate.label
                return
            } catch {
                if candidate.shouldClose {
                    dlclose(candidate.ptr)
                }
                lastError = error
            }
        }
        throw lastError ?? StreamCoreError.libraryNotFound(probedLabels)
        #else
        var candidates = Self.candidateLibraryPaths()
        if let explicitPath, !explicitPath.isEmpty {
            candidates.insert(explicitPath, at: 0)
        }

        var loadedHandle: UnsafeMutableRawPointer?
        var chosenPath: String?

        for path in candidates {
            if path.hasPrefix("/") && !FileManager.default.fileExists(atPath: path) {
                continue
            }
            if let h = dlopen(path, RTLD_NOW | RTLD_LOCAL) {
                loadedHandle = h
                chosenPath = path
                break
            }
        }

        guard let h = loadedHandle else {
            throw StreamCoreError.libraryNotFound(candidates)
        }

        do {
            try resolveAllSymbols(from: h)
        } catch {
            dlclose(h)
            throw error
        }

        handle = h
        loadedPath = chosenPath
        #endif
    }

    private func resolveAllSymbols(from h: UnsafeMutableRawPointer) throws {
        fnQuerySupportedCodecs = try resolveSymbol(h, "rd_stream_query_supported_codecs", as: FnQuerySupportedCodecs.self)
        fnStreamStart = try resolveSymbol(h, "rd_stream_start", as: FnStreamStart.self)
        fnStreamStop = try resolveSymbol(h, "rd_stream_stop", as: FnStreamStop.self)
        fnStreamResize = try resolveSymbol(h, "rd_stream_resize", as: FnStreamResize.self)
        fnStreamSetAudioMuted = try resolveSymbol(h, "rd_stream_set_audio_muted", as: FnStreamSetAudioMuted.self)
        fnStreamSetSharpening = try resolveSymbol(h, "rd_stream_set_sharpening", as: FnStreamSetSharpening.self)
        fnStreamSetFrameCallback = try resolveSymbol(h, "rd_stream_set_frame_callback", as: FnStreamSetFrameCallback.self)
        fnStreamCopyLatestFrame = try resolveSymbol(h, "rd_stream_copy_latest_frame", as: FnStreamCopyLatestFrame.self)
        fnStreamAcquireLatestPixelBuffer = try? resolveSymbol(h, "rd_stream_acquire_latest_pixel_buffer", as: FnStreamAcquireLatestPixelBuffer.self)
        fnInputMousePosition = try resolveSymbol(h, "rd_input_mouse_position", as: FnInputMousePosition.self)
        fnInputMouseMove = try resolveSymbol(h, "rd_input_mouse_move", as: FnInputMouseMove.self)
        fnInputMouseButton = try resolveSymbol(h, "rd_input_mouse_button", as: FnInputMouseButton.self)
        fnInputScrollV = try resolveSymbol(h, "rd_input_scroll_v", as: FnInputScrollV.self)
        fnInputScrollH = try resolveSymbol(h, "rd_input_scroll_h", as: FnInputScrollH.self)
        fnInputKeyEvent = try resolveSymbol(h, "rd_input_key_event", as: FnInputKeyEvent.self)
        fnInputUtf8Text = try resolveSymbol(h, "rd_input_utf8_text", as: FnInputUtf8Text.self)
        fnInputSendHotkey = try resolveSymbol(h, "rd_input_send_hotkey", as: FnInputSendHotkey.self)

        // Optional v2.3 recorder / instant replay / screenshot exports
        fnRecorderSetCallback = try? resolveSymbol(h, "rd_recorder_set_callback", as: FnRecorderSetCallback.self)
        fnRecorderSetReplayConfig = try? resolveSymbol(h, "rd_recorder_set_replay_config", as: FnRecorderSetReplayConfig.self)
        fnRecorderSaveReplay = try? resolveSymbol(h, "rd_recorder_save_replay", as: FnRecorderSaveReplay.self)
        fnRecorderStartRecording = try? resolveSymbol(h, "rd_recorder_start_recording", as: FnRecorderStartRecording.self)
        fnRecorderStopRecording = try? resolveSymbol(h, "rd_recorder_stop_recording", as: FnRecorderStopRecording.self)
        fnRecorderCaptureScreenshot = try? resolveSymbol(h, "rd_recorder_capture_screenshot", as: FnRecorderCaptureScreenshot.self)
        fnRecorderGetStatus = try? resolveSymbol(h, "rd_recorder_get_status", as: FnRecorderGetStatus.self)
    }

    private func resolveSymbol<T>(_ handle: UnsafeMutableRawPointer, _ name: String, as type: T.Type) throws -> T {
        guard let sym = dlsym(handle, name) else {
            throw StreamCoreError.missingSymbol(name)
        }
        return unsafeBitCast(sym, to: T.self)
    }

    // MARK: - Low-Level C ABI Wrappers

    public func querySupportedCodecs() -> UInt32 {
        guard (try? ensureLoaded()) != nil, let fn = fnQuerySupportedCodecs else {
            return StreamViewportMapper.codecMaskH264
        }
        return fn()
    }

    public func streamStart(configBuffer: UnsafeRawPointer, callbacksBuffer: UnsafeRawPointer) throws -> Int32 {
        try ensureLoaded()
        guard let fn = fnStreamStart else { throw StreamCoreError.missingSymbol("rd_stream_start") }
        return fn(configBuffer, callbacksBuffer)
    }

    public func streamStop() {
        guard isLoaded, let fn = fnStreamStop else { return }
        fn()
    }

    public func streamResize(width: Int32, height: Int32) {
        guard isLoaded, let fn = fnStreamResize, width > 0, height > 0 else { return }
        fn(width, height)
    }

    public func streamSetAudioMuted(_ muted: Bool) {
        guard isLoaded, let fn = fnStreamSetAudioMuted else { return }
        fn(muted ? 1 : 0)
    }

    public func streamSetSharpening(_ percent: Int32) {
        guard isLoaded, let fn = fnStreamSetSharpening else { return }
        let clamped = min(max(percent, Int32(StreamOptions.minSharpeningPercent)), Int32(StreamOptions.maxSharpeningPercent))
        fn(clamped)
    }

    public func streamSetFrameCallback(_ callback: UnsafeMutableRawPointer?) {
        guard isLoaded, let fn = fnStreamSetFrameCallback else { return }
        fn(callback)
    }

    public func streamCopyLatestFrame(
        lastSeenFrameIndex: UInt64,
        destinationBGRA: UnsafeMutablePointer<UInt8>,
        capacityBytes: Int32
    ) -> (copied: Int32, info: VideoFrameInfo) {
        guard isLoaded, let fn = fnStreamCopyLatestFrame else {
            return (0, VideoFrameInfo())
        }
        let infoBuf = UnsafeMutableRawBufferPointer.allocate(byteCount: Self.videoFrameInfoSize, alignment: 8)
        defer { infoBuf.deallocate() }
        infoBuf.initializeMemory(as: UInt8.self, repeating: 0)

        let rc = fn(lastSeenFrameIndex, destinationBGRA, capacityBytes, infoBuf.baseAddress)
        let info = Self.unpackVideoFrameInfo(infoBuf.baseAddress!)
        return (rc, info)
    }

    #if canImport(CoreVideo)
    public func streamAcquireLatestPixelBuffer(lastSeenFrameIndex: UInt64) -> (pixelBuffer: CVPixelBuffer, info: VideoFrameInfo)? {
        guard isLoaded, let fn = fnStreamAcquireLatestPixelBuffer else {
            return nil
        }
        let infoBuf = UnsafeMutableRawBufferPointer.allocate(byteCount: Self.videoFrameInfoSize, alignment: 8)
        defer { infoBuf.deallocate() }
        infoBuf.initializeMemory(as: UInt8.self, repeating: 0)

        var rawPtr: UnsafeMutableRawPointer?
        let rc = fn(lastSeenFrameIndex, &rawPtr, infoBuf.baseAddress)
        let info = Self.unpackVideoFrameInfo(infoBuf.baseAddress!)
        guard rc > 0, let rawPtr else {
            return nil
        }
        let pixelBuffer = Unmanaged<CVPixelBuffer>.fromOpaque(rawPtr).takeRetainedValue()
        return (pixelBuffer, info)
    }
    #endif

    @discardableResult
    public func sendMousePosition(x: Int16, y: Int16, refWidth: Int16, refHeight: Int16) -> Int32 {
        guard isLoaded, let fn = fnInputMousePosition else { return -1 }
        return fn(x, y, refWidth, refHeight)
    }

    @discardableResult
    public func sendMouseMove(dx: Int16, dy: Int16) -> Int32 {
        guard isLoaded, let fn = fnInputMouseMove else { return -1 }
        return fn(dx, dy)
    }

    @discardableResult
    public func sendMouseButton(action: UInt8, button: Int32) -> Int32 {
        guard isLoaded, let fn = fnInputMouseButton else { return -1 }
        return fn(action, button)
    }

    @discardableResult
    public func sendScrollV(_ highResDelta: Int16) -> Int32 {
        guard isLoaded, let fn = fnInputScrollV else { return -1 }
        return fn(highResDelta)
    }

    @discardableResult
    public func sendScrollH(_ highResDelta: Int16) -> Int32 {
        guard isLoaded, let fn = fnInputScrollH else { return -1 }
        return fn(highResDelta)
    }

    @discardableResult
    public func sendKeyEvent(vkCode: Int16, keyAction: Int8, modifiers: Int8) -> Int32 {
        guard isLoaded, let fn = fnInputKeyEvent else { return -1 }
        return fn(vkCode, keyAction, modifiers)
    }

    @discardableResult
    public func sendUtf8Text(_ text: String) -> Int32 {
        guard isLoaded, let fn = fnInputUtf8Text, !text.isEmpty else { return 0 }
        let utf8 = Array(text.utf8)
        return utf8.withUnsafeBytes { raw in
            let ptr = raw.bindMemory(to: CChar.self).baseAddress
            return fn(ptr, UInt32(utf8.count))
        }
    }

    @discardableResult
    public func sendHotkey(_ hotkeyId: Int32) -> Int32 {
        guard isLoaded, let fn = fnInputSendHotkey else { return -1 }
        return fn(hotkeyId)
    }

    // MARK: - Recorder / Instant Replay / Screenshot C ABI Wrappers

    public func recorderSetCallback(_ callback: UnsafeMutableRawPointer?) {
        guard isLoaded, let fn = fnRecorderSetCallback else { return }
        fn(callback)
    }

    @discardableResult
    public func recorderSetReplayConfig(enabled: Bool, durationSec: Int32, maxMemoryMb: Int32) -> Int32 {
        guard isLoaded, let fn = fnRecorderSetReplayConfig else { return RecorderErrorCode.notStreaming.rawValue }
        return fn(enabled ? 1 : 0, durationSec, maxMemoryMb)
    }

    @discardableResult
    public func recorderSaveReplay(outputPath: String) -> Int32 {
        guard isLoaded, let fn = fnRecorderSaveReplay, !outputPath.isEmpty else {
            return RecorderErrorCode.invalidArg.rawValue
        }
        return outputPath.withCString { fn($0) }
    }

    @discardableResult
    public func recorderStartRecording(outputPath: String) -> Int32 {
        guard isLoaded, let fn = fnRecorderStartRecording, !outputPath.isEmpty else {
            return RecorderErrorCode.invalidArg.rawValue
        }
        return outputPath.withCString { fn($0) }
    }

    @discardableResult
    public func recorderStopRecording() -> Int32 {
        guard isLoaded, let fn = fnRecorderStopRecording else { return RecorderErrorCode.notStreaming.rawValue }
        return fn()
    }

    @discardableResult
    public func recorderCaptureScreenshot(outputPath: String) -> Int32 {
        guard isLoaded, let fn = fnRecorderCaptureScreenshot, !outputPath.isEmpty else {
            return RecorderErrorCode.invalidArg.rawValue
        }
        return outputPath.withCString { fn($0) }
    }

    public func recorderGetStatus() -> RecorderStatus? {
        guard isLoaded, let fn = fnRecorderGetStatus else { return nil }
        let buf = UnsafeMutableRawBufferPointer.allocate(byteCount: Self.recorderStatusSize, alignment: 8)
        defer { buf.deallocate() }
        buf.initializeMemory(as: UInt8.self, repeating: 0)
        let rc = fn(buf.baseAddress)
        guard rc == RecorderErrorCode.ok.rawValue else { return nil }
        return Self.unpackRecorderStatus(buf.baseAddress!)
    }

    /// Waits asynchronously for any in-flight `StreamCore` recorder export jobs to finish
    /// (for example after `rd_stream_stop()` triggers automatic MP4 finalization).
    public func waitForPendingRecorderExports(timeoutSeconds: TimeInterval = 15.0) async {
        let deadline = Date().addingTimeInterval(max(0.1, timeoutSeconds))
        while Date() < deadline {
            guard let status = recorderGetStatus() else { return }
            if !status.isExporting && !status.isRecording {
                return
            }
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
    }

    // MARK: - ABI-Guaranteed C Struct Packing/Unpacking (LP64 arm64 & x86_64)

    public static let streamConfigSize = 128
    public static let streamStatsSize = 80
    public static let streamCallbacksSize = 40
    public static let videoFrameInfoSize = 24
    public static let recorderEventSize = 40
    public static let recorderStatusSize = 56

    public static func unpackStreamMetrics(_ ptr: UnsafeRawPointer) -> StreamMetrics {
        StreamMetrics(
            receivedFps: ptr.load(fromByteOffset: 0, as: Double.self),
            renderedFps: ptr.load(fromByteOffset: 8, as: Double.self),
            decodeTimeMs: ptr.load(fromByteOffset: 16, as: Double.self),
            rttMs: ptr.load(fromByteOffset: 24, as: UInt32.self),
            rttVarianceMs: ptr.load(fromByteOffset: 28, as: UInt32.self),
            bitrateKbps: ptr.load(fromByteOffset: 32, as: UInt32.self),
            droppedFrames: ptr.load(fromByteOffset: 36, as: UInt32.self),
            videoWidth: Int(ptr.load(fromByteOffset: 40, as: Int32.self)),
            videoHeight: Int(ptr.load(fromByteOffset: 44, as: Int32.self)),
            activeCodec: Int(ptr.load(fromByteOffset: 48, as: Int32.self)),
            hwAccelerated: ptr.load(fromByteOffset: 52, as: Int32.self) != 0,
            activeBitDepth: Int(ptr.load(fromByteOffset: 56, as: Int32.self)),
            activeChroma444: ptr.load(fromByteOffset: 60, as: Int32.self) != 0,
            activeFullRange: ptr.load(fromByteOffset: 64, as: Int32.self) != 0,
            activeHdr: ptr.load(fromByteOffset: 68, as: Int32.self) != 0,
            rendererShader: ptr.load(fromByteOffset: 72, as: Int32.self) != 0
        )
    }

    public static func unpackVideoFrameInfo(_ ptr: UnsafeRawPointer) -> VideoFrameInfo {
        VideoFrameInfo(
            width: ptr.load(fromByteOffset: 0, as: Int32.self),
            height: ptr.load(fromByteOffset: 4, as: Int32.self),
            stride: ptr.load(fromByteOffset: 8, as: Int32.self),
            frameIndex: ptr.load(fromByteOffset: 16, as: UInt64.self)
        )
    }

    public static func unpackRecorderEvent(_ ptr: UnsafeRawPointer) -> RecorderEvent {
        let rawType = ptr.load(fromByteOffset: 0, as: Int32.self)
        let errorCode = ptr.load(fromByteOffset: 4, as: Int32.self)
        let pathPtr = ptr.load(fromByteOffset: 8, as: UnsafePointer<CChar>?.self)
        let msgPtr = ptr.load(fromByteOffset: 16, as: UnsafePointer<CChar>?.self)
        let durationMs = ptr.load(fromByteOffset: 24, as: UInt64.self)
        let fileSizeBytes = ptr.load(fromByteOffset: 32, as: UInt64.self)

        return RecorderEvent(
            eventType: RecorderEventType(rawValue: rawType) ?? .error,
            errorCode: errorCode,
            outputPath: pathPtr.map { String(cString: $0) } ?? "",
            message: msgPtr.map { String(cString: $0) } ?? "",
            durationMs: durationMs,
            fileSizeBytes: fileSizeBytes
        )
    }

    public static func unpackRecorderStatus(_ ptr: UnsafeRawPointer) -> RecorderStatus {
        RecorderStatus(
            replayEnabled: ptr.load(fromByteOffset: 0, as: Int32.self) != 0,
            replayDurationSec: Int(ptr.load(fromByteOffset: 4, as: Int32.self)),
            replayMaxMemoryMb: Int(ptr.load(fromByteOffset: 8, as: Int32.self)),
            isRecording: ptr.load(fromByteOffset: 12, as: Int32.self) != 0,
            isExporting: ptr.load(fromByteOffset: 16, as: Int32.self) != 0,
            // 4 bytes alignment padding at offsets 20..23 on LP64
            replayBufferedMs: ptr.load(fromByteOffset: 24, as: UInt64.self),
            replayMemoryBytes: ptr.load(fromByteOffset: 32, as: UInt64.self),
            recordingDurationMs: ptr.load(fromByteOffset: 40, as: UInt64.self),
            recordingBytes: ptr.load(fromByteOffset: 48, as: UInt64.self)
        )
    }
}

/// High-level session controller wrapping `StreamCoreBridge` with Swift closure callbacks
/// for `RemoteDeskApp`'s Metal video renderer and input pipeline.
public final class NativeStreamSession: @unchecked Sendable {
    private static let activeLock = NSLock()
    private static weak var activeSession: NativeStreamSession?
    private static var lastRecorderEventHandler: (@Sendable (RecorderEvent) -> Void)?
    private static let recorderDispatchQueue = DispatchQueue(
        label: "com.remotedesk.streamcore.recorder.events",
        qos: .userInitiated
    )

    public let bridge: StreamCoreBridge
    private let stateLock = NSLock()
    private var started = false

    public var onStageChanged: (@Sendable (Int32, String) -> Void)?
    public var onConnected: (@Sendable () -> Void)?
    public var onDisconnected: (@Sendable (Int32, String) -> Void)?
    public var onConnectionQualityChanged: (@Sendable (Bool) -> Void)?
    public var onStatsUpdated: (@Sendable (StreamMetrics) -> Void)?
    public var onFrameReady: (@Sendable (VideoFrameInfo) -> Void)?
    public var onRecorderEvent: (@Sendable (RecorderEvent) -> Void)? {
        didSet {
            Self.activeLock.lock()
            if Self.activeSession === self {
                Self.lastRecorderEventHandler = onRecorderEvent
            }
            Self.activeLock.unlock()
        }
    }

    public init(bridge: StreamCoreBridge = .shared) {
        self.bridge = bridge
    }

    deinit {
        stop()
    }

    public var isStarted: Bool {
        stateLock.lock()
        defer { stateLock.unlock() }
        return started
    }

    public func start(
        viewportWidth: Int,
        viewportHeight: Int,
        host: String,
        serverInfo: GameStreamServerInfo,
        launch: GameStreamLaunchResult,
        options: StreamOptions,
        effectiveCodecNativeId: Int,
        isRemoteNetwork: Bool
    ) throws {
        try bridge.ensureLoaded()

        stateLock.lock()
        if started {
            stateLock.unlock()
            throw StreamCoreError.alreadyStarted
        }
        started = true
        stateLock.unlock()

        Self.activeLock.lock()
        Self.activeSession = self
        Self.lastRecorderEventHandler = onRecorderEvent
        Self.activeLock.unlock()

        let frameCb: @convention(c) (UnsafeRawPointer?) -> Void = { infoPtr in
            guard let infoPtr else { return }
            let info = StreamCoreBridge.unpackVideoFrameInfo(infoPtr)
            NativeStreamSession.withActive { $0.onFrameReady?(info) }
        }
        bridge.streamSetFrameCallback(unsafeBitCast(frameCb, to: UnsafeMutableRawPointer.self))

        let recorderCb: @convention(c) (UnsafeRawPointer?) -> Void = { eventPtr in
            guard let eventPtr else { return }
            // Copy C strings and snapshot the handler synchronously before returning from the
            // native callback so final stop() export events are never dropped by activeSession clearing,
            // then dispatch asynchronously off the StreamCore recorder thread to avoid deadlocks.
            let event = StreamCoreBridge.unpackRecorderEvent(eventPtr)
            guard let handler = NativeStreamSession.snapshotRecorderEventHandler() else { return }
            NativeStreamSession.recorderDispatchQueue.async {
                handler(event)
            }
        }
        bridge.recorderSetCallback(unsafeBitCast(recorderCb, to: UnsafeMutableRawPointer.self))

        let stageCb: @convention(c) (Int32, UnsafePointer<CChar>?) -> Void = { stage, namePtr in
            let name = namePtr.map { String(cString: $0) } ?? "Stage \(stage)"
            NativeStreamSession.withActive { $0.onStageChanged?(stage, name) }
        }
        let connectedCb: @convention(c) () -> Void = {
            NativeStreamSession.withActive { $0.onConnected?() }
        }
        let disconnectedCb: @convention(c) (Int32, UnsafePointer<CChar>?) -> Void = { code, msgPtr in
            let msg = msgPtr.map { String(cString: $0) } ?? "连接已断开"
            NativeStreamSession.withActive { $0.onDisconnected?(code, msg) }
        }
        let connStatusCb: @convention(c) (Int32) -> Void = { isPoor in
            NativeStreamSession.withActive { $0.onConnectionQualityChanged?(isPoor != 0) }
        }
        let statsCb: @convention(c) (UnsafeRawPointer?) -> Void = { statsPtr in
            guard let statsPtr else { return }
            let metrics = StreamCoreBridge.unpackStreamMetrics(statsPtr)
            NativeStreamSession.withActive { $0.onStatsUpdated?(metrics) }
        }

        let callbacksBuf = UnsafeMutableRawBufferPointer.allocate(byteCount: StreamCoreBridge.streamCallbacksSize, alignment: 8)
        defer { callbacksBuf.deallocate() }
        callbacksBuf.initializeMemory(as: UInt8.self, repeating: 0)
        callbacksBuf.storeBytes(of: unsafeBitCast(stageCb, to: UnsafeRawPointer.self), toByteOffset: 0, as: UnsafeRawPointer.self)
        callbacksBuf.storeBytes(of: unsafeBitCast(connectedCb, to: UnsafeRawPointer.self), toByteOffset: 8, as: UnsafeRawPointer.self)
        callbacksBuf.storeBytes(of: unsafeBitCast(disconnectedCb, to: UnsafeRawPointer.self), toByteOffset: 16, as: UnsafeRawPointer.self)
        callbacksBuf.storeBytes(of: unsafeBitCast(connStatusCb, to: UnsafeRawPointer.self), toByteOffset: 24, as: UnsafeRawPointer.self)
        callbacksBuf.storeBytes(of: unsafeBitCast(statsCb, to: UnsafeRawPointer.self), toByteOffset: 32, as: UnsafeRawPointer.self)

        let configBuf = UnsafeMutableRawBufferPointer.allocate(byteCount: StreamCoreBridge.streamConfigSize, alignment: 8)
        defer { configBuf.deallocate() }
        configBuf.initializeMemory(as: UInt8.self, repeating: 0)

        let rc: Int32 = host.withCString { hostPtr in
            serverInfo.appVersion.withCString { appVerPtr in
                serverInfo.gfeVersion.withCString { gfeVerPtr in
                    launch.sessionUrl.withCString { rtspPtr in
                        configBuf.storeBytes(of: Int32(max(1, viewportWidth)), toByteOffset: 8, as: Int32.self)
                        configBuf.storeBytes(of: Int32(max(1, viewportHeight)), toByteOffset: 12, as: Int32.self)
                        configBuf.storeBytes(of: hostPtr, toByteOffset: 16, as: UnsafePointer<CChar>.self)
                        configBuf.storeBytes(of: appVerPtr, toByteOffset: 24, as: UnsafePointer<CChar>.self)
                        configBuf.storeBytes(of: gfeVerPtr, toByteOffset: 32, as: UnsafePointer<CChar>.self)
                        configBuf.storeBytes(of: rtspPtr, toByteOffset: 40, as: UnsafePointer<CChar>.self)
                        configBuf.storeBytes(of: Int32(options.width), toByteOffset: 48, as: Int32.self)
                        configBuf.storeBytes(of: Int32(options.height), toByteOffset: 52, as: Int32.self)
                        configBuf.storeBytes(of: Int32(options.fps), toByteOffset: 56, as: Int32.self)
                        configBuf.storeBytes(of: Int32(options.bitrateKbps), toByteOffset: 60, as: Int32.self)
                        configBuf.storeBytes(of: Int32(serverInfo.serverCodecModeSupport), toByteOffset: 64, as: Int32.self)
                        configBuf.storeBytes(of: Int32(effectiveCodecNativeId), toByteOffset: 68, as: Int32.self)
                        configBuf.storeBytes(of: Int32(options.hardwareDecoding ? 1 : 0), toByteOffset: 72, as: Int32.self)
                        configBuf.storeBytes(of: Int32(isRemoteNetwork ? 1 : 0), toByteOffset: 76, as: Int32.self)

                        for i in 0..<min(16, launch.remoteInputAesKey.count) {
                            configBuf[80 + i] = launch.remoteInputAesKey[launch.remoteInputAesKey.startIndex.advanced(by: i)]
                        }
                        for i in 0..<min(16, launch.remoteInputAesIv.count) {
                            configBuf[96 + i] = launch.remoteInputAesIv[launch.remoteInputAesIv.startIndex.advanced(by: i)]
                        }

                        configBuf.storeBytes(of: Int32(options.fullColorRange ? 1 : 0), toByteOffset: 112, as: Int32.self)
                        configBuf.storeBytes(of: Int32(options.enable10Bit ? 1 : 0), toByteOffset: 116, as: Int32.self)
                        configBuf.storeBytes(of: Int32(options.enableYuv444 ? 1 : 0), toByteOffset: 120, as: Int32.self)
                        let sharp = min(max(options.sharpeningPercent, StreamOptions.minSharpeningPercent), StreamOptions.maxSharpeningPercent)
                        configBuf.storeBytes(of: Int32(sharp), toByteOffset: 124, as: Int32.self)

                        return (try? bridge.streamStart(configBuffer: configBuf.baseAddress!, callbacksBuffer: callbacksBuf.baseAddress!)) ?? -1
                    }
                }
            }
        }

        if rc != 0 {
            bridge.recorderSetCallback(nil)
            bridge.streamSetFrameCallback(nil)
            Self.activeLock.lock()
            if Self.activeSession === self {
                Self.activeSession = nil
                Self.lastRecorderEventHandler = nil
            }
            Self.activeLock.unlock()
            stateLock.lock()
            started = false
            stateLock.unlock()
            throw StreamCoreError.startFailed(rc)
        }
    }

    public func stop() {
        stateLock.lock()
        guard started else {
            stateLock.unlock()
            return
        }
        started = false
        stateLock.unlock()

        bridge.streamSetFrameCallback(nil)
        // Call streamStop() BEFORE clearing recorder callback / activeSession so
        // RdRecorderOnStreamStopped() can enqueue & emit final recording-stopped events.
        bridge.streamStop()

        let stillExporting = bridge.recorderGetStatus()?.isExporting ?? false
        if !stillExporting {
            bridge.recorderSetCallback(nil)
        }

        Self.activeLock.lock()
        if Self.activeSession === self {
            Self.activeSession = nil
            if !stillExporting {
                Self.lastRecorderEventHandler = nil
            }
        }
        Self.activeLock.unlock()
    }

    public var isRecorderAvailable: Bool {
        bridge.isRecorderAvailable
    }

    @discardableResult
    public func setReplayConfig(enabled: Bool, durationSec: Int, maxMemoryMb: Int) -> Int32 {
        guard isStarted else { return RecorderErrorCode.notStreaming.rawValue }
        return bridge.recorderSetReplayConfig(
            enabled: enabled,
            durationSec: Int32(durationSec),
            maxMemoryMb: Int32(maxMemoryMb)
        )
    }

    @discardableResult
    public func saveReplay(to outputPath: String) -> Int32 {
        guard isStarted else { return RecorderErrorCode.notStreaming.rawValue }
        return bridge.recorderSaveReplay(outputPath: outputPath)
    }

    @discardableResult
    public func startRecording(to outputPath: String) -> Int32 {
        guard isStarted else { return RecorderErrorCode.notStreaming.rawValue }
        return bridge.recorderStartRecording(outputPath: outputPath)
    }

    @discardableResult
    public func stopRecording() -> Int32 {
        guard isStarted else { return RecorderErrorCode.notStreaming.rawValue }
        return bridge.recorderStopRecording()
    }

    @discardableResult
    public func captureScreenshot(to outputPath: String) -> Int32 {
        guard isStarted else { return RecorderErrorCode.notStreaming.rawValue }
        return bridge.recorderCaptureScreenshot(outputPath: outputPath)
    }

    public func getRecorderStatus() -> RecorderStatus? {
        guard isStarted else { return nil }
        return bridge.recorderGetStatus()
    }

    public func copyLatestFrame(
        lastSeenFrameIndex: UInt64,
        destinationBGRA: UnsafeMutablePointer<UInt8>,
        capacityBytes: Int32
    ) -> (copied: Int32, info: VideoFrameInfo) {
        guard isStarted else { return (0, VideoFrameInfo()) }
        return bridge.streamCopyLatestFrame(
            lastSeenFrameIndex: lastSeenFrameIndex,
            destinationBGRA: destinationBGRA,
            capacityBytes: capacityBytes
        )
    }

    #if canImport(CoreVideo)
    public func acquireLatestPixelBuffer(after lastSeenFrameIndex: UInt64) -> (pixelBuffer: CVPixelBuffer, info: VideoFrameInfo)? {
        guard isStarted else { return nil }
        return bridge.streamAcquireLatestPixelBuffer(lastSeenFrameIndex: lastSeenFrameIndex)
    }
    #endif

    public func resize(pixelWidth: Int, pixelHeight: Int) {
        bridge.streamResize(width: Int32(pixelWidth), height: Int32(pixelHeight))
    }

    public func setAudioMuted(_ muted: Bool) {
        bridge.streamSetAudioMuted(muted)
    }

    public func setSharpening(_ percent: Int) {
        bridge.streamSetSharpening(Int32(percent))
    }

    public func sendMousePosition(x: Int16, y: Int16, refWidth: Int16, refHeight: Int16) {
        guard isStarted else { return }
        bridge.sendMousePosition(x: x, y: y, refWidth: refWidth, refHeight: refHeight)
    }

    public func sendMouseMove(dx: Int16, dy: Int16) {
        guard isStarted else { return }
        bridge.sendMouseMove(dx: dx, dy: dy)
    }

    public func sendMouseButton(action: UInt8, button: Int32) {
        guard isStarted else { return }
        bridge.sendMouseButton(action: action, button: button)
    }

    public func sendScrollV(_ delta: Int16) {
        guard isStarted else { return }
        bridge.sendScrollV(delta)
    }

    public func sendScrollH(_ delta: Int16) {
        guard isStarted else { return }
        bridge.sendScrollH(delta)
    }

    public func sendKeyEvent(vkCode: Int16, keyAction: Int8, modifiers: Int8) {
        guard isStarted else { return }
        bridge.sendKeyEvent(vkCode: vkCode, keyAction: keyAction, modifiers: modifiers)
    }

    public func sendUtf8Text(_ text: String) {
        guard isStarted else { return }
        bridge.sendUtf8Text(text)
    }

    public func sendHotkey(_ hotkeyId: Int32) {
        guard isStarted else { return }
        bridge.sendHotkey(hotkeyId)
    }

    private static func withActive(_ body: (NativeStreamSession) -> Void) {
        activeLock.lock()
        let session = activeSession
        activeLock.unlock()
        if let session {
            body(session)
        }
    }

    private static func snapshotRecorderEventHandler() -> (@Sendable (RecorderEvent) -> Void)? {
        activeLock.lock()
        let handler = activeSession?.onRecorderEvent ?? lastRecorderEventHandler
        activeLock.unlock()
        return handler
    }
}
