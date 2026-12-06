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
        Assert.True(usbFlash.IsRemovableUsbFlash);
        Assert.False(usbFlash.IsFixedUsbDrive);
    }

    [Fact]
    public void FilterUsbTargets_HidesFixedUsbByDefault_AndMarksWhenIncluded()
    {
        var systemNvme = new PhysicalDriveInfo(0, @"\\.\PhysicalDrive0", "Samsung SSD", "NVMe", false, false, true, 500_000_000_000, 512, ["C:"]);
        var usbFlash = new PhysicalDriveInfo(1, @"\\.\PhysicalDrive1", "SanDisk Flash", "USB", true, true, false, 32_000_000_000, 512, ["E:"]);
        var usbFixedHdd = new PhysicalDriveInfo(2, @"\\.\PhysicalDrive2", "WD Elements", "USB", false, true, false, 1_000_000_000_000, 512, ["F:"]);
        var usbSystem = new PhysicalDriveInfo(3, @"\\.\PhysicalDrive3", "WinToGo USB", "USB", false, true, true, 128_000_000_000, 512, ["C:"]);

        PhysicalDriveInfo[] all = [systemNvme, usbFlash, usbFixedHdd, usbSystem];

        var defaultTargets = WindowsDriveEnumerator.FilterUsbTargets(all, includeFixedUsbDrives: false);
        var withFixedTargets = WindowsDriveEnumerator.FilterUsbTargets(all, includeFixedUsbDrives: true);

        var single = Assert.Single(defaultTargets);
        Assert.Equal(1, single.DiskNumber);

        Assert.Equal(2, withFixedTargets.Count);
        Assert.Contains(withFixedTargets, d => d.DiskNumber == 1);
        Assert.Contains(withFixedTargets, d => d.DiskNumber == 2);
        Assert.True(usbFixedHdd.IsFixedUsbDrive);
        Assert.Contains("USB HDD/SSD", usbFixedHdd.DisplayName, StringComparison.Ordinal);
    }

    private sealed class FakeVolumeHandle(string letter)
    {
        public string Letter { get; } = letter;
        public bool Released { get; set; }
    }

    [Fact]
    public void LockAndDismountCore_Succeeds_AndAllowsRawVolumeInvalidFunctionOnDismount()
    {
        var handles = new List<FakeVolumeHandle>();
        var created = new List<FakeVolumeHandle>();

        Win32BlockDevice.LockAndDismountCore(
            ["E:", @"F:\"],
            handles,
            openVolume: letter =>
            {
                var h = new FakeVolumeHandle(letter);
                created.Add(h);
                return (h, 0);
            },
            lockVolume: _ => (true, 0),
            dismountVolume: h => h.Letter == "F:" ? (false, Win32Native.ERROR_INVALID_FUNCTION) : (true, 0),
            releaseHandle: h => h.Released = true);

        Assert.Equal(2, handles.Count);
        Assert.All(created, h => Assert.False(h.Released));
    }

    [Fact]
    public void LockAndDismountCore_WhenSecondVolumeLockFails_RollsBackFirstVolumeAndThrows()
    {
        var handles = new List<FakeVolumeHandle>();
        var created = new List<FakeVolumeHandle>();

        var ex = Assert.Throws<IOException>(() =>
            Win32BlockDevice.LockAndDismountCore(
                ["E:", "F:"],
                handles,
                openVolume: letter =>
                {
                    var h = new FakeVolumeHandle(letter);
                    created.Add(h);
                    return (h, 0);
                },
                lockVolume: h => h.Letter == "F:" ? (false, Win32Native.ERROR_ACCESS_DENIED) : (true, 0),
                dismountVolume: _ => (true, 0),
                releaseHandle: h => h.Released = true));

        Assert.Contains("F:", ex.Message, StringComparison.Ordinal);
        Assert.Empty(handles);
        Assert.Equal(2, created.Count);
        Assert.All(created, h => Assert.True(h.Released));
    }

    [Fact]
    public void LockAndDismountCore_SkipsMissingVolume_AndRollsBackOnDismountFailure()
    {
        var handles = new List<FakeVolumeHandle>();
        var created = new List<FakeVolumeHandle>();

        var ex = Assert.Throws<IOException>(() =>
            Win32BlockDevice.LockAndDismountCore(
                ["Z:", "E:"],
                handles,
                openVolume: letter =>
                {
                    if (letter == "Z:") return (null, Win32Native.ERROR_FILE_NOT_FOUND);
                    var h = new FakeVolumeHandle(letter);
                    created.Add(h);
                    return (h, 0);
                },
                lockVolume: _ => (true, 0),
                dismountVolume: _ => (false, Win32Native.ERROR_ACCESS_DENIED),
                releaseHandle: h => h.Released = true));

        Assert.Contains("E:", ex.Message, StringComparison.Ordinal);
        Assert.Empty(handles);
        var only = Assert.Single(created);
        Assert.True(only.Released);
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

