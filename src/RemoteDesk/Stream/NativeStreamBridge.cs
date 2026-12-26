using System.IO;
using System.Runtime.InteropServices;

namespace RemoteDesk.Streaming;

internal enum ControlInputMode
{
    OfficeFreePointer,
    GameRelativeLock,
}

[StructLayout(LayoutKind.Sequential)]
internal struct RdStreamStats
{
    public double ReceivedFps;
    public double RenderedFps;
    public double DecodeTimeMs;
    public uint RttMs;
    public uint RttVarianceMs;
    public uint BitrateKbps;
    public uint DroppedFrames;
    public int VideoWidth;
    public int VideoHeight;
    public int ActiveCodec;
    public int HwAccelerated;
    public int ActiveBitDepth;
    public int ActiveChroma444;
    public int ActiveFullRange;
    public int ActiveHdr;
    public int RendererShader;

    public string CodecDisplayName => ActiveCodec switch
    {
        StreamViewportMapper.NativePrefCodecAv1 => "AV1",
        StreamViewportMapper.NativePrefCodecHevc => "HEVC",
        _ => "H.264",
    };

    public string QualitySummaryTag
    {
        get
        {
            var depth = ActiveBitDepth == 10 ? "10bit" : "8bit";
            var chroma = ActiveChroma444 != 0 ? "4:4:4" : "4:2:0";
            var range = ActiveFullRange != 0 ? "Full" : "Limited";
            var hdr = ActiveHdr != 0 ? " · HDR" : "";
            var render = RendererShader != 0 ? "HLSL" : "VP";
            return $"{depth} {chroma} {range}{hdr} · {render}";
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct RdRecorderEventNative
{
    public int EventType;
    public int ErrorCode;
    public IntPtr OutputPath;
    public IntPtr Message;
    public ulong DurationMs;
    public ulong FileSizeBytes;
}

internal sealed record RdRecorderEvent(
    int EventType,
    int ErrorCode,
    string? OutputPath,
    string? Message,
    ulong DurationMs,
    ulong FileSizeBytes);

[StructLayout(LayoutKind.Sequential)]
internal struct RdRecorderStatus
{
    public int ReplayEnabled;
    public int ReplayDurationSec;
    public int ReplayMaxMemoryMb;
    public int IsRecording;
    public int IsExporting;
    public ulong ReplayBufferedMs;
    public ulong ReplayMemoryBytes;
    public ulong RecordingDurationMs;
    public ulong RecordingBytes;
}

internal static class NativeStreamBridge
{
    public const string DllName = "RemoteDesk.StreamCore.dll";

    public const int RecorderEventReplaySaved = 1;
    public const int RecorderEventRecordingStopped = 2;
    public const int RecorderEventScreenshotSaved = 3;
    public const int RecorderEventError = 4;

    public const int RecorderOk = 0;
    public const int RecorderErrInvalidArg = -1;
    public const int RecorderErrNotStreaming = -2;
    public const int RecorderErrNoKeyframe = -3;
    public const int RecorderErrAlreadyRecording = -4;
    public const int RecorderErrNotRecording = -5;
    public const int RecorderErrNoFrame = -6;
    public const int RecorderErrIo = -7;
    public const int RecorderErrCodec = -8;
    public const int RecorderErrBusy = -9;
    public const int RecorderErrUnsupported = -100;

    public const byte BtnActionPress = 0x07;
    public const byte BtnActionRelease = 0x08;
    public const int BtnLeft = 0x01;
    public const int BtnMiddle = 0x02;
    public const int BtnRight = 0x03;
    public const int BtnX1 = 0x04;
    public const int BtnX2 = 0x05;

    public const sbyte KeyDown = 0x03;
    public const sbyte KeyUp = 0x04;

    public const sbyte ModShift = 0x01;
    public const sbyte ModCtrl = 0x02;
    public const sbyte ModAlt = 0x04;
    public const sbyte ModMeta = 0x08;
    public const sbyte ModExtended = 0x10;

    public const int HotkeyCtrlAltDel = 1;
    public const int HotkeyWin = 2;
    public const int HotkeyWinD = 3;
    public const int HotkeyAltTab = 4;
    public const int HotkeyCtrlShiftEsc = 5;
    public const int HotkeyWinL = 6;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RdStreamConfig
    {
        public IntPtr Hwnd;
        public int ViewportWidth;
        public int ViewportHeight;

        public IntPtr Host;
        public IntPtr AppVersion;
        public IntPtr GfeVersion;
        public IntPtr RtspSessionUrl;

        public int Width;
        public int Height;
        public int Fps;
        public int BitrateKbps;
        public int ServerCodecModeSupport;
        public int PreferredCodec;
        public int HardwareDecode;
        public int StreamingRemotely;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteInputAesKey;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteInputAesIv;

        public int FullColorRange;
        public int Enable10Bit;
        public int EnableYuv444;
        public int SharpeningPercent;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RdStreamCallbacks
    {
        public IntPtr OnStage;
        public IntPtr OnConnected;
        public IntPtr OnDisconnected;
        public IntPtr OnConnectionStatus;
        public IntPtr OnStats;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void StageCallback(int stage, IntPtr stageName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ConnectedCallback();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void DisconnectedCallback(int errorCode, IntPtr message);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ConnectionStatusCallback(int isPoor);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void StatsCallback(IntPtr statsPtr);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void RdRecorderEventCallback(IntPtr eventPtr);

    private static readonly Lazy<bool> Availability = new(ProbeNativeDll);
    private static readonly object RecorderCallbackSync = new();
    private static readonly RdRecorderEventCallback ProcessLifetimeRecorderCallback = OnNativeRecorderEvent;
    private static Action<RdRecorderEvent>? _recorderEventSink;
    private static bool _recorderCallbackRegistered;
    private static bool _recorderEntryPointMissing;

    public static bool IsRecorderSupported => IsAvailable() && !_recorderEntryPointMissing;

    internal static void AttachRecorderEventSink(Action<RdRecorderEvent> sink)
    {
        lock (RecorderCallbackSync)
        {
            _recorderEventSink = sink;
            if (!IsAvailable() || _recorderEntryPointMissing || _recorderCallbackRegistered)
                return;

            try
            {
                rd_recorder_set_callback(Marshal.GetFunctionPointerForDelegate(ProcessLifetimeRecorderCallback));
                _recorderCallbackRegistered = true;
            }
            catch (EntryPointNotFoundException)
            {
                _recorderEntryPointMissing = true;
            }
            catch (DllNotFoundException)
            {
                _recorderEntryPointMissing = true;
            }
        }
    }

    internal static void DetachRecorderEventSink(Action<RdRecorderEvent> sink)
    {
        lock (RecorderCallbackSync)
        {
            if (ReferenceEquals(_recorderEventSink, sink))
                _recorderEventSink = null;
        }
    }

    private static void OnNativeRecorderEvent(IntPtr eventPtr)
    {
        if (eventPtr == IntPtr.Zero)
            return;

        RdRecorderEvent managed;
        try
        {
            var native = Marshal.PtrToStructure<RdRecorderEventNative>(eventPtr);
            managed = new RdRecorderEvent(
                native.EventType,
                native.ErrorCode,
                native.OutputPath == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(native.OutputPath),
                native.Message == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(native.Message),
                native.DurationMs,
                native.FileSizeBytes);
        }
        catch
        {
            return;
        }

        Action<RdRecorderEvent>? sink;
        lock (RecorderCallbackSync)
            sink = _recorderEventSink;

        try
        {
            sink?.Invoke(managed);
        }
        catch
        {
        }
    }

    public static string FormatRecorderError(int errorCode, string? nativeMessage = null)
    {
        if (!string.IsNullOrWhiteSpace(nativeMessage))
            return nativeMessage.Trim();

        return errorCode switch
        {
            RecorderOk => "操作成功。",
            RecorderErrInvalidArg => "输出路径或参数无效。",
            RecorderErrNotStreaming => "当前串流会话尚未就绪或未开启即时回放缓冲。",
            RecorderErrNoKeyframe => "回放缓冲区尚未捕获到关键帧，请稍候片刻再试。",
            RecorderErrAlreadyRecording => "当前已经在录制中。",
            RecorderErrNotRecording => "当前未在录制。",
            RecorderErrNoFrame => "尚未收到可截图的视频帧，请稍候再试。",
            RecorderErrIo => "写入输出文件失败，请检查磁盘空间与目录写入权限。",
            RecorderErrCodec => "音视频封装或 AAC 转码失败。",
            RecorderErrBusy => "当前正在导出录制/回放文件，请稍候再试。",
            RecorderErrUnsupported => "当前 StreamCore 原生库版本较旧，不支持回放、录制或原画截图功能。",
            _ => $"媒体操作失败（错误码 {errorCode}）。",
        };
    }

    public static int SetReplayConfigSafe(bool enabled, int durationSeconds, int maxMemoryMb)
    {
        if (!IsAvailable() || _recorderEntryPointMissing)
            return RecorderErrUnsupported;

        try
        {
            return rd_recorder_set_replay_config(enabled ? 1 : 0, durationSeconds, maxMemoryMb);
        }
        catch (EntryPointNotFoundException)
        {
            _recorderEntryPointMissing = true;
            return RecorderErrUnsupported;
        }
        catch (DllNotFoundException)
        {
            return RecorderErrUnsupported;
        }
    }

    public static int SaveReplaySafe(string outputPath) => InvokeUtf8PathRecorder(outputPath, rd_recorder_save_replay);

    public static int StartRecordingSafe(string outputPath) => InvokeUtf8PathRecorder(outputPath, rd_recorder_start_recording);

    public static int CaptureScreenshotSafe(string outputPath) => InvokeUtf8PathRecorder(outputPath, rd_recorder_capture_screenshot);

    public static int StopRecordingSafe()
    {
        if (!IsAvailable() || _recorderEntryPointMissing)
            return RecorderErrUnsupported;

        try
        {
            return rd_recorder_stop_recording();
        }
        catch (EntryPointNotFoundException)
        {
            _recorderEntryPointMissing = true;
            return RecorderErrUnsupported;
        }
        catch (DllNotFoundException)
        {
            return RecorderErrUnsupported;
        }
    }

    public static bool TryGetRecorderStatusSafe(out RdRecorderStatus status)
    {
        status = default;
        if (!IsAvailable() || _recorderEntryPointMissing)
            return false;

        try
        {
            return rd_recorder_get_status(out status) == RecorderOk;
        }
        catch (EntryPointNotFoundException)
        {
            _recorderEntryPointMissing = true;
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    private static int InvokeUtf8PathRecorder(string outputPath, Func<IntPtr, int> nativeCall)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return RecorderErrInvalidArg;
        if (!IsAvailable() || _recorderEntryPointMissing)
            return RecorderErrUnsupported;

        var pathPtr = Marshal.StringToCoTaskMemUTF8(outputPath);
        try
        {
            return nativeCall(pathPtr);
        }
        catch (EntryPointNotFoundException)
        {
            _recorderEntryPointMissing = true;
            return RecorderErrUnsupported;
        }
        catch (DllNotFoundException)
        {
            return RecorderErrUnsupported;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pathPtr);
        }
    }

    public static bool IsAvailable() => Availability.Value;

    public static uint QuerySupportedCodecs()
    {
        if (!IsAvailable())
            return StreamViewportMapper.CodecMaskH264;

        try
        {
            return rd_stream_query_supported_codecs();
        }
        catch
        {
            return StreamViewportMapper.CodecMaskH264;
        }
    }

    private static bool ProbeNativeDll()
    {
        try
        {
            var candidate = Path.Combine(AppContext.BaseDirectory, DllName);
            if (!File.Exists(candidate))
                return false;

            if (NativeLibrary.TryLoad(candidate, out var handle))
            {
                NativeLibrary.Free(handle);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint rd_stream_query_supported_codecs();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_stream_start(ref RdStreamConfig config, ref RdStreamCallbacks callbacks);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rd_stream_stop();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_stream_request_keyframe();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rd_stream_resize(int width, int height);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rd_stream_set_audio_muted(int muted);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rd_stream_set_sharpening(int sharpeningPercent);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_mouse_position(short x, short y, short refWidth, short refHeight);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_mouse_move(short dx, short dy);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_mouse_button(byte action, int button);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_scroll_v(short highResDelta);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_scroll_h(short highResDelta);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_key_event(short vkCode, sbyte keyAction, sbyte modifiers);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_utf8_text(byte[] text, uint length);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_input_send_hotkey(int hotkeyId);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void rd_recorder_set_callback(IntPtr callback);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_recorder_set_replay_config(int enabled, int durationSec, int maxMemoryMb);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_recorder_save_replay(IntPtr outputPathUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_recorder_start_recording(IntPtr outputPathUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_recorder_stop_recording();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_recorder_capture_screenshot(IntPtr outputPathUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int rd_recorder_get_status(out RdRecorderStatus outStatus);
}

internal sealed class NativeStreamSession : IDisposable
{
    private readonly object _stateLock = new();
    private bool _started;
    private bool _disposed;

    // Pinned delegate references to prevent GC collection while native threads invoke them.
    private NativeStreamBridge.StageCallback? _stageCb;
    private NativeStreamBridge.ConnectedCallback? _connectedCb;
    private NativeStreamBridge.DisconnectedCallback? _disconnectedCb;
    private NativeStreamBridge.ConnectionStatusCallback? _statusCb;
    private NativeStreamBridge.StatsCallback? _statsCb;
    private Action<RdRecorderEvent>? _recorderSink;

    public event Action<int, string>? StageChanged;
    public event Action? Connected;
    public event Action<int, string>? Disconnected;
    public event Action<bool>? ConnectionQualityChanged;
    public event Action<RdStreamStats>? StatsUpdated;
    public event Action<RdRecorderEvent>? RecorderEvent;

    public void Start(
        IntPtr hwnd,
        int viewportWidth,
        int viewportHeight,
        string host,
        GameStreamServerInfo serverInfo,
        GameStreamLaunchResult launch,
        StreamOptions options,
        int effectiveCodecNativeId,
        bool isRemoteNetwork)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_stateLock)
        {
            if (_started)
                throw new InvalidOperationException("串流会话已经处于启动状态。");
            _started = true;
        }

        _stageCb = (stage, namePtr) =>
        {
            var stageName = Marshal.PtrToStringUTF8(namePtr) ?? $"Stage {stage}";
            StageChanged?.Invoke(stage, stageName);
        };
        _connectedCb = () => Connected?.Invoke();
        _disconnectedCb = (errorCode, msgPtr) =>
        {
            var msg = Marshal.PtrToStringUTF8(msgPtr) ?? "连接已断开";
            Disconnected?.Invoke(errorCode, msg);
        };
        _statusCb = isPoor => ConnectionQualityChanged?.Invoke(isPoor != 0);
        _statsCb = statsPtr =>
        {
            if (statsPtr == IntPtr.Zero)
                return;
            var stats = Marshal.PtrToStructure<RdStreamStats>(statsPtr);
            StatsUpdated?.Invoke(stats);
        };

        var callbacks = new NativeStreamBridge.RdStreamCallbacks
        {
            OnStage = Marshal.GetFunctionPointerForDelegate(_stageCb),
            OnConnected = Marshal.GetFunctionPointerForDelegate(_connectedCb),
            OnDisconnected = Marshal.GetFunctionPointerForDelegate(_disconnectedCb),
            OnConnectionStatus = Marshal.GetFunctionPointerForDelegate(_statusCb),
            OnStats = Marshal.GetFunctionPointerForDelegate(_statsCb),
        };

        var hostPtr = Marshal.StringToCoTaskMemUTF8(host);
        var appVerPtr = Marshal.StringToCoTaskMemUTF8(serverInfo.AppVersion);
        var gfeVerPtr = Marshal.StringToCoTaskMemUTF8(serverInfo.GfeVersion);
        var rtspPtr = Marshal.StringToCoTaskMemUTF8(launch.SessionUrl);

        try
        {
            var key = new byte[16];
            var iv = new byte[16];
            Buffer.BlockCopy(launch.RemoteInputAesKey, 0, key, 0, Math.Min(16, launch.RemoteInputAesKey.Length));
            Buffer.BlockCopy(launch.RemoteInputAesIv, 0, iv, 0, Math.Min(16, launch.RemoteInputAesIv.Length));

            var config = new NativeStreamBridge.RdStreamConfig
            {
                Hwnd = hwnd,
                ViewportWidth = Math.Max(1, viewportWidth),
                ViewportHeight = Math.Max(1, viewportHeight),
                Host = hostPtr,
                AppVersion = appVerPtr,
                GfeVersion = gfeVerPtr,
                RtspSessionUrl = rtspPtr,
                Width = options.Width,
                Height = options.Height,
                Fps = options.Fps,
                BitrateKbps = options.BitrateMbps * 1000,
                ServerCodecModeSupport = serverInfo.ServerCodecModeSupport,
                PreferredCodec = effectiveCodecNativeId,
                HardwareDecode = options.HardwareDecoding ? 1 : 0,
                StreamingRemotely = isRemoteNetwork ? 1 : 0,
                RemoteInputAesKey = key,
                RemoteInputAesIv = iv,
                FullColorRange = options.FullColorRange ? 1 : 0,
                Enable10Bit = options.Enable10Bit ? 1 : 0,
                EnableYuv444 = options.EnableYuv444 ? 1 : 0,
                SharpeningPercent = Math.Clamp(options.SharpeningPercent, StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent),
            };

            var rc = NativeStreamBridge.rd_stream_start(ref config, ref callbacks);
            if (rc != 0)
            {
                lock (_stateLock)
                    _started = false;
                throw new InvalidOperationException($"启动原生串流核心失败（错误码 {rc}）。");
            }

            _recorderSink = evt => RecorderEvent?.Invoke(evt);
            NativeStreamBridge.AttachRecorderEventSink(_recorderSink);
        }
        finally
        {
            Marshal.FreeCoTaskMem(hostPtr);
            Marshal.FreeCoTaskMem(appVerPtr);
            Marshal.FreeCoTaskMem(gfeVerPtr);
            Marshal.FreeCoTaskMem(rtspPtr);
        }
    }

    public bool RequestKeyframe()
    {
        lock (_stateLock)
        {
            if (_disposed || !_started) return false;
            try { return NativeStreamBridge.rd_stream_request_keyframe() != 0; }
            catch (EntryPointNotFoundException) { return false; } // Older bundled core.
        }
    }

    public void Resize(int pixelWidth, int pixelHeight)
    {
        if (_disposed || !NativeStreamBridge.IsAvailable())
            return;
        if (pixelWidth > 0 && pixelHeight > 0)
            NativeStreamBridge.rd_stream_resize(pixelWidth, pixelHeight);
    }

    public void SetAudioMuted(bool muted)
    {
        if (_disposed || !NativeStreamBridge.IsAvailable())
            return;
        NativeStreamBridge.rd_stream_set_audio_muted(muted ? 1 : 0);
    }

    public void SetSharpening(int sharpeningPercent)
    {
        if (_disposed || !NativeStreamBridge.IsAvailable())
            return;
        var clamped = Math.Clamp(sharpeningPercent, StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);
        NativeStreamBridge.rd_stream_set_sharpening(clamped);
    }

    public void SendMousePosition(short x, short y, short refWidth, short refHeight)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_mouse_position(x, y, refWidth, refHeight);
    }

    public void SendMouseMove(short dx, short dy)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_mouse_move(dx, dy);
    }

    public void SendMouseButton(byte action, int button)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_mouse_button(action, button);
    }

    public void SendScrollV(short highResDelta)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_scroll_v(highResDelta);
    }

    public void SendScrollH(short highResDelta)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_scroll_h(highResDelta);
    }

    public void SendKeyEvent(short vkCode, sbyte keyAction, sbyte modifiers)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_key_event(vkCode, keyAction, modifiers);
    }

    public void SendUtf8Text(string text)
    {
        if (_disposed || !_started || string.IsNullOrEmpty(text))
            return;
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        NativeStreamBridge.rd_input_utf8_text(bytes, (uint)bytes.Length);
    }

    public void SendHotkey(int hotkeyId)
    {
        if (!_disposed && _started)
            NativeStreamBridge.rd_input_send_hotkey(hotkeyId);
    }

    public int SetReplayConfig(bool enabled, int durationSeconds, int maxMemoryMb)
    {
        if (_disposed)
            return NativeStreamBridge.RecorderErrNotStreaming;
        return NativeStreamBridge.SetReplayConfigSafe(enabled, durationSeconds, maxMemoryMb);
    }

    public int SaveReplay(string outputPath)
    {
        if (_disposed || !_started)
            return NativeStreamBridge.RecorderErrNotStreaming;
        return NativeStreamBridge.SaveReplaySafe(outputPath);
    }

    public int StartRecording(string outputPath)
    {
        if (_disposed || !_started)
            return NativeStreamBridge.RecorderErrNotStreaming;
        return NativeStreamBridge.StartRecordingSafe(outputPath);
    }

    public int StopRecording()
    {
        if (_disposed)
            return NativeStreamBridge.RecorderErrNotRecording;
        return NativeStreamBridge.StopRecordingSafe();
    }

    public int CaptureScreenshot(string outputPath)
    {
        if (_disposed || !_started)
            return NativeStreamBridge.RecorderErrNotStreaming;
        return NativeStreamBridge.CaptureScreenshotSafe(outputPath);
    }

    public bool TryGetRecorderStatus(out RdRecorderStatus status)
    {
        if (_disposed)
        {
            status = default;
            return false;
        }
        return NativeStreamBridge.TryGetRecorderStatusSafe(out status);
    }

    /// <summary>
    /// Stops native streaming threads. Never call synchronously from inside a native callback.
    /// </summary>
    public void Stop()
    {
        Action<RdRecorderEvent>? sinkToDetach;
        lock (_stateLock)
        {
            if (!_started)
                return;
            _started = false;
            sinkToDetach = _recorderSink;
            _recorderSink = null;
        }

        if (sinkToDetach is not null)
            NativeStreamBridge.DetachRecorderEventSink(sinkToDetach);

        if (NativeStreamBridge.IsAvailable())
            NativeStreamBridge.rd_stream_stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Stop();
        _disposed = true;
    }
}
