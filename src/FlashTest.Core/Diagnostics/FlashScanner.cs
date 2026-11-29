using System.Diagnostics;
using FlashTest.Core.Abstractions;

namespace FlashTest.Core.Diagnostics;

/// <summary>
/// Scans a block device to measure sequential read/write speeds, detect bad regions,
/// and uncover fake wrap-around capacity.
/// </summary>
public sealed class FlashScanner
{
    private const double BytesPerMegabyte = 1024.0 * 1024.0;

    public async Task<ScanReport> ScanAsync(
        IBlockDevice device,
        ScanOptions options,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.ChunkSizeBytes, 0);

        int sectorSize = Math.Max(512, device.SectorSize);
        int chunkSize = AlignDown(options.ChunkSizeBytes, sectorSize);
        if (chunkSize < sectorSize)
        {
            chunkSize = sectorSize;
        }

        long usableTotalBytes = AlignDown(device.SizeBytes, sectorSize);
        var chunkSpecs = BuildChunkSpecs(usableTotalBytes, chunkSize);
        int totalChunks = chunkSpecs.Count;

        if (totalChunks == 0)
        {
            return new ScanReport(
                device.SizeBytes, 0, false, 0, 0, 0, 0,
                [], [], [], false);
        }

        if (options.Mode == ScanMode.ReadOnlySpeedTest)
        {
            return await RunReadOnlyScanAsync(device, chunkSpecs, chunkSize, progress, cancellationToken);
        }

        return await RunFullReadWriteScanAsync(device, chunkSpecs, chunkSize, sectorSize, progress, cancellationToken);
    }

    private static async Task<ScanReport> RunReadOnlyScanAsync(
        IBlockDevice device,
        List<(long Offset, int Length)> chunkSpecs,
        int maxChunkSize,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var results = new ChunkResult[chunkSpecs.Count];
        var buffer = new byte[maxChunkSize];

        for (int i = 0; i < chunkSpecs.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            var (offset, length) = chunkSpecs[i];
            var slice = buffer.AsMemory(0, length);
            var start = Stopwatch.GetTimestamp();

            try
            {
                await device.ReadAsync(offset, slice, cancellationToken);
                double elapsedSec = Math.Max(Stopwatch.GetElapsedTime(start).TotalSeconds, 1e-6);
                double speedMBps = (length / BytesPerMegabyte) / elapsedSec;
                results[i] = new ChunkResult(i, offset, length, ChunkHealth.Healthy, null, speedMBps);
            }
            catch (OperationCanceledException)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }
            catch (Exception ex)
            {
                results[i] = new ChunkResult(i, offset, length, ChunkHealth.BadRead, null, null, ex.Message);
            }

            progress?.Report(new ScanProgress(
                ScanPhase.ReadingOnly,
                i + 1,
                chunkSpecs.Count,
                results[i].ReadSpeedMBps ?? 0,
                results[i],
                $"Чтение блока {i + 1} / {chunkSpecs.Count}"));
        }

        progress?.Report(new ScanProgress(ScanPhase.Completed, chunkSpecs.Count, chunkSpecs.Count, 0, null, "Проверка чтения завершена"));
        return BuildReport(device.SizeBytes, results, wasCancelled: false);
    }

    private static async Task<ScanReport> RunFullReadWriteScanAsync(
        IBlockDevice device,
        List<(long Offset, int Length)> chunkSpecs,
        int maxChunkSize,
        int sectorSize,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        int totalChunks = chunkSpecs.Count;
        int totalSteps = totalChunks * 2;
        uint runSeed = unchecked((uint)Random.Shared.Next(1, int.MaxValue));

        var results = new ChunkResult[totalChunks];
        var writeSpeeds = new double?[totalChunks];
        var writeFailed = new bool[totalChunks];
        var fakeWrapped = new bool[totalChunks];

        var writeBuffer = new byte[maxChunkSize];
        var probeBuffer = new byte[sectorSize];
        int verifyLimit = totalChunks;
        long? chunk0OverwrittenByOffset = null;

        // Pass 1: Sequential Write + Wrap-to-0 early probe
        for (int i = 0; i < totalChunks; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            var (offset, length) = chunkSpecs[i];
            BlockPatternGenerator.FillBlock(writeBuffer.AsSpan(0, length), offset, sectorSize, runSeed);

            var start = Stopwatch.GetTimestamp();
            try
            {
                await device.WriteAsync(offset, writeBuffer.AsMemory(0, length), cancellationToken);
                double elapsedSec = Math.Max(Stopwatch.GetElapsedTime(start).TotalSeconds, 1e-6);
                writeSpeeds[i] = (length / BytesPerMegabyte) / elapsedSec;
                results[i] = new ChunkResult(i, offset, length, ChunkHealth.Pending, writeSpeeds[i], null);
            }
            catch (OperationCanceledException)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }
            catch (Exception ex)
            {
                writeFailed[i] = true;
                results[i] = new ChunkResult(i, offset, length, ChunkHealth.BadWrite, null, null, ex.Message);
            }

            // Probe sector 0 after writing subsequent blocks to detect wrap-around fake flash immediately
            if (i > 0 && !writeFailed[0] && !writeFailed[i])
            {
                try
                {
                    await device.ReadAsync(0, probeBuffer, cancellationToken);
                    var probeCheck = BlockPatternGenerator.VerifyBlock(probeBuffer, 0, sectorSize, runSeed);
                    if (!probeCheck.IsExactMatch && probeCheck.WrappedFromOffsetBytes == offset)
                    {
                        chunk0OverwrittenByOffset = offset;
                        verifyLimit = i;
                        for (int j = i; j < totalChunks; j++)
                        {
                            fakeWrapped[j] = true;
                            var (fOffset, fLength) = chunkSpecs[j];
                            results[j] = new ChunkResult(j, fOffset, fLength, ChunkHealth.FakeWrap, writeSpeeds[j], null,
                                "Обнаружен циклический перезаписанный объём (поддельная ёмкость)");
                        }
                        break;
                    }
                }
                catch
                {
                    // Probe failure will be handled normally during Pass 2
                }
            }

            progress?.Report(new ScanProgress(
                ScanPhase.Writing,
                i + 1,
                totalSteps,
                writeSpeeds[i] ?? 0,
                results[i],
                $"Запись {i + 1} / {totalChunks}"));
        }

        try
        {
            device.Flush();
        }
        catch
        {
            // Ignore flush errors on degraded devices; Pass 2 will verify actual readability
        }

        // Pass 2: Sequential Read + Verify
        var readBuffer = new byte[maxChunkSize];
        var offsetToIndex = new Dictionary<long, int>(totalChunks);
        for (int i = 0; i < totalChunks; i++)
        {
            offsetToIndex[chunkSpecs[i].Offset] = i;
        }

        for (int i = 0; i < verifyLimit; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            if (writeFailed[i] || fakeWrapped[i])
            {
                continue;
            }

            var (offset, length) = chunkSpecs[i];
            var slice = readBuffer.AsMemory(0, length);
            var start = Stopwatch.GetTimestamp();

            try
            {
                await device.ReadAsync(offset, slice, cancellationToken);
                double elapsedSec = Math.Max(Stopwatch.GetElapsedTime(start).TotalSeconds, 1e-6);
                double readSpeedMBps = (length / BytesPerMegabyte) / elapsedSec;

                long expectedOffsetForVerify = (i == 0 && chunk0OverwrittenByOffset.HasValue)
                    ? chunk0OverwrittenByOffset.Value
                    : offset;

                var verify = BlockPatternGenerator.VerifyBlock(slice.Span, expectedOffsetForVerify, sectorSize, runSeed);

                if (verify.IsExactMatch)
                {
                    results[i] = new ChunkResult(i, offset, length, ChunkHealth.Healthy, writeSpeeds[i], readSpeedMBps);
                }
                else if (verify.WrappedFromOffsetBytes is long wrappedSource &&
                         offsetToIndex.TryGetValue(wrappedSource, out int wrappedIdx) &&
                         wrappedIdx > i)
                {
                    // Physical block i stored & returned wrappedSource's intact data; wrappedIdx is fake!
                    fakeWrapped[wrappedIdx] = true;
                    results[wrappedIdx] = results[wrappedIdx] with
                    {
                        Health = ChunkHealth.FakeWrap,
                        Details = $"Перезаписывает область с адреса {offset / (1024.0 * 1024.0 * 1024.0):F2} ГБ"
                    };
                    results[i] = new ChunkResult(i, offset, length, ChunkHealth.Healthy, writeSpeeds[i], readSpeedMBps);
                }
                else
                {
                    results[i] = new ChunkResult(i, offset, length, ChunkHealth.BadVerify, writeSpeeds[i], readSpeedMBps,
                        "Данные при чтении не совпали с записанными");
                }
            }
            catch (OperationCanceledException)
            {
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }
            catch (Exception ex)
            {
                results[i] = new ChunkResult(i, offset, length, ChunkHealth.BadRead, writeSpeeds[i], null, ex.Message);
            }

            progress?.Report(new ScanProgress(
                ScanPhase.Verifying,
                totalChunks + i + 1,
                totalSteps,
                results[i].ReadSpeedMBps ?? 0,
                results[i],
                $"Проверка {i + 1} / {verifyLimit}"));
        }

        progress?.Report(new ScanProgress(ScanPhase.Completed, totalSteps, totalSteps, 0, null, "Сканирование завершено"));
        return BuildReport(device.SizeBytes, results, wasCancelled: false);
    }

    private static List<(long Offset, int Length)> BuildChunkSpecs(long usableTotalBytes, int chunkSize)
    {
        var specs = new List<(long Offset, int Length)>();
        long offset = 0;
        while (offset < usableTotalBytes)
        {
            int len = (int)Math.Min(chunkSize, usableTotalBytes - offset);
            specs.Add((offset, len));
            offset += len;
        }

        return specs;
    }

    private static void FillRemainingPending(ChunkResult[] results, List<(long Offset, int Length)> specs, int startIndex)
    {
        for (int i = startIndex; i < specs.Count; i++)
        {
            if (results[i] is null)
            {
                results[i] = new ChunkResult(i, specs[i].Offset, specs[i].Length, ChunkHealth.Pending, null, null);
            }
        }
    }

    private static ScanReport BuildReport(long reportedCapacityBytes, ChunkResult[] chunks, bool wasCancelled)
    {
        var healthyRanges = new List<HealthRange>();
        var badRanges = new List<HealthRange>();

        long realUsableBytes = 0;
        bool isFakeWrap = false;

        double writeSum = 0;
        int writeCount = 0;
        double peakWrite = 0;

        double readSum = 0;
        int readCount = 0;
        double peakRead = 0;

        HealthRange? currentHealthy = null;
        HealthRange? currentBad = null;

        foreach (var chunk in chunks)
        {
            if (chunk.WriteSpeedMBps is double ws)
            {
                writeSum += ws;
                writeCount++;
                if (ws > peakWrite) peakWrite = ws;
            }

            if (chunk.ReadSpeedMBps is double rs)
            {
                readSum += rs;
                readCount++;
                if (rs > peakRead) peakRead = rs;
            }

            if (chunk.Health == ChunkHealth.FakeWrap)
            {
                isFakeWrap = true;
            }

            if (chunk.Health == ChunkHealth.Healthy)
            {
                realUsableBytes += chunk.LengthBytes;
                if (currentBad is not null)
                {
                    badRanges.Add(currentBad);
                    currentBad = null;
                }

                currentHealthy = currentHealthy is null
                    ? new HealthRange(chunk.OffsetBytes, chunk.OffsetBytes + chunk.LengthBytes, ChunkHealth.Healthy)
                    : currentHealthy with { EndBytes = chunk.OffsetBytes + chunk.LengthBytes };
            }
            else if (chunk.Health != ChunkHealth.Pending)
            {
                if (currentHealthy is not null)
                {
                    healthyRanges.Add(currentHealthy);
                    currentHealthy = null;
                }

                if (currentBad is null)
                {
                    currentBad = new HealthRange(chunk.OffsetBytes, chunk.OffsetBytes + chunk.LengthBytes, chunk.Health);
                }
                else
                {
                    var mergedHealth = currentBad.Health == chunk.Health
                        ? currentBad.Health
                        : (currentBad.Health == ChunkHealth.FakeWrap || chunk.Health == ChunkHealth.FakeWrap
                            ? ChunkHealth.FakeWrap
                            : currentBad.Health);

                    currentBad = currentBad with
                    {
                        EndBytes = chunk.OffsetBytes + chunk.LengthBytes,
                        Health = mergedHealth
                    };
                }
            }
        }

        if (currentHealthy is not null) healthyRanges.Add(currentHealthy);
        if (currentBad is not null) badRanges.Add(currentBad);

        return new ScanReport(
            reportedCapacityBytes,
            realUsableBytes,
            isFakeWrap,
            writeCount > 0 ? writeSum / writeCount : 0,
            peakWrite,
            readCount > 0 ? readSum / readCount : 0,
            peakRead,
            chunks,
            healthyRanges,
            badRanges,
            wasCancelled);
    }

    private static int AlignDown(int value, int alignment) => (value / alignment) * alignment;
    private static long AlignDown(long value, long alignment) => (value / alignment) * alignment;
}
