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
    private const double BytesPerGigabyte = 1024.0 * 1024.0 * 1024.0;
    private const int ConsecutiveFailureProbeThreshold = 2;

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

        return await RunFullReadWriteScanAsync(
            device, chunkSpecs, chunkSize, sectorSize, options.SkipDeadZones, progress, cancellationToken);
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

        progress?.Report(new ScanProgress(
            ScanPhase.ReadingOnly, 0, chunkSpecs.Count, 0, null,
            "Запуск теста чтения...",
            $"Старт проверки чтения: {chunkSpecs.Count} блоков ({device.SizeBytes / BytesPerGigabyte:F2} ГБ)"));

        for (int i = 0; i < chunkSpecs.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            var (offset, length) = chunkSpecs[i];
            progress?.Report(new ScanProgress(
                ScanPhase.ReadingOnly,
                i,
                chunkSpecs.Count,
                0,
                null,
                $"Чтение блока {i + 1} / {chunkSpecs.Count} ({offset / BytesPerGigabyte:F2} ГБ)..."));

            var slice = buffer.AsMemory(0, length);
            var start = Stopwatch.GetTimestamp();
            string? logEntry = null;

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
                logEntry = $"Ошибка чтения блока #{i + 1} ({offset / BytesPerGigabyte:F2} ГБ): {ex.Message}";
            }

            progress?.Report(new ScanProgress(
                ScanPhase.ReadingOnly,
                i + 1,
                chunkSpecs.Count,
                results[i].ReadSpeedMBps ?? 0,
                results[i],
                $"Чтение блока {i + 1} / {chunkSpecs.Count}",
                logEntry));
        }

        var report = BuildReport(device.SizeBytes, results, wasCancelled: false);
        progress?.Report(new ScanProgress(
            ScanPhase.Completed, chunkSpecs.Count, chunkSpecs.Count, 0, null,
            "Проверка чтения завершена",
            $"Готово (чтение): читается {report.RealUsableBytes / BytesPerGigabyte:F2} ГБ, ср. скорость {report.AverageReadMBps:F1} МБ/с"));
        return report;
    }

    private static async Task<ScanReport> RunFullReadWriteScanAsync(
        IBlockDevice device,
        List<(long Offset, int Length)> chunkSpecs,
        int maxChunkSize,
        int sectorSize,
        bool skipDeadZones,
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

        int consecutiveWriteFailures = 0;

        progress?.Report(new ScanProgress(
            ScanPhase.Writing, 0, totalSteps, 0, null,
            "Проход 1/2: запись...",
            skipDeadZones
                ? $"Старт полной проверки: {totalChunks} блоков по {maxChunkSize / BytesPerMegabyte:F0} МБ (всего {device.SizeBytes / BytesPerGigabyte:F2} ГБ)"
                : $"Старт длительной тщательной проверки (без пропуска мёртвых зон): {totalChunks} блоков по {maxChunkSize / BytesPerMegabyte:F0} МБ ({device.SizeBytes / BytesPerGigabyte:F2} ГБ)"));

        async Task<bool> WriteAndProbeChunkAsync(int idx)
        {
            if (results[idx] is not null)
            {
                return !writeFailed[idx] && !fakeWrapped[idx];
            }

            var (offset, length) = chunkSpecs[idx];
            progress?.Report(new ScanProgress(
                ScanPhase.Writing,
                idx,
                totalSteps,
                0,
                null,
                $"Запись блока {idx + 1} / {totalChunks} ({offset / BytesPerGigabyte:F2} ГБ)..."));

            BlockPatternGenerator.FillBlock(writeBuffer.AsSpan(0, length), offset, sectorSize, runSeed);

            var start = Stopwatch.GetTimestamp();
            string? logEntry = null;
            try
            {
                await device.WriteAsync(offset, writeBuffer.AsMemory(0, length), cancellationToken);
                double elapsedSec = Math.Max(Stopwatch.GetElapsedTime(start).TotalSeconds, 1e-6);
                writeSpeeds[idx] = (length / BytesPerMegabyte) / elapsedSec;
                results[idx] = new ChunkResult(idx, offset, length, ChunkHealth.Written, writeSpeeds[idx], null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                writeFailed[idx] = true;
                results[idx] = new ChunkResult(idx, offset, length, ChunkHealth.BadWrite, null, null, ex.Message);
                logEntry = $"Ошибка записи блока #{idx + 1} ({offset / BytesPerGigabyte:F2} ГБ): {ex.Message}";
            }

            if (idx > 0 && !writeFailed[0] && !writeFailed[idx])
            {
                try
                {
                    await device.ReadAsync(0, probeBuffer, cancellationToken);
                    var probeCheck = BlockPatternGenerator.VerifyBlock(probeBuffer, 0, sectorSize, runSeed);
                    if (!probeCheck.IsExactMatch && probeCheck.WrappedFromOffsetBytes == offset)
                    {
                        chunk0OverwrittenByOffset = offset;
                        verifyLimit = idx;
                        for (int j = idx; j < totalChunks; j++)
                        {
                            fakeWrapped[j] = true;
                            var (fOffset, fLength) = chunkSpecs[j];
                            results[j] = new ChunkResult(j, fOffset, fLength, ChunkHealth.FakeWrap, writeSpeeds[j], null,
                                "Обнаружен циклический перезаписанный объём (поддельная ёмкость)");
                            progress?.Report(new ScanProgress(
                                ScanPhase.Writing,
                                j + 1,
                                totalSteps,
                                0,
                                results[j],
                                $"Обнаружен поддельный объём с {offset / BytesPerGigabyte:F2} ГБ",
                                j == idx ? $"ВНИМАНИЕ: запись на {offset / BytesPerGigabyte:F2} ГБ перезаписала начало диска — реальный объём ограничен!" : null));
                        }
                        return false;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Probe failure will be handled normally during Pass 2
                }
            }

            progress?.Report(new ScanProgress(
                ScanPhase.Writing,
                idx + 1,
                totalSteps,
                writeSpeeds[idx] ?? 0,
                results[idx],
                $"Запись {idx + 1} / {totalChunks} ({offset / BytesPerGigabyte:F2} ГБ)",
                logEntry));

            return !writeFailed[idx];
        }

        // Pass 1: Sequential Write + Wrap-to-0 probe + Adaptive dead-zone probing
        int i = 0;
        while (i < totalChunks)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            bool ok;
            try
            {
                ok = await WriteAndProbeChunkAsync(i);
            }
            catch (OperationCanceledException)
            {
                FillRemainingPending(results, chunkSpecs, i);
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            if (chunk0OverwrittenByOffset.HasValue)
            {
                break;
            }

            if (ok)
            {
                consecutiveWriteFailures = 0;
                i++;
                continue;
            }

            consecutiveWriteFailures++;
            if (!skipDeadZones || consecutiveWriteFailures < ConsecutiveFailureProbeThreshold || i >= totalChunks - 1)
            {
                i++;
                continue;
            }

            // Adaptive dead-zone probing: jump forward across remainder in at most ~14 probes
            int probeStride = Math.Max(8, (totalChunks - i) / 14);
            int lastFail = i;
            bool recovered = false;

            progress?.Report(new ScanProgress(
                ScanPhase.Writing,
                i + 1,
                totalSteps,
                0,
                null,
                $"Мёртвая зона на {chunkSpecs[i].Offset / BytesPerGigabyte:F2} ГБ — ускоренное сканирование...",
                $"Зафиксировано {consecutiveWriteFailures} ошибки записи подряд — включаю ускоренный пропуск с шагом {probeStride} блоков"));

            while (lastFail < totalChunks - 1)
            {
                int probeIdx = Math.Min(totalChunks - 1, lastFail + probeStride);
                bool probeOk;
                try
                {
                    probeOk = await WriteAndProbeChunkAsync(probeIdx);
                }
                catch (OperationCanceledException)
                {
                    FillRemainingPending(results, chunkSpecs, lastFail + 1);
                    return BuildReport(device.SizeBytes, results, wasCancelled: true);
                }

                if (chunk0OverwrittenByOffset.HasValue)
                {
                    break;
                }

                if (!probeOk)
                {
                    for (int skip = lastFail + 1; skip < probeIdx; skip++)
                    {
                        writeFailed[skip] = true;
                        var (sOff, sLen) = chunkSpecs[skip];
                        results[skip] = new ChunkResult(skip, sOff, sLen, ChunkHealth.BadWrite, null, null,
                            "Пропущено (зона сплошных ошибок записи)");
                        progress?.Report(new ScanProgress(
                            ScanPhase.Writing,
                            skip + 1,
                            totalSteps,
                            0,
                            results[skip],
                            $"Битая зона ({sOff / BytesPerGigabyte:F2} ГБ)"));
                    }

                    lastFail = probeIdx;
                    if (probeIdx == totalChunks - 1)
                    {
                        i = totalChunks;
                        break;
                    }
                }
                else
                {
                    progress?.Report(new ScanProgress(
                        ScanPhase.Writing,
                        probeIdx + 1,
                        totalSteps,
                        writeSpeeds[probeIdx] ?? 0,
                        null,
                        $"Обнаружен живой блок #{probeIdx + 1}, уточнение границы...",
                        $"Проба на {chunkSpecs[probeIdx].Offset / BytesPerGigabyte:F2} ГБ удалась! Возвращаюсь к блоку #{lastFail + 2} для точного поиска границы."));
                    i = lastFail + 1;
                    consecutiveWriteFailures = 0;
                    recovered = true;
                    break;
                }
            }

            if (chunk0OverwrittenByOffset.HasValue || (!recovered && lastFail >= totalChunks - 1))
            {
                break;
            }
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
        progress?.Report(new ScanProgress(
            ScanPhase.Verifying,
            totalChunks,
            totalSteps,
            0,
            null,
            "Проход 2/2: чтение и сверка данных...",
            $"Проход 2/2: проверка чтения и целостности {verifyLimit} блоков"));

        var readBuffer = new byte[maxChunkSize];
        var offsetToIndex = new Dictionary<long, int>(totalChunks);
        for (int idx = 0; idx < totalChunks; idx++)
        {
            offsetToIndex[chunkSpecs[idx].Offset] = idx;
        }

        for (int idx = 0; idx < verifyLimit; idx++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }

            if (writeFailed[idx] || fakeWrapped[idx])
            {
                continue;
            }

            var (offset, length) = chunkSpecs[idx];
            progress?.Report(new ScanProgress(
                ScanPhase.Verifying,
                totalChunks + idx,
                totalSteps,
                0,
                null,
                $"Проверка блока {idx + 1} / {verifyLimit} ({offset / BytesPerGigabyte:F2} ГБ)..."));

            var slice = readBuffer.AsMemory(0, length);
            var start = Stopwatch.GetTimestamp();
            string? logEntry = null;

            try
            {
                await device.ReadAsync(offset, slice, cancellationToken);
                double elapsedSec = Math.Max(Stopwatch.GetElapsedTime(start).TotalSeconds, 1e-6);
                double readSpeedMBps = (length / BytesPerMegabyte) / elapsedSec;

                long expectedOffsetForVerify = (idx == 0 && chunk0OverwrittenByOffset.HasValue)
                    ? chunk0OverwrittenByOffset.Value
                    : offset;

                var verify = BlockPatternGenerator.VerifyBlock(slice.Span, expectedOffsetForVerify, sectorSize, runSeed);

                if (verify.IsExactMatch)
                {
                    results[idx] = new ChunkResult(idx, offset, length, ChunkHealth.Healthy, writeSpeeds[idx], readSpeedMBps);
                }
                else if (verify.WrappedFromOffsetBytes is long wrappedSource &&
                         offsetToIndex.TryGetValue(wrappedSource, out int wrappedIdx) &&
                         wrappedIdx > idx)
                {
                    fakeWrapped[wrappedIdx] = true;
                    results[wrappedIdx] = results[wrappedIdx] with
                    {
                        Health = ChunkHealth.FakeWrap,
                        Details = $"Перезаписывает область с адреса {offset / BytesPerGigabyte:F2} ГБ"
                    };
                    results[idx] = new ChunkResult(idx, offset, length, ChunkHealth.Healthy, writeSpeeds[idx], readSpeedMBps);
                    logEntry = $"Поддельный объём: блок #{wrappedIdx + 1} перезаписал блок #{idx + 1} ({offset / BytesPerGigabyte:F2} ГБ)";
                }
                else
                {
                    results[idx] = new ChunkResult(idx, offset, length, ChunkHealth.BadVerify, writeSpeeds[idx], readSpeedMBps,
                        "Данные при чтении не совпали с записанными");
                    logEntry = $"Ошибка данных на блоке #{idx + 1} ({offset / BytesPerGigabyte:F2} ГБ): прочитано не то, что записано";
                }
            }
            catch (OperationCanceledException)
            {
                return BuildReport(device.SizeBytes, results, wasCancelled: true);
            }
            catch (Exception ex)
            {
                results[idx] = new ChunkResult(idx, offset, length, ChunkHealth.BadRead, writeSpeeds[idx], null, ex.Message);
                logEntry = $"Ошибка чтения при проверке блока #{idx + 1} ({offset / BytesPerGigabyte:F2} ГБ): {ex.Message}";
            }

            progress?.Report(new ScanProgress(
                ScanPhase.Verifying,
                totalChunks + idx + 1,
                totalSteps,
                results[idx].ReadSpeedMBps ?? 0,
                results[idx],
                $"Проверка {idx + 1} / {verifyLimit} ({offset / BytesPerGigabyte:F2} ГБ)",
                logEntry));
        }

        var finalReport = BuildReport(device.SizeBytes, results, wasCancelled: false);
        progress?.Report(new ScanProgress(
            ScanPhase.Completed, totalSteps, totalSteps, 0, null,
            "Сканирование завершено",
            $"Завершено: живых {finalReport.RealUsableBytes / BytesPerGigabyte:F2} ГБ, битых участков: {finalReport.BadRanges.Count}"));
        return finalReport;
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
            if (chunk is null) continue;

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
            else if (chunk.Health != ChunkHealth.Pending && chunk.Health != ChunkHealth.Written)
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
            else
            {
                if (currentHealthy is not null)
                {
                    healthyRanges.Add(currentHealthy);
                    currentHealthy = null;
                }
                if (currentBad is not null)
                {
                    badRanges.Add(currentBad);
                    currentBad = null;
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
