using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FlashTest.Core.Localization;
using FlashTest.Core.Models;

namespace FlashTest.Core.Windows;

public sealed record DriveTemperatureReading(
    bool IsSupported,
    int? Celsius,
    int? WarningCelsius,
    int? CriticalCelsius,
    string DisplayText);

/// <summary>
/// Queries real hardware temperature for the selected USB drive via Win32 StorageDeviceTemperatureProperty.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsDriveTemperatureReader
{
    private const int StorageDeviceTemperatureProperty = 13;

    public static DriveTemperatureReading Read(PhysicalDriveInfo drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (!drive.IsSafeFlashTarget)
        {
            return new DriveTemperatureReading(false, null, null, null, CoreLocalization.T("Н/Д", "N/A"));
        }

        using var handle = Win32Native.CreateFileW(
            drive.DevicePath,
            0,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return new DriveTemperatureReading(false, null, null, null, CoreLocalization.T("Н/Д (нет доступа)", "N/A (no access)"));
        }

        var query = new Win32Native.STORAGE_PROPERTY_QUERY
        {
            PropertyId = StorageDeviceTemperatureProperty,
            QueryType = 0
        };

        const int outSize = 512;
        int querySize = Marshal.SizeOf<Win32Native.STORAGE_PROPERTY_QUERY>();
        IntPtr queryPtr = Marshal.AllocHGlobal(querySize);
        IntPtr outPtr = Marshal.AllocHGlobal(outSize);

        try
        {
            Marshal.StructureToPtr(query, queryPtr, false);
            if (!Win32Native.DeviceIoControl(
                    handle,
                    Win32Native.IOCTL_STORAGE_QUERY_PROPERTY,
                    queryPtr,
                    (uint)querySize,
                    outPtr,
                    outSize,
                    out uint returned,
                    IntPtr.Zero) || returned < 28)
            {
                return new DriveTemperatureReading(false, null, null, null, CoreLocalization.T("Н/Д (нет датчика)", "N/A (no sensor)"));
            }

            byte[] raw = new byte[returned];
            Marshal.Copy(outPtr, raw, 0, (int)returned);
            return ParseDescriptor(raw);
        }
        finally
        {
            Marshal.FreeHGlobal(queryPtr);
            Marshal.FreeHGlobal(outPtr);
        }
    }

    public static DriveTemperatureReading ParseDescriptor(ReadOnlySpan<byte> raw)
    {
        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR:
        // 0: Version (4), 4: Size (4), 8: CriticalTemperature (2), 10: WarningTemperature (2),
        // 12: InfoCount (2), 14..23: Reserved, 24..: STORAGE_TEMPERATURE_INFO[0] (Temperature at +2 = offset 26)
        if (raw.Length < 28)
        {
            return new DriveTemperatureReading(false, null, null, null, CoreLocalization.T("Н/Д (нет датчика)", "N/A (no sensor)"));
        }

        ushort infoCount = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(12, 2));
        if (infoCount == 0)
        {
            return new DriveTemperatureReading(false, null, null, null, CoreLocalization.T("Н/Д (нет датчика)", "N/A (no sensor)"));
        }

        short critical = BinaryPrimitives.ReadInt16LittleEndian(raw.Slice(8, 2));
        short warning = BinaryPrimitives.ReadInt16LittleEndian(raw.Slice(10, 2));
        short temp = BinaryPrimitives.ReadInt16LittleEndian(raw.Slice(26, 2));

        // 0x8000 (short.MinValue) or extreme sentinel values mean sensor unsupported
        if (temp == short.MinValue || temp < -40 || temp > 150)
        {
            return new DriveTemperatureReading(false, null, null, null, CoreLocalization.T("Н/Д (нет датчика)", "N/A (no sensor)"));
        }

        int? warnC = warning is > 0 and < 150 ? warning : null;
        int? critC = critical is > 0 and < 150 ? critical : null;
        string status = warnC.HasValue && temp >= warnC.Value
            ? CoreLocalization.T($"{temp} °C (нагрев!)", $"{temp} °C (hot!)")
            : $"{temp} °C";

        return new DriveTemperatureReading(true, temp, warnC, critC, status);
    }
}

