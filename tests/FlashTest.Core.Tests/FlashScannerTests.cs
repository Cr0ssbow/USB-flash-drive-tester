using FlashTest.Core.Abstractions;
using FlashTest.Core.Diagnostics;

namespace FlashTest.Core.Tests;

public class FlashScannerTests
{
    private sealed class SimulatedBlockDevice : IBlockDevice
    {
        private readonly byte[] _backing;
        private readonly long _wrapCapacityBytes;
        private readonly Func<long, bool>? _failWriteAt;
        private readonly Func<long, bool>? _failReadAt;
        private readonly Func<long, bool>? _corruptReadAt;

        public SimulatedBlockDevice(
            long reportedSizeBytes,
            int sectorSize = 512,
            long? wrapCapacityBytes = null,
            Func<long, bool>? failWriteAt = null,
            Func<long, bool>? failReadAt = null,
            Func<long, bool>? corruptReadAt = null)
        {
            SizeBytes = reportedSizeBytes;
            SectorSize = sectorSize;
            _wrapCapacityBytes = wrapCapacityBytes ?? reportedSizeBytes;
            _backing = new byte[_wrapCapacityBytes];
            _failWriteAt = failWriteAt;
            _failReadAt = failReadAt;
            _corruptReadAt = corruptReadAt;
        }

        public long SizeBytes { get; }
        public int SectorSize { get; }
        public int WriteCallCount { get; private set; }

        public Task<int> ReadAsync(long offsetBytes, Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_failReadAt?.Invoke(offsetBytes) == true)
            {
                throw new IOException($"Simulated read error at {offsetBytes}");
            }

            long physicalOffset = offsetBytes % _wrapCapacityBytes;
            int toCopy = (int)Math.Min(buffer.Length, _wrapCapacityBytes - physicalOffset);
            _backing.AsSpan((int)physicalOffset, toCopy).CopyTo(buffer.Span);

            if (_corruptReadAt?.Invoke(offsetBytes) == true)
            {
                buffer.Span[0] ^= 0xAA;
            }

            return Task.FromResult(buffer.Length);
        }

        public Task WriteAsync(long offsetBytes, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCallCount++;
            if (_failWriteAt?.Invoke(offsetBytes) == true)
            {
                throw new IOException($"Simulated write error at {offsetBytes}");
            }

            long physicalOffset = offsetBytes % _wrapCapacityBytes;
            int toCopy = (int)Math.Min(buffer.Length, _wrapCapacityBytes - physicalOffset);
            buffer.Span.Slice(0, toCopy).CopyTo(_backing.AsSpan((int)physicalOffset, toCopy));
            return Task.CompletedTask;
        }

        public void Flush() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Dispose() { }
    }

    [Fact]
    public async Task ScanAsync_HealthyDrive_ReportsFullCapacityAndSingleHealthyRange()
    {
        const int chunkSize = 64 * 1024;
        const long totalSize = 1024 * 1024; // 1 MB (16 chunks)
        await using var device = new SimulatedBlockDevice(totalSize);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.Equal(totalSize, report.ReportedCapacityBytes);
        Assert.Equal(totalSize, report.RealUsableBytes);
        Assert.Empty(report.BadRanges);
        var healthy = Assert.Single(report.HealthyRanges);
        Assert.Equal(0, healthy.StartBytes);
        Assert.Equal(totalSize, healthy.EndBytes);
        Assert.Equal(16, report.Chunks.Count);
        Assert.All(report.Chunks, c => Assert.Equal(ChunkHealth.Healthy, c.Health));
    }

    [Fact]
    public async Task ScanAsync_StopsWritingAfterCutoff_ReportsHealthyAndBadRange()
    {
        const int chunkSize = 64 * 1024;
        const long totalSize = 16 * chunkSize;
        const long cutoff = 6 * chunkSize;
        await using var device = new SimulatedBlockDevice(
            totalSize,
            failWriteAt: offset => offset >= cutoff);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.Equal(cutoff, report.RealUsableBytes);

        var healthy = Assert.Single(report.HealthyRanges);
        Assert.Equal(0, healthy.StartBytes);
        Assert.Equal(cutoff, healthy.EndBytes);

        var bad = Assert.Single(report.BadRanges);
        Assert.Equal(cutoff, bad.StartBytes);
        Assert.Equal(totalSize, bad.EndBytes);
    }

    [Fact]
    public async Task ScanAsync_FragmentedBadZones_MergesAdjacentAndPreservesHealthyIslands()
    {
        const int chunkSize = 64 * 1024;
        const long totalSize = 16 * chunkSize;
        // Bad: [4..6) via corrupt read, [12..14) via read IO error
        await using var device = new SimulatedBlockDevice(
            totalSize,
            corruptReadAt: offset => offset >= 4 * chunkSize && offset < 6 * chunkSize,
            failReadAt: offset => offset >= 12 * chunkSize && offset < 14 * chunkSize);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.Equal(12 * chunkSize, report.RealUsableBytes);
        Assert.Equal(3, report.HealthyRanges.Count);
        Assert.Equal((0L, 4L * chunkSize), (report.HealthyRanges[0].StartBytes, report.HealthyRanges[0].EndBytes));
        Assert.Equal((6L * chunkSize, 12L * chunkSize), (report.HealthyRanges[1].StartBytes, report.HealthyRanges[1].EndBytes));
        Assert.Equal((14L * chunkSize, 16L * chunkSize), (report.HealthyRanges[2].StartBytes, report.HealthyRanges[2].EndBytes));

        Assert.Equal(2, report.BadRanges.Count);
        Assert.Equal((4L * chunkSize, 6L * chunkSize), (report.BadRanges[0].StartBytes, report.BadRanges[0].EndBytes));
        Assert.Equal((12L * chunkSize, 14L * chunkSize), (report.BadRanges[1].StartBytes, report.BadRanges[1].EndBytes));
    }

    [Fact]
    public async Task ScanAsync_WrapAroundFakeDrive_DetectsRealCapacityAndMarksFakeTail()
    {
        const int chunkSize = 64 * 1024;
        const long reportedSize = 16 * chunkSize;
        const long realSize = 6 * chunkSize;
        await using var device = new SimulatedBlockDevice(
            reportedSize,
            wrapCapacityBytes: realSize);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.True(report.IsFakeWrapDetected);
        Assert.Equal(realSize, report.RealUsableBytes);

        var healthy = Assert.Single(report.HealthyRanges);
        Assert.Equal(0, healthy.StartBytes);
        Assert.Equal(realSize, healthy.EndBytes);

        var bad = Assert.Single(report.BadRanges);
        Assert.Equal(realSize, bad.StartBytes);
        Assert.Equal(reportedSize, bad.EndBytes);
        Assert.Equal(ChunkHealth.FakeWrap, bad.Health);
    }

    [Fact]
    public async Task ScanAsync_ReadOnlyMode_DoesNotWriteAndMeasuresReadRanges()
    {
        const int chunkSize = 64 * 1024;
        const long totalSize = 8 * chunkSize;
        await using var device = new SimulatedBlockDevice(
            totalSize,
            failWriteAt: _ => throw new InvalidOperationException("Must not write in read-only mode"),
            failReadAt: offset => offset >= 5 * chunkSize);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.ReadOnlySpeedTest, chunkSize));

        Assert.Equal(5 * chunkSize, report.RealUsableBytes);
        var healthy = Assert.Single(report.HealthyRanges);
        Assert.Equal((0L, 5L * chunkSize), (healthy.StartBytes, healthy.EndBytes));
        var bad = Assert.Single(report.BadRanges);
        Assert.Equal((5L * chunkSize, totalSize), (bad.StartBytes, bad.EndBytes));
    }

    [Fact]
    public async Task ScanAsync_FullMode_ReportsWrittenStatusDuringPass1AndPreWriteProgress()
    {
        const int chunkSize = 64 * 1024;
        const long totalSize = 4 * chunkSize;
        await using var device = new SimulatedBlockDevice(totalSize);

        var seenPhases = new List<(ScanPhase Phase, ChunkHealth? Health)>();
        var progress = new SynchronousProgress<ScanProgress>(p =>
            seenPhases.Add((p.Phase, p.LatestChunk?.Health)));

        var scanner = new FlashScanner();
        await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize), progress);

        Assert.Contains(seenPhases, x => x.Phase == ScanPhase.Writing && x.Health == ChunkHealth.Written);
        Assert.Contains(seenPhases, x => x.Phase == ScanPhase.Verifying && x.Health == ChunkHealth.Healthy);
    }

    [Fact]
    public async Task ScanAsync_LargeDeadZoneThenRecovery_ProbesAndBacktracksToExactRecoveryBoundary()
    {
        const int chunkSize = 64 * 1024;
        const int totalChunks = 128;
        const long totalSize = totalChunks * (long)chunkSize;

        await using var device = new SimulatedBlockDevice(
            totalSize,
            failWriteAt: offset => offset >= 20L * chunkSize && offset < 60L * chunkSize);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.Equal(88L * chunkSize, report.RealUsableBytes);
        Assert.Equal(2, report.HealthyRanges.Count);
        Assert.Equal((0L, 20L * chunkSize), (report.HealthyRanges[0].StartBytes, report.HealthyRanges[0].EndBytes));
        Assert.Equal((60L * chunkSize, totalSize), (report.HealthyRanges[1].StartBytes, report.HealthyRanges[1].EndBytes));

        var bad = Assert.Single(report.BadRanges);
        Assert.Equal((20L * chunkSize, 60L * chunkSize), (bad.StartBytes, bad.EndBytes));

        // Adaptive probing should have skipped most of the 40-chunk dead zone instead of hitting every chunk
        Assert.True(device.WriteCallCount < totalChunks - 10, $"Expected adaptive skipping, actual WriteCallCount={device.WriteCallCount}");
    }

    [Fact]
    public async Task ScanAsync_EmitsDetailedLogEntries_WhenWriteErrorsOccur()
    {
        const int chunkSize = 64 * 1024;
        const long totalSize = 8 * chunkSize;
        await using var device = new SimulatedBlockDevice(
            totalSize,
            failWriteAt: offset => offset >= 3 * chunkSize);

        var logs = new List<string>();
        var progress = new SynchronousProgress<ScanProgress>(p =>
        {
            if (!string.IsNullOrWhiteSpace(p.LogEntry))
            {
                logs.Add(p.LogEntry);
            }
        });

        var scanner = new FlashScanner();
        await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize), progress);

        Assert.Contains(logs, l => l.Contains("Ошибка записи", StringComparison.OrdinalIgnoreCase) && l.Contains("Simulated write error"));
    }

    [Fact]
    public async Task ScanAsync_DeadTailOnLargeDrive_CapsProbeCountAcrossRemainder()
    {
        const int chunkSize = 64 * 1024;
        const int totalChunks = 256;
        const long totalSize = totalChunks * (long)chunkSize;

        await using var device = new SimulatedBlockDevice(
            totalSize,
            failWriteAt: offset => offset >= 10L * chunkSize);

        var scanner = new FlashScanner();
        var report = await scanner.ScanAsync(device, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.Equal(10L * chunkSize, report.RealUsableBytes);
        Assert.Single(report.HealthyRanges);
        Assert.Single(report.BadRanges);
        // 10 healthy + 2 initial failures + sparse probes (at most ~16) => well below 40 writes for 256 chunks
        Assert.True(device.WriteCallCount < 40, $"Too many writes in dead tail: {device.WriteCallCount}");
    }

    [Fact]
    public async Task ScanAsync_ModesHaveDistinctBehavior_OnSameWrapAroundDevice()
    {
        const int chunkSize = 64 * 1024;
        const long reportedSize = 12 * chunkSize;
        const long realSize = 4 * chunkSize;

        await using var readOnlyDevice = new SimulatedBlockDevice(reportedSize, wrapCapacityBytes: realSize);
        await using var fullDevice = new SimulatedBlockDevice(reportedSize, wrapCapacityBytes: realSize);

        var scanner = new FlashScanner();

        var readOnlyReport = await scanner.ScanAsync(readOnlyDevice, new ScanOptions(ScanMode.ReadOnlySpeedTest, chunkSize));
        var fullReport = await scanner.ScanAsync(fullDevice, new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize));

        Assert.Equal(0, readOnlyDevice.WriteCallCount);
        Assert.Equal(0, readOnlyReport.AverageWriteMBps);
        Assert.True(readOnlyReport.AverageReadMBps > 0);
        Assert.False(readOnlyReport.IsFakeWrapDetected);

        Assert.True(fullDevice.WriteCallCount > 0);
        Assert.True(fullReport.AverageWriteMBps > 0);
        Assert.True(fullReport.AverageReadMBps > 0);
        Assert.True(fullReport.IsFakeWrapDetected);
        Assert.Equal(realSize, fullReport.RealUsableBytes);
    }

    [Fact]
    public async Task ScanAsync_SkipDeadZonesFalse_WritesEveryBlockAndFindsHiddenHealthyIsland()
    {
        const int chunkSize = 64 * 1024;
        const int totalChunks = 64;
        const long totalSize = totalChunks * (long)chunkSize;

        // Dead zone 10..40 except a small healthy island at 25..27 (inside what stride probing would skip!)
        await using var device = new SimulatedBlockDevice(
            totalSize,
            failWriteAt: offset => offset >= 10L * chunkSize && offset < 40L * chunkSize && !(offset >= 25L * chunkSize && offset < 27L * chunkSize));

        var scanner = new FlashScanner();
        var thoroughReport = await scanner.ScanAsync(
            device,
            new ScanOptions(ScanMode.FullReadWriteVerify, chunkSize, SkipDeadZones: false));

        Assert.Equal(totalChunks, device.WriteCallCount);
        Assert.Contains(thoroughReport.HealthyRanges, r => r.StartBytes == 25L * chunkSize && r.EndBytes == 27L * chunkSize);
    }

    [Fact]
    public void ScanEtaCalculator_EstimatesAndFormatsRemainingTimeCleanly()
    {
        Assert.Null(ScanEtaCalculator.EstimateRemaining(TimeSpan.FromSeconds(10), completedSteps: 0, totalSteps: 100));
        Assert.Null(ScanEtaCalculator.EstimateRemaining(TimeSpan.FromSeconds(10), completedSteps: 100, totalSteps: 100));

        var eta = ScanEtaCalculator.EstimateRemaining(TimeSpan.FromSeconds(30), completedSteps: 25, totalSteps: 100);
        Assert.NotNull(eta);
        Assert.Equal(90, Math.Round(eta.Value.TotalSeconds));
        Assert.Equal("~01:30", ScanEtaCalculator.FormatEta(eta.Value));
        Assert.Equal("~1:02:05", ScanEtaCalculator.FormatEta(new TimeSpan(1, 2, 5)));
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}

