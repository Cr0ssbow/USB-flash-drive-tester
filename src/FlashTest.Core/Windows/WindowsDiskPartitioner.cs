using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FlashTest.Core.Models;
using FlashTest.Core.Partitioning;
using Microsoft.Win32.SafeHandles;

namespace FlashTest.Core.Windows;

/// <summary>
/// Applies a <see cref="PartitionPlan"/> to a USB flash drive via Win32 IOCTLs and formats each healthy partition.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsDiskPartitioner
{
    public static async Task ApplyPlanAsync(
        PhysicalDriveInfo drive,
        PartitionPlan plan,
        IProgress<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drive);
        ArgumentNullException.ThrowIfNull(plan);

        if (!drive.IsSafeFlashTarget)
        {
            throw new InvalidOperationException($"Отказ: диск {drive.DiskNumber} не является безопасным USB-накопителем.");
        }

        if (plan.Partitions.Count == 0)
        {
            throw new InvalidOperationException("План разметки пуст — нет ни одного пригодного живого раздела.");
        }

        status?.Report("Блокировка и размонтирование старых томов...");
        var lockedVolumes = new List<SafeFileHandle>();
        Win32BlockDevice.LockAndDismountVolumes(drive.DriveLetters, lockedVolumes);

        try
        {
            using var diskHandle = Win32Native.CreateFileW(
                drive.DevicePath,
                Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE,
                Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32Native.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (diskHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"Не удалось открыть диск {drive.DiskNumber} для разметки (Win32 {err}).");
            }

            var diskId = Guid.NewGuid();
            status?.Report($"Инициализация таблицы разделов ({plan.TableStyle})...");
            InitializePartitionTable(diskHandle, plan.TableStyle, diskId);

            status?.Report($"Создание {plan.Partitions.Count} живых разделов...");
            byte[] layoutBytes = BuildDriveLayoutBuffer(plan, drive.SizeBytes, drive.SectorSize, diskId);
            ApplyDriveLayout(diskHandle, layoutBytes);

            Win32Native.DeviceIoControl(diskHandle, Win32Native.IOCTL_DISK_UPDATE_PROPERTIES, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        finally
        {
            Win32BlockDevice.ReleaseLockedVolumes(lockedVolumes);
        }

        status?.Report("Ожидание распознавания разделов Windows...");
        await Task.Delay(1500, cancellationToken);

        foreach (var part in plan.Partitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            status?.Report($"Форматирование раздела #{part.Index} ({part.SizeGB:F2} ГБ, {part.FileSystem})...");
            await FormatPartitionAsync(drive.DiskNumber, part, cancellationToken);
        }

        status?.Report("Готово! Все выбранные живые разделы созданы и отформатированы.");
    }

    public static byte[] BuildDriveLayoutBuffer(
        PartitionPlan plan,
        long diskSizeBytes,
        int sectorSize,
        Guid diskId)
    {
        const int headerSize = 48;
        int entrySize = Marshal.SizeOf<Win32Native.PARTITION_INFORMATION_EX>();
        byte[] buffer = new byte[headerSize + plan.Partitions.Count * entrySize];

        int style = plan.TableStyle == PartitionTableStyle.Gpt
            ? Win32Native.PARTITION_STYLE_GPT
            : Win32Native.PARTITION_STYLE_MBR;

        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), style);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), plan.Partitions.Count);

        if (plan.TableStyle == PartitionTableStyle.Gpt)
        {
            long reserve = Math.Max(1024L * 1024, 34L * Math.Max(512, sectorSize));
            long usableStart = reserve;
            long usableLength = Math.Max(0, diskSizeBytes - 2 * reserve);

            diskId.TryWriteBytes(buffer.AsSpan(8, 16));
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(24, 8), usableStart);
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(32, 8), usableLength);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(40, 4), 128);
        }
        else
        {
            uint signature = unchecked((uint)diskId.GetHashCode());
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), signature);
        }

        for (int i = 0; i < plan.Partitions.Count; i++)
        {
            var p = plan.Partitions[i];
            var info = new Win32Native.PARTITION_INFORMATION_EX
            {
                PartitionStyle = style,
                StartingOffset = p.OffsetBytes,
                PartitionLength = p.SizeBytes,
                PartitionNumber = (uint)(i + 1),
                RewritePartition = 1,
                IsServicePartition = 0
            };

            if (plan.TableStyle == PartitionTableStyle.Gpt)
            {
                info.Gpt = CreateGptInfo(p.Label);
            }
            else
            {
                info.Mbr = new Win32Native.PARTITION_INFORMATION_MBR
                {
                    PartitionType = p.FileSystem == FileSystemKind.Fat32 ? (byte)0x0C : (byte)0x07,
                    BootIndicator = 0,
                    RecognizedPartition = 1,
                    HiddenSectors = (uint)(p.OffsetBytes / Math.Max(512, sectorSize)),
                    PartitionId = Guid.NewGuid()
                };
            }

            IntPtr ptr = Marshal.AllocHGlobal(entrySize);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                Marshal.Copy(ptr, buffer, headerSize + i * entrySize, entrySize);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        return buffer;
    }

    private static unsafe Win32Native.PARTITION_INFORMATION_GPT CreateGptInfo(string label)
    {
        var gpt = new Win32Native.PARTITION_INFORMATION_GPT
        {
            PartitionType = Win32Native.GptBasicDataPartitionGuid,
            PartitionId = Guid.NewGuid(),
            Attributes = 0
        };

        string cleanLabel = string.IsNullOrWhiteSpace(label) ? "Data" : label;
        int len = Math.Min(cleanLabel.Length, 35);
        for (int i = 0; i < len; i++)
        {
            gpt.Name[i] = cleanLabel[i];
        }
        gpt.Name[len] = '\0';
        return gpt;
    }

    private static void InitializePartitionTable(SafeFileHandle diskHandle, PartitionTableStyle style, Guid diskId)
    {
        var createDisk = new Win32Native.CREATE_DISK
        {
            PartitionStyle = style == PartitionTableStyle.Gpt
                ? Win32Native.PARTITION_STYLE_GPT
                : Win32Native.PARTITION_STYLE_MBR
        };

        if (style == PartitionTableStyle.Gpt)
        {
            createDisk.GptDiskId = diskId;
            createDisk.GptMaxPartitionCount = 128;
        }
        else
        {
            createDisk.MbrSignature = unchecked((uint)diskId.GetHashCode());
        }

        int size = Marshal.SizeOf<Win32Native.CREATE_DISK>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(createDisk, ptr, false);
            if (!Win32Native.DeviceIoControl(
                    diskHandle,
                    Win32Native.IOCTL_DISK_CREATE_DISK,
                    ptr,
                    (uint)size,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"Ошибка инициализации таблицы разделов (Win32 {err}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static void ApplyDriveLayout(SafeFileHandle diskHandle, byte[] layoutBytes)
    {
        IntPtr ptr = Marshal.AllocHGlobal(layoutBytes.Length);
        try
        {
            Marshal.Copy(layoutBytes, 0, ptr, layoutBytes.Length);
            if (!Win32Native.DeviceIoControl(
                    diskHandle,
                    Win32Native.IOCTL_DISK_SET_DRIVE_LAYOUT_EX,
                    ptr,
                    (uint)layoutBytes.Length,
                    IntPtr.Zero,
                    0,
                    out _,
                    IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"Ошибка записи разделов на диск (Win32 {err}).");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static async Task FormatPartitionAsync(int diskNumber, PlannedPartition part, CancellationToken cancellationToken)
    {
        string fs = part.FileSystem switch
        {
            FileSystemKind.ExFat => "EXFAT",
            FileSystemKind.Ntfs => "NTFS",
            FileSystemKind.Fat32 => "FAT32",
            _ => "EXFAT"
        };

        // Assign drive letter if missing and format using PowerShell Storage module
        string script =
            $"$p = Get-Partition -DiskNumber {diskNumber} -PartitionNumber {part.Index} -ErrorAction Stop; " +
            $"if (-not $p.DriveLetter) {{ $p | Add-PartitionAccessPath -AssignDriveLetter -ErrorAction SilentlyContinue }}; " +
            $"$p = Get-Partition -DiskNumber {diskNumber} -PartitionNumber {part.Index}; " +
            $"Format-Volume -Partition $p -FileSystem {fs} -NewFileSystemLabel '{part.Label}' -Confirm:$false -Force | Out-Null";

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить PowerShell для форматирования.");

        string stderr = await proc.StandardError.ReadToEndAsync(cancellationToken);
        await proc.WaitForExitAsync(cancellationToken);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Ошибка форматирования раздела #{part.Index}: {stderr.Trim()}");
        }
    }
}

