using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FlashTest.Core.Models;
using FlashTest.Core.Windows;

namespace FlashTest.Core.Tests;

[SupportedOSPlatform("windows")]
public class Win32LayoutAndSafetyTests
{
    [Fact]
    public void Win32PartitionStructs_MatchWindowsAbiSizes()
    {
        Assert.Equal(144, Marshal.SizeOf<Win32Native.PARTITION_INFORMATION_EX>());
        Assert.Equal(112, Marshal.SizeOf<Win32Native.PARTITION_INFORMATION_GPT>());
        Assert.Equal(32, Marshal.SizeOf<Win32Native.PARTITION_INFORMATION_MBR>());
        Assert.Equal(24, Marshal.SizeOf<Win32Native.CREATE_DISK>());
    }

    [Fact]
    public void PhysicalDriveInfo_SafetyFilter_BlocksSystemAndNonUsbDrives()
    {
        var systemNvme = new PhysicalDriveInfo(0, @"\\.\PhysicalDrive0", "Samsung SSD", "NVMe", false, false, true, 500_000_000_000, 512, ["C:"]);
        var internalSata = new PhysicalDriveInfo(1, @"\\.\PhysicalDrive1", "WD Blue", "SATA", false, false, false, 1_000_000_000_000, 512, ["D:"]);
        var usbSystem = new PhysicalDriveInfo(2, @"\\.\PhysicalDrive2", "WinToGo USB", "USB", true, true, true, 64_000_000_000, 512, ["C:"]);
        var usbFlash = new PhysicalDriveInfo(3, @"\\.\PhysicalDrive3", "Generic Flash Disk", "USB", true, true, false, 32_000_000_000, 512, ["E:"]);

        Assert.False(systemNvme.IsSafeFlashTarget);
        Assert.False(internalSata.IsSafeFlashTarget);
        Assert.False(usbSystem.IsSafeFlashTarget);
        Assert.True(usbFlash.IsSafeFlashTarget);
    }

    [Fact]
    public void DriveLayoutBuilder_BuildsExpectedHeaderAndEntries()
    {
        var diskId = Guid.NewGuid();
        var plan = new Partitioning.PartitionPlan(
            Partitioning.PartitionTableStyle.Gpt,
            [
                new Partitioning.PlannedPartition(1, 1024L * 1024, 5L * 1024 * 1024 * 1024, Partitioning.FileSystemKind.ExFat, "FLASH_1"),
                new Partitioning.PlannedPartition(2, 10L * 1024 * 1024 * 1024, 4L * 1024 * 1024 * 1024, Partitioning.FileSystemKind.ExFat, "FLASH_2")
            ],
            []);

        byte[] raw = WindowsDiskPartitioner.BuildDriveLayoutBuffer(plan, 32L * 1024 * 1024 * 1024, 512, diskId);

        Assert.Equal(48 + 2 * 144, raw.Length);
        Assert.Equal(1, BitConverter.ToInt32(raw, 0)); // GPT style = 1
        Assert.Equal(2, BitConverter.ToInt32(raw, 4)); // PartitionCount = 2
    }
}

