using System.ComponentModel;
using System.Runtime.InteropServices;
using FlashTest.Core.Abstractions;
using FlashTest.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace FlashTest.Core.Windows;

/// <summary>
/// Unbuffered Win32 raw block device access (\\.\PhysicalDriveN) with volume locking.
/// </summary>
public sealed unsafe class Win32BlockDevice : IBlockDevice
{
    private readonly SafeFileHandle _handle;
    private readonly List<SafeFileHandle> _lockedVolumes = [];
    private bool _disposed;

    private Win32BlockDevice(SafeFileHandle handle, long sizeBytes, int sectorSize, List<SafeFileHandle> lockedVolumes)
    {
        _handle = handle;
        SizeBytes = sizeBytes;
        SectorSize = sectorSize;
        _lockedVolumes = lockedVolumes;
    }

    public long SizeBytes { get; }
    public int SectorSize { get; }

    public static Win32BlockDevice Open(PhysicalDriveInfo drive, bool writeAccess)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (!drive.IsSafeFlashTarget)
        {
            throw new InvalidOperationException(
                $"Отказ: диск {drive.DiskNumber} ({drive.Model}) не является безопасным съёмным USB-накопителем.");
        }

        var lockedVolumes = new List<SafeFileHandle>();
        if (writeAccess)
        {
            LockAndDismountVolumes(drive.DriveLetters, lockedVolumes);
        }

        uint access = writeAccess
            ? (Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE)
            : Win32Native.GENERIC_READ;

        uint flags = Win32Native.FILE_FLAG_NO_BUFFERING | (writeAccess ? Win32Native.FILE_FLAG_WRITE_THROUGH : 0);

        var handle = Win32Native.CreateFileW(
            drive.DevicePath,
            access,
            Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
            IntPtr.Zero,
            Win32Native.OPEN_EXISTING,
            flags,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            ReleaseLockedVolumes(lockedVolumes);
            throw new Win32Exception(err, $"Не удалось открыть {drive.DevicePath} (код {err}). Запустите программу от имени Администратора.");
        }

        return new Win32BlockDevice(handle, drive.SizeBytes, Math.Max(512, drive.SectorSize), lockedVolumes);
    }

    public Task<int> ReadAsync(long offsetBytes, Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        void* aligned = NativeMemory.AlignedAlloc((nuint)buffer.Length, (nuint)Math.Max(4096, SectorSize));
        try
        {
            if (!Win32Native.SetFilePointerEx(_handle, offsetBytes, out _, 0))
            {
                throw new IOException($"Ошибка позиционирования чтения на {offsetBytes}", new Win32Exception(Marshal.GetLastWin32Error()));
            }

            if (!Win32Native.ReadFile(_handle, (IntPtr)aligned, (uint)buffer.Length, out uint bytesRead, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException($"Ошибка чтения по смещению {offsetBytes} (Win32 {err})", new Win32Exception(err));
            }

            new ReadOnlySpan<byte>(aligned, (int)bytesRead).CopyTo(buffer.Span);
            return Task.FromResult((int)bytesRead);
        }
        finally
        {
            NativeMemory.AlignedFree(aligned);
        }
    }

    public Task WriteAsync(long offsetBytes, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        void* aligned = NativeMemory.AlignedAlloc((nuint)buffer.Length, (nuint)Math.Max(4096, SectorSize));
        try
        {
            buffer.Span.CopyTo(new Span<byte>(aligned, buffer.Length));

            if (!Win32Native.SetFilePointerEx(_handle, offsetBytes, out _, 0))
            {
                throw new IOException($"Ошибка позиционирования записи на {offsetBytes}", new Win32Exception(Marshal.GetLastWin32Error()));
            }

            if (!Win32Native.WriteFile(_handle, (IntPtr)aligned, (uint)buffer.Length, out uint written, IntPtr.Zero) || written != buffer.Length)
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException($"Ошибка записи по смещению {offsetBytes} (Win32 {err})", new Win32Exception(err));
            }

            return Task.CompletedTask;
        }
        finally
        {
            NativeMemory.AlignedFree(aligned);
        }
    }

    public void Flush()
    {
        if (!_disposed && !_handle.IsInvalid)
        {
            Win32Native.FlushFileBuffers(_handle);
        }
    }

    internal static void LockAndDismountVolumes(IReadOnlyList<string> driveLetters, List<SafeFileHandle> lockedHandles)
    {
        foreach (string letter in driveLetters)
        {
            string volPath = $@"\\.\{letter.TrimEnd('\\')}";
            var vol = Win32Native.CreateFileW(
                volPath,
                Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE,
                Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32Native.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (vol.IsInvalid) continue;

            Win32Native.DeviceIoControl(vol, Win32Native.FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            Win32Native.DeviceIoControl(vol, Win32Native.FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            lockedHandles.Add(vol);
        }
    }

    internal static void ReleaseLockedVolumes(List<SafeFileHandle> lockedHandles)
    {
        foreach (var h in lockedHandles)
        {
            if (!h.IsInvalid)
            {
                Win32Native.DeviceIoControl(h, Win32Native.FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                h.Dispose();
            }
        }
        lockedHandles.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
        ReleaseLockedVolumes(_lockedVolumes);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
