using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FlashTest.Core.Abstractions;
using FlashTest.Core.Localization;
using FlashTest.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace FlashTest.Core.Windows;

/// <summary>
/// Unbuffered Win32 raw block device access (\\.\PhysicalDriveN) with overlapped timeout/cancellation support.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class Win32BlockDevice : IBlockDevice
{
    private const int MaxTransferBytes = 1024 * 1024; // 1 MiB sub-transfers for responsive timeout/cancel
    private const int PerTransferTimeoutMs = 6_000;   // 6 seconds per 1 MiB (< 0.17 MB/s = stalled)
    private const int CancelGraceWaitMs = 1_500;      // Wait up to 1.5s for CancelIoEx before detaching hung IRP

    private readonly SafeFileHandle _handle;
    private readonly List<SafeFileHandle> _lockedVolumes = [];
    private bool _hasStalledIo;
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

        uint flags = Win32Native.FILE_FLAG_NO_BUFFERING
                   | Win32Native.FILE_FLAG_OVERLAPPED
                   | (writeAccess ? Win32Native.FILE_FLAG_WRITE_THROUGH : 0);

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

        int alignment = Math.Max(4096, SectorSize);
        int sliceMax = AlignDown(MaxTransferBytes, Math.Max(512, SectorSize));
        int allocSize = Math.Min(buffer.Length, sliceMax);
        void* aligned = NativeMemory.AlignedAlloc((nuint)allocSize, (nuint)alignment);

        try
        {
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = Math.Min(allocSize, buffer.Length - totalRead);
                uint transferred = ExecuteOverlappedIo(
                    isWrite: false,
                    offsetBytes + totalRead,
                    ref aligned,
                    (uint)toRead,
                    cancellationToken);

                new ReadOnlySpan<byte>(aligned, (int)transferred).CopyTo(buffer.Span.Slice(totalRead));
                totalRead += (int)transferred;

                if (transferred < toRead)
                {
                    break;
                }
            }

            return Task.FromResult(totalRead);
        }
        finally
        {
            if (aligned != null)
            {
                NativeMemory.AlignedFree(aligned);
            }
        }
    }

    public Task WriteAsync(long offsetBytes, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        int alignment = Math.Max(4096, SectorSize);
        int sliceMax = AlignDown(MaxTransferBytes, Math.Max(512, SectorSize));
        int allocSize = Math.Min(buffer.Length, sliceMax);
        void* aligned = NativeMemory.AlignedAlloc((nuint)allocSize, (nuint)alignment);

        try
        {
            int totalWritten = 0;
            while (totalWritten < buffer.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toWrite = Math.Min(allocSize, buffer.Length - totalWritten);
                buffer.Span.Slice(totalWritten, toWrite).CopyTo(new Span<byte>(aligned, toWrite));

                uint transferred = ExecuteOverlappedIo(
                    isWrite: true,
                    offsetBytes + totalWritten,
                    ref aligned,
                    (uint)toWrite,
                    cancellationToken);

                if (transferred != toWrite)
                {
                    throw new IOException($"Неполная запись по смещению {offsetBytes + totalWritten}: записано {transferred} из {toWrite} Б.");
                }

                totalWritten += (int)transferred;
            }

            return Task.CompletedTask;
        }
        finally
        {
            if (aligned != null)
            {
                NativeMemory.AlignedFree(aligned);
            }
        }
    }

    private uint ExecuteOverlappedIo(
        bool isWrite,
        long offsetBytes,
        ref void* alignedBuffer,
        uint length,
        CancellationToken cancellationToken)
    {
        var ioEvent = new ManualResetEvent(false);
        var ov = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        ov->OffsetLow = unchecked((int)(offsetBytes & 0xFFFFFFFFL));
        ov->OffsetHigh = unchecked((int)((offsetBytes >> 32) & 0xFFFFFFFFL));
        ov->EventHandle = ioEvent.SafeWaitHandle.DangerousGetHandle();

        bool ownershipTransferred = false;
        try
        {
            bool started = isWrite
                ? Win32Native.WriteFile(_handle, (IntPtr)alignedBuffer, length, out uint immediateBytes, ov)
                : Win32Native.ReadFile(_handle, (IntPtr)alignedBuffer, length, out immediateBytes, ov);

            if (started)
            {
                return immediateBytes;
            }

            int err = Marshal.GetLastWin32Error();
            if (err != Win32Native.ERROR_IO_PENDING)
            {
                string op = isWrite ? "записи" : "чтения";
                throw new IOException($"Ошибка {op} по смещению {offsetBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ (Win32 {err})", new Win32Exception(err));
            }

            WaitHandle[] handles = [ioEvent, cancellationToken.WaitHandle];
            int waitResult = WaitHandle.WaitAny(handles, PerTransferTimeoutMs);

            if (waitResult == 0)
            {
                if (!Win32Native.GetOverlappedResult(_handle, ov, out uint transferred, bWait: false))
                {
                    int asyncErr = Marshal.GetLastWin32Error();
                    string op = isWrite ? "записи" : "чтения";
                    throw new IOException($"Ошибка {op} по смещению {offsetBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ (Win32 {asyncErr})", new Win32Exception(asyncErr));
                }
                return transferred;
            }

            Win32Native.CancelIoEx(_handle, ov);
            if (ioEvent.WaitOne(CancelGraceWaitMs))
            {
                Win32Native.GetOverlappedResult(_handle, ov, out _, bWait: false);
            }
            else
            {
                // Driver holds the IRP; detach native buffers safely to avoid use-after-free and return immediately
                _hasStalledIo = true;
                ownershipTransferred = true;
                DetachHungIoResources(ov, alignedBuffer, ioEvent);
                alignedBuffer = null;
            }

            if (waitResult == 1)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            string action = isWrite ? "записи" : "чтения";
            throw new IOException($"Тайм-аут {action} по смещению {offsetBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ (драйвер/флешка не ответили за {PerTransferTimeoutMs / 1000} с)");
        }
        finally
        {
            if (!ownershipTransferred)
            {
                NativeMemory.Free(ov);
                ioEvent.Dispose();
            }
        }
    }

    private static void DetachHungIoResources(NativeOverlapped* ov, void* alignedBuffer, ManualResetEvent ioEvent)
    {
        var state = new HungIoState((IntPtr)ov, (IntPtr)alignedBuffer, ioEvent);
        RegisteredWaitHandle? reg = null;
        reg = ThreadPool.RegisterWaitForSingleObject(
            ioEvent,
            static (s, _) =>
            {
                if (s is HungIoState st)
                {
                    st.Handle?.Unregister(null);
                    NativeMemory.Free((void*)st.OverlappedPtr);
                    if (st.BufferPtr != IntPtr.Zero)
                    {
                        NativeMemory.AlignedFree((void*)st.BufferPtr);
                    }
                    st.Event.Dispose();
                }
            },
            state,
            Timeout.Infinite,
            executeOnlyOnce: true);
        state.Handle = reg;
    }

    private sealed class HungIoState(IntPtr overlappedPtr, IntPtr bufferPtr, ManualResetEvent evt)
    {
        public IntPtr OverlappedPtr { get; } = overlappedPtr;
        public IntPtr BufferPtr { get; } = bufferPtr;
        public ManualResetEvent Event { get; } = evt;
        public RegisteredWaitHandle? Handle { get; set; }
    }

    public void Flush()
    {
        if (!_disposed && !_handle.IsInvalid && !_hasStalledIo)
        {
            Win32Native.FlushFileBuffers(_handle);
        }
    }

    internal static void LockAndDismountVolumes(IReadOnlyList<string> driveLetters, List<SafeFileHandle> lockedHandles)
    {
        LockAndDismountCore(
            driveLetters,
            lockedHandles,
            openVolume: cleanLetter =>
            {
                string volPath = $@"\\.\{cleanLetter}";
                var vol = Win32Native.CreateFileW(
                    volPath,
                    Win32Native.GENERIC_READ | Win32Native.GENERIC_WRITE,
                    Win32Native.FILE_SHARE_READ | Win32Native.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    Win32Native.OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (vol.IsInvalid)
                {
                    int err = Marshal.GetLastWin32Error();
                    vol.Dispose();
                    return (null, err);
                }

                return (vol, 0);
            },
            lockVolume: vol =>
            {
                if (Win32Native.DeviceIoControl(vol, Win32Native.FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    return (true, 0);
                }

                int err = Marshal.GetLastWin32Error();
                if (err is Win32Native.ERROR_ACCESS_DENIED or Win32Native.ERROR_SHARING_VIOLATION)
                {
                    // Give Windows Explorer / indexer a brief moment to release transient handles
                    Thread.Sleep(100);
                    if (Win32Native.DeviceIoControl(vol, Win32Native.FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    {
                        return (true, 0);
                    }
                    err = Marshal.GetLastWin32Error();
                }

                return (false, err);
            },
            dismountVolume: vol =>
            {
                if (Win32Native.DeviceIoControl(vol, Win32Native.FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    return (true, 0);
                }

                return (false, Marshal.GetLastWin32Error());
            },
            releaseHandle: ReleaseVolumeHandle);
    }

    internal static void LockAndDismountCore<THandle>(
        IReadOnlyList<string> driveLetters,
        List<THandle> lockedHandles,
        Func<string, (THandle? Handle, int Error)> openVolume,
        Func<THandle, (bool Success, int Error)> lockVolume,
        Func<THandle, (bool Success, int Error)> dismountVolume,
        Action<THandle> releaseHandle)
        where THandle : class
    {
        foreach (string letter in driveLetters)
        {
            string cleanLetter = letter.TrimEnd('\\');
            if (string.IsNullOrWhiteSpace(cleanLetter))
            {
                continue;
            }

            var (vol, openErr) = openVolume(cleanLetter);
            if (vol is null)
            {
                if (openErr is Win32Native.ERROR_FILE_NOT_FOUND or Win32Native.ERROR_PATH_NOT_FOUND)
                {
                    continue;
                }

                RollbackLockedHandles(lockedHandles, releaseHandle);
                throw new IOException(
                    CoreLocalization.T(
                        $"Не удалось открыть том {cleanLetter} для блокировки (Win32 {openErr}). Закройте Проводник, программы и файлы, открытые с этой флешки, и запустите программу от имени Администратора.",
                        $"Could not open volume {cleanLetter} for locking (Win32 {openErr}). Close File Explorer, any apps/files open on this drive, and run as Administrator."),
                    new Win32Exception(openErr));
            }

            var (locked, lockErr) = lockVolume(vol);
            if (!locked)
            {
                releaseHandle(vol);
                RollbackLockedHandles(lockedHandles, releaseHandle);
                throw new IOException(
                    CoreLocalization.T(
                        $"Том {cleanLetter} занят другим процессом (Win32 {lockErr}). Закройте Проводник, антивирус или файлы, открытые с этой флешки, и повторите попытку.",
                        $"Volume {cleanLetter} is currently in use by another process (Win32 {lockErr}). Close File Explorer, antivirus scans, or open files on this drive and try again."),
                    new Win32Exception(lockErr));
            }

            lockedHandles.Add(vol);

            var (dismounted, dismountErr) = dismountVolume(vol);
            if (!dismounted && dismountErr is not Win32Native.ERROR_INVALID_FUNCTION and not Win32Native.ERROR_NOT_SUPPORTED)
            {
                RollbackLockedHandles(lockedHandles, releaseHandle);
                throw new IOException(
                    CoreLocalization.T(
                        $"Не удалось размонтировать том {cleanLetter} перед записью (Win32 {dismountErr}). Закройте Проводник и программы, использующие эту флешку.",
                        $"Could not dismount volume {cleanLetter} before writing (Win32 {dismountErr}). Close File Explorer and any apps using this drive."),
                    new Win32Exception(dismountErr));
            }
        }
    }

    private static void RollbackLockedHandles<THandle>(List<THandle> lockedHandles, Action<THandle> releaseHandle)
    {
        foreach (var handle in lockedHandles)
        {
            releaseHandle(handle);
        }
        lockedHandles.Clear();
    }

    private static void ReleaseVolumeHandle(SafeFileHandle h)
    {
        if (!h.IsInvalid)
        {
            Win32Native.DeviceIoControl(h, Win32Native.FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            h.Dispose();
        }
    }

    internal static void ReleaseLockedVolumes(List<SafeFileHandle> lockedHandles)
    {
        RollbackLockedHandles(lockedHandles, ReleaseVolumeHandle);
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

    private static int AlignDown(int value, int alignment) => Math.Max(alignment, (value / alignment) * alignment);
}
