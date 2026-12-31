using System.Globalization;

namespace RemoteDesk;

internal readonly record struct ProcessGpuUsage(
    double? GpuPercent = null,
    double? GpuMemoryMb = null);

/// <summary>
/// Pure cross-platform parsing and aggregation helpers for per-process GPU telemetry
/// (Windows PDH GPU Engine / GPU Process Memory instance names, NVIDIA `nvidia-smi pmon`,
/// and `nvidia-smi --query-compute-apps`).
/// </summary>
internal static class ProcessGpuParsers
{
    /// <summary>
    /// Extracts the process ID from a Windows PDH GPU counter instance name such as
    /// `pid_1234_luid_0x00000000_0x0000D5C8_phys_0_eng_0_engtype_3D` or
    /// `pid_1234_luid_0x00000000_0x0000D5C8_phys_0`.
    /// </summary>
    public static bool TryParsePdhInstancePid(string? instanceName, out int pid)
    {
        pid = 0;
        if (string.IsNullOrWhiteSpace(instanceName))
            return false;

        var span = instanceName.AsSpan().Trim();
        var idx = span.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return false;

        // Require `pid_` to begin the instance name or follow an underscore / whitespace separator.
        if (idx > 0 && span[idx - 1] != '_' && !char.IsWhiteSpace(span[idx - 1]))
            return false;

        var digitsStart = idx + 4;
        if (digitsStart >= span.Length)
            return false;

        var digitsEnd = digitsStart;
        while (digitsEnd < span.Length && char.IsAsciiDigit(span[digitsEnd]))
            digitsEnd++;

        if (digitsEnd == digitsStart)
            return false;

        // Must end at string boundary or underscore so `pid_12abc` is rejected.
        if (digitsEnd < span.Length && span[digitsEnd] != '_')
            return false;

        if (!int.TryParse(span[digitsStart..digitsEnd], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            return false;

        pid = parsed;
        return true;
    }

    /// <summary>
    /// Parses stdout from `nvidia-smi pmon -c 1 -s um`.
    /// Dynamically detects `pid`, `sm`, and `fb` column positions from the `# gpu ...` header
    /// so both older 9-column and newer 12-column (with jpg/ofa/ccpm) NVIDIA drivers work cleanly.
    /// Aggregates multiple rows for the same PID across GPUs.
    /// </summary>
    public static Dictionary<int, ProcessGpuUsage> ParseNvidiaSmiPmonOutput(string? stdout)
    {
        var result = new Dictionary<int, ProcessGpuUsage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return result;

        var pidCol = -1;
        var smCol = -1;
        var fbCol = -1;
        var headerParsed = false;

        var lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith('#'))
            {
                if (!headerParsed)
                {
                    var headerTokens = line.TrimStart('#').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var foundPid = FindColumnIndex(headerTokens, "pid");
                    var foundSm = FindColumnIndex(headerTokens, "sm");
                    var foundFb = FindColumnIndex(headerTokens, "fb");
                    if (foundPid >= 0 && (foundSm >= 0 || foundFb >= 0))
                    {
                        pidCol = foundPid;
                        smCol = foundSm;
                        fbCol = foundFb;
                        headerParsed = true;
                    }
                }
                continue;
            }

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4)
                continue;

            var effectivePidCol = headerParsed ? pidCol : 1;
            var effectiveSmCol = headerParsed ? smCol : 3;
            var effectiveFbCol = headerParsed
                ? fbCol
                : (tokens.Length >= 11 ? 9 : (tokens.Length >= 9 ? 7 : -1));

            if (effectivePidCol < 0 || effectivePidCol >= tokens.Length)
                continue;

            if (!int.TryParse(tokens[effectivePidCol], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                continue;

            double? smPct = null;
            if (effectiveSmCol >= 0 && effectiveSmCol < tokens.Length)
                smPct = TryParseNonNegativeMetric(tokens[effectiveSmCol]);

            double? fbMb = null;
            if (effectiveFbCol >= 0 && effectiveFbCol < tokens.Length)
                fbMb = TryParseNonNegativeMetric(tokens[effectiveFbCol]);

            if (smPct is null && fbMb is null)
                continue;

            if (smPct.HasValue)
                smPct = Math.Round(Math.Clamp(smPct.Value, 0.0, 100.0), 1);
            if (fbMb.HasValue)
                fbMb = Math.Round(Math.Max(0.0, fbMb.Value), 1);

            if (result.TryGetValue(pid, out var existing))
            {
                double? mergedPct = (existing.GpuPercent, smPct) switch
                {
                    (double a, double b) => Math.Round(Math.Clamp(a + b, 0.0, 100.0), 1),
                    (double a, null) => a,
                    (null, double b) => b,
                    _ => null,
                };
                double? mergedMem = (existing.GpuMemoryMb, fbMb) switch
                {
                    (double a, double b) => Math.Round(a + b, 1),
                    (double a, null) => a,
                    (null, double b) => b,
                    _ => null,
                };
                result[pid] = new ProcessGpuUsage(mergedPct, mergedMem);
            }
            else
            {
                result[pid] = new ProcessGpuUsage(smPct, fbMb);
            }
        }

        return result;
    }

    /// <summary>
    /// Parses stdout from `nvidia-smi --query-compute-apps=pid,used_gpu_memory --format=csv,noheader,nounits`.
    /// </summary>
    public static Dictionary<int, ProcessGpuUsage> ParseNvidiaSmiComputeAppsCsv(string? stdout)
    {
        var result = new Dictionary<int, ProcessGpuUsage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return result;

        var lines = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var parts = line.Split(',');
            if (parts.Length < 2)
                continue;

            if (!int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                continue;

            var memMb = TryParseNonNegativeMetric(parts[1]);
            if (memMb is null)
                continue;

            var roundedMem = Math.Round(Math.Max(0.0, memMb.Value), 1);
            if (result.TryGetValue(pid, out var existing))
            {
                var total = Math.Round((existing.GpuMemoryMb ?? 0.0) + roundedMem, 1);
                result[pid] = existing with { GpuMemoryMb = total };
            }
            else
            {
                result[pid] = new ProcessGpuUsage(GpuPercent: null, GpuMemoryMb: roundedMem);
            }
        }

        return result;
    }

    /// <summary>
    /// Merges a primary per-PID GPU map (e.g. Windows PDH or `nvidia-smi pmon`) with a supplement map
    /// (e.g. `nvidia-smi pmon` or `--query-compute-apps`), preserving primary values while filling in
    /// missing utilization or dedicated VRAM entries.
    /// </summary>
    public static Dictionary<int, ProcessGpuUsage> MergeGpuSamples(
        IReadOnlyDictionary<int, ProcessGpuUsage>? primary,
        IReadOnlyDictionary<int, ProcessGpuUsage>? supplement)
    {
        var merged = new Dictionary<int, ProcessGpuUsage>();
        if (primary is not null)
        {
            foreach (var kv in primary)
                merged[kv.Key] = kv.Value;
        }

        if (supplement is null || supplement.Count == 0)
            return merged;

        foreach (var (pid, sup) in supplement)
        {
            if (merged.TryGetValue(pid, out var cur))
            {
                var pct = cur.GpuPercent ?? sup.GpuPercent;
                var mem = cur.GpuMemoryMb is > 0.0
                    ? cur.GpuMemoryMb
                    : (sup.GpuMemoryMb is > 0.0 ? sup.GpuMemoryMb : (cur.GpuMemoryMb ?? sup.GpuMemoryMb));
                merged[pid] = new ProcessGpuUsage(pct, mem);
            }
            else
            {
                merged[pid] = sup;
            }
        }

        return merged;
    }

    private static int FindColumnIndex(string[] headers, string name)
    {
        for (var i = 0; i < headers.Length; i++)
        {
            if (string.Equals(headers[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static double? TryParseNonNegativeMetric(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed == "-" ||
            trimmed.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("[N/A]", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("[Not Supported]", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
            double.IsFinite(val) &&
            val >= 0.0)
        {
            return val;
        }

        return null;
    }
}
