using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RemoteDesk;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class WindowsHardwareMetricsSampler : IDisposable
{
    private const string DisplayAdapterClassSubKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private static readonly TimeSpan SnapshotCacheTtl = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan GpuRefreshInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan NvidiaSmiMissingCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan NvidiaSmiTimeout = TimeSpan.FromMilliseconds(2000);

    private readonly object _sync = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Action<string>? _logger;

    private ulong _prevIdleTicks;
    private ulong _prevKernelTicks;
    private ulong _prevUserTicks;
    private bool _hasCpuBaseline;
    private double _lastCpuPercent;

    private HardwareMetricsSnapshot? _cachedSnapshot;
    private DateTimeOffset _cachedSnapshotAtUtc = DateTimeOffset.MinValue;

    private GpuSample? _cachedGpu;
    private DateTimeOffset _lastGpuProbeUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextNvidiaSmiAllowedUtc = DateTimeOffset.MinValue;
    private string? _resolvedNvidiaSmiPath;
    private bool _nvidiaSmiLookedUp;
    private int _gpuRefreshInFlight;
    private bool _disposed;

    private readonly Lazy<(string? Name, long? VramTotalMb)> _fallbackAdapterInfo;

    internal sealed record GpuSample(
        string? Name,
        double? UtilizationPercent,
        long? MemoryUsedMb,
        long? MemoryTotalMb,
        double? TempC);

    public WindowsHardwareMetricsSampler(Action<string>? logger = null)
    {
        _logger = logger;
        _fallbackAdapterInfo = new Lazy<(string? Name, long? VramTotalMb)>(ReadFallbackGpuAdapterInfo);
        SeedCpuBaseline();
        TriggerBackgroundGpuRefreshIfNeeded(force: true);
    }

    /// <summary>
    /// Fast, non-blocking snapshot suitable for periodic sync checkins and HTTP polling.
    /// Uses a ~2 second cache and background GPU polling so callers never block on external tools.
    /// </summary>
    public HardwareMetricsSnapshot? GetCachedOrFastSnapshot()
    {
        if (_disposed)
            return _cachedSnapshot;

        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (_cachedSnapshot is not null && (now - _cachedSnapshotAtUtc) < SnapshotCacheTtl)
            {
                TriggerBackgroundGpuRefreshIfNeeded(force: false);
                return _cachedSnapshot;
            }
        }

        TriggerBackgroundGpuRefreshIfNeeded(force: false);
        return SampleCpuMemoryAndBuildSnapshot(now);
    }

    public async Task<HardwareMetricsSnapshot?> GetMetricsAsync(CancellationToken ct = default)
    {
        if (_disposed)
            return _cachedSnapshot;

        // If we haven't had enough elapsed time since construction for a meaningful CPU delta,
        // wait briefly once on the async metrics endpoint without blocking sync callers.
        var needsWarmup = false;
        lock (_sync)
        {
            needsWarmup = _cachedSnapshot is null && _hasCpuBaseline;
        }

        if (needsWarmup)
        {
            try
            {
                await Task.Delay(80, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }

        return GetCachedOrFastSnapshot();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        _disposeCts.Dispose();
    }

    private void SeedCpuBaseline()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            lock (_sync)
            {
                _prevIdleTicks = ToUInt64(idle);
                _prevKernelTicks = ToUInt64(kernel);
                _prevUserTicks = ToUInt64(user);
                _hasCpuBaseline = true;
            }
        }
    }

    private HardwareMetricsSnapshot? SampleCpuMemoryAndBuildSnapshot(DateTimeOffset now)
    {
        double? cpuPercent = SampleCpuPercent();
        var (memUsedMb, memTotalMb, memPercent) = SampleMemory();

        GpuSample? gpu;
        lock (_sync)
        {
            gpu = _cachedGpu;
        }

        string? gpuName = gpu?.Name;
        long? gpuMemTotalMb = gpu?.MemoryTotalMb;
        if (string.IsNullOrWhiteSpace(gpuName) || gpuMemTotalMb is null)
        {
            var fallback = _fallbackAdapterInfo.Value;
            gpuName ??= fallback.Name;
            gpuMemTotalMb ??= fallback.VramTotalMb;
        }

        var snapshot = LiteConsolePolicy.SanitizeHardwareMetrics(new HardwareMetricsSnapshot(
            CpuPercent: cpuPercent,
            MemoryUsedMb: memUsedMb,
            MemoryTotalMb: memTotalMb,
            MemoryPercent: memPercent,
            GpuPercent: gpu?.UtilizationPercent,
            GpuMemoryUsedMb: gpu?.MemoryUsedMb,
            GpuMemoryTotalMb: gpuMemTotalMb,
            GpuTempC: gpu?.TempC,
            GpuName: gpuName,
            SampledAtUtc: now.ToUnixTimeSeconds()));

        lock (_sync)
        {
            _cachedSnapshot = snapshot;
            _cachedSnapshotAtUtc = now;
        }

        return snapshot;
    }

    private double? SampleCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return null;

        var idle = ToUInt64(idleFt);
        var kernel = ToUInt64(kernelFt);
        var user = ToUInt64(userFt);

        lock (_sync)
        {
            if (!_hasCpuBaseline)
            {
                _prevIdleTicks = idle;
                _prevKernelTicks = kernel;
                _prevUserTicks = user;
                _hasCpuBaseline = true;
                return _lastCpuPercent;
            }

            var idleDelta = idle >= _prevIdleTicks ? idle - _prevIdleTicks : 0UL;
            var kernelDelta = kernel >= _prevKernelTicks ? kernel - _prevKernelTicks : 0UL;
            var userDelta = user >= _prevUserTicks ? user - _prevUserTicks : 0UL;

            // On Windows, kernel time includes idle time.
            var total = kernelDelta + userDelta;
            if (total == 0)
                return _lastCpuPercent;

            _prevIdleTicks = idle;
            _prevKernelTicks = kernel;
            _prevUserTicks = user;

            var busy = total > idleDelta ? total - idleDelta : 0UL;
            var pct = Math.Clamp((double)busy * 100.0 / total, 0.0, 100.0);
            _lastCpuPercent = Math.Round(pct, 1);
            return _lastCpuPercent;
        }
    }

    private static (long? UsedMb, long? TotalMb, double? Percent) SampleMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
            return (null, null, null);

        var totalBytes = mem.ullTotalPhys;
        var usedBytes = totalBytes > mem.ullAvailPhys ? totalBytes - mem.ullAvailPhys : 0UL;
        var totalMb = (long)(totalBytes / (1024UL * 1024UL));
        var usedMb = (long)(usedBytes / (1024UL * 1024UL));
        var pct = Math.Round(Math.Clamp((double)usedBytes * 100.0 / totalBytes, 0.0, 100.0), 1);
        return (usedMb, totalMb, pct);
    }

    private void TriggerBackgroundGpuRefreshIfNeeded(bool force)
    {
        if (_disposed)
            return;

        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (!force && (now - _lastGpuProbeUtc) < GpuRefreshInterval)
                return;
            if (now < _nextNvidiaSmiAllowedUtc)
                return;
        }

        if (Interlocked.CompareExchange(ref _gpuRefreshInFlight, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshGpuMetricsAsync(_disposeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger?.Invoke($"GPU metrics background probe error: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _gpuRefreshInFlight, 0);
            }
        });
    }

    private async Task RefreshGpuMetricsAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var smiPath = ResolveNvidiaSmiPath();
        if (string.IsNullOrEmpty(smiPath))
        {
            lock (_sync)
            {
                _lastGpuProbeUtc = now;
                _nextNvidiaSmiAllowedUtc = now + NvidiaSmiMissingCooldown;
            }
            return;
        }

        var sample = await QueryNvidiaSmiAsync(smiPath, ct).ConfigureAwait(false);
        lock (_sync)
        {
            _lastGpuProbeUtc = DateTimeOffset.UtcNow;
            if (sample is not null)
            {
                _cachedGpu = sample;
            }
            else
            {
                _nextNvidiaSmiAllowedUtc = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            }
        }
    }

    private string? ResolveNvidiaSmiPath()
    {
        lock (_sync)
        {
            if (_nvidiaSmiLookedUp)
                return _resolvedNvidiaSmiPath;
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
            _resolvedNvidiaSmiPath = found;
            _nvidiaSmiLookedUp = true;
        }

        return found;
    }

    private static async Task<GpuSample?> QueryNvidiaSmiAsync(string smiPath, CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = smiPath,
                Arguments = "--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu --format=csv,noheader,nounits",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            proc = Process.Start(psi);
            if (proc is null)
                return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(NvidiaSmiTimeout);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                return null;

            return ParseNvidiaSmiCsvLine(stdout);
        }
        catch (OperationCanceledException)
        {
            TryKillQuietly(proc);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            TryKillQuietly(proc);
            return null;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    internal static GpuSample? ParseNvidiaSmiCsvLine(string stdout)
    {
        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            var parts = line.Split(',');
            if (parts.Length < 5)
                continue;

            // If GPU name itself ever contains commas, take the last 4 columns as numeric fields.
            var n = parts.Length;
            var name = string.Join(",", parts[..(n - 4)]).Trim();
            var util = TryParseOptionalDouble(parts[n - 4]);
            var memUsed = TryParseOptionalLong(parts[n - 3]);
            var memTotal = TryParseOptionalLong(parts[n - 2]);
            var temp = TryParseOptionalDouble(parts[n - 1]);

            return new GpuSample(
                Name: string.IsNullOrWhiteSpace(name) ? null : name,
                UtilizationPercent: util,
                MemoryUsedMb: memUsed,
                MemoryTotalMb: memTotal,
                TempC: temp);
        }

        return null;
    }

    private static double? TryParseOptionalDouble(string raw)
    {
        var s = raw.Trim();
        if (string.IsNullOrEmpty(s) ||
            s.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("[N/A]", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("[Not Supported]", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && double.IsFinite(val)
            ? val
            : null;
    }

    private static long? TryParseOptionalLong(string raw)
    {
        var d = TryParseOptionalDouble(raw);
        if (d is null || d.Value < 0)
            return null;
        return (long)Math.Round(d.Value);
    }

    private static (string? Name, long? VramTotalMb) ReadFallbackGpuAdapterInfo()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var classKey = root.OpenSubKey(DisplayAdapterClassSubKey);
            if (classKey is not null)
            {
                string? bestName = null;
                long? bestVramMb = null;
                int bestRank = int.MaxValue;

                foreach (var subName in classKey.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit))
                        continue;

                    using var adapterKey = classKey.OpenSubKey(subName);
                    if (adapterKey is null)
                        continue;

                    var desc = (adapterKey.GetValue("DriverDesc") as string)?.Trim();
                    if (string.IsNullOrWhiteSpace(desc))
                        continue;

                    // Skip virtual/basic display adapters when a real GPU is present.
                    var isVirtual = desc.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase) ||
                                    desc.Contains("Parsec", StringComparison.OrdinalIgnoreCase) ||
                                    desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                                    desc.Contains("IddSample", StringComparison.OrdinalIgnoreCase);

                    long? vramMb = null;
                    var qwMem = adapterKey.GetValue("HardwareInformation.qwMemorySize");
                    if (qwMem is long lVal && lVal > 0)
                    {
                        vramMb = lVal / (1024L * 1024L);
                    }
                    else if (qwMem is byte[] bytes && bytes.Length >= 8)
                    {
                        var uVal = BitConverter.ToUInt64(bytes, 0);
                        if (uVal > 0)
                            vramMb = (long)(uVal / (1024UL * 1024UL));
                    }
                    else
                    {
                        var mem32 = adapterKey.GetValue("HardwareInformation.MemorySize");
                        if (mem32 is int iVal && iVal > 0)
                            vramMb = (uint)iVal / (1024L * 1024L);
                        else if (mem32 is byte[] b32 && b32.Length >= 4)
                        {
                            var uVal = BitConverter.ToUInt32(b32, 0);
                            if (uVal > 0)
                                vramMb = uVal / (1024L * 1024L);
                        }
                    }

                    int rank = isVirtual ? 3 :
                        desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? 0 :
                        desc.Contains("AMD", StringComparison.OrdinalIgnoreCase) || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? 1 :
                        2;

                    if (rank < bestRank || (rank == bestRank && (vramMb ?? 0) > (bestVramMb ?? 0)))
                    {
                        bestRank = rank;
                        bestName = desc;
                        bestVramMb = vramMb;
                    }
                }

                if (!string.IsNullOrWhiteSpace(bestName))
                    return (bestName, bestVramMb);
            }
        }
        catch
        {
        }

        try
        {
            var detected = HostServiceManager.DetectGpuEncoders().FirstOrDefault();
            if (detected is not null && !string.IsNullOrWhiteSpace(detected.AdapterName))
                return (detected.AdapterName, null);
        }
        catch
        {
        }

        return (null, null);
    }

    private static void TryKillQuietly(Process? proc)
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

    private static ulong ToUInt64(FILETIME ft) =>
        ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out FILETIME lpIdleTime,
        out FILETIME lpKernelTime,
        out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
