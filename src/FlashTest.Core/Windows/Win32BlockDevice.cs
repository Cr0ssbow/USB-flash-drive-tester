using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FlashTest.Core.Abstractions;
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

    private static int AlignDown(int value, int alignment) => Math.Max(alignment, (value / alignment) * alignment);
}
