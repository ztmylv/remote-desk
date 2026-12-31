using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace RemoteDesk;

/// <summary>
/// Real POSIX PTY interactive terminal session running in the logged-in Linux
/// user context via a single-threaded fork-safe Python 3 `pty.fork()` + `TIOCSWINSZ`
/// helper bridge (never calling `fork()` inside the multithreaded .NET CLR).
/// </summary>
internal sealed class LinuxPtyTerminalSession : IAgentTerminalSession
{
    private const string PythonPtyHelperScript = """
import base64
import errno
import fcntl
import json
import os
import pty
import select
import signal
import struct
import sys
import termios

shell = sys.argv[1] if len(sys.argv) > 1 and sys.argv[1] else "/bin/bash"
cols = int(sys.argv[2]) if len(sys.argv) > 2 else 120
rows = int(sys.argv[3]) if len(sys.argv) > 3 else 32

def emit(obj):
    sys.stdout.write(json.dumps(obj, separators=(",", ":")) + "\n")
    sys.stdout.flush()

def set_winsize(fd, c, r):
    try:
        fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", max(8, r), max(20, c), 0, 0))
    except OSError:
        pass

def write_all(fd, data):
    view = memoryview(data)
    written = 0
    while written < len(data):
        try:
            n = os.write(fd, view[written:])
            if n <= 0:
                break
            written += n
        except BlockingIOError:
            select.select([], [fd], [], 0.1)
        except OSError:
            break

def send_sig(master_fd, child_pid, sig_name):
    name = (sig_name or "SIGINT").upper()
    if name == "EOF":
        write_all(master_fd, b"\x04")
        return
    if name == "SIGINT":
        try:
            fg = os.tcgetpgrp(master_fd)
            if fg > 0:
                os.killpg(fg, signal.SIGINT)
                return
        except OSError:
            pass
        write_all(master_fd, b"\x03")
        return
    if name == "SIGTERM":
        try:
            os.killpg(child_pid, signal.SIGTERM)
        except OSError:
            try:
                os.kill(child_pid, signal.SIGTERM)
            except OSError:
                pass
        return
    if name == "SIGKILL":
        try:
            os.killpg(child_pid, signal.SIGKILL)
        except OSError:
            pass

os.environ.setdefault("TERM", "xterm-256color")
os.environ.setdefault("COLORTERM", "truecolor")

child_pid, master_fd = pty.fork()
if child_pid == 0:
    try:
        home = os.path.expanduser("~")
        if home and os.path.isdir(home):
            os.chdir(home)
    except OSError:
        pass
    try:
        os.execvp(shell, [shell, "-i"])
    except OSError:
        os.execvp("/bin/sh", ["/bin/sh", "-i"])
    os._exit(127)

set_winsize(master_fd, cols, rows)
os.set_blocking(master_fd, False)
stdin_fd = sys.stdin.fileno()
os.set_blocking(stdin_fd, False)

stdin_buf = b""
closing = False

try:
    while True:
        rlist = [master_fd]
        if not closing:
            rlist.append(stdin_fd)
        try:
            ready, _, _ = select.select(rlist, [], [], 0.25)
        except InterruptedError:
            continue

        if master_fd in ready:
            try:
                chunk = os.read(master_fd, 4096)
                if not chunk:
                    break
                emit({"t": "o", "d": base64.b64encode(chunk).decode("ascii")})
            except BlockingIOError:
                pass
            except OSError as e:
                if e.errno == errno.EIO:
                    break
                break

        if stdin_fd in ready:
            try:
                raw = os.read(stdin_fd, 8192)
                if not raw:
                    closing = True
                    try:
                        os.killpg(child_pid, signal.SIGHUP)
                    except OSError:
                        pass
                    try:
                        os.killpg(child_pid, signal.SIGTERM)
                    except OSError:
                        pass
                    break
                stdin_buf += raw
                while b"\n" in stdin_buf:
                    line, stdin_buf = stdin_buf.split(b"\n", 1)
                    if not line.strip():
                        continue
                    try:
                        msg = json.loads(line.decode("utf-8", errors="replace"))
                    except Exception:
                        continue
                    kind = msg.get("t")
                    if kind == "i":
                        b64 = msg.get("d") or ""
                        try:
                            data = base64.b64decode(b64)
                        except Exception:
                            data = b""
                        if data:
                            write_all(master_fd, data)
                    elif kind == "r":
                        c = int(msg.get("c") or cols)
                        r = int(msg.get("r") or rows)
                        cols, rows = c, r
                        set_winsize(master_fd, c, r)
                        try:
                            os.killpg(child_pid, signal.SIGWINCH)
                        except OSError:
                            pass
                    elif kind == "s":
                        send_sig(master_fd, child_pid, msg.get("s"))
                    elif kind == "c":
                        closing = True
                        try:
                            os.killpg(child_pid, signal.SIGHUP)
                        except OSError:
                            pass
                        try:
                            os.killpg(child_pid, signal.SIGTERM)
                        except OSError:
                            pass
                        break
            except BlockingIOError:
                pass
            except OSError:
                break

        try:
            wpid, status = os.waitpid(child_pid, os.WNOHANG)
            if wpid == child_pid:
                while True:
                    try:
                        rem = os.read(master_fd, 4096)
                        if not rem:
                            break
                        emit({"t": "o", "d": base64.b64encode(rem).decode("ascii")})
                    except OSError:
                        break
                code = os.WEXITSTATUS(status) if os.WIFEXITED(status) else (128 + os.WTERMSIG(status) if os.WIFSIGNALED(status) else 0)
                emit({"t": "e", "c": code})
                sys.exit(0)
        except ChildProcessError:
            emit({"t": "e", "c": 0})
            sys.exit(0)
finally:
    try:
        os.close(master_fd)
    except OSError:
        pass
    try:
        wpid, status = os.waitpid(child_pid, os.WNOHANG)
        if wpid == 0:
            try:
                os.killpg(child_pid, signal.SIGTERM)
            except OSError:
                pass
            try:
                wpid, status = os.waitpid(child_pid, 0)
            except OSError:
                status = 0
        code = os.WEXITSTATUS(status) if os.WIFEXITED(status) else (128 + os.WTERMSIG(status) if os.WIFSIGNALED(status) else 0)
        emit({"t": "e", "c": code})
    except OSError:
        emit({"t": "e", "c": 0})
""";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Process _process;
    private readonly SemaphoreSlim _stdinLock = new(1, 1);
    private readonly Channel<AgentTerminalMessageDto> _outputChannel = Channel.CreateBounded<AgentTerminalMessageDto>(
        new BoundedChannelOptions(256)
        {
            SingleWriter = true,
            SingleReader = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _readerTask;
    private int _closed;

    private LinuxPtyTerminalSession(Process process, string shellName, int cols, int rows)
    {
        _process = process;
        ShellName = shellName;
        Cols = cols;
        Rows = rows;
        _readerTask = Task.Run(() => ReadHelperLoopAsync(_cts.Token));
    }

    public string ShellName { get; }
    public int Cols { get; private set; }
    public int Rows { get; private set; }

    public static AgentTerminalOpenResult TryOpenLocal(int cols, int rows)
    {
        if (!OperatingSystem.IsLinux())
        {
            return new AgentTerminalOpenResult(
                false,
                ErrorCode: LiteConsoleErrorCodes.NotImplemented,
                Message: "Linux PTY 终端仅在 Linux 系统上受支持。");
        }

        var (normCols, normRows) = LiteConsolePolicy.NormalizeTerminalSize(cols, rows);
        var shellPath = ResolveUserShell();
        var shellName = Path.GetFileName(shellPath);
        if (string.IsNullOrWhiteSpace(shellName))
            shellName = "bash";

        var pythonPath = ResolvePython3();
        if (string.IsNullOrEmpty(pythonPath))
        {
            return new AgentTerminalOpenResult(
                false,
                ErrorCode: "TERMINAL_UNAVAILABLE",
                Message: "当前系统缺少 python3，无法创建 POSIX PTY 终端会话。");
        }

        try
        {
            var si = new ProcessStartInfo(pythonPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
                si.WorkingDirectory = home;

            si.ArgumentList.Add("-u");
            si.ArgumentList.Add("-c");
            si.ArgumentList.Add(PythonPtyHelperScript);
            si.ArgumentList.Add(shellPath);
            si.ArgumentList.Add(normCols.ToString(CultureInfo.InvariantCulture));
            si.ArgumentList.Add(normRows.ToString(CultureInfo.InvariantCulture));

            var proc = Process.Start(si);
            if (proc is null)
            {
                return new AgentTerminalOpenResult(
                    false,
                    ErrorCode: "TERMINAL_START_FAILED",
                    Message: "无法启动 Linux PTY 终端辅助进程。");
            }

            var session = new LinuxPtyTerminalSession(proc, shellName, normCols, normRows);
            return new AgentTerminalOpenResult(true, session);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return new AgentTerminalOpenResult(
                false,
                ErrorCode: "TERMINAL_START_FAILED",
                Message: $"启动 Linux PTY 终端失败：{ex.Message}");
        }
    }

    public async IAsyncEnumerable<AgentTerminalMessageDto> ReadOutputAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var msg in _outputChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            yield return msg;
    }

    public Task SendInputAsync(string data, CancellationToken ct)
    {
        if (Volatile.Read(ref _closed) != 0 || string.IsNullOrEmpty(data))
            return Task.CompletedTask;

        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(data));
        return SendControlJsonAsync(new { t = "i", d = b64 }, ct);
    }

    public Task ResizeAsync(int cols, int rows, CancellationToken ct)
    {
        if (Volatile.Read(ref _closed) != 0)
            return Task.CompletedTask;

        var (normCols, normRows) = LiteConsolePolicy.NormalizeTerminalSize(cols, rows);
        Cols = normCols;
        Rows = normRows;
        return SendControlJsonAsync(new { t = "r", c = normCols, r = normRows }, ct);
    }

    public Task SendSignalAsync(string signal, CancellationToken ct)
    {
        if (Volatile.Read(ref _closed) != 0)
            return Task.CompletedTask;

        var normSig = string.IsNullOrWhiteSpace(signal) ? "SIGINT" : signal.Trim().ToUpperInvariant();
        return SendControlJsonAsync(new { t = "s", s = normSig }, ct);
    }

    public async Task CloseAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        try
        {
            using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            closeCts.CancelAfter(TimeSpan.FromMilliseconds(400));
            await SendControlJsonAsync(new { t = "c" }, closeCts.Token).ConfigureAwait(false);
        }
        catch
        {
        }

        try { _process.StandardInput.Close(); } catch { }

        try
        {
            if (!_process.HasExited)
            {
                using var waitCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
                try
                {
                    await _process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    try { _process.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch
        {
        }

        try { _cts.Cancel(); } catch { }
        _outputChannel.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync(CancellationToken.None).ConfigureAwait(false);
        try { await _readerTask.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false); } catch { }
        _process.Dispose();
        _stdinLock.Dispose();
        _cts.Dispose();
    }

    private async Task SendControlJsonAsync(object payload, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(payload, JsonOptions) + "\n";
        await _stdinLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_process.HasExited)
                return;
            await _process.StandardInput.WriteAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            _stdinLock.Release();
        }
    }

    private async Task ReadHelperLoopAsync(CancellationToken ct)
    {
        var utf8Decoder = Encoding.UTF8.GetDecoder();
        var charBuf = new char[8192];
        var emittedExit = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await _process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("t", out var typeProp))
                        continue;

                    var kind = typeProp.GetString();
                    if (kind == "o" && root.TryGetProperty("d", out var dataProp))
                    {
                        var b64 = dataProp.GetString();
                        if (string.IsNullOrEmpty(b64))
                            continue;
                        var bytes = Convert.FromBase64String(b64);
                        if (bytes.Length == 0)
                            continue;

                        var neededChars = utf8Decoder.GetCharCount(bytes, 0, bytes.Length, flush: false);
                        if (neededChars > charBuf.Length)
                            charBuf = new char[neededChars];
                        var charCount = utf8Decoder.GetChars(bytes, 0, bytes.Length, charBuf, 0, flush: false);
                        if (charCount > 0)
                        {
                            var text = new string(charBuf, 0, charCount);
                            await _outputChannel.Writer.WriteAsync(
                                new AgentTerminalMessageDto(TerminalMessageTypes.Output, Data: text),
                                ct).ConfigureAwait(false);
                        }
                    }
                    else if (kind == "e")
                    {
                        var code = root.TryGetProperty("c", out var codeProp) && codeProp.TryGetInt32(out var parsedCode)
                            ? parsedCode
                            : 0;
                        emittedExit = true;
                        await _outputChannel.Writer.WriteAsync(
                            new AgentTerminalMessageDto(TerminalMessageTypes.Exit, ExitCode: code),
                            ct).ConfigureAwait(false);
                        break;
                    }
                }
                catch (JsonException)
                {
                }
                catch (FormatException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (!emittedExit && Volatile.Read(ref _closed) == 0)
            {
                var exitCode = 0;
                try
                {
                    if (_process.HasExited)
                        exitCode = _process.ExitCode;
                }
                catch
                {
                }

                _outputChannel.Writer.TryWrite(new AgentTerminalMessageDto(TerminalMessageTypes.Exit, ExitCode: exitCode));
            }

            _outputChannel.Writer.TryComplete();
        }
    }

    internal static string ResolveUserShell()
    {
        var envShell = Environment.GetEnvironmentVariable("SHELL")?.Trim();
        if (!string.IsNullOrEmpty(envShell) && File.Exists(envShell))
            return envShell;

        if (File.Exists("/bin/bash"))
            return "/bin/bash";
        if (File.Exists("/usr/bin/bash"))
            return "/usr/bin/bash";
        return "/bin/sh";
    }

    private static string? ResolvePython3()
    {
        string[] fixedPaths = ["/usr/bin/python3", "/usr/local/bin/python3", "/bin/python3"];
        foreach (var path in fixedPaths)
        {
            if (File.Exists(path))
                return path;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                var candidate = Path.Combine(dir, "python3");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }
}
