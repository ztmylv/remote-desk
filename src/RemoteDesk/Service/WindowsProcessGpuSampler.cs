using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RemoteDesk;

/// <summary>
/// Fast, non-blocking, ~2s cached per-PID GPU utilization and dedicated VRAM sampler for Windows.
/// Primary source: native Win32 PDH wildcard counters (`\GPU Engine(*)\Utilization Percentage`
/// and `\GPU Process Memory(*)\Dedicated Usage`) supporting NVIDIA, AMD, and Intel GPUs.
/// Supplement/fallback: `nvidia-smi pmon -c 1 -s um` and `--query-compute-apps` when PDH returns
/// empty or lacks dedicated GPU memory metrics.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class WindowsProcessGpuSampler : IDisposable
{
    private const uint PdhSuccess = 0x00000000;
    private const uint PdhMoreData = 0x800007D2;
    private const uint PdhCStatusValidData = 0x00000000;
    private const uint PdhCStatusNewData = 0x00000001;
    private const uint PdhFmtDouble = 0x00000200;
    private const uint MaxPdhBufferBytes = 32 * 1024 * 1024;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan InitialColdWaitBudget = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan PdhSampleDelay = TimeSpan.FromMilliseconds(150);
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
    private bool _nvidiaPathLookedUp;
    private string? _nvidiaSmiPath;
    private bool _disposed;

    /// <summary>
    /// Returns the latest cached per-PID GPU map without blocking process enumeration.
    /// Triggers an asynchronous background refresh whenever the cache is older than ~2s.
    /// On the very first cold call, waits briefly (up to 450ms) so initial results are populated
    /// without ever exceeding the strict latency budget or failing process listing.
    /// </summary>
    public IReadOnlyDictionary<int, ProcessGpuUsage> GetLatestSnapshot()
    {
        if (_disposed)
            return EmptySnapshot;

        Task? taskToWait = null;
        var shouldWaitCold = false;
        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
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
            var samples = await SampleViaPdhAsync(ct).ConfigureAwait(false);
            var hasDedicatedMem = samples.Values.Any(v => v.GpuMemoryMb is > 0.0);

            if ((samples.Count == 0 || !hasDedicatedMem) &&
                !ct.IsCancellationRequested &&
                DateTimeOffset.UtcNow < deadlineUtc - TimeSpan.FromMilliseconds(120))
            {
                var nvidiaSupplement = await TrySampleViaNvidiaSmiAsync(deadlineUtc, ct).ConfigureAwait(false);
                if (nvidiaSupplement is { Count: > 0 })
                {
                    samples = ProcessGpuParsers.MergeGpuSamples(samples, nvidiaSupplement);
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
                _hasCompletedOnce = true;
            }
        }
        catch
        {
            lock (_sync)
            {
                _hasCompletedOnce = true;
            }
        }
    }

    private static async Task<Dictionary<int, ProcessGpuUsage>> SampleViaPdhAsync(CancellationToken ct)
    {
        var result = new Dictionary<int, ProcessGpuUsage>();
        if (ct.IsCancellationRequested)
            return result;

        var hQuery = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out hQuery) != PdhSuccess || hQuery == IntPtr.Zero)
                return result;

            var hasUtil = PdhAddEnglishCounterW(
                hQuery,
                @"\GPU Engine(*)\Utilization Percentage",
                IntPtr.Zero,
                out var hUtilCounter) == PdhSuccess && hUtilCounter != IntPtr.Zero;

            var hasMem = PdhAddEnglishCounterW(
                hQuery,
                @"\GPU Process Memory(*)\Dedicated Usage",
                IntPtr.Zero,
                out var hMemCounter) == PdhSuccess && hMemCounter != IntPtr.Zero;

            if (!hasUtil && !hasMem)
                return result;

            if (PdhCollectQueryData(hQuery) != PdhSuccess)
                return result;

            if (hasUtil)
            {
                await Task.Delay(PdhSampleDelay, ct).ConfigureAwait(false);
                if (PdhCollectQueryData(hQuery) != PdhSuccess)
                    return result;
            }

            var utilByPid = hasUtil ? ReadCounterSumByPid(hUtilCounter) : new Dictionary<int, double>();
            var memBytesByPid = hasMem ? ReadCounterSumByPid(hMemCounter) : new Dictionary<int, double>();

            var allPids = new HashSet<int>(utilByPid.Keys);
            allPids.UnionWith(memBytesByPid.Keys);

            foreach (var pid in allPids)
            {
                double? pct = null;
                if (utilByPid.TryGetValue(pid, out var rawPct) && double.IsFinite(rawPct) && rawPct >= 0.05)
                {
                    pct = Math.Round(Math.Clamp(rawPct, 0.0, 100.0), 1);
                }

                double? memMb = null;
                if (memBytesByPid.TryGetValue(pid, out var rawBytes) && double.IsFinite(rawBytes) && rawBytes > 0.0)
                {
                    var mb = rawBytes / 1048576.0;
                    if (mb >= 0.05)
                        memMb = Math.Round(mb, 1);
                }

                if (pct is not null || memMb is not null)
                {
                    result[pid] = new ProcessGpuUsage(pct, memMb);
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }
        finally
        {
            if (hQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(hQuery); } catch { }
            }
        }

        return result;
    }

    private static Dictionary<int, double> ReadCounterSumByPid(IntPtr hCounter)
    {
        var sums = new Dictionary<int, double>();
        uint bufferSize = 0;
        uint itemCount = 0;

        var status = PdhGetFormattedCounterArrayW(hCounter, PdhFmtDouble, ref bufferSize, ref itemCount, IntPtr.Zero);
        if (status != PdhMoreData || bufferSize == 0 || bufferSize > MaxPdhBufferBytes || itemCount == 0)
            return sums;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var allocBytes = bufferSize;
            var buffer = Marshal.AllocHGlobal((int)allocBytes);
            try
            {
                status = PdhGetFormattedCounterArrayW(hCounter, PdhFmtDouble, ref bufferSize, ref itemCount, buffer);
                if (status == PdhMoreData && bufferSize > allocBytes && bufferSize <= MaxPdhBufferBytes)
                    continue;
                if (status != PdhSuccess)
                    return sums;

                var stride = Marshal.SizeOf<PdhFmtCounterValueItemW>();
                for (uint i = 0; i < itemCount; i++)
                {
                    var item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(IntPtr.Add(buffer, (int)(i * stride)));
                    if (item.FmtValue.CStatus != PdhCStatusValidData && item.FmtValue.CStatus != PdhCStatusNewData)
                        continue;

                    var val = item.FmtValue.DoubleValue;
                    if (!double.IsFinite(val) || val <= 0.0)
                        continue;

                    if (item.SzName == IntPtr.Zero)
                        continue;

                    var instanceName = Marshal.PtrToStringUni(item.SzName);
                    if (!ProcessGpuParsers.TryParsePdhInstancePid(instanceName, out var pid))
                        continue;

                    sums[pid] = sums.TryGetValue(pid, out var existing) ? existing + val : val;
                }
                return sums;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return sums;
    }

    private async Task<Dictionary<int, ProcessGpuUsage>?> TrySampleViaNvidiaSmiAsync(
        DateTimeOffset deadlineUtc,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (now < _nextNvidiaAllowedUtc)
                return null;
        }

        var smiPath = ResolveNvidiaSmiPath();
        if (string.IsNullOrEmpty(smiPath))
        {
            lock (_sync)
            {
                _nextNvidiaAllowedUtc = now + NvidiaMissingCooldown;
            }
            return null;
        }

        var pmonBudget = RemainingBudget(deadlineUtc, maxMs: 700);
        if (pmonBudget <= TimeSpan.FromMilliseconds(100))
            return null;

        var (pmonOk, pmonOut, pmonMissing) = await RunNvidiaSmiCommandAsync(smiPath, "pmon -c 1 -s um", pmonBudget, ct).ConfigureAwait(false);
        if (pmonMissing)
        {
            lock (_sync)
            {
                _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaMissingCooldown;
            }
            return null;
        }

        Dictionary<int, ProcessGpuUsage>? merged = pmonOk
            ? ProcessGpuParsers.ParseNvidiaSmiPmonOutput(pmonOut)
            : null;

        var hasMem = merged is not null && merged.Values.Any(v => v.GpuMemoryMb is > 0.0);
        if (!hasMem && !ct.IsCancellationRequested)
        {
            var appsBudget = RemainingBudget(deadlineUtc, maxMs: 450);
            if (appsBudget > TimeSpan.FromMilliseconds(100))
            {
                var (appsOk, appsOut, appsMissing) = await RunNvidiaSmiCommandAsync(
                    smiPath,
                    "--query-compute-apps=pid,used_gpu_memory --format=csv,noheader,nounits",
                    appsBudget,
                    ct).ConfigureAwait(false);
                if (appsMissing)
                {
                    lock (_sync)
                    {
                        _nextNvidiaAllowedUtc = DateTimeOffset.UtcNow + NvidiaMissingCooldown;
                    }
                    return merged;
                }

                if (appsOk)
                {
                    var appsMap = ProcessGpuParsers.ParseNvidiaSmiComputeAppsCsv(appsOut);
                    merged = ProcessGpuParsers.MergeGpuSamples(merged, appsMap);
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

        return merged;
    }

    private string? ResolveNvidiaSmiPath()
    {
        lock (_sync)
        {
            if (_nvidiaPathLookedUp)
                return _nvidiaSmiPath;
        }

        string? found = null;
        string[] candidates =
        [
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                found = candidate;
                break;
            }
        }

        if (found is null)
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    var candidate = Path.Combine(dir, "nvidia-smi.exe");
                    if (File.Exists(candidate))
                    {
                        found = candidate;
                        break;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }

        lock (_sync)
        {
            _nvidiaSmiPath = found;
            _nvidiaPathLookedUp = true;
        }

        return found;
    }

    private static async Task<(bool Ok, string? Output, bool BinaryMissing)> RunNvidiaSmiCommandAsync(
        string smiPath,
        string arguments,
        TimeSpan timeout,
        CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = smiPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };

            proc = Process.Start(psi);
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
        catch (Win32Exception)
        {
            return (false, null, true);
        }
        catch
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

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItemW
    {
        public IntPtr SzName;
        public PdhFmtCounterValue FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(
        IntPtr hQuery,
        string szFullCounterPath,
        IntPtr dwUserData,
        out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(
        IntPtr hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        ref uint lpdwItemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);
}
