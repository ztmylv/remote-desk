using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace RemoteDesk;

/// <summary>
/// Monitors local physical mouse and keyboard activity via Win32 Raw Input (WM_INPUT + RIDEV_INPUTSINK)
/// while the privacy curtain is active.
/// Strictly ignores synthetic/injected input (header.hDevice == IntPtr.Zero, such as Sunshine SendInput),
/// applies sliding-window jitter filtering on mouse movement and cooldown throttling via PhysicalInputFilter.
/// Does NOT access any camera or audio capture device.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class PhysicalInputMonitor : IDisposable
{
    private const int WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const uint RipevRemove = 0x00000001;
    private const uint RipevInputSink = 0x00000100;

    private const ushort HidUsagePageGeneric = 0x01;
    private const ushort HidUsageGenericMouse = 0x02;
    private const ushort HidUsageGenericKeyboard = 0x06;

    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;

    private const ushort MouseMoveAbsolute = 0x0001;
    private const ushort RiKeyBreak = 0x0001;

    // Button-down and scroll wheel flags (excludes button-up flags so stray releases do not spuriously alert).
    private const ushort MouseActionButtonMask =
        0x0001 | // RI_MOUSE_LEFT_BUTTON_DOWN
        0x0004 | // RI_MOUSE_RIGHT_BUTTON_DOWN
        0x0010 | // RI_MOUSE_MIDDLE_BUTTON_DOWN
        0x0040 | // RI_MOUSE_BUTTON_4_DOWN
        0x0100 | // RI_MOUSE_BUTTON_5_DOWN
        0x0400 | // RI_MOUSE_WHEEL
        0x0800;  // RI_MOUSE_HWHEEL

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly uint RawInputHeaderSize = (uint)Marshal.SizeOf<RawInputHeader>();
    private static readonly int RawMouseSize = Marshal.SizeOf<RawMouse>();
    private static readonly int RawKeyboardSize = Marshal.SizeOf<RawKeyboard>();

    private readonly PhysicalInputFilter _filter;
    private readonly Action<string> _onPhysicalInputDetected;
    private HwndSource? _hwndSource;
    private byte[] _rawBuffer = new byte[128];
    private bool _isRunning;
    private bool _disposed;

    public PhysicalInputMonitor(
        Action<string> onPhysicalInputDetected,
        PhysicalInputFilter? filter = null)
    {
        _onPhysicalInputDetected = onPhysicalInputDetected ?? throw new ArgumentNullException(nameof(onPhysicalInputDetected));
        _filter = filter ?? new PhysicalInputFilter();
    }

    public bool IsRunning => _isRunning;

    /// <summary>
    /// Must be called on the WPF UI thread that owns the message pump.
    /// </summary>
    public bool Start()
    {
        if (_disposed)
            return false;

        if (_isRunning)
            return true;

        _filter.Reset();

        try
        {
            if (_hwndSource is null)
            {
                var parameters = new HwndSourceParameters("RemoteDeskPhysicalInputSink")
                {
                    ParentWindow = HwndMessage,
                    Width = 0,
                    Height = 0,
                    WindowStyle = 0,
                };
                _hwndSource = new HwndSource(parameters);
                _hwndSource.AddHook(WndProc);
            }

            var hwnd = _hwndSource.Handle;
            if (hwnd == IntPtr.Zero)
                return false;

            var devices = new RawInputDevice[]
            {
                new()
                {
                    UsagePage = HidUsagePageGeneric,
                    Usage = HidUsageGenericMouse,
                    Flags = RipevInputSink,
                    HwndTarget = hwnd,
                },
                new()
                {
                    UsagePage = HidUsagePageGeneric,
                    Usage = HidUsageGenericKeyboard,
                    Flags = RipevInputSink,
                    HwndTarget = hwnd,
                },
            };

            if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>()))
            {
                CleanupHwndSource();
                return false;
            }

            _isRunning = true;
            return true;
        }
        catch
        {
            CleanupHwndSource();
            return false;
        }
    }

    /// <summary>
    /// Must be called on the WPF UI thread.
    /// </summary>
    public void Stop()
    {
        if (_isRunning)
        {
            _isRunning = false;
            UnregisterDevicesBestEffort();
        }

        CleanupHwndSource();
        _filter.Reset();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }

    private void UnregisterDevicesBestEffort()
    {
        try
        {
            var removeDevices = new RawInputDevice[]
            {
                new()
                {
                    UsagePage = HidUsagePageGeneric,
                    Usage = HidUsageGenericMouse,
                    Flags = RipevRemove,
                    HwndTarget = IntPtr.Zero,
                },
                new()
                {
                    UsagePage = HidUsagePageGeneric,
                    Usage = HidUsageGenericKeyboard,
                    Flags = RipevRemove,
                    HwndTarget = IntPtr.Zero,
                },
            };
            _ = RegisterRawInputDevices(removeDevices, (uint)removeDevices.Length, (uint)Marshal.SizeOf<RawInputDevice>());
        }
        catch
        {
        }
    }

    private void CleanupHwndSource()
    {
        var source = _hwndSource;
        _hwndSource = null;
        if (source is null)
            return;

        try { source.RemoveHook(WndProc); } catch { }
        try { source.Dispose(); } catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmInput || !_isRunning || lParam == IntPtr.Zero)
            return IntPtr.Zero;

        ProcessRawInput(lParam);
        return IntPtr.Zero;
    }

    private void ProcessRawInput(IntPtr hRawInput)
    {
        uint requiredSize = 0;
        if (GetRawInputData(hRawInput, RidInput, IntPtr.Zero, ref requiredSize, RawInputHeaderSize) != 0 ||
            requiredSize < RawInputHeaderSize ||
            requiredSize > 4096)
        {
            return;
        }

        if (_rawBuffer.Length < requiredSize)
            _rawBuffer = new byte[Math.Max((int)requiredSize, 128)];

        uint writtenSize = requiredSize;
        var rc = GetRawInputData(hRawInput, RidInput, _rawBuffer, ref writtenSize, RawInputHeaderSize);
        if (rc == uint.MaxValue || writtenSize < RawInputHeaderSize)
            return;

        var header = MemoryMarshal.Read<RawInputHeader>(_rawBuffer);

        // Strictly ignore synthetic/injected input (e.g. Sunshine SendInput) where hDevice is null.
        if (!PhysicalInputFilter.IsPhysicalDevice(header.hDevice))
            return;

        var headerBytes = (int)RawInputHeaderSize;
        var nowMs = Environment.TickCount64;

        if (header.dwType == RimTypeMouse && writtenSize >= headerBytes + RawMouseSize)
        {
            var mouse = MemoryMarshal.Read<RawMouse>(_rawBuffer.AsSpan(headerBytes));
            var isAbsolute = (mouse.usFlags & MouseMoveAbsolute) != 0;
            var hasButtonOrWheel = (mouse.usButtonFlags & MouseActionButtonMask) != 0;

            var decision = _filter.EvaluateMouse(
                header.hDevice,
                mouse.lLastX,
                mouse.lLastY,
                hasButtonOrWheel,
                nowMs,
                isAbsolute);

            if (decision.Triggered && !string.IsNullOrEmpty(decision.InputKind))
                _onPhysicalInputDetected(decision.InputKind);
        }
        else if (header.dwType == RimTypeKeyboard && writtenSize >= headerBytes + RawKeyboardSize)
        {
            var keyboard = MemoryMarshal.Read<RawKeyboard>(_rawBuffer.AsSpan(headerBytes));
            if (keyboard.VKey == 0xFF)
                return;

            var isKeyDown = (keyboard.Flags & RiKeyBreak) == 0;
            var decision = _filter.EvaluateKeyboard(header.hDevice, isKeyDown, nowMs);

            if (decision.Triggered && !string.IsNullOrEmpty(decision.InputKind))
                _onPhysicalInputDetected(decision.InputKind);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr HwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouse
    {
        [FieldOffset(0)]
        public ushort usFlags;

        [FieldOffset(4)]
        public uint ulButtons;

        [FieldOffset(4)]
        public ushort usButtonFlags;

        [FieldOffset(6)]
        public ushort usButtonData;

        [FieldOffset(8)]
        public uint ulRawButtons;

        [FieldOffset(12)]
        public int lLastX;

        [FieldOffset(16)]
        public int lLastY;

        [FieldOffset(20)]
        public uint ulExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        [Out] byte[] pData,
        ref uint pcbSize,
        uint cbSizeHeader);
}
