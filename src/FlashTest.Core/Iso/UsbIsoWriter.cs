using System.Diagnostics;
using System.Runtime.Versioning;
using FlashTest.Core.Abstractions;
using FlashTest.Core.Diagnostics;
using FlashTest.Core.Models;
using FlashTest.Core.Partitioning;
using FlashTest.Core.Windows;

namespace FlashTest.Core.Iso;

public enum IsoWriteMode
{
    Auto,
    WindowsUefiFat32,
    RawHybridImage
}

public sealed record IsoWriteProgress(
    double Percent,
    double SpeedMBps,
    string StatusMessage);

/// <summary>
/// Writes bootable Windows 10/11/Server or Linux/Ubuntu ISO images to a manually selected USB flash drive.
/// </summary>
[SupportedOSPlatform("windows")]
public static class UsbIsoWriter
{
    private const long Fat32FileLimitBytes = 4_000_000_000L; // Safely under 4 GiB - 1
    private const long Fat32PartitionCapBytes = 31L * 1024 * 1024 * 1024; // Under 32 GiB Windows limit

    public static async Task WriteRawIsoToDeviceAsync(
        string isoPath,
        IBlockDevice device,
        IProgress<IsoWriteProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isoPath);
        ArgumentNullException.ThrowIfNull(device);

        await using var isoStream = new FileStream(isoPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        long isoLength = isoStream.Length;
        if (isoLength == 0)
        {
            throw new InvalidOperationException("Выбранный ISO-файл пуст.");
        }

        int sectorSize = Math.Max(512, device.SectorSize);
        long alignedTotal = ((isoLength + sectorSize - 1) / sectorSize) * sectorSize;
        if (alignedTotal > device.SizeBytes)
        {
            throw new InvalidOperationException(
                $"Образ ({isoLength / (1024.0 * 1024.0 * 1024.0):F2} ГБ) не помещается на накопитель ({device.SizeBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ).");
        }

        const int bufferSize = 4 * 1024 * 1024;
        byte[] buffer = new byte[bufferSize];
        long offset = 0;

        while (offset < isoLength)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int toRead = (int)Math.Min(bufferSize, isoLength - offset);
            int totalRead = 0;
            while (totalRead < toRead)
            {
                int n = await isoStream.ReadAsync(buffer.AsMemory(totalRead, toRead - totalRead), cancellationToken);
                if (n == 0) break;
                totalRead += n;
            }

            if (totalRead == 0) break;

            int alignedWriteLen = ((totalRead + sectorSize - 1) / sectorSize) * sectorSize;
            if (alignedWriteLen > totalRead)
            {
                Array.Clear(buffer, totalRead, alignedWriteLen - totalRead);
            }

            var sw = Stopwatch.GetTimestamp();
            await device.WriteAsync(offset, buffer.AsMemory(0, alignedWriteLen), cancellationToken);
            double elapsed = Math.Max(Stopwatch.GetElapsedTime(sw).TotalSeconds, 1e-6);
            double speed = (alignedWriteLen / (1024.0 * 1024.0)) / elapsed;

            offset += totalRead;
            double pct = Math.Clamp(offset * 100.0 / isoLength, 0, 100);
            progress?.Report(new IsoWriteProgress(pct, speed, $"Запись образа: {offset / (1024.0 * 1024.0):F0} / {isoLength / (1024.0 * 1024.0):F0} МБ"));
        }

        device.Flush();
    }

    public static async Task FlashIsoAsync(
        PhysicalDriveInfo drive,
        string isoPath,
        IsoWriteMode mode,
        IReadOnlyList<HealthRange>? healthyRanges,
        IProgress<IsoWriteProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (!drive.IsSafeFlashTarget)
        {
            throw new InvalidOperationException($"Отказ: диск {drive.DiskNumber} не является безопасным съёмным USB-накопителем.");
        }

        if (!File.Exists(isoPath))
        {
            throw new FileNotFoundException("ISO-файл не найден.", isoPath);
        }

        var isoInfo = new FileInfo(isoPath);
        if (isoInfo.Length > drive.SizeBytes)
        {
            throw new InvalidOperationException(
                $"Образ ({isoInfo.Length / (1024.0 * 1024.0 * 1024.0):F2} ГБ) больше накопителя ({drive.SizeBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ).");
        }

        if (mode == IsoWriteMode.RawHybridImage)
        {
            progress?.Report(new IsoWriteProgress(0, 0, "Открытие флешки для прямой записи образа..."));
            await using var rawDevice = Win32BlockDevice.Open(drive, writeAccess: true);
            await WriteRawIsoToDeviceAsync(isoPath, rawDevice, progress, cancellationToken);
            progress?.Report(new IsoWriteProgress(100, 0, "Запись образа завершена! Флешка готова к загрузке."));
            return;
        }

        // Mount ISO to inspect contents (Auto detects Windows vs Linux)
        progress?.Report(new IsoWriteProgress(2, 0, "Монтирование ISO-образа..."));
        string isoRoot = await MountIsoAsync(isoPath, cancellationToken);

        try
        {
            string wimPath = Path.Combine(isoRoot, "sources", "install.wim");
            string esdPath = Path.Combine(isoRoot, "sources", "install.esd");
            bool isWindowsIso = File.Exists(wimPath) || File.Exists(esdPath) || Directory.Exists(Path.Combine(isoRoot, "sources"));

            if (mode == IsoWriteMode.Auto && !isWindowsIso)
            {
                await DismountIsoAsync(isoPath);
                progress?.Report(new IsoWriteProgress(5, 0, "Обнаружен Linux/Hybrid ISO — переключаюсь на прямую побайтовую запись..."));
                await using var rawDevice = Win32BlockDevice.Open(drive, writeAccess: true);
                await WriteRawIsoToDeviceAsync(isoPath, rawDevice, progress, cancellationToken);
                progress?.Report(new IsoWriteProgress(100, 0, "Запись образа завершена! Флешка готова к загрузке."));
                return;
            }

            bool hasLargeEsd = File.Exists(esdPath) && new FileInfo(esdPath).Length > Fat32FileLimitBytes;
            bool needsSplitWim = !hasLargeEsd && File.Exists(wimPath) && new FileInfo(wimPath).Length > Fat32FileLimitBytes;
            var fs = hasLargeEsd ? FileSystemKind.Ntfs : FileSystemKind.Fat32;

            var baseRanges = (healthyRanges is { Count: > 0 })
                ? healthyRanges
                : [new HealthRange(0, drive.SizeBytes, ChunkHealth.Healthy)];

            var plan = PartitionPlanner.BuildPlan(
                drive.SizeBytes,
                drive.SectorSize,
                baseRanges,
                new PartitionPlanOptions(
                    PartitionSelectionMode.SingleLargestHealthy,
                    PartitionTableStyle.Gpt,
                    fs));

            if (plan.Partitions.Count == 0)
            {
                throw new InvalidOperationException("На накопителе нет живого участка достаточного размера для создания загрузочного раздела.");
            }

            // Clamp FAT32 partition size to 31 GiB so Windows Format-Volume always succeeds cleanly
            var firstPart = plan.Partitions[0];
            if (fs == FileSystemKind.Fat32 && firstPart.SizeBytes > Fat32PartitionCapBytes)
            {
                firstPart = firstPart with { SizeBytes = Fat32PartitionCapBytes, Label = "FLASH_BOOT" };
                plan = plan with { Partitions = [firstPart] };
            }
            else
            {
                firstPart = firstPart with { Label = "FLASH_BOOT" };
                plan = plan with { Partitions = [firstPart] };
            }

            if (firstPart.SizeBytes < isoInfo.Length)
            {
                throw new InvalidOperationException(
                    $"Живого участка ({firstPart.SizeGB:F2} ГБ) недостаточно для этого ISO ({isoInfo.Length / (1024.0 * 1024.0 * 1024.0):F2} ГБ).");
            }

            var partProgress = new Progress<string>(msg => progress?.Report(new IsoWriteProgress(10, 0, msg)));
            await WindowsDiskPartitioner.ApplyPlanAsync(drive, plan, partProgress, cancellationToken);

            string usbRoot = await GetPartitionRootPathAsync(drive.DiskNumber, 1, cancellationToken);
            progress?.Report(new IsoWriteProgress(18, 0, $"Копирование файлов образа на {usbRoot}..."));

            await CopyDirectoryWithProgressAsync(
                isoRoot,
                usbRoot,
                skipLargeWimPath: needsSplitWim ? wimPath : null,
                progress,
                cancellationToken);

            if (needsSplitWim)
            {
                string destSwm = Path.Combine(usbRoot, "sources", "install.swm");
                Directory.CreateDirectory(Path.GetDirectoryName(destSwm)!);
                progress?.Report(new IsoWriteProgress(82, 0, "Разбиение install.wim (>4 ГБ) для загрузки UEFI FAT32 через DISM..."));
                await SplitWimImageAsync(wimPath, destSwm, cancellationToken);
            }

            progress?.Report(new IsoWriteProgress(100, 0, $"Загрузочная флешка ({usbRoot}) успешно создана!"));
        }
        finally
        {
            await DismountIsoAsync(isoPath);
        }
    }

    private static async Task CopyDirectoryWithProgressAsync(
        string sourceRoot,
        string destRoot,
        string? skipLargeWimPath,
        IProgress<IsoWriteProgress>? progress,
        CancellationToken cancellationToken)
    {
        var files = Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories);
        long totalBytes = 0;
        foreach (string f in files)
        {
            if (skipLargeWimPath is not null && string.Equals(f, skipLargeWimPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            totalBytes += new FileInfo(f).Length;
        }
        totalBytes = Math.Max(1, totalBytes);

        long copiedBytes = 0;
        byte[] buffer = new byte[1024 * 1024];

        foreach (string srcFile in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (skipLargeWimPath is not null && string.Equals(srcFile, skipLargeWimPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string rel = Path.GetRelativePath(sourceRoot, srcFile);
            string dstFile = Path.Combine(destRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);

            await using var srcStream = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true);
            await using var dstStream = new FileStream(dstFile, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true);

            int read;
            while ((read = await srcStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                var sw = Stopwatch.GetTimestamp();
                await dstStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                double sec = Math.Max(Stopwatch.GetElapsedTime(sw).TotalSeconds, 1e-6);
                double speed = (read / (1024.0 * 1024.0)) / sec;

                copiedBytes += read;
                double pct = 18.0 + (copiedBytes * (skipLargeWimPath is null ? 80.0 : 62.0) / totalBytes);
                progress?.Report(new IsoWriteProgress(pct, speed, $"Копирование: {rel}"));
            }
        }
    }

    private static async Task<string> MountIsoAsync(string isoPath, CancellationToken cancellationToken)
    {
        string escaped = isoPath.Replace("'", "''");
        string script = $"$img = Mount-DiskImage -ImagePath '{escaped}' -PassThru; ($img | Get-Volume).DriveLetter";
        string output = await RunPowerShellAsync(script, cancellationToken);
        string letter = output.Trim().TrimEnd(':');
        if (string.IsNullOrWhiteSpace(letter) || letter.Length != 1)
        {
            throw new InvalidOperationException($"Не удалось определить букву смонтированного ISO-образа: '{output}'.");
        }
        return $"{letter}:\\";
    }

    private static async Task DismountIsoAsync(string isoPath)
    {
        try
        {
            string escaped = isoPath.Replace("'", "''");
            await RunPowerShellAsync($"Dismount-DiskImage -ImagePath '{escaped}' -ErrorAction SilentlyContinue | Out-Null", CancellationToken.None);
        }
        catch
        {
            // Ignore dismount cleanup failure
        }
    }

    private static async Task<string> GetPartitionRootPathAsync(int diskNumber, int partitionNumber, CancellationToken cancellationToken)
    {
        string script = $"$p = Get-Partition -DiskNumber {diskNumber} -PartitionNumber {partitionNumber}; $p.DriveLetter";
        string output = await RunPowerShellAsync(script, cancellationToken);
        string letter = output.Trim().TrimEnd(':');
        if (string.IsNullOrWhiteSpace(letter) || letter.Length != 1)
        {
            throw new InvalidOperationException("Не удалось получить букву отформатированного раздела USB-флешки.");
        }
        return $"{letter}:\\";
    }

    private static async Task SplitWimImageAsync(string wimPath, string swmPath, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dism.exe",
            Arguments = $"/Split-Image /ImageFile:\"{wimPath}\" /SWMFile:\"{swmPath}\" /FileSize:3800",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить dism.exe");
        string stdout = await proc.StandardOutput.ReadToEndAsync(cancellationToken);
        string stderr = await proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Ошибка DISM при разбиении install.wim: {stderr} {stdout}".Trim());
        }
    }

    private static async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить PowerShell.");
        string stdout = await proc.StandardOutput.ReadToEndAsync(cancellationToken);
        string stderr = await proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Ошибка PowerShell: {stderr.Trim()}");
        }

        return stdout;
    }
}
