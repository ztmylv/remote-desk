#if os(macOS)
import Foundation
import IOKit
import Metal
import Darwin

/// Samples lightweight macOS CPU, RAM, and GPU metrics using Darwin Mach `host_statistics64`,
/// `ProcessInfo.physicalMemory`, `MTLCreateSystemDefaultDevice`, and IOKit `IOAccelerator`
/// `PerformanceStatistics`, with an optional non-blocking cache for GUI/daemon checkins.
public final class MacHardwareMetricsSampler: @unchecked Sendable {
    private struct CpuTicks {
        let user: UInt64
        let system: UInt64
        let idle: UInt64
        let nice: UInt64

        var total: UInt64 { user &+ system &+ idle &+ nice }
        var busy: UInt64 { user &+ system &+ nice }
    }

    private let lock = NSLock()
    private let defaultCacheTtlSeconds: TimeInterval
    private var previousTicks: CpuTicks?
    private var cachedSnapshot: HardwareMetricsSnapshot?
    private var cachedAt: Date?

    public init(defaultCacheTtlSeconds: TimeInterval = 2.0) {
        self.defaultCacheTtlSeconds = max(0.0, defaultCacheTtlSeconds)
    }

    public func sample() -> HardwareMetricsSnapshot {
        let cpuPercent = sampleCpuPercent()
        let mem = sampleMemory()
        let gpu = sampleGpu()

        let raw = HardwareMetricsSnapshot(
            cpuPercent: cpuPercent,
            memoryUsedMb: mem.usedMb,
            memoryTotalMb: mem.totalMb,
            memoryPercent: mem.percent,
            gpuPercent: gpu.percent,
            gpuMemoryUsedMb: gpu.usedMb,
            gpuMemoryTotalMb: gpu.totalMb,
            gpuTempC: gpu.tempC,
            gpuName: gpu.name,
            sampledAtUtc: Int64(Date().timeIntervalSince1970)
        )
        let sanitized = LiteConsolePolicy.sanitizeHardwareMetrics(raw) ?? raw
        lock.withLock {
            cachedSnapshot = sanitized
            cachedAt = Date()
        }
        return sanitized
    }

    public func sampleCached(maxAgeSeconds: TimeInterval? = nil) -> HardwareMetricsSnapshot {
        let ttl = max(0.0, maxAgeSeconds ?? defaultCacheTtlSeconds)
        if ttl > 0, let fresh = readFreshCachedSnapshot(maxAgeSeconds: ttl) {
            return fresh
        }
        return sample()
    }

    /// Non-blocking cached sample safe to await from `@MainActor` (e.g. `AppViewModel`).
    /// Returns immediately when a recent snapshot is cached; otherwise samples on a detached utility task.
    public func sampleCachedAsync(maxAgeSeconds: TimeInterval? = nil) async -> HardwareMetricsSnapshot {
        let ttl = max(0.0, maxAgeSeconds ?? defaultCacheTtlSeconds)
        if ttl > 0, let fresh = readFreshCachedSnapshot(maxAgeSeconds: ttl) {
            return fresh
        }
        return await Task.detached(priority: .utility) { [self] in
            self.sample()
        }.value
    }

    private func readFreshCachedSnapshot(maxAgeSeconds: TimeInterval) -> HardwareMetricsSnapshot? {
        lock.withLock {
            guard let snap = cachedSnapshot, let ts = cachedAt else {
                return nil
            }
            if Date().timeIntervalSince(ts) <= maxAgeSeconds {
                return snap
            }
            return nil
        }
    }

    private func sampleCpuPercent() -> Double? {
        guard let current = readCpuTicks() else { return nil }
        let prev: CpuTicks? = lock.withLock {
            let old = previousTicks
            previousTicks = current
            return old
        }

        if let prev {
            let deltaTotal = current.total &- prev.total
            let deltaBusy = current.busy &- prev.busy
            if deltaTotal > 0 {
                return (Double(deltaBusy) / Double(deltaTotal)) * 100.0
            }
            return 0.0
        }

        // First call: take a short 50ms delta sample so initial dashboard view is populated.
        usleep(50_000)
        guard let second = readCpuTicks() else { return nil }
        lock.withLock {
            previousTicks = second
        }
        let deltaTotal = second.total &- current.total
        let deltaBusy = second.busy &- current.busy
        guard deltaTotal > 0 else { return 0.0 }
        return (Double(deltaBusy) / Double(deltaTotal)) * 100.0
    }

    private func readCpuTicks() -> CpuTicks? {
        var info = host_cpu_load_info_data_t()
        var count = mach_msg_type_number_t(
            MemoryLayout<host_cpu_load_info_data_t>.stride / MemoryLayout<integer_t>.stride
        )
        let host = mach_host_self()
        defer { mach_port_deallocate(mach_task_self_, host) }

        let kr: kern_return_t = withUnsafeMutablePointer(to: &info) { ptr in
            ptr.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { intPtr in
                host_statistics64(host, HOST_CPU_LOAD_INFO, intPtr, &count)
            }
        }
        guard kr == KERN_SUCCESS else { return nil }
        return CpuTicks(
            user: UInt64(info.cpu_ticks.0),
            system: UInt64(info.cpu_ticks.1),
            idle: UInt64(info.cpu_ticks.2),
            nice: UInt64(info.cpu_ticks.3)
        )
    }

    private func sampleMemory() -> (usedMb: Int64?, totalMb: Int64?, percent: Double?) {
        let totalBytes = ProcessInfo.processInfo.physicalMemory
        let totalMb = Int64(totalBytes / (1024 * 1024))

        var vmStats = vm_statistics64_data_t()
        var count = mach_msg_type_number_t(
            MemoryLayout<vm_statistics64_data_t>.stride / MemoryLayout<integer_t>.stride
        )
        let host = mach_host_self()
        defer { mach_port_deallocate(mach_task_self_, host) }

        let kr: kern_return_t = withUnsafeMutablePointer(to: &vmStats) { ptr in
            ptr.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { intPtr in
                host_statistics64(host, HOST_VM_INFO64, intPtr, &count)
            }
        }
        guard kr == KERN_SUCCESS else {
            return (nil, totalMb, nil)
        }

        let pageSize = UInt64(max(1, getpagesize()))
        let usedPages = UInt64(vmStats.active_count)
            &+ UInt64(vmStats.wire_count)
            &+ UInt64(vmStats.compressor_page_count)
        let usedBytes = min(totalBytes, usedPages &* pageSize)
        let usedMb = Int64(usedBytes / (1024 * 1024))
        let pct = totalBytes > 0 ? (Double(usedBytes) / Double(totalBytes)) * 100.0 : 0.0
        return (usedMb, totalMb, pct)
    }

    private func sampleGpu() -> (name: String?, percent: Double?, usedMb: Int64?, totalMb: Int64?, tempC: Double?) {
        var name: String? = nil
        var percent: Double? = nil
        var usedMb: Int64? = nil
        var totalMb: Int64? = nil
        var tempC: Double? = nil

        if let device = MTLCreateSystemDefaultDevice() {
            name = device.name
            let maxWorkingSet = device.recommendedMaxWorkingSetSize
            if maxWorkingSet > 0 {
                totalMb = Int64(maxWorkingSet / (1024 * 1024))
            }
            let currentAlloc = device.currentAllocatedSize
            if currentAlloc > 0 {
                usedMb = Int64(currentAlloc / (1024 * 1024))
            }
        }

        // Best-effort IOKit IOAccelerator PerformanceStatistics probe for real GPU utilization & VRAM.
        var iterator: io_iterator_t = 0
        let kr = IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &iterator)
        if kr == KERN_SUCCESS {
            defer { IOObjectRelease(iterator) }
            var service = IOIteratorNext(iterator)
            while service != 0 {
                defer {
                    IOObjectRelease(service)
                    service = IOIteratorNext(iterator)
                }
                if let cfProps = IORegistryEntryCreateCFProperty(
                    service,
                    "PerformanceStatistics" as CFString,
                    kCFAllocatorDefault,
                    0
                )?.takeRetainedValue() as? [String: Any] {
                    if percent == nil {
                        if let util = (cfProps["Device Utilization %"] as? NSNumber)?.doubleValue {
                            percent = util
                        } else if let util = (cfProps["Renderer Utilization %"] as? NSNumber)?.doubleValue {
                            percent = util
                        }
                    }
                    if let inUse = (cfProps["In use system memory"] as? NSNumber)?.int64Value, inUse > 0 {
                        usedMb = inUse / (1024 * 1024)
                    } else if let vramUsed = (cfProps["vramUsedBytes"] as? NSNumber)?.int64Value, vramUsed > 0 {
                        usedMb = vramUsed / (1024 * 1024)
                    }
                    if let temp = (cfProps["Temperature(C)"] as? NSNumber)?.doubleValue {
                        tempC = temp
                    }
                    if percent != nil { break }
                }
            }
        }

        return (name, percent, usedMb, totalMb, tempC)
    }
}
#endif
