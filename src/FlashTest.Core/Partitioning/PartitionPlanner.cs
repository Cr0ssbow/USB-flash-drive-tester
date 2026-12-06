using FlashTest.Core.Diagnostics;
using FlashTest.Core.Localization;

namespace FlashTest.Core.Partitioning;

/// <summary>
/// Builds an aligned GPT or MBR partition layout from healthy drive intervals.
/// </summary>
public static class PartitionPlanner
{
    private const long MbrMaxBytes = 2L * 1024 * 1024 * 1024 * 1024; // 2 TiB
    private const long Fat32WindowsMaxBytes = 32L * 1024 * 1024 * 1024; // 32 GiB

    public static PartitionPlan BuildPlan(
        long diskSizeBytes,
        int sectorSize,
        IReadOnlyList<HealthRange> healthyRanges,
        PartitionPlanOptions options)
    {
        ArgumentNullException.ThrowIfNull(healthyRanges);
        ArgumentNullException.ThrowIfNull(options);

        var warnings = new List<string>();
        long alignment = Math.Max(options.AlignmentBytes, Math.Max(512, sectorSize));
        long metadataReserve = Math.Max(alignment, 34L * Math.Max(512, sectorSize));

        long usableStart = AlignUp(metadataReserve, alignment);
        long usableEnd = options.TableStyle == PartitionTableStyle.Gpt
            ? AlignDown(diskSizeBytes - metadataReserve, alignment)
            : AlignDown(Math.Min(diskSizeBytes, MbrMaxBytes), alignment);

        if (options.TableStyle == PartitionTableStyle.Mbr && diskSizeBytes > MbrMaxBytes)
        {
            warnings.Add(CoreLocalization.T(
                "MBR поддерживает максимум 2 ТБ; область выше 2 ТБ недоступна. Рекомендуется GPT.",
                "MBR supports up to 2 TB; space above 2 TB is unavailable. GPT is recommended."));
        }

        if (usableEnd <= usableStart)
        {
            warnings.Add(CoreLocalization.T(
                "Недостаточно места на диске для создания таблицы разделов.",
                "Insufficient disk space to create a partition table."));
            return new PartitionPlan(options.TableStyle, [], warnings);
        }

        var candidates = new List<(long Offset, long Size)>();

        if (options.Mode == PartitionSelectionMode.FullDiskIgnoreBad)
        {
            long fullSize = usableEnd - usableStart;
            if (fullSize >= options.MinimumPartitionSizeBytes)
            {
                candidates.Add((usableStart, fullSize));
                warnings.Add(CoreLocalization.T(
                    "Режим максимального размера: битые участки памяти НЕ исключаются (разметка на 100% доступного объёма).",
                    "Full-drive max format mode: bad memory areas are NOT excluded (using 100% of available drive capacity)."));
            }
        }
        else
        {
            foreach (var range in healthyRanges)
            {
                if (range.Health != ChunkHealth.Healthy)
                {
                    continue;
                }

                long rawStart = range.StartBytes == 0
                    ? usableStart
                    : range.StartBytes + options.SafetyMarginBytes;

                long rawEnd = range.EndBytes >= diskSizeBytes
                    ? usableEnd
                    : range.EndBytes - options.SafetyMarginBytes;

                long alignedStart = AlignUp(Math.Max(rawStart, usableStart), alignment);
                long alignedEnd = AlignDown(Math.Min(rawEnd, usableEnd), alignment);
                long size = alignedEnd - alignedStart;

                if (size >= options.MinimumPartitionSizeBytes)
                {
                    candidates.Add((alignedStart, size));
                }
            }
        }

        if (candidates.Count == 0)
        {
            double minMb = options.MinimumPartitionSizeBytes / (1024.0 * 1024.0);
            warnings.Add(CoreLocalization.T(
                $"Не найдено ни одного живого участка достаточного размера (минимум {minMb:F0} МБ).",
                $"No healthy region of sufficient size found (minimum {minMb:F0} MB)."));
            return new PartitionPlan(options.TableStyle, [], warnings);
        }

        List<(long Offset, long Size)> selected;
        if (options.Mode is PartitionSelectionMode.SingleLargestHealthy or PartitionSelectionMode.FullDiskIgnoreBad)
        {
            var largest = candidates.OrderByDescending(c => c.Size).First();
            selected = [largest];
        }
        else
        {
            selected = candidates.OrderBy(c => c.Offset).ToList();
            if (options.TableStyle == PartitionTableStyle.Mbr && selected.Count > 4)
            {
                warnings.Add(CoreLocalization.T(
                    $"MBR допускает максимум 4 основных раздела: из {selected.Count} живых участков выбраны 4 самых крупных. Для всех участков выберите GPT.",
                    $"MBR supports up to 4 primary partitions: selected the 4 largest of {selected.Count} regions. Choose GPT for all regions."));
                selected = selected
                    .OrderByDescending(c => c.Size)
                    .Take(4)
                    .OrderBy(c => c.Offset)
                    .ToList();
            }
            else if (options.TableStyle == PartitionTableStyle.Gpt && selected.Count > 128)
            {
                warnings.Add(CoreLocalization.T(
                    "GPT допускает максимум 128 разделов: выбраны 128 самых крупных участков.",
                    "GPT supports up to 128 partitions: selected the 128 largest regions."));
                selected = selected
                    .OrderByDescending(c => c.Size)
                    .Take(128)
                    .OrderBy(c => c.Offset)
                    .ToList();
            }
        }

        var planned = new List<PlannedPartition>(selected.Count);
        for (int i = 0; i < selected.Count; i++)
        {
            var (offset, size) = selected[i];
            var fs = options.FileSystem;
            if (fs == FileSystemKind.Fat32 && size > Fat32WindowsMaxBytes)
            {
                double sizeGb = size / (1024.0 * 1024.0 * 1024.0);
                warnings.Add(CoreLocalization.T(
                    $"Раздел #{i + 1} ({sizeGb:F2} ГБ) превышает лимит FAT32 в 32 ГБ для штатного форматирования Windows; выберите exFAT или NTFS.",
                    $"Partition #{i + 1} ({sizeGb:F2} GB) exceeds Windows' 32 GB FAT32 format limit; choose exFAT or NTFS."));
            }

            string label = selected.Count == 1 ? "FLASH_OK" : $"FLASH_{i + 1}";
            planned.Add(new PlannedPartition(i + 1, offset, size, fs, label));
        }

        return new PartitionPlan(options.TableStyle, planned, warnings);
    }

    private static long AlignUp(long value, long alignment)
        => ((value + alignment - 1) / alignment) * alignment;

    private static long AlignDown(long value, long alignment)
        => (value / alignment) * alignment;
}

