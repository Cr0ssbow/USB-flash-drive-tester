using FlashTest.Core.Diagnostics;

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
            warnings.Add("MBR поддерживает максимум 2 ТБ; область выше 2 ТБ недоступна. Рекомендуется GPT.");
        }

        if (usableEnd <= usableStart)
        {
            warnings.Add("Недостаточно места на диске для создания таблицы разделов.");
            return new PartitionPlan(options.TableStyle, [], warnings);
        }

        var candidates = new List<(long Offset, long Size)>();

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

        if (candidates.Count == 0)
        {
            warnings.Add("Не найдено ни одного живого участка достаточного размера (минимум " +
                         $"{options.MinimumPartitionSizeBytes / (1024.0 * 1024.0):F0} МБ).");
            return new PartitionPlan(options.TableStyle, [], warnings);
        }

        List<(long Offset, long Size)> selected;
        if (options.Mode == PartitionSelectionMode.SingleLargestHealthy)
        {
            var largest = candidates.OrderByDescending(c => c.Size).First();
            selected = [largest];
        }
        else
        {
            selected = candidates.OrderBy(c => c.Offset).ToList();
            if (options.TableStyle == PartitionTableStyle.Mbr && selected.Count > 4)
            {
                warnings.Add($"MBR допускает максимум 4 основных раздела: из {selected.Count} живых участков выбраны 4 самых крупных. Для всех участков выберите GPT.");
                selected = selected
                    .OrderByDescending(c => c.Size)
                    .Take(4)
                    .OrderBy(c => c.Offset)
                    .ToList();
            }
            else if (options.TableStyle == PartitionTableStyle.Gpt && selected.Count > 128)
            {
                warnings.Add($"GPT допускает максимум 128 разделов: выбраны 128 самых крупных участков.");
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
                warnings.Add($"Раздел #{i + 1} ({size / (1024.0 * 1024.0 * 1024.0):F2} ГБ) превышает лимит FAT32 в 32 ГБ для штатного форматирования Windows; выберите exFAT или NTFS.");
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

