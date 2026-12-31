using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace RemoteDesk;

/// <summary>
/// Real Windows Pseudo Console (ConPTY) interactive terminal session running in the
/// current user's security context (either directly in GUI mode or inside InteractiveSessionBridge).
/// Uses a Job Object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE so child processes are guaranteed
/// to terminate on disconnect, idle timeout, or disposal.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class WindowsConPtyTerminalSession : IAgentTerminalSession
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);
    private static readonly IntPtr ProcThreadAttributePseudoConsole = (IntPtr)0x00020016;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint StillActive = 259;
    private const uint WaitObject0 = 0x00000000;
    private const uint Infinite = 0xFFFFFFFF;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private readonly Channel<AgentTerminalMessageDto> _outputChannel = Channel.CreateBounded<AgentTerminalMessageDto>(
        new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _handleLock = new();
    private readonly CancellationTokenSource _sessionCts = new();
    private readonly FileStream _stdinStream;
    private readonly FileStream _stdoutStream;
    private readonly Task _readLoopTask;
    private readonly Task _idleWatchdogTask;

    private IntPtr _pseudoConsole;
    private IntPtr _processHandle;
    private IntPtr _threadHandle;
    private IntPtr _jobHandle;
    private long _lastActivityUtcTicks;
    private int _closed;

    private WindowsConPtyTerminalSession(
        string shellName,
        int cols,
        int rows,
        IntPtr pseudoConsole,
        IntPtr processHandle,
        IntPtr threadHandle,
        IntPtr jobHandle,
        SafeFileHandle inputWriteHandle,
        SafeFileHandle outputReadHandle)
    {
        ShellName = shellName;
        Cols = cols;
        Rows = rows;
        _pseudoConsole = pseudoConsole;
        _processHandle = processHandle;
        _threadHandle = threadHandle;
        _jobHandle = jobHandle;
        _stdinStream = new FileStream(inputWriteHandle, FileAccess.Write, bufferSize: 4096, isAsync: false);
        _stdoutStream = new FileStream(outputReadHandle, FileAccess.Read, bufferSize: 4096, isAsync: false);
        _lastActivityUtcTicks = DateTime.UtcNow.Ticks;

        _readLoopTask = Task.Factory.StartNew(
            ReadOutputLoop,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        _idleWatchdogTask = Task.Run(RunIdleWatchdogAsync);
    }

    public string ShellName { get; }
    public int Cols { get; private set; }
    public int Rows { get; private set; }

    public static AgentTerminalOpenResult Start(int requestedCols, int requestedRows)
    {
        var (cols, rows) = LiteConsolePolicy.NormalizeTerminalSize(requestedCols, requestedRows);
        var (shellName, commandLine) = ResolveShellCommand();
        var workingDir = ResolveWorkingDirectory();

        var ptyInRead = IntPtr.Zero;
        var ptyInWrite = IntPtr.Zero;
        var ptyOutRead = IntPtr.Zero;
        var ptyOutWrite = IntPtr.Zero;
        var hPC = IntPtr.Zero;
        var attrListPtr = IntPtr.Zero;
        var attrListInitialized = false;
        var hProcess = IntPtr.Zero;
        var hThread = IntPtr.Zero;
        var hJob = IntPtr.Zero;
        var ownershipTransferred = false;

        try
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                bInheritHandle = false,
                lpSecurityDescriptor = IntPtr.Zero,
            };

            if (!CreatePipe(out ptyInRead, out ptyInWrite, ref sa, 0) ||
                !CreatePipe(out ptyOutRead, out ptyOutWrite, ref sa, 0))
            {
                var err = Marshal.GetLastWin32Error();
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"创建 ConPTY 管道失败 (Win32={err})。");
            }

            var coord = new COORD { X = (short)cols, Y = (short)rows };
            var hr = CreatePseudoConsole(coord, ptyInRead, ptyOutWrite, 0, out hPC);
            if (hr != 0 || hPC == IntPtr.Zero)
            {
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"创建 Windows Pseudo Console 失败 (HRESULT=0x{hr:X8})。");
            }

            var lpSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
            if (lpSize == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"初始化进程属性列表失败 (Win32={err})。");
            }

            attrListPtr = Marshal.AllocHGlobal(lpSize);
            if (!InitializeProcThreadAttributeList(attrListPtr, 1, 0, ref lpSize))
            {
                var err = Marshal.GetLastWin32Error();
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"初始化 ConPTY 属性列表失败 (Win32={err})。");
            }
            attrListInitialized = true;

            // IMPORTANT: For PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, lpValue is the HPCON handle itself, NOT a pointer to it.
            if (!UpdateProcThreadAttribute(
                    attrListPtr,
                    0,
                    ProcThreadAttributePseudoConsole,
                    hPC,
                    (IntPtr)IntPtr.Size,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"绑定 ConPTY 句柄到子进程失败 (Win32={err})。");
            }

            var siEx = new STARTUPINFOEXW();
            siEx.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEXW>();
            siEx.lpAttributeList = attrListPtr;

            var cmdBuilder = new StringBuilder(commandLine);
            if (!CreateProcessW(
                    null,
                    cmdBuilder,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    bInheritHandles: false,
                    ExtendedStartupInfoPresent,
                    IntPtr.Zero,
                    workingDir,
                    ref siEx,
                    out var procInfo))
            {
                var err = Marshal.GetLastWin32Error();
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"启动终端 Shell「{shellName}」失败 (Win32={err})。");
            }

            hProcess = procInfo.hProcess;
            hThread = procInfo.hThread;

            // Close the slave ends of the pipes in the parent process so EOF is delivered cleanly when ConPTY closes.
            CloseHandle(ptyInRead);
            ptyInRead = IntPtr.Zero;
            CloseHandle(ptyOutWrite);
            ptyOutWrite = IntPtr.Zero;

            // Attach child shell to a Job Object so disconnecting guarantees full process-tree cleanup.
            hJob = TryCreateKillOnCloseJob(hProcess);

            var safeInWrite = new SafeFileHandle(ptyInWrite, ownsHandle: true);
            ptyInWrite = IntPtr.Zero;
            var safeOutRead = new SafeFileHandle(ptyOutRead, ownsHandle: true);
            ptyOutRead = IntPtr.Zero;

            var session = new WindowsConPtyTerminalSession(
                shellName,
                cols,
                rows,
                hPC,
                hProcess,
                hThread,
                hJob,
                safeInWrite,
                safeOutRead);

            ownershipTransferred = true;
            return new AgentTerminalOpenResult(true, Session: session);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"启动 ConPTY 终端异常：{ex.Message}");
        }
        finally
        {
            if (attrListInitialized)
                DeleteProcThreadAttributeList(attrListPtr);
            if (attrListPtr != IntPtr.Zero)
                Marshal.FreeHGlobal(attrListPtr);

            if (!ownershipTransferred)
            {
                if (hProcess != IntPtr.Zero)
                {
                    try { TerminateProcess(hProcess, 1); } catch { }
                    CloseHandle(hProcess);
                }
                if (hThread != IntPtr.Zero) CloseHandle(hThread);
                if (hJob != IntPtr.Zero) CloseHandle(hJob);
                if (hPC != IntPtr.Zero) ClosePseudoConsole(hPC);
                if (ptyInRead != IntPtr.Zero) CloseHandle(ptyInRead);
                if (ptyInWrite != IntPtr.Zero) CloseHandle(ptyInWrite);
                if (ptyOutRead != IntPtr.Zero) CloseHandle(ptyOutRead);
                if (ptyOutWrite != IntPtr.Zero) CloseHandle(ptyOutWrite);
            }
        }
    }

    public async IAsyncEnumerable<AgentTerminalMessageDto> ReadOutputAsync([EnumeratorCancellation] CancellationToken ct)
    {
        while (await _outputChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            while (_outputChannel.Reader.TryRead(out var msg))
            {
                yield return msg;
            }
        }
    }

    public async Task SendInputAsync(string data, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(data) || Volatile.Read(ref _closed) != 0)
            return;

        TouchActivity();
        var bytes = Encoding.UTF8.GetBytes(data);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _closed) != 0)
                return;

            await _stdinStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            await _stdinStream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
        finally
        {
            try { _writeLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public Task ResizeAsync(int cols, int rows, CancellationToken ct)
    {
        if (Volatile.Read(ref _closed) != 0)
            return Task.CompletedTask;

        var (normCols, normRows) = LiteConsolePolicy.NormalizeTerminalSize(cols, rows);
        TouchActivity();

        lock (_handleLock)
        {
            if (_pseudoConsole != IntPtr.Zero)
            {
                var coord = new COORD { X = (short)normCols, Y = (short)normRows };
                if (ResizePseudoConsole(_pseudoConsole, coord) == 0)
                {
                    Cols = normCols;
                    Rows = normRows;
                }
            }
        }

        return Task.CompletedTask;
    }

    public async Task SendSignalAsync(string signal, CancellationToken ct)
    {
        if (Volatile.Read(ref _closed) != 0)
            return;

        var norm = string.IsNullOrWhiteSpace(signal) ? "SIGINT" : signal.Trim().ToUpperInvariant();
        switch (norm)
        {
            case "SIGINT":
                await SendInputAsync("\x03", ct).ConfigureAwait(false);
                break;
            case "EOF":
                await SendInputAsync("\x04", ct).ConfigureAwait(false);
                break;
            case "SIGTERM":
            case "SIGKILL":
                await CloseAsync(ct).ConfigureAwait(false);
                break;
            default:
                await SendInputAsync("\x03", ct).ConfigureAwait(false);
                break;
        }
    }

    public Task CloseAsync(CancellationToken ct)
    {
        ShutdownNativeResources();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        ShutdownNativeResources();
        try { await _readLoopTask.WaitAsync(TimeSpan.FromMilliseconds(800)).ConfigureAwait(false); } catch { }
        try { await _idleWatchdogTask.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false); } catch { }
        _writeLock.Dispose();
        _sessionCts.Dispose();
    }

    private void ReadOutputLoop()
    {
        var buffer = new byte[4096];
        var decoder = Encoding.UTF8.GetDecoder();
        var charBuffer = new char[4096 + 8];

        try
        {
            while (Volatile.Read(ref _closed) == 0)
            {
                int read;
                try
                {
                    read = _stdoutStream.Read(buffer, 0, buffer.Length);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    break;
                }

                if (read <= 0)
                    break;

                TouchActivity();
                var charCount = decoder.GetChars(buffer, 0, read, charBuffer, 0, flush: false);
                if (charCount > 0)
                {
                    var text = new string(charBuffer, 0, charCount);
                    WriteOutputBlocking(new AgentTerminalMessageDto(TerminalMessageTypes.Output, Data: text));
                }
            }

            // Flush any remaining trailing decoder bytes.
            var tailCount = decoder.GetChars([], 0, 0, charBuffer, 0, flush: true);
            if (tailCount > 0)
            {
                WriteOutputBlocking(new AgentTerminalMessageDto(TerminalMessageTypes.Output, Data: new string(charBuffer, 0, tailCount)));
            }

            var exitCode = WaitForProcessExitCode(timeoutMs: 1200);
            WriteOutputBlocking(new AgentTerminalMessageDto(TerminalMessageTypes.Exit, ExitCode: exitCode));
        }
        catch (Exception ex)
        {
            WriteOutputBlocking(new AgentTerminalMessageDto(TerminalMessageTypes.Error, Code: "TERMINAL_ERROR", Message: ex.Message));
        }
        finally
        {
            _outputChannel.Writer.TryComplete();
            ShutdownNativeResources();
        }
    }

    private void WriteOutputBlocking(AgentTerminalMessageDto msg)
    {
        try
        {
            if (!_outputChannel.Writer.TryWrite(msg))
            {
                _outputChannel.Writer.WriteAsync(msg, _sessionCts.Token).AsTask().GetAwaiter().GetResult();
            }
        }
        catch
        {
        }
    }

    private async Task RunIdleWatchdogAsync()
    {
        var ct = _sessionCts.Token;
        while (!ct.IsCancellationRequested && Volatile.Read(ref _closed) == 0)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var lastTicks = Interlocked.Read(ref _lastActivityUtcTicks);
            var idle = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - lastTicks);
            if (idle >= IdleTimeout)
            {
                WriteOutputBlocking(new AgentTerminalMessageDto(
                    TerminalMessageTypes.Error,
                    Code: "TERMINAL_IDLE_TIMEOUT",
                    Message: "终端会话空闲超时，已自动关闭。"));
                ShutdownNativeResources();
                break;
            }
        }
    }

    private int WaitForProcessExitCode(uint timeoutMs)
    {
        IntPtr hProcess;
        lock (_handleLock)
        {
            hProcess = _processHandle;
        }

        if (hProcess == IntPtr.Zero)
            return 0;

        try
        {
            if (GetExitCodeProcess(hProcess, out var code) && code != StillActive)
                return unchecked((int)code);

            if (WaitForSingleObject(hProcess, timeoutMs) == WaitObject0 &&
                GetExitCodeProcess(hProcess, out code))
            {
                return unchecked((int)code);
            }
        }
        catch
        {
        }

        return 0;
    }

    private void ShutdownNativeResources()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        try { _sessionCts.Cancel(); } catch { }

        IntPtr hPC;
        IntPtr hProcess;
        IntPtr hThread;
        IntPtr hJob;
        lock (_handleLock)
        {
            hPC = _pseudoConsole;
            _pseudoConsole = IntPtr.Zero;
            hProcess = _processHandle;
            _processHandle = IntPtr.Zero;
            hThread = _threadHandle;
            _threadHandle = IntPtr.Zero;
            hJob = _jobHandle;
            _jobHandle = IntPtr.Zero;
        }

        // Terminate process & job first so no orphaned child processes linger.
        if (hProcess != IntPtr.Zero)
        {
            try
            {
                if (GetExitCodeProcess(hProcess, out var code) && code == StillActive)
                    TerminateProcess(hProcess, 0);
            }
            catch
            {
            }
        }

        if (hJob != IntPtr.Zero)
            CloseHandle(hJob);

        // ClosePseudoConsole triggers EOF on the output pipe, immediately unblocking ReadOutputLoop.
        if (hPC != IntPtr.Zero)
        {
            try { ClosePseudoConsole(hPC); } catch { }
        }

        try { _stdinStream.Dispose(); } catch { }
        try { _stdoutStream.Dispose(); } catch { }

        if (hThread != IntPtr.Zero)
            CloseHandle(hThread);
        if (hProcess != IntPtr.Zero)
            CloseHandle(hProcess);

        _outputChannel.Writer.TryComplete();
    }

    private void TouchActivity() =>
        Interlocked.Exchange(ref _lastActivityUtcTicks, DateTime.UtcNow.Ticks);

    private static (string ShellName, string CommandLine) ResolveShellCommand()
    {
        var psPath = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(psPath))
            return ("powershell.exe", $"\"{psPath}\" -NoLogo");

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        if (File.Exists(cmdPath))
            return ("cmd.exe", $"\"{cmdPath}\"");

        return ("cmd.exe", "cmd.exe");
    }

    private static string ResolveWorkingDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
            return home;
        return Environment.SystemDirectory;
    }

    private static IntPtr TryCreateKillOnCloseJob(IntPtr hProcess)
    {
        var hJob = CreateJobObjectW(IntPtr.Zero, null);
        if (hJob == IntPtr.Zero)
            return IntPtr.Zero;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
        if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()) ||
            !AssignProcessToJobObject(hJob, hProcess))
        {
            CloseHandle(hJob);
            return IntPtr.Zero;
        }

        return hJob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOEXW
    {
        public STARTUPINFOW StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(
        out IntPtr hReadPipe,
        out IntPtr hWritePipe,
        ref SECURITY_ATTRIBUTES lpPipeAttributes,
        int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(
        COORD size,
        IntPtr hInput,
        IntPtr hOutput,
        uint dwFlags,
        out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEXW lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
