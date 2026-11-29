namespace FlashTest.Core.Abstractions;

/// <summary>
/// Abstraction over a raw block storage device (USB flash drive or virtual test image).
/// Offsets and buffer lengths must be aligned to <see cref="SectorSize"/>.
/// </summary>
public interface IBlockDevice : IAsyncDisposable, IDisposable
{
    long SizeBytes { get; }
    int SectorSize { get; }

    Task<int> ReadAsync(long offsetBytes, Memory<byte> buffer, CancellationToken cancellationToken = default);
    Task WriteAsync(long offsetBytes, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default);
    void Flush();
}

