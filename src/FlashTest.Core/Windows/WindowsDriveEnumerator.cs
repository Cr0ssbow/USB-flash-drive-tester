using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FlashTest.Core.Models;

namespace FlashTest.Core.Windows;

/// <summary>
/// Enumerates physical drives on Windows and safely identifies USB flash targets.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDriveEnumerator
{
    public IReadOnlyList<PhysicalDriveInfo> GetUsbFlashDrives(bool includeFixedUsbDrives = false)
    {
        return FilterUsbTargets(GetAllPhysicalDrives(), includeFixedUsbDrives);
    }

    public static IReadOnlyList<PhysicalDriveInfo> FilterUsbTargets(
        IEnumerable<PhysicalDriveInfo> drives,
        bool includeFixedUsbDrives = false)
    {
        ArgumentNullException.ThrowIfNull(drives);
        return drives
            .Where(d => includeFixedUsbDrives ? d.IsSafeFlashTarget : d.IsRemovableUsbFlash)
            .ToList();
    }

    public IReadOnlyList<PhysicalDriveInfo> GetAllPhysicalDrives()
    {
        var (diskToLetters, systemDiskNumbers) = MapDriveLettersToDisks();
        var result = new List<PhysicalDriveInfo>();

        for (int diskNum = 0; diskNum < 32; diskNum++)
        {
            string path = $@"\\.\PhysicalDrive{diskNum}";
            using var handle = Win32Native.CreateFileW(
                path,
                0, // Query metadata without needing write locks
                Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32Native.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                continue;
            }

            if (!TryGetGeometry(handle, out long diskSize, out int sectorSize))
            {
                continue;
            }

            TryGetStorageDescriptor(handle, out string model, out int busType, out bool isRemovable);

            diskToLetters.TryGetValue(diskNum, out var letters);
            letters ??= [];

            bool isSystem = systemDiskNumbers.Contains(diskNum) || diskNum == 0 && !IsUsbBus(busType);
            bool isUsb = IsUsbBus(busType);
            string busName = FormatBusType(busType);

            result.Add(new PhysicalDriveInfo(
                diskNum,
                path,
                model,
                busName,
                isRemovable,
                isUsb,
                isSystem,
                diskSize,
                sectorSize > 0 ? sectorSize : 512,
                letters));
        }

        return result;
    }

    private static bool IsUsbBus(int busType) => busType == Win32Native.BusTypeUsb;

    private static string FormatBusType(int busType) => busType switch
    {
        1 => "SCSI",
        3 => "ATA",
        7 => "USB",
        11 => "SATA",
        17 => "NVMe",
        _ => $"Bus({busType})"
    };

    private static (Dictionary<int, List<string>> DiskToLetters, HashSet<int> SystemDisks) MapDriveLettersToDisks()
    {
        var map = new Dictionary<int, List<string>>();
        var systemDisks = new HashSet<int>();

        string? systemRootLetter = Path.GetPathRoot(Environment.SystemDirectory)?
            .TrimEnd('\\')
            .ToUpperInvariant();

        var buffer = new char[512];
        uint len = Win32Native.GetLogicalDriveStringsW((uint)buffer.Length, buffer);
        if (len == 0)
        {
            return (map, systemDisks);
        }

        int idx = 0;
        while (idx < len)
        {
            int end = Array.IndexOf(buffer, '\0', idx);
            if (end <= idx) break;

            string root = new string(buffer, idx, end - idx); // e.g. "C:\"
            idx = end + 1;

            string letter = root.TrimEnd('\\'); // "C:"
            string volumePath = $@"\\.\{letter}";

            using var volHandle = Win32Native.CreateFileW(
                volumePath,
                0,
                Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32Native.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (volHandle.IsInvalid)
            {
                continue;
            }

            if (TryGetDeviceNumber(volHandle, out int diskNumber))
            {
                if (!map.TryGetValue(diskNumber, out var list))
                {
                    list = [];
                    map[diskNumber] = list;
                }

                list.Add(letter);

                if (string.Equals(letter, systemRootLetter, StringComparison.OrdinalIgnoreCase))
                {
                    systemDisks.Add(diskNumber);
                }
            }
        }

        return (map, systemDisks);
    }

    private static bool TryGetDeviceNumber(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out int diskNumber)
    {
        diskNumber = -1;
        int size = Marshal.SizeOf<Win32Native.STORAGE_DEVICE_NUMBER>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            if (!Win32Native.DeviceIoControl(
                    handle,
                    Win32Native.IOCTL_STORAGE_GET_DEVICE_NUMBER,
                    IntPtr.Zero,
                    0,
                    ptr,
                    (uint)size,
                    out _,
                    IntPtr.Zero))
            {
                return false;
            }

            var devNum = Marshal.PtrToStructure<Win32Native.STORAGE_DEVICE_NUMBER>(ptr);
            diskNumber = (int)devNum.DeviceNumber;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static bool TryGetGeometry(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out long diskSize, out int sectorSize)
    {
        diskSize = 0;
        sectorSize = 512;
        int size = Marshal.SizeOf<Win32Native.DISK_GEOMETRY_EX>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            if (!Win32Native.DeviceIoControl(
                    handle,
                    Win32Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX,
                    IntPtr.Zero,
                    0,
                    ptr,
                    (uint)size,
                    out _,
                    IntPtr.Zero))
            {
                return false;
            }

            var geo = Marshal.PtrToStructure<Win32Native.DISK_GEOMETRY_EX>(ptr);
            diskSize = geo.DiskSize;
            sectorSize = (int)geo.Geometry.BytesPerSector;
            return diskSize > 0;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static void TryGetStorageDescriptor(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        out string model,
        out int busType,
        out bool isRemovable)
    {
        model = "USB Flash Drive";
        busType = 0;
        isRemovable = false;

        var query = new Win32Native.STORAGE_PROPERTY_QUERY
        {
            PropertyId = 0, // StorageDeviceProperty
            QueryType = 0   // PropertyStandardQuery
        };

        const int outSize = 1024;
        IntPtr queryPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Win32Native.STORAGE_PROPERTY_QUERY>());
        IntPtr outPtr = Marshal.AllocHGlobal(outSize);
        try
        {
            Marshal.StructureToPtr(query, queryPtr, false);
            if (!Win32Native.DeviceIoControl(
                    handle,
                    Win32Native.IOCTL_STORAGE_QUERY_PROPERTY,
                    queryPtr,
                    (uint)Marshal.SizeOf<Win32Native.STORAGE_PROPERTY_QUERY>(),
                    outPtr,
                    outSize,
                    out uint returned,
                    IntPtr.Zero) || returned < Marshal.SizeOf<Win32Native.STORAGE_DEVICE_DESCRIPTOR>())
            {
                return;
            }

            var desc = Marshal.PtrToStructure<Win32Native.STORAGE_DEVICE_DESCRIPTOR>(outPtr);
            busType = desc.BusType;
            isRemovable = desc.RemovableMedia != 0;

            var raw = new byte[returned];
            Marshal.Copy(outPtr, raw, 0, (int)returned);

            string vendor = ReadAsciiZ(raw, desc.VendorIdOffset);
            string product = ReadAsciiZ(raw, desc.ProductIdOffset);
            string combined = $"{vendor} {product}".Trim();
            if (!string.IsNullOrWhiteSpace(combined))
            {
                model = combined;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(queryPtr);
            Marshal.FreeHGlobal(outPtr);
        }
    }

    private static string ReadAsciiZ(byte[] buffer, uint offset)
    {
        if (offset == 0 || offset >= buffer.Length) return string.Empty;
        int end = Array.IndexOf(buffer, (byte)0, (int)offset);
        int count = (end >= 0 ? end : buffer.Length) - (int)offset;
        return count > 0 ? Encoding.ASCII.GetString(buffer, (int)offset, count).Trim() : string.Empty;
    }
}

