using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace RemoteDesk;

/// <summary>
/// Samples Linux host CPU, RAM, and GPU metrics with a ~2s cache so frequent
/// `/agent/v1/metrics` polls and sync heartbeats stay lightweight.
/// </summary>
internal sealed class LinuxHardwareMetricsSampler : IDisposable
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan NvidiaUnavailableBackoff = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMilliseconds(1500);

    private readonly SemaphoreSlim _sampleLock = new(1, 1);

    private HardwareMetricsSnapshot? _cachedSnapshot;
    private DateTimeOffset _cachedAtUtc = DateTimeOffset.MinValue;

    private bool _hasPrevCpu;
    private ulong _prevCpuTotal;
    private ulong _prevCpuIdle;

    private DateTimeOffset _nvidiaRetryAfterUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public async Task<HardwareMetricsSnapshot?> SampleAsync(CancellationToken ct = default)
    {
        if (_disposed)
            return null;

        var now = DateTimeOffset.UtcNow;
        var cached = _cachedSnapshot;
        if (cached is not null && now - _cachedAtUtc < CacheTtl)
            return cached;

        await _sampleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = DateTimeOffset.UtcNow;
            if (_cachedSnapshot is not null && now - _cachedAtUtc < CacheTtl)
                return _cachedSnapshot;

            var snapshot = await SampleUncachedAsync(ct).ConfigureAwait(false);
            _cachedSnapshot = snapshot;
            _cachedAtUtc = DateTimeOffset.UtcNow;
            return snapshot;
        }
        finally
        {
            _sampleLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sampleLock.Dispose();
    }

    private async Task<HardwareMetricsSnapshot?> SampleUncachedAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
            return null;

        var cpuPercent = await SampleCpuPercentAsync(ct).ConfigureAwait(false);
        var (memUsedMb, memTotalMb, memPercent) = ReadMemoryMetrics();
        var (gpuPercent, gpuMemUsedMb, gpuMemTotalMb, gpuTempC, gpuName) = await SampleGpuMetricsAsync(ct).ConfigureAwait(false);

        var raw = new HardwareMetricsSnapshot(
            CpuPercent: cpuPercent,
            MemoryUsedMb: memUsedMb,
            MemoryTotalMb: memTotalMb,
            MemoryPercent: memPercent,
            GpuPercent: gpuPercent,
            GpuMemoryUsedMb: gpuMemUsedMb,
            GpuMemoryTotalMb: gpuMemTotalMb,
            GpuTempC: gpuTempC,
            GpuName: gpuName,
            SampledAtUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        return LiteConsolePolicy.SanitizeHardwareMetrics(raw);
    }

    private async Task<double?> SampleCpuPercentAsync(CancellationToken ct)
    {
        if (!TryReadProcStatTotals(out var total1, out var idle1))
            return null;

        if (!_hasPrevCpu)
        {
            _prevCpuTotal = total1;
            _prevCpuIdle = idle1;
            _hasPrevCpu = true;

            try
            {
                await Task.Delay(120, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }

            if (!TryReadProcStatTotals(out var total2, out var idle2))
                return null;

            return ComputeCpuDelta(total1, idle1, total2, idle2);
        }

        var pct = ComputeCpuDelta(_prevCpuTotal, _prevCpuIdle, total1, idle1);
        _prevCpuTotal = total1;
        _prevCpuIdle = idle1;
        return pct;
    }

    private double? ComputeCpuDelta(ulong prevTotal, ulong prevIdle, ulong curTotal, ulong curIdle)
    {
        _prevCpuTotal = curTotal;
        _prevCpuIdle = curIdle;

        if (curTotal <= prevTotal)
            return null;

        var totalDelta = curTotal - prevTotal;
        var idleDelta = curIdle >= prevIdle ? curIdle - prevIdle : 0UL;
        if (totalDelta == 0)
            return null;

        var busy = totalDelta > idleDelta ? totalDelta - idleDelta : 0UL;
        return Math.Round(Math.Clamp(busy * 100.0 / totalDelta, 0.0, 100.0), 1);
    }

    private static bool TryReadProcStatTotals(out ulong total, out ulong idle)
    {
        total = 0;
        idle = 0;
        try
        {
            using var reader = new StreamReader("/proc/stat", Encoding.UTF8);
            var firstLine = reader.ReadLine();
            return TryParseProcStatLine(firstLine, out total, out idle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool TryParseProcStatLine(string? line, out ulong total, out ulong idle)
    {
        total = 0;
        idle = 0;
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5 || !string.Equals(parts[0], "cpu", StringComparison.Ordinal))
            return false;

        ulong sum = 0;
        ulong idleVal = 0;
        ulong iowaitVal = 0;
        for (var i = 1; i < parts.Length; i++)
        {
            if (!ulong.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var val))
                break;
            sum += val;
            if (i == 4)
                idleVal = val;
            else if (i == 5)
                iowaitVal = val;
        }

        if (sum == 0)
            return false;

        total = sum;
        idle = idleVal + iowaitVal;
        return true;
    }

    private static (long? UsedMb, long? TotalMb, double? Percent) ReadMemoryMetrics()
    {
        try
        {
            if (!File.Exists("/proc/meminfo"))
                return (null, null, null);
            return ParseProcMemInfo(File.ReadAllText("/proc/meminfo", Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, null, null);
        }
    }

    internal static (long? UsedMb, long? TotalMb, double? Percent) ParseProcMemInfo(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return (null, null, null);

        long totalKb = -1;
        long availKb = -1;
        long freeKb = 0;
        long buffersKb = 0;
        long cachedKb = 0;

        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = rawLine.IndexOf(':');
            if (colon <= 0)
                continue;

            var key = rawLine[..colon].Trim();
            var rest = rawLine[(colon + 1)..].Trim();
            var parts = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) || kb < 0)
                continue;

            switch (key)
            {
                case "MemTotal":
                    totalKb = kb;
                    break;
                case "MemAvailable":
                    availKb = kb;
                    break;
                case "MemFree":
                    freeKb = kb;
                    break;
                case "Buffers":
                    buffersKb = kb;
                    break;
                case "Cached":
                    cachedKb = kb;
                    break;
            }
        }

        if (totalKb <= 0)
            return (null, null, null);

        var effectiveAvailKb = availKb >= 0 ? availKb : Math.Min(totalKb, freeKb + buffersKb + cachedKb);
        var usedKb = Math.Max(0L, totalKb - effectiveAvailKb);
        var totalMb = totalKb / 1024;
        var usedMb = usedKb / 1024;
        var pct = Math.Round(Math.Clamp(usedKb * 100.0 / totalKb, 0.0, 100.0), 1);
        return (usedMb, totalMb, pct);
    }

    private async Task<(double? GpuPercent, long? GpuMemUsedMb, long? GpuMemTotalMb, double? GpuTempC, string? GpuName)> SampleGpuMetricsAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow >= _nvidiaRetryAfterUtc)
        {
            var nvidia = await TryQueryNvidiaSmiAsync(ct).ConfigureAwait(false);
            if (nvidia is not null)
                return nvidia.Value;
        }

        return TryReadSysfsDrmGpuMetrics();
    }

    private async Task<(double? GpuPercent, long? GpuMemUsedMb, long? GpuMemTotalMb, double? GpuTempC, string? GpuName)?> TryQueryNvidiaSmiAsync(CancellationToken ct)
    {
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
            si.ArgumentList.Add("--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu");
            si.ArgumentList.Add("--format=csv,noheader,nounits");

            using var proc = Process.Start(si);
            if (proc is null)
            {
                _nvidiaRetryAfterUtc = DateTimeOffset.UtcNow + NvidiaUnavailableBackoff;
                return null;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(CommandTimeout);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                _nvidiaRetryAfterUtc = DateTimeOffset.UtcNow + NvidiaUnavailableBackoff;
                return null;
            }

            var output = await stdoutTask.ConfigureAwait(false);
            var firstLine = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            var parsed = ParseNvidiaSmiCsvLine(firstLine);
            if (parsed is null)
                _nvidiaRetryAfterUtc = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            return parsed;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _nvidiaRetryAfterUtc = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            _nvidiaRetryAfterUtc = DateTimeOffset.UtcNow + NvidiaUnavailableBackoff;
            return null;
        }
    }

    internal static (double? GpuPercent, long? GpuMemUsedMb, long? GpuMemTotalMb, double? GpuTempC, string? GpuName)? ParseNvidiaSmiCsvLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var parts = line.Split(',');
        if (parts.Length < 5)
            return null;

        var name = parts[0].Trim();
        var util = TryParseDouble(parts[1]);
        var memUsed = TryParseLong(parts[2]);
        var memTotal = TryParseLong(parts[3]);
        var temp = TryParseDouble(parts[4]);

        if (string.IsNullOrEmpty(name) && util is null && memUsed is null && memTotal is null && temp is null)
            return null;

        return (util, memUsed, memTotal, temp, string.IsNullOrEmpty(name) ? null : name);
    }

    private static (double? GpuPercent, long? GpuMemUsedMb, long? GpuMemTotalMb, double? GpuTempC, string? GpuName) TryReadSysfsDrmGpuMetrics()
    {
        const string drmDir = "/sys/class/drm";
        if (!Directory.Exists(drmDir))
            return (null, null, null, null, null);

        try
        {
            var cardDirs = Directory.GetDirectories(drmDir, "card*")
                .Where(d =>
                {
                    var leaf = Path.GetFileName(d);
                    return leaf.Length > 4 && leaf.StartsWith("card", StringComparison.Ordinal) && leaf[4..].All(char.IsAsciiDigit);
                })
                .OrderBy(d => d, StringComparer.Ordinal);

            foreach (var cardDir in cardDirs)
            {
                var deviceDir = Path.Combine(cardDir, "device");
                if (!Directory.Exists(deviceDir))
                    continue;

                var gpuBusy = TryReadDoubleFile(Path.Combine(deviceDir, "gpu_busy_percent"));
                var vramUsedBytes = TryReadLongFile(Path.Combine(deviceDir, "mem_info_vram_used"));
                var vramTotalBytes = TryReadLongFile(Path.Combine(deviceDir, "mem_info_vram_total"));
                long? vramUsedMb = vramUsedBytes is >= 0 ? vramUsedBytes.Value / (1024 * 1024) : null;
                long? vramTotalMb = vramTotalBytes is >= 0 ? vramTotalBytes.Value / (1024 * 1024) : null;
                var tempC = TryReadHwmonTempC(Path.Combine(deviceDir, "hwmon"));
                var gpuName = TryReadDrmGpuName(deviceDir);

                if (gpuBusy is not null || vramUsedMb is not null || vramTotalMb is not null || tempC is not null || !string.IsNullOrEmpty(gpuName))
                {
                    return (gpuBusy, vramUsedMb, vramTotalMb, tempC, gpuName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return (null, null, null, null, null);
    }

    private static double? TryReadHwmonTempC(string hwmonRoot)
    {
        if (!Directory.Exists(hwmonRoot))
            return null;

        try
        {
            foreach (var hwmon in Directory.GetDirectories(hwmonRoot, "hwmon*").OrderBy(d => d, StringComparer.Ordinal))
            {
                var milliC = TryReadLongFile(Path.Combine(hwmon, "temp1_input"));
                if (milliC is > -50000 and < 200000)
                    return Math.Round(milliC.Value / 1000.0, 1);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string? TryReadDrmGpuName(string deviceDir)
    {
        var productName = TryReadTrimmedFile(Path.Combine(deviceDir, "product_name"));
        if (!string.IsNullOrEmpty(productName))
            return productName;

        var vendorHex = TryReadTrimmedFile(Path.Combine(deviceDir, "vendor"));
        var vendorLabel = vendorHex?.ToLowerInvariant() switch
        {
            "0x10de" => "NVIDIA GPU",
            "0x1002" => "AMD Radeon GPU",
            "0x8086" => "Intel Graphics",
            _ => null,
        };

        var uevent = TryReadTrimmedFile(Path.Combine(deviceDir, "uevent"));
        if (!string.IsNullOrEmpty(uevent))
        {
            foreach (var line in uevent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("DRIVER=", StringComparison.Ordinal))
                {
                    var drv = line["DRIVER=".Length..].Trim();
                    if (!string.IsNullOrEmpty(drv))
                        return vendorLabel is not null ? $"{vendorLabel} ({drv})" : drv;
                }
            }
        }

        return vendorLabel;
    }

    private static double? TryReadDoubleFile(string path) => TryParseDouble(TryReadTrimmedFile(path));

    private static long? TryReadLongFile(string path) => TryParseLong(TryReadTrimmedFile(path));

    private static string? TryReadTrimmedFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path, Encoding.UTF8).Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? TryParseDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && double.IsFinite(val)
            ? val
            : null;
    }

    private static long? TryParseLong(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
            return val;
        if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            return (long)Math.Round(d);
        return null;
    }
}
