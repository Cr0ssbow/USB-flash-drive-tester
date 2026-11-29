using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace FlashTest.Core.Diagnostics;

public readonly record struct BlockVerificationResult(bool IsExactMatch, long? WrappedFromOffsetBytes);

/// <summary>
/// Generates and verifies deterministic sector-stamped pseudo-random data blocks
/// to detect I/O errors, silent corruption, and fake wrap-around capacity.
/// </summary>
public static class BlockPatternGenerator
{
    private const ulong Magic = 0x464C415348545354UL; // "FLASHTST"
    private const int HeaderSizeBytes = 24;

    public static void FillBlock(Span<byte> buffer, long offsetBytes, int sectorSize, uint runSeed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sectorSize, HeaderSizeBytes);
        if (buffer.Length % sectorSize != 0)
        {
            throw new ArgumentException("Buffer length must be a multiple of sector size.", nameof(buffer));
        }

        for (int pos = 0; pos < buffer.Length; pos += sectorSize)
        {
            var sector = buffer.Slice(pos, sectorSize);
            long sectorOffset = offsetBytes + pos;
            FillSector(sector, sectorOffset, runSeed);
        }
    }

    public static BlockVerificationResult VerifyBlock(ReadOnlySpan<byte> actualData, long expectedOffsetBytes, int sectorSize, uint runSeed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sectorSize, HeaderSizeBytes);
        if (actualData.Length == 0 || actualData.Length % sectorSize != 0)
        {
            return new BlockVerificationResult(false, null);
        }

        if (MatchesOffset(actualData, expectedOffsetBytes, sectorSize, runSeed))
        {
            return new BlockVerificationResult(true, null);
        }

        ulong magic = BinaryPrimitives.ReadUInt64LittleEndian(actualData);
        long candidateOffset = BinaryPrimitives.ReadInt64LittleEndian(actualData.Slice(8, 8));
        uint candidateSeed = BinaryPrimitives.ReadUInt32LittleEndian(actualData.Slice(16, 4));

        if (magic == Magic &&
            candidateSeed == runSeed &&
            candidateOffset != expectedOffsetBytes &&
            candidateOffset >= 0 &&
            MatchesOffset(actualData, candidateOffset, sectorSize, runSeed))
        {
            return new BlockVerificationResult(false, candidateOffset);
        }

        return new BlockVerificationResult(false, null);
    }

    private static bool MatchesOffset(ReadOnlySpan<byte> actualData, long offsetBytes, int sectorSize, uint runSeed)
    {
        Span<byte> expectedSector = sectorSize <= 4096
            ? stackalloc byte[sectorSize]
            : new byte[sectorSize];

        for (int pos = 0; pos < actualData.Length; pos += sectorSize)
        {
            FillSector(expectedSector, offsetBytes + pos, runSeed);
            if (!actualData.Slice(pos, sectorSize).SequenceEqual(expectedSector))
            {
                return false;
            }
        }

        return true;
    }

    private static void FillSector(Span<byte> sector, long sectorOffset, uint runSeed)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(sector, Magic);
        BinaryPrimitives.WriteInt64LittleEndian(sector.Slice(8, 8), sectorOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(sector.Slice(16, 4), runSeed);
        BinaryPrimitives.WriteUInt32LittleEndian(sector.Slice(20, 4), 0);

        ulong state = unchecked((ulong)sectorOffset ^ ((ulong)runSeed << 32) ^ 0x9E3779B97F4A7C15UL);
        var payload = sector.Slice(HeaderSizeBytes);
        var u64 = MemoryMarshal.Cast<byte, ulong>(payload);
        for (int i = 0; i < u64.Length; i++)
        {
            state = NextSplitMix64(state);
            u64[i] = state;
        }

        int remainderStart = u64.Length * sizeof(ulong);
        if (remainderStart < payload.Length)
        {
            state = NextSplitMix64(state);
            Span<byte> tail = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(tail, state);
            tail.Slice(0, payload.Length - remainderStart).CopyTo(payload.Slice(remainderStart));
        }
    }

    private static ulong NextSplitMix64(ulong x)
    {
        unchecked
        {
            x += 0x9E3779B97F4A7C15UL;
            ulong z = x;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}

