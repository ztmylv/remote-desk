using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace RemoteDesk;

/// <summary>
/// Fast, non-blocking, ~2s cached per-PID GPU sampler for Ubuntu/Linux hosts.
/// Primary source: `nvidia-smi pmon -c 1 -s um` (SM % and FB MB).
/// Fallback/supplement: `nvidia-smi --query-compute-apps=pid,used_gpu_memory --format=csv,noheader,nounits`.
/// Uses strict timeouts and automatic backoff when `nvidia-smi` is absent (returning empty gracefully on non-NVIDIA hosts).
/// </summary>
internal sealed class LinuxProcessGpuSampler : IDisposable
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan InitialColdWaitBudget = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan NvidiaMissingCooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NvidiaErrorCooldown = TimeSpan.FromSeconds(15);

    private static readonly IReadOnlyDictionary<int, ProcessGpuUsage> EmptySnapshot =
        new Dictionary<int, ProcessGpuUsage>();

    private readonly object _sync = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private IReadOnlyDictionary<int, ProcessGpuUsage> _cachedSnapshot = EmptySnapshot;
    private DateTimeOffset _lastRefreshStartedUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextNvidiaAllowedUtc = DateTimeOffset.MinValue;
    private bool _hasCompletedOnce;
    private Task? _inFlightTask;
    private bool _disposed;

    public IReadOnlyDictionary<int, ProcessGpuUsage> GetLatestSnapshot()
    {
        if (_disposed || !OperatingSystem.IsLinux())
            return EmptySnapshot;

        Task? taskToWait = null;
        var shouldWaitCold = false;
        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            if (now < _nextNvidiaAllowedUtc)
                return _cachedSnapshot;

            var isStale = !_hasCompletedOnce || (now - _lastRefreshStartedUtc) >= CacheTtl;
            if (isStale && (_inFlightTask is null || _inFlightTask.IsCompleted))
            {
                _lastRefreshStartedUtc = now;
                _inFlightTask = Task.Run(RefreshInternalAsync);
            }

            if (!_hasCompletedOnce)
            {
                shouldWaitCold = true;
                taskToWait = _inFlightTask;
            }
            else
            {
                return _cachedSnapshot;
            }
        }

        if (shouldWaitCold && taskToWait is not null)
        {
            try
            {
                taskToWait.Wait(InitialColdWaitBudget);
            }
            catch
            {
            }
        }

        lock (_sync)
        {
            return _cachedSnapshot;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        _disposeCts.Dispose();
    }

    private async Task RefreshInternalAsync()
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        timeoutCts.CancelAfter(RefreshTimeout);
        var ct = timeoutCts.Token;
        var deadlineUtc = DateTimeOffset.UtcNow + RefreshTimeout;

        try
        {
            var pmonBudget = RemainingBudget(deadlineUtc, maxMs: 850);
            var (pmonOk, pmonOut, binaryMissing) = await RunNvidiaSmiAsync(
                ["pmon", "-c", "1", "-s", "um"],
                pmonBudget,
                ct).ConfigureAwait(false);

            if (binaryMissing)
            {
                lock (_sync)
                {
                    _cachedSnapshot = EmptySnapshot;
                    _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaMissingCooldown;
                    _hasCompletedOnce = true;
                }
                return;
            }

            Dictionary<int, ProcessGpuUsage> samples = pmonOk
                ? ProcessGpuParsers.ParseNvidiaSmiPmonOutput(pmonOut)
                : new Dictionary<int, ProcessGpuUsage>();

            var hasDedicatedMem = samples.Values.Any(v => v.GpuMemoryMb is > 0.0);
            if ((samples.Count == 0 || !hasDedicatedMem) && !ct.IsCancellationRequested)
            {
                var appsBudget = RemainingBudget(deadlineUtc, maxMs: 450);
                if (appsBudget > TimeSpan.FromMilliseconds(100))
                {
                    var (appsOk, appsOut, appsMissing) = await RunNvidiaSmiAsync(
                        ["--query-compute-apps=pid,used_gpu_memory", "--format=csv,noheader,nounits"],
                        appsBudget,
                        ct).ConfigureAwait(false);

                    if (appsMissing)
                    {
                        lock (_sync)
                        {
                            _cachedSnapshot = samples;
                            _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaMissingCooldown;
                            _hasCompletedOnce = true;
                        }
                        return;
                    }

                    if (appsOk)
                    {
                        var appsMap = ProcessGpuParsers.ParseNvidiaSmiComputeAppsCsv(appsOut);
                        samples = ProcessGpuParsers.MergeGpuSamples(samples, appsMap);
                    }
                    else if (!pmonOk)
                    {
                        lock (_sync)
                        {
                            _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaErrorCooldown;
                        }
                    }
                }
            }

            lock (_sync)
            {
                _cachedSnapshot = samples;
                _hasCompletedOnce = true;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaErrorCooldown;
                _hasCompletedOnce = true;
            }
        }
        catch
        {
            lock (_sync)
            {
                _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaErrorCooldown;
                _hasCompletedOnce = true;
            }
        }
    }

    private static async Task<(bool Ok, string? Output, bool BinaryMissing)> RunNvidiaSmiAsync(
        string[] args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero)
            return (false, null, false);

        Process? proc = null;
        try
        {
            var si = new ProcessStartInfo("nvidia-smi")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var arg in args)
                si.ArgumentList.Add(arg);

            proc = Process.Start(si);
            if (proc is null)
                return (false, null, true);

            using var cmdCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cmdCts.CancelAfter(timeout);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cmdCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cmdCts.Token);
            await proc.WaitForExitAsync(cmdCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            return proc.ExitCode == 0 ? (true, stdout, false) : (false, null, false);
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(proc);
            return (false, null, false);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            return (false, null, true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            TryKillProcess(proc);
            return (false, null, false);
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static TimeSpan RemainingBudget(DateTimeOffset deadlineUtc, int maxMs)
    {
        var remaining = deadlineUtc - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
            return TimeSpan.Zero;
        var cap = TimeSpan.FromMilliseconds(maxMs);
        return remaining < cap ? remaining : cap;
    }

    private static void TryKillProcess(Process? proc)
    {
        if (proc is null)
            return;
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}
